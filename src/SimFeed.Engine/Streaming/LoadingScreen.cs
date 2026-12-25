using System.Diagnostics;

namespace SimFeed.Engine.Streaming;

/// <summary>
/// Decides when a camera shows a message instead of a world that is still being put together: when it starts, and when
/// it jumps to a place that is not loaded. Never while it turns, zooms or flies, because then there is a world to see.
/// </summary>
public sealed class LoadingScreen(LoadingOptions options)
{
    const double EnoughToStart = 0.95, FastestFlight = 1500, SmallestJump = 200;

    bool _started;
    long _since, _last;
    (double Latitude, double Longitude) _at;

    public bool Showing { get; private set; }
    public string Message => options.Message;
    /// <summary>0 to 1. It never goes back, although more tiles may turn out to be needed.</summary>
    public double Progress { get; private set; }

    /// <summary>Called for every frame, with how much of the view is loaded.</summary>
    public bool Update(double latitude, double longitude, int wanted, int missing, long now)
    {
        if (options.MaximumSeconds <= 0) return false;
        double north = (latitude - _at.Latitude) * 111_000, east = (longitude - _at.Longitude) * 111_000 * Math.Cos(latitude * Math.PI / 180);
        var moved = Math.Sqrt(north * north + east * east);
        var jumped = _started && moved > SmallestJump && moved > FastestFlight * Stopwatch.GetElapsedTime(_last, now).TotalSeconds;
        var loaded = wanted == 0 ? 1 : 1 - (double)missing / wanted;
        if ((!_started || jumped) && loaded < EnoughToStart)
        {
            if (!Showing || jumped) (_since, Progress) = (now, 0);
            Showing = true;
        }
        (_started, _last, _at) = (true, now, (latitude, longitude));
        if (!Showing) return false;

        var seconds = Stopwatch.GetElapsedTime(_since, now).TotalSeconds;
        if (missing == 0 || seconds > options.MaximumSeconds) return Showing = false;   // whatever is there is better than waiting forever
        Progress = Math.Max(Progress, loaded);
        return true;
    }
}
