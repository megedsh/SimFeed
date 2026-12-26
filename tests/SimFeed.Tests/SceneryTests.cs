using SkiaSharp;
using System.Numerics;
using Microsoft.Extensions.Logging.Abstractions;
using SimFeed.Engine;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;
using SimFeed.Engine.Scene;
using SimFeed.Engine.Terrain;

namespace SimFeed.Tests;

public class SceneryTests
{
    [Fact]
    public void Smoothing_removes_bumps_and_keeps_slopes()
    {
        const int size = 40;
        var ground = new float[size * size];
        for (var i = 0; i < ground.Length; i++) ground[i] = i % size * 3;
        var data = (float[])ground.Clone();
        for (var y = 18; y < 21; y++) for (var x = 18; x < 21; x++) data[y * size + x] += 80;
        var result = GroundSmoother.Open(data, size, size, 3);
        for (var y = 8; y < 32; y++)
            for (var x = 8; x < 32; x++)
                Assert.Equal(ground[y * size + x], result[y * size + x], 3);
    }

    [Fact]
    public void Wrong_values_near_a_coast_are_replaced_and_deep_valleys_stay()
    {
        var coast = Enumerable.Repeat(1f, 100).ToArray();
        coast[45] = -8187;
        Assert.Equal(1, GroundSmoother.Repair(coast, 10, 10)[45]);
        var deadSea = Enumerable.Range(0, 100).Select(i => i % 10 < 5 ? -430f : 300f).ToArray();
        Assert.Equal(-430, GroundSmoother.Repair(deadSea, 10, 10)[43]);
    }

    [Fact]
    public void Gardens_of_a_district_have_trees_and_its_sand_has_none()
    {
        static MapFeature Area(string kind, float right) => new(GeometryKind.Polygon, [[new(0, 0), new(right, 0), new(right, 1), new(0, 1)]], [new("class", kind)]);
        var key = new TileKey(14, 9608, 6760);
        var map = new Dictionary<string, List<MapFeature>> { ["landuse"] = [Area("neighbourhood", 1)], ["landcover"] = [Area("sand", 0.5f)] };
        var mask = GroundPainter.TreeMask(map, key, MapArea.For(key, 14), 64);
        Assert.Equal(0, mask[32 * 64 + 10]);
        Assert.NotEqual(0, mask[32 * 64 + 50]);
    }

    [Fact]
    public void Runway_ends_get_the_name_for_their_heading() => Assert.Equal("26R", AirportMarkings.NameFor("08L/26R", 264));
}

public class BridgeTests
{
    static MapFeature Road(string? brunnel, params Vector2[] points) =>
        new(GeometryKind.Line, [points], brunnel is null ? [new("class", "primary")] : [new("class", "primary"), new("brunnel", brunnel), new("layer", 1L)]);

    [Fact]
    public void A_bridge_is_above_the_road_below_it_and_meets_the_ground_at_both_ends()
    {
        Vector2 west = new(0.4f, 0.5f), east = new(0.6f, 0.5f);
        var map = new Dictionary<string, List<MapFeature>>
        {
            ["transportation"] = [Road("bridge", west, east), Road(null, new(0.1f, 0.5f), west), Road(null, east, new(0.9f, 0.5f)), Road(null, new(0.5f, 0.3f), new(0.5f, 0.7f))],
        };
        var plan = new Bridges([(map, 0, 0)], 1500).Solve(_ => 100);
        var bridge = Assert.Single(plan.Decks, d => !d.Solid);
        Assert.Contains(ShapeId.Of([west, east]), plan.Raised);
        Assert.True(bridge.Points.MinBy(p => Vector2.Distance(p.At, new(750, 750))).Height > 105);
        Assert.All(plan.Decks.Where(d => d.Solid), ramp => Assert.Equal(100, ramp.Points.Min(p => p.Height), 1));
    }

    [Fact]
    public void A_bridge_is_as_high_at_the_border_as_in_the_next_tile()
    {
        var map = new Dictionary<string, List<MapFeature>> { ["transportation"] = [Road("bridge", new(0.2f, 0.5f), new(1, 0.5f)), Road(null, new(0.1f, 0.5f), new(0.2f, 0.5f))] };
        var plan = new Bridges([(map, 0, 0)], 1500).Solve(_ => 100, null, [(new(1, 0.5f), 130)]);
        var points = Assert.Single(plan.Decks, d => !d.Solid).Points;
        Assert.Equal(130, points.MaxBy(p => p.At.X).Height, 1);
        Assert.All(points.Zip(points.Skip(1)), p => Assert.InRange(Math.Abs(p.Second.Height - p.First.Height), 0, 1.5));
    }

