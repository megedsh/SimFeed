# AI skills

Three skills teach your AI coding assistant to work with SimFeed. Each is a folder with a `SKILL.md`, the open format
that Claude Code, Codex, GitHub Copilot, Cursor, Gemini CLI and others read.

| Skill | What your assistant can then do |
| --- | --- |
| [simfeed-run](../skills/simfeed-run/SKILL.md) | Build, run, configure and deploy the server |
| [simfeed-integrate](../skills/simfeed-integrate/SKILL.md) | Connect your simulator to the API |
| [simfeed-scenarios](../skills/simfeed-scenarios/SKILL.md) | Write test scenarios in your language and check the results |

## Install

Copy the folders from `skills/` into the project where your assistant works, such as your simulator:

| Assistant | Folder in your project |
| --- | --- |
| Claude Code | `.claude/skills/` |
| Codex, GitHub Copilot, Cursor, Gemini CLI | `.agents/skills/` |

From your project's folder, with SimFeed cloned next to it:

```
# Windows PowerShell
New-Item -ItemType Directory -Force .claude\skills; Copy-Item -Recurse ..\SimFeed\skills\* .claude\skills\

# Linux, macOS
mkdir -p .claude/skills && cp -r ../SimFeed/skills/* .claude/skills/
```

An assistant without skills can use them too: tell it to read the `SKILL.md` file first.

The integration and scenario skills refer to the C# and TypeScript clients in the SimFeed repository, so keep a clone
where the assistant can read it.

## Prompt examples

Replace the parts in `<angle brackets>`. The more you say about your own system, the less the assistant has to guess.

### Build, run and deploy

```
Use the simfeed-run skill. Build SimFeed from <path to the clone> and run it on this computer.
Show me that it uses my graphics card and that a camera over <place> gives video.
```

```
Use the simfeed-run skill. Deploy SimFeed to our Linux server <name>, which has an NVIDIA card, as a service that
starts after a reboot. Trainees connect from our local network. Ask me before anything that changes the firewall.
```

```
Use the simfeed-run skill. The video from our SimFeed server drops to a few frames per second with four cameras.
Read its log and /api/status, and tell me what limits it before you change anything.
```

### Integrate your simulator

```
Use the simfeed-integrate skill. Our simulator is in <path>, written in <language>. Read how it keeps positions and
attitude, then propose an adapter that shows its <vehicles and aircraft> in SimFeed. Wait for my approval before you write it.
```

```
Use the simfeed-integrate skill. Our simulator sends DIS entity state PDUs. Write a bridge in <language> that shows
those entities in a SimFeed world, converting ECEF coordinates and attitude, with a test for the conversion.
```

```
Use the simfeed-integrate skill. Add the video of a SimFeed camera to our operator screen <web page or application>,
with a joystick for pan, tilt and zoom, and a button that tracks the clicked object.
```

### Test with scenarios

```
Use the simfeed-scenarios skill. Run the example against http://localhost:8080, and show me the picture and the result.
```

```
Use the simfeed-scenarios skill. In <Python>, write a test: a quadcopter approaches <latitude, longitude> from 800 m
north at 15 m/s, and a thermal camera on a 30 m mast tracks it. It fails if the camera loses the track. Save a picture
every 5 seconds.
```

```
Use the simfeed-scenarios skill. In <C#>, write a load test with 500 vehicles and 4 cameras, each with a viewer, for
10 minutes. Report the frame rate, dropped frames and the quality steps the server took.
```
