using System;

namespace SimFeed.Contracts
{
    // WebSocket messages on /ws/worlds/{worldId}. Every message is one JSON object with a "type".

    /// <summary>Client to server: live movement. Send as often as needed, with as many items as needed.</summary>
    public sealed class TelemetryMessage
    {
        public const string TypeName = "telemetry";
        public string Type { get; set; } = TypeName;
        public EntityTelemetry[]? Entities { get; set; }
        public MountTelemetry[]? Mounts { get; set; }
        public CameraTelemetry[]? Cameras { get; set; }
    }

    public sealed class EntityTelemetry
    {
        public string Id { get; set; } = "";
        public GeoPosition? Coordinates { get; set; }
        public Orientation? Orientation { get; set; }
        /// <summary>
        /// Metres per second. It does not move the entity: only coordinates do. Without an orientation in the same
        /// message, the entity points along it.
        /// </summary>
        public EnuVector? VelocityEnu { get; set; }
    }

    public sealed class MountTelemetry
    {
        public string Id { get; set; } = "";
        public GeoPosition? Coordinates { get; set; }
        public Orientation? Orientation { get; set; }
    }

    public sealed class CameraTelemetry
    {
        public string MountId { get; set; } = "";
        /// <summary>Pan and tilt are ignored while the camera tracks an entity, so feedback can safely be sent back as telemetry.</summary>
        public double? Pan { get; set; }
        public double? Tilt { get; set; }
        /// <summary>
        /// Clockwise from true north. With elevation, instead of pan and tilt, and ignored when the message has either of
        /// those, or while the camera tracks an entity.
        /// </summary>
        public double? Azimuth { get; set; }
        /// <summary>Up from the horizon, -90 to 90. See Azimuth.</summary>
        public double? Elevation { get; set; }
        /// <summary>
        /// True: the camera keeps its azimuth and elevation when the mount turns. False: it turns with the mount again.
        /// While it holds, pan and tilt are ignored unless Hold is false in the same message. True is ignored in a message
        /// with both kinds of directions, which is feedback that was sent back.
        /// </summary>
        public bool? Hold { get; set; }
        public double? FieldOfView { get; set; }
    }

    /// <summary>
    /// Client to server: move the camera at a steady speed. It stops by itself after one second, so repeat the
    /// message while a button is held. A lost connection then never leaves a camera turning. To pan or tilt ends the
    /// tracking of an entity and the holding of an azimuth and elevation, and to zoom does not.
    /// </summary>
    public sealed class PtzMessage
    {
        public const string TypeName = "ptz";
        public string Type { get; set; } = TypeName;
        public string MountId { get; set; } = "";
        /// <summary>Degrees per second, clockwise.</summary>
        public double PanRate { get; set; }
        /// <summary>Degrees per second, up.</summary>
        public double TiltRate { get; set; }
        /// <summary>Zoom in per second: 1 halves the field of view every second, -1 doubles it.</summary>
        public double ZoomRate { get; set; }
    }

    /// <summary>Server to client: mounts and cameras that changed. The first one after connecting has them all.</summary>
    public sealed class FeedbackMessage
    {
        public const string TypeName = "feedback";
        public string Type { get; set; } = TypeName;
        public DateTimeOffset Time { get; set; }
        public MountFeedback[] Mounts { get; set; } = Array.Empty<MountFeedback>();
    }

    public sealed class MountFeedback
    {
        public string Id { get; set; } = "";
        public GeoPosition Coordinates { get; set; } = new GeoPosition();
        public Orientation Orientation { get; set; } = new Orientation();
        /// <summary>While the camera tracks an entity, the pan and tilt of the last video frame.</summary>
        public CameraState Camera { get; set; } = new CameraState();
        /// <summary>The entity that the camera tracks. Left out when there is none, also after the entity was removed or somebody turned the camera.</summary>
        public string? TrackedEntityId { get; set; }
    }

    /// <summary>
    /// Server to client: an entity whose position or heading changed, however it was moved (telemetry, the REST API or
    /// the server itself). The newest one of each entity is kept, so a slow client gets only the current place.
    /// </summary>
    public sealed class EntityFeedbackMessage
    {
        public const string TypeName = "entity-feedback";
        public string Type { get; set; } = TypeName;
        public DateTimeOffset Time { get; set; }
        public string Id { get; set; } = "";
        public GeoPosition Coordinates { get; set; } = new GeoPosition();
        public Orientation Orientation { get; set; } = new Orientation();
    }

    public enum WorldChange { EntityAdded, EntityRemoved, MountAdded, MountRemoved, WorldRemoved }

    /// <summary>Server to client: something was added or removed.</summary>
    public sealed class EventMessage
    {
        public const string TypeName = "event";
        public string Type { get; set; } = TypeName;
        public WorldChange Change { get; set; }
        public string Id { get; set; } = "";
    }

    /// <summary>Server to client: a message could not be used.</summary>
    public sealed class ErrorMessage
    {
        public const string TypeName = "error";
        public string Type { get; set; } = TypeName;
        public string Error { get; set; } = "";
    }
}
