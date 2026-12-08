// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Encodings;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;
using RestlessMoon.Logging;

namespace RestlessMoon.ProtoSsl;

/// <summary>
/// Hand-rolled SSL 3.0 server (RFC 6101) with RC4 stream cipher and RSA key
/// exchange. Written because BouncyCastle 2.x and .NET both refuse to process an
/// SSLv3 handshake, yet SSLv3 is the ONLY protocol EA's retail ProtoSSL client
/// (Fuse / BlazeSDK) offers - confirmed on the wire (Wireshark: "SSLv3 Client Hello").
///
/// RSA key exchange (no forward secrecy) is deliberate: the premaster secret is
/// encrypted to our certificate's public key, so Wireshark can decrypt the entire
/// session afterward from our exported private key (Preferences > RSA Keys).
///
/// Serves the Bug_OldProtoSSL bypass certificate so the client accepts our identity
/// without a valid CA chain.
/// </summary>
public static class SslV3Server
{
    public static Stream Authenticate(Stream inner, BypassCertificate.Result cert)
    {
        var rec = new SslV3Record(inner);
        var hs = new SslV3Handshake(rec, cert);
        hs.Run();
        Logger.Info("[ProtoSSL] SSLv3 handshake complete (RC4). Secure channel established.");
        return new SslV3Stream(rec);
    }
}

/// <summary>SSLv3 content types.</summary>
internal static class ContentType
{
    public const byte ChangeCipherSpec = 20;
    public const byte Alert = 21;
    public const byte Handshake = 22;
    public const byte ApplicationData = 23;
}

/// <summary>SSLv3 handshake message types.</summary>
internal static class HsType
{
    public const byte ClientHello = 1;
    public const byte ServerHello = 2;
    public const byte Certificate = 11;
    public const byte ServerHelloDone = 14;
    public const byte ClientKeyExchange = 16;
    public const byte Finished = 20;
}

/// <summary>
/// SSLv3 record layer. Reads/writes records; applies RC4 + SSLv3 MAC once each
/// direction's cipher is activated. RC4 keystream is continuous across records, so
/// the engine instances persist for the life of the connection.
/// </summary>
internal sealed class SslV3Record
{
    private static readonly byte[] Version = { 0x03, 0x00 };

    private readonly Stream _inner;
    private readonly object _writeLock = new();

    // Read side (client -> server).
    private RC4Engine? _readCipher;
    private byte[]? _readMac;
    private ulong _readSeq;
    private bool _readActive;

    // Write side (server -> client).
    private RC4Engine? _writeCipher;
    private byte[]? _writeMac;
    private ulong _writeSeq;
    private bool _writeActive;

    private int _macLen;
    private bool _useSha;

    public SslV3Record(Stream inner) => _inner = inner;

    /// <summary>Closes the underlying transport, which also aborts a Read blocked on it.</summary>
    public void Close() { try { _inner.Dispose(); } catch { } }

    public void SetCipherParams(int macLen, bool useSha) { _macLen = macLen; _useSha = useSha; }

    public void ActivateRead(byte[] key, byte[] macSecret)
    {
        _readCipher = new RC4Engine();
        _readCipher.Init(false, new KeyParameter(key));
        _readMac = macSecret;
        _readSeq = 0;
        _readActive = true;
    }

    public void ActivateWrite(byte[] key, byte[] macSecret)
    {
        _writeCipher = new RC4Engine();
        _writeCipher.Init(true, new KeyParameter(key));
        _writeMac = macSecret;
        _writeSeq = 0;
        _writeActive = true;
    }

    public (byte type, byte[] payload) ReadRecord()
    {
        var header = ReadFull(5);
        byte type = header[0];
        int len = (header[3] << 8) | header[4];
        byte[] body = len == 0 ? Array.Empty<byte>() : ReadFull(len);

        if (_readActive && type != ContentType.ChangeCipherSpec)
        {
            byte[] plain = new byte[body.Length];
            _readCipher!.ProcessBytes(body, 0, body.Length, plain, 0);
            int fragLen = plain.Length - _macLen;
            if (fragLen < 0) throw new IOException("[ProtoSSL] Record shorter than MAC length.");
            byte[] fragment = plain[..fragLen];
            byte[] gotMac = plain[fragLen..];
            byte[] wantMac = ComputeMac(_readMac!, _readSeq, type, fragment);
            if (!FixedEquals(gotMac, wantMac))
                Logger.Warning("[ProtoSSL] Inbound MAC mismatch (seq={0}, type={1}). Continuing.", _readSeq, type);
            _readSeq++;
            return (type, fragment);
        }

        return (type, body);
    }

