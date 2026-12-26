using System.Diagnostics;
using System.Numerics;
using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Scene;

/// <summary>Buildings of one map tile, to be drawn from the tallest down to a number of triangle corners.</summary>
public readonly record struct SkylinePart(SceneTile Tile, int IndexCount);

/// <summary>
/// The buildings that stand where the ground is too far away, or not loaded yet, to have its own. A tower is visible
/// long after the streets around it are not, so these do not depend on the detail of the ground. How many are drawn
/// changes smoothly with the distance, and never with a tile that comes or goes.
/// </summary>
sealed class Skyline(TileLoader loader, bool simple)
{
    /// <summary>Lower ones never matter from far away.</summary>
    public const float LowestBuilding = 7;
    /// <summary>Height by distance of the smallest building that is worth drawing: one or two pixels in full HD, and twice that in the simple picture.</summary>
    readonly double _smallestAngle = simple ? 0.0018 : 0.0009;
    /// <summary>Haze leaves almost nothing of a building at this share of the sight.</summary>
    const double Fades = 0.9;
    /// <summary>Metres. From high up one sees further, but only the tallest towers, and each square costs a download.</summary>
    const double Furthest = 30_000;
    /// <summary>Behind the camera, only this far, for a quick turn or for zooming out.</summary>
    const double Around = 5000;

    readonly Dictionary<TileKey, SceneTile> _tiles = [];

    public long GpuBytes { get; private set; }
    public int Count => _tiles.Count;
    public int Wanted { get; private set; }
    public int Missing { get; private set; }

    public TileSpace? SpaceOf(TileKey key) => _tiles.TryGetValue(key, out var t) ? t.Space : null;

    public void Add(SceneTile tile, Action<SceneTile> release)
    {
        if (_tiles.Remove(tile.Key, out var old)) Forget(old, release);
        tile.LastUsed = Stopwatch.GetTimestamp();
        _tiles[tile.Key] = tile;
        GpuBytes += tile.GpuBytes;
        loader.Done(tile.Key);
    }

    /// <summary>Forgets what was not seen for the longest time, when all of it needs more than its share of the memory.</summary>
    public void Trim(long budget, Action<SceneTile> release)
    {
        if (GpuBytes <= budget) return;
        foreach (var tile in _tiles.Values.OrderBy(t => t.LastUsed).ToList())
        {
            if (GpuBytes <= budget || Stopwatch.GetElapsedTime(tile.LastUsed).TotalSeconds < 3) break;
            _tiles.Remove(tile.Key);
            Forget(tile, release);
        }
    }

    void Forget(SceneTile tile, Action<SceneTile> release)
    {
        GpuBytes -= tile.GpuBytes;
        release(tile);
    }

    public void ReleaseAll(Action<SceneTile> release)
    {
        foreach (var t in _tiles.Values) release(t);
        _tiles.Clear();
        GpuBytes = 0;
    }

    public void Begin() => Wanted = Missing = 0;

    /// <summary>Adds the buildings on a piece of ground that has none of its own.</summary>
    public void Cover(TileKey key, in SceneView view, Func<TileKey, Vector3> away, List<SkylinePart> result)
    {
        if (key.Z >= TileBuilder.TownZoom)
        {
            Choose(key, view, away(key), result);
            return;
        }
        for (var i = 0; i < 4; i++)
        {
            var child = key.Child(i);
            var foot = away(child);
            var distance = foot.Length() - child.GroundSize * 0.75;
            if (distance > Math.Min(view.Sight * Fades, Furthest)) continue;
            if (distance > Around && !SceneCache.InView(view, foot, child.GroundSize * 0.75 + 900)) continue;
            Cover(child, view, away, result);
        }
    }

    void Choose(TileKey key, in SceneView view, Vector3 foot, List<SkylinePart> result)
    {
        _tiles.TryGetValue(key, out var tile);
        var visible = (tile?.Space ?? TileSpace.Unknown(key)).InView(view, foot);
        var distance = Math.Max(foot.Length() - key.GroundSize * 0.75, 0);
        if (!visible && distance > Around) return;
        // A long lens sees further.
        var effective = distance * view.Pixels * Math.Min(1, view.TanHalfWidth / 0.577);
        if (tile is null || tile.IsStale) loader.Ask(key, effective + (visible ? 0 : 50_000));
        if (visible)
        {
            Wanted++;
            if (tile is null) Missing++;
        }
        if (tile is null) return;
        tile.LastUsed = Stopwatch.GetTimestamp();
        if (visible && tile.CountAbove(effective * _smallestAngle) is > 0 and var count) result.Add(new(tile, count));
    }
}
