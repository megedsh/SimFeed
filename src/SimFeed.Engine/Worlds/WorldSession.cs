using System.Runtime.ExceptionServices;
using System.Diagnostics;
using System.Text.RegularExpressions;
using EcsSharp;
using EcsSharp.Collectors;
using EcsSharp.Events.EventArgs;
using NavigationToolkit.Model.LocalTangentPlane;
using NavigationToolkit.Utils;
using SimFeed.Contracts;
using SimFeed.Engine.Geo;
using Entity = SimFeed.Contracts.Entity;

namespace SimFeed.Engine.Worlds;

/// <summary>A request that cannot be carried out. The status is the matching HTTP status code.</summary>
public sealed class WorldException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// One isolated world. Its entities and mounts live in their own EcsSharp repository, so nothing can leak into
/// another user's world.
/// </summary>
public sealed partial class WorldSession : IDisposable
{
    public const string EntityTag = "entity", MountTag = "mount";
    static readonly TimeSpan PtzTimeout = TimeSpan.FromSeconds(1);

    readonly EngineOptions _options;
    readonly object _createLock = new(), _stepLock = new();

    public string Id { get; }
    public string Name { get; }
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
    public IEcsRepo Repo { get; } = new DefaultEcsRepoFactory().Create();
    public event Action<EventMessage>? Changed;

    long _usedAt = Stopwatch.GetTimestamp();
    public TimeSpan Idle => Stopwatch.GetElapsedTime(Volatile.Read(ref _usedAt));
    /// <summary>Someone uses this world, so it is kept.</summary>
    public void Touch() => Volatile.Write(ref _usedAt, Stopwatch.GetTimestamp());

    public WorldSession(string id, string name, EngineOptions options)
    {
        (Id, Name, _options) = (id, name, options);
        Repo.Events.TaggedEntitiesCreated[EntityTag] += (Action<EntitiesCreatedEventArgs>)(a => { foreach (EntityCreatedEventArgs e in a) Raise(WorldChange.EntityAdded, e.Entity.Id); });
        Repo.Events.TaggedEntitiesDeleted[EntityTag] += (Action<EntitiesDeletedEventArgs>)(a => { foreach (EntityDeletedEventArgs e in a) Raise(WorldChange.EntityRemoved, e.Entity.Id); });
        Repo.Events.TaggedEntitiesCreated[MountTag] += (Action<EntitiesCreatedEventArgs>)(a => { foreach (EntityCreatedEventArgs e in a) Raise(WorldChange.MountAdded, e.Entity.Id); });
        Repo.Events.TaggedEntitiesDeleted[MountTag] += (Action<EntitiesDeletedEventArgs>)(a => { foreach (EntityDeletedEventArgs e in a) Raise(WorldChange.MountRemoved, e.Entity.Id); });
    }

    void Raise(WorldChange change, string id) => Changed?.Invoke(new() { Change = change, Id = id });

    /// <summary>A collector: gathers the latest value of each changed component until it is emptied with Pop.</summary>
    public IEcsChangeSubscription Collect(params Type[] components) => Repo.Changes.Subscribe(components);

    // ---- entities

    public Entity AddEntity(CreateEntityRequest r)
    {
        var size = r.Size ?? UsualSize.Of(r.Model);
        var info = Check(new EntityInfo(r.Name ?? r.Model.ToString(), r.Model, size.Length, size.Width, size.Height, NullIfEmpty(r.Color) ?? DefaultColor(r.Model), r.StickToGround, NullIfEmpty(r.SecondaryColor),
            NullIfEmpty(r.Classification), NullIfEmpty(r.Text)));
        return ToEntity(Add(r.Id, EntityTag, _options.Limits.MaxEntitiesPerWorld, info, ToPose(r.Coordinates, r.Orientation ?? Along(r.VelocityEnu)),
            new Motion(ToVelocity(r.VelocityEnu)), new EntityOverlays([])));
    }

    public Entity UpdateEntity(string id, UpdateEntityRequest r)
    {
        var e = Find(id, EntityTag);
        var old = Read<EntityInfo>(e);
        // The usual size belongs to the model, so a new model without a size gets its own.
        var size = r.Size ?? (r.Model is { } m && m != old.Model ? UsualSize.Of(m) : new() { Length = old.Length, Width = old.Width, Height = old.Height });
        var model = r.Model ?? old.Model;
        // So does the usual color. A color that somebody chose stays.
        var color = NullIfEmpty(r.Color) ?? (r.Color is null && old.Color != DefaultColor(old.Model) ? old.Color : DefaultColor(model));
        var info = Check(new EntityInfo(r.Name ?? old.Name, model, size.Length, size.Width, size.Height, color, r.StickToGround ?? old.StickToGround,
            r.SecondaryColor is null ? old.SecondaryColor : NullIfEmpty(r.SecondaryColor),
            r.Classification is null ? old.Classification : NullIfEmpty(r.Classification), r.Text is null ? old.Text : NullIfEmpty(r.Text)));
        Move(e, r.Coordinates, r.Orientation, r.VelocityEnu);
        e.SetWhenNotEqual(info);
        return ToEntity(e);
    }

