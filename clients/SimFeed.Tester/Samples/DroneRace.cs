using System.Diagnostics;
using System.Net.Http;
using SimFeed.Client;
using SimFeed.Contracts;

namespace SimFeed.Tester.Samples;

/// <summary>
/// Three drones race through gates in Monument Valley, over and over until the sample is stopped. Each has a camera with
/// little detail and a HUD, as its pilot sees it. The main camera is on a fourth drone, which flies along above the race.
/// It only moves its mount: turning and zooming are left to the user.
/// </summary>
public sealed class DroneRace : Sample
{
    const double Latitude = 36.9730, Longitude = -110.0655;   // the start, on the flat ground between the buttes
    const double Ahead = 318;   // from the start to the buttes, in degrees from north
    const string MainCamera = "main-camera", CameraDrone = "camera-drone";

    /// <summary>In seconds after a round begins on the ground. The rest depends on how long the race takes.</summary>
    const double TakeOff = 4, InPlace = 7, Go = 11;
    const double LaneWidth = 2.4;   // metres between the drones, so that they never touch
    const double GateWidth = 10, GateHeight = 6.5, PostWidth = 0.45;

    sealed record Pilot(string Id, string Name, string Color);
    static readonly Pilot[] Pilots = [new("racer-1", "Ava", "#4D8DFF"), new("racer-2", "Kai", "#35E05A"), new("racer-3", "Noa", "#F02FA0")];
    static readonly string[] Places = ["1st", "2nd", "3rd"];

    /// <summary>The corners of the track, metres above the ground, and what stands there: the lowest height of a gate's opening.</summary>
    static readonly (TrackPoint Place, double? Gate)[] Course =
    [
        (new(0, 0, 3), null), (new(40, 0, 3), 0), (new(82, 6, 4), null), (new(112, 34, 5), 0), (new(98, 70, 6), null), (new(58, 72, 4), 0),
        (new(24, 48, 4), null), (new(-10, 62, 7), 0), (new(-40, 92, 11), null), (new(-78, 96, 11.5), 8), (new(-112, 72, 8), null),
        (new(-116, 34, 4), 0), (new(-92, 6, 3), null), (new(-50, 0, 3), 0),
    ];

    /// <summary>Metres to the right and ahead of the start.</summary>
    static readonly (double Right, double Ahead)[] Groups = [(-24, 14), (-13, 15), (17, 14)], Single = [(-19, 13), (-9, 13.5), (12, 13), (23, 13.5)];
    static readonly string[] Clothes = ["#E0B52A", "#E8E8E6", "#C0302A", "#2458A6"];

    /// <summary>A few clouds, and the morning sun on this side of the buttes.</summary>
    static readonly CameraWeather Morning = new() { CloudCover = 0.25, CloudSpeed = 5, CloudHeading = 60, SunAzimuth = 125, SunElevation = 38 };

    SimFeedClient _client = null!;
    string _world = "";
    double _ground, _finishLine;   // metres above the ellipsoid, and along the track
    RaceTrack _track = null!;

    public override string Name => "Drone race";
    public override string About => "Three racing drones in Monument Valley, Arizona, each with its own camera, and one camera above them";

    double Finish => Go + _track.Seconds;
    double Landing => Finish + 3;
    double Landed => Landing + 4;
    double Cycle => Landed + 6;