    public void WriteRecord(byte type, byte[] data)
    {
        lock (_writeLock)
        {
            byte[] outBody;
            if (_writeActive && type != ContentType.ChangeCipherSpec)
            {
                byte[] mac = ComputeMac(_writeMac!, _writeSeq, type, data);
                byte[] plain = Concat(data, mac);
                outBody = new byte[plain.Length];
                _writeCipher!.ProcessBytes(plain, 0, plain.Length, outBody, 0);
                _writeSeq++;
            }
            else
            {
                outBody = data;
            }

            var header = new byte[5];
            header[0] = type;
            header[1] = Version[0];
            header[2] = Version[1];
            header[3] = (byte)(outBody.Length >> 8);
            header[4] = (byte)outBody.Length;
            _inner.Write(header, 0, 5);
            if (outBody.Length > 0) _inner.Write(outBody, 0, outBody.Length);
            _inner.Flush();
        }
    }

    /// <summary>
    /// SSLv3 MAC: hash(secret + pad2 + hash(secret + pad1 + seq + type + len + fragment)).
    /// pad1=0x36, pad2=0x5c; repeated 48x for MD5, 40x for SHA.
    /// </summary>
    private byte[] ComputeMac(byte[] secret, ulong seq, byte type, byte[] fragment)
    {
        int padLen = _useSha ? 40 : 48;
        byte[] pad1 = Fill(0x36, padLen);
        byte[] pad2 = Fill(0x5c, padLen);

        var inner = new MemoryStream();
        inner.Write(secret); inner.Write(pad1);
        inner.Write(SeqBytes(seq));
        inner.WriteByte(type);
        inner.WriteByte((byte)(fragment.Length >> 8));
        inner.WriteByte((byte)fragment.Length);
        inner.Write(fragment);
        byte[] innerHash = Hash(inner.ToArray());

        var outer = new MemoryStream();
        outer.Write(secret); outer.Write(pad2); outer.Write(innerHash);
        return Hash(outer.ToArray());
    }

    private byte[] Hash(byte[] data) => _useSha ? SHA1.HashData(data) : MD5.HashData(data);

    private byte[] ReadFull(int count)
    {
        var buf = new byte[count];
        int off = 0;
        while (off < count)
        {
            int n = _inner.Read(buf, off, count - off);
            if (n <= 0) throw new EndOfStreamException("[ProtoSSL] Connection closed mid-record.");
            off += n;
        }
        return buf;
    }

    private static byte[] SeqBytes(ulong seq)
    {
        var b = new byte[8];
        for (int i = 7; i >= 0; i--) { b[i] = (byte)(seq & 0xFF); seq >>= 8; }
        return b;
    }

    private static byte[] Fill(byte v, int n) { var b = new byte[n]; Array.Fill(b, v); return b; }
    private static byte[] Concat(byte[] a, byte[] b) { var r = new byte[a.Length + b.Length]; Buffer.BlockCopy(a, 0, r, 0, a.Length); Buffer.BlockCopy(b, 0, r, a.Length, b.Length); return r; }
    private static bool FixedEquals(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        int diff = 0;
        for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }
}

/// <summary>Drives the SSLv3 handshake to completion and activates both cipher directions.</summary>
internal sealed class SslV3Handshake
{
    private static readonly byte[] SenderClient = { 0x43, 0x4C, 0x4E, 0x54 }; // "CLNT"
    private static readonly byte[] SenderServer = { 0x53, 0x52, 0x56, 0x52 }; // "SRVR"

    private readonly SslV3Record _rec;
    private readonly BypassCertificate.Result _cert;
    private readonly List<byte> _hs = new();       // running handshake-message transcript
    private readonly List<byte> _inBuf = new();    // buffered handshake bytes awaiting parse

    public SslV3Record State => _rec;

    public SslV3Handshake(SslV3Record rec, BypassCertificate.Result cert)
    {
        _rec = rec;
        _cert = cert;
    }

