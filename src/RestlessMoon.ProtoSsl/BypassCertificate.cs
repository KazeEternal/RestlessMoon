// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using RestlessMoon.Logging;

namespace RestlessMoon.ProtoSsl;

/// <summary>
/// Generates a self-signed RSA certificate and applies the "Bug_OldProtoSSL" patch:
/// the top-level signatureAlgorithm OID is changed from sha1WithRSA
/// (1.2.840.113549.1.1.5) to rsaEncryption (1.2.840.113549.1.1.1) by flipping its
/// final byte (0x05 -> 0x01). Old EA ProtoSSL then treats the signature hash length
/// as 0 and a zero-length memcmp reports the signature valid.
///
/// Reference: github.com/Aim4kill/Bug_OldProtoSSL (confirmed BF3/BF4, same ProtoSSL
/// era as Fuse 2013).
///
/// The signature is bypassed, but ProtoSSL STILL:
///  (a) parses the cert into C/ST/L/O/OU/CN (format string "C=%s, ST=%s, L=%s,
///      O=%s, OU=%s, CN=%s" at EBOOT 0x0122A144) and matches the cert's ISSUER
///      against an embedded CA subject to pick the trust anchor; and
///  (b) checks the SUBJECT CN against the hostname it connected to
///      ("certificate not issued to this host").
///
/// So the issuer DN must byte-match an embedded CA and the subject CN must be the
/// resolved redirector hostname. Values below are extracted verbatim from Fuse's
/// EBOOT.elf (BLUS31040):
///   GOS 2011 CA subject (issuer of the gosredirector cert):
///     C=US, ST=California, L=Redwood City, O=Electronic Arts, Inc.,
///     OU=Global Online Studio, CN=GOS 2011 Certificate Authority
///   (The other embedded CA is "OTG3 Certificate Authority",
///    OU=Online Technology Group - use <see cref="EaName"/> to target it if needed.)
/// </summary>
public static class BypassCertificate
{
    private static readonly byte[] Sha1RsaOid =
        { 0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x01, 0x05 };

    public sealed record Result(
        byte[] DerCertificate,
        AsymmetricKeyParameter PrivateKey,
        string CertPemPath,
        string KeyPemPath,
        string SubjectText,
        string IssuerText);

    /// <summary>
    /// Builds an EA-style distinguished name from ordered C/ST/L/O/OU/CN components.
    /// Uses the structured X509Name constructor so values containing commas (e.g.
    /// "Electronic Arts, Inc.") are not mis-split into separate RDNs.
    /// </summary>
    public static X509Name EaName(string c, string st, string l, string o, string ou, string cn)
    {
        var ordering = new List<DerObjectIdentifier>
            { X509Name.C, X509Name.ST, X509Name.L, X509Name.O, X509Name.OU, X509Name.CN };
        var values = new List<string> { c, st, l, o, ou, cn };
        return new X509Name(ordering, values);
    }

    /// <summary>The GOS 2011 Certificate Authority DN embedded in Fuse's EBOOT.</summary>
    public static X509Name Gos2011CaName() =>
        EaName("US", "California", "Redwood City", "Electronic Arts, Inc.",
               "Global Online Studio", "GOS 2011 Certificate Authority");

    /// <summary>
    /// Convenience: build a redirector certificate for <paramref name="hostname"/>,
    /// issued by the embedded GOS 2011 CA, with the OID bypass applied.
    /// </summary>
    public static Result CreateForGosRedirector(string hostname, string outputDir)
    {
        var subject = EaName("US", "California", "Redwood City", "Electronic Arts, Inc.",
                             "Global Online Studio", hostname);
        return Create(subject, Gos2011CaName(), outputDir);
    }

    /// <summary>String overload (hostnames/overrides). Comma-bearing values must be
    /// escaped by the caller; prefer <see cref="EaName"/> / <see cref="Create(X509Name,X509Name,string)"/>.</summary>
    public static Result Create(string subjectDn, string issuerDn, string outputDir)
        => Create(new X509Name(subjectDn), new X509Name(issuerDn), outputDir);

