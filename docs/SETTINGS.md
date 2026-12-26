# Settings

MirageNet keeps its settings in `<game>\MirageNet\MirageNet.ini`. It makes the file at the first start, with a comment
above every setting. You can edit it with any text editor; edits take effect at the next game start. Comments go on
their own lines and start with `;`.

The Mirage Link window saves your **name** and **character** to the file as you change them, a moment after the
change and away from the game thread. Only the changed lines are rewritten; your comments, other keys and their order
stay as they are. If the file can't be written at that moment (another program has it open, for example), the change
is kept and MirageNet tries again a moment later, up to three times after each change, and once more when the game
exits; the log says `Could not save settings` each time. A test copy started with `launch-instance2.cmd` shares the
file and never saves to it.

When a new MirageNet version adds settings, they are added to your file with their comments, at the end of their
section, and nothing you set is changed. When a version changes a default, a setting still at the old default (one you
never changed) moves to the new one, and the log says which setting moved; a value you chose is kept.

## Safe mode and turning MirageNet off

* **Hold Shift while the game starts** (until the title screen appears is plenty): MirageNet loads, writes one line
  to its log (`safe mode (Shift held)`) and does nothing else for that run: no game hooks, no networking, no Mirage
  Link window, and the settings file isn't touched. Use it when the game misbehaves and you want to rule MirageNet out.
* **`Enabled=false`** in `[General]` does the same on every start, until you set it back to `true`. The log says
  `turned off ([General] Enabled=false in MirageNet.ini)`.

## Every setting

```ini
[General]
Enabled=true         ; false = MirageNet stays off (no hooks, networking or window); Shift at start = once
PlayerName=          ; name shown to other players; empty = your Steam name
Character=Ventus     ; Terra, Ventus or Aqua (for the player list until the game reports your character)
FilterText=true      ; show other players' names, chat and lobby names as *** when they contain rude words or links
                     ; (your own text is never changed on your screen); false = show everything as sent
settings_version=5   ; the settings layout the file was last updated for; MirageNet keeps it current, don't edit it

[Network]
LanPort=47821        ; UDP port for LAN / direct-IP hosting (forward it on your router to host over the internet)
MaxPlayers=6         ; most players when hosting, 2-6 (arena matches and Command Board take 3, Rumble Racing and Versus up to
                     ; 6); in the game: Mirage Link, Host a session, Room for ... players
Password=            ; optional password for LAN / direct-IP sessions (not used for Steam lobbies); stored here in plain text
SendRate=60          ; how many times a second your player goes out to the others, 15-60; 60 is once per frame, as on
                     ; PSP. Lower it only if someone's connection can't keep up
Steam=true           ; use Steam lobbies and Steam networking for online play
SteamCallbacks=true  ; receive Steam invites while the game is running
LastAddress=         ; the address last joined from the in-game Mirage Link (written by MirageNet)

[Arena]
AutoOnline=true      ; while you are connected to other players, the Mirage Arena lobby goes online by itself when
                     ; you enter it; false = only when ticked in Mirage Link
LoadOtherCharacters=true ; in the lobby, load the model of another player's character (Ventus, Aqua, Terra) so you
                     ; see them; false = players using a character the lobby has not loaded stay hidden there.
                     ; The arena loads every player's character by itself.
KeepStyleResources=true ; in matches, a player's Command Style change leaves the files of the others' styles loaded, so
                     ; their effects and moves stay; false = every change unloads them, as the PC game does
StyleWaitMs=1500     ; how long a Command Style change waits for the other players to confirm it (250-10000)
ShowMoveEffects=true ; show the effects of the others' finishers, D-Links and Shotlocks that the game itself only shows
                     ; to whoever does them; false = as on PSP

[UI]
ShowWindow=false     ; open the Mirage Link window with the game; not needed, the same is in the game itself
                     ; (Ctrl+F12 shows or hides the window at any time)
InGameLink=true      ; Mirage Link inside the game, in the game's own window: the arena terminal or F9 opens it

[Research]
Enabled=false        ; development only: logs which multiplayer code paths run and writes memory dumps of game
                     ; objects to MirageNet\research; leave it off unless you help with reverse engineering

[Debug]
VerboseLog=false     ; more detail in the log
```

The comments in the real file sit on the line above each setting; they are shown on the same line here only to keep
this page short.

## Defaults that changed

| settings_version | Setting | Old default | New default |
|---|---|---|---|
| 2 | `[Research] Enabled` | `true` | `false` (memory dumps are for development runs only) |
| 4 | `[UI] ShowWindow` | `true` | `false` (Mirage Link is in the game) |
| 5 | `[Network] MaxPlayers` | `3` | `6` (races and versus with preset decks take six) |

A file from before the change that still has the old default moves to the new one; a value you set yourself after the
change is kept. `[Arena] SeparateStyleResources` is gone (`KeepStyleResources` replaced it); a line with it is ignored.