    public void Run()
    {
        // --- 1. ClientHello ---
        var (chType, chBody, chRaw) = ReadHs();
        if (chType != HsType.ClientHello)
            throw new IOException($"[ProtoSSL] Expected ClientHello, got handshake type {chType}.");
        _hs.AddRange(chRaw);

        int p = 0;
        byte clientMajor = chBody[p++], clientMinor = chBody[p++];
        byte[] clientRandom = chBody[p..(p + 32)]; p += 32;
        int sidLen = chBody[p++]; p += sidLen;
        int csLen = (chBody[p] << 8) | chBody[p + 1]; p += 2;
        var offered = new List<int>();
        for (int i = 0; i < csLen; i += 2) offered.Add((chBody[p + i] << 8) | chBody[p + i + 1]);
        p += csLen;

        Logger.Info("[ProtoSSL] ClientHello: version={0}.{1}, {2} cipher suite(s) offered: {3}",
            clientMajor, clientMinor, offered.Count, string.Join(" ", offered.ConvertAll(c => "0x" + c.ToString("X4"))));

        // --- choose cipher: prefer RC4_128_SHA (0x0005), fall back to RC4_128_MD5 (0x0004) ---
        int chosen;
        bool useSha;
        int macLen;
        if (offered.Contains(0x0005)) { chosen = 0x0005; useSha = true; macLen = 20; }
        else if (offered.Contains(0x0004)) { chosen = 0x0004; useSha = false; macLen = 16; }
        else
        {
            Logger.Warning("[ProtoSSL] Client offered no RC4 suite we support; defaulting to RC4_128_SHA and hoping.");
            chosen = 0x0005; useSha = true; macLen = 20;
        }
        _rec.SetCipherParams(macLen, useSha);
        int keyLen = 16; // RC4-128
        Logger.Info("[ProtoSSL] Selected cipher 0x{0:X4} ({1}).", chosen, useSha ? "RC4_128_SHA" : "RC4_128_MD5");

        // --- 2. ServerHello ---
        byte[] serverRandom = BuildServerRandom();
        var sh = new MemoryStream();
        sh.WriteByte(0x03); sh.WriteByte(0x00);     // SSLv3
        sh.Write(serverRandom);
        sh.WriteByte(0x00);                          // empty session id
        sh.WriteByte((byte)(chosen >> 8)); sh.WriteByte((byte)chosen);
        sh.WriteByte(0x00);                          // no compression
        SendHs(HsType.ServerHello, sh.ToArray());

        // --- 3. Certificate (the Bug_OldProtoSSL bypass cert) ---
        byte[] der = _cert.DerCertificate;
        var cm = new MemoryStream();
        WriteUint24(cm, der.Length + 3);             // certificate_list length
        WriteUint24(cm, der.Length);                 // this cert length
        cm.Write(der);
        SendHs(HsType.Certificate, cm.ToArray());

        // --- 4. ServerHelloDone ---
        SendHs(HsType.ServerHelloDone, Array.Empty<byte>());

        // --- 5. ClientKeyExchange (SSLv3: raw RSA-encrypted premaster, NO length prefix) ---
        var (ckeType, ckeBody, ckeRaw) = ReadHs();
        if (ckeType != HsType.ClientKeyExchange)
            throw new IOException($"[ProtoSSL] Expected ClientKeyExchange, got {ckeType}.");
        _hs.AddRange(ckeRaw);

        byte[] premaster = RsaDecrypt(ckeBody);
        if (premaster.Length != 48)
            Logger.Warning("[ProtoSSL] Premaster secret is {0} bytes (expected 48). Decryption may be off.", premaster.Length);
        else
            Logger.Info("[ProtoSSL] Premaster decrypted OK; client_version in premaster = {0}.{1}.", premaster[0], premaster[1]);

        // --- 6. Derive master secret + key block (SSLv3 construction) ---
        byte[] master = SslExpand(premaster, clientRandom, serverRandom, 48);
        int needed = 2 * macLen + 2 * keyLen;
        byte[] keyBlock = SslExpand(master, serverRandom, clientRandom, needed); // note: server+client order for keys
        int q = 0;
        byte[] clientMac = keyBlock[q..(q += macLen)];
        byte[] serverMac = keyBlock[q..(q += macLen)];
        byte[] clientKey = keyBlock[q..(q += keyLen)];
        byte[] serverKey = keyBlock[q..(q += keyLen)];


        // --- 7. Client ChangeCipherSpec ---
        var (ccsType, _) = _rec.ReadRecord();
        if (ccsType != ContentType.ChangeCipherSpec)
            throw new IOException($"[ProtoSSL] Expected ChangeCipherSpec, got content type {ccsType}.");
        _rec.ActivateRead(clientKey, clientMac);

        // --- 8. Client Finished (encrypted) ---
        var (finType, finBody, finRaw) = ReadHs();
        if (finType != HsType.Finished)
            throw new IOException($"[ProtoSSL] Expected client Finished, got {finType}.");
        byte[] expected = SslFinished(master, _hs.ToArray(), SenderClient);
        if (!ConstEq(expected, finBody))
            Logger.Warning("[ProtoSSL] Client Finished verify mismatch - key derivation likely off. Continuing to observe.");
        else
            Logger.Info("[ProtoSSL] Client Finished verified. Key schedule is correct.");
        _hs.AddRange(finRaw);

        // --- 9. Server ChangeCipherSpec ---
        _rec.WriteRecord(ContentType.ChangeCipherSpec, new byte[] { 0x01 });
        _rec.ActivateWrite(serverKey, serverMac);

        // --- 10. Server Finished (encrypted) ---
        byte[] serverFin = SslFinished(master, _hs.ToArray(), SenderServer);
        SendHs(HsType.Finished, serverFin);
    }

