// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RestlessMoon.Server.Runtime;

namespace RestlessMoon.Server.Admin;

/// <summary>
/// Minimal ACME v2 (RFC 8555) client for Let's Encrypt with the HTTP-01 challenge:
/// account (ES256 key kept in data/acme/account.key), order, challenge served by our
/// own web host on port 80 at /.well-known/acme-challenge/{token}, CSR, download.
/// </summary>
public sealed class AcmeClient
{
    private const string Production = "https://acme-v02.api.letsencrypt.org/directory";
    private const string Staging = "https://acme-staging-v02.api.letsencrypt.org/directory";

    private readonly string _dir;
    private readonly string _directoryUrl;
    private readonly ConcurrentDictionary<string, string> _challenges;
    private readonly Action<string> _status;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private ECDsa _key = null!;
    private string? _nonce, _kid;
    private JsonObject _directory = null!;

    public AcmeClient(string dir, bool staging, ConcurrentDictionary<string, string> challenges, Action<string> status)
    {
        _dir = dir;
        _directoryUrl = staging ? Staging : Production;
        _challenges = challenges;
        _status = status;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("RestlessMoon-acme/1.0");
    }

    /// <summary>Returns (certificate chain PEM, private key PEM).</summary>
    public async Task<(string CertPem, string KeyPem)> ObtainAsync(string domain, string email, CancellationToken ct)
    {
        Directory.CreateDirectory(_dir);
        LoadOrCreateAccountKey();
        _directory = JsonNode.Parse(await _http.GetStringAsync(_directoryUrl, ct))!.AsObject();

        // Account (newAccount with an existing key just returns it).
        var acct = new JsonObject { ["termsOfServiceAgreed"] = true };
        if (!string.IsNullOrWhiteSpace(email)) acct["contact"] = new JsonArray("mailto:" + email.Trim());
        var (_, accHeaders, _) = await Post(Url("newAccount"), acct, useJwk: true, ct);
        _kid = accHeaders.Location?.ToString() ?? throw new InvalidOperationException("ACME: no account URL returned");

        // Order.
        _status($"ordering a certificate for {domain}...");
        var order = new JsonObject { ["identifiers"] = new JsonArray(new JsonObject { ["type"] = "dns", ["value"] = domain }) };
        var (orderJson, orderHeaders, _) = await Post(Url("newOrder"), order, useJwk: false, ct);
        string orderUrl = orderHeaders.Location?.ToString() ?? throw new InvalidOperationException("ACME: no order URL");

        // Authorizations: HTTP-01.
        var tokens = new List<string>();
        try
        {
            foreach (var az in orderJson!["authorizations"]!.AsArray())
            {
                string azUrl = az!.GetValue<string>();
                var (authz, _, _) = await Post(azUrl, null, useJwk: false, ct);
                if (authz!["status"]!.GetValue<string>() == "valid") continue;
                var ch = authz["challenges"]!.AsArray().FirstOrDefault(c => c!["type"]!.GetValue<string>() == "http-01")
                         ?? throw new InvalidOperationException("ACME: the CA offered no http-01 challenge");
                string token = ch["token"]!.GetValue<string>();
                _challenges[token] = token + "." + Thumbprint();
                tokens.Add(token);
                _status($"proving control of {domain} (HTTP on port 80)...");
                await Post(ch["url"]!.GetValue<string>(), new JsonObject(), useJwk: false, ct);
                await PollUntil(azUrl, "valid", ct);
            }

            // Finalize with a CSR.
            _status("finalizing...");
            using var certKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var req = new CertificateRequest("CN=" + domain, certKey, HashAlgorithmName.SHA256);
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName(domain);
            req.CertificateExtensions.Add(san.Build());
            var csr = req.CreateSigningRequest();
            await Post(orderJson["finalize"]!.GetValue<string>(), new JsonObject { ["csr"] = B64(csr) }, useJwk: false, ct);
            var done = await PollUntil(orderUrl, "valid", ct);

            _status("downloading the certificate...");
            var (_, _, certBody) = await Post(done["certificate"]!.GetValue<string>(), null, useJwk: false, ct, rawBody: true);
            return (certBody!, certKey.ExportPkcs8PrivateKeyPem());
        }
        finally
        {
            foreach (var t in tokens) _challenges.TryRemove(t, out _);
        }
    }