    [Fact]
    public void A_bridge_that_goes_on_from_a_doubled_point_has_a_direction()
    {
        // The last two points of the second road are 30 cm apart, so both end up where the first one starts.
        Vector2 middle = new(0.5f, 0.5f);
        var map = new Dictionary<string, List<MapFeature>> { ["transportation"] = [Road("bridge", middle, new(0.6f, 0.5f)), Road("bridge", new(0.4f, 0.5f), middle, new(0.5002f, 0.5f))] };
        var plan = new Bridges([(map, 0, 0)], 1500).Solve(_ => 100);
        Assert.All(plan.Decks.SelectMany(d => d.Points), p => Assert.Equal(1, p.Side.Length(), 2));
    }

    [Fact]
    public void A_tower_where_a_bridge_starts_with_a_doubled_point_has_a_place()
    {
        Vector2 middle = new(0.5f, 0.5f);
        MapFeature tower = new(GeometryKind.Polygon, [[new(0.497f, 0.49f), new(0.503f, 0.49f), new(0.503f, 0.51f), new(0.497f, 0.51f)]], [new("render_height", 150L)]);
        MapFeature path = new(GeometryKind.Line, [[new(0.4f, 0.5f), middle]], [new("class", "path"), new("brunnel", "bridge"), new("layer", 1L)]);
        // The road starts 30 cm before its second point, so both end up at the end of the path.
        var map = new Dictionary<string, List<MapFeature>> { ["transportation"] = [path, Road("bridge", new(0.4998f, 0.5f), middle, new(0.6f, 0.5f))], ["building"] = [tower] };
        var plan = new Bridges([(map, 0, 0)], 1500).Solve(_ => 100);
        Assert.Equal(750, Assert.Single(plan.Pylons).At.X, 0);
    }

    [Fact]
    public async Task A_cut_building_that_cannot_be_joined_is_drawn_by_both_tiles()
    {
        // A U that reaches 0.1 into the first tile and 0.05 into the next one, which hold it up to 1/64 beyond their border.
        Vector2[] left = [new(0.9f, 0.4f), new(1 + 1 / 64f, 0.4f), new(1 + 1 / 64f, 0.42f), new(0.92f, 0.42f), new(0.92f, 0.48f), new(1 + 1 / 64f, 0.48f), new(1 + 1 / 64f, 0.5f), new(0.9f, 0.5f)];
        Vector2[] right = [new(-1 / 64f, 0.4f), new(0.05f, 0.4f), new(0.05f, 0.42f), new(0, 0.42f), new(0, 0.48f), new(0.05f, 0.48f), new(0.05f, 0.5f), new(-1 / 64f, 0.5f)];
        static Dictionary<string, List<MapFeature>> Map(Vector2[] ring) => new() { ["building"] = [new(GeometryKind.Polygon, [ring], [])] };
        var roof = new Roof(RoofShape.Hipped);
        // The first tile has its middle, and draws only its own piece.
        Assert.Empty(await BuildingRoofs.FindAsync(Map(left), [new(new(new(0.9f, 0.4f), new(1.05f, 0.5f)), BuildingUse.Unknown, false, Roof: roof)], (x, y) => Task.FromResult((x, y) == (1, 0) ? Map(right) : null)));
        Assert.Empty(await BuildingRoofs.FindAsync(Map(right), [new(new(new(-0.1f, 0.4f), new(0.05f, 0.5f)), BuildingUse.Unknown, false, Roof: roof)], (x, y) => Task.FromResult((x, y) == (-1, 0) ? Map(left) : null)));
    }

    [Fact]
    public void Something_that_drives_along_a_bridge_is_on_it_and_something_below_it_is_not()
    {
        var key = new TileKey(16, 51675, 32534);
        var (lat, lon) = key.ToGeo(0.5, 0.5);
        var tile = new SceneTile { Key = key, Heights = new float[SceneTile.Posts * SceneTile.Posts], RetryAfter = null, Frame = LocalFrames.At(lat, lon, 0) };
        tile.Decks.Add(new(new(0.4f, 0.5f), new(0.6f, 0.5f), 10, 20, 0.01f));
        Assert.Equal(15, tile.DeckAt(0.5, 0.5, 90, 0)!.Value, 1);
        Assert.Null(tile.DeckAt(0.5, 0.5, 0, 0));
    }
}

public class SimplePictureTests
{
    static SceneTile Tile(Func<int, int, float> height)
    {
        var key = new TileKey(14, 8717, 5685);
        var (lat, lon) = key.ToGeo(0.5, 0.5);
        const int posts = SceneTile.Posts;
        return new() { Key = key, Heights = [.. Enumerable.Range(0, posts * posts).Select(i => height(i % posts, i / posts))], RetryAfter = null, Frame = LocalFrames.At(lat, lon, 0) };
    }

