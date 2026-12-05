// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using RestlessMoon.Logging;

namespace RestlessMoon.Dns;

/// <summary>
/// Small DNS server for the PS3s: names on the override list (by default *.ea.com)
/// are answered with this server's address; everything else is relayed to the
/// upstream resolvers (8.8.8.8, 4.2.2.1) and passed back unchanged.
///
/// Open-resolver protection:
///  - Lan mode relays only for private/loopback clients (a stranger on the internet
///    gets REFUSED), so it is safe even if port 53 is exposed by accident.
///  - Public mode relays for anyone but rate-limits each client address, refuses
///    ANY queries, and caps UDP answers (larger ones come back as "truncated, retry
///    over TCP", and TCP can't be spoofed). That stops the server from being used
///    to amplify attacks on someone else.
/// </summary>
public sealed class DnsServer : IDisposable
{
    private readonly DnsOptions _o;
    private readonly IPAddress _answerIp;
    private readonly List<(string Pattern, IPAddress Ip)> _overrides = new();
    private readonly List<IPEndPoint> _upstreams = new();
    private readonly ConcurrentDictionary<IPAddress, Bucket> _buckets = new();
    private readonly ConcurrentDictionary<IPAddress, long> _limitLogged = new();
    private CancellationTokenSource? _cts;
    private UdpClient? _udp;
    private TcpListener? _tcp;
    private int _tcpClients;

    public DnsMode EffectiveMode { get; }
    public bool IsRunning { get; private set; }
    public string? StartError { get; private set; }
    public DnsOptions Options => _o;

    public DnsServer(DnsOptions options, string defaultAnswerIp, string serverIp)
    {
        _o = options;
        _answerIp = IPAddress.TryParse(string.IsNullOrWhiteSpace(options.AnswerIp) ? defaultAnswerIp : options.AnswerIp, out var a)
            ? a : IPAddress.Loopback;
        EffectiveMode = options.Mode != DnsMode.Auto ? options.Mode
            : IPAddress.TryParse(serverIp, out var s) && !AddressClass.IsPrivate(s) ? DnsMode.Public : DnsMode.Lan;

        foreach (var raw in options.Overrides)
        {
            var e = raw.Trim().ToLowerInvariant();
            if (e.Length == 0) continue;
            var parts = e.Split('=', 2);
            var ip = parts.Length == 2 && IPAddress.TryParse(parts[1].Trim(), out var pip) ? pip : _answerIp;
            _overrides.Add((parts[0].Trim().TrimEnd('.'), ip));
        }
        foreach (var u in options.Upstreams)
        {
            var t = u.Trim();
            if (IPEndPoint.TryParse(t.Contains(':') ? t : t + ":53", out var ep)) _upstreams.Add(ep);
        }
    }