    private string Url(string name) => _directory[name]?.GetValue<string>() ?? throw new InvalidOperationException($"ACME directory has no {name}");

    private async Task<JsonObject> PollUntil(string url, string want, CancellationToken ct)
    {
        for (int i = 0; i < 30; i++)
        {
            var (j, _, _) = await Post(url, null, useJwk: false, ct);
            string st = j!["status"]!.GetValue<string>();
            if (st == want) return j.AsObject();
            if (st == "invalid")
            {
                var detail = j.ToJsonString();
                throw new InvalidOperationException("ACME validation failed (is port 80 reachable from the internet and does the domain point here?): "
                    + (detail.Length > 600 ? detail[..600] : detail));
            }
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
        throw new TimeoutException("ACME: timed out waiting for " + want);
    }

    // ---------------------------------------------------------------- JWS

    private async Task<(JsonNode? Json, HttpResponseHeaders Headers, string? Raw)> Post(
        string url, JsonObject? payload, bool useJwk, CancellationToken ct, bool rawBody = false)
    {
        for (int attempt = 0; ; attempt++)
        {
            _nonce ??= await NewNonce(ct);
            var prot = new JsonObject { ["alg"] = "ES256", ["nonce"] = _nonce, ["url"] = url };
            if (useJwk) prot["jwk"] = Jwk(); else prot["kid"] = _kid;
            string p64 = B64(Encoding.UTF8.GetBytes(prot.ToJsonString()));
            string body64 = payload == null ? "" : B64(Encoding.UTF8.GetBytes(payload.ToJsonString()));
            var sig = _key.SignData(Encoding.ASCII.GetBytes(p64 + "." + body64), HashAlgorithmName.SHA256); // IEEE P1363 (r||s)
            var jws = new JsonObject { ["protected"] = p64, ["payload"] = body64, ["signature"] = B64(sig) };

            using var content = new StringContent(jws.ToJsonString(), Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/jose+json");
            using var resp = await _http.PostAsync(url, content, ct);
            _nonce = resp.Headers.TryGetValues("Replay-Nonce", out var n) ? n.FirstOrDefault() : null;
            string text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                if (attempt < 2 && text.Contains("badNonce")) continue;
                throw new InvalidOperationException($"ACME {(int)resp.StatusCode} from {url}: {(text.Length > 600 ? text[..600] : text)}");
            }
            if (rawBody) return (null, resp.Headers, text);
            return (text.Length > 0 ? JsonNode.Parse(text) : null, resp.Headers, null);
        }
    }

    private async Task<string> NewNonce(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Head, Url("newNonce"));
        using var resp = await _http.SendAsync(req, ct);
        return resp.Headers.GetValues("Replay-Nonce").First();
    }

    private JsonObject Jwk()
    {
        var p = _key.ExportParameters(false);
        return new JsonObject { ["crv"] = "P-256", ["kty"] = "EC", ["x"] = B64(p.Q.X!), ["y"] = B64(p.Q.Y!) };
    }

    /// <summary>RFC 7638 thumbprint: SHA-256 over the required members in lexical order, no spaces.</summary>
    private string Thumbprint()
    {
        var p = _key.ExportParameters(false);
        string json = $"{{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"{B64(p.Q.X!)}\",\"y\":\"{B64(p.Q.Y!)}\"}}";
        return B64(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private void LoadOrCreateAccountKey()
    {
        var path = Path.Combine(_dir, "account.key");
        _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (File.Exists(path)) _key.ImportFromPem(File.ReadAllText(path));
        else
        {
            File.WriteAllText(path, _key.ExportPkcs8PrivateKeyPem());
            FilePerms.OwnerOnly(path);
        }
    }

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
