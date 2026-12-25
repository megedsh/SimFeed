using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Map;

/// <summary>
/// Downloads tiles and keeps them on disk, so that a visited place also works offline. A tile is used for as long as its
/// server says (Cache-Control, Expires). After that, the server is asked if it changed (ETag, Last-Modified), and only a
/// changed tile is downloaded again.
/// </summary>
public sealed class TileDownloader
{
    public const string ClientName = "SimFeed.Tiles";
    readonly EngineOptions _options;
    readonly IHttpClientFactory _http;
    readonly ILogger<TileDownloader> _log;
    /// <summary>A stored tile whose time is over is used anyway when its server has not answered by then.</summary>
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    /// <summary>After an error, stored tiles are used for this long without asking the server.</summary>
    static readonly TimeSpan RestAfterError = TimeSpan.FromSeconds(10);
    /// <summary>A server that asks for a longer rest than this is tried again anyway, so that one wrong header does not end the map for days.</summary>
    static readonly TimeSpan LongestRest = TimeSpan.FromHours(1);
    long _downloaded, _failed;

    /// <summary>
    /// A stored tile that may be used while it is checked is not checked more often than this. OpenStreetMap often sends
    /// tiles whose time is over when they arrive.
    /// </summary>
    static readonly TimeSpan BetweenChecks = TimeSpan.FromMinutes(5);

    /// <summary>
    /// What the server said about keeping a tile. It is in a small file next to the tile. Until UsableUntil, an old tile may
    /// still be shown while the server is asked if it changed (stale-while-revalidate).
    /// </summary>
    sealed record Terms(DateTimeOffset? FreshUntil, DateTimeOffset? UsableUntil, string? ETag, DateTimeOffset? LastModified);

    /// <summary>Bytes is null when the stored tile is still the right one.</summary>
    sealed record Reply(byte[]? Bytes, Terms Terms, bool MayStore);

    /// <summary>Servers that are left alone for now. All requests wait when the server asked for it, or else only those for a stored tile.</summary>
    readonly ConcurrentDictionary<string, (DateTimeOffset Until, bool Asked)> _resting = new();

    public TileDownloader(EngineOptions options, IHttpClientFactory http, Throughput throughput, ILogger<TileDownloader> log)
    {
        (_options, _http, _log) = (options, http, log);
        throughput.Meter("Tiles downloaded", () => (Interlocked.Read(ref _downloaded), Interlocked.Read(ref _failed)), "failed");
    }

    /// <summary>Downloads that are running, so that everyone who needs the same tile waits for the same one.</summary>
    readonly ConcurrentDictionary<string, Lazy<Task<byte[]>>> _running = new();

    readonly ConcurrentDictionary<string, Lazy<Task<Reply>>> _inMemory = new();
    readonly ConcurrentQueue<string> _memoryOrder = new();

    /// <summary>The same as GetAsync, but nothing is written to disk. The last few tiles stay in memory.</summary>
    public async Task<byte[]?> GetUnstoredAsync(string kind, string urlTemplate, TileKey key, CancellationToken ct)
    {
        var id = $"{kind}/{key}";
        if (_inMemory.TryGetValue(id, out var kept) && kept.Value is { IsCompletedSuccessfully: true, Result.Terms.FreshUntil: { } until } && until <= DateTimeOffset.UtcNow)
            _inMemory.TryRemove(new(id, kept));
        var entry = _inMemory.GetOrAdd(id, _ =>
        {
            _memoryOrder.Enqueue(id);
            return new(() => DownloadAsync(Address(urlTemplate, key), null));
        });
        while (_inMemory.Count > 128 && _memoryOrder.TryDequeue(out var old)) _inMemory.TryRemove(old, out var _);
        try { return Content((await entry.Value.WaitAsync(ct)).Bytes!); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _inMemory.TryRemove(id, out var _);   // try again next time
            throw;
        }
    }

