// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using RestlessMoon.Auth.Services;
using RestlessMoon.Blaze.Server;
using RestlessMoon.Dns;
using RestlessMoon.Logging;
using RestlessMoon.ProtoSsl;

namespace RestlessMoon.Server.Runtime;

/// <summary>
/// Holds the running Blaze services so the dashboard control endpoints can start
/// and stop them, and exposes the config/status the UI displays.
/// </summary>
public sealed class ServerRuntime
{
    public BlazeServerOptions Options { get; }
    public BypassCertificate.Result Certificate { get; }
    public BlazeServer? Blaze { get; private set; }
    public BlazeDispatcher? Dispatcher { get; private set; }
    public DnsServer? Dns { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public string LanIp { get; }

    private readonly AuthenticationService _auth;

    public ServerRuntime(AuthenticationService auth, BlazeServerOptions options, BypassCertificate.Result cert, string lanIp)
    {
        _auth = auth;
        Options = options;
        Certificate = cert;
        LanIp = lanIp;
    }

    public bool IsRunning => Blaze?.IsRunning == true;

    public void Start()
    {
        if (IsRunning) return;
        var dispatcher = new BlazeDispatcher(_auth, Options);
        Dispatcher = dispatcher;
        Blaze = new BlazeServer(Options, dispatcher);
        Blaze.Start();
        StartedAt = DateTimeOffset.Now;
    }

    public void Stop()
    {
        Blaze?.Stop();
        Blaze = null;
        Dispatcher = null;
        StartedAt = null;
    }

    /// <summary>(Re)starts the DNS server with new options; stops it when disabled.</summary>
    public void ConfigureDns(DnsOptions o)
    {
        lock (_dnsGate)
        {
            Dns?.Stop();
            Dns = null;
            if (!o.Enabled) { Logger.Info("[DNS] disabled in settings"); return; }
            Dns = new DnsServer(o, Options.AdvertisedHost, LanIp);
            Dns.Start();
        }
    }

    private readonly object _dnsGate = new();

    /// <summary>Closes a player's Blaze connection; the normal disconnect cleanup runs
    /// (playgroup leave, game removal / host migration).</summary>
    public bool Disconnect(long blazeId)
    {
        var conns = Blaze?.Connections.Where(c => c.BlazeId == blazeId).ToList() ?? new();
        foreach (var c in conns) c.Dispose();
        return conns.Count > 0;
    }

    public object DnsStatus() => new
    {
        enabled = Dns != null,
        running = Dns?.IsRunning ?? false,
        error = Dns?.StartError,
        mode = Dns?.EffectiveMode.ToString(),
        configuredMode = Dns?.Options.Mode.ToString(),
        port = Dns?.Options.Port,
        counts = DnsHub.Counts()
    };

    public object StatusSnapshot() => new
    {
        running = IsRunning,
        startedAt = StartedAt,
        activeConnections = Blaze?.ActiveConnections ?? 0,
        games = BlazeDispatcher.AdminGames().Count,
        dns = new { enabled = Dns != null, running = Dns?.IsRunning ?? false, mode = Dns?.EffectiveMode.ToString(), error = Dns?.StartError },
        sslPorts = Options.SslPorts,
        bind = Options.BindAddress,
        advertise = new { host = Options.AdvertisedHost, port = Options.AdvertisedPort, secure = Options.AdvertisedSecure },
        lanIp = LanIp,
        cert = new { subjectPath = Certificate.CertPemPath, keyPath = Certificate.KeyPemPath }
    };

    /// <summary>Best guess at this machine's primary LAN IPv4, for the setup guide.</summary>
    public static string DetectLanIp()
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect("8.8.8.8", 65530);
            if (s.LocalEndPoint is IPEndPoint ep) return ep.Address.ToString();
        }
        catch { /* fall through */ }

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                    return ua.Address.ToString();
        }
        return "127.0.0.1";
    }
}
