// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;
using RestlessMoon.BlazeProtocol;
using RestlessMoon.Logging;

namespace RestlessMoon.Blaze.Server;

/// <summary>
/// GameManager (0x0004). Command and notification ids, enum values and every TDF
/// layout come from Fuse's EBOOT (docs/gamemanager_schema.md). Tags are written in
/// member-table order, which is ascending packed-tag order.
///
/// Host flow (BlazeSDK 3.19 GameManagerAPI): createGame -> CreateGameResponse{GID};
/// the createGameJob then waits for NotifyGameSetup (REAS = CREATE_GAME_SETUP_CONTEXT)
/// carrying ReplicatedGameData + the roster. The client compares the game's VSTR with
/// its own GameProtocolVersionString, runs preInitGameNetwork (needs a host:
/// THST/PHST), then finishes with "createGameJob: Game(..) created" and
/// SessionBlaze::CreateGameCallback.
/// </summary>
public sealed partial class BlazeDispatcher
{
    // ---- command ids (EBOOT FUN_009d2254) ----
    private const ushort GmCreateGame = 0x01, GmDestroyGame = 0x02, GmAdvanceGameState = 0x03,
        GmSetGameSettings = 0x04, GmSetPlayerCapacity = 0x05, GmSetPresenceMode = 0x06,
        GmSetGameAttributes = 0x07, GmSetPlayerAttributes = 0x08, GmJoinGame = 0x09,
        GmCmdRemovePlayer = 0x0B, GmStartMatchmaking = 0x0D, GmCancelMatchmaking = 0x0E,
        GmFinalizeGameCreation = 0x0F, GmMigrateGame = 0x17, GmUpdateGameHostMigrationStatus = 0x18,
        GmUpdateGameSession = 0x1A, GmUpdateMeshConnection = 0x1D;

    // ---- notification ids (EBOOT FUN_009d3010) ----
    private const ushort GmNotifyGameCreated = 0x0F, GmNotifyGameRemoved = 0x10, GmNotifyGameSetup = 0x14,
        GmNotifyPlayerJoining = 0x15, GmNotifyPlayerJoinCompleted = 0x1E, GmNotifyPlayerRemoved = 0x28,
        GmNotifyPlatformHostInitialized = 0x47, GmNotifyGameAttribChange = 0x50,
        GmNotifyPlayerAttribChange = 0x5A, GmNotifyGameStateChange = 0x64,
        GmNotifyGameSettingsChange = 0x6E, GmNotifyGamePlayerStateChange = 0x74,
        GmNotifyHostMigrationFinished = 0x3C, GmNotifyHostMigrationStart = 0x46;

    // ---- enums (EBOOT enum tables) ----
    // GameState: NEW_STATE 0, INITIALIZING 1, INACTIVE_VIRTUAL 2, PRE_GAME 130, IN_GAME 131,
    //            POST_GAME 4, MIGRATING 5, DESTRUCTING 6, RESETABLE 7, REPLAY_SETUP 8
    private const long GameStateInitializing = 1;
    // PlayerState: RESERVED 0, QUEUED 1, ACTIVE_CONNECTING 2, ACTIVE_MIGRATING 3,
    //              ACTIVE_CONNECTED 4, ACTIVE_KICK_PENDING 5
    private const long PlayerActiveConnecting = 2, PlayerActiveConnected = 4;
    // GameSetupContext.DCTX: CREATE_GAME_SETUP_CONTEXT 0, JOIN_GAME_SETUP_CONTEXT 1
    private const long SetupCreateGame = 0, SetupJoinGame = 1;
    // PlayerRemovedReason: ... GAME_DESTROYED 4, GAME_ENDED 5, PLAYER_LEFT 6 ...
    private const long RemovedPlayerConnLost = 1, RemovedGameDestroyed = 4;
    // GameDestructionReason: SYS_GAME_ENDING 0 ... HOST_LEAVING 3
    private const long DestroySysGameEnding = 0, DestroyHostLeaving = 3;
    private const long GameStateMigrating = 5;
    private const ushort GmNotifyAdminListChange = 0xCA;
    private const long AdminAdded = 0, AdminMigrated = 2;
    // HostMigrationType: TOPOLOGY_HOST_MIGRATION 0, PLATFORM_HOST_MIGRATION 1, TOPOLOGY_PLATFORM_HOST_MIGRATION 2
    private const long HostMigrationTopologyPlatform = 2;
    /// <summary>GameSettings bit for hostMigratable (BlazeSDK 3 order: bit 4).</summary>
    private const long HostMigratableSetting = 0x10;
    public static TimeSpan HostMigrationTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>State given to the host in the NotifyGameSetup roster. ACTIVE_CONNECTED
    /// is what reference servers send; ACTIVE_CONNECTING makes the client report in
    /// through updateMeshConnection (handled below either way).</summary>
    public static long HostInitialPlayerState { get; set; } = PlayerActiveConnected;

    private static readonly ConcurrentDictionary<ulong, GmGame> Games = new();
    private static long _nextGameId;
    private static readonly object GmLock = new();