    [Fact]
    public void Flat_ground_gets_few_triangles_and_hills_keep_their_shape()
    {
        var flat = Tile((x, y) => 100 + x * 0.5f);
        flat.SimplifyGround();
        Assert.Equal(16, flat.GroundStep);
        Assert.Equal(100 + 64 * 0.3 * 0.5, flat.HeightAt(0.3, 0.8), 2);

        var hills = Tile((x, y) => 200 * MathF.Sin(x * 0.2f) * MathF.Sin(y * 0.2f));
        var exact = hills.HeightAt(0.31, 0.47);
        hills.SimplifyGround();
        Assert.Equal(2, hills.GroundStep);
        Assert.Equal(exact, hills.HeightAt(0.31, 0.47), 4.0);
    }

    [Fact]
    public void An_outline_loses_its_small_corners_only()
    {
        Vector2[] house = [new(0, 0), new(5, 0.2f), new(10, 0), new(10, 4), new(10.3f, 4), new(10.3f, 5), new(10, 5), new(10, 10), new(0, 10)];
        var simple = TileBuilder.Simplify(house, 1);
        Assert.Equal([new(0, 0), new(0, 10), new(10, 0), new(10, 10)], simple.OrderBy(p => p.X).ThenBy(p => p.Y));
        Assert.Equal(house.Length, TileBuilder.Simplify(house, 0.01f).Length);
        Assert.True(TileBuilder.Simplify([new(0, 0), new(0.5f, 0), new(0.5f, 0.5f)], 1).Length < 3);
    }

    [Fact]
    public void A_box_lies_along_the_walls_and_is_as_large_as_the_building()
    {
        static float Size(Vector2[] r) => Enumerable.Range(0, r.Length).Sum(i => r[i].X * r[(i + 1) % r.Length].Y - r[(i + 1) % r.Length].X * r[i].Y) / 2;
        Vector2[] corner = [new(0, 0), new(10, 0), new(10, 4), new(4, 4), new(4, 10), new(0, 10)];
        var turn = Matrix3x2.CreateRotation(0.4f);
        var box = TileBuilder.BoxAround(Array.ConvertAll(corner, p => Vector2.Transform(p, turn)));
        Assert.Equal(Size(corner), Size(box), 0.01f);   // also not turned inside out
        var side = Vector2.Normalize(box[1] - box[0]);
        Assert.Contains(new[] { 0.4f, 0.4f + MathF.PI / 2, 0.4f - MathF.PI / 2, 0.4f - MathF.PI }, a => Vector2.Distance(side, new(MathF.Cos(a), MathF.Sin(a))) < 0.001f);
    }

    [Fact]
    public void Only_the_buildings_that_are_high_enough_are_drawn_far_away()
    {
        var tile = Tile((_, _) => 0);
        tile.FixedIndices = 30;
        tile.Steps.AddRange([(50, 90), (20, 150), (5, 300)]);
        Assert.Equal((300, 150, 90, 30), (tile.CountAbove(1), tile.CountAbove(10), tile.CountAbove(50), tile.CountAbove(60)));
    }
}

public class RaisedPartTests
{
    [Fact]
    public void A_deck_on_top_of_towers_has_no_walls_below_it()
    {
        var key = new TileKey(16, 51675, 32534);
        var (lat, lon) = key.ToGeo(0.5, 0.5);
        var tile = new SceneTile { Key = key, Heights = new float[SceneTile.Posts * SceneTile.Posts], RetryAfter = null, Frame = LocalFrames.At(lat, lon, 0) };
        var mesh = new MeshData();
        TileBuilder.AddBuilding(mesh, tile, [[new(0.45f, 0.45f), new(0.55f, 0.45f), new(0.55f, 0.55f), new(0.45f, 0.55f)]], 207, 193, "", new(WindowStyle.Rows));
        Assert.NotEmpty(mesh.Vertices);
        Assert.InRange(mesh.Vertices.Min(v => v.Position.Z), 192.9f, 193.1f);
        Assert.InRange(mesh.Vertices.Max(v => v.Position.Z), 206.9f, 207.1f);
    }

    [Fact]
    public void Zooming_in_on_the_top_of_a_tower_never_loses_it()
    {
        var key = TileKey.At(40.7506, -73.9935, 18);
        var (lat, lon) = key.ToGeo(0.5, 0.5);
        var tile = new SceneTile { Key = key, Heights = new float[SceneTile.Posts * SceneTile.Posts], RetryAfter = null, Frame = LocalFrames.At(lat, lon, 0) };
        var mesh = new MeshData();
        // 400 m high, and it reaches over the edge of its tile.
        TileBuilder.AddBuilding(mesh, tile, [[new(0.8f, 0.45f), new(1.6f, 0.45f), new(1.6f, 0.55f), new(0.8f, 0.55f)]], 400, 0, "", new(WindowStyle.Rows));
        var tower = TileSpace.Of(mesh, key.GroundSize);
        var foot = new Vector3(300, 900, -390);   // from a camera almost as high as the tower
        for (var degrees = 110.0; degrees >= 1; degrees *= 0.9)
        {
            var tan = Math.Tan(degrees * Math.PI / 360);
            foreach (var corner in mesh.Vertices.Select(v => v.Position + foot))
            {
                var view = new SceneView(LocalFrames.At(lat, lon, 390), Vector3.Normalize(corner), (float)tan, (float)(tan * 9 / 16));
                Assert.True(tower.InView(view, foot), $"lost at {degrees:0.0} degrees");
                Assert.True(TileSpace.Unknown(key).InView(view, foot), $"not asked for at {degrees:0.0} degrees");
                Assert.False(tower.InView(view with { Forward = -view.Forward }, foot));
            }
        }
    }

