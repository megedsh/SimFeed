using SimFeed.Engine.Scene;
using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SimFeed.Contracts;
using SimFeed.Engine;
using SimFeed.Engine.Streaming;
using SimFeed.Engine.Worlds;

namespace SimFeed.Tests;

public class WorldTests
{
    static readonly GeoPosition Place = new(47.14, 9.52, 600);

    [Fact]
    public void Coordinates_are_longitude_first_in_json()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new EntityTelemetry { Id = "b737", Coordinates = new(48.36, 11.79, 520), VelocityEnu = new(78, 9.5, 12) }, SimFeedJson.Options);
        Assert.Equal("""{"id":"b737","coordinates":[11.79,48.36,520],"velocityEnu":[78,9.5,12]}""", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<EntityTelemetry>(json, SimFeedJson.Options)!;
        Assert.Equal((48.36, 11.79, 520, 12), (back.Coordinates!.Latitude, back.Coordinates.Longitude, back.Coordinates.Altitude, back.VelocityEnu!.Up));
    }

    /// <summary>A camera that flies with a drone would otherwise show it jump back and forth.</summary>
    [Fact]
    public async Task A_frame_has_all_of_a_message_or_nothing_of_it()
    {
        var w = World();
        w.AddEntity(new() { Id = "drone", Model = EntityModel.Drone, Coordinates = Place });
        w.AddMount(new() { Id = "cam", Coordinates = Place });
        using var view = new WorldView(w);
        var sending = Task.Run(() =>
        {
            for (var i = 1; i <= 30000; i++)
            {
                var at = new GeoPosition(Place.Latitude, Place.Longitude, Place.Altitude + i % 1000);
                w.Apply(new TelemetryMessage { Entities = [new() { Id = "drone", Coordinates = at }], Mounts = [new() { Id = "cam", Coordinates = at }] });
            }
        });
        var apart = 0;
        while (!sending.IsCompleted)
        {
            view.Update(Stopwatch.GetTimestamp());
            var later = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;   // when both have reached what the last message said
            if (view.Altitude("drone", later) != view.Mount("cam")!.Motion.At(later)[2]) apart++;
        }
        await sending;
        Assert.Equal(0, apart);
    }

    [Fact]
    public void Every_camera_has_its_own_zoom_limits()
    {
        var w = World();
        var m = w.AddMount(new() { Id = "cam", Coordinates = Place, MinFieldOfView = 5, MaxFieldOfView = 40 });
        Assert.Equal((5, 40, 40), (m.MinFieldOfView, m.MaxFieldOfView, m.Camera.FieldOfView));   // the usual 60 is too wide for it
        w.Apply(new TelemetryMessage { Cameras = [new() { MountId = "cam", FieldOfView = 2 }] });
        Assert.Equal(5, w.GetMount("cam").Camera.FieldOfView);
        w.Apply(new PtzMessage { MountId = "cam", ZoomRate = -5 });
        for (var i = 0; i < 5; i++) w.Tick(1);
        Assert.Equal(40, w.GetMount("cam").Camera.FieldOfView);

        var usual = w.AddMount(new() { Coordinates = Place });
        Assert.Equal((_options.Limits.MinFieldOfView, _options.Limits.MaxFieldOfView), (usual.MinFieldOfView, usual.MaxFieldOfView));
    }

    [Fact]
    public void A_camera_can_have_a_small_pan_and_tilt_range()
    {
        var w = World();
        w.AddMount(new() { Id = "cam", Coordinates = Place, MinPan = -20, MaxPan = 30, MinTilt = -15, MaxTilt = 5 });
        (double, double) Point(double pan, double tilt)
        {
            w.Apply(new TelemetryMessage { Cameras = [new() { MountId = "cam", Pan = pan, Tilt = tilt }] });
            var c = w.GetMount("cam").Camera;
            return (c.Pan, c.Tilt);
        }
        Assert.Equal((10, -10), Point(10, -10));
        Assert.Equal((30, 5), Point(90, 60));
        Assert.Equal((-20, -15), Point(-90, -60));
        Assert.Equal((30, 0), Point(181, 0));   // closer to the right end, across the back

        Point(0, 0);
        w.Apply(new PtzMessage { MountId = "cam", PanRate = 40, TiltRate = -40 });
        for (var i = 0; i < 5; i++) w.Tick(1);
        Assert.Equal((30, -15), (w.GetMount("cam").Camera.Pan, w.GetMount("cam").Camera.Tilt));

        var usual = w.AddMount(new() { Coordinates = Place });
        Assert.Equal((-180, 180, _options.Limits.MinTilt, _options.Limits.MaxTilt), (usual.MinPan, usual.MaxPan, usual.MinTilt, usual.MaxTilt));
        Assert.Throws<WorldException>(() => w.AddMount(new() { Coordinates = Place, MinPan = 10, MaxPan = -10 }));
        Assert.Throws<WorldException>(() => w.AddMount(new() { Coordinates = Place, MinTilt = -100 }));
    }

    [Fact]
    public void A_quality_fills_in_the_video_settings()
    {
        var w = World();
        var m = w.AddMount(new() { Id = "cam", Coordinates = Place, Quality = VideoQuality.Low });
        Assert.Equal((640, 360, 15, 600, VideoQuality.Low), (m.Video.Width, m.Video.Height, m.Video.FrameRate, m.Video.BitrateKbps, m.Quality));
        m = w.UpdateMount("cam", new() { Quality = VideoQuality.Medium });
        Assert.Equal((1280, 720, VideoQuality.Medium), (m.Video.Width, m.Video.Height, m.Quality));
        var own = new VideoSettings { Width = 800, Height = 600, FrameRate = 20, BitrateKbps = 2000 };
        m = w.UpdateMount("cam", new() { Quality = VideoQuality.Custom, Video = own });
        Assert.Equal((800, 600, VideoQuality.Custom), (m.Video.Width, m.Video.Height, m.Quality));
        Assert.Equal(VideoQuality.Custom, w.AddMount(new() { Coordinates = Place, Video = own }).Quality);   // without a quality too
        Assert.Equal(VideoQuality.High, w.AddMount(new() { Coordinates = Place }).Quality);
    }

    [Fact]
    public void Overlays_come_and_go_one_at_a_time()
    {
        var w = World();
        w.AddEntity(new() { Id = "jet", Coordinates = Place });
        w.AddOverlay("jet", EntityOverlay.Id);
        w.AddOverlay("jet", EntityOverlay.BoundingBox, new() { Color = "#FF0000" });
        var e = w.AddOverlay("jet", EntityOverlay.BoundingBox, new() { Color = "#00FF00", Thickness = 5, Opacity = 0.4 });
        Assert.Equal((5, 0.4), (e.Overlays[1].Look.Thickness, e.Overlays[1].Look.Opacity));
        Assert.Equal([(EntityOverlay.Id, "#40FF60"), (EntityOverlay.BoundingBox, "#00FF00")], e.Overlays.Select(o => (o.Overlay, o.Look.Color!)));
        Assert.Equal([EntityOverlay.BoundingBox], w.RemoveOverlay("jet", EntityOverlay.Id).Overlays.Select(o => o.Overlay));

        w.AddMount(new() { Id = "cam", Coordinates = Place });
        w.AddOverlay("jet", EntityOverlay.BoundingBox, new() { Color = "#0000FF" }, "cam");
        var shown = w.Repo.QuerySingle("jet").RefreshComponent<EntityOverlays>();
        Assert.Equal(("#0000FF", "#00FF00"), (shown.Of(EntityOverlay.BoundingBox, "cam")!.Color, shown.Of(EntityOverlay.BoundingBox, "other")!.Color));
        w.AddOverlay("cam", CameraOverlay.Height);
        Assert.Equal([CameraOverlay.Height, CameraOverlay.Position], w.AddOverlay("cam", CameraOverlay.Position).Overlays.Select(o => o.Overlay));
        Assert.Equal([CameraOverlay.Position], w.RemoveOverlay("cam", CameraOverlay.Height).Overlays.Select(o => o.Overlay));
    }

    [Fact]
    public void An_entity_has_a_classification_and_a_text()
    {
        var w = World();
        var e = w.AddEntity(new() { Id = "d", Model = EntityModel.FixedWingDrone, Coordinates = Place, Text = "Fuel 40%" });
        Assert.Equal((null, "Fuel 40%", "Fixed wing drone"), (e.Classification, e.Text, Label()));
        e = w.UpdateEntity("d", new() { Classification = "Hostile UAV" });
        Assert.Equal(("Hostile UAV", "Fuel 40%", "Hostile UAV"), (e.Classification, e.Text, Label()));
        e = w.UpdateEntity("d", new() { Classification = "", Text = "" });
        Assert.Equal((null, null, "Fixed wing drone"), (e.Classification, e.Text, Label()));

        string Label() => SimFeed.Engine.Streaming.Overlays.Classification(w.Repo.QuerySingle("d").RefreshComponent<EntityInfo>());
    }

    [Fact]
    public void A_camera_has_a_text()
    {
        var w = World();
        Assert.Equal("Giza", w.AddMount(new() { Id = "cam", Coordinates = Place, Text = "Giza" }).Text);
        Assert.Equal("Giza", w.UpdateMount("cam", new() { Name = "Drone" }).Text);
        Assert.Equal("Gibraltar\n14:05", w.UpdateMount("cam", new() { Text = "Gibraltar\n14:05" }).Text);
        Assert.Throws<WorldException>(() => w.UpdateMount("cam", new() { Quality = VideoQuality.Low, Text = new('a', 101) }));
        Assert.Equal(("Gibraltar\n14:05", VideoQuality.High), (w.GetMount("cam").Text, w.GetMount("cam").Quality));
        Assert.Null(w.UpdateMount("cam", new() { Text = "" }).Text);
        Assert.Throws<WorldException>(() => w.AddMount(new() { Coordinates = Place, Text = new('a', 101) }));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("0123456789", "0123456789")]
    [InlineData("Strait of Gibraltar", "Strait of|Gibraltar")]
    [InlineData("a 0123456789abc d", "a|0123456789|abc d")]
    [InlineData("012345678😀😀", "012345678|😀😀")]
    public void A_long_camera_text_is_broken_into_lines(string text, string lines) =>
        Assert.Equal(lines, string.Join('|', SimFeed.Engine.Streaming.Overlays.Wrap(text, 10, s => s.Length)));

    [Theory]
    [InlineData("Fuel 40%", "Fuel 40%")]
    [InlineData("שלום", "םולש")]
    [InlineData("רכב 12.5 (צבאי)", "(יאבצ) 12.5 בכר")]
    [InlineData("רכב Alpha 7 אדום", "םודא Alpha 7 בכר")]
    [InlineData("Unit שלום 12 ok", "Unit 12 םולש ok")]
    [InlineData("רכב #5", "#5 בכר")]
    [InlineData("רכב UAV (7)", "UAV (7) בכר")]
    public void Hebrew_is_written_from_right_to_left(string text, string drawn) => Assert.Equal(drawn, SimFeed.Engine.Rendering.TextOrder.LeftToRight(text));

    [Fact]
    public void An_overlay_never_outlives_its_camera()
    {
        var w = World();
        w.AddEntity(new() { Id = "jet", Coordinates = Place });
        for (var i = 0; i < 1500; i++)
        {
            w.AddMount(new() { Id = "cam", Coordinates = Place });
            Parallel.Invoke(() => w.RemoveMount("cam"), () =>
            {
                try { for (var n = 0; n < 40; n++) w.AddOverlay("jet", EntityOverlay.Id, null, "cam"); }
                catch (WorldException) { }   // the camera is gone
            });
            Assert.Empty(w.GetEntity("jet").Overlays);
        }
    }

    [Fact]
    public void The_camera_overlay_is_relative_to_north_and_the_horizon()
    {
        // A mount that points east, with a camera that looks 100 degrees to the left.
        var look = SimFeed.Engine.Geo.Attitude.From(new(90, 0, 0)).PanTilt(-100, -20);
        var view = new SceneView(SimFeed.Engine.Geo.LocalFrames.At(-33.85, 151.2, 120), look.Forward, MathF.Tan(MathF.PI / 12), 0.15f);
        Assert.Equal(["FOV 30.0°", "LAT -33.850000° LON 151.200000° ALT 120.0 m", "AGL 80.0 m", "PAN 350.0° N  TILT -20.0° HOR"],
            SimFeed.Engine.Streaming.Overlays.CameraLines(view, 40).Select(l => l.Text));
    }

    [Fact]
    public void The_hud_shows_how_fast_the_mount_flies()
    {
        static long At(double seconds) => (long)((seconds + 1000) * Stopwatch.Frequency);
        // East along the equator at 50 m/s, 3000 m above the sea, with telemetry at 10 Hz and video at 30 fps.
        var motion = Smoother.ForPose();
        var speed = new Speedometer();
        double slowest = double.MaxValue, fastest = 0;
        for (var i = 0; i < 300; i++)
        {
            if (i % 3 == 0) motion.Push([0, i / 30.0 * 50 / 111319.5, 3000, 90, 5, 10], At(i / 30.0));
            var p = motion.At(At(i / 30.0));
            var now = speed.At(At(i / 30.0), SimFeed.Engine.Geo.LocalFrames.At(p[0], p[1], p[2]));
            if (i > 150) (slowest, fastest) = (Math.Min(slowest, now), Math.Max(fastest, now));
        }
        Assert.InRange(slowest, 49.5, 50.5);
        Assert.InRange(fastest, 49.5, 50.5);

        var hud = HudReading.Of(50, 3000, 5, 10);
        Assert.Equal(83.8, hud.Knots, 0.1);   // 97.2 knots in air with 74 % of the density at the sea
        Assert.Equal(9842.5, hud.Feet, 0.1);
        Assert.Equal(-5, HudReading.Of(50, 3000, 355, 10).Pitch, 6);
    }

    [Fact]
    public void Pan_and_tilt_towards_a_place_point_the_camera_at_it()
    {
        var mount = SimFeed.Engine.Geo.Attitude.From(new(70, 12, -35));
        var look = mount.PanTilt(-130, -25);
        var (pan, tilt) = mount.PanTiltTo(look.Forward * 900)!.Value;
        Assert.Equal((-130, -25), (pan, tilt), (a, b) => Math.Abs(a.Item1 - b.Item1) < 0.001 && Math.Abs(a.Item2 - b.Item2) < 0.001);
    }

    [Fact]
    public void Zoom_steps_glide()
    {
        static long At(double seconds) => (long)((seconds + 1000) * System.Diagnostics.Stopwatch.Frequency);
        var s = Smoother.ForCamera();
        s.Push(Smoother.Values(new CameraPointing(0, 0, 60)), At(0));
        s.Push(Smoother.Values(new CameraPointing(0, 0, 30)), At(10));   // one step of a wheel after a long pause
        double Fov(double t) => Math.Exp(s.At(At(t))[2]);
        Assert.Equal(60, Fov(10), 3);
        Assert.Equal(60 / Math.Sqrt(2), Fov(10.075), 1);
        Assert.Equal(30, Fov(10.2), 3);
    }

    [Fact]
    public void A_velocity_gives_the_direction_but_never_moves_the_entity()
    {
        var w = World();
        w.AddEntity(new() { Id = "jet", Model = EntityModel.Boeing737, Coordinates = Place, VelocityEnu = new(80, 0, 80) });
        for (var i = 0; i < 20; i++)
        {
            Assert.Empty(w.Apply(new TelemetryMessage { Entities = [new() { Id = "jet", Coordinates = Place, VelocityEnu = new(80, 0, 80) }] }));
            w.Tick(0.1);
        }
        var e = w.GetEntity("jet");
        Assert.Equal((Place.Latitude, Place.Longitude, Place.Altitude), (e.Coordinates.Latitude, e.Coordinates.Longitude, e.Coordinates.Altitude));
        Assert.Equal(90, e.Orientation.Heading, 6);
        Assert.Equal(45, e.Orientation.Pitch, 6);
        Assert.Equal(80, e.VelocityEnu!.East, 9);
        w.Apply(new TelemetryMessage { Entities = [new() { Id = "jet", VelocityEnu = new(0, -50, 0), Orientation = new(10) }] });
        Assert.Equal(10, w.GetEntity("jet").Orientation.Heading);
    }

    [Fact]
    public void Two_colors_stay_until_they_are_taken_off()
    {
        var w = World();
        var drone = w.AddEntity(new() { Id = "d", Model = EntityModel.Drone, Coordinates = Place });
        Assert.Null(drone.SecondaryColor);
        w.UpdateEntity("d", new() { Color = EntityPalette.Black, SecondaryColor = EntityPalette.Orange });
        var named = w.UpdateEntity("d", new() { Name = "Black one" });
        Assert.Equal((EntityPalette.Black, EntityPalette.Orange), (named.Color, named.SecondaryColor));
        var own = w.UpdateEntity("d", new() { Color = "", SecondaryColor = "" });
        Assert.Equal((drone.Color, null), (own.Color, own.SecondaryColor));
    }

    readonly EngineOptions _options = new();
    [Fact]
    public void A_moved_entity_has_its_new_place_in_its_feedback()
    {
        var w = World();
        w.AddEntity(new() { Id = "car", Coordinates = Place });
        var moved = new GeoPosition(47.15, 9.53, 601);
        w.Apply(new TelemetryMessage { Entities = [new() { Id = "car", Coordinates = moved, Orientation = new(90) }] });
        var car = w.Repo.QuerySingle("car") ?? throw new InvalidOperationException("no car");
        var feedback = WorldSession.EntityFeedback(car)!;
        Assert.Equal(("car", 47.15, 9.53, 601.0), (feedback.Id, feedback.Coordinates.Latitude, feedback.Coordinates.Longitude, feedback.Coordinates.Altitude));
        Assert.Equal(90, feedback.Orientation.Heading, 6);
        w.RemoveEntity("car");
        Assert.Null(WorldSession.EntityFeedback(car));
    }

    WorldSession World() => new("w", "World", _options);

    [Fact]
    public void Worlds_do_not_see_each_other()
    {
        var manager = new WorldManager(_options, NullLogger<WorldManager>.Instance);
        WorldSession a = manager.Create("a"), b = manager.Create("b");
        a.AddEntity(new() { Id = "x", Coordinates = Place });
        Assert.Single(a.GetEntities());
        Assert.Empty(b.GetEntities());
        Assert.Equal(404, Assert.Throws<WorldException>(() => b.GetEntity("x")).Status);
        Assert.Equal(404, Assert.Throws<WorldException>(() => b.RemoveEntity("x")).Status);
        Assert.NotEmpty(b.Apply(new TelemetryMessage { Entities = [new() { Id = "x", Coordinates = new(1, 1, 1) }] }));
        Assert.Equal(Place.Latitude, a.GetEntity("x").Coordinates.Latitude);
        manager.Remove(a.Id);
        Assert.Equal(404, Assert.Throws<WorldException>(() => manager.Get(a.Id)).Status);
        Assert.Equal(1, manager.Count);
    }

    [Fact]
    public async Task Removing_an_unused_world_twice_does_not_stop_the_others()
    {
        _options.Limits.IdleWorldHours = 1e-9;
        using var manager = new WorldManager(_options, NullLogger<WorldManager>.Instance);
        string[] ids = [manager.Create("a").Id, manager.Create("b").Id];
        var removed = 0;
        manager.Removed += _ =>   // a request deletes the other world just before its turn
        {
            if (Interlocked.Increment(ref removed) > 1) return;
            foreach (var id in ids) try { manager.Remove(id); } catch (WorldException) { }
        };
        await manager.StartAsync(default);
        await Task.Delay(100);
        Assert.Equal(2, removed);
        Assert.False(manager.ExecuteTask!.IsCompleted);
        await manager.StopAsync(default);
    }

    [Fact]
    public void Telemetry_changes_only_what_it_mentions()
    {
        var w = World();
        w.AddMount(new() { Id = "m", Coordinates = Place, Orientation = new(10, 2, 3), Camera = new() { Pan = 5, Tilt = -10, FieldOfView = 40 } });
        Assert.Empty(w.Apply(new TelemetryMessage { Mounts = [new() { Id = "m", Coordinates = new(48, 10, 700) }], Cameras = [new() { MountId = "m", Pan = 190 }] }));
        var m = w.GetMount("m");
        Assert.Equal((48, 700, 10, 3), (m.Coordinates.Latitude, m.Coordinates.Altitude, m.Orientation.Heading, m.Orientation.Roll));
        Assert.Equal((-170, -10, 40), (m.Camera.Pan, m.Camera.Tilt, m.Camera.FieldOfView));
    }

    [Fact]
    public void Ptz_moves_at_the_given_speed_and_respects_the_limits()
    {
        var w = World();
        w.AddMount(new() { Id = "m", Coordinates = Place, Camera = new() { FieldOfView = 60 } });
        w.Apply(new PtzMessage { MountId = "m", PanRate = 20, TiltRate = -300, ZoomRate = 1 });
        w.Tick(0.5);
        var c = w.GetMount("m").Camera;
        Assert.Equal(10, c.Pan, 6);
        Assert.Equal(-90, c.Tilt);
        Assert.Equal(60 / Math.Sqrt(2), c.FieldOfView, 6);
        w.Apply(new PtzMessage { MountId = "m" });
        w.Tick(0.5);
        w.Tick(0.5);
        Assert.Equal(10, w.GetMount("m").Camera.Pan, 6);
    }

    [Fact]
    public void Movement_is_smoothed_and_takes_the_short_way_round()
    {
        long At(double seconds) => (long)(seconds * Stopwatch.Frequency) + 1;
        var s = Smoother.ForPose();
        s.Push([47, 9, 100, 350, 0, 0], At(0));
        s.Push([47.0001, 9, 110, 10, 0, 0], At(0.1));
        var half = s.At(At(0.1 + 0.055));
        Assert.Equal(105, half[2], 0.1);
        Assert.Equal(0, (half[3] + 180) % 360 - 180, 0.2);   // from 350 to 10 passes north
        Assert.Equal(110, s.At(At(0.3))[2]);
        s.Push([10, 20, 100, 0, 0, 0], At(0.4));   // far away: a jump, not a flight
        Assert.Equal(10, s.At(At(0.4))[0]);
    }

    [Fact]
    public void A_mount_moves_evenly_while_its_camera_turns()
    {
        static long At(double seconds) => (long)((seconds + 1000) * Stopwatch.Frequency);
        var s = Smoother.ForPose();
        double last = 0, slowest = double.MaxValue, fastest = 0;
        for (var i = 0; i <= 120; i++)   // the camera at 60 Hz, the mount at 10 Hz and 1 m per frame
        {
            s.Push([47, 9, i / 6 * 6, 0, 0, 0], At(i / 60.0));
            var altitude = s.At(At(i / 60.0))[2];
            if (i > 30) (slowest, fastest) = (Math.Min(slowest, altitude - last), Math.Max(fastest, altitude - last));
            last = altitude;
        }
        Assert.InRange(slowest, 0.8, 1.2);
        Assert.InRange(fastest, 0.8, 1.2);
    }

    [Fact]
    public void Quality_goes_down_under_load_and_recovers()
    {
        var g = new LoadGovernor(_options);
        var best = g.Current;
        for (var i = 0; i < 40; i++) g.Report(1);
        Assert.True(g.AtLimit);
        Assert.Equal((LightingMode.Sun, 1, 0.5, 0.5), (g.Current.Lighting, g.Current.Samples, g.Current.Scale, g.Current.FrameRate));
        for (var i = 0; i < 100; i++) g.Report(0.1);
        Assert.False(g.AtLimit);
        Assert.Equal(best, g.Current);
    }

    [Fact]
    public void Without_a_graphics_card_the_picture_is_simple_unless_that_is_turned_off()
    {
        static (LightingMode, int) Best(SimpleDrawing simple, bool software)
        {
            var o = new EngineOptions { Render = new() { Simple = simple } };
            o.Render.DecideFor(software);
            var q = new LoadGovernor(o).Current;
            return (q.Lighting, q.Samples);
        }
        Assert.Equal((LightingMode.Sun, 1), Best(SimpleDrawing.Auto, true));
        Assert.Equal((LightingMode.FullShadows, 4), Best(SimpleDrawing.Auto, false));
        Assert.Equal((LightingMode.FullShadows, 4), Best(SimpleDrawing.Off, true));
        Assert.Equal((LightingMode.Sun, 1), Best(SimpleDrawing.On, false));
    }

    [Fact]
    public void On_a_processor_trees_and_buildings_go_before_sharpness_and_frame_rate()
    {
        var o = new EngineOptions();
        o.Render.DecideFor(true);
        var g = new LoadGovernor(o);
        var seen = new List<LoadGovernor.Quality> { g.Current };
        for (var i = 0; i < 60; i++) if (g.Report(1)) seen.Add(g.Current);
        Assert.Equal([(SimpleLevel.Detailed, 1, 1), (SimpleLevel.Boxes, 1, 1), (SimpleLevel.LargeBoxes, 1, 1), (SimpleLevel.LargeBoxes, 0.75, 1),
            (SimpleLevel.Ground, 0.75, 1), (SimpleLevel.Ground, 0.5, 1), (SimpleLevel.Ground, 0.5, 0.5)], seen.Select(q => (q.Level, q.Scale, q.FrameRate)));

        o.Render.SimpleLevel = SimpleLevel.Ground;
        Assert.Equal((SimpleLevel.Ground, 1.0), (new LoadGovernor(o).Current.Level, new LoadGovernor(o).Current.Scale));
        o.Render.DecideFor(false);
        for (var i = 0; i < 60; i++) (g = new LoadGovernor(o)).Report(1);
        Assert.Equal(LightingMode.FullShadows, g.Current.Lighting);
    }

    [Fact]
    public void On_a_processor_a_quality_step_that_does_not_fit_is_tried_less_and_less()
    {
        var o = new EngineOptions();
        o.Render.DecideFor(true);
        var g = new LoadGovernor(o);
        int changes = 0, late = 0;
        for (var i = 0; i < 600; i++)
            if (g.Report(g.Step == 0 ? 1 : 0.2))
            {
                changes++;
                if (i >= 300) late++;
            }
        Assert.InRange(changes, 6, 20);
        Assert.InRange(late, 1, 6);
    }

    [Fact]
    public void On_a_processor_the_frame_rate_stays_halved_while_all_frames_do_not_fit()
    {
        var o = new EngineOptions();
        o.Render.DecideFor(true);
        var g = new LoadGovernor(o);
        for (var i = 0; i < 60; i++) g.Report(1);
        var changes = 0;
        for (var i = 0; i < 120; i++) if (g.Report(1.1 * g.Current.FrameRate)) changes++;
        Assert.Equal((0, 0.5), (changes, g.Current.FrameRate));
        for (var i = 0; i < 4; i++) g.Report(0.7 * g.Current.FrameRate);
        Assert.Equal(1, g.Current.FrameRate);
    }

    [Fact]
    public async Task Reading_while_others_delete_finds_it_or_does_not()
    {
        var w = World();
        using var stop = new CancellationTokenSource(500);
        var deleting = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                w.AddEntity(new() { Id = "car", Coordinates = Place });
                w.AddMount(new() { Id = "cam", Coordinates = Place });
                w.RemoveEntity("car");
                w.RemoveMount("cam");
            }
        });
        while (!stop.IsCancellationRequested)
        {
            w.GetEntities();   // any other exception than this one fails the test
            w.GetMounts();
            try { w.GetMount("cam"); } catch (WorldException e) { Assert.Equal(404, e.Status); }
        }
        await deleting;
    }

    [Fact]
    public void The_server_listens_only_where_it_was_told_to()
    {
        static (string, bool) Of(string address) => new StreamingOptions { BindAddress = address } is var o ? (o.Address.ToString(), o.LocalOnly) : default;
        Assert.Equal(("127.0.0.1", true), Of("localhost"));
        Assert.Equal(("192.168.1.20", false), Of("192.168.1.20"));
        Assert.Equal(("0.0.0.0", false), Of("0.0.0.0"));
    }
}
