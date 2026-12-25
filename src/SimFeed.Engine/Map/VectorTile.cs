using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace SimFeed.Engine.Map;

public enum GeometryKind { Unknown, Point, Line, Polygon }

/// <summary>One feature. Coordinates are 0 to 1 across the tile, with Y going south.</summary>
public sealed record MapFeature(GeometryKind Kind, IReadOnlyList<Vector2[]> Parts, KeyValuePair<string, object>[] Tags)
{
    public string Text(string key) => Find(key) as string ?? "";
    public double Number(string key, double fallback = 0) => Find(key) switch
    {
        double d => d,
        long l => l,
        _ => fallback,
    };
    public bool Flag(string key) => Find(key) is true or 1L;

    /// <summary>A feature has only a few tags, so looking at each is quick. A dictionary would take many times the memory.</summary>
    object? Find(string key)
    {
        foreach (var (name, value) in Tags) if (name == key) return value;
        return null;
    }
}

/// <summary>Reads Mapbox vector tiles (.pbf).</summary>
public static class VectorTile
{
    public static Dictionary<string, List<MapFeature>> Parse(byte[] data)
    {
        if (data.Length > 2 && data[0] == 0x1F && data[1] == 0x8B)
        {
            using var zip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
            using var plain = new MemoryStream();
            zip.CopyTo(plain);
            data = plain.ToArray();
        }
        var layers = new Dictionary<string, List<MapFeature>>();
        var reader = new ProtoReader(data);
        while (reader.Next(out var field))
        {
            if (field == 3) ReadLayer(reader.Bytes(), layers);
            else reader.Skip();
        }
        return layers;
    }

    static void ReadLayer(ReadOnlySpan<byte> data, Dictionary<string, List<MapFeature>> layers)
    {
        var name = "";
        var extent = 4096f;
        var keys = new List<string>();
        var values = new List<object>();
        // Keys and values come after the features that use them.
        var first = new ProtoReader(data);
        while (first.Next(out var field))
            switch (field)
            {
                case 1: name = Encoding.UTF8.GetString(first.Bytes()); break;
                case 3: keys.Add(Encoding.UTF8.GetString(first.Bytes())); break;
                case 4: values.Add(ReadValue(first.Bytes())); break;
                case 5: extent = first.Varint(); break;
                default: first.Skip(); break;
            }
        if (!layers.TryGetValue(name, out var features)) layers[name] = features = [];
        var second = new ProtoReader(data);
        while (second.Next(out var field))
            if (field == 2) features.Add(ReadFeature(second.Bytes(), keys, values, extent));
            else second.Skip();
    }

    static object ReadValue(ReadOnlySpan<byte> data)
    {
        var r = new ProtoReader(data);
        object value = "";
        while (r.Next(out var field))
            value = field switch
            {
                1 => Encoding.UTF8.GetString(r.Bytes()),
                2 => (double)BitConverter.UInt32BitsToSingle(r.Fixed32()),
                3 => BitConverter.UInt64BitsToDouble(r.Fixed64()),
                4 or 5 => (long)r.Varint(),
                6 => ZigZag(r.Varint()),
                7 => r.Varint() != 0,
                _ => throw new InvalidDataException("The vector tile has an unknown value type."),
            };
        return value;
    }

    static MapFeature ReadFeature(ReadOnlySpan<byte> data, List<string> keys, List<object> values, float extent)
    {
        KeyValuePair<string, object>[] tags = [];
        var parts = new List<Vector2[]>();
        var kind = GeometryKind.Unknown;
        var r = new ProtoReader(data);
        while (r.Next(out var field))
            switch (field)
            {
                case 2:
                    var packed = r.Bytes();
                    var numbers = 0;
                    foreach (var b in packed) if (b < 0x80) numbers++;   // the last byte of each number
                    tags = new KeyValuePair<string, object>[numbers / 2];
                    var t = new ProtoReader(packed);
                    for (var i = 0; i < tags.Length; i++) tags[i] = new(keys[(int)t.Varint()], values[(int)t.Varint()]);
                    break;
                case 3: kind = (GeometryKind)r.Varint(); break;
                case 4: ReadGeometry(r.Bytes(), parts, extent); break;
                default: r.Skip(); break;
            }
        return new(kind, parts, tags);
    }

    static void ReadGeometry(ReadOnlySpan<byte> data, List<Vector2[]> parts, float extent)
    {
        var r = new ProtoReader(data);
        var current = new List<Vector2>();
        long x = 0, y = 0;
        void Finish()
        {
            if (current.Count > 0) parts.Add([.. current]);
            current.Clear();
        }
        while (!r.End)
        {
            var command = r.Varint();
            var count = (int)(command >> 3);
            switch (command & 7)
            {
                case 1:
                case 2:
                    for (var i = 0; i < count; i++)
                    {
                        if ((command & 7) == 1) Finish();
                        x += ZigZag(r.Varint());
                        y += ZigZag(r.Varint());
                        current.Add(new(x / extent, y / extent));
                    }
                    break;
                case 7: break;   // rings are always treated as closed
                default: throw new InvalidDataException("The vector tile has an unknown drawing command.");
            }
        }
        Finish();
    }

    static long ZigZag(ulong v) => (long)(v >> 1) ^ -(long)(v & 1);

    ref struct ProtoReader(ReadOnlySpan<byte> data)
    {
        readonly ReadOnlySpan<byte> _data = data;
        int _at = 0, _wire = 0;

        public readonly bool End => _at >= _data.Length;

        public bool Next(out int field)
        {
            field = 0;
            if (End) return false;
            var tag = Varint();
            field = (int)(tag >> 3);
            _wire = (int)(tag & 7);
            return true;
        }

        public ulong Varint()
        {
            ulong value = 0;
            for (var shift = 0; shift < 64; shift += 7)
            {
                var b = _data[_at++];
                value |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80) return value;
            }
            throw new InvalidDataException("The vector tile is damaged.");
        }

        public ReadOnlySpan<byte> Bytes()
        {
            var length = (int)Varint();
            var slice = _data.Slice(_at, length);
            _at += length;
            return slice;
        }

        public uint Fixed32() { _at += 4; return BitConverter.ToUInt32(_data.Slice(_at - 4, 4)); }
        public ulong Fixed64() { _at += 8; return BitConverter.ToUInt64(_data.Slice(_at - 8, 8)); }

        public void Skip()
        {
            switch (_wire)
            {
                case 0: Varint(); break;
                case 1: _at += 8; break;
                case 2: Bytes(); break;
                case 5: _at += 4; break;
                default: throw new InvalidDataException("The vector tile is damaged.");
            }
        }
    }
}
