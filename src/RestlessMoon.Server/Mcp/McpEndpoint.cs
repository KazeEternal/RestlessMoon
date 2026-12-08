// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using RestlessMoon.Blaze.Server;
using RestlessMoon.Logging;
using RestlessMoon.Server.Admin;
using RestlessMoon.Server.Runtime;

namespace RestlessMoon.Server.Mcp;

/// <summary>
/// A Model Context Protocol server at /mcp (Streamable HTTP transport, JSON responses, no
/// server-sent streams or sessions). Off by default. Each request needs
/// "Authorization: Bearer &lt;token&gt;" with a token the owner made on the admin site; a
/// read-only token sees the read tools, an admin token also gets the actions. Actions are
/// logged with the token's name.
/// </summary>
public static class McpEndpoint
{
    private static readonly string[] Versions = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
    private const int MaxBody = 1 << 20;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        // JSON for a program, never put into HTML: keep quotes and apostrophes readable (fewer tokens).
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private sealed class ToolError(string message) : Exception(message);

    private sealed record Ctx(McpToken Token, ServerRuntime Rt, SettingsStore Settings, CrewStore Crews);

    private sealed record Tool(string Name, string Title, string Description, JsonObject Schema, bool Admin,
        bool Destructive, Func<JsonObject, Ctx, object> Run);

    public static void UseMcp(this WebApplication app, SettingsStore settings, McpTokens tokens, ServerRuntime rt, CrewStore crews)
    {
        McpLog.HideIps = () => settings.Current.Admin.HidePlayerIps;
        McpLog.Wire();
        app.Use(async (ctx, next) =>
        {
            if (!ctx.Request.Path.Equals("/mcp", StringComparison.OrdinalIgnoreCase)) { await next(); return; }
            await Handle(ctx, settings, tokens, rt, crews);
        });
    }

    private static async Task Handle(HttpContext ctx, SettingsStore settings, McpTokens tokens, ServerRuntime rt, CrewStore crews)
    {
        var cfg = settings.Current.Admin.Mcp;
        var ip = ctx.Connection.RemoteIpAddress;
        if (!cfg.Enabled || !AdminWeb.Allowed(cfg.AllowFrom, ip)) { ctx.Response.StatusCode = 404; return; }
        ctx.Response.Headers["Cache-Control"] = "no-store";

        bool loopback = ip != null && IPAddress.IsLoopback(ip);
        if (!ctx.Request.IsHttps && !loopback)
        {
            await Fail(ctx, 403, "Use HTTPS for /mcp from another machine (plain HTTP works only from this machine).");
            return;
        }
        // DNS-rebinding guard: a browser page from another site must not reach /mcp.
        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !(Uri.TryCreate(origin, UriKind.Absolute, out var o)
            && (o.IsLoopback || string.Equals(o.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase))))
        {
            await Fail(ctx, 403, "Origin not allowed.");
            return;
        }

        var auth = ctx.Request.Headers.Authorization.ToString();
        var token = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? tokens.Verify(auth[7..].Trim()) : null;
        if (token == null)
        {
            Logger.Warning("[MCP] rejected a request without a valid token from {0}", settings.Current.Admin.HidePlayerIps ? "(hidden)" : ip?.ToString() ?? "?");
            await Task.Delay(Random.Shared.Next(200, 500));
            ctx.Response.Headers.WWWAuthenticate = "Bearer realm=\"RestlessMoon\"";
            await Fail(ctx, 401, "Missing or unknown token. Make one on the admin site: Accounts > AI assistants (MCP).");
            return;
        }

        if (!HttpMethods.IsPost(ctx.Request.Method))
        {
            ctx.Response.Headers.Allow = "POST";
            ctx.Response.StatusCode = 405;   // no server-sent stream and no sessions to end
            return;
        }

