// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using RestlessMoon.Blaze.Server;
using RestlessMoon.Dns;
using RestlessMoon.Logging;
using RestlessMoon.Server.Runtime;

namespace RestlessMoon.Server.Admin;

/// <summary>
/// The admin site: who may reach it (AllowFrom), HTTPS redirect, login cookies,
/// CSRF guard, security headers, and the JSON API behind the dashboard.
/// Game HTTP endpoints (/qos, /redirector, /game) are left alone: the PS3 uses
/// plain HTTP and has no login.
/// </summary>
public static class AdminWeb
{
    public const string CookieName = "rm_admin";
    private const string StampClaim = "rm_stamp";

    private static readonly string[] GamePrefixes = { "/qos", "/redirector", "/game" };
    private static readonly string[] PublicPaths = { "/login.html", "/login.js", "/style.css", "/favicon.ico" };

    public static void AddAdminAuth(this IServiceCollection services, AdminAccounts accounts)
    {
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.Cookie.Name = CookieName;
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                o.ExpireTimeSpan = TimeSpan.FromHours(12);
                o.SlidingExpiration = true;
                o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
                o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
                o.Events.OnValidatePrincipal = async ctx =>
                {
                    var name = ctx.Principal?.Identity?.Name ?? "";
                    var stamp = ctx.Principal?.FindFirst(StampClaim)?.Value ?? "";
                    if (accounts.Validate(name, stamp) == null)
                    {
                        ctx.RejectPrincipal();
                        await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    }
                };
            });
        services.AddAuthorization();
    }

    private static bool IsGamePath(PathString p) => GamePrefixes.Any(g => p.StartsWithSegments(g, StringComparison.OrdinalIgnoreCase));

    internal static bool Allowed(AdminAllowFrom mode, IPAddress? ip)
    {
        if (ip == null) return false;
        return mode switch
        {
            AdminAllowFrom.Any => true,
            AdminAllowFrom.Private => AddressClass.IsPrivate(ip),
            _ => AddressClass.IsLoopback(ip)
        };
    }

    /// <summary>Everything before authentication: game passthrough, ACME challenge, access + HTTPS + CSRF guards.</summary>
    public static void UseAdminGuards(this WebApplication app, SettingsStore settings, AdminCertificates certs)
    {
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            if (IsGamePath(path)) { await next(); return; }

            if (path.StartsWithSegments("/.well-known/acme-challenge", out var rest))
            {
                var token = rest.Value?.Trim('/') ?? "";
                if (certs.AcmeChallenges.TryGetValue(token, out var keyAuth))
                {
                    ctx.Response.ContentType = "application/octet-stream";
                    await ctx.Response.WriteAsync(keyAuth);
                }
                else ctx.Response.StatusCode = 404;
                return;
            }

            var a = settings.Current.Admin;
            if (!Allowed(a.AllowFrom, ctx.Connection.RemoteIpAddress))
            {
                ctx.Response.StatusCode = 404;   // don't advertise that an admin site exists
                return;
            }
            if (a.RequireHttps && !ctx.Request.IsHttps)
            {
                if (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method))
                {
                    var host = ctx.Request.Host.Host;
                    if (host.Contains(':') && !host.StartsWith('[')) host = "[" + host + "]";
                    ctx.Response.Redirect($"https://{host}:{a.HttpsPort}{ctx.Request.PathBase}{path}{ctx.Request.QueryString}");
                }
                else ctx.Response.StatusCode = 400;
                return;
            }

            var h = ctx.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self' ws: wss:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
            h["Cache-Control"] = "no-store";
            if (ctx.Request.IsHttps && a.Certificate.Mode != CertificateMode.SelfSigned)
                h["Strict-Transport-Security"] = "max-age=15552000";

            // CSRF: state-changing API calls must carry a header a cross-site form can't set.
            if (path.StartsWithSegments("/api") && !HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
                && ctx.Request.Headers["X-RM"] != "1")
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            await next();
        });
    }

    /// <summary>After authentication: everything but the login page and /api/auth needs a logged-in admin.</summary>
    public static void UseAdminLoginGate(this WebApplication app)
    {
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            if (IsGamePath(path) || PublicPaths.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase))
                || path.StartsWithSegments("/api/auth"))
            {
                await next();
                return;
            }
            if (ctx.User.Identity?.IsAuthenticated != true)
            {
                if (path.StartsWithSegments("/api") || path.StartsWithSegments("/ws")) ctx.Response.StatusCode = 401;
                else ctx.Response.Redirect("/login.html");
                return;
            }
            await next();
        });
    }

    private static AdminRole RoleOf(HttpContext ctx)
        => Enum.TryParse<AdminRole>(ctx.User.FindFirst(ClaimTypes.Role)?.Value, out var r) ? r : AdminRole.Viewer;

    private static string Who(HttpContext ctx) => ctx.User.Identity?.Name ?? "?";

    private static bool AtLeast(HttpContext ctx, AdminRole need)
        => need switch { AdminRole.Owner => RoleOf(ctx) == AdminRole.Owner, AdminRole.Admin => RoleOf(ctx) != AdminRole.Viewer, _ => true };

    private static IResult Forbidden(string why) => Results.Json(new { error = why }, statusCode: 403);
    private static IResult Bad(string why) => Results.Json(new { error = why }, statusCode: 400);

    public sealed record LoginBody(string? Username, string? Password);
    public sealed record SetupBody(string? Code, string? Username, string? Password);
    public sealed record NewAdminBody(string? Username, string? Password, AdminRole Role);
    public sealed record RoleBody(AdminRole Role);
    public sealed record PasswordBody(string? Current, string? Password);
    public sealed record EntryBody(string? Entry, long? DisconnectBlazeId);
    public sealed record CrewBody(string? Name, List<string>? Members);
    public sealed record McpConfigBody(bool Enabled, AdminAllowFrom AllowFrom);
    public sealed record McpTokenBody(string? Name, McpScope Scope);

    public static void MapAdminApi(this WebApplication app, AdminAccounts accounts, SettingsStore settings, AdminCertificates certs,
        RestlessMoon.Server.Mcp.McpTokens mcpTokens, CrewStore crews)
    {
        // ---------------- auth
        app.MapGet("/api/auth/state", (HttpContext ctx) => Results.Json(new
        {
            needsSetup = accounts.NeedsSetup,
            user = ctx.User.Identity?.IsAuthenticated == true ? new { name = Who(ctx), role = RoleOf(ctx).ToString() } : null
        }));

        app.MapPost("/api/auth/setup", async (HttpContext ctx, SetupBody b) =>
        {
            var err = accounts.CreateFirst(b.Code ?? "", b.Username ?? "", b.Password ?? "");
            if (err != null) return Bad(err);
            await SignIn(ctx, accounts.Find(b.Username!)!);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/auth/login", async (HttpContext ctx, LoginBody b) =>
        {
            var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
            var acct = accounts.Verify(b.Username ?? "", b.Password ?? "", ip, out var err);
            if (acct == null)
            {
                await Task.Delay(Random.Shared.Next(200, 600));
                return Results.Json(new { error = err }, statusCode: 401);
            }
            await SignIn(ctx, acct);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/auth/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/account/password", (HttpContext ctx, PasswordBody b) =>
        {
            var err = accounts.SetPassword(Who(ctx), b.Current ?? "", b.Password ?? "");
            if (err != null) return Bad(err);
            Logger.Info("[Admin] '{0}' changed their password", Who(ctx));
            return Results.Json(new { ok = true });   // the old cookie is now invalid; the page logs in again
        });

        // ---------------- server
        app.MapGet("/api/status", (HttpContext ctx, ServerRuntime rt) => Results.Json(new
        {
            server = rt.StatusSnapshot(),
            me = new { name = Who(ctx), role = RoleOf(ctx).ToString() }
        }));
        app.MapGet("/api/setup", (ServerRuntime rt) =>
        {
            var d = settings.Current.Dns;
            return Results.Json(new
            {
                lanIp = rt.LanIp,
                answerIp = string.IsNullOrWhiteSpace(d.AnswerIp) ? rt.Options.AdvertisedHost : d.AnswerIp,
                dns = rt.DnsStatus(),
                overrides = d.Overrides,
                sslPorts = rt.Options.SslPorts
            });
        });
        app.MapPost("/api/control/start", (HttpContext ctx, ServerRuntime rt) =>
        {
            if (!AtLeast(ctx, AdminRole.Admin)) return Forbidden("Viewers can't start or stop the server.");
            Logger.Warning("[Admin] {0} started the Blaze server", Who(ctx));
            rt.Start();
            return Results.Json(rt.StatusSnapshot());
        });
        app.MapPost("/api/control/stop", (HttpContext ctx, ServerRuntime rt) =>
        {
            if (!AtLeast(ctx, AdminRole.Admin)) return Forbidden("Viewers can't start or stop the server.");
            Logger.Warning("[Admin] {0} stopped the Blaze server", Who(ctx));
            rt.Stop();
            return Results.Json(rt.StatusSnapshot());
        });

        // ---------------- lobbies + players
        app.MapGet("/api/lobbies", () => Results.Json(new
        {
            games = BlazeDispatcher.AdminGames(),
            playgroups = BlazeDispatcher.AdminPlaygroups(),
            searches = BlazeDispatcher.AdminMatchmaking().Select(m => new { id = m.Id, blazeId = m.BlazeId, name = m.Name, started = m.Started, rules = m.Rules }),
            placements = BlazeDispatcher.AdminPlacements().Select(p => new { blazeId = p.BlazeId, name = p.Name, gameId = p.GameId, until = p.Until, admin = p.Admin }),
            online = BlazeDispatcher.AdminPlayers().Where(p => p.Online).Select(p => new { p.BlazeId, p.Name, p.GameId }),
            crews = crews.List(),
            fillFriendsLobbies = settings.Current.Matchmaking.FillFriendsLobbies
        }));

        app.MapPost("/api/games/{gid}/place/{pid}", (HttpContext ctx, ulong gid, long pid, ServerRuntime rt) =>
        {
            if (!AtLeast(ctx, AdminRole.Admin)) return Forbidden("Viewers can't place players.");
            if (rt.Dispatcher == null) return Bad("The Blaze server is stopped.");
            return Results.Json(new { ok = true, note = rt.Dispatcher.AdminPlacePlayer(pid, gid, Who(ctx)) });
        });

        app.MapDelete("/api/placements/{pid}", (HttpContext ctx, long pid) =>
        {
            if (!AtLeast(ctx, AdminRole.Admin)) return Forbidden("Viewers can't change placements.");
            return BlazeDispatcher.AdminCancelPlacement(pid) ? Results.Json(new { ok = true }) : Results.NotFound();
        });

        // ---------------- crews
        app.MapPost("/api/crews", (HttpContext ctx, CrewBody b) =>
        {
            if (!AtLeast(ctx, AdminRole.Admin)) return Forbidden("Viewers can't change crews.");
            var err = crews.Save(b.Name ?? "", b.Members ?? new(), Who(ctx));
            if (err != null) return Bad(err);
            Logger.Warning("[Admin] {0} saved crew '{1}': {2}", Who(ctx), b.Name?.Trim() ?? "", string.Join(", ", b.Members ?? new()));
            return Results.Json(new { ok = true });
        });

        app.MapDelete("/api/crews/{name}", (HttpContext ctx, string name) =>
        {
            if (!AtLeast(ctx, AdminRole.Admin)) return Forbidden("Viewers can't change crews.");
            if (!crews.Delete(name)) return Results.NotFound();
            Logger.Warning("[Admin] {0} deleted crew '{1}'", Who(ctx), name);
            return Results.Json(new { ok = true });
        });

        app.MapGet("/api/players", () =>
        {
            bool hide = settings.Current.Admin.HidePlayerIps;
            var players = BlazeDispatcher.AdminPlayers().Select(p => hide ? p with { LastIp = "" } : p).ToList();
            var pa = settings.Current.PlayerAccess;
            return Results.Json(new { players, access = new { mode = pa.Mode.ToString(), banned = pa.Banned, allowed = pa.Allowed }, hideIps = hide });
        });

        app.MapPost("/api/games/{gid}/close", (HttpContext ctx, ulong gid, ServerRuntime rt) =>
        {
            if (!AtLeast(ctx, AdminRole.Admin)) return Forbidden("Viewers can't close games.");
            if (rt.Dispatcher == null) return Bad("The Blaze server is stopped.");
            return rt.Dispatcher.AdminCloseGame(gid, Who(ctx)) ? Results.Json(new { ok = true }) : Results.NotFound();
        });

        app.MapPost("/api/games/{gid}/players/{pid}/remove", (HttpContext ctx, ulong gid, long pid, ServerRuntime rt) =>
        {
            if (!AtLeast(ctx, AdminRole.Admin)) return Forbidden("Viewers can't remove players.");
            if (rt.Dispatcher == null) return Bad("The Blaze server is stopped.");
            return rt.Dispatcher.AdminRemoveFromGame(gid, pid, Who(ctx)) ? Results.Json(new { ok = true }) : Results.NotFound();
        });

        app.MapPost("/api/players/{id}/disconnect", (HttpContext ctx, long id, ServerRuntime rt) =>
        {
            if (!AtLeast(ctx, AdminRole.Admin)) return Forbidden("Viewers can't disconnect players.");
            Logger.Warning("[Admin] {0} disconnected player {1}", Who(ctx), id);
            return rt.Disconnect(id) ? Results.Json(new { ok = true }) : Results.NotFound();
        });

        // ---------------- player access lists
        app.MapPost("/api/access/{list}/{op}", (HttpContext ctx, string list, string op, EntryBody b, ServerRuntime rt) =>
        {
            if (!AtLeast(ctx, AdminRole.Admin)) return Forbidden("Viewers can't change player access.");
            var entry = (b.Entry ?? "").Trim();
            if (entry.Length == 0 || entry.Length > 64) return Bad("Enter a PSN name, id:<PSN user id> or ip:<address>.");
            if (list is not ("banned" or "allowed") || op is not ("add" or "remove")) return Results.NotFound();

            var next = settings.Clone();
            var l = list == "banned" ? next.PlayerAccess.Banned : next.PlayerAccess.Allowed;
            l.RemoveAll(x => x.Equals(entry, StringComparison.OrdinalIgnoreCase));
            if (op == "add") l.Add(entry);
            string? note = null;
            if (list == "banned" && op == "add" && next.PlayerAccess.Mode == PlayerAccessMode.Open)
            {
                next.PlayerAccess.Mode = PlayerAccessMode.BanList;
                note = "Player access switched from Open to Open + ban list so the ban takes effect.";
            }
            settings.Update(next);
            Logger.Warning("[Admin] {0}: {1} list {2} '{3}'", Who(ctx), list, op, entry);
            if (b.DisconnectBlazeId is long id && op == "add" && list == "banned") rt.Disconnect(id);
            return Results.Json(new { ok = true, note });
        });

        // ---------------- DNS + certificate
        app.MapGet("/api/dns", (ServerRuntime rt) => Results.Json(rt.DnsStatus()));
        app.MapGet("/api/certificate", () => Results.Json(certs.Status()));

        // ---------------- settings
        app.MapGet("/api/settings", (HttpContext ctx) =>
        {
            var s = settings.Clone();
            if (s.Admin.Certificate.Password.Length > 0) s.Admin.Certificate.Password = "********";
            return Results.Json(s, SettingsStore.Json);
        });

        app.MapPut("/api/settings", async (HttpContext ctx, ServerRuntime rt) =>
        {
            if (!AtLeast(ctx, AdminRole.Admin)) return Forbidden("Viewers can't change settings.");
            AppSettings? next;
            try { next = await System.Text.Json.JsonSerializer.DeserializeAsync<AppSettings>(ctx.Request.Body, SettingsStore.Json); }
            catch (Exception ex) { return Bad("Settings not understood: " + ex.Message); }
            if (next == null) return Bad("Empty settings.");

            var cur = settings.Current;
            next.Admin.Mcp = cur.Admin.Mcp;   // changed only through /api/mcp/config
            if (next.Admin.Certificate.Password == "********") next.Admin.Certificate.Password = cur.Admin.Certificate.Password;
            string curAdmin = System.Text.Json.JsonSerializer.Serialize(cur.Admin, SettingsStore.Json);
            string newAdmin = System.Text.Json.JsonSerializer.Serialize(next.Admin, SettingsStore.Json);
            bool adminChanged = curAdmin != newAdmin;
            if (adminChanged && !AtLeast(ctx, AdminRole.Owner)) return Forbidden("Only an owner can change admin-site settings.");

            var err = Check(next);
            if (err != null) return Bad(err);
            // Locking yourself out: refuse an AllowFrom that excludes the address making this change.
            if (!Allowed(next.Admin.AllowFrom, ctx.Connection.RemoteIpAddress))
                return Bad($"That 'allow from' setting would lock you out ({ctx.Connection.RemoteIpAddress} wouldn't be allowed).");

            settings.Update(next);
            Logger.Warning("[Admin] {0} changed settings", Who(ctx));
            bool restart = cur.Admin.HttpPort != next.Admin.HttpPort || cur.Admin.HttpsPort != next.Admin.HttpsPort
                           || (cur.Admin.Certificate.Mode == CertificateMode.LetsEncrypt) != (next.Admin.Certificate.Mode == CertificateMode.LetsEncrypt);
            return Results.Json(new { ok = true, restartNeeded = restart });
        });

        // ---------------- MCP endpoint for AI assistants (owners only)
        app.MapGet("/api/mcp", (HttpContext ctx, ServerRuntime rt) =>
        {
            if (!AtLeast(ctx, AdminRole.Owner)) return Forbidden("Only owners manage AI assistant access.");
            var a = settings.Current.Admin;
            return Results.Json(new
            {
                enabled = a.Mcp.Enabled,
                allowFrom = a.Mcp.AllowFrom.ToString(),
                localUrl = $"http://localhost:{a.HttpPort}/mcp",
                lanUrl = $"https://{rt.LanIp}:{a.HttpsPort}/mcp",
                tokens = mcpTokens.List().Select(t => new { t.Token.Name, scope = t.Token.Scope.ToString(), t.Token.Created, t.Token.CreatedBy, t.LastUsed })
            });
        });

        app.MapPost("/api/mcp/config", (HttpContext ctx, McpConfigBody b) =>
        {
            if (!AtLeast(ctx, AdminRole.Owner)) return Forbidden("Only owners manage AI assistant access.");
            var next = settings.Clone();
            next.Admin.Mcp = new McpSettings { Enabled = b.Enabled, AllowFrom = b.AllowFrom };
            settings.Update(next);
            Logger.Warning("[Admin] {0} {1} the MCP endpoint (allow from {2})", Who(ctx), b.Enabled ? "enabled" : "disabled", b.AllowFrom);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/mcp/tokens", (HttpContext ctx, McpTokenBody b) =>
        {
            if (!AtLeast(ctx, AdminRole.Owner)) return Forbidden("Only owners manage AI assistant access.");
            var err = mcpTokens.Create(b.Name ?? "", b.Scope, Who(ctx), out var token);
            if (err != null) return Bad(err);
            Logger.Warning("[Admin] {0} made {1} MCP token '{2}'", Who(ctx), b.Scope, b.Name?.Trim() ?? "");
            return Results.Json(new { ok = true, token });
        });

        app.MapDelete("/api/mcp/tokens/{name}", (HttpContext ctx, string name) =>
        {
            if (!AtLeast(ctx, AdminRole.Owner)) return Forbidden("Only owners manage AI assistant access.");
            if (!mcpTokens.Revoke(name)) return Results.NotFound();
            Logger.Warning("[Admin] {0} revoked MCP token '{1}'", Who(ctx), name);
            return Results.Json(new { ok = true });
        });

        // ---------------- admin accounts (owners only)
        app.MapGet("/api/admins", (HttpContext ctx) =>
            !AtLeast(ctx, AdminRole.Owner) ? Forbidden("Only owners manage admin accounts.")
            : Results.Json(accounts.List().Select(a => new { a.Username, role = a.Role.ToString(), a.Created, a.LastLogin })));

        app.MapPost("/api/admins", (HttpContext ctx, NewAdminBody b) =>
        {
            if (!AtLeast(ctx, AdminRole.Owner)) return Forbidden("Only owners manage admin accounts.");
            var err = accounts.Create(b.Username ?? "", b.Password ?? "", b.Role);
            if (err != null) return Bad(err);
            Logger.Warning("[Admin] {0} created admin account '{1}' ({2})", Who(ctx), b.Username ?? "", b.Role);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/admins/{name}/role", (HttpContext ctx, string name, RoleBody b) =>
        {
            if (!AtLeast(ctx, AdminRole.Owner)) return Forbidden("Only owners manage admin accounts.");
            var err = accounts.SetRole(name, b.Role);
            if (err != null) return Bad(err);
            Logger.Warning("[Admin] {0} set '{1}' to {2}", Who(ctx), name, b.Role);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/admins/{name}/password", (HttpContext ctx, string name, PasswordBody b) =>
        {
            if (!AtLeast(ctx, AdminRole.Owner)) return Forbidden("Only owners manage admin accounts.");
            var err = accounts.SetPassword(name, null, b.Password ?? "");
            if (err != null) return Bad(err);
            Logger.Warning("[Admin] {0} reset the password of '{1}'", Who(ctx), name);
            return Results.Json(new { ok = true });
        });

        app.MapDelete("/api/admins/{name}", (HttpContext ctx, string name) =>
        {
            if (!AtLeast(ctx, AdminRole.Owner)) return Forbidden("Only owners manage admin accounts.");
            if (name.Equals(Who(ctx), StringComparison.OrdinalIgnoreCase)) return Bad("You can't delete your own account.");
            var err = accounts.Delete(name);
            if (err != null) return Bad(err);
            Logger.Warning("[Admin] {0} deleted admin account '{1}'", Who(ctx), name);
            return Results.Json(new { ok = true });
        });
    }

    private static string? Check(AppSettings s)
    {
        var d = s.Dns;
        if (d.Port is < 1 or > 65535) return "DNS port must be 1-65535.";
        if (d.Upstreams.Count == 0) return "Add at least one upstream DNS server.";
        foreach (var u in d.Upstreams)
            if (!IPEndPoint.TryParse(u.Contains(':') ? u : u + ":53", out _)) return $"Upstream '{u}' is not an IP address.";
        if (d.AnswerIp.Length > 0 && !IPAddress.TryParse(d.AnswerIp, out _)) return "The answer address must be an IP address (or empty).";
        if (d.RateLimitPerSecond <= 0 || d.RateLimitBurst < 1) return "The DNS rate limit must be positive.";
        if (d.MaxUdpResponse is < 512 or > 4096) return "Max UDP answer size must be 512-4096.";
        var a = s.Admin;
        if (a.HttpPort is < 1 or > 65535 || a.HttpsPort is < 1 or > 65535 || a.HttpPort == a.HttpsPort) return "Pick two different ports for HTTP and HTTPS.";
        if (a.Certificate.Mode == CertificateMode.LetsEncrypt && string.IsNullOrWhiteSpace(a.Certificate.Domain))
            return "Let's Encrypt needs the domain name that points at this server.";
        if (a.Certificate.Mode == CertificateMode.File && string.IsNullOrWhiteSpace(a.Certificate.Path))
            return "Give the path of your certificate file.";
        return null;
    }

    private static async Task SignIn(HttpContext ctx, AdminAccount a)
    {
        var id = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, a.Username),
            new Claim(ClaimTypes.Role, a.Role.ToString()),
            new Claim(StampClaim, a.Stamp)
        }, CookieAuthenticationDefaults.AuthenticationScheme);
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(id));
    }
}
