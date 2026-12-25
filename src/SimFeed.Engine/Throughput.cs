using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SimFeed.Engine;

/// <summary>
/// Writes to the log how much goes through each part of the server. It has a timer of its own, so a part that stands
/// still is seen too: its rate goes to zero once, and after that it is not mentioned until it moves again.
/// </summary>
public sealed class Throughput(EngineOptions options, ILogger<Throughput> log) : BackgroundService
{
    readonly ConcurrentDictionary<Reading, bool> _readings = new();

    sealed class Reading(string name, string lost, Func<(long Done, long Dropped)> read, Action<Reading> forget) : IDisposable
    {
        (long Done, long Dropped) _last = read();
        bool _moving;

        public string Name => name;
        public string Lost => lost;

        public (long Done, long Dropped)? Take()
        {
            var now = read();
            var (done, dropped) = (Math.Max(0, now.Done - _last.Done), Math.Max(0, now.Dropped - _last.Dropped));
            _last = now;
            var wasMoving = _moving;
            _moving = done > 0 || dropped > 0;
            return _moving || wasMoving ? (done, dropped) : null;
        }

        public void Dispose() => forget(this);
    }

    /// <summary>Follows two totals that only go up, until the result is disposed. The function runs on another thread.</summary>
    public IDisposable Meter(string name, Func<(long Done, long Dropped)> totals, string lost = "dropped")
    {
        var reading = new Reading(name, lost, totals, r => _readings.TryRemove(r, out _));
        _readings[reading] = true;
        return reading;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (options.ThroughputLogSeconds <= 0) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.ThroughputLogSeconds));
        var last = Stopwatch.GetTimestamp();
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                var seconds = Stopwatch.GetElapsedTime(last).TotalSeconds;
                last = Stopwatch.GetTimestamp();
                foreach (var reading in _readings.Keys.OrderBy(r => r.Name, StringComparer.Ordinal))
                    if (reading.Take() is { } r) log.LogInformation("{Name}: {Done:0.0}/s, {Dropped:0.0}/s {Lost}", reading.Name, r.Done / seconds, r.Dropped / seconds, reading.Lost);
            }
        }
        catch (OperationCanceledException) { }
    }
}
