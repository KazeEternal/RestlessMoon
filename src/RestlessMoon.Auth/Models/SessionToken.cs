// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

namespace RestlessMoon.Auth.Models;

/// <summary>
/// Represents an active session token for an authenticated user.
/// Session tokens are returned after successful authentication and must be
/// provided with subsequent requests to prove authentication.
/// </summary>
public class SessionToken
{
    /// <summary>
    /// Session token string (GUID without dashes).
    /// Corresponds to SESS field in TDF authentication response.
    /// This is what the client sends with subsequent requests.
    /// </summary>
    public string Token { get; set; } = string.Empty;
    
    /// <summary>
    /// Blaze ID of the user this session belongs to.
    /// Links the session back to a BlazeUser.
    /// </summary>
    public ulong BlazeId { get; set; }
    
    /// <summary>
    /// When this session was created (UTC).
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    
    /// <summary>
    /// When this session expires (UTC).
    /// Default: 24 hours from creation.
    /// After expiration, the token is no longer valid.
    /// </summary>
    public DateTime ExpiresAt { get; set; } = DateTime.UtcNow.AddHours(24);
    
    /// <summary>
    /// Platform this session is for ("PS3", "XENON", etc.).
    /// Sessions are platform-specific in case we need different behavior.
    /// </summary>
    public string Platform { get; set; } = string.Empty;
    
    /// <summary>
    /// Login key (secondary session token).
    /// Corresponds to LKEY field in TDF authentication response.
    /// Some Blaze operations may require both SESS and LKEY.
    /// </summary>
    public string? LoginKey { get; set; }
    
    /// <summary>
    /// Last time this session was used (UTC).
    /// Updated on each request that validates this token.
    /// Useful for session activity tracking.
    /// </summary>
    public DateTime LastUsedAt { get; set; } = DateTime.UtcNow;
    
    /// <summary>
    /// Whether this session is still valid.
    /// A session is valid if current time is before expiration time.
    /// </summary>
    public bool IsValid => DateTime.UtcNow < ExpiresAt;
    
    /// <summary>
    /// IP address that created this session (optional).
    /// Can be used for security checks (detect token theft).
    /// </summary>
    public string? IpAddress { get; set; }
}
