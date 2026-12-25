using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Terrain;

/// <summary>
/// Elevation data from satellites has bumps where there are buildings, bridges and ships. In built-up places this keeps
/// only the broad slope of the ground: what stands out is cut off, and the small ups and downs that are left are
/// evened out. Water is made flat. Open country keeps its measured shape.
/// </summary>
public static class GroundSmoother
{
    /// <summary>Elevation posts across one tile of the grid that is used here.</summary>
    const int Grid = 32;
    const int FinestZoom = 14, CoarsestZoom = 11;
    /// <summary>Half the width of what is cut off, in metres. Hills that are wider than a large block stay.</summary>
    const double OnWater = 150, OnLand = 130, InParks = 70;
    /// <summary>Half the width over which a built-up place is evened out, in metres.</summary>
    const double Broad = 200;

    /// <summary>
    /// Moves each height towards the smooth ground, by its weight from 0 to 255. Evening out changes a height by at most
    /// <paramref name="flatten"/> metres after the narrow bumps are gone, so that large hills stay. Water becomes level.
    /// Single wrong values far below their surroundings, which some data has near coasts, are replaced.
    /// </summary>
    public static async Task ApplyAsync(ElevationService elevation, TileKey key, (double Latitude, double Longitude)[] points, float[] heights,
        byte[]? water, byte[]? tidal, byte[]? built, byte[]? parks, float flatten, int elevationZoom, float lowest, CancellationToken ct)
    {
        if (key.Z < CoarsestZoom || water is null && built is null && heights.Min() > -MostWrong) return;
        // Every tile uses the same grid points, so that neighbours agree at their edges.
        var tile = key.Up(FinestZoom);
        int Reach(double radius) => Math.Max((int)Math.Round(radius / (tile.GroundSize / Grid)), 1);
        var margin = Math.Max(4 * Reach(OnWater), 2 * Reach(OnLand) + 2 * Reach(Broad)) + 2;
        var at = Array.ConvertAll(points, p => { var (u, v) = tile.FromGeo(p.Latitude, p.Longitude); return (U: u * Grid, V: v * Grid); });
        int left = (int)Math.Floor(at.Min(p => p.U)) - margin, top = (int)Math.Floor(at.Min(p => p.V)) - margin;
        int width = (int)Math.Floor(at.Max(p => p.U)) + 2 + margin - left, height = (int)Math.Floor(at.Max(p => p.V)) + 2 + margin - top;
        var grid = new (double, double)[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                grid[y * width + x] = tile.ToGeo((double)(left + x) / Grid, (double)(top + y) / Grid);
        var sampled = await elevation.SampleAsync(grid, Math.Min(tile.Z, elevationZoom), ct);
        var measured = Array.ConvertAll(Repair(sampled, width, height), h => Math.Max(h, lowest));
        // The lowest nearby height, evened out. Unlike the banks around it, water has no bumps and hardly any slope.
        var waterLevel = water is null ? null : Mean(Mean(Lowest(measured, width, height, Reach(OnWater)), width, height, Reach(OnWater)), width, height, Reach(OnWater));
        var banks = water is null ? null : Open(measured, width, height, Reach(OnWater));
        var ground = built is null ? null : Open(measured, width, height, Reach(OnLand));
        var parkGround = built is null || parks is null ? null : Open(measured, width, height, Reach(InParks));
        // Twice, so that the result has no corners.
        var broad = built is null || flatten <= 0 ? null : Mean(Mean(ground!, width, height, Reach(Broad)), width, height, Reach(Broad));

        for (var i = 0; i < heights.Length; i++)
        {
            if (heights[i] < 0 && At(measured, i) is var near && near - heights[i] > MostWrong) heights[i] = near;
            if (built?[i] > 0)
            {
                var target = Math.Min(At(ground!, i), heights[i]);
                if (broad is not null) target = At(ground!, i) + Math.Clamp(At(broad, i) - At(ground!, i), -flatten, flatten);
                // Parks and woods are often on real hills, so they only lose what is narrow.
                if (parks?[i] > 0) target += (Math.Min(At(parkGround!, i), heights[i]) - target) * parks[i] / 255f;
                heights[i] += (target - heights[i]) * built[i] / 255f;
            }
            if (water?[i] is not > 0) continue;
            var wet = water[i] / 255f;
            // On a steep mountainside the lowest height nearby is far down, so water goes only so far below its banks.
            var level = Math.Min(Math.Max(At(waterLevel!, i), At(banks!, i) - MostCut), heights[i]);
            // Below sea level, this is the bed of the sea or of a river near it, which some elevation data contains.
            if (level is < 0 and > -60 && tidal?[i] > 0) level = 0;
            var t = Math.Clamp((Math.Abs(level) - 2) / 3, 0, 1);
            level *= t * t * (3 - 2 * t);
            heights[i] += (level - heights[i]) * wet;
        }

        float At(float[] values, int i)
        {
            double x = at[i].U - left, y = at[i].V - top;
            int x0 = (int)x, y0 = (int)y;
            float fx = (float)(x - x0), fy = (float)(y - y0);
            var j = y0 * width + x0;
            return (values[j] * (1 - fx) + values[j + 1] * fx) * (1 - fy) + (values[j + width] * (1 - fx) + values[j + width + 1] * fx) * fy;
        }
    }

    const float MostWrong = 40, MostCut = 15;

    /// <summary>Replaces values below sea level that are far below most of the values around them.</summary>
    public static float[] Repair(float[] values, int width, int height)
    {
        var result = (float[])values.Clone();
        Span<float> near = stackalloc float[25];
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] >= 0) continue;
            int x = i % width, y = i / width, n = 0;
            for (var ny = Math.Max(y - 2, 0); ny <= Math.Min(y + 2, height - 1); ny++)
                for (var nx = Math.Max(x - 2, 0); nx <= Math.Min(x + 2, width - 1); nx++)
                    near[n++] = values[ny * width + nx];
            near[..n].Sort();
            if (near[n / 2] - values[i] > MostWrong) result[i] = near[n / 2];
        }
        return result;
    }

    /// <summary>The lowest value around each point, and then the highest of those: narrow bumps go, slopes stay.</summary>
    public static float[] Open(float[] values, int width, int height, int reach) =>
        Slide(Slide(values, width, height, reach, Math.Min), width, height, reach, Math.Max);

    static float[] Lowest(float[] values, int width, int height, int reach) => Slide(values, width, height, reach, Math.Min);

    /// <summary>The average around each point. A plain slope stays as it is.</summary>
    static float[] Mean(float[] values, int width, int height, int reach)
    {
        var rows = new float[values.Length];
        var result = new float[values.Length];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var sum = 0f;
                for (var k = x - reach; k <= x + reach; k++) sum += values[y * width + Math.Clamp(k, 0, width - 1)];
                rows[y * width + x] = sum / (2 * reach + 1);
            }
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var sum = 0f;
                for (var k = y - reach; k <= y + reach; k++) sum += rows[Math.Clamp(k, 0, height - 1) * width + x];
                result[y * width + x] = sum / (2 * reach + 1);
            }
        return result;
    }

    static float[] Slide(float[] values, int width, int height, int reach, Func<float, float, float> pick)
    {
        var rows = new float[values.Length];
        var result = new float[values.Length];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var best = values[y * width + x];
                for (var k = Math.Max(x - reach, 0); k <= Math.Min(x + reach, width - 1); k++) best = pick(best, values[y * width + k]);
                rows[y * width + x] = best;
            }
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var best = rows[y * width + x];
                for (var k = Math.Max(y - reach, 0); k <= Math.Min(y + reach, height - 1); k++) best = pick(best, rows[k * width + x]);
                result[y * width + x] = best;
            }
        return result;
    }
}
