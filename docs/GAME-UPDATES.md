# When Steam updates the game

MirageNet works with exactly one build of the Birth by Sleep exe: the one whose PE timestamp, image size and code
signatures are in [`src/Game/Addresses.cs`](../src/Game/Addresses.cs). Every address MirageNet uses is an offset into
that exe, so a game update, even one that changes nothing you can see, can move the code and data those addresses
point to. This page says what happens when the exe changes, how to check your build and report it, and how a
maintainer adds support for a new build.

## What happens after an update

* **The installer refuses.** `install.cmd` (and `bash scripts/install.sh` on Linux) reads the exe's PE header and
  stops on any build other than the supported one, changing nothing. `-Force` (`--force` on Linux) installs anyway;
  the install record (`MirageNet\install.json`) then marks the exe as unsupported.
* **The mod stays passive in the game.** At start-up `GameBuild.Check` (`src/Core/GameBuild.cs`) compares the
  running exe's timestamp and image size with `Addresses.cs`, then the code signatures there. On any difference it
  logs an "Unsupported build: ..." warning and installs no hooks and no code patches: no game state is read or
  shared, and the online lobby stays off. The Mirage Link window still opens and shows that line, and networking and
  chat still work. A MirageNet installed before the update behaves the same way when the game next starts. Game
  memory is never touched on an unknown build; that is what the check is for.
* **Players on different game builds can't play together.** The session handshake, LAN discovery and Steam lobbies
  carry a fingerprint of the exe (`GameBuild.Fingerprint`, from the timestamp and image size), and a host refuses a
  guest whose game build differs ("different game build").

## Checking your game build

Either of these reads the exe and changes nothing:

* **The installer's check:** double-click `install.cmd` and choose **3 (Check only)**, or run
  `bash scripts/install.sh` on Linux and choose the same. It says whether the exe is the supported build and whether
  MirageNet is installed. This works from a release ZIP.
* **`tools/re/check-game.py`**, from a copy of the source code (a clone, or **Code → Download ZIP** on GitHub). It
  needs Python 3 and nothing else, on Windows or Linux:

  ```
  python tools/re/check-game.py "<game folder>"
  ```

  It prints the exe's file size, SHA-256, machine type, PE timestamp (with its link date), image size and whether it
  has a CLR header, then a verdict:

  | Verdict | Exit code | Meaning |
  |---|---|---|
  | supported | 0 | The build MirageNet supports. |
  | a different build | 2 | A Birth by Sleep-style exe (x64, with a CLR header) of another build; it lists what differs. Usually a game update. |
  | not the game exe | 1 | Not an x64 Windows exe with a CLR header (or a truncated file). 1 is also the exit code for errors, such as a folder without the exe. |

  `--json` prints the same as JSON. `--deep` also compares the code bytes MirageNet checks before it hooks or patches
  anything (see below). The output names only the exe's file name; `--show-path` adds the full path, which you should
  leave out of bug reports. The game folder can be given instead of the exe.

### Reporting a new build

