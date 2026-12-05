// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

namespace RestlessMoon.Dns;

/// <summary>How the DNS server treats queries it relays upstream.</summary>
public enum DnsMode
{
    /// <summary>Lan when this machine's address is private (home, Pi, LAN party), Public otherwise (VPS).</summary>
    Auto,
    /// <summary>No guards. Relays only for private/loopback clients; overrides are answered for anyone.</summary>
    Lan,
    /// <summary>Relays for anyone, with the anti-amplification guards (rate limit, no ANY, UDP size cap).</summary>
    Public
}

public sealed class DnsOptions
{
    public bool Enabled { get; set; } = true;
    public DnsMode Mode { get; set; } = DnsMode.Auto;
    public string BindAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 53;

    /// <summary>Where every name we don't override is relayed, tried in order.</summary>
    public List<string> Upstreams { get; set; } = new() { "8.8.8.8", "4.2.2.1" };

    /// <summary>The address our overrides answer with. Empty = the server's advertised address.</summary>
    public string AnswerIp { get; set; } = "";

    /// <summary>Names answered with <see cref="AnswerIp"/>. "*.ea.com" matches any name under ea.com.
    /// An entry may carry its own address: "name=1.2.3.4".</summary>
    public List<string> Overrides { get; set; } = new() { "*.ea.com" };

    /// <summary>Public mode: sustained queries per second allowed from one client address.</summary>
    public double RateLimitPerSecond { get; set; } = 20;
    /// <summary>Public mode: short burst allowed above the sustained rate.</summary>
    public double RateLimitBurst { get; set; } = 40;
    /// <summary>Public mode: larger UDP answers are replaced by "truncated, ask again over TCP".</summary>
    public int MaxUdpResponse { get; set; } = 512;

    public int UpstreamTimeoutMs { get; set; } = 2000;
    public int OverrideTtl { get; set; } = 60;
}
