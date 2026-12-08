// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;
using RestlessMoon.BlazeProtocol;
using RestlessMoon.Logging;

namespace RestlessMoon.Blaze.Server;

/// <summary>
/// PlayGroups (0x0006) and GameReporting (0x001C).
///
/// Every layout here comes from the TDF member tables in Fuse's EBOOT
/// (docs/playgroups_schema.md), not from guesswork. Tags are written in table
/// order, which is ascending packed-tag order.
///
/// Client flow for createPlaygroup (from the decompile): the reply's INFO is used
/// to construct the Playgroup object, but the group only becomes usable when
/// NotifyJoinPlaygroup (0x33) arrives. That notification fills the member list,
/// assigns the local member (MLST entry whose USER.ID == USER) and starts the
/// network, which ends in the title's BlazeParty::playgroupCreated callback.
/// Without it the client sits on a Playgroup with no local member.
/// </summary>
public sealed partial class BlazeDispatcher
{
    // ---- command / notification ids (EBOOT FUN_00a053ec / FUN_00a0560c) ----
    private const ushort PgCreate = 0x01, PgDestroy = 0x02, PgJoin = 0x03, PgLeave = 0x04,
        PgSetAttributes = 0x05, PgSetMemberAttributes = 0x06, PgKick = 0x07, PgSetJoinControls = 0x08,
        PgFinalize = 0x09, PgLookup = 0x0A, PgResetSession = 0x0B;
    private const ushort PgNotifyDestroy = 0x32, PgNotifyJoin = 0x33, PgNotifyMemberJoined = 0x34,
        PgNotifyMemberRemoved = 0x35, PgNotifyAttributesSet = 0x36, PgNotifyMemberAttributesSet = 0x4B,
        PgNotifyLeaderChange = 0x4F, PgNotifyJoinControlsChange = 0x55;

    // PLAYGROUP_DESTROY_REASON_* / PLAYGROUP_MEMBER_REMOVE_REASON_* (enum order in the EBOOT)
    private const long ReasonDefault = 0, ReasonDisconnected = 1, ReasonKicked = 2;

    // PERM is a bitfield whose bit names are not in the binary. The owner gets
    // every bit; joiners get none. (GUESS: logged in the report.)
    private const long PermLeaderAll = 0xFFFFFFFFL;
    private const long PermMember = 0;

    private const ushort GrSubmitGameReport = 0x01, GrSubmitOfflineGameReport = 0x02;

    private static readonly ConcurrentDictionary<long, BlazeConnection> ConnectionsByBlazeId = new();
    private static readonly ConcurrentDictionary<ulong, Playgroup> Playgroups = new();
    private static long _nextPlaygroupId;
    private static readonly object PgLock = new();

    private sealed class PlaygroupMember
    {
        public long BlazeId;
        public string Name = "";
        public TdfRawField? Pnet;      // NetworkAddress union, echoed byte-exact
        public long Slot;
        public long JoinTime;
        public long Perm;
        public List<(byte[] Key, byte[] Val)> Attrs = new();
    }

    private sealed class Playgroup
    {
        public ulong Id;
        public long Owner;
        public string Name = "";
        public long Enbv, Hsid, Join, Mlim, Ntop, Pres, Uprs, Voip;
        public string Ukey = "", Uuid = "";
        public TdfRawField? Hnet;
        public byte[] Xnnc = Array.Empty<byte>(), Xses = Array.Empty<byte>();
        public List<(byte[] Key, byte[] Val)> Attrs = new();
        public List<PlaygroupMember> Members = new();
        public DateTimeOffset Created = DateTimeOffset.Now;
    }

    private void RegisterConnection(BlazeConnection conn)
    {
        if (conn.BlazeId != 0) ConnectionsByBlazeId[conn.BlazeId] = conn;
    }

