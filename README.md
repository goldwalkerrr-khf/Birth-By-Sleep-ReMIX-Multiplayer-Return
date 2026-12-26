# MirageNet — Birth by Sleep online multiplayer for KINGDOM HEARTS HD 1.5+2.5 ReMIX (PC)

MirageNet is a fan-made mod that aims to bring back the PSP *Birth by Sleep Final Mix* multiplayer (Mirage Arena
co-op, Versus, Command Board and Rumble Racing) in the PC port. It works over LAN, direct IP and Steam (internet).

The PC executable still contains most of the PSP multiplayer code, including the PSP network library's data layer.
Only the ad-hoc transport and a few entry points were removed. MirageNet re-creates the missing pieces underneath the
game's own logic. How that works, with addresses, is in [docs/RE-NOTES.md](docs/RE-NOTES.md).

> **Status: early development (v0.1.0). Multiplayer is experimental.**
> The online Mirage Arena lobby now starts on PC, the game spawns remote players through its own code, and the PSP's
> restored per-frame player sync moves them: two copies of the game see each other in the lobby. Two copies on
> one PC have played whole arena matches together, also with different characters: shared enemies, health, group
> commands, Command Styles, reviving, rejoining and matching results, and a whole Command Board game, a Rumble Racing race and a
> Versus match. Nothing has been tested between two PCs yet ([docs/KNOWN_ISSUES.md](docs/KNOWN_ISSUES.md)).
> See [docs/ROADMAP.md](docs/ROADMAP.md).

## Legal

* MirageNet is an unofficial fan project. It is **not affiliated with, endorsed or sponsored by Square Enix or
  Disney**. KINGDOM HEARTS and related names are trademarks of their respective owners and are used here only to
  describe what the mod works with.
* This repository contains **no game code, assets, data or decompiled code**, only original source code and notes
  about how the game behaves (addresses, data layouts and the like), as needed for interoperability. You need your own
  legally purchased copy of KINGDOM HEARTS HD 1.5+2.5 ReMIX on Steam.
* MirageNet modifies the running game in memory on your own PC. It does not change or redistribute any game file.
* Don't open issues or pull requests that contain game files, extracted data, decompiled code, or crash dumps. See
  [CONTRIBUTING.md](CONTRIBUTING.md).

## Status

