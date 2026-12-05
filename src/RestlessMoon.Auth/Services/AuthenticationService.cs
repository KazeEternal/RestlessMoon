// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using RestlessMoon.Auth.Models;
using System.Collections.Concurrent;

namespace RestlessMoon.Auth.Services;

/// <summary>
/// Phase 1 (Simple) Authentication Service
/// 
/// This is a minimal authentication implementation that:
/// - Auto-creates accounts on first login (no registration needed)
/// - Uses in-memory storage (no database)
/// - Accepts any password (private server mode)
/// - Generates 24-hour session tokens
/// - Supports both PS3 and Xbox 360
/// 
/// Perfect for:
/// - LAN parties
/// - Development/testing
/// - Private servers with trusted players
/// 
/// For production use, upgrade to Phase 2:
/// - Add database storage (SQLite/PostgreSQL)
/// - Add password hashing (BCrypt)
/// - Add real password validation
/// - Add rate limiting
/// - Add Xbox Live token validation
/// </summary>
public class AuthenticationService
{
    // In-memory user storage (email -> BlazeUser)
    private readonly ConcurrentDictionary<string, BlazeUser> _users = new();
    
    // In-memory session storage (token -> SessionToken)
    private readonly ConcurrentDictionary<string, SessionToken> _sessions = new();
    
    // Counter for generating unique Blaze IDs
    private ulong _nextBlazeId = 1000; // Start at 1000 to match EA conventions
    
    // Lock for thread-safe ID generation
    private readonly object _idLock = new();

    /// <summary>
    /// Authenticate a user with email and password.
    /// In Phase 1, this auto-creates accounts and accepts any password.
    /// </summary>
    /// <param name="email">Email address or username</param>
    /// <param name="password">Password (not validated in Phase 1)</param>
    /// <param name="platform">Platform ("PS3", "XENON", or "PC")</param>
    /// <returns>Tuple of (success, user, error message)</returns>
    public (bool Success, BlazeUser? User, string? ErrorMessage) Authenticate(
        string email, 
        string password, 
        string platform = "PS3")
    {
        // Validate inputs
        if (string.IsNullOrWhiteSpace(email))
        {
            return (false, null, "Email is required");
        }
        
        if (string.IsNullOrWhiteSpace(password))
        {
            return (false, null, "Password is required");
        }
        
        // Normalize email to lowercase for case-insensitive lookup
        email = email.ToLowerInvariant();
        
        // Get or create user
        var user = _users.GetOrAdd(email, _ => CreateNewUser(email, platform));
        
        // Check if banned
        if (user.IsBanned)
        {
            return (false, null, "Account is banned");
        }
        
        // Update login stats
        user.LastLoginAt = DateTime.UtcNow;
        user.LoginCount++;
        
        return (true, user, null);
    }

    /// <summary>
    /// Authenticate using Xbox Live credentials (Xbox 360 only).
    /// In Phase 1, this auto-creates accounts based on XUID.
    /// </summary>
    /// <param name="xuid">Xbox Live User ID</param>
    /// <param name="gamertag">Xbox Live Gamertag</param>
    /// <param name="token">Xbox Live authentication token (not validated in Phase 1)</param>
    /// <returns>Tuple of (success, user, error message)</returns>
    public (bool Success, BlazeUser? User, string? ErrorMessage) AuthenticateXbox(
        string xuid,
        string gamertag,
        string token)
    {
        // Validate inputs
        if (string.IsNullOrWhiteSpace(xuid))
        {
            return (false, null, "XUID is required");
        }
        
        if (string.IsNullOrWhiteSpace(gamertag))
        {
            return (false, null, "Gamertag is required");
        }
        
        // Use XUID as the email for Xbox users
        var email = $"xbox_{xuid}@live.com";
        email = email.ToLowerInvariant();
        
        // Get or create user
        var user = _users.GetOrAdd(email, _ => CreateNewXboxUser(xuid, gamertag));
        
        // Check if banned
        if (user.IsBanned)
        {
            return (false, null, "Account is banned");
        }
        
        // Update login stats
        user.LastLoginAt = DateTime.UtcNow;
        user.LoginCount++;
        
        return (true, user, null);
    }

    /// <summary>
    /// Create a new session for an authenticated user.
    /// Sessions last 24 hours by default.
    /// </summary>
    /// <param name="user">Authenticated user</param>
    /// <param name="ipAddress">IP address of client (optional)</param>
    /// <returns>New session token</returns>
    public SessionToken CreateSession(BlazeUser user, string? ipAddress = null)
    {
        // Generate session token (GUID without dashes, matching EA format)
        var token = Guid.NewGuid().ToString("N");
        
        // Generate login key (secondary token)
        var loginKey = Guid.NewGuid().ToString("N");
        
        // Create session
        var session = new SessionToken
        {
            Token = token,
            BlazeId = user.BlazeId,
            Platform = user.Platform,
            LoginKey = loginKey,
            IpAddress = ipAddress,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddHours(24),
            LastUsedAt = DateTime.UtcNow
        };
        
        // Store session
        _sessions[token] = session;
        
        return session;
    }