    /// <summary>Called by BlazeServer when a connection ends: leave/destroy its playgroups.</summary>
    public void OnDisconnected(BlazeConnection conn)
    {
        long id = conn.BlazeId;
        if (id == 0) return;
        try { GmOnDisconnected(conn); } catch (Exception ex) { Logger.Warning("[GameManager] disconnect cleanup: {0}", ex.Message); }
        if (ConnectionsByBlazeId.TryGetValue(id, out var c) && ReferenceEquals(c, conn))
            ConnectionsByBlazeId.TryRemove(id, out _);

        List<Playgroup> affected;
        lock (PgLock) affected = Playgroups.Values.Where(p => p.Members.Any(m => m.BlazeId == id)).ToList();
        foreach (var pg in affected)
        {
            Logger.Info("[PlayGroups] BlazeId {0} disconnected from playgroup {1}", id, pg.Id);
            RemoveMember(pg, id, ReasonDisconnected, outbox: null, callerConn: conn);
        }
    }

    private long ResolveBlazeId(BlazeConnection conn)
    {
        if (conn.BlazeId != 0) return conn.BlazeId;
        string email = $"ps3user_{conn.RemoteEndPoint.Address}@restlessmoon.local";
        // Not logged in on this connection (shouldn't happen now that resumeSession is
        // answered). Give it its own account rather than a BlazeId someone else may hold.
        var user = _auth.GetUserByEmail(email) ?? _auth.Authenticate(email, "x", "PS3").User;
        long id = (long)(user?.BlazeId ?? 0);
        Logger.Warning("[Session] {0} sent {1} without logging in; using BlazeId {2} ({3})",
            conn.ConnectionId, "a request", id, email);
        conn.BlazeId = id;
        if (string.IsNullOrEmpty(conn.PersonaName)) conn.PersonaName = $"RM_{id}";
        RegisterConnection(conn);
        return id;
    }

    // ---------------------------------------------------------------- PlayGroups

    private BlazePacket? HandlePlayGroups(BlazeConnection conn, BlazePacket req, List<BlazePacket> outbox)
    {
        Logger.Info("[PlayGroups] cmd 0x{0:X2} request hex ({1} bytes): {2}",
            req.Command, req.Payload.Length, Convert.ToHexString(req.Payload));
        var f = TdfCodec.ReadRawFields(req.Payload);
        long me = ResolveBlazeId(conn);

        BlazePacket? resp = req.Command switch
        {
            PgCreate => PgHandleCreate(conn, req, f, me, outbox),
            PgDestroy => PgHandleDestroy(conn, req, f, me, outbox),
            PgJoin => PgHandleJoin(conn, req, f, me, outbox),
            PgLeave => PgHandleLeave(conn, req, f, me, outbox),
            PgSetAttributes => PgHandleSetAttributes(conn, req, f, outbox),
            PgSetMemberAttributes => PgHandleSetMemberAttributes(conn, req, f, outbox),
            PgKick => PgHandleKick(conn, req, f, outbox),
            PgSetJoinControls => PgHandleSetJoinControls(conn, req, f, outbox),
            PgFinalize => PgHandleFinalize(req, f),
            PgLookup => PgHandleLookup(req, f),
            PgResetSession => PgHandleResetSession(req, f),
            _ => null
        };
        if (resp == null)
        {
            Logger.Warning("[PlayGroups] unhandled cmd 0x{0:X2}; answering empty-success", req.Command);
            resp = req.MakeResponse(Array.Empty<byte>());
        }

        Logger.Info("[PlayGroups] cmd 0x{0:X2} reply hex ({1} bytes): {2}",
            req.Command, resp.Payload.Length, Convert.ToHexString(resp.Payload));
        foreach (var n in outbox.Where(p => p.Component == BlazeComponents.PlayGroups))
            Logger.Info("[PlayGroups]   + notification 0x{0:X2} to caller hex ({1} bytes): {2}",
                n.Command, n.Payload.Length, Convert.ToHexString(n.Payload));
        return resp;
    }

