---
name: simfeed-scenarios
description: Write scenarios that drive a SimFeed server and check the result, in the user's preferred programming language. Use when asked for a demo, a test scenario, a load test or a reproduction of a problem with SimFeed video.
---

# SimFeed scenarios

A scenario builds a world, moves things, checks what the server reports, and saves pictures. It runs against a server
that is already up (`http://localhost:8080` unless told otherwise).

## Ask first

- Which language? Use the one of the user's project if there is one.
- Where in the world, and what should happen?
- Is it a test that must pass or fail by itself, or a demo to watch?

## Start from the example

`examples/follow_truck.py` is a complete scenario and test: a truck drives east and a camera above tracks it. Run it
first, to see that the server works:

```
pip install websockets
python examples/follow_truck.py
```

For another language, keep its structure and translate it:

- **C#:** reference `src/SimFeed.Client` of the SimFeed repository. `clients/SimFeed.Tester/Samples/` there has larger
  scenarios, such as airport traffic, a drone race and a counter-drone exercise.
- **TypeScript:** `clients/typescript` of the repository.
- **Others:** plain HTTP and a WebSocket. The `simfeed-integrate` skill has the requests and messages.

## Structure

1. `GET /api/terrain` at the place. All altitudes are metres above the WGS84 ellipsoid, so add heights to
   `groundAltitude`.
2. Create a world for this run only, and delete it at the end, also when the scenario fails.
3. Add entities and mounts with fixed ids.
4. Move them in one loop, 10 times a second, computing each position from the elapsed time and not by adding steps.
5. Check the results, and save snapshots at the moments that matter.
6. Exit with a code other than 0 when a check failed.

Coordinates are `[longitude, latitude, altitude]`. Near one place, one degree of latitude is about 111,320 m, and one
degree of longitude is that times the cosine of the latitude.

## What can be checked

| Claim | Check |
| --- | --- |
| Telemetry was accepted | No `error` message arrives |
| An entity is where it was sent | `entity-feedback`, or `GET …/entities/{id}` |
| A camera follows an entity | `trackedEntityId` in the mount, and `pan` and `tilt` in `feedback` change |
| A bad request is refused | The HTTP status and the `error` text |
| The server keeps up | `/api/status` while a viewer watches: `framesPerSecond`, `droppedFrames`, `qualityReduction`, `atLimit` |
| The picture is right | Look at `snapshot.jpg`, or compare frames of the RTSP stream |

Passing checks do not show that the video is right. Open every saved picture, and tell the user what you saw. A building
can hide the target, so choose an open place (the example uses an airfield) or look down more steeply.

The first view of a place downloads it, so allow time and do not fail a test on the first slow answer. Video is rendered
only while somebody watches, so measure frame rates with a player connected, such as `ffmpeg -i <rtsp address> -f null -`.
Without a viewer, the camera of a tracking mount is computed from telemetry, so send real altitudes.

## Ideas

- **Patrol:** vehicles on a route, a fixed tower camera that tracks one after another.
- **Intruder:** a small drone approaches a site, a camera holds an azimuth, then tracks it; repeat in `whiteHot`.
- **Weather and light:** the same view with cloud cover and a low sun, one snapshot each.
- **Load:** hundreds of entities and several cameras, with a viewer on each, watching `/api/status`.
- **Failure:** restart the server during a run, send a wrong id, or a latitude of 95.
