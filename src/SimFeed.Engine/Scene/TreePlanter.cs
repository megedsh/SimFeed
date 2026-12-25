using System.Numerics;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;
using SimFeed.Engine.Rendering;

namespace SimFeed.Engine.Scene;

/// <summary>Chooses places for trees. The same place always gets the same tree, whatever the size of the tile.</summary>
static class TreePlanter
{
    const int MaskSize = 512;
    /// <summary>Tiles of this zoom and up are close to the camera, so their trees get the detailed models.</summary>
    const int DetailedZoom = 17;

    /// <summary>Patches along each side of a tile.</summary>
    const int Patches = 4;

    public static Dictionary<TreeModel, TreeGroup> Plant(Dictionary<string, List<MapFeature>> map, SceneTile tile, MapArea area, double density, GroundColors? colors, float strength)
    {
        var planted = new SortedDictionary<(TreeModel Model, int Patch), List<float>>();
        density = Math.Clamp(density, 0, 3);
        if (density <= 0 || !map.ContainsKey("landcover") && !map.ContainsKey("landuse")) return [];
        var mask = GroundPainter.TreeMask(map, tile.Key, area, MaskSize);
        // Cells are counted across the whole map tile, so that they do not depend on the size of this one.
        var cells = Math.Max(1, (int)(area.Tile.GroundSize / 6.5 * Math.Sqrt(Math.Max(density, 1))));
        int x0 = (int)(area.Offset.X / area.Scale * cells), y0 = (int)(area.Offset.Y / area.Scale * cells);
        var span = (int)(cells / area.Scale) + 2;
        var coldness = Math.Abs(tile.Frame.Origin.Latitude) / 60 + tile.Frame.Origin.Altitude / 2500;
        var detailed = tile.Key.Z >= DetailedZoom;
        for (var y = y0; y < Math.Min(y0 + span, cells); y++)
            for (var x = x0; x < Math.Min(x0 + span, cells); x++)
            {
                var seed = HashCode(area.Tile.X * cells + x, area.Tile.Y * cells + y);
                float Next()
                {
                    seed ^= seed << 13;
                    seed ^= seed >> 17;
                    seed ^= seed << 5;
                    return (seed & 0xFFFFFF) / (float)0x1000000;
                }
                var chance = Next();
                var p = area.ToTile(new((x + 0.1f + 0.8f * Next()) / cells, (y + 0.1f + 0.8f * Next()) / cells));
                if (p is not { X: >= 0 and < 1, Y: >= 0 and < 1 }) continue;
                if (chance * 255 >= mask[(int)(p.Y * MaskSize) * MaskSize + (int)(p.X * MaskSize)] * Math.Min(density, 1)) continue;

                var conifer = Next() < Math.Clamp(coldness - 0.6, 0.1, 0.95);
                var height = (conifer ? 11f : 8f) + 8 * Next();
                var width = height * (conifer ? 0.36f : 0.72f) * (0.85f + 0.3f * Next());
                var turn = Next() * MathF.Tau;
                var tone = 0.85f + 0.3f * Next();
                var color = (conifer ? new Vector3(0.33f, 0.41f, 0.31f) : Vector3.Lerp(new(0.34f, 0.43f, 0.24f), new(0.43f, 0.47f, 0.27f), Next())) * tone;
                // Half of the picture's colour: seen from above, much of it is shadow between the trees.
                if (colors?.At(p.X, p.Y) is { } seen) color = Vector3.Lerp(color, GroundColors.Blend(color, seen), strength * 0.6f);
                var (lat, lon) = tile.Key.ToGeo(p.X, p.Y);
                var position = tile.Frame.LlaToLtp(new(lat, lon, tile.HeightAt(p.X, p.Y) - 0.2)).ToVector3();
                var model = (conifer, detailed) switch
                {
                    (true, true) => TreeModel.Conifer,
                    (true, false) => TreeModel.SimpleConifer,
                    (false, true) => TreeModel.Broadleaf,
                    _ => TreeModel.SimpleBroadleaf,
                };
                var patch = (int)(p.Y * Patches) * Patches + (int)(p.X * Patches);
                if (!planted.TryGetValue((model, patch), out var list)) planted[(model, patch)] = list = [];
                var (s, c) = MathF.SinCos(turn);
                list.AddRange([c * width, s * width, 0, 0, -s * width, c * width, 0, 0, 0, 0, height, 0, position.X, position.Y, position.Z, 1, color.X, color.Y, color.Z, 1]);
            }
        var result = new Dictionary<TreeModel, TreeGroup>();
        foreach (var ((model, _), trees) in planted)
        {
            if (!result.TryGetValue(model, out var group)) result[model] = group = new([], []);
            group.Patches.Add(PatchOf(trees, group.Instances.Count / 20));
            group.Instances.AddRange(trees);
        }
        return result;
    }

    /// <summary>A ball around the trees, up to their tops.</summary>
    static TreePatch PatchOf(List<float> trees, int start)
    {
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        for (var i = 0; i < trees.Count; i += 20)
        {
            var foot = new Vector3(trees[i + 12], trees[i + 13], trees[i + 14]);
            var height = trees[i + 10];
            low = Vector3.Min(low, foot - new Vector3(height / 2, height / 2, 0));
            high = Vector3.Max(high, foot + new Vector3(height / 2, height / 2, height));
        }
        return new((low + high) / 2, (high - low).Length() / 2, start, trees.Count / 20);
    }

    static uint HashCode(int x, int y)
    {
        var h = (uint)x * 0x9E3779B1u ^ (uint)y * 0x85EBCA77u;
        h = (h ^ h >> 15) * 0x2C1B3C6Du;
        return (h ^ h >> 13) | 1;
    }
}
