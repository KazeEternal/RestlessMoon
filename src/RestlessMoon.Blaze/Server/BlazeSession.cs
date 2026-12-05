// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using RestlessMoon.BlazeProtocol;
using RestlessMoon.Logging;

namespace RestlessMoon.Blaze.Server;

/// <summary>
/// Drives one client: reads Blaze packets off the decrypted stream, logs and
/// decodes each one, asks the dispatcher for a response, and writes it back.
/// </summary>
public sealed class BlazeSession
{
    private readonly BlazeConnection _conn;
    private readonly BlazeDispatcher _dispatcher;
    private readonly BlazeServerOptions _options;

    public BlazeSession(BlazeConnection conn, BlazeDispatcher dispatcher, BlazeServerOptions options)
    {
        _conn = conn;
        _dispatcher = dispatcher;
        _options = options;
    }

    /// <summary>A connection that sends nothing for this long is closed. Fuse pings
    /// (Util 0x02) every 15 s, so 45 s is three missed pings. Without this a console that
    /// loses its network (cable pulled) is never noticed: no FIN arrives, and the game
    /// would wait on a dead host forever instead of migrating.</summary>
    public static TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(45);

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            BlazePacket? pkt;
            bool idle = false;
            using var idleCts = new CancellationTokenSource(IdleTimeout);
            // Dispose the stream rather than rely on the token: the SSL stream's read
            // may not observe cancellation.
            using var reg = idleCts.Token.Register(() => { idle = true; _conn.Dispose(); });
            try { pkt = await BlazePacket.ReadAsync(_conn.Stream, ct); }
            catch (Exception ex) when (idle)
            {
                _ = ex;
                Logger.Warning("[{0}] nothing received for {1:0} s; closing (connection lost)", _conn.ConnectionId, IdleTimeout.TotalSeconds);
                TrafficHub.Publish(new TrafficEvent(DateTimeOffset.Now, _conn.ConnectionId, _conn.Remote,
                    TrafficDirection.Info, $"Idle timeout ({IdleTimeout.TotalSeconds:0} s): connection lost", null, null, null));
                break;
            }
            catch (Exception ex)
            {
                Logger.Warning("[{0}] read/frame error: {1}", _conn.ConnectionId, ex.Message);
                TrafficHub.Publish(new TrafficEvent(DateTimeOffset.Now, _conn.ConnectionId, _conn.Remote,
                    TrafficDirection.Info, $"Frame error: {ex.Message}", null, null, null));
                break;
            }
            reg.Dispose(); idleCts.Dispose();     // stop the idle clock while we handle the packet
            if (pkt == null) { if (idle) Logger.Warning("[{0}] idle timeout; closed", _conn.ConnectionId); break; } // clean EOF

            LogInbound(pkt);

            List<BlazePacket> responses;
            try { responses = _dispatcher.Handle(_conn, pkt); }
            catch (Exception ex)
            {
                Logger.Error("[{0}] handler error for {1}: {2}", _conn.ConnectionId, pkt.Describe(), ex.Message);
                responses = new List<BlazePacket> { pkt.MakeResponse(Array.Empty<byte>(), error: 0x0001) };
            }

            // Write the RPC response, then any queued async notifications, in order.
            foreach (var outPkt in responses)
            {
                await _conn.SendAsync(outPkt, ct);
                LogOutbound(outPkt);
            }
        }
    }

    private void LogInbound(BlazePacket pkt)
    {
        string hex = Convert.ToHexString(pkt.RawHeader) + "|" +
                     Convert.ToHexString(pkt.Payload.AsSpan(0, Math.Min(pkt.Payload.Length, 48)).ToArray());
        string decoded = TdfCodec.Describe(pkt.Payload);
        Logger.Info("[{0}] >> {1}", _conn.ConnectionId, pkt.Describe());
        Logger.Info("[{0}]    tdf\n{1}", _conn.ConnectionId, decoded);
        if (_options.LogRawPackets)
            Logger.Debug("[{0}]    hex {1}", _conn.ConnectionId, hex);
        TrafficHub.Publish(new TrafficEvent(DateTimeOffset.Now, _conn.ConnectionId, _conn.Remote,
            TrafficDirection.Inbound, pkt.Describe(), BlazeComponents.Name(pkt.Component), hex, decoded));
    }

    internal static void LogOutboundFor(BlazeConnection conn, BlazePacket pkt)
    {
        string decoded = TdfCodec.Describe(pkt.Payload);
        Logger.Info("[{0}] << {1} (pushed)", conn.ConnectionId, pkt.Describe());
        Logger.Info("[{0}]    tdf\n{1}", conn.ConnectionId, decoded);
        TrafficHub.Publish(new TrafficEvent(DateTimeOffset.Now, conn.ConnectionId, conn.Remote,
            TrafficDirection.Outbound, pkt.Describe(), BlazeComponents.Name(pkt.Component),
            Convert.ToHexString(pkt.ToBytes().AsSpan(0, Math.Min(pkt.ToBytes().Length, 60)).ToArray()), decoded));
    }

    private void LogOutbound(BlazePacket pkt)
    {
        string hex = Convert.ToHexString(pkt.ToBytes().AsSpan(0, Math.Min(pkt.ToBytes().Length, 60)).ToArray());
        string decoded = TdfCodec.Describe(pkt.Payload);
        Logger.Info("[{0}] << {1}", _conn.ConnectionId, pkt.Describe());
        Logger.Info("[{0}]    tdf\n{1}", _conn.ConnectionId, decoded);
        TrafficHub.Publish(new TrafficEvent(DateTimeOffset.Now, _conn.ConnectionId, _conn.Remote,
            TrafficDirection.Outbound, pkt.Describe(), BlazeComponents.Name(pkt.Component), hex, decoded));
    }
}
