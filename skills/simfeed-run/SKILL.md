---
name: simfeed-run
description: Build, run, configure and deploy the SimFeed video server on Windows or Linux. Use when asked to set up, start, publish, install, update or troubleshoot the server.
---

# Build, run and deploy SimFeed

SimFeed is a .NET 10 server that renders live camera video of the real world. The API and web pages are on TCP 8080,
RTSP on TCP 8554, and WebRTC on UDP 8189. Repository: https://github.com/megedsh/SimFeed. `docs/guide.md` there
describes every setting. Read it before changing one that is not listed here.

## Ask first

Ask the user only for what you cannot find out yourself:

- Windows or Linux, and is this the machine that will serve video?
- Who connects: this computer only, the local network, or the internet?
- For a product or many users: which map, imagery and elevation servers may they use? See "Before real use".

## Check the machine

| Need | Check |
| --- | --- |
| .NET 10 SDK to build | `dotnet --list-sdks` |
| Graphics card with OpenGL 4.5 | Windows: the card's driver is installed. Linux: `libegl1` and the driver, or Mesa (`libgl1-mesa-dri`) for slow software rendering |
| ffmpeg | `tools/get-tools.ps1` or `tools/get-tools.sh` downloads it into `tools/bin`, or install it so that it is on PATH |
| Internet | A place is downloaded the first time a camera sees it |

## Build and run

From the repository root:

```
tools/get-tools.ps1                                  # Linux: tools/get-tools.sh
dotnet run -c Release --project src/SimFeed.Server
```

Then check that it works, not only that it started:

1. `GET http://localhost:8080/api/status` answers, and `gpu` names the real graphics card. `llvmpipe` means software
   rendering: see "Without a graphics card".
2. Run `simfeed-scenarios/examples/follow_truck.py` if you have the `simfeed-scenarios` skill, and look at its picture.
3. Or open `http://localhost:8080`, choose "add a camera", click the map and watch the video.

`dotnet test` runs the repository's tests. They start the real server, so they need OpenGL too.

### Without a graphics card

This works on Linux only, with Mesa (`libegl1`, `libgl1-mesa-dri`). SimFeed then draws a simpler picture by itself
(`Render:Simple` is `Auto`), and leaves out more under load, down to no trees and buildings. `Render:SimpleLevel` sets the
best level. Four server cores hold 25 fps with one camera at 1280x720, or about four at 640x360. Set `Video:Default` to
such a size. `docs/guide.md` has the levels and numbers. Windows has no software renderer with OpenGL 4.5.

## Settings

Put settings of one computer in `appsettings.Local.json` next to `appsettings.json`. Do not edit `appsettings.json`.
Write only what differs, under `SimFeed`. An environment variable such as `SimFeed__Server__Port=9000` also works, but
`appsettings.Local.json` wins over it. Restart the server after a change.

A server for the local network:

```json
{
  "SimFeed": {
    "Server": { "BindAddress": "0.0.0.0" },
    "DataDirectory": "D:/simfeed-data",
    "UserAgent": "MyTrainer/1.0 (you@example.com)"
  }
}
```

Ask the user for the name and contact address in `UserAgent`. Do not invent them. Open TCP 8080, TCP 8554 and UDP 8189
in the firewall. A web application on another address also needs its origin in `Server:AllowedOrigins`.

## Deploy

Publish for the target system (`win-x64` or `linux-x64`). The target needs the ASP.NET Core 10 runtime. With
`--self-contained true` it needs no runtime, and the folder is larger.

```
dotnet publish src/SimFeed.Server -c Release -r linux-x64 --self-contained false -o publish
```

Then:

1. Copy the `publish` folder to the target.
2. Give it ffmpeg: on PATH, or as `tools/bin/ffmpeg` (`ffmpeg.exe`) inside that folder.
3. Put `appsettings.Local.json` inside that folder.
4. **Start the program with that folder as the working directory.** From any other folder it reads no settings and its
   web pages answer 404.
5. Check `/api/status` from another computer, and watch one camera from there.

### Linux, as a service

```ini
# /etc/systemd/system/simfeed.service
[Unit]
Description=SimFeed video server
After=network-online.target
Wants=network-online.target

[Service]
User=simfeed
WorkingDirectory=/opt/simfeed
ExecStart=/opt/simfeed/SimFeed.Server
Restart=on-failure

[Install]
WantedBy=multi-user.target
```

The `simfeed` user must be able to write the data folder, and to open the graphics card (usually the `video` and
`render` groups). No desktop or X server is needed. After the start, check `gpu` in `/api/status` again: a service user
without access to the card falls back to `llvmpipe` or fails to start.

### Windows

SimFeed is a console program, not a Windows service, so `sc create` does not work for it. It draws with OpenGL
through a hidden window, and a background session normally has no access to the graphics card. So start it from Task
Scheduler with the trigger "At log on" and "Run only when user is logged on", and
set "Start in" to the publish folder. For a machine that nobody logs on to, tell the user about this limit and ask how
they want to handle it. Do not add a service wrapper without asking.

### Updating

Stop the server, replace the program files, keep `appsettings.Local.json` and the data folder, and start it. Worlds are
kept in memory, so clients must create theirs again after a restart.

## Before real use

Tell the user these, and let them decide:

- **There is no login.** Whoever has a world's id can use it. For the internet, put a proxy with HTTPS and a login in
  front. RTSP and WebRTC listen on every network and do not go through that proxy.
- WebRTC needs a direct UDP path to the server. There is no TURN support. Behind NAT, set `Streaming:PublicAddresses`.
- They need permission for every map, imagery and elevation source, and its credit must stay visible. The built-in
  public servers are not meant for heavy commercial use. `docs/guide.md`, "Licenses", has the terms.

## When something is wrong

Read the server's log first. It names the graphics card, the video encoder and every refused stream.

| Symptom | Look at |
| --- | --- |
| "No OpenGL 4.5 device was found" | The graphics driver, or Mesa on Linux, and the service user's groups |
| "ffmpeg was not found" | Run get-tools, or set `Video:FfmpegPath` |
| Web pages answer 404 | The working directory |
| Low frame rate | `/api/status`: `gpu`, `encoder`, `qualityReduction`. Lower the camera's `quality` or `Render:Lighting` |
| No video on another computer | `BindAddress`, the firewall, UDP 8189 for WebRTC |
| Flat or plain ground | The server cannot reach the tile servers |