    private sealed class GmPlayer
    {
        public long BlazeId;
        public string Name = "";
        public byte[]? PnetRaw;          // NetworkAddress union value bytes
        public long Slot;
        public long State;
        public long JoinTime;
        public List<(byte[] Key, byte[] Val)> Attrs = new();
    }

    private sealed class GmGame
    {
        public ulong Id;
        public long Host, HostSlot;
        public long PreMigrationState = GameStateInitializing;
        public CancellationTokenSource? MigrationCts;
        /// <summary>Migration parts the new host has reported done: bit 0 topology, bit 1 platform.</summary>
        public int MigrationReported;
        public string Name = "", Type = "", Url = "", Vstr = "", PlaygroupId = "";
        public string Uuid = Guid.NewGuid().ToString();
        public long Settings, State = GameStateInitializing, Ntop, Voip, Pres, Ignore, NoReset;
        public long Pmax, Qcap, Tcap;
        public List<long> Capacity = new();
        public byte[]? HnetRaw;          // list<NetworkAddress> value bytes, echoed exactly
        public byte[] Pgsr = Array.Empty<byte>();
        public uint Seed;
        public List<(byte[] Key, byte[] Val)> Attrs = new();
        public List<GmPlayer> Players = new();
        public DateTimeOffset Created = DateTimeOffset.Now;
    }

    // ------------------------------------------------------------------ dispatch

    private BlazePacket? HandleGameManager(BlazeConnection conn, BlazePacket req, List<BlazePacket> outbox)
    {
        Logger.Info("[GameManager] cmd 0x{0:X2} request hex ({1} bytes): {2}",
            req.Command, req.Payload.Length, Convert.ToHexString(req.Payload));
        var f = TdfCodec.ReadRawFields(req.Payload);
        long me = ResolveBlazeId(conn);

        BlazePacket? resp = req.Command switch
        {
            GmCreateGame => GmHandleCreateGame(conn, req, f, me, outbox),
            GmJoinGame => GmHandleJoinGame(conn, req, f, me, outbox),
            GmDestroyGame => GmHandleDestroyGame(conn, req, f, outbox),
            GmCmdRemovePlayer => GmHandleRemovePlayer(conn, req, f, me, outbox),
            GmAdvanceGameState => GmHandleAdvanceGameState(conn, req, f, outbox),
            GmSetGameSettings => GmHandleSetGameSettings(conn, req, f, outbox),
            GmSetGameAttributes => GmHandleSetGameAttributes(conn, req, f, outbox),
            GmSetPlayerAttributes => GmHandleSetPlayerAttributes(conn, req, f, me, outbox),
            GmUpdateMeshConnection => GmHandleUpdateMeshConnection(conn, req, f, me, outbox),
            GmUpdateGameHostMigrationStatus => GmHandleMigrationStatus(conn, req, f, me, outbox),
            GmMigrateGame => GmHandleMigrateGame(conn, req, f, me, outbox),
            GmFinalizeGameCreation => GmHandleFinalize(req, f),
            GmUpdateGameSession => GmHandleFinalize(req, f),
            _ => null
        };
        if (resp == null)
        {
            Logger.Warning("[GameManager] unhandled cmd 0x{0:X2} (fields: {1}); answering empty-success",
                req.Command, string.Join(",", f.Select(x => x.Tag)));
            resp = req.MakeResponse(Array.Empty<byte>());
        }

        Logger.Info("[GameManager] cmd 0x{0:X2} reply hex ({1} bytes): {2}",
            req.Command, resp.Payload.Length, Convert.ToHexString(resp.Payload));
        foreach (var n in outbox.Where(p => p.Component == BlazeComponents.GameManager))
            Logger.Info("[GameManager]   + notification 0x{0:X2} to caller hex ({1} bytes): {2}",
                n.Command, n.Payload.Length, Convert.ToHexString(n.Payload));
        return resp;
    }

