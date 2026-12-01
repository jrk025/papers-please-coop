# Papers, Please Co-op

**Website: https://jrk025.github.io/papers-please-coop/**

Online multiplayer mod for **Papers, Please** (Steam, Windows, game version 1.4.11.124), up to 3 players over Steam lobbies.

- **CO-OP (F1)** – everyone works the same border booth; the games run in input lockstep.
- **VERSUS (F2)** – everyone plays their own Endless booth with the same travelers; most points wins.
- **F3** – menu.

## Install

Download `PapersPleaseCoop-Setup.bat` from the [latest release](../../releases/latest), close the game, double-click the file and choose **1 (Install / update)**.
The setup finds the game through Steam, downloads BepInEx 6.0.0-pre.2 (checksum-pinned) and installs the mod. Everyone must use the same setup file.
Full player instructions: [dist/README.txt](dist/README.txt). Uninstall: run the setup again and choose **2**.

## Build from source

Requirements: .NET SDK 6+, a copy of the game with BepInEx 6.0.0-pre.2 (Unity.IL2CPP) installed and launched once (so `BepInEx/interop` exists).

```powershell
dotnet build PapersPleaseCoop -c Release -p:GameDir="C:\path\to\Papers Please"
py -3 -I installer/build-installer.py PapersPleaseCoop/bin/Release/net6.0/PapersPleaseCoop.dll 0.3.7 dist
```

The second command packs the DLL into `dist/PapersPleaseCoop-Setup.bat` (PowerShell setup in a .bat, DLL embedded and hash-pinned).

## Layout

| Path | What |
| --- | --- |
| `PapersPleaseCoop/` | The BepInEx plugin (lockstep, versus mode, Steam lobby/P2P, overlay) |
| `Probe/` | Small research plugin used to explore the game's input system |
| `installer/` | Setup template and the script that builds the .bat |
| `dist/README.txt` | Player instructions shipped with the release |
| `docs/NOTES.md` | Reverse-engineering and test notes |
| `docs/index.html` | The website (GitHub Pages) |

Not affiliated with Lucas Pope / 3909 LLC. You need your own copy of the game.
