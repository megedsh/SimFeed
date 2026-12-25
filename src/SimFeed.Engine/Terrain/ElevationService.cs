using Microsoft.Extensions.Logging;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;

namespace SimFeed.Engine.Terrain;

/// <summary>Combines the providers: DTED where there is any, and Terrarium everywhere else.</summary>
public sealed class ElevationService
{
    readonly IElevationProvider? _dted, _terrarium;

    public ElevationService(EngineOptions options, TileDownloader downloader, ILoggerFactory logs)
        : this(
            options.Elevation.DtedDirectory is { Length: > 0 } d ? new DtedProvider(d, logs.CreateLogger<DtedProvider>()) : null,
            new TerrariumProvider(options, downloader, logs))
    { }

    public ElevationService(IElevationProvider? dted, IElevationProvider? terrarium) => (_dted, _terrarium) = (dted, terrarium);

    /// <summary>Metres above sea level. Places without any data are at 0.</summary>
    public async Task<float[]> SampleAsync(IReadOnlyList<(double Latitude, double Longitude)> points, int zoom, CancellationToken ct)
    {
        var first = _dted is null ? null : await _dted.SampleAsync(points, zoom, ct);
        var result = new float[points.Count];
        if (first is not null && first.Weights.All(w => w >= 1) || _terrarium is null)
        {
            for (var i = 0; first is not null && i < result.Length; i++) result[i] = float.IsNaN(first.Heights[i]) ? 0 : first.Heights[i];
            return result;
        }
        var second = await _terrarium.SampleAsync(points, zoom, ct);
        for (var i = 0; i < result.Length; i++)
        {
            var w = first?.Weights[i] ?? 0;
            result[i] = w <= 0 ? second.Heights[i] : first!.Heights[i] * w + second.Heights[i] * (1 - w);
        }
        return result;
    }
}
