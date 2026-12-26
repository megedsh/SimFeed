using System.Windows;
using SimFeed.Tester.Samples;

namespace SimFeed.Tester;

/// <summary>Starting and stopping samples. One runs at a time, in a world of its own.</summary>
public partial class MainWindow
{
    Sample? _sample;
    CancellationTokenSource _sampleStop = new();

    async void Sample_Click(object sender, RoutedEventArgs e)
    {
        var sample = (Sample)((FrameworkElement)sender).DataContext;
        await Try(() => sample.Running ? LeaveAsync() : StartAsync(sample));
    }

    internal async Task StartAsync(Sample sample)
    {
        SampleList.IsEnabled = false;   // one after the other
        try
        {
            await LeaveAsync();
            Connect();
            var world = await _client!.CreateWorldAsync(sample.Name);
            (_sample, _worldId, _sampleStop) = (sample, world.Id, new());
            sample.Running = true;
            await sample.BuildAsync(_client, world.Id);
            if (sample.Flight is { } flight) Take(flight);
            await ShowWorldAsync(world.Id);
            _ = RunAsync(sample.Name, sample.RunAsync(_live!, _sampleStop.Token));
        }
        catch
        {
            await Try(LeaveAsync);
            throw;
        }
        finally { SampleList.IsEnabled = true; }
    }

    async Task RunAsync(string name, Task running)
    {
        try { await running; }
        catch (OperationCanceledException) { }
        catch (Exception e) { Say($"{name} stopped: {e.Message}"); }
    }

    /// <summary>Closes the world that is open. The world of a sample is removed too.</summary>
    async Task LeaveAsync()
    {
        var (sample, client, world) = (_sample, _client, _worldId);
        (_sample, _client, _worldId) = (null, null, "");
        _sampleStop.Cancel();
        EndFlights();
        _live?.Dispose();
        _live = null;
        foreach (var item in _items.ToList()) Forget(item.Id);
        WorldBox.Text = "";
        if (sample is not null) sample.Running = false;
        using (client)
            if (sample is not null && client is not null && world.Length > 0) await client.DeleteWorldAsync(world).WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>Keeps the window open for the moment it takes to remove the sample's world.</summary>
    async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_sample is null) return;
        e.Cancel = true;
        await Try(LeaveAsync);
        await System.Windows.Threading.Dispatcher.Yield();
        Close();
    }
}