    // ---- handshake message IO ----

    private (byte type, byte[] body, byte[] raw) ReadHs()
    {
        while (true)
        {
            if (_inBuf.Count >= 4)
            {
                int len = (_inBuf[1] << 16) | (_inBuf[2] << 8) | _inBuf[3];
                if (_inBuf.Count >= 4 + len)
                {
                    byte type = _inBuf[0];
                    byte[] raw = _inBuf.GetRange(0, 4 + len).ToArray();
                    byte[] body = _inBuf.GetRange(4, len).ToArray();
                    _inBuf.RemoveRange(0, 4 + len);
                    return (type, body, raw);
                }
            }
            var (ct, payload) = _rec.ReadRecord();
            if (ct != ContentType.Handshake)
                throw new IOException($"[ProtoSSL] Expected handshake record, got content type {ct}.");
            _inBuf.AddRange(payload);
        }
    }

    private void SendHs(byte hsType, byte[] body)
    {
        var msg = new byte[4 + body.Length];
        msg[0] = hsType;
        msg[1] = (byte)(body.Length >> 16);
        msg[2] = (byte)(body.Length >> 8);
        msg[3] = (byte)body.Length;
        Buffer.BlockCopy(body, 0, msg, 4, body.Length);
        _hs.AddRange(msg);
        _rec.WriteRecord(ContentType.Handshake, msg);
    }

    // ---- crypto helpers ----

    private byte[] RsaDecrypt(byte[] encrypted)
    {
        var engine = new Pkcs1Encoding(new RsaEngine());
        engine.Init(false, _cert.PrivateKey);
        return engine.ProcessBlock(encrypted, 0, encrypted.Length);
    }

    /// <summary>
    /// SSLv3 key-material expansion. For the master secret call with
    /// (secret=premaster, r1=clientRandom, r2=serverRandom). For the key block call
    /// with (secret=master, r1=serverRandom, r2=clientRandom).
    /// output_i = MD5(secret + SHA(salt_i + secret + r1 + r2)), salts = A, BB, CCC, ...
    /// </summary>
    private static byte[] SslExpand(byte[] secret, byte[] r1, byte[] r2, int length)
    {
        var outBuf = new List<byte>(length + 16);
        int i = 0;
        while (outBuf.Count < length)
        {
            i++;
            byte[] salt = new byte[i];
            Array.Fill(salt, (byte)('A' + (i - 1)));

            var shaIn = new MemoryStream();
            shaIn.Write(salt); shaIn.Write(secret); shaIn.Write(r1); shaIn.Write(r2);
            byte[] shaOut = SHA1.HashData(shaIn.ToArray());

            var md5In = new MemoryStream();
            md5In.Write(secret); md5In.Write(shaOut);
            outBuf.AddRange(MD5.HashData(md5In.ToArray()));
        }
        return outBuf.GetRange(0, length).ToArray();
    }

