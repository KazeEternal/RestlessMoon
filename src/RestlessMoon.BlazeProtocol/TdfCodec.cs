// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Text;

namespace RestlessMoon.BlazeProtocol;

/// <summary>
/// Best-effort TDF (Tagged Data Format) reader and a minimal writer.
///
/// TDF is EA's binary payload format for Blaze. This decoder is reconstructed
/// from community references and is intended to make captures READABLE, not to
/// be a byte-perfect codec. The varint semantics and some container encodings
/// still need confirmation against a real capture. The raw payload hex is always
/// available alongside, so a wrong decode never hides the ground truth.
///
/// Field header = 3-byte packed tag (4 chars) + 1 type byte.
/// </summary>
public static class TdfCodec
{
    public const byte TypeInt = 0x00;
    public const byte TypeString = 0x01;
    public const byte TypeBlob = 0x02;
    public const byte TypeStruct = 0x03;
    public const byte TypeList = 0x04;
    public const byte TypeMap = 0x05;
    public const byte TypeUnion = 0x06;
    public const byte TypeIntList = 0x07;   // legacy name; on this SDK wire 0x07 is a variable TDF
    public const byte TypeVariable = 0x07;
    public const byte TypePair = 0x08;
    public const byte TypeTriple = 0x09;
    public const byte TypeFloat = 0x0A;

    // ---- Tag packing (4 ASCII chars <-> 3 bytes) ----

    public static string DecodeTag(ReadOnlySpan<byte> b)
    {
        Span<char> t = stackalloc char[4];
        int c0 = (b[0] & 0xFC) >> 2;
        int c1 = ((b[0] & 0x03) << 4) | ((b[1] & 0xF0) >> 4);
        int c2 = ((b[1] & 0x0F) << 2) | ((b[2] & 0xC0) >> 6);
        int c3 = b[2] & 0x3F;
        t[0] = c0 == 0 ? ' ' : (char)(c0 + 0x20);
        t[1] = c1 == 0 ? ' ' : (char)(c1 + 0x20);
        t[2] = c2 == 0 ? ' ' : (char)(c2 + 0x20);
        t[3] = c3 == 0 ? ' ' : (char)(c3 + 0x20);
        return new string(t).TrimEnd();
    }

    public static void EncodeTag(string label, Span<byte> outBytes)
    {
        Span<int> v = stackalloc int[4];
        for (int i = 0; i < 4; i++)
        {
            char ch = i < label.Length ? char.ToUpperInvariant(label[i]) : ' ';
            v[i] = ch == ' ' ? 0 : (ch - 0x20) & 0x3F;
        }
        outBytes[0] = (byte)((v[0] << 2) | (v[1] >> 4));
        outBytes[1] = (byte)(((v[1] & 0x0F) << 4) | (v[2] >> 2));
        outBytes[2] = (byte)(((v[2] & 0x03) << 6) | v[3]);
    }

    // ---- Decoder: payload -> readable indented tree ----

    public static string Describe(byte[] payload)
    {
        if (payload.Length == 0) return "(empty)";
        var sb = new StringBuilder();
        try
        {
            int pos = 0;
            ReadFields(payload, ref pos, sb, 0, stopAtStructEnd: false);
        }
        catch (Exception ex)
        {
            sb.AppendLine($"  <decode stopped: {ex.Message}>");
        }
        return sb.ToString().TrimEnd();
    }

    private static void ReadFields(byte[] d, ref int pos, StringBuilder sb, int depth, bool stopAtStructEnd)
    {
        if (depth > 24) throw new InvalidDataException("TDF nesting too deep");
        string indent = new string(' ', 2 + depth * 2);
        while (pos < d.Length)
        {
            if (stopAtStructEnd && d[pos] == 0x00) { pos++; return; } // struct terminator
            if (pos + 4 > d.Length) throw new InvalidDataException("truncated field header");
            string tag = DecodeTag(d.AsSpan(pos, 3));
            byte type = d[pos + 3];
            pos += 4;
            sb.Append(indent).Append(tag).Append(" [").Append(TypeName(type)).Append("] ");
            ReadValue(d, ref pos, sb, type, depth, indent);
        }
    }

