using System.Diagnostics;
using NavigationToolkit.Utils;

namespace SimFeed.Engine.Worlds;

/// <summary>
/// Glides between updates, so that telemetry at 5 or 10 Hz still looks smooth in 30 or 60 fps video. The picture
/// trails the telemetry by about one update.
/// </summary>
public sealed class Smoother(Func<double[], double[], bool> isJump, double shortest, params bool[] isAngle)
{
    const double LongestGap = 1.5;
    double[]? _from, _to;
    long _start;
    double _duration, _usualGap;

    public void Push(double[] target, long now)
    {
        if (_to is null) { _from = _to = target; return; }
        if (target.AsSpan().SequenceEqual(_to)) return;   // something else changed, for example the camera on a moving mount
        var gap = Stopwatch.GetElapsedTime(_start, now).TotalSeconds;
        if (gap <= LongestGap) _usualGap = gap;   // after a pause, it starts as smoothly as it moved before
        _from = isJump(_to, target) ? target : At(now);
        _to = target;
        _duration = Math.Max(_usualGap * 1.1, shortest);
        _start = now;
    }

    /// <summary>Sets one value at once, without gliding. The others go on.</summary>
    public void Hold(int index, double value) => _from![index] = _to![index] = value;

    public double[] At(long now)
    {
        var t = _duration <= 0 ? 1 : Math.Clamp(Stopwatch.GetElapsedTime(_start, now).TotalSeconds / _duration, 0, 1);
        if (t >= 1 || ReferenceEquals(_from, _to)) return _to!;
        var result = new double[_to!.Length];
        for (var i = 0; i < result.Length; i++)
        {
            var d = _to[i] - _from![i];
            if (isAngle[i]) d = AngleUtils.Normalize(d + 180) - 180;
            result[i] = _from[i] + d * t;
        }
        return result;
    }

    public static Smoother ForPose() => new(
        (a, b) => Math.Abs(a[0] - b[0]) > 0.02 || Math.Abs(a[2] - b[2]) > 2000 || Math.Abs(a[1] - b[1]) is > 0.05 and < 359.9,
        0, false, true, false, true, true, true);

    /// <summary>A step of a mouse wheel comes alone, so a camera always takes a moment to get there.</summary>
    public static Smoother ForCamera() => new((_, _) => false, 0.15, true, false, false);

    /// <summary>Azimuth and elevation.</summary>
    public static Smoother ForDirection() => new((_, _) => false, 0.15, true, false);

    public static double[] Values(Pose p) => [p.Latitude, p.Longitude, p.Altitude, p.Heading, p.Pitch, p.Roll];
    /// <summary>The logarithm of the field of view, because equal steps in it look like equal steps in zoom.</summary>
    public static double[] Values(CameraPointing c) => [c.Pan, c.Tilt, Math.Log(c.FieldOfView)];
}
