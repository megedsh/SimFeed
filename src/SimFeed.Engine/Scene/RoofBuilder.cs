using System.Numerics;
using LibTessDotNet;
using SimFeed.Engine.Map;

namespace SimFeed.Engine.Scene;

/// <summary>
/// The shape of one roof. Most are the lowest of a few planes at each place: a gabled roof has two, and a hipped one four.
/// Those with a point rise from the outline to the middle in one or more steps. Heights are shares of the roof's height.
/// </summary>
public sealed class RoofBuilder
{
    /// <summary>Of a roof whose tags do not say how high it is: its rise by metre, and its largest share of the building.</summary>
    const float UsualSlope = 0.7f, LargestShare = 0.4f, LargestDomeShare = 0.6f, LevelMetres = 3;
    /// <summary>How much of the rectangle around it a building has to fill. A ridge does not fit on an L or a U.</summary>
    const float Rectangular = 0.7f;
    /// <summary>With a roof of this share of its height, a building is all roof, as a pyramid is.</summary>
    public const float AllRoof = 0.9f;
    /// <summary>A plane over the map: its height at the origin, and how much it rises for each step east and south.</summary>
    readonly record struct Plane(Vector2 Slope, float Start)
    {
        public float At(Vector2 p) => Start + Vector2.Dot(Slope, p);
    }

    readonly Vector2[] _ring;
    readonly double _metres;
    readonly List<Plane> _planes = [];
    readonly Vector2 _tip;
    /// <summary>From the outline to the tip: how large the outline still is, and how high.</summary>
    readonly (float Size, float Height)[] _steps = [];

    /// <summary>Metres from the lowest edge to the top.</summary>
    public float Height { get; }

    /// <summary>
    /// Null when the roof is to be drawn flat: its shape does not fit the building, or it is lower than the lowest that is
    /// worth drawing. The rings are in shares of a tile with the given size in metres.
    /// </summary>
    public static RoofBuilder? For(Roof roof, IReadOnlyList<Vector2[]> rings, double metres, float wall, float lowest)
    {
        if (rings.Count != 1 || rings[0].Length < 3 || wall <= 0) return null;
        var ring = rings[0];
        var box = TileBuilder.TightBox(ring);
        Vector2 size = (box.High - box.Low) * (float)metres, along = box.Along, right = new(-along.Y, along.X);
        if (size.X <= 0 || size.Y <= 0) return null;
        var middle = along * (box.Low.X + box.High.X) / 2 + right * (box.Low.Y + box.High.Y) / 2;
        var pointed = roof.Shape >= RoofShape.Pyramidal;
        if (!pointed && Area(ring) < Rectangular * box.Size) return null;

        // Across the ridge, towards the side that the roof faces.
        var (across, half, halfAlong) = size.X <= size.Y ? (along, size.X / 2, size.Y / 2) : (right, size.Y / 2, size.X / 2);
        if (roof.Shape is not (RoofShape.Hipped or RoofShape.Mansard))
        {
            var turn = roof.Across;
            if (roof.Facing is { } facing)
            {
                var (s, c) = MathF.SinCos(facing * MathF.PI / 180);
                var way = new Vector2(s, -c);
                var side = new Vector2(-across.Y, across.X);
                turn = Math.Abs(Vector2.Dot(side, way)) > Math.Abs(Vector2.Dot(across, way));
                if (Vector2.Dot(turn ? side : across, way) < 0) across = -across;
            }
            else if (roof.Shape == RoofShape.Skillion) return null;   // it could be any side
            if (turn) (across, half, halfAlong) = (new(-across.Y, across.X), halfAlong, half);
        }

        var height = Math.Min(wall, roof.Height ?? Guess());
        if (height < lowest || height < 0.1f) return null;
        var result = new RoofBuilder(roof.Shape, ring, metres, middle, across, half, halfAlong, height, pointed ? TipOf(ring) : null);
        return pointed && result._steps.Length == 0 ? null : result;

        float Guess()
        {
            if (roof.Angle is { } angle && !pointed) return MathF.Tan(angle * MathF.PI / 180) * half * (roof.Shape == RoofShape.Skillion ? 2 : 1);
            var most = wall * (roof.Shape is RoofShape.Dome or RoofShape.Onion ? LargestDomeShare : LargestShare);
            if (roof.Levels is { } levels) return Math.Min(levels * LevelMetres, most);
            var narrow = Math.Min(half, halfAlong);
            return Math.Min(most, roof.Shape switch
            {
                RoofShape.Skillion => half * 0.4f,
                RoofShape.Dome => narrow,
                RoofShape.Onion => narrow * 2,
                RoofShape.Round => half * 0.5f,
                _ => half * UsualSlope,
            });
        }
    }

