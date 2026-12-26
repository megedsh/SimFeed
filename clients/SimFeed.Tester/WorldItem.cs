using System.ComponentModel;
using System.Runtime.CompilerServices;
using MapControl;
using NavigationToolkit.Model;
using NavigationToolkit.Model.Spherical;
using NavigationToolkit.Utils;
using SimFeed.Contracts;

namespace SimFeed.Tester;

/// <summary>A mount or an entity, as the map and the forms show it.</summary>
public sealed class WorldItem : INotifyPropertyChanged
{
    GeoPosition _position;
    double _heading, _height, _speed;
    string? _trackedId;
    CameraState? _camera;

    public string Id { get; }
    public string Name { get; }
    public string Kind { get; }
    /// <summary>Set for a mount.</summary>
    public StreamAddresses? Streams { get; }
    public bool IsMount => Streams is not null;
    /// <summary>Cars and people follow the ground. Cameras, aircraft, drones and birds keep their altitude.</summary>
    public bool FollowsGround { get; }

    public WorldItem(Mount m)
    {
        (Id, Name, Kind, Streams) = (m.Id, m.Name, "Camera", m.Streams);
        (_position, _heading, _camera) = (m.Coordinates, m.Orientation.Heading, m.Camera);
        (MinFieldOfView, MaxFieldOfView) = (m.MinFieldOfView, m.MaxFieldOfView);
        (MinPan, MaxPan, MinTilt, MaxTilt) = (m.MinPan, m.MaxPan, m.MinTilt, m.MaxTilt);
        TrackedId = m.TrackedEntityId;
        ShowVideo(m);
    }

    public WorldItem(Entity e)
    {
        (Id, Name, Kind) = (e.Id, e.Name, e.Model.ToString());
        (_position, _heading, Model) = (e.Coordinates, e.Orientation.Heading, e.Model);
        ShowSize(Size = e.Size);
        FollowsGround = e.Model is not (EntityModel.Aircraft or EntityModel.Drone or EntityModel.Boeing737 or EntityModel.FixedWingDrone or EntityModel.BigBird or EntityModel.SmallBird);
    }

    public GeoPosition Position
    {
        get => _position;
        set
        {
            _position = value;
            Raise();
            Raise(nameof(Location));
            Raise(nameof(Sector));
        }
    }

    public Location Location => new(_position.Latitude, _position.Longitude);
    public double Heading { get => _heading; set { _heading = AngleUtils.Normalize(value); Raise(); Raise(nameof(Direction)); Raise(nameof(Sector)); } }
    /// <summary>Metres above the ground. The API itself uses heights above the ellipsoid.</summary>
    public double Height { get => _height; set { _height = value; Raise(); } }
    /// <summary>Kilometres per hour, along the heading.</summary>
    public double Speed { get => _speed; set { _speed = value; Raise(); } }
    /// <summary>When this program last moved it.</summary>
    public long SentAt { get; set; }
    public CameraState? Camera { get => _camera; set { _camera = value; Raise(); Raise(nameof(Direction)); Raise(nameof(Sector)); } }
    /// <summary>The entity that this camera tracks.</summary>
    public string? TrackedId
    {
        get => _trackedId;
        set
        {
            if (_trackedId == value) return;
            _trackedId = value;
            Raise();
        }
    }
    /// <summary>Set for a mount.</summary>
    public VideoSettings? Video { get; private set; }
    /// <summary>Null for an entity.</summary>
    public VideoQuality? Quality { get; private set; }
    public string VideoText => Video is { } v ? FormattableString.Invariant($"{v.Width}×{v.Height}, {v.FrameRate} fps, {v.BitrateKbps / 1000.0:0.#} Mbps") : "";

    public void ShowVideo(Mount m)
    {
        (Video, Quality) = (m.Video, m.Quality);
        Raise(nameof(Quality));
        Raise(nameof(VideoText));
    }

    /// <summary>What an entity looks like.</summary>
    public EntityModel Model { get; }
    /// <summary>The size that the server has, in metres. Null for a mount.</summary>
    public EntitySize? Size { get; set; }
    /// <summary>What the form shows, and what is typed there until the server has it. Null is an empty field.</summary>
    public double? SizeLength { get; set; }
    public double? SizeWidth { get; set; }
    public double? SizeHeight { get; set; }

    public void ShowSize(EntitySize size)
    {
        (SizeLength, SizeWidth, SizeHeight) = (size.Length, size.Width, size.Height);
        Raise(nameof(SizeLength));
        Raise(nameof(SizeWidth));
        Raise(nameof(SizeHeight));
    }

    public double MinFieldOfView { get; }
    public double MaxFieldOfView { get; }
    public double MinPan { get; }
    public double MaxPan { get; }
    public double MinTilt { get; }
    public double MaxTilt { get; }

    /// <summary>Where it looks on the map: for a camera, the heading of the mount and its own pan.</summary>
    public double Direction => AngleUtils.Normalize(_heading + (_camera?.Pan ?? 0));

    /// <summary>How far the sector reaches on the ground. Its angle is the field of view.</summary>
    const double SectorMetres = 1000;

    /// <summary>What the camera sees from above.</summary>
    public IEnumerable<Location> Sector
    {
        get
        {
            yield return Location;
            if (_camera is not { } camera) yield break;
            var from = new LlaPosition(_position.Latitude, _position.Longitude, _position.Altitude);
            const int steps = 16;
            for (var i = 0; i <= steps; i++)
            {
                var at = NavigationUtils.PositionConverter.SphericalToLla(from, new SphericalDistance(Direction + camera.FieldOfView * ((double)i / steps - 0.5), 0, SectorMetres));
                yield return new(at.Latitude, at.Longitude);
            }
        }
    }

    /// <summary>Where it is after moving along its heading for some time, at the same altitude.</summary>
    public GeoPosition After(double seconds)
    {
        var next = NavigationUtils.PositionConverter.SphericalToLla(
            new LlaPosition(_position.Latitude, _position.Longitude, _position.Altitude), new SphericalDistance(_heading, 0, _speed / 3.6 * seconds));
        return new(next.Latitude, next.Longitude, _position.Altitude);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
