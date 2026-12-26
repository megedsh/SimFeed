using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NavigationToolkit.Utils;
using SimFeed.Contracts;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Rendering;
using SimFeed.Engine.Scene;
using SimFeed.Engine.Worlds;
using SkiaSharp;

namespace SimFeed.Engine.Streaming;

/// <summary>
/// The render loop. One thread owns the GPU and draws every camera that somebody is watching, each at its own
/// frame rate. Cameras without viewers cost nothing. Everything here belongs to that thread. Other threads ask it for
/// something through one channel, so nothing needs a lock.
/// </summary>
public sealed partial class RenderService(
    EngineOptions options, WorldManager worlds, TileBuilder tiles, EncoderSelector encoders,
    Throughput throughput, ILoggerFactory logs, ILogger<RenderService> log) : IHostedService
{
    /// <summary>A picture that waits for its scene to load. Everyone who asks for the same camera in that time gets the same one.</summary>
    sealed record Picture(WorldSession World, string MountId, long Deadline)
    {
        public List<TaskCompletionSource<byte[]>> Waiting { get; } = [];
    }

    const int MaxPictures = 16;

    readonly Channel<Action<Renderer>> _requests = Channel.CreateUnbounded<Action<Renderer>>(new() { SingleReader = true });
    readonly Dictionary<string, CameraStream> _streams = [];
    readonly Dictionary<string, WorldView> _views = [];
    LoadGovernor _governor = new(options);
    readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly List<DrawnTile> _tiles = [];
    readonly List<SkylinePart> _skyline = [];
    readonly List<EntityInstance> _entities = [];
    readonly List<MarkedEntity> _marked = [];
    readonly List<Picture> _pictures = [];
    long _nextSnapshot, _drawnAt = Stopwatch.GetTimestamp();
    Thread? _thread;
    volatile bool _stop;
    volatile ServerStatus _status = new();

    public Task StartAsync(CancellationToken ct)
    {
        worlds.Removed += world => _requests.Writer.TryWrite(renderer =>
        {
            foreach (var s in _streams.Values.Where(s => s.View.World == world).ToList()) End(s, renderer, "its world was removed");
            if (_views.Remove(world.Id, out var view)) view.Dispose();
        });
        worlds.Created += world => world.Changed += change =>
        {
            if (change.Change == WorldChange.MountRemoved)
                _requests.Writer.TryWrite(renderer => { if (_streams.TryGetValue(CameraStream.PathOf(world.Id, change.Id), out var s)) End(s, renderer, "its mount was removed"); });
        };
        _thread = new Thread(Run) { Name = "SimFeed render", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        return _started.Task;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _stop = true;
        _thread?.Join(TimeSpan.FromSeconds(5));
        return Task.CompletedTask;
    }

    public ServerStatus Status => _status;

    // ---- called from web requests

    /// <summary>Runs something on the render thread, before its next frame.</summary>
    Task<T> AskAsync<T>(Action<Renderer, TaskCompletionSource<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = _requests.Writer.TryWrite(renderer =>
        {
            try { work(renderer, done); }
            catch (Exception e) { done.TrySetException(e); }
        });
        if (!accepted) done.TrySetCanceled();   // the server is stopping
        return done.Task;
    }

    /// <summary>Sends a camera's video to a viewer, starting it if it is not running. False when it cannot be watched.</summary>
    public Task<bool> WatchAsync(WorldSession world, string mountId, IVideoViewer viewer) => AskAsync<bool>((renderer, done) => done.SetResult(Watch(world, mountId, viewer, renderer)));

    public void Unwatch(WorldSession world, string mountId, IVideoViewer viewer) => _requests.Writer.TryWrite(_ =>
    {
        if (_streams.TryGetValue(CameraStream.PathOf(world.Id, mountId), out var stream)) stream.Viewers.TryRemove(viewer, out bool _);
    });

    /// <summary>A JPEG of what the camera sees. Waits a moment for the scene to load.</summary>
    public Task<byte[]> SnapshotAsync(WorldSession world, string mountId) => AskAsync<byte[]>((_, done) =>
    {
        world.GetMount(mountId);   // throws when there is no such mount
        var picture = _pictures.Find(p => p.World == world && p.MountId == mountId);
        if (picture is null)
        {
            if (_pictures.Count >= MaxPictures) throw new WorldException(503, "Too many pictures were asked for at once.");
            _pictures.Add(picture = new(world, mountId, Stopwatch.GetTimestamp() + 12 * Stopwatch.Frequency));
        }
        picture.Waiting.Add(done);
    });

    /// <summary>The id of the entity at a place in the video, from 0, 0 to 1, 1.</summary>
    public Task<string> EntityAtAsync(WorldSession world, string mountId, double x, double y) => AskAsync<string>((_, done) =>
    {
        world.GetMount(mountId);   // throws when there is no such mount
        if (!_views.TryGetValue(world.Id, out var view)) throw WorldView.NoPicture();
        done.SetResult(view.EntityAt(mountId, x, y));
    });

    // ---- the render thread

    bool Watch(WorldSession world, string mountId, IVideoViewer viewer, Renderer renderer)
    {
        var path = CameraStream.PathOf(world.Id, mountId);
        var info = world.Repo.QuerySingle(mountId) is { } e && e.HasTag(WorldSession.MountTag) ? e.RefreshComponent<MountInfo>() : null;
        if (info is null) return false;
        if (!_streams.TryGetValue(path, out var stream))
        {
            if (_streams.Count >= options.Limits.MaxActiveStreams || _governor.AtLimit)
            {
                log.LogWarning("Refused a stream: {Count} of {Max} are running and the render load is {Load:P0}", _streams.Count, options.Limits.MaxActiveStreams, _governor.Load);
                return false;
            }
            stream = _streams[path] = new(ViewOf(world), mountId, info, options.Loading);
            stream.Meter = throughput.Meter($"Frames of camera {info.Name} ({mountId})", () => stream.Totals);
            log.LogInformation("Stream {Mount} started: {Width}x{Height} at {Rate} fps", info.Name, info.Width, info.Height, info.FrameRate);
        }
        else Follow(stream, info, renderer);   // so that a viewer never starts with settings that are about to change
        stream.WatchedAt = Stopwatch.GetTimestamp();
        stream.Viewers[viewer] = true;
        return true;
    }

    WorldView ViewOf(WorldSession world) => _views.TryGetValue(world.Id, out var v) ? v : _views[world.Id] = new(world);

    void Run()
    {
        GlContext? context = null;
        Renderer? renderer = null;
        SceneCache? scene = null;
        try
        {
            context = GlContext.Create();
            options.Render.DecideFor(context.IsSoftware);
            _governor = new(options);
            renderer = new(context.Gl, options);
            scene = new(options, tiles, throughput, logs.CreateLogger<SceneCache>());
            _ = encoders.Choice;   // trying them takes a moment, so it starts before the first viewer comes
            log.LogInformation("Graphics: {Gpu}{Simple}", renderer.Gpu, options.Render.DrawsSimply ? ", with a simple picture" : "");
            _started.SetResult();
        }
        catch (Exception e)
        {
            _started.TrySetException(e);
            return;
        }
        if (OperatingSystem.IsWindows()) timeBeginPeriod(1);   // otherwise Windows sleeps for 15 ms at a time
        double busy = 0;
        var second = Stopwatch.GetTimestamp();
        while (!_stop)
        {
            var now = Stopwatch.GetTimestamp();
            var paused = GC.GetTotalPauseDuration();
            try
            {
                scene.Upload(renderer.Upload, renderer.Release, 4);
                var drawing = Stopwatch.GetTimestamp();   // new tiles do not count as load, because they can wait
                var next = now + Stopwatch.Frequency / 200;
                while (_requests.Reader.TryRead(out var request)) request(renderer);
                foreach (var stream in _streams.Values)
                {
                    try { if (now >= stream.NextFrame) RenderStream(stream, renderer, scene, now); }
                    catch (Exception e)
                    {
                        // The other cameras go on.
                        log.LogError(e, "Camera {Mount} could not be drawn. Trying again in a second.", stream.Info.Name);
                        stream.NextFrame = now + Stopwatch.Frequency;
                    }
                    next = Math.Min(next, stream.NextFrame);
                }
                TakePictures(renderer, scene, now);
                if (Stopwatch.GetElapsedTime(now).TotalMilliseconds is > 25 and var slow)
                    log.LogDebug("Slow: {Total:0} ms, of which new tiles {Tiles:0} and garbage collection {Pause:0}", slow,
                        Stopwatch.GetElapsedTime(now, drawing).TotalMilliseconds, (GC.GetTotalPauseDuration() - paused).TotalMilliseconds);
                busy += Stopwatch.GetElapsedTime(drawing).TotalSeconds;
                var elapsed = Stopwatch.GetElapsedTime(second).TotalSeconds;
                if (elapsed >= 1)
                {
                    EverySecond(renderer, scene, busy / elapsed, elapsed);
                    busy = 0;
                    second = Stopwatch.GetTimestamp();
                }
                var wait = (next - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency;
                if (wait > 0) Thread.Sleep((int)wait);
            }
            catch (Exception e)
            {
                log.LogError(e, "Rendering failed. Trying again in a second.");
                Thread.Sleep(1000);
            }
        }
        _requests.Writer.Complete();
        while (_requests.Reader.TryRead(out var request)) request(renderer);   // so that nobody waits for an answer
        foreach (var done in _pictures.SelectMany(p => p.Waiting)) done.TrySetCanceled();
        foreach (var stream in _streams.Values) Close(stream, renderer);
        scene.ReleaseAll(renderer.Release);
        scene.Dispose();
        renderer.Dispose();
        context.Dispose();
        if (OperatingSystem.IsWindows()) timeEndPeriod(1);
    }

    [LibraryImport("winmm.dll")] private static partial uint timeBeginPeriod(uint milliseconds);
    [LibraryImport("winmm.dll")] private static partial uint timeEndPeriod(uint milliseconds);

    RenderSettings Settings(MountInfo info)
    {
        var q = _governor.Current;
        return new(info.Width, info.Height, q.Scale, q.Samples, q.Lighting, Level: q.Level);
    }

    /// <summary>Draws what a mount's camera sees. False when the mount is gone.</summary>
    bool DrawCamera(WorldView world, string mountId, RenderSettings settings, Renderer renderer, SceneCache scene, long now, LoadingScreen? loading = null)
    {
        world.Update(now);
        if (world.Mount(mountId) is not { } rig) return false;
        var p = rig.Motion.At(now);
        var ground = scene.GroundAltitude(p[0], p[1]);
        var frame = rig.FrameAt(p[0], p[1], ground is { } g ? Math.Max(p[2], g + 1) : p[2]);
        var attitude = Attitude.From(new(p[3], p[4], p[5]));
        world.Aim(mountId, rig, frame, attitude, now, scene);
        var c = rig.Camera.At(now);
        var look = attitude.PanTilt(c[0], c[1]);
        var tan = MathF.Tan((float)AngleUtils.DegToRad(Math.Exp(c[2]) / 2));
        var view = new SceneView(frame, look.Forward, tan, tan * settings.Height / settings.Width) 
        {
            Pixels = Math.Clamp(1920.0 / settings.Width, 1, 3),
            // Haze is mostly near the ground, so a camera that looks down from high up looks through less of it.
            Sight = options.Render.VisibilityKm * 1000 * Math.Clamp((p[2] - (ground ?? 0)) / 1500, 1, 4),
        };
        scene.Select(view, _tiles, _skyline);
        if (loading is not null && loading.Update(p[0], p[1], scene.Wanted, scene.Missing, now))
        {
            renderer.DrawMessage(loading.Message, loading.Progress, settings);
            return true;
        }
        world.Entities(mountId, now, scene, _entities, _marked);
        rig.Drawn = (new(view, look.Right, look.Up, settings.Width, settings.Height), now);
        renderer.Draw(view, look.Right, look.Up, _tiles, _skyline, _entities, settings with { Sensor = rig.Sensor, Atmosphere = rig.Sky.At(frame.Origin, ground, now) });
        if (rig.Overlays.Shown.Length + _marked.Count == 0) return true;
        var paint = renderer.BeginOverlays(settings);
        var written = Overlays.ForCamera(paint, rig.Overlays, view, ground);
        if (rig.Overlays.Of(CameraOverlay.Hud) is { } hud)
        {
            var aboveSea = frame.Origin.Altitude - Geoid.Undulation(p[0], p[1]);
            Hud.Draw(paint, hud, HudReading.Of(rig.Speed.At(now, frame), aboveSea, p[4], p[5]), written.Y);
        }
        Vector2? corner = rig.Overlays.Of(CameraOverlay.Text) is { } style && rig.Info.Text is { } text ? Overlays.ForCameraText(paint, style, text) : null;
        foreach (var e in _marked) Overlays.ForEntity(paint, e, view, look.Right, look.Up, written, corner);
        paint.End();
        return true;
    }

    /// <summary>Changes a running stream to new video settings. Its viewers stay, and go on from the next key frame.</summary>
    void Follow(CameraStream s, MountInfo info, Renderer renderer)
    {
        var old = s.Info;
        s.Info = info;
        if ((old.Width, old.Height, old.FrameRate, old.BitrateKbps) == (info.Width, info.Height, info.FrameRate, info.BitrateKbps)) return;
        if (s.Encoder is { } encoder)
        {
            s.DroppedBefore += encoder.Dropped;
            s.Encoder = null;
            encoder.Dispose();
        }
        DeletePixelBuffers(s, renderer);
        s.NextFrame = 0;
        foreach (var viewer in s.Viewers.Keys) viewer.Changed();
        log.LogInformation("Stream {Mount} changed: {Width}x{Height} at {Rate} fps", info.Name, info.Width, info.Height, info.FrameRate);
    }

    void RenderStream(CameraStream s, Renderer renderer, SceneCache scene, long now)
    {
        s.View.Update(now);
        if (s.View.Mount(s.MountId) is { } rig) Follow(s, rig.Info, renderer);
        var rate = Math.Max(s.Info.FrameRate * _governor.Current.FrameRate, options.Video.Minimum.FrameRate);
        var period = (long)(Stopwatch.Frequency / rate);
        s.NextFrame = now - s.NextFrame > 3 * period ? now + period : s.NextFrame + period;
        var settings = Settings(s.Info);
        var timer = s.Timer ??= renderer.CreateTimer();
        while (timer.Take() is { } ms)
        {
            s.GpuMillisecondsThisSecond += ms;
            s.SlowestThisSecond = Math.Max(s.SlowestThisSecond, ms);
            s.MeasuredThisSecond++;
        }
        timer.Begin();
        if (!DrawCamera(s.View, s.MountId, settings, renderer, scene, now, s.Loading))
        {
            timer.End();
            s.WatchedAt = 0;   // the mount was deleted, so the stream ends
            return;
        }
        if (s.PixelBuffers[0] == 0)
            for (var i = 0; i < 2; i++) s.PixelBuffers[i] = renderer.CreatePixelBuffer(Renderer.VideoFrameSize(s.Info.Width, s.Info.Height));
        renderer.StartVideoRead(settings, s.PixelBuffers[s.Turn]);
        timer.End();
        s.Filled[s.Turn] = true;
        s.DrawnAt[s.Turn] = now;
        s.Turn ^= 1;
        if (EncoderFor(s, now) is { } encoder && s.Filled[s.Turn])
        {
            var frame = encoder.Rent();
            renderer.FinishVideoRead(s.PixelBuffers[s.Turn], frame.AsSpan(0, Renderer.VideoFrameSize(s.Info.Width, s.Info.Height)));
            encoder.Submit(frame, s.VideoTime(s.DrawnAt[s.Turn]));
            s.Count();
        }
        s.CpuSecondsThisSecond += Stopwatch.GetElapsedTime(now).TotalSeconds;
    }

    VideoEncoder? EncoderFor(CameraStream s, long now)
    {
        if (s.Encoder is { Running: true }) return s.Encoder;
        if (now < s.RetryEncoderAt) return null;
        if (s.Encoder is { } old)
        {
            log.LogWarning("The encoder of {Mount} stopped: {Reason}", s.Info.Name, old.LastError.Length > 0 ? old.LastError : "no reason given");
            s.DroppedBefore += old.Dropped;
            s.Encoder = null;
            old.Dispose();
            s.EncoderFailures = old.Written > 100 ? 0 : s.EncoderFailures + 1;
            if (s.EncoderFailures == 2) encoders.ReportFailure(old.Name);
            s.RetryEncoderAt = now + Stopwatch.Frequency * Math.Min(s.EncoderFailures, 10);
            return null;
        }
        if (!encoders.Choice.IsCompleted) return null;   // it is still trying them, on another thread
        try
        {
            return s.Encoder = new(options, encoders.Choice.GetAwaiter().GetResult(), s.Info.Width, s.Info.Height, s.Info.FrameRate, s.Info.BitrateKbps, s.Send, log);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log.LogError("No video: {Reason}", e.Message);
            encoders.TryAgain();
            s.RetryEncoderAt = now + Stopwatch.Frequency * 10;
            return null;
        }
    }

    void TakePictures(Renderer renderer, SceneCache scene, long now)
    {
        if (now < _nextSnapshot) return;   // while the scene loads, looking ten times a second is enough
        _nextSnapshot = now + Stopwatch.Frequency / 10;
        for (var i = _pictures.Count - 1; i >= 0; i--)
        {
            var r = _pictures[i];
            _drawnAt = now;
            try
            {
                var world = ViewOf(r.World);
                var info = r.World.Repo.QuerySingle(r.MountId)?.RefreshComponent<MountInfo>() ?? throw new WorldException(404, "The mount was removed.");
                var settings = new RenderSettings(info.Width, info.Height, 1, options.Render.MostSamples, options.Render.BestLighting, Level: options.Render.SimpleLevel);   // always at full quality
                if (!DrawCamera(world, r.MountId, settings, renderer, scene, now)) throw new WorldException(404, "The mount was removed.");
                if (scene.Pending > 0 && now < r.Deadline) continue;
                using var picture = renderer.ReadPicture(settings);
                using var jpeg = picture.Encode(SKEncodedImageFormat.Jpeg, 90);
                var bytes = jpeg.ToArray();
                foreach (var done in r.Waiting) done.TrySetResult(bytes);
            }
            catch (Exception e) { foreach (var done in r.Waiting) done.TrySetException(e); }
            _pictures.RemoveAt(i);
        }
    }

    void End(CameraStream s, Renderer renderer, string reason)
    {
        _streams.Remove(s.Path);
        foreach (var viewer in s.Viewers.Keys) viewer.Ended();
        Close(s, renderer);
        log.LogInformation("Stream {Mount} ended: {Reason}", s.Info.Name, reason);
    }

    static void Close(CameraStream s, Renderer renderer)
    {
        s.Meter?.Dispose();
        s.Encoder?.Dispose();
        s.Timer?.Dispose();
        DeletePixelBuffers(s, renderer);
    }

    static void DeletePixelBuffers(CameraStream s, Renderer renderer)
    {
        foreach (var b in s.PixelBuffers) if (b != 0) renderer.DeletePixelBuffer(b);
        Array.Clear(s.PixelBuffers);
        Array.Clear(s.Filled);
    }

    void EverySecond(Renderer renderer, SceneCache scene, double cpuLoad, double elapsed)
    {
        // Frames that the card finished in this second, whichever camera they are from.
        var gpuLoad = _streams.Values.Sum(s => s.GpuMillisecondsThisSecond) / 1000 / elapsed;
        var load = Math.Max(cpuLoad, gpuLoad);
        if (_governor.Report(load))
            log.LogInformation("Render load {Load:P0} (processor {Cpu:P0}, graphics card {Gpu:P0}): quality step {Step} ({Quality})", load, cpuLoad, gpuLoad, _governor.Step, _governor.Current);
        foreach (var s in _streams.Values.ToList())
        {
            s.FramesPerSecond = s.FramesThisSecond / elapsed;
            s.CpuMilliseconds = s.FramesThisSecond == 0 ? 0 : s.CpuSecondsThisSecond * 1000 / s.FramesThisSecond;
            s.GpuMilliseconds = s.MeasuredThisSecond == 0 ? 0 : s.GpuMillisecondsThisSecond / s.MeasuredThisSecond;
            s.SlowestGpuMilliseconds = s.SlowestThisSecond;
            s.FramesThisSecond = 0;
            s.CpuSecondsThisSecond = s.GpuMillisecondsThisSecond = s.SlowestThisSecond = 0;
            s.MeasuredThisSecond = 0;
            if (s.ViewerCount > 0)
            {
                s.WatchedAt = Stopwatch.GetTimestamp();
                s.View.World.Touch();
            }
            else if (Stopwatch.GetElapsedTime(s.WatchedAt).TotalSeconds > options.Video.IdleSeconds) End(s, renderer, "nobody is watching");
        }
        // Views of worlds that nobody watches would only collect changes for nothing.
        foreach (var (id, v) in _views.Where(p => _streams.Values.All(s => s.View != p.Value) && _pictures.All(r => r.World != p.Value.World) &&
                                                  Stopwatch.GetElapsedTime(p.Value.UpdatedAt).TotalSeconds > 30 && p.Value.UpdatedAt != 0).ToList())
        {
            _views.Remove(id);
            v.Dispose();
        }
        if (_streams.Count > 0) _drawnAt = Stopwatch.GetTimestamp();
        else if (scene.Count > 0 && Stopwatch.GetElapsedTime(_drawnAt).TotalSeconds > options.Render.KeepSceneSeconds)
        {
            // The next viewer waits for the map again, but until then the memory is free for other programs.
            scene.ReleaseAll(renderer.Release);
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            log.LogInformation("Nobody is watching, so the map was put away");
        }
        if (_pictures.Count == 0) renderer.TrimTargets(_streams.Values.Select(s => (s.Info.Width, s.Info.Height)).ToHashSet());
        var q = _governor.Current;
        _status = new()
        {
            RenderLoad = Math.Round(load, 3), CpuLoad = Math.Round(cpuLoad, 3), GpuLoad = Math.Round(gpuLoad, 3), AtLimit = _governor.AtLimit || _streams.Count >= options.Limits.MaxActiveStreams, QualityReduction = _governor.Step,
            Lighting = q.Lighting, RenderScale = q.Scale, Encoder = encoders.Name, Gpu = renderer.Gpu, Worlds = worlds.Count,
            ActiveStreams = _streams.Count, MaxActiveStreams = options.Limits.MaxActiveStreams, SceneTiles = scene.Count, PendingTiles = scene.Pending,
            SceneMemoryMb = Math.Round(scene.GpuBytes / 1048576.0, 1), ProcessMemoryMb = Math.Round(Environment.WorkingSet / 1048576.0, 1),
            Streams = [.. _streams.Values.Select(s => new StreamStatus
            {
                MountName = s.Info.Name, Viewers = s.ViewerCount, FramesPerSecond = Math.Round(s.FramesPerSecond, 1),
                TargetFramesPerSecond = s.Info.FrameRate * q.FrameRate, CpuMilliseconds = Math.Round(s.CpuMilliseconds, 2),
                GpuMilliseconds = Math.Round(s.GpuMilliseconds, 2), SlowestGpuMilliseconds = Math.Round(s.SlowestGpuMilliseconds, 2),
                DroppedFrames = s.DroppedBefore + (s.Encoder?.Dropped ?? 0),
            })],
        };
    }
}
