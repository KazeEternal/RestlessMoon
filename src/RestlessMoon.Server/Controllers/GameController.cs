// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using Microsoft.AspNetCore.Mvc;
using RestlessMoon.Logging;

namespace RestlessMoon.Server.Controllers;

/// <summary>
/// Game session and matchmaking endpoints
/// Implements SessionBlaze functionality from FUSE
/// Component: 0x0004 (GameManager), 0x0019 (Matchmaking)
/// </summary>
[ApiController]
[Route("[controller]")]
public class GameController : ControllerBase
{
    // TODO: Replace with actual session store (database, Redis, etc.)
    private static readonly List<GameSession> _activeSessions = new();
    private static readonly object _sessionsLock = new();

    /// <summary>
    /// Create new game session (host)
    /// Component: 0x0004 (GameManager), Command: 0x0001 (CreateGame)
    /// Called by: SessionBlaze::CreateGameCallback
    /// </summary>
    [HttpPost("create")]
    public IActionResult CreateGame([FromBody] CreateGameRequest request)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using (Logger.BeginScope($"create-{clientIp}"))
        {
            Logger.Info("🎮 Create game: {0} by {1}", request.GameName, request.HostName);

            // TODO: Implement real game session creation
            //
            // Expected Request TDF Fields (Component 0x0004, Command 0x0001):
            //   - GNAM (string) - Game name/title
            //   - GSET (struct) - Game settings
            //     - MCNT (uint8) - Max player count (FUSE default: 4)
            //     - MODE (uint8) - Game mode (co-op, versus, etc.)
            //     - MAP (string) - Map/level name
            //     - PRIV (bool) - Private game (invite-only)
            //     - PASS (string) - Password (if private)
            //   - ATTR (map) - Custom game attributes
            //     - Difficulty, rules, modifiers, etc.
            //   - HOST (struct) - Host information
            //     - BID (uint64) - Host Blaze ID
            //     - NAME (string) - Host persona name
            //
            // Expected Response TDF Fields:
            //   - GID (uint64) - Unique game session ID
            //   - HKEY (string) - Host key (for session management)
            //   - ADDR (struct) - Connection info
            //     - IP (uint32) - Host IP for P2P
            //     - PORT (uint16) - Host port for P2P
            //
            // Post-Creation:
            //   1. Add host to SessionBlaze::m_ClientList
            //   2. Assign host as admin
            //   3. Set initial player attributes
            //   4. Register session in matchmaking
            //   5. SessionBlaze::CreateGameCallback called with result

            var sessionId = Guid.NewGuid().ToString("N");
            
            lock (_sessionsLock)
            {
                var session = new GameSession
                {
                    SessionId = sessionId,
                    GameName = request.GameName ?? "Untitled Game",
                    HostName = request.HostName ?? "Unknown Host",
                    MaxPlayers = request.MaxPlayers > 0 ? request.MaxPlayers : 4,
                    CurrentPlayers = 1,
                    IsPrivate = request.IsPrivate,
                    CreatedAt = DateTime.UtcNow,
                    Players = new List<string> { request.HostName ?? "Host" }
                };
                
                _activeSessions.Add(session);
                Logger.Info("✅ Game session {0} created ({1}/{2} players)", 
                    sessionId, session.CurrentPlayers, session.MaxPlayers);
            }

            return Ok(new
            {
                success = true,
                game_id = sessionId,
                host_key = Guid.NewGuid().ToString("N"),
                max_players = request.MaxPlayers > 0 ? request.MaxPlayers : 4,
                message = "⚠️ STUB: Game session created (in-memory only)"
            });
        }
    }

    /// <summary>
    /// Join existing game session (client)
    /// Component: 0x0004 (GameManager), Command: 0x0002 (JoinGame)
    /// Called by: SessionBlaze::JoinGameCallback
    /// </summary>
    [HttpPost("join")]
    public IActionResult JoinGame([FromBody] JoinGameRequest request)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using (Logger.BeginScope($"join-{clientIp}"))
        {
            Logger.Info("🚪 Join game: {0} by {1}", request.GameId, request.PlayerName);

            // TODO: Implement real game join logic
            //
            // Expected Request TDF Fields (Component 0x0004, Command 0x0002):
            //   - GID (uint64) - Game ID to join
            //   - PASS (string) - Password (if private game)
            //   - PLYR (struct) - Player info
            //     - BID (uint64) - Player Blaze ID
            //     - NAME (string) - Player persona
            //
            // Expected Response TDF Fields:
            //   - HNET (struct) - Host network info for P2P
            //     - IP (uint32) - Host IP address
            //     - PORT (uint16) - Host port
            //   - MEMS (list) - Current session members
            //     - BID (uint64) - Member Blaze ID
            //     - NAME (string) - Member name
            //     - ATTR (map) - Member attributes
            //       - LOAD (bool) - Is loading
            //       - SLOT (uint8) - Player slot
            //       - TEAM (uint8) - Team assignment
            //   - GSET (struct) - Game settings (from create)
            //
            // Process:
            //   1. Validate game exists and has space
            //   2. Check password if private
            //   3. Add player to SessionBlaze::m_ClientList
            //   4. Assign player slot (SessionBlaze::HostAssignPlayerSlots)
            //   5. Return host P2P address for connection
            //   6. Notify existing players of new member

            lock (_sessionsLock)
            {
                var session = _activeSessions.FirstOrDefault(s => s.SessionId == request.GameId);
                
                if (session == null)
                {
                    Logger.Warning("❌ Game {0} not found", request.GameId);
                    return NotFound(new { error = "Game session not found" });
                }

                if (session.CurrentPlayers >= session.MaxPlayers)
                {
                    Logger.Warning("❌ Game {0} is full ({1}/{2})", 
                        request.GameId, session.CurrentPlayers, session.MaxPlayers);
                    return BadRequest(new { error = "Game session is full" });
                }

                session.Players.Add(request.PlayerName ?? "Player");
                session.CurrentPlayers++;
                
                Logger.Info("✅ Player {0} joined game {1} ({2}/{3} players)", 
                    request.PlayerName, request.GameId, session.CurrentPlayers, session.MaxPlayers);
            }

            return Ok(new
            {
                success = true,
                host_ip = "127.0.0.1",
                host_port = 3074,
                current_players = 2,
                members = new[] { "Host", request.PlayerName },
                message = "⚠️ STUB: Join accepted (P2P connection not established)"
            });
        }
    }

    /// <summary>
    /// Find available game sessions
    /// Component: 0x0004 (GameManager), Command: 0x0003 (FindGames)
    /// </summary>
    [HttpGet("find")]
    public IActionResult FindGames([FromQuery] string? mode, [FromQuery] bool openOnly = true)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using (Logger.BeginScope($"find-{clientIp}"))
        {
            Logger.Info("🔍 Find games: mode={0}, openOnly={1}", mode ?? "any", openOnly);

            // TODO: Implement game session search
            //
            // Expected Request TDF Fields (Component 0x0004, Command 0x0003):
            //   - CRIT (struct) - Search criteria
            //     - MODE (uint8) - Game mode filter
            //     - OPEN (bool) - Only games with open slots
            //     - MAXR (uint32) - Max results to return
            //     - REGN (string) - Region filter
            //   - ATTR (map) - Attribute filters (custom)
            //
            // Expected Response TDF Fields:
            //   - GAMS (list) - List of matching games
            //     - GID (uint64) - Game ID
            //     - GNAM (string) - Game name
            //     - HNAM (string) - Host name
            //     - MCNT (uint8) - Current player count
            //     - PCNT (uint8) - Max player count
            //     - ATTR (map) - Game attributes (mode, map, etc.)
            //     - PING (uint32) - Estimated ping (optional)

            lock (_sessionsLock)
            {
                var sessions = _activeSessions
                    .Where(s => !openOnly || s.CurrentPlayers < s.MaxPlayers)
                    .Select(s => new
                    {
                        game_id = s.SessionId,
                        game_name = s.GameName,
                        host_name = s.HostName,
                        current_players = s.CurrentPlayers,
                        max_players = s.MaxPlayers,
                        is_private = s.IsPrivate,
                        created_at = s.CreatedAt
                    })
                    .ToList();

                Logger.Info("✅ Found {0} game session(s)", sessions.Count);

                return Ok(new
                {
                    games = sessions,
                    total = sessions.Count,
                    message = "⚠️ STUB: In-memory session list"
                });
            }
        }
    }

    /// <summary>
    /// Start matchmaking
    /// Component: 0x0019 (Matchmaking), Command: 0x0001 (StartMatchmaking)
    /// Called by: SessionBlaze::StartMatchmakingSessionCallback
    /// </summary>
    [HttpPost("matchmake")]
    public IActionResult StartMatchmaking([FromBody] MatchmakingRequest request)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using (Logger.BeginScope($"matchmake-{clientIp}"))
        {
            Logger.Info("🎲 Start matchmaking for {0} players", request.PlayerCount);

            // TODO: Implement matchmaking queue and logic
            //
            // Expected Request TDF Fields (Component 0x0019, Command 0x0001):
            //   - RULE (struct) - Matchmaking rules
            //     - MODE (uint8) - Game mode preference
            //     - MCNT (uint8) - Min players required
            //     - XCNT (uint8) - Max players
            //     - REGN (string) - Region preference
            //     - SKILL (uint32) - Skill rating (for balanced matches)
            //   - ATTR (map) - Player attributes for matching
            //     - Level, class, preferences, etc.
            //
            // Matchmaking Process:
            //   1. Add player/party to matchmaking queue
            //   2. Find compatible players based on rules
            //   3. When min players found (FUSE default: 4):
            //      a. Create new game session
            //      b. Assign host (best NAT type/ping)
            //      c. Add all players to session
            //      d. Send notifications to all
            //   4. If timeout (e.g., 60s), notify "no match found"
            //
            // Expected Notification (when match found):
            //   Component: 0x0019 (Matchmaking)
            //   Notification: 0x0002 (MatchFound)
            //   TDF Fields:
            //     - GID (uint64) - Created game ID
            //     - MEMS (list) - Matched players
            //     - HNET (struct) - Host info for P2P

            Logger.Info("⚠️ STUB: Matchmaking not implemented - no match will be found");

            return Accepted(new
            {
                queued = true,
                estimated_wait = 30, // seconds
                min_players_required = request.MinPlayers > 0 ? request.MinPlayers : 4,
                message = "⚠️ STUB: Matchmaking queue (no actual matching)"
            });
        }
    }

    /// <summary>
    /// Leave game session
    /// Component: 0x0004 (GameManager), Command: 0x0004 (LeaveGame)
    /// Called by: SessionBlaze::LeaveGameCallback
    /// </summary>
    [HttpPost("leave")]
    public IActionResult LeaveGame([FromBody] LeaveGameRequest request)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using (Logger.BeginScope($"leave-{clientIp}"))
        {
            Logger.Info("👋 Leave game: {0} by {1}", request.GameId, request.PlayerName);

            // TODO: Implement leave game logic with host migration
            //
            // Process:
            //   1. Remove player from SessionBlaze::m_ClientList
            //   2. If player was host:
            //      a. Trigger host migration (SessionBlaze::HandleHostMigration)
            //      b. Select new host based on:
            //         - NAT type (OPEN > MODERATE > STRICT)
            //         - Connection quality
            //         - Join order (admin promotion)
            //      c. Migrate admin to new host (SessionBlaze::MigrateAdminToHost)
            //      d. Notify all players of new host
            //      e. Retry if migration fails (SessionBlaze::RetryHostMigration)
            //   3. If last player, destroy session
            //   4. Update player counts in matchmaking

            lock (_sessionsLock)
            {
                var session = _activeSessions.FirstOrDefault(s => s.SessionId == request.GameId);
                
                if (session != null)
                {
                    session.Players.Remove(request.PlayerName ?? "");
                    session.CurrentPlayers--;

                    if (session.CurrentPlayers <= 0)
                    {
                        _activeSessions.Remove(session);
                        Logger.Info("🗑️ Game session {0} destroyed (no players)", request.GameId);
                    }
                    else if (request.PlayerName == session.HostName)
                    {
                        // TODO: Implement host migration
                        Logger.Warning("⚠️ Host left game {0} - host migration needed!", request.GameId);
                    }
                }
            }

            return Ok(new
            {
                success = true,
                message = "⚠️ STUB: Left game (host migration not implemented)"
            });
        }
    }
}

// DTOs
public record CreateGameRequest(string? GameName, string? HostName, int MaxPlayers, bool IsPrivate, string? Password);
public record JoinGameRequest(string GameId, string? PlayerName, string? Password);
public record MatchmakingRequest(int PlayerCount, int MinPlayers, int MaxPlayers, string? GameMode);
public record LeaveGameRequest(string GameId, string? PlayerName);

// Session model
public class GameSession
{
    public string SessionId { get; set; } = string.Empty;
    public string GameName { get; set; } = string.Empty;
    public string HostName { get; set; } = string.Empty;
    public int MaxPlayers { get; set; }
    public int CurrentPlayers { get; set; }
    public bool IsPrivate { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<string> Players { get; set; } = new();
}
