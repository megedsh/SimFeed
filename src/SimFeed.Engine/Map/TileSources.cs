using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Map;

/// <summary>A tile, and which one it is: sometimes a larger one around the place that was asked for.</summary>
public sealed record FoundTile(byte[] Bytes, TileKey Key, TileSource Source);

/// <summary>
/// Sources for one kind of tile, in order. The first that has the tile wins. A source that fails is left alone for a
/// while, longer each time, but what it gave before is still used from disk.
/// </summary>
public sealed class TileSources(string kind, List<TileSource> configured, TileSource builtIn, TimeSpan? maxAge, TileDownloader downloader, ILogger log)
{
    /// <summary>How many times larger tiles are tried when no source has the right one.</summary>
    const int StepsUp = 5;
    static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(20), LongestPause = TimeSpan.FromMinutes(10);

    sealed class Health
    {
        public long PausedUntil;
        public int Failures;
    }

    readonly IReadOnlyList<TileSource> _sources = configured.Count > 0 ? configured : [builtIn];
    readonly ConcurrentDictionary<TileSource, Health> _health = new();

    public int MaxZoom => _sources.Max(s => s.MaxZoom);

    /// <summary>Null when no source has anything here. Throws when that is unknown, because a source did not answer.</summary>
    public async Task<FoundTile?> GetAsync(TileKey key, CancellationToken ct)
    {
        Exception? failure = null;
        for (var zoom = key.Z; zoom >= Math.Max(0, key.Z - StepsUp); zoom--)
        {
            var k = key.Up(zoom);
            foreach (var source in _sources.Where(s => zoom <= s.MaxZoom))
            {
                try
                {
                    if (await FromAsync(source, k, ct) is { } bytes) return new(bytes, k, source);
                }
                catch (Exception e) when (!ct.IsCancellationRequested) { failure = e; }
            }
        }
        return failure is null ? null : throw new IOException($"No {kind} source answered. {failure.Message}", failure);
    }

    /// <summary>Only the tile itself, and how much longer it may be used without asking again. Null when no source has it.</summary>
    public async Task<(byte[] Bytes, TimeSpan FreshFor)?> GetExactAsync(TileKey key, CancellationToken ct)
    {
        Exception? failure = null;
        foreach (var source in _sources.Where(s => key.Z <= s.MaxZoom))
        {
            try
            {
                if (await FromAsync(source, key, ct) is { } bytes) return (bytes, downloader.FreshFor(FolderOf(source), key, ".tile", maxAge));
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { failure = e; }
        }
        return failure is null ? null : throw new IOException($"No {kind} source answered. {failure.Message}", failure);
    }

    string FolderOf(TileSource source) => $"{kind}-{string.Concat(source.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'))}";

    async Task<byte[]?> FromAsync(TileSource source, TileKey key, CancellationToken ct)
    {
        var folder = FolderOf(source);
        var health = _health.GetOrAdd(source, _ => new());
        if (Stopwatch.GetTimestamp() < Volatile.Read(ref health.PausedUntil))
            return await downloader.StoredAsync(folder, key, ".tile", null, ct) is { Known: true } stored ? stored.Bytes : throw new IOException($"{source.Name} is paused after an error.");
        try
        {
            var bytes = await (source.KeepOnDisk
                ? downloader.GetAsync(folder, source.Url, key, ".tile", maxAge, ct)
                : downloader.GetUnstoredAsync(folder, source.Url, key, ct));
            health.Failures = 0;
            return bytes;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Several tiles often fail together. That counts as one failure.
            var until = Volatile.Read(ref health.PausedUntil);
            if (Stopwatch.GetTimestamp() >= until && Interlocked.CompareExchange(ref health.PausedUntil, long.MaxValue, until) == until)
            {
                var pause = TimeSpan.FromSeconds(Math.Min(LongestPause.TotalSeconds, FirstPause.TotalSeconds * Math.Pow(2, health.Failures++)));
                Volatile.Write(ref health.PausedUntil, Stopwatch.GetTimestamp() + (long)(pause.TotalSeconds * Stopwatch.Frequency));
                log.LogWarning("The {Kind} source {Source} does not answer, so it is not asked for {Pause} s: {Reason}", kind, source.Name, pause.TotalSeconds, e.Message);
            }
            throw;
        }
    }

    /// <summary>What has to be shown in the video for all sources in use.</summary>
    public static string Credits(EngineOptions o)
    {
        IEnumerable<TileSource> Used(List<TileSource> list, TileSource builtIn) => list.Count > 0 ? list : [builtIn];
        var all = Used(o.Map.Sources, MapOptions.BuiltIn).Concat(o.Imagery.Enabled ? Used(o.Imagery.Sources, ImageryOptions.BuiltIn) : []).Concat(Used(o.Elevation.Sources, ElevationOptions.BuiltIn));
        return string.Join('\n', all.Select(s => s.Credit).Where(c => c.Length > 0).Distinct());
    }
}
