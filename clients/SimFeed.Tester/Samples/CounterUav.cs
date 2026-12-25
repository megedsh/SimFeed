using System.Diagnostics;
using SimFeed.Client;
using SimFeed.Contracts;

namespace SimFeed.Tester.Samples;

/// <summary>
/// Drones hover over the strait between Singapore and Johor Bahru. A surveillance drone takes off from a site on the
/// shore, circles them at a distance with its camera towards them, flies home and lands, over and over until the sample is stopped. Two cameras
/// stand still and the third one is on the surveillance drone. Only the user turns them.
/// </summary>
public sealed class CounterUav : Sample
{
    const double Latitude = 1.4528, Longitude = 103.7803;   // Woodlands, east of the causeway
    const string Scout = "surveillance-drone", ScoutCamera = "drone-camera";

    /// <summary>When the surveillance drone does what, in seconds after a round starts on the pad.</summary>
    const double TakeOff = 6, FlyOut = 16, Circle = 56, TurnHome = 146, FlyHome = 152, TurnBack = 192, Land = 197, Landed = 211, Cycle = 218;
    /// <summary>The middle of the hovering drones, in metres east and north of the radar. The surveillance drone stays this far from it.</summary>
    const double GroupEast = -314, GroupNorth = 463, CircleRadius = 100;
    const double WatchHeight = 54;   // metres above the pad
    const double ScoutView = 44;     // degrees
    const double PadEast = -35, PadNorth = -12;   // no trees close by

    /// <summary>Metres east and north of the middle of the group and above the radar's ground, where the other drones hover.</summary>
    static readonly (double East, double North, double Up)[] Hovering = [(-21, -20, 50), (-20, 14, 60), (19, -12, 45), (20, 21, 57)];

    /// <summary>The airliner flies round this circle, far behind the drones.</summary>
    const double JetBearing = 335, JetDistance = 4000, JetRadius = 1200, JetHeight = 420, JetSpeed = 75;

    /// <summary>Broken clouds that drift slowly over from the strait, the same for every camera.</summary>
    static readonly CameraWeather Clouds = new() { CloudCover = 0.45, CloudSpeed = 6, CloudHeading = 120 };

    SimFeedClient _client = null!;
    string _world = "";
    double _ground, _padGround;

    public override string Name => "Drone surveillance";
    public override string About => "A drone watches other drones over the strait at Singapore, with a thermal camera";