    // createPlaygroup: CreatePlaygroupRequest { JOIN bool, PGRP PlaygroupInfo }
    // -> JoinPlaygroupResponse { INFO }, then NotifyJoinPlaygroup to the creator.
    private BlazePacket PgHandleCreate(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        var info = Get(f, "PGRP")?.AsStruct() ?? new List<TdfRawField>();
        var pg = new Playgroup
        {
            Id = (ulong)Interlocked.Increment(ref _nextPlaygroupId),
            Owner = me,
            Name = Get(info, "NAME")?.AsString() ?? "",
            Enbv = Get(info, "ENBV")?.AsInt() ?? 0,
            Hsid = 0,                                      // host = slot 0
            Join = Get(info, "JOIN")?.AsInt() ?? 0,
            Mlim = Get(info, "MLIM")?.AsInt() ?? 4,
            Ntop = Get(info, "NTOP")?.AsInt() ?? 0,
            Pres = Get(info, "PRES")?.AsInt() ?? 0,
            Uprs = Get(info, "UPRS")?.AsInt() ?? 0,
            Voip = Get(info, "VOIP")?.AsInt() ?? 0,
            Ukey = Get(info, "UKEY")?.AsString() ?? "",
            Uuid = NonEmpty(Get(info, "UUID")?.AsString(), () => Guid.NewGuid().ToString()),
            Hnet = Get(info, "HNET"),
            Xnnc = Get(info, "XNNC")?.AsBlob() ?? Array.Empty<byte>(),
            Xses = Get(info, "XSES")?.AsBlob() ?? Array.Empty<byte>(),
            Attrs = Get(info, "ATTR")?.AsRawStringMap() ?? new(),
        };
        if (pg.Mlim <= 0) pg.Mlim = 4;
        pg.Members.Add(new PlaygroupMember
        {
            BlazeId = me,
            Name = conn.PersonaName,
            Pnet = pg.Hnet,                                // creator's address = host address
            Slot = 0,
            JoinTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Perm = PermLeaderAll,
        });
        lock (PgLock) Playgroups[pg.Id] = pg;

        var resp = req.MakeResponse(BuildJoinPlaygroupResponse(pg));
        outbox.Add(BlazePacket.Notification(BlazeComponents.PlayGroups, PgNotifyJoin, BuildNotifyJoinPlaygroup(pg, me)));
        Logger.Info("[PlayGroups] createPlaygroup '{0}' -> PGID {1} owner {2} MLIM {3} PRES {4} VOIP {5} HNET {6}; reply + NotifyJoinPlaygroup",
            pg.Name, pg.Id, me, pg.Mlim, pg.Pres, pg.Voip, pg.Hnet == null ? "unset" : Convert.ToHexString(pg.Hnet.Value));
        return resp;
    }

    // joinPlaygroup: JoinPlaygroupRequest { PGID, PNET union, UKEY, USER UserIdentification }
    private BlazePacket PgHandleJoin(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        ulong pgid = (ulong)(Get(f, "PGID")?.AsInt() ?? 0);
        string ukey = Get(f, "UKEY")?.AsString() ?? "";
        Playgroup? pg = FindPlaygroup(pgid, ukey);
        if (pg == null)
        {
            Logger.Warning("[PlayGroups] joinPlaygroup PGID {0} UKEY '{1}' not found; answering empty-success (stub)", pgid, ukey);
            return req.MakeResponse(Array.Empty<byte>());
        }

        PlaygroupMember member;
        List<BlazeConnection> others;
        lock (PgLock)
        {
            var existing = pg.Members.FirstOrDefault(m => m.BlazeId == me);
            if (existing != null) member = existing;
            else
            {
                long slot = 0;
                while (pg.Members.Any(m => m.Slot == slot)) slot++;
                member = new PlaygroupMember
                {
                    BlazeId = me,
                    Name = conn.PersonaName,
                    Pnet = Get(f, "PNET"),
                    Slot = slot,
                    JoinTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Perm = PermMember,
                };
                pg.Members.Add(member);
            }
            others = OtherMemberConnections(pg, me);
        }

        var resp = req.MakeResponse(BuildJoinPlaygroupResponse(pg));
        outbox.Add(BlazePacket.Notification(BlazeComponents.PlayGroups, PgNotifyJoin, BuildNotifyJoinPlaygroup(pg, me)));
        var joined = new TdfBuilder()
            .Struct("MEMB", b => WriteMemberInfo(b, member))
            .Int("PGID", (long)pg.Id)
            .Build();
        Push(others, BlazePacket.Notification(BlazeComponents.PlayGroups, PgNotifyMemberJoined, joined));
        Logger.Info("[PlayGroups] joinPlaygroup PGID {0}: BlazeId {1} slot {2}; NotifyMemberJoinedPlaygroup -> {3} member(s)",
            pg.Id, me, member.Slot, others.Count);
        return resp;
    }

