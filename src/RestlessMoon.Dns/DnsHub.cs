// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;

namespace RestlessMoon.Dns;

public enum DnsAction { Override, Relay, Refused, RateLimited, Truncated, Failed, Dropped }

/// <summary>One answered (or refused) DNS query, for the live DNS log.</summary>
public sealed record DnsEvent(
    DateTimeOffset Timestamp,
    string Client,
    string Protocol,
    string Name,
    string Type,
    DnsAction Action,
    string Detail,
    double Ms);

/// <summary>Process-wide broadcast of DNS events plus a ring buffer and counters.</summary>
public static class DnsHub
{
    private const int RingSize = 1000;
    private static readonly ConcurrentQueue<DnsEvent> _ring = new();
    private static readonly ConcurrentDictionary<DnsAction, long> _counts = new();

    public static event Action<DnsEvent>? Event;

    public static void Publish(DnsEvent e)
    {
        _counts.AddOrUpdate(e.Action, 1, (_, n) => n + 1);
        _ring.Enqueue(e);
        while (_ring.Count > RingSize && _ring.TryDequeue(out _)) { }
        Event?.Invoke(e);
    }

    public static IReadOnlyList<DnsEvent> Recent() => _ring.ToArray();

    public static IReadOnlyDictionary<string, long> Counts()
        => Enum.GetValues<DnsAction>().ToDictionary(a => a.ToString(), a => _counts.TryGetValue(a, out var n) ? n : 0);
}
