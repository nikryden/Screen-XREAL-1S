using System.Buffers.Binary;
using XrealScreen.Device.XrealOne;

namespace XrealScreen.Device.Tests;

public class ColourVideoFramerTests
{
    private static byte[] Message(ushort command, ulong timestamp, uint counter, byte[] accessUnit)
    {
        var body = new byte[ColourVideoFramer.MetadataBytes + accessUnit.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(24), timestamp);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(44), counter);
        accessUnit.CopyTo(body, ColourVideoFramer.MetadataBytes);
        var message = new byte[6 + body.Length];
        BinaryPrimitives.WriteUInt16BigEndian(message, command);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(2), body.Length);
        body.CopyTo(message, 6);
        return message;
    }

    private static readonly byte[] Vps = [0, 0, 0, 1, 0x40, 0x01, 0x0C];
    private static readonly byte[] Slice = [0, 0, 0, 1, 0x02, 0x01, 0xD0, 0x09, 0x7E];

    [Fact]
    public void SplitsMessagesAcrossReads()
    {
        byte[] stream = [.. Message(0x2785, 1_000, 16, Vps), .. Message(0x2785, 34_000_000, 17, Slice)];
        var framer = new ColourVideoFramer();
        var got = new List<ColourVideoMessage>();
        foreach (var chunk in stream.Chunk(13))
        {
            framer.Append(chunk, got.Add);
        }

        Assert.Equal(2, got.Count);
        Assert.Equal((1_000UL, 16U), (got[0].TimestampNs, got[0].Counter));
        Assert.Equal(Vps, got[0].AccessUnit);
        Assert.Equal((34_000_000UL, 17U), (got[1].TimestampNs, got[1].Counter));
        Assert.Equal(Slice, got[1].AccessUnit);
    }

    [Fact]
    public void SkipsOtherCommandsAndBodiesWithoutStartCode()
    {
        byte[] stream = [.. Message(0x2781, 0, 0, Vps), .. Message(0x2785, 0, 0, [9, 9, 9, 9, 9]), .. Message(0x2785, 5, 1, Slice)];
        var framer = new ColourVideoFramer();
        var got = new List<ColourVideoMessage>();
        framer.Append(stream, got.Add);
        Assert.Single(got);
        Assert.Equal(2, framer.Skipped);
    }

    [Fact]
    public void ImpossibleLength_Throws()
    {
        byte[] header = [0x27, 0x85, 0x7F, 0xFF, 0xFF, 0xFF];
        Assert.Throws<InvalidDataException>(() => new ColourVideoFramer().Append(header, _ => { }));
    }
}