    // createGame: CreateGameRequest -> CreateGameResponse { GID }, then NotifyGameSetup.
    private BlazePacket GmHandleCreateGame(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        var g = new GmGame
        {
            Id = (ulong)Interlocked.Increment(ref _nextGameId),
            Host = me,
            Name = Get(f, "GNAM")?.AsString() ?? "",
            Type = Get(f, "GTYP")?.AsString() ?? "",
            Url = Get(f, "GURL")?.AsString() ?? "",
            Vstr = Get(f, "VSTR")?.AsString() ?? "",
            PlaygroupId = Get(f, "PGID")?.AsString() ?? "",
            Settings = Get(f, "GSET")?.AsInt() ?? 0,
            Ntop = Get(f, "NTOP")?.AsInt() ?? 0,
            Voip = Get(f, "VOIP")?.AsInt() ?? 0,
            Pres = Get(f, "PRES")?.AsInt() ?? 1,
            Ignore = Get(f, "IGNO")?.AsInt() ?? 0,
            NoReset = Get(f, "NRES")?.AsInt() ?? 0,
            Pmax = Get(f, "PMAX")?.AsInt() ?? 4,
            Qcap = Get(f, "QCAP")?.AsInt() ?? 0,
            Tcap = Get(f, "TCAP")?.AsInt() ?? 0,
            Capacity = Get(f, "PCAP")?.AsIntList() ?? new(),
            HnetRaw = Get(f, "HNET") is { Type: TdfCodec.TypeList } h ? h.Value : null,
            Pgsr = Get(f, "PGSC")?.AsBlob() ?? Array.Empty<byte>(),
            Attrs = Get(f, "ATTR")?.AsRawStringMap() ?? new(),
            Seed = (uint)Random.Shared.Next(),
        };
        if (g.Capacity.Count == 0) g.Capacity = new List<long> { g.Pmax, 0 };
        g.Players.Add(new GmPlayer
        {
            BlazeId = me,
            Name = conn.PersonaName,
            PnetRaw = FirstAddressAsUnion(g.HnetRaw),
            Slot = 0,
            State = HostInitialPlayerState,
            JoinTime = NowMicros(),
        });
        lock (GmLock) Games[g.Id] = g;

        var resp = req.MakeResponse(new TdfBuilder().Int("GID", (long)g.Id).Build());
        outbox.Add(BlazePacket.Notification(BlazeComponents.GameManager, GmNotifyGameSetup,
            BuildNotifyGameSetup(g, SetupCreateGame)));
        Logger.Info("[GameManager] createGame '{0}' -> GID {1} host {2} NTOP {3} VOIP {4} PMAX {5} VSTR '{6}' PGID '{7}' attrs: {8}; reply + NotifyGameSetup (host STAT {9})",
            g.Name, g.Id, me, g.Ntop, g.Voip, g.Pmax, g.Vstr, g.PlaygroupId, FormatAttrs(g.Attrs), HostInitialPlayerState);
        return resp;
    }

    // joinGame: JoinGameRequest { ..., GID, PNET, USER ... } -> JoinGameResponse { GID, JGS }.
    private BlazePacket GmHandleJoinGame(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        ulong gid = (ulong)(Get(f, "GID")?.AsInt() ?? 0);
        if (!Games.TryGetValue(gid, out var g))
        {
            Logger.Warning("[GameManager] joinGame GID {0} not found; answering empty-success (stub)", gid);
            return req.MakeResponse(Array.Empty<byte>());
        }
        GmPlayer p;
        List<BlazeConnection> others;
        lock (GmLock)
        {
            p = g.Players.FirstOrDefault(x => x.BlazeId == me) ?? new GmPlayer();
            if (p.BlazeId == 0)
            {
                long slot = 0;
                while (g.Players.Any(x => x.Slot == slot)) slot++;
                p.BlazeId = me;
                p.Name = conn.PersonaName;
                p.PnetRaw = Get(f, "PNET") is { Type: TdfCodec.TypeUnion } u ? u.Value : null;
                p.Slot = slot;
                p.State = PlayerActiveConnecting;
                p.JoinTime = NowMicros();
                p.Attrs = Get(f, "ATTR")?.AsRawStringMap() ?? new();
                g.Players.Add(p);
            }
            others = g.Players.Where(x => x.BlazeId != me)
                .Select(x => ConnectionsByBlazeId.TryGetValue(x.BlazeId, out var c) ? c : null)
                .Where(c => c != null).Cast<BlazeConnection>().ToList();
        }
        var resp = req.MakeResponse(new TdfBuilder().Int("GID", (long)g.Id).Int("JGS", 0 /* JOINED_GAME */).Build());
        outbox.Add(BlazePacket.Notification(BlazeComponents.GameManager, GmNotifyGameSetup, BuildNotifyGameSetup(g, SetupJoinGame)));
        byte[] joining;
        lock (GmLock) joining = new TdfBuilder().Int("GID", (long)g.Id).Struct("PDAT", b => WriteGamePlayer(b, g, p)).Build();
        Push(others, BlazePacket.Notification(BlazeComponents.GameManager, GmNotifyPlayerJoining, joining));
        Logger.Info("[GameManager] joinGame GID {0}: BlazeId {1} slot {2}; NotifyGameSetup to joiner, NotifyPlayerJoining -> {3}",
            g.Id, me, p.Slot, others.Count);
        return resp;
    }

    // destroyGame: DestroyGameRequest { GID, REAS } -> DestroyGameResponse { GID } + NotifyGameRemoved
    private BlazePacket GmHandleDestroyGame(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, List<BlazePacket> outbox)
    {
        long gid = Get(f, "GID")?.AsInt() ?? 0;
        long reas = Get(f, "REAS")?.AsInt() ?? 0;
        if (Games.TryGetValue((ulong)gid, out var g)) GmDestroy(g, reas, conn, outbox);
        else Logger.Warning("[GameManager] destroyGame GID {0} not found", gid);
        return req.MakeResponse(new TdfBuilder().Int("GID", gid).Build());
    }

    // removePlayer: RemovePlayerRequest { BTPL, CNTX, GID, PID, REAS, SCTX } -> NotifyPlayerRemoved
    private BlazePacket GmHandleRemovePlayer(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        ulong gid = (ulong)(Get(f, "GID")?.AsInt() ?? 0);
        long pid = Get(f, "PID")?.AsInt() ?? me;
        long reas = Get(f, "REAS")?.AsInt() ?? 6;
        long cntx = Get(f, "CNTX")?.AsInt() ?? 0;
        if (Games.TryGetValue(gid, out var g)) GmRemovePlayer(g, pid, reas, cntx, conn, outbox);
        else Logger.Warning("[GameManager] removePlayer GID {0} not found", gid);
        return req.MakeResponse(Array.Empty<byte>());
    }