    // destroyPlaygroup: DestroyPlaygroupRequest { PGID }
    private BlazePacket PgHandleDestroy(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        ulong pgid = (ulong)(Get(f, "PGID")?.AsInt() ?? 0);
        if (!Playgroups.TryGetValue(pgid, out var pg))
        {
            Logger.Warning("[PlayGroups] destroyPlaygroup PGID {0} not found", pgid);
            return req.MakeResponse(Array.Empty<byte>());
        }
        DestroyPlaygroup(pg, ReasonDefault, outbox, conn);
        return req.MakeResponse(Array.Empty<byte>());
    }

    // leavePlaygroup: LeavePlaygroupRequest { PGID }. The owner leaving destroys the group.
    private BlazePacket PgHandleLeave(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        ulong pgid = (ulong)(Get(f, "PGID")?.AsInt() ?? 0);
        if (!Playgroups.TryGetValue(pgid, out var pg))
        {
            Logger.Warning("[PlayGroups] leavePlaygroup PGID {0} not found", pgid);
            return req.MakeResponse(Array.Empty<byte>());
        }
        RemoveMember(pg, me, ReasonDefault, outbox, conn);
        return req.MakeResponse(Array.Empty<byte>());
    }

    // kickPlaygroupMember: KickPlaygroupMemberRequest { EID, PGID, REAS }
    private BlazePacket PgHandleKick(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, List<BlazePacket> outbox)
    {
        ulong pgid = (ulong)(Get(f, "PGID")?.AsInt() ?? 0);
        long eid = Get(f, "EID")?.AsInt() ?? 0;
        if (Playgroups.TryGetValue(pgid, out var pg))
            RemoveMember(pg, eid, ReasonKicked, outbox, conn);
        else
            Logger.Warning("[PlayGroups] kick: PGID {0} not found", pgid);
        return req.MakeResponse(Array.Empty<byte>());
    }

    // setPlaygroupAttributes: { ATTR, PGID } -> NotifyPlaygroupAttributesSet { ATTR, PGID } to all
    private BlazePacket PgHandleSetAttributes(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, List<BlazePacket> outbox)
    {
        ulong pgid = (ulong)(Get(f, "PGID")?.AsInt() ?? 0);
        var attrs = Get(f, "ATTR")?.AsRawStringMap() ?? new();
        if (!Playgroups.TryGetValue(pgid, out var pg))
        {
            Logger.Warning("[PlayGroups] setPlaygroupAttributes PGID {0} not found", pgid);
            return req.MakeResponse(Array.Empty<byte>());
        }
        lock (PgLock) pg.Attrs = MergeAttrs(pg.Attrs, attrs);
        var tdf = new TdfBuilder().MapRawStrings("ATTR", attrs).Int("PGID", (long)pg.Id).Build();
        NotifyAllMembers(pg, conn, outbox, PgNotifyAttributesSet, tdf);
        Logger.Info("[PlayGroups] setPlaygroupAttributes PGID {0}: {1}", pg.Id, FormatAttrs(attrs));
        return req.MakeResponse(Array.Empty<byte>());
    }