    private string? TryBind(IPAddress bind)
    {
        try
        {
            _udp = new UdpClient(new IPEndPoint(bind, _o.Port));
            if (OperatingSystem.IsWindows())
            {
                // Don't let an ICMP "port unreachable" from one client kill the receive loop.
                const int SIO_UDP_CONNRESET = -1744830452;
                try { _udp.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0 }, null); } catch { }
            }
            _tcp = new TcpListener(bind, _o.Port);
            _tcp.Start();
            return null;
        }
        catch (Exception ex)
        {
            try { _udp?.Dispose(); } catch { }
            try { _tcp?.Stop(); } catch { }
            _udp = null; _tcp = null;
            return $"could not bind {bind}:{_o.Port}: {ex.Message}";
        }
    }

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        var bind = IPAddress.TryParse(_o.BindAddress, out var b) ? b : IPAddress.Any;
        string? err = TryBind(bind);
        // Windows' Internet Connection Sharing service (SharedAccess, also used by Hyper-V/WSL
        // and Mobile Hotspot) holds 0.0.0.0:53. Binding the LAN address itself still works and
        // takes precedence for packets sent to that address, so fall back to it.
        if (err != null && bind.Equals(IPAddress.Any) && !_answerIp.Equals(IPAddress.Any) && !IPAddress.IsLoopback(_answerIp))
        {
            var lan = _answerIp;
            Logger.Info("[DNS] {0}; trying the LAN address {1} only", err, lan);
            if (TryBind(lan) == null) { err = null; bind = lan; }
        }
        if (err != null)
        {
            StartError = err;
            Logger.Warning("[DNS] {0}. DNS server not started (is another DNS server running here, or does this user lack permission for port {1}?)",
                StartError, _o.Port);
            return;
        }
        StartError = null;
        IsRunning = true;
        _ = Task.Run(() => UdpLoop(_cts.Token));
        _ = Task.Run(() => TcpLoop(_cts.Token));
        _ = Task.Run(() => SweepLoop(_cts.Token));
        Logger.Info("[DNS] Listening on {0}:{1} (UDP+TCP), mode {2}{3}; overrides [{4}] -> {5}; upstreams [{6}]",
            bind, _o.Port, EffectiveMode, _o.Mode == DnsMode.Auto ? " (auto)" : "",
            string.Join(", ", _overrides.Select(x => x.Pattern)), _answerIp, string.Join(", ", _upstreams));
    }

    public void Stop()
    {
        if (!IsRunning) return;
        IsRunning = false;
        _cts?.Cancel();
        try { _udp?.Dispose(); } catch { }
        try { _tcp?.Stop(); } catch { }
        Logger.Info("[DNS] Stopped");
    }

    public void Dispose() => Stop();

    // ---------------------------------------------------------------- loops

    private async Task UdpLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await _udp!.ReceiveAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }
            _ = Task.Run(async () =>
            {
                try
                {
                    var resp = await HandleAsync(r.Buffer, r.RemoteEndPoint.Address, udp: true, ct);
                    if (resp != null) await _udp!.SendAsync(resp, r.RemoteEndPoint, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { Logger.Debug("[DNS] udp reply: {0}", ex.Message); }
            }, ct);
        }
    }

    private async Task TcpLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _tcp!.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }
            if (Interlocked.Increment(ref _tcpClients) > 64) { Interlocked.Decrement(ref _tcpClients); c.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try { await ServeTcp(c, ct); }
                catch { /* client went away */ }
                finally { Interlocked.Decrement(ref _tcpClients); c.Dispose(); }
            }, ct);
        }
    }

    private async Task ServeTcp(TcpClient c, CancellationToken ct)
    {
        var remote = ((IPEndPoint)c.Client.RemoteEndPoint!).Address;
        var s = c.GetStream();
        for (int i = 0; i < 16; i++)   // a few pipelined queries per connection
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(TimeSpan.FromSeconds(10));
            var msg = await ReadFramed(s, idle.Token);
            if (msg == null) return;
            var resp = await HandleAsync(msg, remote, udp: false, ct);
            if (resp == null) return;
            await WriteFramed(s, resp, ct);
        }
    }

    private async Task SweepLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch { break; }
            long cutoff = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 120;
            foreach (var kv in _buckets) if (kv.Value.Last < cutoff) _buckets.TryRemove(kv.Key, out _);
            foreach (var kv in _limitLogged) if (kv.Value < cutoff) _limitLogged.TryRemove(kv.Key, out _);
        }
    }

    // ---------------------------------------------------------------- one query

    /// <summary>Returns the answer to send, or null to send nothing.</summary>
    public async Task<byte[]?> HandleAsync(byte[] msg, IPAddress client, bool udp, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string proto = udp ? "UDP" : "TCP";
        var q = DnsQuery.Parse(msg);
        if (q == null || q.IsResponse) return null;                    // garbage or a reflected response: drop
        bool publicMode = EffectiveMode == DnsMode.Public;
        string type = DnsQuery.TypeName(q.QType);
        string who = client.IsIPv4MappedToIPv6 ? client.MapToIPv4().ToString() : client.ToString();

        if (publicMode && !Allow(client))
        {
            // Over the limit: send nothing (answering would still reflect traffic).
            long now = Stopwatch.GetTimestamp();
            if (!_limitLogged.TryGetValue(client, out var last) || now - last > Stopwatch.Frequency * 10)
            {
                _limitLogged[client] = now;
                Publish(who, proto, q.Name, type, DnsAction.RateLimited, "over the per-client limit; dropping for now", sw);
            }
            return null;
        }

        if (q.Opcode != 0 || q.Question.Length == 0)
        {
            Publish(who, proto, q.Name, type, DnsAction.Refused, $"opcode {q.Opcode} not supported", sw);
            return q.AnswerNotImplemented();
        }

        // Our own names.
        var hit = Match(q.Name);
        if (hit != null)
        {
            if (q.QType == DnsQuery.TypeA || q.QType == DnsQuery.TypeAny)
            {
                Publish(who, proto, q.Name, type, DnsAction.Override, $"-> {hit} (rule {MatchRule(q.Name)})", sw);
                return q.AnswerA(hit, _o.OverrideTtl);
            }
            Publish(who, proto, q.Name, type, DnsAction.Override, "no record of this type (only A is overridden)", sw);
            return q.AnswerNoData();
        }

        // Everything else is relayed.
        if (!publicMode && !AddressClass.IsPrivate(client))
        {
            Publish(who, proto, q.Name, type, DnsAction.Refused, "Lan mode only relays for local/VPN clients", sw);
            return q.AnswerRefused();
        }
        if (publicMode && q.QType == DnsQuery.TypeAny)
        {
            Publish(who, proto, q.Name, type, DnsAction.Refused, "ANY queries are refused in Public mode", sw);
            return q.AnswerRefused();
        }

        foreach (var up in _upstreams)
        {
            byte[]? resp;
            try { resp = udp ? await RelayUdp(msg, q.Id, up, ct) : await RelayTcp(msg, up, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Logger.Debug("[DNS] upstream {0} failed for {1}: {2}", up, q.Name, ex.Message);
                continue;
            }
            if (resp == null) continue;
            if (udp && publicMode && resp.Length > _o.MaxUdpResponse)
            {
                Publish(who, proto, q.Name, type, DnsAction.Truncated, $"{resp.Length} bytes > {_o.MaxUdpResponse}; client told to retry over TCP", sw);
                return q.AnswerTruncated();
            }
            Publish(who, proto, q.Name, type, DnsAction.Relay, $"via {up.Address}, {resp.Length} bytes, rcode {resp[3] & 0xF}", sw);
            return resp;
        }
        Publish(who, proto, q.Name, type, DnsAction.Failed, "no upstream answered", sw);
        return q.AnswerServerFailure();
    }

    private IPAddress? Match(string name)
    {
        foreach (var (p, ip) in _overrides)
            if (Matches(p, name)) return ip;
        return null;
    }

    private string MatchRule(string name) => _overrides.FirstOrDefault(x => Matches(x.Pattern, name)).Pattern ?? "";

    private static bool Matches(string pattern, string name)
        => pattern.StartsWith("*.")
            ? name.EndsWith(pattern[1..], StringComparison.Ordinal) && name.Length > pattern.Length - 1
            : name == pattern;

    private static void Publish(string client, string proto, string name, string type, DnsAction a, string detail, Stopwatch sw)
    {
        var e = new DnsEvent(DateTimeOffset.Now, client, proto, name, type, a, detail, Math.Round(sw.Elapsed.TotalMilliseconds, 1));
        DnsHub.Publish(e);
        if (a is DnsAction.Override or DnsAction.Refused or DnsAction.RateLimited or DnsAction.Failed)
            Logger.Info("[DNS] {0} {1} {2} {3}: {4} {5}", client, proto, type, name, a, detail);
        else
            Logger.Debug("[DNS] {0} {1} {2} {3}: {4} {5}", client, proto, type, name, a, detail);
    }

    // ---------------------------------------------------------------- upstream

    private async Task<byte[]?> RelayUdp(byte[] msg, ushort id, IPEndPoint up, CancellationToken ct)
    {
        using var u = new UdpClient(up.AddressFamily);
        using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
        to.CancelAfter(_o.UpstreamTimeoutMs);
        await u.SendAsync(msg, up, to.Token);
        while (true)
        {
            var r = await u.ReceiveAsync(to.Token);
            if (!r.RemoteEndPoint.Equals(up) || r.Buffer.Length < 12) continue;
            if (BinaryPrimitives.ReadUInt16BigEndian(r.Buffer) != id) continue;
            return r.Buffer;
        }
    }

    private async Task<byte[]?> RelayTcp(byte[] msg, IPEndPoint up, CancellationToken ct)
    {
        using var c = new TcpClient(up.AddressFamily);
        using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
        to.CancelAfter(_o.UpstreamTimeoutMs * 2);
        await c.ConnectAsync(up, to.Token);
        var s = c.GetStream();
        await WriteFramed(s, msg, to.Token);
        return await ReadFramed(s, to.Token);
    }

    private static async Task<byte[]?> ReadFramed(Stream s, CancellationToken ct)
    {
        var len = new byte[2];
        if (!await ReadExact(s, len, ct)) return null;
        int n = BinaryPrimitives.ReadUInt16BigEndian(len);
        if (n == 0) return null;
        var buf = new byte[n];
        return await ReadExact(s, buf, ct) ? buf : null;
    }

    private static async Task WriteFramed(Stream s, byte[] msg, CancellationToken ct)
    {
        var buf = new byte[msg.Length + 2];
        BinaryPrimitives.WriteUInt16BigEndian(buf, (ushort)msg.Length);
        msg.CopyTo(buf, 2);
        await s.WriteAsync(buf, ct);
        await s.FlushAsync(ct);
    }

    private static async Task<bool> ReadExact(Stream s, byte[] buf, CancellationToken ct)
    {
        int got = 0;
        while (got < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(got), ct);
            if (n == 0) return false;
            got += n;
        }
        return true;
    }

    // ---------------------------------------------------------------- rate limit

    private sealed class Bucket { public double Tokens; public long Last; }

    private bool Allow(IPAddress ip)
    {
        long now = Stopwatch.GetTimestamp();
        var b = _buckets.GetOrAdd(ip, _ => new Bucket { Tokens = _o.RateLimitBurst, Last = now });
        lock (b)
        {
            double secs = (now - b.Last) / (double)Stopwatch.Frequency;
            b.Last = now;
            b.Tokens = Math.Min(_o.RateLimitBurst, b.Tokens + secs * _o.RateLimitPerSecond);
            if (b.Tokens < 1) return false;
            b.Tokens -= 1;
            return true;
        }
    }
}