    public override async Task BuildAsync(SimFeedClient client, string worldId)
    {
        (_client, _world) = (client, worldId);
        _ground = (await client.GetTerrainAsync(Latitude, Longitude)).GroundAltitude;
        var pad = At(PadEast, PadNorth, 0);
        _padGround = (await client.GetTerrainAsync(pad.Latitude, pad.Longitude)).GroundAltitude;

        await AddAsync("radar-mast", EntityModel.Cylinder, At(0, 0, 0), 0, new() { Length = 0.8, Width = 0.8, Height = 16 }, "#7C8288", stick: true);
        await AddAsync("radar", EntityModel.Box, At(0, 0, 16), 0, new() { Length = 0.5, Width = 4, Height = 1.6 }, "#E8E8E8");
        await AddAsync("command-post", EntityModel.Truck, At(-20, -28, 0), 70, null, "#4F5B3A", stick: true);
        await AddAsync("crew", EntityModel.PersonGroup, At(-8, -30, 0), 10, null, "#3A4A2A", stick: true);
        await AddAsync("operator", EntityModel.Person, At(PadEast + 6, PadNorth - 5, 0), 310, null, "#1565C0", stick: true);

        // The first camera is the one the tester shows.
        var back = Round(145, 230);
        var overview = At(back.East, back.North, 105);
        await client.AddMountAsync(worldId, new()
        {
            Id = "site", Name = "Site overview", Coordinates = overview, Orientation = new(325), Camera = new() { Tilt = -13, FieldOfView = 55, Weather = Clouds },
        });
        await client.AddMountAsync(worldId, new()
        {
            Id = "strait", Name = "Over the strait", Coordinates = At(0, 0, 22), Orientation = new(325), Camera = new() { Tilt = 2, FieldOfView = 42, Weather = Clouds },
        });
        var (place, attitude) = Nose(ScoutAt(0));
        await client.AddMountAsync(worldId, new()
        {
            Id = ScoutCamera, Name = "Surveillance drone, thermal", Coordinates = place, Orientation = attitude,
            Camera = new() { Tilt = -2, FieldOfView = ScoutView, Sensor = CameraSensor.WhiteHot, Weather = Clouds },
            MinPan = -20, MaxPan = 20, MinTilt = -20, MaxTilt = 10, MinFieldOfView = ScoutView, MaxFieldOfView = ScoutView,   // no zoom
            Quality = VideoQuality.Low,   // as over a weak radio link
        });
        foreach (var overlay in Enum.GetValues<CameraOverlay>()) await client.AddOverlayAsync(worldId, ScoutCamera, overlay);

        foreach (var e in Moving(0))
        {
            var (model, size, color) = e.Id switch
            {
                Scout => (EntityModel.Drone, new EntitySize { Length = 2, Width = 2, Height = 0.7 }, "#1565C0"),
                "airliner" => (EntityModel.Boeing737, null, "#1F4E9E"),
                _ => (EntityModel.Drone, new EntitySize { Length = 2, Width = 2, Height = 0.7 }, "#212121"),
            };
            await client.AddEntityAsync(worldId, new() { Id = e.Id, Model = model, Size = size, Color = color, Coordinates = e.Coordinates!, Orientation = e.Orientation, VelocityEnu = e.VelocityEnu });
            if (e.Id == "airliner") continue;
            // They are only a few pixels large from the shore, so the two cameras there mark them. From the site, the
            // hovering ones are too close together for their names.
            foreach (var camera in new[] { "site", "strait" })
            {
                var look = new OverlayLook { Color = e.Id == Scout ? "#40C4FF" : "#FFC107" };
                await client.AddOverlayAsync(worldId, e.Id, EntityOverlay.BoundingBox, look, camera);
                if (e.Id == Scout || camera == "strait") await client.AddOverlayAsync(worldId, e.Id, EntityOverlay.Id, look, camera);
            }
            if (e.Id != Scout) await client.AddOverlayAsync(worldId, e.Id, EntityOverlay.BoundingBox, new() { Color = "#FFC107" }, ScoutCamera);
        }
    }