    [Fact]
    public void Compressed_ground_keeps_its_colours_and_its_water()
    {
        using var picture = new SKBitmap(new SKImageInfo(8, 8, SKColorType.Rgba8888, SKAlphaType.Premul));
        picture.Erase(new SKColor(200, 100, 40));
        var land = new GroundTexture(picture);
        Assert.False(land.HasAlpha);
        Assert.Equal([32, 8], land.Levels.Select(l => l.Length));
        var color = BitConverter.ToUInt16(land.Levels[0]);
        Assert.InRange((color >> 11) * 255 / 31, 196, 204);
        Assert.InRange((color >> 5 & 63) * 255 / 63, 98, 102);
        Assert.InRange((color & 31) * 255 / 31, 36, 44);
        picture.SetPixel(1, 0, new SKColor(0, 0, 0, 128));
        var water = new GroundTexture(picture);
        Assert.True(water.HasAlpha);
        Assert.Equal((255, 128, 1 << 3), (water.Levels[0][0], water.Levels[0][1], water.Levels[0][2]));
    }

    [Fact]
    public void Things_stand_on_the_ground_that_is_drawn()
    {
        static SceneTile Flat(int zoom, float height, long selected)
        {
            var key = TileKey.At(48.35, 11.79, zoom);
            var heights = new float[SceneTile.Posts * SceneTile.Posts];
            Array.Fill(heights, height);
            return new() { Key = key, Heights = heights, Frame = LocalFrames.At(48.35, 11.79, height), Selected = selected, RetryAfter = null };
        }
        // The fine tile is still loaded, but the view draws the coarse one, which is higher.
        var tiles = new[] { Flat(16, 500, 1), Flat(12, 502, 2) }.ToDictionary(t => t.Key);
        Assert.Equal(502, SceneCache.GroundOf(tiles, 2, 18, 48.35, 11.79));
    }

    [Fact]
    public async Task A_missing_tile_leaves_the_rest_of_the_picture_sharp()
    {
        const double latitude = 29.93, longitude = 30.93;
        TileKey? held = null;
        var options = new EngineOptions();
        async Task<SceneTile> Build(TileKey key, CancellationToken ct)
        {
            while (held is { } h && h.Up(key.Z) == key && key.Z > 8) await Task.Delay(5, ct);   // like ground that the camera sees for the first time
            var (lat, lon) = key.ToGeo(0.5, 0.5);
            return new() { Key = key, Heights = new float[SceneTile.Posts * SceneTile.Posts], Frame = LocalFrames.At(lat, lon, 0), RetryAfter = null, Space = new(key.GroundSize * 0.75, 0, 0) };
        }
        // The far edge of what a camera 3 km up sees, looking east.
        var view = new SceneView(LocalFrames.At(latitude, longitude, 3000), Vector3.Normalize(new(1, 0, -0.15f)), 0.577f, 0.325f) { Sight = 40_000 };
        var edge = TileKey.At(latitude, longitude + 0.36, 16);
        held = edge;
        using var scene = new SceneCache(options, 18, Build, Build, new(options, NullLogger<Throughput>.Instance), NullLogger<SceneCache>.Instance);
        List<DrawnTile> tiles = [];
        List<SkylinePart> skyline = [];
        // Missing counts only what is in sight, and the tiles beside the view come a little later.
        bool Settled() => tiles.Count(t => t.IsWhole) > 40 && scene.Missing == 1 && tiles.Count(t => !t.IsWhole) == 1;
        for (var i = 0; i < 2000 && !Settled(); i++)
        {
            scene.Upload(_ => { }, _ => { }, 5);
            scene.Select(view, tiles, skyline);
            await Task.Delay(5);
        }
        Assert.True(Settled());

        var part = Assert.Single(tiles, t => !t.IsWhole);
        Assert.Equal(8, part.Tile.Key.Z);
        Assert.Equal(part.Part, edge.Up(part.Part.Z));
        Assert.True(tiles.Where(t => t.Part.FromGeo(latitude, longitude + 0.05) is { U: >= 0 and < 1, V: >= 0 and < 1 }).All(t => t.Tile.Key.Z >= 12));
        // Every place is drawn once.
        foreach (var t in tiles)
            Assert.DoesNotContain(tiles, other => other != t && other.Part.Z <= t.Part.Z && t.Part.Up(other.Part.Z) == other.Part);
        held = null;
    }

