namespace SimFeed.Engine.Rendering;

/// <summary>
/// Noise for the clouds, the same on every run. The values are spread evenly from 0 to 255, so that a cloud cover of
/// one half gives clouds over about half of the sky.
/// </summary>
static class CloudNoise
{
    public const int Size = 64;

    public static byte[] Build()
    {
        var sum = new float[Size * Size * Size];
        var random = new Random(7);
        var weight = 1f;
        for (var cells = 4; cells <= 32; cells *= 2, weight *= 0.55f) Add(sum, cells, weight, random);
        var order = Enumerable.Range(0, sum.Length).ToArray();
        Array.Sort(sum, order);
        var result = new byte[sum.Length];
        for (var i = 0; i < order.Length; i++) result[order[i]] = (byte)(i * 256L / order.Length);
        return result;
    }

    /// <summary>Smooth random values with this many cells along each side.</summary>
    static void Add(float[] sum, int cells, float weight, Random random)
    {
        var corners = new float[cells * cells * cells];
        for (var i = 0; i < corners.Length; i++) corners[i] = random.NextSingle();
        var step = Size / cells;
        for (var z = 0; z < Size; z++)
        for (var y = 0; y < Size; y++)
        for (var x = 0; x < Size; x++)
        {
            float fx = Smooth((x % step + 0.5f) / step), fy = Smooth((y % step + 0.5f) / step), fz = Smooth((z % step + 0.5f) / step);
            int x0 = x / step, y0 = y / step, z0 = z / step, x1 = (x0 + 1) % cells, y1 = (y0 + 1) % cells, z1 = (z0 + 1) % cells;
            float Row(int cy, int cz) => float.Lerp(corners[(cz * cells + cy) * cells + x0], corners[(cz * cells + cy) * cells + x1], fx);
            sum[(z * Size + y) * Size + x] += weight * float.Lerp(float.Lerp(Row(y0, z0), Row(y1, z0), fy), float.Lerp(Row(y0, z1), Row(y1, z1), fy), fz);
        }

        static float Smooth(float t) => t * t * (3 - 2 * t);
    }
}
