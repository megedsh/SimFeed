using SimFeed.Contracts;

namespace SimFeed.Tester.Samples;

/// <summary>
/// How a drone that the user flies moves, and the camera behind it. The drone takes a moment to speed up, to stop and to turn,
/// and leans to where it accelerates. The camera swings round after it, and falls back a little when it is fast.
/// </summary>
sealed class PilotedDrone(GeoPosition start, double heading, double ground)
{
    const double MetresPerDegree = 111320;
    // How long things take, in seconds.
    const double SpeedUp = 0.7, Climb = 0.35, Turning = 0.15, Leaning = 0.12, Swing = 0.3, Kick = 0.4, Return = 0.5, ReturnAfter = 1.5;
    const double BoostFactor = 2.5, SidewaysShare = 0.8, ClimbShare = 0.5, TurnRate = 100;   // degrees per second
    const double PushLean = 26, SpeedLean = 12;   // degrees, to speed up and against the wind
    const double UsualView = 65, FastView = 78, AboveDrone = 7;   // degrees. It looks a little above the drone, to where it flies.
    const double Lag = 0.08, LowestCamera = 1.2, DroneMiddle = 0.2;   // seconds of flight that the camera is behind, and metres
    const double MouseTurn = 120, MouseTilt = 70, ButtonTurn = 90, ZoomStep = 1.15;

    double _east, _north, _up;   // metres per second
    double _heading = heading, _turnRate, _pitch, _roll, _top = 20, _time;
    double _swing = heading, _around, _above = 14, _distance = 6, _view = UsualView, _sinceLook = ReturnAfter;

    public GeoPosition Position { get; private set; } = start;
    /// <summary>The altitude of the ground below, which the drone does not go through.</summary>
    public double Ground { get; set; } = ground;
    double Speed => Math.Sqrt(_east * _east + _north * _north);
    /// <summary>Goes on from another place, with the speed that it has.</summary>
    public void Place(GeoPosition position, double heading)
    {
        (Position, _heading) = (position, heading);
        Ground = Math.Min(Ground, position.Altitude);   // the ground is not known yet, and must not lift it
    }

    public string Label => FormattableString.Invariant($"{Speed * 3.6:0} km/h   {Math.Max(Position.Altitude - Ground, 0):0} m");

    public void Step(Controls want, double seconds)
    {
        _time += seconds;
        Fly(want, seconds);
        Follow(want, seconds);
    }

    void Fly(Controls want, double seconds)
    {
        _turnRate += (want.Turn * TurnRate - _turnRate) * Part(Turning, seconds);
        _heading = (_heading + _turnRate * seconds + 360) % 360;

        _top = want.Speed * (want.Boost ? BoostFactor : 1);
        var (sin, cos) = Math.SinCos(Radians(_heading));
        // Two keys together are not faster than one.
        var scale = _top / Math.Max(1, Math.Sqrt(want.Forward * want.Forward + want.Right * want.Right));
        double forward = want.Forward * scale, right = want.Right * scale * SidewaysShare;
        double pushEast = forward * sin + right * cos - _east, pushNorth = forward * cos - right * sin - _north;
        var part = Part(SpeedUp, seconds);
        (_east, _north) = (_east + pushEast * part, _north + pushNorth * part);
        _up += (want.Up * ClimbShare * _top - _up) * Part(Climb, seconds);

        var altitude = Position.Altitude + _up * seconds;
        if (altitude < Ground) (altitude, _up) = (Ground, Math.Max(_up, 0));
        Position = Moved(_east * seconds, _north * seconds, altitude - Position.Altitude);

        // A drone that creeps hardly leans.
        var strength = Math.Min(_top / 15, 1) / Math.Max(_top, 1);
        double leanEast = Lean(pushEast, _east), leanNorth = Lean(pushNorth, _north);
        _pitch += (-(leanEast * sin + leanNorth * cos) - _pitch) * Part(Leaning, seconds);
        _roll += (leanEast * cos - leanNorth * sin - _roll) * Part(Leaning, seconds);
        double Lean(double push, double speed) => Math.Clamp((push * PushLean + speed * SpeedLean) * strength, -PushLean - SpeedLean, PushLean + SpeedLean);
    }