    // setMemberAttributes: { ATTR, EID, PGID } -> NotifyMemberAttributesSet { ATTR, EID, PGID } to all
    private BlazePacket PgHandleSetMemberAttributes(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, List<BlazePacket> outbox)
    {
        ulong pgid = (ulong)(Get(f, "PGID")?.AsInt() ?? 0);
        long eid = Get(f, "EID")?.AsInt() ?? 0;
        if (eid == 0) eid = conn.BlazeId;
        var attrs = Get(f, "ATTR")?.AsRawStringMap() ?? new();
        if (!Playgroups.TryGetValue(pgid, out var pg))
        {
            Logger.Warning("[PlayGroups] setMemberAttributes PGID {0} not found", pgid);
            return req.MakeResponse(Array.Empty<byte>());
        }
        lock (PgLock)
        {
            var m = pg.Members.FirstOrDefault(x => x.BlazeId == eid);
            if (m != null) m.Attrs = MergeAttrs(m.Attrs, attrs);
        }
        var tdf = new TdfBuilder().MapRawStrings("ATTR", attrs).Int("EID", eid).Int("PGID", (long)pg.Id).Build();
        NotifyAllMembers(pg, conn, outbox, PgNotifyMemberAttributesSet, tdf);
        Logger.Info("[PlayGroups] setMemberAttributes PGID {0} member {1}: {2}", pg.Id, eid, FormatAttrs(attrs));
        return req.MakeResponse(Array.Empty<byte>());
    }

    // setPlaygroupJoinControls: SetJoinControlsRequest { OPEN, PGID } -> NotifyJoinControlsChange { OPEN, PGID }
    private BlazePacket PgHandleSetJoinControls(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, List<BlazePacket> outbox)
    {
        ulong pgid = (ulong)(Get(f, "PGID")?.AsInt() ?? 0);
        long open = Get(f, "OPEN")?.AsInt() ?? 0;
        if (!Playgroups.TryGetValue(pgid, out var pg))
        {
            Logger.Warning("[PlayGroups] setPlaygroupJoinControls PGID {0} not found", pgid);
            return req.MakeResponse(Array.Empty<byte>());
        }
        lock (PgLock) pg.Join = open;
        var tdf = new TdfBuilder().Int("OPEN", open).Int("PGID", (long)pg.Id).Build();
        NotifyAllMembers(pg, conn, outbox, PgNotifyJoinControlsChange, tdf);
        Logger.Info("[PlayGroups] setPlaygroupJoinControls PGID {0}: OPEN={1} ({2})", pg.Id, open, open == 0 ? "PLAYGROUP_OPEN" : "PLAYGROUP_CLOSED");
        return req.MakeResponse(Array.Empty<byte>());
    }

    // finalizePlaygroupCreation: request type not named in the binary. If it carries
    // UpdatePlaygroupSessionRequest-style XNNC/XSES we store them. Reply empty.
    private BlazePacket PgHandleFinalize(BlazePacket req, List<TdfRawField> f)
    {
        ulong pgid = (ulong)(Get(f, "PGID")?.AsInt() ?? 0);
        if (Playgroups.TryGetValue(pgid, out var pg))
        {
            lock (PgLock)
            {
                if (Get(f, "XNNC") is { } xn) pg.Xnnc = xn.AsBlob();
                if (Get(f, "XSES") is { } xs) pg.Xses = xs.AsBlob();
            }
        }
        Logger.Info("[PlayGroups] finalizePlaygroupCreation PGID {0} (fields: {1}) -> empty-success",
            pgid, string.Join(",", f.Select(x => x.Tag)));
        return req.MakeResponse(Array.Empty<byte>());
    }

    // lookupPlaygroupInfo: LookupPlaygroupInfoRequest { PLST list<uint64> } -> LookupPlaygroupInfoList { PGPS list<PlaygroupInfo> }
    private BlazePacket PgHandleLookup(BlazePacket req, List<TdfRawField> f)
    {
        var ids = ReadIntList(Get(f, "PLST"));
        var found = new List<Playgroup>();
        foreach (var id in ids)
            if (Playgroups.TryGetValue((ulong)id, out var pg)) found.Add(pg);
        Action<TdfBuilder>[] elems;
        lock (PgLock) elems = found.Select(pg => (Action<TdfBuilder>)(b => WritePlaygroupInfo(b, pg))).ToArray();
        var tdf = new TdfBuilder().ListStructs("PGPS", elems).Build();
        Logger.Info("[PlayGroups] lookupPlaygroupInfo [{0}] -> {1} found", string.Join(",", ids), found.Count);
        return req.MakeResponse(tdf);
    }

