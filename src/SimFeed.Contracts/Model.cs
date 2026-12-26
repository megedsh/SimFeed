using System;
using System.Text.Json.Serialization;

namespace SimFeed.Contracts
{
    /// <summary>
    /// A WGS84 position. In JSON it is [longitude, latitude, altitude], the order of GeoJSON. Altitude is always metres
    /// above the ellipsoid, never above sea level.
    /// </summary>
    [JsonConverter(typeof(GeoPositionConverter))]
    public sealed class GeoPosition
    {
        /// <summary>Degrees, -85 to 85.</summary>
        public double Latitude { get; set; }
        /// <summary>Degrees, -180 to 180.</summary>
        public double Longitude { get; set; }
        /// <summary>Metres above the WGS84 ellipsoid.</summary>
        public double Altitude { get; set; }

        public GeoPosition() { }
        public GeoPosition(double latitude, double longitude, double altitude)
        {
            Latitude = latitude;
            Longitude = longitude;
            Altitude = altitude;
        }
    }

    /// <summary>A vector in the local frame, such as a velocity in metres per second. In JSON it is [east, north, up].</summary>
    [JsonConverter(typeof(EnuVectorConverter))]
    public sealed class EnuVector
    {
        public double East { get; set; }
        public double North { get; set; }
        public double Up { get; set; }

        public EnuVector() { }
        public EnuVector(double east, double north, double up)
        {
            East = east;
            North = north;
            Up = up;
        }
    }

    /// <summary>Attitude in degrees.</summary>
    public sealed class Orientation
    {
        /// <summary>Clockwise from true north.</summary>
        public double Heading { get; set; }
        /// <summary>Nose up is positive.</summary>
        public double Pitch { get; set; }
        /// <summary>Right side down is positive.</summary>
        public double Roll { get; set; }

        public Orientation() { }
        public Orientation(double heading, double pitch = 0, double roll = 0)
        {
            Heading = heading;
            Pitch = pitch;
            Roll = roll;
        }
    }

    /// <summary>Metres.</summary>
    public sealed class EntitySize
    {
        public double Length { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
    }

    /// <summary>What an entity looks like. Drone is a multirotor, Ship is large and Boat is small.</summary>
    public enum EntityModel { Box, Vehicle, Truck, Person, Aircraft, Drone, Ship, Sphere, Cylinder, Boeing737, FixedWingDrone, Boat, BigBird, SmallBird, PersonGroup }

    /// <summary>The size that an entity gets when it is added without one.</summary>
    public static class UsualSize
    {
        public static EntitySize Of(EntityModel model)
        {
            var (l, w, h) = model switch
            {
                EntityModel.Vehicle => (4.5, 1.8, 1.5),
                EntityModel.Truck => (8.0, 2.5, 3.2),
                EntityModel.Person => (0.65, 0.6, 1.8),
                EntityModel.Aircraft => (15.0, 11.0, 4.0),
                EntityModel.Boeing737 => (39.5, 35.8, 12.5),
                EntityModel.Drone => (1.2, 1.2, 0.4),
                EntityModel.Ship => (60.0, 11.0, 18.0),
                EntityModel.FixedWingDrone => (1.8, 2.9, 0.6),
                EntityModel.Boat => (7.0, 2.5, 2.2),
                EntityModel.BigBird => (0.9, 2.2, 0.35),
                EntityModel.SmallBird => (0.22, 0.36, 0.09),
                EntityModel.PersonGroup => (3.0, 3.0, 1.8),
                _ => (2.0, 2.0, 2.0),
            };
            return new EntitySize { Length = l, Width = w, Height = h };
        }
    }

    /// <summary>Colours to offer for Color and SecondaryColor. Any other #RRGGBB works too.</summary>
    public static class EntityPalette
    {
        public const string Black = "#1C1C1E", White = "#E8E8E6", Grey = "#7A7F85", Red = "#C0302A", Blue = "#2458A6",
            Green = "#3F6B3A", Yellow = "#E0B52A", Orange = "#D9661F", Tan = "#A8916A", Brown = "#5A4432";
    }

    /// <summary>What can be written in the video about its own camera.</summary>
    public enum CameraOverlay
    {
        FieldOfView,
        /// <summary>Latitude, longitude, and metres above the ellipsoid.</summary>
        Position,
        /// <summary>Metres above the ground.</summary>
        Height,
        /// <summary>Pan from true north and tilt from the horizon, with the attitude of the mount in them.</summary>
        Direction,
        /// <summary>
        /// A flight HUD: airspeed in knots, altitude in feet above sea level, and a horizon with the pitch and roll of the
        /// mount. On a mount that stands still, the speed is 0.
        /// </summary>
        Hud,
        /// <summary>The Text of the mount, in the lower left corner. Nothing while it has none.</summary>
        Text,
    }

