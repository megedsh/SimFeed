using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using SimFeed.Contracts;

namespace SimFeed.Tester;

/// <summary>
/// Dragging a video pans and tilts its camera, the wheel zooms, and a double-click on an entity tracks it. Every video
/// does the same.
/// </summary>
public partial class MainWindow
{
    const double ZoomPerNotch = 1.15, StillPixels = 4;
    readonly DispatcherTimer _aiming = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
    CameraState? _aim;
    long _aimedAt;
    bool _aimChanged, _turned, _dragging;
    Point? _grip;

    void StartAiming()
    {
        _aiming.Tick += async (_, _) =>
        {
            // A mouse reports more often than the camera needs, so only the newest direction is sent.
            if (!_aimChanged)
            {
                _aiming.Stop();
                return;
            }
            _aimChanged = false;
            if (_live is not { } live || _watched is not { } mount) return;
            if (_turned && mount.TrackedId is not null)
            {
                // Telemetry does not end the tracking, so the first direction by hand waits until it has ended.
                _aiming.Stop();
                await Try(() => StopTrackingAsync(mount));
                if (_live != live || _watched != mount) return;
                _aiming.Start();
            }
            // A camera that holds an azimuth and elevation is let go by hand, and not by the wheel.
            bool? hold = _turned ? false : null;
            _turned = false;
            if (_aim is { } a) _ = live.SendAsync(new TelemetryMessage { Cameras = [new() { MountId = mount.Id, Pan = a.Pan, Tilt = a.Tilt, FieldOfView = a.FieldOfView, Hold = hold }] });
        };
        WebRtcView.WebMessageReceived += Web_Message;
    }

    /// <summary>Moves the camera as if the picture is held: the distance is in widths of the picture.</summary>
    internal void Aim(double right, double down, double zoomSteps)
    {
        if (_watched is not { Camera: { } now } mount) return;
        if (Played is { } flight)
        {
            flight.Look(right, down, zoomSteps);
            return;
        }
        // Feedback runs a little behind, so a movement goes on from where it was, not from the last feedback.
        if (_aim is null || Stopwatch.GetElapsedTime(_aimedAt).TotalSeconds > 0.7) _aim = new() { Pan = now.Pan, Tilt = now.Tilt, FieldOfView = now.FieldOfView };
        // While the server turns the camera, only the zoom goes on from here.
        if (mount.TrackedId is not null && !_turned) (_aim.Pan, _aim.Tilt) = (now.Pan, now.Tilt);
        _turned |= right != 0 || down != 0;
        _aimedAt = Stopwatch.GetTimestamp();
        _aim.Pan -= right * _aim.FieldOfView;
        if (mount is not { MinPan: <= -180, MaxPan: >= 180 }) _aim.Pan = Math.Clamp(_aim.Pan, mount.MinPan, mount.MaxPan);
        _aim.Tilt = Math.Clamp(_aim.Tilt + down * _aim.FieldOfView, mount.MinTilt, mount.MaxTilt);
        _aim.FieldOfView = Math.Clamp(_aim.FieldOfView * Math.Pow(ZoomPerNotch, -zoomSteps), mount.MinFieldOfView, mount.MaxFieldOfView);
        _aimChanged = true;
        _aiming.Start();
    }

    // ---- the grid: a transparent layer over each picture gets the mouse

    void Video_Down(object sender, MouseButtonEventArgs e)
    {
        var glass = (FrameworkElement)sender;
        Keyboard.ClearFocus();   // the keys are for the camera again, not for a text box
        ItemList.SelectedItem = glass.DataContext;   // the camera that is dragged is the one that is selected
        _dragging = false;
        if (e.ClickCount == 2)
        {
            _grip = null;
            if (!_tiles[(WorldItem)glass.DataContext].HasPicture) return;   // nothing to point at, such as when the stream is stopped
            var (width, at) = (PictureWidth(glass), e.GetPosition(glass));
            _ = TrackAsync((at.X - glass.ActualWidth / 2) / width + 0.5, (at.Y - glass.ActualHeight / 2) / (width / PictureShape(glass)) + 0.5);
            return;
        }
        _grip = e.GetPosition(glass);
        glass.CaptureMouse();
    }

    static double PictureShape(FrameworkElement glass) => glass.DataContext is WorldItem { Video: { } v } ? (double)v.Width / v.Height : 16.0 / 9;
    /// <summary>The picture keeps its shape, so it may be narrower than the window.</summary>
    static double PictureWidth(FrameworkElement glass) => Math.Max(1, Math.Min(glass.ActualWidth, glass.ActualHeight * PictureShape(glass)));

    // ---- tracking

    /// <summary>Tracks what is at a place in the picture of the selected camera, from 0, 0 to 1, 1.</summary>
    internal async Task TrackAsync(double x, double y)
    {
        if (_watched is not { } mount || _client is not { } client || x is < 0 or > 1 || y is < 0 or > 1) return;
        if (Played is not null) return;   // the flight aims this camera
        await Try(async () =>
        {
            mount.TrackedId = (await client.TrackAtAsync(_worldId, mount.Id, x, y)).TrackedEntityId;
            (_aim, _turned) = (null, false);
            Say($"{mount.Name} tracks {mount.TrackedId}. Drag the video to stop.");
        });
    }

    async Task StopTrackingAsync(WorldItem mount)
    {
        if (_client is not { } client) return;
        await client.StopTrackingAsync(_worldId, mount.Id);
        mount.TrackedId = null;
    }

    void Video_Move(object sender, MouseEventArgs e)
    {
        var glass = (FrameworkElement)sender;
        if (_grip is not { } from || !glass.IsMouseCaptured) return;
        var to = e.GetPosition(glass);
        // A click is never quite still, and must not turn a camera that tracks something.
        if (!_dragging && (to - from).Length < StillPixels) return;
        _dragging = true;
        _grip = to;
        var width = PictureWidth(glass);
        Aim((to.X - from.X) / width, (to.Y - from.Y) / width, 0);
    }

    void Video_Up(object sender, MouseEventArgs e)
    {
        _grip = null;
        ((FrameworkElement)sender).ReleaseMouseCapture();
    }

    void Video_Wheel(object sender, MouseWheelEventArgs e)
    {
        ItemList.SelectedItem = ((FrameworkElement)sender).DataContext;
        Aim(0, 0, e.Delta / 120.0);
    }

    // ---- WebView2: player.html sends what the mouse does

    void Web_Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var aim = JsonSerializer.Deserialize<double[]>(e.WebMessageAsJson);
        if (aim is [var right, var down, var zoom]) Aim(right, down, zoom);
        else if (aim is [var x, var y]) _ = TrackAsync(x, y);
    }
}
