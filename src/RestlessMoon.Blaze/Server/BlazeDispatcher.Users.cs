// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;
using RestlessMoon.BlazeProtocol;
using RestlessMoon.Logging;

namespace RestlessMoon.Blaze.Server;

/// <summary>
/// User directory: what other clients need to resolve a user (UserSessions
/// lookupUser 0x0C, used by Fuse's invite/join path: "SessionBlaze::LookupUserCallback"
/// then "joinGameByUser"), plus AssociationLists getLists.
///
/// Layouts from the EBOOT member tables:
///   UserIdentification { AID int64, ALOC u32, EXBB blob, EXID u64, ID BlazeId, NAME str256, ORIG u64 }
///   UserData { EDAT UserSessionExtendedData, FLGS bitfield, USER UserIdentification }
///   UserSessionExtendedData { ADDR union, BPS str64, CMAP map, CTY str4, CVAR var, DMAP map,
///                             HWFG bitfield, PSLM list, QDAT struct, UATT u64, ULST list }
///   Lists { LMAP list&lt;ListMembers&gt; }; ListMembers { INFO ListInfo, MEML list, OFRC u32, TOCT u32 }
/// </summary>
public sealed partial class BlazeDispatcher
{
    private const ushort UsLookupUser = 0x000C;
    private const ushort AlGetLists = 0x0006, AlUpdateListMembers = 0x0004;

    // AssociationLists cmd 4: UpdateListMembersRequest { BID, BIDL list<ListMemberId>, LID, MUTA, VALA, VALD }
    // (Fuse sends it with the co-op partner, i.e. a recent-players list) ->
    // UpdateListMembersResponse { LMID list<ListMemberId> (the members now on the list), REM list }.
    private BlazePacket HandleUpdateListMembers(BlazePacket req)
    {
        var f = TdfCodec.ReadRawFields(req.Payload);
        var bidl = Get(f, "BIDL");
        var lid = Get(f, "LID")?.AsStruct() ?? new();
        var b = new TdfBuilder();
        if (bidl != null && bidl.Type == TdfCodec.TypeList) b.Raw("LMID", TdfCodec.TypeList, bidl.Value);
        else b.ListStructs("LMID");
        b.ListStructs("REM");
        var resp = b.Build();
        Logger.Info("[AssociationLists] updateListMembers list TYPE {0} -> echo {1} member(s); reply {2} bytes",
            Get(lid, "TYPE")?.AsInt() ?? -1, bidl != null && bidl.Value.Length > 1 ? bidl.Value[1] : 0, resp.Length);
        return req.MakeResponse(resp);
    }

    private sealed class KnownUser
    {
        public long BlazeId;
        public string Name = "";
        public ulong ExternalId;
        public byte[] ExternalBlob = Array.Empty<byte>();
        public long ExIp, ExPort, InIp, InPort, Dbps, Ubps;
        public bool HaveAddress;
        public string LastIp = "";
        public DateTimeOffset FirstSeen = DateTimeOffset.Now, LastLogin = DateTimeOffset.Now;
    }

    private static readonly ConcurrentDictionary<long, KnownUser> KnownUsers = new();

    /// <summary>Login session key -> BlazeId, for resumeSession. In memory only, so keys from
    /// before a server restart are unknown.</summary>
    private static readonly ConcurrentDictionary<string, long> SessionKeys = new();

    /// <summary>Error for a session key we don't know. USER_ERR_RESUMABLE_SESSION_NOT_FOUND's
    /// number isn't confirmed from the EBOOT; any error makes the client log in again.</summary>
    public static ushort ResumeSessionNotFoundError { get; set; } = 0x0001;

    // UserSessions resumeSession (0x23): ResumeSessionRequest { SKEY }. A client whose Blaze
    // connection dropped reconnects with this instead of logging in again. Known key: the
    // connection takes back that user's identity. Unknown key (the server restarted): answer
    // with an error so the client does a full login. Answering success instead (as before
    // 2026-12-08) left the connection with no identity, and it was given a BlazeId that
    // another player then also got.
    private BlazePacket HandleResumeSession(BlazeConnection conn, BlazePacket req)
    {
        var skey = TdfCodec.ReadRawFields(req.Payload).FirstOrDefault(x => x.Tag == "SKEY")?.AsString() ?? "";
        if (SessionKeys.TryGetValue(skey, out var id) && KnownUsers.TryGetValue(id, out var u))
        {
            conn.BlazeId = id;
            conn.PersonaName = u.Name;
            conn.ExternalId = u.ExternalId;
            conn.ExternalBlob = u.ExternalBlob;
            RegisterConnection(conn);
            RememberUser(conn);
            Logger.Info("[UserSessions] resumeSession -> BlazeId {0} '{1}' resumed", id, u.Name);
            return req.MakeResponse(Array.Empty<byte>());
        }
        Logger.Info("[UserSessions] resumeSession with an unknown session key (server restarted?) -> error 0x{0:X4}; the client should log in again",
            ResumeSessionNotFoundError);
        return req.MakeResponse(Array.Empty<byte>(), error: ResumeSessionNotFoundError);
    }

    private static KnownUser RememberUser(BlazeConnection conn)
    {
        var u = KnownUsers.GetOrAdd(conn.BlazeId, id => new KnownUser { BlazeId = id });
        u.Name = conn.PersonaName;
        u.ExternalId = conn.ExternalId;
        u.ExternalBlob = conn.ExternalBlob;
        u.LastIp = conn.RemoteEndPoint.Address.ToString();
        u.LastLogin = DateTimeOffset.Now;
        return u;
    }

