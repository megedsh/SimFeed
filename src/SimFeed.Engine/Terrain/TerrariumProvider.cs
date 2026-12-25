using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;
using SkiaSharp;

namespace SimFeed.Engine.Terrain;

/// <summary>Worldwide open elevation tiles. Heights are packed into the colours of PNG images.</summary>
public sealed class TerrariumProvider(EngineOptions options, TileDownloader downloader, ILoggerFactory logs) : IElevationProvider
{
    const int Size = 256, MaxZoom = 15, MaxTiles = 256;
    readonly TileSources _sources = new("elevation", options.Elevation.Sources, ElevationOptions.BuiltIn, null, downloader, logs.CreateLogger<TileSources>());
    readonly ConcurrentDictionary<TileKey, Lazy<Task<float[]>>> _tiles = new();
    readonly ConcurrentQueue<TileKey> _order = new();

    public async Task<ElevationSamples> SampleAsync(IReadOnlyList<(double Latitude, double Longitude)> points, int zoom, CancellationToken ct)
    {
        zoom = Math.Min(zoom, Math.Min(_sources.MaxZoom, MaxZoom));
        var heights = new float[points.Count];
        var weights = new float[points.Count];
        Array.Fill(weights, 1f);
        var used = new Dictionary<TileKey, float[]>();
        long n = (1L << zoom) * Size;
        for (var i = 0; i < points.Count; i++)
        {
            var origin = new TileKey(zoom, 0, 0).FromGeo(points[i].Latitude, points[i].Longitude);
            double x = origin.U * Size - 0.5, y = Math.Clamp(origin.V * Size - 0.5, 0, n - 1.001);
            long x0 = (long)Math.Floor(x), y0 = (long)y;
            float fx = (float)(x - x0), fy = (float)(y - y0);
            var top = await At(x0, y0) * (1 - fx) + await At(x0 + 1, y0) * fx;
            var bottom = await At(x0, y0 + 1) * (1 - fx) + await At(x0 + 1, y0 + 1) * fx;
            heights[i] = top * (1 - fy) + bottom * fy;
        }
        return new(heights, weights);

        async ValueTask<float> At(long px, long py)
        {
            px = ((px % n) + n) % n;
            var key = new TileKey(zoom, (int)(px / Size), (int)(py / Size));
            if (!used.TryGetValue(key, out var tile)) used[key] = tile = await TileAsync(key).WaitAsync(ct);
            return tile[py % Size * Size + px % Size];
        }
    }

    async Task<float[]> TileAsync(TileKey key)
    {
        var entry = _tiles.GetOrAdd(key, k =>
        {
            _order.Enqueue(k);
            return new(() => LoadAsync(k));
        });
        while (_tiles.Count > MaxTiles && _order.TryDequeue(out var old)) _tiles.TryRemove(old, out _);
        try { return await entry.Value; }
        catch
        {
            _tiles.TryRemove(key, out _);   // try again next time
            throw;
        }
    }

    async Task<float[]> LoadAsync(TileKey key)
    {
        var tile = await _sources.GetAsync(key, CancellationToken.None);
        if (tile is null) return new float[Size * Size];   // open sea, or nothing known
        return Decode(key, tile);
    }

    static float[] Decode(TileKey key, FoundTile tile)
    {
        using var image = SKBitmap.Decode(tile.Bytes) ?? throw new InvalidDataException($"Elevation tile {tile.Key} is not a valid image.");
        using var png = image.ColorType == SKColorType.Rgba8888 ? image : image.Copy(SKColorType.Rgba8888);
        int width = png.Width, height = png.Height;
        var pixels = png.GetPixels();
        float At(int x, int y)
        {
            var i = (Math.Clamp(y, 0, height - 1) * width + Math.Clamp(x, 0, width - 1)) * 4;
            unsafe
            {
                var p = (byte*)pixels + i;
                return p[0] * 256f + p[1] + p[2] / 256f - 32768f;
            }
        }
        var heights = new float[Size * Size];
        var area = MapArea.For(key, tile.Key.Z);
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                // The usual case is the tile itself in the right size, where this lands exactly on its pixels.
                float px = ((x + 0.5f) / Size + area.Offset.X) / area.Scale * width - 0.5f, py = ((y + 0.5f) / Size + area.Offset.Y) / area.Scale * height - 0.5f;
                int x0 = (int)MathF.Floor(px), y0 = (int)MathF.Floor(py);
                float fx = px - x0, fy = py - y0;
                heights[y * Size + x] = (At(x0, y0) * (1 - fx) + At(x0 + 1, y0) * fx) * (1 - fy) + (At(x0, y0 + 1) * (1 - fx) + At(x0 + 1, y0 + 1) * fx) * fy;
            }
        return heights;
    }
}
