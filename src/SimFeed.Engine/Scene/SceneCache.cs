using System.Diagnostics;
using System.Numerics;
using Microsoft.Extensions.Logging;
using NavigationToolkit.Interfaces;
using NavigationToolkit.Model.Ecef;
using NavigationToolkit.Model.LocalTangentPlane;
using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Scene;

/// <summary>Something that drives: a bridge below it counts as the ground.</summary>
public readonly record struct Rider(double Heading, double Altitude);

/// <summary>What a camera needs from the scene.</summary>
public readonly record struct SceneView(ILtpConversionContext Camera, Vector3 Forward, float TanHalfWidth, float TanHalfHeight)
{
    /// <summary>A small video cannot show as much detail as full HD, so everything counts as further away.</summary>
    public double Pixels { get; init; } = 1;
    /// <summary>Metres to where haze hides everything.</summary>
    public double Sight { get; init; } = 20_000;
}

/// <summary>
/// Chooses, loads and forgets tiles. All cameras in all worlds share them, because the ground is the same for everyone.
/// Everything except loading runs on the render thread.
/// </summary>
public sealed class SceneCache : IDisposable
{
    const int RootZoom = 8, Workers = 6, SkylineWorkers = 4;
    /// <summary>The largest share of the memory that far buildings may take.</summary>
    const double SkylineShare = 0.25;

    readonly EngineOptions _options;
    readonly int _finestZoom;
    readonly Dictionary<TileKey, SceneTile> _tiles = [];
    readonly Dictionary<TileKey, (EcefPosition Center, TileSpace? Space, double Altitude)> _bounds = [];
    readonly TileLoader _loader, _skylineLoader;
    long _selection;
    readonly Skyline _skyline;
    readonly IDisposable _meter;
    readonly CancellationTokenSource _stop = new();
    // One processor stays free for the video.
    readonly BackgroundScheduler _threads;

    public SceneCache(EngineOptions options, TileBuilder builder, Throughput throughput, ILogger<SceneCache> log)
        : this(options, builder.FinestZoom, builder.BuildAsync, builder.BuildSkylineAsync, throughput, log) { }

    public SceneCache(EngineOptions options, int finestZoom, Func<TileKey, CancellationToken, Task<SceneTile>> build,
        Func<TileKey, CancellationToken, Task<SceneTile>> buildSkyline, Throughput throughput, ILogger<SceneCache> log)
    {
        (_options, _finestZoom) = (options, finestZoom);
        _threads = new("SimFeed tiles", Math.Clamp(Environment.ProcessorCount - 1, 1, Workers), yields: options.Render.DrawsSimply);
        _loader = new(build, Workers, _threads, log, _stop.Token);
        _skylineLoader = new(buildSkyline, SkylineWorkers, _threads, log, _stop.Token);
        _skyline = new(_skylineLoader, options.Render.DrawsSimply);
        _meter = throughput.Meter("Tiles built", () => (_loader.Built + _skylineLoader.Built, _loader.Failed + _skylineLoader.Failed), "failed");
    }

    public int Count => _tiles.Count;
    public int Pending => _loader.Pending + _skylineLoader.Pending;
    public long GpuBytes => _groundBytes + _skyline.GpuBytes;
    long _groundBytes;
    /// <summary>1 is the configured detail. Lower while the view does not fit in the memory.</summary>
    public double DetailScale { get; private set; } = 1;
    /// <summary>How many tiles the last view needs in full detail, and how many of those are not there yet. Only what it can see.</summary>
    public int Wanted => _wanted + _skyline.Wanted;
    public int Missing => _missing + _skyline.Missing;
    int _wanted, _missing;
    long _fittedAt = Stopwatch.GetTimestamp();

