// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using Microsoft.AspNetCore.Mvc;
using RestlessMoon.Logging;

namespace RestlessMoon.Server.Controllers;

/// <summary>
/// QoS (Quality of Service) endpoints for NAT traversal and network detection
/// Required by FUSE for P2P connection establishment
/// </summary>
[ApiController]
[Route("[controller]")]
public class QosController : ControllerBase
{
    /// <summary>
    /// QoS measurement endpoint
    /// Used by: BlazeCore::onQosPingSiteLatencyRetrieved
    /// URL format: http://server:port/qos/qos?vers={version}
    /// </summary>
    [HttpGet("qos")]
    [HttpPost("qos")]
    public IActionResult MeasureQos([FromQuery] int vers = 1)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using (Logger.BeginScope($"qos-{clientIp}"))
        {
            Logger.Info("📊 QoS measurement from {0} (vers={1})", clientIp, vers);

            // TODO: Implement real QoS measurement
            // 
            // Should measure:
            //   1. Round-trip latency (ping) in milliseconds
            //   2. Available bandwidth (optional)
            //   3. Packet loss percentage (optional)
            //   4. Jitter (optional)
            //
            // Expected Response Format:
            //   {
            //     "ping": 45,           // Latency in ms
            //     "bandwidth": 5000,    // kbps (optional)
            //     "packetLoss": 0.01,   // Percentage (optional)
            //     "jitter": 5           // ms variation (optional)
            //   }
            //
            // For testing/LAN: Return optimistic values

            return Ok(new
            {
                ping = 15,
                bandwidth = 10000,
                packetLoss = 0.0,
                jitter = 2,
                server_time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                region = "local",
                message = "⚠️ STUB: Hardcoded optimal QoS values"
            });
        }
    }

    /// <summary>
    /// NAT type detection endpoint (firetype)
    /// URL format: http://server:port/qos/firetype?vers={version}
    /// </summary>
    [HttpGet("firetype")]
    [HttpPost("firetype")]
    public IActionResult DetectFireType([FromQuery] int vers = 1)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var clientPort = HttpContext.Connection.RemotePort;
        
        using (Logger.BeginScope($"firetype-{clientIp}"))
        {
            Logger.Info("🔥 NAT type detection from {0}:{1} (vers={2})", clientIp, clientPort, vers);

            // TODO: Implement real NAT type detection
            //
            // NAT Types (from most to least permissive):
            //   1. OPEN - No NAT or full cone NAT
            //      - Can accept connections from any external host
            //      - Best for P2P gaming
            //
            //   2. MODERATE - Restricted cone or port-restricted cone NAT  
            //      - Can accept connections from hosts it has contacted
            //      - Works with most P2P games
            //
            //   3. STRICT - Symmetric NAT
            //      - Different external port for each destination
            //      - Difficult for P2P, may require relay
            //
            // Detection Method:
            //   1. STUN protocol (RFC 5389)
            //   2. Multiple binding requests to different servers
            //   3. Compare external IP:port combinations
            //
            // UPnP Enhancement:
            //   - Check for UPnP IGD support
            //   - If available, can "promote" MODERATE → OPEN
            //   - Game shows: "successful UPnP port mapping"
            //
            // Expected Response:
            //   {
            //     "fireType": "OPEN",     // OPEN, MODERATE, STRICT
            //     "upnp": true,           // UPnP available
            //     "natType": 1,           // Numeric code
            //     "externalIP": "1.2.3.4",
            //     "externalPort": 3074
            //   }

            Logger.Debug("NAT type: OPEN, IP: {0}, Port: {1}", clientIp, clientPort);
            
            return Ok(new
            {
                fireType = "OPEN",
                nat_type = "open",
                upnp = true,
                upnp_available = true,
                natType = 1,
                external_ip = clientIp,
                externalIP = clientIp,
                external_port = clientPort,
                externalPort = clientPort,
                message = "⚠️ STUB: Always returns OPEN NAT for testing"
            });
        }
    }

    /// <summary>
    /// Firewall detection endpoint
    /// URL format: http://server:port/qos/firewall?vers={version}
    /// </summary>
    [HttpGet("firewall")]
    [HttpPost("firewall")]
    public IActionResult DetectFirewall([FromQuery] int vers = 1)
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using (Logger.BeginScope($"firewall-{clientIp}"))
        {
            Logger.Info("🛡️ Firewall detection from {0} (vers={1})", clientIp, vers);

            // TODO: Implement firewall detection
            //
            // Tests whether client can:
            //   1. Receive unsolicited inbound connections
            //   2. Accept connections on game ports
            //   3. Respond to external probes
            //
            // Detection Method:
            //   1. Ask client to open a listening port
            //   2. Attempt connection from server
            //   3. If connection succeeds → not firewalled
            //   4. If connection fails → firewalled
            //
            // Expected Response:
            //   {
            //     "firewalled": false,    // Can receive connections
            //     "canReceive": true,     // Can accept P2P
            //     "blockedPorts": []      // List of blocked ports
            //   }

            return Ok(new
            {
                firewalled = false,
                canReceive = true,
                ports_open = true,
                udp_accessible = true,
                tcp_accessible = true,
                blockedPorts = new int[] { },
                message = "⚠️ STUB: Always reports no firewall"
            });
        }
    }

    /// <summary>
    /// Peer address exchange for P2P connection
    /// URL format: http://server:port/qos/getPeerAddress?myIP={ip}&myPort={port}&version=1.0
    /// </summary>
    [HttpGet("getPeerAddress")]
    [HttpPost("getPeerAddress")]
    public IActionResult GetPeerAddress(
        [FromQuery] string? myIP, 
        [FromQuery] int myPort, 
        [FromQuery] string version = "1.0")
    {
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using (Logger.BeginScope($"peer-{clientIp}"))
        {
            Logger.Info("🔗 Peer address request from {0}:{1}", myIP ?? clientIp, myPort);

            // TODO: Implement P2P address exchange
            //
            // Purpose: Help peers discover each other's external addresses for P2P
            //
            // Process:
            //   1. Client reports its perceived local IP and port
            //   2. Server sees client's actual external IP and port
            //   3. Server returns external address to client
            //   4. Client uses this for P2P NAT traversal
            //
            // Use Case:
            //   - Client behind NAT doesn't know its external IP
            //   - Server acts as STUN server
            //   - Clients exchange addresses via Blaze
            //   - Direct P2P connection established
            //
            // Expected Response:
            //   {
            //     "peerIP": "203.0.113.5",  // External IP
            //     "peerPort": 3074,         // External port (may differ from myPort)
            //     "natType": "OPEN",        // From firetype
            //     "localIP": myIP,          // Echo back
            //     "localPort": myPort       // Echo back
            //   }

            return Ok(new
            {
                peerIP = clientIp,
                peerPort = myPort,
                natType = "OPEN",
                localIP = myIP ?? clientIp,
                localPort = myPort,
                version = version,
                message = "⚠️ STUB: Returns client IP as external address"
            });
        }
    }
}
