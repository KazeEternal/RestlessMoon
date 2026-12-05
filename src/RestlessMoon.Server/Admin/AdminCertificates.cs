// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RestlessMoon.Logging;
using RestlessMoon.Server.Runtime;

namespace RestlessMoon.Server.Admin;

/// <summary>
/// The admin site's HTTPS certificate (modern TLS via Kestrel; unrelated to the
/// game's ProtoSSL). Modes:
///  - SelfSigned: generated once into data/admin-cert.pfx for localhost, this
///    machine's name and its LAN address. Browsers warn once.
///  - File: your own .pfx, or PEM certificate + key.
///  - LetsEncrypt: requested and renewed automatically (ACME HTTP-01 on port 80).
///    Until the first certificate arrives, the self-signed one is served.
/// The certificate is swapped live, so renewals need no restart.
/// </summary>
public sealed class AdminCertificates
{
    private readonly string _dataDir;
    private readonly string _lanIp;
    private volatile SslStreamCertificateContext? _context;
    private X509Certificate2? _leaf;
    private CancellationTokenSource? _renewCts;

    /// <summary>ACME HTTP-01 tokens currently being validated: token -> key authorization.</summary>
    public ConcurrentDictionary<string, string> AcmeChallenges { get; } = new();

    public string Mode { get; private set; } = "";
    public string? LastError { get; private set; }
    public string? AcmeStatus { get; private set; }

    public AdminCertificates(string dataDir, string lanIp)
    {
        _dataDir = dataDir;
        _lanIp = lanIp;
    }

    public SslStreamCertificateContext? Context => _context;

    public object Status() => new
    {
        mode = Mode,
        subject = _leaf?.Subject,
        issuer = _leaf?.Issuer,
        notAfter = _leaf?.NotAfter,
        thumbprint = _leaf?.Thumbprint,
        lastError = LastError,
        acme = AcmeStatus
    };

    public void Configure(CertificateSettings s)
    {
        _renewCts?.Cancel();
        LastError = null;
        Mode = s.Mode.ToString();
        try
        {
            switch (s.Mode)
            {
                case CertificateMode.File:
                    Use(LoadFile(s), Array.Empty<X509Certificate2>());
                    break;
                case CertificateMode.LetsEncrypt:
                    if (!TryLoadAcme(s.Domain)) Use(SelfSigned(), Array.Empty<X509Certificate2>());
                    _renewCts = new CancellationTokenSource();
                    _ = Task.Run(() => AcmeLoop(s, _renewCts.Token));
                    break;
                default:
                    Use(SelfSigned(), Array.Empty<X509Certificate2>());
                    break;
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Logger.Error("[Admin] certificate ({0}) failed: {1}. Falling back to self-signed.", s.Mode, ex.Message);
            Use(SelfSigned(), Array.Empty<X509Certificate2>());
        }
        Logger.Info("[Admin] HTTPS certificate: {0} (mode {1}, expires {2:yyyy-MM-dd})", _leaf?.Subject ?? "?", Mode, (object?)_leaf?.NotAfter ?? "?");
    }

    private void Use(X509Certificate2 leaf, X509Certificate2[] chain)
    {
        _leaf = leaf;
        _context = SslStreamCertificateContext.Create(leaf, new X509Certificate2Collection(chain), offline: true);
    }

    // ---------------------------------------------------------------- self-signed

    private X509Certificate2 SelfSigned()
    {
        var path = Path.Combine(_dataDir, "admin-cert.pfx");
        if (File.Exists(path))
        {
            try
            {
                var c = new X509Certificate2(path, (string?)null, X509KeyStorageFlags.Exportable);
                bool hasIp = c.Extensions.OfType<X509SubjectAlternativeNameExtension>()
                    .Any(e => e.EnumerateIPAddresses().Any(a => a.ToString() == _lanIp));
                if (c.NotAfter > DateTime.Now.AddDays(30) && hasIp) return c;
            }
            catch { /* regenerate */ }
        }
        using var key = RSA.Create(2048);
        var req = new CertificateRequest($"CN=RestlessMoon admin ({Environment.MachineName})", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddDnsName(Environment.MachineName);
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.IPv6Loopback);
        if (IPAddress.TryParse(_lanIp, out var lan)) san.AddIpAddress(lan);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        using var made = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(5));
        File.WriteAllBytes(path, made.Export(X509ContentType.Pfx));
        FilePerms.OwnerOnly(path);
        Logger.Info("[Admin] generated self-signed HTTPS certificate {0}", path);
        return new X509Certificate2(path, (string?)null, X509KeyStorageFlags.Exportable);
    }

