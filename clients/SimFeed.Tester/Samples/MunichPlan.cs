namespace SimFeed.Tester.Samples;

/// <summary>Where a plane is: metres east and north of <see cref="MunichTaxiways.Origin"/> and above the ground, and degrees.</summary>
public readonly record struct PlaneState(double X, double Y, double Height, double Heading, double Pitch, double Roll, double Speed);

/// <summary>
/// The traffic of Munich airport as a function of time. Every plane flies the same loop for ever: it lands on runway 26R,
/// taxis to its stand, waits, is pushed back, taxis to runway 26L, takes off and flies round to land again. All loops take
/// equally long and the planes are evenly spread over that time, so that landings and takeoffs never come together and the
/// pattern repeats without a jump.
/// </summary>
public sealed class MunichPlan
{
    /// <summary>The runway heads 083 and 263. U is metres along it to the east, W metres to its north.</summary>
    const double AlongX = 0.99337, AlongY = 0.11501;
    const double NorthW = 1148, SouthW = -1151;   // the two runways
    const double Touchdown = 2350, LineUp = 1050, LiftOff = -700;
    const double Step = 4;   // metres between the points of a path

    /// <summary>Where on the lane a plane turns off, and where it parks.</summary>
    sealed record Stand(bool East, (double X, double Y) Lane, (double X, double Y) Park);

    static readonly Stand[] Stands =
    [
        new(false, (596, 319), (537, 317)), new(true, (737, -31), (798, -23)), new(false, (616, 145), (558, 138)), new(true, (748, -123), (808, -115)),
        new(false, (635, -15), (576, -22)), new(true, (732, 16), (792, 24)), new(false, (650, -148), (592, -155)), new(true, (757, -204), (818, -196)),
    ];

    /// <summary>A point of a path. <c>Limit</c> is the fastest a plane goes there, and the rest is how fast it gets there.</summary>
    sealed class Point
    {
        public double X, Y, Height, Limit, SpeedUp, SlowDown;
        public double Speed, Time;
    }

    /// <summary>A part of the loop that starts and ends where the plane stands still, or goes on at speed.</summary>
    sealed record Leg(List<Point> Points, bool Backwards, double Wait)
    {
        public double Seconds => Points[^1].Time + Wait;
    }

    readonly Leg[][] _planes;
    readonly double[] _dwell;

    public int Planes => _planes.Length;
    /// <summary>Seconds for one round, the same for every plane.</summary>
    public double Period { get; }
    /// <summary>Seconds between two landings.</summary>
    public double Spacing => Period / Planes;
    /// <summary>Seconds from the start of a takeoff to the touchdown of the same plane.</summary>
    public double Airborne { get; }

    public MunichPlan()
    {
        var flight = Timed(Flight(), 0, 70, false, 0);   // the same for every plane
        _planes = [.. Stands.Select(stand => (Leg[])[.. GroundLegs(stand), flight])];
        // A takeoff starts a quarter of the spacing after a landing, when the time in the air is 3.75 spacings.
        var takeoff = _planes[0][3];
        Airborne = takeoff.Points[^1].Time;
        Period = Planes * Airborne / 3.75;
        _dwell = [.. _planes.Select(legs => Period - legs.Sum(l => l.Seconds))];
        if (_dwell.Min() < 20) throw new InvalidOperationException("The planes have no time to wait at their stands.");
    }

    /// <summary>Seconds after its touchdown that plane number <paramref name="plane"/> is at, at a time of the simulation.</summary>
    public double Local(int plane, double time) => ((time + plane * Spacing) % Period + Period) % Period;

    public PlaneState At(int plane, double time)
    {
        var t = Local(plane, time);
        var legs = _planes[plane];
        for (var i = 0; i < legs.Length; i++)
        {
            var seconds = legs[i].Seconds + (i == 0 ? _dwell[plane] : 0);
            if (t < seconds || i == legs.Length - 1) return State(legs[i], Math.Min(t, legs[i].Points[^1].Time));
            t -= seconds;
        }
        throw new InvalidOperationException();
    }

