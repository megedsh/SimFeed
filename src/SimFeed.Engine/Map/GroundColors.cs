using System.Numerics;
using SimFeed.Engine.Geo;
using SkiaSharp;

namespace SimFeed.Engine.Map;

/// <summary>
/// Soft colours of the real ground, taken from a satellite or aerial picture. Only the colour is used, not the
/// picture itself: details of its own would clash with the roads and buildings that are drawn.
/// </summary>
public sealed class GroundColors : IDisposable
{
    /// <summary>More detail than this is not needed for colours, and it keeps the downloads small.</summary>
    const int Zoom = 13, Size = 128;

    readonly SKBitmap _picture;
    readonly MapArea _area;

    GroundColors(SKBitmap picture, MapArea area) => (_picture, _area) = (picture, area);

    public static async Task<GroundColors?> LoadAsync(TileSources sources, TileKey key, CancellationToken ct)
    {
        var tile = await sources.GetAsync(key.Up(Math.Min(Zoom, sources.MaxZoom)), ct);
        return tile is null ? null : From(tile.Bytes, MapArea.For(key, tile.Key.Z));
    }

    public static GroundColors? From(byte[] image, MapArea area)
    {
        using var decoded = SKBitmap.Decode(image);
        if (decoded is null) return null;
        // Averaging to fewer pixels removes cars, single roofs and the marks of compression.
        var small = new SKBitmap(new SKImageInfo(Size, Size, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(small))
        using (var full = SKImage.FromBitmap(decoded))
        using (var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(0.8f, 0.8f, SKShaderTileMode.Clamp) })
            canvas.DrawImage(full, new SKRect(0, 0, Size, Size), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        unsafe
        {
            // Shadow, cloud and snow say nothing about the ground. There, the drawn colour stays.
            var p = (byte*)small.GetPixels();
            for (var i = 0; i < Size * Size * 4; i += 4)
            {
                var light = 0.2126f * p[i] + 0.7152f * p[i + 1] + 0.0722f * p[i + 2];
                var trust = Math.Clamp((light - 14) / 14, 0, 1) * Math.Clamp((225 - light) / 25, 0, 1);
                for (var c = 0; c < 3; c++) p[i + c] = (byte)(p[i + c] * trust);
                p[i + 3] = (byte)(255 * trust);
            }
        }
        return new(small, area);
    }

    /// <summary>The colour at a place in the tile, 0 to 1. Null where the picture says nothing.</summary>
    public Vector3? At(float u, float v)
    {
        var x = Math.Clamp((int)((u + _area.Offset.X) / _area.Scale * Size), 0, Size - 1);
        var y = Math.Clamp((int)((v + _area.Offset.Y) / _area.Scale * Size), 0, Size - 1);
        var c = _picture.GetPixel(x, y);
        return c.Alpha < 128 ? null : new Vector3(c.Red, c.Green, c.Blue) / 255;
    }

    /// <summary>
    /// The hue comes from the picture, and the brightness mostly from the drawing, because pictures from different
    /// sources and seasons are brighter or darker.
    /// </summary>
    public static Vector3 Blend(Vector3 drawn, Vector3 seen)
    {
        var weights = new Vector3(0.2126f, 0.7152f, 0.0722f);
        float d = Vector3.Dot(drawn, weights), s = Vector3.Dot(seen, weights);
        // The spread around a normal ground brightness is kept, so that dark and light fields stay different.
        var target = d * Math.Clamp(1 + (s - 0.36f) * 0.7f, 0.75f, 1.05f);   // bright pictures must not bleach the ground
        // Satellite pictures are dark. Brightening them fully would also make their colours glow.
        var vivid = Math.Min(target / Math.Max(s, 0.02f), 0.95f);
        return Vector3.Clamp(new Vector3(target) + (seen - new Vector3(s)) * vivid, Vector3.Zero, Vector3.One);
    }

    /// <summary>For each pixel of the ground: the first of four pixels of the picture around it, and how much each counts.</summary>
    (int First, Vector4 Weights)[] Steps(int size, float offset)
    {
        var steps = new (int, Vector4)[size];
        for (var i = 0; i < size; i++)
        {
            var at = ((i + 0.5f) / size + offset) / _area.Scale * Size - 0.5f;
            var first = MathF.Floor(at);
            var t = at - first;
            // The filter of Mitchell and Netravali: smooth, without rings around edges.
            float Near(float d) => (7 * d * d * d - 12 * d * d + 16 / 3f) / 6;
            float Far(float d) => (-7 / 3f * d * d * d + 12 * d * d - 20 * d + 32 / 3f) / 6;
            steps[i] = ((int)first - 1, new(Far(1 + t), Near(t), Near(1 - t), Far(2 - t)));
        }
        return steps;
    }

    /// <summary>One row of the picture, enlarged to the size of the ground. Four times as fast as drawing it.</summary>
    static unsafe void SeenRow(byte* picture, (int First, Vector4 Weights) row, (int First, Vector4 Weights)[] columns, Vector4[] mixed, uint[] result)
    {
        static int Inside(int i) => Math.Clamp(i, 0, Size - 1);
        int low = Inside(columns[0].First), high = Inside(columns[^1].First + 3);
        for (var x = low; x <= high; x++)
        {
            Vector4 Pixel(int y)
            {
                var p = picture + (Inside(y) * Size + x) * 4;
                return new(p[0], p[1], p[2], p[3]);
            }
            mixed[x] = Pixel(row.First) * row.Weights.X + Pixel(row.First + 1) * row.Weights.Y + Pixel(row.First + 2) * row.Weights.Z + Pixel(row.First + 3) * row.Weights.W;
        }
        for (var x = 0; x < result.Length; x++)
        {
            var (first, w) = columns[x];
            var c = mixed[Inside(first)] * w.X + mixed[Inside(first + 1)] * w.Y + mixed[Inside(first + 2)] * w.Z + mixed[Inside(first + 3)] * w.W;
            c = Vector4.Clamp(c + new Vector4(0.5f), Vector4.Zero, new(255));
            result[x] = (uint)c.X | (uint)c.Y << 8 | (uint)c.Z << 16 | (uint)c.W << 24;
        }
    }

    /// <summary>Gives a drawn ground the colours of the picture. Call it before roads and water are drawn.</summary>
    public unsafe void Tint(SKBitmap ground, SKCanvas canvas, float strength)
    {
        if (strength <= 0) return;
        canvas.Flush();
        int size = ground.Width;
        byte* to = (byte*)ground.GetPixels();
        var rowSeen = new uint[size];
        var columns = Steps(size, _area.Offset.X);
        var rows = Steps(size, _area.Offset.Y);
        var mixed = new Vector4[Size];
        var picture = (byte*)_picture.GetPixels();
        // Most pixels have the same two colours as the one before, and then also the same result.
        uint lastDrawn = 0, lastSeen = 0, last = 0;
        for (var y = 0; y < size; y++, to += size * 4)
        {
            SeenRow(picture, rows[y], columns, mixed, rowSeen);
            fixed (uint* seen = rowSeen)
                for (var i = 0; i < size * 4; i += 4)
                {
                    var from = (byte*)seen;
                    uint drawnBits = *(uint*)(to + i), seenBits = *(uint*)(from + i);
                    if (drawnBits == lastDrawn && seenBits == lastSeen)
                    {
                        *(uint*)(to + i) = last;
                        continue;
                    }
                    (lastDrawn, lastSeen, last) = (drawnBits, seenBits, drawnBits);
                    var alpha = from[i + 3];
                    if (alpha < 8) continue;
                    var drawn = new Vector3(to[i], to[i + 1], to[i + 2]) / 255;
                    var color = Vector3.Lerp(drawn, Blend(drawn, new Vector3(from[i], from[i + 1], from[i + 2]) / alpha), Math.Min(strength, 1) * alpha / 255);
                    to[i] = (byte)(color.X * 255 + 0.5f);
                    to[i + 1] = (byte)(color.Y * 255 + 0.5f);
                    to[i + 2] = (byte)(color.Z * 255 + 0.5f);
                    last = *(uint*)(to + i);
                }
        }
        ground.NotifyPixelsChanged();
    }

    public void Dispose() => _picture.Dispose();
}
