// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;
using RestlessMoon.BlazeProtocol;
using RestlessMoon.Logging;

namespace RestlessMoon.Blaze.Server;

/// <summary>
/// GameManager matchmaking (quick match): startMatchmaking 0x0D / cancelMatchmaking 0x0E.
///
/// What Fuse sends (captured from a PS3 on 2026-12-08; built in SessionBlaze::FinishMatchmaking):
/// MODE 1 (find only: the create-game fields NTOP / PMAX / VOIP / GNAM are left empty), DUR 20000,
/// GVER (the game protocol version), CRIT rules typeRule / numPlayersRule / playerPrefRule /
/// levelCampaignRandomRule (threshold "quickMatch"), SIZE PMIN 2 PCAP 4, and the player's
/// PNET / PATT. So quick match only looks for a game; a player who finds none hosts one
/// through createGame, and later searchers join it.
///
/// Fuse's games all carry the same GameSettings (0x11C, seen live 2026-12-08 for both a
/// friends lobby and a host after a failed quick match), so openToMatchmaking can't tell a
/// public game apart. The game attributes the rules name can: typeRule checks game_type and
/// playerPrefRule checks player_pref (a searcher asks for "0"). levelCampaignRandomRule is
/// only logged; Fuse sends every level (0-5) for it.
///
/// Layouts (EBOOT member tables):
///   StartMatchmakingResponse { MSID u64 }
///   CancelMatchmakingRequest { MSID u64 }
///   NotifyMatchmakingFailed (0x0A) { MAXF u32, MSID u64, RSLT MatchmakingResult, USID BlazeId }
///   GameSetupReason member 3 = MatchmakingSetupContext { FIT u32, MAXF u32, MSID u64, RSLT, USID }
///   MatchmakingResult: SUCCESS_CREATED_GAME 0, SUCCESS_JOINED_NEW_GAME 1,
///     SUCCESS_JOINED_EXISTING_GAME 2, SESSION_TIMED_OUT 3, SESSION_CANCELED 4,
///     SESSION_TERMINATED 5, SESSION_ERROR_GAME_SETUP_FAILED 6
/// SessionBlaze::onMatchmakingSessionFinished treats results 0-2 alike (it attaches to the game
/// it was given) and 3-6 as "no game".
///
/// Server policy:
///  1. A game fits (same version, a free slot, its attributes pass the rules): join it now.
///  2. Otherwise the search waits up to DUR for one to appear (a host's createGame).
///  3. A second searcher arriving while another waits: the one who has waited longest gets
///     SESSION_TIMED_OUT at once, so Fuse makes them host; the rest join that game as soon as
///     it exists. Without this, two players searching together would both time out and each
///     host an empty game.
///  4. Nobody shows up within DUR: SESSION_TIMED_OUT.
/// </summary>
public sealed partial class BlazeDispatcher
{
    private const ushort GmNotifyMatchmakingFailed = 0x0A;
    private const long MmJoinedNewGame = 1, MmJoinedExistingGame = 2, MmTimedOut = 3, MmCanceled = 4;
    private const long MmFitScore = 100;
    /// <summary>GameSettings bit openToMatchmaking (BlazeSDK 3 order: bit 1). Fuse never sets
    /// it, so it is only reported in the log.</summary>
    private const long OpenToMatchmakingSetting = 0x02;

    /// <summary>Quick-match rule name -> the game attribute it is checked against.</summary>
    private static readonly Dictionary<string, string> MmRuleAttributes = new(StringComparer.Ordinal)
    {
        ["typeRule"] = "game_type",
        ["playerPrefRule"] = "player_pref",
    };

    /// <summary>True when two players (persona names) are in the same crew. Set by the host app.
    /// Crewmates are matched first, and a crewmate's game is joinable even when it is a
    /// "Friends Can Join" lobby (player_pref is not checked).</summary>
    public static Func<string, string, bool>? SameCrew { get; set; }

