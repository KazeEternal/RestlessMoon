// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Buffers.Binary;
using System.Text;

namespace RestlessMoon.Blaze.Server;

/// <summary>
/// Minimal reader for the PSN (NP) ticket a PS3 sends in its Blaze login (TCKT).
/// Ticket v2/v3 layout: u32 version (0x31000000 = 3.1), u32 body size, then a body
/// section {u16 type 0x3000, u16 len} of fields, each {u16 type, u16 len, data}.
/// Field order in the body: serial (bin), issuer (u32), issued (time), expires
/// (time), user_id (u64), online_id (str 32), region (bin 4), domain (str 4),
/// service_id (bin 24), status (u32), ... Field types: 1 u32, 2 u64, 4 string,
/// 7 time, 8 binary. The signature is not checked.
/// </summary>
public sealed record Ps3Ticket(ulong UserId, string OnlineId, byte[] Region, string Domain)
{
    public static Ps3Ticket? TryParse(byte[] t)
    {
        try
        {
            if (t.Length < 12) return null;
            int pos = 8;
            ushort secType = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(pos));
            ushort secLen = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(pos + 2));
            if (secType != 0x3000) return null;
            pos += 4;
            int end = Math.Min(t.Length, pos + secLen);
            var fields = new List<(ushort Type, byte[] Data)>();
            while (pos + 4 <= end)
            {
                ushort ft = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(pos));
                ushort fl = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(pos + 2));
                pos += 4;
                if (pos + fl > end) break;
                fields.Add((ft, t.AsSpan(pos, fl).ToArray()));
                pos += fl;
            }
            // positional: [0]serial [1]issuer [2]issued [3]expires [4]user_id [5]online_id [6]region [7]domain
            // user_id = first u64 field, online_id = first string field (positions 4/5)
            int iu = fields.FindIndex(f => f.Type == 2 && f.Data.Length == 8);
            int io = fields.FindIndex(f => f.Type == 4);
            if (iu < 0 || io < 0) return null;
            ulong uid = BinaryPrimitives.ReadUInt64BigEndian(fields[iu].Data);
            string oid = Encoding.ASCII.GetString(fields[io].Data).TrimEnd('\0');
            byte[] region = io + 1 < fields.Count && fields[io + 1].Type == 8 ? fields[io + 1].Data : Array.Empty<byte>();
            string domain = io + 2 < fields.Count && fields[io + 2].Type == 4 ? Encoding.ASCII.GetString(fields[io + 2].Data).TrimEnd('\0') : "";
            if (oid.Length == 0) return null;
            return new Ps3Ticket(uid, oid, region, domain);
        }
        catch { return null; }
    }

    /// <summary>
    /// SceNpId (36 bytes): SceNpOnlineId { char data[16]; char term; char dummy[3]; }
    /// + u8 opt[8] + u8 reserved[8]. opt/reserved are filled to match what the client itself sends.
    /// </summary>
    public byte[] ToSceNpId()
    {
        // Layout seen from the client itself (AssociationLists BIDL.EXBB):
        // name[16] | 00 00 00 00 | opt = domain(2) region(2) "ps3" + NUL | reserved = 01 00..
        var b = new byte[36];
        var name = Encoding.ASCII.GetBytes(OnlineId);
        Array.Copy(name, b, Math.Min(16, name.Length));
        var dom = Encoding.ASCII.GetBytes(Domain);
        Array.Copy(dom, 0, b, 20, Math.Min(2, dom.Length));
        Array.Copy(Region, 0, b, 22, Math.Min(2, Region.Length));
        Encoding.ASCII.GetBytes("ps3").CopyTo(b, 24);
        b[28] = 0x01;
        return b;
    }
}
