using System.Windows;
using System.Windows.Controls;
using SimFeed.Contracts;

namespace SimFeed.Tester;

/// <summary>Sliders for the weather that the selected camera sees.</summary>
public partial class MainWindow
{
    /// <summary>The server's height of clouds that nobody has set, in metres above the ground.</summary>
    const double UsualCloudHeight = 1500;

    /// <summary>Fills the panel when another camera is selected.</summary>
    async void Weather_Shown(object sender, DependencyPropertyChangedEventArgs e)
    {
        WeatherPanel.Children.Clear();
        if (WeatherPanel.DataContext is not WorldItem { IsMount: true } item || _client is not { } client) return;
        await Try(async () =>
        {
            var mount = await client.GetMountAsync(_worldId, item.Id);   // another program may have changed it
            var ground = (await client.GetTerrainAsync(mount.Coordinates.Latitude, mount.Coordinates.Longitude)).GroundAltitude;
            if (WeatherPanel.DataContext != item) return;   // another one was selected meanwhile
            var w = mount.Camera.Weather!;   // the answer to a request always has it
            WeatherPanel.Children.Clear();
            WeatherPanel.Children.Add(new TextBlock { Text = "Weather", FontWeight = FontWeights.SemiBold });
            Slide("Cloud cover", "{0:P0}", 0, 1, w.CloudCover, v => new() { CloudCover = v });
            Slide("Clouds above ground", "{0:0} m", 200, 8000, w.CloudAltitude - ground ?? UsualCloudHeight, v => new() { CloudAltitude = ground + v });
            Slide("Cloud speed", "{0:0} m/s", 0, 100, w.CloudSpeed, v => new() { CloudSpeed = v });
            Slide("Clouds drift to", "{0:0}°", 0, 359, w.CloudHeading, v => new() { CloudHeading = v });
            Slide("Sunlight", "{0:P0}", 0, 2, w.Sunlight, v => new() { Sunlight = v });
            Slide("Sun direction", "{0:0}°", 0, 359, w.SunAzimuth ?? 0, v => new() { SunAzimuth = v });
            Slide("Sun height", "{0:0}°", 0, 90, w.SunElevation ?? 0, v => new() { SunElevation = v });
            Slide("Shadows", "{0:P0}", 0, 1, w.Shadows, v => new() { Shadows = v });

            void Slide(string name, string format, double min, double max, double value, Func<double, UpdateWeatherRequest> change)
            {
                var label = new TextBlock { Margin = new(0, 4, 0, 0) };
                var slider = new Slider { Width = 200, HorizontalAlignment = HorizontalAlignment.Left, Minimum = min, Maximum = max, Value = value };
                void Write() => label.Text = $"{name}: {string.Format(format, slider.Value)}";
                Write();
                var sending = false;
                slider.ValueChanged += async (_, _) =>
                {
                    Write();
                    if (sending) return;   // the one that is sending takes the newest value next
                    sending = true;
                    double sent;
                    do
                    {
                        sent = slider.Value;
                        await Try(() => client.UpdateCameraAsync(_worldId, item.Id, new() { Weather = change(sent) }));
                    }
                    while (sent != slider.Value);
                    sending = false;
                };
                WeatherPanel.Children.Add(label);
                WeatherPanel.Children.Add(slider);
            }
        });
    }
}
