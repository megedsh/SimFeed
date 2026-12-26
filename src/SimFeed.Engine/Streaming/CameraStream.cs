using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using EcsSharp;
using EcsSharp.Collectors;
using NavigationToolkit.Interfaces;
using NavigationToolkit.Model;
using NavigationToolkit.Model.LocalTangentPlane;
using SimFeed.Contracts;
using SimFeed.Engine.Geo;
using SimFeed.Engine.Rendering;
using SimFeed.Engine.Scene;
using SimFeed.Engine.Worlds;

namespace SimFeed.Engine.Streaming;

/// <summary>The render thread's view of one world, kept up to date by an EcsSharp collector.</summary>
sealed class WorldView : IDisposable
{
    sealed class Item
    {
        public EntityInfo Info = null!;
        public Vector3 Size, Color;
        public Vector3 Secondary;
        public readonly Smoother Motion = Smoother.ForPose();
        public double[]? Drawn;
        public ILtpConversionContext Frame = null!;
        public Attitude Attitude;
        public LtpVelocity? Velocity;
        public EntityOverlays Overlays = null!;
        /// <summary>What the overlays say, ready to draw.</summary>
        public string[] Classification = [], Text = [];
    }

    public sealed class Rig
    {
        public readonly Smoother Motion = Smoother.ForPose(), Camera = Smoother.ForCamera();
        public MountInfo Info = null!;
        public CameraOverlays Overlays = null!;
        ILtpConversionContext? _frame;
        public CameraSensor Sensor;
        public readonly Sky Sky = new();
        public readonly Speedometer Speed = new();
        /// <summary>The entity that the camera keeps in the middle.</summary>
        public string? Tracked;
        public readonly Steering Steering = new();
        /// <summary>The azimuth and elevation that the camera holds, gliding to a new one.</summary>
        public Smoother? Held;
        /// <summary>The ground below the tracked entity, as this camera drew it last.</summary>
        public double? TargetGround;
        /// <summary>What the last picture showed, and when.</summary>
        public (Overlays.Lens Lens, long At)? Drawn;

        /// <summary>The mount's conversion context. Its matrices are only made again when the mount moves.</summary>
        public ILtpConversionContext FrameAt(double latitude, double longitude, double altitude) =>
            _frame is { } f && f.Origin.Equals(new LlaPosition(latitude, longitude, altitude)) ? f : _frame = LocalFrames.At(latitude, longitude, altitude);
    }

    readonly IEcsChangeSubscription _changes;
    readonly Dictionary<string, Item> _entities = [];
    readonly Dictionary<string, Rig> _rigs = [];

    public WorldSession World { get; }
    public long UpdatedAt { get; private set; }

    public WorldView(WorldSession world)
    {
        World = world;
        _changes = world.Collect(typeof(EntityInfo), typeof(MountInfo), typeof(Pose), typeof(CameraPointing), typeof(Weather), typeof(Worlds.Motion), typeof(EntityOverlays), typeof(CameraOverlays));   // subscribe first, so that nothing is missed
        var now = Stopwatch.GetTimestamp();
        foreach (var e in world.Repo.QueryByTags(WorldSession.EntityTag, WorldSession.MountTag)) Take(e, now);
    }

    public void Update(long now)
    {
        if (UpdatedAt == now) return;
        UpdatedAt = now;
        World.BetweenSteps(() => TakeChanges(now));
    }

    void TakeChanges(long now)
    {
        var report = _changes.Pop();
        // Deleted ones first, because one that was added again under the same id is in both lists.
        foreach (var d in report.Deleted)
        {
            _entities.Remove(d.Entity.Id);
            _rigs.Remove(d.Entity.Id);
        }
        foreach (var u in report.Updated) Take(u.Entity, now);
    }