    // advanceGameState: { GID, GSTA } -> NotifyGameStateChange { GID, GSTA }
    private BlazePacket GmHandleAdvanceGameState(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, List<BlazePacket> outbox)
    {
        long gid = Get(f, "GID")?.AsInt() ?? 0;
        long gsta = Get(f, "GSTA")?.AsInt() ?? 0;
        if (Games.TryGetValue((ulong)gid, out var g))
        {
            lock (GmLock) g.State = gsta;
            GmNotifyAll(g, conn, outbox, GmNotifyGameStateChange, new TdfBuilder().Int("GID", gid).Int("GSTA", gsta).Build());
        }
        Logger.Info("[GameManager] advanceGameState GID {0} -> {1} ({2})", gid, gsta, GameStateName(gsta));
        return req.MakeResponse(Array.Empty<byte>());
    }

    // setGameSettings: { GID, GSET } -> NotifyGameSettingsChange { ATTR (the bitfield), GID }
    private BlazePacket GmHandleSetGameSettings(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, List<BlazePacket> outbox)
    {
        long gid = Get(f, "GID")?.AsInt() ?? 0;
        long gset = Get(f, "GSET")?.AsInt() ?? 0;
        if (Games.TryGetValue((ulong)gid, out var g))
        {
            lock (GmLock) g.Settings = gset;
            GmNotifyAll(g, conn, outbox, GmNotifyGameSettingsChange, new TdfBuilder().Int("ATTR", gset).Int("GID", gid).Build());
        }
        Logger.Info("[GameManager] setGameSettings GID {0} GSET 0x{1:X}", gid, gset);
        return req.MakeResponse(Array.Empty<byte>());
    }

    // setGameAttributes: { ATTR, GID } -> NotifyGameAttribChange { ATTR, GID }
    private BlazePacket GmHandleSetGameAttributes(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, List<BlazePacket> outbox)
    {
        long gid = Get(f, "GID")?.AsInt() ?? 0;
        var attrs = Get(f, "ATTR")?.AsRawStringMap() ?? new();
        if (Games.TryGetValue((ulong)gid, out var g))
        {
            lock (GmLock) g.Attrs = MergeAttrs(g.Attrs, attrs);
            GmNotifyAll(g, conn, outbox, GmNotifyGameAttribChange, new TdfBuilder().MapRawStrings("ATTR", attrs).Int("GID", gid).Build());
        }
        Logger.Info("[GameManager] setGameAttributes GID {0}: {1}", gid, FormatAttrs(attrs));
        return req.MakeResponse(Array.Empty<byte>());
    }

    // setPlayerAttributes: { ATTR, GID, PID } -> NotifyPlayerAttribChange { ATTR, GID, PID }
    private BlazePacket GmHandleSetPlayerAttributes(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        long gid = Get(f, "GID")?.AsInt() ?? 0;
        long pid = Get(f, "PID")?.AsInt() ?? 0;
        if (pid == 0) pid = me;
        var attrs = Get(f, "ATTR")?.AsRawStringMap() ?? new();
        if (Games.TryGetValue((ulong)gid, out var g))
        {
            lock (GmLock)
            {
                var p = g.Players.FirstOrDefault(x => x.BlazeId == pid);
                if (p != null) p.Attrs = MergeAttrs(p.Attrs, attrs);
            }
            GmNotifyAll(g, conn, outbox, GmNotifyPlayerAttribChange,
                new TdfBuilder().MapRawStrings("ATTR", attrs).Int("GID", gid).Int("PID", pid).Build());
        }
        Logger.Info("[GameManager] setPlayerAttributes GID {0} PID {1}: {2}", gid, pid, FormatAttrs(attrs));
        return req.MakeResponse(Array.Empty<byte>());
    }

    // updateMeshConnection: { GID, TARG list<PlayerConnectionStatus{FLGS,PID,STAT}> }.
    // The sender is now connected to the mesh: mark it ACTIVE_CONNECTED and tell everyone
    // (NotifyGamePlayerStateChange + NotifyPlayerJoinCompleted).
    private BlazePacket GmHandleUpdateMeshConnection(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        long gid = Get(f, "GID")?.AsInt() ?? 0;
        var targ = Get(f, "TARG");
        var statuses = new List<string>();
        if (targ != null && targ.Type == TdfCodec.TypeList && targ.Value.Length > 1 && targ.Value[0] == TdfCodec.TypeStruct)
        {
            // re-read each PlayerConnectionStatus struct
            var wrapped = new TdfBuilder().Raw("X", TdfCodec.TypeList, targ.Value).Build();
            statuses.Add(TdfCodec.Describe(wrapped).Replace(Environment.NewLine, " "));
        }
        bool changed = false;
        if (Games.TryGetValue((ulong)gid, out var g))
        {
            lock (GmLock)
            {
                var p = g.Players.FirstOrDefault(x => x.BlazeId == me);
                if (p != null && p.State != PlayerActiveConnected) { p.State = PlayerActiveConnected; changed = true; }
            }
            if (changed)
            {
                GmNotifyAll(g, conn, outbox, GmNotifyGamePlayerStateChange,
                    new TdfBuilder().Int("GID", gid).Int("PID", me).Int("STAT", PlayerActiveConnected).Build());
                GmNotifyAll(g, conn, outbox, GmNotifyPlayerJoinCompleted,
                    new TdfBuilder().Int("GID", gid).Int("PID", me).Build());
            }
        }
        Logger.Info("[GameManager] updateMeshConnection GID {0} from {1}: {2}{3}", gid, me,
            string.Join(" ", statuses), changed ? " -> ACTIVE_CONNECTED, NotifyPlayerJoinCompleted" : "");
        return req.MakeResponse(Array.Empty<byte>());
    }