    public override async Task RunAsync(WorldConnection live, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await timer.WaitForNextTickAsync(stop))
        {
            var time = clock.Elapsed.TotalSeconds;
            var (place, attitude) = Nose(ScoutAt(time));
            await live.SendAsync(new TelemetryMessage
            {
                Entities = [.. Moving(time), new() { Id = "radar", Coordinates = At(0, 0, 16), Orientation = new(time * 60 % 360) }],
                Mounts = [new() { Id = ScoutCamera, Coordinates = place, Orientation = attitude }],
            }, stop);
        }
    }

    // ---- what happens, as a function of time

    IEnumerable<EntityTelemetry> Moving(double time)
    {
        yield return Telemetry(Scout, ScoutAt, time);
        for (var i = 0; i < Hovering.Length; i++)
        {
            var number = i;
            yield return Telemetry($"drone-{i + 1}", t => HoverAt(number, t), time);
        }
        yield return Telemetry("airliner", JetAt, time);
    }

    /// <summary>Metres east and north of the radar and above its ground, and the attitude.</summary>
    readonly record struct State(double East, double North, double Up, double Heading, double Pitch = 0, double Roll = 0);

    State ScoutAt(double time)
    {
        var t = time % Cycle;
        double toEast = GroupEast - PadEast, toNorth = GroupNorth - PadNorth;
        var bearing = Math.Atan2(toEast, toNorth) * 180 / Math.PI + 360;
        var height = _padGround - _ground + WatchHeight * (Part(t, TakeOff, FlyOut) - Part(t, Land, Landed));
        if (t is >= Circle and < TurnHome)
        {
            // Once round the group, sideways, so that the nose and its camera always point at the middle.
            var facing = bearing + 360 * Part(t, Circle, TurnHome);
            var (outEast, outNorth) = Round(facing + 180, CircleRadius);
            return new(GroupEast + outEast, GroupNorth + outNorth, height, facing % 360, 0, -3 * Hill((t - Circle) / (TurnHome - Circle)));
        }
        var away = (Math.Sqrt(toEast * toEast + toNorth * toNorth) - CircleRadius) * (Part(t, FlyOut, Circle) - Part(t, FlyHome, TurnBack));
        var turned = Part(t, TurnHome, FlyHome) + Part(t, TurnBack, Land);
        var (east, north) = Round(bearing, away);
        // Nose down while it flies, always forwards.
        var pitch = -5 * (Hill((t - FlyOut) / (Circle - FlyOut)) + Hill((t - FlyHome) / (TurnBack - FlyHome)));
        return new(PadEast + east, PadNorth + north, height, (bearing + 180 * turned) % 360, pitch);
    }

    /// <summary>It holds its place, but never quite still.</summary>
    static State HoverAt(int i, double time)
    {
        var (east, north, up) = Hovering[i];
        var t = time + i * 7;
        return new(GroupEast + east + 1.5 * Math.Sin(t / 4), GroupNorth + north + 1.5 * Math.Sin(t / 5.3), up + 0.8 * Math.Sin(t / 3.1), 145 + i * 20);
    }

    static State JetAt(double time)
    {
        var angle = JetSpeed / JetRadius * time;
        var (east, north) = Round(JetBearing, JetDistance);
        var bank = Math.Atan(JetSpeed * JetSpeed / (9.81 * JetRadius)) * 180 / Math.PI;
        return new(east + JetRadius * Math.Sin(angle), north + JetRadius * Math.Cos(angle), JetHeight, (angle * 180 / Math.PI + 90) % 360, 0, bank);
    }

    /// <summary>The camera is in front of the drone, so that the drone is not in its picture. It pitches with the drone, as its HUD shows.</summary>
    (GeoPosition Place, Orientation Attitude) Nose(State drone)
    {
        var (east, north) = Round(drone.Heading, 1.5);
        return (At(drone.East + east, drone.North + north, drone.Up + 0.5), new(drone.Heading, drone.Pitch, drone.Roll));
    }

    static (double East, double North) Round(double bearing, double metres) =>
        (metres * Math.Sin(bearing * Math.PI / 180), metres * Math.Cos(bearing * Math.PI / 180));
    /// <summary>0 before the start and 1 after the end, and evenly from one to the other.</summary>
    static double Part(double t, double start, double end) => Smooth((t - start) / (end - start));
    static double Smooth(double t) => Math.Clamp(t, 0, 1) is var x ? x * x * (3 - 2 * x) : 0;
    /// <summary>How fast <see cref="Smooth"/> goes: 0 at both ends and 1 in the middle.</summary>
    static double Hill(double t) => Math.Clamp(t, 0, 1) is var x ? 4 * x * (1 - x) : 0;

    // ---- what the world is told

    Task AddAsync(string id, EntityModel model, GeoPosition place, double heading, EntitySize? size, string color, bool stick = false) =>
        _client.AddEntityAsync(_world, new() { Id = id, Model = model, Coordinates = place, Orientation = new(heading), Size = size, Color = color, StickToGround = stick });

    EntityTelemetry Telemetry(string id, Func<double, State> path, double time)
    {
        var (now, next) = (path(time), path(time + 0.2));
        return new()
        {
            Id = id, Coordinates = At(now.East, now.North, now.Up), Orientation = new(now.Heading, now.Pitch, now.Roll),
            VelocityEnu = new((next.East - now.East) * 5, (next.North - now.North) * 5, (next.Up - now.Up) * 5),
        };
    }

    GeoPosition At(double east, double north, double up) =>
        new(Latitude + north / 111320, Longitude + east / (111320 * Math.Cos(Latitude * Math.PI / 180)), _ground + up);
}
