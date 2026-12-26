using System.Numerics;

namespace SimFeed.Engine.Map;

/// <summary>
/// A building that is mapped in several parts also has an outline of the whole, which map tiles mark as hidden in 3D. The
/// parts should show all of the building, but some have only its upper floors, or are not in the tile. Hiding the outline
/// then leaves those floors in the air, or no building at all. This finds such outlines, so that they are drawn too.
/// </summary>
public static class HiddenOutlines
{
    /// <summary>An outline is looked at in this many places along each side of its box.</summary>
    const int Places = 24;
    /// <summary>With parts below less of an outline than this, nothing holds the building up, or shows it.</summary>
    const float Least = 0.1f;
    /// <summary>The parts start where the outline ends. Map tiles round both to whole metres.</summary>
    const double SameHeight = 1.5;
    /// <summary>
    /// How far map tiles go beyond their border, and how much of one a piece of a cut outline must cover, 500 to 1,000 m².
    /// The parts of a smaller piece are often all in the next map tile.
    /// </summary>
    const float Beyond = 0.015f, LeastPiece = 2e-4f;

    sealed record Shape(List<Vector2[]> Rings, Box Box, double Bottom, double Top)
    {
        // The first ring is the outer one, and the others are holes.
        public bool Contains(Vector2 p) => Box.Contains(p) && BuildingUses.Contains(Rings[0], p) && !Rings.Skip(1).Any(hole => BuildingUses.Contains(hole, p));
    }

    /// <summary>The outlines to draw, as buildings of their own. The hidden ones stay, because they say what their parts belong to.</summary>
    public static List<MapFeature> Needed(IReadOnlyList<MapFeature> buildings)
    {
        var result = new List<MapFeature>();
        var hidden = buildings.Where(b => b.Flag("hide_3d")).ToList();
        if (hidden.Count == 0) return result;
        // A part that ends below its own start is a mistake in the map, and is hardly drawn.
        var parts = buildings.Where(b => !b.Flag("hide_3d") && b.Number("render_height", 5) > b.Number("render_min_height")).SelectMany(ShapesOf).ToList();
        foreach (var b in hidden)
            foreach (var same in ShapesOf(b).Select(s => (Shape: s, Top: TopOf(s, b.Number("render_height", 5), parts))).Where(s => s.Top is not null).GroupBy(s => s.Top))
                result.Add(new(b.Kind, [.. same.SelectMany(s => s.Shape.Rings).Select(ring => (Vector2[])ring.Clone())],
                    [.. b.Tags.Where(t => t.Key is not ("hide_3d" or "render_height")), new("render_height", same.Key!.Value)]));
        return result;
    }

    /// <summary>How high to draw an outline, or null when its parts show the building.</summary>
    static double? TopOf(Shape outline, double height, List<Shape> parts)
    {
        if (height <= outline.Bottom) return null;
        var places = PlacesIn(outline);
        if (places.Count == 0) return null;
        var near = parts.Where(p => p.Box.Shared(outline.Box) > 0).ToList();
        var standing = near.Where(p => p.Bottom <= Math.Max(outline.Bottom, 0)).ToList();
        var enough = (int)Math.Ceiling(Least * places.Count);
        if (places.Where(at => standing.Any(p => p.Contains(at))).Take(enough).Count() == enough) return null;

        var above = near.Where(p => p.Bottom > outline.Bottom).OrderBy(p => p.Bottom).ToList();
        var lowest = places.Select(at => above.Find(p => p.Contains(at))).OfType<Shape>().ToList();
        if (lowest.Count < Least * places.Count) return IsSmallPiece(outline) ? null : height;
        // The outline ends with them, not below them: a roof on pillars, as of a station.
        if (lowest.Count(p => p.Top > height) * 2 < lowest.Count) return null;
        var starts = lowest.ConvertAll(p => p.Bottom);
        starts.Sort();
        // Parts that start elsewhere are open below on purpose, such as a house on pillars, or the outline has no height of its own.
        // The lowest start counts, but not that of a few places only.
        var start = starts[Math.Min((int)(Least * places.Count), starts.Count - 1)];
        return Math.Abs(start - height) <= SameHeight ? start : null;
    }

    static bool IsSmallPiece(Shape s) =>
        (s.Box.Low.X < -Beyond || s.Box.Low.Y < -Beyond || s.Box.High.X > 1 + Beyond || s.Box.High.Y > 1 + Beyond) && BuildingUses.Area(s.Rings[0]) < LeastPiece;

    static List<Vector2> PlacesIn(Shape shape)
    {
        var step = (shape.Box.High - shape.Box.Low) / Places;
        var places = new List<Vector2>();
        for (var y = 0; y < Places; y++)
            for (var x = 0; x < Places; x++)
                if (shape.Box.Low + step * new Vector2(x + 0.5f, y + 0.5f) is var at && shape.Contains(at)) places.Add(at);
        return places;
    }

    /// <summary>One feature can hold many buildings. Each starts with its outer ring, and holes run the other way.</summary>
    static List<Shape> ShapesOf(MapFeature b)
    {
        var shapes = new List<Shape>();
        if (b.Kind != GeometryKind.Polygon) return shapes;
        foreach (var ring in b.Parts.Where(r => r.Length >= 3))
            if (BuildingUses.Area(ring) > 0) shapes.Add(new([ring], Box.Of(ring), b.Number("render_min_height"), b.Number("render_height", 5)));
            else if (shapes.Count > 0) shapes[^1].Rings.Add(ring);
        return shapes;
    }
}
