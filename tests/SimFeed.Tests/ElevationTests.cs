using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;
using SimFeed.Engine.Scene;
using SimFeed.Engine.Terrain;

namespace SimFeed.Tests;

public sealed class ElevationTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("simfeed-dted").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    /// <summary>Writes a cell in the format of MIL-PRF-89020. The function gets the column from the west and the row from the south.</summary>
    void Write(string name, string longitude, string latitude, int size, Func<int, int, short> height)
    {
        var bytes = new byte[3428 + size * (size * 2 + 12)];
        Encoding.ASCII.GetBytes($"UHL1{longitude}{latitude}{36000 / (size - 1):0000}{36000 / (size - 1):0000}NA  U              {size:0000}{size:0000}0").CopyTo(bytes, 0);
        for (var c = 0; c < size; c++)
            for (var r = 0; r < size; r++)
            {
                var h = height(c, r);
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(3428 + c * (size * 2 + 12) + 8 + r * 2), h < 0 ? (ushort)(0x8000 | -h) : (ushort)h);
            }
        File.WriteAllBytes(Path.Combine(_folder, name), bytes);
    }

    DtedProvider Open() => new(_folder, NullLogger.Instance);
    static async Task<(float Height, float Weight)> At(IElevationProvider p, double latitude, double longitude)
    {
        var s = await p.SampleAsync([(latitude, longitude)], 14, default);
        return (s.Heights[0], s.Weights[0]);
    }

    [Fact]
    public async Task Reads_heights_and_interpolates()
    {
        Write("n47e009.dt0", "0090000E", "0470000N", 121, (c, r) => (short)(c * 10 + r));
        var p = Open();
        Assert.Equal(1, p.CellCount);
        Assert.Equal((660f, 1f), await At(p, 47.5, 9.5));
        Assert.Equal(665.5f, (await At(p, 47.5 + 0.5 / 120, 9.5 + 0.5 / 120)).Height, 0.01f);
    }

    [Fact]
    public async Task Prefers_the_detailed_file_and_fills_its_gaps_from_the_coarse_one()
    {
        Write("a.dt0", "0090000E", "0470000N", 121, (_, _) => 100);
        Write("b.dt1", "0090000E", "0470000N", 1201, (c, _) => c < 600 ? (short)200 : (short)-32767);
        var p = Open();
        Assert.Equal(200f, (await At(p, 47.5, 9.2)).Height);
        Assert.Equal(100f, (await At(p, 47.5, 9.8)).Height);
    }

    sealed class Flat(float height) : IElevationProvider
    {
        public Task<ElevationSamples> SampleAsync(IReadOnlyList<(double Latitude, double Longitude)> points, int zoom, CancellationToken ct) =>
            Task.FromResult(new ElevationSamples([.. points.Select(_ => height)], [.. points.Select(_ => 1f)]));
    }

    [Fact]
    public async Task Blends_into_the_other_source_without_a_step()
    {
        Write("n47e009.dt1", "0090000E", "0470000N", 1201, (_, _) => 500);
        var service = new ElevationService(Open(), new Flat(100));
        // A walk out of the cell over its eastern edge, in steps of about 8 metres.
        var walk = Enumerable.Range(0, 200).Select(i => (47.5, 9.99 + i * 0.0001)).ToArray();
        var heights = await service.SampleAsync(walk, 14, default);
        Assert.Equal(500, heights[0]);
        Assert.Equal(100, heights[^1]);
        Assert.All(heights.Zip(heights.Skip(1)), p => Assert.InRange(p.First - p.Second, -0.01, 101));
    }

    /// <summary>A slope that rises to the east, with a bump and a hollow of 8 metres every 300 metres or so.</summary>
    sealed class Bumpy : IElevationProvider
    {
        public Task<ElevationSamples> SampleAsync(IReadOnlyList<(double Latitude, double Longitude)> points, int zoom, CancellationToken ct) =>
            Task.FromResult(new ElevationSamples(
                [.. points.Select(p => (float)(400 + (p.Longitude - 9.5) * 1000 + 8 * Math.Sin(p.Longitude * 1500) * Math.Sin(p.Latitude * 2000)))],
                [.. points.Select(_ => 1f)]));
    }

    [Fact]
    public void Only_what_is_close_comes_from_the_next_tile()
    {
        MapFeature Building(float x) => new(GeometryKind.Polygon, [[new(x, 0), new(x + .01f, 0), new(x, .01f)]], []);
        var near = Assert.Single(TileBuilder.Near([Building(.02f), Building(.9f)], new(0, 0), new(.1f, 1), new(1, 0)));
        Assert.Equal(1.02f, near.Parts[0][0].X, 3);
    }

    [Fact]
    public void The_ground_near_towers_is_built_up_alike_on_both_sides_of_a_border()
    {
        const int cells = 64, wide = cells + 3;
        // A map tile with towers, and the two halves of the next one to the south. Only the first half is close to it.
        byte[]? Mask(TileKey key, params Vector2[] withTowers) => GroundPainter.BuiltMask([], withTowers, key, MapArea.For(key, 14), cells);
        byte[] towers = Mask(new(14, 9029, 9834), Vector2.Zero)!, close = Mask(new(15, 18058, 19670), new Vector2(0, -1))!;
        byte[] Row(byte[] mask, int y) => mask[((y + 1) * wide + 1)..((y + 2) * wide - 1)];   // without the ring around it
        Assert.All(Row(towers, cells), share => Assert.Equal(255, share));
        Assert.All(Row(close, 0), share => Assert.Equal(255, share));
        Assert.All(Row(close, cells), share => Assert.Equal(0, share));
        Assert.Null(Mask(new(15, 18058, 19671)));
    }

    [Fact]
    public async Task Evens_out_built_up_ground_and_water()
    {
        var key = TileKey.At(47.14, 9.5, 16);
        var points = Enumerable.Range(0, 33 * 33).Select(i => key.ToGeo(i % 33 / 32.0, i / 33 / 32.0)).ToArray();
        var service = new ElevationService(null, new Bumpy());
        var everywhere = Enumerable.Repeat((byte)255, points.Length).ToArray();
        async Task<float> Roughness(byte[]? water, byte[]? built)
        {
            var heights = await service.SampleAsync(points, key.Z, default);
            await GroundSmoother.ApplyAsync(service, key, points, heights, water, null, built, null, 15, key.Z, -500, default);
            // How far the heights are from a plain slope from west to east.
            return Enumerable.Range(0, 33 * 33).Max(i => Math.Abs(heights[i] - heights[i / 33 * 33] - (heights[i / 33 * 33 + 32] - heights[i / 33 * 33]) * (i % 33) / 32f));
        }
        var measured = await Roughness(null, null);
        Assert.InRange(await Roughness(null, everywhere), 0, measured / 3);
        Assert.InRange(await Roughness(everywhere, null), 0, measured / 3);
    }
}
