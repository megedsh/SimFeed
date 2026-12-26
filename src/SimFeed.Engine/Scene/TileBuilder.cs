using System.Collections.Concurrent;
using System.Numerics;
using LibTessDotNet;
using Microsoft.Extensions.Logging;
using SimFeed.Contracts;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;
using SimFeed.Engine.Terrain;
using SimFeed.Engine.Worlds;

namespace SimFeed.Engine.Scene;

/// <summary>Turns map and elevation data into a tile that is ready to draw.</summary>
public sealed class TileBuilder(EngineOptions options, TileDownloader downloader, ElevationService elevation, ILogger<TileBuilder> log)
{
    /// <summary>The first zoom with all buildings. Trees start one closer.</summary>
    public const int TownZoom = 14;
    const double TallestTree = 40;
    /// <summary>Neighbouring small tiles need the same map tile, so the last ones are kept.</summary>
    const int KeptMaps = 48;
    const int Posts = SceneTile.Posts, Cells = SceneTile.Cells;
    /// <summary>From here on, tiles are close enough to a camera to ask OpenStreetMap about their buildings.</summary>
    const int NearZoom = 16;
    /// <summary>
    /// Metres high, and square metres on the ground, of buildings whose shape is seen from far away, such as pyramids. Their
    /// tiles ask OpenStreetMap at any distance. They are rare, and the server for this is slow. A smaller one that reaches
    /// over the border of its tile can be a piece of such a building.
    /// </summary>
    const float GiantHeight = 50, GiantArea = 8000, GiantPieceArea = 3000;

    /// <summary>What OpenStreetMap adds to the buildings of a map tile, by their outer rings. Not complete when a map tile next to it could not be loaded.</summary>
    sealed record KnownBuildings(Dictionary<Vector2[], BuildingFacts> Uses, Dictionary<Vector2[], RoofedBuilding> Roofs, bool Complete);

    sealed record MapTile(Dictionary<string, List<MapFeature>> Map, TileKey Key)
    {
        readonly Lazy<Dictionary<(Vector2[] Ring, int Edge), List<CoveredPiece>>> _covered = new(() => CoveredWalls.Find(Map.GetValueOrDefault("building", []), Key.GroundSize));

        /// <summary>Where a wall is behind another one in the same place.</summary>
        public Dictionary<(Vector2[] Ring, int Edge), List<CoveredPiece>> Covered => _covered.Value;

        readonly Lazy<ILookup<int, Box>> _tops = new(() => Map.GetValueOrDefault("building", []).Where(b => !b.Flag("hide_3d"))
            .SelectMany(b => b.Parts, (b, ring) => (Height: (int)b.Number("render_height", 5), Box: Box.Of(ring))).ToLookup(p => p.Height, p => p.Box));

        readonly Lazy<bool> _hasGiant = new(() => Map.GetValueOrDefault("building", []).Any(b => b.Kind == GeometryKind.Polygon && !b.Flag("hide_3d") && Height(b) >= GiantHeight
            && b.Parts.Any(ring => Area(ring) / 2 * Key.GroundSize * Key.GroundSize >= (BuildingRoofs.Crosses(Box.Of(ring)) ? GiantPieceArea : GiantArea))));

        public bool HasGiant => _hasGiant.Value;

        /// <summary>Whether another part of a building ends where this one starts.</summary>
        public bool StandsOnAnother(Vector2[] ring, float bottom) => bottom > 0 && _tops.Value[(int)bottom].Any(below => below.Shared(Box.Of(ring)) > 0);

        (IReadOnlyList<OsmBuilding>? From, Dictionary<Vector2[], BuildingFacts> Facts)? _buildings;

        /// <summary>What the buildings are for. Kept for the many small tiles that share this one.</summary>
        public Dictionary<Vector2[], BuildingFacts> Buildings(IReadOnlyList<OsmBuilding>? known)
        {
            lock (this)
            {
                if (_buildings is not { } found || found.From != known) _buildings = found = (known, BuildingUses.Find(Map, Key, known));
                return found.Facts;
            }
        }

        (IReadOnlyList<OsmBuilding>? From, Task<Dictionary<Vector2[], RoofedBuilding>> Found)? _roofs;

        /// <summary>The roofs that are not flat. The same for the many small tiles that share this one.</summary>
        public Task<Dictionary<Vector2[], RoofedBuilding>> RoofsAsync(IReadOnlyList<OsmBuilding>? known, Func<int, int, Task<Dictionary<string, List<MapFeature>>?>> neighbour)
        {
            lock (this)
            {
                if (_roofs is not { } kept || kept.From != known || kept.Found.IsFaulted) _roofs = kept = (known, Task.Run(() => BuildingRoofs.FindAsync(Map, known, neighbour)));
                return kept.Found;
            }
        }
    }