    static PlaneState State(Leg leg, double t)
    {
        var p = leg.Points;
        int low = 0, high = p.Count - 1;
        while (high - low > 1)
        {
            var middle = (low + high) / 2;
            if (p[middle].Time <= t) low = middle;
            else high = middle;
        }
        var part = Math.Clamp((t - p[low].Time) / Math.Max(p[high].Time - p[low].Time, 1e-6), 0, 1);
        // Within a part the speed changes evenly.
        var (v0, v1) = (p[low].Speed, p[high].Speed);
        var along = v0 + v1 > 0 ? part * (2 * v0 + (v1 - v0) * part) / (v0 + v1) : part;
        double x = Mix(p[low].X, p[high].X, along), y = Mix(p[low].Y, p[high].Y, along), height = Mix(p[low].Height, p[high].Height, along);
        var speed = Mix(v0, v1, part);
        var index = low + along;
        var heading = HeadingAt(p, index);
        if (leg.Backwards) heading = (heading + 180) % 360;

        var climb = Math.Atan2(HeightAt(p, index + 5) - HeightAt(p, index - 5), 10 * Step) * 180 / Math.PI;
        double pitch = 0, roll = 0;
        if (height > 0.1)
        {
            var turn = (HeadingAt(p, index + 10) - HeadingAt(p, index - 10) + 540) % 360 - 180;   // degrees over 80 m
            roll = Math.Clamp(Math.Atan(speed * speed * (turn * Math.PI / 180) / (20 * Step) / 9.81) * 180 / Math.PI, -30, 30);
        }
        var u = U(x, y);
        var w = W(x, y);
        if (Math.Abs(w - SouthW) < 60 && u < LineUp && u > -6000 && speed > 55 && climb > -0.5)
        {
            // Takeoff: the nose comes up shortly before the wheels leave the ground, and then the plane climbs nose up.
            var rotate = Math.Clamp((LiftOff + 200 - u) / 200, 0, 1);
            pitch = rotate * Mix(10, climb + 4, Math.Clamp(height / 60, 0, 1));
        }
        else if (height > 0.1) pitch = climb + Mix(5.5, 3, Math.Clamp(height / 30, 0, 1));   // nose up most in the flare
        else if (Math.Abs(w - NorthW) < 60 && u > Touchdown - 500 && speed > 40) pitch = 5.5 * Math.Clamp((u - (Touchdown - 500)) / 500, 0, 1);
        return new(x, y, height, heading, pitch, roll, speed);
    }

    static double Mix(double a, double b, double t) => a + (b - a) * t;

    static double HeightAt(List<Point> p, double index)
    {
        index = Math.Clamp(index, 0, p.Count - 1);
        var i = Math.Min((int)index, p.Count - 2);
        return Mix(p[i].Height, p[i + 1].Height, index - i);
    }

    /// <summary>The direction of the path, which changes evenly from point to point.</summary>
    static double HeadingAt(List<Point> p, double index)
    {
        double Of(int i)
        {
            var (a, b) = (p[Math.Max(i - 2, 0)], p[Math.Min(i + 2, p.Count - 1)]);
            return (Math.Atan2(b.X - a.X, b.Y - a.Y) * 180 / Math.PI + 360) % 360;
        }
        index = Math.Clamp(index, 0, p.Count - 1);
        var i = Math.Min((int)index, p.Count - 2);
        var from = Of(i);
        return (from + ((Of(i + 1) - from + 540) % 360 - 180) * (index - i) + 360) % 360;
    }

    public static double U(double x, double y) => x * AlongX + y * AlongY;
    public static double W(double x, double y) => y * AlongX - x * AlongY;
    static (double X, double Y) Runway(double u, double w) => (u * AlongX - w * AlongY, u * AlongY + w * AlongX);

    // ---- the paths

