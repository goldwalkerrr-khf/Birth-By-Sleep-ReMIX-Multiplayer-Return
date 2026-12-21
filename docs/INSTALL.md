# Installing and removing MirageNet

MirageNet adds two files next to the Birth by Sleep exe in the KINGDOM HEARTS HD 1.5+2.5 ReMIX folder, and a
`MirageNet` folder for its settings, logs and install record:

* `MirageNet.dll`, the mod;
* `KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config`, which tells the game's .NET runtime to load it.

No game file is changed, so Steam's "Verify integrity" doesn't flag anything.

## Supported game build

Only the **Steam** release of July 2024 (Steam buildid 15194255) is supported: its Birth by Sleep exe has the PE
timestamp `0x669E3897` and image size `0x111BC000`. Other releases, such as the Epic Games Store version, aren't
supported. `install.cmd` reads the exe's header and refuses any other build; on another build MirageNet would only
log "unsupported build" and stay passive. `INSTALL.txt` in the release ZIP shows how to check the exe by hand.

## Install with install.cmd (Steam)

Close the game, then double-click `install.cmd`, either in a clone of this repository or in an extracted release
ZIP. It:

1. finds the game through your Steam libraries (or takes `-GameDir`, see below) and checks that the folder holds the
   Birth by Sleep exe;
2. checks the exe build (see above) and refuses while the game is running;
3. in a clone, builds MirageNet from the sources first (`scripts\build.ps1`), and stops before touching the game
   folder if the build fails; from a release ZIP it uses the ZIP's `MirageNet.dll` and config as they are;
4. backs up an existing `...exe.config` that isn't MirageNet's (for example another mod's) to
   `...exe.config.bak-<date>-<time>`;
5. copies the two files through temporary files, so a failed copy never leaves a half-written file;
6. writes `<game>\MirageNet\install.json`: version and build id, each installed file with its SHA-256, the config
   backup if any, and the install time.

Options (pass them to `install.cmd` from a command prompt):

| Option | Effect |
|---|---|
| `-GameDir "<game folder>"` | Install into that folder (it must hold the Birth by Sleep exe). `MIRAGENET_GAME_DIR` works too. |
| `-WhatIf` | Dry run: lists every change and changes nothing (no build either). |
| `-Force` | Installs even if the exe isn't the supported build; MirageNet then stays passive in the game. |

The `.cmd` files run the matching script in `scripts\` with PowerShell's execution policy bypassed for that one run,
because Windows blocks `.ps1` scripts by default; your system setting is not changed.

## Manual install from the release ZIP

Each release has `MirageNet-<tag>.zip`, built by CI from the tagged sources. To install without any script, copy
`MirageNet.dll` and `KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config` from the ZIP into the game folder, next to
the exe. If a config with that name is already there, rename it first. `INSTALL.txt` in the ZIP has the details and
`SHA256SUMS.txt` the hash of every file.

A ZIP and a copy built from the sources of the same tag have the same build id (a hash of the sources), so their
players can play together.

**Verify a download:** `gh attestation verify MirageNet-<tag>.zip -R goldwalkerrr-khf/MirageNet` (with the
[GitHub CLI](https://cli.github.com/)) shows that the ZIP was built by GitHub Actions from this repository, and the
release notes give its SHA-256. See [RELEASING.md](RELEASING.md#verify-a-download).

## Uninstall

Double-click `uninstall.cmd`. It refuses while the game is running, then:

* removes `MirageNet.dll` only if it matches the SHA-256 in the install record, or, without a record (a manual
  install), if it is a MirageNet assembly; otherwise it keeps the file and warns;
* removes the config only if it is MirageNet's (it names `MirageNet.Loader`);
* puts back the config backup recorded at install. Without a record it doesn't guess: it names the newest
  `...exe.config.bak-*` file, and `-RestoreBackup` restores it;
* removes the install record and keeps the `MirageNet` folder (settings, logs, research dumps) unless `-Purge`;
* prints what it removed, restored and kept. It says the folder is as before only when that is true.

`-WhatIf` and `-GameDir` work as for install.

To uninstall by hand: delete `MirageNet.dll` and `KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config` from the game
folder, rename a `...exe.config.bak...` file back if you had one, and delete the `MirageNet` folder if you don't want
your settings and logs.

## Troubleshooting

* **"Could not find ..."**: pass `-GameDir "<game folder>"`. In Steam: right-click the game > Manage > Browse local
  files shows the folder.
* **"not the build MirageNet supports"**: the exe isn't the July 2024 Steam build. If Steam updated the game,
  MirageNet needs new addresses; `-Force` installs anyway, but the mod stays passive.
* **"Birth by Sleep is running"**: close the game (and a second test copy, if any) and run the script again.
* **"The build failed"**: nothing in the game folder was changed. Run `build.cmd` to see the compiler errors, or use
  a release ZIP.
* **Kept files after uninstall**: a `MirageNet.dll` that doesn't match the record (for example one copied by hand
  later) or a config that isn't MirageNet's is never deleted; remove it by hand if you're sure.
* **Windows blocked the download**: right-click the ZIP > Properties > Unblock, then extract it again.
* **Nothing happens in game**: check `<game>\MirageNet\logs\MirageNet.log`. Its first line shows the build id,
  and a "Game build check" line (or an "unsupported executable" warning) follows. A "safe mode (Shift held)" or
  "turned off" line means MirageNet was switched off for that run (see below).
* **The game misbehaves and you want to rule MirageNet out**: hold **Shift** while the game starts. MirageNet then
  logs one line and does nothing else for that run (no hooks, networking or window). `Enabled=false` under
  `[General]` in `MirageNet\MirageNet.ini` does the same on every start, until you set it back to `true`.