    // resetPlaygroupSession: { PGID, PRES } -> ResetPlaygroupSessionResponse { PGID, PRES }
    private BlazePacket PgHandleResetSession(BlazePacket req, List<TdfRawField> f)
    {
        long pgid = Get(f, "PGID")?.AsInt() ?? 0;
        long pres = Get(f, "PRES")?.AsInt() ?? 0;
        if (Playgroups.TryGetValue((ulong)pgid, out var pg)) lock (PgLock) pg.Pres = pres;
        Logger.Info("[PlayGroups] resetPlaygroupSession PGID {0} PRES {1}", pgid, pres);
        return req.MakeResponse(new TdfBuilder().Int("PGID", pgid).Int("PRES", pres).Build());
    }

    // ---- membership changes ----

    private void DestroyPlaygroup(Playgroup pg, long reason, List<BlazePacket>? outbox, BlazeConnection? callerConn)
    {
        lock (PgLock) Playgroups.TryRemove(pg.Id, out _);
        var tdf = new TdfBuilder().Int("PGID", (long)pg.Id).Int("REAS", reason).Build();
        NotifyAllMembers(pg, callerConn, outbox, PgNotifyDestroy, tdf);
        Logger.Info("[PlayGroups] playgroup {0} destroyed (REAS {1})", pg.Id, reason);
    }

    private void RemoveMember(Playgroup pg, long blazeId, long reason, List<BlazePacket>? outbox, BlazeConnection? callerConn)
    {
        bool destroy, ownerLeaving;
        lock (PgLock)
        {
            ownerLeaving = pg.Owner == blazeId;
            destroy = pg.Members.Count(m => m.BlazeId != blazeId) == 0;
        }
        if (destroy)
        {
            DestroyPlaygroup(pg, reason == ReasonDisconnected ? ReasonDisconnected : ReasonDefault, outbox, callerConn);
            return;
        }
        // NotifyMemberRemoveFromPlaygroup { MLST BlazeId (single id), PGID, REAS }, sent to
        // everyone still in the group plus the removed member.
        var tdf = new TdfBuilder().Int("MLST", blazeId).Int("PGID", (long)pg.Id).Int("REAS", reason).Build();
        NotifyAllMembers(pg, callerConn, outbox, PgNotifyMemberRemoved, tdf);
        lock (PgLock) pg.Members.RemoveAll(m => m.BlazeId == blazeId);
        Logger.Info("[PlayGroups] member {0} removed from playgroup {1} (REAS {2})", blazeId, pg.Id, reason);
        if (ownerLeaving)
        {
            // Leader left with members remaining: hand the group to the lowest slot and send
            // NotifyLeaderChange { HSID u16 (new host slot), LID BlazeId, PGID }.
            PlaygroupMember next;
            lock (PgLock)
            {
                next = pg.Members.OrderBy(m => m.Slot).First();
                pg.Owner = next.BlazeId;
                pg.Hsid = next.Slot;
                next.Perm = PermLeaderAll;
            }
            var lc = new TdfBuilder().Int("HSID", next.Slot).Int("LID", next.BlazeId).Int("PGID", (long)pg.Id).Build();
            NotifyAllMembers(pg, callerConn, outbox, PgNotifyLeaderChange, lc);
            Logger.Info("[PlayGroups] playgroup {0}: leader {1} left -> new leader {2} (slot {3}), NotifyLeaderChange", pg.Id, blazeId, next.BlazeId, next.Slot);
        }
    }

    /// <summary>Sends a notification to every member. The calling connection's copy goes
    /// through the outbox (after the RPC reply); the others are pushed directly.</summary>
    private void NotifyAllMembers(Playgroup pg, BlazeConnection? callerConn, List<BlazePacket>? outbox, ushort command, byte[] tdf)
    {
        List<long> ids;
        lock (PgLock) ids = pg.Members.Select(m => m.BlazeId).ToList();
        var targets = new List<BlazeConnection>();
        foreach (var id in ids)
        {
            if (callerConn != null && id == callerConn.BlazeId)
            {
                if (outbox != null) outbox.Add(BlazePacket.Notification(BlazeComponents.PlayGroups, command, tdf));
                continue;  // disconnected caller: nothing to send
            }
            if (ConnectionsByBlazeId.TryGetValue(id, out var c)) targets.Add(c);
        }
        Push(targets, BlazePacket.Notification(BlazeComponents.PlayGroups, command, tdf));
    }

