// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System.Buffers.Binary;

namespace RestlessMoon.BlazeProtocol;

/// <summary>
/// A single Blaze "fire" packet: a 12-byte header followed by a TDF payload.
///
/// ASSUMED header layout (big-endian), from community Blaze 3.x references:
///   u16 length      - payload length in bytes (TDF body after the header)
///   u16 component
///   u16 command
///   u16 error
///   u16 qtype       - message type in the high bits (see BlazeMessageType)
///   u16 id          - message id, echoed on the response
///
/// This layout MUST be confirmed against the first real capture. The raw header
/// bytes are always preserved (<see cref="RawHeader"/>) so the ground truth is
/// never lost even if this interpretation is wrong.
/// </summary>
public sealed class BlazePacket
{
    public const int HeaderSize = 12;

    public ushort Length { get; set; }
    public ushort Component { get; set; }
    public ushort Command { get; set; }
    public ushort Error { get; set; }
    public ushort QType { get; set; }
    public ushort Id { get; set; }
    public byte[] Payload { get; set; } = Array.Empty<byte>();
    public byte[] RawHeader { get; set; } = Array.Empty<byte>();

    public BlazeMessageType MessageType => (BlazeMessageType)(QType & 0xF000);

    /// <summary>
    /// Reads exactly one packet from the stream, blocking until it has the full
    /// header and payload. Returns null on a clean end-of-stream.
    /// </summary>
    public static async Task<BlazePacket?> ReadAsync(Stream stream, CancellationToken ct = default)
    {
        var header = new byte[HeaderSize];
        if (!await ReadExactAsync(stream, header, ct)) return null;

        var pkt = new BlazePacket
        {
            RawHeader = header,
            Length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2)),
            Component = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2, 2)),
            Command = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2)),
            Error = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(6, 2)),
            QType = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(8, 2)),
            Id = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(10, 2)),
        };

        // Guard against absurd lengths (misframed stream). 2 MiB ceiling.
        int len = pkt.Length;
        if (len is < 0 or > 2 * 1024 * 1024)
            throw new InvalidDataException($"Implausible Blaze payload length {len}; header likely misframed. Raw: {Convert.ToHexString(header)}");

        var payload = new byte[len];
        if (len > 0 && !await ReadExactAsync(stream, payload, ct))
            return null;
        pkt.Payload = payload;
        return pkt;
    }

    /// <summary>Serializes this packet (header + payload) to a byte array.</summary>
    public byte[] ToBytes()
    {
        var buf = new byte[HeaderSize + Payload.Length];
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(0, 2), (ushort)Payload.Length);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2, 2), Component);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(4, 2), Command);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(6, 2), Error);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(8, 2), QType);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(10, 2), Id);
        Payload.CopyTo(buf, HeaderSize);
        return buf;
    }

    /// <summary>Builds a response packet that echoes this request's routing fields.</summary>
    public BlazePacket MakeResponse(byte[] payload, ushort error = 0)
        => new()
        {
            Component = Component,
            Command = Command,
            Error = error,
            QType = (ushort)BlazeMessageType.Response,
            Id = Id,
            Payload = payload
        };

    /// <summary>Builds an async notification packet (msg type Notification, id 0).</summary>
    public static BlazePacket Notification(ushort component, ushort command, byte[] payload)
        => new()
        {
            Component = component,
            Command = command,
            Error = 0,
            QType = (ushort)BlazeMessageType.Notification,
            Id = 0,
            Payload = payload
        };

    public string Describe()
        => $"{BlazeComponents.Name(Component)}(0x{Component:X4}).cmd 0x{Command:X4} " +
           $"{MessageType} id={Id} err=0x{Error:X4} len={Payload.Length}";

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(offset), ct);
            if (n == 0) return false;
            offset += n;
        }
        return true;
    }
}
