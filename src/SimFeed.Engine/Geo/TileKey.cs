using NavigationToolkit.Model;
using NavigationToolkit.Utils;

namespace SimFeed.Engine.Geo;

/// <summary>A Web Mercator tile.</summary>
public readonly record struct TileKey(int Z, int X, int Y)
{
    public const double MaxLatitude = 85.05;

    /// <summary>Latitude and longitude of a point in the tile. U goes east and V goes south, 0 to 1.</summary>
    public (double Latitude, double Longitude) ToGeo(double u, double v)
    {
        double n = 1 << Z;
        var lat = Math.Atan(Math.Sinh(Math.PI * (1 - 2 * (Y + v) / n))) / AngleUtils.PiOver180;   // not RadToDeg, which makes southern latitudes positive
        return (lat, (X + u) / n * 360 - 180);
    }

    /// <summary>Where a coordinate lies in this tile. Outside 0 to 1 it is in another tile.</summary>
    public (double U, double V) FromGeo(double latitude, double longitude)
    {
        var (x, y) = Position(latitude, longitude, Z);
        return (x - X, y - Y);
    }

    public static TileKey At(double latitude, double longitude, int z)
    {
        var (x, y) = Position(latitude, longitude, z);
        var n = 1 << z;
        return new(z, (((int)Math.Floor(x) % n) + n) % n, Math.Clamp((int)Math.Floor(y), 0, n - 1));
    }

    static (double X, double Y) Position(double latitude, double longitude, int z)
    {
        double n = 1 << z;
        var s = Math.Sin(AngleUtils.DegToRad(Math.Clamp(latitude, -MaxLatitude, MaxLatitude)));
        return ((longitude + 180) / 360 * n, (0.5 - Math.Log((1 + s) / (1 - s)) / (4 * Math.PI)) * n);
    }

    public TileKey Child(int i) => new(Z + 1, X * 2 + (i & 1), Y * 2 + (i >> 1));

    /// <summary>The tile itself, or the one of the given zoom that contains it.</summary>
    public TileKey Up(int zoom) => Z <= zoom ? this : new(zoom, X >> Z - zoom, Y >> Z - zoom);

    /// <summary>The tile's width on the ground, in metres.</summary>
    public double GroundSize => 2 * Math.PI * Ellipsoid.WGS84.SemiMajorAxisMeters * Math.Cos(AngleUtils.DegToRad(ToGeo(0.5, 0.5).Latitude)) / (1 << Z);

    public override string ToString() => $"{Z}/{X}/{Y}";
}
