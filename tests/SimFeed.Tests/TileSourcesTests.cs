using System.Net;
using System.Numerics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SimFeed.Engine;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Map;
using SkiaSharp;

namespace SimFeed.Tests;

public sealed class TileSourcesTests : IDisposable
{
    static readonly TileKey Key = new(14, 8624, 5745);
    readonly string _folder = Directory.CreateTempSubdirectory("simfeed").FullName;
    readonly TileDownloader _downloader;

    public TileSourcesTests()
    {
        var http = new ServiceCollection().AddHttpClient().BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        _downloader = new(new EngineOptions { DataDirectory = Path.Combine(_folder, "cache") }, http, new(new(), NullLogger<Throughput>.Instance), NullLogger<TileDownloader>.Instance);
    }

    public void Dispose() => Directory.Delete(_folder, true);

    TileSource Folder(string name, params TileKey[] tiles)
    {
        foreach (var t in tiles) Write(name, t);
        return new() { Name = name, Url = $"{_folder}/{name}/{{z}}-{{x}}-{{y}}" };
    }

    void Write(string name, TileKey t)
    {
        Directory.CreateDirectory(Path.Combine(_folder, name));
        File.WriteAllText(Path.Combine(_folder, name, $"{t.Z}-{t.X}-{t.Y}"), name);
    }

    // Nothing listens on port 1.
    static TileSource Broken => new() { Name = "broken", Url = "http://127.0.0.1:1/{z}/{x}/{y}" };

    TileSources Open(params TileSource[] sources) => new("test", [.. sources], new(), null, _downloader, NullLogger.Instance);

    [Fact]
    public async Task The_first_source_with_the_tile_wins()
    {
        var found = await Open(Folder("empty"), Folder("second", Key), Folder("third", Key)).GetAsync(Key, default);
        Assert.Equal("second", found!.Source.Name);
        Assert.Equal(Key, found.Key);
    }

    [Fact]
    public async Task A_source_that_fails_is_skipped_and_then_left_alone()
    {
        var sources = Open(Broken, Folder("second", Key, new(14, 1, 1)));
        Assert.Equal("second", (await sources.GetAsync(Key, default))!.Source.Name);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("second", (await sources.GetAsync(new(14, 1, 1), default))!.Source.Name);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 300);   // without asking the broken one again, which takes over a second
    }

    [Fact]
    public async Task A_larger_tile_is_used_when_nobody_has_the_right_one()
    {
        var found = await Open(Folder("a"), Folder("b", Key.Up(12))).GetAsync(Key, default);
        Assert.Equal(Key.Up(12), found!.Key);
    }

    /// <summary>A tile server that always says that its tile has to be checked before it is used again.</summary>
    sealed class TileServer : HttpMessageHandler, IHttpClientFactory
    {
        public readonly List<HttpStatusCode> Answers = [];
        public HttpClient CreateClient(string name) => new(this, false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var known = request.Headers.IfNoneMatch.Any(t => t.Tag == "\"v1\"");
            var reply = new HttpResponseMessage(known ? HttpStatusCode.NotModified : HttpStatusCode.OK) { Content = new ByteArrayContent(known ? [] : [1, 2, 3]) };
            reply.Headers.ETag = new("\"v1\"");
            reply.Headers.CacheControl = new() { MaxAge = TimeSpan.Zero };
            Answers.Add(reply.StatusCode);
            return Task.FromResult(reply);
        }
    }

    [Fact]
    public async Task An_old_tile_is_checked_and_not_downloaded_again()
    {
        var server = new TileServer();
        var downloader = new TileDownloader(new EngineOptions { DataDirectory = Path.Combine(_folder, "cache") }, server, new(new(), NullLogger<Throughput>.Instance), NullLogger<TileDownloader>.Instance);
        for (var i = 0; i < 2; i++)
            Assert.Equal([1, 2, 3], await downloader.GetAsync("test", "http://tiles.test/{z}/{x}/{y}", Key, ".tile", null, default));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.NotModified], server.Answers);
    }

    /// <summary>Answers slowly, and remembers what it was asked for.</summary>
    sealed class BuildingServer : HttpMessageHandler, IHttpClientFactory
    {
        public readonly System.Threading.Channels.Channel<string> Asked = System.Threading.Channels.Channel.CreateUnbounded<string>();
        public readonly TaskCompletionSource First = new();
        public HttpClient CreateClient(string name) => new(this, false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Writer.TryWrite(request.RequestUri!.Query);
            await First.Task;
            return new(HttpStatusCode.OK) { Content = new StringContent("<osm/>") };
        }
    }

    [Fact]
    public async Task Buildings_near_a_camera_are_asked_for_before_giants_far_away()
    {
        var server = new BuildingServer();
        var options = new EngineOptions { DataDirectory = Path.Combine(_folder, "osm") };
        options.Map.BuildingTypesUrl = "http://osm.test/?{west}";
        var osm = new OsmBuildings(options, new(options, server, new(new(), NullLogger<Throughput>.Instance), NullLogger<TileDownloader>.Instance), NullLogger.Instance);
        await osm.FindAsync(new(1, 1, 0), false, true, default);
        Assert.Equal("?0.000000", await server.Asked.Reader.ReadAsync());
        // The near one is asked for first, as the tile loader does, and the far one after it.
        await osm.FindAsync(new(2, 1, 1), true, false, default);
        await osm.FindAsync(new(2, 3, 1), false, true, default);
        server.First.SetResult();
        Assert.Equal("?-90.000000", await server.Asked.Reader.ReadAsync());
        Assert.Equal("?90.000000", await server.Asked.Reader.ReadAsync());
    }

    [Fact]
    public void Colours_come_from_the_right_part_of_the_picture_and_not_from_shadow()
    {
        using var picture = new SKBitmap(256, 256);
        using (var canvas = new SKCanvas(picture))
        {
            canvas.Clear(new SKColor(120, 90, 60));                                                                  // brown field
            canvas.DrawRect(128, 0, 128, 128, new SKPaint { Color = new SKColor(60, 110, 60) });                     // green one in the north east
            canvas.DrawRect(0, 128, 128, 128, new SKPaint { Color = new SKColor(5, 5, 8) });                         // shadow in the south west
        }
        using var data = picture.Encode(SKEncodedImageFormat.Png, 100);
        var parent = Key.Up(13);
        Vector3? Middle(int child)
        {
            using var colors = GroundColors.From(data.ToArray(), MapArea.For(parent.Child(child), 13));
            return colors!.At(0.5f, 0.5f);
        }
        Assert.True(Middle(0)!.Value.X > Middle(0)!.Value.Y);
        Assert.True(Middle(1)!.Value.Y > Middle(1)!.Value.X);
        Assert.Null(Middle(2));
    }
}
