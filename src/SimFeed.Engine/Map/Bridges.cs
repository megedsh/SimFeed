using System.Numerics;

namespace SimFeed.Engine.Map;

public enum DeckKind { Road, Rail, Path, Steps }

/// <summary>
/// A place along a deck. Side points to the right, across the deck. Left and Right are metres from the middle line to the
/// edges, and an edge that is not open touches the next deck. ToGround is the way along the deck to where it meets the ground.
/// </summary>
public readonly record struct DeckPoint(Vector2 At, Vector2 Side, float Height, float Left, float Right, bool LeftOpen, bool RightOpen, float ToGround);

/// <summary>A road, railway or path that is above the ground. A solid one stands on earth, as the ramps up to a bridge do.</summary>
public sealed record Deck(DeckKind Kind, float Width, bool CenterLine, bool Solid, float Thickness, DeckPoint[] Points)
{
    /// <summary>Which parts between two points stand on piers of their own, and do not hang on cables.</summary>
    public required bool[] Supported { get; init; }
    /// <summary>Which parts between two points have arches under them.</summary>
    public required bool[] Arched { get; init; }
    /// <summary>Where piers would stand on a road or on rails.</summary>
    public required IReadOnlyList<Vector2> KeepFree { get; init; }
}

/// <summary>A bridge tower. Along is the direction of the bridge, and the sizes are metres along and across it.</summary>
public sealed record Pylon(Vector2 At, Vector2 Along, float Depth, float Across, float Top, float Deck, float DeckLeft, float DeckRight, string Color)
{
    /// <summary>Of stone, and not of steel.</summary>
    public bool IsMassive => Depth > 9;
}

/// <summary>A block in the water that holds a bridge or its cables. It is bare, and reaches up to the deck.</summary>
public sealed record Anchorage(Vector2[] Ring, float Top);

/// <summary>A cable from one place to another. Its points are close together, so that each tile can draw its own part.</summary>
/// <summary>The radius is for the rib of an arch, which is much thicker than a cable.</summary>
public sealed record Cable(Vector3[] Points, bool IsHanger, float Radius = 0);

/// <summary>Tells the lines and rings of a map tile apart, also after the tile was read again.</summary>
public readonly record struct ShapeId(Vector2 First, Vector2 Second, Vector2 Last, int Count)
{
    public static ShapeId Of(Vector2[] shape) => new(shape[0], shape[Math.Min(1, shape.Length - 1)], shape[^1], shape.Length);
}

/// <summary>
/// All bridges of one map tile, in metres from its north-western corner with Y going south, and heights above the ellipsoid.
/// </summary>
public sealed record BridgePlan(IReadOnlyList<Deck> Decks, IReadOnlyList<Pylon> Pylons, IReadOnlyList<Cable> Cables, IReadOnlySet<ShapeId> Raised, IReadOnlySet<ShapeId> Towers)
{
    public static readonly BridgePlan None = new([], [], [], new HashSet<ShapeId>(), new HashSet<ShapeId>());
    public IReadOnlyList<Anchorage> Anchorages { get; init; } = [];
}

/// <summary>
/// Finds the bridges in the map and gives them a height. The map says which roads are on a bridge, and which one is above
/// the other, but not how high. So a deck starts at the ground at both ends, rises as steeply as its kind allows, and is
/// high enough for what is below it. Roads that lead to a bridge without a junction rise with it.
/// </summary>
public sealed class Bridges
{
    /// <summary>Metres between two points along a deck.</summary>
    const float Step = 12;
    /// <summary>Coordinates in the map are half a metre apart, and the same place can differ by one step between two tiles.</summary>
    const float Same = 1.1f;
    const float LongestRamp = 260, LongestGap = 300, LongestPathRamp = 40, LongestCrossing = 60;
    /// <summary>How fast a deck comes down again after something that it has to be above.</summary>
    const float Gentle = 0.008f;
    /// <summary>Lower than this, a bridge looks like any other road.</summary>
    const float LowestDeck = 0.8f;
    const float LowestPylon = 30, LargestPylon = 1800, DeepestPylon = 32;

    sealed class Node(Vector2 at)
    {
        public readonly Vector2 At = at;
        public readonly List<(int To, float Length, float Slope, bool Beside)> Links = [];
        public float Ground, Height, ToGround = float.MaxValue;
        /// <summary>How high the deck should be, and how high it has to be, also when the roads to it have to rise for that.</summary>
        public float Need = float.MinValue, MustBe = float.MinValue;
        /// <summary>How far above the ground a bridge can get here from its own ends.</summary>
        public float Reachable = float.MaxValue;
        /// <summary>Where the deck has to be at the height of the ground, or of the abutment that it lies on.</summary>
        public bool Pinned, AtPylon;
        public float PinnedAbove;
        /// <summary>Where a road leaves the bridge.</summary>
        public bool IsEnd;
        public bool OverWater;
        public int Part = -1;
    }

    sealed class Line(MapFeature feature, Vector2[] source, bool own, bool bridge)
    {
        public readonly MapFeature Feature = feature;
        public readonly Vector2[] Source = source;
        public readonly bool Own = own, Bridge = bridge;
        public readonly DeckKind Kind = KindOf(feature);
        public readonly float Width = Math.Max(GroundPainter.RoadWidth(feature), KindOf(feature) == DeckKind.Path ? 2.5f : 3.4f);
        public readonly double Layer = feature.Number("layer");
        public List<int> Nodes = [];
        public readonly List<Vector2> Below = [];
    }

    readonly record struct Road(MapFeature Feature, Vector2[] Source, Vector2[] Points, bool Own);

    readonly List<Node> _nodes = [];
    readonly Dictionary<(int, int), List<int>> _nodeSquares = [];
    readonly List<Line> _lines = [];
    readonly List<(Vector2 From, Vector2 To, DeckKind Kind)> _ground = [];
    readonly List<Vector2[]> _water = [];
    readonly List<(Vector2[] Source, Vector2[] Ring, Box Box, float Height, string Color)> _buildings = [];
    readonly float _size;

    static DeckKind KindOf(MapFeature f) => f.Text("subclass") == "steps" ? DeckKind.Steps
        : f.Text("class") switch { "rail" or "transit" => DeckKind.Rail, "path" or "track" => DeckKind.Path, _ => DeckKind.Road };

    static bool IsDeck(MapFeature f) => f.Kind == GeometryKind.Line && (GroundPainter.RoadWidth(f) > 0 || f.Text("class") == "transit");

    static float SlopeOf(DeckKind kind, MapFeature f) => kind switch
    {
        DeckKind.Rail => 0.03f, DeckKind.Path => 0.09f, DeckKind.Steps => 0.7f,
        _ => f.Flag("ramp") ? 0.07f : 0.055f,
    };

    /// <summary>Whether a tile has any bridge, which most have not.</summary>
    public static bool HasBridges(Dictionary<string, List<MapFeature>> map) =>
        map.TryGetValue("transportation", out var roads) && roads.Any(f => f.Text("brunnel") == "bridge" && IsDeck(f));

