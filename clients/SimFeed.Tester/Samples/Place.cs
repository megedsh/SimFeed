using SimFeed.Client;
using SimFeed.Contracts;

namespace SimFeed.Tester.Samples;

/// <summary>The altitude is above the ellipsoid, as everywhere in the API.</summary>
public sealed record Camera(string Name, double Latitude, double Longitude, double Altitude, double Heading, double Tilt, double FieldOfView)
{
    /// <summary>Clouds and sun of this camera. Without it, the day is clear.</summary>
    public CameraWeather? Weather { get; init; }

    public Task AddAsync(SimFeedClient client, string worldId) => client.AddMountAsync(worldId, new()
    {
        Name = Name, Coordinates = new(Latitude, Longitude, Altitude), Orientation = new(Heading), Camera = new() { Tilt = Tilt, FieldOfView = FieldOfView, Weather = Weather ?? new() },
    });
}

/// <summary>Only cameras, at a place worth seeing.</summary>
sealed class Place(string name, string about, params Camera[] cameras) : Sample
{
    public override string Name => name;
    public override string About => about;

    public override async Task BuildAsync(SimFeedClient client, string worldId)
    {
        foreach (var camera in cameras) await camera.AddAsync(client, worldId);
    }
}