    public override async Task BuildAsync(SimFeedClient client, string worldId)
    {
        (_client, _world) = (client, worldId);
        _ground = await GroundAsync(default);
        // The track follows the ground.
        var corners = await Task.WhenAll(Course.Select(async c => c.Place with { Up = c.Place.Up + await GroundAsync(c.Place) - _ground }));
        _track = new(corners, Pilots.Length);
        _finishLine = _track.Distance - _track.LapLength + _track.Nearest(Course[^1].Place);

        var (place, attitude) = Above(0);
        await AddCameraAsync(MainCamera, "Race from above", place, attitude, new() { Tilt = -9, FieldOfView = 70 }, VideoQuality.High);
        foreach (var (pilot, i) in Pilots.Select((p, i) => (p, i)))
        {
            (place, attitude) = Nose(RacerAt(i, 0));
            // Racing cameras look up, because the drone leans forward when it is fast.
            await AddCameraAsync(CameraOf(pilot), $"{pilot.Name}'s drone", place, attitude, new() { Tilt = 20, FieldOfView = 95 }, VideoQuality.Low);
            foreach (var overlay in Enum.GetValues<CameraOverlay>()) await client.AddOverlayAsync(worldId, CameraOf(pilot), overlay);
        }

        await AddAsync(CameraDrone, EntityModel.Drone, CameraDroneAt(0).Coordinates!, 0, null, EntityPalette.White);
        foreach (var (pilot, i) in Pilots.Select((p, i) => (p, i)))
        {
            var now = Telemetry(pilot.Id, t => RacerAt(i, t), 0);
            await client.AddEntityAsync(worldId, new()
            {
                Id = pilot.Id, Name = $"{pilot.Name}'s drone", Model = EntityModel.Drone, Color = pilot.Color, Text = pilot.Name, Classification = "Racing drone",
                Coordinates = now.Coordinates!, Orientation = now.Orientation, VelocityEnu = now.VelocityEnu,
            });
            await client.AddOverlayAsync(worldId, pilot.Id, EntityOverlay.Text, new() { Color = pilot.Color, BackgroundOpacity = 0.7 });
            // The pilots stand beside the start and look at their drones.
            await AddAsync($"pilot-{i + 1}", EntityModel.Person, At(new(-6 + i * 3, 8, 0)), Ahead + 150, null, pilot.Color, stick: true);
        }

        foreach (var ((corner, lowest), i) in Course.Select((c, i) => (c, i)))
            if (lowest is { } bottom) await AddGateAsync($"gate-{i}", _track.Nearest(corner), bottom, i == Course.Length - 1);

        await AddAsync("fence", EntityModel.Box, At(new(0, 11, 0)), Ahead + 90, new() { Length = 60, Width = 0.15, Height = 0.6 }, EntityPalette.White, stick: true);
        await AddAsync("van", EntityModel.Truck, At(new(4, 20, 0)), Ahead + 80, null, EntityPalette.White, stick: true);
        foreach (var ((right, ahead), i) in Groups.Select((p, i) => (p, i)))
            await AddAsync($"spectators-{i + 1}", EntityModel.PersonGroup, At(new(right, ahead, 0)), Ahead + 160 + i * 20, null, Clothes[i], stick: true);
        foreach (var ((right, ahead), i) in Single.Select((p, i) => (p, i)))
            await AddAsync($"spectator-{i + 1}", EntityModel.Person, At(new(right, ahead, 0)), Ahead + 155 + i * 15, null, Clothes[^(i + 1)], stick: true);
    }

