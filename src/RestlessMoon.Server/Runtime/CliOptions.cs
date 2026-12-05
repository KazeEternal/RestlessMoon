// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

namespace RestlessMoon.Server.Runtime;

/// <summary>Command-line options for RestlessMoon.</summary>
public sealed class CliOptions
{
    public bool Headless { get; private set; }
    public bool Verbose { get; private set; }
    public bool ShowHelp { get; private set; }
    /// <summary>Overrides the HTTP port in settings when given.</summary>
    public int? DashboardPort { get; private set; }
    public int? HttpsPort { get; private set; }
    public bool NoDns { get; private set; }
    public string? DataDir { get; private set; }
    public int[]? BlazePorts { get; private set; }
    public int? DnsPort { get; private set; }
    public bool EnableHttp80 { get; private set; }
    public string Bind { get; private set; } = "0.0.0.0";
    public string? AdvertiseHost { get; private set; }
    public int AdvertisePort { get; private set; } = 42127;
    public string? CertSubject { get; private set; }
    public string? CertIssuer { get; private set; }

    public static CliOptions Parse(string[] args)
    {
        var o = new CliOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i].ToLowerInvariant();
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (a)
            {
                case "--headless": o.Headless = true; break;
                case "--http80": o.EnableHttp80 = true; break;
                case "-v": case "--verbose": o.Verbose = true; break;
                case "-h": case "--help": case "-?": o.ShowHelp = true; break;
                case "--dashboard-port": case "--http-port": if (int.TryParse(Next(), out var dp)) o.DashboardPort = dp; break;
                case "--https-port": if (int.TryParse(Next(), out var hp)) o.HttpsPort = hp; break;
                case "--no-dns": o.NoDns = true; break;
                case "--data-dir": o.DataDir = Next(); break;
                case "--blaze-ports": o.BlazePorts = (Next() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => int.TryParse(x.Trim(), out var n) ? n : 0).Where(n => n > 0).ToArray(); break;
                case "--dns-port": if (int.TryParse(Next(), out var dnp)) o.DnsPort = dnp; break;
                case "--bind": o.Bind = Next() ?? o.Bind; break;
                case "--advertise-host": o.AdvertiseHost = Next(); break;
                case "--advertise-port": if (int.TryParse(Next(), out var ap)) o.AdvertisePort = ap; break;
                case "--cert-subject": o.CertSubject = Next(); break;
                case "--cert-issuer": o.CertIssuer = Next(); break;
            }
        }
        return o;
    }

    public static void PrintHelp()
    {
        Console.WriteLine("RestlessMoon - EA Blaze server + traffic analyzer for FUSE");
        Console.WriteLine();
        Console.WriteLine("Usage: RestlessMoon.Server [options]");
        Console.WriteLine("  --headless              Run services with no web dashboard (console/file logs only)");
        Console.WriteLine("  --http80                Also serve QoS/redirector HTTP on port 80 (if free)");
        Console.WriteLine("  --http-port <n>         HTTP port: game endpoints + redirect to the admin site (default 8077)");
        Console.WriteLine("  --https-port <n>        Admin site HTTPS port (default 8443)");
        Console.WriteLine("  --no-dns                Don't start the built-in DNS server");
        Console.WriteLine("  --dns-port <n>          DNS port for this run (default from settings, 53)");
        Console.WriteLine("  --blaze-ports <a,b,..>  Blaze TLS ports (default 42127,44125,443,10025,10041)");
        Console.WriteLine("  --data-dir <path>       Where settings, admin accounts and certificates live (default ./data)");
        Console.WriteLine("  --bind <ip>             Bind address for Blaze listeners (default 0.0.0.0)");
        Console.WriteLine("  --advertise-host <ip>   IP returned to the game by the redirector (default: detected LAN IP)");
        Console.WriteLine("  --advertise-port <n>    Port returned to the game by the redirector (default 42127)");
        Console.WriteLine("  --cert-subject <dn>     Override bypass cert Subject DN");
        Console.WriteLine("  --cert-issuer <dn>      Override bypass cert Issuer DN");
        Console.WriteLine("  -v, --verbose           Debug-level logging (hex + TDF dumps)");
        Console.WriteLine("  -h, --help              Show this help");
    }
}
