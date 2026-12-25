using System.Numerics;
using System.Runtime.InteropServices;
using NavigationToolkit.Interfaces;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;
using SimFeed.Engine.Rendering;

namespace SimFeed.Engine.Scene;

/// <summary>Colour alpha 0 means "use the ground picture", 255 means "use this colour".</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector2 Uv, uint Color)
{
    public const int SizeInBytes = 28;

    // In the order that the graphics card reads them.
    public Vector3 Position { get; init; } = Position;
    readonly int _normal = Pack(Normal);
    public Vector2 Uv { get; init; } = Uv;
    public uint Color { get; init; } = Color;

    public Vector3 Normal
    {
        get => Vector3.Normalize(new(_normal << 22 >> 22, _normal << 12 >> 22, _normal << 2 >> 22));
        init => _normal = Pack(value);
    }

    /// <summary>Ten bits for each direction. A city has millions of vertices.</summary>
    static int Pack(Vector3 n)
    {
        return Bits(n.X) | Bits(n.Y) << 10 | Bits(n.Z) << 20;
        static int Bits(float v) => (int)MathF.Round(Math.Clamp(v, -1, 1) * 511) & 0x3FF;
    }

    public static uint Rgb(int r, int g, int b) => (uint)(r | g << 8 | b << 16 | 255 << 24);
}

public sealed class MeshData
{
    public readonly List<Vertex> Vertices = [];
    public readonly List<uint> Indices = [];
}

/// <summary>
/// The upright space that a tile fills, relative to the middle of its ground. Buildings stand far above the ground of
/// a small tile and reach over its edges, so its size on the map is not enough to know whether a camera sees it.
/// </summary>
public readonly record struct TileSpace(double Reach, double Bottom, double Top)
{
    /// <summary>The tallest building there is, and then some. Used until a tile is loaded and says how high it is.</summary>
    const double TallestBuilding = 900, LongestOverhang = 60;

    /// <summary>Metres between the lowest and the highest ground. A cliff faces a camera that sees flat ground from the side.</summary>
    public double Relief { get; init; } = double.PositiveInfinity;

    /// <summary>For a tile that is not loaded yet.</summary>
    public static TileSpace Unknown(TileKey key) => new(key.GroundSize * 0.75 + LongestOverhang, 0, key.Z >= TileBuilder.TownZoom ? TallestBuilding : 0);

    /// <summary>For a tile that is not loaded yet, inside one that is.</summary>
    public TileSpace Part(TileKey child) => child.Z > TileBuilder.TownZoom ? new(child.GroundSize * 0.75 + LongestOverhang, Bottom, Top) { Relief = Relief } : Unknown(child) with { Relief = Relief };

    public static TileSpace Of(MeshData mesh, double groundSize)
    {
        double reach = groundSize * 0.75, bottom = 0, top = 0;
        foreach (var v in mesh.Vertices)
        {
            reach = Math.Max(reach, Math.Sqrt(v.Position.X * v.Position.X + v.Position.Y * v.Position.Y));
            bottom = Math.Min(bottom, v.Position.Z);
            top = Math.Max(top, v.Position.Z);
        }
        return new(reach, bottom, top);
    }

    /// <summary>Whether the view touches this space, which stands at a place relative to the camera.</summary>
    public bool InView(in SceneView view, Vector3 foot)
    {
        // Balls on top of each other, each as high as the space is wide.
        var step = Reach * 1.2;
        var count = (int)Math.Clamp(Math.Ceiling((Top - Bottom) / step), 1, 50);
        var half = (Top - Bottom) / count / 2;
        var radius = Math.Sqrt(Reach * Reach + half * half);
        for (var i = 0; i < count; i++)
            if (SceneCache.InView(view, foot + new Vector3(0, 0, (float)(Bottom + half * (2 * i + 1))), radius)) return true;
        return false;
    }

    /// <summary>Whether it touches a ball.</summary>
    public bool Touches(Vector3 foot, Vector3 center, double radius)
    {
        var d = center - foot;
        return Math.Sqrt(d.X * d.X + d.Y * d.Y) < Reach + radius && d.Z > Bottom - radius && d.Z < Top + radius;
    }
}

/// <summary>Trees that stand close together, one after the other in their list. Drawn or left out together.</summary>
public readonly record struct TreePatch(Vector3 Center, float Radius, int Start, int Count);

/// <summary>All trees of one model in a tile: 20 numbers for each, a matrix and a colour.</summary>
public sealed record TreeGroup(List<float> Instances, List<TreePatch> Patches);

