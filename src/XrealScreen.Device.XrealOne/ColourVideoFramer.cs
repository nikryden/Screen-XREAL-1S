using System.Buffers.Binary;

namespace XrealScreen.Device.XrealOne;

/// <summary>One colour-camera video message: an HEVC access unit (Annex-B) with the camera's timestamp and counter.</summary>
/// <param name="TimestampNs">Body offset 24, u64 LE (camera clock, nanoseconds; about 33.5 ms apart at 30 fps).</param>
/// <param name="Counter">Body offset 44, u32 LE (increases by one per message).</param>
public sealed record ColourVideoMessage(ulong TimestampNs, uint Counter, byte[] AccessUnit);

/// <summary>
/// Splits the colour-camera TCP stream (port 52995) into messages: [u16 BE 0x2785][u32 BE body length][body];
/// the body holds 97 bytes of metadata, then the HEVC access unit starting with 00 00 00 01.
/// Layout from SyameimaruKoa/XREAL-1S_Eye-Capture-android docs (facts only) and checked on the 1S 2026-11-28.
/// </summary>
public sealed class ColourVideoFramer
{
    public const ushort VideoCommand = 0x2785;
    public const int MetadataBytes = 97;
    private const int HeaderBytes = 6;
    private const int MaxBodyBytes = 8 * 1024 * 1024;

    private byte[] _pending = new byte[1024 * 1024];
    private int _length;

    /// <summary>Messages that were not video (other commands) or had no start code; skipped.</summary>
    public long Skipped { get; private set; }

    /// <summary>Adds received bytes and calls <paramref name="onMessage"/> for each complete video message.</summary>
    /// <exception cref="InvalidDataException">A length beyond 8 MB: the stream is not in sync.</exception>
    public void Append(ReadOnlySpan<byte> data, Action<ColourVideoMessage> onMessage)
    {
        ArgumentNullException.ThrowIfNull(onMessage);
        if (_length + data.Length > _pending.Length)
        {
            Array.Resize(ref _pending, Math.Max(_pending.Length * 2, _length + data.Length));
        }

        data.CopyTo(_pending.AsSpan(_length));
        _length += data.Length;
        int offset = 0;
        while (_length - offset >= HeaderBytes)
        {
            var header = _pending.AsSpan(offset, HeaderBytes);
            ushort command = BinaryPrimitives.ReadUInt16BigEndian(header);
            int bodyLength = BinaryPrimitives.ReadInt32BigEndian(header[2..]);
            if (bodyLength is < 0 or > MaxBodyBytes)
            {
                throw new InvalidDataException($"Colour video message length {bodyLength} at command 0x{command:X4}: stream out of sync.");
            }

            if (_length - offset - HeaderBytes < bodyLength)
            {
                break;
            }

            var body = _pending.AsSpan(offset + HeaderBytes, bodyLength);
            offset += HeaderBytes + bodyLength;
            if (command != VideoCommand || body.Length <= MetadataBytes + 4 || !body.Slice(MetadataBytes, 4).SequenceEqual(StartCode))
            {
                Skipped++;
                continue;
            }

            onMessage(new ColourVideoMessage(
                BinaryPrimitives.ReadUInt64LittleEndian(body[24..]),
                BinaryPrimitives.ReadUInt32LittleEndian(body[44..]),
                body[MetadataBytes..].ToArray()));
        }

        _pending.AsSpan(offset, _length - offset).CopyTo(_pending);
        _length -= offset;
    }

    private static ReadOnlySpan<byte> StartCode => [0, 0, 0, 1];
}