    // finalizeGameCreation / updateGameSession: request type not named; store XNNC/XSES if
    // present, reply empty.
    private BlazePacket GmHandleFinalize(BlazePacket req, List<TdfRawField> f)
    {
        long gid = Get(f, "GID")?.AsInt() ?? 0;
        Logger.Info("[GameManager] cmd 0x{0:X2} ({1}) GID {2} fields [{3}] -> empty-success",
            req.Command, req.Command == GmFinalizeGameCreation ? "finalizeGameCreation" : "updateGameSession",
            gid, string.Join(",", f.Select(x => x.Tag)));
        return req.MakeResponse(Array.Empty<byte>());
    }

    // ---- lifecycle helpers ----

    /// <summary>Removes a whole game. Every remaining player first gets its own
    /// NotifyPlayerRemoved (REAS GAME_DESTROYED) so the client runs its normal
    /// "removed from game" path, then NotifyGameRemoved goes to all of them.</summary>
    private void GmDestroy(GmGame g, long reason, BlazeConnection? caller, List<BlazePacket>? outbox, long skipPlayer = 0)
    {
        List<long> ids;
        lock (GmLock)
        {
            Games.TryRemove(g.Id, out _);
            g.MigrationCts?.Cancel();
            ids = g.Players.Select(p => p.BlazeId).Where(id => id != skipPlayer).ToList();
        }
        foreach (var id in ids)
            GmNotifyAll(g, caller, outbox, GmNotifyPlayerRemoved,
                new TdfBuilder().Int("CNTX", 0).Int("GID", (long)g.Id).Int("PID", id).Int("REAS", RemovedGameDestroyed).Build());
        GmNotifyAll(g, caller, outbox, GmNotifyGameRemoved, new TdfBuilder().Int("GID", (long)g.Id).Int("REAS", reason).Build());
        lock (GmLock) g.Players.Clear();
        Logger.Info("[GameManager] game {0} destroyed (REAS {1}); NotifyPlayerRemoved(GAME_DESTROYED) for [{2}] + NotifyGameRemoved",
            g.Id, reason, string.Join(",", ids));
    }

    private static bool GmIsMigratable(GmGame g)
        => (g.Settings & HostMigratableSetting) != 0 && g.Ntop != 1 /* CLIENT_SERVER_DEDICATED */;

    private void GmRemovePlayer(GmGame g, long pid, long reason, long cntx, BlazeConnection? caller, List<BlazePacket>? outbox)
    {
        bool host, alone;
        GmPlayer? next = null;
        lock (GmLock)
        {
            if (!g.Players.Any(x => x.BlazeId == pid)) return;
            host = g.Host == pid;
            var others = g.Players.Where(x => x.BlazeId != pid).OrderBy(x => x.Slot).ToList();
            alone = others.Count == 0;
            next = others.FirstOrDefault();
        }
        var removed = new TdfBuilder().Int("CNTX", cntx).Int("GID", (long)g.Id).Int("PID", pid).Int("REAS", reason).Build();

        if (alone)
        {
            // Last player out: tell them, then the game is gone.
            GmNotifyAll(g, caller, outbox, GmNotifyPlayerRemoved, removed);
            lock (GmLock) g.Players.RemoveAll(x => x.BlazeId == pid);
            Logger.Info("[GameManager] player {0} (last) removed from game {1} (REAS {2})", pid, g.Id, reason);
            GmDestroy(g, host ? DestroyHostLeaving : DestroySysGameEnding, caller, outbox);
            return;
        }

        if (host && GmIsMigratable(g))
        {
            // Announce the migration to everyone who stays, then remove the old host.
            GmStartMigration(g, next!, caller, outbox, notifyOldHost: false);
            GmNotifyAll(g, caller, outbox, GmNotifyPlayerRemoved, removed);
            lock (GmLock) g.Players.RemoveAll(x => x.BlazeId == pid);
            Logger.Info("[GameManager] host {0} removed from game {1} (REAS {2}); migrating to {3}", pid, g.Id, reason, next!.BlazeId);
            return;
        }

        // Non-host leaving (game continues), or host leaving a non-migratable game.
        GmNotifyAll(g, caller, outbox, GmNotifyPlayerRemoved, removed);
        lock (GmLock) g.Players.RemoveAll(x => x.BlazeId == pid);
        Logger.Info("[GameManager] player {0} removed from game {1} (REAS {2}){3}", pid, g.Id, reason,
            host ? "; host left a non-migratable game -> destroying" : "");
        if (host) GmDestroy(g, DestroyHostLeaving, caller, outbox);
    }