    public static Result Create(X509Name subject, X509Name issuer, string outputDir)
    {
        Directory.CreateDirectory(outputDir);

        var random = new SecureRandom();
        var keyGen = new Org.BouncyCastle.Crypto.Generators.RsaKeyPairGenerator();
        keyGen.Init(new KeyGenerationParameters(random, 2048));
        var keyPair = keyGen.GenerateKeyPair();

        var certGen = new X509V3CertificateGenerator();
        var serial = BigInteger.ProbablePrime(120, random);
        certGen.SetSerialNumber(serial);
        certGen.SetIssuerDN(issuer);
        certGen.SetSubjectDN(subject);
        certGen.SetNotBefore(DateTime.UtcNow.AddDays(-7));
        certGen.SetNotAfter(DateTime.UtcNow.AddYears(20));
        certGen.SetPublicKey(keyPair.Public);

        // Sign with SHA1withRSA so the DER carries the sha1WithRSA OID we then patch.
        ISignatureFactory sigFactory = new Asn1SignatureFactory("SHA1WITHRSA", keyPair.Private, random);
        var bcCert = certGen.Generate(sigFactory);
        byte[] der = bcCert.GetEncoded();

        int found = PatchAlgorithmIdentifier(der);
        string subjText = subject.ToString();
        string issText = issuer.ToString();
        Logger.Info("[Cert] Bypass cert built. subject='{0}' issuer='{1}'. Signature-OID occurrences found={2} (patched the outer algorithmIdentifier sha1WithRSA -> rsaEncryption).", subjText, issText, found);
        if (found == 0)
            Logger.Warning("[Cert] Signature OID pattern not found - bypass patch did NOT apply. Verify cert generation.");

        string certPem = Path.Combine(outputDir, "restlessmoon_cert.pem");
        string keyPem = Path.Combine(outputDir, "restlessmoon_key.pem");
        WriteCertPem(der, certPem);
        WriteKeyPem(keyPair.Private, keyPem);
        Logger.Info("[Cert] Wrote {0} and {1} (give the key to Wireshark: Preferences > RSA Keys).", certPem, keyPem);

        return new Result(der, keyPair.Private, certPem, keyPem, subjText, issText);
    }

    private static int PatchAlgorithmIdentifier(byte[] der)
    {
        var positions = new List<int>();
        for (int i = 0; i + Sha1RsaOid.Length <= der.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < Sha1RsaOid.Length; j++)
                if (der[i + j] != Sha1RsaOid[j]) { match = false; break; }
            if (match) positions.Add(i);
        }
        if (positions.Count == 0) return 0;
        int last = positions[^1];
        der[last + Sha1RsaOid.Length - 1] = 0x01; // 05 -> 01 : rsaEncryption
        return positions.Count;
    }

    private static void WriteCertPem(byte[] der, string path)
    {
        string b64 = Convert.ToBase64String(der);
        using var w = new StreamWriter(path, false);
        w.WriteLine("-----BEGIN CERTIFICATE-----");
        for (int i = 0; i < b64.Length; i += 64) w.WriteLine(b64.Substring(i, Math.Min(64, b64.Length - i)));
        w.WriteLine("-----END CERTIFICATE-----");
    }

    private static void WriteKeyPem(AsymmetricKeyParameter privateKey, string path)
    {
        var pkInfo = PrivateKeyInfoFactory.CreatePrivateKeyInfo(privateKey);
        byte[] der = pkInfo.GetDerEncoded();
        string b64 = Convert.ToBase64String(der);
        using var w = new StreamWriter(path, false);
        w.WriteLine("-----BEGIN PRIVATE KEY-----");
        for (int i = 0; i < b64.Length; i += 64) w.WriteLine(b64.Substring(i, Math.Min(64, b64.Length - i)));
        w.WriteLine("-----END PRIVATE KEY-----");
    }
}