    private static void ReadValue(byte[] d, ref int pos, StringBuilder sb, byte type, int depth, string indent)
    {
        switch (type)
        {
            case TypeInt:
                sb.Append('=').Append(ReadVarInt(d, ref pos)).AppendLine();
                break;
            case TypeString:
            {
                long len = ReadVarInt(d, ref pos);
                string s = ReadUtf8(d, ref pos, (int)len);
                sb.Append("= \"").Append(s).Append('"').AppendLine();
                break;
            }
            case TypeBlob:
            {
                long len = ReadVarInt(d, ref pos);
                int n = (int)len;
                var span = d.AsSpan(pos, Math.Min(n, Math.Max(0, d.Length - pos)));
                pos += n;
                sb.Append("= blob[").Append(n).Append("] ").Append(Convert.ToHexString(span.Slice(0, Math.Min(span.Length, 32))));
                if (n > 32) sb.Append("...");
                sb.AppendLine();
                break;
            }
            case TypeStruct:
                sb.AppendLine("{");
                ReadFields(d, ref pos, sb, depth + 1, stopAtStructEnd: true);
                sb.Append(indent).AppendLine("}");
                break;
            case TypeList:
            {
                byte elemType = d[pos++];
                long count = ReadVarInt(d, ref pos);
                sb.Append("list<").Append(TypeName(elemType)).Append(">[").Append(count).AppendLine("]");
                for (long i = 0; i < count && pos < d.Length; i++)
                {
                    sb.Append(indent).Append("  - ");
                    // union element in a list (see SkipValue): active byte + member struct body
                    if (elemType == TypeStruct && d[pos] >= 0x01 && d[pos] <= 0x7F)
                    {
                        byte active = d[pos++];
                        sb.Append("union(active=").Append(active).Append(") ");
                        if (active == 0x7F) { sb.AppendLine(); continue; }
                    }
                    ReadValue(d, ref pos, sb, elemType, depth + 1, indent + "  ");
                }
                break;
            }
            case TypeMap:
            {
                byte keyType = d[pos++];
                byte valType = d[pos++];
                long count = ReadVarInt(d, ref pos);
                sb.Append("map<").Append(TypeName(keyType)).Append(',').Append(TypeName(valType)).Append(">[").Append(count).AppendLine("]");
                for (long i = 0; i < count && pos < d.Length; i++)
                {
                    sb.Append(indent).Append("  key: ");
                    ReadValue(d, ref pos, sb, keyType, depth + 1, indent + "  ");
                    sb.Append(indent).Append("  val: ");
                    ReadValue(d, ref pos, sb, valType, depth + 1, indent + "  ");
                }
                break;
            }
            case TypeVariable:
            {
                // Variable TDF (TdfPointer): 1 presence byte; if set, varint TDF id
                // then the struct body + 0x00 terminator. (EBOOT member tables type
                // 0x06, e.g. SubmitGameReportRequest.PRVT / GameReport.GAME.)
                byte present = d[pos++];
                if (present == 0) { sb.AppendLine("variable(unset)"); break; }
                long tdfId = ReadVarInt(d, ref pos);
                sb.Append("variable(tdfid=0x").Append(tdfId.ToString("X")).AppendLine(") {");
                ReadFields(d, ref pos, sb, depth + 1, stopAtStructEnd: true);
                sb.Append(indent).AppendLine("}");
                break;
            }
            case TypePair:
                sb.Append("pair(").Append(ReadVarInt(d, ref pos)).Append(',').Append(ReadVarInt(d, ref pos)).AppendLine(")");
                break;
            case TypeTriple:
                sb.Append("triple(").Append(ReadVarInt(d, ref pos)).Append(',').Append(ReadVarInt(d, ref pos)).Append(',').Append(ReadVarInt(d, ref pos)).AppendLine(")");
                break;
            case TypeUnion:
            {
                // Union = 1 active-member byte, then exactly ONE tagged member
                // (no terminator); 0x7F = unset.
                byte active = d[pos++];
                sb.Append("union(active=").Append(active).AppendLine(")");
                if (active != 0x7F && pos + 4 <= d.Length)
                {
                    string inner = new string(' ', 2 + (depth + 1) * 2);
                    string utag = DecodeTag(d.AsSpan(pos, 3));
                    byte utype = d[pos + 3];
                    pos += 4;
                    sb.Append(inner).Append(utag).Append(" [").Append(TypeName(utype)).Append("] ");
                    ReadValue(d, ref pos, sb, utype, depth + 1, inner);
                }
                break;
            }
            case TypeFloat:
            {
                // fixed 4-byte big-endian IEEE float
                float f = System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(d.AsSpan(pos, 4));
                pos += 4;
                sb.Append('=').Append(f).AppendLine(" (float)");
                break;
            }
            default:
                throw new InvalidDataException($"unknown TDF type 0x{type:X2} at {pos - 1}");
        }
    }