    /// <summary>In which directions bridges go on in the next map tile.</summary>
    public static IEnumerable<(int X, int Y)> Leaving(Dictionary<string, List<MapFeature>> map)
    {
        var sides = new HashSet<(int, int)>();
        foreach (var f in map.GetValueOrDefault("transportation", []))
            if (f.Text("brunnel") == "bridge" && IsDeck(f))
                foreach (var part in f.Parts)
                    foreach (var p in part)
                    {
                        int x = p.X <= 0 ? -1 : p.X >= 1 ? 1 : 0, y = p.Y <= 0 ? -1 : p.Y >= 1 ? 1 : 0;
                        if (x != 0) sides.Add((x, 0));
                        if (y != 0) sides.Add((0, y));
                    }
        return sides;
    }

    /// <summary>The first one is the tile itself, and the others are its neighbours.</summary>
    public Bridges(IReadOnlyList<(Dictionary<string, List<MapFeature>> Map, int X, int Y)> tiles, double tileMetres)
    {
        _size = (float)tileMetres;
        var roads = new List<Road>();
        foreach (var (map, x, y) in tiles)
        {
            var shift = new Vector2(x, y);
            foreach (var f in map.GetValueOrDefault("transportation", []))
            {
                if (!IsDeck(f) || f.Text("brunnel") == "tunnel") continue;
                foreach (var part in f.Parts)
                    foreach (var piece in Clip(part))
                        roads.Add(new(f, part, Array.ConvertAll(piece, p => (p + shift) * _size), x == 0 && y == 0));
            }
            foreach (var f in map.GetValueOrDefault("water", []))
                if (f.Kind == GeometryKind.Polygon && f.Text("brunnel") != "tunnel")
                    _water.AddRange(f.Parts.Select(ring => Array.ConvertAll(ring, p => (p + shift) * _size)));
            foreach (var b in map.GetValueOrDefault("building", []))
                if (b.Kind == GeometryKind.Polygon && !b.Flag("hide_3d") && b.Number("render_min_height") <= 0)
                    foreach (var ring in b.Parts)
                        if (ring.Length >= 3 && Array.ConvertAll(ring, p => (p + shift) * _size) is var moved)
                            _buildings.Add((ring, moved, Box.Of(moved), (float)b.Number("render_height", 5), b.Text("colour")));
        }
        var low = new Vector2(tiles.Min(t => t.X), tiles.Min(t => t.Y)) * _size;
        var high = new Vector2(tiles.Max(t => t.X) + 1, tiles.Max(t => t.Y) + 1) * _size;
        Connect(roads, p => p.X < low.X + 2 || p.Y < low.Y + 2 || p.X > high.X - 2 || p.Y > high.Y - 2);
        foreach (var r in roads)
            if (r.Feature.Text("brunnel") != "bridge" && KindOf(r.Feature) != DeckKind.Steps)
                for (var i = 1; i < r.Points.Length; i++) _ground.Add((r.Points[i - 1], r.Points[i], KindOf(r.Feature)));
    }

    /// <summary>The pieces of a line inside its tile. Tiles overlap a little.</summary>
    static IEnumerable<Vector2[]> Clip(Vector2[] line)
    {
        var piece = new List<Vector2>();
        for (var i = 1; i < line.Length; i++)
        {
            Vector2 a = line[i - 1], d = line[i] - a;
            float from = 0, to = 1;
            foreach (var (start, way) in new[] { (a.X, d.X), (a.Y, d.Y) })
                if (way == 0) { if (start is < 0 or > 1) to = -1; }
                else
                {
                    float s = -start / way, e = (1 - start) / way;
                    (from, to) = (Math.Max(from, Math.Min(s, e)), Math.Min(to, Math.Max(s, e)));
                }
            if (from >= to) continue;
            if (from > 0 || piece.Count == 0)
            {
                if (piece.Count > 1) yield return [.. piece];
                piece.Clear();
                piece.Add(a + d * from);
            }
            piece.Add(a + d * to);
        }
        if (piece.Count > 1) yield return [.. piece];
    }

    // ---- which roads are raised, and how they are connected

    static (int, int) Square(Vector2 p, float size) => ((int)MathF.Floor(p.X / size), (int)MathF.Floor(p.Y / size));

    static IEnumerable<(int, int)> Around((int X, int Y) square)
    {
        for (var y = -1; y <= 1; y++) for (var x = -1; x <= 1; x++) yield return (square.X + x, square.Y + y);
    }

    /// <summary>The node at a place. Only ends of lines share one, because the lines of two bridges can also cross.</summary>
    int NodeAt(Vector2 p, bool shared)
    {
        if (shared && SharedNode(p) is { } known) return known;
        _nodes.Add(new(p));
        if (shared)
        {
            var square = Square(p, Same);
            if (!_nodeSquares.TryGetValue(square, out var list)) _nodeSquares[square] = list = [];
            list.Add(_nodes.Count - 1);
        }
        return _nodes.Count - 1;
    }

    /// <summary>The end of another line at a place.</summary>
    int? SharedNode(Vector2 p)
    {
        foreach (var s in Around(Square(p, Same)))
            foreach (var n in _nodeSquares.GetValueOrDefault(s, []))
                if (Vector2.Distance(_nodes[n].At, p) < Same) return n;
        return null;
    }