    private static List<BlazeConnection> OtherMemberConnections(Playgroup pg, long except)
    {
        var list = new List<BlazeConnection>();
        foreach (var m in pg.Members)
            if (m.BlazeId != except && ConnectionsByBlazeId.TryGetValue(m.BlazeId, out var c)) list.Add(c);
        return list;
    }

    private static void Push(IEnumerable<BlazeConnection> targets, BlazePacket pkt)
    {
        foreach (var t in targets)
        {
            var target = t;
            Logger.Info("[Push] {5} 0x{0:X2} to BlazeId {1} [{2}] hex ({3} bytes): {4}",
                pkt.Command, target.BlazeId, target.ConnectionId, pkt.Payload.Length, Convert.ToHexString(pkt.Payload), BlazeComponents.Name(pkt.Component));
            target.EnqueuePush(pkt, ex =>
            {
                if (ex == null) BlazeSession.LogOutboundFor(target, pkt);
                else Logger.Warning("[Push] push to {0} failed: {1}", target.ConnectionId, ex.Message);
            });
        }
    }

    // ---- TDF writers (layouts from the EBOOT member tables) ----

    private static byte[] BuildJoinPlaygroupResponse(Playgroup pg)
    {
        lock (PgLock)
            return new TdfBuilder().Struct("INFO", b => WritePlaygroupInfo(b, pg)).Build();
    }

    // NotifyJoinPlaygroup { INFO PlaygroupInfo, MLST list<PlaygroupMemberInfo>, USER BlazeId }
    private static byte[] BuildNotifyJoinPlaygroup(Playgroup pg, long user)
    {
        lock (PgLock)
        {
            var members = pg.Members.OrderBy(m => m.Slot)
                .Select(m => (Action<TdfBuilder>)(b => WriteMemberInfo(b, m))).ToArray();
            return new TdfBuilder()
                .Struct("INFO", b => WritePlaygroupInfo(b, pg))
                .ListStructs("MLST", members)
                .Int("USER", user)
                .Build();
        }
    }

    // PlaygroupInfo: ATTR ENBV HNET HSID JOIN MLIM NAME NTOP OWNR PGID PRES UKEY UPRS UUID VOIP XNNC XSES
    private static void WritePlaygroupInfo(TdfBuilder b, Playgroup pg)
    {
        b.MapRawStrings("ATTR", pg.Attrs)
         .Int("ENBV", pg.Enbv);
        WriteNetworkAddress(b, "HNET", pg.Hnet);
        b.Int("HSID", pg.Hsid)
         .Int("JOIN", pg.Join)
         .Int("MLIM", pg.Mlim)
         .String("NAME", pg.Name)
         .Int("NTOP", pg.Ntop)
         .Int("OWNR", pg.Owner)
         .Int("PGID", (long)pg.Id)
         .Int("PRES", pg.Pres)
         .String("UKEY", pg.Ukey)
         .Int("UPRS", pg.Uprs)
         .String("UUID", pg.Uuid)
         .Int("VOIP", pg.Voip)
         .Blob("XNNC", pg.Xnnc)
         .Blob("XSES", pg.Xses);
    }

    // PlaygroupMemberInfo: ATTR JTIM PERM PNET SID USER{AID ALOC EXBB EXID ID NAME ORIG}
    private static void WriteMemberInfo(TdfBuilder b, PlaygroupMember m)
    {
        b.MapRawStrings("ATTR", m.Attrs)
         .Int("JTIM", m.JoinTime)
         .Int("PERM", m.Perm);
        WriteNetworkAddress(b, "PNET", m.Pnet);
        b.Int("SID", m.Slot)
         .Struct("USER", u => WriteUserIdentification(u, UserFor(m.BlazeId, m.Name)));
    }

    private static void WriteNetworkAddress(TdfBuilder b, string tag, TdfRawField? addr)
    {
        if (addr != null && addr.Type == TdfCodec.TypeUnion) b.Raw(tag, TdfCodec.TypeUnion, addr.Value);
        else b.Union(tag, 0x7F, _ => { });
    }

