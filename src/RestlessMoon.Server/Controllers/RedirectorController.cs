// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using Microsoft.AspNetCore.Mvc;
using RestlessMoon.Logging;
using RestlessMoon.Auth.Services;

namespace RestlessMoon.Server.Controllers;

/// <summary>
/// EA Blaze Redirector endpoint - returns list of available Blaze servers
/// </summary>
[ApiController]
[Route("[controller]")]
public class RedirectorController : ControllerBase
{
    private readonly AuthenticationService _authService;

    public RedirectorController(AuthenticationService authService)
    {
        _authService = authService;
    }
    /// <summary>
    /// Main redirector endpoint - game connects here first
    /// EA Protocol: HTTPS GET/POST to gosredirector.ea.com:44125/redirector
    /// Returns: List of available Blaze servers with IP:Port
    /// </summary>
    [HttpGet]
    [HttpPost]
    public IActionResult GetServers()
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using (Logger.BeginScope($"redirector-{clientIp}"))
        {
            Logger.Info("🎯 Redirector request from {0}", clientIp);

            // TODO: Implement proper Blaze protocol response format (TDF encoded)
            // Expected TDF Response Fields:
            //   - ADDR (uint32) - Server IP address (network byte order)
            //   - PORT (uint16) - Server port (44125)
            //   - SECU (bool) - Security enabled (true = SSL/TLS)
            //   - STAT (uint8) - Server status (1 = UP, 0 = DOWN)
            //   - NAME (string) - Server name
            //   - REGN (string) - Region code (e.g., "us-east")
            //   - LOAD (uint32) - Server load/population
            //
            // MUST use BlazePacket.Serialize() to encode response
            // Reference: docs/BLAZE_PROTOCOL_REQUIREMENTS.md
            //
            // For now, return JSON for testing

            var response = new
            {
                servers = new[]
                {
                    new
                    {
                        address = "127.0.0.1",
                        port = 44125,
                        name = "RestlessMoon FUSE Server",
                        region = "local",
                        population = 0,
                        secure = true,
                        status = "UP"
                    }
                },
                timestamp = DateTime.UtcNow,
                protocol_version = "blaze-3.15"
            };

            return Ok(response);
        }
    }

    /// <summary>
    /// Blaze authentication endpoint
    /// Component: 0x0001 (Authentication), Command: 0x0001 (Login)
    /// </summary>
    [HttpPost("auth")]
    public IActionResult Authenticate([FromBody] AuthRequest request)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        using (Logger.BeginScope($"auth-{request.Email}"))
        {
            Logger.Info("🔐 Auth request for user: {0} from {1}", request.Email ?? "<anonymous>", clientIp ?? "unknown");

            // Validate inputs
            if (string.IsNullOrWhiteSpace(request.Email))
            {
                Logger.Warning("❌ Authentication failed: Email is required");
                return BadRequest(new { error = "Email is required" });
            }

            if (string.IsNullOrWhiteSpace(request.Password))
            {
                Logger.Warning("❌ Authentication failed: Password is required");
                return BadRequest(new { error = "Password is required" });
            }

            // Authenticate or auto-register user (Phase 1: simple mode)
            var platform = request.Platform ?? "PS3";
            var (success, user, errorMessage) = _authService.Authenticate(
                request.Email,
                request.Password,
                platform
            );

            if (!success || user == null)
            {
                Logger.Warning("❌ Authentication failed for {0}: {1}", request.Email, errorMessage);
                return Unauthorized(new { error = errorMessage ?? "Authentication failed" });
            }

            // Create session token
            var session = _authService.CreateSession(user, clientIp);

            Logger.Info("✅ Authentication succeeded for {0} (BlazeID: {1}, Platform: {2})", 
                user.Email, user.BlazeId, user.Platform);

            // TODO: Convert to TDF-encoded Blaze packet (BlazePacket.Serialize)
            // For now, return JSON with Blaze-compatible field names
            //
            // Expected Response TDF Fields:
            //   - SESS (string) - Session token/ticket for subsequent requests
            //   - UID (uint64) - User Blaze ID (unique identifier)
            //   - PLAT (string) - Platform confirmed
            //   - NAME (string) - Persona/display name
            //   - MAIL (string) - Email address confirmed
            //   - LKEY (string) - Login key (session key)
            //
            // Reference: docs/BLAZE_PROTOCOL_REQUIREMENTS.md#authentication-system

            var response = new
            {
                success = true,
                sess = session.Token,           // Session token (SESS)
                uid = user.BlazeId,             // User Blaze ID (UID)
                plat = user.Platform,           // Platform (PLAT)
                name = user.DisplayName,        // Persona (NAME)
                mail = user.Email,              // Email (MAIL)
                lkey = session.LoginKey,        // Login key (LKEY)
                created = user.CreatedAt == user.LastLoginAt, // Is this a new account?
                login_count = user.LoginCount + 1
            };

            return Ok(response);
        }
    }

    /// <summary>
    /// Terms of Service endpoint
    /// Component: 0x0001 (Authentication), Command: 0x000C (GetTermsOfService)
    /// </summary>
    [HttpGet("tos")]
    public IActionResult GetTermsOfService()
    {
        // TODO: Implement Terms of Service retrieval
        // Expected by: BlazeLoginSystem::getTermsOfServiceCb
        //
        // Response TDF Fields:
        //   - TOS_TEXT (string) - Full terms of service text
        //   - TOS_LENGTH (uint32) - Content length
        //
        // For private server: Can return empty/minimal TOS

        Logger.Info("📜 Terms of Service requested");
        
        return Ok(new
        {
            tos_text = "RestlessMoon Private Server - Terms of Service\n\nBy using this server, you agree to follow community guidelines.",
            tos_length = 103,
            message = "⚠️ STUB: Minimal TOS"
        });
    }

    /// <summary>
    /// Privacy Policy endpoint
    /// Component: 0x0001 (Authentication), Command: 0x000D (GetPrivacyPolicy)
    /// </summary>
    [HttpGet("privacy")]
    public IActionResult GetPrivacyPolicy()
    {
        // TODO: Implement Privacy Policy retrieval
        // Expected by: BlazeLoginSystem::getPrivacyPolicyCb
        //
        // Response TDF Fields:
        //   - PRIV_TEXT (string) - Full privacy policy text
        //   - PRIV_LENGTH (uint32) - Content length

        Logger.Info("🔒 Privacy Policy requested");
        
        return Ok(new
        {
            priv_text = "RestlessMoon Private Server - Privacy Policy\n\nWe do not collect or store personal data.",
            priv_length = 85,
            message = "⚠️ STUB: Minimal privacy policy"
        });
    }
}

public record AuthRequest(string? Email, string? Password, string? Platform);