    [Fact]
    public void A_part_of_a_tile_knows_its_place_in_it()
    {
        var (lat, lon) = new TileKey(8, 149, 105).ToGeo(0.5, 0.5);
        var tile = new SceneTile { Key = new(8, 149, 105), Heights = [], Frame = LocalFrames.At(lat, lon, 0), RetryAfter = null };
        Assert.True(new DrawnTile(tile).IsWhole);
        Assert.Equal(new Vector4(0, 0, 1, 1), new DrawnTile(tile).Corners);
        Assert.Equal(new Vector4(0.75f, 0.25f, 1, 0.5f), new DrawnTile(tile, new(10, 149 * 4 + 3, 105 * 4 + 1)).Corners);
    }
}

public class BuildingUseTests
{
    static readonly TileKey Key = new(14, 8718, 5685);

    static Vector2[] Square(float x, float y, float size) => [new(x, y), new(x + size, y), new(x + size, y + size), new(x, y + size)];

    static MapFeature Building(Vector2[] ring, double height) => new(GeometryKind.Polygon, [ring], [new("render_height", height)]);

    static MapFeature Place(float x, float y, string kind) => new(GeometryKind.Point, [[new(x, y)]], [new("class", kind)]);

    [Fact]
    public void Places_and_areas_tell_what_a_building_is_for()
    {
        Vector2[] church = Square(0.1f, 0.1f, 0.01f), stadium = Square(0.5f, 0.5f, 0.1f), house = Square(0.8f, 0.8f, 0.005f);
        var map = new Dictionary<string, List<MapFeature>>
        {
            ["building"] = [Building(church, 25), Building(stadium, 40), Building(house, 6)],
            ["poi"] = [Place(0.105f, 0.105f, "place_of_worship")],
            ["landuse"] = [new(GeometryKind.Polygon, [Square(0.45f, 0.45f, 0.2f)], [new("class", "stadium")])],
        };
        var found = BuildingUses.Find(map, Key, null);
        Assert.Equal((WindowStyle.Church, WindowStyle.Stadium, WindowStyle.House),
            (BuildingWindows.For(found[church]).Style, BuildingWindows.For(found[stadium]).Style, BuildingWindows.For(found[house]).Style));
    }

    [Fact]
    public void A_tower_in_an_industrial_area_has_windows_and_a_chimney_has_none()
    {
        Assert.NotEqual(WindowStyle.None, BuildingWindows.For(new(BuildingUse.Industry, false, 1600, 180, 4)).Style);
        Assert.Equal(WindowStyle.None, BuildingWindows.For(new(BuildingUse.Industry, false, 50, 100, 12)).Style);
    }

    [Fact]
    public void Of_two_walls_in_the_same_place_the_larger_one_is_in_front()
    {
        // The narrow part stands on the edge of the wide one and is higher.
        Vector2[] wide = Square(0.1f, 0.1f, 0.02f), narrow = [new(0.105f, 0.1f), new(0.11f, 0.1f), new(0.11f, 0.105f), new(0.105f, 0.105f)];
        var covered = CoveredWalls.Find([Building(wide, 50), Building(narrow, 55)], Key.GroundSize);
        var (wall, pieces) = Assert.Single(covered);
        Assert.Equal((narrow, 0), wall);
        Assert.Equal((0, 1, 50), (pieces[0].From, pieces[0].To, pieces[0].Top));
    }

    [Fact]
    public void OpenStreetMap_knows_better_than_the_map_tiles()
    {
        var ring = Square(0.2f, 0.2f, 0.01f);
        var (north, west) = Key.ToGeo(0.2, 0.2);
        var (south, east) = Key.ToGeo(0.21, 0.21);
        var answer = FormattableString.Invariant($"""
            <osm version="0.6"><way id="1"><bounds minlat="{south}" minlon="{west}" maxlat="{north}" maxlon="{east}"/>
            <tag k="building" v="apartments"/><tag k="shop" v="bakery"/></way></osm>
            """);
        var map = new Dictionary<string, List<MapFeature>> { ["building"] = [Building(ring, 18)] };
        var found = BuildingUses.Find(map, Key, OsmBuildings.Parse(System.Text.Encoding.UTF8.GetBytes(answer), Key));
        Assert.Equal((BuildingUse.Apartments, true), (found[ring].Use, found[ring].HasShops));
    }
}

public class RoofTests
{
    static readonly TileKey Key = new(16, 51675, 32534);
    static readonly Vector2[] Ring = [new(0.4f, 0.4f), new(0.6f, 0.4f), new(0.6f, 0.6f), new(0.4f, 0.6f)];

    static MeshData Draw(float height, Roof? roof, params Vector2[][] rings)
    {
        var (lat, lon) = Key.ToGeo(0.5, 0.5);
        var tile = new SceneTile { Key = Key, Heights = new float[SceneTile.Posts * SceneTile.Posts], RetryAfter = null, Frame = LocalFrames.At(lat, lon, 0) };
        var mesh = new MeshData();
        TileBuilder.AddBuilding(mesh, tile, [.. rings], height, 0, "", new(WindowStyle.None), tags: roof);
        return mesh;
    }

