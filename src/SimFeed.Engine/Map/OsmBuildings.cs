using System.Collections.Concurrent;
using System.Globalization;
using System.Xml;
using Microsoft.Extensions.Logging;
using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Map;

/// <summary>
/// A building in OpenStreetMap: the box around it, and what its tags say it is for. Or a bridge, with its structure, such
/// as "suspension".
/// </summary>
public sealed record OsmBuilding(Box Box, BuildingUse Use, bool HasShops, string Structure = "", Roof? Roof = null);

/// <summary>
/// The kinds of buildings and their roofs, straight from OpenStreetMap, for the map tiles close to a camera. The server for this is slow
/// and shared by everyone, so it gets one request at a time: first the tiles near a camera, and of those the newest. Its answers stay on disk, and nothing ever
/// waits for it.
/// </summary>
public sealed class OsmBuildings(EngineOptions options, TileDownloader downloader, ILogger log)
{
    const string Folder = "buildings-osm-2";
    /// <summary>
    /// Answers to the request from before it asked how bridges are built. They are asked for again, and used until then.
    /// </summary>
    const string OldFolder = "buildings-osm";
    /// <summary>A fast camera passes more tiles than the server answers. The oldest ones are dropped then.</summary>
    const int MaxWaiting = 40;
    /// <summary>Answers in memory. The others are read from disk again.</summary>
    const int MaxKept = 100;
    /// <summary>After an answer, after an error, and at most after many errors in a row.</summary>
    static readonly TimeSpan Rest = TimeSpan.FromSeconds(1), FirstPause = TimeSpan.FromSeconds(15), LongestPause = TimeSpan.FromMinutes(10);
    readonly string _url = options.Map.BuildingTypesUrl;
    readonly TimeSpan _maxAge = TimeSpan.FromDays(options.Map.CacheDays);
    readonly ConcurrentDictionary<TileKey, Lazy<Task<(IReadOnlyList<OsmBuilding>? Known, Task<IReadOnlyList<OsmBuilding>?>? Coming)>>> _tiles = new();
    readonly ConcurrentQueue<TileKey> _order = new();
    readonly List<(TileKey Key, bool Near, TaskCompletionSource<IReadOnlyList<OsmBuilding>?> Done)> _waiting = [];
    bool _working;

    /// <summary>
    /// What is known now, and for a tile that is near a camera, or wanted from far away, also the download that will bring
    /// more. That ends with null when the tile was dropped.
    /// </summary>
    public async Task<(IReadOnlyList<OsmBuilding>? Known, Task<IReadOnlyList<OsmBuilding>?>? Coming)> FindAsync(TileKey key, bool near, bool wanted, CancellationToken ct)
    {
        if (_url.Length == 0) return default;
        if (!near && !wanted && !_tiles.ContainsKey(key)) return (await StoredAsync(key), null);
        var entry = _tiles.GetOrAdd(key, k =>
        {
            _order.Enqueue(k);
            return new(() => StartAsync(k, near));
        });
        while (_tiles.Count > MaxKept && _order.TryDequeue(out var old)) _tiles.TryRemove(old, out _);
        var (known, coming) = await entry.Value.WaitAsync(ct);
        if (near && coming is { IsCompleted: false }) Hurry(key);
        return coming is { IsCompletedSuccessfully: true, Result: { } newer } ? (newer, null) : (known, coming);
    }

