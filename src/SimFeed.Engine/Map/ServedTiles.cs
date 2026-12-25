using Microsoft.Extensions.Logging;
using SimFeed.Engine.Geo;

namespace SimFeed.Engine.Map;

/// <summary>
/// Map tiles for the maps of clients, from the same store as those for the video. So many clients that look at one place
/// need one download, and the tile servers get the caching that they ask for.
/// </summary>
public sealed class ServedTiles(EngineOptions options, TileDownloader downloader, ILogger<ServedTiles> log)
{
    readonly TileSources _map = new("map", options.Map.Sources, MapOptions.BuiltIn, TimeSpan.FromDays(options.Map.CacheDays), downloader, log);
    readonly TileSources _streets = new("streets", options.Streets.Sources, StreetsOptions.BuiltIn, TimeSpan.FromDays(options.Streets.CacheDays), downloader, log);

    /// <summary>"map" has the vector tiles that the video is made from, and "streets" has pictures.</summary>
    public (TileSources Sources, string ContentType)? Find(string kind) => kind switch
    {
        "map" => (_map, "application/vnd.mapbox-vector-tile"),
        "streets" => (_streets, "image/png"),
        _ => null,
    };
}