    /// <summary>
    /// Validate a session token and return the associated user.
    /// </summary>
    /// <param name="token">Session token to validate</param>
    /// <returns>User if token is valid, null otherwise</returns>
    public BlazeUser? ValidateSession(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }
        
        // Look up session
        if (!_sessions.TryGetValue(token, out var session))
        {
            return null;
        }
        
        // Check if expired
        if (!session.IsValid)
        {
            // Remove expired session
            _sessions.TryRemove(token, out _);
            return null;
        }
        
        // Update last used time
        session.LastUsedAt = DateTime.UtcNow;
        
        // Find user by Blaze ID
        var user = _users.Values.FirstOrDefault(u => u.BlazeId == session.BlazeId);
        
        return user;
    }

    /// <summary>
    /// Revoke a session (logout).
    /// </summary>
    /// <param name="token">Session token to revoke</param>
    /// <returns>True if session was found and revoked</returns>
    public bool RevokeSession(string token)
    {
        return _sessions.TryRemove(token, out _);
    }

    /// <summary>
    /// Get a user by their Blaze ID.
    /// </summary>
    public BlazeUser? GetUserByBlazeId(ulong blazeId)
    {
        return _users.Values.FirstOrDefault(u => u.BlazeId == blazeId);
    }

    /// <summary>
    /// Get a user by their email.
    /// </summary>
    public BlazeUser? GetUserByEmail(string email)
    {
        email = email.ToLowerInvariant();
        _users.TryGetValue(email, out var user);
        return user;
    }

    /// <summary>
    /// Get stats about the authentication system.
    /// </summary>
    public (int TotalUsers, int ActiveSessions, int BannedUsers) GetStats()
    {
        // Clean up expired sessions first
        CleanupExpiredSessions();
        
        var totalUsers = _users.Count;
        var activeSessions = _sessions.Count;
        var bannedUsers = _users.Values.Count(u => u.IsBanned);
        
        return (totalUsers, activeSessions, bannedUsers);
    }

    /// <summary>
    /// Ban a user by Blaze ID.
    /// </summary>
    public bool BanUser(ulong blazeId)
    {
        var user = GetUserByBlazeId(blazeId);
        if (user == null) return false;
        
        user.IsBanned = true;
        
        // Revoke all their sessions
        var userSessions = _sessions.Where(kvp => kvp.Value.BlazeId == blazeId).ToList();
        foreach (var session in userSessions)
        {
            _sessions.TryRemove(session.Key, out _);
        }
        
        return true;
    }

    /// <summary>
    /// Unban a user by Blaze ID.
    /// </summary>
    public bool UnbanUser(ulong blazeId)
    {
        var user = GetUserByBlazeId(blazeId);
        if (user == null) return false;
        
        user.IsBanned = false;
        return true;
    }

    /// <summary>
    /// Remove expired sessions from memory.
    /// Should be called periodically (e.g., every hour).
    /// </summary>
    public int CleanupExpiredSessions()
    {
        var expiredSessions = _sessions
            .Where(kvp => !kvp.Value.IsValid)
            .Select(kvp => kvp.Key)
            .ToList();
        
        foreach (var token in expiredSessions)
        {
            _sessions.TryRemove(token, out _);
        }
        
        return expiredSessions.Count;
    }

    // Private helper methods

    private BlazeUser CreateNewUser(string email, string platform)
    {
        // Generate display name from email (part before @)
        var displayName = email.Split('@')[0];
        
        // Capitalize first letter
        if (!string.IsNullOrEmpty(displayName))
        {
            displayName = char.ToUpper(displayName[0]) + displayName.Substring(1);
        }
        
        return new BlazeUser
        {
            BlazeId = GetNextBlazeId(),
            Email = email,
            DisplayName = displayName,
            Platform = platform,
            CreatedAt = DateTime.UtcNow,
            LastLoginAt = DateTime.UtcNow,
            LoginCount = 0
        };
    }

    private BlazeUser CreateNewXboxUser(string xuid, string gamertag)
    {
        return new BlazeUser
        {
            BlazeId = GetNextBlazeId(),
            Email = $"xbox_{xuid}@live.com",
            DisplayName = gamertag,
            Platform = "XENON",
            PlatformId = xuid,
            CreatedAt = DateTime.UtcNow,
            LastLoginAt = DateTime.UtcNow,
            LoginCount = 0
        };
    }

    private ulong GetNextBlazeId()
    {
        lock (_idLock)
        {
            return _nextBlazeId++;
        }
    }
}
