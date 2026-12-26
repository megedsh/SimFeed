// Generated from src/SimFeed.Contracts by tools/ContractGenerator. Do not edit.

export interface ApiError {
  error: string;
}

/** What can be written in the video about its own camera. */
export type CameraOverlay = 'fieldOfView' | 'position' | 'height' | 'direction' | 'hud' | 'text';

export interface CameraOverlayState {
  overlay: CameraOverlay;
  look: OverlayLook;
}

/** What the camera sees: daylight, or heat with warm things drawn light (white hot) or dark (black hot). */
export type CameraSensor = 'visible' | 'whiteHot' | 'blackHot';

/** Where the camera points, in degrees relative to its mount. */
export interface CameraState {
  /** Clockwise from the mount's heading, -180 to 180. */
  pan: number;
  /** Up is positive, -90 to 90. */
  tilt: number;
  /** Where the camera looks, clockwise from true north, 0 to 360. Answers and feedback always have it. A new mount with an azimuth or elevation points there, whatever its pan and tilt say. */
  azimuth?: number;
  /** Where the camera looks, up from the horizon, -90 to 90. See Azimuth. */
  elevation?: number;
  /** True while the camera holds its azimuth and elevation when the mount turns, like a stabilized camera. Left out otherwise. */
  hold?: boolean;
  /** Horizontal field of view. Smaller is more zoom. */
  fieldOfView: number;
  /** A normal or a thermal camera. */
  sensor: CameraSensor;
  /** The weather that this camera sees. Every camera has its own. Answers about a mount always have it. Live feedback has it the first time and when it changes: left out, it is as before. A new mount without it gets a clear day. */
  weather?: CameraWeather;
}

export interface CameraTelemetry {
  mountId: string;
  /** Pan and tilt are ignored while the camera tracks an entity, so feedback can safely be sent back as telemetry. */
  pan?: number;
  tilt?: number;
  /** Clockwise from true north. With elevation, instead of pan and tilt, and ignored when the message has either of those, or while the camera tracks an entity. */
  azimuth?: number;
  /** Up from the horizon, -90 to 90. See Azimuth. */
  elevation?: number;
  /** True: the camera keeps its azimuth and elevation when the mount turns. False: it turns with the mount again. While it holds, pan and tilt are ignored unless Hold is false in the same message. True is ignored in a message with both kinds of directions, which is feedback that was sent back. */
  hold?: boolean;
  fieldOfView?: number;
}

/** The clouds, the sun and the shadows that one camera sees. Without any of them set, it is a clear day. */
export interface CameraWeather {
  /** Share of the sky with clouds: 0 is clear and 1 is overcast. */
  cloudCover: number;
  /** Height of the clouds in metres above the ellipsoid. Null puts them 1500 m above the ground below the camera. */
  cloudAltitude?: number;
  /** How fast the clouds drift, in metres per second, 0 to 200. */
  cloudSpeed: number;
  /** Where the clouds drift to, in degrees clockwise from north. */
  cloudHeading: number;
  /** Strength of the direct sun: 0 is none, 1 is usual, up to 2. */
  sunlight: number;
  /** Where the sun is, in degrees clockwise from north. Left out, the server's setting Render:SunAzimuth. */
  sunAzimuth?: number;
  /** Degrees of the sun above the horizon, 0 to 90. Left out, the server's setting Render:SunElevation. */
  sunElevation?: number;
  /** How dark the shadows of buildings, entities and clouds are: 0 is none and 1 is full. */
  shadows: number;
}

export interface CreateEntityRequest {
  /** Your own id. The server makes one when it is left out. */
  id?: string;
  name?: string;
  model?: EntityModel;
  coordinates: GeoPosition;
  orientation?: Orientation;
  /** Metres per second. See EntityTelemetry. */
  velocityEnu?: EnuVector;
  /** Left out, the model's usual size. */
  size?: EntitySize;
  /** Paints the body, the clothes or the feathers. Left out, the model's usual colour. */
  color?: string;
  /** Paints the accents, such as rotors or trousers, and leaves Color for all the rest. Left out, the model keeps its own details. The same as Color gives one solid colour. */
  secondaryColor?: string;
  /** What the Classification overlay says, up to 100 characters. Left out, it says what the model is. */
  classification?: string;
  /** What the Text overlay says, up to 100 characters. "\n" starts a new line. */
  text?: string;
  stickToGround?: boolean;
}

