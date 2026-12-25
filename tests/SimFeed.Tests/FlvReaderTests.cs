using System.Buffers.Binary;
using SimFeed.Engine.Streaming;

namespace SimFeed.Tests;

public class FlvReaderTests
{
    static byte[] Tag(uint time, params byte[] body)
    {
        var size = body.Length;
        byte[] header = [9, (byte)(size >> 16), (byte)(size >> 8), (byte)size, (byte)(time >> 16), (byte)(time >> 8), (byte)time, (byte)(time >> 24), 0, 0, 0];
        var end = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(end, size + 11);
        return [.. header, .. body, .. end];
    }

    [Fact]
    public void Gives_each_picture_with_its_parameter_sets_and_time()
    {
        byte[] file = [(byte)'F', (byte)'L', (byte)'V', 1, 1, 0, 0, 0, 9, 0, 0, 0, 0,
            .. Tag(0, 0x17, 0, 0, 0, 0, 1, 0x64, 0, 0x1F, 0xFF, 0xE1, 0, 2, 0x67, 1, 1, 0, 2, 0x68, 2),
            .. Tag(0, 0x17, 1, 0, 0, 0, 0, 0, 0, 2, 0x67, 1, 0, 0, 0, 3, 0x65, 7, 8),   // the parameter sets again, and a key picture
            .. Tag(40, 0x27, 1, 0, 0, 0, 0, 0, 0, 2, 0x41, 9)];
        var reader = new FlvReader(new MemoryStream(file));
        var key = reader.Read(ms => ms * 90);
        Assert.True(key!.IsKey);
        Assert.Equal(0u, key.Timestamp);
        Assert.Equal([0, 0, 0, 1, 0x67, 1, 0, 0, 0, 1, 0x68, 2, 0, 0, 0, 1, 0x65, 7, 8], key.AnnexB);
        var next = reader.Read(ms => ms * 90);
        Assert.False(next!.IsKey);
        Assert.Equal(40u * 90, next.Timestamp);
        Assert.Equal([0, 0, 0, 1, 0x41, 9], next.AnnexB);
        Assert.Null(reader.Read(ms => ms * 90));
    }
}
