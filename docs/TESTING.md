# Testing MirageNet

## The test-suite (no game needed)

```powershell
.\build.cmd -Test   # compiles with Windows' own C# compiler, then runs the test-suite
```

`tests/` is a standalone test program (`bin\MirageNet.Tests.exe`). It covers the wire format, reliable delivery under
20% packet loss (including 200 KB fragmented messages), 3-player sessions with relay, rejections and timeouts, LAN
discovery, player sync, rejoin and packed lobby buffers, the settings file (saving, kept comments, updates from
older versions, safe mode), and the native hook and code-patch machinery executed for real. Add tests there for anything that can be tested without the game.

## The install round-trip test (no game needed)

```powershell
.\build.cmd                       # the test installs bin\MirageNet.dll
powershell -ExecutionPolicy Bypass -File tools\test-install.ps1
```

`tools/test-install.ps1` packs the release ZIP (`tools/release/make-package.ps1`), then runs `scripts\install.ps1` and
`scripts\uninstall.ps1` against fake game folders it creates in a temporary folder. Each fake folder holds a dummy
exe that is only a synthetic PE header with the supported (or a wrong) timestamp and image size; no game file is
used. It checks:

* the installer's supported build equals `src/Game/Addresses.cs`;
* the ZIP's contents and `SHA256SUMS.txt`;
* install from the ZIP and the install record (`MirageNet\install.json`: files and hashes, build id, version, time);
* reinstall over itself, then an uninstall that leaves only the exe;
* a foreign config backed up at install and restored by uninstall;
* `-WhatIf` changes nothing, for install and uninstall;
* a wrong exe build (or a file that isn't an exe, or a folder without the exe) refused, and `-Force`;
* uninstall keeps a `MirageNet.dll` that doesn't match the record, and handles a manual install (no record) and
  `-RestoreBackup`;
* settings and logs kept, and `-Purge`;
* install from the sources builds first, and a failed build leaves the game folder untouched;
* on Windows, install and uninstall refuse while a process named like the game runs.

Exit code 0 means every check passed. `-WorkDir <new folder>` chooses the work folder, `-Keep` keeps it for
inspection, and `-SkipBuildCases` skips the two cases that run the build.

## CI

`.github/workflows/build.yml` runs on every push and pull request (windows-latest): `tools/check-repo.ps1` (no game
files, no personal data), `scripts\build.ps1 -Test`, then `tools/test-install.ps1`.

`.github/workflows/release.yml` runs on a pushed `v*` tag: the same three steps, then `tools/release/make-package.ps1`
and a **draft** GitHub release with `MirageNet-<tag>.zip` attached. Nothing is published automatically.

## Research mode (reverse engineering)

Research mode logs which multiplayer code paths the game runs and writes memory dumps of game objects to
`<game>\MirageNet\research\`. It is off by default and meant for reverse-engineering runs only: set
`[Research] Enabled=true` in `MirageNet.ini` before starting the game, and back to `false` afterwards. The dumps hold
game memory, so they are never committed or attached to public reports. See `src/Game/Research.cs`.

## Two copies of the game on one PC

`launch-instance2.cmd` starts a second, sandboxed copy of the game:

* Its saves and settings live in `<game>\MirageNet\instance2\Documents`, seeded once from your save. Your real save
  folder is never written, and if the redirect fails, the copy closes itself.
* Its Mirage Link window toggles with **Ctrl+F11**, and its Steam features are off.
* Its log is `<game>\MirageNet\logs\MirageNet.instance2.log`.
* Connect the two copies over LAN: *Host on LAN* in one, *Direct IP* `127.0.0.1:47821` in the other.

## Experimental: online Mirage Arena lobby

In the Mirage Arena lobby, *Online Mirage Arena lobby* starts the original game's lobby presence mode. *Ghost
self-test* mirrors your character into a spare lobby slot, three steps to the side, which tests the game side with a
single copy: with *PSP movement sync* on, the ghost copies your movements. Using a transporter takes the lobby
offline for a moment, as in the original game; MirageNet brings it back online where you arrive. Untick the first two
before starting a match. If something misbehaves, untick *PSP movement sync* and include the log in your report.

**Two players (or two copies on one PC):** connect the two games first (see above), go to the Mirage Arena lobby in
both, then tick *Online Mirage Arena lobby* in both, with *Ghost self-test* off. Each game should show the other
player moving around the lobby. Both must run the same MirageNet build; a mismatch is refused when connecting.