    RoofBuilder(RoofShape shape, Vector2[] ring, double metres, Vector2 middle, Vector2 across, float half, float halfAlong, float height, Vector2? tip)
    {
        (_ring, _metres, Height) = (ring, metres, height);
        var along = new Vector2(-across.Y, across.X);
        switch (shape)
        {
            case RoofShape.Gabled: Sides(0, half, 0, 1); break;
            case RoofShape.Hipped: Sides(0, half, 0, 1); Ends(0, half, 0, 1); break;
            case RoofShape.HalfHipped: Sides(0, half, 0, 1); Ends(0, half, 0.5f, 1.5f); break;
            case RoofShape.Gambrel: Sides(0, half * 0.4f, 0, 0.65f); Sides(half * 0.4f, half, 0.65f, 1); break;
            case RoofShape.Mansard:
                Sides(0, half * 0.25f, 0, 0.7f); Ends(0, half * 0.25f, 0, 0.7f);
                Sides(half * 0.25f, half, 0.7f, 1); Ends(half * 0.25f, half, 0.7f, 1);
                break;
            case RoofShape.Saltbox: Side(across, half, 0, half * 1.4f, 0, 1); Side(-across, half, 0, half * 0.6f, 0, 1); break;
            case RoofShape.Skillion: Side(across, half, 0, half * 2, 0, 1); break;
            case RoofShape.Round:
                const int parts = 4;
                for (var i = 0; i < parts; i++)
                {
                    var (s0, c0) = MathF.SinCos(i * MathF.PI / 2 / parts);
                    var (s1, c1) = MathF.SinCos((i + 1) * MathF.PI / 2 / parts);
                    Sides(half * (1 - c0), half * (1 - c1), s0, s1);
                }
                break;
            default:
                if (tip is not { } t) break;
                _tip = t;
                _steps = shape switch
                {
                    RoofShape.Dome => [.. Enumerable.Range(0, 6).Select(i => MathF.SinCos(i * MathF.PI / 10)).Select(a => (a.Cos, a.Sin))],
                    RoofShape.Onion => [(1, 0), (1.12f, 0.2f), (1.05f, 0.4f), (0.7f, 0.6f), (0.3f, 0.75f), (0.1f, 0.88f), (0, 1)],
                    _ => [(1, 0), (0, 1)],
                };
                break;
        }

        void Sides(float from, float to, float low, float high) { Side(across, half, from, to, low, high); Side(-across, half, from, to, low, high); }
        void Ends(float from, float to, float low, float high) { Side(along, halfAlong, from, to, low, high); Side(-along, halfAlong, from, to, low, high); }

        // A plane that faces outwards on one side, and rises between two distances in metres from the wall there.
        void Side(Vector2 outwards, float wall, float from, float to, float low, float high)
        {
            var rise = (high - low) / (to - from);
            var slope = -outwards * rise * (float)metres;
            _planes.Add(new(slope, low + rise * (wall - from) - Vector2.Dot(slope, middle)));
        }
    }

    /// <summary>Adds the roof, and the walls below its gables. The place gets a point on the map and a share of the roof's height.</summary>
    public void Add(MeshData mesh, Func<Vector2, float, Vector3> place, uint wall, uint roof)
    {
        for (var s = 0; s + 1 < _steps.Length; s++)
            for (var i = 0; i < _ring.Length; i++)
            {
                Vector2 a = _ring[i] - _tip, b = _ring[(i + 1) % _ring.Length] - _tip;
                var (low, high) = (_steps[s], _steps[s + 1]);
                Vector3 p = Step(a, low), q = Step(b, low), r = Step(b, high), t = Step(a, high);
                if (high.Size > 0.001f) Face(mesh, roof, p, q, r, t);
                else Face(mesh, roof, p, q, r);
            }
        for (var i = 0; i < _planes.Count; i++) AddPlane(mesh, i, place, roof);
        if (_planes.Count > 0)
            for (var i = 0; i < _ring.Length; i++) AddGable(mesh, _ring[i], _ring[(i + 1) % _ring.Length], place, wall);

        Vector3 Step(Vector2 p, (float Size, float Height) step) => place(_tip + p * step.Size, step.Height);
    }

    /// <summary>The part of the roof where one plane is the lowest.</summary>
    void AddPlane(MeshData mesh, int index, Func<Vector2, float, Vector3> place, uint paint)
    {
        var plane = _planes[index];
        List<Vector2> part = [.. _ring];
        for (var j = 0; j < _planes.Count && part.Count > 2; j++)
        {
            if (j == index) continue;
            var other = _planes[j];
            var kept = new List<Vector2>();
            for (var i = 0; i < part.Count; i++)
            {
                Vector2 a = part[i], b = part[(i + 1) % part.Count];
                float above = other.At(a) - plane.At(a), next = other.At(b) - plane.At(b);
                if (above >= 0) kept.Add(a);
                if (above > 0 && next < 0 || above < 0 && next > 0) kept.Add(Vector2.Lerp(a, b, above / (above - next)));
            }
            part = kept;
        }
        if (part.Count < 3) return;
        var tess = new Tess();
        tess.AddContour(part.ConvertAll(p => new ContourVertex { Position = new() { X = p.X, Y = p.Y } }).ToArray());
        tess.Tessellate(WindingRule.NonZero);
        if (tess.Vertices is null) return;
        var rise = plane.Slope * Height / (float)_metres;
        var normal = Vector3.Normalize(new(-rise.X, rise.Y, 1));   // north is up on the map, and Y goes south
        var first = (uint)mesh.Vertices.Count;
        foreach (var v in tess.Vertices)
        {
            var p = new Vector2(v.Position.X, v.Position.Y);
            mesh.Vertices.Add(new(place(p, Math.Clamp(plane.At(p), 0, 1)), normal, default, paint));
        }
        for (var i = 0; i < tess.ElementCount * 3; i++) mesh.Indices.Add(first + (uint)tess.Elements[i]);
    }

