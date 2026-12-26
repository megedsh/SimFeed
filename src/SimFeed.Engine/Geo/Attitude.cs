using System.Numerics;
using NavigationToolkit.Utils;
using SimFeed.Contracts;

namespace SimFeed.Engine.Geo;

/// <summary>Turns heading, pitch and roll, and pan and tilt, into directions in the local east-north-up frame.</summary>
public readonly record struct Attitude(Vector3 Forward, Vector3 Right, Vector3 Up)
{
    public static Attitude From(Orientation o)
    {
        Vector3 forward = LocalFrames.Direction(o.Heading, o.Pitch), right = LocalFrames.Direction(o.Heading + 90, 0);
        return new Attitude(forward, right, Vector3.Cross(right, forward)).RollRight(o.Roll);
    }

    /// <summary>The camera's view direction: pan around the mount's up axis, then tilt.</summary>
    public Attitude PanTilt(double pan, double tilt)
    {
        var (s, c) = SinCos(pan);
        return new Attitude(Forward * c + Right * s, Right * c - Forward * s, Up).PitchUp(tilt);
    }

    /// <summary>The pan and tilt towards a place, given in the same east-north-up frame. Null when the place is here.</summary>
    public (double Pan, double Tilt)? PanTiltTo(Vector3 place)
    {
        if (!(place.Length() > 0.1f)) return null;
        double ahead = Vector3.Dot(place, Forward), right = Vector3.Dot(place, Right), up = Vector3.Dot(place, Up);
        // Not with AngleUtils.RadToDeg, which makes negative angles positive.
        return (Math.Atan2(right, ahead) * 180 / Math.PI, Math.Atan2(up, Math.Sqrt(ahead * ahead + right * right)) * 180 / Math.PI);
    }

    /// <summary>
    /// The azimuth, clockwise from north, and the elevation that a view looks at. Straight up or down there is no azimuth
    /// to see, and it is the one that the top or the bottom of the picture points to.
    /// </summary>
    public (double Azimuth, double Elevation) AzimuthElevation()
    {
        double east = Forward.X, north = Forward.Y, flat = Math.Sqrt(east * east + north * north);
        if (flat < 1e-4) (east, north) = Forward.Z < 0 ? (Up.X, Up.Y) : (-Up.X, -Up.Y);
        return (AngleUtils.Normalize(Math.Atan2(east, north) * 180 / Math.PI), Math.Atan2(Forward.Z, flat) * 180 / Math.PI);
    }

    /// <summary>The mount's pan and tilt towards an azimuth and elevation.</summary>
    public (double Pan, double Tilt) PanTiltToward(double azimuth, double elevation)
    {
        var d = LocalFrames.Direction(azimuth, elevation);
        double ahead = Vector3.Dot(d, Forward), right = Vector3.Dot(d, Right), up = Vector3.Dot(d, Up), flat = Math.Sqrt(ahead * ahead + right * right);
        // Along the mount's up axis, every pan points there. The azimuth then says which way the picture is turned.
        var turn = d;
        if (flat < 1e-4) turn = LocalFrames.Direction(azimuth, 0);
        return (Math.Atan2(Vector3.Dot(turn, Right), Vector3.Dot(turn, Forward)) * 180 / Math.PI, Math.Atan2(up, flat) * 180 / Math.PI);
    }

    Attitude PitchUp(double degrees)
    {
        var (s, c) = SinCos(degrees);
        return new(Forward * c + Up * s, Right, Up * c - Forward * s);
    }

    Attitude RollRight(double degrees)
    {
        var (s, c) = SinCos(degrees);
        return new(Forward, Right * c - Up * s, Up * c + Right * s);
    }

    static (float Sin, float Cos) SinCos(double degrees) => MathF.SinCos((float)AngleUtils.DegToRad(degrees));

    /// <summary>Model space is X forward, Y left, Z up.</summary>
    public Matrix4x4 ToMatrix() => new(
        Forward.X, Forward.Y, Forward.Z, 0,
        -Right.X, -Right.Y, -Right.Z, 0,
        Up.X, Up.Y, Up.Z, 0,
        0, 0, 0, 1);
}