    /// <summary>Only reads the disk. What the server has to be asked for comes later. Until then, an old answer is better than a guess.</summary>
    async Task<(IReadOnlyList<OsmBuilding>? Known, Task<IReadOnlyList<OsmBuilding>?>? Coming)> StartAsync(TileKey key, bool near)
    {
        var known = await StoredAsync(key);
        if (known is not null && downloader.FreshFor(Folder, key, ".xml", _maxAge) > TimeSpan.Zero) return (known, null);
        var done = new TaskCompletionSource<IReadOnlyList<OsmBuilding>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_waiting)
        {
            _waiting.Add((key, near, done));
            if (_waiting.Count > MaxWaiting) Drop();
            if (!_working) _ = Task.Run(WorkAsync);
            _working = true;
        }
        return (known, done.Task);
    }

    /// <summary>The answer on disk, however old. Null when there is none.</summary>
    async Task<IReadOnlyList<OsmBuilding>?> StoredAsync(TileKey key) => await StoredAsync(Folder, key) ?? await StoredAsync(OldFolder, key);

    async Task<IReadOnlyList<OsmBuilding>?> StoredAsync(string folder, TileKey key)
    {
        try { return await downloader.StoredAsync(folder, key, ".xml", null, CancellationToken.None) is { Known: true } stored ? stored.Bytes is { } bytes ? Parse(bytes, key) : [] : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
        {
            log.LogWarning("The stored buildings of tile {Tile} cannot be read: {Reason}", key, e.Message);
            return null;
        }
    }

    /// <summary>A camera came near a tile that was only wanted from far away.</summary>
    void Hurry(TileKey key)
    {
        lock (_waiting)
        {
            var i = _waiting.FindIndex(w => w.Key == key && !w.Near);
            if (i < 0) return;
            var tile = _waiting[i];
            _waiting.RemoveAt(i);
            _waiting.Add(tile with { Near = true });
        }
    }

    void Drop()
    {
        var i = Math.Max(_waiting.FindIndex(w => !w.Near), 0);
        var (key, _, done) = _waiting[i];
        _waiting.RemoveAt(i);
        _tiles.TryRemove(key, out _);   // so that it can be asked for again
        done.SetResult(null);
    }

    async Task WorkAsync()
    {
        for (var failures = 0; ;)
        {
            (TileKey Key, bool Near, TaskCompletionSource<IReadOnlyList<OsmBuilding>?> Done) next;
            lock (_waiting)
            {
                _working = _waiting.Count > 0;
                if (!_working) return;
                var i = _waiting.FindLastIndex(w => w.Near);
                if (i < 0) i = _waiting.Count - 1;
                next = _waiting[i];
                _waiting.RemoveAt(i);
            }
            var pause = Rest;
            try
            {
                var bytes = await downloader.GetAsync(Folder, _url, next.Key, ".xml", _maxAge, CancellationToken.None, b => Parse(b, next.Key));
                next.Done.SetResult(bytes is null ? [] : Parse(bytes, next.Key));
                failures = 0;
            }
            catch (Exception e)
            {
                pause = TimeSpan.FromSeconds(Math.Min(FirstPause.TotalSeconds * Math.Pow(2, failures++), LongestPause.TotalSeconds));
                log.LogInformation("OpenStreetMap does not say yet what the buildings of tile {Tile} are for, so that is guessed from the map. The next request is in {Pause} s: {Reason}", next.Key, pause.TotalSeconds, e.Message);
                lock (_waiting) _waiting.Insert(0, next with { Near = false });   // the others first, in case it is this tile's fault
            }
            await Task.Delay(pause);
        }
    }

    /// <summary>Reads an Overpass answer in XML with a box around each building ("out tags bb").</summary>
    public static IReadOnlyList<OsmBuilding> Parse(byte[] data, TileKey key)
    {
        var result = new List<OsmBuilding>();
        var tags = new Dictionary<string, string>();
        Box? box = null;
        using var xml = XmlReader.Create(new MemoryStream(data));
        while (xml.Read())
        {
            if (xml.NodeType == XmlNodeType.Element)
                switch (xml.Name)
                {
                    case "way" or "relation": tags.Clear(); box = null; break;
                    case "bounds":
                        var (west, north) = key.FromGeo(Number("maxlat"), Number("minlon"));
                        var (east, south) = key.FromGeo(Number("minlat"), Number("maxlon"));
                        box = new(new((float)west, (float)north), new((float)east, (float)south));
                        break;
                    case "tag": tags[xml.GetAttribute("k")!] = xml.GetAttribute("v")!; break;
                    // The server ran out of time or memory, and the list is not complete.
                    case "remark": throw new InvalidDataException(xml.ReadElementContentAsString().Trim());
                }
            else if (xml.NodeType == XmlNodeType.EndElement && xml.Name is "way" or "relation" && box is { } b)
            {
                var (use, shops) = UseOf(tags);
                if (tags.TryGetValue("bridge:structure", out var structure)) result.Add(new(b, use, false, structure));
                else if (Roof.Of(tags) is var roof && (use != BuildingUse.Unknown || shops || roof is not null)) result.Add(new(b, use, shops, Roof: roof));
            }
        }
        return result;

        double Number(string name) => double.Parse(xml.GetAttribute(name)!, CultureInfo.InvariantCulture);
    }

    public static (BuildingUse Use, bool HasShops) UseOf(IReadOnlyDictionary<string, string> tags)
    {
        string Tag(string name) => tags.GetValueOrDefault(name, "");
        var use = Tag("building") switch
        {
            "church" or "cathedral" or "chapel" or "mosque" or "synagogue" or "temple" or "shrine" or "religious" => BuildingUse.Worship,
            "stadium" or "grandstand" => BuildingUse.Stadium,
            "house" or "detached" or "semidetached_house" or "semi" or "terrace" or "bungalow" or "cabin" or "farm" or "villa" or "static_caravan" => BuildingUse.House,
            "apartments" or "residential" or "dormitory" or "hotel" => BuildingUse.Apartments,
            "office" or "commercial" or "government" => BuildingUse.Offices,
            "school" or "university" or "college" or "kindergarten" or "hospital" or "public" or "civic" or "train_station" or "museum" => BuildingUse.Public,
            "retail" or "supermarket" or "kiosk" => BuildingUse.Shop,
            "industrial" or "warehouse" or "factory" or "manufacture" or "sports_hall" or "sports_centre" or "riding_hall" or "depot" => BuildingUse.Industry,
            "parking" => BuildingUse.Parking,
            "garage" or "garages" or "carport" or "roof" or "shed" or "hut" or "barn" or "farm_auxiliary" or "stable" or "sty" or "cowshed" or "greenhouse" or "hangar" or "silo"
                or "storage_tank" or "service" or "bunker" or "ruins" or "transformer_tower" or "water_tower" or "container" or "canopy" or "bridge" => BuildingUse.Bare,
            _ => BuildingUse.Unknown,
        };
        if (Tag("amenity") == "place_of_worship") use = BuildingUse.Worship;
        else if (Tag("leisure") == "stadium") use = BuildingUse.Stadium;
        else if (Tag("bridge:support").Length > 0) use = BuildingUse.Bare;
        else if (use == BuildingUse.Unknown)
            use = Tag("amenity") switch
            {
                "parking" => BuildingUse.Parking,
                "school" or "university" or "college" or "kindergarten" or "hospital" or "library" or "townhall" => BuildingUse.Public,
                _ => Tag("man_made") is "storage_tank" or "silo" or "gasometer" or "chimney" ? BuildingUse.Bare
                    : Tag("office").Length > 0 ? BuildingUse.Offices
                    : Tag("shop").Length > 0 ? BuildingUse.Shop
                    : BuildingUse.Unknown,
            };
        return (use, Tag("shop").Length > 0);
    }
}