    private static string TypeName(byte t) => t switch
    {
        TypeInt => "int", TypeString => "str", TypeBlob => "blob", TypeStruct => "struct",
        TypeList => "list", TypeMap => "map", TypeUnion => "union", TypeVariable => "variable",
        TypePair => "pair", TypeTriple => "triple", TypeFloat => "float", _ => $"0x{t:X2}"
    };

    // Blaze TDF integer: the FIRST byte carries 6 value bits (0x3F), a sign bit
    // (0x40) and a continuation bit (0x80); each following byte carries 7 value
    // bits (0x7F) + continuation. (Plain 7-bit LEB128 is WRONG for Blaze: any
    // value >= 64 would be mis-decoded because of the reserved sign bit.)
    private static long ReadVarInt(byte[] d, ref int pos)
    {
        if (pos >= d.Length) return 0;
        byte first = d[pos++];
        long value = first & 0x3F;
        bool negative = (first & 0x40) != 0;
        if ((first & 0x80) != 0)
        {
            int shift = 6;
            while (pos < d.Length)
            {
                byte b = d[pos++];
                value |= (long)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
                if (shift > 70) throw new InvalidDataException("varint too long");
            }
        }
        return negative ? -value : value;
    }

    private static string ReadUtf8(byte[] d, ref int pos, int len)
    {
        if (len <= 0) return "";
        int avail = Math.Min(len, Math.Max(0, d.Length - pos));
        // strings are null-terminated; drop a trailing NUL for display
        int showLen = avail > 0 && d[pos + avail - 1] == 0 ? avail - 1 : avail;
        string s = Encoding.UTF8.GetString(d, pos, showLen);
        pos += avail;
        return s;
    }

    /// <summary>
    /// Purpose-built extractor for the network-info request: walks int leaves and
    /// keys them by their immediate parent struct tag (e.g. "INIP.PORT",
    /// "NQOS.NATT"). Handles only Int / Struct / Union (the only types present in
    /// UpdateNetworkInfoRequest) and bails safely on anything else.
    /// </summary>
    public static Dictionary<string, long> ReadIntLeavesByParent(byte[] payload)
    {
        var map = new Dictionary<string, long>();
        int pos = 0;
        try { WalkInts(payload, ref pos, "", map, 0); } catch { /* best-effort */ }
        return map;
    }

