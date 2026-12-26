using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using NavigationToolkit.Model;
using NavigationToolkit.Model.Spherical;
using NavigationToolkit.Utils;
using SimFeed.Client;
using SimFeed.Contracts;
using SimFeed.Tester.Samples;

namespace SimFeed.Tester;

/// <summary>
/// The keys move the selected camera for as long as they are held: W A S D over the ground, seen along the view,
/// left Shift and left Ctrl up and down, Q and E pan, R and F tilt. A slider sets how fast it moves. While the
/// camera of a flown drone is watched, the same keys fly the drone, together with the arrows and Space.
/// </summary>
public partial class MainWindow
{
    const double UsualFlySpeed = 20, ClimbShare = 0.5;
    /// <summary>Metres above the ground. The server draws no camera lower than this, whatever its altitude says.</summary>
    const double LowestHeight = 1;
    /// <summary>The steps of the slider in metres per second, from placing a camera exactly to crossing the map.</summary>
    static readonly double[] FlySpeeds = [1, 2, 5, 10, UsualFlySpeed, 50, 100, 200, 500];
    static readonly Key[] CameraKeys = [Key.W, Key.A, Key.S, Key.D, Key.Q, Key.E, Key.R, Key.F];
    static readonly Key[] FlightKeys = [Key.Left, Key.Right, Key.Up, Key.Down, Key.Space];
    readonly DispatcherTimer _keyboard = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(50) };
    long _keyboardTick = Stopwatch.GetTimestamp();
    double _flySpeed = UsualFlySpeed;
    double[]? _keyPtz;
    WorldItem? _flown;
    string? _flownId;
    long _flownAt;
    GeoPosition? _groundBelow;
    bool _askingForGround;

    void StartKeyboard()
    {
        // So that the letters do not also pick an entry in a list.
        PreviewKeyDown += (_, e) => e.Handled |= !Typing && (Played is null
            ? CameraKeys.Contains(e.Key) && ItemList.SelectedItem is WorldItem { IsMount: true }
            : CameraKeys.Contains(e.Key) || FlightKeys.Contains(e.Key));
        FlySpeedSlider.Maximum = FlySpeeds.Length - 1;
        FlySpeedSlider.ValueChanged += (_, e) => ShowFlySpeed(FlySpeeds[(int)Math.Round(e.NewValue)]);
        FlySpeedSlider.Value = Array.IndexOf(FlySpeeds, UsualFlySpeed);
        _keyboard.Tick += async (_, _) => await Try(SteerAsync);
        _keyboard.Start();
    }

    void ShowFlySpeed(double metresPerSecond)
    {
        _flySpeed = metresPerSecond;
        FlySpeedText.Text = $"{metresPerSecond * 3.6:0.#} km/h ({metresPerSecond:0} m/s)";
    }

    Controls ReadControls(Flight flight)
    {
        var look = _ptz ?? [0, 0, 0];   // the buttons under the video settings
        if (Played != flight || Typing || !InFront()) return new() { Speed = _flySpeed };
        return new(Axis([Key.W], [Key.S]), Axis([Key.D], [Key.A]), Axis([Key.Up, Key.LeftShift], [Key.Down, Key.LeftCtrl]), Axis([Key.Right, Key.E], [Key.Left, Key.Q]),
            Held(Key.Space), _flySpeed, look[0], Axis([Key.R], [Key.F]) + look[1], look[2]);
        static int Axis(Key[] plus, Key[] minus) => (plus.Any(Held) ? 1 : 0) - (minus.Any(Held) ? 1 : 0);
    }

    static bool Typing => Keyboard.FocusedElement is TextBoxBase or PasswordBox;

    /// <summary>The server's feedback runs behind, so it must not pull a camera back while the keys move it.</summary>
    bool Flown(WorldItem item) => item == _flown || (item.Id == _flownId && Stopwatch.GetElapsedTime(_flownAt).TotalSeconds < 0.7);

    async Task SteerAsync()
    {
        var seconds = Math.Min(0.2, Stopwatch.GetElapsedTime(_keyboardTick).TotalSeconds);
        _keyboardTick = Stopwatch.GetTimestamp();

        // The keys are asked from Windows, because WPF does not see them while the WebRTC player has the focus.
        var camera = Played is null && InFront() && !Typing && ItemList.SelectedItem is WorldItem { IsMount: true } selected ? selected : null;
        int Axis(Key plus, Key minus) => camera is null ? 0 : (Held(plus) ? 1 : 0) - (Held(minus) ? 1 : 0);
        double forward = Axis(Key.W, Key.S), right = Axis(Key.D, Key.A), up = Axis(Key.LeftShift, Key.LeftCtrl);
        double pan = Axis(Key.E, Key.Q), tilt = Axis(Key.R, Key.F);

        if (pan != 0 || tilt != 0)
        {
            _keyPtz = [pan, tilt, 0];
            _aim = null;
            SendPtz();   // it has to be repeated for as long as the key is held
        }
        else if (_keyPtz is not null)
        {
            _keyPtz = null;
            SendPtz();
        }

        var stopped = _flown;
        _flown = forward != 0 || right != 0 || up != 0 ? camera : null;
        if (_flown is { } item)
        {
            (_flownId, _flownAt) = (item.Id, Stopwatch.GetTimestamp());
            if (item != stopped) _groundBelow = null;
            var to = Fly(item, forward, right, up * ClimbShare * _flySpeed * seconds, _flySpeed * seconds);
            if (up != 0)
            {
                // Below the ground the picture would stand still, and going up would first have to make up for all of that.
                if (_groundBelow is { } ground) to.Altitude = Math.Max(to.Altitude, ground.Altitude + LowestHeight);
                _ = FindGroundAsync(item);
            }
            Send(item, to);
        }
        // The ground is different where it went, so the height in the form is found again.
        if (stopped is null || stopped == _flown || _client is not { } client) return;
        try
        {
            var ground = (await client.GetTerrainAsync(stopped.Position.Latitude, stopped.Position.Longitude)).GroundAltitude;
            var at = stopped.Position;
            if (_flown != stopped && at.Altitude < ground + LowestHeight) Send(stopped, new(at.Latitude, at.Longitude, ground + LowestHeight));
            stopped.Height = stopped.Position.Altitude - ground;
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }   // the world was closed meanwhile
    }

    /// <summary>Asks for the ground below a camera that goes up or down, one question at a time and only once for a place.</summary>
    async Task FindGroundAsync(WorldItem item)
    {
        var at = item.Position;
        if (_askingForGround || _client is not { } client || (_groundBelow is { } known && (known.Latitude, known.Longitude) == (at.Latitude, at.Longitude))) return;
        _askingForGround = true;
        try
        {
            var ground = (await client.GetTerrainAsync(at.Latitude, at.Longitude)).GroundAltitude;
            if (_flown == item) _groundBelow = new(at.Latitude, at.Longitude, ground);
        }
        // It is asked again at the next step, and once more when the camera stops, which shows what went wrong.
        catch (Exception e) when (e is SimFeedException or System.Net.Http.HttpRequestException or OperationCanceledException or ObjectDisposedException) { }
        finally { _askingForGround = false; }
    }

    static GeoPosition Fly(WorldItem item, double forward, double right, double climb, double metres)
    {
        var from = item.Position;
        var altitude = from.Altitude + climb;
        if (forward == 0 && right == 0) return new(from.Latitude, from.Longitude, altitude);
        var bearing = item.Direction + Math.Atan2(right, forward) * 180 / Math.PI;
        var to = NavigationUtils.PositionConverter.SphericalToLla(
            new LlaPosition(from.Latitude, from.Longitude, from.Altitude), new SphericalDistance(bearing, 0, metres));
        return new(to.Latitude, to.Longitude, altitude);
    }

    static bool Held(Key key) => (GetAsyncKeyState(KeyInterop.VirtualKeyFromKey(key)) & 0x8000) != 0;

    static bool InFront()
    {
        _ = GetWindowThreadProcessId(GetForegroundWindow(), out var process);
        return process == Environment.ProcessId;
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
}
