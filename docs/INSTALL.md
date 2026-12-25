# Installing and removing MirageNet

MirageNet adds three files next to the Birth by Sleep exe in the KINGDOM HEARTS HD 1.5+2.5 ReMIX folder, and a
`MirageNet` folder for its settings, logs and install record:

* `MirageNet.dll`, the mod;
* `BouncyCastle.Cryptography.dll`, the unmodified [Bouncy Castle](https://www.bouncycastle.org/) cryptography
  library (MIT, see [NOTICE.md](../NOTICE.md)) that the LAN and direct-IP encryption uses. Without it MirageNet still
  loads and Steam play works, but LAN and direct-IP play stay off and the log says why;
* `KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config`, which tells the game's .NET runtime to load it.

No game file is changed, so Steam's "Verify integrity" doesn't flag anything.

## Supported game build

Only the **Steam** release of July 2024 (Steam buildid 15194255) is supported: its Birth by Sleep exe has the PE
timestamp `0x669E3897` and image size `0x111BC000`. Other releases, such as the Epic Games Store version, aren't
supported. `install.cmd` reads the exe's header and refuses any other build; on another build MirageNet would only
log "unsupported build" and stay passive. `INSTALL.txt` in the release ZIP shows how to check the exe by hand.

## On another PC, or for another player

Everyone who plays together needs exactly the same build. In your copy of this repository, double-click `share.cmd`: it
builds MirageNet and writes `dist\MirageNet-v<version>-<build id>.zip` (about 3 MB: MirageNet, the encryption library and
the installer; no game file, no settings, no logs). On the other PC:

1. extract the ZIP (right-click, *Extract all*) and close the game;
2. double-click `install.cmd` in it. If Windows says it protected your PC, choose *More info*, *Run anyway*: the file comes
   from another PC and is not signed;
3. press **Enter** twice: once for *Install*, once for *yes*.

Nothing has to be built or installed there. If your own game has another build than the ZIP, `share.cmd` says so: run
`install.cmd` in your copy too.

## Install with install.cmd (Steam)

Close the game, then double-click `install.cmd`, either in a clone of this repository or in an extracted release
ZIP. Double-clicked, it starts the guided mode (below); with any option it runs without questions. Either way it:

1. finds the game through your Steam libraries (or takes `-GameDir`, see below) and checks that the folder holds the
   Birth by Sleep exe;
2. checks the exe build (see above) and refuses while the game is running;
3. in a clone, builds MirageNet from the sources first (`scripts\build.ps1`), and stops before touching the game
   folder if the build fails; from a release ZIP it uses the ZIP's files as they are. Either way it checks that
   `BouncyCastle.Cryptography.dll` has the pinned SHA-256 (below) and changes nothing if it doesn't. A
   `BouncyCastle.Cryptography.dll` already in the game folder is replaced only if it is provably MirageNet's own: the
   install record lists it with the same SHA-256, or MirageNet is already there (also copied by hand) and the file is
   one of the BouncyCastle DLLs MirageNet releases have shipped. Without MirageNet there, the exact pinned file is
   kept as it is and recorded as there before MirageNet. Any other file (another mod's, perhaps) stops the install,
   and nothing is changed, overwritten or moved. One case can't be told apart: if MirageNet is already there and
   another mod later adds the very same pinned file, it is taken as MirageNet's and uninstall removes it; restore it
   from that mod if it stops loading;
4. backs up an existing `...exe.config` that isn't MirageNet's (for example another mod's) to
   `...exe.config.bak-<date>-<time>`. If the install record is gone (the `MirageNet` folder was deleted) while
   MirageNet's config is in place, it records the newest such backup again, so uninstall still puts it back;
5. copies the three files through temporary files, so a failed copy never leaves a half-written file;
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

### Guided mode

Double-clicking `install.cmd` or `uninstall.cmd` (no options, in a console window) shows a short menu:

```
  1  Install or update
  2  Uninstall
  3  Check only (changes nothing)
  Q  Quit
```

It then finds the game: Steam's folder comes from the registry (`HKCU\Software\Valve\Steam`, `SteamPath`), and every
library listed in `steamapps\libraryfolders.vdf` is searched for `steamapps\common\KINGDOM HEARTS -HD 1.5+2.5 ReMIX-`
holding the Birth by Sleep exe. If the game is in several libraries you pick one; if it isn't found you paste the
folder. It shows the plan (the same list as `-WhatIf`) and changes nothing until you answer. Enter takes *Install* in the
menu of `install.cmd` (*Uninstall* in that of `uninstall.cmd`) and means yes to installing; uninstalling needs a typed `y`.
*Check only* shows
whether the exe is the supported build and whether MirageNet is installed, then the plan, and asks nothing.

Any option at all (for example `-GameDir`, `-WhatIf`, `-Force`) turns the guided mode off, and so does a console that
can't answer: CI (`CI`, `GITHUB_ACTIONS` or `TF_BUILD` set), PowerShell's `-NonInteractive`, or redirected input or
output. Then the scripts behave exactly as before and never wait for an answer. `MIRAGENET_STEAM_ROOT=<folder>`
replaces the registry lookup (the tests use it with a fake Steam folder).

## Manual install from the release ZIP

Each release has `MirageNet-<tag>.zip`, built by CI from the tagged sources. To install without any script, copy
`MirageNet.dll`, `BouncyCastle.Cryptography.dll` and `KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config` from the
ZIP into the game folder, next to the exe. If a config with that name is already there, rename it first. `INSTALL.txt` in the ZIP has the details and
`SHA256SUMS.txt` the hash of every file.

A ZIP and a copy built from the sources of the same tag have the same build id (a hash of the sources), so their
players can play together.

**Verify a download:** `gh attestation verify MirageNet-<tag>.zip -R goldwalkerrr-khf/MirageNet` (with the
[GitHub CLI](https://cli.github.com/)) shows that the ZIP was built by GitHub Actions from this repository, and the
release notes give its SHA-256. See [RELEASING.md](RELEASING.md#verify-a-download).

## Uninstall

Double-click `uninstall.cmd` and choose *Uninstall* (the guided mode above), or run it with any option for no
questions. It refuses while the game is running, then:

* removes `MirageNet.dll` only if it matches the SHA-256 in the install record, or, without a record (a manual
  install), if it is a MirageNet assembly; otherwise it keeps the file and warns;
* removes `BouncyCastle.Cryptography.dll` only if it matches the SHA-256 in the install record, or, without a record,
  if it is the exact file MirageNet ships (the pinned SHA-256) and a MirageNet assembly was found next to it. A record
  from a version that didn't install it, a record that marks it as there before MirageNet, or no record and no
  MirageNet assembly (the pinned file left for another mod, as install treats it) means the file may be someone
  else's, so it stays;
* removes the config only if it is MirageNet's (it names `MirageNet.Loader`);
* puts back the config backup recorded at install, and lists any other `...exe.config.bak-*` backup the record
  doesn't name as kept; when nothing was put back, the newest one carries the hint to run `-RestoreBackup` next
  (not under `-WhatIf`, which leaves the record in place). Without a record it doesn't guess: it names the newest
  `...exe.config.bak-*` file, and `-RestoreBackup` restores it;
* removes the install record and keeps the `MirageNet` folder (settings, logs, research dumps) unless `-Purge`.
  `-Purge` removes a junction or symbolic link (the folder itself or one inside it) as a link only, never the
  contents of the folder it points to;
* prints what it removed, restored and kept. It says the folder is as before only when that is true.

`-WhatIf` and `-GameDir` work as for install.

To uninstall by hand: delete `MirageNet.dll`, `BouncyCastle.Cryptography.dll` (unless another mod uses it) and
`KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config` from the game folder, rename a `...exe.config.bak...` file back if you had one, and delete the `MirageNet` folder if you don't want
your settings and logs.

## Linux and Steam Deck (experimental)

The game runs on Linux and the Steam Deck through Proton. `scripts/install.sh` and `scripts/uninstall.sh` are bash
versions of the Windows scripts, for players there. **This is experimental: nobody has confirmed yet that MirageNet
works under Proton.** Please report what happened, good or bad, with the "Test result" issue form.

They need only bash and the standard command-line tools (coreutils); nothing is installed. They never build: run them
from an extracted release ZIP (they install the ZIP's three files), or from a clone where `bin/` has already been
built on Windows. ZIP files don't keep the executable bit, so start them with
`bash`. In a terminal, in the extracted folder:

```
bash scripts/install.sh            # the guided mode: menu, game found through Steam, plan, then Enter to install
bash scripts/uninstall.sh          # the same menu
```

The game is searched for in `~/.steam/steam`, `~/.local/share/Steam` and the Flatpak Steam
(`~/.var/app/com.valvesoftware.Steam/.local/share/Steam`), and in every library their `libraryfolders.vdf` lists,
which includes a Steam Deck's SD card. Options (any option turns the guided mode off; so does a terminal-less run,
for example in CI or with input or output redirected):

| install.sh | uninstall.sh | Effect |
|---|---|---|
| `--game-dir <folder>` | `--game-dir <folder>` | Use that game folder. `MIRAGENET_GAME_DIR` works too. |
| `--what-if` | `--what-if` | Dry run: lists every change and changes nothing. |
| `--force` | | Installs even if the exe isn't the supported build. |
| | `--purge` | Also removes the `MirageNet` folder (settings, logs). |
| | `--restore-backup` | Without an install record: restores the newest config backup. |
| `--steam-root <folder>` | `--steam-root <folder>` | Search only that Steam folder. `MIRAGENET_STEAM_ROOT` works too. |

They make the same checks as the Windows scripts: the exe build (refused unless `--force`), the game not running (a
process whose command line has the exe as an argument, as under Proton), a foreign config backed up as
`...exe.config.bak-<date>-<time>`, each file copied to a temporary name first and then renamed into place. They write
the same `MirageNet/install.json`, so `uninstall.cmd` can remove an install made by `install.sh` and the other way
round. Without an install record, `uninstall.sh` recognises `MirageNet.dll` by the file name in its version
information (`uninstall.cmd` reads the assembly name).

## Building from the sources: the BouncyCastle download

`MirageNet.dll` is built by `build.cmd` (`scripts\build.ps1`) with the C# compiler that ships with Windows. The
encryption library is not in the repository. The first build downloads its NuGet package,
`bouncycastle.cryptography.<version>.nupkg`, from nuget.org into `deps\` (ignored by git), then checks:

1. the package's SHA-256 against `Dependencies.BouncyCastlePackageSha256` in `src\Core\Dependencies.cs`;
2. the SHA-256 of `lib/net461/BouncyCastle.Cryptography.dll` inside it against `Dependencies.BouncyCastleDllSha256`;

and copies the DLL to `bin\`. A failed download, or either hash not matching, stops the build with an error that
names the problem ("BouncyCastle download failed", "BouncyCastle package hash mismatch", "BouncyCastle DLL hash
mismatch"); nothing unchecked is kept or copied.

**Offline builds:** once the package is in `deps\`, later builds use it and need no network. To build on a machine
without network, download the same `.nupkg` elsewhere (nuget.org, package `BouncyCastle.Cryptography`, the version in
`Dependencies.cs`) and put it in `deps\` by hand; the build checks it exactly as a download. `build.cmd -DepsOnly`
does only this step. `MIRAGENET_DEPS_URL` replaces the download address, for tests and offline mirrors; the pinned
hashes always apply.

Because the pins live in a source file, they are part of the build id: builds made with a different BouncyCastle
file have a different build id and refuse to connect to each other.

## Troubleshooting

The installer's messages ("Could not find ...", "not the build MirageNet supports", "Birth by Sleep is running", "The
build failed", kept files after uninstall, a download Windows blocked), and what to do when nothing happens in the
game, are in [TROUBLESHOOTING.md](TROUBLESHOOTING.md). To rule MirageNet out when the game misbehaves, hold **Shift**
while the game starts (safe mode; see [SETTINGS.md](SETTINGS.md#safe-mode-and-turning-miragenet-off)).

## Updating and removing everything

* To update MirageNet, see [UPGRADING.md](UPGRADING.md): every player needs the same build.
* `uninstall.cmd -Purge` (`--purge` on Linux) also removes the `MirageNet` folder with your settings, logs and research
  dumps. What MirageNet stores and sends is in [PRIVACY.md](PRIVACY.md).
