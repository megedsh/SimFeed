using SimFeed.Client;
using SimFeed.Contracts;

namespace SimFeed.Tester.Samples;

/// <summary>Drones, birds, people and a boat on the move at the shore of Lake Zurich, all added through the API.</summary>
sealed class Movers : Sample
{
    const double Latitude = 47.3600, Longitude = 8.5450;   // on the lake
    const double MetresPerDegree = 111320;

    /// <summary>Goes round a circle. Metres east and north of the middle, above the ground, and seconds for one round.</summary>
    sealed record Mover(string Id, EntityModel Model, double East, double North, double Up, double Radius, double Seconds);

    static readonly Mover[] Paths =
    [
        new("boat", EntityModel.Boat, 0, 0, 0, 18, 45),
        new("multirotor", EntityModel.Drone, -6, -14, 7, 4, 14),
        new("fixed-wing", EntityModel.FixedWingDrone, 0, 0, 14, 28, 22),
        new("big-bird", EntityModel.BigBird, 6, -8, 10, 12, 20),
        new("small-bird-1", EntityModel.SmallBird, -2, -22, 4, 3, 5),
        new("small-bird-2", EntityModel.SmallBird, -1, -21, 4.4, 3.5, 6),
    ];

    double _ground;

    public override string Name => "Drones, birds and a boat";
    public override string About => "Everything that flies and floats, on Lake Zurich";

    public override async Task BuildAsync(SimFeedClient client, string worldId)
    {
        _ground = (await client.GetTerrainAsync(Latitude, Longitude)).GroundAltitude;
        foreach (var m in Paths)
        {
            var (position, heading, velocity) = At(m, 0);
            await client.AddEntityAsync(worldId, new() { Id = m.Id, Model = m.Model, Coordinates = position, Orientation = new(heading), VelocityEnu = velocity });
        }
        // A person and a group on a second boat that lies still.
        await client.AddEntityAsync(worldId, new() { Id = "person", Model = EntityModel.Person, Coordinates = Offset(9, -20, .6), Orientation = new(200) });
        await client.AddEntityAsync(worldId, new() { Id = "group", Model = EntityModel.PersonGroup, Coordinates = Offset(12.5, -20, .6), Orientation = new(180) });
        await client.AddEntityAsync(worldId, new() { Id = "raft", Model = EntityModel.Box, Coordinates = Offset(11, -20, 0), Size = new() { Length = 7, Width = 5, Height = .6 }, Color = "#8A7A62" });
        await new Camera("From the south", Latitude - 48 / MetresPerDegree, Longitude, _ground + 13, 0, -9, 55).AddAsync(client, worldId);
    }

    public override async Task RunAsync(WorldConnection live, CancellationToken stop)
    {
        var start = DateTime.UtcNow;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await timer.WaitForNextTickAsync(stop))
            foreach (var m in Paths)
            {
                var (position, heading, velocity) = At(m, (DateTime.UtcNow - start).TotalSeconds);
                await live.MoveEntityAsync(m.Id, position, new(heading), velocity, stop);
            }
    }

    (GeoPosition Position, double Heading, EnuVector Velocity) At(Mover m, double seconds)
    {
        var angle = seconds / m.Seconds * Math.Tau;
        var speed = m.Radius * Math.Tau / m.Seconds;   // metres per second, along the circle
        return (Offset(m.East + m.Radius * Math.Sin(angle), m.North + m.Radius * Math.Cos(angle), m.Up), (angle * 180 / Math.PI + 90) % 360,
            new(speed * Math.Cos(angle), -speed * Math.Sin(angle), 0));
    }

    GeoPosition Offset(double east, double north, double up) =>
        new(Latitude + north / MetresPerDegree, Longitude + east / (MetresPerDegree * Math.Cos(Latitude * Math.PI / 180)), _ground + up);
}
