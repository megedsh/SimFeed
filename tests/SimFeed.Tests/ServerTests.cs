using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using SimFeed.Client;
using SimFeed.Contracts;
using SimFeed.Tools;
using SkiaSharp;

namespace SimFeed.Tests;

/// <summary>Runs the real server on a free port. Needs OpenGL, which Linux without a graphics card has through Mesa.</summary>
public sealed class ServerFixture : IAsyncLifetime
{
    Process? _process;
    readonly string _data = Directory.CreateTempSubdirectory("simfeed-data").FullName;
    readonly List<string> _output = [];
    public Uri Address { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        using (var l = new TcpListener(IPAddress.Loopback, 0))
        {
            l.Start();
            Address = new($"http://127.0.0.1:{((IPEndPoint)l.LocalEndpoint).Port}");
        }
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = AppContext.BaseDirectory };
        foreach (var a in new[] { "SimFeed.Server.dll", $"--SimFeed:Server:Port={Address.Port}", $"--SimFeed:DataDirectory={_data}", "--SimFeed:Map:BuildingTypesUrl=", "--SimFeed:Streaming:RtspPort=0", "--SimFeed:Streaming:WebRtcUdpPort=0" })
            start.ArgumentList.Add(a);
        _process = Process.Start(start)!;
        _process.OutputDataReceived += (_, e) => { lock (_output) _output.Add(e.Data ?? ""); };
        _process.ErrorDataReceived += (_, e) => { lock (_output) _output.Add(e.Data ?? ""); };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        using var client = new SimFeedClient(Address);
        for (var i = 0; i < 120 && !_process.HasExited; i++)
        {
            try { await client.GetStatusAsync(); return; }
            catch (HttpRequestException) { await Task.Delay(250); }
        }
        lock (_output) throw new InvalidOperationException("The server did not start:\n" + string.Join('\n', _output));
    }

    public Task DisposeAsync()
    {
        if (_process is { HasExited: false }) _process.Kill(true);
        _process?.WaitForExit(5000);
        Directory.Delete(_data, true);
        return Task.CompletedTask;
    }
}

public sealed class ServerTests(ServerFixture server) : IClassFixture<ServerFixture>, IDisposable
{
    readonly SimFeedClient _client = new(server.Address);
    public void Dispose() => _client.Dispose();

