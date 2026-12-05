// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using RestlessMoon.Blaze.Server;
using RestlessMoon.Dns;
using RestlessMoon.Logging;

namespace RestlessMoon.Server.Runtime;

/// <summary>
/// Pushes Blaze traffic, log lines and DNS queries to every logged-in dashboard over
/// a WebSocket. A new dashboard first receives recent history of each.
/// </summary>
public static class LiveFeed
{
    private static readonly List<WebSocket> _clients = new();
    private static readonly object _gate = new();
    private static readonly ConcurrentQueue<object> _logRing = new();
    private static bool _wired;

    /// <summary>When true, client IP addresses are masked in what the dashboard receives.</summary>
    public static Func<bool> HideIps { get; set; } = () => false;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static void Wire()
    {
        if (_wired) return;
        _wired = true;

        TrafficHub.Event += e => Broadcast(Traffic(e));
        DnsHub.Event += e => Broadcast(Dns(e));
        Logger.EntryWritten += entry =>
        {
            if (entry.IsProgress) return;
            var m = new { kind = "log", ts = entry.Timestamp, level = entry.Level.ToString(), message = entry.Message, scope = entry.ScopeKey };
            _logRing.Enqueue(m);
            while (_logRing.Count > 1000 && _logRing.TryDequeue(out _)) { }
            Broadcast(m);
        };
    }

    private static string Mask(string? addr)
    {
        if (string.IsNullOrEmpty(addr) || !HideIps()) return addr ?? "";
        return addr == "-" ? addr : "(hidden)";
    }

    private static object Traffic(TrafficEvent e) => new
    {
        kind = "traffic", ts = e.Timestamp, conn = e.ConnectionId, remote = Mask(e.Remote),
        player = e.ConnectionId == "-" ? null : BlazeDispatcher.PersonaForConnection(e.ConnectionId),
        dir = e.Direction.ToString(), summary = e.Summary, component = e.Component, hex = e.HexHead, decoded = e.Decoded
    };

    private static object Dns(DnsEvent e) => new
    {
        kind = "dns", ts = e.Timestamp, client = Mask(e.Client), proto = e.Protocol, name = e.Name, type = e.Type,
        action = e.Action.ToString(), detail = e.Detail, ms = e.Ms
    };

    public static async Task HandleAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
        // Cross-site WebSocket hijacking guard: the page must come from this host.
        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && (!Uri.TryCreate(origin, UriKind.Absolute, out var o) ||
            !string.Equals(o.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
        {
            ctx.Response.StatusCode = 403;
            return;
        }
        var ws = await ctx.WebSockets.AcceptWebSocketAsync();

        foreach (var e in TrafficHub.Recent()) await SendTo(ws, Traffic(e));
        foreach (var e in DnsHub.Recent()) await SendTo(ws, Dns(e));
        foreach (var m in _logRing.ToArray()) await SendTo(ws, m);
        await SendTo(ws, new { kind = "history-done" });
        lock (_gate) _clients.Add(ws);

        var buf = new byte[1024];
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var result = await ws.ReceiveAsync(buf, ctx.RequestAborted);
                if (result.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch { /* client went away */ }
        finally
        {
            lock (_gate) _clients.Remove(ws);
            try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
        }
    }

    /// <summary>Closes every dashboard socket (used when an admin's access is revoked).</summary>
    public static void DisconnectAll()
    {
        WebSocket[] snap;
        lock (_gate) { snap = _clients.ToArray(); _clients.Clear(); }
        foreach (var ws in snap) { try { ws.Abort(); } catch { } }
    }

    // One ordered queue, one sender: events reach every dashboard in the order they happened,
    // and WebSocket.SendAsync never overlaps on a socket.
    private static readonly System.Threading.Channels.Channel<byte[]> _queue =
        System.Threading.Channels.Channel.CreateBounded<byte[]>(new System.Threading.Channels.BoundedChannelOptions(5000)
        { FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest, SingleReader = true });
    private static readonly Task _sender = Task.Run(SendLoop);

    private static void Broadcast(object payload)
    {
        lock (_gate) if (_clients.Count == 0) return;
        try { _queue.Writer.TryWrite(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, Json))); }
        catch { /* unserializable: drop */ }
    }

    private static async Task SendLoop()
    {
        await foreach (var bytes in _queue.Reader.ReadAllAsync())
        {
            WebSocket[] snapshot;
            lock (_gate) snapshot = _clients.ToArray();
            foreach (var ws in snapshot)
            {
                if (ws.State != WebSocketState.Open) continue;
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await ws.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token);
                }
                catch { try { ws.Abort(); } catch { } }
            }
        }
    }

    private static async Task SendTo(WebSocket ws, object payload)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, Json));
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch { /* ignore */ }
    }
}
