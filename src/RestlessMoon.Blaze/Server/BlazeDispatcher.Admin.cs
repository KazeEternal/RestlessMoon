// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using RestlessMoon.Logging;

namespace RestlessMoon.Blaze.Server;

/// <summary>A console asking to log in, as seen by the player-access check.</summary>
public sealed record LoginAttempt(string OnlineId, ulong PsnUserId, string Ip);

public sealed record AdminPlayerRef(long BlazeId, string Name, long Slot, string State, bool IsHost);
public sealed record AdminGame(ulong Id, string Name, string State, long StateValue, long HostId, string HostName,
    bool Migrating, bool Migratable, long MaxPlayers, string Settings, DateTimeOffset Created, IReadOnlyList<AdminPlayerRef> Players);
public sealed record AdminPlaygroup(ulong Id, string Name, long OwnerId, string OwnerName, DateTimeOffset Created,
    IReadOnlyList<AdminPlayerRef> Members);
public sealed record AdminPlayer(long BlazeId, string Name, ulong PsnUserId, string LastIp, bool Online,
    DateTimeOffset FirstSeen, DateTimeOffset LastLogin, ulong? GameId, ulong? PlaygroupId);

/// <summary>Read-only views and admin actions for the web dashboard.</summary>
public sealed partial class BlazeDispatcher
{
    /// <summary>Player-access check run at login. Return null to allow, or a reason to refuse.</summary>
    public static Func<LoginAttempt, string?>? LoginGate { get; set; }

    /// <summary>Error code sent back for a refused login. Fuse's AUTH_ERR_BANNED value is not
    /// confirmed from the EBOOT, so this is the generic system error; the client shows a
    /// connection failure.</summary>
    public static ushort LoginRefusedError { get; set; } = 0x0001;

    private const long RemovedPlayerKicked = 8;

    private static string PlayerStateName(long s) => s switch
    {
        0 => "RESERVED", 1 => "QUEUED", 2 => "CONNECTING", 3 => "MIGRATING", 4 => "CONNECTED", 5 => "KICK_PENDING",
        _ => s.ToString()
    };

    private static string NameOf(long id)
        => KnownUsers.TryGetValue(id, out var u) && u.Name.Length > 0 ? u.Name
         : ConnectionsByBlazeId.TryGetValue(id, out var c) ? c.PersonaName : $"#{id}";

    public static IReadOnlyList<AdminGame> AdminGames()
    {
        lock (GmLock)
            return Games.Values.OrderBy(g => g.Id).Select(g => new AdminGame(
                g.Id, g.Name, GameStateName(g.State), g.State, g.Host, NameOf(g.Host),
                g.State == GameStateMigrating, GmIsMigratable(g), g.Pmax, $"0x{g.Settings:X}", g.Created,
                g.Players.OrderBy(p => p.Slot).Select(p => new AdminPlayerRef(
                    p.BlazeId, p.Name.Length > 0 ? p.Name : NameOf(p.BlazeId), p.Slot, PlayerStateName(p.State), p.BlazeId == g.Host)).ToList()
            )).ToList();
    }

    public static IReadOnlyList<AdminPlaygroup> AdminPlaygroups()
    {
        lock (PgLock)
            return Playgroups.Values.OrderBy(p => p.Id).Select(p => new AdminPlaygroup(
                p.Id, p.Name, p.Owner, NameOf(p.Owner), p.Created,
                p.Members.OrderBy(m => m.Slot).Select(m => new AdminPlayerRef(
                    m.BlazeId, m.Name.Length > 0 ? m.Name : NameOf(m.BlazeId), m.Slot, "", m.BlazeId == p.Owner)).ToList()
            )).ToList();
    }

    public static IReadOnlyList<AdminPlayer> AdminPlayers()
    {
        Dictionary<long, ulong> gameOf, pgOf;
        lock (GmLock) gameOf = Games.Values.SelectMany(g => g.Players.Select(p => (p.BlazeId, g.Id)))
            .GroupBy(x => x.BlazeId).ToDictionary(x => x.Key, x => x.First().Id);
        lock (PgLock) pgOf = Playgroups.Values.SelectMany(g => g.Members.Select(m => (m.BlazeId, g.Id)))
            .GroupBy(x => x.BlazeId).ToDictionary(x => x.Key, x => x.First().Id);

        var ids = KnownUsers.Keys.Union(ConnectionsByBlazeId.Keys).Distinct();
        return ids.Select(id =>
        {
            KnownUsers.TryGetValue(id, out var u);
            bool online = ConnectionsByBlazeId.TryGetValue(id, out var c);
            return new AdminPlayer(id, u?.Name ?? c?.PersonaName ?? $"#{id}", u?.ExternalId ?? c?.ExternalId ?? 0,
                u?.LastIp ?? c?.RemoteEndPoint.Address.ToString() ?? "", online,
                u?.FirstSeen ?? c!.ConnectedAt, u?.LastLogin ?? c!.ConnectedAt,
                gameOf.TryGetValue(id, out var gid) ? gid : null, pgOf.TryGetValue(id, out var pid) ? pid : null);
        }).OrderByDescending(p => p.Online).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Connection-id to persona name, for labelling the live traffic feed.</summary>
    public static string? PersonaForConnection(string connectionId)
        => ConnectionsByBlazeId.Values.FirstOrDefault(c => c.ConnectionId == connectionId)?.PersonaName;

    /// <summary>Ends a game: every player gets NotifyPlayerRemoved(GAME_DESTROYED) and NotifyGameRemoved.</summary>
    public bool AdminCloseGame(ulong gid, string admin)
    {
        if (!Games.TryGetValue(gid, out var g)) return false;
        Logger.Warning("[Admin] {0} closed game {1}", admin, gid);
        GmDestroy(g, DestroySysGameEnding, caller: null, outbox: null);
        return true;
    }

    /// <summary>Removes one player from a game (REAS PLAYER_KICKED). If it was the host, the
    /// game migrates (or ends) exactly as when a host leaves.</summary>
    public bool AdminRemoveFromGame(ulong gid, long pid, string admin)
    {
        if (!Games.TryGetValue(gid, out var g)) return false;
        lock (GmLock) if (!g.Players.Any(p => p.BlazeId == pid)) return false;
        Logger.Warning("[Admin] {0} removed player {1} from game {2}", admin, pid, gid);
        GmRemovePlayer(g, pid, RemovedPlayerKicked, 0, caller: null, outbox: null);
        return true;
    }
}