    public Entity GetEntity(string id) => ToEntity(Find(id, EntityTag));
    public Entity[] GetEntities() => [.. Present(Repo.QueryByTags(EntityTag), ToEntity)];

    /// <summary>Cameras that track it stop, so that a new one with the same id is not tracked by surprise.</summary>
    public void RemoveEntity(string id) => InOneStep(() =>
    {
        Repo.Delete(Find(id, EntityTag));
        foreach (var e in Repo.QueryByTags(MountTag)) e.SetWhenNotEqual<CameraPointing>(c => c?.Tracked == id ? c with { Tracked = null } : c!);
        return true;
    });

    /// <summary>Adding one again changes how it looks.</summary>
    public Entity AddOverlay(string id, EntityOverlay overlay, OverlayLook? look = null, string? mountId = null)
    {
        var style = CheckLook(look);
        return mountId is null ? Add() : InOneStep(() =>
        {
            Find(mountId, MountTag);   // in the same step, or an entry could outlive its camera
            return Add();
        });

        Entity Add() => ChangeOverlays(id, old => [.. old.Where(o => (o.Overlay, o.MountId) != (overlay, mountId)), (overlay, mountId, style)]);
    }

    /// <summary>With a mount, removes the entry of that camera only. Without one, removes the entry for all cameras only.</summary>
    public Entity RemoveOverlay(string id, EntityOverlay overlay, string? mountId = null) => ChangeOverlays(id, old => [.. old.Where(o => (o.Overlay, o.MountId) != (overlay, mountId))]);

    Entity ChangeOverlays(string id, Func<(EntityOverlay Overlay, string? MountId, OverlayStyle)[], (EntityOverlay, string?, OverlayStyle)[]> change)
    {
        var e = Find(id, EntityTag);
        e.UpdateComponent<EntityOverlays>(o => new(change((o ?? throw Gone(e)).Shown)));
        return ToEntity(e);
    }

    // ---- mounts and cameras

    public Mount AddMount(CreateMountRequest r)
    {
        var video = ChooseVideo(r.Video, r.Quality) ?? CheckVideo(_options.Video.Default);
        var camera = r.Camera ?? new();
        var w = camera.Weather ?? new();
        var weather = Change(new(0, null, 0, 0, 1, _options.Render.SunAzimuth, _options.Render.SunElevation, 1), new()
        {
            CloudCover = w.CloudCover, CloudAltitude = w.CloudAltitude, CloudSpeed = w.CloudSpeed, CloudHeading = w.CloudHeading,
            Sunlight = w.Sunlight, SunAzimuth = w.SunAzimuth, SunElevation = w.SunElevation, Shadows = w.Shadows,
        });
        var limits = _options.Limits;
        double min = r.MinFieldOfView ?? limits.MinFieldOfView, max = r.MaxFieldOfView ?? limits.MaxFieldOfView;
        if (!(min >= limits.MinFieldOfView && max <= limits.MaxFieldOfView && min <= max))   // also catches values that are not numbers
            throw new WorldException(400, FormattableString.Invariant($"MinFieldOfView must not be above MaxFieldOfView, and both must be between {limits.MinFieldOfView} and {limits.MaxFieldOfView}."));
        double left = r.MinPan ?? -180, right = r.MaxPan ?? 180, low = r.MinTilt ?? limits.MinTilt, high = r.MaxTilt ?? limits.MaxTilt;
        if (!(left >= -180 && right <= 180 && left <= right)) throw new WorldException(400, "MinPan must not be above MaxPan, and both must be between -180 and 180.");
        if (!(low >= limits.MinTilt && high <= limits.MaxTilt && low <= high))
            throw new WorldException(400, FormattableString.Invariant($"MinTilt must not be above MaxTilt, and both must be between {limits.MinTilt} and {limits.MaxTilt}."));
        var info = new MountInfo(r.Name ?? "Camera", video.Width, video.Height, video.FrameRate, video.BitrateKbps, min, max, left, right, low, high, CheckText(r.Text));
        var pose = ToPose(r.Coordinates, r.Orientation);
        CheckNumbers(camera.Azimuth ?? 0, camera.Elevation ?? 0);
        var pointing = Limit(info, new(camera.Pan, camera.Tilt, camera.FieldOfView, Check(camera.Sensor)));
        var aimed = (camera.Azimuth ?? camera.Elevation) is not null;
        pointing = Turn(pointing, info, pose, new(null, null, camera.Azimuth, camera.Elevation, aimed || camera.Hold == true ? camera.Hold : null), telemetry: false);
        return ToMount(Add(r.Id, MountTag, _options.Limits.MaxMountsPerWorld, info, pose, pointing, weather, new CameraOverlays([])));
    }