    readonly ConcurrentDictionary<TileKey, Lazy<Task<MapTile>>> _maps = new();
    readonly ConcurrentQueue<TileKey> _mapOrder = new();
    readonly TileSources _mapSources = new("map", options.Map.Sources, MapOptions.BuiltIn, TimeSpan.FromDays(options.Map.CacheDays), downloader, log);
    readonly OsmBuildings _osm = new(options, downloader, log);
    readonly TileSources? _imagery = options.Imagery.Enabled ? new("imagery", options.Imagery.Sources, ImageryOptions.BuiltIn, TimeSpan.FromDays(options.Imagery.CacheDays), downloader, log) : null;
    /// <summary>A power of two, so that every smaller version is exactly half.</summary>
    readonly int _textureSize = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(options.Render.GroundTextureSize, 64, 4096));
    DateTime _lastWarning;

    public int FinestZoom { get; } = Math.Clamp(options.Render.FinestZoom, TownZoom, 19);

    /// <summary>The map tile, or a larger one around it.</summary>
    async Task<MapTile> MapAsync(TileKey key)
    {
        var entry = _maps.GetOrAdd(key, k =>
        {
            _mapOrder.Enqueue(k);
            return new(async () =>
            {
                var tile = await _mapSources.GetAsync(k, CancellationToken.None);
                if (tile is null) return new MapTile([], k);
                var map = VectorTile.Parse(tile.Bytes);
                if (map.TryGetValue("building", out var buildings)) buildings.AddRange(HiddenOutlines.Needed(buildings));
                return new(map, tile.Key);
            });
        });
        while (_maps.Count > KeptMaps && _mapOrder.TryDequeue(out var old)) _maps.TryRemove(old, out _);
        try { return await entry.Value; }
        catch
        {
            _maps.TryRemove(key, out _);   // try again next time
            throw;
        }
    }

    public async Task<SceneTile> BuildAsync(TileKey key, CancellationToken ct)
    {
        TimeSpan? retry = null;
        var mapTask = Try(async () => (MapTile?)await MapAsync(key.Up(_mapSources.MaxZoom)).WaitAsync(ct), "map");
        var colorTask = _imagery is null ? Task.FromResult<GroundColors?>(null) : Try(() => GroundColors.LoadAsync(_imagery, key, ct), "imagery");
        // One extra ring of points gives correct slopes at the edges.
        const int ring = Posts + 2;
        var points = Ring(key);
        var heights = await Try(async () => (float[]?)await elevation.SampleAsync(points, key.Z, ct), "elevation") ?? new float[ring * ring];
        var mapTile = await mapTask ?? new([], key.Up(_mapSources.MaxZoom));
        var (map, mapKey) = mapTile;
        var area = MapArea.For(key, mapKey.Z);
        using var colors = await colorTask;

        await Try(async () =>
        {
            if (!await ShapeAsync(map, key, area, points, heights, key.Z, ct)) retry = TimeSpan.FromSeconds(30);
            return heights;
        }, "elevation");
        for (var i = 0; i < heights.Length; i++)
            heights[i] += (float)Geoid.Undulation(points[i].Item1, points[i].Item2);

        var inner = new float[Posts * Posts];
        for (var y = 0; y < Posts; y++)
            Array.Copy(heights, (y + 1) * ring + 1, inner, y * Posts, Posts);
        var (lat, lon) = key.ToGeo(0.5, 0.5);
        var (facts, coming) = key.Z >= TownZoom ? await FactsAsync(mapTile, key.Z >= NearZoom, ct) : default;
        if (facts is { Complete: false }) retry = TimeSpan.FromSeconds(30);
        var tile = new SceneTile
        {
            Key = key, Heights = inner, RetryAfter = retry, Coming = coming,
            Frame = LocalFrames.At(lat, lon, inner[Cells / 2 * Posts + Cells / 2]),
        };
        // Far away, bridges are drawn like the towers there.
        var bridges = key.Z >= TownZoom ? await Try(async () => (BridgePlan?)await BridgesAsync(mapTile).WaitAsync(ct), "bridge") ?? BridgePlan.None : null;
        var mesh = new MeshData();
        if (options.Render.DrawsSimply) tile.SimplifyGround();
        AddTerrain(mesh, tile, heights, ring);
        tile.TerrainIndices = mesh.Indices.Count;
        var buildings = key.Z >= TownZoom ? map.GetValueOrDefault("building", []) : [];
        if (!options.Render.DrawsSimply)
        {
            foreach (var b in buildings) AddBuildings(mesh, tile, area, b, facts, mapTile, bridges!.Towers);
            if (bridges is not null) new BridgeBuilder(mesh, tile, area, bridges).AddAll();
        }
        else
        {
            // From tall to low, so that the low ones can be left out when they are far away.
            if (bridges is not null) new BridgeBuilder(mesh, tile, area, bridges).AddAll();
            tile.FixedIndices = mesh.Indices.Count;
            AddFromTall(mesh, tile, buildings.Select(b => (Height(b), (Action)(() => AddBuildings(mesh, tile, area, b, facts, mapTile, bridges!.Towers, coarse: CoarseMetres(key.Z))))));
            tile.DetailedIndices = tile.PlainGroundStart = mesh.Indices.Count;
            AddPlainGround(mesh, tile);
            AddBoxes(mesh, tile, area, buildings, bridges?.Towers, facts);
        }
        if (!options.Render.DrawsSimply) tile.DetailedIndices = mesh.Indices.Count;
        tile.Mesh = mesh;
        tile.Space = TileSpace.Of(mesh, key.GroundSize) with { Relief = inner.Max() - inner.Min() };
        tile.TreeInstances = options.Render.Trees && key.Z > TownZoom ? TreePlanter.Plant(map, tile, area, options.Render.TreeDensity, colors, (float)options.Imagery.Strength) : [];
        if (tile.TreeInstances.Count > 0) tile.Space = tile.Space with { Top = tile.Space.Top + TallestTree };
        using var picture = GroundPainter.Paint(map, key, area, _textureSize, options.Render.RoadMarkings, colors, (float)options.Imagery.Strength, bridges);
        tile.Picture = new(picture);
        return tile;

        async Task<T?> Try<T>(Func<Task<T?>> load, string what)
        {
            try { return await load(); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // Missing colours are a smaller loss than a missing map, and not worth much work.
                if (what != "imagery") retry = TimeSpan.FromSeconds(30);
                else retry ??= TimeSpan.FromMinutes(5);
                if (what != "imagery") Warn(what, key, e);
                return default;
            }
        }
    }

    /// <summary>What the buildings of a map tile are for, their roofs, and the download that will tell more.</summary>
    async Task<(KnownBuildings? Facts, Task<IReadOnlyList<OsmBuilding>?>? Coming)> FactsAsync(MapTile tile, bool near, CancellationToken ct)
    {
        if (!tile.Map.ContainsKey("building")) return default;
        var (known, coming) = await _osm.FindAsync(tile.Key, near, tile.HasGiant, ct);
        var uses = tile.Buildings(known);
        try { return (new(uses, await tile.RoofsAsync(known, NextAsync).WaitAsync(ct), true), coming); }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Warn("map", tile.Key, e);
            return (new(uses, [], false), coming);   // flat, until the tile is built again
        }

        async Task<Dictionary<string, List<MapFeature>>?> NextAsync(int east, int south)
        {
            var n = 1 << tile.Key.Z;
            var next = new TileKey(tile.Key.Z, (tile.Key.X + east + n) % n, tile.Key.Y + south);
            if (next.Y < 0 || next.Y >= n) return null;
            return await MapAsync(next) is var other && other.Key == next ? other.Map : null;
        }
    }

    readonly ConcurrentDictionary<TileKey, (List<OsmBuilding> From, Lazy<Task<BridgePlan>> Plan)> _bridges = new();
    readonly ConcurrentQueue<TileKey> _bridgeOrder = new();

    /// <summary>The bridges of a map tile. Kept for the many small tiles that share it.</summary>
    async Task<BridgePlan> BridgesAsync(MapTile tile)
    {
        if (tile.Key.Z < TownZoom || !Bridges.HasBridges(tile.Map)) return BridgePlan.None;
        var (known, _) = await _osm.FindAsync(tile.Key, false, false, CancellationToken.None);
        var structures = known?.Where(b => b.Structure.Length > 0).ToList() ?? [];
        var (_, plan) = _bridges.AddOrUpdate(tile.Key, _ => New(), (_, old) => structures.Count == 0 || old.From.SequenceEqual(structures) ? old : New());
        while (_bridges.Count > KeptMaps && _bridgeOrder.TryDequeue(out var last)) _bridges.TryRemove(last, out _);
        try { return await plan.Value; }
        catch
        {
            _bridges.TryRemove(tile.Key, out _);   // try again next time
            throw;
        }

        (List<OsmBuilding>, Lazy<Task<BridgePlan>>) New()
        {
            _bridgeOrder.Enqueue(tile.Key);
            return (structures, new(() => Task.Run(() => PlanBridgesAsync(tile, structures))));   // not in the tile that asks first, which would hold up the others
        }
    }

    async Task<BridgePlan> PlanBridgesAsync(MapTile tile, List<OsmBuilding> structures)
    {
        var n = 1 << tile.Key.Z;
        var around = await AroundAsync(tile);
        var bridges = new Bridges(around, tile.Key.GroundSize);
        // The decks of the next tile are as high at the border as these.
        var edges = await Task.WhenAll(around.Skip(1).Select(async t =>
        {
            var next = new TileKey(tile.Key.Z, (tile.Key.X + t.X + n) % n, tile.Key.Y + t.Y);
            var heights = await _bridgeEdges.GetAsync(next, EdgesAsync);
            return heights.Select(h => (h.At + new Vector2(t.X, t.Y), h.Height));
        }));
        return bridges.Solve(await GroundBelowAsync(bridges, tile.Key), p => structures.Where(b => b.Box.Contains(p / (float)tile.Key.GroundSize)).MinBy(b => b.Box.Size)?.Structure ?? "", edges.SelectMany(e => e));

        async Task<IReadOnlyList<(Vector2 At, float Height)>> EdgesAsync(TileKey key)
        {
            var alone = new Bridges(await AroundAsync(await MapAsync(key)), key.GroundSize);
            return alone.HeightsAtEdges(await GroundBelowAsync(alone, key));
        }

        // The tile itself, and those that its bridges go to.
        async Task<List<(Dictionary<string, List<MapFeature>> Map, int X, int Y)>> AroundAsync(MapTile middle)
        {
            var tiles = await Task.WhenAll(Bridges.Leaving(middle.Map).Select(async d =>
            {
                var next = new TileKey(middle.Key.Z, (middle.Key.X + d.X + n) % n, middle.Key.Y + d.Y);
                return next.Y >= 0 && next.Y < n && await MapAsync(next) is var other && other.Key == next ? (other.Map, d.X, d.Y) : default;
            }));
            return [(middle.Map, 0, 0), .. tiles.Where(t => t.Map is not null)];
        }
    }

    readonly KeptTasks<TileKey, IReadOnlyList<(Vector2 At, float Height)>> _bridgeEdges = new(2 * KeptMaps);
    readonly KeptTasks<TileKey, SceneTile> _bridgeGrounds = new(4 * KeptMaps);

    /// <summary>The ground below bridges as it is drawn, so that their ends meet it. Places are in metres from the corner of a map tile.</summary>
    async Task<Func<Vector2, float>> GroundBelowAsync(Bridges bridges, TileKey tile)
    {
        const int groundZoom = 15;
        var metres = tile.GroundSize;
        var grounds = (await Task.WhenAll(bridges.Places.Select(p => KeyOf(p).Key).Distinct().Select(k => _bridgeGrounds.GetAsync(k, LoadAsync)))).ToDictionary(g => g.Key);
        return p => KeyOf(p) is var (key, u, v) ? grounds[key].HeightAt(u, v) : 0;

        (TileKey Key, double U, double V) KeyOf(Vector2 p)
        {
            var (lat, lon) = tile.ToGeo(p.X / metres, p.Y / metres);
            var key = TileKey.At(lat, lon, groundZoom);
            var (u, v) = key.FromGeo(lat, lon);
            return (key, u, v);
        }

        async Task<SceneTile> LoadAsync(TileKey key)
        {
            var points = Ring(key);
            var heights = await elevation.SampleAsync(points, groundZoom, CancellationToken.None);
            var (map, mapKey) = await MapAsync(key.Up(tile.Z));
            await ShapeAsync(map, key, MapArea.For(key, mapKey.Z), points, heights, groundZoom, CancellationToken.None);
            var (lat, lon) = key.ToGeo(0.5, 0.5);
            var undulation = (float)Geoid.Undulation(lat, lon);
            return new() { Key = key, Frame = LocalFrames.At(lat, lon, 0), RetryAfter = null, Heights = [.. Enumerable.Range(0, Posts * Posts).Select(i => heights[(i / Posts + 1) * (Posts + 2) + i % Posts + 1] + undulation)] };
        }
    }

    /// <summary>Work that several tiles need, done once. The oldest results are forgotten, and failed work is tried again.</summary>
    sealed class KeptTasks<TKey, T>(int most) where TKey : notnull
    {
        readonly ConcurrentDictionary<TKey, Lazy<Task<T>>> _tasks = new();
        readonly ConcurrentQueue<TKey> _order = new();

        public async Task<T> GetAsync(TKey key, Func<TKey, Task<T>> work)
        {
            var entry = _tasks.GetOrAdd(key, k =>
            {
                _order.Enqueue(k);
                return new(() => Task.Run(() => work(k)));
            });
            while (_tasks.Count > most && _order.TryDequeue(out var old)) _tasks.TryRemove(old, out _);
            try { return await entry.Value; }
            catch
            {
                _tasks.TryRemove(key, out _);
                throw;
            }
        }
    }

    /// <summary>The points of a tile's ground, and one more ring around them.</summary>
    static (double, double)[] Ring(TileKey key)
    {
        const int ring = Posts + 2;
        var points = new (double, double)[ring * ring];
        for (var y = 0; y < ring; y++)
            for (var x = 0; x < ring; x++)
                points[y * ring + x] = key.ToGeo((x - 1.0) / Cells, (y - 1.0) / Cells);
        return points;
    }

    /// <summary>
    /// Turns measured heights into the ground that is drawn, using what the map says is there. False when a map tile next
    /// to it could not be loaded, and the ground may not meet the one there.
    /// </summary>
    async Task<bool> ShapeAsync(Dictionary<string, List<MapFeature>> map, TileKey key, MapArea area, (double, double)[] points, float[] heights, int elevationZoom, CancellationToken ct)
    {
        var sea = GroundPainter.SeaMask(map, area, Cells);
        // Some elevation data has holes, kilometres deep, also in harbours. By the sea, nothing is far below it, and no
        // dry land on Earth is below -500 m.
        var lowest = sea is null ? -500f : -10f;
        for (var i = 0; i < heights.Length; i++)
            heights[i] = sea?[i] > 127 ? 0 : Math.Max(heights[i], lowest);
        var (around, withTowers, complete) = await WithNeighboursAsync(map, key, area, ct);
        var built = options.Elevation.RemoveBuildings ? GroundPainter.BuiltMask(around, withTowers, key, area, Cells) : null;
        await GroundSmoother.ApplyAsync(elevation, key, points, heights, GroundPainter.WaterMask(around, key, area, Cells), GroundPainter.RiverMask(around, key, area, Cells),
            built, GroundPainter.ParkMask(around, key, area, Cells), (float)options.Elevation.FlattenMetres, elevationZoom, lowest, ct);
        return complete;
    }

    /// <summary>
    /// The masks of districts, parks, airports and water reach further than what a map tile holds beyond its own borders.
    /// Near a border, the areas of the next map tile are added, so that the ground does not step there.
    /// </summary>
    async Task<(Dictionary<string, List<MapFeature>> Map, List<Vector2> WithTowers, bool Complete)> WithNeighboursAsync(Dictionary<string, List<MapFeature>> map, TileKey key, MapArea area, CancellationToken ct)
    {
        const double reachMetres = 220;
        var mapKey = area.Tile;
        List<Vector2> withTowers = GroundPainter.HasTowers(map) ? [Vector2.Zero] : [];
        // Far away, such steps cannot be seen.
        if (key.Z < TownZoom) return (map, withTowers, true);
        var reach = reachMetres / mapKey.GroundSize;
        var low = area.Offset / area.Scale;
        var high = (area.Offset + Vector2.One) / area.Scale;
        int[] columns = [0, .. low.X < reach ? [-1] : Array.Empty<int>(), .. high.X > 1 - reach ? [1] : Array.Empty<int>()];
        int[] rows = [0, .. low.Y < reach ? [-1] : Array.Empty<int>(), .. high.Y > 1 - reach ? [1] : Array.Empty<int>()];
        var result = new Dictionary<string, List<MapFeature>>(map);
        var n = 1 << mapKey.Z;
        var complete = true;
        foreach (var dy in rows)
            foreach (var dx in columns)
            {
                if (dx == 0 && dy == 0 || mapKey.Y + dy < 0 || mapKey.Y + dy >= n) continue;
                var next = new TileKey(mapKey.Z, (mapKey.X + dx + n) % n, mapKey.Y + dy);
                try
                {
                    var (other, found) = await MapAsync(next).WaitAsync(ct);
                    if (found != next) continue;
                    var shift = new Vector2(dx, dy);
                    if (GroundPainter.HasTowers(other)) withTowers.Add(shift);
                    Vector2 from = low - new Vector2((float)reach) - shift, to = high + new Vector2((float)reach) - shift;
                    foreach (var layer in (string[])["landuse", "landcover", "aeroway", "water", "building"])
                        if (other.TryGetValue(layer, out var features))
                            result[layer] = [.. result.GetValueOrDefault(layer, []), .. Near(features, from, to, shift)];
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    complete = false;
                    Warn("map", next, e);
                }
            }
        return (result, withTowers, complete);
    }

    /// <summary>The areas of another map tile that are in the given box, moved. That tile can have thousands of buildings.</summary>
    public static IEnumerable<MapFeature> Near(IEnumerable<MapFeature> features, Vector2 from, Vector2 to, Vector2 shift)
    {
        foreach (var f in features)
        {
            if (f.Kind != GeometryKind.Polygon) continue;
            List<Vector2[]>? near = null;
            foreach (var part in f.Parts)
                if (Touches(part, from, to)) (near ??= []).Add(Array.ConvertAll(part, v => v + shift));
            if (near is not null) yield return f with { Parts = near };
        }
    }

    /// <summary>Whether the box around a ring touches the given one.</summary>
    static bool Touches(Vector2[] ring, Vector2 from, Vector2 to)
    {
        Vector2 low = ring[0], high = ring[0];
        foreach (var p in ring) (low, high) = (Vector2.Min(low, p), Vector2.Max(high, p));
        return low.X <= to.X && low.Y <= to.Y && high.X >= from.X && high.Y >= from.Y;
    }

    /// <summary>The height of the ground at a place, as it is drawn close up, for things that are to stand on it.</summary>
    public async Task<TerrainHeight> GroundAsync(double latitude, double longitude, CancellationToken ct)
    {
        var key = TileKey.At(latitude, longitude, FinestZoom);
        var points = Ring(key);
        float[] heights;
        Dictionary<string, List<MapFeature>> map = [];
        var mapKey = key.Up(_mapSources.MaxZoom);
        try
        {
            heights = await elevation.SampleAsync(points, key.Z, ct);
            try { (map, mapKey) = await MapAsync(mapKey).WaitAsync(ct); }
            catch (Exception e) when (!ct.IsCancellationRequested) { Warn("map", key, e); }
            await ShapeAsync(map, key, MapArea.For(key, mapKey.Z), points, heights, key.Z, ct);
        }
        catch (Exception e) when (e is IOException or HttpRequestException) { throw new WorldException(503, "The ground height is not known now. " + e.Message); }

        var (u, v) = key.FromGeo(latitude, longitude);
        double x = Math.Clamp(u, 0, 1) * Cells, y = Math.Clamp(v, 0, 1) * Cells;
        int x0 = Math.Min((int)x, Cells - 1), y0 = Math.Min((int)y, Cells - 1);
        float fx = (float)(x - x0), fy = (float)(y - y0);
        var i = (y0 + 1) * (Posts + 2) + x0 + 1;
        var height = (heights[i] * (1 - fx) + heights[i + 1] * fx) * (1 - fy) + (heights[i + Posts + 2] * (1 - fx) + heights[i + Posts + 3] * fx) * fy;
        var undulation = Geoid.Undulation(latitude, longitude);
        return new() { GroundAboveSeaLevel = height, GeoidUndulation = undulation, GroundAltitude = height + undulation };
    }

    void Warn(string what, TileKey key, Exception e)
    {
        if (DateTime.UtcNow - _lastWarning < TimeSpan.FromSeconds(10)) return;
        _lastWarning = DateTime.UtcNow;
        log.LogWarning("No {What} data for tile {Tile}: {Reason}", what, key, e.Message);
    }

    /// <summary>Only the buildings of a tile, from tall to low, for a camera that is far away.</summary>
    public async Task<SceneTile> BuildSkylineAsync(TileKey key, CancellationToken ct)
    {
        // Coarse heights are enough, and one elevation tile then serves a whole town.
        const int elevationZoom = 12;
        TimeSpan? retry = null;
        var ground = new float[Posts * Posts];
        var mapTile = new MapTile([], key.Up(_mapSources.MaxZoom));
        KnownBuildings? facts = null;
        Task<IReadOnlyList<OsmBuilding>?>? coming = null;
        var bridges = BridgePlan.None;
        try
        {
            mapTile = await MapAsync(mapTile.Key).WaitAsync(ct);
            var (map, mapKey) = mapTile;
            (facts, coming) = await FactsAsync(mapTile, false, ct);
            if (!(facts?.Complete ?? true)) retry = TimeSpan.FromSeconds(30);
            try { bridges = await BridgesAsync(mapTile).WaitAsync(ct); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // The buildings are drawn without them.
                retry = TimeSpan.FromSeconds(30);
                Warn("bridge", key, e);
            }
            if (map.ContainsKey("building") || bridges.Decks.Count > 0)
            {
                // With one extra ring of points, as for the detailed ground, so that both are shaped by the same steps.
                var points = Ring(key);
                var heights = await elevation.SampleAsync(points, elevationZoom, ct);
                if (!await ShapeAsync(map, key, MapArea.For(key, mapKey.Z), points, heights, elevationZoom, ct)) retry = TimeSpan.FromSeconds(30);
                for (var i = 0; i < ground.Length; i++)
                {
                    var at = (i / Posts + 1) * (Posts + 2) + i % Posts + 1;
                    ground[i] = heights[at] + (float)Geoid.Undulation(points[at].Item1, points[at].Item2);
                }
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            retry = TimeSpan.FromSeconds(30);
            Warn("map or elevation", key, e);
        }
        var (lat, lon) = key.ToGeo(0.5, 0.5);
        var tile = new SceneTile { Key = key, Heights = ground, RetryAfter = retry, Coming = coming, Frame = LocalFrames.At(lat, lon, ground[Cells / 2 * Posts + Cells / 2]) };
        var mesh = new MeshData();
        var area = MapArea.For(key, mapTile.Key.Z);
        var parts = mapTile.Map.GetValueOrDefault("building", [])
            .Select(b => (Height: Height(b), Add: (Action)(() => AddBuildings(mesh, tile, area, b, facts, mapTile, bridges.Towers, foundations: false, coarse: options.Render.DrawsSimply ? CoarseMetres(TownZoom) : 0))))
            .Concat(new BridgeBuilder(mesh, tile, area, bridges).Parts());
        AddFromTall(mesh, tile, parts.Where(p => p.Height >= Skyline.LowestBuilding));
        tile.DetailedIndices = mesh.Indices.Count;
        if (options.Render.DrawsSimply) AddBoxes(mesh, tile, area, mapTile.Map.GetValueOrDefault("building", []).Where(b => Height(b) >= Skyline.LowestBuilding), bridges.Towers, facts);
        tile.Mesh = mesh;
        tile.Space = TileSpace.Of(mesh, key.GroundSize);
        return tile;
    }

    /// <summary>The ground again, with fewer of the same corners.</summary>
    static void AddPlainGround(MeshData mesh, SceneTile tile)
    {
        int posts = Cells / tile.GroundStep + 1, step = tile.PlainStep / tile.GroundStep;
        for (var y = 0; y < posts - 1; y += step)
            for (var x = 0; x < posts - 1; x += step)
            {
                uint i = (uint)(y * posts + x), right = i + (uint)step, below = i + (uint)(step * posts), across = below + (uint)step;
                mesh.Indices.AddRange([i, right, across, i, across, below]);
            }
        for (var side = 0; side < 4; side++)
            for (var k = 0; k < posts - 1; k += step)
            {
                // Corners on the edge and below it take turns.
                uint i = (uint)(posts * posts + (side * posts + k) * 2), next = i + (uint)step * 2;
                mesh.Indices.AddRange([i, i + 1, next + 1, i, next + 1, next]);
            }
    }

    /// <summary>Every building as one box, or a pyramid, from tall to low.</summary>
    void AddBoxes(MeshData mesh, SceneTile tile, MapArea area, IEnumerable<MapFeature> buildings, IReadOnlySet<ShapeId>? towers, KnownBuildings? facts)
    {
        tile.BoxStart = mesh.Indices.Count;
        foreach (var b in buildings.Where(b => b.Kind == GeometryKind.Polygon && !b.Flag("hide_3d")).OrderByDescending(Height))
        {
            foreach (var ring in b.Parts)
            {
                // Holes run the other way, and get none.
                if (ring.Length < 3 || Area(ring) <= 0 || towers?.Contains(ShapeId.Of(ring)) == true) continue;
                var roofed = facts?.Roofs.GetValueOrDefault(ring);
                var outline = roofed?.Outline ?? ring;
                if (outline.Length == 0 || !area.Owns(roofed?.Middle ?? MiddleOf(ring))) continue;
                AddBox(mesh, tile, BoxAround(Array.ConvertAll(outline, area.ToTile)), Height(b), (float)b.Number("render_min_height"), b.Text("colour"), ring.Length, RoofIn(roofed, b), LowestRoof(tile.Key));
            }
            var step = (Height(b), mesh.Indices.Count);
            if (tile.Boxes.Count > 0 && tile.Boxes[^1].Height == step.Item1) tile.Boxes[^1] = step;
            else tile.Boxes.Add(step);
        }
    }

    static Vector2 MiddleOf(Vector2[] ring) => ring.Aggregate(Vector2.Zero, (a, b) => a + b) / ring.Length;

    /// <summary>The smallest rectangle along one of the walls: its direction, and its corners in that direction and to the right of it.</summary>
    public static (float Size, Vector2 Along, Vector2 Low, Vector2 High) TightBox(Vector2[] ring)
    {
        var best = (Size: float.MaxValue, Along: Vector2.UnitX, Low: Vector2.Zero, High: Vector2.Zero);
        for (var i = 0; i < ring.Length; i++)
        {
            var way = ring[(i + 1) % ring.Length] - ring[i];
            if (way.LengthSquared() == 0) continue;
            var along = Vector2.Normalize(way);
            Vector2 low = new(float.MaxValue), high = new(float.MinValue);
            foreach (var p in ring)
            {
                var q = new Vector2(Vector2.Dot(p, along), along.X * p.Y - along.Y * p.X);
                (low, high) = (Vector2.Min(low, q), Vector2.Max(high, q));
            }
            var size = (high.X - low.X) * (high.Y - low.Y);
            if (size < best.Size) best = (size, along, low, high);
        }
        return best;
    }

    /// <summary>The corners of the smallest rectangle along one of the walls, made as large as the building itself.</summary>
    public static Vector2[] BoxAround(Vector2[] ring)
    {
        var best = TightBox(ring);
        var share = best.Size > 0 ? MathF.Sqrt(Math.Clamp(Math.Abs(Area(ring)) / 2 / best.Size, 0.25f, 1)) : 1;
        Vector2 middle = (best.Low + best.High) / 2, half = (best.High - best.Low) / 2 * share;
        return [At(-half.X, -half.Y), At(half.X, -half.Y), At(half.X, half.Y), At(-half.X, half.Y)];

        Vector2 At(float x, float y)
        {
            var q = middle + new Vector2(x, y);
            return best.Along * q.X + new Vector2(-best.Along.Y, best.Along.X) * q.Y;
        }
    }

    static void AddBox(MeshData mesh, SceneTile tile, Vector2[] corners, float height, float bottom, string color, int ringLength, Roof? tags, float lowestRoof)
    {
        var grounds = corners.Select(c => tile.HeightAt(c.X, c.Y)).ToArray();
        float top = grounds.Average() + Math.Max(height, bottom + 1), foot = bottom > 0 ? grounds.Average() + bottom : grounds.Min() - 1;
        // Other roofs than pyramids are too much for this picture.
        var shape = tags?.Shape == RoofShape.Pyramidal ? RoofBuilder.For(tags, [corners], tile.Key.GroundSize, height - bottom, lowestRoof) : null;
        var (wall, _, roof) = RoofBuilder.Colors(tags, color, height, ringLength, height - bottom);
        var eaves = shape is null ? top : Math.Max(top - shape.Height, bottom > 0 ? foot : grounds.Average());
        Vector3 At(Vector2 p, float altitude)
        {
            var (lat, lon) = tile.Key.ToGeo(p.X, p.Y);
            return tile.Frame.LlaToLtp(new(lat, lon, altitude)).ToVector3();
        }
        var low = Array.ConvertAll(corners, c => At(c, foot));
        var high = Array.ConvertAll(corners, c => At(c, eaves));
        for (var i = 0; i < 4; i++)
        {
            var next = (i + 1) % 4;
            var along = low[next] - low[i];
            if (along.LengthSquared() < 0.0025f) continue;
            var normal = Vector3.Normalize(new(-along.Y, along.X, 0));
            Quad(low[i], low[next], high[next], high[i], normal, wall);
        }
        if (shape is null) Quad(high[0], high[1], high[2], high[3], Vector3.UnitZ, roof);
        else shape.Add(mesh, (p, share) => At(p, eaves + (top - eaves) * share), wall, roof);

        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, uint paint)
        {
            var i = (uint)mesh.Vertices.Count;
            foreach (var p in (ReadOnlySpan<Vector3>)[a, b, c, d]) mesh.Vertices.Add(new(p, normal, default, paint));
            mesh.Indices.AddRange([i, i + 1, i + 2, i, i + 2, i + 3]);
        }
    }

    /// <summary>The roof that a building gets in a tile. Without the setting, only pyramids have one, because the roof is the building.</summary>
    Roof? RoofIn(RoofedBuilding? building, MapFeature feature) =>
        building?.Roof is { } roof && (options.Render.RoofShapes || roof.Height >= RoofBuilder.AllRoof * (Height(feature) - (float)feature.Number("render_min_height"))) ? roof : null;

    /// <summary>
    /// Metres that a roof has to be high to have its shape in a tile. The smallest tiles are for what is close. Each larger
    /// one is drawn from further away, where a lower roof is less than two rows of a full HD picture, and counts as flat.
    /// </summary>
    float LowestRoof(TileKey key) => key.Z >= FinestZoom ? 0 : (float)(key.GroundSize * options.Render.Detail * 0.0021);

    static float Height(MapFeature building) => (float)building.Number("render_height", 5);

    /// <summary>Adds buildings from tall to low, and remembers in the tile where each height ends.</summary>
    static void AddFromTall(MeshData mesh, SceneTile tile, IEnumerable<(float Height, Action Add)> parts)
    {
        foreach (var (height, add) in parts.OrderByDescending(p => p.Height))
        {
            add();
            var step = (height, mesh.Indices.Count);
            if (tile.Steps.Count > 0 && tile.Steps[^1].Height == step.Item1) tile.Steps[^1] = step;
            else tile.Steps.Add(step);
        }
    }

    static void AddTerrain(MeshData mesh, SceneTile tile, float[] ringHeights, int ring)
    {
        var key = tile.Key;
        var spacing = (float)(key.GroundSize / Cells);
        int step = tile.GroundStep, cells = Cells / step, posts = cells + 1;
        for (var y = 0; y < Posts; y += step)
            for (var x = 0; x < Posts; x += step)
            {
                var (lat, lon) = key.ToGeo((double)x / Cells, (double)y / Cells);
                var i = (y + 1) * ring + x + 1;
                var normal = Vector3.Normalize(new(ringHeights[i - 1] - ringHeights[i + 1], ringHeights[i + ring] - ringHeights[i - ring], 2 * spacing));
                mesh.Vertices.Add(new(tile.Frame.LlaToLtp(new(lat, lon, tile.Heights[y * Posts + x])).ToVector3(), normal, new((float)x / Cells, (float)y / Cells), 0));
            }
        for (var y = 0; y < cells; y++)
            for (var x = 0; x < cells; x++)
            {
                uint i = (uint)(y * posts + x), below = i + (uint)posts;
                mesh.Indices.AddRange([i, i + 1, below + 1, i, below + 1, below]);
            }
        // A skirt around the edge hides the cracks between tiles of different detail.
        var depth = new Vector3(0, 0, -(spacing * 0.8f + 5));
        for (var side = 0; side < 4; side++)
        {
            var start = (uint)mesh.Vertices.Count;
            for (var k = 0; k < posts; k++)
            {
                var i = side switch { 0 => k, 1 => cells * posts + k, 2 => k * posts, _ => k * posts + cells };
                var v = mesh.Vertices[i];
                mesh.Vertices.Add(v);
                mesh.Vertices.Add(v with { Position = v.Position + depth });
            }
            for (var k = 0u; k < cells; k++)
            {
                var i = start + k * 2;
                mesh.Indices.AddRange([i, i + 1, i + 3, i, i + 3, i + 2]);
            }
        }
    }

    void AddBuildings(MeshData mesh, SceneTile tile, MapArea area, MapFeature feature, KnownBuildings? facts,
        MapTile map, IReadOnlySet<ShapeId> towers, bool foundations = true, float coarse = 0)
    {
        if (feature.Kind != GeometryKind.Polygon || feature.Flag("hide_3d")) return;
        var height = (float)feature.Number("render_height", 5);
        var bottom = (float)feature.Number("render_min_height");
        var color = feature.Text("colour");
        // A feature can hold many buildings. Outer rings and holes run in opposite directions.
        var polygon = new List<Vector2[]>();
        foreach (var part in feature.Parts)
        {
            if (part.Length < 3) continue;
            if (Area(part) > 0)
            {
                Add();
                polygon.Clear();
            }
            polygon.Add(part);
        }
        Add();

        void Add()
        {
            // A building belongs to one tile only, the one its middle is in.
            if (polygon.Count == 0 || towers.Contains(ShapeId.Of(polygon[0]))) return;
            var roofed = facts?.Roofs.GetValueOrDefault(polygon[0]);
            var outer = roofed?.Outline ?? polygon[0];
            if (outer.Length == 0 || !area.Owns(roofed?.Middle ?? MiddleOf(outer))) return;
            var roof = RoofIn(roofed, feature);
            var lowestRoof = LowestRoof(tile.Key);
            var before = mesh.Indices.Count;
            var windows = options.Render.BuildingWindows && facts is not null && facts.Uses.TryGetValue(polygon[0], out var known) ? BuildingWindows.For(known) : new(WindowStyle.None);
            List<Vector2[]> rings = outer == polygon[0] ? polygon : [outer, .. polygon.Skip(1)];
            try
            {
                if (coarse > 0)
                {
                    var outline = rings.Select(ring => Simplify(ring, coarse / (float)area.Tile.GroundSize)).Where(r => r.Length >= 3).ToList();
                    if (outline.Count > 0 && Area(outline[0]) > 0)
                        AddBuilding(mesh, tile, [.. outline.Select(ring => Array.ConvertAll(ring, area.ToTile))], height, bottom, color, windows, foundations: false, undersides: false, tags: roof, lowestRoof: lowestRoof);
                }
                else AddBuilding(mesh, tile, [.. rings.Select(ring => Array.ConvertAll(ring, area.ToTile))], height, bottom, color, windows, foundations, (ring, edge) => map.Covered.GetValueOrDefault((rings[ring], edge)), map.StandsOnAnother(polygon[0], bottom), tags: roof, lowestRoof: lowestRoof);
            }
            catch (Exception e)
            {
                // Without this one building, and not without the whole tile.
                mesh.Indices.RemoveRange(before, mesh.Indices.Count - before);
                log.LogWarning("A building in tile {Tile} was left out: {Reason}", tile.Key, e.Message);
            }
        }
    }

    /// <summary>How far the outlines of buildings in the simple picture may be off. Close to the camera they are exact.</summary>
    static float CoarseMetres(int zoom) => zoom switch { <= 14 => 4, 15 => 2, _ => 0 };

    /// <summary>Leaves out the corners of a ring that are closer than this to the line between those that stay.</summary>
    public static Vector2[] Simplify(Vector2[] ring, float tolerance)
    {
        // It starts at a corner that stays: the one furthest from the first.
        var start = Enumerable.Range(0, ring.Length).MaxBy(i => Vector2.DistanceSquared(ring[i], ring[0]));
        var kept = new List<Vector2> { ring[start] };
        var last = 0;
        for (var i = 1; i < ring.Length; i++)
        {
            var next = ring[(start + i + 1) % ring.Length];
            for (var k = last + 1; k <= i; k++)
            {
                if (Distance(ring[(start + k) % ring.Length], kept[^1], next) <= tolerance) continue;
                kept.Add(ring[(start + i) % ring.Length]);
                last = i;
                break;
            }
        }
        return [.. kept];

        static float Distance(Vector2 p, Vector2 a, Vector2 b)
        {
            var way = b - a;
            var t = way.LengthSquared() > 0 ? Math.Clamp(Vector2.Dot(p - a, way) / way.LengthSquared(), 0, 1) : 0;
            return Vector2.Distance(p, a + way * t);
        }
    }

    static float Area(Vector2[] ring)
    {
        float sum = 0;
        for (var i = 0; i < ring.Length; i++)
        {
            var a = ring[i] - ring[0];
            var b = ring[(i + 1) % ring.Length] - ring[0];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum;
    }

    public static void AddBuilding(MeshData mesh, SceneTile tile, List<Vector2[]> rings, float height, float bottom, string color, BuildingWindows windows, bool foundations = true,
        Func<int, int, List<CoveredPiece>?>? covered = null, bool onAnother = false, bool undersides = true, Roof? tags = null, float lowestRoof = 0)
    {
        if (rings.Count == 0) return;
        float low = float.MaxValue, sum = 0;
        foreach (var p in rings[0])
        {
            var h = tile.HeightAt(p.X, p.Y);
            low = Math.Min(low, h);
            sum += h;
        }
        var ground = sum / rings[0].Length;
        var top = ground + Math.Max(height, bottom + 1);
        var foot = bottom > 0 ? ground + bottom : low - 1;
        var shape = tags is null ? null : RoofBuilder.For(tags, rings, tile.Key.GroundSize, top - ground - bottom, lowestRoof);
        var (wall, foundation, roof) = RoofBuilder.Colors(tags, color, height, rings[0].Length, height - bottom);
        // Where the walls end.
        var eaves = shape is null ? top : Math.Max(top - shape.Height, bottom > 0 ? foot : ground);

        Vector3 At(Vector2 p, float altitude)
        {
            var (lat, lon) = tile.Key.ToGeo(p.X, p.Y);
            return tile.Frame.LlaToLtp(new(lat, lon, altitude)).ToVector3();
        }

        // Sheds and garages have no windows.
        var size = Math.Abs(Area(rings[0])) / 2 * tile.Key.GroundSize * tile.Key.GroundSize;
        var mayHaveWindows = windows.Style != WindowStyle.None && size > 40;
        var middle = bottom > 0 ? (foot + eaves) / 2 : Math.Min(ground + 2.5f, (foot + eaves) / 2);

        var tess = new Tess();
        for (var r = 0; r < rings.Count; r++)
        {
            var ring = rings[r];
            var contour = new ContourVertex[ring.Length];
            for (var i = 0; i < ring.Length; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Length];
                contour[i].Position = Corner(a, contour[i].Position);
                var from = At(a, foot);
                var to = At(b, foot);
                var along = to - from;
                if (along.LengthSquared() < 0.0025f) continue;
                var normal = Vector3.Normalize(new(-along.Y, along.X, 0));   // the building is always on the right
                if (covered?.Invoke(r, i) is { } pieces)
                {
                    AddPieces(a, b, along.Length(), normal, pieces);
                    // The edge of the roof stays above the wall, or it would show as a line on the wall in front.
                    if (pieces.Find(p => p is { From: 0, To: 1 } && p.Bottom < height && p.Top >= height) is { SetBack: > 0 } whole)
                    {
                        var back = Inwards(a, b) * whole.SetBack;
                        contour[i].Position = Corner(back, contour[i].Position);
                        var next = (i + 1) % ring.Length;
                        contour[next].Position = Corner(back, contour[next].Position);
                    }
                }
                else if (eaves > foot) AddWall(a, b, foot, eaves, along.Length(), normal);
                // The part below stands on ground of its own, which can be a little lower, and would leave a slit. So the
                // wall goes on for a metre behind it, and behind any wall that is in front of this one.
                if (onAnother)
                {
                    var back = Inwards(a, b) * (0.15f + (covered?.Invoke(r, i)?.Max(p => p.SetBack) ?? 0));
                    AddWall(a + back, b + back, foot - 1, foot, along.Length(), normal, plain: true);
                }
            }
            tess.AddContour(contour);
        }
        tess.Tessellate(WindingRule.EvenOdd);
        if (tess.Vertices is null) return;
        var first = (uint)mesh.Vertices.Count;
        if (shape is not null) shape.Add(mesh, (p, share) => At(p, eaves + (top - eaves) * share), wall, roof);
        else
        {
            foreach (var v in tess.Vertices)
                mesh.Vertices.Add(new(At(new(v.Position.X, v.Position.Y), top), Vector3.UnitZ, default, roof));
            for (var i = 0; i < tess.ElementCount * 3; i++) mesh.Indices.Add(first + (uint)tess.Elements[i]);
        }
        if (bottom > 0 && undersides)
        {
            // A part above the ground is seen from below too, and the inner sides of its walls are not drawn.
            first = (uint)mesh.Vertices.Count;
            foreach (var v in tess.Vertices)
                mesh.Vertices.Add(new(At(new(v.Position.X, v.Position.Y), foot), -Vector3.UnitZ, default, wall));
            for (var i = tess.ElementCount * 3 - 1; i >= 0; i--) mesh.Indices.Add(first + (uint)tess.Elements[i]);
        }

        static Vec3 Corner(Vector2 p, Vec3 moved) => new() { X = p.X + moved.X, Y = p.Y + moved.Y };

        // One metre into the building, from its wall.
        Vector2 Inwards(Vector2 a, Vector2 b) => Vector2.Normalize(new(a.Y - b.Y, b.X - a.X)) / (float)tile.Key.GroundSize;

        // A wall, or a part of one, with whole windows across it.
        void AddWall(Vector2 a, Vector2 b, float from, float to, float length, Vector3 normal, bool plain = false)
        {
            // Floors are counted from the ground up. A single row of windows belongs to the part of the wall that there is.
            var single = windows.Style is WindowStyle.Hall or WindowStyle.Church or WindowStyle.Stadium;
            var firstFloor = single ? Math.Max(ground, from) : ground;
            var floorHeight = windows.Floor((single ? to : eaves) - 0.3f - firstFloor);
            var hasWindows = mayHaveWindows && !plain && to - Math.Max(ground, from) > (windows.Style == WindowStyle.Hall ? 6 : 3);
            var across = !hasWindows ? 0 : windows.GoesOn ? Math.Max(1, (int)MathF.Round(length / windows.Width)) : (int)(length / windows.Width + 0.15f);
            var start = (uint)mesh.Vertices.Count;
            Span<float> levels = foundations && bottom <= 0 && from < middle && middle < to ? [from, middle, to] : [from, to];
            foreach (var altitude in levels)
            {
                var shade = foundations && bottom <= 0 && altitude < middle ? foundation : wall;
                var paint = across > 0 ? shade & 0x00FFFFFF | windows.Alpha << 24 : shade;
                var floor = (altitude - firstFloor) / floorHeight;
                mesh.Vertices.Add(new(At(a, altitude), normal, new(0, floor), paint));
                mesh.Vertices.Add(new(At(b, altitude), normal, new(across, floor), paint));
            }
            for (var i = start; i < start + 2 * (levels.Length - 1); i += 2) mesh.Indices.AddRange([i, i + 1, i + 3, i, i + 3, i + 2]);
        }

        // Cuts a wall into the pieces that are seen, which get windows of their own, and those behind another wall. The
        // other wall can end a little lower on a slope, so these are moved behind it and not left out.
        void AddPieces(Vector2 a, Vector2 b, float length, Vector3 normal, List<CoveredPiece> pieces)
        {
            const float sliver = 0.3f;
            float[] stops = [.. pieces.SelectMany(p => new[] { p.From, p.To }).Append(0).Append(1).Distinct().Order()];
            for (var i = 0; i + 1 < stops.Length; i++)
            {
                float left = stops[i], right = stops[i + 1], from = foot;
                Vector2 p = Vector2.Lerp(a, b, left), q = Vector2.Lerp(a, b, right);
                foreach (var hidden in pieces.Where(c => c.From <= left && c.To >= right).OrderBy(c => c.Bottom))
                {
                    float low = Math.Max(ground + hidden.Bottom, from), high = Math.Min(ground + hidden.Top, eaves);
                    if (high <= low) continue;
                    if (low - from > sliver) Piece(p, q, from, low, false);
                    else low = from;
                    if (eaves - high < sliver) high = eaves;
                    var back = Inwards(a, b) * hidden.SetBack;
                    Piece(p + back, q + back, low, high, true);
                    from = high;
                }
                if (eaves > from) Piece(p, q, from, eaves, false);

                void Piece(Vector2 p, Vector2 q, float low, float high, bool hidden) => AddWall(p, q, low, high, length * (right - left), normal, hidden);
            }
        }
    }
}