    /// <summary>
    /// SSLv3 Finished = MD5(master + pad2 + MD5(hsMsgs + sender + master + pad1)) ++
    ///                  SHA(master + pad2 + SHA(hsMsgs + sender + master + pad1)).
    /// pad lengths: MD5 48, SHA 40.
    /// </summary>
    private static byte[] SslFinished(byte[] master, byte[] hsMsgs, byte[] sender)
    {
        byte[] md5p1 = Rep(0x36, 48), md5p2 = Rep(0x5c, 48);
        byte[] shap1 = Rep(0x36, 40), shap2 = Rep(0x5c, 40);

        var md5InnerIn = new MemoryStream();
        md5InnerIn.Write(hsMsgs); md5InnerIn.Write(sender); md5InnerIn.Write(master); md5InnerIn.Write(md5p1);
        byte[] md5Inner = MD5.HashData(md5InnerIn.ToArray());
        var md5OuterIn = new MemoryStream();
        md5OuterIn.Write(master); md5OuterIn.Write(md5p2); md5OuterIn.Write(md5Inner);
        byte[] md5Final = MD5.HashData(md5OuterIn.ToArray());

        var shaInnerIn = new MemoryStream();
        shaInnerIn.Write(hsMsgs); shaInnerIn.Write(sender); shaInnerIn.Write(master); shaInnerIn.Write(shap1);
        byte[] shaInner = SHA1.HashData(shaInnerIn.ToArray());
        var shaOuterIn = new MemoryStream();
        shaOuterIn.Write(master); shaOuterIn.Write(shap2); shaOuterIn.Write(shaInner);
        byte[] shaFinal = SHA1.HashData(shaOuterIn.ToArray());

        var r = new byte[36];
        Buffer.BlockCopy(md5Final, 0, r, 0, 16);
        Buffer.BlockCopy(shaFinal, 0, r, 16, 20);
        return r;
    }

    private static byte[] BuildServerRandom()
    {
        var b = new byte[32];
        uint t = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        b[0] = (byte)(t >> 24); b[1] = (byte)(t >> 16); b[2] = (byte)(t >> 8); b[3] = (byte)t;
        RandomNumberGenerator.Fill(b.AsSpan(4));
        return b;
    }

    private static void WriteUint24(Stream s, int v) { s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
    private static byte[] Rep(byte v, int n) { var b = new byte[n]; Array.Fill(b, v); return b; }
    private static bool ConstEq(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        int d = 0; for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i]; return d == 0;
    }
}

/// <summary>
/// Plaintext duplex stream over a live SSLv3 record layer. Carries the decrypted
/// Blaze packet stream. Reads coalesce application-data records into an internal
/// buffer; writes emit one application-data record per call.
/// </summary>
internal sealed class SslV3Stream : Stream
{
    private readonly SslV3Record _rec;
    private byte[] _buffer = Array.Empty<byte>();
    private int _bufPos;
    private bool _closed;

    public SslV3Stream(SslV3Record rec) => _rec = rec;

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_bufPos >= _buffer.Length)
        {
            if (_closed) return 0;
            while (true)
            {
                var (type, payload) = _rec.ReadRecord();
                if (type == ContentType.ApplicationData)
                {
                    if (payload.Length == 0) continue;
                    _buffer = payload; _bufPos = 0; break;
                }
                if (type == ContentType.Alert) { _closed = true; return 0; }
                // ChangeCipherSpec / Handshake (renegotiation) mid-stream: ignore and keep reading.
            }
        }
        int n = Math.Min(count, _buffer.Length - _bufPos);
        Buffer.BlockCopy(_buffer, _bufPos, buffer, offset, n);
        _bufPos += n;
        return n;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        // SSLv3 records cap at 2^14 bytes; fragment larger writes.
        const int max = 16384;
        int sent = 0;
        while (sent < count)
        {
            int chunk = Math.Min(max, count - sent);
            byte[] slice = new byte[chunk];
            Buffer.BlockCopy(buffer, offset + sent, slice, 0, chunk);
            _rec.WriteRecord(ContentType.ApplicationData, slice);
            sent += chunk;
        }
    }

    // The base Stream's async Read and Write share one semaphore (BeginRead/BeginWrite). With
    // only sync Read/Write overridden, a write from another thread (a push to this client)
    // waited for the session loop's pending ReadAsync, i.e. until the client next sent
    // something: pushes arrived up to one ping (15 s) late. Seen 2026-12-08: a matchmaking
    // NotifyGameSetup reached the joiner 6 s late and the host's NotifyPlayerJoining 12 s
    // late. Writing synchronously here keeps writes independent of the pending read;
    // WriteRecord has its own lock.
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer, offset, count);
        return Task.CompletedTask;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] copy = buffer.ToArray();
        Write(copy, 0, copy.Length);
        return ValueTask.CompletedTask;
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    // Disposing must close the socket underneath. Without this, disposing the connection
    // (idle timeout, admin Disconnect) left the blocking Read waiting forever on a console
    // whose cable was pulled (seen 2026-12-04).
    protected override void Dispose(bool disposing)
    {
        if (disposing) { _closed = true; _rec.Close(); }
        base.Dispose(disposing);
    }
}
