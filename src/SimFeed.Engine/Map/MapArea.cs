using System.Numerics;
using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Map;

/// <summary>The part of a map tile that a scene tile shows. Small scene tiles share one map tile.</summary>
public readonly record struct MapArea(TileKey Tile, float Scale, Vector2 Offset)
{
    public static MapArea For(TileKey key, int mapZoom)
    {
        var steps = Math.Max(key.Z - mapZoom, 0);
        var n = 1 << steps;
        return new(new(key.Z - steps, key.X >> steps, key.Y >> steps), n, new(key.X & n - 1, key.Y & n - 1));
    }

    /// <summary>From map tile coordinates to scene tile coordinates. Both go from 0 to 1.</summary>
    public Vector2 ToTile(Vector2 p) => p * Scale - Offset;

    /// <summary>Whether a point of the map tile lies in this part. Points just outside the map tile count for its edge.</summary>
    public bool Owns(Vector2 p)
    {
        var q = Vector2.Clamp(p, Vector2.Zero, new(0.99999f)) * Scale - Offset;
        return q is { X: >= 0 and < 1, Y: >= 0 and < 1 };
    }
}