export interface CreateMountRequest {
  id?: string;
  name?: string;
  coordinates: GeoPosition;
  orientation?: Orientation;
  camera?: CameraState;
  /** The most zoom, in degrees. Left out, the server's setting Limits:MinFieldOfView. */
  minFieldOfView?: number;
  /** The widest view, in degrees. Left out, the server's setting Limits:MaxFieldOfView. */
  maxFieldOfView?: number;
  /** The furthest pan to the left, -180 to 180. Left out, the camera turns all the way round. */
  minPan?: number;
  /** The furthest pan to the right, -180 to 180. Left out, the camera turns all the way round. */
  maxPan?: number;
  /** The lowest tilt. Left out, the server's setting Limits:MinTilt. */
  minTilt?: number;
  /** The highest tilt. Left out, the server's setting Limits:MaxTilt. */
  maxTilt?: number;
  /** Needed for the custom quality, and only for that one. */
  video?: VideoSettings;
  /** Left out, custom when there are video settings, otherwise the server's setting Video:Default. */
  quality?: VideoQuality;
  /** What the Text overlay of the camera says, up to 100 characters. "\n" starts a new line. */
  text?: string;
}

export interface CreateWorldRequest {
  name?: string;
}

export interface Entity {
  id: string;
  name: string;
  model: EntityModel;
  /** The bottom centre of the model. */
  coordinates: GeoPosition;
  orientation: Orientation;
  /** Metres per second. Null when nobody has sent one. */
  velocityEnu?: EnuVector;
  size: EntitySize;
  /** #RRGGBB that paints the body, the clothes or the feathers. */
  color: string;
  /** #RRGGBB that paints the accents, such as rotors or trousers, and leaves Color for all the rest. Null shows the model's own details. */
  secondaryColor?: string;
  /** What the Classification overlay says. Null says what the model is, such as "Fixed wing drone". */
  classification?: string;
  /** What the Text overlay says. */
  text?: string;
  /** Draw the entity on the terrain, whatever its altitude says. */
  stickToGround: boolean;
  /** Added and removed one at a time, each with its own request. */
  overlays: EntityOverlayState[];
}

/** Server to client: an entity whose position or heading changed, however it was moved (telemetry, the REST API or the server itself). The newest one of each entity is kept, so a slow client gets only the current place. */
export interface EntityFeedbackMessage {
  type: 'entity-feedback';
  time: string;
  id: string;
  coordinates: GeoPosition;
  orientation: Orientation;
}

/** What an entity looks like. Drone is a multirotor, Ship is large and Boat is small. */
export type EntityModel = 'box' | 'vehicle' | 'truck' | 'person' | 'aircraft' | 'drone' | 'ship' | 'sphere' | 'cylinder' | 'boeing737' | 'fixedWingDrone' | 'boat' | 'bigBird' | 'smallBird' | 'personGroup';

/** What can be shown about an entity, in every video that sees it. */
export type EntityOverlay = 'id' | 'position' | 'velocity' | 'boundingBox' | 'classification' | 'text';

export interface EntityOverlayState {
  overlay: EntityOverlay;
  /** The only camera that shows it. Without one, every camera does, except those with an entry of their own for this overlay. */
  mountId?: string;
  look: OverlayLook;
}

/** Metres. */
export interface EntitySize {
  length: number;
  width: number;
  height: number;
}

export interface EntityTelemetry {
  id: string;
  coordinates?: GeoPosition;
  orientation?: Orientation;
  /** Metres per second. It does not move the entity: only coordinates do. Without an orientation in the same message, the entity points along it. */
  velocityEnu?: EnuVector;
}

/** A vector in the local frame, such as a velocity in metres per second. In JSON it is [east, north, up]. */
export type EnuVector = [east: number, north: number, up: number];

/** Server to client: a message could not be used. */
export interface ErrorMessage {
  type: 'error';
  error: string;
}

/** Server to client: something was added or removed. */
export interface EventMessage {
  type: 'event';
  change: WorldChange;
  id: string;
}

/** Server to client: mounts and cameras that changed. The first one after connecting has them all. */
export interface FeedbackMessage {
  type: 'feedback';
  time: string;
  mounts: MountFeedback[];
}