    void Take(IEntity e, long now)
    {
        // Each component is read once, and a missing one means that it was deleted just now.
        if (e.RefreshComponent<Pose>() is not { } pose) return;
        if (e.HasTag(WorldSession.MountTag))
        {
            if (e.RefreshComponent<CameraPointing>() is not { } pointing || e.RefreshComponent<CameraOverlays>() is not { } shown ||
                e.RefreshComponent<Weather>() is not { } weather || e.RefreshComponent<MountInfo>() is not { } mount) return;
            if (!_rigs.TryGetValue(e.Id, out var rig)) _rigs[e.Id] = rig = new();
            rig.Motion.Push(Smoother.Values(pose), now);
            rig.Sensor = pointing.Sensor;
            if (rig.Tracked != pointing.Tracked) (rig.Tracked, rig.TargetGround) = (pointing.Tracked, null);
            rig.Sky.Set(weather, now);
            if (pointing.Held is not { } held) rig.Held = null;
            else
            {
                // It starts from where the camera looks now.
                if (rig.Held is null && rig.Drawn is not null)
                {
                    var p = rig.Motion.At(now);
                    var c = rig.Camera.At(now);
                    var (azimuth, elevation) = Attitude.From(new(p[3], p[4], p[5])).PanTilt(c[0], c[1]).AzimuthElevation();
                    (rig.Held = Smoother.ForDirection()).Push([azimuth, elevation], now);
                }
                (rig.Held ??= Smoother.ForDirection()).Push([held.Azimuth, held.Elevation], now);
            }
            rig.Camera.Push(Smoother.Values(pointing), now);
            rig.Overlays = shown;
            rig.Info = mount;
            return;
        }
        if (e.RefreshComponent<EntityInfo>() is not { } info || e.RefreshComponent<EntityOverlays>() is not { } overlays) return;
        if (!_entities.TryGetValue(e.Id, out var item)) _entities[e.Id] = item = new();
        item.Velocity = e.RefreshComponent<Worlds.Motion>()?.Velocity;
        item.Overlays = overlays;
        if (!ReferenceEquals(item.Info, info))
            (item.Classification, item.Text) = (Overlays.Lines(Overlays.Classification(info)), Overlays.Lines(info.Text));
        item.Info = info;
        item.Size = new((float)item.Info.Length, (float)item.Info.Width, (float)item.Info.Height);
        item.Color = Renderer.ParseColor(item.Info.Color);
        item.Secondary = Renderer.ParseColor(item.Info.SecondaryColor ?? item.Info.Color);
        item.Motion.Push(Smoother.Values(pose), now);
    }

    public Rig? Mount(string id) => _rigs.GetValueOrDefault(id);
    /// <summary>Where an entity is at a time, as its telemetry says and not on the ground.</summary>
    internal double Altitude(string entityId, long at) => _entities[entityId].Motion.At(at)[2];

    /// <summary>
    /// Turns a camera to the entity that it tracks, to where this frame shows both of them, and tells the world, which
    /// tells the clients. When the entity is gone, the camera stays as it is.
    /// </summary>
    public void Aim(string mountId, Rig rig, ILtpConversionContext frame, Attitude mount, long now, SceneCache scene)
    {
        if (rig.Tracked is not { } id)
        {
            rig.Steering.Rest(now);
            // A held direction is worked out from the orientation that this frame draws, so the picture stands still.
            if (rig.Held is not { } held) return;
            var direction = held.At(now);
            var (pan, tilt) = mount.PanTiltToward(direction[0], direction[1]);
            (pan, tilt) = WorldSession.Within(rig.Info, pan, tilt, rig.Camera.At(now)[0]);
            rig.Camera.Hold(0, pan);
            rig.Camera.Hold(1, tilt);
        }
        else if (_entities.TryGetValue(id, out var item))
        {
            var p = item.Motion.At(now);
            // Snapshots can be far apart, and then the entity is somewhere else by now.
            if (rig.Drawn is not { } drawn || Stopwatch.GetElapsedTime(drawn.At, now).TotalSeconds > Steering.LongestGap) rig.TargetGround = null;
            Place(item, p, rig.TargetGround ?? scene.GroundAltitude(p[0], p[1], RiderOf(item, p)));
            if (mount.PanTiltTo(item.Frame.MiddleIn(frame, item.Attitude, item.Size.Z)) is not { } aim) return;
            var (pan, tilt) = rig.Steering.Next(id, aim, rig.Camera.At(now), rig.Info, now);
            rig.Camera.Hold(0, pan);
            rig.Camera.Hold(1, tilt);
            World.Aim(mountId, id, pan, tilt, now);
        }
    }

    public static WorldException NoPicture() => new(409, "Nobody watches this camera, so there is no picture to find an entity in.");

    /// <summary>The entity at a place in the last picture of a camera, from 0, 0 to 1, 1. The video is a little late, so close to it is enough.</summary>
    public string EntityAt(string mountId, double x, double y)
    {
        if (Mount(mountId)?.Drawn is not { } drawn || Stopwatch.GetElapsedTime(drawn.At).TotalSeconds > 2) throw NoPicture();
        var lens = drawn.Lens;
        var at = new Vector2((float)x * lens.Width, (float)y * lens.Height);
        (string Id, float Outside, float Off)? best = null;
        foreach (var (id, item) in _entities)
        {
            if (item.Drawn is null) continue;
            var model = Matrix4x4.CreateScale(item.Size) * item.Attitude.ToMatrix() * item.Frame.MatrixTo(lens.View.Camera);
            if (!lens.Frame(item.Info.Model, model, out var center, out var min, out var max)) continue;
            float outside = (at - Vector2.Clamp(at, min, max)).Length(), off = (at - center).Length();
            if (outside <= lens.Width * 0.03f && (best is not { } b || (outside, off).CompareTo((b.Outside, b.Off)) < 0)) best = (id, outside, off);
        }
        return best?.Id ?? throw new WorldException(404, "There is no entity at this place in the picture.");
    }

