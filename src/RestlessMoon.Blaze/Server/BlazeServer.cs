// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using RestlessMoon.Logging;
using RestlessMoon.ProtoSsl;

namespace RestlessMoon.Blaze.Server;

/// <summary>
/// TCP server for the Blaze protocol. Accepts connections on several TLS ports
/// (plus an optional plain port), runs the ProtoSSL handshake, then hands the
/// decrypted stream to a <see cref="BlazeSession"/>. Every step is published to
/// <see cref="TrafficHub"/> for the live dashboard.
/// </summary>
public sealed class BlazeServer : IDisposable
{
    private readonly BlazeServerOptions _options;
    private readonly BlazeDispatcher _dispatcher;
    private readonly ConcurrentDictionary<string, BlazeConnection> _connections = new();
    private readonly List<TcpListener> _listeners = new();
    private CancellationTokenSource? _cts;
    private bool _running;

    public int ActiveConnections => _connections.Count;
    public bool IsRunning => _running;
    public IReadOnlyCollection<BlazeConnection> Connections => _connections.Values.ToArray();

    public BlazeServer(BlazeServerOptions options, BlazeDispatcher dispatcher)
    {
        _options = options;
        _dispatcher = dispatcher;
    }

    public void Start()
    {
        if (_running) return;
        if (_options.Certificate == null)
            throw new InvalidOperationException("BlazeServerOptions.Certificate must be set before Start().");

        _cts = new CancellationTokenSource();
        var bind = IPAddress.Parse(_options.BindAddress);

        foreach (var port in _options.SslPorts.Distinct())
            StartListener(bind, port, secure: true);
        if (_options.EnablePlain)
            StartListener(bind, _options.PlainPort, secure: false);

        _running = true;
        Logger.Info("[BlazeServer] Listening on {0} ports {1}{2}", _options.BindAddress,
            string.Join(",", _options.SslPorts), _options.EnablePlain ? $" + plain {_options.PlainPort}" : "");
        TrafficHub.Publish(Info($"Blaze server started on ports {string.Join(",", _options.SslPorts)}"));
    }

    private void StartListener(IPAddress bind, int port, bool secure)
    {
        TcpListener listener;
        try
        {
            listener = new TcpListener(bind, port);
            listener.Start();
        }
        catch (Exception ex)
        {
            Logger.Warning("[BlazeServer] Could not bind port {0}: {1}", port, ex.Message);
            TrafficHub.Publish(Info($"WARNING: port {port} unavailable ({ex.Message})"));
            return;
        }
        _listeners.Add(listener);
        _ = Task.Run(() => AcceptLoop(listener, port, secure, _cts!.Token));
    }

    private async Task AcceptLoop(TcpListener listener, int port, bool secure, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Logger.Error("[BlazeServer] accept error on {0}: {1}", port, ex.Message); continue; }

            if (_connections.Count >= _options.MaxConnections) { client.Close(); continue; }
            _ = Task.Run(() => HandleClient(client, port, secure, ct), ct);
        }
    }

    private async Task HandleClient(TcpClient client, int port, bool secure, CancellationToken ct)
    {
        var remote = (IPEndPoint)client.Client.RemoteEndPoint!;
        Logger.Info("[BlazeServer] TCP connect from {0} on port {1} ({2})", remote, port, secure ? "TLS" : "plain");
        TrafficHub.Publish(new TrafficEvent(DateTimeOffset.Now, "-", remote.ToString(), TrafficDirection.Connect,
            $"TCP connect on port {port} ({(secure ? "TLS" : "plain")})", null, null, null));

        Stream stream = client.GetStream();
        BlazeConnection? conn = null;
        try
        {
            if (secure)
            {
                // Our SSLv3 handshake (ProtoSslServer) is synchronous; run it off the accept path.
                stream = await Task.Run(() => ProtoSslServer.Authenticate(client.GetStream(), _options.Certificate!), ct);
            }

            conn = new BlazeConnection(stream, remote, port, secure);
            _connections[conn.ConnectionId] = conn;
            TrafficHub.Publish(new TrafficEvent(DateTimeOffset.Now, conn.ConnectionId, conn.Remote, TrafficDirection.Info,
                secure ? "Secure channel ready" : "Plain channel ready", null, null, null));

            var session = new BlazeSession(conn, _dispatcher, _options);
            await session.RunAsync(ct);
        }
        catch (Exception ex)
        {
            Logger.Warning("[BlazeServer] connection {0} ended: {1}", conn?.ConnectionId ?? remote.ToString(), ex.Message);
            TrafficHub.Publish(new TrafficEvent(DateTimeOffset.Now, conn?.ConnectionId ?? "-", remote.ToString(),
                TrafficDirection.Info, $"Error: {ex.Message}", null, null, null));
        }
        finally
        {
            if (conn != null)
            {
                _connections.TryRemove(conn.ConnectionId, out _);
                try { _dispatcher.OnDisconnected(conn); } catch (Exception ex) { Logger.Warning("[BlazeServer] disconnect cleanup: {0}", ex.Message); }
            }
            try { client.Close(); } catch { }
            TrafficHub.Publish(new TrafficEvent(DateTimeOffset.Now, conn?.ConnectionId ?? "-", remote.ToString(),
                TrafficDirection.Disconnect, "Disconnected", null, null, null));
        }
    }

    public void Stop()
    {
        if (!_running) return;
        _cts?.Cancel();
        foreach (var l in _listeners) { try { l.Stop(); } catch { } }
        _listeners.Clear();
        foreach (var c in _connections.Values) c.Dispose();
        _connections.Clear();
        _running = false;
        Logger.Info("[BlazeServer] Stopped");
        TrafficHub.Publish(Info("Blaze server stopped"));
    }

    public void Dispose() => Stop();

    private static TrafficEvent Info(string msg)
        => new(DateTimeOffset.Now, "-", "-", TrafficDirection.Info, msg, null, null, null);
}
