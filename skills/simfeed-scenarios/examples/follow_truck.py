#!/usr/bin/env python3
"""A SimFeed scenario that is also a test: a truck drives, and a camera above follows it.

    pip install websockets
    python follow_truck.py                     # against http://localhost:8080
    python follow_truck.py --keep              # leave the world open, to watch the video

Exits with 0 when every check passes, 1 when one fails.
"""
import argparse
import asyncio
import json
import math
import sys
import urllib.error
import urllib.request

import websockets

METRES_PER_DEGREE = 111_320
RATE = 10          # telemetry per second
SPEED = 15.0       # m/s
HEADING = 90.0     # degrees clockwise from true north: east


def api(server, method, path, body=None):
    data = None if body is None else json.dumps(body).encode()
    headers = {} if body is None else {"Content-Type": "application/json"}
    request = urllib.request.Request(server + path, data=data, method=method, headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            content = response.read()
            is_json = "json" in response.headers.get("Content-Type", "")
            return json.loads(content) if is_json else content
    except urllib.error.HTTPError as e:
        raise RuntimeError(f"{method} {path} gave {e.code}: {e.read().decode(errors='replace')}") from None


def offset(latitude, longitude, altitude, east=0.0, north=0.0):
    """[longitude, latitude, altitude]: the order of the API. Good for a few kilometres."""
    return [longitude + east / (METRES_PER_DEGREE * math.cos(math.radians(latitude))),
            latitude + north / METRES_PER_DEGREE,
            altitude]


class Checks:
    failed = 0

    def check(self, ok, what):
        print(("PASS " if ok else "FAIL ") + what)
        self.failed += not ok


async def run(args):
    server = args.server.rstrip("/")
    lat, lon = args.latitude, args.longitude
    checks = Checks()

    ground = api(server, "GET", f"/api/terrain?latitude={lat}&longitude={lon}")["groundAltitude"]
    world = api(server, "POST", "/api/worlds", {"name": "Scenario: follow the truck"})["id"]
    base = f"/api/worlds/{world}"
    try:
        start = offset(lat, lon, ground)
        api(server, "POST", base + "/entities", {
            "id": "truck-1", "model": "truck", "coordinates": start,
            "orientation": {"heading": HEADING, "pitch": 0, "roll": 0}, "stickToGround": True,
        })
        mount = api(server, "POST", base + "/mounts", {
            "id": "drone-cam", "coordinates": offset(lat, lon, ground + 120, north=-150),
            "camera": {"tilt": -30, "fieldOfView": 40}, "quality": "low",
        })
        tracked = api(server, "PUT", base + "/mounts/drone-cam/tracking", {"entityId": "truck-1"})
        checks.check(tracked.get("trackedEntityId") == "truck-1", "the camera tracks the truck")

        address = server.replace("http", "ws", 1) + f"/ws/worlds/{world}"
        entity, camera, errors = {}, {}, []

        async with websockets.connect(address) as socket:
            async def receive():
                async for text in socket:
                    message = json.loads(text)
                    if message["type"] == "entity-feedback" and message["id"] == "truck-1":
                        entity.update(message)
                    elif message["type"] == "feedback":
                        for m in message["mounts"]:
                            if m["id"] == "drone-cam":
                                # A field that is left out, such as trackedEntityId, is gone. So replace, don't merge.
                                camera.clear()
                                camera.update(m)
                    elif message["type"] == "error":
                        errors.append(message["error"])

            receiving = asyncio.create_task(receive())
            await asyncio.sleep(0.5)
            first_pan = camera.get("camera", {}).get("pan")

            position = start
            for step in range(1, int(args.seconds * RATE) + 1):
                position = offset(lat, lon, ground, east=SPEED * step / RATE)
                await socket.send(json.dumps({"type": "telemetry", "entities": [{
                    "id": "truck-1", "coordinates": position,
                    "orientation": {"heading": HEADING, "pitch": 0, "roll": 0},
                    "velocityEnu": [SPEED, 0, 0],
                }]}))
                await asyncio.sleep(1 / RATE)
            await asyncio.sleep(1)

            checks.check(not errors, f"the server accepted all telemetry {errors[:3]}")
            got = entity.get("coordinates", [0, 0, 0])
            checks.check(abs(got[0] - position[0]) < 1e-6 and abs(got[1] - position[1]) < 1e-6,
                         "entity feedback has the last position that was sent")
            state = camera.get("camera", {})
            checks.check(state.get("tilt", 0) < -10, f"the camera looks down (tilt {state.get('tilt', 0):.1f})")
            checks.check(first_pan is not None and state.get("pan", first_pan) - first_pan > 10,
                         f"the camera turned east after the truck (pan {first_pan} -> {state.get('pan')})")

            await socket.send(json.dumps({"type": "telemetry", "entities": [{"id": "no-such-entity", "coordinates": start}]}))
            await asyncio.sleep(0.5)
            checks.check(any("no-such-entity" in e for e in errors), "an unknown id is answered with an error message")

            api(server, "DELETE", base + "/mounts/drone-cam/tracking")
            await asyncio.sleep(0.5)
            checks.check("trackedEntityId" not in camera, "tracking stopped")
            receiving.cancel()

        api(server, "PUT", base + "/mounts/drone-cam/tracking", {"entityId": "truck-1"})
        picture = api(server, "GET", base + "/mounts/drone-cam/snapshot.jpg")
        checks.check(picture[:2] == b"\xff\xd8", "the snapshot is a JPEG")
        with open(args.snapshot, "wb") as file:
            file.write(picture)
        print(f"Picture saved to {args.snapshot}. Look at it: the checks above do not look at the video.")

        if args.keep:
            print(f"Watch: {server}/player.html#world={world}&mount=drone-cam")
            print(f"RTSP:  {mount['streams']['rtsp']}")
            print(f"World kept. Remove it with: DELETE {server}{base}")
    finally:
        if not args.keep:
            api(server, "DELETE", base)

    print("All checks passed" if not checks.failed else f"{checks.failed} check(s) failed")
    return 1 if checks.failed else 0


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--server", default="http://localhost:8080")
    parser.add_argument("--latitude", type=float, default=47.3986)
    parser.add_argument("--longitude", type=float, default=8.6482)
    parser.add_argument("--seconds", type=float, default=8)
    parser.add_argument("--snapshot", default="follow_truck.jpg")
    parser.add_argument("--keep", action="store_true")
    sys.exit(asyncio.run(run(parser.parse_args())))


if __name__ == "__main__":
    main()
