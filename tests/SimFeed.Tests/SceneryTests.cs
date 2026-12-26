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