    /// <summary>What sticks to the ground also drives over bridges. Ships stay on the water below.</summary>
    static Rider? RiderOf(Item item, double[] p) =>
        item.Info.StickToGround && item.Info.Model is not (EntityModel.Ship or EntityModel.Boat) ? new(p[3], p[2]) : null;

    static void Place(Item item, double[] p, double? ground)
    {
        // Never below the ground, whatever the elevation data and the telemetry disagree about.
        var altitude = ground is { } g ? item.Info.StickToGround ? g : Math.Max(p[2], g) : p[2];
        if (ReferenceEquals(item.Drawn, p) && Math.Abs(item.Frame.Origin.Altitude - altitude) <= 0.01) return;
        item.Drawn = p;
        item.Frame = LocalFrames.At(p[0], p[1], altitude);
        item.Attitude = Attitude.From(new(p[3], p[4], p[5]));
    }

    /// <summary>What a camera sees of the entities, and which of them have something to show in its video.</summary>
    public void Entities(string mountId, long now, SceneCache scene, List<EntityInstance> result, List<MarkedEntity> marked)
    {
        result.Clear();
        marked.Clear();
        var rig = Mount(mountId);
        foreach (var (id, item) in _entities)
        {
            var p = item.Motion.At(now);
            // The ground as this camera sees it, which far away is not the finest one there is.
            var rider = RiderOf(item, p);
            var ground = scene.DrawnGround(p[0], p[1], rider) ?? scene.GroundAltitude(p[0], p[1], rider);
            Place(item, p, ground);
            if (rig is not null && id == rig.Tracked) rig.TargetGround = ground;
            result.Add(new(item.Info.Model, item.Frame, item.Attitude, item.Size, item.Color, item.Info.SecondaryColor is not null, item.Secondary));
            if (item.Overlays.Any(mountId)) marked.Add(new(id, item.Info, item.Frame, item.Attitude, item.Size, item.Velocity, item.Overlays, mountId, item.Classification, item.Text));
        }
    }

    public void Dispose() => _changes.Dispose();
}

/// <summary>The video of one camera, from the first viewer to the last.</summary>
sealed class CameraStream(WorldView view, string mountId, MountInfo info, LoadingOptions loading)
{
    public WorldView View { get; } = view;
    public string MountId { get; } = mountId;
    /// <summary>What the stream runs with. The render thread changes it.</summary>
    public MountInfo Info { get; set; } = info;
    public string Path { get; } = PathOf(view.World.Id, mountId);
    public static string PathOf(string worldId, string mountId) => $"{worldId}/{mountId}";

    public readonly LoadingScreen Loading = new(loading);
    readonly long _startedAt = Stopwatch.GetTimestamp();
    /// <summary>The time in the video, in RTP units. It goes on when the encoder is replaced.</summary>
    public uint VideoTime(long at) => unchecked((uint)(long)(Stopwatch.GetElapsedTime(_startedAt, at).TotalSeconds * 90000));

    public readonly ConcurrentDictionary<IVideoViewer, bool> Viewers = new();
    public int ViewerCount => Viewers.Keys.Sum(v => v.Count);

    public void Send(EncodedFrame frame)
    {
        foreach (var viewer in Viewers.Keys) viewer.Send(frame);
    }

    public IDisposable? Meter;
    long _frames;
    /// <summary>All frames that went to the encoder, and all that it could not take. For the throughput log, on its own thread.</summary>
    public (long, long) Totals => (Interlocked.Read(ref _frames), Interlocked.Read(ref DroppedBefore) + (Encoder?.Dropped ?? 0));
    public void Count() { Interlocked.Increment(ref _frames); FramesThisSecond++; }

    public volatile VideoEncoder? Encoder;
    public long RetryEncoderAt;
    public int EncoderFailures;

    // Two buffers take turns: the GPU fills one while the other is read. That costs one frame of delay and saves waiting.
    public readonly uint[] PixelBuffers = new uint[2];
    public readonly bool[] Filled = new bool[2];
    public readonly long[] DrawnAt = new long[2];
    public int Turn;

    public long NextFrame;
    public long WatchedAt = Stopwatch.GetTimestamp();
    public long DroppedBefore;
    public int FramesThisSecond;
    public double CpuSecondsThisSecond, GpuMillisecondsThisSecond, SlowestThisSecond;
    public int MeasuredThisSecond;
    public GpuTimer? Timer;
    public double FramesPerSecond, CpuMilliseconds, GpuMilliseconds, SlowestGpuMilliseconds;
}
