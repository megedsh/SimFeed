using System.Net;
using SimFeed.Contracts;

namespace SimFeed.Engine;

public sealed class EngineOptions
{
    /// <summary>Where downloaded map and elevation tiles are kept.</summary>
    public string DataDirectory { get; set; } = "data";
    public string UserAgent { get; set; } = "SimFeed/0.1";
    public MapOptions Map { get; set; } = new();
    public StreetsOptions Streets { get; set; } = new();
    public ImageryOptions Imagery { get; set; } = new();
    public ElevationOptions Elevation { get; set; } = new();
    public RenderOptions Render { get; set; } = new();
    public VideoOptions Video { get; set; } = new();
    public LoadingOptions Loading { get; set; } = new();
    public LimitOptions Limits { get; set; } = new();
    public StreamingOptions Streaming { get; set; } = new();
    /// <summary>How often the log says how much goes through each camera, client and tile loader. 0 turns it off.</summary>
    public double ThroughputLogSeconds { get; set; } = 10;
}

/// <summary>One place to get tiles from: a server, or a folder on this computer.</summary>
public sealed class TileSource
{
    /// <summary>Also the name of its folder in the tile cache.</summary>
    public string Name { get; set; } = "";
    /// <summary>With {z}, {x} and {y}, such as https://example.com/{z}/{x}/{y}.png or D:/tiles/{z}/{x}/{y}.png.</summary>
    public string Url { get; set; } = "";
    /// <summary>The most detailed zoom it has. Closer up, its last one is enlarged.</summary>
    public int MaxZoom { get; set; } = 14;
    /// <summary>Drawn in the corner of the video. Most licenses require it.</summary>
    public string Credit { get; set; } = "";
    /// <summary>Off for servers whose terms do not allow keeping their tiles. Those stay in memory for a short time only.</summary>
    public bool KeepOnDisk { get; set; } = true;
}

/// <summary>
/// In every list of sources, the first one that has a tile wins. A source that does not answer is left alone for a
/// while. When no source has a tile, a larger tile around it is used. An empty list means the built-in source.
/// </summary>
public sealed class MapOptions
{
    /// <summary>OpenMapTiles vector tiles.</summary>
    public List<TileSource> Sources { get; set; } = [];
    /// <summary>How long tiles are used without asking again when their server does not say.</summary>
    public int CacheDays { get; set; } = 30;
    /// <summary>
    /// Asks OpenStreetMap what the buildings near a camera are for, what roofs they have, and how its bridges are built.
    /// An Overpass server, with {south}, {west}, {north} and {east}. Empty turns it off: the types are guessed from the map
    /// tiles, and all roofs are flat.
    /// </summary>
    public string BuildingTypesUrl { get; set; } = "https://overpass-api.de/api/interpreter?data=[out:xml][timeout:25];(wr[building]({south},{west},{north},{east});wr[\"bridge:structure\"]({south},{west},{north},{east}););out tags bb qt;";

    public static readonly TileSource BuiltIn = new()
    {
        Name = "openfreemap", Url = "https://tiles.openfreemap.org/planet/latest/{z}/{x}/{y}.pbf", MaxZoom = 14,
        Credit = "OpenFreeMap © OpenMapTiles Data from OpenStreetMap",
    };
}

/// <summary>A street map in pictures, for the maps of clients such as the tester. The video does not use it.</summary>
public sealed class StreetsOptions
{
    public List<TileSource> Sources { get; set; } = [];
    /// <summary>How long tiles are used without asking again when their server does not say.</summary>
    public int CacheDays { get; set; } = 7;

    public static readonly TileSource BuiltIn = new()
    {
        Name = "openstreetmap", Url = "https://tile.openstreetmap.org/{z}/{x}/{y}.png", MaxZoom = 19, Credit = "© OpenStreetMap contributors",
    };
}

/// <summary>Satellite or aerial pictures. For now they only give the ground, the fields and the trees their real colours.</summary>
public sealed class ImageryOptions
{
    public bool Enabled { get; set; } = true;
    public List<TileSource> Sources { get; set; } = [];
    /// <summary>How much of the colour comes from the picture, 0 to 1.</summary>
    public double Strength { get; set; } = 0.7;
    /// <summary>How long tiles are used without asking again when their server does not say.</summary>
    public int CacheDays { get; set; } = 365;

    public static readonly TileSource BuiltIn = new()
    {
        // Only the 2016 edition may be used for everything (CC BY 4.0). The later ones are for non-commercial use.
        Name = "sentinel2-2016", Url = "https://tiles.maps.eox.at/wmts/1.0.0/s2cloudless_3857/default/g/{z}/{y}/{x}.jpg", MaxZoom = 13,
        Credit = "Sentinel-2 cloudless - https://s2maps.eu by EOX (Contains modified Copernicus Sentinel data 2016 & 2017)",
    };
}