    void Add(Road road, Vector2[] points, bool bridge)
    {
        if (points.Length < 2) return;
        // An end moves to where another line ends. After that, the point next to it can be at the same place.
        points = [SharedNode(points[0]) is { } first ? _nodes[first].At : points[0], .. points[1..^1], SharedNode(points[^1]) is { } last ? _nodes[last].At : points[^1]];
        // OpenStreetMap also has lines with the same place twice. There is no direction between such points.
        points = [.. points.Where((p, i) => i == 0 || Vector2.Distance(p, points[i - 1]) > 0.01f)];
        if (points.Length < 2) return;
        var line = new Line(road.Feature, road.Source, road.Own, bridge);
        line.Nodes.Add(NodeAt(points[0], true));
        var slope = SlopeOf(line.Kind, road.Feature);
        for (var i = 1; i < points.Length; i++)
        {
            Vector2 a = points[i - 1], b = points[i];
            var count = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / Step));
            for (var k = 1; k <= count; k++)
            {
                var next = NodeAt(Vector2.Lerp(a, b, (float)k / count), i == points.Length - 1 && k == count);
                var previous = line.Nodes[^1];
                if (next == previous) continue;
                Link(previous, next, Vector2.Distance(_nodes[previous].At, _nodes[next].At), slope);
                line.Nodes.Add(next);
            }
        }
        if (line.Nodes.Count > 1) _lines.Add(line);
    }

    void Link(int a, int b, float length, float slope, bool beside = false)
    {
        _nodes[a].Links.Add((b, length, slope, beside));
        _nodes[b].Links.Add((a, length, slope, beside));
    }

    void Connect(List<Road> roads, Func<Vector2, bool> atBorder)
    {
        // Every point of every road on the ground, to see where they meet.
        var points = new Dictionary<(int, int), List<(int Road, int Index)>>();
        for (var r = 0; r < roads.Count; r++)
        {
            if (roads[r].Feature.Text("brunnel") == "bridge") Add(roads[r], roads[r].Points, true);
            else
                for (var i = 0; i < roads[r].Points.Length; i++)
                {
                    var square = Square(roads[r].Points[i], Same);
                    if (!points.TryGetValue(square, out var list)) points[square] = list = [];
                    list.Add((r, i));
                }
        }
        var bridges = _lines.Count;
        var ends = new Dictionary<int, List<Line>>();
        foreach (var line in _lines)
            foreach (var n in new[] { line.Nodes[0], line.Nodes[^1] })
            {
                if (!ends.TryGetValue(n, out var list)) ends[n] = list = [];
                list.Add(line);
            }

        var used = new HashSet<(int, int)>();
        foreach (var (n, lines) in ends)
        {
            var at = _nodes[n].At;
            var here = Meeting(at);
            var road = lines.Any(l => l.Kind is DeckKind.Road or DeckKind.Rail);
            _nodes[n].IsEnd = here.Count > 0 || lines.Count == 1 && !atBorder(at);
            var leading = here.Where(m => KindOf(roads[m.Road].Feature) is var k && (road ? k is DeckKind.Road or DeckKind.Rail : k != DeckKind.Steps)).ToList();
            foreach (var m in here)
                if (KindOf(roads[m.Road].Feature) == DeckKind.Steps && m.Index is var i && (i == 0 || i == roads[m.Road].Points.Length - 1) && used.Add((m.Road, 0)))
                {
                    var steps = roads[m.Road].Points;
                    Add(roads[m.Road], steps, false);
                    var foot = NodeAt(steps[i == 0 ? ^1 : 0], true);
                    if (!ends.ContainsKey(foot)) _nodes[foot].Pinned = true;
                }
            if (leading.Count == 1 && Ramp(leading[0], at) is { } end)
            {
                if (!ends.ContainsKey(end)) _nodes[end].Pinned = !atBorder(_nodes[end].At);
                continue;
            }
            // A bridge that ends without a road also ends at the ground. One that leaves the known tiles goes on, and one that
            // ends on another bridge is a part of that.
            _nodes[n].Pinned = leading.Count > 0 || lines.Count == 1 && !atBorder(at) && here.Count == 0 && !OnBridge(at, lines[0]);
        }

        bool OnBridge(Vector2 p, Line own) => _lines.Take(bridges).Any(l => l != own && Enumerable.Range(1, l.Nodes.Count - 1).Any(i => DistanceTo(p, _nodes[l.Nodes[i - 1]].At, _nodes[l.Nodes[i]].At) < l.Width / 2 + 8));

        List<(int Road, int Index)> Meeting(Vector2 p) => [.. Around(Square(p, Same)).SelectMany(s => points.GetValueOrDefault(s, []))
            .Where(m => Vector2.Distance(roads[m.Road].Points[m.Index], p) < Same).DistinctBy(m => m.Road)];

        // Follows a road from the end of a bridge to the first junction, or to the next bridge. Null when it starts at a junction.
        int? Ramp((int Road, int Index) start, Vector2 from)
        {
            var (r, i) = start;
            var isPath = KindOf(roads[r].Feature) is DeckKind.Path or DeckKind.Steps;
            var longest = isPath ? LongestPathRamp : LongestGap;
            var length = 0f;
            var way = new List<Vector2> { from };
            var pieces = new List<(int Road, Vector2[] Points)>();
            while (true)
            {
                var line = roads[r].Points;
                if (i != 0 && i != line.Length - 1) return Finish(way[^1]);
                var forward = i == 0;
                for (i += forward ? 1 : -1; i >= 0 && i < line.Length; i += forward ? 1 : -1)
                {
                    var rest = longest - length;
                    var piece = Vector2.Distance(way[^1], line[i]);
                    if (piece > rest) return Shorten();
                    length += piece;
                    way.Add(line[i]);
                    if (ends.Keys.Any(n => Vector2.Distance(_nodes[n].At, line[i]) < Same)) return Finish(line[i]);
                    var others = Meeting(line[i]).Where(m => m.Road != r && KindOf(roads[m.Road].Feature) is DeckKind.Road or DeckKind.Rail).ToList();
                    if (others.Count == 0) continue;
                    var last = i == 0 || i == line.Length - 1;
                    if (!last || others.Count > 1) return Shorten();
                    pieces.Add((r, [.. way]));
                    (r, i) = others[0];
                    way = [line[forward ? ^1 : 0]];
                    goto next;
                }
                return Shorten();
                next: ;
            }

            // Only a road between two bridges is raised over a long way.
            int? Shorten()
            {
                pieces.Add((r, [.. way]));
                var left = isPath ? LongestPathRamp : LongestRamp;
                for (var k = 0; k < pieces.Count; k++)
                {
                    var p = pieces[k].Points;
                    for (var j = 1; j < p.Length; j++)
                    {
                        var d = Vector2.Distance(p[j - 1], p[j]);
                        if (d < left) { left -= d; continue; }
                        pieces[k] = (pieces[k].Road, [.. p[..j], Vector2.Lerp(p[j - 1], p[j], left / d)]);
                        pieces.RemoveRange(k + 1, pieces.Count - k - 1);
                        return Commit();
                    }
                }
                return Commit();
            }

            int? Finish(Vector2 _)
            {
                pieces.Add((r, [.. way]));
                return Commit();
            }

            int? Commit()
            {
                pieces.RemoveAll(p => p.Points.Length < 2);
                if (pieces.Count == 0) return null;
                var end = pieces[^1].Points[^1];
                // The road between two bridges is found from both of them.
                if (used.Add(Square(from, Same)) && used.Add(Square(end, Same)))
                    foreach (var (road, p) in pieces) Add(roads[road], p, false);
                return NodeAt(end, true);
            }
        }
    }

    /// <summary>Where the height of the ground is needed.</summary>
    public IEnumerable<Vector2> Places => _nodes.Select(n => n.At);

    // ---- heights

    /// <summary>
    /// The structure says what is known from OpenStreetMap about a bridge at a place, such as "arch". The borders are places
    /// from 0 to 1 on the edges of the first tile, where the decks meet those of the next tile, and their heights.
    /// </summary>
    public BridgePlan Solve(Func<Vector2, float> ground, Func<Vector2, string>? structure = null, IEnumerable<(Vector2 At, float Height)>? borders = null)
    {
        if (_lines.Count == 0) return BridgePlan.None;
        var (samples, pylons) = FindHeights(ground);
        MeetBorders(borders ?? []);
        return Describe(samples, pylons, structure);
    }

    /// <summary>
    /// The heights on the edges of the first tile, before it meets its neighbours, at places from 0 to 1. The neighbours
    /// know other towers and crossings, so theirs differ.
    /// </summary>
    public IReadOnlyList<(Vector2 At, float Height)> HeightsAtEdges(Func<Vector2, float> ground)
    {
        if (_lines.Count == 0) return [];
        FindHeights(ground);
        return [.. _nodes.Where(n => Outside(n.At) is > -0.01f and < 0.01f).Select(n => (n.At / _size, n.Height))];

        float Outside(Vector2 p) => Math.Max(Math.Max(-p.X, p.X - _size), Math.Max(-p.Y, p.Y - _size));
    }

    /// <summary>Raises or lowers the decks near a border, so that they go on in the next tile without a step.</summary>
    void MeetBorders(IEnumerable<(Vector2 At, float Height)> borders)
    {
        var moves = new Dictionary<int, float>();
        foreach (var (at, height) in borders)
        {
            var p = at * _size;
            var near = Around(Square(p, Same)).SelectMany(s => _nodeSquares.GetValueOrDefault(s, [])).Where(n => Vector2.Distance(_nodes[n].At, p) < Same).ToList();
            if (near.Count == 0) continue;
            var node = near.MinBy(n => Vector2.DistanceSquared(_nodes[n].At, p));
            // The higher one of the two sides knows what the bridge has to be above.
            moves[node] = Math.Max(moves.GetValueOrDefault(node, _nodes[node].Height), height);
        }
        foreach (var n in moves.Keys) moves[n] -= _nodes[n].Height;
        var sums = new float[_nodes.Count];
        var weights = new float[_nodes.Count];
        foreach (var (start, move) in moves)
        {
            if (Math.Abs(move) < 0.02f) continue;
            // At most a few percent steeper than before. The ends of the bridge stay at the ground.
            var reach = Math.Clamp(Math.Abs(move) * 40, 100, 1000);
            foreach (var (n, far) in Walk([(start, 0)], (length, _) => length, reach, beside: true))
            {
                var left = 1 - far / reach;
                var w = 1 / (far * far + 0.01f);
                sums[n] += w * move * left * left * (3 - 2 * left) * (_nodes[n].Pinned ? 0 : Math.Min(1, _nodes[n].ToGround / (far + 0.01f)));
                weights[n] += w;
            }
        }
        for (var i = 0; i < sums.Length; i++)
        {
            var n = _nodes[i];
            if (moves.TryGetValue(i, out var exactly)) n.Height += exactly;
            else if (weights[i] > 0) n.Height = Math.Max(n.Height + sums[i] / weights[i], Math.Min(n.Height, n.Ground + (n.OverWater ? 1 : 0)));
        }
    }

    (Samples Samples, List<(Pylon Pylon, Vector2[] Ring, float Foot)> Pylons) FindHeights(Func<Vector2, float> ground)
    {
        var boxes = _water.Select(Box.Of).ToList();
        foreach (var n in _nodes)
        {
            n.Ground = ground(n.At);
            for (var i = 0; i < _water.Count; i++)
                if (boxes[i].Contains(n.At) && Contains(_water[i], n.At)) n.OverWater = !n.OverWater;   // islands are rings too
        }
        var pylons = FindPylons();
        if (pylons.Count > 0) Abutments();
        Needs(pylons);
        var samples = new Samples(_lines, _nodes);
        foreach (var line in _lines) TieToNeighbours(line, samples);
        Parts();
        var under = Crossings(samples);
        Pins(out var level);
        // What is above another bridge needs the height of that one first.
        for (var round = 0; round < 3; round++)
        {
            Settle(level);
            foreach (var (high, low, clearance) in under)
                _nodes[high].Need = Math.Max(_nodes[high].Need, _nodes[low].Height + clearance);
        }
        Settle(level);
        Smooth();
        return (samples, pylons);
    }

    /// <summary>Points of all lines, sorted into squares.</summary>
    sealed class Samples
    {
        const float Size = 24;
        readonly Dictionary<(int, int), List<(Line Line, int Index)>> _squares = [];
        readonly List<Node> _nodes;

        public Samples(List<Line> lines, List<Node> nodes)
        {
            _nodes = nodes;
            foreach (var line in lines)
                for (var i = 0; i < line.Nodes.Count; i++)
                {
                    var square = Square(nodes[line.Nodes[i]].At, Size);
                    if (!_squares.TryGetValue(square, out var list)) _squares[square] = list = [];
                    list.Add((line, i));
                }
        }

        public IEnumerable<(Line Line, int Index)> Near(Vector2 p) => Around(Square(p, Size)).SelectMany(s => _squares.GetValueOrDefault(s, []));

        /// <summary>
        /// Where the lines beside a place pass it: how far to the right, how high, and which point is the closest. Only those
        /// that go the same way.
        /// </summary>
        public IEnumerable<(Line Line, int Node, float Right, float Height)> Beside(Line line, Vector2 at, Vector2 side)
        {
            var along = new Vector2(side.Y, -side.X);
            foreach (var (other, i) in Near(at))
            {
                if (other == line || i + 1 >= other.Nodes.Count) continue;
                Node a = _nodes[other.Nodes[i]], b = _nodes[other.Nodes[i + 1]];
                float from = Vector2.Dot(a.At - at, along), to = Vector2.Dot(b.At - at, along);
                if (Math.Min(from, to) > 0.01f || Math.Max(from, to) < -0.01f || Math.Abs(to - from) < 0.85f * Vector2.Distance(a.At, b.At)) continue;
                var t = Math.Clamp(-from / (to - from), 0, 1);
                var right = Vector2.Dot(Vector2.Lerp(a.At, b.At, t) - at, side);
                yield return (other, t < 0.5f ? other.Nodes[i] : other.Nodes[i + 1], right, a.Height + (b.Height - a.Height) * t);
            }
        }
    }

    Vector2 SideOf(Line line, int i)
    {
        Vector2 before = _nodes[line.Nodes[Math.Max(i - 1, 0)]].At, after = _nodes[line.Nodes[Math.Min(i + 1, line.Nodes.Count - 1)]].At;
        // A line can go to a point and straight back.
        if (Vector2.Distance(before, after) < 0.01f) after = _nodes[line.Nodes[i]].At;
        var along = before == after ? Vector2.UnitX : Vector2.Normalize(after - before);
        return new(-along.Y, along.X);
    }

    /// <summary>Decks beside each other on one bridge are equally high.</summary>
    void TieToNeighbours(Line line, Samples samples)
    {
        if (!line.Bridge) return;
        for (var i = 0; i < line.Nodes.Count; i++)
        {
            var n = line.Nodes[i];
            var beside = samples.Beside(line, _nodes[n].At, SideOf(line, i)).ToList();
            // A path often has a layer of its own, but is as high as the road beside it.
            var besidePath = beside.Any(b => b.Line.Layer == line.Layer && b.Line.Kind != DeckKind.Path) ? null
                : beside.Where(b => b.Line.Kind == DeckKind.Road && Math.Abs(b.Right) > (line.Width + b.Line.Width) / 2 - 1).OrderBy(b => Math.Abs(b.Right)).FirstOrDefault().Line;
            foreach (var (other, node, right, _) in beside)
            {
                if (!other.Bridge || node == n || Math.Abs(right) > (line.Width + other.Width) / 2 + 5) continue;
                if (other.Layer == line.Layer) Link(n, node, 0.5f, 0.05f, true);
                // The path follows the road, but the road does not rise where the path crosses it.
                else if (line.Kind == DeckKind.Path && other == besidePath) _nodes[node].Links.Add((n, 0.5f, 0.05f, true));
            }
        }
    }

    /// <summary>
    /// A road between two bridges that lies on a building lies on the end of a bridge. Only for large bridges, because in
    /// towns roads also go through buildings.
    /// </summary>
    void Abutments()
    {
        var low = _buildings.Where(b => b.Height < LowestPylon).ToList();
        foreach (var line in _lines.Where(l => !l.Bridge && l.Kind != DeckKind.Steps))
        {
            var box = Box.Of([.. line.Nodes.Select(i => _nodes[i].At)]);
            foreach (var b in low.Where(b => Meet(b.Box, box)))
                foreach (var n in line.Nodes.Select(i => _nodes[i]))
                    if (b.Box.Contains(n.At) && Contains(b.Ring, n.At)) (n.Pinned, n.PinnedAbove) = (true, b.Height + 0.3f);
        }
    }

    void Needs(List<(Pylon Pylon, Vector2[] Ring, float Foot)> pylons)
    {
        // A short bridge over a stream does not need a ramp: it rises only as much as it can by itself.
        foreach (var (n, rise) in Walk(Enumerable.Range(0, _nodes.Count).Where(i => _nodes[i].IsEnd).Select(i => (i, 0.3f)), (length, slope) => length * slope)) _nodes[n].Reachable = rise;
        foreach (var line in _lines.Where(l => l.Bridge))
            for (int i = 0, start = 0; i < line.Nodes.Count; i++)
            {
                var n = _nodes[line.Nodes[i]];
                n.Need = Math.Max(n.Need, n.Ground + Math.Min(line.Kind == DeckKind.Path ? 3.5f : 5.5f, n.Reachable));
                if (!n.OverWater) start = i + 1;
                else if (i == line.Nodes.Count - 1 || !_nodes[line.Nodes[i + 1]].OverWater)
                    // Ships need more room on wide water.
                    for (var k = start; k <= i; k++)
                        _nodes[line.Nodes[k]].Need = Math.Max(_nodes[line.Nodes[k]].Need, n.Ground + Math.Min(Math.Min(5 + (i - start) * Step * 0.02f, 15), _nodes[line.Nodes[k]].Reachable));
            }
        foreach (var (pylon, _, foot) in pylons)
        {
            var need = NeedAt(pylon, foot);
            // Between two towers the deck is a little higher than at them.
            foreach (var (other, _, otherFoot) in pylons)
                if (Vector2.Distance(pylon.At, other.At) is > 60 and < 2500 and var span && Vector2.Dot(other.At - pylon.At, pylon.Along) > 0.985f * span)
                    foreach (var n in _nodes)
                        if (DistanceTo(n.At, pylon.At, other.At) < pylon.Across / 2 + 3 && Vector2.Distance(n.At, pylon.At) / span is < 1 and var t)
                            n.Need = Math.Max(n.Need, need + (NeedAt(other, otherFoot) - need) * t + span * 0.04f * t * (1 - t));
            foreach (var n in _nodes)
                if (Vector2.Distance(n.At, pylon.At) < Math.Max(pylon.Across, Step * 1.5f)) (n.Need, n.AtPylon) = (Math.Max(n.Need, need), true);
        }

        static float NeedAt(Pylon p, float foot) => foot + Math.Min((p.Top - foot) * 0.42f, 70);
    }

    /// <summary>What passes below: roads and railways, and bridges of a lower layer. The latter are returned.</summary>
    List<(int High, int Low, float Clearance)> Crossings(Samples samples)
    {
        const float size = 60;
        var result = new List<(int, int, float)>();
        var squares = new Dictionary<(int, int), List<int>>();
        for (var i = 0; i < _ground.Count; i++)
        {
            var (a, b, _) = _ground[i];
            var (low, high) = (Square(Vector2.Min(a, b), size), Square(Vector2.Max(a, b), size));
            for (var y = low.Item2; y <= high.Item2; y++)
                for (var x = low.Item1; x <= high.Item1; x++)
                {
                    if (!squares.TryGetValue((x, y), out var list)) squares[(x, y)] = list = [];
                    list.Add(i);
                }
        }
        foreach (var line in _lines.Where(l => l.Bridge))
            for (var i = 0; i + 1 < line.Nodes.Count; i++)
            {
                Node a = _nodes[line.Nodes[i]], b = _nodes[line.Nodes[i + 1]];
                foreach (var g in Around(Square((a.At + b.At) / 2, size)).SelectMany(s => squares.GetValueOrDefault(s, [])).Distinct())
                {
                    var (from, to, kind) = _ground[g];
                    if (Cross(a.At, b.At, from, to) is not { } at) continue;
                    line.Below.Add(at);
                    var clearance = kind switch { DeckKind.Rail => 7.5f, DeckKind.Path => 4, _ => 6.5f };
                    foreach (var n in new[] { a, b })
                        // Paths along a river go under its bridges without ramps for the road above.
                        if (kind == DeckKind.Path) n.Need = Math.Max(n.Need, n.Ground + Math.Min(clearance, n.Reachable));
                        else n.Need = n.MustBe = Math.Max(n.Need, n.Ground + clearance);
                }
                foreach (var (other, k) in samples.Near((a.At + b.At) / 2))
                {
                    if (other.Layer >= line.Layer || !other.Bridge || k + 1 >= other.Nodes.Count) continue;
                    Node c = _nodes[other.Nodes[k]], d = _nodes[other.Nodes[k + 1]];
                    var crosses = Cross(a.At, b.At, c.At, d.At);
                    if (crosses is { } at) line.Below.Add(at);
                    // One above the other along the whole bridge.
                    else if (line.Kind == DeckKind.Path || other.Kind == DeckKind.Path || !(Vector2.Distance(a.At, c.At) < Step && DistanceTo(a.At, c.At, d.At) < (line.Width + other.Width) / 2 - 1)) continue;
                    foreach (var up in new[] { line.Nodes[i], line.Nodes[i + 1] }) result.Add((up, other.Nodes[k], 6));
                }
            }
        return result;
    }

    static float DistanceTo(Vector2 p, Vector2 a, Vector2 b)
    {
        var d = b - a;
        return Vector2.Distance(p, a + d * Math.Clamp(Vector2.Dot(p - a, d) / Math.Max(d.LengthSquared(), 1e-6f), 0, 1));
    }

    /// <summary>Where two lines cross. Null when they only meet at an end.</summary>
    static Vector2? Cross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        Vector2 r = b - a, s = d - c;
        var across = r.X * s.Y - r.Y * s.X;
        if (Math.Abs(across) < 0.1f * r.Length() * s.Length()) return null;
        var t = ((c.X - a.X) * s.Y - (c.Y - a.Y) * s.X) / across;
        var u = ((c.X - a.X) * r.Y - (c.Y - a.Y) * r.X) / across;
        if (t is < 0 or > 1 || u is < 0 or > 1) return null;
        var at = a + r * t;
        return new[] { c, d }.Any(p => Vector2.Distance(p, at) < Same) && new[] { a, b }.Any(p => Vector2.Distance(p, at) < Same) ? null : at;
    }

    void Parts()
    {
        var count = 0;
        var open = new Stack<int>();
        for (var i = 0; i < _nodes.Count; i++)
        {
            if (_nodes[i].Part >= 0) continue;
            _nodes[i].Part = count++;
            open.Push(i);
            while (open.TryPop(out var n))
                foreach (var (to, _, _, _) in _nodes[n].Links)
                    if (_nodes[to].Part < 0)
                    {
                        _nodes[to].Part = _nodes[n].Part;
                        open.Push(to);
                    }
        }
    }

    /// <summary>The height between all places where a deck has to be at the ground, the closer ones counting more.</summary>
    void Pins(out float[] level)
    {
        level = new float[_nodes.Count];
        var weights = new double[_nodes.Count];
        var sums = new double[_nodes.Count];
        // Pins side by side say the same thing, and each one costs a walk over the whole bridge.
        var pins = Enumerable.Range(0, _nodes.Count).Where(i => _nodes[i].Pinned).GroupBy(i => (_nodes[i].Part, Square(_nodes[i].At, 15), _nodes[i].PinnedAbove)).ToList();
        foreach (var group in pins)
        {
            var height = group.Average(i => _nodes[i].Ground + _nodes[i].PinnedAbove);
            foreach (var (n, distance) in Walk(group.Select(i => (i, 0f)), (length, _) => length, 4000))
            {
                var w = 1 / Math.Max((double)distance * distance, 1);
                weights[n] += w;
                sums[n] += w * height;
                if (_nodes[group.First()].PinnedAbove == 0) _nodes[n].ToGround = Math.Min(_nodes[n].ToGround, distance);
            }
        }
        for (var i = 0; i < level.Length; i++)
            level[i] = _nodes[i].Pinned ? _nodes[i].Ground + _nodes[i].PinnedAbove : weights[i] > 0 ? (float)(sums[i] / weights[i]) : float.MinValue;
    }

    /// <summary>The lowest sum of costs to each node that is reached, nearest first. Only along the decks, or also across to those beside them.</summary>
    IEnumerable<(int Node, float Cost)> Walk(IEnumerable<(int Node, float Cost)> starts, Func<float, float, float> cost, float limit = float.MaxValue, bool beside = false)
    {
        var queue = new PriorityQueue<int, float>();
        foreach (var (n, c) in starts) queue.Enqueue(n, c);
        var done = new bool[_nodes.Count];
        while (queue.TryDequeue(out var n, out var so))
        {
            if (so > limit) yield break;
            if (done[n]) continue;
            done[n] = true;
            yield return (n, so);
            foreach (var (to, length, slope, isBeside) in _nodes[n].Links)
                if (!done[to] && (beside || !isBeside)) queue.Enqueue(to, so + cost(length, slope));
        }
    }

    void Settle(float[] level)
    {
        var highest = new float[_nodes.Count];
        Array.Fill(highest, float.MaxValue);
        Rise();
        // Large bridges are steeper than usual when their ends are too close to get as high as their towers show.
        var steeper = Indexes(i => _nodes[i].AtPylon && highest[i] < _nodes[i].Need && highest[i] > _nodes[i].Ground + 1)
            .Select(i => (_nodes[i].Need - _nodes[i].Ground) / (highest[i] - _nodes[i].Ground)).DefaultIfEmpty(1).Max();
        if (steeper > 1) Rise(Math.Min(steeper, 2.2f));
        var needed = new float[_nodes.Count];
        Array.Fill(needed, float.MinValue);
        // Something high may come down faster than a low deck, which should stay level from one street to the next. Ramps are
        // steeper, or they would pull up the road that they lead to.
        foreach (var (n, minus) in Walk(Indexes(i => _nodes[i].Need > float.MinValue).Select(i => (i, -_nodes[i].Need)), (length, slope) => length * (slope > 0.06f ? slope * 2 : slope), beside: true)) needed[n] = -minus;
        foreach (var (n, minus) in Walk(Indexes(i => _nodes[i].MustBe > float.MinValue).Select(i => (i, -Math.Min(_nodes[i].MustBe, _nodes[i].Ground + 8))), (length, _) => length * Gentle, beside: true)) needed[n] = Math.Max(needed[n], -minus);
        for (var i = 0; i < _nodes.Count; i++) _nodes[i].Height = Math.Max(level[i], Math.Min(highest[i], needed[i] == float.MinValue ? _nodes[i].Ground : needed[i]));

        void Rise(float times = 1)
        {
            foreach (var (n, h) in Walk(Indexes(i => _nodes[i].Pinned).Select(i => (i, _nodes[i].Ground + _nodes[i].PinnedAbove)), (length, slope) => length * slope * times)) highest[n] = h;
        }

        IEnumerable<int> Indexes(Func<int, bool> use) => Enumerable.Range(0, _nodes.Count).Where(use);
    }

    /// <summary>Roads bend slowly, also upwards.</summary>
    void Smooth()
    {
        var next = new float[_nodes.Count];
        for (var round = 0; round < 24; round++)
        {
            for (var i = 0; i < next.Length; i++)
            {
                var n = _nodes[i];
                float sum = 0, weight = 0;
                foreach (var (to, length, _, beside) in n.Links)
                {
                    // One deck can reach the ground while the one beside it goes on.
                    if (beside && Math.Abs(_nodes[to].Height - n.Height) > 3) continue;
                    var w = 1 / Math.Max(length, 2);
                    sum += _nodes[to].Height * w;
                    weight += w;
                }
                next[i] = n.Pinned || weight == 0 ? n.Height : n.Height * 0.4f + sum / weight * 0.6f;
            }
            for (var i = 0; i < next.Length; i++) _nodes[i].Height = Math.Max(next[i], _nodes[i].OverWater ? _nodes[i].Ground + 1 : float.MinValue);
        }
    }

    // ---- towers and cables

    /// <summary>High and slim buildings that a bridge goes through.</summary>
    static bool Meet(Box a, Box b) => a.Low.X <= b.High.X && a.Low.Y <= b.High.Y && a.High.X >= b.Low.X && a.High.Y >= b.Low.Y;

    List<(Pylon Pylon, Vector2[] Source, float Foot)> FindPylons()
    {
        var result = new List<(Pylon, Vector2[], float)>();
        var lines = _lines.Where(l => l.Bridge && l.Kind != DeckKind.Path).Select(l => (Line: l, Box: Box.Of([.. l.Nodes.Select(i => _nodes[i].At)]))).ToList();
        foreach (var (source, ring, box, height, color) in _buildings)
        {
            if (height < LowestPylon) continue;
            if (box.Size > LargestPylon * 2.5f || Math.Abs(Area(ring)) > LargestPylon) continue;
            foreach (var (line, _) in lines.Where(l => Meet(l.Box, box)))
            {
                var i = Enumerable.Range(0, line.Nodes.Count - 1).FirstOrDefault(k => Through(ring, box, _nodes[line.Nodes[k]].At, _nodes[line.Nodes[k + 1]].At), -1);
                if (i < 0) continue;
                Vector2 a = _nodes[line.Nodes[i]].At, along = Vector2.Normalize(_nodes[line.Nodes[i + 1]].At - a), side = new(-along.Y, along.X);
                float back = ring.Min(p => Vector2.Dot(p, along)), front = ring.Max(p => Vector2.Dot(p, along));
                float left = ring.Min(p => Vector2.Dot(p, side)), right = ring.Max(p => Vector2.Dot(p, side));
                if (front - back > DeepestPylon || right - left < 0.8f * (front - back)) break;
                var at = along * (back + front) / 2 + side * (left + right) / 2;
                var foot = ring.Min(p => _nodes.MinBy(n => Vector2.DistanceSquared(n.At, p))!.Ground);
                result.Add((new(at, along, front - back, right - left, foot + height, 0, 0, 0, color), source, foot));
                break;
            }
        }
        return result;

        static bool Through(Vector2[] ring, Box box, Vector2 a, Vector2 b)
        {
            Vector2 low = Vector2.Min(a, b), high = Vector2.Max(a, b);
            if (low.X > box.High.X || low.Y > box.High.Y || high.X < box.Low.X || high.Y < box.Low.Y) return false;
            return Contains(ring, a) || Contains(ring, b) || Contains(ring, (a + b) / 2);
        }
    }

    BridgePlan Describe(Samples samples, List<(Pylon Pylon, Vector2[] Source, float Foot)> found, Func<Vector2, string>? structure)
    {
        // A bridge that is hardly above the ground stays a road in the picture of the ground.
        var raised = _lines.Where(l => l.Bridge).SelectMany(l => l.Nodes).Select(i => _nodes[i]).Where(n => n.Height - n.Ground > LowestDeck).Select(n => n.Part).ToHashSet();
        var lines = _lines.Where(l => raised.Contains(_nodes[l.Nodes[0]].Part)).ToList();

        var pylons = found.Select(f => f.Pylon with { }).Select(p =>
        {
            var side = new Vector2(-p.Along.Y, p.Along.X);
            float left = 0, right = 0, deck = float.MinValue;
            foreach (var (line, i) in samples.Near(p.At))
            {
                var n = _nodes[line.Nodes[i]];
                var d = n.At - p.At;
                if (Math.Abs(Vector2.Dot(d, p.Along)) > Step * 1.5f || !line.Bridge || Math.Abs(Vector2.Dot(SideOf(line, i), side)) < 0.95f) continue;
                left = Math.Min(left, Vector2.Dot(d, side) - line.Width / 2);
                right = Math.Max(right, Vector2.Dot(d, side) + line.Width / 2);
                deck = Math.Max(deck, n.Height);
            }
            return p with { Deck = deck, DeckLeft = -left + 0.8f, DeckRight = right + 0.8f };
        }).Where(p => p.Top - p.Deck > 8 && p.Deck > float.MinValue).ToList();
        var cables = new List<Cable>();
        var hanging = new List<(Vector2 From, Vector2 To, float Half)>();
        Cables(samples, pylons, cables, hanging, structure);

        var decks = new List<Deck>();
        foreach (var line in lines)
        {
            if (!line.Own || CrossesOnADeck(line, samples)) continue;
            var points = new DeckPoint[line.Nodes.Count];
            for (var i = 0; i < points.Length; i++)
            {
                var n = _nodes[line.Nodes[i]];
                var side = SideAtEnd(line, i);
                var edge = line.Width / 2 + (line.Kind == DeckKind.Path || line.Kind == DeckKind.Steps ? 0.2f : 0.8f);
                float left = edge, right = edge;
                bool leftOpen = true, rightOpen = true;
                foreach (var (other, _, at, height) in samples.Beside(line, n.At, side))
                {
                    if (Math.Abs(at) < 0.4f || Math.Abs(height - n.Height) > 2.5f || Math.Abs(at) > edge + other.Width / 2 + 5) continue;
                    // Each of two decks beside each other goes as far as the middle between them.
                    var share = Math.Abs(at) * line.Width / (line.Width + other.Width);
                    if (at > 0 && (share < right || rightOpen)) (right, rightOpen) = (share, false);
                    if (at < 0 && (share < left || leftOpen)) (left, leftOpen) = (share, false);
                }
                points[i] = new(n.At, side, n.Height, left, right, leftOpen, rightOpen, n.ToGround);
            }
            var supported = new bool[points.Length - 1];
            for (var i = 0; i < supported.Length; i++)
            {
                var middle = (points[i].At + points[i + 1].At) / 2;
                supported[i] = !hanging.Any(h => DistanceTo(middle, h.From, h.To) < h.Half);
            }
            var arched = new bool[points.Length - 1];
            for (var i = 0; i < arched.Length; i++)
                arched[i] = line.Bridge && line.Kind != DeckKind.Steps && supported[i] && structure?.Invoke((points[i].At + points[i + 1].At) / 2) == "arch";
            var thick = !line.Bridge ? 0 : supported.Contains(false) ? 2.6f : line.Kind switch { DeckKind.Path => 0.5f, _ => 1.3f };
            decks.Add(new(line.Kind, line.Width, GroundPainter.HasCenterLine(line.Feature), !line.Bridge, thick, points) { Supported = supported, Arched = arched, KeepFree = line.Below });
        }
        var own = pylons.Where(p => p.At is { X: >= 0, Y: >= 0 } && p.At.X < _size && p.At.Y < _size).ToList();
        var anchorages = FindAnchorages(samples, pylons);
        var towers = found.Where(f => pylons.Any(p => p.At == f.Pylon.At)).Select(f => ShapeId.Of(f.Source)).Concat(anchorages.Select(a => ShapeId.Of(a.Source))).ToHashSet();
        return new(decks, own, cables, lines.Where(l => l.Bridge).Select(l => ShapeId.Of(l.Source)).ToHashSet(), towers)
        {
            Anchorages = [.. anchorages.Where(a => a.Middle is { X: >= 0, Y: >= 0 } && a.Middle.X < _size && a.Middle.Y < _size).Select(a => new Anchorage(a.Ring, a.Top))],
        };
    }

    /// <summary>
    /// A short path that goes across the road or rails of a bridge, such as a way from one sidewalk to the other. As a deck of
    /// its own it would stand across them as a wall, on their level or just above it. A footbridge that the map has on a
    /// higher layer, with room to drive below it, is a real one.
    /// </summary>
    bool CrossesOnADeck(Line line, Samples samples)
    {
        if (line.Kind != DeckKind.Path) return false;
        var length = 0f;
        for (var i = 1; i < line.Nodes.Count; i++) length += Vector2.Distance(_nodes[line.Nodes[i - 1]].At, _nodes[line.Nodes[i]].At);
        if (length > LongestCrossing) return false;
        for (var i = 1; i < line.Nodes.Count; i++)
        {
            Node a = _nodes[line.Nodes[i - 1]], b = _nodes[line.Nodes[i]];
            Vector2 middle = (a.At + b.At) / 2, along = Vector2.Normalize(b.At - a.At);
            foreach (var (other, j) in samples.Near(middle))
            {
                if (!other.Bridge || other.Kind is not (DeckKind.Road or DeckKind.Rail) || j + 1 >= other.Nodes.Count) continue;
                Node p = _nodes[other.Nodes[j]], q = _nodes[other.Nodes[j + 1]];
                var above = (a.Height + b.Height - p.Height - q.Height) / 2;
                if (line.Layer > other.Layer && above > 3.5f) continue;
                if (DistanceTo(middle, p.At, q.At) < other.Width / 2 + 1 && above is > -1.5f and < 8
                    && Math.Abs(Vector2.Dot(along, Vector2.Normalize(q.At - p.At))) < 0.5f) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// High buildings in the water with a deck over them that are not towers. The map has the large blocks that hold the
    /// cables of a suspension bridge as buildings.
    /// </summary>
    List<(Vector2[] Source, Vector2[] Ring, Vector2 Middle, float Top)> FindAnchorages(Samples samples, List<Pylon> pylons)
    {
        var result = new List<(Vector2[], Vector2[], Vector2, float)>();
        foreach (var (source, ring, box, height, _) in _buildings)
        {
            if (height < LowestPylon || pylons.Any(p => box.Contains(p.At))) continue;
            var middle = box.Middle;
            if (_water.Count(w => Contains(w, middle)) % 2 == 0) continue;
            var reach = (box.High - box.Low).Length() / 2;
            var above = new List<Node>();
            for (var x = box.Low.X; x < box.High.X + Step; x += Step)
                for (var y = box.Low.Y; y < box.High.Y + Step; y += Step)
                    above.AddRange(samples.Near(new(x, y)).Where(s => s.Line.Bridge && s.Line.Kind is DeckKind.Road or DeckKind.Rail)
                        .Select(s => _nodes[s.Line.Nodes[s.Index]]).Where(n => Vector2.Distance(n.At, middle) < reach && Contains(ring, n.At)));
            if (above.Count == 0) continue;
            // Up to the lowest of the decks, and into it.
            result.Add((source, ring, middle, above.Min(n => n.Height) - 1));
        }
        return result;
    }

    /// <summary>Two lines that go on into each other share the direction of their common end, so that there is no gap.</summary>
    Vector2 SideAtEnd(Line line, int i)
    {
        var side = SideOf(line, i);
        if (i > 0 && i < line.Nodes.Count - 1) return side;
        var n = _nodes[line.Nodes[i]];
        var inside = line.Nodes[i == 0 ? 1 : i - 1];
        // The next point can be at the same place, and then there is no direction to it.
        var on = n.Links.Where(l => l.To != inside && !l.Beside && Vector2.Distance(_nodes[l.To].At, n.At) > 0.01f).Select(l => Vector2.Normalize(_nodes[l.To].At - n.At)).ToList();
        if (on.Count != 1) return side;
        var next = i == 0 ? -on[0] : on[0];
        var turned = side + new Vector2(-next.Y, next.X);
        return Vector2.Dot(side, new(-next.Y, next.X)) < 0.7f ? side : Vector2.Normalize(turned);
    }

    void Cables(Samples samples, List<Pylon> pylons, List<Cable> cables, List<(Vector2, Vector2, float)> hanging, Func<Vector2, string>? structure)
    {
        foreach (var pylon in pylons)
        {
            // A bridge has one direction, so that each span is found once from both of its towers.
            var forward = Next(pylon, pylon.Along);
            var backward = Next(pylon, -pylon.Along);
            foreach (var (along, next, other) in new[] { (pylon.Along, forward, backward), (-pylon.Along, backward, forward) })
            {
                var half = Math.Max(pylon.DeckLeft, pylon.DeckRight) + 3;
                var span = next is null ? 0 : Vector2.Distance(pylon.At, next.At);
                var mainSpan = Math.Max(span, other is null ? 0 : Vector2.Distance(pylon.At, other.At));
                var known = structure?.Invoke(pylon.At) ?? "";
                if (known == "arch" && next is not null)
                {
                    // The deck hangs in a high arch from one tower to the other, as in Sydney. Only from one of the two towers.
                    if (pylon.At.X < next.At.X || pylon.At.X == next.At.X && pylon.At.Y < next.At.Y) Arch(pylon, next, half);
                    continue;
                }
                if (known.Length > 0 && !known.Contains("suspension") && known != "cable-stayed") continue;   // towers without cables
                // Seen from the tower, the cables of a cable-stayed bridge are much steeper.
                var stayed = known == "cable-stayed" || known.Length == 0 && (mainSpan == 0 || (pylon.Top - pylon.Deck) / mainSpan > 0.17f);
                var reach = stayed ? next is null ? Math.Max(mainSpan / 2, (pylon.Top - pylon.Deck) * 2) : span / 2 : next is null ? mainSpan * 0.42f : span;
                Vector2 end;
                float low;
                while (true)
                {
                    end = pylon.At + along * reach;
                    if (HeightNear(end) is { } h) { low = h; break; }
                    if ((reach *= 0.9f) < 20) return;
                }
                hanging.Add((pylon.At, end, half));
                var side = new Vector2(-pylon.Along.Y, pylon.Along.X);
                foreach (var offset in new[] { side * pylon.DeckRight, -side * pylon.DeckLeft })
                {
                    Vector2 from = pylon.At + offset;
                    if (stayed)
                    {
                        const int stays = 9;
                        for (var i = 1; i <= stays; i++)
                        {
                            var foot = pylon.At + along * (reach * 0.97f * i / stays);
                            if (HeightNear(foot) is not { } h) continue;
                            // They leave the tower one above the other.
                            var top = pylon.Deck + (pylon.Top - pylon.Deck) * (0.5f + 0.46f * i / stays);
                            Draw(from, foot + offset, t => top + (h + 0.5f - top) * t, false);
                        }
                    }
                    else if (next is null) Hang(from, end + offset, t => pylon.Top + (low + 1 - pylon.Top) * t - 4 * reach * 0.02f * t * (1 - t));
                    // Only from one of the two towers.
                    else if (pylon.At.X < next.At.X || pylon.At.X == next.At.X && pylon.At.Y < next.At.Y)
                    {
                        var middle = (HeightNear((pylon.At + next.At) / 2) ?? pylon.Deck) + 3;
                        var sag = (pylon.Top + next.Top) / 2 - middle;
                        Hang(from, next.At + offset, t => pylon.Top + (next.Top - pylon.Top) * t - 4 * sag * t * (1 - t));
                    }
                }
            }

            void Arch(Pylon first, Pylon second, float width)
            {
                hanging.Add((first.At, second.At, width));
                var side = new Vector2(-first.Along.Y, first.Along.X);
                var rise = Vector2.Distance(first.At, second.At) * 0.16f + 10;
                foreach (var offset in new[] { side * first.DeckRight, -side * first.DeckLeft })
                    Hang(first.At + offset, second.At + offset, t => first.Deck - 10 + (second.Deck - first.Deck) * t + 4 * rise * t * (1 - t), 1.6f);
            }

            void Hang(Vector2 from, Vector2 to, Func<float, float> height, float radius = 0)
            {
                Draw(from, to, height, false, radius);
                var count = (int)(Vector2.Distance(from, to) / Step);
                for (var i = 1; i < count; i++)
                {
                    var t = (float)i / count;
                    var p = Vector2.Lerp(from, to, t);
                    if (HeightNear(p) is { } deck && height(t) - deck > 1.5f) Emit(new([new(p, height(t)), new(p, deck)], true));
                }
            }
        }

        void Draw(Vector2 from, Vector2 to, Func<float, float> height, bool hanger, float radius = 0)
        {
            var count = Math.Max(1, (int)(Vector2.Distance(from, to) / Step));
            Emit(new([.. Enumerable.Range(0, count + 1).Select(i => new Vector3(Vector2.Lerp(from, to, (float)i / count), height((float)i / count)))], hanger, radius));
        }

        void Emit(Cable cable) => cables.Add(cable);

        Pylon? Next(Pylon from, Vector2 along) => pylons
            .Where(p => p != from && Vector2.Distance(p.At, from.At) is > 60 and < 2500 && Vector2.Dot(Vector2.Normalize(p.At - from.At), along) > 0.985f && Math.Abs(Vector2.Dot(p.Along, along)) > 0.9f)
            .MinBy(p => Vector2.DistanceSquared(p.At, from.At));

        float? HeightNear(Vector2 p)
        {
            var near = samples.Near(p).Where(s => s.Line.Bridge && s.Line.Kind != DeckKind.Path).Select(s => _nodes[s.Line.Nodes[s.Index]]).Where(n => Vector2.Distance(n.At, p) < 30).ToList();
            return near.Count == 0 ? null : near.OrderBy(n => Vector2.DistanceSquared(n.At, p)).Take(4).Max(n => n.Height);
        }
    }

    static float Area(Vector2[] ring)
    {
        var sum = 0f;
        for (var i = 1; i < ring.Length - 1; i++) sum += (ring[i].X - ring[0].X) * (ring[i + 1].Y - ring[0].Y) - (ring[i + 1].X - ring[0].X) * (ring[i].Y - ring[0].Y);
        return sum / 2;
    }

    static bool Contains(Vector2[] ring, Vector2 p) => BuildingUses.Contains(ring, p);
}
