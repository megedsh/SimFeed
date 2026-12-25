using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SimFeed.Tester.Video;

/// <summary>One camera in the grid: its name over its video, with a frame around the selected one.</summary>
sealed class CameraTile : Border, IDisposable
{
    readonly Image _image = new();
    readonly TextBlock _note = new() { Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _stream = new() { Padding = new(6, 0, 6, 0), Margin = new(0), MinWidth = 78, FontSize = 11, Focusable = false };
    RtspVideo? _video;   // null while the stream is stopped
    WriteableBitmap? _bitmap;

    public CameraTile(WorldItem camera)
    {
        Camera = camera;
        BorderThickness = new(2);
        Margin = new(2);
        BorderBrush = Brushes.Transparent;
        Background = new SolidColorBrush(Color.FromRgb(13, 15, 18));

        // The video is usually much larger than its tile. WPF's normal scaling then skips most of the pixels, so windows of
        // buildings and other small things flicker as soon as the camera moves. This one averages them.
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        // Takes the mouse; almost transparent, as nothing is hit that cannot be seen at all.
        Glass = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Cursor = Cursors.SizeAll, DataContext = camera };
        // Above the picture, not over it: the video has its own text in the corners.
        var name = new TextBlock { Text = camera.Name, Foreground = Brushes.White, Padding = new(6, 2, 6, 2), TextTrimming = TextTrimming.CharacterEllipsis };
        StopTracking = new() { Padding = new(6, 0, 6, 0), Margin = new(0, 0, 4, 0), FontSize = 11, Focusable = false };
        ShowTracking();
        PropertyChangedEventManager.AddHandler(camera, (_, _) => ShowTracking(), nameof(WorldItem.TrackedId));
        _stream.Click += (_, _) =>
        {
            if (_video is null) StartStream();
            else StopStream("Stream stopped");
        };
        // The button that is always there is the outer one. Otherwise it would move under the mouse when the other one goes
        // away, and a double-click on "Stop tracking" would also stop the stream.
        DockPanel.SetDock(_stream, Dock.Right);
        DockPanel.SetDock(StopTracking, Dock.Right);
        var top = new DockPanel { Children = { _stream, StopTracking, name } };
        DockPanel.SetDock(top, Dock.Top);
        Child = new DockPanel { Children = { top, new Grid { Children = { _note, _image, Glass } } } };
        StartStream();
    }

    public WorldItem Camera { get; }

    public Border Glass { get; }

    /// <summary>Next to the name, while the camera tracks an entity.</summary>
    public Button StopTracking { get; }

    /// <summary>Whether there is a picture to point at.</summary>
    public bool HasPicture => _bitmap is not null;

    void ShowTracking()
    {
        StopTracking.Content = new TextBlock { Text = $"Stop tracking {Camera.TrackedId}" };   // not the text itself, whose first _ would be left out
        StopTracking.Visibility = Camera.TrackedId is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public bool Selected { set => BorderBrush = value ? Brushes.DodgerBlue : Brushes.Transparent; }

    void StartStream()
    {
        var video = _video = new(Camera.Streams!.Rtsp, Camera.Video!.Width, Camera.Video.Height);
        // A video that was stopped may still have a picture or a message on its way. It belongs to this start of the stream
        // alone, and so do its pixels, which the thread of the next one must not write to.
        byte[] pixels = [];
        var drawing = false;
        video.Decoded += picture =>
        {
            // While the window is still drawing one picture, the next ones are left out: it would only fall behind.
            if (Volatile.Read(ref drawing)) return;
            Volatile.Write(ref drawing, true);
            if (pixels.Length != picture.Pixels.Length) pixels = new byte[picture.Pixels.Length];
            picture.Pixels.CopyTo(pixels, 0);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
            {
                if (_video == video) Draw(picture, pixels);
                Volatile.Write(ref drawing, false);
            });
        };
        video.Failed += why => Dispatcher.BeginInvoke(() =>
        {
            if (_video != video) return;
            App.Log($"{Camera.Name}: no video: {why}");
            StopStream("No video: " + why);
        });
        _note.Text = "Waiting for video";
        _stream.Content = "Stop stream";
        video.Start();
    }

    /// <summary>Disconnects, and shows why in place of the last picture. Only the button connects again.</summary>
    void StopStream(string why)
    {
        _video?.Dispose();
        _video = null;
        _image.Source = _bitmap = null;
        _note.Text = why;
        _note.Visibility = Visibility.Visible;
        _stream.Content = "Start stream";
    }

    /// <summary>The decoder is made for one size of picture, so a new size needs a new one. A stopped stream stays stopped.</summary>
    public void VideoChanged()
    {
        if (_video is null) return;
        StopStream("");
        StartStream();
    }

    void Draw(Picture picture, byte[] pixels)
    {
        if (_bitmap is null || _bitmap.PixelWidth != picture.Width || _bitmap.PixelHeight != picture.Height)
        {
            _image.Source = _bitmap = new(picture.Width, picture.Height, 96, 96, PixelFormats.Bgr32, null);
            _note.Visibility = Visibility.Collapsed;
        }
        _bitmap.WritePixels(new(0, 0, picture.Width, picture.Height), pixels, picture.Stride, 0);
    }

    /// <summary>Saves the last picture of the video, at its full size. False before there is one.</summary>
    public bool Save(string path)
    {
        if (_bitmap is null) return false;
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(_bitmap) } };
        using var file = System.IO.File.Create(path);
        png.Save(file);
        return true;
    }

    public void Dispose() => StopStream("");
}
