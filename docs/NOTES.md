# Papers, Please: working notes

Started 2026-11-30. Path: build from zero. Design chosen by owner: **shared desk**
(host runs the only simulation; every player sees the same desk with their own cursor and can
drag documents, stamp, and use the rulebook).

## Observed
- Steam app 239030, build id 10817815, game version 1.4.11.124.
- Unity 2020.3.34f1, IL2CPP (GameAssembly.dll, global-metadata.dat version 27).
- Ships Steamworks.NET + steam_api64.dll.
- Hub: no directory entry, no issues or PRs for this game (checked at hub commit 836ec31).
- Loader: BepInEx 6.0.0-pre.2 Unity.IL2CPP win-x64 (metadata 27 is inside its 23-29 range).
  Copy `steam_appid.txt` (239030) next to the exe of a test copy, or Steam may relaunch the
  original install.

- BepInEx pre.2 loads: "Chainloader startup complete" on Unity 2020.3.34f1, interop generated
  (Assembly-CSharp interop: 1328 types). Game code is Haxe compiled to C# (namespaces `play.*`,
  `app.*`, `data`, `haxe.*`).
- Desk classes: `play.day.booth.Booth`, `DeskItem`, `DeskItemDragHelper`, `Paper`, `Stamp`,
  `StampBar`, `StampDesk`, `Carousel*`, `InspectUi`, `KeyDesk`, `Filer`, `TravelerEnt`.
- Input: `app.ent.Input.update(HostState)`; `HostState.hostPointers` (Array of `HostPointer`
  {id, down, fromTouch, worldPos}); `Input.pointers` (Array of `Pointer`, each with its own
  `capturingEnt`). There is a `play.Upgrade_BOOTH_MULTITOUCH` (tablet heritage).
- **Probe plugin, run 2026-11-30:** `Input.POINTER_COUNT=3`, `input.pointers=3`,
  `hostState.hostPointers=3` on the PC build. The engine already carries 3 pointer slots per frame.
- `test.auto` namespace: the developer's own autoplayer (`AutoInput`, `AutoPlayer`,
  `AutoStepTraveler_*`: stamp, give, interrogate, confiscate...). Candidate in-game bot for QA.

- **Save redirect, run 2026-11-30:** a Harmony postfix on `app.CommandLine.fromArgs` that sets
  `savedir` moves all saves (settings.sav, stats.sav) into a test folder. The owner's save folder
  (`%APPDATA%\3909\PapersPlease`) stayed unchanged; the load screen showed no days.
- **Pointer injection, run 2026-11-30 (day 1, bulletin on desk):** a Harmony prefix on
  `Input.update` writes `down/worldPos/fromTouch` into `HostState.hostPointers[slot]`; the game copies
  it into `Input.pointers[slot]` the same frame.
  - Slot 0 (control): bulletin captured and dragged, delta exactly (150,40) as injected.
  - Slots 1 and 2, default flags: pointer is down at the right place but nothing captures it.
    Every DeskItem has `multitouchEnabled=False` on PC.
  - Setting `DeskItem.multitouchEnabled = true` (prefix on `DeskItem.react`): slots 1 and 2 (mouse
    and touch flag) capture and drag the bulletin. Slot 1's first run gave exactly (150,40); later runs
    hit the desk edge (the item was already at the right side), so their X delta is smaller.

### Mod v0.1.0: Steam lobby + shared cursors (2026-11-30)
- **Steam flat API** in the shipped steam_api64.dll: `SteamUser_v021`, `SteamFriends_v017`,
  `SteamMatchmaking_v009`, `SteamNetworking_v006`, `SteamUtils_v010`. Steamworks.NET
  (`com.rlabrecque.steamworks.net`) uses **manual dispatch**, yet polling
  `ISteamUtils::IsAPICallCompleted/GetAPICallResult` still returned `LobbyCreated_t` (id 513,
  16 bytes). No callback hooking needed for create.