    public Mount UpdateMount(string id, UpdateMountRequest r)
    {
        var e = Find(id, MountTag);
        var info = Read<MountInfo>(e);
        var text = CheckText(r.Text);   // refused before anything else changes
        if (ChooseVideo(r.Video, r.Quality) is { } v)
            info = info with { Width = v.Width, Height = v.Height, FrameRate = v.FrameRate, BitrateKbps = v.BitrateKbps };
        if (r.Coordinates is not null || r.Orientation is not null) InOneStep(() => { MoveMount(e, r.Coordinates, r.Orientation); return true; });
        e.SetWhenNotEqual(info with { Name = r.Name ?? info.Name, Text = r.Text is null ? info.Text : text });
        return ToMount(e);
    }

    public Mount UpdateCamera(string id, UpdateCameraRequest r)
    {
        var e = Find(id, MountTag);
        if (r.Weather is { } w) Change(Read<Weather>(e), w);   // refused before anything else changes
        if ((r.Pan ?? r.Tilt) is not null && (r.Azimuth ?? r.Elevation) is not null)
            throw new WorldException(400, "Send pan and tilt, or azimuth and elevation, not both.");
        InOneStep(() => { Point(e, new(r.Pan, r.Tilt, r.Azimuth, r.Elevation, r.Hold), r.FieldOfView, r.Sensor); return true; });
        if (r.Weather is { } change) e.UpdateComponent<Weather>(old => old is null ? throw Gone(e) : Change(old, change));
        return ToMount(e);
    }

    // ---- tracking

    /// <summary>Keeps an entity in the middle of the camera's picture, until something turns the camera or the entity is removed.</summary>
    public Mount Track(string mountId, string entityId) => InOneStep(() =>
    {
        var e = Find(mountId, MountTag);
        Find(entityId, EntityTag);   // in the same step, or a camera could track something that was removed
        e.SetWhenNotEqual<CameraPointing>(c => c with { Tracked = entityId, Held = null });
        e.SetWhenNotEqual(new Aimed(Stopwatch.GetTimestamp()));   // the video, if there is one, gets the first word
        return ToMount(e);
    });

    public Mount StopTracking(string mountId)
    {
        var e = Find(mountId, MountTag);
        e.SetWhenNotEqual<CameraPointing>(c => c with { Tracked = null });
        return ToMount(e);
    }

    /// <summary>From the render thread: where the camera pointed in a frame. Ignored when it no longer tracks this entity.</summary>
    internal void Aim(string mountId, string entityId, double pan, double tilt, long drawnAt)
    {
        if (Repo.QuerySingle(mountId) is not { } e) return;
        Aim(e, entityId, pan, tilt);
        e.SetWhenNotEqual<Aimed>(a => a is null ? a! : new(drawnAt));
    }

    static void Aim(IEntity mount, string entityId, double pan, double tilt) =>
        mount.SetWhenNotEqual<CameraPointing>(c => c?.Tracked == entityId ? c with { Pan = pan, Tilt = tilt } : c!);

    /// <summary>Aims a camera whose video nobody watches, so that its feedback goes on.</summary>
    void AimUnwatched(IEntity e)
    {
        if (Stopwatch.GetElapsedTime(Read<Aimed>(e).DrawnAt).TotalSeconds < 0.5) return;
        if (Read<CameraPointing>(e).Tracked is not { } id || Repo.QuerySingle(id) is not { } target) return;
        Pose from = Read<Pose>(e), to = Read<Pose>(target);
        var place = LocalFrames.At(to.Latitude, to.Longitude, to.Altitude)
            .MiddleIn(LocalFrames.At(from.Latitude, from.Longitude, from.Altitude), Attitude.From(new(to.Heading, to.Pitch, to.Roll)), Read<EntityInfo>(target).Height);
        if (Attitude.From(new(from.Heading, from.Pitch, from.Roll)).PanTiltTo(place) is not { } aim) return;
        var (pan, tilt) = Within(Read<MountInfo>(e), aim.Pan, aim.Tilt, Read<CameraPointing>(e).Pan);
        Aim(e, id, pan, tilt);
    }

    public Mount GetMount(string id) => ToMount(Find(id, MountTag));
    public Mount[] GetMounts() => [.. Present(Repo.QueryByTags(MountTag), ToMount)];

    /// <summary>Also removes what entities show for this camera only, so that a new one with the same id starts clean.</summary>
    public void RemoveMount(string id) => InOneStep(() =>
    {
        Repo.Delete(Find(id, MountTag));
        foreach (var e in Repo.QueryByTags(EntityTag))
            if (Array.Exists(Read<EntityOverlays>(e).Shown, s => s.MountId == id))
                e.UpdateComponent<EntityOverlays>(o => new([.. o.Shown.Where(s => s.MountId != id)]));
        return true;
    });

