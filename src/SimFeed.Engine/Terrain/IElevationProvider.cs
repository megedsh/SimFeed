namespace SimFeed.Engine.Terrain;

/// <summary>A source of ground heights in metres above mean sea level (EGM96), which is how elevation data is published.</summary>
public interface IElevationProvider
{
    /// <summary>
    /// Heights for the points, in the same order. NaN where the source has no data. The weight says how far the
    /// height should be trusted, 0 to 1, and falls off towards gaps so that another source can blend in.
    /// </summary>
    Task<ElevationSamples> SampleAsync(IReadOnlyList<(double Latitude, double Longitude)> points, int zoom, CancellationToken ct);
}

public sealed record ElevationSamples(float[] Heights, float[] Weights);
