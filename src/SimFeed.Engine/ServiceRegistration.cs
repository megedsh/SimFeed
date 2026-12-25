using System.Net;
using Microsoft.Extensions.DependencyInjection;
using SimFeed.Engine.Map;
using SimFeed.Engine.Scene;
using SimFeed.Engine.Streaming;
using SimFeed.Engine.Terrain;
using SimFeed.Engine.Worlds;

namespace SimFeed.Engine;

public static class ServiceRegistration
{
    /// <summary>Adds everything except the web server. Useful for hosting the engine in another program.</summary>
    public static IServiceCollection AddSimFeedEngine(this IServiceCollection services, EngineOptions options)
    {
        services.AddSingleton(options);
        services.AddHttpClient();
        services.AddHttpClient(TileDownloader.ClientName, c =>
        {
            c.Timeout = TimeSpan.FromSeconds(30);
            c.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        .RemoveAllLoggers();   // they would write addresses to the log, and some contain a key
        services.AddSingleton<Throughput>();
        services.AddSingleton<TileDownloader>();
        services.AddSingleton<ServedTiles>();
        services.AddSingleton<ElevationService>();
        services.AddSingleton<TileBuilder>();
        services.AddSingleton<EncoderSelector>();
        services.AddSingleton<WorldManager>();
        services.AddSingleton<RenderService>();
        services.AddSingleton<RtspOutput>();
        services.AddSingleton<WebRtcOutput>();
        services.AddHostedService(p => p.GetRequiredService<Throughput>());
        services.AddHostedService(p => p.GetRequiredService<WorldManager>());
        services.AddHostedService(p => p.GetRequiredService<RenderService>());
        services.AddHostedService(p => p.GetRequiredService<RtspOutput>());
        services.AddHostedService(p => p.GetRequiredService<WebRtcOutput>());
        return services;
    }
}
