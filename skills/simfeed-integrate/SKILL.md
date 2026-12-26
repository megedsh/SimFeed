---
name: simfeed-integrate
description: Connect a simulator or training system to the SimFeed API, so its vehicles, aircraft, people and cameras appear in live video. Use when writing or debugging code that talks to a SimFeed server, in any language.
---

# Connect a simulator to SimFeed

The simulator owns the truth: where everything is. SimFeed only draws it and streams what the cameras see.

## Before writing code

Read the user's simulator code and find, or ask for:

- How it stores positions: geodetic, ECEF, or a local frame, and the altitude reference.
- How it stores attitude: units, order, and frame.
- Where its update loop is, and how often it runs.
- Which entities appear, disappear and move, and who points the cameras.
- How operators watch: WebRTC in a web page, or RTSP in a player or their own application.

Then read `reference.md` next to this file for the requests and messages. A running server has the full documentation
with pictures at `http://<server>:8080/docs/`, and it wins over this file if they differ.

## Design

Put one adapter module between the simulator and SimFeed. It is the only code that knows both.

| Simulator event | SimFeed call |
| --- | --- |
| Exercise starts | `POST /api/worlds`, then keep the world id. It is a secret |
| Object appears | `POST …/entities` with your own `id` |
| Objects move | One `telemetry` message over the WebSocket with all of them, 5 to 10 times a second |
| Object disappears | `DELETE …/entities/{id}` |
| Sensor or platform appears | `POST …/mounts` |
| Operator turns or zooms | `ptz` messages for a joystick, `telemetry` `cameras` for a known direction |
| Exercise ends | `DELETE /api/worlds/{world}` |

Rules that avoid the usual bugs:

- **Coordinates are `[longitude, latitude, altitude]`**, longitude first.
- **Altitude is metres above the WGS84 ellipsoid**, never above sea level. `GET /api/terrain` gives `geoidUndulation`
  (N): ellipsoid height = sea level height + N. N changes slowly, so one request per area is enough.
- **Heading** is degrees clockwise from true north, **pitch** is nose up positive, **roll** is right side down positive.
- **Velocity** is `[east, north, up]` in m/s. From a north, east, down frame: `[vE, vN, -vD]`. It never moves an entity.
- From ECEF (DIS, HLA) or a game engine's local frame, convert with a tested geodesy library. Do not write your own
  ECEF conversion, and do not treat engine axes as east and north without checking which way they point.
- POST and PATCH of an entity refuse unknown fields. Send only what changes, never the object that GET returned.
- Use `"stickToGround": true` for things whose simulator altitude does not match the real terrain.
- Do not queue old positions. When the connection is down, drop them, and after reconnecting check that the world
  still exists. Worlds are lost when the server restarts: create the world and everything in it again.
- The WebSocket answers a bad message with `{"type":"error"}`. Log these.

## Which client

- **C#** (.NET Framework 4.7.2 and later, or .NET): reference the project `src/SimFeed.Client` of the SimFeed
  repository. `SimFeedClient` has every request, and `Connect(worldId)` reconnects by itself.
- **TypeScript and JavaScript:** `clients/typescript` of the repository (`npm install <path to it>`). It has
  `SimFeedClient`, `connect` and `VideoPlayer`. In Node, pass the server's address to the constructor.
- **Any other language:** plain HTTP with JSON, and a WebSocket. Write a small client with the language's usual
  libraries, and reconnect with a growing delay.

## Prove it

Do not stop when the code compiles.

1. Convert one known point and compare it on a map. A swapped latitude and longitude puts it in another country.
2. Put one entity and a camera looking at it, and save `…/mounts/{id}/snapshot.jpg`. Look at the picture.
3. Move it north, then east, and check the heading in the picture and in `entity-feedback`.
4. Put an aircraft at a known height above the ground, and compare with the camera's `height` overlay.
5. Stop and restart the server while the simulator runs.
