using System.Numerics;
using LibTessDotNet;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;

namespace SimFeed.Engine.Scene;

/// <summary>A piece of a deck in a tile, for things that drive on it. Places are in the tile, from 0 to 1.</summary>
public readonly record struct DeckPart(Vector2 From, Vector2 To, float FromHeight, float ToHeight, float HalfWidth);

/// <summary>Adds the bridges of a map tile to one scene tile. Each piece belongs to the tile that its middle is in.</summary>
public sealed class BridgeBuilder(MeshData mesh, SceneTile tile, MapArea area, BridgePlan plan)
{
    static readonly uint Concrete = Vertex.Rgb(158, 156, 150), Dark = Vertex.Rgb(126, 125, 121), Earth = Vertex.Rgb(146, 142, 130), Steel = Vertex.Rgb(120, 126, 132);
    /// <summary>In the alpha of a vertex colour: a road with a dashed line in the middle. Its aUv has metres across and along.</summary>
    const uint MarkedRoad = 160;
    /// <summary>Metres between piers, and how far they stay away from the middle of a road below.</summary>
    const float BetweenPiers = 36, FreeRoad = 7;
    /// <summary>The way along which a deck comes from the ground that is drawn to its own height.</summary>
    const float Landing = 30;

    readonly float _metres = (float)area.Tile.GroundSize;
    /// <summary>Close enough to a camera to see railings, and the hangers of a cable.</summary>
    readonly bool _near = tile.Key.Z >= 16;
    /// <summary>Thin things have to be wider far away, or they flicker.</summary>
    readonly float _widen = tile.Key.Z switch { >= 17 => 1, 16 => 1.3f, 15 => 2, _ => 3.5f };
    /// <summary>Just above the ground, which is rougher in large tiles.</summary>
    readonly float _above = 0.1f + (float)(tile.Key.GroundSize / SceneTile.Cells) * 0.004f;

    Vector2 InTile(Vector2 p) => area.ToTile(p / _metres);
    bool Owns(Vector2 p) => area.Owns(p / _metres);
    float Ground(Vector2 p) => InTile(p) is var q ? tile.HeightAt(q.X, q.Y) : 0;

    Vector3 At(Vector2 p, float height)
    {
        var q = InTile(p);
        var (lat, lon) = tile.Key.ToGeo(q.X, q.Y);
        return tile.Frame.LlaToLtp(new(lat, lon, height)).ToVector3();
    }

    public void AddAll()
    {
        for (var i = 0; i < plan.Decks.Count; i++) AddDeck(plan.Decks[i], i);
        foreach (var p in plan.Pylons) AddPylon(p);
        foreach (var c in plan.Cables) AddCable(c);
    }

    /// <summary>The same in parts, for far away. The height says how large something looks, as for a building.</summary>
    public IEnumerable<(float Height, Action Add)> Parts()
    {
        for (var i = 0; i < plan.Decks.Count; i++)
        {
            var (deck, index) = (plan.Decks[i], i);
            yield return (deck.Points.Max(p => p.Height - Ground(p.At)) * (deck.Kind == DeckKind.Path ? 0.4f : 0.7f), () => AddDeck(deck, index));
        }
        foreach (var p in plan.Pylons) yield return (p.Top - Ground(p.At), () => AddPylon(p));
        foreach (var c in plan.Cables) if (!c.IsHanger) yield return (plan.Pylons.Count == 0 ? 30 : plan.Pylons.Max(p => p.Top - p.Deck) * 0.6f, () => AddCable(c));
    }

