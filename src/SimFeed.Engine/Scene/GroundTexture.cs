using System.Buffers;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace SimFeed.Engine.Scene;

/// <summary>
/// A ground picture in the format that graphics cards read directly (BC1, or BC3 when it has water), with all its
/// smaller versions. It takes an eighth or a quarter of the memory, so more of the world fits. Made on the threads
/// that build tiles, so the render thread only has to copy it.
/// </summary>
public sealed class GroundTexture
{
    public int Size { get; }
    /// <summary>Alpha tells where water is.</summary>
    public bool HasAlpha { get; }
    /// <summary>The full size first, then each one half as large as the one before, down to 4 pixels.</summary>
    public IReadOnlyList<byte[]> Levels { get; }
    public int Bytes => Levels.Sum(l => l.Length);

    public GroundTexture(SKBitmap picture)
    {
        Size = picture.Width;
        var source = picture.GetPixelSpan();
        for (var i = 3; i < source.Length && !HasAlpha; i += 4) HasAlpha = source[i] < 255;
        // Megabytes for each tile, so the same arrays are used again and again.
        var pixels = ArrayPool<byte>.Shared.Rent(source.Length);
        source.CopyTo(pixels);
        var levels = new List<byte[]>();
        for (var size = Size; ; size /= 2)
        {
            levels.Add(Compress(pixels, size, HasAlpha));
            if (size <= 4) break;
            Halve(pixels, size);
        }
        ArrayPool<byte>.Shared.Return(pixels);
        Levels = levels;
    }

    /// <summary>Writes the half size over the start of the full size. It never gets ahead of where it reads.</summary>
    static void Halve(byte[] pixels, int size)
    {
        var half = size / 2;
        for (var y = 0; y < half; y++)
            for (var x = 0; x < half; x++)
                for (var c = 0; c < 4; c++)
                {
                    var i = (y * 2 * size + x * 2) * 4 + c;
                    pixels[(y * half + x) * 4 + c] = (byte)(pixels[i] + pixels[i + 4] + pixels[i + size * 4] + pixels[i + size * 4 + 4] + 2 >> 2);
                }
    }

    static byte[] Compress(byte[] pixels, int size, bool alpha)
    {
        var stride = alpha ? 16 : 8;
        var result = new byte[size / 4 * (size / 4) * stride];
        Span<byte> block = stackalloc byte[64];
        var at = 0;
        for (var y = 0; y < size; y += 4)
            for (var x = 0; x < size; x += 4, at += stride)
            {
                for (var row = 0; row < 4; row++) pixels.AsSpan(((y + row) * size + x) * 4, 16).CopyTo(block[(row * 16)..]);
                if (alpha) Alpha(block, result.AsSpan(at, 8));
                Color(block, result.AsSpan(at + stride - 8, 8));
            }
        return result;
    }

    /// <summary>Two colours for 16 pixels, and for each pixel one of four steps between them.</summary>
    static void Color(ReadOnlySpan<byte> p, Span<byte> to)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(p);
        if (!pixels.ContainsAnyExcept(pixels[0]))
        {
            // One colour, which is common on plain ground.
            var one = Pack(p[0], p[1], p[2]);
            to[0] = to[2] = (byte)one;
            to[1] = to[3] = (byte)(one >> 8);
            to[4..8].Clear();
            return;
        }
        int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0, sumR = 0, sumG = 0, sumB = 0;
        for (var i = 0; i < 64; i += 4)
        {
            int r = p[i], g = p[i + 1], b = p[i + 2];
            minR = Math.Min(minR, r); maxR = Math.Max(maxR, r); sumR += r;
            minG = Math.Min(minG, g); maxG = Math.Max(maxG, g); sumG += g;
            minB = Math.Min(minB, b); maxB = Math.Max(maxB, b); sumB += b;
        }
        // The colours lie along one diagonal of the box around them. Red and blue may go against green.
        int withR = 0, withB = 0;
        for (var i = 0; i < 64; i += 4)
        {
            var g = p[i + 1] * 16 - sumG;
            withR += Math.Sign(g) * (p[i] * 16 - sumR);
            withB += Math.Sign(g) * (p[i + 2] * 16 - sumB);
        }
        // Slightly inside the box, because most pixels are not at its corners.
        int inR = maxR - minR >> 4, inG = maxG - minG >> 4, inB = maxB - minB >> 4;
        (minR, maxR, minG, maxG, minB, maxB) = (minR + inR, maxR - inR, minG + inG, maxG - inG, minB + inB, maxB - inB);
        if (withR < 0) (minR, maxR) = (maxR, minR);
        if (withB < 0) (minB, maxB) = (maxB, minB);
        int high = Pack(maxR, maxG, maxB), low = Pack(minR, minG, minB);
        if (high < low) (high, low) = (low, high);
        uint steps = 0;
        if (high != low)
        {
            var (r0, g0, b0) = Unpack(high);
            var (r1, g1, b1) = Unpack(low);
            int dr = r0 - r1, dg = g0 - g1, db = b0 - b1, length = dr * dr + dg * dg + db * db;
            for (var i = 0; i < 16; i++)
            {
                var along = (p[i * 4] - r1) * dr + (p[i * 4 + 1] - g1) * dg + (p[i * 4 + 2] - b1) * db;
                var third = Math.Clamp((along * 6 + length) / (2 * length), 0, 3);   // 0 is the low colour, 3 the high one
                steps |= (third switch { 0 => 1u, 1 => 3u, 2 => 2u, _ => 0u }) << i * 2;
            }
        }
        to[0] = (byte)high; to[1] = (byte)(high >> 8);
        to[2] = (byte)low; to[3] = (byte)(low >> 8);
        BitConverter.TryWriteBytes(to[4..], steps);
    }

    static int Pack(int r, int g, int b) => (r * 31 + 127) / 255 << 11 | (g * 63 + 127) / 255 << 5 | (b * 31 + 127) / 255;
    static (int, int, int) Unpack(int c) => ((c >> 11) * 255 / 31, (c >> 5 & 63) * 255 / 63, (c & 31) * 255 / 31);

    /// <summary>Two values, and for each pixel one of eight steps between them.</summary>
    static void Alpha(ReadOnlySpan<byte> p, Span<byte> to)
    {
        int min = 255, max = 0;
        for (var i = 3; i < 64; i += 4)
        {
            min = Math.Min(min, p[i]);
            max = Math.Max(max, p[i]);
        }
        (to[0], to[1]) = ((byte)max, (byte)min);
        ulong steps = 0;
        if (max != min)
            for (var i = 0; i < 16; i++)
            {
                var seventh = ((p[i * 4 + 3] - min) * 14 + (max - min)) / (2 * (max - min));   // 0 is the low value, 7 the high one
                steps |= (seventh switch { 7 => 0ul, 0 => 1ul, _ => (ulong)(8 - seventh) }) << i * 3;
            }
        for (var i = 0; i < 6; i++) to[2 + i] = (byte)(steps >> i * 8);
    }
}
