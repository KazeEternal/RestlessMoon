// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Net;

namespace RestlessMoon.Blaze.Server;

/// <summary>A live client connection: its decrypted stream plus identity/metadata.</summary>
public sealed class BlazeConnection : IDisposable
{
    public string ConnectionId { get; }
    public IPEndPoint RemoteEndPoint { get; }
    public int LocalPort { get; }
    public bool Secure { get; }
    public Stream Stream { get; }
    public DateTimeOffset ConnectedAt { get; } = DateTimeOffset.Now;

    /// <summary>Stat group names the client asked for via Stats::getStatGroup, in
    /// request order. getStatsByGroupAsync may send an empty NAME and refer to the
    /// group only by view id, so we remember what was asked for.</summary>
    public List<string> StatGroups { get; } = new();

    /// <summary>Set at login; used to address cross-connection notifications.</summary>
    public long BlazeId { get; set; }
    public string PersonaName { get; set; } = "";
    /// <summary>PSN account id from the login ticket (0 if the ticket wasn't parsed).</summary>
    public ulong ExternalId { get; set; }
    /// <summary>SceNpId (36 bytes) built from the ticket's online id; empty if unknown.</summary>
    public byte[] ExternalBlob { get; set; } = Array.Empty<byte>();

    /// <summary>Serializes writes: the session loop and pushes from other
    /// connections' handlers (PlayGroups notifications) share this stream.</summary>
    public SemaphoreSlim WriteLock { get; } = new(1, 1);

    public async Task SendAsync(RestlessMoon.BlazeProtocol.BlazePacket pkt, CancellationToken ct = default)
    {
        var bytes = pkt.ToBytes();
        await WriteLock.WaitAsync(ct);
        try
        {
            await Stream.WriteAsync(bytes, ct);
            await Stream.FlushAsync(ct);
        }
        finally { WriteLock.Release(); }
    }

    private Task _pushChain = Task.CompletedTask;
    private readonly object _pushLock = new();

    /// <summary>Queues a server-initiated push. Pushes to one connection are written in
    /// the order they were queued (a migration's Start / PlayerRemoved / Finished must
    /// not overtake each other).</summary>
    public void EnqueuePush(RestlessMoon.BlazeProtocol.BlazePacket pkt, Action<Exception?> done)
    {
        lock (_pushLock)
        {
            _pushChain = _pushChain.ContinueWith(async _ =>
            {
                try { await SendAsync(pkt); done(null); }
                catch (Exception ex) { done(ex); }
            }, TaskScheduler.Default).Unwrap();
        }
    }

    public BlazeConnection(Stream stream, IPEndPoint remote, int localPort, bool secure)
    {
        Stream = stream;
        RemoteEndPoint = remote;
        LocalPort = localPort;
        Secure = secure;
        ConnectionId = Guid.NewGuid().ToString("N")[..8];
    }

    public string Remote => RemoteEndPoint.ToString();

    public void Dispose()
    {
        try { Stream.Dispose(); } catch { /* ignore */ }
    }
}
