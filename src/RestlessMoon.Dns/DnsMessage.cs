// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace RestlessMoon.Dns;

/// <summary>
/// Just enough of RFC 1035 to read a query's first question and to build the few
/// answers we produce ourselves (override A record, empty NODATA, REFUSED, NOTIMP,
/// truncated). Relayed answers are passed through byte for byte.
/// </summary>
public sealed class DnsQuery
{
    public ushort Id { get; init; }
    public ushort Flags { get; init; }
    public string Name { get; init; } = "";
    public ushort QType { get; init; }
    public ushort QClass { get; init; }
    /// <summary>The raw question section (name + type + class), copied into our answers.</summary>
    public byte[] Question { get; init; } = Array.Empty<byte>();

    public bool IsResponse => (Flags & 0x8000) != 0;
    public int Opcode => (Flags >> 11) & 0xF;
    public bool RecursionDesired => (Flags & 0x0100) != 0;

    public const ushort TypeA = 1, TypeAAAA = 28, TypeAny = 255;

    public static string TypeName(ushort t) => t switch
    {
        1 => "A", 2 => "NS", 5 => "CNAME", 6 => "SOA", 12 => "PTR", 15 => "MX", 16 => "TXT",
        28 => "AAAA", 33 => "SRV", 41 => "OPT", 64 => "SVCB", 65 => "HTTPS", 255 => "ANY",
        _ => "TYPE" + t
    };

    /// <summary>Parses the header and the first question. Null if malformed.</summary>
    public static DnsQuery? Parse(ReadOnlySpan<byte> m)
    {
        if (m.Length < 12) return null;
        ushort id = BinaryPrimitives.ReadUInt16BigEndian(m);
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(m[2..]);
        ushort qd = BinaryPrimitives.ReadUInt16BigEndian(m[4..]);
        if (qd < 1) return new DnsQuery { Id = id, Flags = flags };

        int pos = 12;
        var sb = new StringBuilder();
        int labels = 0;
        while (true)
        {
            if (pos >= m.Length) return null;
            int len = m[pos];
            if (len == 0) { pos++; break; }
            if ((len & 0xC0) != 0) return null;          // no compression in a question we accept
            if (pos + 1 + len > m.Length || ++labels > 127) return null;
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.ASCII.GetString(m.Slice(pos + 1, len)));
            pos += 1 + len;
        }
        if (pos + 4 > m.Length) return null;
        ushort qtype = BinaryPrimitives.ReadUInt16BigEndian(m[pos..]);
        ushort qclass = BinaryPrimitives.ReadUInt16BigEndian(m[(pos + 2)..]);
        pos += 4;
        return new DnsQuery
        {
            Id = id, Flags = flags, Name = sb.ToString().ToLowerInvariant(), QType = qtype, QClass = qclass,
            Question = m[12..pos].ToArray()
        };
    }

    // ---- answers we build ----

    private byte[] Header(int rcode, int ancount, bool aa, bool tc)
    {
        var b = new byte[12 + Question.Length];
        BinaryPrimitives.WriteUInt16BigEndian(b, Id);
        int flags = 0x8000                         // QR
                  | (Flags & 0x7800)               // opcode
                  | (aa ? 0x0400 : 0)
                  | (tc ? 0x0200 : 0)
                  | (Flags & 0x0100)               // RD copied
                  | 0x0080                         // RA
                  | (rcode & 0xF);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2), (ushort)flags);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(4), (ushort)(Question.Length > 0 ? 1 : 0));
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(6), (ushort)ancount);
        Question.CopyTo(b, 12);
        return b;
    }

    /// <summary>Authoritative A answer for the question name.</summary>
    public byte[] AnswerA(IPAddress ip, int ttl)
    {
        var head = Header(0, 1, aa: true, tc: false);
        var rr = new byte[16];
        BinaryPrimitives.WriteUInt16BigEndian(rr, 0xC00C);      // pointer to the question name
        BinaryPrimitives.WriteUInt16BigEndian(rr.AsSpan(2), TypeA);
        BinaryPrimitives.WriteUInt16BigEndian(rr.AsSpan(4), 1); // IN
        BinaryPrimitives.WriteInt32BigEndian(rr.AsSpan(6), ttl);
        BinaryPrimitives.WriteUInt16BigEndian(rr.AsSpan(10), 4);
        ip.GetAddressBytes().CopyTo(rr, 12);
        return head.Concat(rr).ToArray();
    }

    /// <summary>NOERROR with no records: the name exists but has no record of this type.</summary>
    public byte[] AnswerNoData() => Header(0, 0, aa: true, tc: false);
    public byte[] AnswerRefused() => Header(5, 0, aa: false, tc: false);
    public byte[] AnswerNotImplemented() => Header(4, 0, aa: false, tc: false);
    public byte[] AnswerServerFailure() => Header(2, 0, aa: false, tc: false);
    /// <summary>Empty answer with TC set: the client asks again over TCP.</summary>
    public byte[] AnswerTruncated() => Header(0, 0, aa: false, tc: true);
}
