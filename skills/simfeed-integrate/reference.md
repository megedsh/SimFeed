# SimFeed API in short

All bodies are JSON. Errors answer with `{"error": "…"}`. There is no authentication.

## Requests

| Address | Methods |
| --- | --- |
| `/api/status` | GET |
| `/api/terrain?latitude=&longitude=` | GET: `groundAltitude`, `groundAboveSeaLevel`, `geoidUndulation` |
| `/api/worlds` | POST `{"name": "Exercise 1"}` |
| `/api/worlds/{world}` | GET, DELETE |
| `…/entities`, `…/entities/{id}` | GET, POST, PATCH, DELETE |
| `…/mounts`, `…/mounts/{id}` | GET, POST, PATCH, DELETE |
| `…/mounts/{id}/camera` | PATCH: `pan`, `tilt` or `azimuth`, `elevation`; `hold`, `fieldOfView`, `sensor`, `weather` |
| `…/mounts/{id}/tracking` | PUT `{"entityId": "…"}`, DELETE |
| `…/entities/{id}/overlays/{overlay}` | PUT, DELETE: `id`, `position`, `velocity`, `boundingBox`, `classification`, `text` |
| `…/mounts/{id}/overlays/{overlay}` | PUT, DELETE: `fieldOfView`, `position`, `height`, `direction`, `hud`, `text` |
| `…/mounts/{id}/snapshot.jpg` | GET |

## Entity

```json
{ "id": "truck-1", "name": "Truck 1", "model": "truck", "coordinates": [9.52, 47.14, 505],
  "orientation": { "heading": 90, "pitch": 0, "roll": 0 }, "velocityEnu": [15, 0, 0], "stickToGround": true }
```

`model`: `box`, `sphere`, `cylinder`, `vehicle`, `truck`, `boeing737`, `aircraft`, `drone`, `fixedWingDrone`, `ship`,
`boat`, `bigBird`, `smallBird`, `person`, `personGroup`. Also optional: `size` (`length`, `width`, `height` in metres),
`color`, `secondaryColor` (`#RRGGBB`), `classification`, `text`. An id has up to 64 letters, digits, dashes and underscores.

## Mount with its camera

```json
{ "id": "cam", "coordinates": [9.52, 47.14, 600], "orientation": { "heading": 0, "pitch": 0, "roll": 0 },
  "camera": { "pan": 0, "tilt": -20, "fieldOfView": 40, "sensor": "visible" }, "quality": "medium" }
```

`pan` and `tilt` are relative to the mount. `sensor`: `visible`, `whiteHot`, `blackHot`. `quality`: `low`, `medium`,
`high`, or `custom` with `video` (`width`, `height`, `frameRate`, `bitrateKbps`). The answer has
`streams.rtsp` and `streams.webRtc` (a WHEP address).

## WebSocket: `/ws/worlds/{world}`

To the server:

```json
{ "type": "telemetry",
  "entities": [{ "id": "truck-1", "coordinates": [9.52, 47.14, 505], "orientation": { "heading": 90, "pitch": 0, "roll": 0 }, "velocityEnu": [15, 0, 0] }],
  "mounts": [{ "id": "cam", "coordinates": [9.52, 47.14, 600], "orientation": { "heading": 0, "pitch": 0, "roll": 0 } }],
  "cameras": [{ "mountId": "cam", "pan": 10, "tilt": -20, "fieldOfView": 40 }] }
{ "type": "ptz", "mountId": "cam", "panRate": 20, "tiltRate": 0, "zoomRate": 0 }
```

A `ptz` movement stops after one second, so repeat it while a button is held.

From the server:

- `feedback`: `time`, `mounts` with `coordinates`, `orientation`, `camera`, `trackedEntityId`. The first one has all
  mounts, later ones only those that changed. A `trackedEntityId` or `hold` that is left out has ended.
- `entity-feedback`: `time`, `id`, `coordinates`, `orientation`.
- `event`: `change` (`entityAdded`, `entityRemoved`, `mountAdded`, `mountRemoved`, `worldRemoved`) and `id`.
- `error`: `error`.

## Video

- **RTSP:** `rtsp://<server>:8554/{world}_{mount}`.
- **WebRTC in a web page:** `VideoPlayer` of the TypeScript client, any WHEP player with `streams.webRtc`, or a frame
  with `http://<server>:8080/player.html#world={world}&mount={mount}`.
