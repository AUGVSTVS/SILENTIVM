<p align="center">
  <img src="assets/silentium-icon-256.png" width="128" alt="SILENTIVM icon">
</p>

<h1 align="center">SILENTIVM</h1>

<p align="center">Automatic raid and match audio control for Escape from Tarkov and Escape from Tarkov: Arena. By AVGVSTVS.</p>

SILENTIVM sits in your system tray and watches for Tarkov raids and Arena matches. When a raid or match starts, your browser or music app goes quiet. When the raid ends, by extract, death, or leaving, or when an Arena match concludes, your audio comes back exactly the way it was. No more alt tabbing to mute YouTube or Spotify before the shooting starts.

## Why it is BattlEye safe

* It only reads the plain text log files Tarkov already writes to its `Logs` folder, and it opens them read only.
* It never edits, moves, or writes any game file.
* It never reads or writes game memory.
* It never injects code into any process.
* It draws no overlays on top of the game.
* It makes no network calls of any kind.

Audio is changed only through the normal Windows volume mixer, plus the play pause media key in the pause modes.

## Raid audio modes

Pick a mode from the tray menu or set `mode` in `config.json`.

| Mode | `config.json` value | What happens on raid start | What happens on raid end |
| --- | --- | --- | --- |
| Fade & Mute (default) | `fadeMute` | Smooth 1 second fade to silence, then mute | Unmute and fade back to the exact volume you had |
| Fade & Pause | `fadePause` | Smooth fade down to silence, pause, then volume goes back to the saved level while paused | If still paused, volume drops to silence, playback resumes, and it fades back up to the saved level |
| Duck Volume | `duck` | Smooth fade down to a set level, 15% by default | Fade back to the exact volume you had |
| Pause Media | `pause` | Presses the play pause media key if a chosen app is playing sound | Presses it again only if SILENTIVM paused and the app is still silent |

Fade & Mute is the best pick for live streams and music, because live streams keep playing live while silent. Fade & Pause suits YouTube and music when a sudden pause feels abrupt. Pause Media suits regular videos and songs you want to pick up where you left off. The media key goes to whichever app Windows treats as the current media app, so keep the chosen app as the one playing.

## Supported apps

Chrome, Spotify, Edge, Firefox, Brave, and Opera GX are in the tray menu. Turn any of them on or off there, and more than one can be on at the same time. Any other app can be added by putting its process name (without `.exe`) in the `processes` list in `config.json`, and it will show up in the menu.

## Install

1. Download `SILENTIVM.exe` from the latest release, or build it yourself (see below).
2. Put it in its own folder, for example `C:\Tools\SILENTIVM`.
3. Double click `SILENTIVM.exe`. The S icon appears in the system tray. Right click it for the menu.

The logs folders for Escape from Tarkov and Escape from Tarkov: Arena are found automatically for Steam installs (every Steam library on every drive) and for BSG Launcher installs. If your game lives somewhere unusual, set `logsPath` in `config.json` to the game's `Logs` folder, or list several folders in `logDirs`.

SILENTIVM starts with Windows by default. Turn that off from the tray menu with **Start with Windows**.

### Windows SmartScreen

SILENTIVM is free and not code signed, so Windows may show a blue "Windows protected your PC" popup the first time you run it. That popup appears for any new unsigned app. Click **More info**, then **Run anyway**. You can also build the exe yourself from this source so you know exactly what is inside.

## Tray menu

* **Status** shows if SILENTIVM is watching, in a raid, or disabled.
* **Disable / Enable** turns raid audio control off or on.
* **Raid Audio Mode** picks Fade & Mute, Fade & Pause, Duck Volume, or Pause Media.
* **Duck Level** sets how loud ducked audio stays.
* **Apps** picks which apps are controlled.
* **Test** tries the current mode without waiting for a raid.
* **Start with Windows** turns auto start on or off.
* **Open config.json** opens the settings file.
* **Exit** restores your audio and closes SILENTIVM.

The tray icon dims while your audio is changed during a raid.

## config.json

```json
{
  "logsPath": "",
  "mode": "fadeMute",
  "duckPercent": 15,
  "fadeMs": 1000,
  "targets": [ "chrome" ],
  "processes": [ "chrome", "Spotify", "msedge", "firefox", "brave", "opera" ],
  "enabled": true,
  "startWithWindows": true
}
```

| Setting | Meaning |
| --- | --- |
| `logsPath` | Custom `Logs` folder. Leave empty to auto detect. |
| `logDirs` | Optional list of extra `Logs` folders, added to auto detection. |
| `mode` | `fadeMute`, `fadePause`, `duck`, or `pause`. |
| `duckPercent` | Volume kept in Duck Volume mode, from 0 to 100. |
| `fadeMs` | Fade length in milliseconds. |
| `targets` | Process names of the apps to control. |
| `processes` | Apps listed in the tray menu. |
| `enabled` | Whether raid audio control is on. |
| `startWithWindows` | Whether SILENTIVM starts with Windows. |

Changes saved in `config.json` are picked up within a few seconds while SILENTIVM runs.

## Build from source

1. Download or clone this repository.
2. Run `build.ps1` with PowerShell.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

The script uses the C# compiler included with .NET Framework 4.x on Windows 10 and 11, so Visual Studio is not needed. The result is `dist\SILENTIVM.exe` with the icon and a default `config.json` beside it.

The log-signal checks (raid start and end, and Arena match end versus round changes) can be run the same way:

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\run.ps1
```

## Crash safety

Before changing any audio, SILENTIVM saves the original state to `restore.state`. A small watchdog process waits in the background, and if SILENTIVM is killed or crashes mid raid, the watchdog puts your audio back.

## How raid detection works

* Raid start: Tarkov writes `|application|GameStarted:` to its application log when the raid begins.
* Raid end: Tarkov writes `GC mode switched to Enabled` when you leave the raid. This line also shows up in the menu and hideout, so it only counts while a raid is open. Arena uses the same application-log start line, and those Escape from Tarkov rules are unchanged.
* Arena match end: Arena writes `GameplayState: MatchEnd` to its lifecycle log when the overall match concludes. Audio comes back on that line, while the post-match screens are still up, instead of waiting until you load back into the main menu. `ApplicationState: Idle` still ends a match that never wrote `MatchEnd`, such as leaving to the menu. Both lines only count while a match is open.
* Arena round changes do not restore audio. `GameplayState: Finished` is the end of one round in modes such as BlastGang and TeamFight. `ApplicationState: Matching` is the queue, and it can also appear between rounds of a reconnect. A death (`GameplayState: Dead`) does not end the match either.
* Fade & Mute, Fade & Pause, Duck Volume, and Pause Media all restore on that single match-end signal. `silentivm.log` records the line that ended the match, for example `via GameplayState: MatchEnd`.
* If the game closes or restarts during a raid or match, it is treated as ended.

## License

[MIT](LICENSE). Copyright (c) 2026 AVGVSTVS.

Escape from Tarkov is a trademark of Battlestate Games. SILENTIVM is an independent project and is not affiliated with Battlestate Games.

Made by AVGVSTVS: https://x.com/AVGVSTVS_