    /// <summary>Uploads finished tiles for up to the given time, and at least one.</summary>
    public void Upload(Action<SceneTile> upload, Action<SceneTile> release, double milliseconds)
    {
        var started = Stopwatch.GetTimestamp();
        while (_loader.TryTake(out var tile))
        {
            upload(tile);
            if (_tiles.Remove(tile.Key, out var old))
            {
                _groundBytes -= old.GpuBytes;
                release(old);
            }
            tile.LastUsed = started;
            _tiles[tile.Key] = tile;
            _groundBytes += tile.GpuBytes;
            _bounds[tile.Key] = (tile.Frame.EcefOrigin, tile.Space, tile.Frame.Origin.Altitude);   // still true after the tile is forgotten
            _loader.Done(tile.Key);
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > milliseconds) break;
        }
        started = Stopwatch.GetTimestamp();
        while (_skylineLoader.TryTake(out var far))
        {
            upload(far);
            _skyline.Add(far, release);
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > milliseconds / 2) break;
        }
        var budget = _options.Render.SceneMemoryMb * 1024L * 1024L;
        _skyline.Trim((long)(budget * SkylineShare), release);
        budget -= _skyline.GpuBytes;
        FitDetail(budget);
        if (_groundBytes <= budget) return;
        // Tiles that were just out of sight are kept for a quick turn, but not when far too many are loaded.
        var keep = _groundBytes > budget * 1.25 ? 0.5 : 3;
        foreach (var tile in _tiles.Values.OrderBy(t => t.LastUsed).ToList())
        {
            if (_groundBytes <= budget || Stopwatch.GetElapsedTime(tile.LastUsed).TotalSeconds < keep) break;
            _tiles.Remove(tile.Key);
            _groundBytes -= tile.GpuBytes;
            release(tile);
        }
    }

    /// <summary>When the view itself needs more memory than there is, detail starts closer to the camera.</summary>
    void FitDetail(long budget)
    {
        if (Stopwatch.GetElapsedTime(_fittedAt).TotalSeconds < 3) return;
        _fittedAt = Stopwatch.GetTimestamp();
        var used = _tiles.Values.Where(t => Stopwatch.GetElapsedTime(t.LastUsed).TotalSeconds < 0.5).Sum(t => t.GpuBytes);
        // Memory grows with the square of the detail, so one step is about enough, also when a second camera starts.
        if (used > budget * 0.95) DetailScale = Math.Max(DetailScale * Math.Clamp(Math.Sqrt(budget * 0.8 / used), 0.5, 0.92), 0.3);
        else if (used < budget * 0.6) DetailScale = Math.Min(DetailScale * 1.05, 1);
    }

    public void ReleaseAll(Action<SceneTile> release)
    {
        foreach (var t in _tiles.Values) release(t);
        _tiles.Clear();
        _groundBytes = 0;
        _skyline.ReleaseAll(release);
    }

    /// <summary>The best loaded tiles that cover the view, and requests for the ones that should replace them.</summary>
    public void Select(in SceneView view, List<DrawnTile> result, List<SkylinePart> skyline)
    {
        result.Clear();
        skyline.Clear();
        _wanted = _missing = 0;
        _skyline.Begin();
        var lla = view.Camera.Origin;
        var ground = GroundAltitude(lla.Latitude, lla.Longitude) ?? Math.Min(lla.Altitude, 0);
        var horizon = view.Sight;
        var here = TileKey.At(lla.Latitude, lla.Longitude, RootZoom);
        var reach = (int)Math.Ceiling(horizon / here.GroundSize);
        var n = 1 << RootZoom;
        var partial = new List<DrawnTile>();
        for (var y = Math.Max(0, here.Y - reach); y <= Math.Min(n - 1, here.Y + reach); y++)
            for (var dx = -reach; dx <= reach; dx++)
            {
                partial.Clear();
                _holes.Clear();
                Cover(new(RootZoom, ((here.X + dx) % n + n) % n, y), null, view, ground, horizon, partial);
                result.AddRange(partial);
            }
        _selection++;
        foreach (var (tile, _) in result) tile.Selected = _selection;
        var camera = view.Camera;
        Vector3 Away(TileKey key) => camera.EcefToLtp(Bounds(key, ground).Center).ToVector3();
        foreach (var (tile, part) in result)
            if (tile.Key.Z < TileBuilder.TownZoom && part.Z <= TileBuilder.TownZoom) _skyline.Cover(part, view, Away, skyline);
    }

    enum Coverage { Whole, HolesOutOfSight, Holes }

    /// <summary>The places without a tile, of the part of the world that <see cref="Cover"/> is at.</summary>
    readonly List<TileKey> _holes = [];

    /// <summary>Tells whether the tiles that were added leave holes.</summary>
    Coverage Cover(TileKey key, TileSpace? parent, in SceneView view, double ground, double horizon, List<DrawnTile> result)
    {
        var (center, known, altitude) = Bounds(key, ground);
        var space = known ?? parent?.Part(key) ?? TileSpace.Unknown(key);
        var radius = key.GroundSize * 0.75;
        var away = view.Camera.EcefToLtp(center);
        var distance = Math.Max(away.Length() - radius, 0);
        if (distance > horizon) return Coverage.Whole;

        // A long lens needs the same detail as standing closer, but only where it looks.
        var visible = space.InView(view, away.ToVector3());
        // What is behind the camera stays coarser, but good enough for a quick turn.
        var effective = distance * view.Pixels * (visible ? Math.Min(1, view.TanHalfWidth / 0.577) : 2.5);
        // A long lens low over the ground sees kilometres of it squeezed into a few rows, where the finest detail is lost.
        if (visible) effective *= Math.Clamp(Math.Sqrt(0.2 * distance / Math.Max(Math.Max(Math.Abs(away.Up), space.Relief), 1)), 1, 2);
        var split = key.Z < _finestZoom && effective < key.GroundSize * _options.Render.Detail * DetailScale;
        // Large and near tiles first, so that something is there quickly and then gets sharper. Behind the camera, it can wait.
        // The 50 m put the large ones first also right below the camera.
        var priority = (effective + 50) / key.GroundSize + (visible ? 0 : 1);

        if (split)
        {
            int start = result.Count, firstHole = _holes.Count;
            var worst = Coverage.Whole;
            for (var i = 0; i < 4; i++)
                if (Cover(key.Child(i), space, view, altitude, horizon, result) is var c && c > worst) worst = c;
            _tiles.TryGetValue(key, out var self);
            // Every second size is enough to fill in until the right one is there. The camera soon needs a new tile next to
            // these, so what can fill in for it stays, although it is not drawn now.
            var fillsIn = key.Z % 2 == 0;
            if (worst == Coverage.Whole)
            {
                if (fillsIn && self is not null) self.LastUsed = Stopwatch.GetTimestamp();
                return worst;
            }
            if (fillsIn) Ask(key, priority);
            if (key.Z < TileBuilder.TownZoom)
            {
                if (result.Count == start)
                {
                    _holes.RemoveRange(firstHole, _holes.Count - firstHole);
                    _holes.Add(key);
                }
                if (self is null) return worst;
                // Only the holes get the coarse ground. One missing tile at the horizon must not blur everything up to the camera.
                self.LastUsed = Stopwatch.GetTimestamp();
                for (var i = firstHole; i < _holes.Count; i++) result.Add(new(self, _holes[i]));
            }
            else
            {
                // What is in sight stays sharp while something beside or behind the camera loads.
                if (worst == Coverage.HolesOutOfSight || self is null) return worst;
                // These have buildings, which cannot be cut into parts.
                result.RemoveRange(start, result.Count - start);
                Use(self, result);
            }
            _holes.RemoveRange(firstHole, _holes.Count - firstHole);
            return Coverage.Whole;
        }
        if (visible)
        {
            _wanted++;
            if (!_tiles.ContainsKey(key)) _missing++;
        }
        Ask(key, priority);
        if (_tiles.TryGetValue(key, out var tile) ? Use(tile, result) : Smaller(key, result)) return Coverage.Whole;
        _holes.Add(key);
        return visible ? Coverage.Holes : Coverage.HolesOutOfSight;
    }

    /// <summary>Until a large tile is loaded, the smaller ones that are still there fill its place.</summary>
    bool Smaller(TileKey key, List<DrawnTile> result)
    {
        if (key.Z >= _finestZoom) return false;
        var start = result.Count;
        for (var i = 0; i < 4; i++)
        {
            var child = key.Child(i);
            if (_tiles.TryGetValue(child, out var tile) ? Use(tile, result) : key.Z >= TileBuilder.TownZoom && Smaller(child, result)) continue;
            result.RemoveRange(start, result.Count - start);
            return false;
        }
        return true;
    }

    static bool Use(SceneTile tile, List<DrawnTile> result)
    {
        tile.LastUsed = Stopwatch.GetTimestamp();
        result.Add(new(tile));
        return true;
    }

    void Ask(TileKey key, double priority)
    {
        // Wanted is as good as used. Otherwise a tile that waits for its turn is forgotten and built again.
        if (_tiles.TryGetValue(key, out var tile)) tile.LastUsed = Stopwatch.GetTimestamp();
        if (tile is null || tile.IsStale) _loader.Ask(key, priority);
    }

    /// <summary>A tile that was never loaded is taken to be as high as the larger one around it, whose space it gets.</summary>
    (EcefPosition Center, TileSpace? Space, double Altitude) Bounds(TileKey key, double ground)
    {
        if (_tiles.TryGetValue(key, out var tile)) return (tile.Frame.EcefOrigin, tile.Space, tile.Frame.Origin.Altitude);
        if (!_bounds.TryGetValue(key, out var b) || b.Space is null && Math.Abs(b.Altitude - ground) > 1)
        {
            if (_bounds.Count > 20000) _bounds.Clear();
            var (lat, lon) = key.ToGeo(0.5, 0.5);
            _bounds[key] = b = (LocalFrames.Converter.LlaToEcef(new(lat, lon, ground)), null, ground);
        }
        return b;
    }

    /// <summary>Whether a sphere touches the cone around the view. Its position is relative to the camera.</summary>
    public static bool InView(in SceneView view, Vector3 away, double radius)
    {
        var distance = (double)away.Length();
        if (distance <= radius) return true;
        var along = Vector3.Dot(away, view.Forward) / distance;
        var half = Math.Atan(Math.Sqrt(view.TanHalfWidth * view.TanHalfWidth + view.TanHalfHeight * view.TanHalfHeight));
        return Math.Acos(Math.Clamp(along, -1, 1)) < half + Math.Asin(radius / distance);
    }

    /// <summary>The height of the ground as it is drawn, above the ellipsoid. Null when nothing is loaded there yet.</summary>
    public double? GroundAltitude(double latitude, double longitude, Rider? rider = null)
    {
        for (var z = _finestZoom; z >= RootZoom; z--)
        {
            var key = TileKey.At(latitude, longitude, z);
            if (!_tiles.TryGetValue(key, out var tile)) continue;
            var (u, v) = key.FromGeo(latitude, longitude);
            return rider is { } r && tile.DeckAt(u, v, r.Heading, r.Altitude) is { } deck ? deck : tile.HeightAt(u, v);
        }
        return null;
    }

    /// <summary>
    /// The height of the ground in the picture of the last <see cref="Select"/>. Far away, coarser tiles are drawn than
    /// the finest that is loaded, and their ground can be higher. Null where that picture has no tile.
    /// </summary>
    public double? DrawnGround(double latitude, double longitude, Rider? rider = null) => GroundOf(_tiles, _selection, _finestZoom, latitude, longitude, rider);

    public static double? GroundOf(IReadOnlyDictionary<TileKey, SceneTile> tiles, long selection, int finestZoom, double latitude, double longitude, Rider? rider = null)
    {
        for (var z = finestZoom; z >= RootZoom; z--)
        {
            var key = TileKey.At(latitude, longitude, z);
            if (!tiles.TryGetValue(key, out var tile) || tile.Selected != selection) continue;
            var (u, v) = key.FromGeo(latitude, longitude);
            return rider is { } r && tile.DeckAt(u, v, r.Heading, r.Altitude) is { } deck ? deck : tile.HeightAt(u, v);
        }
        return null;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _threads.Dispose();
    }
}
