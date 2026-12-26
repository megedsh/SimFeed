using System.Numerics;
using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Map;

/// <summary>What a building is for. Bare ones never have windows: garages, sheds, roofs and tanks.</summary>
public enum BuildingUse { Unknown, House, Apartments, Offices, Public, Shop, Industry, Worship, Stadium, Parking, Bare }

/// <summary>What is known about one building. The outline is the one of the whole building when this is one of its parts.</summary>
public readonly record struct BuildingFacts(BuildingUse Use, bool HasShops, float Area, float Height, int Corners);

/// <summary>
/// Finds out what the buildings of a map tile are for. The tiles have only their shape, so the answer comes from the same
/// buildings in OpenStreetMap when those are known, and otherwise from the places and areas that they are in.
/// </summary>
public static class BuildingUses
{
    /// <summary>Points are sorted into this many squares along each side, so that a building looks at a few only.</summary>
    const int Squares = 64;
    /// <summary>A prayer room does not make a church out of a block with more shops and offices than this.</summary>
    const int OthersInChurch = 2;
    const float SmallestStadium = 3000;

    /// <summary>By the outer ring of each building, as the map tile holds it.</summary>
    public static Dictionary<Vector2[], BuildingFacts> Find(Dictionary<string, List<MapFeature>> map, TileKey key, IReadOnlyList<OsmBuilding>? known)
    {
        var result = new Dictionary<Vector2[], BuildingFacts>(ReferenceEqualityComparer.Instance);
        if (!map.TryGetValue("building", out var buildings)) return result;
        var squareMetres = (float)(key.GroundSize * key.GroundSize);
        var points = map.GetValueOrDefault("poi", []).Where(p => p.Kind == GeometryKind.Point && p.Parts.Count > 0)
            .Select(p => (At: p.Parts[0][0], Class: p.Text("class"))).ToLookup(p => Square(p.At));
        var areas = map.GetValueOrDefault("landuse", []).Where(a => a.Kind == GeometryKind.Polygon)
            .Select(a => (Use: OfArea(a.Text("class")), a.Parts)).Where(a => a.Use != BuildingUse.Unknown)
            .SelectMany(a => a.Parts, (a, ring) => (a.Use, Ring: ring, Box: Box.Of(ring))).ToList();
        var osm = (known ?? []).Where(b => b.Structure.Length == 0).ToLookup(b => Square(b.Box.Middle));

        // The outline of a building that is drawn in parts is hidden, but the places and tags belong to it.
        var outlines = new List<(Vector2[] Ring, Box Box, BuildingFacts Facts)>();
        foreach (var b in buildings.Where(b => b.Flag("hide_3d")))
            foreach (var ring in Outer(b))
                outlines.Add((ring, Box.Of(ring), Facts(ring, b)));
        foreach (var b in buildings.Where(b => !b.Flag("hide_3d")))
            foreach (var ring in Outer(b))
            {
                var own = Facts(ring, b);
                var middle = Middle(ring);
                foreach (var whole in outlines)
                    if (whole.Box.Contains(middle) && Contains(whole.Ring, middle))
                    {
                        // Around a stadium stand stairs and ramps, which are too small for its open rows.
                        var use = whole.Facts.Use switch { BuildingUse.Unknown => own.Use, BuildingUse.Stadium when own.Area < SmallestStadium => BuildingUse.Bare, var u => u };
                        own = whole.Facts with { Use = use, Height = Math.Max(whole.Facts.Height, own.Height) };
                        break;
                    }
                result[ring] = own;
            }
        return result;

        BuildingFacts Facts(Vector2[] ring, MapFeature b)
        {
            var box = Box.Of(ring);
            var area = Math.Abs(Area(ring)) * squareMetres;
            var (use, shops) = Same(box) is { } same ? (same.Use, same.HasShops) : default;
            int church = 0, stadium = 0, others = 0;
            foreach (var square in SquaresOf(box))
                foreach (var (at, kind) in points[square])
                {
                    if (!box.Contains(at) || !Contains(ring, at)) continue;
                    if (kind == "place_of_worship") church++;
                    else if (kind == "stadium") stadium++;
                    else if (IsShop(kind)) (others, shops) = (others + 1, true);
                    else if (kind == "office") others++;
                }
            if (use == BuildingUse.Unknown)
                use = stadium > 0 && area > SmallestStadium ? BuildingUse.Stadium : church > 0 && others <= OthersInChurch ? BuildingUse.Worship : OfPlace(Middle(ring), area);
            return new(use, shops, area, (float)b.Number("render_height", 5), ring.Length);
        }

        // The map tile and OpenStreetMap have the same shapes, so the boxes around them are the same too.
        OsmBuilding? Same(Box box)
        {
            OsmBuilding? best = null;
            var most = 0.6f;
            var (x, y) = Square(box.Middle);
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                    foreach (var b in osm[(x + dx, y + dy)])
                        if (box.Shared(b.Box) is var shared && shared > most) (best, most) = (b, shared);
            return best;
        }

        BuildingUse OfPlace(Vector2 middle, float area)
        {
            var use = BuildingUse.Unknown;
            foreach (var a in areas)
            {
                if (!a.Box.Contains(middle) || !Contains(a.Ring, middle)) continue;
                // The grounds of a stadium also have small buildings. A school in a district counts more than the district.
                if (a.Use == BuildingUse.Stadium) { if (area > SmallestStadium) return a.Use; }
                else if (use is BuildingUse.Unknown or BuildingUse.Offices) use = a.Use;
            }
            return use;
        }
    }

