using System.Diagnostics;
using NavigationToolkit.Utils;
using SimFeed.Engine.Worlds;

namespace SimFeed.Engine.Streaming;

/// <summary>
/// Turns a camera that tracks an entity. It takes a moment to get to a new one, and then stays exactly on it: a camera
/// that only glided after it would show it beside the middle for as long as it moves.
/// </summary>
sealed class Steering
{
    const double Seconds = 0.6, Jump = 20;
    /// <summary>In seconds. After a longer one, a frame has nothing to do with the last one.</summary>
    public const double LongestGap = 0.5;
    string? _id;
    (double Pan, double Tilt) _last, _from;
    long _start, _drawnAt;

    /// <summary>Nothing is tracked, so the next entity is a new one, also when it is the same.</summary>
    public void Rest(long now) => (_id, _drawnAt) = (null, now);

    /// <summary>The pan and tilt for this frame. Shown are those of the last one.</summary>
    public (double Pan, double Tilt) Next(string id, (double Pan, double Tilt) aim, double[] shown, MountInfo info, long now)
    {
        var isVideo = Stopwatch.GetElapsedTime(_drawnAt, now).TotalSeconds < LongestGap;
        aim = WorldSession.Within(info, aim.Pan, aim.Tilt, isVideo && id == _id ? _last.Pan : shown[0]);
        // It also glides when the entity jumps somewhere else, or passes behind a camera that cannot turn all the way round.
        if (!isVideo) _from = default;   // a single picture, or the first one: there is nothing to glide from
        else if (id != _id || Math.Abs(Turn(aim.Pan - _last.Pan)) > Jump || Math.Abs(aim.Tilt - _last.Tilt) > Jump)
        {
            var pan = shown[0] - aim.Pan;
            _from = (info is { MinPan: <= -180, MaxPan: >= 180 } ? Turn(pan) : pan, shown[1] - aim.Tilt);
            _start = now;
        }
        (_id, _last, _drawnAt) = (id, aim, now);
        var t = Math.Min(Stopwatch.GetElapsedTime(_start, now).TotalSeconds / Seconds, 1);
        var left = 1 - t * t * (3 - 2 * t);
        return left <= 0 ? aim : WorldSession.Within(info, aim.Pan + _from.Pan * left, aim.Tilt + _from.Tilt * left);
    }

    static double Turn(double degrees) => AngleUtils.Normalize(degrees + 180) - 180;
}
