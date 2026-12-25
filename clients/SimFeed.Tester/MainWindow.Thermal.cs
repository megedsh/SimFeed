using System.Windows.Controls;
using SimFeed.Contracts;

namespace SimFeed.Tester;

/// <summary>The switch between the normal and the thermal picture of the selected camera.</summary>
public partial class MainWindow
{
    async void Sensor_Chosen(object sender, SelectionChangedEventArgs e)
    {
        // The list also changes by itself, to show the camera that was selected. Then there is nothing to send.
        if (sender is not ComboBox { SelectedValue: CameraSensor sensor, DataContext: WorldItem { Camera: { } camera } item } || camera.Sensor == sensor) return;
        await Try(() => _client!.UpdateCameraAsync(_worldId, item.Id, new() { Sensor = sensor }));
    }
}
