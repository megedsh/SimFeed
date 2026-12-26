using System.Globalization;
using System.Numerics;
using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Map;

/// <summary>The roofs that are drawn. All others are flat.</summary>
public enum RoofShape { Gabled, Hipped, HalfHipped, Gambrel, Mansard, Saltbox, Skillion, Round, Pyramidal, Cone, Dome, Onion }

/// <summary>
/// What the tags of a building say about its roof. The height is in metres from the lowest edge of the roof to its top, and
/// each value is null, or "", when there is no tag for it. The facing is the compass direction that the roof slopes down to.
/// Across means that the ridge goes across the longer side of the building.
/// </summary>
public sealed record Roof(RoofShape Shape, float? Height = null, float? Angle = null, float? Levels = null, string Color = "", string Material = "", float? Facing = null, bool Across = false)
{
    /// <summary>Null for flat roofs, and for shapes that are not drawn.</summary>
    public static Roof? Of(IReadOnlyDictionary<string, string> tags)
    {
        string Tag(string name) => tags.GetValueOrDefault(name, "").Trim();
        RoofShape? shape = Tag("roof:shape") switch
        {
            "gabled" or "gabled_height_moved" or "bellcast_gable" or "pitched" => RoofShape.Gabled,
            "hipped" => RoofShape.Hipped,
            "half-hipped" or "half_hipped" => RoofShape.HalfHipped,
            "gambrel" => RoofShape.Gambrel,
            "mansard" => RoofShape.Mansard,
            "saltbox" => RoofShape.Saltbox,
            "skillion" or "lean_to" => RoofShape.Skillion,
            "round" => RoofShape.Round,
            "pyramidal" => RoofShape.Pyramidal,
            "cone" => RoofShape.Cone,
            "dome" => RoofShape.Dome,
            "onion" => RoofShape.Onion,
            _ => null,
        };
        if (shape is not { } known) return null;
        var facing = Array.IndexOf(Compass, Tag("roof:direction").ToUpperInvariant()) is >= 0 and var point ? point * 22.5f : Number(Tag("roof:direction"));
        return new(known, Positive(Tag("roof:height")), Positive(Tag("roof:angle")) is < 85 and var angle ? angle : null, Positive(Tag("roof:levels")), Tag("roof:colour"), Tag("roof:material"),
            facing, Tag("roof:orientation") == "across");

        static float? Positive(string text) => Number(text.EndsWith('m') ? text[..^1] : text) is > 0 and var n ? n : null;
        static float? Number(string text) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && float.IsFinite(n) ? n : null;
    }

    static readonly string[] Compass = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];
}

/// <summary>
/// The roof of a building on the map. The outline is empty when another map tile draws the building. Its middle decides
/// which tile the building belongs to.
/// </summary>
public sealed record RoofedBuilding(Roof Roof, Vector2[] Outline, Vector2 Middle);

/// <summary>
/// Finds the buildings of a map tile whose tags in OpenStreetMap give them a roof with a shape. Map tiles cut a large building
/// at their borders, and the top of a roof can only be found with the whole outline, so the pieces are joined again.
/// </summary>
public static class BuildingRoofs
{
    /// <summary>How far the box in OpenStreetMap and the one in the map tile may be apart: a few steps of the tile's coordinates.</summary>
    const float Tolerance = 4 / 4096f;
    /// <summary>How far a map tile goes beyond its border, in shares of its size.</summary>
    const float Beyond = 1 / 64f;

    /// <summary>By the outer ring of each building, as the map tile holds it. The last argument gets the map tile that is so many tiles further east and south, or null.</summary>
    public static async Task<Dictionary<Vector2[], RoofedBuilding>> FindAsync(Dictionary<string, List<MapFeature>> map, IReadOnlyList<OsmBuilding>? known,
        Func<int, int, Task<Dictionary<string, List<MapFeature>>?>> neighbour)
    {
        var result = new Dictionary<Vector2[], RoofedBuilding>(ReferenceEqualityComparer.Instance);
        var tagged = (known ?? []).Where(b => b.Roof is not null).ToList();
        if (tagged.Count == 0) return result;
        var rings = new RingIndex(map);
        var others = new Dictionary<(int, int), RingIndex?>();
        foreach (var building in tagged)
        {
            if (rings.PieceOf(building.Box) is not { } piece) continue;
            var middle = building.Box.Middle;
            // The tiles on both sides of a border have to agree on whose building it is, although they hold different pieces.
            if (!Crosses(building.Box)) result[piece] = new(building.Roof!, piece, piece.Aggregate(Vector2.Zero, (a, b) => a + b) / piece.Length);
            else if (middle.X >= 0 && middle.Y >= 0 && middle.X < 1 && middle.Y < 1)
            {
                if ((Same(Box.Of(piece), building.Box) ? piece : await JoinedAsync(building.Box, piece)) is { } outline) result[piece] = new(building.Roof!, outline, middle);
            }
            // The other tile draws it, unless that one has only a piece too, and the pieces cannot be joined. Then each tile draws its own.
            else if (IsWholeInTileOf(middle, building.Box) || await JoinedAsync(building.Box, piece) is not null) result[piece] = new(building.Roof!, [], middle);
        }
        return result;

        static bool IsWholeInTileOf(Vector2 middle, Box box)
        {
            var tile = new Vector2(MathF.Floor(middle.X), MathF.Floor(middle.Y));
            Vector2 low = box.Low - tile, high = box.High - tile;
            return Math.Min(low.X, low.Y) >= -Beyond && Math.Max(high.X, high.Y) <= 1 + Beyond;
        }

        async Task<RingIndex?> OtherAsync(int x, int y)
        {
            if (!others.TryGetValue((x, y), out var index)) others[(x, y)] = index = await neighbour(x, y) is { } next ? new(next) : null;
            return index;
        }

        async Task<Vector2[]?> JoinedAsync(Box box, Vector2[] piece)
        {
            if (!IsConvex(piece)) return null;
            var points = new List<Vector2>(piece);
            for (var y = (int)MathF.Floor(box.Low.Y); y <= (int)MathF.Floor(box.High.Y); y++)
                for (var x = (int)MathF.Floor(box.Low.X); x <= (int)MathF.Floor(box.High.X); x++)
                {
                    if (x == 0 && y == 0 || await OtherAsync(x, y) is not { } next) continue;
                    var shift = new Vector2(x, y);
                    if (next.PieceOf(new(box.Low - shift, box.High - shift)) is not { } other) continue;
                    if (!IsConvex(other)) return null;
                    points.AddRange(other.Select(p => p + shift));
                }
            var whole = Around(points);
            return Same(Box.Of(whole), box) ? whole : null;
        }
    }