    /// <summary>Starts a host migration to <paramref name="next"/>: game state -> MIGRATING
    /// (the prior state is restored when the new host reports in), THST/PHST/ADMN -> new
    /// host, NotifyHostMigrationStart to every player still in the game.</summary>
    private void GmStartMigration(GmGame g, GmPlayer next, BlazeConnection? caller, List<BlazePacket>? outbox, bool notifyOldHost)
    {
        long oldHost;
        CancellationTokenSource cts;
        lock (GmLock)
        {
            oldHost = g.Host;
            if (g.State != GameStateMigrating) g.PreMigrationState = g.State;
            g.State = GameStateMigrating;
            g.Host = next.BlazeId;
            g.HostSlot = next.Slot;
            // HNET (the host's address, sent in NotifyGameSetup to later joiners) must follow
            // the host too, or a joiner connects to the departed host (seen 2026-12-04: the old
            // host rejoined, got its own address as host, and timed out after 45 s).
            g.HnetRaw = UnionAsHnetList(next.PnetRaw) ?? g.HnetRaw;
            g.MigrationCts?.Cancel();
            g.MigrationCts = cts = new CancellationTokenSource();
            g.MigrationReported = 0;
        }
        var start = new TdfBuilder()
            .Int("GID", (long)g.Id)
            .Int("HOST", next.BlazeId)
            .Int("PMIG", HostMigrationTopologyPlatform)
            .Int("SLOT", next.Slot)
            .Build();
        // NotifyHostMigrationStart goes to the players who stay (not to a departing host).
        GmNotifyAll(g, caller, outbox, GmNotifyHostMigrationStart, start, skip: notifyOldHost ? 0 : oldHost);

        // Admin follows the host. Fuse's SessionBlaze, once Blaze reports the migration
        // finished, only resumes play when the new host is in the game's admin list
        // (otherwise it logs "Waiting for admin change to host." and the client sits on
        // "The host has stopped responding" - seen 2026-12-04). So announce it:
        // NotifyAdminListChange (0xCA) { ALST admin, GID, OPER, UID updater }.
        // OPER: GM_ADMIN_ADDED 0, GM_ADMIN_REMOVED 1, GM_ADMIN_MIGRATED 2.
        GmNotifyAll(g, caller, outbox, GmNotifyAdminListChange, new TdfBuilder()
            .Int("ALST", next.BlazeId).Int("GID", (long)g.Id).Int("OPER", AdminMigrated).Int("UID", oldHost).Build(),
            skip: notifyOldHost ? 0 : oldHost);
        GmNotifyAll(g, caller, outbox, GmNotifyAdminListChange, new TdfBuilder()
            .Int("ALST", next.BlazeId).Int("GID", (long)g.Id).Int("OPER", AdminAdded).Int("UID", next.BlazeId).Build(),
            skip: notifyOldHost ? 0 : oldHost);
        Logger.Info("[GameManager] game {0}: host migration {1} -> {2} (slot {3}), PMIG {4}, prior state {5}; waiting up to {6}s for updateGameHostMigrationStatus",
            g.Id, oldHost, next.BlazeId, next.Slot, HostMigrationTopologyPlatform, GameStateName(g.PreMigrationState), HostMigrationTimeout.TotalSeconds);

        _ = Task.Run(async () =>
        {
            try { await Task.Delay(HostMigrationTimeout, cts.Token); }
            catch (OperationCanceledException) { return; }
            bool still;
            lock (GmLock) still = Games.ContainsKey(g.Id) && g.State == GameStateMigrating && g.MigrationCts == cts;
            if (!still) return;
            Logger.Warning("[GameManager] game {0}: host migration to {1} timed out -> destroying", g.Id, next.BlazeId);
            GmDestroy(g, DestroyHostLeaving, caller: null, outbox: null);
        });
    }

    /// <summary>The new host finished taking over: restore the prior state, then
    /// NotifyHostMigrationFinished (+ NotifyGameStateChange back to the prior state).</summary>
    private void GmFinishMigration(GmGame g, BlazeConnection? caller, List<BlazePacket>? outbox)
    {
        long restored;
        lock (GmLock)
        {
            if (g.State != GameStateMigrating) return;
            g.MigrationCts?.Cancel();
            g.MigrationCts = null;
            restored = g.PreMigrationState;
            g.State = restored;
        }
        GmNotifyAll(g, caller, outbox, GmNotifyHostMigrationFinished, new TdfBuilder().Int("GID", (long)g.Id).Build());
        GmNotifyAll(g, caller, outbox, GmNotifyGameStateChange, new TdfBuilder().Int("GID", (long)g.Id).Int("GSTA", restored).Build());
        Logger.Info("[GameManager] game {0}: host migration finished, host {1}, state restored to {2}", g.Id, g.Host, GameStateName(restored));
    }

