using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Scene;

/// <summary>Builds the tiles that are asked for, the most urgent one first. A tile that nobody asks for again is forgotten.</summary>
sealed class TileLoader
{
    const int MaxWaiting = 24;
    static readonly long RequestLifetime = Stopwatch.Frequency * 2;

    sealed class Request
    {
        public double Priority;
        public long Asked;
        public int Taken;
    }

    readonly Func<TileKey, CancellationToken, Task<SceneTile>> _build;
    readonly ILogger _log;
    readonly CancellationToken _stop;
    readonly ConcurrentDictionary<TileKey, Request> _requests = new();
    readonly ConcurrentQueue<SceneTile> _built = new();

    public TileLoader(Func<TileKey, CancellationToken, Task<SceneTile>> build, int workers, BackgroundScheduler threads, ILogger log, CancellationToken stop)
    {
        (_build, _log, _stop) = (build, log, stop);
        for (var i = 0; i < workers; i++) _ = threads.Run(WorkAsync);
    }

    long _done, _failed;
    public long Built => Interlocked.Read(ref _done);
    public long Failed => Interlocked.Read(ref _failed);
    public int Pending => _requests.Count;

    public void Ask(TileKey key, double priority)
    {
        var request = _requests.GetOrAdd(key, _ => new());
        request.Priority = priority;
        Volatile.Write(ref request.Asked, Stopwatch.GetTimestamp());
    }

    /// <summary>A finished tile. Call <see cref="Done"/> once it is in use.</summary>
    public bool TryTake(out SceneTile tile) => _built.TryDequeue(out tile!);

    public void Done(TileKey key) => _requests.TryRemove(key, out _);

    async Task WorkAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            if (_built.Count > MaxWaiting)
            {
                await Task.Delay(10);
                continue;
            }
            var now = Stopwatch.GetTimestamp();
            TileKey best = default;
            Request? request = null;
            foreach (var (key, r) in _requests)
            {
                if (Volatile.Read(ref r.Taken) != 0) continue;
                if (now - Volatile.Read(ref r.Asked) > RequestLifetime) _requests.TryRemove(key, out _);   // the camera moved on
                else if (request is null || r.Priority < request.Priority) (best, request) = (key, r);
            }
            if (request is null)
            {
                await Task.Delay(10);
                continue;
            }
            if (Interlocked.Exchange(ref request.Taken, 1) != 0) continue;
            try
            {
                _built.Enqueue(await _build(best, _stop));
                Interlocked.Increment(ref _done);
            }
            catch (Exception e) when (!_stop.IsCancellationRequested)
            {
                Interlocked.Increment(ref _failed);
                _log.LogError(e, "Tile {Tile} could not be built", best);
                _requests.TryRemove(best, out _);
                await Task.Delay(1000);
            }
            catch (OperationCanceledException) { }
        }
    }
}