    // ---------------------------------------------------------------- file

    private static X509Certificate2 LoadFile(CertificateSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.Path)) throw new InvalidOperationException("no certificate path set");
        X509Certificate2 c;
        if (s.Path.EndsWith(".pem", StringComparison.OrdinalIgnoreCase) || s.Path.EndsWith(".crt", StringComparison.OrdinalIgnoreCase))
        {
            c = string.IsNullOrEmpty(s.Password)
                ? X509Certificate2.CreateFromPemFile(s.Path, string.IsNullOrWhiteSpace(s.KeyPath) ? null : s.KeyPath)
                : X509Certificate2.CreateFromEncryptedPemFile(s.Path, s.Password, string.IsNullOrWhiteSpace(s.KeyPath) ? null : s.KeyPath);
            // Windows SChannel wants a persisted key.
            if (OperatingSystem.IsWindows()) c = new X509Certificate2(c.Export(X509ContentType.Pfx));
        }
        else c = new X509Certificate2(s.Path, string.IsNullOrEmpty(s.Password) ? null : s.Password, X509KeyStorageFlags.Exportable);
        if (!c.HasPrivateKey) throw new InvalidOperationException("the certificate has no private key");
        return c;
    }

    // ---------------------------------------------------------------- Let's Encrypt

    private string AcmeDir => Path.Combine(_dataDir, "acme");

    private bool TryLoadAcme(string domain)
    {
        var cert = Path.Combine(AcmeDir, "cert.pem");
        var key = Path.Combine(AcmeDir, "key.pem");
        if (!File.Exists(cert) || !File.Exists(key)) return false;
        try
        {
            var all = new X509Certificate2Collection();
            all.ImportFromPemFile(cert);
            var leaf = X509Certificate2.CreateFromPemFile(cert, key);
            if (OperatingSystem.IsWindows()) leaf = new X509Certificate2(leaf.Export(X509ContentType.Pfx));
            if (!string.Equals(leaf.GetNameInfo(X509NameType.DnsName, false), domain, StringComparison.OrdinalIgnoreCase)) return false;
            if (leaf.NotAfter < DateTime.Now) return false;
            Use(leaf, all.Skip(1).ToArray());
            return true;
        }
        catch { return false; }
    }

    private async Task AcmeLoop(CertificateSettings s, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool needs = _leaf == null || _leaf.Issuer == _leaf.Subject || _leaf.NotAfter < DateTime.Now.AddDays(30)
                         || !string.Equals(_leaf.GetNameInfo(X509NameType.DnsName, false), s.Domain, StringComparison.OrdinalIgnoreCase);
            if (needs)
            {
                if (!s.AcceptTerms || string.IsNullOrWhiteSpace(s.Domain))
                {
                    AcmeStatus = "waiting: set the domain and accept the Let's Encrypt terms in Settings";
                }
                else
                {
                    try
                    {
                        AcmeStatus = $"requesting a certificate for {s.Domain}...";
                        var acme = new AcmeClient(AcmeDir, s.UseStaging, AcmeChallenges, m => AcmeStatus = m);
                        var (certPem, keyPem) = await acme.ObtainAsync(s.Domain, s.Email, ct);
                        Directory.CreateDirectory(AcmeDir);
                        await File.WriteAllTextAsync(Path.Combine(AcmeDir, "cert.pem"), certPem, ct);
                        await File.WriteAllTextAsync(Path.Combine(AcmeDir, "key.pem"), keyPem, ct);
                        FilePerms.OwnerOnly(Path.Combine(AcmeDir, "key.pem"));
                        if (!TryLoadAcme(s.Domain)) throw new InvalidOperationException("the issued certificate could not be loaded");
                        AcmeStatus = $"issued; expires {_leaf!.NotAfter:yyyy-MM-dd}";
                        LastError = null;
                        Logger.Info("[Admin] Let's Encrypt certificate for {0} installed (expires {1:yyyy-MM-dd})", s.Domain, _leaf.NotAfter);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                    catch (Exception ex)
                    {
                        LastError = ex.Message;
                        AcmeStatus = "failed; retrying in an hour";
                        Logger.Error("[Admin] Let's Encrypt request for {0} failed: {1}", s.Domain, ex.Message);
                        try { await Task.Delay(TimeSpan.FromHours(1), ct); } catch { return; }
                        continue;
                    }
                }
            }
            try { await Task.Delay(TimeSpan.FromHours(12), ct); } catch { return; }
        }
    }
}