    /// <summary>Adding one again changes how it looks.</summary>
    public Mount AddOverlay(string mountId, CameraOverlay overlay, OverlayLook? look = null)
    {
        var style = CheckLook(look);
        return ChangeOverlays(mountId, old => [.. old.Where(o => o.Overlay != overlay), (overlay, style)]);
    }

    public Mount RemoveOverlay(string mountId, CameraOverlay overlay) => ChangeOverlays(mountId, old => [.. old.Where(o => o.Overlay != overlay)]);

    Mount ChangeOverlays(string id, Func<(CameraOverlay Overlay, OverlayStyle)[], (CameraOverlay, OverlayStyle)[]> change)
    {
        var e = Find(id, MountTag);
        e.UpdateComponent<CameraOverlays>(o => new(change((o ?? throw Gone(e)).Shown)));
        return ToMount(e);
    }

    // ---- live updates

    /// <summary>Applies everything in one step. Returns what could not be used.</summary>
    public List<string> Apply(TelemetryMessage message)
    {
        var errors = new List<string>();
        return InOneStep(() =>
        {
            foreach (var t in message.Entities ?? []) Try(() => Move(Find(t.Id, EntityTag), t.Coordinates, t.Orientation, t.VelocityEnu));
            foreach (var t in message.Mounts ?? []) Try(() => MoveMount(Find(t.Id, MountTag), t.Coordinates, t.Orientation));
            foreach (var t in message.Cameras ?? []) Try(() => Point(Find(t.MountId, MountTag), new(t.Pan, t.Tilt, t.Azimuth, t.Elevation, t.Hold), t.FieldOfView, telemetry: true));
            return errors;
        });

        void Try(Action action)
        {
            try { action(); }
            catch (WorldException e) { errors.Add(e.Message); }
        }
    }

    public void Apply(PtzMessage m)
    {
        CheckNumbers(m.PanRate, m.TiltRate, m.ZoomRate);
        var e = Find(m.MountId, MountTag);
        if (m.PanRate != 0 || m.TiltRate != 0) e.SetWhenNotEqual<CameraPointing>(c => c is null ? c! : c with { Tracked = null, Held = null });
        e.SetComponent(new PtzMotion(
            Math.Clamp(m.PanRate, -360, 360), Math.Clamp(m.TiltRate, -360, 360), Math.Clamp(m.ZoomRate, -5, 5), DateTime.UtcNow + PtzTimeout));
    }

    /// <summary>Moves cameras that have a steady movement or track something. Called many times per second.</summary>
    public void Tick(double seconds)
    {
        foreach (var e in Repo.Query<Aimed>())
        {
            try { AimUnwatched(e); }
            catch (WorldException) { }   // deleted just now
        }
        foreach (var e in Repo.Query<PtzMotion>())
        {
            try
            {
                var ptz = Read<PtzMotion>(e);
                if (ptz.Until < DateTime.UtcNow || ptz is { PanRate: 0, TiltRate: 0, ZoomRate: 0 })
                {
                    e.RemoveComponent<PtzMotion>();
                    continue;
                }
                var info = Read<MountInfo>(e);
                e.UpdateComponent<CameraPointing>(c =>
                {
                    if (c is null) throw Gone(e);
                    var turn = c.Tracked is null && c.Held is null ? seconds : 0;   // tracking or holding that started after the message wins
                    return Limit(info, c with { Pan = c.Pan + ptz.PanRate * turn, Tilt = c.Tilt + ptz.TiltRate * turn, FieldOfView = c.FieldOfView * Math.Pow(2, -ptz.ZoomRate * seconds) });
                });
            }
            catch (WorldException) { }   // deleted just now
        }
    }

    // ---- helpers

    /// <summary>
    /// Other requests and the render thread see all of the changes or none. An error may only leave after the batch:
    /// one that is thrown through it would open the repository halfway and stop its events.
    /// </summary>
    T InOneStep<T>(Func<T> work)
    {
        T result = default!;
        ExceptionDispatchInfo? error = null;
        // The repository tells its collectors about a batch one component at a time, after the batch.
        lock (_stepLock)
            Repo.BatchUpdate(_ =>
            {
                try { result = work(); }
                catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
            });
        error?.Throw();
        return result;
    }

    /// <summary>
    /// Empties a collector and reads what changed while no step is half reported. Otherwise a drone could be in one video
    /// frame and the camera that flies with it, from the same message, only in the next.
    /// </summary>
    internal void BetweenSteps(Action read)
    {
        lock (_stepLock) read();
    }

    IEntity Add(string? id, string tag, int limit, params object[] components)
    {
        if (id is not null && !IdPattern().IsMatch(id))
            throw new WorldException(400, "An id can have up to 64 letters, digits, dashes and underscores.");
        lock (_createLock)
        {
            if (Repo.QueryByTags(tag).Count >= limit) throw new WorldException(409, $"This world already has {limit} of these, which is the configured limit.");
            id ??= Guid.NewGuid().ToString("N")[..12];
            if (Repo.QuerySingle(id) is not null) throw new WorldException(409, $"The id '{id}' is already in use in this world.");
            return Repo.Create(components, [tag], id);
        }
    }