    /// <summary>
    /// Reads the TOP-LEVEL fields of a payload: ints as long, strings as string,
    /// list&lt;int&gt; as long[]. Anything else is skipped (decoded and discarded).
    /// Best-effort: returns whatever was read before a decode problem.
    /// </summary>
    public static Dictionary<string, object> ReadTopLevel(byte[] payload)
    {
        var map = new Dictionary<string, object>();
        var sink = new StringBuilder();
        int pos = 0;
        try
        {
            while (pos + 4 <= payload.Length)
            {
                string tag = DecodeTag(payload.AsSpan(pos, 3));
                byte type = payload[pos + 3];
                pos += 4;
                if (type == TypeInt)
                    map[tag] = ReadVarInt(payload, ref pos);
                else if (type == TypeString)
                {
                    long len = ReadVarInt(payload, ref pos);
                    map[tag] = ReadUtf8(payload, ref pos, (int)len);
                }
                else if (type == TypeList && pos < payload.Length && payload[pos] == TypeInt)
                {
                    pos++;
                    long count = ReadVarInt(payload, ref pos);
                    var vals = new long[count];
                    for (long i = 0; i < count; i++) vals[i] = ReadVarInt(payload, ref pos);
                    map[tag] = vals;
                }
                else if (type == TypeList && pos < payload.Length && payload[pos] == TypeString)
                {
                    pos++;
                    long count = ReadVarInt(payload, ref pos);
                    var vals = new string[count];
                    for (long i = 0; i < count; i++)
                    {
                        long len = ReadVarInt(payload, ref pos);
                        vals[i] = ReadUtf8(payload, ref pos, (int)len);
                    }
                    map[tag] = vals;
                }
                else
                {
                    sink.Clear();
                    ReadValue(payload, ref pos, sink, type, 0, "");
                }
            }
        }
        catch { /* best-effort */ }
        return map;
    }

    // ---- Raw field access (for handlers that must echo nested values exactly) ----

    /// <summary>Top-level fields of a payload, each with its raw value bytes.</summary>
    public static List<TdfRawField> ReadRawFields(byte[] payload)
    {
        var list = new List<TdfRawField>();
        int pos = 0;
        try { ParseRaw(payload, ref pos, list); } catch { /* best-effort */ }
        return list;
    }

    /// <summary>Members of a struct value (as held in <see cref="TdfRawField.Value"/>).</summary>
    public static List<TdfRawField> ReadRawStruct(byte[] structValue) => ReadRawFields(structValue);

    private static void ParseRaw(byte[] d, ref int pos, List<TdfRawField> list)
    {
        while (pos < d.Length)
        {
            if (d[pos] == 0x00) { pos++; return; } // struct terminator
            if (pos + 4 > d.Length) return;
            string tag = DecodeTag(d.AsSpan(pos, 3));
            byte type = d[pos + 3];
            pos += 4;
            int start = pos;
            SkipValue(d, ref pos, type, 0);
            list.Add(new TdfRawField(tag, type, d.AsSpan(start, pos - start).ToArray()));
        }
    }

    /// <summary>Advances past one value of the given wire type.</summary>
    public static void SkipValue(byte[] d, ref int pos, byte type, int depth)
    {
        if (depth > 32) throw new InvalidDataException("TDF nesting too deep");
        switch (type)
        {
            case TypeInt: ReadVarInt(d, ref pos); break;
            case TypeString:
            case TypeBlob: { long n = ReadVarInt(d, ref pos); pos += (int)n; break; }
            case TypeStruct: SkipStructBody(d, ref pos, depth); break;
            case TypeList:
            {
                byte et = d[pos++];
                long n = ReadVarInt(d, ref pos);
                for (long i = 0; i < n; i++)
                {
                    // A list of unions (e.g. CreateGameRequest.HNET list<NetworkAddress>) is
                    // sent with element type 0x03: each element is the active-member byte
                    // followed by the member's struct body (untagged). A real struct body
                    // starts with a tag byte (>= 0x80 for A-Z labels) or 0x00, so a first
                    // byte in 0x01..0x7F marks a union element.
                    if (et == TypeStruct && pos < d.Length && d[pos] >= 0x01 && d[pos] <= 0x7F)
                    {
                        byte active = d[pos++];
                        if (active != 0x7F) SkipStructBody(d, ref pos, depth + 1);
                        continue;
                    }
                    SkipValue(d, ref pos, et, depth + 1);
                }
                break;
            }
            case TypeMap:
            {
                byte kt = d[pos++], vt = d[pos++];
                long n = ReadVarInt(d, ref pos);
                for (long i = 0; i < n; i++) { SkipValue(d, ref pos, kt, depth + 1); SkipValue(d, ref pos, vt, depth + 1); }
                break;
            }
            case TypeUnion:
            {
                byte active = d[pos++];
                if (active != 0x7F) { byte ut = d[pos + 3]; pos += 4; SkipValue(d, ref pos, ut, depth + 1); }
                break;
            }
            case TypeVariable:
            {
                byte present = d[pos++];
                if (present != 0) { ReadVarInt(d, ref pos); SkipStructBody(d, ref pos, depth); }
                break;
            }
            case TypePair: ReadVarInt(d, ref pos); ReadVarInt(d, ref pos); break;
            case TypeTriple: ReadVarInt(d, ref pos); ReadVarInt(d, ref pos); ReadVarInt(d, ref pos); break;
            case TypeFloat: pos += 4; break;
            default: throw new InvalidDataException($"unknown TDF type 0x{type:X2} at {pos}");
        }
        if (pos > d.Length) throw new InvalidDataException("truncated TDF value");
    }