    static Leg[] GroundLegs(Stand stand)
    {
        var lane = stand.East ? MunichTaxiways.InEast : MunichTaxiways.InWest;
        var at = Enumerable.Range(0, lane.Count).MinBy(i => Distance(lane[i], stand.Lane));
        // The turn into the stand, with a straight piece before and after it.
        var (before, turnStart) = Back(lane, at, 60);
        var (_, bend) = Back(lane, at, 45);
        var (lx, ly) = (stand.Park.X - stand.Lane.X, stand.Park.Y - stand.Lane.Y);
        var most = 1 - 12 / Math.Sqrt(lx * lx + ly * ly);
        var nearly = (stand.Lane.X + lx * most, stand.Lane.Y + ly * most);
        List<(double X, double Y)> turn = [bend, .. Curve(bend, stand.Lane, nearly), stand.Park];

        // In: along the runway, off at the fast exit, down the apron and into the stand.
        var taxi = lane.Take(before).Append(turnStart).Concat(turn).ToList();
        var rollout = Resample([Runway(Touchdown, NorthW), .. taxi]);
        var exit = Distance(Runway(Touchdown, NorthW), lane[0]);
        var taxiIn = Ground(rollout, 70, 0, exit);

        // Back out of the stand, the same way it came in.
        var push = Path(Resample([.. Enumerable.Reverse(turn), turnStart]), _ => (0, 2.5, 0.4, 0.4));

        // Out: on down the apron to the runway, and line up.
        var onward = lane.Skip(before).Where(p => Distance(p, turnStart) > 8);
        var way = stand.East ? MunichTaxiways.OutEast : MunichTaxiways.OutWest;
        var taxiOut = Ground(Resample([turnStart, .. onward, .. way.Skip(1), Runway(LineUp, SouthW)]), 0, 0, 0);

        return [Timed(taxiIn, 70, 0, false, 0), Timed(push, 0, 0, true, 6), Timed(taxiOut, 0, 0, false, 8)];
    }

    /// <summary>The takeoff, the way round and the landing, from the start of runway 26L to the touchdown on 26R.</summary>
    static List<Point> Flight()
    {
        const double West = -4200, East = 7600, Downwind = 4000;
        var way = new List<(double X, double Y)> { Runway(LineUp, SouthW), Runway(West, SouthW) };
        // Two half circles to the right, first from the takeoff onto the way back and then onto the final approach.
        void HalfCircle(double u, double from, double to, double side)
        {
            double middle = (from + to) / 2, radius = Math.Abs(to - from) / 2;
            for (var a = 4; a <= 180; a += 4)
                way.Add(Runway(u + side * radius * Math.Sin(a * Math.PI / 180), middle - (to - from) / 2 * Math.Cos(a * Math.PI / 180)));
        }
        HalfCircle(West, SouthW, Downwind, -1);
        way.Add(Runway(East, Downwind));
        HalfCircle(East, Downwind, NorthW, 1);
        way.Add(Runway(Touchdown, NorthW));

        var points = Resample(way);
        var length = points.Count * Step;
        var final = East - Touchdown;
        var ground = LineUp - LiftOff;
        var travelled = 0.0;
        return Path(points, p =>
        {
            var toGo = length - travelled;
            var height = 0.0;
            if (travelled > ground)
            {
                var climb = Math.Min((travelled - ground) * 0.1, 450);
                // Three degrees down the last part, levelling off just above the runway.
                var glide = toGo > 250 ? (toGo - 125) * 0.0524 : toGo * toGo * 0.0524 / 500;
                height = Math.Min(climb, glide);
            }
            travelled += Step;
            var limit = toGo < final + 1500 ? 70 : toGo < final + 5000 ? 85 : 115;
            return (height, limit, travelled < ground + 100 ? 1.8 : 1.2, 0.8);
        });
    }

    static List<Point> Path(List<(double X, double Y)> points, Func<(double X, double Y), (double Height, double Limit, double SpeedUp, double SlowDown)> of) =>
        [.. points.Select(p => { var (height, limit, up, down) = of(p); return new Point { X = p.X, Y = p.Y, Height = height, Limit = limit, SpeedUp = up, SlowDown = down }; })];