    IEntity Find(string? id, string tag) =>
        !string.IsNullOrWhiteSpace(id) && Repo.QuerySingle(id) is { } e && e.HasTag(tag) ? e : throw new WorldException(404, $"There is no {tag} '{id}' in this world.");

    // Another request can delete an entity at any moment, also between two reads of it.

    static WorldException Gone(IEntity e) => new(404, $"'{e.Id}' was removed.");
    static T Read<T>(IEntity e) where T : class => e.RefreshComponent<T>() ?? throw Gone(e);

    static IEnumerable<T> Present<T>(IEnumerable<IEntity> entities, Func<IEntity, T> read) where T : class
    {
        foreach (var e in entities)
        {
            T item;
            try { item = read(e); }
            catch (WorldException) { continue; }
            yield return item;
        }
    }

    static void Move(IEntity e, GeoPosition? coordinates, Orientation? orientation, EnuVector? velocity)
    {
        var motion = velocity is null ? null : new Motion(ToVelocity(velocity));
        orientation ??= Along(velocity, Read<Pose>(e).Roll);
        if (coordinates is not null || orientation is not null) SetPose(e, coordinates, orientation);
        if (motion is not null) e.SetWhenNotEqual(motion);
    }

    static LtpVelocity? ToVelocity(EnuVector? v)
    {
        if (v is null) return null;
        CheckNumbers(v.East, v.North, v.Up);
        if (new[] { v.East, v.North, v.Up }.Any(x => Math.Abs(x) > 10000)) throw new WorldException(400, "Velocities must be below 10,000 metres per second.");
        return LtpVelocity.FromEnu(v.East, v.North, v.Up);
    }

    /// <summary>The attitude that points along a velocity. Null when it is too slow to have a direction.</summary>
    static Orientation? Along(EnuVector? velocity, double roll = 0)
    {
        if (ToVelocity(velocity) is not { } v || Math.Sqrt(v.East * v.East + v.North * v.North) < 0.3) return null;
        var direction = LocalFrames.Converter.LtpToSpherical(LtpPosition.FromEnu(v.East, v.North, v.Up));
        return new(AngleUtils.Normalize(direction.Azimuth), direction.Elevation, roll);
    }

    static void SetPose(IEntity e, GeoPosition? position, Orientation? orientation)
    {
        if (position is not null) CheckPosition(position);
        if (orientation is not null) CheckNumbers(orientation.Heading, orientation.Pitch, orientation.Roll);
        e.UpdateComponent<Pose>(old => old is null ? throw Gone(e) : new(
            position?.Latitude ?? old.Latitude, position?.Longitude ?? old.Longitude, position?.Altitude ?? old.Altitude,
            orientation?.Heading ?? old.Heading, orientation?.Pitch ?? old.Pitch, orientation?.Roll ?? old.Roll));
    }

    static CameraSensor Check(CameraSensor sensor) =>
        Enum.IsDefined(sensor) ? sensor : throw new WorldException(400, "Unknown camera sensor.");

    /// <summary>Where a request wants a camera to look. Everything that is left out stays.</summary>
    readonly record struct Turning(double? Pan, double? Tilt, double? Azimuth, double? Elevation, bool? Hold);

    /// <summary>A held azimuth and elevation need a new pan and tilt whenever the mount turns.</summary>
    static void MoveMount(IEntity e, GeoPosition? position, Orientation? orientation)
    {
        SetPose(e, position, orientation);
        if (orientation is null) return;
        var (info, pose) = (Read<MountInfo>(e), Read<Pose>(e));
        e.SetWhenNotEqual<CameraPointing>(c => c?.Held is { } held ? Keep(c, info, pose, held) : c!);
    }

    static Attitude AttitudeOf(Pose p) => Attitude.From(new(p.Heading, p.Pitch, p.Roll));

    static CameraPointing Keep(CameraPointing c, MountInfo info, Pose pose, (double Azimuth, double Elevation) held)
    {
        var (pan, tilt) = AttitudeOf(pose).PanTiltToward(held.Azimuth, held.Elevation);
        (pan, tilt) = Within(info, pan, tilt, c.Pan);
        return c with { Pan = pan, Tilt = tilt, Held = held };
    }

    static void Point(IEntity e, Turning turning, double? fieldOfView, CameraSensor? sensor = null, bool telemetry = false)
    {
        CheckNumbers(turning.Pan ?? 0, turning.Tilt ?? 0, turning.Azimuth ?? 0, turning.Elevation ?? 0, fieldOfView ?? 0);
        var (info, pose) = (Read<MountInfo>(e), Read<Pose>(e));
        if (sensor is { } s) Check(s);
        e.UpdateComponent<CameraPointing>(c =>
        {
            if (c is null) throw Gone(e);
            var zoomed = c with { FieldOfView = Math.Clamp(fieldOfView ?? c.FieldOfView, info.MinFieldOfView, info.MaxFieldOfView), Sensor = sensor ?? c.Sensor };
            return Turn(zoomed, info, pose, turning, telemetry);
        });
    }