    /// <summary>The wall between the lowest edge of the roof and the roof above one side of the building.</summary>
    void AddGable(MeshData mesh, Vector2 a, Vector2 b, Func<Vector2, float, Vector3> place, uint paint)
    {
        var stops = new List<float> { 0, 1 };
        for (var i = 0; i < _planes.Count; i++)
            for (var j = i + 1; j < _planes.Count; j++)
            {
                float from = _planes[i].At(a) - _planes[j].At(a), to = _planes[i].At(b) - _planes[j].At(b);
                if (from * to < 0) stops.Add(from / (from - to));
            }
        stops.Sort();
        const float sliver = 0.01f;
        for (var i = 0; i + 1 < stops.Count; i++)
        {
            if (stops[i + 1] - stops[i] < 1e-4f) continue;
            Vector2 p = Vector2.Lerp(a, b, stops[i]), q = Vector2.Lerp(a, b, stops[i + 1]);
            float left = Lowest(p), right = Lowest(q);
            if (left < sliver && right < sliver) continue;
            if (left < sliver) Face(mesh, paint, place(p, 0), place(q, 0), place(q, right));
            else if (right < sliver) Face(mesh, paint, place(p, 0), place(q, 0), place(p, left));
            else Face(mesh, paint, place(p, 0), place(q, 0), place(q, right), place(p, left));
        }

        float Lowest(Vector2 p) => Math.Clamp(_planes.Min(plane => plane.At(p)), 0, 1);
    }

    /// <summary>A flat piece with three or four corners. Seen from outside, the first two are its lowest ones, in the order of the ring.</summary>
    static void Face(MeshData mesh, uint paint, params Vector3[] corners)
    {
        var normal = Vector3.Cross(corners[2] - corners[0], corners[1] - corners[0]);
        if (normal.LengthSquared() < 1e-8f) return;
        normal = Vector3.Normalize(normal);
        var first = (uint)mesh.Vertices.Count;
        foreach (var p in corners) mesh.Vertices.Add(new(p, normal, default, paint));
        mesh.Indices.AddRange([first, first + 1, first + 2]);
        if (corners.Length == 4) mesh.Indices.AddRange([first, first + 2, first + 3]);
    }

    /// <summary>The middle of a ring. Null when some edge cannot be seen from there.</summary>
    static Vector2? TipOf(Vector2[] ring)
    {
        var sum = Vector2.Zero;
        for (var i = 0; i < ring.Length; i++)
        {
            Vector2 a = ring[i] - ring[0], b = ring[(i + 1) % ring.Length] - ring[0];
            sum += (a + b) * Cross(a, b);
        }
        var tip = ring[0] + sum / (6 * Area(ring));
        if (!float.IsFinite(tip.X + tip.Y)) return null;   // no more than a line
        for (var i = 0; i < ring.Length; i++)
            if (Cross(ring[i] - tip, ring[(i + 1) % ring.Length] - tip) < 0) return null;
        return tip;
    }

    static float Area(Vector2[] ring)
    {
        var sum = 0f;
        for (var i = 1; i < ring.Length - 1; i++) sum += Cross(ring[i] - ring[0], ring[i + 1] - ring[0]);
        return sum / 2;
    }

    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    /// <summary>
    /// The colours of a building with the roof's own from its tags. They do not depend on whether the shape is drawn, so
    /// that nothing changes its colour on the way. A building that is all roof has that colour down to the ground.
    /// </summary>
    public static (uint Wall, uint Foundation, uint Roof) Colors(Roof? roof, string color, float height, int corners, float wall)
    {
        var colors = BuildingColors.For(color, height, corners);
        if (roof is null) return colors;
        var whole = roof.Height >= AllRoof * wall;
        var own = roof.Color.Length > 0 ? roof.Color : roof.Material switch
        {
            "roof_tiles" or "tile" or "tiles" => "#b5533c",
            "slate" => "#5b6068",
            "copper" => "#6fa58e",
            "thatch" => "#a08a5a",
            "metal" or "zinc" => "#8d9499",
            _ => "",
        };
        if (BuildingColors.Parse(own) is null) return whole ? (colors.Wall, colors.Wall, colors.Wall) : colors;
        var paint = BuildingColors.For(own, height, corners).Wall;
        return whole ? (paint, paint, paint) : colors with { Roof = paint };
    }
}
