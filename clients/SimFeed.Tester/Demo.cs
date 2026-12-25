using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SimFeed.Tester.Samples;

namespace SimFeed.Tester;

/// <summary>
/// Runs by itself with --demo &lt;folder&gt;: makes a world with a camera and a moving truck, or starts the sample that
/// --sample names. It drags and zooms the video, saves pictures of both streams and of the window, and closes. This
/// shows that everything works without anyone at the keyboard.
/// </summary>
sealed class Demo(MainWindow window, string folder)
{
    public async Task RunAsync()
    {
        Directory.CreateDirectory(folder);
        try
        {
            if (App.Option("--sample") is { } name) await window.StartAsync(Sample.All.First(x => x.Name == name));
            else
            {
                await window.OpenAsync(null);
                var truck = await window.CreateAsync("Truck", 47.1396, 9.52085);
                truck.Heading = 330;
                truck.Speed = 15;
                window.ItemList.SelectedItem = await window.CreateAsync("Camera", 47.1385, 9.5215, 45);
            }
            await Task.Delay(TimeSpan.FromSeconds(20));
            await window.SaveAsync(folder);
            Save(Path.Combine(folder, "window.png"));
            await DragAsync();
            await window.SaveAsync(folder);
        }
        catch (Exception e) { window.Say(e.ToString()); }
        await File.WriteAllLinesAsync(Path.Combine(folder, "messages.txt"), window.LogList.Items.Cast<string>().Append(window.StatusText.Text));
        window.Close();
    }

    /// <summary>Drags the WebRTC video a quarter to the left and turns the wheel, through the browser's own mouse input.</summary>
    async Task DragAsync()
    {
        var camera = window.Items.First(i => i.IsMount);
        var before = camera.Camera!;
        double width = window.WebRtcView.ActualWidth, y = window.WebRtcView.ActualHeight / 2;
        await MouseAsync("mousePressed", width * 0.6);
        for (var i = 1; i <= 10; i++) await MouseAsync("mouseMoved", width * (0.6 - 0.025 * i));
        await MouseAsync("mouseReleased", width * 0.35);
        await Task.Delay(1000);
        await MouseAsync("mouseWheel", width / 2, ", \"deltaX\": 0, \"deltaY\": -300");
        await Task.Delay(3000);
        var after = camera.Camera!;
        window.Say(FormattableString.Invariant($"Dragged and zoomed: pan {before.Pan:0.0} to {after.Pan:0.0}, field of view {before.FieldOfView:0.0} to {after.FieldOfView:0.0}"));

        Task MouseAsync(string type, double x, string more = "") => window.WebRtcView.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
            FormattableString.Invariant($$"""{ "type": "{{type}}", "x": {{x}}, "y": {{y}}, "button": "{{(type == "mouseWheel" ? "none" : "left")}}", "buttons": 1, "clickCount": 1 {{more}} }"""));
    }

    /// <summary>The window without the WebRTC video, which Windows draws in a window of its own.</summary>
    void Save(string path)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var file = File.Create(path);
        png.Save(file);
    }
}