    private static void SkipStructBody(byte[] d, ref int pos, int depth)
    {
        while (pos < d.Length)
        {
            if (d[pos] == 0x00) { pos++; return; }
            byte t = d[pos + 3];
            pos += 4;
            SkipValue(d, ref pos, t, depth + 1);
        }
    }

    public static long ReadVarIntPublic(byte[] d, ref int pos) => ReadVarInt(d, ref pos);

    private static void WalkInts(byte[] d, ref int pos, string parent, Dictionary<string, long> map, int depth)
    {
        if (depth > 24) return;
        while (pos < d.Length)
        {
            if (d[pos] == 0x00) { pos++; return; } // struct/union terminator
            if (pos + 4 > d.Length) return;
            string tag = DecodeTag(d.AsSpan(pos, 3));
            byte type = d[pos + 3];
            pos += 4;
            if (type == TypeInt)
            {
                long v = ReadVarInt(d, ref pos);
                map[parent.Length == 0 ? tag : parent + "." + tag] = v;
            }
            else if (type == TypeStruct)
            {
                WalkInts(d, ref pos, tag, map, depth + 1);
            }
            else if (type == TypeUnion)
            {
                byte active = d[pos++];
                if (active != 0x7F) WalkInts(d, ref pos, parent, map, depth + 1);
            }
            else
            {
                return; // unsupported type for this purpose-built reader
            }
        }
    }
}

/// <summary>One decoded field header plus the raw bytes of its value.</summary>
public sealed record TdfRawField(string Tag, byte Type, byte[] Value)
{
    public long AsInt() { int p = 0; return Type == TdfCodec.TypeInt ? TdfCodec.ReadVarIntPublic(Value, ref p) : 0; }

    public string AsString()
    {
        if (Type != TdfCodec.TypeString) return "";
        int p = 0;
        long n = TdfCodec.ReadVarIntPublic(Value, ref p);
        int len = (int)Math.Min(n, Value.Length - p);
        if (len > 0 && Value[p + len - 1] == 0) len--;
        return len > 0 ? Encoding.UTF8.GetString(Value, p, len) : "";
    }

    public byte[] AsBlob()
    {
        if (Type != TdfCodec.TypeBlob) return Array.Empty<byte>();
        int p = 0;
        long n = TdfCodec.ReadVarIntPublic(Value, ref p);
        return Value.AsSpan(p, (int)Math.Min(n, Value.Length - p)).ToArray();
    }

    public List<TdfRawField> AsStruct() => Type == TdfCodec.TypeStruct ? TdfCodec.ReadRawStruct(Value) : new();

