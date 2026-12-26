using System.Diagnostics;
using System.Net.Http;
using SimFeed.Client;
using SimFeed.Contracts;

namespace SimFeed.Tester.Samples;

/// <summary>
/// What the user wants, each from -1 to 1. Speed is in metres per second. LookRight, LookUp and Zoom are buttons that are
/// held, and not what the mouse does.
/// </summary>
public readonly record struct Controls(double Forward, double Right, double Up, double Turn, bool Boost, double Speed, double LookRight, double LookUp, double Zoom);

/// <summary>
/// A drone that the user flies in any world, as in a third-person game, and the camera that follows behind it. While its
/// camera is watched, the keys and the mouse are for the flight. Otherwise the drone hovers where it is.
/// </summary>
public sealed class Flight(SimFeedClient client, string worldId)
{
    const string Help = "W A S D  fly\nArrows  turn, up and down\nSpace  faster\nDrag, wheel  look around";
    readonly CancellationTokenSource _stop = new();
    PilotedDrone _drone = null!;
    int _placed;

    public string DroneId { get; private set; } = "";
    public string CameraId { get; private set; } = "";
    /// <summary>Asks for the controls as they are now.</summary>
    public Func<Controls> Controls { private get; set; } = () => default;
    /// <summary>Metres above the ground.</summary>
    public double Height => Math.Max(_drone.Position.Altitude - _drone.Ground, 0);

    /// <summary>Adds the drone and its camera to the world.</summary>
    public async Task<(Entity Drone, Mount Camera)> AddAsync(double latitude, double longitude, double height, double heading, string droneName, string cameraName, CameraWeather? weather = null)
    {
        var ground = (await client.GetTerrainAsync(latitude, longitude)).GroundAltitude;
        _drone = new(new(latitude, longitude, ground + height), heading, ground);
        var (at, behind, view) = (_drone.Entity(""), _drone.Mount(""), _drone.Camera(""));
        var drone = await client.AddEntityAsync(worldId, new()
        {
            Name = droneName, Model = EntityModel.Drone, Color = EntityPalette.Orange, Text = Help,
            Coordinates = at.Coordinates!, Orientation = at.Orientation, VelocityEnu = at.VelocityEnu,
        });
        try
        {
            await client.AddOverlayAsync(worldId, drone.Id, EntityOverlay.Text, new() { Color = "#FFFFFF" });
            var camera = await client.AddMountAsync(worldId, new()
            {
                Name = cameraName, Coordinates = behind.Coordinates!, Orientation = behind.Orientation,
                Camera = new() { FieldOfView = view.FieldOfView!.Value, Weather = weather ?? new() },
                Video = new() { Width = 1920, Height = 1080, FrameRate = 60, BitrateKbps = 18000 },   // a game needs more frames than a camera
            });
            (DroneId, CameraId) = (drone.Id, camera.Id);
            return (drone, camera);
        }
        catch
        {
            // Such as when the world has no room for another camera. A drone without one cannot be flown.
            try { await client.DeleteEntityAsync(worldId, drone.Id); }
            catch (Exception e) when (e is SimFeedException or HttpRequestException) { }
            throw;
        }
    }

    /// <summary>The mouse was dragged, in widths of the picture, or its wheel was turned.</summary>
    public void Look(double right, double down, double zoomSteps) => _drone.Look(right, down, zoomSteps);

    /// <summary>Puts the drone somewhere else, where it goes on from.</summary>
    public void Place(GeoPosition position, double heading)
    {
        _placed++;
        _drone.Place(position, heading);
    }

    /// <summary>For good. The drone and the camera stay in the world.</summary>
    public void Stop() => _stop.Cancel();

    /// <summary>Flies until it is stopped, and then ends with an OperationCanceledException.</summary>
    public async Task RunAsync(WorldConnection live, CancellationToken cancel = default)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancel, _stop.Token);
        var stop = either.Token;
        var last = Stopwatch.GetTimestamp();
        var (label, started) = (Help, false);
        Task labelling = Task.CompletedTask, asking = Task.CompletedTask;
        // Faster than the samples, because the picture runs one message behind the keys.
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(30));
        while (await timer.WaitForNextTickAsync(stop))
        {
            var now = Stopwatch.GetTimestamp();
            var controls = Controls();
            _drone.Step(controls, Math.Min(Stopwatch.GetElapsedTime(last, now).TotalSeconds, 0.2));
            last = now;
            await live.SendAsync(new TelemetryMessage { Entities = [_drone.Entity(DroneId)], Mounts = [_drone.Mount(CameraId)], Cameras = [_drone.Camera(CameraId)] }, stop);

            // The flight waits for neither of these.
            if (asking.IsCompleted) asking = FindGroundAsync(stop);
            started |= controls is not { Forward: 0, Right: 0, Up: 0, Turn: 0 };
            if (started && labelling.IsCompleted && _drone.Label != label) labelling = ShowAsync(label = _drone.Label, stop);
        }
    }

    async Task FindGroundAsync(CancellationToken stop)
    {
        try
        {
            var (at, placed) = (_drone.Position, _placed);
            var ground = (await client.GetTerrainAsync(at.Latitude, at.Longitude, stop)).GroundAltitude;
            if (placed != _placed) return;   // that was the ground somewhere else
            _drone.Ground = ground;
            await Task.Delay(250, stop);
        }
        catch (Exception e) when (e is SimFeedException or HttpRequestException or OperationCanceledException or ObjectDisposedException) { }   // the last one is still good
    }

    async Task ShowAsync(string label, CancellationToken stop)
    {
        try
        {
            await client.UpdateEntityAsync(worldId, DroneId, new() { Text = label }, stop);
            await Task.Delay(150, stop);
        }
        catch (Exception e) when (e is SimFeedException or HttpRequestException or OperationCanceledException or ObjectDisposedException) { }   // the user may have removed the drone
    }
}
