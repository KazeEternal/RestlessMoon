// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using RestlessMoon.ProtoSsl;

namespace RestlessMoon.Blaze.Server;

/// <summary>Configuration for the Blaze TCP server.</summary>
public class BlazeServerOptions
{
    /// <summary>The bypass certificate + key served on the SSL listeners.</summary>
    public BypassCertificate.Result? Certificate { get; set; }

    /// <summary>IP to bind listeners to. "0.0.0.0" binds all interfaces (recommended).</summary>
    public string BindAddress { get; set; } = "0.0.0.0";

    /// <summary>
    /// TLS ports the game may connect to. 44125 is the gosca cert URL port; 42127 is
    /// the Blaze redirector port used by other console Blaze titles. We listen on
    /// several so the capture reveals which the retail game actually dials.
    /// </summary>
    public int[] SslPorts { get; set; } = { 42127, 44125, 443, 10025, 10041 };

    /// <summary>Optional plain-TCP port for local testing (no TLS).</summary>
    public int PlainPort { get; set; } = 0;
    public bool EnablePlain => PlainPort > 0;

    public int MaxConnections { get; set; } = 256;
    public bool LogRawPackets { get; set; } = true;

    /// <summary>Address/port advertised back to the client by the redirector handler.</summary>
    public string AdvertisedHost { get; set; } = "127.0.0.1";
    /// <summary>
    /// Hostname advertised in the redirector's address (the HOST field). The client
    /// validates the reconnect cert's CN against THIS, so it must match the cert's
    /// subject CN (gosredirector.ea.com), not the raw IP.
    /// </summary>
    public string AdvertisedHostName { get; set; } = "gosredirector.ea.com";
    public int AdvertisedPort { get; set; } = 42127;
    public bool AdvertisedSecure { get; set; } = true;
    public string ServerName { get; set; } = "RestlessMoon";
}
