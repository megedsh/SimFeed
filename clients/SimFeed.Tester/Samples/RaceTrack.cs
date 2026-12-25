namespace SimFeed.Tester.Samples;

/// <summary>Metres to the right, ahead and up, seen from the start of the race.</summary>
public readonly record struct TrackPoint(double Right, double Ahead, double Up)
{
    public static TrackPoint operator +(TrackPoint a, TrackPoint b) => new(a.Right + b.Right, a.Ahead + b.Ahead, a.Up + b.Up);
    public static TrackPoint operator -(TrackPoint a, TrackPoint b) => a + b * -1;
    public static TrackPoint operator *(TrackPoint a, double by) => new(a.Right * by, a.Ahead * by, a.Up * by);
    /// <summary>On the map, without the height.</summary>
    public double Length => Math.Sqrt(Right * Right + Ahead * Ahead);
}

/// <summary>
/// A closed race track, and how far along it each drone is at any time. All drones are about equally good, but each has
/// its strong and weak parts of the race, so they overtake each other. They start and finish standing still, at the same place.
/// </summary>
public sealed class RaceTrack
{
    const int Laps = 3;
    const double TopSpeed = 25, SlowestSpeed = 9;   // metres per second
    const double Grip = 11, SpeedUp = 4, SlowDown = 3.5;   // metres per second squared: in bends, and along the track
    const int Smoothing = 7;   // metres

    readonly TrackPoint[] _line;   // one lap, a point about every metre
    readonly double _step;         // exactly how many metres
    readonly double[][] _times;    // for each way to race: the seconds after the start at each point of all laps

    /// <summary>The length of the race in metres.</summary>
    public double Distance => Laps * LapLength;
    public double LapLength => _line.Length * _step;
    /// <summary>Seconds from the start until the last drone stands still.</summary>
    public double Seconds => _times.Max(t => t[^1]);

    /// <param name="corners">The track goes past these, with its bends rounded. The race starts at the first one.</param>
    public RaceTrack(IReadOnlyList<TrackPoint> corners, int drones)
    {
        var curve = Enumerable.Range(0, corners.Count * 50).Select(i => Curve(corners, i / 50.0)).ToArray();
        var length = Enumerable.Range(0, curve.Length).Sum(i => (curve[(i + 1) % curve.Length] - curve[i]).Length);
        _line = new TrackPoint[(int)length];
        _step = length / _line.Length;
        var (from, passed) = (0, 0.0);
        for (var i = 0; i < _line.Length; i++)
        {
            double part;
            while (passed + (part = (curve[(from + 1) % curve.Length] - curve[from]).Length) < i * _step) (from, passed) = (from + 1, passed + part);
            _line[i] = curve[from] + (curve[(from + 1) % curve.Length] - curve[from]) * ((i * _step - passed) / part);
        }
        // Twice the average of the points around each one, so that no bend begins suddenly.
        for (var pass = 0; pass < 2; pass++)
            _line = [.. _line.Select((_, i) => Enumerable.Range(i - Smoothing, 2 * Smoothing + 1).Aggregate(default(TrackPoint), (sum, j) => sum + Point(j)) * (1.0 / (2 * Smoothing + 1)))];
        _times = [.. Enumerable.Range(0, drones).Select(Race)];
    }

    /// <summary>A place on the track, after some metres.</summary>
    public TrackPoint At(double metres)
    {
        var index = metres / _step;
        var i = (int)Math.Floor(index);
        return Point(i) + (Point(i + 1) - Point(i)) * (index - i);
    }

    /// <summary>One metre along the track.</summary>
    public TrackPoint Direction(double metres)
    {
        var along = At(metres + 1) - At(metres - 1);
        return along * (1 / along.Length);
    }

    /// <summary>Where the track passes a place, in metres from its start.</summary>
    public double Nearest(TrackPoint place) => Enumerable.Range(0, _line.Length).MinBy(i => (_line[i] - place).Length) * _step;

    /// <summary>How many metres a drone has flown.</summary>
    /// <param name="way">Which way to race it has, from 0.</param>
    public double Flown(int way, double seconds)
    {
        var times = _times[way];
        if (seconds <= 0) return 0;
        if (seconds >= times[^1]) return Distance;
        var next = Array.BinarySearch(times, seconds) is var found && found < 0 ? ~found : found;
        return (next - 1 + (seconds - times[next - 1]) / (times[next] - times[next - 1])) * _step;
    }

    /// <summary>Seconds after the start when a drone is that far.</summary>
    public double Passes(int way, double metres) => _times[way][(int)Math.Round(metres / _step)];

    TrackPoint Point(int i) => _line[(i % _line.Length + _line.Length) % _line.Length];

    double[] Race(int way)
    {
        // The speed at each point: what the bend allows, and then what can be reached before it and stopped from after it.
        var points = Laps * _line.Length + 1;
        var speed = new double[points];
        // Whole waves over the race, so that all need about the same time in the end.
        double Skill(int i) => 1 + 0.055 * Wave(5, i) + 0.03 * Wave(2, i);
        double Wave(int waves, int i) => Math.Sin(Math.Tau * ((double)waves * i / points + way / 3.0));
        for (var i = 1; i < points - 1; i++)
        {
            var (before, after) = (Point(i) - Point(i - 4), Point(i + 4) - Point(i));
            var turn = Math.Abs(Math.IEEERemainder(Math.Atan2(after.Right, after.Ahead) - Math.Atan2(before.Right, before.Ahead), Math.Tau)) / (4 * _step);
            speed[i] = Skill(i) * Math.Clamp(Math.Sqrt(Grip / Math.Max(turn, 1e-6)), SlowestSpeed, TopSpeed);
        }
        for (var i = 1; i < points; i++) speed[i] = Math.Min(speed[i], Math.Sqrt(speed[i - 1] * speed[i - 1] + 2 * SpeedUp * Skill(i) * _step));
        for (var i = points - 2; i >= 0; i--) speed[i] = Math.Min(speed[i], Math.Sqrt(speed[i + 1] * speed[i + 1] + 2 * SlowDown * _step));
        // Averaged, so that no drone changes at once from full speed to braking.
        double Average(int i, int around) => new ArraySegment<double>(speed, i - around, 2 * around + 1).Average();
        speed = [.. speed.Select((_, i) => Average(i, Math.Min(35, Math.Min(i, points - 1 - i))))];
        var times = new double[points];
        for (var i = 1; i < points; i++) times[i] = times[i - 1] + 2 * _step / Math.Max(speed[i - 1] + speed[i], 0.1);
        return times;
    }

    /// <summary>A smooth closed line through all corners (Catmull-Rom).</summary>
    static TrackPoint Curve(IReadOnlyList<TrackPoint> corners, double at)
    {
        var i = (int)at;
        var t = at - i;
        TrackPoint Corner(int j) => corners[(i + j + corners.Count) % corners.Count];
        return (Corner(0) * 2 + (Corner(1) - Corner(-1)) * t + (Corner(-1) * 2 - Corner(0) * 5 + Corner(1) * 4 - Corner(2)) * (t * t)
            + (Corner(0) * 3 - Corner(-1) - Corner(1) * 3 + Corner(2)) * (t * t * t)) * 0.5;
    }
}
