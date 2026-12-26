# SimFeed

**Live camera video of the real world, for your simulator or training system.**

Your software moves things, and SimFeed streams what the cameras see, anywhere on Earth.

![A camera on a racing drone, with a flight HUD](docs/images/flight.gif)

| Surveillance, thermal and tracking | Scenario playback |
| --- | --- |
| ![A thermal camera tracking a drone](docs/images/surveillance.gif) | ![Aircraft at Munich airport](docs/images/airport.gif) |
| **Boats, drones, birds and people** | **Weather and sun** |
| ![A boat, drones and birds on Lake Zurich](docs/images/sea-and-air.gif) | ![Lower Manhattan, from clear sky to clouds](docs/images/weather.gif) |

## How it fits

![The camera operator controls your simulator, which sends PTZ, entities and world to SimFeed, and SimFeed sends video back to the operator](docs/images/how-it-fits.svg)

## Features

- Any place on Earth, built from OpenStreetMap and open elevation data.
- RTSP and WebRTC video.
- A separate world for each exercise or trainee.
- [Vehicles, aircraft, ships, people and birds](docs/guide.md#entity-models).
- [Pan, tilt and zoom](docs/guide.md#point-by-azimuth-and-elevation) and [entity tracking](docs/guide.md#track-an-entity).
- [Thermal camera](docs/guide.md#thermal-camera).
- [Weather, sun and shadows](docs/guide.md#weather) for each camera.
- [Labels, boxes and a flight HUD](docs/guide.md#http) in the video.
- [C# and TypeScript clients](docs/guide.md#use-it).

## Run it

With the .NET 10 SDK, OpenGL 4.5 and ffmpeg ([details](docs/guide.md#run-it)):

```
dotnet run -c Release --project src/SimFeed.Server
```

## AI skills

Skills that teach your AI coding assistant to work with SimFeed, so you can ask it in plain words:

- [Run and deploy](skills/simfeed-run/SKILL.md): build, configure and install the server.
- [Integrate](skills/simfeed-integrate/SKILL.md): connect your simulator to the API.
- [Test](skills/simfeed-scenarios/SKILL.md): write scenarios in your language and check the results.

[How to install them, with prompt examples](docs/ai-skills.md).

## Documentation

- [API and guide](docs/guide.md#use-it)
- The API reference with pictures: <https://megedsh.github.io/SimFeed/>. A running server has it too, at <http://localhost:8080/docs/>.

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
