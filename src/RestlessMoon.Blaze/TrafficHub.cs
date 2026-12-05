// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;

namespace RestlessMoon.Blaze.Server;

public enum TrafficDirection { Inbound, Outbound, Connect, Disconnect, Info }

/// <summary>One observed event on the wire, structured for the live dashboard.</summary>
public sealed record TrafficEvent(
    DateTimeOffset Timestamp,
    string ConnectionId,
    string Remote,
    TrafficDirection Direction,
    string Summary,
    string? Component,
    string? HexHead,
    string? Decoded);

/// <summary>
/// Process-wide broadcast of Blaze traffic events. The dashboard subscribes to
/// <see cref="Event"/> for a live feed; a small ring buffer lets a newly opened
/// dashboard show recent history.
/// </summary>
public static class TrafficHub
{
    private const int RingSize = 500;
    private static readonly ConcurrentQueue<TrafficEvent> _ring = new();

    public static event Action<TrafficEvent>? Event;

    public static void Publish(TrafficEvent e)
    {
        _ring.Enqueue(e);
        while (_ring.Count > RingSize && _ring.TryDequeue(out _)) { }
        Event?.Invoke(e);
    }

    public static IReadOnlyList<TrafficEvent> Recent() => _ring.ToArray();
}