    static BuildingUse OfArea(string kind) => kind switch
    {
        "stadium" => BuildingUse.Stadium,
        "industrial" or "railway" or "quarry" => BuildingUse.Industry,
        "garages" => BuildingUse.Bare,
        "commercial" => BuildingUse.Offices,
        "retail" => BuildingUse.Shop,
        "school" or "kindergarten" or "university" or "college" or "education" or "hospital" or "library" => BuildingUse.Public,
        _ => BuildingUse.Unknown,
    };

    static bool IsShop(string kind) => kind is "shop" or "grocery" or "clothing_store" or "bakery" or "pharmacy" or "bank" or "alcohol_shop"
        or "restaurant" or "fast_food" or "cafe" or "bar" or "beer" or "ice_cream" or "hairdresser" or "laundry" or "bicycle" or "car";

    /// <summary>The outer rings of a feature. Holes run the other way.</summary>
    static IEnumerable<Vector2[]> Outer(MapFeature f) => f.Kind == GeometryKind.Polygon ? f.Parts.Where(p => p.Length >= 3 && Area(p) > 0) : [];

    internal static float Area(Vector2[] ring)
    {
        var sum = 0f;
        for (var i = 1; i < ring.Length - 1; i++)
        {
            Vector2 a = ring[i] - ring[0], b = ring[i + 1] - ring[0];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum / 2;
    }

    static Vector2 Middle(Vector2[] ring) => ring.Aggregate(Vector2.Zero, (a, b) => a + b) / ring.Length;

    internal static bool Contains(Vector2[] ring, Vector2 p)
    {
        var inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
            if (ring[i].Y > p.Y != ring[j].Y > p.Y && p.X < (ring[j].X - ring[i].X) * (p.Y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X) inside = !inside;
        return inside;
    }

    static (int X, int Y) Square(Vector2 p) => ((int)MathF.Floor(p.X * Squares), (int)MathF.Floor(p.Y * Squares));

    static IEnumerable<(int, int)> SquaresOf(Box box)
    {
        var (from, to) = (Square(box.Low), Square(box.High));
        for (var y = from.Y; y <= to.Y; y++)
            for (var x = from.X; x <= to.X; x++) yield return (x, y);
    }
}

/// <summary>An upright box on the map. Coordinates are 0 to 1 across the map tile.</summary>
public readonly record struct Box(Vector2 Low, Vector2 High)
{
    public Vector2 Middle => (Low + High) / 2;
    public float Size => (High.X - Low.X) * (High.Y - Low.Y);
    public bool Contains(Vector2 p) => p.X >= Low.X && p.Y >= Low.Y && p.X <= High.X && p.Y <= High.Y;

    public static Box Of(Vector2[] ring)
    {
        Vector2 low = ring[0], high = ring[0];
        foreach (var p in ring) (low, high) = (Vector2.Min(low, p), Vector2.Max(high, p));
        return new(low, high);
    }

    /// <summary>1 for the same box, 0 for boxes that do not touch.</summary>
    public float Shared(Box other)
    {
        var common = Vector2.Max(Vector2.Min(High, other.High) - Vector2.Max(Low, other.Low), Vector2.Zero);
        var both = common.X * common.Y;
        return both <= 0 ? 0 : both / (Size + other.Size - both);
    }
}
