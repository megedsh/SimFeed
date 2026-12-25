using System.Diagnostics;
using SimFeed.Client;
using SimFeed.Contracts;

namespace SimFeed.Tester.Samples;

/// <summary>
/// Boeing 737s that land, taxi, park and take off at Munich airport, round and round until the sample is stopped. One
/// camera looks at the north runway and one over the apron from above. Both stand still until the user turns them.
/// </summary>
public sealed class MunichTraffic : Sample
{
    static readonly string[] Colors = ["#1F4E9E", "#C8362D", "#E8A317", "#1E7F4F", "#6A3D9A", "#0F8B8D", "#D9631E", "#2B2D42"];
    const double TowerX = 830, TowerY = -330, TowerHeight = 90;
    /// <summary>Metres between the points where the ground height is asked for, and how low a plane follows it.</summary>
    const double Grid = 250, GroundBelow = 100;
    const double RunwayX = 1700, RunwayY = 1050, RunwayHeight = 22;
    /// <summary>The simulation starts this long before a touchdown, so that there is something to see at once.</summary>
    const double Before = 25;

    readonly MunichPlan _plan = new();
    readonly Dictionary<(int, int), double> _ground = [];
    SimFeedClient _client = null!;
    double _airportGround;

    public override string Name => "Munich airport traffic";
    public override string About => "Planes land, taxi and take off without end, seen by two cameras";

    public override async Task BuildAsync(SimFeedClient client, string worldId)
    {
        _client = client;
        await LoadGroundAsync();
        _airportGround = GroundAt(RunwayX, RunwayY);
        for (var i = 0; i < _plan.Planes; i++)
        {
            var (position, orientation, velocity) = Telemetry(i, -Before);
            await client.AddEntityAsync(worldId, new()
            {
                Id = Id(i), Name = $"Flight {i + 1}", Model = EntityModel.Boeing737, Color = Colors[i % Colors.Length],
                Coordinates = position, Orientation = orientation, VelocityEnu = velocity,
            });
        }

        // The first camera is the one the tester shows.
        await client.AddMountAsync(worldId, new()
        {
            Name = "North runway", Coordinates = Position(RunwayX, RunwayY, _airportGround + RunwayHeight), Orientation = new(0),
            Camera = new() { Pan = 8, Tilt = -2.5, FieldOfView = 65 },
        });
        await client.AddMountAsync(worldId, new()
        {
            Name = "Over the apron", Coordinates = Position(TowerX, TowerY, GroundAt(TowerX, TowerY) + TowerHeight), Orientation = new(0),
            Camera = new() { Pan = 340, Tilt = -13, FieldOfView = 46 },
        });
    }

    public override async Task RunAsync(WorldConnection live, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await timer.WaitForNextTickAsync(stop))
        {
            var time = clock.Elapsed.TotalSeconds - Before;
            var planes = Enumerable.Range(0, _plan.Planes).Select(i =>
            {
                var (position, orientation, velocity) = Telemetry(i, time);
                return new EntityTelemetry { Id = Id(i), Coordinates = position, Orientation = orientation, VelocityEnu = velocity };
            }).ToArray();
            await live.SendAsync(new TelemetryMessage { Entities = planes }, stop);
        }
    }

    public MunichPlan Plan => _plan;

    static string Id(int plane) => $"flight-{plane + 1}";

    (GeoPosition, Orientation, EnuVector) Telemetry(int plane, double time)
    {
        var s = _plan.At(plane, time);
        var ahead = _plan.At(plane, time + 0.5);
        // High up, one height of the airport does for all places. The plane changes over to it evenly while it climbs.
        var up = Math.Clamp((s.Height - 20) / (GroundBelow - 20), 0, 1);
        var ground = up < 1 ? GroundAt(s.X, s.Y) * (1 - up) + _airportGround * up : _airportGround;
        return (Position(s.X, s.Y, ground + s.Height), new Orientation(s.Heading, s.Pitch, s.Roll),
            new EnuVector((ahead.X - s.X) * 2, (ahead.Y - s.Y) * 2, (ahead.Height - s.Height) * 2));
    }

    /// <summary>Asks for the ground at every corner of the grid around the places where a plane is low, all at once.</summary>
    async Task LoadGroundAsync()
    {
        var places = new List<(double X, double Y)> { (RunwayX, RunwayY), (TowerX, TowerY) };
        for (var i = 0; i < _plan.Planes; i++)
            for (var t = 0.0; t < _plan.Period; t++)
            {
                var s = _plan.At(i, t);
                if (s.Height < GroundBelow + 10) places.Add((s.X, s.Y));
            }
        var corners = places.SelectMany(p =>
        {
            var (x, y) = ((int)Math.Floor(p.X / Grid), (int)Math.Floor(p.Y / Grid));
            return new[] { (x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1) };
        }).Distinct().ToArray();
        var heights = await Task.WhenAll(corners.Select(async c =>
        {
            var at = Position(c.Item1 * Grid, c.Item2 * Grid, 0);
            return (await _client.GetTerrainAsync(at.Latitude, at.Longitude)).GroundAltitude;
        }));
        for (var i = 0; i < corners.Length; i++) _ground[corners[i]] = heights[i];
    }

    /// <summary>The ground at a place, mixed from the four corners around it, so that it has no steps.</summary>
    double GroundAt(double x, double y)
    {
        var (left, bottom) = ((int)Math.Floor(x / Grid), (int)Math.Floor(y / Grid));
        var (east, north) = (x / Grid - left, y / Grid - bottom);
        double Corner(int i, int j) => _ground.TryGetValue((left + i, bottom + j), out var height) ? height : _airportGround;
        return (Corner(0, 0) * (1 - east) + Corner(1, 0) * east) * (1 - north) + (Corner(0, 1) * (1 - east) + Corner(1, 1) * east) * north;
    }

    static GeoPosition Position(double x, double y, double altitude) => new(MunichTaxiways.Origin.Latitude + y / 111320,
        MunichTaxiways.Origin.Longitude + x / (111320 * Math.Cos(MunichTaxiways.Origin.Latitude * Math.PI / 180)), altitude);
}