    static string Address(string template, TileKey key)
    {
        var (north, west) = key.ToGeo(0, 0);
        var (south, east) = key.ToGeo(1, 1);
        return template.Replace("{z}", $"{key.Z}").Replace("{x}", $"{key.X}").Replace("{y}", $"{key.Y}")
            .Replace("{south}", Degrees(south)).Replace("{west}", Degrees(west)).Replace("{north}", Degrees(north)).Replace("{east}", Degrees(east));
        static string Degrees(double d) => d.ToString("0.000000", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The tile's bytes, or null when the server says that there is no such tile. What the check throws at is not kept.
    /// The age counts only when the server does not say how long a tile may be used, and null is forever.
    /// </summary>
    public async Task<byte[]?> GetAsync(string kind, string urlTemplate, TileKey key, string extension, TimeSpan? maxAge, CancellationToken ct, Action<byte[]>? check = null)
    {
        var url = Address(urlTemplate, key);
        if (!url.Contains("://")) return File.Exists(url) ? Content(await File.ReadAllBytesAsync(url, ct)) : null;   // a folder of the user's own
        var path = PathOf(kind, key, extension);
        if (FreshFor(path, maxAge) > TimeSpan.Zero) return Content(await File.ReadAllBytesAsync(path, ct));
        var usable = File.Exists(path) && TermsOf(path)?.UsableUntil > DateTimeOffset.UtcNow;
        if (usable && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < BetweenChecks) return Content(await File.ReadAllBytesAsync(path, ct));
        // Not cancelled with one of the callers, because others may wait for it too.
        var download = _running.GetOrAdd(path, _ => new(() => DownloadToAsync(url, path, check)));
        if (usable)
        {
            var old = await File.ReadAllBytesAsync(path, ct);
            _ = download.Value.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);   // for the next one who asks
            return Content(old);
        }
        try { return Content(await download.Value.WaitAsync(File.Exists(path) ? Patience : Timeout.InfiniteTimeSpan, ct)); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or TimeoutException && !ct.IsCancellationRequested && File.Exists(path))
        {
            if (e is TimeoutException) Rest(new Uri(url).Authority, DateTimeOffset.UtcNow + RestAfterError, false);   // otherwise every old tile would wait as long
            return Content(await File.ReadAllBytesAsync(path, ct));   // old is better than nothing
        }
    }

    async Task<byte[]> DownloadToAsync(string url, string path, Action<byte[]>? check)
    {
        try
        {
            // A tile from before the terms were kept was right when it was saved.
            var old = !File.Exists(path) ? null : TermsOf(path) ?? new(null, null, null, File.GetLastWriteTimeUtc(path));
            var reply = await DownloadAsync(url, old);
            if (reply.Bytes is { } changed) check?.Invoke(changed);
            try
            {
                if (reply.Bytes is null) File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                else if (reply.MayStore) await SaveAsync(path, reply.Bytes);
                if (reply.MayStore) await SaveAsync(path + TermsExtension, JsonSerializer.SerializeToUtf8Bytes(reply.Terms));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("A tile could not be saved, so it is only used now: {Reason}", e.Message);   // a full disk is not the server's fault
            }
            return reply.Bytes ?? await File.ReadAllBytesAsync(path);
        }
        finally { _running.TryRemove(path, out var _); }
    }

    static async Task SaveAsync(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";   // a crash never leaves half a tile
        await File.WriteAllBytesAsync(temp, bytes);
        File.Move(temp, path, true);
    }

    const string TermsExtension = ".http";

    static Terms? TermsOf(string path)
    {
        try { return File.Exists(path + TermsExtension) ? JsonSerializer.Deserialize<Terms>(File.ReadAllBytes(path + TermsExtension)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    string PathOf(string kind, TileKey key, string extension) =>
        Path.Combine(_options.DataDirectory, "tiles", kind, $"{key.Z}", $"{key.X}", $"{key.Y}{extension}");

    /// <summary>A tile that is on disk, however old when no age is given.</summary>
    public async Task<(bool Known, byte[]? Bytes)> StoredAsync(string kind, TileKey key, string extension, TimeSpan? maxAge, CancellationToken ct)
    {
        var path = PathOf(kind, key, extension);
        return File.Exists(path) && (maxAge is null || FreshFor(path, maxAge) > TimeSpan.Zero) ? (true, Content(await File.ReadAllBytesAsync(path, ct))) : (false, null);
    }

    /// <summary>How much longer a stored tile may be used without asking its server. Zero when it is not stored.</summary>
    public TimeSpan FreshFor(string kind, TileKey key, string extension, TimeSpan? maxAge) => FreshFor(PathOf(kind, key, extension), maxAge);

    static TimeSpan FreshFor(string path, TimeSpan? maxAge)
    {
        if (!File.Exists(path)) return TimeSpan.Zero;
        var left = TermsOf(path)?.FreshUntil is { } until ? until - DateTimeOffset.UtcNow
            : maxAge is { } age ? File.GetLastWriteTimeUtc(path) + age - DateTime.UtcNow : TimeSpan.MaxValue;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>A missing tile is kept as an empty file.</summary>
    static byte[]? Content(byte[] bytes) => bytes.Length == 0 ? null : bytes;

    async Task<Reply> DownloadAsync(string url, Terms? old)
    {
        var host = new Uri(url).Authority;
        if (_resting.TryGetValue(host, out var rest) && DateTimeOffset.UtcNow < rest.Until && (rest.Asked || old is not null))
            throw new HttpRequestException($"{host} is not asked again before {rest.Until:HH:mm:ss} UTC.");
        try
        {
            var reply = await TryDownloadAsync(host, url, old);
            if (reply.Bytes is not null) Interlocked.Increment(ref _downloaded);
            return reply;
        }
        catch
        {
            Interlocked.Increment(ref _failed);
            Rest(host, DateTimeOffset.UtcNow + RestAfterError, false);
            throw;
        }
    }

    void Rest(string host, DateTimeOffset until, bool asked) =>
        _resting.AddOrUpdate(host, (until, asked), (_, now) => now.Asked && !asked && now.Until > DateTimeOffset.UtcNow ? now : (until, asked));

    async Task<Reply> TryDownloadAsync(string host, string url, Terms? old)
    {
        for (var attempt = 0; ; attempt++)
        {
            var askedToWait = false;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (old?.ETag is { } tag) request.Headers.TryAddWithoutValidation("If-None-Match", tag);
                else request.Headers.IfModifiedSince = old?.LastModified;
                using var reply = await _http.CreateClient(ClientName).SendAsync(request);
                if (reply.Headers.RetryAfter is { } wait && (wait.Date ?? DateTimeOffset.UtcNow + wait.Delta) is { } until && !reply.IsSuccessStatusCode)
                {
                    askedToWait = true;
                    var longest = DateTimeOffset.UtcNow + LongestRest;
                    Rest(host, until < longest ? until : longest, true);
                }
                var mayStore = reply.Headers.CacheControl?.NoStore != true;
                if (old is not null && reply.StatusCode == HttpStatusCode.NotModified)
                    return new(null, new(FreshUntil(reply), UsableUntil(reply), reply.Headers.ETag?.ToString() ?? old.ETag, reply.Content.Headers.LastModified ?? old.LastModified), mayStore);
                var terms = new Terms(FreshUntil(reply), UsableUntil(reply), reply.Headers.ETag?.ToString(), reply.Content.Headers.LastModified);
                if (reply.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent) return new([], terms, mayStore);
                reply.EnsureSuccessStatusCode();
                // Some servers answer "wrong key" as if it were a tile.
                if (reply.Content.Headers.ContentType?.MediaType is "application/json" or "text/html")
                    throw new HttpRequestException("The server sent a message instead of a tile. If it needs a key, check the key.");
                return new(await reply.Content.ReadAsByteArrayAsync(), terms, mayStore);
            }
            // A server that is too busy does not want to be asked again at once.
            catch (HttpRequestException e) when (attempt < 2 && !askedToWait && e.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.GatewayTimeout))
            {
                await Task.Delay(400 << attempt);
            }
        }
    }

    /// <summary>Until when the answer may be used without asking again. Null when the server does not say.</summary>
    static DateTimeOffset? FreshUntil(HttpResponseMessage reply)
    {
        var now = DateTimeOffset.UtcNow;
        var cache = reply.Headers.CacheControl;
        if (cache is { NoCache: true } or { NoStore: true }) return now;
        if ((cache?.SharedMaxAge ?? cache?.MaxAge) is { } age) return now + age - (reply.Headers.Age ?? TimeSpan.Zero);   // Age is the time it already spent in caches on the way
        // "Expires: 0" is in the past, and .NET makes it the first day there is.
        return reply.Content.Headers.Expires is not { } expires ? null : expires - (reply.Headers.Date ?? now) is var left && left > TimeSpan.Zero ? now + left : now;
    }

    static DateTimeOffset? UsableUntil(HttpResponseMessage reply) =>
        reply.Headers.CacheControl is { NoCache: false, NoStore: false } cache
        && cache.Extensions.FirstOrDefault(x => x.Name == "stale-while-revalidate")?.Value is { } text && int.TryParse(text, out var seconds)
            ? FreshUntil(reply) + TimeSpan.FromSeconds(seconds) : null;
}