    public override async Task RunAsync(WorldConnection live, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        var labels = Pilots.Select(p => p.Name).ToArray();
        var labelling = Task.CompletedTask;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await timer.WaitForNextTickAsync(stop))
        {
            var time = clock.Elapsed.TotalSeconds;
            await live.SendAsync(Everything(time), stop);
            // The race does not wait for the labels.
            if (labelling.IsCompleted) labelling = ShowLabelsAsync(labels, time, stop);
        }
    }

    /// <summary>A label that cannot be shown is left out, because the user may have removed the drone.</summary>
    async Task ShowLabelsAsync(string[] labels, double time, CancellationToken stop)
    {
        for (var i = 0; i < Pilots.Length; i++)
        {
            var label = Label(i, time);
            if (label == labels[i]) continue;
            labels[i] = label;
            try { await _client.UpdateEntityAsync(_world, Pilots[i].Id, new() { Text = label }, stop); }
            catch (Exception e) when (e is SimFeedException or HttpRequestException or OperationCanceledException) { }
        }
    }

    // ---- what happens, as a function of time

    TelemetryMessage Everything(double time) => new()
    {
        Entities = [.. Pilots.Select((p, i) => Telemetry(p.Id, t => RacerAt(i, t), time)), CameraDroneAt(time)],
        Mounts = [.. Pilots.Select((p, i) => Mount(CameraOf(p), Nose(RacerAt(i, time)))), Mount(MainCamera, Above(time))],
    };

    /// <summary>The place in the race and the name, or only the name while there is no race.</summary>
    string Label(int pilot, double time)
    {
        var t = time % Cycle;
        if (t < Go + 1.5 || t > Landed) return Pilots[pilot].Name;
        return $"{Places[Enumerable.Range(0, Pilots.Length).Count(other => Behind(other).CompareTo(Behind(pilot)) < 0)]}  {Pilots[pilot].Name}";

        // Once through the last gate, a place is final. The other drones are ordered by how far they are.
        (double Finished, double ToGo) Behind(int i)
        {
            var finished = _track.Passes(Way(i, time), _finishLine);
            return t - Go >= finished ? (finished, 0) : (double.MaxValue, -_track.Flown(Way(i, time), t - Go));
        }
    }

    /// <summary>In every round, each pilot races in another way, so that not always the same one wins.</summary>
    int Way(int pilot, double time) => (pilot + (int)(time / Cycle)) % Pilots.Length;

    TrackPoint PlaceOf(int pilot, double time)
    {
        var t = time % Cycle;
        var metres = _track.Flown(Way(pilot, time), t - Go);
        var along = _track.Direction(metres);
        var place = _track.At(metres) + new TrackPoint(along.Ahead, -along.Right, 0) * ((pilot - 1) * LaneWidth);
        // On the ground before and after the race.
        var down = 1 - Part(t, TakeOff, InPlace) + Part(t, Landing, Landed);
        return place with { Up = place.Up - down * (Course[0].Place.Up - 0.05) };
    }

    static double Part(double t, double start, double end) => Math.Clamp((t - start) / (end - start), 0, 1) is var x ? x * x * (3 - 2 * x) : 0;

    // ---- how a drone looks while it moves

    readonly record struct State(TrackPoint Place, TrackPoint Velocity, Orientation Attitude);

    /// <summary>A multirotor leans to where it accelerates, and forward against the wind of its own speed.</summary>
    State RacerAt(int pilot, double time)
    {
        const double Around = 0.8, Drag = 0.15, Gravity = 9.81;
        TrackPoint before = PlaceOf(pilot, Math.Max(time - Around, 0)), now = PlaceOf(pilot, time), after = PlaceOf(pilot, time + Around);
        var velocity = (after - before) * (1 / (2 * Around));
        var push = (after + before - now * 2) * (1 / (Around * Around)) + velocity * Drag + new TrackPoint(0, 0, Gravity);
        var nose = _track.Direction(_track.Flown(Way(pilot, time), time % Cycle - Go));
        var forward = push.Right * nose.Right + push.Ahead * nose.Ahead;
        var sideways = push.Right * nose.Ahead - push.Ahead * nose.Right;
        return new(now, velocity, new(Heading(nose), -Degrees(Math.Atan2(forward, push.Up)), Degrees(Math.Atan2(sideways, Math.Sqrt(forward * forward + push.Up * push.Up)))));
    }

    /// <summary>The camera is in front of the drone, so that the drone is not in its picture.</summary>
    (GeoPosition Place, Orientation Attitude) Nose(State drone)
    {
        var heading = (drone.Attitude.Heading - Ahead) * Math.PI / 180;
        return (At(drone.Place + new TrackPoint(Math.Sin(heading), Math.Cos(heading), 0.2) * 0.9), drone.Attitude);
    }

    /// <summary>The camera drone stays on this side of the race, so that the buttes are behind it, and takes its time to follow.</summary>
    (GeoPosition Place, Orientation Attitude) Above(double time)
    {
        const int Moments = 12;
        var middle = default(TrackPoint);
        for (var m = 0; m < Moments; m++)
            for (var i = 0; i < Pilots.Length; i++)
                middle += PlaceOf(i, Math.Max(time + (m - Moments / 2) * 0.3, 0)) * (1.0 / Moments / Pilots.Length);
        var camera = new TrackPoint(middle.Right * 0.9 - 9, middle.Ahead * 0.85 - 29, 12);
        return (At(camera), new(Heading(middle - camera)));
    }

    EntityTelemetry CameraDroneAt(double time)
    {
        var (place, attitude) = Above(time);
        return new() { Id = CameraDrone, Coordinates = new(place.Latitude, place.Longitude, place.Altitude + 0.4), Orientation = attitude };
    }

    // ---- what the world is told

    static string CameraOf(Pilot pilot) => $"{pilot.Id}-camera";

    Task AddCameraAsync(string id, string name, GeoPosition place, Orientation attitude, CameraState camera, VideoQuality quality)
    {
        camera.Weather = Morning;
        return _client.AddMountAsync(_world, new() { Id = id, Name = name, Coordinates = place, Orientation = attitude, Camera = camera, Quality = quality });
    }

    /// <summary>Two posts and a bar across the track, and a second bar below when the opening is high up.</summary>
    async Task AddGateAsync(string id, double metres, double bottom, bool isFinish)
    {
        var along = _track.Direction(metres);
        var middle = _track.At(metres);
        middle = middle with { Up = await GroundAsync(middle) - _ground };
        var side = new TrackPoint(along.Ahead, -along.Right, 0) * (GateWidth / 2);
        var (top, heading) = (bottom + GateHeight, Heading(along));
        var (post, bar) = isFinish ? (EntityPalette.Black, EntityPalette.White) : (EntityPalette.White, "#00B8D4");
        // The posts begin in the ground, which is not quite level.
        var size = new EntitySize { Length = PostWidth, Width = PostWidth, Height = top + 1 };
        await AddAsync($"{id}-left", EntityModel.Cylinder, At(middle - side + new TrackPoint(0, 0, -1)), heading, size, post);
        await AddAsync($"{id}-right", EntityModel.Cylinder, At(middle + side + new TrackPoint(0, 0, -1)), heading, size, post);
        size = new() { Length = PostWidth, Width = GateWidth + PostWidth, Height = 1.1 };
        await AddAsync($"{id}-top", EntityModel.Box, At(middle + new TrackPoint(0, 0, top)), heading, size, bar);
        if (bottom > 0) await AddAsync($"{id}-bottom", EntityModel.Box, At(middle + new TrackPoint(0, 0, bottom - size.Height)), heading, size, bar);
    }

    Task AddAsync(string id, EntityModel model, GeoPosition place, double heading, EntitySize? size, string color, bool stick = false) =>
        _client.AddEntityAsync(_world, new() { Id = id, Model = model, Coordinates = place, Orientation = new(heading % 360), Size = size, Color = color, StickToGround = stick });

    EntityTelemetry Telemetry(string id, Func<double, State> path, double time)
    {
        var state = path(time);
        var (east, north) = Turned(state.Velocity);
        return new() { Id = id, Coordinates = At(state.Place), Orientation = state.Attitude, VelocityEnu = new(east, north, state.Velocity.Up) };
    }

    static MountTelemetry Mount(string id, (GeoPosition Place, Orientation Attitude) at) => new() { Id = id, Coordinates = at.Place, Orientation = at.Attitude };

    async Task<double> GroundAsync(TrackPoint place)
    {
        var at = At(place);
        return (await _client.GetTerrainAsync(at.Latitude, at.Longitude)).GroundAltitude;
    }

    static double Degrees(double radians) => radians * 180 / Math.PI;
    static double Heading(TrackPoint direction) => (Degrees(Math.Atan2(direction.Right, direction.Ahead)) + Ahead + 360) % 360;

    static (double East, double North) Turned(TrackPoint p)
    {
        var (sin, cos) = Math.SinCos(Ahead * Math.PI / 180);
        return (p.Right * cos + p.Ahead * sin, p.Ahead * cos - p.Right * sin);
    }

    GeoPosition At(TrackPoint place)
    {
        var (east, north) = Turned(place);
        return new(Latitude + north / 111320, Longitude + east / (111320 * Math.Cos(Latitude * Math.PI / 180)), _ground + place.Up);
    }
}
