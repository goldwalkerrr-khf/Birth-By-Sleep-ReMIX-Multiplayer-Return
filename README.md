# MirageNet — Birth by Sleep online multiplayer for KINGDOM HEARTS HD 1.5+2.5 ReMIX (PC)

MirageNet is a fan-made mod that aims to bring back the PSP *Birth by Sleep Final Mix* multiplayer (Mirage Arena
co-op, Versus, Command Board and Rumble Racing) in the PC port. It works over LAN, direct IP and Steam (internet).

The PC executable still contains most of the PSP multiplayer code, including the PSP network library's data layer.
Only the ad-hoc transport and a few entry points were removed. MirageNet re-creates the missing pieces underneath the
game's own logic. How that works, with addresses, is in [docs/RE-NOTES.md](docs/RE-NOTES.md).

> **Status: early development (v0.1.0). Multiplayer gameplay does not work yet.**
> The online Mirage Arena lobby now starts on PC, the game spawns remote players through its own code, and the PSP's
> restored per-frame player sync moves them (confirmed with the single-PC ghost test). Next is a test with two game
> copies, then matches, Versus and the rest. See [docs/ROADMAP.md](docs/ROADMAP.md).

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
| Mirage Link companion window; sandboxed second game copy for testing on one PC | Done |
| Online Mirage Arena lobby (the PSP's lobby presence mode) | Lobby goes online; remote players spawn and move (ghost test). Two-copy test pending |
| Co-op Arena, Versus, Command Board, Rumble Racing matches | Not started |
| PSP Mirage Arena content (PSP match tuning, Taunt, Group Esuna, MVP ranking) | Not started; needs data from a dump of your own PSP copy |

## Requirements

* The **Steam** version of KINGDOM HEARTS HD 1.5+2.5 ReMIX with the Birth by Sleep exe build `0x669E3897`
  (July 2024, Steam buildid 15194255). On any other build MirageNet logs "unsupported build" and stays passive.
* Windows 10/11 with .NET Framework 4.8 (built into Windows). Nothing else to install.
* Every player needs the same MirageNet build (the same source code); the handshake refuses mismatches.

## Install / uninstall

Clone or download this repository anywhere, then double-click:

* `install.cmd`: builds MirageNet from the current sources, finds the game through your Steam libraries, and adds two files next to
  the game exe (`MirageNet.dll` and `KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config`).
* `uninstall.cmd`: removes those two files.

If the game isn't found, run `install.cmd -GameDir "<game folder>"` or set `MIRAGENET_GAME_DIR`. The `.cmd` files run
the matching PowerShell script in `scripts\` with PowerShell's execution policy bypassed for that one run, because Windows blocks `.ps1`
scripts by default; your system setting is not changed. Nothing in the game's own files is modified, so Steam's
"Verify integrity" won't flag anything.

## Using it

* **Ctrl+F12** shows or hides the *Mirage Link* window. It never steals focus from the game.
* **Online (Steam):** *Host (friends only)*, then *Invite friends*. *Host (public)* lists the lobby for everyone
  running MirageNet. No port forwarding needed.
* **LAN:** *Host on LAN* on one PC, *Scan* then *Join* on the others. Allow the game through Windows Firewall on
  private networks when asked.
* **Direct IP:** the host clicks *Host on LAN*; others enter `IP:port` (default UDP **47821**). Over the internet the
  host must forward that UDP port.
* Settings: `<game>\MirageNet\MirageNet.ini`. Logs: `<game>\MirageNet\logs\`.

### Testing with two copies on one PC

`launch-instance2.cmd` starts a second, sandboxed copy of the game:

* Its saves and settings live in `<game>\MirageNet\instance2\Documents`, seeded once from your save. Your real save
  folder is never written, and if the redirect fails, the copy closes itself.
* Its Mirage Link window toggles with **Ctrl+F11**, and its Steam features are off.
* Connect the two copies over LAN: *Host on LAN* in one, *Direct IP* `127.0.0.1:47821` in the other.

### Experimental: online Mirage Arena lobby

In the Mirage Arena lobby, *Online Mirage Arena lobby* starts the original game's lobby presence mode. *Ghost
self-test* mirrors your character into a spare lobby slot, three steps to the side, which tests the game side with a
single copy: with *PSP movement sync* on, the ghost copies your movements. Using a transporter takes the lobby
offline for a moment, as in the original game; MirageNet brings it back online where you arrive. Untick the first two
before starting a match. If something misbehaves, untick *PSP movement sync* and include the log in your report.

**Two players (or two copies on one PC):** connect the two games first (see above), go to the Mirage Arena lobby in
both, then tick *Online Mirage Arena lobby* in both, with *Ghost self-test* off. Each game should show the other
player moving around the lobby. Both must run the same MirageNet build; a mismatch is refused when connecting.

## Building and testing

```powershell
.\build.cmd -Test   # compiles with Windows' own C# compiler, then runs the test-suite (no game needed)
```

The test-suite covers the wire format, reliable delivery under 20% packet loss (including 200 KB fragmented
messages), 3-player sessions with relay, rejections and timeouts, LAN discovery, and the native hook and code-patch
machinery executed for real. GitHub Actions runs it on every push and pull request, together with
`tools/check-repo.ps1`, which blocks game files and personal data.

## Contributing

Help is welcome, whether testing, reverse engineering or code. Read [CONTRIBUTING.md](CONTRIBUTING.md) first; it covers
the legal and privacy rules and how to report bugs (logs are designed to be shareable).

## Layout

```
src/Mod.cs              entry point (AppDomainManager) and settings defaults
src/Core/               logging, settings, native memory, build check, hooks, code patches
src/Game/               addresses for the supported build, frame hook, game state, network-library emulation, lobby
src/Net/                wire format, UDP transport, Steam API + transport + lobbies, session, network service
src/UI/LinkWindow.cs    the Mirage Link window
tests/                  standalone test-suite
scripts/                build, install, uninstall and test-copy scripts (the .cmd files at the root run them)
tools/re/               static-analysis scripts for the PC exe (and tools/re/psp for the PSP original)
tools/check-repo.ps1    pre-push check: no game files, no personal data
docs/                   reverse-engineering notes and roadmap
```

## License

MIT. See [LICENSE](LICENSE). The license covers MirageNet's own source code and documentation only. It grants no
rights to KINGDOM HEARTS or any other third-party game, code, asset, trademark or data, none of which is included in
this repository.

Contributors are listed in [CONTRIBUTORS.md](CONTRIBUTORS.md); see also the [code of conduct](CODE_OF_CONDUCT.md) and
the [security policy](SECURITY.md).
