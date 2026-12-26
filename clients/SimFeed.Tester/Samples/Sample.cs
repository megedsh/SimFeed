using System.ComponentModel;
using SimFeed.Client;

namespace SimFeed.Tester.Samples;

/// <summary>
/// Something to see at the press of a button. To add one, make a class like <see cref="Movers"/> and put it in
/// <see cref="All"/>. Every sample gets a world of its own, which the tester removes when the sample stops.
/// </summary>
public abstract class Sample : INotifyPropertyChanged
{
    public static IReadOnlyList<Sample> All { get; } =
    [
        new MunichTraffic(),
        new CounterUav(),
        new DroneRace(),
        new Movers(),
        new DroneGame(),
        new Place("Grand Canyon", "Only terrain", new Camera("From the rim", 36.0617, -112.1077, 2165, 15, -10, 60), new Camera("In the canyon", 36.0950, -112.1130, 1000, 300, 0, 65)),
    ];

    bool _running;

    public abstract string Name { get; }
    public abstract string About { get; }
    public bool Running { get => _running; set { _running = value; PropertyChanged?.Invoke(this, new(nameof(Running))); } }

    /// <summary>The drone that the user flies in this sample, if there is one. It is there once the world is built.</summary>
    public virtual Flight? Flight => null;

    /// <summary>Fills the new world. The tester shows the first camera.</summary>
    public abstract Task BuildAsync(SimFeedClient client, string worldId);

    /// <summary>Sends telemetry until the sample is stopped.</summary>
    public virtual Task RunAsync(WorldConnection live, CancellationToken stop) => Task.CompletedTask;

    public event PropertyChangedEventHandler? PropertyChanged;
}