public sealed class ElevationOptions
{
    /// <summary>A folder of .dt0, .dt1 and .dt2 files, used wherever it has data. Empty turns DTED off.</summary>
    public string DtedDirectory { get; set; } = "";
    /// <summary>
    /// Most elevation data is measured from above and includes the buildings. This finds the ground below them.
    /// Turn it off for data that is bare ground already.
    /// </summary>
    public bool RemoveBuildings { get; set; } = true;
    /// <summary>
    /// How far the ground of built-up places and airports may be moved to even out small hills and hollows, in metres.
    /// 0 only cuts off what stands out. Needs <see cref="RemoveBuildings"/>.
    /// </summary>
    public double FlattenMetres { get; set; } = 15;
    /// <summary>Terrarium tiles, for everywhere else.</summary>
    public List<TileSource> Sources { get; set; } = [];

    public static readonly TileSource BuiltIn = new()
    {
        Name = "terrarium", Url = "https://s3.amazonaws.com/elevation-tiles-prod/terrarium/{z}/{x}/{y}.png", MaxZoom = 14,
    };
}

/// <summary>When to draw less, so that a processor without a graphics card keeps up. Auto means when there is no graphics card.</summary>
public enum SimpleDrawing { Auto, On, Off }

/// <summary>How much the simple picture leaves out, from the best looking to the fastest.</summary>
public enum SimpleLevel
{
    /// <summary>Everything, but coarser.</summary>
    Detailed,
    /// <summary>Buildings are plain boxes, and there are no trees, clouds, windows or reflections.</summary>
    Boxes,
    /// <summary>Only the boxes that are large in the picture.</summary>
    LargeBoxes,
    /// <summary>The ground and the entities.</summary>
    Ground,
}

public sealed class RenderOptions
{
    /// <summary>
    /// The simple picture has no shadows and no antialiasing, simpler clouds, coarser ground and trees, and leaves out
    /// far buildings sooner. It is for computers without a graphics card.
    /// </summary>
    public SimpleDrawing Simple { get; set; } = SimpleDrawing.Auto;
    /// <summary>The best level of the simple picture. Under load, the server goes on to the faster ones by itself.</summary>
    public SimpleLevel SimpleLevel { get; set; } = SimpleLevel.Detailed;
    /// <summary>What <see cref="Simple"/> turned out to mean on this computer. Known when the render thread has started.</summary>
    public bool DrawsSimply { get; private set; }
    public void DecideFor(bool softwareRenderer) => DrawsSimply = Simple == SimpleDrawing.On || Simple == SimpleDrawing.Auto && softwareRenderer;
    /// <summary>The best lighting and antialiasing that this computer draws.</summary>
    public LightingMode BestLighting => DrawsSimply && Lighting > LightingMode.Sun ? LightingMode.Sun : Lighting;
    public int MostSamples => DrawsSimply ? 1 : Antialiasing;

    public LightingMode Lighting { get; set; } = LightingMode.FullShadows;
    /// <summary>Samples per pixel for smooth edges: 1, 2, 4 or 8.</summary>
    public int Antialiasing { get; set; } = 4;
    /// <summary>
    /// Haze gets denser with the distance and hides everything from here on, so nothing further away is loaded. A camera
    /// high above the ground sees further.
    /// </summary>
    public double VisibilityKm { get; set; } = 20;
    /// <summary>Higher loads detailed tiles from further away.</summary>
    public double Detail { get; set; } = 1.5;
    /// <summary>Pixels along each side of a tile's ground picture.</summary>
    public int GroundTextureSize { get; set; } = 1024;
    /// <summary>The smallest tiles, 14 to 19. Each step doubles the detail of the ground and the roads close to the camera.</summary>
    public int FinestZoom { get; set; } = 18;
    /// <summary>White lines on roads. The map does not say where they are, so they are a guess from the kind of road.</summary>
    public bool RoadMarkings { get; set; } = true;
    /// <summary>Windows on buildings, also a guess, from what a building is for and how large it is.</summary>
    public bool BuildingWindows { get; set; } = true;
    /// <summary>
    /// Roofs in the shape that OpenStreetMap gives them, such as gabled or hipped. Most have no height there, so that is a
    /// guess. Off makes them flat. Buildings that are all roof, such as pyramids, keep their shape.
    /// </summary>
    public bool RoofShapes { get; set; } = true;
    /// <summary>Trees in woods, and a few in towns and on grass. The map knows where woods are, but not each tree.</summary>
    public bool Trees { get; set; } = true;
    /// <summary>1 is normal, 0.5 is half as many, up to 3.</summary>
    public double TreeDensity { get; set; } = 1;
    public int SceneMemoryMb { get; set; } = 2000;
    /// <summary>How long the map stays in memory for the next viewer after the last one left.</summary>
    public double KeepSceneSeconds { get; set; } = 120;
    public double SunAzimuth { get; set; } = 220;
    public double SunElevation { get; set; } = 48;
}