    static IReadOnlyDictionary<string, string> Tags(params string[] pairs) => pairs.Chunk(2).ToDictionary(p => p[0], p => p[1]);

    [Fact]
    public void A_roof_as_high_as_the_building_makes_a_pyramid()
    {
        var mesh = Draw(139, new(RoofShape.Pyramidal, 138.8f, Color: "#F69B3C"), Ring);
        var top = mesh.Vertices.Where(v => v.Position.Z > 1).ToList();
        Assert.Equal(4, top.Count);   // the tip, once for each side
        Assert.All(top, v => Assert.InRange(v.Position.Length(), 138.5f, 139.5f));   // above the middle
        var sides = mesh.Vertices.Where(v => v.Normal.Z > 0.1f).ToList();
        Assert.Equal(12, sides.Count);
        Assert.All(sides.Where(v => v.Position.Z < 1), v => Assert.True(Vector2.Dot(new(v.Normal.X, v.Normal.Y), new(v.Position.X, v.Position.Y)) > 0));   // they face outwards
    }

    [Fact]
    public void A_lower_roof_stands_on_walls()
    {
        var mesh = Draw(30, new(RoofShape.Pyramidal, 10), Ring);
        Assert.InRange(mesh.Vertices.Where(v => v.Normal.Z < 0.1f).Max(v => v.Position.Z), 19.5f, 20.5f);
        Assert.InRange(mesh.Vertices.Max(v => v.Position.Z), 29.5f, 30.5f);
    }

    [Fact]
    public void Buildings_without_such_a_roof_or_with_a_courtyard_stay_flat()
    {
        Vector2[] courtyard = [new(0.45f, 0.45f), new(0.45f, 0.55f), new(0.55f, 0.55f), new(0.55f, 0.45f)];
        foreach (var mesh in new[] { Draw(30, null, Ring), Draw(30, new(RoofShape.Pyramidal, 10), Ring, courtyard) })
            Assert.All(mesh.Vertices.Where(v => v.Normal.Z > 0.1f), v => Assert.InRange(v.Position.Z, 29.5f, 30.5f));
    }

    [Fact]
    public void Tags_say_what_shape_a_roof_has_and_how_high_it_is()
    {
        Assert.Equal(new Roof(RoofShape.Pyramidal, 138, Color: "#F69B3C"), Roof.Of(Tags("roof:shape", "pyramidal", "roof:height", "138", "roof:colour", "#F69B3C")));
        Assert.Equal(new Roof(RoofShape.Gabled, 2.5f, Across: true), Roof.Of(Tags("roof:shape", "gabled", "roof:height", "2.5 m", "roof:orientation", "across")));
        Assert.Equal(new Roof(RoofShape.Skillion, Angle: 20, Facing: 45), Roof.Of(Tags("roof:shape", "skillion", "roof:angle", "20", "roof:direction", "NE", "roof:height", "10'")));
        Assert.Null(Roof.Of(Tags("roof:shape", "flat", "roof:height", "4")));
        Assert.Null(Roof.Of(Tags("roof:height", "4")));
    }

    static readonly Vector2[] Long = [new(0.4f, 0.48f), new(0.6f, 0.48f), new(0.6f, 0.52f), new(0.4f, 0.52f)];

    [Theory]
    [InlineData(RoofShape.Gabled)]
    [InlineData(RoofShape.Hipped)]
    [InlineData(RoofShape.HalfHipped)]
    [InlineData(RoofShape.Gambrel)]
    [InlineData(RoofShape.Mansard)]
    [InlineData(RoofShape.Saltbox)]
    [InlineData(RoofShape.Skillion)]
    [InlineData(RoofShape.Round)]
    [InlineData(RoofShape.Pyramidal)]
    [InlineData(RoofShape.Cone)]
    [InlineData(RoofShape.Dome)]
    public void Every_shape_covers_the_whole_building_from_its_eaves_to_its_top(RoofShape shape)
    {
        var mesh = Draw(20, new(shape, 6, Facing: shape == RoofShape.Skillion ? 180 : null), Long);
        double covered = 0;
        float low = float.MaxValue, high = 0;
        for (var i = 0; i < mesh.Indices.Count; i += 3)
        {
            var (a, b, c) = (mesh.Vertices[(int)mesh.Indices[i]], mesh.Vertices[(int)mesh.Indices[i + 1]], mesh.Vertices[(int)mesh.Indices[i + 2]]);
            var side = Vector3.Cross(c.Position - a.Position, b.Position - a.Position);
            Assert.True(Vector3.Dot(side, a.Normal) > -0.01f * side.Length(), "a face is seen from the wrong side");
            if (a.Normal.Z < 0.05f) continue;
            covered += side.Z / 2;
            foreach (var v in new[] { a, b, c }) (low, high) = (Math.Min(low, v.Position.Z), Math.Max(high, v.Position.Z));
        }
        Assert.Equal(0.2 * 0.04 * Key.GroundSize * Key.GroundSize, covered, 0.01 * covered);
        Assert.InRange(low, 13.8f, 14.2f);
        Assert.InRange(high, 19.8f, 20.2f);
    }