    static async Task Until(Func<bool> done, string what)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(25);
        Assert.True(done(), what);
    }

    [Fact]
    public async Task The_csharp_client_covers_the_api()
    {
        var w = await _client.CreateWorldAsync("Test");
        var e = await _client.AddEntityAsync(w.Id, new() { Name = "Truck 1", Model = EntityModel.Truck, Coordinates = new(47.14, 9.52, 505) });
        Assert.Equal((EntityModel.Truck, 8.0), (e.Model, e.Size.Length));
        e = await _client.UpdateEntityAsync(w.Id, e.Id, new() { Size = new() { Length = 8, Width = 3, Height = 4 } });
        Assert.Equal((8.0, 3.0, 4.0), (e.Size.Length, e.Size.Width, e.Size.Height));
        e = await _client.UpdateEntityAsync(w.Id, e.Id, new() { Color = "#00FF00" });
        Assert.Equal(("#00FF00", "Truck 1", 505.0), (e.Color, e.Name, e.Coordinates.Altitude));
        var m = await _client.AddMountAsync(w.Id, new() { Id = "cam", Coordinates = new(47.14, 9.52, 600) });
        Assert.EndsWith($"/api/worlds/{w.Id}/mounts/cam/whep", m.Streams.WebRtc);
        m = await _client.UpdateCameraAsync(w.Id, "cam", new() { Tilt = -20 });
        Assert.Equal((-20, 60), (m.Camera.Tilt, m.Camera.FieldOfView));
        m = await _client.UpdateMountAsync(w.Id, "cam", new() { Orientation = new(90) });
        Assert.Equal(90, m.Orientation.Heading);

        var all = await _client.GetWorldAsync(w.Id);
        Assert.Equal((1, 1), (all.Entities.Length, all.Mounts.Length));
        await _client.DeleteEntityAsync(w.Id, e.Id);
        await _client.DeleteMountAsync(w.Id, "cam");
        Assert.Empty(await _client.GetEntitiesAsync(w.Id));
        Assert.Empty(await _client.GetMountsAsync(w.Id));
        await _client.DeleteWorldAsync(w.Id);
        var gone = await Assert.ThrowsAsync<SimFeedException>(() => _client.GetWorldAsync(w.Id));
        Assert.Equal(HttpStatusCode.NotFound, gone.Status);
        Assert.Equal("There is no such world.", gone.Message);
    }

    [Fact]
    public async Task A_thermal_camera_draws_in_grey()
    {
        using var http = new HttpClient { BaseAddress = server.Address };
        var w = await _client.CreateWorldAsync("Thermal");
        var m = await _client.AddMountAsync(w.Id, new() { Id = "cam", Coordinates = new(47.14, 9.52, 600), Camera = new() { Sensor = CameraSensor.WhiteHot } });
        Assert.Equal(CameraSensor.WhiteHot, m.Camera.Sensor);
        // Sky only, so no map data is needed. White hot and black hot are each other's negative.
        await _client.UpdateCameraAsync(w.Id, "cam", new() { Tilt = 80 });
        var white = await Picture(w.Id);
        m = await _client.UpdateCameraAsync(w.Id, "cam", new() { Sensor = CameraSensor.BlackHot });
        Assert.Equal((CameraSensor.BlackHot, 80), (m.Camera.Sensor, m.Camera.Tilt));
        var black = await Picture(w.Id);
        Assert.True(white.Blue - white.Red is > -5 and < 5, $"White hot is not grey: {white}");
        Assert.True(white.Red < 60 && black.Red > 195, $"A cold sky is dark when white is hot: {white}, {black}");

        Task<byte[]> Jpeg(string world) => http.GetByteArrayAsync($"api/worlds/{world}/mounts/cam/snapshot.jpg");
        async Task<SKColor> Picture(string world)
        {
            using var picture = SKBitmap.Decode(await Jpeg(world));
            return picture.GetPixel(picture.Width / 2, picture.Height / 2);
        }
    }

    [Fact]
    public async Task Each_camera_has_its_own_weather()
    {
        using var http = new HttpClient { BaseAddress = server.Address };
        var w = await _client.CreateWorldAsync("Weather");
        var clear = await _client.AddMountAsync(w.Id, new() { Id = "clear", Coordinates = new(47.14, 9.52, 600), Camera = new() { Tilt = 80 } });
        await _client.AddMountAsync(w.Id, new() { Id = "grey", Coordinates = new(47.14, 9.52, 600), Camera = new() { Tilt = 80, Weather = new() { CloudCover = 1 } } });
        Assert.Equal((0.0, 1.0, 1.0), (clear.Camera.Weather!.CloudCover, clear.Camera.Weather.Sunlight, clear.Camera.Weather.Shadows));
        var grey = await _client.UpdateCameraAsync(w.Id, "grey", new() { Weather = new() { Shadows = 0.5 } });
        Assert.Equal((1.0, 0.5), (grey.Camera.Weather!.CloudCover, grey.Camera.Weather.Shadows));
        // Sky only, so no map data is needed. Blue without clouds, grey with them.
        var blue = await Picture("clear");
        var cloudy = await Picture("grey");
        Assert.True(blue.Blue - blue.Red > cloudy.Blue - cloudy.Red + 20, $"Clear {blue}, overcast {cloudy}");

        async Task<SKColor> Picture(string mount)
        {
            using var picture = SKBitmap.Decode(await http.GetByteArrayAsync($"api/worlds/{w.Id}/mounts/{mount}/snapshot.jpg"));
            return picture.GetPixel(picture.Width / 2, picture.Height / 2);
        }
    }

    [Fact]
    public async Task The_hud_is_drawn_in_the_video_and_taken_off_again()
    {
        using var http = new HttpClient { BaseAddress = server.Address };
        var w = await _client.CreateWorldAsync("HUD");
        // Sky only, so no map data is needed.
        await _client.AddMountAsync(w.Id, new() { Id = "cam", Coordinates = new(47.14, 9.52, 600), Camera = new() { Tilt = 80 } });
        var m = await _client.AddOverlayAsync(w.Id, "cam", CameraOverlay.Hud, new() { Color = "#FF0000", Thickness = 10 });
        Assert.Equal([CameraOverlay.Hud], m.Overlays.Select(o => o.Overlay));
        Assert.True(await RedPixels() > 1000);
        await _client.RemoveOverlayAsync(w.Id, "cam", CameraOverlay.Hud);
        Assert.Equal(0, await RedPixels());

        async Task<int> RedPixels()
        {
            using var picture = SKBitmap.Decode(await http.GetByteArrayAsync($"api/worlds/{w.Id}/mounts/cam/snapshot.jpg"));
            return picture.Pixels.Count(p => p.Red > 200 && p.Green < 90);
        }
    }

    [Fact]
    public async Task The_text_of_a_camera_is_drawn_in_the_lower_left_corner()
    {
        using var http = new HttpClient { BaseAddress = server.Address };
        var w = await _client.CreateWorldAsync("Text");
        // Sky only, so no map data is needed.
        await _client.AddMountAsync(w.Id, new() { Id = "cam", Coordinates = new(47.14, 9.52, 600), Camera = new() { Tilt = 80 }, Text = "Giza" });
        Assert.Empty(await RedPixels());
        await _client.AddOverlayAsync(w.Id, "cam", CameraOverlay.Text, new() { Color = "#FF0000", Background = "#FF0000", BackgroundOpacity = 1 });
        var one = await RedPixels();
        Assert.True(one.Count > 1000 && one.All(p => p.X < 200 && p.Y > 1000), $"{one.Count} pixels");
        var m = await _client.UpdateMountAsync(w.Id, "cam", new() { Text = "Giza\n14:05" });
        Assert.Equal("Giza\n14:05", m.Text);
        Assert.True((await RedPixels()).Count > 1.8 * one.Count);
        await _client.UpdateMountAsync(w.Id, "cam", new() { Text = "" });
        Assert.Empty(await RedPixels());

        async Task<List<(int X, int Y)>> RedPixels()
        {
            using var picture = SKBitmap.Decode(await http.GetByteArrayAsync($"api/worlds/{w.Id}/mounts/cam/snapshot.jpg"));
            var pixels = picture.Pixels;
            return [.. Enumerable.Range(0, pixels.Length).Where(i => pixels[i].Red > 200 && pixels[i].Green < 90).Select(i => (i % picture.Width, i / picture.Width))];
        }
    }

    [Fact]
    public async Task Telemetry_goes_in_and_feedback_comes_out()
    {
        var w = await _client.CreateWorldAsync();
        await _client.AddMountAsync(w.Id, new() { Id = "cam", Coordinates = new(47.14, 9.52, 600) });
        await _client.AddEntityAsync(w.Id, new() { Id = "car", Coordinates = new(47.14, 9.52, 505) });
        using var live = _client.Connect(w.Id);
        MountFeedback? last = null;
        var events = new List<EventMessage>();
        string? error = null;
        live.Feedback += f => { foreach (var m in f.Mounts) last = m; };
        live.Changed += c => { lock (events) events.Add(c); };
        live.Error += e => error = e;
        await live.StartAsync();
        await Until(() => last is not null, "the state at the start");
        Assert.Equal(600, last!.Coordinates.Altitude);

        Assert.True(await live.MoveMountAsync("cam", new(47.15, 9.53, 700), new(45)));
        await Until(() => last.Coordinates.Altitude == 700 && last.Orientation.Heading == 45, "the mount's feedback");
        await live.PointCameraAsync("cam", pan: 30, fieldOfView: 20);
        await Until(() => last.Camera is { Pan: 30, FieldOfView: 20 }, "the camera's feedback");
        await live.SendAsync(new PtzMessage { MountId = "cam", PanRate = 40 });
        await Until(() => last.Camera.Pan > 40, "movement after a PTZ message");
        await live.MoveEntityAsync("car", new(47.2, 9.6, 480));
        await live.MoveEntityAsync("nobody", new(47.2, 9.6, 480));
        await Until(() => error is not null, "an error for an unknown entity");
        Assert.Equal(480, (await _client.GetEntityAsync(w.Id, "car")).Coordinates.Altitude);

        await _client.DeleteEntityAsync(w.Id, "car");
        await Until(() => { lock (events) return events.Any(e => e is { Change: WorldChange.EntityRemoved, Id: "car" }); }, "an event for the removed entity");
        await _client.DeleteWorldAsync(w.Id);
        await Until(() => !live.IsConnected, "the connection ends with the world");
    }

    [Fact]
    public async Task A_camera_tracks_an_entity_and_reports_where_it_points()
    {
        var w = await _client.CreateWorldAsync("Tracking");
        await _client.AddMountAsync(w.Id, new() { Id = "cam", Coordinates = new(0, 9, 600), Orientation = new(90) });
        await _client.AddEntityAsync(w.Id, new() { Id = "jet", Model = EntityModel.Boeing737, Coordinates = new(0.01, 9.01, 600) });
        using var live = _client.Connect(w.Id);
        MountFeedback? last = null;
        live.Feedback += f => last = f.Mounts[0];
        await live.StartAsync();

        Assert.Equal("jet", (await _client.TrackAsync(w.Id, "cam", "jet")).TrackedEntityId);
        await Until(() => last is { TrackedEntityId: "jet", Camera.Pan: > -45.5 and < -44.5 }, "north-east is 45 degrees left of east");
        // A simulator sends the feedback back, a moment late. That must not end the tracking.
        await live.SendAsync(new TelemetryMessage { Entities = [new() { Id = "jet", Coordinates = new(-0.01, 9.01, 600) }], Cameras = [new() { MountId = "cam", Pan = -45, Tilt = 0, FieldOfView = 20 }] });
        await Until(() => last is { TrackedEntityId: "jet", Camera: { Pan: > 44.5 and < 45.5, FieldOfView: 20 } }, "it follows the jet, and zooms");

        await live.SendAsync(new PtzMessage { MountId = "cam", PanRate = 40 });
        await Until(() => last is { TrackedEntityId: null, Camera.Pan: > 50 }, "turning it by hand ends the tracking");
        await _client.TrackAsync(w.Id, "cam", "jet");
        await Until(() => last!.TrackedEntityId == "jet", "tracking again");
        await _client.DeleteEntityAsync(w.Id, "jet");
        await Until(() => last!.TrackedEntityId is null, "the tracking ends with the entity");
    }

    [Fact]
    public async Task A_camera_holds_its_azimuth_while_the_mount_turns()
    {
        var w = await _client.CreateWorldAsync("Holding");
        await _client.AddMountAsync(w.Id, new() { Id = "cam", Coordinates = new(47.14, 9.52, 900) });
        await _client.AddEntityAsync(w.Id, new() { Id = "balloon", Model = EntityModel.Boeing737, Coordinates = new(47.14, 9.523, 900) });
        using var live = _client.Connect(w.Id);
        MountFeedback? last = null;
        live.Feedback += f => last = f.Mounts[0];
        await live.StartAsync();

        var set = await _client.UpdateCameraAsync(w.Id, "cam", new() { Azimuth = 90, Elevation = 0, FieldOfView = 20 });
        Assert.Equal((90, 0, null), (set.Camera.Azimuth!.Value, set.Camera.Elevation!.Value, set.Camera.Hold));
        await live.AimCameraAsync("cam", hold: true);
        await Until(() => last?.Camera.Hold == true, "holding");
        await live.MoveMountAsync("cam", new(47.14, 9.52, 900), new(heading: 140, pitch: 10, roll: 20));
        await Until(() => last is { Orientation.Heading: 140, Camera: { Azimuth: 90, Elevation: 0 } }, "the same direction after the mount turned");
        await live.AimCameraAsync("cam", hold: false);
        await live.MoveMountAsync("cam", new(47.14, 9.52, 900), new(heading: 100));
        await Until(() => last is { Orientation.Heading: 100, Camera.Hold: null } && Math.Abs(last.Camera.Azimuth!.Value - 90) > 5, "it turns with the mount again");
    }

    [Fact]
    public async Task A_handler_that_fails_does_not_end_the_connection()
    {
        var w = await _client.CreateWorldAsync();
        await _client.AddMountAsync(w.Id, new() { Id = "cam", Coordinates = new(47.14, 9.52, 600) });
        using var live = _client.Connect(w.Id);
        double pan = 0;
        string? error = null;
        live.Feedback += f => { pan = f.Mounts[0].Camera.Pan; throw new InvalidOperationException("Oops"); };
        live.Error += e => error = e;
        await live.StartAsync();
        await live.PointCameraAsync("cam", pan: 30);
        await Until(() => pan == 30, "feedback after the first failure");
        Assert.Contains("Oops", error);
    }

    [Fact]
    public void The_typescript_contracts_are_up_to_date()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "SimFeed.sln"))) folder = folder.Parent;
        var written = File.ReadAllText(Path.Combine(folder.FullName, "clients/typescript/src/contracts.ts"));
        Assert.Equal(TypeScriptWriter.Write(), written.ReplaceLineEndings("\n"));   // if not: dotnet run --project tools/ContractGenerator
    }
}