public sealed class VideoOptions
{
    /// <summary>Used for a mount that does not ask for its own.</summary>
    public VideoSettings Default { get; set; } = new() { Width = 1920, Height = 1080, FrameRate = 30, BitrateKbps = 12000 };
    public VideoSettings Low { get; set; } = new() { Width = 640, Height = 360, FrameRate = 15, BitrateKbps = 600 };
    public VideoSettings Medium { get; set; } = new() { Width = 1280, Height = 720, FrameRate = 25, BitrateKbps = 3000 };
    public VideoSettings High { get; set; } = new() { Width = 1920, Height = 1080, FrameRate = 30, BitrateKbps = 12000 };
    public VideoSettings Minimum { get; set; } = new() { Width = 320, Height = 180, FrameRate = 5, BitrateKbps = 300 };
    public VideoSettings Maximum { get; set; } = new() { Width = 1920, Height = 1080, FrameRate = 60, BitrateKbps = 20000 };
    /// <summary>auto, or an ffmpeg H.264 encoder such as h264_nvenc or libx264.</summary>
    public string Encoder { get; set; } = "auto";
    public string FfmpegPath { get; set; } = "tools/bin/ffmpeg";
    /// <summary>A stream stops this long after its last viewer leaves.</summary>
    public int IdleSeconds { get; set; } = 15;
}

/// <summary>The message in the video while a camera waits for its place to load.</summary>
public sealed class LoadingOptions
{
    public string Message { get; set; } = "Loading world";
    /// <summary>After this time the camera shows what is loaded by then. 0 never shows a message.</summary>
    public double MaximumSeconds { get; set; } = 30;
}

public sealed class LimitOptions
{
    public int MaxWorlds { get; set; } = 100;
    /// <summary>A world that nobody uses for this long is removed: no request, no WebSocket and no viewer. 0 keeps worlds until they are deleted.</summary>
    public double IdleWorldHours { get; set; } = 24;
    public int MaxEntitiesPerWorld { get; set; } = 2000;
    public int MaxMountsPerWorld { get; set; } = 16;
    /// <summary>Cameras that can stream at the same time.</summary>
    public int MaxActiveStreams { get; set; } = 8;
    /// <summary>Viewers of all cameras together, for RTSP and for WebRTC each.</summary>
    public int MaxViewers { get; set; } = 50;
    /// <summary>The widest range that a camera can ask for, and what it gets when it does not ask.</summary>
    public double MinFieldOfView { get; set; } = 1;
    public double MaxFieldOfView { get; set; } = 110;
    public double MinTilt { get; set; } = -90;
    public double MaxTilt { get; set; } = 90;
    /// <summary>Quality steps down when the render thread or the graphics card is busier than this, 0 to 1.</summary>
    public double HighLoad { get; set; } = 0.9;
    /// <summary>Quality steps back up when it is less busy than this.</summary>
    public double LowLoad { get; set; } = 0.5;
}

public sealed class StreamingOptions
{
    /// <summary>RTSP and WebRTC always listen on every network. With 127.0.0.1, RTSP players on other computers are refused.</summary>
    public string BindAddress { get; set; } = "127.0.0.1";
    /// <summary>0 turns RTSP off.</summary>
    public int RtspPort { get; set; } = 8554;
    /// <summary>One UDP port for all WebRTC video. With 0, every viewer gets a port of its own.</summary>
    public int WebRtcUdpPort { get; set; } = 8189;
    /// <summary>Extra IP addresses to offer to WebRTC viewers, such as the public one of a router in front of this computer.</summary>
    public string[] PublicAddresses { get; set; } = [];
    /// <summary>Told to WebRTC viewers, such as stun:stun.example.com:3478. Not needed on a local network.</summary>
    public string[] StunServers { get; set; } = [];

    public IPAddress Address => BindAddress == "localhost" ? IPAddress.Loopback : IPAddress.TryParse(BindAddress, out var a) ? a :
        throw new InvalidOperationException($"SimFeed:Server:BindAddress must be an IP address, such as 127.0.0.1 or 0.0.0.0, and not '{BindAddress}'.");
    public bool LocalOnly => IPAddress.IsLoopback(Address);
}