    /// <summary>map&lt;string,string&gt; entries (empty for any other map shape).</summary>
    public List<(string Key, string Val)> AsStringMap()
    {
        var r = new List<(string, string)>();
        if (Type != TdfCodec.TypeMap || Value.Length < 3 || Value[0] != TdfCodec.TypeString || Value[1] != TdfCodec.TypeString) return r;
        try
        {
            int p = 2;
            long n = TdfCodec.ReadVarIntPublic(Value, ref p);
            for (long i = 0; i < n; i++) { string k = RawStr(ref p); string v = RawStr(ref p); r.Add((k, v)); }
        }
        catch { /* best-effort */ }
        return r;
    }

    /// <summary>map&lt;string,string&gt; entries as raw bytes (no trailing NUL), so
    /// binary values (e.g. a PSN id packed into an attribute) round-trip exactly.</summary>
    public List<(byte[] Key, byte[] Val)> AsRawStringMap()
    {
        var r = new List<(byte[], byte[])>();
        if (Type != TdfCodec.TypeMap || Value.Length < 3 || Value[0] != TdfCodec.TypeString || Value[1] != TdfCodec.TypeString) return r;
        try
        {
            int p = 2;
            long n = TdfCodec.ReadVarIntPublic(Value, ref p);
            for (long i = 0; i < n; i++) { var k = RawBytes(ref p); var v = RawBytes(ref p); r.Add((k, v)); }
        }
        catch { /* best-effort */ }
        return r;
    }

    private byte[] RawBytes(ref int p)
    {
        long n = TdfCodec.ReadVarIntPublic(Value, ref p);
        int len = (int)n;
        int show = len > 0 && Value[p + len - 1] == 0 ? len - 1 : len;
        var b = Value.AsSpan(p, show).ToArray();
        p += len;
        return b;
    }

    /// <summary>Elements of a list&lt;int&gt;.</summary>
    public List<long> AsIntList()
    {
        var r = new List<long>();
        if (Type != TdfCodec.TypeList || Value.Length < 2 || Value[0] != TdfCodec.TypeInt) return r;
        try
        {
            int p = 1;
            long n = TdfCodec.ReadVarIntPublic(Value, ref p);
            for (long i = 0; i < n; i++) r.Add(TdfCodec.ReadVarIntPublic(Value, ref p));
        }
        catch { /* best-effort */ }
        return r;
    }

    private string RawStr(ref int p)
    {
        long n = TdfCodec.ReadVarIntPublic(Value, ref p);
        int len = (int)n;
        int show = len > 0 && Value[p + len - 1] == 0 ? len - 1 : len;
        string s = show > 0 ? Encoding.UTF8.GetString(Value, p, show) : "";
        p += len;
        return s;
    }
}

/// <summary>
/// Minimal TDF writer so handlers can assemble plausible responses. Mirrors the
/// best-effort encoding above (same varint). Self-consistent with the decoder;
/// acceptance by the retail client is what the capture session will confirm.
/// </summary>
public sealed class TdfBuilder
{
    private readonly List<byte> _buf = new();

    public TdfBuilder Int(string tag, long value) { WriteTag(tag, TdfCodec.TypeInt); WriteVarInt(value); return this; }

    public TdfBuilder String(string tag, string value)
    {
        WriteTag(tag, TdfCodec.TypeString);
        var bytes = System.Text.Encoding.UTF8.GetBytes(value);
        WriteVarInt(bytes.Length + 1);
        _buf.AddRange(bytes);
        _buf.Add(0x00);
        return this;
    }

    public TdfBuilder Blob(string tag, byte[] value)
    {
        WriteTag(tag, TdfCodec.TypeBlob);
        WriteVarInt(value.Length);
        _buf.AddRange(value);
        return this;
    }

    public TdfBuilder Struct(string tag, Action<TdfBuilder> build)
    {
        WriteTag(tag, TdfCodec.TypeStruct);
        var inner = new TdfBuilder();
        build(inner);
        _buf.AddRange(inner._buf);
        _buf.Add(0x00); // struct terminator
        return this;
    }

