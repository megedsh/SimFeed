using System.Windows.Input;
using SimFeed.Tester.Samples;

namespace SimFeed.Tester;

/// <summary>The drones that the user flies: those that were placed on the map, and the one of a sample.</summary>
public partial class MainWindow
{
    const string FlyTool = "Drone to fly";
    const double FlyHeight = 60;   // metres above the ground
    readonly List<Flight> _flights = [];

    /// <summary>The flight that gets the keys and the mouse: the one whose camera is watched. The others hover.</summary>
    Flight? Played => _watched is { } camera ? _flights.Find(f => f.CameraId == camera.Id) : null;
    Flight? FlightOf(WorldItem item) => _flights.Find(f => f.DroneId == item.Id || f.CameraId == item.Id);

    /// <summary>Its speed in the form moves it. A flown drone and its camera do not listen to that.</summary>
    bool Drives(WorldItem item) => item.Speed != 0 && FlightOf(item) is null;

    void Take(Flight flight)
    {
        flight.Controls = () => ReadControls(flight);
        _flights.Add(flight);
    }

    /// <summary>Adds a drone to the open world and flies it. Returns its camera, for the caller to select.</summary>
    async Task<WorldItem> FlyFromAsync(double latitude, double longitude)
    {
        var (client, world, live) = (_client!, _worldId, _live ?? throw new TimeoutException("The world is still opening."));
        var number = 1;
        while (_items.Any(i => i.Name == $"Flown drone {number}")) number++;
        try
        {
            var flight = new Flight(client, world);
            var (drone, camera) = await flight.AddAsync(latitude, longitude, FlyHeight, 0, $"Flown drone {number}", $"Behind drone {number}");
            if (_live != live) throw new OperationCanceledException();
            Take(flight);
            _ = RunAsync($"The flight of {drone.Name}", flight.RunAsync(live));
            await AddAsync(new(drone));
            await AddAsync(new(camera));
            Keyboard.ClearFocus();   // the keys are for the drone, not for a text box
            return Find(camera.Id) ?? throw new OperationCanceledException();
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { throw new TimeoutException("The world was closed, or the drone removed, before it could fly."); }
    }

    /// <summary>When the drone or its camera goes, the other one stays, as an ordinary one.</summary>
    void EndFlight(string id)
    {
        foreach (var flight in _flights.Where(f => f.DroneId == id || f.CameraId == id).ToList())
        {
            flight.Stop();
            _flights.Remove(flight);
        }
    }

    void EndFlights()
    {
        foreach (var flight in _flights) flight.Stop();
        _flights.Clear();
    }
}