    /// <summary>A path on the ground: slow in bends, and fast on the runway until <paramref name="exit"/> metres.</summary>
    static List<Point> Ground(List<(double X, double Y)> points, double start, double end, double exit)
    {
        var path = Path(points, _ => (0, 13, 0.9, 0.9));
        for (var i = 0; i < path.Count; i++)
        {
            var (a, b, c) = (points[Math.Max(i - 3, 0)], points[i], points[Math.Min(i + 3, points.Count - 1)]);
            var bend = Math.Abs((Math.Atan2(c.X - b.X, c.Y - b.Y) - Math.Atan2(b.X - a.X, b.Y - a.Y) + 3 * Math.PI) % Math.Tau - Math.PI);
            if (bend > 0.02) path[i].Limit = Math.Clamp(Math.Sqrt(0.8 * 6 * Step / 2 / bend * 2), 5, 13);
            if (i * Step < exit) (path[i].Limit, path[i].SlowDown) = (i * Step < exit - 40 ? 75 : 25, 1.8);
        }
        return path;
    }

    /// <summary>Gives every point its speed, within what can be reached and stopped from, and then its time.</summary>
    static Leg Timed(List<Point> p, double start, double end, bool backwards, double wait)
    {
        p[0].Speed = start;
        for (var i = 1; i < p.Count; i++) p[i].Speed = Math.Min(p[i].Limit, Math.Sqrt(p[i - 1].Speed * p[i - 1].Speed + 2 * p[i].SpeedUp * Distance(p[i - 1], p[i])));
        p[^1].Speed = Math.Min(p[^1].Speed, end);
        for (var i = p.Count - 2; i >= 0; i--) p[i].Speed = Math.Min(p[i].Speed, Math.Sqrt(p[i + 1].Speed * p[i + 1].Speed + 2 * p[i].SlowDown * Distance(p[i], p[i + 1])));
        for (var i = 1; i < p.Count; i++) p[i].Time = p[i - 1].Time + 2 * Distance(p[i - 1], p[i]) / Math.Max(p[i - 1].Speed + p[i].Speed, 0.1);
        return new(p, backwards, wait);
    }

    static double Distance(Point a, Point b) => Distance((a.X, a.Y), (b.X, b.Y));
    static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>The point some metres before point <paramref name="at"/> of a line, and how many points come before it.</summary>
    static (int Before, (double X, double Y) Point) Back(IReadOnlyList<(double X, double Y)> line, int at, double metres)
    {
        for (var i = at; i > 0; i--)
        {
            var length = Distance(line[i - 1], line[i]);
            if (length >= metres)
            {
                var t = metres / length;
                return (i, (Mix(line[i].X, line[i - 1].X, t), Mix(line[i].Y, line[i - 1].Y, t)));
            }
            metres -= length;
        }
        return (0, line[0]);
    }

    static List<(double X, double Y)> Curve((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) =>
        [.. Enumerable.Range(1, 12).Select(i => i / 12.0).Select(t => (Mix(Mix(a.X, b.X, t), Mix(b.X, c.X, t), t), Mix(Mix(a.Y, b.Y, t), Mix(b.Y, c.Y, t), t)))];

    /// <summary>The line in equal steps, with its corners rounded.</summary>
    static List<(double X, double Y)> Resample(IReadOnlyList<(double X, double Y)> line)
    {
        var points = new List<(double X, double Y)> { line[0] };
        var left = Step;
        var from = line[0];
        foreach (var to in line.Skip(1))
        {
            var length = Distance(from, to);
            while (length >= left)
            {
                var t = left / length;
                from = (Mix(from.X, to.X, t), Mix(from.Y, to.Y, t));
                points.Add(from);
                length -= left;
                left = Step;
            }
            left -= length;
            from = to;
        }
        if (Distance(points[^1], line[^1]) > 0.5) points.Add(line[^1]);
        return [.. points.Select((p, i) =>
        {
            var n = Math.Min(3, Math.Min(i, points.Count - 1 - i));
            var near = points.GetRange(i - n, 2 * n + 1);
            return (near.Average(q => q.X), near.Average(q => q.Y));
        })];
    }
}