/** A WGS84 position. In JSON it is [longitude, latitude, altitude], the order of GeoJSON. Altitude is always metres above the ellipsoid, never above sea level. */
export type GeoPosition = [longitude: number, latitude: number, altitude: number];

/** How much lighting work the renderer does. Each step down is faster. */
export type LightingMode = 'flat' | 'sun' | 'entityShadows' | 'fullShadows';

/** A camera on a mount. Moving the mount moves the camera. */
export interface Mount {
  id: string;
  name: string;
  coordinates: GeoPosition;
  orientation: Orientation;
  camera: CameraState;
  /** The entity that the camera keeps in the middle of its picture. Left out when there is none. */
  trackedEntityId?: string;
  /** How far the camera can zoom in and out, in degrees. */
  minFieldOfView: number;
  maxFieldOfView: number;
  /** How far the camera can turn, in degrees relative to its mount. -180 to 180 is all the way round. */
  minPan: number;
  maxPan: number;
  minTilt: number;
  maxTilt: number;
  video: VideoSettings;
  /** The quality that has these video settings, or custom when none has. */
  quality: VideoQuality;
  streams: StreamAddresses;
  /** What the Text overlay of the camera says. */
  text?: string;
  /** Added and removed one at a time, each with its own request. */
  overlays: CameraOverlayState[];
}

export interface MountFeedback {
  id: string;
  coordinates: GeoPosition;
  orientation: Orientation;
  /** While the camera tracks an entity, the pan and tilt of the last video frame. */
  camera: CameraState;
  /** The entity that the camera tracks. Left out when there is none, also after the entity was removed or somebody turned the camera. */
  trackedEntityId?: string;
}

export interface MountTelemetry {
  id: string;
  coordinates?: GeoPosition;
  orientation?: Orientation;
}

/** Attitude in degrees. */
export interface Orientation {
  /** Clockwise from true north. */
  heading: number;
  /** Nose up is positive. */
  pitch: number;
  /** Right side down is positive. */
  roll: number;
}

/** How an overlay looks. What is left out of a request gets its usual value. */
export interface OverlayLook {
  /** Of the text or the lines, #RRGGBB. Usually green. */
  color?: string;
  /** Behind the text, #RRGGBB. Usually black. */
  background?: string;
  /** 0 has no background and 1 hides what is behind the text. Usually 0.5. */
  backgroundOpacity?: number;
  /** Of the whole overlay: 0 is invisible and 1 is solid. Usually 1. */
  opacity?: number;
  /** Of the lines, 1 to 20 pixels of a full HD video. Other sizes get the same picture. Usually 2. */
  thickness?: number;
}

/** Client to server: move the camera at a steady speed. It stops by itself after one second, so repeat the message while a button is held. A lost connection then never leaves a camera turning. To pan or tilt ends the tracking of an entity and the holding of an azimuth and elevation, and to zoom does not. */
export interface PtzMessage {
  type: 'ptz';
  mountId: string;
  /** Degrees per second, clockwise. */
  panRate?: number;
  /** Degrees per second, up. */
  tiltRate?: number;
  /** Zoom in per second: 1 halves the field of view every second, -1 doubles it. */
  zoomRate?: number;
}

export interface ServerStatus {
  /** Share of the time in use, 0 to 1: the higher one of the processor's and the graphics card's. */
  renderLoad: number;
  /** Share of the render thread's time in use, 0 to 1. */
  cpuLoad: number;
  /** Share of the graphics card's time that SimFeed's drawing uses, 0 to 1. Video encoding is not in it. */
  gpuLoad: number;
  /** True when new streams are refused. */
  atLimit: boolean;
  /** 0 is the configured quality. Higher means that the server has scaled down to keep up. */
  qualityReduction: number;
  lighting: LightingMode;
  /** Internal resolution compared with the video resolution. */
  renderScale: number;
  encoder: string;
  gpu: string;
  worlds: number;
  activeStreams: number;
  maxActiveStreams: number;
  sceneTiles: number;
  pendingTiles: number;
  sceneMemoryMb: number;
  processMemoryMb: number;
  streams: StreamStatus[];
}

export interface StreamAddresses {
  rtsp: string;
  /** WebRTC playback address (WHEP protocol). */
  webRtc: string;
}

