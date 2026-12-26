# SimFeed guide

A C# service that renders live video of the real world for training and simulation. Put a camera anywhere on Earth, on a
fixed or moving mount, and watch it over WebRTC or RTSP. The world comes from OpenStreetMap and open elevation data, and
your own vehicles, aircraft, people and ships move through it.

- **Worlds:** every user or exercise gets an isolated world with its own entities and cameras.
- **Cameras:** a camera sits on a mount. Move the mount, and pan, tilt and zoom the camera.
- **Telemetry:** positions go in over a WebSocket, and mounts and cameras report back on it.
- **Video on demand:** a camera is only rendered while somebody watches it.
- **Heights:** every height in the API is in metres above the WGS84 ellipsoid. Elevation data above sea level is converted with EGM96.

SimFeed draws a clean 3D model of the world from map data, not photorealistic video: terrain, plain building blocks, roads, water and forests as flat colours.

## Run it

You need the .NET 10 SDK or later, a graphics card with OpenGL 4.5, and ffmpeg. On Linux it also works [without a graphics card](#without-a-graphics-card).

```
tools/get-tools.ps1                          # Windows. On Linux: tools/get-tools.sh, or install ffmpeg
dotnet run -c Release --project src/SimFeed.Server
```

Open <http://localhost:8080> for the demo page. Choose "add a camera" and click on the map. The page shows the video of
one camera at a time, and has the controls of the tester below except the samples and RTSP. In a browser, C moves a camera
down instead of Ctrl, because Ctrl+W closes the page.

To install it, publish for one system: about 35 MB, and ffmpeg. Use `linux-x64` for Linux.

```
dotnet publish src/SimFeed.Server -c Release -r win-x64 --self-contained false -o publish
```

On Linux without a screen, the server uses EGL.

On Windows there is also a desktop tester with the video of every camera, a map and a WebRTC player: `dotnet run --project clients/SimFeed.Tester`.
Its Samples panel starts and stops examples, such as planes that land, taxi and take off at Munich airport without end. To add one, see
`clients/SimFeed.Tester/Samples/Sample.cs`. Click a video to select its camera, drag it to pan and tilt, and turn the wheel to zoom.
Double-click an entity in the video to track it, and drag the video or press "Stop tracking" above it to stop. "Stop stream" above a video
disconnects it, and "Start stream" connects it again. W A S D move the selected camera, left Shift and left Ctrl raise and lower it,
Q and E pan, and R and F tilt. "Movement speed with the keys" in the Selected panel sets how fast it moves, from 3.6 to 1800 km/h.
To fly a drone yourself, choose "Drone to fly" and double-click on the map, or start the sample "Manhattan". The same keys then fly the drone,
and its camera follows it as in a third-person game. The arrows turn and climb too, Space is faster, and dragging the video and turning the wheel
move the camera around the drone. When you select another camera, the drone hovers until you select its own camera again.
Select an entity to change its width, height and length in metres. An empty field goes back to the usual size.
It needs the WebView2 runtime, which Windows 11 has. With `--demo <folder>` it runs by itself and saves pictures. Add
`--sample "Munich airport traffic"` to choose what it shows. `tools\run-tester.cmd` builds and starts the server and the tester together.

To save pictures from a running stream, use `tools/grab-frames.ps1` or `tools/grab-frames.sh`.

## Use it

Your AI coding assistant can help you run SimFeed, connect your simulator and test it: see [AI skills](ai-skills.md).

The server has the documentation of the API at <http://localhost:8080/docs/>, and the same on the web at <https://megedsh.github.io/SimFeed/>: every message, its fields, and pictures of what it changes.

C# (`src/SimFeed.Client`, .NET Framework 4.7.2 and later):

```csharp
using var client = new SimFeedClient("http://localhost:8080");
var world = await client.CreateWorldAsync("Exercise 1");
var ground = await client.GetTerrainAsync(47.14, 9.52);
var mount = await client.AddMountAsync(world.Id, new() { Name = "Drone", Coordinates = new(47.14, 9.52, ground.GroundAltitude + 80) });
Console.WriteLine(mount.Streams.Rtsp);

using var live = client.Connect(world.Id);
live.Feedback += f => Console.WriteLine(f.Mounts[0].Camera.Pan);
await live.StartAsync();
await live.MoveMountAsync(mount.Id, new(47.141, 9.52, ground.GroundAltitude + 80), new(heading: 90));
await live.PointCameraAsync(mount.Id, tilt: -30);
```

TypeScript (`clients/typescript`):

```ts
const client = new SimFeedClient('http://localhost:8080');
const world = await client.createWorld('Exercise 1');
const { groundAltitude } = await client.terrain(47.14, 9.52);
const mount = await client.addMount(world.id, { coordinates: [9.52, 47.14, groundAltitude + 80] });
new VideoPlayer(document.querySelector('video')!, mount.streams.webRtc);

const live = client.connect(world.id);
live.on('feedback', f => console.log(f.mounts));
live.moveMount(mount.id, [9.52, 47.141, groundAltitude + 80]);
```

`player.html#world=…&mount=…` on the server shows only the video of one camera, for a frame or a WebView.

### Point by azimuth and elevation

Pan and tilt are relative to the mount. To say where the camera looks in the world, send an azimuth, clockwise from true
north, and an elevation above the horizon:

```
PATCH /api/worlds/{world}/mounts/{mount}/camera     { "azimuth": 135, "elevation": -20 }
PATCH /api/worlds/{world}/mounts/{mount}/camera     { "azimuth": 135, "elevation": -20, "hold": true }
PATCH /api/worlds/{world}/mounts/{mount}/camera     { "hold": false }
```

Over the WebSocket, the same fields go in `cameras` of a `telemetry` message. In C#: `AimCameraAsync`.

- Without `hold`, the camera turns there once, and then turns with its mount as usual.
- With `"hold": true` it keeps looking there while the mount turns, like a stabilized camera. `hold` alone keeps the
  direction that it has now. A new azimuth or elevation moves the held direction. Outside `minPan` to `maxTilt`, the camera
  stops at the closest place, and goes on when the direction is in reach again.
- It holds until `"hold": false`, until the camera tracks an entity, a `ptz` message pans or tilts it, or a pan or tilt
  comes in `PATCH …/camera`.
- A `telemetry` message with `pan` or `tilt` ignores its `azimuth` and `elevation`, and while the camera holds, also its
  `pan` and `tilt` unless it has `"hold": false`. So feedback can still be sent back as telemetry. `PATCH` refuses a request
  with both.
- The feedback and every mount have the `azimuth` and `elevation` that the camera looks at, and `"hold": true` while it holds.

### Track an entity

A camera can keep an entity in the middle of its picture. The server pans and tilts it while the entity, the mount or both
move, as far as `minPan`, `maxPan`, `minTilt` and `maxTilt` allow. The zoom stays yours.

```
PUT    /api/worlds/{world}/mounts/{mount}/tracking    { "entityId": "truck-1" }
PUT    /api/worlds/{world}/mounts/{mount}/tracking    { "x": 0.4, "y": 0.6 }
DELETE /api/worlds/{world}/mounts/{mount}/tracking
```

The second form tracks what is at that place in the video, such as where the user clicked, from the upper left corner (0, 0)
to the lower right one (1, 1). Somebody has to be watching the camera for that. In C#: `TrackAsync`, `TrackAtAsync` and `StopTrackingAsync`.

The live feedback then has the new pan and tilt of the camera, for your own simulator:

```json
{ "type": "feedback", "time": "...", "mounts": [{ "id": "cam", "coordinates": [9.52, 47.14, 600], "orientation": { "heading": 90, "pitch": 0, "roll": 0 },
  "camera": { "pan": 12.4, "tilt": -8.1, "fieldOfView": 20, "sensor": "visible" }, "trackedEntityId": "truck-1" }] }
```

While somebody watches, they are the pan and tilt of the last video frame. Without a viewer they come from the newest telemetry.
Then the server does not know the ground, so send the real altitude also for an entity with `stickToGround`. Otherwise the tilt is wrong.

- Your simulator can send the pan and tilt back as `telemetry`. They are ignored while the camera tracks, and so never end the tracking.
- Tracking ends with `DELETE`, with a pan or tilt in a `ptz` message or in `PATCH …/camera`, and when the entity is removed.
  The next feedback has no `trackedEntityId`, and the camera stays where it is.

### Thermal camera

A camera's `sensor` is `visible`, `whiteHot` or `blackHot`. Set it when the mount is added, or change it while the video runs:

```
PATCH /api/worlds/{world}/mounts/{mount}/camera    { "sensor": "whiteHot" }
```

The thermal picture is made to look right, not simulated: there are no real temperatures or time of day. Sky,
water and plants are cool, paving and roofs warmer, some windows are lit from inside, and entities are warm. The sun
(`Render:SunAzimuth`, `SunElevation`) warms what it shines on. Overlays and credits keep their colours.

### Video quality

A camera's `quality` is `low`, `medium`, `high` or `custom`. Set it when the mount is added, or change it while the video runs:

```
PATCH /api/worlds/{world}/mounts/{mount}    { "quality": "low" }
PATCH /api/worlds/{world}/mounts/{mount}    { "quality": "custom", "video": { "width": 800, "height": 600, "frameRate": 20, "bitrateKbps": 2000 } }
```

| Quality | Size | Frame rate | Bitrate |
| --- | --- | --- | --- |
| `low` | 640×360 | 15 fps | 0.6 Mbps |
| `medium` | 1280×720 | 25 fps | 3 Mbps |
| `high` | 1920×1080 | 30 fps | 12 Mbps |
| `custom` | from `video` | from `video` | from `video` |

The settings `Video:Low`, `Medium` and `High` change these numbers. `custom` needs `video` with all four numbers, and
the other qualities refuse it. `video` without a `quality` is `custom` too. A mount without either gets `Video:Default`.
Answers about a mount always have both. Their `quality` is `custom` only when the numbers are not those of another one.
A running stream changes at once and its viewers stay connected, but an RTSP player that cannot change its picture size has to connect again.

### Weather

Every camera has its own weather, so two cameras in one world can differ. Set it when the mount is added, or change it
while the video runs. Only the values that are present change:

```
PATCH /api/worlds/{world}/mounts/{mount}/camera    { "weather": { "cloudCover": 0.5, "sunlight": 0.8, "shadows": 1 } }
```

| Value | Meaning | Usual |
| --- | --- | --- |
| `cloudCover` | Share of the sky with clouds, 0 to 1 | 0 |
| `cloudAltitude` | Height of the clouds in metres above the ellipsoid | 1500 m above the ground below the camera |
| `cloudSpeed`, `cloudHeading` | Drift in metres per second, and where to, in degrees from north | 0, 0 |
| `sunlight` | Strength of the direct sun, 0 to 2 | 1 |
| `sunAzimuth`, `sunElevation` | Where the sun is, in degrees. Elevation 0 to 90 | `Render:SunAzimuth`, `SunElevation` |
| `shadows` | How dark the shadows of buildings, entities and clouds are, 0 to 1 | 1 |

Once `cloudAltitude` is set, it stays. For the automatic height again, add the mount again without it. Answers about a
mount always have the whole `weather`. Live feedback has it the first time and when it changes.

The clouds are one flat layer, seen from below and from above, and they shade the ground. Sunlight and shadows have no
effect when the lighting is `Flat`. Shadows of buildings and entities also need `EntityShadows` or `FullShadows`.

### Coordinates and velocities

`"coordinates": [longitude, latitude, altitude]` has the order of GeoJSON, with the altitude in metres above the WGS84
ellipsoid. `"velocityEnu": [east, north, up]` is in metres per second. In C#, `GeoPosition` and `EnuVector` have named
values, so the order cannot be mixed up. A velocity never moves an entity: only new coordinates do. Without an
orientation, the entity points along its velocity.

### Entity models

`box`, `sphere`, `cylinder`, `vehicle`, `truck`, `boeing737`, `aircraft`, `drone` (a multirotor), `fixedWingDrone`, `ship`
(large), `boat` (small), `bigBird`, `smallBird`, `person` and `personGroup`. Each has its usual size, which `size` replaces.
`color` paints the body, the clothes or the feathers, and the model keeps its own details. With `secondaryColor`, the whole
model has just those two colors: the second one paints the rotors, the wing tips, a boat's decks or the trousers. The same
color in both gives one solid color. In an update, `""` brings back the model's usual color or its own details.
`EntityPalette` has colors to choose from:

```csharp
await client.UpdateEntityAsync(world.Id, "drone-1", new() { Color = EntityPalette.Black, SecondaryColor = EntityPalette.Orange });
```

POST and PATCH of an entity accept only the fields of the request and answer 400 to any other. So send only what changes, not the whole entity that GET gives.

### HTTP

| Address | Methods |
| --- | --- |
| `/api/status` | GET: load, limits, frame rates, memory |
| `/api/terrain?latitude=&longitude=` | GET: ground height |
| `/api/tiles/map/{z}/{x}/{y}`, `/api/tiles/streets/{z}/{x}/{y}` | GET: map tiles from the server's store, for the map in a client |
| `/api/worlds` | POST |
| `/api/worlds/{world}` | GET, DELETE |
| `/api/worlds/{world}/entities`, `…/entities/{id}` | GET, POST, PATCH, DELETE |
| `/api/worlds/{world}/mounts`, `…/mounts/{id}` | GET, POST, PATCH, DELETE |
| `…/mounts/{id}/camera` | PATCH: pan and tilt, or azimuth and elevation, hold, field of view, sensor, weather |
| `…/mounts/{id}/tracking` | PUT: keep an entity in the middle. DELETE: stop |
| `…/entities/{id}/overlays/{overlay}` | PUT adds and DELETE removes `id`, `position`, `velocity`, `boundingBox`, `classification` or `text`. With `?mountId=`, only in the video of that camera |
| `…/mounts/{id}/overlays/{overlay}` | PUT adds and DELETE removes `fieldOfView`, `position`, `height`, `direction`, `hud` or `text` |
| `…/mounts/{id}/snapshot.jpg` | GET: a picture straight from the renderer |
| `…/mounts/{id}/whep` | POST: WebRTC (WHEP) |

The body of an overlay request can have any of these, and may be empty: `color` and `background` (`#RRGGBB`),
`backgroundOpacity` and `opacity` (0 to 1), and `thickness` of lines (1 to 20 pixels in full HD). Adding an overlay again
changes how it looks.

`hud` is a simple flight HUD for a camera that flies: airspeed in knots (`KIAS`, without wind), altitude in feet above sea
level, and a horizon with pitch marks. It shows the movement and `orientation` of the mount, so panning or zooming the camera
does not change it. A mount that stands still shows a speed of 0.

An entity's overlay without a `mountId` is in every video. A camera can also have an entry of its own for the same overlay,
which then replaces the common one there. Each is added and removed by itself, and a camera's entries go when it is deleted.

`classification` and `text` show the values of the same names that an entity has. Set them when it is added, or change them
while the video runs. A camera's `text` shows the `text` of its mount in the lower left corner, and works the same way, except
that a line that is too long for the picture is broken. Each can have up to 100 characters, `\n` starts a new line, and `""` takes the value off again. Without a
`classification`, the overlay says what the model is, such as "Fixed wing drone". Without a `text`, there is nothing to show.

```
PATCH /api/worlds/{world}/entities/{entity}               { "classification": "Hostile UAV", "text": "Seen 14:05" }
PUT   /api/worlds/{world}/entities/{entity}/overlays/text { "color": "#FFD040" }
PATCH /api/worlds/{world}/mounts/{mount}                  { "text": "Gibraltar" }
PUT   /api/worlds/{world}/mounts/{mount}/overlays/text    { "color": "#FFFFFF", "background": "#203040" }
```

Letters come from the fonts of the server's computer, and one that no font has is a question mark. Hebrew is written from
right to left. Scripts whose letters join or combine, such as Arabic and Hindi, are not written correctly.

`minFieldOfView` and `maxFieldOfView` of a new mount limit its zoom, in degrees. Without them it gets the server's limits.
`minPan`, `maxPan`, `minTilt` and `maxTilt` limit how far it turns, relative to the mount.

RTSP is at `rtsp://host:8554/{world}_{mount}`. The `streams` of a mount have both addresses.

### WebSocket

Connect to `/ws/worlds/{world}`. Messages are JSON with a `type`; `src/SimFeed.Contracts/Messages.cs` describes them all.

```json
{ "type": "telemetry", "entities": [{ "id": "truck-1", "coordinates": [9.52, 47.14, 505], "orientation": { "heading": 90, "pitch": 0, "roll": 0 } }] }
{ "type": "ptz", "mountId": "cam", "panRate": 20 }
```

An entity that moves, however it was moved (telemetry, the REST API or a sample), comes back as an `entity-feedback` message
with its new `coordinates` and `orientation`. Each entity has one `entity-feedback` after connecting, and then one for each change:

```json
{ "type": "entity-feedback", "time": "...", "id": "truck-1", "coordinates": [9.52, 47.14, 505], "orientation": { "heading": 90, "pitch": 0, "roll": 0 } }
```

In C#: `live.EntityFeedback`. In TypeScript: `live.on('entityFeedback', …)`. The `feedback` message still has only mounts.

A client that does not keep up gets only the newest state of each mount and of each entity, and the last event about each entity.

## Setup

The server reads its configuration when it starts, so restart it after a change.

### Where the settings are

- `appsettings.json` has all the usual values, under `SimFeed`. It is in `src/SimFeed.Server`, and next to the program in a published server.
- `appsettings.Local.json`, in the same folder, is for one computer and wins over `appsettings.json`. Git ignores it. Write only what differs.
- An environment variable sets one value, with `__` between the levels, such as `SimFeed__Server__Port=9000`. It wins over
  `appsettings.json`, but not over `appsettings.Local.json`.
- A list, such as `Sources`, is combined by position: your first entry replaces the values of the first one, and entries that you do not give stay.

A server for other computers on the network, with its tiles in another folder, needs this `appsettings.Local.json`:

```json
{
  "SimFeed": {
    "Server": { "BindAddress": "0.0.0.0" },
    "DataDirectory": "D:/simfeed-data",
    "UserAgent": "MyTrainer/1.0 (you@example.com)"
  }
}
```

Then open TCP 8080 (API), TCP 8554 (RTSP) and UDP 8189 (WebRTC) in the firewall. There is no login, so see [Good to know](#good-to-know).

### Settings

All are under `SimFeed`.

| Setting | Meaning |
| --- | --- |
| `Server:BindAddress` | `127.0.0.1` serves this computer only, `0.0.0.0` every network, and another address the network that it belongs to |
| `Server:AllowedOrigins` | Web applications on other addresses that may use the API |
| `Streaming:RtspPort`, `WebRtcUdpPort` | TCP 8554 and UDP 8189. Open them in the firewall for other computers |
| `Streaming:PublicAddresses` | The public IP address, when the server is behind NAT |
| `Elevation:DtedDirectory` | A folder of DTED level 0, 1 or 2 files. They are used where they exist and blend into the open data elsewhere |
| `Elevation:RemoveBuildings` | Most elevation data includes the buildings. This estimates the ground below them. Turn it off for data that is bare ground already |
| `Render:Simple` | `Auto`, `On` or `Off`: a simpler picture for a server without a graphics card. See below |
| `Render:SimpleLevel` | `Detailed`, `Boxes`, `LargeBoxes` or `Ground`: the best level of that picture |
| `Render:Lighting` | `Flat`, `Sun`, `EntityShadows` or `FullShadows`, from fast to slow |
| `Render:Antialiasing`, `Detail`, `SceneMemoryMb` | Quality and graphics memory |
| `Render:KeepSceneSeconds` | How long the map stays in memory after the last viewer left (120) |
| `Render:VisibilityKm` | Where haze hides everything. Nothing further away is loaded |
| `Map:Sources`, `Imagery:Sources`, `Elevation:Sources` | Where tiles come from, in order. See below |
| `Streets:Sources` | The street map in the tester, in pictures. The video does not use it |
| `Map:CacheDays`, `Streets:CacheDays`, `Imagery:CacheDays` | How long a tile is used without asking again when its server does not say (30, 7 and 365) |
| `Map:BuildingTypesUrl` | The Overpass server that says what buildings are for, and what roofs they have. Empty turns it off. See below |
| `Imagery:Enabled`, `Strength` | Colours of the ground from satellite pictures, and how strong, 0 to 1 |
| `Render:FinestZoom` | 14 to 19. Each step doubles the detail of the ground and roads close to the camera |
| `Render:Trees`, `TreeDensity` | Trees on or off, and how many: 1 is normal, 0.5 is half |
| `Render:BuildingWindows`, `RoadMarkings` | Windows and lane lines on or off |
| `Render:RoofShapes` | Roofs in their shape, such as gabled or hipped, or all flat (`true`). See [below](#building-types-roofs-and-bridges) |
| `Video:Default`, `Low`, `Medium`, `High` | Size, frame rate and bitrate of a camera without its own, and of each quality |
| `Video:Minimum`, `Maximum` | The limits for them |
| `Loading:Message`, `MaximumSeconds` | The message in the video until the place of a camera is loaded. 0 seconds turns it off |
| `Limits` | Worlds, entities, mounts, streams, viewers, zoom and tilt |
| `Limits:IdleWorldHours` | A world that nobody uses for this long is removed: no request, WebSocket or viewer. 24, and 0 keeps worlds |
| `ThroughputLogSeconds` | How often the log says how much goes through each camera, client and tile loader. 10, and 0 turns it off |
| `Server:Port` | The port of the API and web pages (8080) |
| `Server:FeedbackMilliseconds` | How often live feedback is sent (100) |
| `DataDirectory` | Where downloaded tiles are kept (`data`) |
| `UserAgent` | The name that the server gives to tile servers. Set it to your product, with a contact address |
| `Streaming:StunServers` | STUN servers for WebRTC viewers outside the local network |
| `Video:Encoder`, `FfmpegPath` | `auto` or an ffmpeg H.264 encoder, and where ffmpeg is |
| `Video:IdleSeconds` | A stream stops this long after its last viewer left (15) |
| `Render:SunAzimuth`, `SunElevation` | Where the sun is, unless a camera's weather says (220 and 48 degrees) |

When rendering takes too long, the server lowers the quality step by step: lighting, antialiasing, sharpness, then frame
rate. `/api/status` shows the step. When nothing is left to lower, new cameras are refused.

### Satellite imagery

SimFeed uses satellite pictures only for colour: of the ground, the fields and the trees. The shapes of buildings, roads and
water still come from the map, and heights from the elevation data, so the pictures are not laid over the world as a photograph.
`Imagery:Strength` sets how much of the colour comes from them. With `"Imagery": { "Enabled": false }`, or where a picture is
missing, the ground has drawn colours, and no imagery license is needed.

The built-in source is Sentinel-2 cloudless 2016. To use another one, such as your own aerial photos, see below.

### Without a graphics card

On Linux, Mesa's software renderer (`libegl1` and `libgl1-mesa-dri`) draws on the processor. SimFeed notices that, and draws a
simpler picture without shadows and antialiasing. It has four levels. Under load the server goes to a faster one by itself,
then to a less sharp picture, and halves the frame rate only at the very end. All cameras have the same level.

![The four levels over Munich](images/cpu-levels.jpg)

| `Render:SimpleLevel` | What the picture has | One frame at 640×360 | At 1280×720 |
| --- | --- | --- | --- |
| `Detailed` | Everything, with coarser ground, trees, clouds and far buildings | 39 to 55 ms | 88 to 103 ms |
| `Boxes` | Buildings as plain boxes. No trees, clouds, windows or reflections | 8 to 23 ms | 26 to 43 ms |
| `LargeBoxes` | Only the boxes that are large in the picture | 7 to 16 ms | 21 to 32 ms |
| `Ground` | The ground, the roads and the entities | 6 to 8 ms | 20 ms |

`Render:SimpleLevel` is the best level that is used. Set it to `Boxes` for a picture that changes less. `Lighting` above `Sun`
and `Antialiasing` have no effect. `Render:Simple` `Off` keeps the full picture, which takes more than ten times as long as
`Detailed`, and `On` shows the simple one on a graphics card.

Live video at 25 fps on four cores of a 2.3 GHz server, encoding included, after the place has loaded:

| Cameras | Munich or mountains | Manhattan |
| --- | --- | --- |
| 1 at 1280×720 | 25 fps, `Boxes` | 25 fps, `LargeBoxes` |
| 1 at 1920×1080 | 25 fps, `Ground` at half sharpness (Munich) | 24 to 25 fps, `Ground`, less sharp |
| 4 at 640×360 | 24 to 25 fps, `Boxes` in the mountains, `LargeBoxes` in Munich | about 21 fps, `Ground` |
| 2 at 1280×720 | 24 to 25 fps, `Ground` (Munich) | 16 to 20 fps, `Ground` |

While a new place loads, the video can be slower for some seconds. Full HD at 30 fps, the usual `Video:Default`, is a lot for a
processor, so choose a smaller one. On Windows, there is no software renderer with OpenGL 4.5.

### Tile sources

Each kind of data has a list of sources. SimFeed asks them in order and takes the first one that has the tile:

```json
"Imagery": {
  "Sources": [
    { "Name": "my-photos", "Url": "D:/photos/{z}/{x}/{y}.jpg", "MaxZoom": 19, "Credit": "My photos" },
    { "Name": "sentinel2-2016", "Url": "https://tiles.maps.eox.at/wmts/1.0.0/s2cloudless_3857/default/g/{z}/{y}/{x}.jpg", "MaxZoom": 13, "Credit": "..." }
  ]
}
```

- `Url` is a server or a folder. The map needs OpenMapTiles vector tiles, and elevation needs Terrarium tiles.
- A source that does not answer is left alone for 20 seconds, and longer if it keeps failing. Its stored tiles are still used.
- If no source has a tile, a larger one around it is used. Without any, the ground is flat or plain, and the video goes on.
- DTED files, from `Elevation:DtedDirectory`, come before the elevation sources and blend into them at the edges.
- Check that a source's terms allow your use, and put the credit it asks for in `Credit`. It is shown in the video.

`"KeepOnDisk": false` keeps the tiles of a source in memory only, for servers that do not allow storing them. Settings for
one computer, such as a source for tests, go into `src/SimFeed.Server/appsettings.Local.json`. Git ignores that file.

### How tiles are kept

Every tile is kept in `data` and used for as long as its server allows (`Cache-Control`, `Expires`). After that, SimFeed asks
the server if it changed (`ETag`, `Last-Modified`), and downloads only what did. Where the
server allows it (`stale-while-revalidate`), the old tile is shown meanwhile. If the server is slow or away, the old tile
is used. A server that asks to wait (`Retry-After`) is not asked again before that time, or for an hour at most.

Maps in clients can use the same tiles: `/api/tiles/map/{z}/{x}/{y}` has the vector tiles of `Map:Sources`, and
`/api/tiles/streets/{z}/{x}/{y}` the pictures of `Streets:Sources`. The demo page and the tester do. Such a map has to show
the credit of the source itself.

OpenStreetMap's [tile policy](https://operations.osmfoundation.org/policies/tiles/) asks a server like this one to say who
runs it. Before other people use yours, set `UserAgent` to a name with a web address or an email address.

### Building types, roofs and bridges

Bridges come from the same two places. The map says which roads and railways are on a bridge, and which one is above the
other, but not how high. SimFeed estimates that from what is below, from the towers, and from how steep a road can be. Tall
buildings that a bridge goes through become its towers. OpenStreetMap's `bridge:structure` says whether they carry cables, and
without it the shape decides. A bridge that it calls an arch gets arches under its deck, or, between two towers, one high arch
that the deck hangs from. An entity with `stickToGround` drives over a bridge when it points along it, and otherwise
passes below. Ships and boats always pass below. `/api/terrain` gives the ground, not the bridge.

Windows depend on what a building is for: houses have few, towers have bands of glass, and churches, stadiums, halls, shops
and car parks each have their own. The map tiles have only the shapes of buildings, so SimFeed asks OpenStreetMap about those
near a camera, through an Overpass server. Answers stay on disk like the tiles. Until one is there, or when the server
does not answer, the type is guessed from the shops, churches and districts in the map tiles, and from the building's size.

The same answers say what roofs the buildings have. SimFeed draws the `roof:shape` values `gabled`, `hipped`, `half-hipped`,
`gambrel`, `mansard`, `saltbox`, `skillion`, `round`, `pyramidal`, `cone`, `dome` and `onion`, in the `roof:colour` if there is one. The
height comes from `roof:height`, `roof:angle` or `roof:levels`. Most roofs have none of these, so then it is a guess from the width of
the building, and the building as a whole does not get higher. A `skillion` roof also needs a `roof:direction`. All other roofs are
flat, and so are those of buildings with a courtyard or the shape of an L. A roof as high as its building makes a pyramid, as at
Giza. Until the answer is there, every roof is flat and a pyramid is a box.

A roof has its shape only where it is large enough in the picture to notice, about two rows in full HD, so distant towns cost no more
to draw. Set `Render:RoofShapes` to `false` for flat roofs everywhere. Pyramids stay, because there the roof is the building.

Some buildings are mapped in parts, with an outline of the whole that the map tiles mark as hidden in 3D. SimFeed draws such an
outline after all when none of its parts reach the ground and they start at the height where it ends, or when it has no parts.
Otherwise the parts would float.

The built-in address is the public server of the OpenStreetMap community. It is meant for small personal use, not for
products or many users. For those, run your own Overpass server or set `Map:BuildingTypesUrl` to `""`.

## Good to know

- **For a product, get a license for the map tiles that you use,** and check every other data source. See [Licenses](#licenses).
- **There is no login.** A world's id is long and random, and whoever has it can use that world. Put a proxy with HTTPS and a login in front before serving it to the internet.
- The RTSP library and WebRTC always listen on every network. With `BindAddress` `127.0.0.1`, RTSP players on other computers are refused. With the address of one network, the API stays on it, but whoever has a video's address can play it from the others.
- Worlds are kept in memory and are gone after a restart, or after a day without use.
- WebRTC needs a direct UDP path to the server. There is no TURN support yet.
- Map and elevation tiles are kept in `data`. A place needs the internet the first time it is seen.
- Windows 10 has no TLS 1.3, and the built-in satellite server needs it. There, use a local folder or another server in
  `Imagery:Sources`, or the ground keeps the drawn colours.

## Develop

```
dotnet test                                  # starts the real server on a free port
dotnet run --project tools/ContractGenerator # after changing src/SimFeed.Contracts
cd clients/typescript && npm install && npm run build
```

`SimFeed.Engine` holds the worlds, map, terrain, rendering and streaming. `SimFeed.Server` adds HTTP and WebSocket.

## Licenses

### Software

SimFeed is MIT. It uses, among others:

| | License |
| --- | --- |
| EcsSharp, NavigationToolkit, SharpWebRTC, SharpRTSPServer, Silk.NET, SkiaSharp, BouncyCastle, XAML.MapControl | MIT |
| LibTessDotNet | MIT (package), SGI Free Software License B (original code) |
| MapLibre GL JS (demo page) | BSD 3-clause |
| AvalonDock (tester) | Ms-PL |
| SharpMediaFoundationInterop, SharpRTSPClient (tester) | MIT |
| WebView2 (tester) | Microsoft, BSD style |
| ffmpeg, as a separate program | LGPL for the build that `get-tools` downloads. Builds with x264 are GPL |

### Data

**You are responsible for having permission to use every data source that your server uses.** That includes the built-in
ones, a server that you add, and tiles or elevation files on your own disk. SimFeed's MIT license covers its code, not the data.
What follows was read on the providers' pages on 26 December 2026. It is a summary and not legal advice, so read their terms yourself.

| Data | Used for | License and terms | What to watch |
| --- | --- | --- | --- |
| OpenStreetMap | Roads, buildings, water, forests | [ODbL](https://www.openstreetmap.org/copyright) | Credit OpenStreetMap. A database that you make from the data must stay under ODbL |
| [OpenMapTiles](https://github.com/openmaptiles/openmaptiles/blob/master/LICENSE.md) | The layout of the map tiles | BSD 3-clause code, CC BY 4.0 design | Credit OpenMapTiles visibly |
| [OpenFreeMap](https://openfreemap.org) | The built-in map server | [Terms of service](https://openfreemap.org/tos/) | Commercial use is allowed. The terms forbid collecting data in automated ways, except for limited offline downloads. SimFeed fetches tiles by program as cameras need them, so for more than light use, ask them or host your own |
| [Sentinel-2 cloudless](https://cloudless.eox.at) by EOX | Ground colours | [2016 and 2017: CC BY 4.0](https://cloudless.eox.at/license-non-commercial). 2018 and later: CC BY-NC-SA 4.0 | The built-in source is 2016. Later years need a license from EOX for commercial use. Check the credit that EOX [asks for now](https://cloudless.eox.at/documentation/license) |
| [Terrain Tiles](https://registry.opendata.aws/terrain-tiles) | Built-in elevation | [A license and credit for each source](https://github.com/tilezen/joerd/blob/master/docs/attribution.md) | The video shows **no elevation credit** by default. Set `Credit` on the elevation source, or give the credits elsewhere in your product |
| [Overpass](https://wiki.openstreetmap.org/wiki/Overpass_API), overpass-api.de | Building types and bridge types | OpenStreetMap data, ODbL | The public server is for the OpenStreetMap community. Use by commercial apps is against its policy in nearly all cases. Run your own, or set `Map:BuildingTypesUrl` to `""` |
| tile.openstreetmap.org | Street map in client programs, not in the video | [Tile usage policy](https://operations.osmfoundation.org/policies/tiles/) | No offline or bulk downloading. Set `UserAgent`. Access can be withdrawn |
| Esri World Imagery | Not built in. An imagery source that you can add | [Product terms](https://www.esri.com/content/dam/esrisites/en-us/media/legal/product-specific-terms-of-use/e300.pdf), [attribution](https://developers.arcgis.com/documentation/esri-and-data-attribution/static-maps/) | Get a license that covers your use. A tile address that answers is not permission. The terms forbid exporting tiles in bulk and limit use with other software. Set `"KeepOnDisk": false` unless your license allows storing, and credit Esri and its data providers |
| Your own tiles, photos or DTED files | Any of the above | Your agreement with whoever supplied them | Copying a provider's tiles to a folder needs their permission too |

The video shows the `Credit` of every map, imagery and elevation source in use. The credits must stay visible, also in
recordings and pictures that you publish. A map in your own client has to show them itself.
