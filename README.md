# SimFeed

**Live camera video of the real world, for your simulator or training system.**

SimFeed is a **server, written in C# Targeting linux and Windows**. Your software, in any language, controls camera view and entities through its HTTP and WebSocket
API, and the server streams what the cameras see, anywhere on Earth. The C# and TypeScript clients available. Open-Api for creating your own clients. The server can run without a graphics card, with scaled-down graphics.

**[API documentation](https://megedsh.github.io/SimFeed/)** · [Guide](docs/guide.md)

## **Example output**

### Static cams

| Singapore Static camera | Munich Airport static camera |
| --- | --- |
| ![A thermal camera tracking a drone](docs/images/surveillance.gif) | ![Aircraft at Munich airport](docs/images/airport.gif) |
| **Boats, drones, birds and people** | **Weather and sun** |
| ![A boat, drones and birds on Lake Zurich](docs/images/sea-and-air.gif) | ![Lower Manhattan, from clear sky to clouds](docs/images/weather.gif) |

### Moving cams

**Drone race, with a flight HUD**

![A camera on a racing drone, with a flight HUD](docs/images/flight.gif)

**Camera following drone**

![A camera following an orange drone over Giza, the Grand Canyon, Dubai, Manhattan, Rio de Janeiro, Gibraltar, Mount Fuji and Venice](docs/images/drone-supercut.gif)

## How it fits

![The camera operator controls your simulator, for example over ONVIF, SAPIENT or a proprietary protocol. Your simulator sends PTZ, entities and world to the SimFeed server over HTTP and WebSocket, and gets back camera state, entity positions and events. The operator gets the video over RTSP or WebRTC](docs/images/how-it-fits.svg)

## Use cases

- **Train camera operators:** pan, tilt, zoom and thermal cameras in an exercise of their own, without real cameras or aircraft.
- **Add video to your simulator:** it already knows where everything is, and SimFeed gives it the camera picture.
- **Test control room and video software:** RTSP and WebRTC streams with content that you control, before the real cameras are installed.
- **Plan camera sites:** get an idea of what a camera would see from a mast or a roof, before you put it there.
- **Train drone pilots:** a camera that flies with your flight model, with a flight HUD, over real terrain.
- **Give demos:** show your system in the customer's own city, without flying or filming there.

## Features

- Any place on Earth, built from OpenStreetMap and open elevation data.
- RTSP and WebRTC video.
- A separate world for each exercise or trainee.
- [Vehicles, aircraft, ships, people and birds](https://megedsh.github.io/SimFeed/add-entity.html).
- [Pan, tilt and zoom](https://megedsh.github.io/SimFeed/point-camera.html) and [entity tracking](https://megedsh.github.io/SimFeed/track.html).
- [Thermal camera](https://megedsh.github.io/SimFeed/point-camera.html).
- [Weather, sun and shadows](https://megedsh.github.io/SimFeed/point-camera.html) for each camera.
- [Labels and boxes](https://megedsh.github.io/SimFeed/entity-overlays.html) and a [flight HUD](https://megedsh.github.io/SimFeed/camera-overlays.html) in the video.
- [Runs without a graphics card](docs/guide.md#without-a-graphics-card) on Linux, with scaled-down graphics.
- An HTTP and WebSocket API for any language, with [sample clients in C# and TypeScript](docs/guide.md#use-it).

## Run the server

With the .NET 10 SDK, OpenGL 4.5 and ffmpeg ([details](docs/guide.md#run-it)):

```
dotnet run -c Release --project src/SimFeed.Server
```

## Testers

Two sample clients to try the server with: a WPF desktop tester for Windows, and a web tester that the server shows in your browser at <http://localhost:8080>.

**WPF tester**

![The WPF tester with four camera videos of New York, a map and the settings of the selected camera](docs/images/tester-wpf.jpg)

**Web tester**

![The web tester in a browser, with a map, the video of a drone at Lower Manhattan and the camera settings](docs/images/tester-web.jpg)

## Documentation

- **[API documentation](https://megedsh.github.io/SimFeed/)**: every message, its fields, and pictures of what it changes. A running server has it too, at <http://localhost:8080/docs/>.
- [Guide](docs/guide.md): setup, the sample clients in C# and TypeScript, and running without a graphics card.

## AI skills

Skills that teach your AI coding assistant to work with SimFeed, so you can ask it in plain words:

- [Run and deploy](skills/simfeed-run/SKILL.md): build, configure and install the server.
- [Integrate](skills/simfeed-integrate/SKILL.md): connect your simulator to the API.
- [Test](skills/simfeed-scenarios/SKILL.md): write scenarios in your language and check the results.

[How to install them, with prompt examples](docs/ai-skills.md).

## Good to know

- SimFeed draws a clean 3D model of the world from map data, not photorealistic video.
- There is [no login](docs/guide.md#good-to-know).
- For a product, [get a license for the map tiles that you use](docs/guide.md#licenses).

## Thank you

### A special thank you to [jimm98y](https://github.com/jimm98y)

SimFeed is all about live video, and jimm98y's libraries are how that video reaches you, over both RTSP and WebRTC.
Without this work, SimFeed would have no picture to show. Thank you, jimm98y, for building these libraries and sharing
them freely with everyone.

If SimFeed is useful to you, please go and give them a star. It takes a moment, and it is well deserved:

- [⭐ SharpRealTimeStreaming](https://github.com/jimm98y/SharpRealTimeStreaming): RTSP video
- [⭐ SharpWebRTC](https://github.com/jimm98y/SharpWebRTC): WebRTC video in the browser
- [⭐ SharpICE](https://github.com/jimm98y/SharpICE): the connection between server and viewer

### Also used by SimFeed

These deserve a ⭐ too.

- **Libraries and tools:** [SharpRTSP](https://github.com/ngraziano/SharpRTSP), [Silk.NET](https://github.com/dotnet/Silk.NET), [SkiaSharp](https://github.com/mono/SkiaSharp), [LibTessDotNet](https://github.com/speps/LibTessDotNet), [EcsSharp](https://github.com/megedsh/EcsSharp), [NavigationToolkit](https://github.com/megedsh/NavigationToolkit), [FFmpeg](https://github.com/FFmpeg/FFmpeg), [FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds)
- **Map and elevation:** [OpenFreeMap](https://github.com/hyperknot/openfreemap), [OpenMapTiles](https://github.com/openmaptiles/openmaptiles), [Overpass API](https://github.com/drolbr/Overpass-API), [Terrain Tiles](https://github.com/tilezen/joerd)

## License and data

SimFeed is [MIT](LICENSE). Map data © OpenStreetMap contributors. Imagery in the animations: Esri, Maxar, Earthstar
Geographics and the GIS user community. Make sure that you have permission to use each data
source: [credits and terms](docs/guide.md#licenses).
