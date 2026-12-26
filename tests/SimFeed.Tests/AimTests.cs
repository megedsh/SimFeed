using SimFeed.Contracts;
using SimFeed.Engine.Worlds;

namespace SimFeed.Tests;

/// <summary>Pointing a camera by azimuth and elevation, and holding them.</summary>
public class AimTests
{
    [Fact]
    public void AzimuthAndElevationPointFromNorthAndTheHorizon()
    {
        using var w = AzElWorld(new(90, 0, 0));
        var c = w.UpdateCamera("m", new() { Azimuth = 135, Elevation = -20 }).Camera;
        Assert.Equal((135, -20), (c.Azimuth!.Value, c.Elevation!.Value));
        Assert.Equal(45, c.Pan, 3);
        Assert.Equal(-20, c.Tilt, 3);
        Assert.Null(c.Hold);
        c = w.UpdateCamera("m", new() { Azimuth = -90 }).Camera;
        Assert.Equal((270, -20), (c.Azimuth!.Value, c.Elevation!.Value));
        w.UpdateMount("m", new() { Orientation = new(100) });
        Assert.Equal(280, w.GetMount("m").Camera.Azimuth);   // not held, so it turns with the mount
    }

    [Fact]
    public void HeldDirectionStaysWhileTheMountTurns()
    {
        using var w = AzElWorld(new(0, 0, 0));
        w.UpdateCamera("m", new() { Azimuth = 30, Elevation = -25, Hold = true });
        Assert.Empty(w.Apply(new TelemetryMessage { Mounts = [new() { Id = "m", Orientation = new(200, 15, -10) }] }));
        var m = w.GetMount("m");
        Assert.Equal((30, -25, true), (m.Camera.Azimuth!.Value, m.Camera.Elevation!.Value, m.Camera.Hold == true));
        Assert.NotEqual(30, m.Camera.Pan, 1);

        // Feedback that comes back as telemetry, with pan and tilt, neither moves it nor lets it go.
        w.Apply(new TelemetryMessage { Cameras = [new() { MountId = "m", Pan = 5, Tilt = 5, Azimuth = 100, Elevation = 0 }] });
        Assert.Equal(30, w.GetMount("m").Camera.Azimuth);
        // A new azimuth moves what is held.
        w.Apply(new TelemetryMessage { Cameras = [new() { MountId = "m", Azimuth = 60 }] });
        Assert.Equal((60, -25, true), (w.GetMount("m").Camera.Azimuth!.Value, w.GetMount("m").Camera.Elevation!.Value, w.GetMount("m").Camera.Hold == true));

        w.Apply(new TelemetryMessage { Cameras = [new() { MountId = "m", Pan = 5, Tilt = 5, Hold = false }] });
        Assert.Equal((5, 5, null), (w.GetMount("m").Camera.Pan, w.GetMount("m").Camera.Tilt, w.GetMount("m").Camera.Hold));

        // Feedback from before that comes back late does not start it again.
        w.Apply(new TelemetryMessage { Cameras = [new() { MountId = "m", Pan = 5, Tilt = 5, Azimuth = 60, Elevation = -25, Hold = true }] });
        Assert.Null(w.GetMount("m").Camera.Hold);
    }

    [Fact]
    public void HoldingEndsWithPanPtzOrTracking()
    {
        using var w = AzElWorld(new(10, 0, 0));
        bool Holds() => w.GetMount("m").Camera.Hold == true;
        void Hold() => w.UpdateCamera("m", new() { Hold = true });

        Hold();
        Assert.Equal(10, w.GetMount("m").Camera.Azimuth);   // what it looked at
        w.UpdateCamera("m", new() { FieldOfView = 30 });
        w.Apply(new PtzMessage { MountId = "m", ZoomRate = 1 });
        w.Tick(0.1);
        Assert.True(Holds());
        w.UpdateCamera("m", new() { Pan = 20 });
        Assert.False(Holds());
        Hold();
        w.Apply(new PtzMessage { MountId = "m", PanRate = 5 });
        Assert.False(Holds());
        Hold();
        w.AddEntity(new() { Id = "e", Coordinates = new(47.141, 9.52, 500) });
        w.Track("m", "e");
        Assert.False(Holds());
        w.Apply(new TelemetryMessage { Cameras = [new() { MountId = "m", Azimuth = 1, Hold = true }] });
        Assert.Equal((false, "e"), (Holds(), w.GetMount("m").TrackedEntityId));
        Hold();
        Assert.Equal((true, null), (Holds(), w.GetMount("m").TrackedEntityId));
        Assert.Equal(400, Assert.Throws<WorldException>(() => w.UpdateCamera("m", new() { Pan = 1, Azimuth = 1 })).Status);
    }

    [Fact]
    public void DirectionOutOfReachIsKeptForLater()
    {
        using var w = AzElWorld(new(0, 0, 0), minPan: -40, maxPan: 40);
        w.UpdateCamera("m", new() { Azimuth = 90, Elevation = 0, Hold = true });
        Assert.Equal((40, 40d), (w.GetMount("m").Camera.Pan, w.GetMount("m").Camera.Azimuth!.Value));
        w.UpdateMount("m", new() { Orientation = new(70) });
        Assert.Equal(90, w.GetMount("m").Camera.Azimuth);
    }

    [Theory]
    [InlineData(-90)]
    [InlineData(90)]
    public void StraightUpOrDownKeepsTheAzimuth(double elevation)
    {
        var mount = SimFeed.Engine.Geo.Attitude.From(new(40, 0, 0));
        var (pan, tilt) = mount.PanTiltToward(130, elevation);
        var (azimuth, got) = mount.PanTilt(pan, tilt).AzimuthElevation();
        Assert.Equal(90, pan, 3);
        Assert.Equal(elevation, got, 3);
        Assert.Equal(130, azimuth, 3);
    }

    [Fact]
    public void NewMountCanStartWithAHeldDirection()
    {
        using var w = AzElWorld(new(0, 0, 0));
        var c = w.AddMount(new() { Coordinates = new(47.14, 9.52, 600), Orientation = new(50), Camera = new() { Azimuth = 80, Elevation = -10, Hold = true } }).Camera;
        Assert.Equal((80, -10, true), (c.Azimuth!.Value, c.Elevation!.Value, c.Hold == true));
        Assert.Equal(30, c.Pan, 3);
    }

    static WorldSession AzElWorld(Orientation orientation, double? minPan = null, double? maxPan = null)
    {
        var w = new WorldSession("azel", "Azimuth and elevation", new SimFeed.Engine.EngineOptions());
        w.AddMount(new() { Id = "m", Coordinates = new(47.14, 9.52, 600), Orientation = orientation, MinPan = minPan, MaxPan = maxPan });
        return w;
    }
}