    // updateGameHostMigrationStatus (0x18): { GID, MTYP HostMigrationType }
    private BlazePacket GmHandleMigrationStatus(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        ulong gid = (ulong)(Get(f, "GID")?.AsInt() ?? 0);
        long mtyp = Get(f, "MTYP")?.AsInt() ?? 0;
        if (Games.TryGetValue(gid, out var g))
        {
            // PMIG TOPOLOGY_PLATFORM: Fuse reports each part separately (MTYP 1 platform, then
            // MTYP 0 topology, seen 2026-12-04). Finish only once both parts are in.
            int done;
            lock (GmLock)
            {
                g.MigrationReported |= mtyp switch { 0 => 1, 1 => 2, _ => 3 };
                done = g.MigrationReported;
            }
            Logger.Info("[GameManager] updateGameHostMigrationStatus GID {0} MTYP {1} from {2}; parts done: topology={3} platform={4}",
                gid, mtyp, me, (done & 1) != 0, (done & 2) != 0);
            if (done == 3) GmFinishMigration(g, conn, outbox);
        }
        else Logger.Info("[GameManager] updateGameHostMigrationStatus GID {0} MTYP {1} from {2}: no such game", gid, mtyp, me);
        return req.MakeResponse(Array.Empty<byte>());
    }

    // migrateGame (0x17): { GID, HOST } -> migrate to the requested player (old host stays).
    private BlazePacket GmHandleMigrateGame(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        ulong gid = (ulong)(Get(f, "GID")?.AsInt() ?? 0);
        long host = Get(f, "HOST")?.AsInt() ?? 0;
        if (Games.TryGetValue(gid, out var g))
        {
            GmPlayer? next;
            lock (GmLock) next = g.Players.FirstOrDefault(x => x.BlazeId == host && x.BlazeId != g.Host)
                              ?? g.Players.Where(x => x.BlazeId != g.Host).OrderBy(x => x.Slot).FirstOrDefault();
            if (next != null) GmStartMigration(g, next, conn, outbox, notifyOldHost: true);
            else Logger.Warning("[GameManager] migrateGame GID {0} HOST {1}: no other player to migrate to", gid, host);
        }
        Logger.Info("[GameManager] migrateGame GID {0} HOST {1} from {2}", gid, host, me);
        return req.MakeResponse(Array.Empty<byte>());
    }

    /// <summary>Connection-loss cleanup for GameManager (called from OnDisconnected).</summary>
    private void GmOnDisconnected(BlazeConnection conn)
    {
        List<GmGame> mine;
        lock (GmLock) mine = Games.Values.Where(x => x.Players.Any(p => p.BlazeId == conn.BlazeId)).ToList();
        foreach (var g in mine) GmRemovePlayer(g, conn.BlazeId, RemovedPlayerConnLost, 0, conn, outbox: null);
    }

    private void GmNotifyAll(GmGame g, BlazeConnection? caller, List<BlazePacket>? outbox, ushort command, byte[] tdf, long skip = 0)
    {
        List<long> ids;
        lock (GmLock) ids = g.Players.Select(x => x.BlazeId).Where(id => id != skip).ToList();
        var targets = new List<BlazeConnection>();
        foreach (var id in ids)
        {
            if (caller != null && id == caller.BlazeId)
            {
                outbox?.Add(BlazePacket.Notification(BlazeComponents.GameManager, command, tdf));
                continue;
            }
            if (ConnectionsByBlazeId.TryGetValue(id, out var c)) targets.Add(c);
        }
        Push(targets, BlazePacket.Notification(BlazeComponents.GameManager, command, tdf));
    }

    // ---- TDF writers ----

    // NotifyGameSetup { GAME ReplicatedGameData, PROS list<ReplicatedGamePlayer>, QUEU list, REAS union }
    private static byte[] BuildNotifyGameSetup(GmGame g, long setupContext)
    {
        lock (GmLock)
        {
            var roster = g.Players.OrderBy(p => p.Slot)
                .Select(p => (Action<TdfBuilder>)(b => WriteGamePlayer(b, g, p))).ToArray();
            return new TdfBuilder()
                .Struct("GAME", b => WriteReplicatedGameData(b, g))
                .ListStructs("PROS", roster)
                .ListStructs("QUEU")
                // GameSetupReason union, member 0 = DatalessSetupContext { DCTX }
                .Union("REAS", 0x00, u => u.Struct("VALU", v => v.Int("DCTX", setupContext)))
                .Build();
        }
    }

