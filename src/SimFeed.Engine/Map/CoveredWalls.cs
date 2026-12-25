using System.Numerics;

namespace SimFeed.Engine.Map;

/// <summary>
/// A piece of a wall that another wall is in front of. From and To are along the wall, from 0 to 1, and Bottom and Top are
/// metres above the ground. SetBack is how many metres it has to move inwards to be behind that other wall.
/// </summary>
public readonly record struct CoveredPiece(float From, float To, float Bottom, float Top, float SetBack);

/// <summary>
/// Finds walls that stand in the same place and face the same way, which is common where a building is mapped in several
/// parts. Drawn together, they take turns from frame to frame, because no camera can tell which one is in front.
/// </summary>
public static class CoveredWalls
{
    /// <summary>Walls are sorted into this many squares along each side, so that each one meets only those close by.</summary>
    const int Squares = 256;
    /// <summary>The same line can differ by one step of the map's coordinates at each end.</summary>
    const float Apart = 1.5f / 4096;
    /// <summary>Metres between the two walls. Enough to tell them apart, and too little to see where one ends a bit lower.</summary>
    const float Gap = 0.15f;

    readonly record struct Wall(Vector2[] Ring, int Edge, Vector2 From, Vector2 Along, float Length, float Bottom, float Top)
    {
        public float Area => Length * Math.Min(Top - Bottom, Top);
    }

    /// <summary>By ring and by the corner that a wall starts at. The larger one of two walls is in front.</summary>
    public static Dictionary<(Vector2[] Ring, int Edge), List<CoveredPiece>> Find(IEnumerable<MapFeature> buildings, double tileMetres)
    {
        var walls = new List<Wall>();
        var squares = new Dictionary<(int, int), List<int>>();
        foreach (var b in buildings)
        {
            if (b.Kind != GeometryKind.Polygon || b.Flag("hide_3d")) continue;
            float bottom = (float)b.Number("render_min_height"), top = Math.Max((float)b.Number("render_height", 5), bottom + 1);
            foreach (var ring in b.Parts)
                for (var i = 0; i < ring.Length; i++)
                {
                    Vector2 a = ring[i], along = ring[(i + 1) % ring.Length] - a;
                    var length = along.Length();
                    if (length == 0) continue;
                    // A wall that starts at the ground also goes below it, on a slope.
                    walls.Add(new(ring, i, a, along / length, length, bottom > 0 ? bottom : -1000, top));
                    foreach (var square in SquaresOf(a, a + along))
                    {
                        if (!squares.TryGetValue(square, out var list)) squares[square] = list = [];
                        list.Add(walls.Count - 1);
                    }
                }
        }

        var result = new Dictionary<(Vector2[], int), List<CoveredPiece>>();
        var met = new HashSet<(int, int)>();
        foreach (var list in squares.Values)
            for (var i = 0; i < list.Count; i++)
                for (var j = i + 1; j < list.Count; j++)
                {
                    Wall one = walls[list[i]], two = walls[list[j]];
                    if (Vector2.Dot(one.Along, two.Along) < 0.9f || one.Bottom >= two.Top || two.Bottom >= one.Top || !met.Add((list[i], list[j]))) continue;
                    var (front, back) = two.Area > one.Area ? (two, one) : (one, two);
                    if (Covered(back, front, (float)tileMetres) is not { } piece) continue;
                    if (!result.TryGetValue((back.Ring, back.Edge), out var pieces)) result[(back.Ring, back.Edge)] = pieces = [];
                    pieces.Add(piece);
                }
        return result;
    }

    static CoveredPiece? Covered(in Wall wall, in Wall front, float tileMetres)
    {
        float start = Vector2.Dot(front.From - wall.From, wall.Along), end = Vector2.Dot(front.From + front.Along * front.Length - wall.From, wall.Along);
        float from = Math.Max(start, 0), to = Math.Min(end, wall.Length);
        if (to - from < Apart / 2) return null;
        float first = Before(wall, front, from), last = Before(wall, front, to);
        if (Math.Abs(first) > Apart || Math.Abs(last) > Apart) return null;
        // Slivers at the ends are not worth a wall of their own.
        return new(from < Apart ? 0 : from / wall.Length, wall.Length - to < Apart ? 1 : to / wall.Length, front.Bottom, front.Top, Math.Max(Math.Max(first, last), 0) * tileMetres + Gap);
    }

    /// <summary>How far one wall is before the other, at a place along it. Buildings are on the right of their walls.</summary>
    static float Before(in Wall wall, in Wall other, float at)
    {
        var d = wall.From + wall.Along * at - other.From;
        return d.X * other.Along.Y - d.Y * other.Along.X;
    }

    static IEnumerable<(int, int)> SquaresOf(Vector2 a, Vector2 b)
    {
        Vector2 low = (Vector2.Min(a, b) - new Vector2(Apart)) * Squares, high = (Vector2.Max(a, b) + new Vector2(Apart)) * Squares;
        for (var y = (int)MathF.Floor(low.Y); y <= (int)MathF.Floor(high.Y); y++)
            for (var x = (int)MathF.Floor(low.X); x <= (int)MathF.Floor(high.X); x++) yield return (x, y);
    }
}
