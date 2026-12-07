# Vastheim Client

Client mod for **Vastheim**: vanilla Valheim with up to 1,000 players on one server.

The server does most of the work. This mod is the part that runs on your PC, so that a few hundred
Vikings on screen don't turn your game into a slideshow. The code is here so you can check what it
does before you install it.

- Website and sign-up: https://vastheim.com
- BepInEx plugin id: `rusty.crowd`, version 0.6.0
- Language of the code comments: German (that's how it was written). Config descriptions and in-game text are English.

## What it does on your PC

**Drawing other players cheaper** (`CrowdLod.cs`, `Impostors.cs`, `CrowdGhosts.cs`)
The nearest players stay exactly as Valheim draws them. Further away they get less animation time,
then become pre-baked figures drawn in batches, and very far players exist without a full game object at all.
F8 switches this on and off so you can compare.

**Reading compact movement data from the server** (`CrowdNetClient.cs`, `CrowdGround.cs`)
The server sends positions of all players in a compact form (10 times a second nearby, less often far away).
The mod writes them into Valheim's normal player objects and keeps far players on the ground between updates.

**Fixes for things Valheim does once per player or once per building piece** (`Patches.cs`, `CrowdBase.cs`, `CrowdAI.cs`, `CrowdRagdolls.cs`)
A handful of vanilla systems get very slow with hundreds of players or tens of thousands of pieces
(building wear checks, monster targeting, corpses, name tags, map pins, a few messages that every client sends to every other client).
These are done in a cheaper way with the same result.

**Event features, only if the server switches them on** (`EventNet.cs`, `SpawnGuard.cs`, `VoiceChat.cs`, `BossScale.cs`, `Cinema.cs`)
- Spawn protection and a safe zone around the start stones
- Proximity voice chat, voice groups, admin announcements
- Boss scaling for big groups
- Cinema camera for admins

Without a message from the server, all of these stay off and the game behaves like vanilla.

## What about my microphone, my files, the network?

- **Microphone:** only used by the voice chat, through Steam's own voice recording
  (`SteamUser.StartVoiceRecording`). It records while you hold the push-to-talk key (default `B`),
  or all the time if you switch on `OpenMic` yourself. If the server has voice off, or you set
  `Voice / Enabled = false`, nothing is recorded. See `VoiceChat.cs`.
  Which microphone and how loud is set in Steam (Steam > Settings > Voice), not in the mod.
- **Network:** the mod talks to the Valheim server you are connected to, over the connection the game
  already has (Valheim's own RPC system). It opens no other connections. There is no HTTP, no telemetry, no update check.
- **Files:** in normal play the mod only writes its BepInEx config (`BepInEx/config/rusty.crowd.cfg`) and log lines.
  Everything that writes screenshots, recordings or result files is test tooling and only runs when the game is started
  with special command line flags (`-crowdbench`, `-crowd_play`, `-crowd_director`, `-crowd_out`). You get none of that by just installing the mod.
- **Other programs:** it starts none.

If you want to check this yourself, searching the `src` folder for `File.`, `SteamUser`, `ScreenCapture`,
`Process` and `Socket` gets you to every relevant place quickly.

## Test tooling in here

A good part of the code is not needed for playing. It is what the load tests and the videos are made with.
It only becomes active when the game is started with `-crowd...` command line flags, and only on a server that
allows it (my local test servers do, the event server does not: there the game simply closes again if you start it
with one of these flags, see `EventCfg.Applied` in `EventNet.cs`).

| Files | What for |
| --- | --- |
| `CrowdBench.cs`, `PhaseTimer.cs`, `Prof.cs` | Automatic measuring runs (`-crowdbench`) |
| `CrowdPlay.cs`, `CrowdScenes.cs` | Test scenarios with bots (`-crowd_play`) |
| `CrowdFire.cs`, `CrowdForest.cs`, `CrowdFarm.cs`, `CrowdMagic.cs`, `CrowdBoss.cs` | Single scenarios: burning town, logging, farms, magic battle, boss |
| `CrowdDirector.cs` | Scripted camera for video recordings (`-crowd_director`) |
| `EventTest.cs`, `CrowdSleepTest.cs` | Automatic checks of the event features |
| `NetLag.cs`, `FpsCap.cs` | Simulate a bad connection or a weak PC |
| `PieceBatch.cs` | Experiment: draw far away buildings as merged models. Not active in normal play |

## Settings

After the first start: `BepInEx/config/rusty.crowd.cfg`. The ones you might want:

| Setting | Default | What it does |
| --- | --- | --- |
| `Crowd / Enabled` | `true` | The crowd drawing described above. `F8` toggles it in game |
| `Crowd / ShowStats` | `true` | Small info line top left |
| `Voice / Enabled` | `true` | Proximity voice chat (only if the server has it on) |
| `Voice / PushToTalkKey` | `B` | Hold to talk |
| `Voice / OpenMic` | `false` | Talk without holding a key |
| `Performance / LowEndMode` | `auto` | Shorter detail distances on CPUs with 4 or fewer threads |

## Build it yourself

You need the .NET SDK (8 or newer), Valheim, and BepInEx 5 installed into the Valheim folder (BepInExPack Valheim).

```
dotnet build -c Release -p:ValheimDir="C:\Program Files (x86)\Steam\steamapps\common\Valheim"
```

The result is `bin\Release\RustyCrowd.dll`. Nothing from the game is copied or included.
The `Vastheim.dll` in the release package is this file under another name.

Your build will not be byte-identical to the released DLL (different compiler version and paths).
To compare them, open both in a decompiler such as ILSpy or dnSpy.

## Questions

Discord link on https://vastheim.com, or rusty.builds.socials@gmail.com.

See [NOTICE.md](NOTICE.md) for what you may do with the code.
