# LiftoffReplayPlus

Liftoff Replay Plus is an unofficial BepInEx mod for Liftoff 2.0 with tools for studying replays and flying multiplayer. It is not affiliated with Liftoff or its developers.

- **Replays:** race lines with a speed heatmap, live deltas between pilots, gate-to-gate splits, stick input graphs, picture-in-picture, freecam and orbit cameras, xray, and trimming.
- **Multiplayer:** picture-in-picture and live input graphs for other pilots, freecam, gate splits with lap history, a lobby browser that can join when a slot opens, chat formatting, and workshop auto download.

A massive thank you to **H.K.** for helping bug test during development.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/PlaybackUI2.gif" alt="Playback bar" width="760">
</p>

## Contents

- [Requirements](#requirements)
- [Installation](#installation)
- [User Interface](#user-interface)
- [Leaderboard Menu](#leaderboard-menu)
- [Replay Features](#replay-features)
  - [Race Lines, Deltas, and Name Tags](#race-lines-deltas-and-name-tags)
  - [Smooth Drone Trails](#smooth-drone-trails)
  - [Xray](#xray)
  - [Speed Heatmap](#speed-heatmap)
  - [Stick Graph](#stick-graph)
  - [Splits](#splits)
  - [Picture in Picture](#picture-in-picture)
  - [Replay Trim](#replay-trim)
  - [Camera Zoom](#camera-zoom)
  - [Replay Controls](#replay-controls)
- [Multiplayer Features](#multiplayer-features)
  - [Multiplayer Menu](#multiplayer-menu)
  - [Pilot PIP Windows and Live Input Graphs](#pilot-pip-windows-and-live-input-graphs)
  - [Multiplayer Cameras](#multiplayer-cameras)
  - [Gate Splits and Lap History](#gate-splits-and-lap-history)
  - [Lobby Browser and Lobby Watcher](#lobby-browser-and-lobby-watcher)
  - [Leaderboard Replays and Back to Lobby](#leaderboard-replays-and-back-to-lobby)
  - [Drone Switcher](#drone-switcher)
  - [Chat Tools](#chat-tools)
  - [Workshop Download](#workshop-download)
  - [Multiplayer Controls](#multiplayer-controls)
- [Control Bindings](#control-bindings)
- [Enabling / Disabling the Mod](#enabling--disabling-the-mod)
- [Building From Source](#building-from-source)
- [License](#license)

## Requirements

- Liftoff 2.0 (Windows)

## Installation

### New install (full release ZIP)

The release ZIP includes the BepInEx loader, Unity Doorstop, and the plugin.

1. Download `LiftoffReplayPlus-<version>.zip` from the [latest release](https://github.com/Dapacaa/LiftoffReplayPlus/releases/latest).
2. Open your Liftoff folder, the one with `Liftoff.exe` in it. In Steam, right-click Liftoff > Manage > Browse local files (by default `C:\Program Files (x86)\Steam\steamapps\common\Liftoff`).
3. Extract the ZIP there, so `BepInEx\`, `winhttp.dll`, and `doorstop_config.ini` sit next to `Liftoff.exe`.
4. Start Liftoff.

### Already have BepInEx installed?

Download `LiftoffReplayPlus.dll` from the [latest release](https://github.com/Dapacaa/LiftoffReplayPlus/releases/latest), put it in `<Liftoff>\BepInEx\plugins\`, and start Liftoff.

## User Interface

The mod replaces the game's replay interface with its own: the playback bar, the Stick Cam overlay (the spectated pilot's sticks), the Settings panel, stick graphs, PIP windows, and the Control Bindings window.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/Screenshotui.png" alt="User interface" width="620">
</p>

Drag anything to move it. The playback bar, Stick Cam, graphs, Splits window, and PIP windows also resize from their edges and corners. The playback bar and open windows fade out when the mouse is idle; the pin button keeps one on screen.

Window positions and sizes, key bindings, and most settings are saved in the BepInEx config file.

## Leaderboard Menu

- Type in the track selector to filter the track list by name.
- Click and drag across the pilot rows to check or uncheck several pilots at once. The game's limit of 5 pilots still applies.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/LeaderboardSearch.gif" alt="Track search" width="420">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/Selections.gif" alt="Drag to select pilots" width="190">
</p>

## Replay Features

### Race Lines, Deltas, and Name Tags

Each selected pilot's flight path is drawn as a race line in their color. `L` shows or hides all lines, and the Line column in the Settings panel (gear icon) does it per pilot. `K` switches between smoothed and recorded lines, and `J` keeps lines visible through terrain. Point at a line to see the pilot's speed there.

The Delta Display (`M`) shows how far each drone is ahead of or behind the reference pilot, picked in the Settings panel's Ref column. Laps are matched along the whole path and lined up at every gate and at the finish, so the delta holds steady through crossings and close passes, agrees with the [Splits](#splits) at each gate, and ends on the real lap-time gap.

Name tags (`N`) float over each drone. In freecam or the orbit camera, click a tag to spectate that pilot.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/RacelinesNametags.gif" alt="Toggling race lines, deltas and name tags" width="420">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/RacelineDeltaControls2.png" alt="Race line controls settings" width="280">
</p>

### Smooth Drone Trails

Turn on Drone Trails in Settings > Effects/UI to replace Liftoff's jagged trails with smooth ones. Each trail is drawn in the pilot's race-line color and tapers off behind the drone.

### Xray

`X` turns the track objects around the spectated drone into wireframes, so you can see the drone and its line through walls and terrain.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/Xray.gif" alt="Xray showing race lines through terrain" width="420">
</p>

### Speed Heatmap

`H` colors the race lines by speed, from red where the drone is slow through orange and yellow to green where it is fast. It shows where each pilot braked and where they carried speed through a corner.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/SpeedHeatmap.png" alt="Speed heatmap overlay" width="620">
</p>

### Stick Graph

A full-lap chart of a pilot's recorded stick inputs, for finding where a lap went wrong, for example whether time was lost on throttle or a pitch error. `G` opens one for the spectated pilot, and the Graph column in the Settings panel opens one for any pilot.

- The title bar has dropdowns for the pilot and the channel (throttle, yaw, roll, or pitch).
- `+` opens a copy of the graph, for example to compare two channels of the same pilot. Graphs for several pilots can be open at once.
- The striped button colors the trace by speed, on the same scale as the race-line heatmap.
- A white line marks the current replay time.
- Point at the trace to see the lap time, speed, and stick position. Yaw, roll, and pitch read from -100% to +100%.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/InputGraph.gif" alt="Stick graph showing stick inputs" width="420">
</p>

### Splits

The Splits window breaks the lap into gate-to-gate splits (S1, S2, ...) and shows each pilot's lap as a row of colored bars. Open it with the splits button on the playback bar.

Greener is faster. Each split is compared with the reference pilot: green is faster, grey is even (so the reference's own row is grey), and yellow to red is slower, red being 10% or more. The `vs Ref` button switches to comparing with the fastest time in each split.

The title bar shows the best possible lap: the fastest time in every split added up. Hover it to see who set each best split. It may not be flyable in one lap, since a fast split often depends on the line set up in the split before.

Hover a split to see its gates, its time, and the gap, and to highlight it on the race line. Click a split to jump there, or right-click it and choose Trim playback to split.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/Splits2.png" alt="Splits window comparing five pilots" width="620">
</p>

### Picture in Picture

Watch any pilot's FPV in its own window. `P` opens one for the spectated pilot, and the PIP column in the Settings panel opens one for any pilot. When the UI hides, each window shows its pilot's name in their color. Refresh rate (auto, 15, 30, or 60 Hz), resolution, and draw distance are in the Settings panel.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/PIP.gif" alt="Picture-in-picture replay windows" width="620">
</p>

### Replay Trim

Trim limits playback to one section, for example to watch the same few gates over and over. Turn it on with the trim button on the playback bar, then drag the orange flags on the slider to set the start and end. The trimmed section is highlighted on the slider and the stick graphs. To trim to exactly one split, right-click it in the [Splits](#splits) window.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/Trim.gif" alt="Trimming the replay with flag handles" width="420">
</p>

### Camera Zoom

In freecam or third person, `Z` zooms the camera in on the spectated drone. The scroll wheel zooms further, down to a 2° FOV, and `Z` again zooms back out.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/Zoom.gif" alt="Camera zoom on the spectated drone" width="420">
</p>

### Replay Controls

| Control | Action |
| --- | --- |
| `Space` | Play/pause, or restart a finished replay |
| `R` | Restart the replay |
| Left / Right arrow | Step backward / forward |
| `,` / `.` | Slower / faster playback |
| `/` | Toggle loop |
| `1` to `5` (or keypad) | Spectate that pilot |
| `L` | Toggle all race lines |
| `K` | Toggle line smoothing |
| `J` | Toggle lines through objects |
| `M` | Toggle Delta Display |
| `H` | Toggle Speed Heatmap |
| `N` | Toggle name tags |
| `X` | Toggle Xray |
| `G` | Stick graph for the spectated pilot |
| `P` | PIP window for the spectated pilot |
| `W`, `A`, `S`, `D` | Hold to enter freecam, then move (`Shift` for faster) |
| `Z` | Toggle camera zoom (scroll wheel to adjust) |
| `V` | Switch first / third person. From freecam, back to the drone camera; from orbit, to first person |
| Right mouse button | Orbit, or look around in freecam |
| Mouse wheel | Orbit distance |
| Middle mouse button | Back to the drone camera |
| Left-click a name tag | Spectate that pilot (freecam or orbit) |

These are the default keys. Everything except the arrow keys and mouse can be rebound in [Control Bindings](#control-bindings), where you can also give the Splits window a key.

## Multiplayer Features

These work in any multiplayer room, even when you are the only pilot in it.

### Multiplayer Menu

`F2` opens the multiplayer menu. If you leave it open, it opens again the next time you join a room. It has:

- **Pilots:** everyone in the room, with buttons for their name tag, stick cam, live input graph, and PIP window.
- **Drone:** the [Drone Switcher](#drone-switcher).
- **PiP Settings:** refresh rate, resolution, draw distance, names and delta inside PIP windows, and External Monitor PiP.
- **Display:** Live Input Graph, Dark Mode, Names above Drones, and Gate Splits.
- **Workshop:** the room's workshop track (see [Workshop Download](#workshop-download)).
- **Lobby Browser:** opens the [Lobby Browser](#lobby-browser-and-lobby-watcher).
- The keyboard button in the title bar opens [Control Bindings](#control-bindings).

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/MPSettingsUI.png" alt="Multiplayer menu" width="300">
</p>

### Pilot PIP Windows and Live Input Graphs

PIP windows show another pilot's FPV while you fly or spectate. Pick the pilot from the dropdown in the window's title bar; when the title bar hides, their name stays in the corner in their color. External Monitor PiP opens a PIP in its own desktop window, so you can put it on a second monitor.

The Live Input Graph is a running chart of a pilot's sticks. It keeps its history through resets and respawns, draws stretches with no input as a red trace, and moves to the next pilot if that pilot leaves. Graphs and stick cams can be docked inside a PIP window.

Names above Drones (`N`) puts a name tag over every pilot's drone.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/MPPilotWindows.png" alt="Pilot PIP window, live input graph and stick cams" width="420">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/Docking.png" alt="Live input graph and stick cams docked inside a PIP window" width="330">
</p>

### Multiplayer Cameras

- **Freecam** (`E`): fly a free camera around the track. Your drone's controls are paused while it is on. Move with `W`, `A`, `S`, `D`, look with the right mouse button, and hold `Shift` to go faster. `E` again returns to your drone.
- **Zoom** (`Z`): zooms in on a pilot from where the camera is. `1` to `8` switch pilots and the scroll wheel adjusts the zoom.
- **Spectate orbit:** while spectating someone in third person, right-drag to orbit their drone and use the mouse wheel for distance. Middle-click returns to the game's chase view.

<!-- screenshot: multiplayer freecam / zoom -->

### Gate Splits and Lap History

Turn on Gate Splits in the multiplayer menu for a split panel while you race. It shows gate-to-gate times or running lap times, each with the delta to your best.

Lap History graphs every lap, either against your best lap or as lap times. Laps can be edited or deleted, the best can be cleared, and laps are saved between sessions.

<!-- screenshot: gate splits panel and lap history -->

### Lobby Browser and Lobby Watcher

The Lobby Browser, opened from the multiplayer menu, lists public rooms with their host, track, environment, game mode, and player count, and joins them directly.

Select full lobbies to watch them. With Alert on free slot, a Join prompt pops up when one of them has room; with Auto-join selected, you join as soon as a slot opens.

<p align="center">
  <img src="https://github.com/Dapacaa/LiftoffReplayPlus/releases/download/media/LobbyViewer.png" alt="Lobby browser" width="620">
</p>

### Leaderboard Replays and Back to Lobby

In a room, pick a run in the leaderboard popup and load its replay without leaving the room. Each row also shows when the run was set. While watching, Back to Lobby takes you back to the room, even if the host has changed track since.

### Drone Switcher

Switch drones from the multiplayer menu: pick one from a searchable list of your drones, or give any drone its own hotkey with the key button next to it.

### Chat Tools

- Drag across chat messages to select them, then press `Ctrl+C` or right-click > Copy. `Ctrl+Shift+C` copies the whole chat.
- The `T` button on the chat window opens a format bar with bold, italic, smaller and larger text, clear formatting, and a color picker with four saved colors. Formatting counts toward the chat's character limit.

<!-- screenshot: chat format bar -->

### Workshop Download

The multiplayer menu shows the room's workshop track (and race), with a Copy Link button for its Steam workshop page. Download subscribes to it and downloads it. Auto Download does that whenever the room's track changes, skipping items you already have up to date.

### Multiplayer Controls

| Control | Action |
| --- | --- |
| `F2` | Open/close the multiplayer menu |
| `E` | Toggle freecam |
| `W`, `A`, `S`, `D` | Move the freecam (`Shift` for faster) |
| `Z` | Zoom on a pilot; `1` to `8` switch pilots, scroll wheel adjusts |
| `N` | Toggle Names above Drones |
| `Ctrl+1` to `Ctrl+5` | PIP window for that pilot |
| `V` | Switch first / third person. From freecam or zoom, back to your drone |
| Right mouse button | Look around in freecam, or orbit while spectating in third person |
| Middle mouse button | Back to the drone camera |

Live Input Graph has no default key; you can set one in [Control Bindings](#control-bindings).

## Control Bindings

Open Control Bindings from the keyboard button on the playback bar or in the multiplayer menu's title bar. Click the button next to an action and press a key (Escape cancels). Reset Defaults restores the original keys.

The default keys avoid Liftoff's own shortcuts. If you bind an action to a key Liftoff also uses, the mod takes that key press and Liftoff ignores it.

## Enabling / Disabling the Mod

While mods are loaded, Liftoff does not post your multiplayer times on some maps. To turn the mod (and BepInEx) off without uninstalling it:

1. Close Liftoff.
2. In the Liftoff folder, rename `BepInEx` to something else, for example `BepInEx_Disabled`.
3. Start Liftoff. It now runs without mods.
4. To turn it back on, close Liftoff and rename the folder back to `BepInEx`.

No game files are changed; renaming the folder only hides the mod loader from the game.

## Building From Source

The plugin compiles against the game's DLLs and BepInEx's, which are not in this repository. You need:

- Windows with Liftoff installed, and BepInEx installed into it (the [full release ZIP](#new-install-full-release-zip) does that).
- The [.NET SDK](https://dotnet.microsoft.com/download) and the [.NET Framework 4.7.2 Developer Pack](https://dotnet.microsoft.com/download/dotnet-framework/net472).

From the repository folder, build with `LiftoffDir` set to your Liftoff folder (the one with `Liftoff.exe`):

```powershell
dotnet build -c Release -p:LiftoffDir="C:\Program Files (x86)\Steam\steamapps\common\Liftoff"
```

The plugin is written to `bin\Release\net472\LiftoffReplayPlus.dll`; copy it to `<Liftoff>\BepInEx\plugins\` to use it. If the build stops with "... was not found", `LiftoffDir` does not point at a folder containing `Liftoff_Data\Managed` and `BepInEx\core`.

## License

Copyright (c) 2026 Dapacaa. Released under the [Mozilla Public License 2.0](LICENSE): you can use, modify, and redistribute the mod, but changes to its source files must be shared under the same license. Versions 1.4.0 and earlier were released under the MIT License.
