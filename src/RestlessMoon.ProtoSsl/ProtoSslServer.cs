// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using RestlessMoon.Logging;

namespace RestlessMoon.ProtoSsl;

/// <summary>
/// Terminates an EA ProtoSSL connection and returns a plaintext Stream carrying the
/// decrypted Blaze packet stream.
///
/// The retail Fuse client speaks SSL 3.0 + RC4 only (confirmed on the wire: SSLv3
/// ClientHello offering RC4_128_SHA/MD5). Neither BouncyCastle 2.x nor .NET will
/// process an SSLv3 handshake, so the transport is hand-rolled in
/// <see cref="SslV3Server"/>. We serve the Bug_OldProtoSSL bypass certificate so the
/// client accepts our identity without a valid CA chain.
/// </summary>
public static class ProtoSslServer
{
    public static Stream Authenticate(Stream inner, BypassCertificate.Result cert)
    {
        try
        {
            return SslV3Server.Authenticate(inner, cert);
        }
        catch (Exception ex)
        {
            Logger.Warning("[ProtoSSL] Handshake failed: {0}", ex.Message);
            throw;
        }
    }
}