| Piece | State |
|---|---|
| Loading into the game without patching game files; exact-build safety check | Done, verified in-game |
| Per-frame hook on the game thread; live game-state reader | Done, verified in-game |
| Networking: reliable/unreliable UDP (LAN, direct IP), LAN discovery, Steam lobbies + relay P2P | Done, unit-tested (Steam needs a two-account test) |
| Sessions: up to 6 players, roster, chat, heartbeats, version/build checks | Done, tested |
| Mirage Link in the game (and as a window); sandboxed second game copy for testing on one PC | Done |
| Online Mirage Arena lobby (the PSP's lobby presence mode) | Two players see each other move (two copies on one PC); two-PC and Steam tests pending |
| Co-op Arena matches | Whole matches run together, from joining in the game at the lobby's centre circle to matching results (two copies on one PC), with shared health, group commands, reviving, Command Styles and rejoining; two PCs and three players are still to be tested |
| Command Board matches | On the game's own online code; a whole game between two copies on one PC, the same in both; three players still to be tested |
| Rumble Racing and Versus matches | On the game's own online code; a whole race and a whole match between two copies on one PC, with the same results in both; more players and teams still to be tested. Versus takes three players with their own decks, or six with the game's preset ones (built, not yet played) |
| PSP Mirage Arena content (PSP match tuning, Taunt, Group Esuna, MVP ranking) | Not started; needs data from a dump of your own PSP copy |

## Requirements

* The **Steam** version of KINGDOM HEARTS HD 1.5+2.5 ReMIX with the Birth by Sleep exe build `0x669E3897`
  (July 2024, Steam buildid 15194255). On any other build MirageNet logs "unsupported build" and stays passive;
  [docs/GAME-UPDATES.md](docs/GAME-UPDATES.md) says what to do when Steam updates the game.
* Windows 10/11 with .NET Framework 4.8 (built into Windows). Nothing else to install.
* Linux and Steam Deck (Proton): **experimental**, untested so far; there are bash install scripts (see
  [docs/INSTALL.md](docs/INSTALL.md#linux-and-steam-deck-experimental)), and reports are welcome.
* Every player needs the same MirageNet build (the same source code); the handshake refuses mismatches.

## Install / uninstall

Two ways, both described in [docs/INSTALL.md](docs/INSTALL.md). There is no release yet: until every mode works, use the
sources, or a ZIP that someone with the sources made for you (below).

* **From a ZIP:** follow `INSTALL.txt` inside it: copy three files next to the game exe (`MirageNet.dll`,
  `BouncyCastle.Cryptography.dll` and the `.exe.config`), or double-click `install.cmd`. Nothing to build.
* **From the sources:** clone or download this repository, then double-click `install.cmd`. It builds MirageNet,
  finds the game through your Steam libraries, checks the exe build, backs up a config that belongs to something
  else, and adds `MirageNet.dll`, `BouncyCastle.Cryptography.dll` and
  `KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config` next to the game exe.

**For another PC or another player:** double-click `share.cmd` in your copy of this repository. It makes a ZIP of exactly
your build (everyone needs the same one). On the other PC: extract it, close the game, double-click `install.cmd` and
press Enter twice. Nothing else has to be installed there.

`uninstall.cmd` removes MirageNet's files and restores a backed-up config. Double-clicked, both show a short menu
(install, uninstall, check only), find the game, show the plan and ask before changing anything (Enter installs, a typed
`y` uninstalls); with any option, such as `-WhatIf` for a dry run, they ask nothing. No game file is modified, so Steam's "Verify integrity" won't
flag anything. On Linux and the Steam Deck (experimental): `bash scripts/install.sh` and `bash scripts/uninstall.sh`.

## Using it

* **Everything is in the game:** use the Mirage Arena's terminal and choose **Mirage Link**, or press **F9** (or hold
  Select) anywhere. There you host or join, chat, choose your character and see the other players. **Ctrl+F12** shows the
  same as a window beside the game, if you prefer that; you don't need it.
* **Online (Steam):** host *On Steam, friends only*, then *Invite Steam friends*. *On Steam, public* lists the lobby for
  everyone running MirageNet. No port forwarding needed.
* **LAN:** host *On the LAN or internet* on one PC; the others choose *Join a session*, *LAN sessions*. Allow the game
  through Windows Firewall on private networks when asked.
* **Direct IP:** the same host; the others choose *Enter an address* (default port UDP **47821**). Over the internet the host
  must forward that UDP port.
* Settings: `<game>\MirageNet\MirageNet.ini` (every key is described in [docs/SETTINGS.md](docs/SETTINGS.md); the
  Mirage Link window saves your name and character there). Logs: `<game>\MirageNet\logs\`.
* **Safe mode:** hold **Shift** while the game starts and MirageNet stays off for that run (no hooks, networking or
  window). `Enabled=false` under `[General]` in `MirageNet.ini` turns it off until you change it back.
* **Mirage Arena together:** once connected, walk into the Mirage Arena lobby: it goes online by itself and you see
  the other players there. One player creates a match at the lobby terminal; the others walk into the lit centre
  circle to join (the game asks). If you drop out, the same circle lets you rejoin while the match runs. Experimental; see [docs/TESTING.md](docs/TESTING.md), which also covers testing
  with two game copies on one PC (`launch-instance2.cmd`).

## Help

* [Troubleshooting](docs/TROUBLESHOOTING.md): what the messages and log lines mean, and what to do.
* [Known issues](docs/KNOWN_ISSUES.md): what doesn't work yet, and the limits by design.
* [Updating](docs/UPGRADING.md): new MirageNet versions, settings, and game updates.
* [Privacy](docs/PRIVACY.md): what MirageNet sends to other players, what it logs, and how to delete everything.
* Still stuck? Use the issue forms ([CONTRIBUTING.md](CONTRIBUTING.md#reporting-a-bug-or-test-result)).

## Building and testing

```powershell
.\build.cmd -Test   # compiles with Windows' own C# compiler, then runs the test-suite (no game needed)
```

[docs/TESTING.md](docs/TESTING.md) covers the test-suite, the install round-trip tests (`tools/test-install.ps1`
and, for the Linux scripts, `tools/test-install.sh`) and CI. GitHub Actions runs them on every push and pull
request, together with `tools/check-repo.ps1`, which blocks game files and personal data.

## Contributing

Help is welcome, whether testing, reverse engineering or code. Read [CONTRIBUTING.md](CONTRIBUTING.md) first; it covers
the legal and privacy rules and how to report bugs (logs are designed to be shareable).

## Layout

[docs/CODEMAP.md](docs/CODEMAP.md) goes further: each folder and its main files, diagrams of how the parts connect,
and where to make common changes.

```
src/Mod.cs              entry point (AppDomainManager) and settings defaults
src/Core/               logging, settings, native memory, build check, hooks, code patches
src/Game/               addresses for the supported build, frame hook, game state, network-library emulation, lobby
src/Net/                wire format, UDP transport, Steam API + transport + lobbies, session, network service
src/UI/LinkWindow.cs    the Mirage Link window
tests/                  standalone test-suite
scripts/                build, install, uninstall, share and test-copy scripts (the .cmd files at the root run them),
                        and the experimental Linux install.sh and uninstall.sh
loader/                 the .exe.config that makes the game load MirageNet.dll
tools/release/          release ZIP packaging, its INSTALL.txt, and the version check against CHANGELOG.md
tools/test-install.ps1  install round-trip test on a fake game folder (tools/test-install.sh: the same for Linux)
tools/test-release.ps1  test for the version check and the release ZIP
tools/re/               static-analysis scripts for the PC exe (and tools/re/psp for the PSP original), and
                        check-game.py, which says whether an exe is the supported build
tools/check-repo.ps1    pre-push check: no game files, no personal data (tools/test-check-repo.ps1 tests it)
docs/                   install, settings, testing, troubleshooting, updating and privacy guides, game updates,
                        known issues, reverse-engineering notes, roadmap, code map
```
## AI Usage Disclaimer

AI Usage Disclaimer: This project is heavily AI-Assisted, using claude code to be created, while being tested and fed information every step of the way.  This is supposed to bring back the multiplayer aspect of BBS's PSP port onto the ReMIX PC port, for steam at least. 

## License

MIT. See [LICENSE](LICENSE). The license covers MirageNet's own source code and documentation only. It grants no
rights to KINGDOM HEARTS or any other third-party game, code, asset, trademark or data, none of which is included in
this repository.

Contributors are listed in [CONTRIBUTORS.md](CONTRIBUTORS.md), third-party code and its notices in [NOTICE.md](NOTICE.md); see also the [code of conduct](CODE_OF_CONDUCT.md) and
the [security policy](SECURITY.md).