    [Fact]
    public void A_ridge_goes_along_the_longer_side_unless_the_tags_say_otherwise()
    {
        static Vector3 Ridge(Roof roof)
        {
            var top = Draw(20, roof, Long).Vertices.Select(v => v.Position).Where(p => p.Z > 19.8f).ToList();
            var way = top.MaxBy(p => Vector3.Distance(p, top[0])) - top[0];
            return Vector3.Abs(way);
        }
        var along = Ridge(new(RoofShape.Gabled, 6));
        Assert.True(along.X > 10 * along.Y);
        foreach (var roof in new Roof[] { new(RoofShape.Gabled, 6, Across: true), new(RoofShape.Gabled, 6, Facing: 90) })
        {
            var across = Ridge(roof);
            Assert.True(across.Y > 10 * across.X);
        }
        // The roof of a shed goes down to where it faces: the south.
        Assert.All(Draw(20, new(RoofShape.Skillion, 6, Facing: 180), Long).Vertices.Where(v => v.Position.Z > 19.8f), v => Assert.True(v.Position.Y > 0));
    }

    [Fact]
    public void A_roof_without_a_height_gets_a_likely_one_and_a_low_one_is_flat_from_far_away()
    {
        Roof roof = new(RoofShape.Gabled);
        Assert.InRange(RoofBuilder.For(roof, [Long], Key.GroundSize, 20, 0)!.Height, 4, 8);
        Assert.InRange(RoofBuilder.For(roof, [Long], Key.GroundSize, 3, 0)!.Height, 1, 1.5f);
        Assert.Null(RoofBuilder.For(roof, [Long], Key.GroundSize, 20, 9));
        Vector2[] corner = [new(0.4f, 0.4f), new(0.6f, 0.4f), new(0.6f, 0.44f), new(0.44f, 0.44f), new(0.44f, 0.6f), new(0.4f, 0.6f)];
        Assert.Null(RoofBuilder.For(roof, [corner], Key.GroundSize, 20, 0));
    }

    [Fact]
    public async Task A_building_that_two_map_tiles_cut_in_pieces_is_drawn_once_and_whole()
    {
        // A turned square across the eastern border. Tiles end 64 of 4096 steps beyond their border.
        const float end = 64 / 4096f;
        Vector2[] whole = [new(1, 0.4f), new(1.08f, 0.5f), new(1, 0.6f), new(0.92f, 0.5f)];
        Vector2 cutTop = new(1 + end, 0.4f + end / 0.8f), cutBottom = new(1 + end, 0.6f - end / 0.8f);
        Vector2[] left = [whole[0], cutTop, cutBottom, whole[2], whole[3]];
        Vector2[] right = [new(0, 0.4f), new(0.08f, 0.5f), new(0, 0.6f), new(-end, 0.6f - end / 0.8f), new(-end, 0.4f + end / 0.8f)];
        Dictionary<string, List<MapFeature>> west = Map(left), east = Map(right);
        var roof = new Roof(RoofShape.Pyramidal, 138);
        // Its middle is a little west of the border.
        var box = new Box(new(0.9195f, 0.4f), new(1.08f, 0.6f));

        var found = (await BuildingRoofs.FindAsync(west, [new(box, BuildingUse.Unknown, false, Roof: roof)], (x, y) => Task.FromResult((x, y) == (1, 0) ? east : null)))[left];
        Assert.Equal(roof, found.Roof);
        Assert.Equal(new Box(new(0.92f, 0.4f), new(1.08f, 0.6f)), Box.Of(found.Outline));
        Assert.Equal(4, found.Outline.Count(p => whole.Any(w => Vector2.Distance(w, p) < 1e-4f)));

        var next = new Box(box.Low - Vector2.UnitX, box.High - Vector2.UnitX);
        Assert.Empty((await BuildingRoofs.FindAsync(east, [new(next, BuildingUse.Unknown, false, Roof: roof)], (_, _) => Task.FromResult<Dictionary<string, List<MapFeature>>?>(west)))[right].Outline);
    }