    /// <summary>Whether it reaches over the border of the map tile.</summary>
    public static bool Crosses(Box box) => box.Low.X < 0 || box.Low.Y < 0 || box.High.X > 1 || box.High.Y > 1;

    /// <summary>The outer rings of a map tile, sorted by the corner of the box around each. A town has thousands.</summary>
    sealed class RingIndex
    {
        const int Squares = 512;
        readonly List<(Vector2[] Ring, Box Box, bool Hidden)> _all;
        readonly ILookup<(int, int), (Vector2[] Ring, Box Box, bool Hidden)> _byCorner;

        public RingIndex(Dictionary<string, List<MapFeature>> map)
        {
            _all = [.. map.GetValueOrDefault("building", []).Where(b => b.Kind == GeometryKind.Polygon)
                .SelectMany(b => b.Parts.Where(p => p.Length >= 3 && Area(p) > 0), (b, ring) => (ring, Box.Of(ring), b.Flag("hide_3d")))];
            _byCorner = _all.ToLookup(r => Square(r.Box.Low));
        }

        static (int X, int Y) Square(Vector2 p) => ((int)MathF.Floor(p.X * Squares), (int)MathF.Floor(p.Y * Squares));

        /// <summary>
        /// The ring that fills the box, or as much of it as the map tile has. Null for a building that is drawn in parts: it
        /// has a hidden outline, and its parts show its shape.
        /// </summary>
        public Vector2[]? PieceOf(Box box)
        {
            Vector2[]? found = null;
            foreach (var (ring, b, hidden) in Crosses(box) ? _all : Around(box.Low))
            {
                if (!Starts(b.Low.X, box.Low.X) || !Starts(b.Low.Y, box.Low.Y) || !Starts(1 - b.High.X, 1 - box.High.X) || !Starts(1 - b.High.Y, 1 - box.High.Y)) continue;
                if (hidden) return null;
                found ??= ring;
            }
            return found;

            // On the same line, or cut somewhere beyond the border of the tile.
            static bool Starts(float side, float whole) => Math.Abs(side - whole) <= Tolerance || side <= 0 && whole < side;
        }

        IEnumerable<(Vector2[] Ring, Box Box, bool Hidden)> Around(Vector2 corner)
        {
            var (x, y) = Square(corner);
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                    foreach (var ring in _byCorner[(x + dx, y + dy)]) yield return ring;
        }
    }

    static bool Same(Box a, Box b) => Vector2.Distance(a.Low, b.Low) <= 2 * Tolerance && Vector2.Distance(a.High, b.High) <= 2 * Tolerance;

    /// <summary>The same as the ring itself for a convex one, in the same direction.</summary>
    static Vector2[] Around(IEnumerable<Vector2> points)
    {
        var sorted = points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        return [.. Half(sorted), .. Half(Enumerable.Reverse(sorted))];

        static List<Vector2> Half(IEnumerable<Vector2> way)
        {
            var kept = new List<Vector2>();
            foreach (var p in way)
            {
                while (kept.Count > 1 && Cross(kept[^1] - kept[^2], p - kept[^2]) <= 0) kept.RemoveAt(kept.Count - 1);
                kept.Add(p);
            }
            kept.RemoveAt(kept.Count - 1);
            return kept;
        }
    }

    static bool IsConvex(Vector2[] ring) => Area(ring) > 0.98f * Area(Around(ring));

    static float Area(Vector2[] ring)
    {
        var sum = 0f;
        for (var i = 1; i < ring.Length - 1; i++) sum += Cross(ring[i] - ring[0], ring[i + 1] - ring[0]);
        return sum / 2;
    }

    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}