    /// <summary>
    /// A new direction ends the tracking. Telemetry does not, and what it says about the direction waits until the
    /// tracking ends: a simulator that gets the camera's feedback sends it back as its own telemetry. For the same reason
    /// its pan and tilt do not end the holding of an azimuth and elevation, and win over an azimuth and elevation.
    /// </summary>
    static CameraPointing Turn(CameraPointing c, MountInfo info, Pose pose, Turning t, bool telemetry)
    {
        var manual = (t.Pan ?? t.Tilt) is not null;
        var aimed = !manual && (t.Azimuth ?? t.Elevation) is not null;
        if (c.Tracked is not null)
        {
            if (telemetry || !(manual || aimed || t.Hold == true)) return c;
            c = c with { Tracked = null };
        }
        // Feedback has both, and its hold can be older than the pan or PTZ that ended the holding, and would start it again.
        if (telemetry && manual && t.Hold == true && (t.Azimuth ?? t.Elevation) is not null) t = t with { Hold = null };
        var held = t.Hold == false ? null : c.Held;
        if (manual && telemetry && held is not null) manual = false;
        var attitude = AttitudeOf(pose);
        if (aimed)
        {
            var now = held ?? attitude.PanTilt(c.Pan, c.Tilt).AzimuthElevation();
            var to = (Azimuth: AngleUtils.Normalize(t.Azimuth ?? now.Azimuth), Elevation: Math.Clamp(t.Elevation ?? now.Elevation, -90, 90));
            var turned = Keep(c, info, pose, to);
            return held is not null || t.Hold == true ? turned : turned with { Held = null };
        }
        if (manual)
        {
            (c, held) = (Limit(info, c with { Pan = t.Pan ?? c.Pan, Tilt = t.Tilt ?? c.Tilt }), null);
            return c with { Held = t.Hold == true ? attitude.PanTilt(c.Pan, c.Tilt).AzimuthElevation() : null };
        }
        if (t.Hold == true) held ??= attitude.PanTilt(c.Pan, c.Tilt).AzimuthElevation();
        return held is { } keep ? Keep(c, info, pose, keep) : c with { Held = null };
    }

    static CameraPointing Limit(MountInfo info, CameraPointing c)
    {
        CheckNumbers(c.Pan, c.Tilt, c.FieldOfView);
        var (pan, tilt) = Within(info, c.Pan, c.Tilt);
        return c with { Pan = pan, Tilt = tilt, FieldOfView = Math.Clamp(c.FieldOfView, info.MinFieldOfView, info.MaxFieldOfView) };
    }

    /// <summary>
    /// The closest direction that the camera can turn to. With the pan that it has now, it stays at one end of its range
    /// until the other is clearly closer. Otherwise a target right behind it would send it back and forth.
    /// </summary>
    internal static (double Pan, double Tilt) Within(MountInfo info, double pan, double tilt, double? now = null) =>
        (LimitPan(info, AngleUtils.Normalize(pan + 180) - 180, now), Math.Clamp(tilt, info.MinTilt, info.MaxTilt));

    /// <summary>Outside its range, the camera stops at the end that is closer, also when that is across the back.</summary>
    static double LimitPan(MountInfo info, double pan, double? now)
    {
        if (pan >= info.MinPan && pan <= info.MaxPan) return pan;
        double toLeft = AngleUtils.Normalize(info.MinPan - pan), toRight = AngleUtils.Normalize(pan - info.MaxPan);
        var clearly = Math.Min(10, (360 - info.MaxPan + info.MinPan) / 10);   // little for a camera that turns almost all the way round
        if (now == info.MinPan) toLeft -= clearly;
        else if (now == info.MaxPan) toRight -= clearly;
        return toLeft < toRight ? info.MinPan : info.MaxPan;
    }

    static Weather Change(Weather old, UpdateWeatherRequest r)
    {
        CheckNumbers(r.CloudCover ?? 0, r.CloudAltitude ?? 0, r.CloudSpeed ?? 0, r.CloudHeading ?? 0, r.Sunlight ?? 0, r.SunAzimuth ?? 0, r.SunElevation ?? 0, r.Shadows ?? 0);
        return new(
            Math.Clamp(r.CloudCover ?? old.CloudCover, 0, 1),
            r.CloudAltitude is { } altitude ? Math.Clamp(altitude, -500, 20000) : old.CloudAltitude,
            Math.Clamp(r.CloudSpeed ?? old.CloudSpeed, 0, 200),
            AngleUtils.Normalize(r.CloudHeading ?? old.CloudHeading),
            Math.Clamp(r.Sunlight ?? old.Sunlight, 0, 2),
            AngleUtils.Normalize(r.SunAzimuth ?? old.SunAzimuth),
            Math.Clamp(r.SunElevation ?? old.SunElevation, 0, 90),
            Math.Clamp(r.Shadows ?? old.Shadows, 0, 1));
    }