    private static void RememberAddress(long blazeId, long exIp, long exPort, long inIp, long inPort, long dbps, long ubps)
    {
        var u = KnownUsers.GetOrAdd(blazeId, id => new KnownUser { BlazeId = id });
        u.ExIp = exIp; u.ExPort = exPort; u.InIp = inIp; u.InPort = inPort; u.Dbps = dbps; u.Ubps = ubps;
        u.HaveAddress = true;
    }

    /// <summary>Known user for a BlazeId, or a minimal stand-in.</summary>
    private static KnownUser UserFor(long blazeId, string name)
        => KnownUsers.TryGetValue(blazeId, out var u) ? u : new KnownUser { BlazeId = blazeId, Name = name };

    private static string NonEmpty(string? s, Func<string> make) => string.IsNullOrEmpty(s) ? make() : s;

    private static void WriteUserIdentification(TdfBuilder b, KnownUser u)
    {
        b.Int("AID", u.BlazeId)
         .Int("ALOC", 0x656E5553)   // 'enUS'
         .Blob("EXBB", u.ExternalBlob)
         .Int("EXID", (long)u.ExternalId)
         .Int("ID", u.BlazeId)
         .String("NAME", u.Name)
         .Int("ORIG", 0);
    }

    private static void WriteExtendedData(TdfBuilder b, KnownUser u)
    {
        if (u.HaveAddress)
            b.Union("ADDR", 0x02, a => a.Struct("VALU", v => v
                .Struct("EXIP", e => e.Int("IP", u.ExIp).Int("PORT", u.ExPort))
                .Struct("INIP", n => n.Int("IP", u.InIp).Int("PORT", u.InPort))));
        else
            b.Union("ADDR", 0x7F, _ => { });
        b.String("BPS", "rm-lan")
         .Struct("QDAT", q => q.Int("DBPS", u.Dbps).Int("NATT", 0).Int("UBPS", u.Ubps));
    }

    // lookupUser: request UserIdentification (ID / NAME / EXID / EXBB) -> UserData.
    private BlazePacket HandleLookupUser(BlazeConnection conn, BlazePacket req)
    {
        var f = TdfCodec.ReadRawFields(req.Payload);
        long id = Get(f, "ID")?.AsInt() ?? 0;
        string name = Get(f, "NAME")?.AsString() ?? "";
        ulong exid = (ulong)(Get(f, "EXID")?.AsInt() ?? 0);
        byte[] exbb = Get(f, "EXBB")?.AsBlob() ?? Array.Empty<byte>();
        string exbbName = exbb.Length >= 16 ? System.Text.Encoding.ASCII.GetString(exbb, 0, 16).TrimEnd('\0') : "";

        KnownUser? u = null;
        if (id != 0) KnownUsers.TryGetValue(id, out u);
        u ??= KnownUsers.Values.FirstOrDefault(x =>
            (exid != 0 && x.ExternalId == exid) ||
            (name.Length > 0 && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) ||
            (exbbName.Length > 0 && string.Equals(x.Name, exbbName, StringComparison.OrdinalIgnoreCase)));

        if (u == null)
        {
            // Unknown user: an error reply rather than an empty "success" that leaves the
            // client with a blank UserData.
            Logger.Warning("[UserSessions] lookupUser ID {0} NAME '{1}' EXID {2} EXBB '{3}' -> not found (error reply)", id, name, exid, exbbName);
            return req.MakeResponse(Array.Empty<byte>(), error: 0x0001);
        }

        bool online = ConnectionsByBlazeId.ContainsKey(u.BlazeId);
        var resp = new TdfBuilder()
            .Struct("EDAT", e => WriteExtendedData(e, u))
            .Int("FLGS", online ? 1 : 0)
            .Struct("USER", x => WriteUserIdentification(x, u))
            .Build();
        Logger.Info("[UserSessions] lookupUser ID {0} NAME '{1}' EXID {2} -> BlazeId {3} '{4}' online={5}; reply hex {6}",
            id, name, exid, u.BlazeId, u.Name, online, Convert.ToHexString(resp));
        return req.MakeResponse(resp);
    }

    // AssociationLists getLists: GetListsRequest { ALST list<ListInfo>, MXRC, OFRC } ->
    // Lists { LMAP list<ListMembers{ INFO (echo), MEML [], OFRC 0, TOCT 0 }> }.
    private BlazePacket? HandleAssociationLists(BlazeConnection conn, BlazePacket req)
    {
        if (req.Command == AlUpdateListMembers) return HandleUpdateListMembers(req);
        if (req.Command != AlGetLists) return HandleUnknown(req);
        var f = TdfCodec.ReadRawFields(req.Payload);
        var infos = new List<byte[]>();
        var alst = Get(f, "ALST");
        if (alst != null && alst.Type == TdfCodec.TypeList && alst.Value.Length >= 2 && alst.Value[0] == TdfCodec.TypeStruct)
        {
            var v = alst.Value;
            int pos = 1;
            long n = TdfCodec.ReadVarIntPublic(v, ref pos);
            for (long i = 0; i < n; i++)
            {
                int start = pos;
                TdfCodec.SkipValue(v, ref pos, TdfCodec.TypeStruct, 0);
                infos.Add(v.AsSpan(start, pos - start - 1).ToArray());   // body without terminator
            }
        }
        var bodies = infos.Select(info => new TdfBuilder()
            .Raw("INFO", TdfCodec.TypeStruct, info.Concat(new byte[] { 0x00 }).ToArray())
            .ListStructs("MEML")
            .Int("OFRC", 0)
            .Int("TOCT", 0)
            .Build()).ToList();
        var resp = new TdfBuilder().ListRawStructs("LMAP", bodies).Build();
        Logger.Info("[AssociationLists] getLists ({0} lists requested) -> {0} empty lists; reply hex {1}",
            infos.Count, Convert.ToHexString(resp));
        return req.MakeResponse(resp);
    }
}
