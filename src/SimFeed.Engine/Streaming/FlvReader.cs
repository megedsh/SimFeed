using System.Buffers.Binary;

namespace SimFeed.Engine.Streaming;

/// <summary>
/// Reads the H.264 pictures that ffmpeg writes in FLV form. FLV says how long each picture is, so one can be passed
/// on at once. In a bare H.264 stream the end of a picture only shows when the next one arrives.
/// </summary>
public sealed class FlvReader(Stream input)
{
    static ReadOnlySpan<byte> StartCode => [0, 0, 0, 1];
    byte[] _sps = [], _pps = [];

    /// <summary>The next picture, or null at the end. The function makes its timestamp from ffmpeg's milliseconds.</summary>
    public EncodedFrame? Read(Func<uint, uint> timestamp)
    {
        var header = new byte[11];
        if (!_opened)
        {
            var file = new byte[13];
            if (!Fill(file)) return null;
            if (file[0] != 'F' || file[1] != 'L' || file[2] != 'V') throw new InvalidDataException("ffmpeg did not send FLV.");
            _opened = true;
        }
        while (Fill(header))
        {
            var size = header[1] << 16 | header[2] << 8 | header[3];
            var milliseconds = (uint)(header[7] << 24 | header[4] << 16 | header[5] << 8 | header[6]);
            var body = new byte[size + 4];   // the length of the tag is repeated after it
            if (!Fill(body)) return null;
            if (header[0] != 9 || size < 5) continue;
            if (body[1] == 0) ReadParameterSets(body.AsSpan(5, size - 5));
            else if (body[1] == 1 && Picture(body.AsMemory(5, size - 5), timestamp(milliseconds), body[0] >> 4 == 1) is { } frame) return frame;
        }
        return null;
    }

    bool _opened;

    bool Fill(byte[] buffer) => input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length;

    void ReadParameterSets(ReadOnlySpan<byte> record)
    {
        // AVCDecoderConfigurationRecord: five bytes, then the SPS and PPS units, each list with its count.
        var at = 6;
        for (var i = record[5] & 31; i > 0; i--) _sps = Next(record, ref at);
        for (int i = record[at++]; i > 0; i--) _pps = Next(record, ref at);

        static byte[] Next(ReadOnlySpan<byte> record, ref int at)
        {
            var length = BinaryPrimitives.ReadUInt16BigEndian(record[at..]);
            at += 2 + length;
            return record.Slice(at - length, length).ToArray();
        }
    }

    EncodedFrame? Picture(ReadOnlyMemory<byte> data, uint timestamp, bool key)
    {
        var units = new List<ReadOnlyMemory<byte>>();
        if (key) units.AddRange([_sps, _pps]);
        while (data.Length > 4)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.Span);
            if (length <= 0 || length > data.Length - 4) break;
            var unit = data.Slice(4, length);
            // The parameter sets are already there, and delimiters are of no use in RTP.
            if ((unit.Span[0] & 31) is not (7 or 8 or 9)) units.Add(unit);
            data = data[(4 + length)..];
        }
        if (units.Count == (key ? 2 : 0)) return null;
        var all = new byte[units.Sum(u => u.Length + StartCode.Length)];
        var at = 0;
        foreach (var unit in units)
        {
            StartCode.CopyTo(all.AsSpan(at));
            unit.Span.CopyTo(all.AsSpan(at + StartCode.Length));
            at += StartCode.Length + unit.Length;
        }
        return new(units, all, timestamp, key, _sps, _pps);
    }
}
