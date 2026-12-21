# Settings

MirageNet keeps its settings in `<game>\MirageNet\MirageNet.ini`. It makes the file at the first start, with a comment
above every setting. You can edit it with any text editor; edits take effect at the next game start. Comments go on
their own lines and start with `;`.

The Mirage Link window saves your **name** and **character** to the file as you change them, a moment after the
change and away from the game thread. Only the changed lines are rewritten; your comments, other keys and their order
stay as they are. A test copy started with `launch-instance2.cmd` shares the file and never saves to it.

When a new MirageNet version adds settings, they are added to your file with their comments, at the end of their
section, and nothing you set is changed. When a version changes a default, a setting still at the old default (one you
never changed) moves to the new one, and the log says which setting moved; a value you chose is kept.

```ini
[General]
PlayerName=          ; name shown to other players; empty = your Steam name
Character=Ventus     ; Terra, Ventus or Aqua (for the player list until the game reports your character)
FilterText=true      ; show other players' names, chat and lobby names as *** when they contain rude words or links
                     ; (your own text is never changed on your screen); false = show everything as sent
settings_version=1   ; the settings layout the file was last updated for; MirageNet keeps it current, don't edit it

[Network]
LanPort=47821        ; UDP port for LAN / direct-IP hosting (forward it on your router to host over the internet)
MaxPlayers=3         ; most players when hosting, 2-6 (Arena / Command Board used 3 on PSP, Versus / Rumble Racing 6)
Password=            ; optional password for LAN / direct-IP sessions (not used for Steam lobbies)
Steam=true           ; use Steam lobbies and Steam networking for online play
SteamCallbacks=true  ; receive Steam invites while the game is running

[UI]
ShowWindow=true      ; show the Mirage Link window at startup (Ctrl+F12 toggles it at any time)

[Research]
Enabled=true         ; records which multiplayer code paths run (logs and object dumps in MirageNet\research)

[Debug]
VerboseLog=false     ; more detail in the log
```

The comments in the real file sit on the line above each setting; they are shown on the same line here only to keep
this page short.