    [Fact]
    public async Task Only_the_building_with_the_tags_gets_the_roof_and_not_the_parts_of_one()
    {
        Vector2[] other = [new(0.7f, 0.7f), new(0.8f, 0.7f), new(0.8f, 0.8f), new(0.7f, 0.8f)];
        OsmBuilding tagged = new(Box.Of(Ring), BuildingUse.Unknown, false, Roof: new(RoofShape.Pyramidal, 20));
        var map = Map(Ring, other);
        Assert.Same(Ring, Assert.Single(await BuildingRoofs.FindAsync(map, [tagged], None)).Key);
        map["building"].Add(new(GeometryKind.Polygon, [[.. Ring]], [new("hide_3d", true)]));
        Assert.Empty(await BuildingRoofs.FindAsync(map, [tagged], None));

        static Task<Dictionary<string, List<MapFeature>>?> None(int x, int y) => Task.FromResult<Dictionary<string, List<MapFeature>>?>(null);
    }

    static Dictionary<string, List<MapFeature>> Map(params Vector2[][] rings) => new() { ["building"] = [.. rings.Select(r => new MapFeature(GeometryKind.Polygon, [r], []))] };
}

public class HiddenOutlineTests
{
    static readonly Vector2[] Ring = [new(0.4f, 0.4f), new(0.6f, 0.4f), new(0.6f, 0.6f), new(0.4f, 0.6f)];

    // What stands in the place of an outline of 150 m: from, to, and how much of its width.
    [Theory]
    [InlineData(150, 156, 0.6f, 150.0)]     // a crown without its tower, which floated
    [InlineData(151, 156, 1f, 151.0)]       // rounded heights leave no gap
    [InlineData(0, 150, 1f, null)]          // the parts show the building
    [InlineData(0, 150, 0.3f, null)]        // a smaller tower than the outline
    [InlineData(3, 150, 1f, null)]          // open below on purpose
    [InlineData(149, 150, 1f, null)]        // a roof on pillars
    [InlineData(150, 156, 0.05f, 150.0)]    // only something small on the roof
    [InlineData(9, 5, 1f, 150.0)]           // a mistake in the map
    public void A_hidden_outline_is_drawn_when_nothing_stands_in_its_place(double from, double to, float width, double? top)
    {
        MapFeature outline = new(GeometryKind.Polygon, [Ring], [new("hide_3d", true), new("render_height", 150.0), new("colour", "#b9b8b9")]);
        Vector2 low = Box.Of(Ring).Low, size = Box.Of(Ring).High - low;
        Vector2[] part = [.. ((Vector2[])[Vector2.Zero, new(width, 0), new(width, 1), new(0, 1)]).Select(p => low + p * size)];
        MapFeature above = new(GeometryKind.Polygon, [part], [new("render_min_height", from), new("render_height", to)]);

        var drawn = HiddenOutlines.Needed([outline, above]);

        Assert.Equal(top is not null, drawn.Count == 1);
        if (top is null) return;
        Assert.Equal(top, drawn[0].Number("render_height"));
        Assert.False(drawn[0].Flag("hide_3d"));
        Assert.Equal("#b9b8b9", drawn[0].Text("colour"));
        Assert.Equal(Ring, Assert.Single(drawn[0].Parts));
        Assert.Single(HiddenOutlines.Needed([outline]));
    }

    [Fact]
    public void A_small_piece_of_an_outline_is_not_drawn_because_its_parts_are_in_the_next_tile()
    {
        MapFeature Piece(float to) => new(GeometryKind.Polygon, [[new(-1 / 64f, 0.4f), new(to, 0.4f), new(to, 0.42f), new(-1 / 64f, 0.42f)]], [new("hide_3d", true), new("render_height", 50.0)]);
        Assert.Empty(HiddenOutlines.Needed([Piece(-0.01f)]));
        Assert.Single(HiddenOutlines.Needed([Piece(0.02f)]));
    }

    [Fact]
    public void The_lowest_of_the_parts_on_top_decides_how_high_an_outline_goes()
    {
        MapFeature outline = new(GeometryKind.Polygon, [Ring], [new("hide_3d", true), new("render_height", 150.0)]);
        MapFeature Part(float left, float right, double from) => new(GeometryKind.Polygon, [[new(left, 0.4f), new(right, 0.4f), new(right, 0.6f), new(left, 0.6f)]],
            [new("render_min_height", from), new("render_height", 156.0)]);
        Assert.Equal(150, Assert.Single(HiddenOutlines.Needed([outline, Part(0.4f, 0.48f, 150), Part(0.48f, 0.6f, 153)])).Number("render_height"));
    }

    [Fact]
    public void Only_the_towers_without_parts_are_drawn_from_an_outline_of_several()
    {
        Vector2[] other = [new(0.7f, 0.7f), new(0.8f, 0.7f), new(0.8f, 0.8f), new(0.7f, 0.8f)];
        MapFeature outlines = new(GeometryKind.Polygon, [Ring, other], [new("hide_3d", true), new("render_height", 150.0)]);
        MapFeature part = new(GeometryKind.Polygon, [other], [new("render_height", 150.0)]);
        Assert.Equal(Ring, Assert.Single(Assert.Single(HiddenOutlines.Needed([outlines, part])).Parts));
    }
}
