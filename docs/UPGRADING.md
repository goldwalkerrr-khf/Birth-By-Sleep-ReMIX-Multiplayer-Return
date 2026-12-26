# Updating MirageNet

How to move to a new MirageNet version, what happens to your settings and install record, and what to do when Steam
updates the game.

## Everyone updates together

Players can only play together on the same MirageNet **build id**: the version plus a hash of the source code, for
example `0.1.0+0123456789ab`. A release ZIP and a copy built from the same tag have the same build id; two copies of
the same version built from different code don't. The handshake refuses a different build id, and the session lists
grey such sessions out ([TROUBLESHOOTING.md](TROUBLESHOOTING.md#greyed-sessions)).

* The first line of `<game>\MirageNet\logs\MirageNet.log` shows your build id, and so does the name of a ZIP made with
  `share.cmd`. The Mirage Link window title shows only the version.
* A section headed "Protocol" in [CHANGELOG.md](../CHANGELOG.md) means the network protocol changed: every player
  must update before playing again.
* So agree on a release with the people you play with, and all install that same one.

## Updating from a release ZIP

1. Close the game.
2. Extract the new `MirageNet-<version>.zip` (on Windows, unblock it first if needed: right-click > Properties >
   Unblock).
3. Run `install.cmd` from the extracted folder and press Enter twice (on Linux: `bash scripts/install.sh`).
   It replaces `MirageNet.dll`, `BouncyCastle.Cryptography.dll` and the config next to the game exe, and rewrites the
   install record.

Or copy the three files from the ZIP (`MirageNet.dll`, `BouncyCastle.Cryptography.dll` and
`KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config`) over the old ones by hand. An update from a version without
`BouncyCastle.Cryptography.dll` needs it too: without it, LAN and direct-IP play stay off (Steam play still works).
Then run the installer once anyway when you can, or read the note on the install record below.

## Updating from the sources

Close the game, update your clone (`git pull`), then run `install.cmd`. It always builds first; if the build fails,
nothing in the game folder changes. `share.cmd` then makes a ZIP of exactly that build for the people you play with.

## What the installer keeps and changes

* **Settings, logs and research dumps** in `<game>\MirageNet` are never touched by the installer.
* **The install record** (`MirageNet\install.json`) is rewritten: the new version and build id, where it came from
  (sources or release ZIP), the time, and the SHA-256 of the three installed files. The uninstaller uses these hashes to
  remove only files it can identify as MirageNet's.
* **A config backup** made by an earlier install stays recorded as long as the file is still there, so the
  uninstaller can still put it back. If the config next to the exe isn't MirageNet's again (another mod replaced it),
  the installer backs it up under a new name; the earlier backup then stays on disk but is no longer recorded, and the
  installer says so.
* **After an update by hand** the record still holds the old hashes, so `uninstall.cmd` keeps the new
  `MirageNet.dll` and warns. Run `install.cmd` once to bring the record up to date, or remove the file by hand.

## Settings

Your `MirageNet.ini` is updated the first time a new MirageNet version starts. Nothing you chose is changed:

* settings the new version adds are added to your file, with their comments, at the end of their section;
* when a version changes a default, a setting still at the **old default** (one you never changed) moves to the new
  one, and the log says so, for example `Settings: Research.Enabled true -> false (the new default; it was the old
  one)`. A value you chose is kept;
* your comments, other lines and their order stay as they are;
* `settings_version` under `[General]` records the settings layout the file was last updated for. MirageNet keeps it
  current; don't edit it.

The defaults that changed so far:

| settings_version | Setting | Old default | New default |
|---|---|---|---|
| 2 | `[Research] Enabled` | `true` | `false` |
| 4 | `[UI] ShowWindow` | `true` | `false` |
| 5 | `[Network] MaxPlayers` | `3` | `6` |

[SETTINGS.md](SETTINGS.md) describes every setting. Going back to an older MirageNet leaves the file as it is; the
older version ignores settings it doesn't know.

## After a game update

MirageNet works only with the exact game build its addresses were made for (the Steam release of July 2024). When
Steam updates the game:

* MirageNet logs `Unsupported build: ...` and `Game hooks disabled. Networking and chat still work, but no game state
  is shared.`, and stays out of the game. Your game and saves are not affected.
* The installers refuse the new exe (unless `-Force`, which installs a MirageNet that stays passive).
* Multiplayer needs a MirageNet release made for the new build, and every player needs both the game update and that
  release.

[GAME-UPDATES.md](GAME-UPDATES.md) describes this in detail: what happens after an update, how to check your game
build with `tools/re/check-game.py` and report a new one, and how a maintainer supports it.