    /// <summary>
    /// TDF list of structs: type 0x04, element-type byte (0x03 = struct), varint
    /// count, then each element as a struct body + 0x00 terminator (elements are
    /// untagged values).
    /// </summary>
    public TdfBuilder ListStructs(string tag, params Action<TdfBuilder>[] elements)
    {
        WriteTag(tag, TdfCodec.TypeList);
        _buf.Add(TdfCodec.TypeStruct);
        WriteVarInt(elements.Length);
        foreach (var e in elements)
        {
            var inner = new TdfBuilder();
            e(inner);
            _buf.AddRange(inner._buf);
            _buf.Add(0x00); // struct terminator
        }
        return this;
    }

    /// <summary>
    /// TDF union: a 1-byte active-member selector followed by the member field.
    /// Blaze wraps typed values (e.g. a server ServerAddress) this way; the client
    /// reads the selector to know which member (and thus which fields) follow.
    /// </summary>
    public TdfBuilder Union(string tag, byte activeMember, Action<TdfBuilder> build)
    {
        WriteTag(tag, TdfCodec.TypeUnion);
        _buf.Add(activeMember);
        var inner = new TdfBuilder();
        build(inner);
        _buf.AddRange(inner._buf);
        return this;
    }

    // --- collection encoders (lists & maps) for config / QoS responses ---

    /// <summary>LIST of varints (wire type 0x04, element type 0x00 varint).</summary>
    public TdfBuilder ListInts(string tag, System.Collections.Generic.IReadOnlyList<long> values)
    {
        WriteTag(tag, TdfCodec.TypeList);
        _buf.Add(TdfCodec.TypeInt);
        WriteVarInt(values.Count);
        foreach (var v in values) WriteVarInt(v);
        return this;
    }

    /// <summary>INTLIST (wire type 0x07): varint count then varints.</summary>
    public TdfBuilder IntList(string tag, System.Collections.Generic.IReadOnlyList<long> values)
    {
        WriteTag(tag, TdfCodec.TypeIntList);
        WriteVarInt(values.Count);
        foreach (var v in values) WriteVarInt(v);
        return this;
    }

    /// <summary>MAP&lt;string,string&gt; (type 0x05, key 0x01, val 0x01). Entries are untagged.</summary>
    public TdfBuilder MapStringString(string tag, System.Collections.Generic.IReadOnlyList<(string Key, string Val)> entries)
    {
        WriteTag(tag, TdfCodec.TypeMap);
        _buf.Add(TdfCodec.TypeString);
        _buf.Add(TdfCodec.TypeString);
        WriteVarInt(entries.Count);
        foreach (var (k, v) in entries) { WriteRawString(k); WriteRawString(v); }
        return this;
    }

    /// <summary>MAP&lt;string,string&gt; from raw byte strings (written byte-exact + NUL).</summary>
    public TdfBuilder MapRawStrings(string tag, System.Collections.Generic.IReadOnlyList<(byte[] Key, byte[] Val)> entries)
    {
        WriteTag(tag, TdfCodec.TypeMap);
        _buf.Add(TdfCodec.TypeString);
        _buf.Add(TdfCodec.TypeString);
        WriteVarInt(entries.Count);
        foreach (var (k, v) in entries)
        {
            WriteVarInt(k.Length + 1); _buf.AddRange(k); _buf.Add(0x00);
            WriteVarInt(v.Length + 1); _buf.AddRange(v); _buf.Add(0x00);
        }
        return this;
    }

    /// <summary>BlazeObjectId (wire type 0x09): component, type, id as three varints.</summary>
    public TdfBuilder ObjId(string tag, long component, long type, long id)
    {
        WriteTag(tag, TdfCodec.TypeTriple);
        WriteVarInt(component);
        WriteVarInt(type);
        WriteVarInt(id);
        return this;
    }