    // ReplicatedGameData (member-table order). Fields whose map key/value types are not
    // known (CRIT, MATR) and TIDS are omitted; the client keeps its defaults.
    private static void WriteReplicatedGameData(TdfBuilder b, GmGame g)
    {
        b.ListInts("ADMN", new long[] { g.Host })
         .MapRawStrings("ATTR", g.Attrs)
         .ListInts("CAP", g.Capacity)
         .Int("GID", (long)g.Id)
         .String("GNAM", g.Name)
         .Int("GPVH", 0)
         .Int("GSET", g.Settings)
         .Int("GSID", (long)g.Id)
         .Int("GSTA", g.State)
         .String("GTYP", g.Type)
         .String("GURL", g.Url);
        if (g.HnetRaw != null) b.Raw("HNET", TdfCodec.TypeList, g.HnetRaw);
        else b.Raw("HNET", TdfCodec.TypeList, new byte[] { TdfCodec.TypeStruct, 0x00 });
        b.Int("HSES", g.Host)
         .Int("IGNO", g.Ignore)
         .Int("MCAP", g.Pmax)
         .Struct("NQOS", q => q.Int("DBPS", 0).Int("NATT", 0).Int("UBPS", 0))
         .Int("NRES", g.NoReset)
         .Int("NTOP", g.Ntop)
         .String("PGID", g.PlaygroupId)
         .Blob("PGSR", g.Pgsr)
         .Struct("PHST", h => h.Int("HPID", g.Host).Int("HSLT", g.HostSlot))
         .Int("PRES", g.Pres)
         .String("PSAS", "rm-lan")
         .Int("QCAP", g.Qcap)
         .Int("SEED", g.Seed)
         .Int("TCAP", g.Tcap)
         .Struct("THST", h => h.Int("HPID", g.Host).Int("HSLT", g.HostSlot))
         .String("UUID", g.Uuid)
         .Int("VOIP", g.Voip)
         .String("VSTR", g.Vstr)
         .Blob("XNNC", Array.Empty<byte>())
         .Blob("XSES", Array.Empty<byte>());
    }

    // ReplicatedGamePlayer: BLOB EXID GID LOC NAME PATT PID PNET SID SLOT STAT TIDX TIME UGID UID
    private static void WriteGamePlayer(TdfBuilder b, GmGame g, GmPlayer p)
    {
        b.Blob("BLOB", Array.Empty<byte>())
         .Int("EXID", (long)UserFor(p.BlazeId, p.Name).ExternalId)
         .Int("GID", (long)g.Id)
         .Int("LOC", 0x656E5553)              // 'enUS'
         .String("NAME", p.Name)
         .MapRawStrings("PATT", p.Attrs)
         .Int("PID", p.BlazeId);
        if (p.PnetRaw != null) b.Raw("PNET", TdfCodec.TypeUnion, p.PnetRaw);
        else b.Union("PNET", 0x7F, _ => { });
        b.Int("SID", p.Slot)
         .Int("SLOT", 0)                      // SLOT_PUBLIC
         .Int("STAT", p.State)
         .Int("TIDX", 0xFFFF)
         .Int("TIME", p.JoinTime)
         .ObjId("UGID", 0, 0, 0)
         .Int("UID", p.BlazeId);
    }

    /// <summary>
    /// The client sends HNET as list&lt;NetworkAddress&gt; where each element is the
    /// union's active-member byte followed by that member's struct body (no member
    /// tag). A standalone union field (PNET) carries the member tag, so rebuild it as
    /// [active][VALU struct header][body].
    /// </summary>
    private static byte[]? FirstAddressAsUnion(byte[]? hnetList)
    {
        if (hnetList == null || hnetList.Length < 4 || hnetList[0] != TdfCodec.TypeStruct || hnetList[1] == 0) return null;
        int pos = 2;                      // [elemType][count(1 byte for <64)]
        byte active = hnetList[pos++];
        if (active == 0x7F) return new byte[] { 0x7F };
        int start = pos;
        // find the end of the struct body by walking fields to its 0x00 terminator
        try
        {
            var tmp = hnetList;
            int p2 = start;
            TdfCodec.SkipValue(tmp, ref p2, TdfCodec.TypeStruct, 0);
            var body = hnetList.AsSpan(start, p2 - start).ToArray();   // includes terminator
            Span<byte> tag = stackalloc byte[3];
            TdfCodec.EncodeTag("VALU", tag);
            var r = new List<byte> { active, tag[0], tag[1], tag[2], TdfCodec.TypeStruct };
            r.AddRange(body);
            return r.ToArray();
        }
        catch { return null; }
    }

    /// <summary>Inverse of <see cref="FirstAddressAsUnion"/>: PNET union
    /// [active][VALU tag][struct type][body] -> HNET list [struct type][1][active][body].</summary>
    private static byte[]? UnionAsHnetList(byte[]? pnet)
    {
        if (pnet == null || pnet.Length == 0) return null;
        if (pnet[0] == 0x7F) return new byte[] { TdfCodec.TypeStruct, 1, 0x7F };
        if (pnet.Length < 6 || pnet[4] != TdfCodec.TypeStruct) return null;
        var r = new byte[3 + pnet.Length - 5];
        r[0] = TdfCodec.TypeStruct; r[1] = 1; r[2] = pnet[0];
        pnet.AsSpan(5).CopyTo(r.AsSpan(3));
        return r;
    }

    private static long NowMicros() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;

    private static string GameStateName(long s) => s switch
    {
        0 => "NEW_STATE", 1 => "INITIALIZING", 2 => "INACTIVE_VIRTUAL", 130 => "PRE_GAME", 131 => "IN_GAME",
        4 => "POST_GAME", 5 => "MIGRATING", 6 => "DESTRUCTING", 7 => "RESETABLE", 8 => "REPLAY_SETUP", _ => "?"
    };
}