        JsonNode? body;
        try
        {
            if (ctx.Request.ContentLength > MaxBody) throw new JsonException("request too large");
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms);
            if (ms.Length > MaxBody) throw new JsonException("request too large");
            body = JsonNode.Parse(ms.ToArray());
        }
        catch (Exception ex)
        {
            await Reply(ctx, Error(null, -32700, "Parse error: " + ex.Message));
            return;
        }

        var c = new Ctx(token, rt, settings, crews);
        if (body is JsonArray batch)
        {
            var outs = new JsonArray();
            foreach (var m in batch) if (Dispatch(m as JsonObject, c) is { } r) outs.Add(r);
            if (outs.Count == 0) ctx.Response.StatusCode = 202; else await Reply(ctx, outs);
            return;
        }
        var res = Dispatch(body as JsonObject, c);
        if (res == null) ctx.Response.StatusCode = 202; else await Reply(ctx, res);
    }

    private static async Task Fail(HttpContext ctx, int status, string msg)
    {
        ctx.Response.StatusCode = status;
        await ctx.Response.WriteAsJsonAsync(new { error = msg });
    }

    private static async Task Reply(HttpContext ctx, JsonNode node)
    {
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(node.ToJsonString(Json));
    }

    private static JsonObject Error(JsonNode? id, int code, string msg) => new()
    {
        ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = msg }
    };

    private static JsonObject Result(JsonNode? id, JsonNode result) => new()
    {
        ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["result"] = result
    };

    /// <summary>One JSON-RPC message; null for notifications and responses (nothing to send back).</summary>
    private static JsonNode? Dispatch(JsonObject? m, Ctx c)
    {
        if (m == null) return Error(null, -32600, "Invalid request");
        var method = m["method"]?.GetValue<string>();
        var id = m["id"];
        if (method == null) return null;              // a response to us: we never ask, so ignore
        if (id == null) return null;                  // notification (initialized, cancelled, ...)
        var p = m["params"] as JsonObject ?? new JsonObject();
        try
        {
            switch (method)
            {
                case "initialize":
                {
                    var want = p["protocolVersion"]?.GetValue<string>() ?? "";
                    Logger.Info("[MCP] '{0}' ({1}) connected: {2}", c.Token.Name, c.Token.Scope,
                        p["clientInfo"]?["name"]?.GetValue<string>() ?? "unknown client");
                    return Result(id, new JsonObject
                    {
                        ["protocolVersion"] = Versions.Contains(want) ? want : Versions[0],
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "restlessmoon", ["title"] = "RestlessMoon", ["version"] = "1.0" },
                        ["instructions"] = Instructions(c.Token.Scope)
                    });
                }
                case "ping":
                    return Result(id, new JsonObject());
                case "tools/list":
                    return Result(id, new JsonObject
                    {
                        ["tools"] = new JsonArray(Tools.Where(t => !t.Admin || c.Token.Scope == McpScope.Admin).Select(Describe).ToArray())
                    });
                case "tools/call":
                {
                    var name = p["name"]?.GetValue<string>() ?? "";
                    var tool = Tools.FirstOrDefault(t => t.Name == name);
                    if (tool == null) return Error(id, -32602, "Unknown tool: " + name);
                    if (tool.Admin && c.Token.Scope != McpScope.Admin)
                        return Result(id, ToolResult("This token is read-only; the owner can make an admin token on the admin site.", true));
                    try
                    {
                        var r = tool.Run(p["arguments"] as JsonObject ?? new JsonObject(), c);
                        return Result(id, ToolResult(JsonSerializer.Serialize(r, Json), false));
                    }
                    catch (ToolError e) { return Result(id, ToolResult(e.Message, true)); }
                }
                default:
                    return Error(id, -32601, "Method not found: " + method);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("[MCP] {0} failed: {1}", method, ex.Message);
            return Error(id, -32603, "Internal error: " + ex.Message);
        }
    }

    private static JsonObject ToolResult(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError
    };

    private static JsonObject Describe(Tool t) => new()
    {
        ["name"] = t.Name,
        ["title"] = t.Title,
        ["description"] = t.Description,
        ["inputSchema"] = t.Schema.DeepClone(),
        ["annotations"] = new JsonObject
        {
            ["title"] = t.Title,
            ["readOnlyHint"] = !t.Admin,
            ["destructiveHint"] = t.Destructive,
            ["idempotentHint"] = !t.Admin,
            ["openWorldHint"] = false
        }
    };

    private static string Instructions(McpScope scope) =>
        "RestlessMoon is a private game server (a Blaze emulator) for the PS3 game Fuse; PS3, RPCS3 and other clients sign in to it. " +
        "Use server_status, list_players, list_games and list_matchmaking for the current state, and read_log for what happened: " +
        "filter it with 'contains' (a player name, game id or component such as GameManager), and to follow a test live call it " +
        "again with after_seq set to the latest_seq it returned. " +
        (scope == McpScope.Admin
            ? "This token may also act (place_player, save_crew, delete_crew, close_game, remove_player_from_game, disconnect_player); players feel these at once, so confirm with the person first. Actions are logged under the token's name."
            : "This token is read-only.");

    // ------------------------------------------------------------------ tools

    private static JsonObject Schema(params (string Name, string Type, string Desc, bool Required)[] props)
    {
        var p = new JsonObject();
        foreach (var x in props) p[x.Name] = new JsonObject { ["type"] = x.Type, ["description"] = x.Desc };
        var o = new JsonObject { ["type"] = "object", ["properties"] = p, ["additionalProperties"] = false };
        var req = props.Where(x => x.Required).Select(x => (JsonNode)x.Name).ToArray();
        if (req.Length > 0) o["required"] = new JsonArray(req);
        return o;
    }

    private static string? Str(JsonObject a, string k) => a[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : a[k]?.ToJsonString();
    private static bool Bool(JsonObject a, string k, bool def) => a[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : def;

    private static long? Long(JsonObject a, string k)
    {
        if (a[k] is not JsonValue v) return null;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<double>(out var d) && d == Math.Floor(d)) return (long)d;
        if (v.TryGetValue<string>(out var s) && long.TryParse(s, out l)) return l;
        throw new ToolError($"'{k}' must be a whole number.");
    }

    private static long Need(JsonObject a, string k) => Long(a, k) ?? throw new ToolError($"'{k}' is required.");

    private static BlazeDispatcher Dispatcher(Ctx c) => c.Rt.Dispatcher ?? throw new ToolError("The Blaze server is stopped.");

    private static string Who(Ctx c) => "MCP:" + c.Token.Name;

    private static readonly Tool[] Tools =
    {
        new("server_status", "Server status",
            "Whether the game server and DNS are running, uptime, connection/game/search counts, addresses and ports.",
            Schema(), false, false, (a, c) => new
            {
                server = c.Rt.StatusSnapshot(),
                uptime = c.Rt.StartedAt is { } s ? (DateTimeOffset.Now - s).ToString(@"d\.hh\:mm\:ss") : null,
                matchmakingSearches = BlazeDispatcher.AdminMatchmaking().Count,
                logSeq = McpLog.LatestSeq,
                token = new { c.Token.Name, scope = c.Token.Scope.ToString() }
            }),

        new("list_players", "List players",
            "Players seen since the server started: Blaze id, PSN/RPCN name, online state, current game and playgroup.",
            Schema(("online_only", "boolean", "Only players connected now (default true).", false)), false, false, (a, c) =>
            {
                bool hide = c.Settings.Current.Admin.HidePlayerIps;
                return BlazeDispatcher.AdminPlayers()
                    .Where(p => p.Online || !Bool(a, "online_only", true))
                    .Select(p => hide ? p with { LastIp = "" } : p).ToList();
            }),

        new("list_games", "List games and playgroups",
            "Every game (id, state, host, settings, players and slots) and every playgroup/party.",
            Schema(), false, false, (a, c) => new { games = BlazeDispatcher.AdminGames(), playgroups = BlazeDispatcher.AdminPlaygroups() }),

        new("list_matchmaking", "List quick-match searches",
            "Quick-match searches waiting for a game (search id, player, start time, the rules the client sent), " +
            "admin placements waiting for a player's next quick match, and whether quick match fills Friends Can Join lobbies.",
            Schema(), false, false, (a, c) => new
            {
                searches = BlazeDispatcher.AdminMatchmaking()
                    .Select(s => new { s.Id, s.BlazeId, player = s.Name, s.Started, waitedSeconds = (int)(DateTimeOffset.Now - s.Started).TotalSeconds, rules = s.Rules }).ToList(),
                placements = BlazeDispatcher.AdminPlacements()
                    .Select(p => new { p.BlazeId, player = p.Name, p.GameId, expires = p.Until, placedBy = p.Admin }).ToList(),
                fillFriendsLobbies = c.Settings.Current.Matchmaking.FillFriendsLobbies
            }),

        new("list_crews", "List crews",
            "Crews: saved groups of players (PSN and RPCN names) that quick match keeps together. A crew member's quick " +
            "match goes to a game a crewmate is in, even a Friends Can Join lobby.",
            Schema(), false, false, (a, c) => c.Crews.List()),

        new("read_log", "Read the server log",
            "Recent server log lines (and optionally Blaze traffic), oldest first, each with a sequence number. Without after_seq " +
            "you get the newest matching entries; with after_seq you get what came after it, so polling with the returned " +
            "latest_seq follows events live. Holds the last 30,000 log lines and 3,000 traffic events since the server started.",
            Schema(("contains", "string", "Case-insensitive text to match: a player name, game id, '[GameManager]', 'matchmaking', ...", false),
                   ("after_seq", "integer", "Only entries after this sequence number.", false),
                   ("min_level", "string", "Lowest log level: Debug, Info (default), Warning, Error.", false),
                   ("include_traffic", "boolean", "Also include Blaze packets in/out (default false).", false),
                   ("traffic_detail", "boolean", "With include_traffic: add each packet's decoded fields (long; default false).", false),
                   ("limit", "integer", "Most entries to return, 1-500 (default 100).", false)),
            false, false, (a, c) =>
            {
                int limit = (int)Math.Clamp(Long(a, "limit") ?? 100, 1, 500);
                var (entries, more) = McpLog.Query(Long(a, "after_seq"), Str(a, "contains"), Str(a, "min_level") ?? "Info",
                    Bool(a, "include_traffic", false), Bool(a, "traffic_detail", false), limit);
                return new { latestSeq = McpLog.LatestSeq, more, entries };
            }),

        new("close_game", "Close a game",
            "Ends a game for everyone in it (they return to the menu). Admin tokens only.",
            Schema(("game_id", "integer", "The game id from list_games.", true)), true, true, (a, c) =>
            {
                var gid = (ulong)Need(a, "game_id");
                if (!Dispatcher(c).AdminCloseGame(gid, Who(c))) throw new ToolError($"No game {gid}.");
                return new { ok = true, closed = gid };
            }),

        new("remove_player_from_game", "Remove a player from a game",
            "Takes one player out of a game; the game goes on. Admin tokens only.",
            Schema(("game_id", "integer", "The game id from list_games.", true),
                   ("blaze_id", "integer", "The player's Blaze id from list_players or list_games.", true)), true, true, (a, c) =>
            {
                var gid = (ulong)Need(a, "game_id"); var pid = Need(a, "blaze_id");
                if (!Dispatcher(c).AdminRemoveFromGame(gid, pid, Who(c))) throw new ToolError($"Player {pid} is not in game {gid}.");
                return new { ok = true };
            }),

        new("place_player", "Place a player in a game",
            "Puts a player in a game. If they are in a quick-match search now, they join at once; otherwise their next " +
            "quick match (within 15 minutes) goes to that game, so ask them to pick Quick Match. Ignores lobby privacy. Admin tokens only.",
            Schema(("blaze_id", "integer", "The player's Blaze id from list_players.", true),
                   ("game_id", "integer", "The game id from list_games.", true)), true, false, (a, c) =>
            {
                var pid = Need(a, "blaze_id"); var gid = (ulong)Need(a, "game_id");
                var note = Dispatcher(c).AdminPlacePlayer(pid, gid, Who(c));
                if (!note.Contains(" has been put in ") && !note.Contains("next quick match")) throw new ToolError(note);
                return new { ok = true, note };
            }),

        new("save_crew", "Create or change a crew",
            "Creates a crew, or replaces the member list of the crew with this name. Members are in-game names (PSN online ids or RPCN names). Admin tokens only.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["name"] = new JsonObject { ["type"] = "string", ["description"] = "Crew name, 1-40 characters." },
                    ["members"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "2-16 in-game names." }
                },
                ["required"] = new JsonArray("name", "members"),
                ["additionalProperties"] = false
            }, true, false, (a, c) =>
            {
                var name = Str(a, "name") ?? "";
                var members = (a["members"] as JsonArray ?? new JsonArray()).Select(n => n?.GetValue<string>() ?? "").ToList();
                var err = c.Crews.Save(name, members, Who(c));
                if (err != null) throw new ToolError(err);
                Logger.Warning("[Admin] {0} saved crew '{1}': {2}", Who(c), name.Trim(), string.Join(", ", members));
                return new { ok = true };
            }),

        new("delete_crew", "Delete a crew",
            "Deletes a crew by name. Admin tokens only.",
            Schema(("name", "string", "The crew's name.", true)), true, true, (a, c) =>
            {
                var name = Str(a, "name") ?? "";
                if (!c.Crews.Delete(name)) throw new ToolError($"No crew '{name}'.");
                Logger.Warning("[Admin] {0} deleted crew '{1}'", Who(c), name);
                return new { ok = true };
            }),

        new("disconnect_player", "Disconnect a player",
            "Drops a player's connection to the server (their game shows a network error; they can sign in again). Admin tokens only.",
            Schema(("blaze_id", "integer", "The player's Blaze id from list_players.", true)), true, true, (a, c) =>
            {
                var pid = Need(a, "blaze_id");
                if (!c.Rt.Disconnect(pid)) throw new ToolError($"Player {pid} is not connected.");
                Logger.Warning("[MCP] '{0}' disconnected player {1}", c.Token.Name, pid);
                return new { ok = true };
            }),
    };
}
