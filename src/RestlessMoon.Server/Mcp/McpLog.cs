// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using RestlessMoon.Blaze.Server;
using RestlessMoon.Logging;

namespace RestlessMoon.Server.Mcp;

/// <summary>
/// Recent log lines and Blaze traffic for the MCP read_log tool. Every entry gets a
/// sequence number, so an assistant can poll "what happened after #N" to follow a test live.
/// </summary>
public static class McpLog
{
    public sealed record Entry(long Seq, DateTimeOffset Ts, string Kind, string Level, string Text,
        string? Player = null, string? Conn = null, string? Detail = null);

    private const int LogKeep = 30_000, TrafficKeep = 3_000, DetailMax = 6_000;
    private static readonly LinkedList<Entry> _log = new(), _traffic = new();
    private static readonly object _gate = new();
    private static long _seq;
    private static bool _wired;

    public static Func<bool> HideIps { get; set; } = () => false;

    public static void Wire()
    {
        if (_wired) return;
        _wired = true;
        Logger.EntryWritten += e =>
        {
            if (e.IsProgress) return;
            Add(_log, LogKeep, s => new Entry(s, e.Timestamp, "log", e.Level.ToString(), e.Message));
        };
        TrafficHub.Event += e =>
        {
            var player = e.ConnectionId == "-" ? null : BlazeDispatcher.PersonaForConnection(e.ConnectionId);
            var detail = e.Decoded is { Length: > DetailMax } d ? d[..DetailMax] + " ...(cut)" : e.Decoded;
            Add(_traffic, TrafficKeep, s => new Entry(s, e.Timestamp, "traffic", e.Direction.ToString(),
                e.Summary + (string.IsNullOrEmpty(e.Remote) || e.Remote == "-" || HideIps() ? "" : $" [{e.Remote}]"),
                player, e.ConnectionId, detail));
        };
    }

    private static void Add(LinkedList<Entry> ring, int keep, Func<long, Entry> make)
    {
        lock (_gate)
        {
            ring.AddLast(make(++_seq));
            while (ring.Count > keep) ring.RemoveFirst();
        }
    }

    public static long LatestSeq { get { lock (_gate) return _seq; } }

    private static readonly string[] Levels = { "Debug", "Info", "Warning", "Error", "Critical" };

    /// <summary>Matching entries, oldest first. With afterSeq: the first <paramref name="limit"/> after it;
    /// without: the last <paramref name="limit"/>.</summary>
    public static (List<Entry> Entries, bool More) Query(long? afterSeq, string? contains, string? minLevel,
        bool traffic, bool detail, int limit)
    {
        int min = Math.Max(0, Array.FindIndex(Levels, l => l.Equals(minLevel ?? "", StringComparison.OrdinalIgnoreCase)));
        bool Match(Entry e)
        {
            if (afterSeq is long a && e.Seq <= a) return false;
            if (e.Kind == "log" && Array.IndexOf(Levels, e.Level) < min) return false;
            if (string.IsNullOrEmpty(contains)) return true;
            return e.Text.Contains(contains, StringComparison.OrdinalIgnoreCase)
                || (e.Player?.Contains(contains, StringComparison.OrdinalIgnoreCase) ?? false)
                || (e.Conn?.Equals(contains, StringComparison.OrdinalIgnoreCase) ?? false);
        }
        List<Entry> all;
        lock (_gate)
            all = (traffic ? _log.Concat(_traffic) : _log).Where(Match).ToList();
        all.Sort((x, y) => x.Seq.CompareTo(y.Seq));
        bool more = all.Count > limit;
        var pick = afterSeq != null ? all.Take(limit) : all.Skip(Math.Max(0, all.Count - limit));
        return (pick.Select(e => detail ? e : e with { Detail = null }).ToList(), more);
    }
}