/// <summary>One square of the world: terrain, its picture and its buildings.</summary>
public sealed class SceneTile
{
    public const int Cells = 64, Posts = Cells + 1;

    public required TileKey Key { get; init; }
    public required ILtpConversionContext Frame { get; init; }
    /// <summary>Metres above the ellipsoid, row 0 in the north.</summary>
    public required float[] Heights { get; init; }
    /// <summary>Set when some data could not be loaded, so that it is worth building the tile again after this time.</summary>
    public required TimeSpan? RetryAfter { get; init; }
    public DateTime BuiltAt { get; } = DateTime.UtcNow;

    /// <summary>A download that will tell more about the buildings. It ends with null when it was dropped.</summary>
    public Task<IReadOnlyList<OsmBuilding>?>? Coming { get; init; }

    /// <summary>Worth building again, because some data could not be loaded, or came later.</summary>
    public bool IsStale => DateTime.UtcNow - BuiltAt > RetryAfter || Coming is { IsCompletedSuccessfully: true, Result.Count: > 0 };

    /// <summary>The bridges in this tile, and those that reach into it.</summary>
    public readonly List<DeckPart> Decks = [];

    /// <summary>
    /// The height of the bridge that something at this place drives on. Null without one. Something that goes across the
    /// bridge is on a road below it. Of several bridges, it is the one closest to its own altitude.
    /// </summary>
    public float? DeckAt(double u, double v, double heading, double altitude)
    {
        var p = new Vector2((float)u, (float)v);
        var (s, c) = MathF.SinCos((float)(heading * Math.PI / 180));
        var course = new Vector2(s, -c);
        float? best = null;
        foreach (var d in Decks)
        {
            var way = d.To - d.From;
            var length = way.Length();
            if (length == 0 || Math.Abs(Vector2.Dot(way, course)) < 0.8f * length) continue;
            var t = Vector2.Dot(p - d.From, way) / (length * length);
            if (t < -0.05f || t > 1.05f || Vector2.Distance(p, d.From + way * t) > d.HalfWidth) continue;
            var height = d.FromHeight + (d.ToHeight - d.FromHeight) * Math.Clamp(t, 0, 1);
            if (best is not { } b || Math.Abs(height - altitude) < Math.Abs(b - altitude)) best = height;
        }
        return best;
    }

    /// <summary>For buildings from tall to low: how many triangle corners there are down to each height.</summary>
    public readonly List<(float Height, int IndexCount)> Steps = [];

    /// <summary>The triangle corners of all buildings that are at least this high.</summary>
    public int CountAbove(double height)
    {
        int low = 0, high = Steps.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Steps[middle].Height >= height) low = middle + 1;
            else high = middle;
        }
        return low == 0 ? 0 : Steps[low - 1].IndexCount;
    }

    // Taken by the renderer when it uploads the tile.
    public MeshData? Mesh;
    /// <summary>With its buildings and trees.</summary>
    public TileSpace Space { get; set; }
    public int TerrainIndices;
    /// <summary>The ground. Buildings that are far away have none.</summary>
    public GroundTexture? Picture;
    public Dictionary<TreeModel, TreeGroup>? TreeInstances;

    // Owned by the render thread.
    public uint VertexArray, VertexBuffer, IndexBuffer, Texture;
    public int IndexCount;
    /// <summary>One array for the trees' own model, and one for each rougher one that can take its place.</summary>
    public readonly List<(TreeModel Model, uint[] Arrays, uint Instances, List<TreePatch> Patches)> Trees = [];
    public long GpuBytes;
    public long LastUsed;
    /// <summary>The last view that drew this tile.</summary>
    public long Selected;

    public float HeightAt(double u, double v)
    {
        double x = Math.Clamp(u, 0, 1) * Cells, y = Math.Clamp(v, 0, 1) * Cells;
        int x0 = Math.Min((int)x, Cells - 1), y0 = Math.Min((int)y, Cells - 1);
        float fx = (float)(x - x0), fy = (float)(y - y0);
        var i = y0 * Posts + x0;
        // On the same two triangles that are drawn. In a coarse tile, a smooth surface is metres away from them.
        float from = Heights[i], to = Heights[i + Posts + 1];
        return fx > fy
            ? from + (Heights[i + 1] - from) * fx + (to - Heights[i + 1]) * fy
            : from + (Heights[i + Posts] - from) * fy + (to - Heights[i + Posts]) * fx;
    }
}