    static Pose ToPose(GeoPosition? p, Orientation? o)
    {
        if (p is null) throw new WorldException(400, "Coordinates are required: [longitude, latitude, altitude].");
        CheckPosition(p);
        o ??= new();
        CheckNumbers(o.Heading, o.Pitch, o.Roll);
        return new(p.Latitude, p.Longitude, p.Altitude, o.Heading, o.Pitch, o.Roll);
    }

    static void CheckPosition(GeoPosition p)
    {
        CheckNumbers(p.Latitude, p.Longitude, p.Altitude);
        if (Math.Abs(p.Latitude) > 85) throw new WorldException(400, "Latitude must be between -85 and 85.");
        if (Math.Abs(p.Longitude) > 180) throw new WorldException(400, "Longitude must be between -180 and 180.");
        if (p.Altitude is < -12000 or > 100000) throw new WorldException(400, "Altitude must be between -12,000 and 100,000 metres above the ellipsoid.");
    }

    static void CheckNumbers(params double[] values)
    {
        if (!values.All(double.IsFinite)) throw new WorldException(400, "Values must be ordinary numbers.");
    }

    static EntityInfo Check(EntityInfo e)
    {
        if (!Enum.IsDefined(e.Model)) throw new WorldException(400, "Unknown entity model.");
        CheckColor(e.Color);
        if (e.SecondaryColor is { } second) CheckColor(second);
        if (e.Classification?.Length > 100 || e.Text?.Length > 100) throw new WorldException(400, "Classification and Text can have up to 100 characters.");
        CheckNumbers(e.Length, e.Width, e.Height);
        if (new[] { e.Length, e.Width, e.Height }.Any(v => v is <= 0 or > 1000)) throw new WorldException(400, "Sizes must be above 0 and at most 1,000 metres.");
        return e;
    }

    /// <summary>Null when neither is asked for.</summary>
    VideoSettings? ChooseVideo(VideoSettings? custom, VideoQuality? quality)
    {
        if ((quality ?? (custom is null ? null : VideoQuality.Custom)) is not { } q) return null;
        if (!Enum.IsDefined(q)) throw new WorldException(400, "Unknown video quality.");
        if (q == VideoQuality.Custom) return CheckVideo(custom ?? throw new WorldException(400, "The custom quality needs video settings."));
        if (custom is not null) throw new WorldException(400, "Only the custom quality can have video settings.");
        return CheckVideo(SettingsOf(q)!);
    }

    /// <summary>Null for the custom one, which has none of its own.</summary>
    VideoSettings? SettingsOf(VideoQuality quality) => quality switch
    {
        VideoQuality.Low => _options.Video.Low,
        VideoQuality.Medium => _options.Video.Medium,
        VideoQuality.High => _options.Video.High,
        _ => null,
    };

    VideoQuality QualityOf(MountInfo info)
    {
        foreach (var q in Enum.GetValues<VideoQuality>())
            if (SettingsOf(q) is { } v && (v.Width, v.Height, v.FrameRate, v.BitrateKbps) == (info.Width, info.Height, info.FrameRate, info.BitrateKbps)) return q;
        return VideoQuality.Custom;
    }

    VideoSettings CheckVideo(VideoSettings v)
    {
        VideoSettings low = _options.Video.Minimum, high = _options.Video.Maximum;
        void Range(string what, int value, int min, int max)
        {
            if (value < min || value > max) throw new WorldException(400, $"{what} must be between {min} and {max} on this server.");
        }
        Range("Width", v.Width, low.Width, high.Width);
        Range("Height", v.Height, low.Height, high.Height);
        Range("FrameRate", v.FrameRate, low.FrameRate, high.FrameRate);
        Range("BitrateKbps", v.BitrateKbps, low.BitrateKbps, high.BitrateKbps);
        if (v.Width % 2 != 0 || v.Height % 2 != 0) throw new WorldException(400, "Width and height must be even numbers.");
        return v;
    }

    static string? CheckText(string? text) => text?.Length > 100 ? throw new WorldException(400, "Text can have up to 100 characters.") : NullIfEmpty(text);

    static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>Birds look like birds without a colour. Everything else stands out.</summary>
    static string DefaultColor(EntityModel model) => model switch
    {
        EntityModel.BigBird => "#5A4432",
        EntityModel.SmallBird => "#7A634A",
        _ => "#D03028",
    };

