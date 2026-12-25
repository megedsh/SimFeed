using System.Numerics;
using NavigationToolkit.Converters;
using NavigationToolkit.Interfaces;
using NavigationToolkit.Model;
using NavigationToolkit.Model.LocalTangentPlane;

namespace SimFeed.Engine.Geo;

/// <summary>
/// Connects NavigationToolkit's local tangent planes to the renderer. Every tile, entity and camera has its own
/// conversion context, so the picture is exact anywhere and the Earth's curve comes for free. A context holds its
/// matrices, so whatever stands still keeps the one it has.
/// </summary>
/// <remarks>Drawing uses east, north and up as X, Y and Z.</remarks>
public static class LocalFrames
{
    public static readonly PositionConverter Converter = new();

    public static ILtpConversionContext At(double latitude, double longitude, double altitude) =>
        new LtpConversionContext(new LlaPosition(latitude, longitude, altitude));

    public static Vector3 ToVector3(this LtpPosition p) => new((float)p.East, (float)p.North, (float)p.Up);

    public static double Length(this LtpPosition p) => Math.Sqrt(p.East * p.East + p.North * p.North + p.Up * p.Up);

    /// <summary>How far the position lies in a direction.</summary>
    public static double Along(this LtpPosition p, Vector3 direction) => p.East * direction.X + p.North * direction.Y + p.Up * direction.Z;

    /// <summary>The matrix that takes points in this frame into another one (row vectors).</summary>
    public static Matrix4x4 MatrixTo(this ILtpConversionContext from, ILtpConversionContext to)
    {
        Vector3 Axis(double east, double north, double up)
        {
            from.RotateEnuToEcef(east, north, up, out var x, out var y, out var z);
            to.RotateEcefToEnu(x, y, z, out east, out north, out up);
            return new((float)east, (float)north, (float)up);
        }
        Vector3 e = Axis(1, 0, 0), n = Axis(0, 1, 0), u = Axis(0, 0, 1), t = to.EcefToLtp(from.EcefOrigin).ToVector3();
        return new(e.X, e.Y, e.Z, 0, n.X, n.Y, n.Z, 0, u.X, u.Y, u.Z, 0, t.X, t.Y, t.Z, 1);
    }

    /// <summary>Where the middle of an entity is, seen from another frame. Its own frame is at its bottom centre.</summary>
    public static Vector3 MiddleIn(this ILtpConversionContext entity, ILtpConversionContext camera, Attitude attitude, double height) =>
        Vector3.Transform(attitude.Up * (float)(height / 2), entity.MatrixTo(camera));

    /// <summary>The unit vector towards an azimuth and elevation, in degrees.</summary>
    public static Vector3 Direction(double azimuth, double elevation) => Converter.SphericalToLtp(new(azimuth, elevation, 1)).ToVector3();
}
