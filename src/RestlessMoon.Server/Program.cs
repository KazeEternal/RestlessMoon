// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Net;
using System.Net.Sockets;
using RestlessMoon.Auth.Services;
using RestlessMoon.Blaze.Server;
using RestlessMoon.Dns;
using RestlessMoon.Logging;
using RestlessMoon.ProtoSsl;
using RestlessMoon.Server.Admin;
using RestlessMoon.Server.Runtime;
using System.Net.Security;
using System.Security.Authentication;
using Microsoft.AspNetCore.Server.Kestrel.Https;

var cli = CliOptions.Parse(args);
if (cli.ShowHelp) { CliOptions.PrintHelp(); return; }

Logger.ConfigureFileLogging(AppContext.BaseDirectory);
Logger.MinimumLogLevel = cli.Verbose ? Logger.LogLevel.Debug : Logger.LogLevel.Info;

Logger.Info("RestlessMoon - EA Blaze server + traffic analyzer for FUSE");
Logger.Info("Mode: {0}", cli.Headless ? "HEADLESS (no dashboard)" : "DASHBOARD");

string lanIp = ServerRuntime.DetectLanIp();
string advertiseHost = cli.AdvertiseHost ?? lanIp;

// Generate the ProtoSSL bypass certificate (and export the key for Wireshark).
// With --data-dir it lives there too, so the program folder can stay read-only (Linux service).
var certDir = cli.DataDir != null
    ? Path.Combine(Path.GetFullPath(cli.DataDir), "certs")
    : Path.Combine(AppContext.BaseDirectory, "certs");
// DNs extracted verbatim from Fuse's EBOOT (GOS 2011 CA + gosredirector.ea.com).
// ProtoSSL matches the issuer against its embedded CA and the subject CN against
// the resolved hostname, so both must match byte-for-byte.
BypassCertificate.Result cert;
if (cli.CertSubject is not null && cli.CertIssuer is not null)
    cert = BypassCertificate.Create(cli.CertSubject, cli.CertIssuer, certDir);
else
    cert = BypassCertificate.CreateForGosRedirector("gosredirector.ea.com", certDir);

var options = new BlazeServerOptions
{
    Certificate = cert,
    BindAddress = cli.Bind,
    AdvertisedHost = advertiseHost,
    AdvertisedHostName = "gosredirector.ea.com", // must match the served cert's CN
    AdvertisedPort = cli.AdvertisePort,
    AdvertisedSecure = true,
    ServerName = "RestlessMoon"
};
if (cli.BlazePorts is { Length: > 0 }) options.SslPorts = cli.BlazePorts;

var dataDir = Path.GetFullPath(cli.DataDir ?? Path.Combine(AppContext.BaseDirectory, "data"));
var settings = new SettingsStore(dataDir);
var adminCfg = settings.Current.Admin;
int httpPort = cli.DashboardPort ?? adminCfg.HttpPort;
int httpsPort = cli.HttpsPort ?? adminCfg.HttpsPort;
if (cli.DashboardPort != null || cli.HttpsPort != null)
{
    // Keep the redirect target in step with what we actually listen on.
    var s0 = settings.Clone();
    s0.Admin.HttpPort = httpPort; s0.Admin.HttpsPort = httpsPort;
    settings.Update(s0);
}

// Who may play: checked at every Blaze login.
BlazeDispatcher.LoginGate = a => PlayerAccess.Check(settings.Current.PlayerAccess, a);
// Quick match: crews and the "fill Friends Can Join lobbies" option.
var crews = new CrewStore(dataDir);
BlazeDispatcher.SameCrew = crews.SameCrew;
BlazeDispatcher.FillFriendsLobbies = () => settings.Current.Matchmaking.FillFriendsLobbies;

var auth = new AuthenticationService();
var runtime = new ServerRuntime(auth, options, cert, lanIp);
runtime.Start(); // auto-start services; the dashboard can stop/restart
DnsOptions DnsFor(AppSettings s)
{
    if (cli.DnsPort is not int p) return s.Dns;
    var copy = System.Text.Json.JsonSerializer.Deserialize<DnsOptions>(System.Text.Json.JsonSerializer.Serialize(s.Dns, SettingsStore.Json), SettingsStore.Json)!;
    copy.Port = p;
    return copy;
}
if (!cli.NoDns) runtime.ConfigureDns(DnsFor(settings.Current));
else Logger.Info("[DNS] not started (--no-dns)");

var accounts = new AdminAccounts(dataDir);
var mcpTokens = new RestlessMoon.Server.Mcp.McpTokens(dataDir);
var certs = new AdminCertificates(dataDir, lanIp);
if (!cli.Headless) certs.Configure(settings.Current.Admin.Certificate);