export interface StreamStatus {
  mountName: string;
  viewers: number;
  framesPerSecond: number;
  targetFramesPerSecond: number;
  /** Average time per frame that the processor needs to prepare it and to read the last one back. */
  cpuMilliseconds: number;
  /** Average time per frame that the graphics card needs to draw it. */
  gpuMilliseconds: number;
  /** The slowest frame of the last second on the graphics card. */
  slowestGpuMilliseconds: number;
  /** Frames that the encoder was too slow to take. */
  droppedFrames: number;
}

/** Client to server: live movement. Send as often as needed, with as many items as needed. */
export interface TelemetryMessage {
  type: 'telemetry';
  entities?: EntityTelemetry[];
  mounts?: MountTelemetry[];
  cameras?: CameraTelemetry[];
}

export interface TerrainHeight {
  /** Ground height in metres above the ellipsoid. Use this for positions. */
  groundAltitude: number;
  /** Ground height in metres above mean sea level (EGM96). */
  groundAboveSeaLevel: number;
  /** Height of the geoid above the ellipsoid. */
  geoidUndulation: number;
}

/** What a camera should track: an entity, or whatever is at a place in its picture. */
export interface TrackRequest {
  entityId?: string;
  /** Instead of an entity: from the left edge of the picture, 0, to the right edge, 1. Somebody has to be watching the video. */
  x?: number;
  /** From the top edge of the picture, 0, to the bottom edge, 1. */
  y?: number;
}

/** Only the values that are present change. */
export interface UpdateCameraRequest {
  pan?: number;
  tilt?: number;
  /** Clockwise from true north. Instead of pan and tilt: the camera turns there, with the orientation that the mount has now. With only one of azimuth and elevation, the other stays. */
  azimuth?: number;
  /** Up from the horizon, -90 to 90. See Azimuth. */
  elevation?: number;
  /** True: the camera keeps its azimuth and elevation when the mount turns. False: it turns with the mount again. A new pan or tilt also ends it, unless Hold is true in the same request. */
  hold?: boolean;
  fieldOfView?: number;
  sensor?: CameraSensor;
  weather?: UpdateWeatherRequest;
}

/** Only the values that are present change. */
export interface UpdateEntityRequest {
  name?: string;
  model?: EntityModel;
  coordinates?: GeoPosition;
  orientation?: Orientation;
  /** Metres per second. See EntityTelemetry. */
  velocityEnu?: EnuVector;
  size?: EntitySize;
  /** Paints the body, the clothes or the feathers. "" goes back to the model's usual colour. */
  color?: string;
  /** Paints the accents, such as rotors or trousers, and leaves Color for all the rest. "" brings the model's own details back. */
  secondaryColor?: string;
  /** What the Classification overlay says, up to 100 characters. "" goes back to what the model is. */
  classification?: string;
  /** What the Text overlay says, up to 100 characters. "\n" starts a new line, and "" takes the text off. */
  text?: string;
  stickToGround?: boolean;
}

export interface UpdateMountRequest {
  name?: string;
  coordinates?: GeoPosition;
  orientation?: Orientation;
  /** Needed for the custom quality, and only for that one. */
  video?: VideoSettings;
  /** A stream that is running changes at once. Left out, custom when there are video settings, otherwise it stays. */
  quality?: VideoQuality;
  /** What the Text overlay of the camera says, up to 100 characters. "\n" starts a new line, and "" takes the text off. */
  text?: string;
}

/** Only the values that are present change. */
export interface UpdateWeatherRequest {
  cloudCover?: number;
  cloudAltitude?: number;
  cloudSpeed?: number;
  cloudHeading?: number;
  sunlight?: number;
  sunAzimuth?: number;
  sunElevation?: number;
  shadows?: number;
}

/** The server's settings Video:Low, Medium and High say what size, frame rate and bitrate each has. Custom is for video settings of your own. */
export type VideoQuality = 'low' | 'medium' | 'high' | 'custom';

export interface VideoSettings {
  width: number;
  height: number;
  frameRate: number;
  bitrateKbps: number;
}

/** One isolated session. Its id is a secret: whoever has it can see and change the world. */
export interface World {
  id: string;
  name: string;
  createdAt: string;
  entities: Entity[];
  mounts: Mount[];
}

export type WorldChange = 'entityAdded' | 'entityRemoved' | 'mountAdded' | 'mountRemoved' | 'worldRemoved';