    /// <summary>What can be shown about an entity, in every video that sees it.</summary>
    public enum EntityOverlay
    {
        Id,
        /// <summary>Latitude, longitude, and metres above the ellipsoid.</summary>
        Position,
        /// <summary>In words, and as a line to where the entity is one second later.</summary>
        Velocity,
        /// <summary>A rectangle around what the camera sees of it.</summary>
        BoundingBox,
        /// <summary>The Classification of the entity.</summary>
        Classification,
        /// <summary>The Text of the entity. Nothing while it has none.</summary>
        Text,
    }

    /// <summary>How an overlay looks. What is left out of a request gets its usual value.</summary>
    public sealed class OverlayLook
    {
        /// <summary>Of the text or the lines, #RRGGBB. Usually green.</summary>
        public string? Color { get; set; }
        /// <summary>Behind the text, #RRGGBB. Usually black.</summary>
        public string? Background { get; set; }
        /// <summary>0 has no background and 1 hides what is behind the text. Usually 0.5.</summary>
        public double? BackgroundOpacity { get; set; }
        /// <summary>Of the whole overlay: 0 is invisible and 1 is solid. Usually 1.</summary>
        public double? Opacity { get; set; }
        /// <summary>Of the lines, 1 to 20 pixels of a full HD video. Other sizes get the same picture. Usually 2.</summary>
        public double? Thickness { get; set; }
    }

    public sealed class EntityOverlayState
    {
        public EntityOverlay Overlay { get; set; }
        /// <summary>The only camera that shows it. Without one, every camera does, except those with an entry of their own for this overlay.</summary>
        public string? MountId { get; set; }
        public OverlayLook Look { get; set; } = new OverlayLook();
    }

    public sealed class CameraOverlayState
    {
        public CameraOverlay Overlay { get; set; }
        public OverlayLook Look { get; set; } = new OverlayLook();
    }

    /// <summary>One isolated session. Its id is a secret: whoever has it can see and change the world.</summary>
    public sealed class World
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public DateTimeOffset CreatedAt { get; set; }
        public Entity[] Entities { get; set; } = Array.Empty<Entity>();
        public Mount[] Mounts { get; set; } = Array.Empty<Mount>();
    }

    public sealed class CreateWorldRequest
    {
        public string? Name { get; set; }
    }

