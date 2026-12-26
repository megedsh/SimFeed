using NavigationToolkit.Model.LocalTangentPlane;
using System.Numerics;
using SimFeed.Contracts;
using SimFeed.Engine.Rendering;

namespace SimFeed.Engine.Worlds;

// Components are immutable. A change replaces the component, and EcsSharp tells its collectors about it.

public sealed record EntityInfo(string Name, EntityModel Model, double Length, double Width, double Height, string Color, bool StickToGround, string? SecondaryColor = null,
    string? Classification = null, string? Text = null);

public sealed record MountInfo(string Name, int Width, int Height, int FrameRate, int BitrateKbps, double MinFieldOfView, double MaxFieldOfView,
    double MinPan, double MaxPan, double MinTilt, double MaxTilt, string? Text = null);

/// <summary>Degrees, and metres above the ellipsoid.</summary>
public sealed record Pose(double Latitude, double Longitude, double Altitude, double Heading, double Pitch, double Roll);

/// <summary>What an entity says about its movement. It never changes the pose by itself.</summary>
public sealed record Motion(LtpVelocity? Velocity);

/// <summary>
/// Tracked is the entity that the camera keeps in the middle. It is in here so that one update decides between the
/// tracking and somebody who turns the camera at the same moment. Held is the azimuth and elevation that the camera keeps
/// when the mount turns. Pan and tilt then follow from it and the mount's orientation.
/// </summary>
public sealed record CameraPointing(double Pan, double Tilt, double FieldOfView, CameraSensor Sensor = CameraSensor.Visible, string? Tracked = null,
    (double Azimuth, double Elevation)? Held = null);

/// <summary>A camera that has tracked something has this for good. While its video is drawn, the video aims it, and otherwise the world does.</summary>
public sealed record Aimed(long DrawnAt);

/// <summary>The weather of one camera. The sun is always filled in. Without a cloud altitude, it follows the ground.</summary>
public sealed record Weather(double CloudCover, double? CloudAltitude, double CloudSpeed, double CloudHeading, double Sunlight, double SunAzimuth, double SunElevation, double Shadows);

/// <summary>How an overlay looks. In the paints, the last value is the opacity.</summary>
public sealed record OverlayStyle(string Color, string Background, double BackgroundOpacity, double Opacity, double Thickness)
{
    public Vector4 Paint { get; } = new(Renderer.ParseColor(Color), (float)Opacity);
    public Vector4 BackgroundPaint { get; } = new(Renderer.ParseColor(Background), (float)(BackgroundOpacity * Opacity));
}

public sealed record CameraOverlays((CameraOverlay Overlay, OverlayStyle Style)[] Shown)
{
    public OverlayStyle? Of(CameraOverlay overlay) => Array.Find(Shown, s => s.Overlay == overlay).Style;
}

/// <summary>What is shown about an entity. An entry with a mount is only for that camera, and there it wins over the one for all.</summary>
public sealed record EntityOverlays((EntityOverlay Overlay, string? MountId, OverlayStyle Style)[] Shown)
{
    public OverlayStyle? Of(EntityOverlay overlay, string mountId) =>
        Array.Find(Shown, s => s.Overlay == overlay && s.MountId == mountId).Style ?? Array.Find(Shown, s => s.Overlay == overlay && s.MountId is null).Style;
    public bool Any(string mountId) => Array.Exists(Shown, s => s.MountId is null || s.MountId == mountId);
}

/// <summary>A steady camera movement that ends by itself.</summary>
public sealed record PtzMotion(double PanRate, double TiltRate, double ZoomRate, DateTime Until);
