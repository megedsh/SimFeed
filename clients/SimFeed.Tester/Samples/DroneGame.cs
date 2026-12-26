using SimFeed.Client;
using SimFeed.Contracts;

namespace SimFeed.Tester.Samples;

/// <summary>A third-person game: the user flies a drone over Manhattan, and the only camera follows behind it.</summary>
public sealed class DroneGame : Sample
{
    const double Latitude = 40.75339, Longitude = -73.98516, Height = 45, Heading = 29;   // above Sixth Avenue, along it, with Bryant Park on the right
    static readonly CameraWeather Afternoon = new() { CloudCover = 0.25, CloudSpeed = 6, CloudHeading = 70, SunAzimuth = 235, SunElevation = 42 };

    Flight? _flight;

    public override string Name => "Manhattan";
    public override string About => "Fly a drone between the skyscrapers. W A S D fly, the arrows turn and climb, Space is faster, and the mouse looks around.";
    public override Flight? Flight => _flight;

    public override Task BuildAsync(SimFeedClient client, string worldId)
    {
        _flight = new(client, worldId);
        return _flight.AddAsync(Latitude, Longitude, Height, Heading, "Your drone", "Behind the drone", Afternoon);
    }

    public override Task RunAsync(WorldConnection live, CancellationToken stop) => _flight!.RunAsync(live, stop);
}
