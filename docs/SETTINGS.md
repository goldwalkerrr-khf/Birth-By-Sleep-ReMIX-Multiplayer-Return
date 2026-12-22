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
settings_version=2   ; the settings layout the file was last updated for; MirageNet keeps it current, don't edit it

[Network]
LanPort=47821        ; UDP port for LAN / direct-IP hosting (forward it on your router to host over the internet)
MaxPlayers=3         ; most players when hosting, 2-6 (Arena / Command Board used 3 on PSP, Versus / Rumble Racing 6)
Password=            ; optional password for LAN / direct-IP sessions (not used for Steam lobbies); stored here in plain text
Steam=true           ; use Steam lobbies and Steam networking for online play
SteamCallbacks=true  ; receive Steam invites while the game is running
LastAddress=         ; the address last joined from the in-game Mirage Link (written by MirageNet)

[Arena]
AutoOnline=true      ; while you are connected to other players, the Mirage Arena lobby goes online by itself when
                     ; you enter it; false = only when ticked in Mirage Link
LoadOtherCharacters=true ; in the lobby, load the model of another player's character (Ventus, Aqua, Terra) so you
                     ; see them; false = players using a character the lobby has not loaded stay hidden there.
                     ; The arena loads every player's character by itself.
SeparateStyleResources=false ; experimental: in matches the other players' Command Styles load into resource groups
                     ; of their own, so their style changes never unload yours; false = everyone shares one group
StyleWaitMs=1500     ; how long a Command Style change waits for the other players to confirm it (250-10000)

[UI]
ShowWindow=true      ; show the Mirage Link window at startup (Ctrl+F12 toggles it at any time)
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
| 3 | `[Arena] SeparateStyleResources` | `true` | `false` (the PSP's per-player groups crashed the PC's loader) |

A file from before the change that still has the old default moves to the new one; a value you set yourself after the
change is kept.