    /// <summary>LIST of structs whose element bodies are given pre-encoded (each WITHOUT terminator).</summary>
    public TdfBuilder ListRawStructs(string tag, System.Collections.Generic.IReadOnlyList<byte[]> bodies)
    {
        WriteTag(tag, TdfCodec.TypeList);
        _buf.Add(TdfCodec.TypeStruct);
        WriteVarInt(bodies.Count);
        foreach (var b in bodies) { _buf.AddRange(b); _buf.Add(0x00); }
        return this;
    }

    /// <summary>MAP&lt;string,struct&gt; (type 0x05, key 0x01, val 0x03). Values are struct bodies + 0x00.</summary>
    public TdfBuilder MapStringStruct(string tag, System.Collections.Generic.IReadOnlyList<(string Key, System.Action<TdfBuilder> Build)> entries)
    {
        WriteTag(tag, TdfCodec.TypeMap);
        _buf.Add(TdfCodec.TypeString);
        _buf.Add(TdfCodec.TypeStruct);
        WriteVarInt(entries.Count);
        foreach (var (k, build) in entries)
        {
            WriteRawString(k);
            var inner = new TdfBuilder();
            build(inner);
            _buf.AddRange(inner._buf);
            _buf.Add(0x00); // struct terminator
        }
        return this;
    }

    /// <summary>MAP&lt;string,int&gt; (type 0x05, key 0x01, val 0x00).</summary>
    public TdfBuilder MapStringInt(string tag, System.Collections.Generic.IReadOnlyList<(string Key, long Val)> entries)
    {
        WriteTag(tag, TdfCodec.TypeMap);
        _buf.Add(TdfCodec.TypeString);
        _buf.Add(TdfCodec.TypeInt);
        WriteVarInt(entries.Count);
        foreach (var (k, v) in entries) { WriteRawString(k); WriteVarInt(v); }
        return this;
    }

    /// <summary>
    /// BlazeObjectType (component, type) -- two varints. Encoded with the PAIR wire
    /// type 0x08: in this SDK 0x09 is BlazeObjectId (the client's own BOID fields
    /// decode as triple/0x09), so ObjectType is the 2-varint sibling 0x08. 0x0A is
    /// float, which is a fixed 4-byte value, not varints.
    /// </summary>
    public TdfBuilder ObjType(string tag, long component, long type)
    {
        WriteTag(tag, TdfCodec.TypePair);
        WriteVarInt(component);
        WriteVarInt(type);
        return this;
    }

    // Untagged null-terminated string (map keys/values).
    private void WriteRawString(string value)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(value ?? string.Empty);
        WriteVarInt(bytes.Length + 1);
        _buf.AddRange(bytes);
        _buf.Add(0x00);
    }

    /// <summary>Writes a field whose value bytes are already encoded (echoing client data).</summary>
    public TdfBuilder Raw(string tag, byte type, byte[] value)
    {
        WriteTag(tag, type);
        _buf.AddRange(value);
        return this;
    }

    public byte[] Build() => _buf.ToArray();

    private void WriteTag(string tag, byte type)
    {
        Span<byte> t = stackalloc byte[3];
        TdfCodec.EncodeTag(tag, t);
        _buf.Add(t[0]); _buf.Add(t[1]); _buf.Add(t[2]); _buf.Add(type);
    }

    // Blaze TDF integer encoding (mirror of TdfCodec.ReadVarInt): 6 value bits +
    // sign + continuation in the first byte, then 7 value bits per byte.
    private void WriteVarInt(long value)
    {
        bool negative = value < 0;
        ulong u = negative ? (ulong)(-value) : (ulong)value;
        if (u < 0x40)
        {
            byte only = (byte)u;
            if (negative) only |= 0x40;
            _buf.Add(only);
            return;
        }
        byte first = (byte)((u & 0x3F) | 0x80);
        if (negative) first |= 0x40;
        _buf.Add(first);
        u >>= 6;
        while (u >= 0x80)
        {
            _buf.Add((byte)((u & 0x7F) | 0x80));
            u >>= 7;
        }
        _buf.Add((byte)u);
    }
}