    static Entity ToEntity(IEntity e)
    {
        var info = Read<EntityInfo>(e);
        var pose = Read<Pose>(e);
        return new()
        {
            Id = e.Id, Name = info.Name, Model = info.Model, Color = info.Color, SecondaryColor = info.SecondaryColor, StickToGround = info.StickToGround,
            Classification = info.Classification, Text = info.Text,
            Size = new() { Length = info.Length, Width = info.Width, Height = info.Height },
            Coordinates = new(pose.Latitude, pose.Longitude, pose.Altitude), Orientation = new(pose.Heading, pose.Pitch, pose.Roll),
            VelocityEnu = e.RefreshComponent<Motion>()?.Velocity is { } v ? new(v.East, v.North, v.Up) : null,
            Overlays = [.. Read<EntityOverlays>(e).Shown.Select(o => new EntityOverlayState { Overlay = o.Overlay, MountId = o.MountId, Look = ToLook(o.Style) })],
        };
    }

    Mount ToMount(IEntity e)
    {
        var info = Read<MountInfo>(e);
        var state = Feedback(e) ?? throw Gone(e);
        return new()
        {
            Id = e.Id, Name = info.Name, Coordinates = state.Coordinates, Orientation = state.Orientation, Camera = state.Camera, TrackedEntityId = state.TrackedEntityId, MinFieldOfView = info.MinFieldOfView, MaxFieldOfView = info.MaxFieldOfView,
            MinPan = info.MinPan, MaxPan = info.MaxPan, MinTilt = info.MinTilt, MaxTilt = info.MaxTilt,
            Video = new() { Width = info.Width, Height = info.Height, FrameRate = info.FrameRate, BitrateKbps = info.BitrateKbps }, Quality = QualityOf(info), Text = info.Text,
            Overlays = [.. Read<CameraOverlays>(e).Shown.Select(o => new CameraOverlayState { Overlay = o.Overlay, Look = ToLook(o.Style) })],
        };
    }

    static CameraWeather ToWeather(Weather w) => new()
    {
        CloudCover = w.CloudCover, CloudAltitude = w.CloudAltitude, CloudSpeed = w.CloudSpeed, CloudHeading = w.CloudHeading,
        Sunlight = w.Sunlight, SunAzimuth = w.SunAzimuth, SunElevation = w.SunElevation, Shadows = w.Shadows,
    };

    /// <summary>Null when the mount was deleted.</summary>
    public static MountFeedback? Feedback(IEntity e)
    {
        if (e.RefreshComponent<Pose>() is not { } pose || e.RefreshComponent<CameraPointing>() is not { } camera || e.RefreshComponent<Weather>() is not { } weather) return null;
        var (azimuth, elevation) = AttitudeOf(pose).PanTilt(camera.Pan, camera.Tilt).AzimuthElevation();
        return new()
        {
            Id = e.Id, Coordinates = new(pose.Latitude, pose.Longitude, pose.Altitude), Orientation = new(pose.Heading, pose.Pitch, pose.Roll),
            // Rounded, because the directions are computed in single precision.
            Camera = new() { Pan = camera.Pan, Tilt = camera.Tilt, Azimuth = Math.Round(azimuth, 3) % 360, Elevation = Math.Round(elevation, 3), Hold = camera.Held is null ? null : true, FieldOfView = camera.FieldOfView, Sensor = camera.Sensor, Weather = ToWeather(weather) },
            TrackedEntityId = camera.Tracked,
        };
    }

    /// <summary>Null when the entity was removed.</summary>
    public static EntityFeedbackMessage? EntityFeedback(IEntity e)
    {
        if (e.RefreshComponent<Pose>() is not { } pose) return null;
        return new()
        {
            Id = e.Id, Time = DateTimeOffset.UtcNow,
            Coordinates = new(pose.Latitude, pose.Longitude, pose.Altitude), Orientation = new(pose.Heading, pose.Pitch, pose.Roll),
        };
    }

    static OverlayStyle CheckLook(OverlayLook? look)
    {
        look ??= new();
        string color = look.Color ?? "#40FF60", background = look.Background ?? "#000000";
        CheckColor(color);
        CheckColor(background);
        var style = new OverlayStyle(color, background, look.BackgroundOpacity ?? 0.5, look.Opacity ?? 1, look.Thickness ?? 2);
        if (style.Opacity is not (>= 0 and <= 1) || style.BackgroundOpacity is not (>= 0 and <= 1)) throw new WorldException(400, "Opacity and BackgroundOpacity must be between 0 and 1.");
        if (style.Thickness is not (>= 1 and <= 20)) throw new WorldException(400, "Thickness must be between 1 and 20.");
        return style;
    }

    static OverlayLook ToLook(OverlayStyle s) => new() { Color = s.Color, Background = s.Background, BackgroundOpacity = s.BackgroundOpacity, Opacity = s.Opacity, Thickness = s.Thickness };

    static void CheckColor(string color)
    {
        if (!ColorPattern().IsMatch(color)) throw new WorldException(400, "A color looks like #RRGGBB.");
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")] private static partial Regex IdPattern();
    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")] private static partial Regex ColorPattern();

    public void Dispose() => Changed?.Invoke(new() { Change = WorldChange.WorldRemoved, Id = Id });
}
