using System.Collections.Concurrent;
using NavigationToolkit.EGM96;

namespace SimFeed.Engine.Geo;

/// <summary>
/// EGM96 undulation: ellipsoid height = sea level height + undulation. The full model is slow, so it is evaluated on
/// a 1/8 degree grid when needed and interpolated in between, which stays within a few centimetres.
/// </summary>
public static class Geoid
{
    const int PerDegree = 8;
    static readonly ConcurrentDictionary<(int, int), double> Nodes = new();

    public static double Undulation(double latitude, double longitude)
    {
        double y = latitude * PerDegree, x = longitude * PerDegree;
        int y0 = (int)Math.Floor(y), x0 = (int)Math.Floor(x);
        double fy = y - y0, fx = x - x0;
        return (Node(y0, x0) * (1 - fx) + Node(y0, x0 + 1) * fx) * (1 - fy) +
               (Node(y0 + 1, x0) * (1 - fx) + Node(y0 + 1, x0 + 1) * fx) * fy;
    }

    static double Node(int y, int x)
    {
        const int around = 360 * PerDegree;
        x = ((x % around) + around) % around;
        return Nodes.GetOrAdd((y, x), k => Egm96.Undulation(
            Math.Clamp(k.Item1 / (double)PerDegree, -90, 90), k.Item2 / (double)PerDegree));
    }
}
