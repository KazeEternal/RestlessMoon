// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using Microsoft.AspNetCore.Mvc;
using RestlessMoon.Logging;

namespace RestlessMoon.Server.Controllers;

/// <summary>
/// Admin endpoints for server management
/// </summary>
[ApiController]
[Route("[controller]")]
public class AdminController : ControllerBase
{
    private static readonly DateTimeOffset _startTime = DateTimeOffset.Now;

    [HttpGet("status")]
    public IActionResult GetStatus()
    {
        Logger.Debug("Admin status request");
        
        var uptime = DateTimeOffset.Now - _startTime;
        
        return Ok(new
        {
            server_name = "RestlessMoon",
            version = "0.1.0",
            uptime = new
            {
                total_seconds = uptime.TotalSeconds,
                formatted = $"{(int)uptime.TotalHours}h {uptime.Minutes}m {uptime.Seconds}s"
            },
            active_sessions = 0, // TODO: Track sessions
            active_lobbies = 0,   // TODO: Track lobbies
            total_players = 0,
            status = "development",
            log_file = Logger.SessionLogPath
        });
    }

    [HttpGet("config")]
    public IActionResult GetConfig()
    {
        Logger.Debug("Admin config request");
        
        return Ok(new
        {
            blaze_port = 44125,
            http_port = 5000,
            tls_enabled = true,
            max_players_per_lobby = 4,
            allow_anonymous = true,
            log_level = Logger.MinimumLogLevel.ToString()
        });
    }

    [HttpGet("logs/latest")]
    public IActionResult GetLatestLogPath()
    {
        return Ok(new
        {
            log_path = Logger.SessionLogPath,
            exists = Logger.SessionLogPath != null && System.IO.File.Exists(Logger.SessionLogPath)
        });
    }
}