    public sealed class Entity
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public EntityModel Model { get; set; }
        /// <summary>The bottom centre of the model.</summary>
        public GeoPosition Coordinates { get; set; } = new GeoPosition();
        public Orientation Orientation { get; set; } = new Orientation();
        /// <summary>Metres per second. Null when nobody has sent one.</summary>
        public EnuVector? VelocityEnu { get; set; }
        public EntitySize Size { get; set; } = new EntitySize();
        /// <summary>#RRGGBB that paints the body, the clothes or the feathers.</summary>
        public string Color { get; set; } = "#D03028";
        /// <summary>#RRGGBB that paints the accents, such as rotors or trousers, and leaves Color for all the rest. Null shows the model's own details.</summary>
        public string? SecondaryColor { get; set; }
        /// <summary>What the Classification overlay says. Null says what the model is, such as "Fixed wing drone".</summary>
        public string? Classification { get; set; }
        /// <summary>What the Text overlay says.</summary>
        public string? Text { get; set; }
        /// <summary>Draw the entity on the terrain, whatever its altitude says.</summary>
        public bool StickToGround { get; set; }
        /// <summary>Added and removed one at a time, each with its own request.</summary>
        public EntityOverlayState[] Overlays { get; set; } = Array.Empty<EntityOverlayState>();
    }

    // A field that is not here is refused, so that a mistake or an old client's solidColor is not silently ignored.
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class CreateEntityRequest
    {
        /// <summary>Your own id. The server makes one when it is left out.</summary>
        public string? Id { get; set; }
        public string? Name { get; set; }
        public EntityModel Model { get; set; }
        public GeoPosition Coordinates { get; set; } = null!;
        public Orientation? Orientation { get; set; }
        /// <summary>Metres per second. See EntityTelemetry.</summary>
        public EnuVector? VelocityEnu { get; set; }
        /// <summary>Left out, the model's usual size.</summary>
        public EntitySize? Size { get; set; }
        /// <summary>Paints the body, the clothes or the feathers. Left out, the model's usual colour.</summary>
        public string? Color { get; set; }
        /// <summary>Paints the accents, such as rotors or trousers, and leaves Color for all the rest. Left out, the model keeps its own details. The same as Color gives one solid colour.</summary>
        public string? SecondaryColor { get; set; }
        /// <summary>What the Classification overlay says, up to 100 characters. Left out, it says what the model is.</summary>
        public string? Classification { get; set; }
        /// <summary>What the Text overlay says, up to 100 characters. "\n" starts a new line.</summary>
        public string? Text { get; set; }
        public bool StickToGround { get; set; }
    }

    /// <summary>Only the values that are present change.</summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class UpdateEntityRequest
    {
        public string? Name { get; set; }
        public EntityModel? Model { get; set; }
        public GeoPosition? Coordinates { get; set; }
        public Orientation? Orientation { get; set; }
        /// <summary>Metres per second. See EntityTelemetry.</summary>
        public EnuVector? VelocityEnu { get; set; }
        public EntitySize? Size { get; set; }
        /// <summary>Paints the body, the clothes or the feathers. "" goes back to the model's usual colour.</summary>
        public string? Color { get; set; }
        /// <summary>Paints the accents, such as rotors or trousers, and leaves Color for all the rest. "" brings the model's own details back.</summary>
        public string? SecondaryColor { get; set; }
        /// <summary>What the Classification overlay says, up to 100 characters. "" goes back to what the model is.</summary>
        public string? Classification { get; set; }
        /// <summary>What the Text overlay says, up to 100 characters. "\n" starts a new line, and "" takes the text off.</summary>
        public string? Text { get; set; }
        public bool? StickToGround { get; set; }
    }

    /// <summary>What the camera sees: daylight, or heat with warm things drawn light (white hot) or dark (black hot).</summary>
    public enum CameraSensor { Visible, WhiteHot, BlackHot }

    /// <summary>
    /// The clouds, the sun and the shadows that one camera sees. Without any of them set, it is a clear day.
    /// </summary>
    public sealed class CameraWeather
    {
        /// <summary>Share of the sky with clouds: 0 is clear and 1 is overcast.</summary>
        public double CloudCover { get; set; }
        /// <summary>Height of the clouds in metres above the ellipsoid. Null puts them 1500 m above the ground below the camera.</summary>
        public double? CloudAltitude { get; set; }
        /// <summary>How fast the clouds drift, in metres per second, 0 to 200.</summary>
        public double CloudSpeed { get; set; }
        /// <summary>Where the clouds drift to, in degrees clockwise from north.</summary>
        public double CloudHeading { get; set; }
        /// <summary>Strength of the direct sun: 0 is none, 1 is usual, up to 2.</summary>
        public double Sunlight { get; set; } = 1;
        /// <summary>Where the sun is, in degrees clockwise from north. Left out, the server's setting Render:SunAzimuth.</summary>
        public double? SunAzimuth { get; set; }
        /// <summary>Degrees of the sun above the horizon, 0 to 90. Left out, the server's setting Render:SunElevation.</summary>
        public double? SunElevation { get; set; }
        /// <summary>How dark the shadows of buildings, entities and clouds are: 0 is none and 1 is full.</summary>
        public double Shadows { get; set; } = 1;
    }

    /// <summary>Only the values that are present change.</summary>
    public sealed class UpdateWeatherRequest
    {
        public double? CloudCover { get; set; }
        public double? CloudAltitude { get; set; }
        public double? CloudSpeed { get; set; }
        public double? CloudHeading { get; set; }
        public double? Sunlight { get; set; }
        public double? SunAzimuth { get; set; }
        public double? SunElevation { get; set; }
        public double? Shadows { get; set; }
    }

    /// <summary>Where the camera points, in degrees relative to its mount.</summary>
    public sealed class CameraState
    {
        /// <summary>Clockwise from the mount's heading, -180 to 180.</summary>
        public double Pan { get; set; }
        /// <summary>Up is positive, -90 to 90.</summary>
        public double Tilt { get; set; }
        /// <summary>
        /// Where the camera looks, clockwise from true north, 0 to 360. Answers and feedback always have it. A new mount with
        /// an azimuth or elevation points there, whatever its pan and tilt say.
        /// </summary>
        public double? Azimuth { get; set; }
        /// <summary>Where the camera looks, up from the horizon, -90 to 90. See Azimuth.</summary>
        public double? Elevation { get; set; }
        /// <summary>
        /// True while the camera holds its azimuth and elevation when the mount turns, like a stabilized camera. Left out
        /// otherwise.
        /// </summary>
        public bool? Hold { get; set; }
        /// <summary>Horizontal field of view. Smaller is more zoom.</summary>
        public double FieldOfView { get; set; } = 60;
        /// <summary>A normal or a thermal camera.</summary>
        public CameraSensor Sensor { get; set; }
        /// <summary>
        /// The weather that this camera sees. Every camera has its own. Answers about a mount always have it. Live feedback
        /// has it the first time and when it changes: left out, it is as before. A new mount without it gets a clear day.
        /// </summary>
        public CameraWeather? Weather { get; set; }
    }

    /// <summary>
    /// The server's settings Video:Low, Medium and High say what size, frame rate and bitrate each has. Custom is for
    /// video settings of your own.
    /// </summary>
    public enum VideoQuality { Low, Medium, High, Custom }

    public sealed class VideoSettings
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public int FrameRate { get; set; }
        public int BitrateKbps { get; set; }
    }

    public sealed class StreamAddresses
    {
        public string Rtsp { get; set; } = "";
        /// <summary>WebRTC playback address (WHEP protocol).</summary>
        public string WebRtc { get; set; } = "";
    }

    /// <summary>A camera on a mount. Moving the mount moves the camera.</summary>
    public sealed class Mount
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public GeoPosition Coordinates { get; set; } = new GeoPosition();
        public Orientation Orientation { get; set; } = new Orientation();
        public CameraState Camera { get; set; } = new CameraState();
        /// <summary>The entity that the camera keeps in the middle of its picture. Left out when there is none.</summary>
        public string? TrackedEntityId { get; set; }
        /// <summary>How far the camera can zoom in and out, in degrees.</summary>
        public double MinFieldOfView { get; set; }
        public double MaxFieldOfView { get; set; }
        /// <summary>How far the camera can turn, in degrees relative to its mount. -180 to 180 is all the way round.</summary>
        public double MinPan { get; set; }
        public double MaxPan { get; set; }
        public double MinTilt { get; set; }
        public double MaxTilt { get; set; }
        public VideoSettings Video { get; set; } = new VideoSettings();
        /// <summary>The quality that has these video settings, or custom when none has.</summary>
        public VideoQuality Quality { get; set; }
        public StreamAddresses Streams { get; set; } = new StreamAddresses();
        /// <summary>What the Text overlay of the camera says.</summary>
        public string? Text { get; set; }
        /// <summary>Added and removed one at a time, each with its own request.</summary>
        public CameraOverlayState[] Overlays { get; set; } = Array.Empty<CameraOverlayState>();
    }

    public sealed class CreateMountRequest
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public GeoPosition Coordinates { get; set; } = null!;
        public Orientation? Orientation { get; set; }
        public CameraState? Camera { get; set; }
        /// <summary>The most zoom, in degrees. Left out, the server's setting Limits:MinFieldOfView.</summary>
        public double? MinFieldOfView { get; set; }
        /// <summary>The widest view, in degrees. Left out, the server's setting Limits:MaxFieldOfView.</summary>
        public double? MaxFieldOfView { get; set; }
        /// <summary>The furthest pan to the left, -180 to 180. Left out, the camera turns all the way round.</summary>
        public double? MinPan { get; set; }
        /// <summary>The furthest pan to the right, -180 to 180. Left out, the camera turns all the way round.</summary>
        public double? MaxPan { get; set; }
        /// <summary>The lowest tilt. Left out, the server's setting Limits:MinTilt.</summary>
        public double? MinTilt { get; set; }
        /// <summary>The highest tilt. Left out, the server's setting Limits:MaxTilt.</summary>
        public double? MaxTilt { get; set; }
        /// <summary>Needed for the custom quality, and only for that one.</summary>
        public VideoSettings? Video { get; set; }
        /// <summary>Left out, custom when there are video settings, otherwise the server's setting Video:Default.</summary>
        public VideoQuality? Quality { get; set; }
        /// <summary>What the Text overlay of the camera says, up to 100 characters. "\n" starts a new line.</summary>
        public string? Text { get; set; }
    }

    public sealed class UpdateMountRequest
    {
        public string? Name { get; set; }
        public GeoPosition? Coordinates { get; set; }
        public Orientation? Orientation { get; set; }
        /// <summary>Needed for the custom quality, and only for that one.</summary>
        public VideoSettings? Video { get; set; }
        /// <summary>A stream that is running changes at once. Left out, custom when there are video settings, otherwise it stays.</summary>
        public VideoQuality? Quality { get; set; }
        /// <summary>What the Text overlay of the camera says, up to 100 characters. "\n" starts a new line, and "" takes the text off.</summary>
        public string? Text { get; set; }
    }

    /// <summary>Only the values that are present change.</summary>
    public sealed class UpdateCameraRequest
    {
        public double? Pan { get; set; }
        public double? Tilt { get; set; }
        /// <summary>
        /// Clockwise from true north. Instead of pan and tilt: the camera turns there, with the orientation that the mount
        /// has now. With only one of azimuth and elevation, the other stays.
        /// </summary>
        public double? Azimuth { get; set; }
        /// <summary>Up from the horizon, -90 to 90. See Azimuth.</summary>
        public double? Elevation { get; set; }
        /// <summary>
        /// True: the camera keeps its azimuth and elevation when the mount turns. False: it turns with the mount again.
        /// A new pan or tilt also ends it, unless Hold is true in the same request.
        /// </summary>
        public bool? Hold { get; set; }
        public double? FieldOfView { get; set; }
        public CameraSensor? Sensor { get; set; }
        public UpdateWeatherRequest? Weather { get; set; }
    }

    /// <summary>What a camera should track: an entity, or whatever is at a place in its picture.</summary>
    public sealed class TrackRequest
    {
        public string? EntityId { get; set; }
        /// <summary>Instead of an entity: from the left edge of the picture, 0, to the right edge, 1. Somebody has to be watching the video.</summary>
        public double? X { get; set; }
        /// <summary>From the top edge of the picture, 0, to the bottom edge, 1.</summary>
        public double? Y { get; set; }
    }

    public sealed class TerrainHeight
    {
        /// <summary>Ground height in metres above the ellipsoid. Use this for positions.</summary>
        public double GroundAltitude { get; set; }
        /// <summary>Ground height in metres above mean sea level (EGM96).</summary>
        public double GroundAboveSeaLevel { get; set; }
        /// <summary>Height of the geoid above the ellipsoid.</summary>
        public double GeoidUndulation { get; set; }
    }

    /// <summary>How much lighting work the renderer does. Each step down is faster.</summary>
    public enum LightingMode { Flat, Sun, EntityShadows, FullShadows }

    public sealed class ServerStatus
    {
        /// <summary>Share of the time in use, 0 to 1: the higher one of the processor's and the graphics card's.</summary>
        public double RenderLoad { get; set; }
        /// <summary>Share of the render thread's time in use, 0 to 1.</summary>
        public double CpuLoad { get; set; }
        /// <summary>Share of the graphics card's time that SimFeed's drawing uses, 0 to 1. Video encoding is not in it.</summary>
        public double GpuLoad { get; set; }
        /// <summary>True when new streams are refused.</summary>
        public bool AtLimit { get; set; }
        /// <summary>0 is the configured quality. Higher means that the server has scaled down to keep up.</summary>
        public int QualityReduction { get; set; }
        public LightingMode Lighting { get; set; }
        /// <summary>Internal resolution compared with the video resolution.</summary>
        public double RenderScale { get; set; }
        public string Encoder { get; set; } = "";
        public string Gpu { get; set; } = "";
        public int Worlds { get; set; }
        public int ActiveStreams { get; set; }
        public int MaxActiveStreams { get; set; }
        public int SceneTiles { get; set; }
        public int PendingTiles { get; set; }
        public double SceneMemoryMb { get; set; }
        public double ProcessMemoryMb { get; set; }
        public StreamStatus[] Streams { get; set; } = Array.Empty<StreamStatus>();
    }

    public sealed class StreamStatus
    {
        public string MountName { get; set; } = "";
        public int Viewers { get; set; }
        public double FramesPerSecond { get; set; }
        public double TargetFramesPerSecond { get; set; }
        /// <summary>Average time per frame that the processor needs to prepare it and to read the last one back.</summary>
        public double CpuMilliseconds { get; set; }
        /// <summary>Average time per frame that the graphics card needs to draw it.</summary>
        public double GpuMilliseconds { get; set; }
        /// <summary>The slowest frame of the last second on the graphics card.</summary>
        public double SlowestGpuMilliseconds { get; set; }
        /// <summary>Frames that the encoder was too slow to take.</summary>
        public long DroppedFrames { get; set; }
    }

    public sealed class ApiError
    {
        public string Error { get; set; } = "";
    }
}