    void Follow(Controls want, double seconds)
    {
        _swing += Turned(_heading - _swing) * Part(Swing, seconds);
        if (want.LookRight != 0 || want.LookUp != 0) Turn(want.LookRight * ButtonTurn * seconds, want.LookUp * ButtonTurn / 2 * seconds);
        Zoom(want.Zoom * 5 * seconds);
        // It goes back behind the drone when the user flies on and no longer looks around.
        _sinceLook += seconds;
        if (_sinceLook > ReturnAfter && want is not { Forward: 0, Right: 0, Turn: 0 }) _around -= _around * Part(Return, seconds);
        var fast = want.Boost && want is not { Forward: 0, Right: 0, Up: 0 };
        _view += ((fast ? FastView : UsualView) - _view) * Part(Kick, seconds);
    }

    /// <summary>Moves the camera around the drone, as if the picture is held.</summary>
    public void Look(double right, double down, double zoomSteps)
    {
        if (right != 0 || down != 0) Turn(-right * MouseTurn, down * MouseTilt);
        Zoom(zoomSteps);
    }

    void Turn(double right, double up)
    {
        _around = Turned(_around + right);
        _above = Math.Clamp(_above - up, -25, 80);
        _sinceLook = 0;
    }

    void Zoom(double steps) => _distance = Math.Clamp(_distance * Math.Pow(ZoomStep, -steps), 2.5, 40);

    // ---- what the world is told

    public EntityTelemetry Entity(string id)
    {
        // In the air, a drone is never quite still.
        var hover = Math.Clamp((Position.Altitude - Ground) / 2, 0, 1);
        return new()
        {
            Id = id, Coordinates = Moved(0, 0, 0.05 * hover * Math.Sin(_time * 1.9)),
            Orientation = new(_heading, _pitch + hover * Math.Sin(_time * 1.3), _roll + 1.2 * hover * Math.Sin(_time * 1.7)), VelocityEnu = new(_east, _north, _up),
        };
    }

    /// <summary>The mount turns and not its camera, so that the picture and the drone in it move together.</summary>
    public MountTelemetry Mount(string id)
    {
        var direction = _swing + _around;
        var (sin, cos) = Math.SinCos(Radians(direction));
        double back = _distance * Math.Cos(Radians(_above)), above = _distance * Math.Sin(Radians(_above));
        var lag = Lag * Math.Min(1, _distance / 2 / Math.Max(Lag * Math.Sqrt(Speed * Speed + _up * _up), 0.001));   // never more than half of the distance
        var up = DroneMiddle + above - _up * lag / 3;   // less than sideways, so that the drone stays in the picture
        var lift = Math.Max(Ground + LowestCamera - Position.Altitude - up, 0);   // above the ground, and then it looks further down
        return new()
        {
            Id = id, Coordinates = Moved(-sin * back - _east * lag, -cos * back - _north * lag, up + lift),
            Orientation = new((direction + 720) % 360, AboveDrone - Math.Atan2(above + lift, back) * 180 / Math.PI, _roll * 0.15),
        };
    }

    public CameraTelemetry Camera(string id) => new() { MountId = id, Pan = 0, Tilt = 0, Hold = false, FieldOfView = Math.Round(_view, 2) };

    /// <summary>The world of the server ends at 85 degrees north and south, and goes on at the other side of 180 degrees.</summary>
    GeoPosition Moved(double east, double north, double up) => new(Math.Clamp(Position.Latitude + north / MetresPerDegree, -85, 85),
        Turned(Position.Longitude + east / (MetresPerDegree * Math.Cos(Radians(Position.Latitude)))), Position.Altitude + up);

    /// <summary>How much of the way is done after some time, the same for any number of steps.</summary>
    static double Part(double usual, double seconds) => 1 - Math.Exp(-seconds / usual);
    static double Radians(double degrees) => degrees * Math.PI / 180;
    static double Turned(double degrees) => degrees - 360 * Math.Round(degrees / 360);
}