- **Lobby test (owner's account, run 2026-11-30):** friends-only lobby created, members=1,
  owner = self, lobby data tag read back, lobby left after 25 s. Zero errors.
- **Two-copy bot test over loopback UDP (run 2026-11-30):** host + guest, both with a circling
  bot cursor. Guest joined as player 2; cursors exchanged both ways at 30 Hz (log `age=0.0s`).
  The host window capture (PrintWindow) shows the guest's cursor and name tag drawn over the game.
- **World-to-screen map:** the game draws into a RenderTexture on `HostUnity.screenQuad`; world size
  `Game.width()/height()` = 570x320. Mapping through the quad's screen rect matched the real mouse
  within 1-6 px.
- **IL2CPP stripping (this build):** `GUI.Label`, every `GUI.DrawTexture` overload and
  `Graphics.DrawTexture` throw "Method unstripping failed". Interop lacks `Texture2D(w,h)`,
  `Texture2D(w,h,fmt,mip)`, the `Color32` 4-arg ctor and generic `GameObject.GetComponent<T>`.
  Working route: clone `HostUnity.phantomCursor` (MeshRenderer, `Unlit/PhantomCursorShader`, 1x1
  quad) with `Object.Instantiate`, set `material.mainTexture` to a CPU-rasterised texture
  (`Texture2D(w,h,fmt,mip,linear)` + `SetPixels32`), place it at z between camera (-2) and screen
  quad (0). Texture rows go top-down on that quad.
- The game's Haxe `Math` and `Array` classes in the global namespace shadow `System.Math`/`System.Array`
  in plugin code; qualify them.

### Mod v0.2.0: input lockstep desk sync + installer (2026-11-30)
- **Determinism hooks that exist in the game** (built for the developer's autoplayer):
  static `app.Clock.fixedFrameDelta` (0 by default; 1/60 gives fixed steps), seeded `app.Rand`
  (xorshift a,b,c,d), seed entering through `play.Bootstrap.__hx_ctor_play_Bootstrap(.., int seed)`
  (normally clock-based: two copies got different seeds). Saves are persistent strings:
  `HostUnity.UnityPlatformDisk.getPersistentString/setPersistentString(name)`, files `<name>.sav`.
- **Reboot into a synced game:** `HostUnity.CreateGame(platform.kind)` recreates the game in place
  (title screen), with the seed patched and the disk served from an in-memory copy of the host's
  save strings. Back to normal the same way.
- **Lockstep:** prefix on `HostUnity.Update` runs it only when the frame's inputs are known (60 steps/s);
  prefix on `app.ent.Input.update` writes each player's pointer into `HostState.hostPointers[slot]`
  and clears `keyDowns`. Local mouse is read from `UnityEngine.Input` (the HostState is overwritten).
  `DeskItem.multitouchEnabled` forced on so slots 1-2 drag papers. `CursorEnt.draw` skipped; the
  overlay draws all cursors live.
- **Bot tests over loopback UDP (runs 2026-11-30):** host bot scripted Title -> Story -> New -> intro
  -> news -> day 1; guest bot random clicks/drags as player 2. State hash (frame, screen class,
  every DeskItem id + worldRect) every 30 frames compared on the host:
  - debug build, delay 5: identical hashes to frame 4800+ (80 s), 0 desyncs; two PrintWindow
    captures at the same moment show pixel-identical desks.
  - release 0.2.0 installed by the setup, delay 8: identical to frame 5400 (90 s), 0 desyncs, 0 errors.
  - Host stop: both copies leave lockstep at the same frame and reboot to single player.
  - Version guard: a v1 peer was refused by the v2 host.
- First lockstep bug found by the bots: frames executed before a guest finished loading were never
  resent (deadlock at frame 5). Fixed with guest heartbeats carrying the frame they need.
- **Setup (`PapersPleaseCoop-Setup.bat`, PowerShell in a .bat, mod DLL embedded and hash-pinned)**
  tested against a fake Steam library (`COOP_STEAM_ROOT`): first install with real BepInEx download,
  re-run (no-op), update (backs up old DLL), wrong GameAssembly.dll refused with nothing changed,
  uninstall (folder identical to clean copy except the setup log), install from local zip.
  Pins: GameAssembly.dll SHA-256 2a815dde..., BepInEx zip 616ec7eb..., BepInEx core d77b1d35....

## Derived
- Shared desk fits a host-authoritative model: guests send input intents (cursor position,
  grab/drop/stamp), host applies them to its desk and streams desk state back. No lockstep needed.

- Shared-desk plan: Harmony prefix on `Input.update` writes each guest's cursor into a spare
  `hostPointers` slot (1 and 2), so up to 3 players (host + 2) map onto pointers the game already has.
  Guests see the desk via a host-to-guest state or video stream (not decided).

## Unknown
- Steam join by a second account, Steam P2P packets between two accounts, and the invite overlay
  (needs a friend or second account; the test copy is not launched through Steam, so the overlay
  may not be injected).
- Clicking the panel's buttons with a real mouse (tests used command-line switches).
- Lockstep over the internet (Steam P2P, real latency); only loopback UDP tested.
- Whether stamps, lever, shutter and other buttons react to pointers 1-2 (only desk drags tested).
- Long sessions: nights, endings, audio-driven timing (`PlatformAudio.getPlayPosition` exists) could
  break determinism; the hash would show it.
- Co-op progress is not written back to anyone's saves.
- Two pointers dragging two different items at the same time (only one pointer at a time tested).
- Stamps, stamp bar, rulebook pages, inspect mode, giving papers back and the shutter/lever with
  pointers 1-2 (only desk dragging tested).
- Whether forcing `multitouchEnabled` changes anything for the host's own mouse.
- How guests see the desk: mirrored state in their own copy vs. streamed video.
- External co-op attempts (Nexus, Thunderstore, GitHub, forums) not searched yet.

## Log
- 2026-11-30: copied the install to a test folder, installed BepInEx pre.2, first launch to
  generate interop.