LiveFeed.HideIps = () => settings.Current.Admin.HidePlayerIps;
settings.Changed += (prev, next) =>
{
    string J(object o) => System.Text.Json.JsonSerializer.Serialize(o, SettingsStore.Json);
    if (!cli.NoDns && J(prev.Dns) != J(next.Dns)) runtime.ConfigureDns(DnsFor(next));
    if (!cli.Headless && J(prev.Admin.Certificate) != J(next.Admin.Certificate)) certs.Configure(next.Admin.Certificate);
};

PrintSetupBanner(lanIp, cli);

// ---- Web host: game HTTP endpoints (QoS/redirector) + (unless headless) the admin site ----
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory  // find wwwroot (copied to output) regardless of cwd
});
builder.Logging.ClearProviders();
builder.Services.AddSingleton(auth);
builder.Services.AddSingleton(runtime);
builder.Services.AddSingleton(settings);
builder.Services.AddControllers();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
if (!cli.Headless) builder.Services.AddAdminAuth(accounts);

bool want80 = cli.EnableHttp80 || (!cli.Headless && settings.Current.Admin.Certificate.Mode == CertificateMode.LetsEncrypt);
builder.WebHost.ConfigureKestrel(k =>
{
    k.ListenAnyIP(httpPort);
    if (!cli.Headless)
    {
        k.ListenAnyIP(httpsPort, lo => lo.UseHttps(new TlsHandshakeCallbackOptions
        {
            OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = certs.Context,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            })
        }));
    }
    if (want80 && httpPort != 80 && PortIsFree(80)) k.ListenAnyIP(80); // QoS/redirector over HTTP, ACME challenges
    else if (want80 && httpPort != 80) Logger.Warning("[Web] Port 80 busy - QoS/HTTP and Let's Encrypt challenges unavailable on :80");
});

var app = builder.Build();
app.UseWebSockets();

if (!cli.Headless)
{
    LiveFeed.Wire();
    RestlessMoon.Server.Mcp.McpEndpoint.UseMcp(app, settings, mcpTokens, runtime, crews);   // own token auth, before the cookie login
    app.UseAdminGuards(settings, certs);
    app.UseAuthentication();
    app.UseAdminLoginGate();
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.Map("/ws", LiveFeed.HandleAsync);
    app.MapAdminApi(accounts, settings, certs, mcpTokens, crews);

    Logger.Info("[Web] Admin site: https://localhost:{0}/  (and https://{1}:{0}/ from {2})", httpsPort, lanIp,
        settings.Current.Admin.AllowFrom switch
        {
            AdminAllowFrom.Local => "this machine only",
            AdminAllowFrom.Private => "the LAN / VPN",
            _ => "anywhere"
        });
    if (accounts.NeedsSetup)
    {
        Logger.Warning("");
        Logger.Warning("  FIRST RUN: open the admin site and create the owner account with this setup code:");
        Logger.Warning("      {0}", accounts.SetupCode!);
        Logger.Warning("  (also saved in {0})", Path.Combine(dataDir, "setup-code.txt"));
        Logger.Warning("");
    }
}
else
{
    // Headless: no admin site. Only the game's HTTP endpoints are served.
    app.Use(async (ctx, next) =>
    {
        var p = ctx.Request.Path;
        if (p.StartsWithSegments("/qos") || p.StartsWithSegments("/redirector") || p.StartsWithSegments("/game")) await next();
        else ctx.Response.StatusCode = 404;
    });
}
app.MapControllers();

app.Run();

// ---------------- helpers ----------------

static bool PortIsFree(int port)
{
    try { var l = new TcpListener(IPAddress.Any, port); l.Start(); l.Stop(); return true; }
    catch { return false; }
}

void PrintSetupBanner(string ip, CliOptions c)
{
    Logger.Info("");
    Logger.Info("  Server LAN IP      : {0}", ip);
    Logger.Info("  Blaze TLS ports    : {0}", string.Join(", ", options.SslPorts));
    Logger.Info("  Advertised to game : {0}:{1}", options.AdvertisedHost, options.AdvertisedPort);
    Logger.Info("  Cert (PEM)         : {0}", cert.CertPemPath);
    Logger.Info("  Private key (PEM)  : {0}  <-- load into Wireshark to decrypt", cert.KeyPemPath);
    Logger.Info("");
    if (runtime.Dns?.IsRunning == true)
        Logger.Info("  PS3 setup: set the PS3's Primary DNS to {0} (built-in DNS, {1} mode).", ip, runtime.Dns.EffectiveMode);
    else
        Logger.Info("  PS3 setup: point DNS for *.ea.com at {0} (AdGuard Home / Pi-hole / router).", ip);
    if (!c.Headless) Logger.Info("  Full setup guide on the admin site's Setup tab.");
    Logger.Info("");
}
