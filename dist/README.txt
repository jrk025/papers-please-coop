PAPERS, PLEASE CO-OP 0.3.7

KEYS:  F1 = host co-op lobby   F2 = host versus lobby   F3 = menu
=========================================

Two modes, up to 3 players:
  CO-OP   - everyone works the same border booth, games kept in sync.
  VERSUS  - everyone plays their own Endless booth with the SAME travelers;
            whoever has the most points when everyone is done wins.

Needs: Papers, Please on Steam (Windows), version 1.4.11.124 (the current Steam version).
Everyone must install the SAME setup file.


INSTALL (everyone)
------------------
1. Close Papers, Please.
2. Double-click PapersPleaseCoop-Setup.bat, then choose 1 (Install / update).
   - If Windows says "Windows protected your PC": click "More info", then "Run anyway".
   - The setup finds the game through Steam, downloads BepInEx (mod loader, 34 MB,
     checked against a fixed checksum) and installs the mod into the game folder.
3. Start Papers, Please from Steam. The FIRST start takes 1-2 minutes. That is normal.

If the setup prints a PROBLEM box, follow what it says there.
Its log is "PapersPleaseCoop-setup.log" in the game folder.


VERSUS (ENDLESS PVP)
--------------------
Host:
  Open ENDLESS from the main menu and press F2.
  (F2 hosts a versus lobby and opens the Steam invite window: invite your friend.)
Friend:
  Accept the Steam invite, or press F2 when the top-left says
  "<HOST> IS HOSTING A VERSUS LOBBY - PRESS F2 TO JOIN".
Then, on the normal Endless screen:
  Pick Timed / Perfection / Endurance and a course, press PLAY.
  Both games start that same run with the same travelers.
  (Either player can press PLAY. The F3 menu can also start a round.)
The top-left line shows everyone's points live. As soon as ONE player's run is over
(penalty in Perfection, time up, or quit from the pause menu) the round ends for
everyone: every run stops, the scores at that moment decide, and the winner is
shown in a box at the bottom of the screen. Everyone stays in the lobby.
Rematch: back on the Endless screen, press PLAY again.
The friend does not need Endless unlocked: when the host presses PLAY, the friend's
game starts the run directly. (To press PLAY yourself you need the Endless screen.)


CO-OP (SHARED DESK)
-------------------
Host:
  F1  (hosts a co-op lobby and opens the Steam invite window)
Friend:
  accept the invite, or press F1 when the top-left says "<HOST> IS HOSTING A CO-OP LOBBY"
Then wait: 3 seconds after a friend joins, everyone's game restarts at the title screen
and from then on runs in sync. Nobody needs to press anything.
The host's co-op save is used, so the host picks Story / the day as usual.

CO-OP SAVE (new in 0.3.7)
  The co-op story is saved on the HOST's pc, in its own folder next to the game's saves
  (%APPDATA%\3909\PapersPlease-coop). The next co-op game continues it: open Story and pick the day.
  The very first co-op game starts from a copy of the host's own saves.
  Your own single player saves are never changed by co-op.
  Start over: host presses F3 > START A NEW CO-OP SAVE (click twice). The old co-op save
  is kept in a folder named PapersPlease-coop-old-<date>.
  To keep playing the same co-op story, the same player has to host.

The line in the top-left corner always says what is going on:
  CO-OP: SYNCED - 2 PLAYERS          (green)  everything is fine
  CO-OP: ... JOINED - SYNCING IN 3   (green)  about to start
  CO-OP: WAITING FOR <name>...       (yellow) connection is slow, it continues by itself
  CO-OP: ... IS WAITING              (yellow) a 3rd player joined late: host presses
                                              F3 > RESTART CO-OP GAME to let them in
If it does NOT say SYNCED, you are each playing your own game.
If a game stops responding for 20 seconds, co-op stops by itself and says why
(CO-OP: STOPPED ...). Then send the HOST's BepInEx\LogOutput.log: it now also
contains what happened on the friend's pc.

Everyone uses their own mouse. Players 2 and 3 can drag papers on the desk.
F3 shows who is connected; CLOSE LOBBY / LEAVE LOBBY ends co-op.


KNOWN LIMITS
------------
- Only the host keeps the co-op save. If someone else hosts, it is their co-op save.
- No keyboard in a co-op game (mouse only; Esc does nothing).
- Stamps, lever, shutter and other buttons may only react to the host (player 1).
  Players 2-3 can always move papers.
- Join before the host presses START CO-OP GAME; joining a running game is not supported.
- A slow connection makes the game pause briefly while it waits for the other player.


IF SOMETHING GOES WRONG
-----------------------
Send these files from the game folder to whoever gave you the mod:
  BepInEx\LogOutput.log        (look for lines with [coop] and "DESYNC")
  PapersPleaseCoop-setup.log
The menu (F3) shows "DESYNC AT FRAME ..." if the games drift apart.


UNINSTALL
---------
Run PapersPleaseCoop-Setup.bat and choose 2 (Uninstall).
It removes the mod and the BepInEx it installed. Saves are not touched.