    /// <summary>Four corners in a row around the quad.</summary>
    void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, uint color, Vector2 ua = default, Vector2 ub = default, Vector2 uc = default, Vector2 ud = default)
    {
        var start = (uint)mesh.Vertices.Count;
        mesh.Vertices.AddRange([new(a, normal, ua, color), new(b, normal, ub, color), new(c, normal, uc, color), new(d, normal, ud, color)]);
        mesh.Indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
    }

    // ---- decks

    public void AddDeck(Deck deck, int index)
    {
        // Where two decks still lie on each other, always the same one is on top.
        var lift = index % 16 * 0.006f + (deck.Kind == DeckKind.Road ? 0.03f : 0);
        var paint = GroundPainter.ColorOf(deck.Kind);
        var road = Vertex.Rgb(paint.Red, paint.Green, paint.Blue);
        if (deck.CenterLine) road = road & 0x00FFFFFF | MarkedRoad << 24;
        var along = 0f;
        for (var i = 0; i + 1 < deck.Points.Length; i++)
        {
            DeckPoint a = deck.Points[i], b = deck.Points[i + 1];
            var length = Vector2.Distance(a.At, b.At);
            along += length;
            Vector2 low = Vector2.Min(InTile(a.At), InTile(b.At)), high = Vector2.Max(InTile(a.At), InTile(b.At));
            var reach = 12 / (float)tile.Key.GroundSize;
            if (low.X > 1 + reach || low.Y > 1 + reach || high.X < -reach || high.Y < -reach) continue;
            tile.Decks.Add(new(InTile(a.At), InTile(b.At), Height(a, a.At), Height(b, b.At), deck.Width / 2 / (float)tile.Key.GroundSize));
            var middle = (a.At + b.At) / 2;
            if (!Owns(middle)) continue;
            // A ramp that is not raised is the road in the picture of the ground.
            if (deck.Solid && deck.Kind != DeckKind.Steps && a.Height - Ground(a.At) < 0.15f && b.Height - Ground(b.At) < 0.15f) continue;
            AddPart(deck, a, b, along - length, along, road, lift);
            if (!deck.Solid && deck.Supported[i]) AddPier(deck, a, b);
        }
    }

    /// <summary>The height of a place on the deck, which meets the ground as this tile draws it.</summary>
    float Height(in DeckPoint d, Vector2 p)
    {
        var ground = Ground(p) + _above;
        var t = Math.Clamp(d.ToGround / Landing, 0, 1);
        return ground + (Math.Max(d.Height, ground) - ground) * t * t * (3 - 2 * t);
    }

    void AddPart(Deck deck, in DeckPoint a, in DeckPoint b, float from, float to, uint road, float lift)
    {
        float half = deck.Width / 2, highA = Height(a, a.At) + lift, highB = Height(b, b.At) + lift;
        var forward = b.At - a.At;
        var up = Vector3.Normalize(new Vector3(0, 0, 1) - new Vector3(forward.X, -forward.Y, 0) * ((highB - highA) / Math.Max(forward.LengthSquared(), 0.01f)));
        // From the left edge to the right one: shoulder, road, shoulder.
        float[] acrossA = [-a.Left, -Math.Min(half, a.Left), Math.Min(half, a.Right), a.Right], acrossB = [-b.Left, -Math.Min(half, b.Left), Math.Min(half, b.Right), b.Right];
        for (var k = 0; k < 3; k++)
        {
            float l0 = acrossA[k], r0 = acrossA[k + 1], l1 = acrossB[k], r1 = acrossB[k + 1];
            if (r0 - l0 < 0.02f && r1 - l1 < 0.02f) continue;
            Quad(At(a.At + a.Side * l0, highA), At(a.At + a.Side * r0, highA), At(b.At + b.Side * r1, highB), At(b.At + b.Side * l1, highB), up, k == 1 ? road : Concrete,
                new(l0, from), new(r0, from), new(r1, to), new(l1, to));
        }

        Side(a.At - a.Side * a.Left, b.At - b.Side * b.Left, -1, a.LeftOpen && b.LeftOpen);
        Side(a.At + a.Side * a.Right, b.At + b.Side * b.Right, 1, a.RightOpen && b.RightOpen);
        if (!deck.Solid)
            Quad(At(a.At - a.Side * a.Left, highA - deck.Thickness), At(a.At + a.Side * a.Right, highA - deck.Thickness), At(b.At + b.Side * b.Right, highB - deck.Thickness), At(b.At - b.Side * b.Left, highB - deck.Thickness), -Vector3.UnitZ, Dark);

        void Side(Vector2 p, Vector2 q, int side, bool open)
        {
            var out2 = Vector2.Normalize(new Vector2(-(q - p).Y, (q - p).X)) * side;
            if (float.IsNaN(out2.X)) return;
            var normal = new Vector3(out2.X, -out2.Y, 0);
            // Railings grow out of the ground with the deck.
            float RailAt(Vector2 at, float high) => !open || !_near || deck.Kind == DeckKind.Rail ? 0 : Math.Clamp(high - Ground(at) - 0.6f, 0, deck.Kind == DeckKind.Road ? 0.9f : 1.1f);
            float railP = RailAt(p, highP()), railQ = RailAt(q, highQ());
            float footP = deck.Solid ? Math.Min(Ground(p) - 1, highA) : highA - deck.Thickness, footQ = deck.Solid ? Math.Min(Ground(q) - 1, highB) : highB - deck.Thickness;
            Quad(At(p, footP), At(q, footQ), At(q, highB + railQ), At(p, highA + railP), normal, deck.Solid ? Earth : Concrete);
            if (railP > 0 || railQ > 0) Quad(At(p, highA), At(q, highB), At(q, highB + railQ), At(p, highA + railP), -normal, Concrete);
            float highP() => highA;
            float highQ() => highB;
        }
    }

    void AddPier(Deck deck, in DeckPoint a, in DeckPoint b)
    {
        // Counted along the compass direction of the bridge, so that decks beside each other have their piers in one row.
        var forward = Vector2.Normalize(b.At - a.At);
        var turn = MathF.Round(MathF.Atan2(forward.Y, forward.X) / (MathF.PI / 8)) * (MathF.PI / 8);
        if (turn <= -MathF.PI / 2 + 0.01f) turn += MathF.PI;
        else if (turn > MathF.PI / 2 + 0.01f) turn -= MathF.PI;
        var row = new Vector2(MathF.Cos(turn), MathF.Sin(turn)) / BetweenPiers;
        float from = Vector2.Dot(a.At, row), to = Vector2.Dot(b.At, row);
        if (MathF.Floor(from) == MathF.Floor(to)) return;
        var t = Math.Clamp((MathF.Max(MathF.Floor(from), MathF.Floor(to)) - from) / (to - from), 0, 1);
        Vector2 at = Vector2.Lerp(a.At, b.At, t), side = Vector2.Normalize(Vector2.Lerp(a.Side, b.Side, t));
        float high = Height(a, a.At) + (Height(b, b.At) - Height(a, a.At)) * t - deck.Thickness, low = Ground(at);
        if (high - low < 1.5f || deck.KeepFree.Any(p => Vector2.Distance(p, at) < FreeRoad)) return;
        float left = a.Left + (b.Left - a.Left) * t, right = a.Right + (b.Right - a.Right) * t;
        var center = at + side * (right - left) / 2;
        var half = (left + right) / 2 * (deck.Kind == DeckKind.Path ? 0.4f : 0.65f);
        if (half < 0.3f) return;
        var thick = deck.Kind == DeckKind.Path ? 0.35f : Math.Clamp((high - low) * 0.05f, 0.7f, 2.5f);
        Box(center, new(side.Y, -side.X), -thick, thick, -half, half, low - 1, high, Concrete);
    }

    /// <summary>An upright block, turned to the direction of the bridge.</summary>
    void Box(Vector2 at, Vector2 along, float back, float front, float left, float right, float low, float high, uint color)
    {
        var side = new Vector2(-along.Y, along.X);
        Vector2[] corners = [at + along * back + side * left, at + along * front + side * left, at + along * front + side * right, at + along * back + side * right];
        Vector2[] normals = [-side, along, side, -along];
        for (var i = 0; i < 4; i++)
        {
            Vector2 p = corners[i], q = corners[(i + 1) % 4];
            Quad(At(p, low), At(q, low), At(q, high), At(p, high), new(normals[i].X, -normals[i].Y, 0), color);
        }
    }

    // ---- towers

    void AddPylon(Pylon p)
    {
        if (!Owns(p.At)) return;
        var foot = Ground(p.At) - 2;
        var (wall, _, _) = BuildingColors.For(p.Color, p.Top - foot, 4);
        if (p.Color.Length == 0) wall = p.IsMassive ? Concrete : Steel;
        var leg = p.IsMassive ? p.Across * 0.15f : Math.Clamp(p.Across * 0.12f, 1.5f, 6);
        // Wide enough for the decks and their cables, which run inside its legs.
        float left = -Math.Max(p.Across / 2, p.DeckLeft + leg * 0.6f), right = Math.Max(p.Across / 2, p.DeckRight + leg * 0.6f), beam = Math.Max(leg, (p.Top - p.Deck) * 0.07f);
        var holes = new List<Vector2[]>();
        if (p.IsMassive)
        {
            // Two high gates with pointed arches.
            var middle = (left + right) / 2;
            foreach (var (l, r) in new[] { (left + leg, middle - leg / 2), (middle + leg / 2, right - leg) })
            {
                float top = p.Deck + (p.Top - p.Deck) * 0.78f, bend = top - (r - l) * 0.95f, half = (r - l) / 2;
                holes.Add([new(l, p.Deck - 3), new(r, p.Deck - 3), new(r, bend), new(r - half * 0.12f, bend + (top - bend) * 0.4f), new(r - half * 0.45f, bend + (top - bend) * 0.75f),
                    new((l + r) / 2, top), new(l + half * 0.45f, bend + (top - bend) * 0.75f), new(l + half * 0.12f, bend + (top - bend) * 0.4f), new(l, bend)]);
            }
        }
        else
        {
            var levels = new List<(float, float)>();
            if (p.Deck - 8 - foot > 12) levels.Add((foot - 1, p.Deck - 8));
            float start = p.Deck - 3, end = p.Top - beam;
            var gates = end - start > 45 ? 2 : 1;
            for (var i = 0; i < gates; i++) levels.Add((start + (end - start + beam) * i / gates, start + (end - start + beam) * (i + 1) / gates - beam));
            foreach (var (low, high) in levels) holes.Add([new(left + leg, low), new(right - leg, low), new(right - leg, high), new(left + leg, high)]);
        }
        Extrude(p, [new(left, foot), new(right, foot), new(right, p.Top), new(left, p.Top)], holes, wall);
    }

    /// <summary>A shape that is seen when looking along the bridge, X across and Y up, as thick as the tower. Holes may go below it.</summary>
    void Extrude(Pylon p, Vector2[] outline, List<Vector2[]> holes, uint color)
    {
        var side = new Vector2(-p.Along.Y, p.Along.X);
        var depth = Math.Max(p.Depth, 2) / 2;
        var bottom = outline[0].Y;
        Vector3 Point(Vector2 q, float along) => At(p.At + p.Along * along + side * q.X, q.Y);
        var tess = new Tess();
        foreach (var ring in holes.Prepend(outline))
        {
            var turn = ReferenceEquals(ring, outline) ? 1 : -1;
            tess.AddContour(Array.ConvertAll(ring, q => new ContourVertex { Position = new() { X = q.X, Y = Math.Max(q.Y, bottom) } }));
            for (var i = 0; i < ring.Length; i++)
            {
                Vector2 a = ring[i], b = ring[(i + 1) % ring.Length], d = Vector2.Normalize(b - a) * turn;
                var normal = new Vector3(side.X * d.Y, -side.Y * d.Y, -d.X);
                Quad(Point(a, -depth), Point(b, -depth), Point(b, depth), Point(a, depth), normal, color);
            }
        }
        tess.Tessellate(WindingRule.EvenOdd);
        foreach (var way in new[] { -1, 1 })
        {
            var first = (uint)mesh.Vertices.Count;
            var normal = new Vector3(p.Along.X, -p.Along.Y, 0) * way;
            foreach (var v in tess.Vertices) mesh.Vertices.Add(new(Point(new(v.Position.X, v.Position.Y), depth * way), normal, default, color));
            for (var i = 0; i < tess.ElementCount * 3; i++) mesh.Indices.Add(first + (uint)tess.Elements[i]);
        }
    }

    // ---- cables

    public void AddCable(Cable cable)
    {
        if (cable.IsHanger && !_near) return;
        var half = (cable.IsHanger ? 0.09f : 0.3f) * _widen;
        for (var i = 0; i + 1 < cable.Points.Length; i++)
        {
            Vector3 a = cable.Points[i], b = cable.Points[i + 1];
            if (!Owns(new((a.X + b.X) / 2, (a.Y + b.Y) / 2))) continue;
            Vector3 from = At(new(a.X, a.Y), a.Z), to = At(new(b.X, b.Y), b.Z);
            var along = Vector3.Normalize(to - from);
            var one = Vector3.Normalize(Vector3.Cross(along, MathF.Abs(along.Z) > 0.9f ? Vector3.UnitX : Vector3.UnitZ));
            var two = Vector3.Cross(along, one);
            foreach (var (n, s) in new[] { (one, two), (two, one), (-one, two), (-two, one) })
                Quad(from + (n - s) * half, to + (n - s) * half, to + (n + s) * half, from + (n + s) * half, n, Steel);
        }
    }
}