    /// <summary>Admin option: quick match ignores playerPrefRule, so it also fills "Friends Can
    /// Join" lobbies with strangers.</summary>
    public static Func<bool> FillFriendsLobbies { get; set; } = () => false;

    /// <summary>Admin "place this player in that game": used by the player's next quick match.</summary>
    private sealed record MmPlacement(ulong GameId, DateTimeOffset Until, string Admin);
    private static readonly ConcurrentDictionary<long, MmPlacement> MmPlacements = new();
    private static readonly TimeSpan PlacementLife = TimeSpan.FromMinutes(15);

    /// <summary>Longest a search may wait for a game, whatever DUR the client asks for.</summary>
    public static TimeSpan MatchmakingMaxWait { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>How long after a matchable game is made before waiting searchers are put in it,
    /// so the host has finished setting it up.</summary>
    public static TimeSpan MatchmakingJoinDelay { get; set; } = TimeSpan.FromSeconds(3);

    private sealed class MmSession
    {
        public ulong Id;
        public long BlazeId;
        public BlazeConnection Conn = null!;
        public string Gver = "";
        public byte[]? Pnet;
        public List<(byte[] Key, byte[] Val)> Patt = new();
        public DateTimeOffset Started = DateTimeOffset.Now;
        public string Rules = "";
        public Dictionary<string, List<string>> RuleValues = new();
        public CancellationTokenSource Cts = new();
    }

    private static readonly ConcurrentDictionary<ulong, MmSession> MmSessions = new();
    private static long _nextMmSessionId;
    private static readonly object MmLock = new();

    /// <summary>Admin: put a player in a game. If they are searching now they join at once;
    /// otherwise their next quick match (within 15 minutes) goes there. Returns what happened.</summary>
    public string AdminPlacePlayer(long blazeId, ulong gid, string admin)
    {
        GmGame? g;
        lock (GmLock) Games.TryGetValue(gid, out g);
        if (g == null) return $"No game {gid}.";
        var name = NameOf(blazeId);
        lock (GmLock)
        {
            if (g.Players.Any(p => p.BlazeId == blazeId)) return $"{name} is already in game {gid}.";
            if (g.Players.Count >= g.Pmax) return $"Game {gid} is full.";
            if (g.State is GameStateMigrating or 4 or 6) return $"Game {gid} is changing host or ending; try again in a moment.";
        }
        var s = MmSessions.Values.FirstOrDefault(x => x.BlazeId == blazeId);
        if (s != null)
        {
            bool ok; lock (GmLock) ok = GmCanPlace(g, s);
            if (!ok) return $"{name} can't join game {gid} (full, a different game version, ending, or already in it).";
            if (MmEnd(s))
            {
                Logger.Warning("[Admin] {0} placed {1} ({2}) in game {3} (they were searching)", admin, name, blazeId, gid);
                MmJoin(s, g, outbox: null);
                return $"{name} was searching and has been put in game {gid}.";
            }
        }
        MmPlacements[blazeId] = new MmPlacement(gid, DateTimeOffset.Now + PlacementLife, admin);
        Logger.Warning("[Admin] {0} placed {1} ({2}) in game {3}: their next quick match goes there", admin, name, blazeId, gid);
        return $"{name}'s next quick match (within {PlacementLife.TotalMinutes:0} minutes) will put them in game {gid}. Ask them to pick Quick Match.";
    }

    public static bool AdminCancelPlacement(long blazeId) => MmPlacements.TryRemove(blazeId, out _);

    public static IReadOnlyList<(long BlazeId, string Name, ulong GameId, DateTimeOffset Until, string Admin)> AdminPlacements()
        => MmPlacements.Where(p => p.Value.Until > DateTimeOffset.Now)
            .Select(p => (p.Key, NameOf(p.Key), p.Value.GameId, p.Value.Until, p.Value.Admin)).ToList();

    /// <summary>Searches waiting for a game, for the admin site.</summary>
    public static IReadOnlyList<(ulong Id, long BlazeId, string Name, DateTimeOffset Started, string Rules)> AdminMatchmaking()
        => MmSessions.Values.OrderBy(s => s.Started)
            .Select(s => (s.Id, s.BlazeId, s.Conn.PersonaName, s.Started, s.Rules)).ToList();

    private BlazePacket GmHandleStartMatchmaking(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        var s = new MmSession
        {
            Id = (ulong)Interlocked.Increment(ref _nextMmSessionId),
            BlazeId = me,
            Conn = conn,
            Gver = Get(f, "GVER")?.AsString() ?? "",
            Pnet = Get(f, "PNET") is { Type: TdfCodec.TypeUnion } u ? u.Value : null,
            Patt = Get(f, "PATT")?.AsRawStringMap() ?? new(),
        };
        s.RuleValues = ReadMmRules(f, out var sizeText);
        s.Rules = string.Join(" ", s.RuleValues.Select(r => $"{r.Key}={string.Join("|", r.Value)}").Append(sizeText));
        long durMs = Get(f, "DUR")?.AsInt() ?? 20000;
        var wait = TimeSpan.FromMilliseconds(Math.Clamp(durMs, 1000, (long)MatchmakingMaxWait.TotalMilliseconds));
        var resp = req.MakeResponse(new TdfBuilder().Int("MSID", (long)s.Id).Build());

        // A search replaces any earlier one by the same player.
        foreach (var old in MmSessions.Values.Where(x => x.BlazeId == me).ToList()) MmEnd(old);

        // An admin placed this player: their search goes to that game, whatever the rules say.
        if (MmPlacements.TryRemove(me, out var pl) && pl.Until > DateTimeOffset.Now)
        {
            GmGame? pg = null;
            lock (GmLock) if (Games.TryGetValue(pl.GameId, out var cand) && GmCanPlace(cand, s)) pg = cand;
            if (pg != null)
            {
                Logger.Info("[Matchmaking] {0} ({1}) MSID {2}: placed in game {3} by {4}", conn.PersonaName, me, s.Id, pg.Id, pl.Admin);
                MmJoin(s, pg, outbox);
                return resp;
            }
            Logger.Info("[Matchmaking] {0}: game {1} (placed by {2}) is gone or full; searching normally", conn.PersonaName, pl.GameId, pl.Admin);
        }

        GmGame? target = GmFindMatchableGame(s);
        if (target != null)
        {
            MmJoin(s, target, outbox);
            return resp;
        }

        MmSession? makeHost;
        lock (MmLock)
        {
            makeHost = MmSessions.Values.Where(x => x.Gver == s.Gver)
                .OrderByDescending(x => Crewmates(x.Conn.PersonaName, s.Conn.PersonaName)).ThenBy(x => x.Started).FirstOrDefault();
            MmSessions[s.Id] = s;
        }
        Logger.Info("[Matchmaking] {0} ({1}) started quick match MSID {2}: no open game, waiting up to {3}s; rules: {4}",
            conn.PersonaName, me, s.Id, wait.TotalSeconds, s.Rules);
        if (makeHost != null && MmEnd(makeHost))
        {
            Logger.Info("[Matchmaking] {0} is also searching: telling {1} (waiting longest, MSID {2}) that nothing was found, so they host",
                conn.PersonaName, makeHost.Conn.PersonaName, makeHost.Id);
            Push(new[] { makeHost.Conn }, BlazePacket.Notification(BlazeComponents.GameManager, GmNotifyMatchmakingFailed,
                BuildMatchmakingFailed(makeHost.Id, MmTimedOut, makeHost.BlazeId)));
        }

        var cts = s.Cts;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(wait, cts.Token); } catch (OperationCanceledException) { return; }
            if (!MmEnd(s)) return;
            Logger.Info("[Matchmaking] {0} ({1}) MSID {2}: no game within {3}s -> SESSION_TIMED_OUT",
                s.Conn.PersonaName, s.BlazeId, s.Id, wait.TotalSeconds);
            Push(new[] { s.Conn }, BlazePacket.Notification(BlazeComponents.GameManager, GmNotifyMatchmakingFailed,
                BuildMatchmakingFailed(s.Id, MmTimedOut, s.BlazeId)));
        });
        return resp;
    }

    private BlazePacket GmHandleCancelMatchmaking(BlazeConnection conn, BlazePacket req, List<TdfRawField> f, long me, List<BlazePacket> outbox)
    {
        var msid = (ulong)(Get(f, "MSID")?.AsInt() ?? 0);
        bool live = MmSessions.TryGetValue(msid, out var s) && MmEnd(s);
        if (live)
            outbox.Add(BlazePacket.Notification(BlazeComponents.GameManager, GmNotifyMatchmakingFailed,
                BuildMatchmakingFailed(msid, MmCanceled, me)));
        Logger.Info("[Matchmaking] {0} ({1}) cancelled MSID {2}{3}", conn.PersonaName, me, msid,
            live ? " -> SESSION_CANCELED" : " (already finished)");
        return req.MakeResponse(Array.Empty<byte>());
    }

    /// <summary>Removes a waiting search. False if it had already ended (so exactly one
    /// caller gets to finish it).</summary>
    private static bool MmEnd(MmSession s)
    {
        lock (MmLock)
        {
            if (!MmSessions.TryRemove(s.Id, out _)) return false;
        }
        s.Cts.Cancel();
        return true;
    }

    /// <summary>Puts a search's player into a game: NotifyGameSetup (matchmaking context) to
    /// them, NotifyPlayerJoining to everyone already there. With an outbox (inside their own
    /// startMatchmaking) the setup goes after the MSID reply; otherwise it is pushed.</summary>
    private void MmJoin(MmSession s, GmGame g, List<BlazePacket>? outbox)
    {
        var (p, others) = GmAddJoiningPlayer(g, s.Conn, s.BlazeId, s.Pnet, s.Patt);
        long result = outbox == null ? MmJoinedNewGame : MmJoinedExistingGame;
        var setup = BlazePacket.Notification(BlazeComponents.GameManager, GmNotifyGameSetup,
            BuildNotifyGameSetupMatchmaking(g, s.Id, result, s.BlazeId));
        if (outbox != null) outbox.Add(setup); else Push(new[] { s.Conn }, setup);
        byte[] joining;
        lock (GmLock) joining = new TdfBuilder().Int("GID", (long)g.Id).Struct("PDAT", b => WriteGamePlayer(b, g, p)).Build();
        Push(others, BlazePacket.Notification(BlazeComponents.GameManager, GmNotifyPlayerJoining, joining));
        int count; lock (GmLock) count = g.Players.Count;
        Logger.Info("[Matchmaking] {0} ({1}) MSID {2} -> joined game {3} '{4}' hosted by {5} (slot {6}, {7}/{8} players) {9}",
            s.Conn.PersonaName, s.BlazeId, s.Id, g.Id, g.Name, NameOf(g.Host), p.Slot, count, g.Pmax, MmResultName(result));
    }

    /// <summary>Called when a game is made or changes: after a short delay (so the host has
    /// set it up), puts waiting searchers into it while it has room.</summary>
    private void MmOfferGame(GmGame g)
    {
        if (MmSessions.IsEmpty) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(MatchmakingJoinDelay);
            List<MmSession> waiting;
            lock (GmLock) waiting = MmSessions.Values.Where(x => x.Gver == g.Vstr)
                .OrderByDescending(x => HasCrewmate(g, x)).ThenBy(x => x.Started).ToList();
            foreach (var s in waiting)
            {
                bool fits;
                lock (GmLock) fits = Games.ContainsKey(g.Id) && GmIsMatchable(g, s);
                if (!fits) continue;
                if (!MmEnd(s)) continue;
                try { MmJoin(s, g, outbox: null); }
                catch (Exception ex) { Logger.Warning("[Matchmaking] joining {0} to game {1} failed: {2}", s.Conn.PersonaName, g.Id, ex.Message); }
            }
        });
    }

    /// <summary>The game to put a searcher in: same game version, a free slot, not migrating
    /// or ending, attributes passing the rules. Fullest first, then oldest.</summary>
    private static GmGame? GmFindMatchableGame(MmSession s)
    {
        lock (GmLock)
            return Games.Values.Where(g => GmIsMatchable(g, s))
                .OrderByDescending(g => HasCrewmate(g, s)).ThenByDescending(g => g.Players.Count).ThenBy(g => g.Id).FirstOrDefault();
    }

    private static bool Crewmates(string a, string b)
        => SameCrew != null && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase) && SameCrew(a, b);

    /// <summary>Is one of this searcher's crewmates in the game? Call under GmLock.</summary>
    private static bool HasCrewmate(GmGame g, MmSession s) => g.Players.Any(p => Crewmates(s.Conn.PersonaName, p.Name));

    /// <summary>Could the player join at all: same game version, a free slot, not already in it,
    /// not migrating or ending. Call under GmLock.</summary>
    private static bool GmCanPlace(GmGame g, MmSession s)
        => g.Vstr == s.Gver && g.Players.Count < g.Pmax && !g.Players.Any(p => p.BlazeId == s.BlazeId)
           && g.State is not (GameStateMigrating or 4 /* POST_GAME */ or 6 /* DESTRUCTING */);

    private static bool GmIsMatchable(GmGame g, MmSession s)
    {
        if (!GmCanPlace(g, s)) return false;
        bool skipPref = FillFriendsLobbies() || HasCrewmate(g, s);
        foreach (var (rule, attr) in MmRuleAttributes)
        {
            if (skipPref && rule == "playerPrefRule") continue;
            if (!s.RuleValues.TryGetValue(rule, out var allowed) || allowed.Count == 0) continue;
            var val = GmAttr(g, attr);
            if (val != null && !allowed.Contains(val)) return false;
        }
        return true;
    }

    private static string? GmAttr(GmGame g, string name)
    {
        foreach (var (k, v) in g.Attrs)
            if (System.Text.Encoding.ASCII.GetString(k).TrimEnd((char)0) == name)
                return System.Text.Encoding.ASCII.GetString(v).TrimEnd((char)0);
        return null;
    }

    /// <summary>Adds a joining player (ACTIVE_CONNECTING) to the first free slot and returns
    /// the connections of everyone already in the game. Shared by joinGame and matchmaking.</summary>
    private static (GmPlayer Player, List<BlazeConnection> Others) GmAddJoiningPlayer(
        GmGame g, BlazeConnection conn, long me, byte[]? pnet, List<(byte[] Key, byte[] Val)> attrs)
    {
        lock (GmLock)
        {
            var p = g.Players.FirstOrDefault(x => x.BlazeId == me);
            if (p == null)
            {
                long slot = 0;
                while (g.Players.Any(x => x.Slot == slot)) slot++;
                p = new GmPlayer
                {
                    BlazeId = me,
                    Name = conn.PersonaName,
                    PnetRaw = pnet,
                    Slot = slot,
                    State = PlayerActiveConnecting,
                    JoinTime = NowMicros(),
                    Attrs = attrs,
                };
                g.Players.Add(p);
            }
            var others = g.Players.Where(x => x.BlazeId != me)
                .Select(x => ConnectionsByBlazeId.TryGetValue(x.BlazeId, out var c) ? c : null)
                .Where(c => c != null).Cast<BlazeConnection>().ToList();
            return (p, others);
        }
    }

    private static byte[] BuildNotifyGameSetupMatchmaking(GmGame g, ulong msid, long result, long user)
    {
        lock (GmLock)
        {
            var roster = g.Players.OrderBy(p => p.Slot)
                .Select(p => (Action<TdfBuilder>)(b => WriteGamePlayer(b, g, p))).ToArray();
            return new TdfBuilder()
                .Struct("GAME", b => WriteReplicatedGameData(b, g))
                .ListStructs("PROS", roster)
                .ListStructs("QUEU")
                // GameSetupReason member 3 = MatchmakingSetupContext. Members: 0 Dataless,
                // 1 ResetDedicatedServer, 2 IndirectJoinGame, 3 Matchmaking, 4 IndirectMatchmaking
                // (onNotifyGameSetup 0x9f41dc looks a member-3 value's MSID (+0x10) up in its
                // matchmaking sessions). Member 1 was sent until 2026-12-08: the client found no
                // matchmaking session for it, so nothing claimed the game and Fuse left it at once.
                .Union("REAS", 0x03, u => u.Struct("VALU", v => v
                    .Int("FIT", MmFitScore)
                    .Int("MAXF", MmFitScore)
                    .Int("MSID", (long)msid)
                    .Int("RSLT", result)
                    .Int("USID", user)))
                .Build();
        }
    }

    private static byte[] BuildMatchmakingFailed(ulong msid, long result, long user)
        => new TdfBuilder().Int("MAXF", MmFitScore).Int("MSID", (long)msid).Int("RSLT", result).Int("USID", user).Build();

    private static string MmResultName(long r) => r switch
    {
        0 => "SUCCESS_CREATED_GAME", 1 => "SUCCESS_JOINED_NEW_GAME", 2 => "SUCCESS_JOINED_EXISTING_GAME",
        3 => "SESSION_TIMED_OUT", 4 => "SESSION_CANCELED", 5 => "SESSION_TERMINATED",
        6 => "SESSION_ERROR_GAME_SETUP_FAILED", _ => r.ToString()
    };

    /// <summary>The request's CRIT rules (RLST: list of GenericRulePrefs { NAME, THLD,
    /// VALU list&lt;str&gt; }) as name -> wanted values, plus the SIZE range as text.</summary>
    private static Dictionary<string, List<string>> ReadMmRules(List<TdfRawField> f, out string size)
    {
        var rules = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        size = "";
        try
        {
            var crit = Get(f, "CRIT")?.AsStruct();
            if (crit == null) return rules;
            var rlst = Get(crit, "RLST");
            if (rlst != null)
            {
                var text = TdfCodec.Describe(new TdfBuilder().Raw("RLST", rlst.Type, rlst.Value).Build());
                string? name = null; var vals = new List<string>(); bool inValu = false;
                foreach (var raw in text.Split('\n'))
                {
                    var l = raw.Trim();
                    if (l.StartsWith("NAME [str]")) { Flush(); name = Quoted(l); inValu = false; }
                    else if (l.StartsWith("VALU [list]")) inValu = true;
                    else if (inValu && l.StartsWith("- =")) vals.Add(Quoted(l));
                    else if (l.StartsWith("THLD")) inValu = false;
                }
                Flush();
                void Flush() { if (name != null) rules[name] = new List<string>(vals); name = null; vals.Clear(); }
            }
            var sz = Get(crit, "SIZE")?.AsStruct();
            if (sz != null) size = $"size {Get(sz, "PMIN")?.AsInt()}-{Get(sz, "PCAP")?.AsInt()}";
        }
        catch (Exception ex) { size = "(criteria unreadable: " + ex.Message + ")"; }
        return rules;

        static string Quoted(string l) { int a = l.IndexOf('"'), b = l.LastIndexOf('"'); return a >= 0 && b > a ? l[(a + 1)..b] : l; }
    }

    /// <summary>Drops a disconnected player's search.</summary>
    private static void MmOnDisconnected(BlazeConnection conn)
    {
        foreach (var s in MmSessions.Values.Where(s => s.Conn == conn).ToList()) MmEnd(s);
    }
}