    // ---- helpers ----

    private static TdfRawField? Get(List<TdfRawField> fields, string tag)
        => fields.FirstOrDefault(x => x.Tag == tag);

    private static Playgroup? FindPlaygroup(ulong pgid, string ukey)
    {
        if (pgid != 0 && Playgroups.TryGetValue(pgid, out var pg)) return pg;
        if (!string.IsNullOrEmpty(ukey))
            return Playgroups.Values.FirstOrDefault(p => p.Ukey == ukey);
        return null;
    }

    private static List<long> ReadIntList(TdfRawField? f)
    {
        var r = new List<long>();
        if (f == null || f.Type != TdfCodec.TypeList || f.Value.Length < 2 || f.Value[0] != TdfCodec.TypeInt) return r;
        // re-encode as a payload so the public reader can walk it
        var wrapped = new TdfBuilder().Raw("X", TdfCodec.TypeList, f.Value).Build();
        if (TdfCodec.ReadTopLevel(wrapped).TryGetValue("X", out var o) && o is long[] arr) r.AddRange(arr);
        return r;
    }

    internal static List<(byte[] Key, byte[] Val)> MergeAttrs(List<(byte[] Key, byte[] Val)> current, List<(byte[] Key, byte[] Val)> update)
    {
        // keyed by the raw key bytes; ordinal byte order like Blaze's sorted maps
        var d = new SortedDictionary<string, (byte[] K, byte[] V)>(StringComparer.Ordinal);
        foreach (var (k, v) in current) d[Convert.ToHexString(k)] = (k, v);
        foreach (var (k, v) in update) d[Convert.ToHexString(k)] = (k, v);
        return d.Values.Select(x => (x.K, x.V)).ToList();
    }

    internal static string FormatAttrs(List<(byte[] Key, byte[] Val)> a)
        => a.Count == 0 ? "(none)" : string.Join(", ", a.Select(x => $"{Printable(x.Key)}={Printable(x.Val)}"));

    private static string Printable(byte[] b)
        => b.All(c => c >= 0x20 && c < 0x7F) ? System.Text.Encoding.ASCII.GetString(b) : "0x" + Convert.ToHexString(b);

    // ------------------------------------------------------------ GameReporting

    // cmd 0x01 submitGameReport / 0x02 submitOfflineGameReport, both with
    // SubmitGameReportRequest { FNSH, PRVT variable-TDF, RPRT GameReport }. No response
    // TDF exists for either, so the reply is empty. The payload is the game's full stat
    // schema, so it is saved to logs\ as the template for real stats later.
    private BlazePacket? HandleGameReporting(BlazeConnection conn, BlazePacket req, List<BlazePacket> outbox)
    {
        if (req.Command is GrSubmitGameReport or GrSubmitOfflineGameReport)
        {
            string name = req.Command == GrSubmitGameReport ? "submitGameReport" : "submitOfflineGameReport";
            try
            {
                string dir = Path.Combine(AppContext.BaseDirectory, "logs");
                Directory.CreateDirectory(dir);
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                string bin = Path.Combine(dir, $"gamereport-{stamp}.bin");
                string txt = Path.Combine(dir, $"gamereport-{stamp}.txt");
                File.WriteAllBytes(bin, req.Payload);
                File.WriteAllText(txt,
                    $"GameReporting {name} (cmd 0x{req.Command:X4}) from {conn.RemoteEndPoint} BlazeId {conn.BlazeId}, {req.Payload.Length} bytes{Environment.NewLine}" +
                    TdfCodec.Describe(req.Payload) + Environment.NewLine);
                Logger.Info("[GameReporting] {0} ({1} bytes) saved to {2} (+ .txt); answering empty-success",
                    name, req.Payload.Length, bin);
            }
            catch (Exception ex)
            {
                Logger.Warning("[GameReporting] could not save report: {0}", ex.Message);
            }
            return req.MakeResponse(Array.Empty<byte>());
        }
        return HandleUnknown(req);
    }
}