First look through the open issues: someone may have reported the update already. If not, open a **Bug report**
issue, choose "Not connected", and paste the output of `check-game.py` (or the installer's "Check only" line) and the
"Unsupported build" line from `<game>\MirageNet\logs\MirageNet.log`. Mention when Steam updated the game, if you know.
Never attach the exe or any other game file, and read what you paste first (see Rule 1 and Rule 2 in
[CONTRIBUTING.md](../CONTRIBUTING.md)).

## Supporting a new build (maintainers)

1. **Get the new exe's facts.** `python tools/re/check-game.py "<game folder>" --deep --json` gives the PE
   timestamp, image size, file size and SHA-256. Its `code_checks` list shows which of the checked functions still
   have the same bytes at the same address: those didn't move, everything else needs looking at. The Steam build id
   is the `buildid` line of `steamapps/appmanifest_2552430.acf` in the Steam library that holds the game.
2. **Re-find the addresses** with the scripts in [`tools/re/`](../tools/re/README.md) (Python with `capstone` and
   `pefile`), following [RE-NOTES.md](RE-NOTES.md), which says how each address was found: RTTI for the vtables
   (`rtti.py`, `vtdump.py`), the script VM tables for script commands (`handlers.py`), `iat.py` for import slots, and a
   search for the old signature bytes for functions. Compare with the PSP original in Ghidra
   ([`tools/re/psp/`](../tools/re/psp/README.md)) where the PC code changed. Keep every listing, dump and Ghidra
   project out of the repository (Rule 1); write down what you found in RE-NOTES.md instead.
3. **Update the sources.** Everything the "Support a new game build" row in [CODEMAP.md](CODEMAP.md#3-where-to-change-what)
   lists: in `Addresses.cs` the build fingerprint (`PeTimeDateStamp`, `PeSizeOfImage`), `Signatures`, every RVA and
   the research vtables, plus the build named in its summary comment; the RVAs in `NetLib.cs` and those written
   inline in `LobbyNet.cs` (the lobby vtable), `NetPlayers.cs`, `PlayerSync.cs`, `MatchNet.cs`, `GameUi.cs`,
   `CharacterModels.cs`, `StyleSync.cs`, `EnemySync.cs`, `InGameLink.cs` and `GameState.cs` (the player class
   vtables), which
   `git grep -n -E '0x[0-9A-Fa-f]{5,}' -- src/Game` lists together with the PSP addresses in comments; the
   installer constants (`SupportedTimeDateStamp`, `SupportedSizeOfImage`, `SupportedBuildText` in
   `scripts/common.ps1`, and `SUPPORTED_STAMP`, `SUPPORTED_SIZE`, `SUPPORTED_BUILD_TEXT` in `scripts/common.sh`);
   the build text in `tools/release/make-package.ps1` and `tools/release/INSTALL.txt`; and the docs that name the
   build (README, INSTALL.md, CONTRIBUTING.md, the top of RE-NOTES.md). `git grep -n -i <old timestamp in hex>` and
   the old Steam build id find them; the released sections of CHANGELOG.md keep the old build.
4. **Test.** `python tools/re/test_check_game.py`, `tools\test-install.ps1` and `bash tools/test-install.sh` each
   check that the installer constants equal `Addresses.cs`, so a value changed in one place only fails there. Then
   `scripts\build.ps1 -Test`, and `check-game.py --deep` on the new exe, which must say "supported" with every code
   check matching. In the game, the log must show "Game build check passed"; then run the tests in
   [TESTING.md](TESTING.md) that use the game (the online lobby and the two-copy test).
5. **Changelog.** Under `## [Unreleased]` in [CHANGELOG.md](../CHANGELOG.md), a `### Changed` entry such as
   "Supports the Steam release of <month year> (Birth by Sleep exe build `0x........`); the earlier build is no
   longer supported." The game fingerprint already keeps players on different game builds apart, so a new build on its
   own needs no `Session.ProtocolVersion` bump. Only if the network messages change too does the pull request bump it,
   add a `### Protocol` entry and get the `protocol-change` label.
6. **Release** as [RELEASING.md](RELEASING.md) describes, so players can update as soon as Steam has.

### One build at a time

MirageNet can't support two game builds at once today. `Addresses.cs` holds one set of `const` values,
`GameBuild.Check` compares one timestamp and image size, more RVAs are written inline in `NetLib.cs`, `LobbyNet.cs`,
`NetPlayers.cs`, `PlayerSync.cs`, `MatchNet.cs`, `GameUi.cs`, `CharacterModels.cs`, `StyleSync.cs`, `EnemySync.cs`,
`InGameLink.cs` and `GameState.cs`, and the installers hold one supported pair. Supporting the new build therefore
drops the old one. Steam updates every copy, so this is normally what players need; supporting two builds would take
a table of addresses per build, chosen at start-up, and a list of builds in the installers.

### What `--deep` checks

* The build signatures in `Addresses.Signatures`, the same bytes `GameBuild.Check` compares at start-up.
* The byte checks written inline in `src/Game/*.cs`, wherever an RVA is followed by the expected bytes: the functions
  MirageNet calls (`Bind(0x..., "...")`), the code it checks before a patch (`Verify(0x..., "...")` in
  `StyleSync.cs` and `EnemySync.cs`) and the sites it patches (`CodePatch.Install` or `Replace` with `Hex("...")`).
  Each result names its source file and line.
* The lists of calls in `EffectSync.cs` (`VerifyCalls`): every place in a list must call the list's function.

Not checked: the weapon creator in `PlayerSync.cs` (its bytes are written as an array), the research vtables, the
vtables in `LobbyNet.cs` and `GameState.cs`, and data addresses, which have no bytes to compare: those in
`Addresses.cs`, the `Rva...` constants in `NetLib.cs` and `NetPlayers.cs`, `RvaArena`, `RvaNetInfo` and
`RvaLightingText` in `MatchNet.cs` (MatchNet compares the text at `RvaLightingText` when it installs),
`RvaInfoText`, `RvaBoxHandle`, `RvaBoxCursor` and `RvaBoxState` in `GameUi.cs`, and `RvaNames` in
`CharacterModels.cs`. On an exe with the supported timestamp and image size, a code check that differs means the
exe was modified. A build signature that differs makes the mod refuse the exe; an inline check that differs stops that
part from installing (the log then says "Lobby networking unavailable").
