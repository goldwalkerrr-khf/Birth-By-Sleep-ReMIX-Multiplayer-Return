# Testing MirageNet

## The test-suite (no game needed)

```powershell
.\build.cmd -Test   # compiles with Windows' own C# compiler, then runs the test-suite
```

`tests/` is a standalone test program (`bin\MirageNet.Tests.exe`). It covers the wire format, reliable delivery under
20% packet loss (including 200 KB fragmented messages), 3-player sessions with relay, rejections and timeouts, LAN
discovery, player sync, rejoin and packed lobby buffers, the checks on arena match data from other players
(`tests/MatchChecksTests.cs`: settings, buffers, the message queue, banner pacing, window text), long frames
(`tests/LongFrameTests.cs`: the patched machine code run on made-up frames), dropping out of a match and coming back
(`tests/ReturnTests.cs`: whole matches of two and three simulated games by the arena's own rules, with a player leaving,
hanging or returning in every round), the effects of the others' moves (`tests/EffectTests.cs`: Rhythm Mixer's finisher
from one stand-in game to another, also with lost packets, and the hook's machine code), Command Board, Rumble Racing and
Versus (`tests/BoardTests.cs`, `RaceTests.cs`, `VersusTests.cs`: each mode's own network code, ported, between simulated
games that load slowly, lose packets, hang and quit), the command prizes of a versus match (`tests/PrizeTests.cs`: up to six simulated
games drop and pick them up, and no command may get lost or be there twice), the settings file
(saving, kept comments, the delayed save written once on a test clock, a failed write kept and tried again with each
change getting its own retries, updates from older versions, safe mode), the native hook and code-patch machinery
executed for real, and the third-party
library (`DependencyTests`: `BouncyCastle.Cryptography.dll` is the pinned file next to `MirageNet.dll` and loads
from there, the fallback resolver answers only its exact name and public key token, and the runtime hash check
refuses other bytes), and the LAN and direct-IP cryptography (`UdpCryptoTests`: the published vectors for the
BouncyCastle parts it uses (RFC 5054 SRP-6a, RFC 5869 HKDF-SHA256, RFC 7748 X25519, the GCM specification's AES-256
cases); the password handshake with a right, wrong and missing password and the refused downgrade to a host without
one; the no-password handshake marked "not verified"; proofs and keys bound to the transcript; replayed, reflected,
changed and truncated records dropped; the nonce layout, packet numbers and the key epoch at the limit; the replay
window against a model), and the same over real sockets (the "UDP security" tests: nothing readable or the password on
the wire, a wrong password refused at once, changed and replayed records dropped, an older build refused cleanly, the
"not verified" status of a no-password session, the downgrade refusal, no answer to an unpadded first datagram; the
log test also checks for the password and long hex values), and the review findings (`HardeningTests`, one regression
test each, listed in [PROTOCOL-SECURITY.md](PROTOCOL-SECURITY.md#11-review-findings-and-fixes): the cookie round trip,
spoofed HELLOs that must not fill the cap, block a player or start handshake work, the bounded lockout table counted
in operations rather than time, unguessable ids, the reply budget, the refusal without BouncyCastle, exactly five
checked passwords per window, cleaned refusal reasons) and of the second review (`Hardening2Tests`: a cookie key
rotation during a slow join, every HELLO field but the cookie in the transcript, malformed proofs counted, per-address
and global handshake rates and the 256-bit SRP private values (it prints the measured handshake cost), junk and one
source unable to drain the reply budgets, the lockout table on a scripted clock, a source scan for `System.Random`,
key epochs with a lowered limit) and of the third (`Hardening3Tests`: a guest joining while 16, 32 and 64 addresses flood
cookie-valid HELLOs, the guest's timeout and its text, the fair-turn table's order and bounds, LAN scans under a slow
spoofer of the scanner's address, keys wiped when a connection ends, a source scan for the SRP classes), and the
network edge cases: a lost REFUSE sent again within the refusal budget and the recent-refusals table's bounds and
size (`LostRefuseTests`), the key and IV arrays a handshake derives zeroed after a connection and after a failed
attempt (`KeyWipeTests`), the LAN scan list's cap and duplicates (`ScanListTests`), a direct-IP port outside 1-65535
refused with the current session kept (`JoinPortTests`), and a Steam lobby member who left and came back probed again
(`LobbyMemberTests`).

Of these tests, the ones that depend on timing check counts (replies, handshakes, attempts) against a limit, except for
one with a time limit, named below. Some run on a scripted clock (`UdpTransport.TestClock`, `Session.TestClock`): the
cookie binding, the cookie key rotation, a guest keeping its first cookie (which still waits 300 ms of real time per
check), one address's handshake rate, the unfinished handshakes from 8 addresses, the lockout table sweep, the guest
joining beside 16, 32 and 64 addresses, the guest's timeout and its text, and the two scans beside a 2/s sender. The
others run on the real clock: spoofed HELLOs on a live host (300 ms windows), the old-build refusal and LAN discovery
reply budgets (at most 40 replies plus 20 for each started second of real time, so their limit grows with the
elapsed seconds), junk and one source against the discovery replies (a 4 s loop), malformed proofs and exactly five
wrong passwords (later attempts wait for the per-address handshake rate), and "a wrong password is refused at once", the
one with a time limit: it must finish within 2.5 s including the guest's set-up and the SRP handshake, so a heavily
loaded machine can fail it without a fault in the code. Four UDP tests also run on `UdpTransport.TestClock`: a segment
lost at the maximum retransmit timeout, the send window, a pause before the first poll, and the wide ACKs.

Add tests to `tests/` for anything that can be tested without the game.

### Running some of the tests

```powershell
.\build.cmd                              # build only
bin\MirageNet.Tests.exe                  # every test
bin\MirageNet.Tests.exe Session          # only tests whose name contains "Session" (case ignored)
bin\MirageNet.Tests.exe --list           # print the test names; with a filter, only the matching ones
bin\MirageNet.Tests.exe --part 2/6       # every sixth test, from the second on
```

The parts can run at the same time (each uses network ports of its own); six of them take about half a minute.

The exit code is 0 when every test that ran passed and 1 when any failed. A filter that matches no test name, or an
unknown option, also exits 1, so a mistyped filter in a script doesn't pass silently. `--list` exits 0. A test still
running after two minutes ends the program with exit code 1 and the place where it hangs (`tests/HangWatch.cs`;
`MIRAGENET_TEST_HANG_SECONDS` changes the limit).

Every run ends with the five slowest tests and their times in milliseconds, then the pass/fail line:

```text
Slowest tests:
    10006 ms  UDP: connections that never send HELLO are dropped and free the cap
     3587 ms  UDP reliable ordered delivery with 20% packet loss (incl. fragmented 200 KB messages)
     ...

ALL 55 TESTS PASSED
```

### Replaying a packet-loss failure

The two loss tests ("UDP reliable ordered delivery with 20% packet loss ..." and "Session survives 10% packet loss
...") drop datagrams with a seeded random generator (`UdpTransport.TestDropSeed`; unset outside tests, so real play
is unchanged). The seed is fixed, and a failure ends with it:

```text
too few relayed state packets: ... [loss seed 4242; replay with MIRAGENET_TEST_SEED=4242]
```

To replay it, or to try another loss pattern, set the environment variable before running:

```powershell
$env:MIRAGENET_TEST_SEED = 4242; bin\MirageNet.Tests.exe "packet loss"
```

The seed fixes which datagrams are dropped, but not the timing, so a failure caused by a slow or busy machine may not
repeat exactly.

For an exact replay, a test can script both: `UdpTransport.TestClock` replaces the transport's clock and
`UdpTransport.TestDropFilter` drops chosen outgoing datagrams (both unset outside tests). "UDP: a segment lost 5 times
while the retransmit timeout is at its maximum still arrives" uses them to lose one segment five times in a row.

### Fuzz tests

`tests/FuzzTests.cs` feeds random, truncated and corrupted bytes, 5000 cases each, to everything that reads network
input:

* `WireReader`: random read sequences over random byte arrays and cut-off valid messages;
* `SlotCodec.TryDecode`: random bytes and damaged packed buffers (anything that decodes must also re-encode exactly);
* the session's host and guest message handlers, fed through a fake transport's `Received` event, with random bytes,
  random bytes after a real message type, and damaged valid messages, on random channels and connections;
* the crypto decoders (fewer cases where a password handshake costs several 2048-bit-group exponentiations): the guest's
  challenge decoder in both modes, the host's proof decoder (a damaged password proof of the right length must
  count as a wrong password, never as a success), the host proof check and `SecureChannel.Open` (nothing damaged is
  ever accepted, and the channel still works afterwards).

Only the documented `WireException` may escape, and afterwards each session must still handle an ordinary chat
message. A guest that the host rejects or closes, or that gets a WELCOME with an invalid slot, may close; the test
then starts a new one. Each case uses its own `Random(seed + case)` with the fixed seed in `FuzzTests.Seed`, and a
failure prints the seed, the case number and the bytes, for example:

```text
Session guest fuzz: seed 20261221, case 120, bytes [084233f53d] (offset 0, count 5): IndexOutOfRangeException: ...
```

The session cases carry state from one case to the next, so start from the case before the printed one when you
reproduce a session failure. All four fuzz tests together take well under a second.

### Log privacy

Logs are meant to be shared in bug reports, so player names, chat and Steam IDs stay out of them. The test "Logs keep
player names, chat and Steam IDs out" runs a 3-player loopback session with distinctive names, a session name, chat
both ways, a rejected join and a malformed message, plus the Steam code paths that run without Steam
(`NetService.JoinSteam` while Steam is off and `SteamTransport.Describe`). It captures every log line through
`Log.LineWritten` (with verbose logging on) and fails if any line contains one of the names, the chat words or the
Steam IDs. When you add a log line that might carry a name, chat text or an ID, run this test.

## The install round-trip test (no game needed)

```powershell
.\build.cmd                       # the test installs bin\MirageNet.dll
powershell -ExecutionPolicy Bypass -File tools\test-install.ps1
```

`-Part 1/4` … `-Part 4/4` run a quarter of the cases each and can run at the same time; `-Part alone` then runs the two that
need the PC to themselves (one builds into `bin\`, one starts a process named like the game).

`tools/test-install.ps1` packs the release ZIP (`tools/release/make-package.ps1`), then runs `scripts\install.ps1` and
`scripts\uninstall.ps1` against fake game folders it creates in a temporary folder. Each fake folder holds a dummy
exe that is only a synthetic PE header with the supported (or a wrong) timestamp and image size; no game file is
used. It checks:

* the installer's supported build equals `src/Game/Addresses.cs`, and its BouncyCastle pin equals
  `src/Core/Dependencies.cs`;
* the ZIP's contents (the three files, `THIRD-PARTY-NOTICES.txt` with BouncyCastle's licence) and `SHA256SUMS.txt`
  (and that the Linux scripts in it keep LF line endings);
* install from the ZIP and the install record (`MirageNet\install.json`: files and hashes, build id, version, time);
* reinstall over itself, then an uninstall that leaves only the exe;
* a foreign config backed up at install and restored by uninstall;
* a reinstall after the `MirageNet` folder was removed (no record, MirageNet's config in place) records the earlier
  backup again and makes no second one, and uninstall restores it; a record that doesn't name a backup on disk lists
  it, and an older one, as kept, without saying the folder is as before; only the newest gets the `-RestoreBackup`
  hint, a `-WhatIf` run gives none, and `-RestoreBackup` then restores it;
* `-WhatIf` changes nothing, for install and uninstall;
* a wrong exe build (or a file that isn't an exe, or a folder without the exe) refused, and `-Force`;
* uninstall keeps a `MirageNet.dll` or a `BouncyCastle.Cryptography.dll` that doesn't match the record (or, for the
  latter, that an older record doesn't list), and handles a manual install (no record: the pinned BouncyCastle file
  is removed only next to a MirageNet assembly, and kept on its own or next to a `MirageNet.dll` that isn't
  MirageNet's; any other is kept) and `-RestoreBackup`;
* a release package without the pinned `BouncyCastle.Cryptography.dll`, or with other bytes under that name, is
  refused before anything in the game folder changes;
* a `BouncyCastle.Cryptography.dll` already in the game folder is replaced only when it is provably MirageNet's (the
  record's hash, or a published pin next to MirageNet), and stops the install with nothing changed otherwise: next
  to `MirageNet.dll`, next to a record without it, and when the recorded file has changed; `common.ps1` and
  `common.sh` list the same published pins;
* settings and logs kept, and `-Purge`; `-Purge` removes a link inside `MirageNet\` and `MirageNet\` itself as a
  link (a junction on Windows, a symbolic link elsewhere) as links only, and the folders they point to stay as they
  are;
* only backup names the installer makes (with an optional `-2` suffix) are accepted from an install record;
* the Steam library list read from `libraryfolders.vdf` text (escapes, the old format), and the game found in every
  library of a fake Steam root (`MIRAGENET_STEAM_ROOT`) with two extra libraries, each folder once;
* the guided mode with scripted answers: the menu, choosing between two games, the plan, `y`/`n`/Enter, check only,
  uninstall, quit, closed input, a pasted folder when Steam has none, and an unsupported build stopping before the
  question;
* with no arguments and redirected input and output (CI markers cleared), `install.ps1` shows no menu, waits for
  nothing and installs as before;
* install from the sources builds first, and a failed build leaves the game folder untouched;
* on Windows, install and uninstall refuse while a process named like the game runs.

Exit code 0 means every check passed. `-WorkDir <new folder>` chooses the work folder, `-Keep` keeps it for
inspection, and `-SkipBuildCases` skips the two cases that run the build.

## The release tools test (no build or game needed)

```powershell
powershell -ExecutionPolicy Bypass -File tools\test-release.ps1
```

`tools/test-release.ps1` runs `tools/release/check-version.ps1` and `tools/release/make-package.ps1` against copies
in a temporary folder (with dummy DLLs, and the copied BouncyCastle pin pointed at the dummy). It checks:

* the repository's own `Mod.Version` (`src/Mod.cs`) has a section in `CHANGELOG.md`;
* a tag other than `v` + `Mod.Version` is refused, and so are a version without a `## [X.Y.Z]` section, an empty
  section and a missing `CHANGELOG.md`; a control case passes once the section is added;
* `-NotesOut` writes exactly that version's section, which becomes the release notes;
* the release ZIP is stable: two packs of the same files give the same bytes, with the entries sorted and all dated
  `SOURCE_DATE_EPOCH` or, without it, the checked-out commit's time;
* the ZIP carries `BouncyCastle.Cryptography.dll` and `THIRD-PARTY-NOTICES.txt` (MIT text, CRLF), both listed in
  `SHA256SUMS.txt`, and `INSTALL.txt` names the three files; `make-package.ps1` refuses a BouncyCastle DLL that isn't
  the pinned one, or none, and writes no ZIP;
* the ZIP carries the repository's `LICENSE` and `NOTICE.md` as `LICENSE.txt` and `NOTICE.txt` (the same text with
  CRLF), both listed in `SHA256SUMS.txt`, and `THIRD-PARTY-NOTICES.txt` and `INSTALL.txt` point to them.

Exit code 0 means every check passed. `-WorkDir` and `-Keep` work as for `tools/test-install.ps1`.

## The dependency fetch test (no network or game needed)

```powershell
.\build.cmd                                                 # the first build downloads the package into deps\
powershell -ExecutionPolicy Bypass -File tools\test-build-deps.ps1
```

`tools/test-build-deps.ps1` runs copies of `scripts\build.ps1 -DepsOnly` in a temporary folder with
`MIRAGENET_DEPS_URL` pointing at a closed local port, so nothing is downloaded. It checks:

* the pinned package already in `deps\` is used without a download (an offline build) and the pinned DLL lands in
  `bin\`;
* a failed download stops with "BouncyCastle download failed" and the URL, says how to build offline, and leaves no
  package, partial file or DLL behind;
* a planted package with the wrong SHA-256 stops with "BouncyCastle package hash mismatch" and is left as it was;
* a pin that the DLL inside the package doesn't match stops with "BouncyCastle DLL hash mismatch" and copies
  nothing; a pin that isn't a SHA-256 stops too;
* `.gitignore` keeps `deps/`, `bin/`, `*.nupkg` and `*.dll` out of git.

Exit code 0 means every check passed. `-WorkDir` and `-Keep` work as for `tools/test-install.ps1`.

## The repository check test (no build or game needed)

```powershell
powershell -ExecutionPolicy Bypass -File tools\test-check-repo.ps1
```

On Linux or macOS: `pwsh -File tools/test-check-repo.ps1` (it needs `git`). `tools/test-check-repo.ps1` runs
`tools/check-repo.ps1` in a new PowerShell process against small fixture folders it creates in a temporary folder,
one kind inside a new git work tree and one outside git. It checks:

* a clean fixture with dotfiles (`.gitattributes`, `.editorconfig`) passes, in both kinds;
* an e-mail address or a Windows profile path planted in a new file makes it fail, also when the file is a dotfile;
* a DLL or a `.nupkg` outside the ignored folders fails (third-party binaries are fetched, never committed);
* outside git, `bin/` and `deps/` are skipped and dotfiles are still checked;
* in a git work tree, files with non-ASCII names are checked like the others: a forbidden file type or a planted
  e-mail address in one fails, and a clean one passes and is counted;
* outside Windows, a forbidden file type in a file whose name has a double quote fails, and a listed file that can't
  be opened (a name with a backslash) is reported as a problem, not skipped;
* a tracked file deleted from the work tree is skipped, and the check passes.

Exit code 0 means every check passed. `-WorkDir` and `-Keep` work as for `tools/test-install.ps1`.

## The Linux install round-trip test (no game needed)

```bash
bash tools/test-install.sh
```

`tools/test-install.sh` tests `scripts/install.sh` and `scripts/uninstall.sh` (experimental, for Linux and the Steam
Deck) the same way, with bash and coreutils only. It needs no build: it makes its own package with a dummy
`MirageNet.dll` and `BouncyCastle.Cryptography.dll` (its copies of `common.sh` and `common.ps1` pin the dummy's
hash), fake game folders with the dummy exe, and fake Steam roots, and runs every script with a fake `HOME`,
so the real `~/.steam` is never read. It checks the same cases as the PowerShell test (record, reinstall, backups and
their names, a reinstall after the `MirageNet` folder was removed and a record that doesn't name a backup (with the
`--restore-backup` hint for the newest only, none under `--what-if`), `--what-if`, wrong builds and `--force`, kept
files, a package without the pinned BouncyCastle DLL, no record (the pinned BouncyCastle DLL removed only next to a
MirageNet assembly) and `--restore-backup`, `--purge` with a symbolic link inside `MirageNet/` and `MirageNet/` itself
as a link), plus:

* the game found in the native and Flatpak Steam roots and every library in their `libraryfolders.vdf` (one of them
  named like an SD card, one missing), each once, and `--steam-root` / `MIRAGENET_STEAM_ROOT`;
* refusal while a process has the game exe as an argument (also as a Windows path in another case, as under Proton),
  but not when a command line only mentions it or when it is the process that started the script;
* a record written the way Windows PowerShell 5.1 writes it is read by `uninstall.sh`, and a damaged record is
  reported and ignored; with `pwsh` on the PATH, `install.ps1` then `uninstall.sh`, and `install.sh` then
  `uninstall.ps1`, each leave the folder as before;
* the guided mode with scripted answers, as in the PowerShell test; with no arguments and no terminal there is no
  menu; with util-linux's `script`, a terminal gets the menu and a terminal with an option doesn't.

`--work-dir <new folder>` chooses the work folder and `--keep` keeps it. Exit code 0 means every check passed.

## The game check test (no game needed)

```
python tools/re/test_check_game.py
```

Tests `tools/re/check-game.py` (see [GAME-UPDATES.md](GAME-UPDATES.md)) with Python 3's standard library only, on
synthetic PE files it writes to a temporary folder: the supported build, a different timestamp or image size, a
non-PE file, a truncated file, a PE without a CLR header and a 32-bit one; `--deep` with every code check matching,
one byte changed, and the code missing from the file; JSON output, exit codes, no full path without `--show-path`,
and nothing written. It also checks that the constants are parsed from `src/Game/Addresses.cs` correctly, and that the
installer constants in `scripts/common.ps1` and `scripts/common.sh` equal them. CI runs it on ubuntu-latest
(`build.yml`).

## The ISO reader test (no game needed)

```
python tools/re/psp/test_iso9660.py
```

Tests `tools/re/psp/iso9660.py` with Python 3's standard library only, on tiny ISO9660 images it writes to a temporary
folder: listing and extracting a normal image, and extracting only the named files; record names that are empty, `.`
or `..`, or hold `/`, `\` or `:`, are refused with an error and nothing is written outside the output folder; a
directory record pointing back at a directory being read is refused as a loop; directories nested deeper than
`MAX_DEPTH` (64) and walks reading more than `MAX_RECORDS` (1,000,000) directory records end with an error (a chain of
1100 directories and a fan-out of 2^40 paths); a file and a directory with the same name, a record cut off by the end
of the image or shorter than its own fields or name, a file that is not an image and a missing file each end in one
`iso9660: ...` error line without a traceback. CI doesn't run it.

## CI

`.github/workflows/build.yml` runs on every push and pull request. On windows-latest: `tools/check-repo.ps1` (no game
files, no personal data), `tools/release/check-version.ps1` (`Mod.Version` needs a `CHANGELOG.md` section),
`scripts\build.ps1 -Test`, `tools/test-install.ps1` (which there also covers the registry-free discovery, the guided
mode and the no-prompt case under Windows PowerShell 5.1), `tools/test-build-deps.ps1`, `tools/test-release.ps1`, then
`tools/test-check-repo.ps1`. On ubuntu-latest: `tools/test-install.sh`, `tools/check-repo.ps1` and
`tools/test-check-repo.ps1` under PowerShell on Linux, the game check tool's test (`tools/re/test_check_game.py`),
then `shellcheck` on the Linux scripts when the runner has it.

`.github/workflows/release.yml` runs on a pushed `v*` tag: the version check with the tag, the repository check and
the test-suite, then `tools/release/make-package.ps1` on that tested build, then the install, dependency and release
tool tests, a build provenance attestation of the ZIP and a **draft** GitHub release with `MirageNet-<tag>.zip`
attached. Nothing is published automatically; see [RELEASING.md](RELEASING.md).

Both workflows pin their actions by full commit SHA; Dependabot keeps the pins up to date.

## Research mode (reverse engineering)

Research mode logs which multiplayer code paths the game runs and writes memory dumps of game objects to
`<game>\MirageNet\research\`. It is off by default and meant for reverse-engineering runs only: set
`[Research] Enabled=true` in `MirageNet.ini` before starting the game, and back to `false` afterwards. The dumps hold
game memory, so they are never committed or attached to public reports. See `src/Game/Research.cs`.

## Making a ZIP for another PC

`share.cmd` builds and packs with `tools/release/make-package.ps1`, the script the releases use, into `dist\` (ignored by
git). Both PCs then have the same build id, which a test between two PCs needs.

## Two copies of the game on one PC

`launch-instance2.cmd` starts a second, sandboxed copy of the game:

* Its saves and settings live in `<game>\MirageNet\instance2\Documents`, seeded once from your save. Your real save
  folder is never written, and if the redirect fails, the copy closes itself. When you change the settings (display, sound,
  controls) of the normal game later, the copy takes them over at its next start.
* Its Mirage Link window (if you want it) toggles with **Ctrl+F11**, and its Steam features are off.
* Its log is `<game>\MirageNet\logs\MirageNet.instance2.log`.
* Connect the two copies over LAN: *Host on LAN* in one, *Direct IP* `127.0.0.1:47821` in the other.

**Three players on one PC:** `launch-instance3.cmd` starts a third copy the same way (saves in `instance3`, log
`MirageNet.instance3.log`); it joins like the second. That is enough for teams in versus and for the Command Board boards for
three. Three copies need about three times the memory and graphics power of one, so close other programs, and lower the
resolution if they run slowly.

## Experimental: online Mirage Arena lobby

While you are connected to other players (Steam, LAN or direct IP), the Mirage Arena lobby goes online by itself when
you walk in: the original game's lobby presence mode, so everyone in the lobby sees everyone else
(`[Arena] AutoOnline` turns that off). Using a transporter takes the lobby offline for a moment, as in the original
game; MirageNet brings it back online where you arrive.

For tests with one copy of the game, Mirage Link's *Testing* row has *Go online without a session* and *Ghost
self-test*, which mirrors your character into a spare lobby slot three steps to the side: with *PSP movement sync* on,
the ghost copies your movements. Untick both before a match on your own. If something misbehaves, untick *PSP
movement sync* and include the log in your report.

**Two players (or two copies on one PC):** connect the two games first (see above) and go to the Mirage Arena lobby in
both, with *Ghost self-test* off. Each game should show the other player moving around the lobby. Both must run the
same MirageNet build; a mismatch is refused when connecting.

### Experimental: an arena match together

Everything after connecting happens in the game (RE-NOTES §12 and §13). Two copies on one PC have played whole
matches together, from the start to the results and back to the lobby. What is not tested yet is listed in
[KNOWN_ISSUES.md](KNOWN_ISSUES.md):

1. Connect the two games (above). Walk into the Mirage Arena lobby in both: while connected, the lobby goes online by
   itself (`[Arena] AutoOnline`), and you see each other. *Ghost self-test* stays off.
2. **One player recruits:** at the lobby terminal, create an arena match as usual. The game's info banner says others
   can now join, and the centre circle lights up.
3. **The other player joins in the game:** their info banner says who is recruiting, and their centre circle lights
   up too. Either walk into the circle and use its command, or use the terminal: the game asks whether to join;
   answer *Yes* (at the terminal, *No* opens the terminal as usual). The recruiter's banner says who joined. Only one
   player should create a match: two recruiters can't join each other.
4. **The recruiter starts:** step into the circle and answer *Yes* to the start question. Everyone who joined goes
   along, standing in the circle or not. A joined player keeps control while waiting.
5. Both games should then run the match start together and move into **one** arena: each sees the other player, and
   the recruiter's game runs the enemies, which the other player sees and fights too.

Different characters can play together: the arena loads every player's character by itself, and in the lobby
MirageNet loads another player's character when they arrive (`[Arena] LoadOtherCharacters`; the log says when). If
nobody has joined when the recruiter confirms, it starts solo (that part worked in the 2026-12-22 tests). Mirage Link's *Mirage Arena* box shows the same steps in words and still has a *Join*
button as a fallback. To call a match off, use the terminal as usual.

**Then, in the arena, on each side in turn** (the log lines are in the *other* game's log, for net slot 1):

* **Health:** get hit and heal. The other screen's ally ring should follow (`sends its health: ...`).
* **Attacks:** a full keyblade combo, a spell, a thrown keyblade (Strike Raid) and a dodge should look the same on
  both screens.
* **Group commands:** use Trinity Limit, Unison Rush or Voltage Stack. The other screen should show it from the start
  and offer to join while it waits, a few seconds; joining should bring both players into it. The log follows it:
  `has group command 0xDF: owner player 0, phase 2, members .../...`.
* **Reviving:** let one player run out of health while the other is up. The other gets the game's banner, walks over,
  uses the command that appears and presses the button until the gauge is full (`can be helped up`, `is up again`).
* **Dropping out and rejoining:** in the copy that joined, open Mirage Link in the match (F9) and choose *Leave the
  match*. The other copy plays on; after about a second the figure and the HP ring of the player who left should be gone,
  and a banner says so. Back in the lobby the centre circle, the terminal and Mirage Link offer *Rejoin*: your game should load the arena, go
  straight to the round the other is in, and both should see each other again (`MatchReturn: ... back in the match`, on the
  other side `is back in the match` and `has a character again`). Try it in different rounds, also between two rounds, and
  once by closing the copy altogether, starting it again and joining the session again.
* **A long match:** neither copy should stutter or freeze any more, also while the other one's window covers it. Every
  frame of half a second or more is logged (`FrameWatch: ...`), and the frame rate at the end of the match.
* **Command Styles on both sides at once:** neither change should end the other's effects.
* **Finishers, seen from the other screen:** Rhythm Mixer's finisher should show its three coloured discs, the ring on the
  disc to press and the last disc, and the player should be invisible in the air meanwhile. Try other finishers,
  D-Link finishers and Shotlocks the same way. The log of the game that watches says what it showed
  (`EffectSync: net slot 1 shows effect 7 of p_st_20_rmr`), or that a file was not loaded there.
* **Other characters:** Terra and Aqua, against each other and with Ventus, each with their own keyblade. In the lobby
  the log says `KeybladeModels: loading keyblade ...` and `is loaded`. Change your keyblade there too.

Please send both logs (the lines start with `MatchNet:`, `GameUi:`, `LobbyNet:`, `PlayerSync:`, `StyleSync:`,
`KeybladeModels:` and `CharacterModels:`) and a clip
from each side, and say how far it got: the notices, the question, the start, the move to the arena, whether the
other player appears there and moves, and whether the enemies are the same on both screens.

In the arena, also try a **Command Style change** on each side (for example Thunderbolt). Both games should keep
running; the log says `StyleSync: the others confirmed the local style change ... after N ms`, or, if a
confirmation never came, `StyleSync: no confirmation ...; it goes on without it`. The other player's body should
show; `PlayerSync: drawing of net slot 1 (kind 4)` says `drawn` or `NOT DRAWN` and why. On the results screen both
players should see the same bonus challenge with sensible numbers. The enemies should be the same on both screens and
move together: the host's log says `EnemySync: the first enemy of the match got a network handle`, and its arena
lines show `enemy records mine` above 0 (the other game's show them in `A1`).

### Experimental: Command Board together

A whole game between two copies on one PC was the same in both (eleventh test). Still to try: starting it at the terminal's
own page, and three players.

1. Connect the two games and walk into the Mirage Arena lobby in both, as for an arena match.
2. **One player recruits**, either way:
   * arena terminal → *Terminal* → *Command Board*, with the board, the length and the number of players as on your own, or
   * arena terminal → *Mirage Link* (or F9) → *Play together* → *Command Board*. Confirm on *Length* changes it (short, normal,
     long); choosing a board starts recruiting.

   The banner says so and the centre circle lights up.
3. **The other player joins** at their centre circle or terminal (*Join ...'s game of Command Board?*).
4. **The recruiter starts** at the centre circle: the question says how many have joined. Computer players take the free
   places. With nobody there you play against the computer, which is a good first test of its own.
5. Both games should show the game's own "waiting" messages, then the same board. On each turn one player acts, and the
   other should see exactly the same dice, cards and points. Play a short game to its results, and back to the lobby.
6. To call it off before the start, use the terminal.

What the logs say: `BoardMatch: state ..., host step ...` while it connects, `BoardMatch: waiting for the others at step N` when a
game stands still for two seconds, `the board of net slot 1 differs from this one since step N` if the two ever play
different steps (they must not), and at the end `the board game took N steps; the boards were the same in every game`.
Please send both logs and say on which turn something looked different.

### Experimental: Rumble Racing together

A whole race between two copies on one PC had the same results in both (twelfth test). Still to try: quitting in the middle,
the other courses, and more players.

1. Connect and go to the online lobby, as above.
2. **One player recruits:** arena terminal → *Terminal* → *Rumble Racing* (course, laps, racers), or *Mirage Link* → *Play together* →
   *Rumble Racing*. The others join at their centre circle or terminal, and the recruiter starts at the centre circle.
   With more racers than players the computer drives the rest.
3. Both games load the course and wait for each other; the countdown should start at the same moment. Each player drives their
   own car. On the other screen it should drive where you drive, with your character, colour and name, and hits, items and places
   should agree. Finish the race: the results should be the same, and both go back to the lobby. (The race ends 20 seconds
   after the first racer is in, 40 on the Castle Circuit; who is still driving then has no time.)
4. Race once more and quit on one side in the middle of it: the other player's race should go on after about two seconds
   without that car. If the recruiter quits, the race ends for everyone.

The log follows it: `RaceMatch: start step ...`, `on the course, state 6 (racing), 6 racers, lap 2 of 5, place 1`, and at the end
`the race is over; last seen ...`.

### Experimental: Versus

A whole match between two copies on one PC had the same points in both (twelfth test). Still to try: a second match in a row,
the other stages, three players, and teams.

1. Connect and go to the online lobby, as above.
2. **One player recruits:** arena terminal → *Mirage Link* (or F9) → *Play together* → *Versus*: the rules (everyone for themselves, or
   teams), whose decks (next section), the time, *Create the match*. Up to three players with their own decks; the others join as
   always, and the recruiter starts at the centre circle once somebody is there.
3. **The preparation screen** should open in both games: the stage with its picture (either player can change it and both should see
   it), in teams also the team, and *ready*, which the list says next to the name (*- ready*). It goes on when everyone is
   ready, or by itself after a minute. The players' own names are in the list, not their characters'.
4. **The fight:** both on the same stage. Check in turn, from both sides: you can lock on to the other player, your blows,
   magic and thrown keyblade hit them, they lose health and stagger **in their own game**, the bar at the top right goes down with
   every hit, your points go up on both screens, and a player without health comes back after a moment. Each game decides the hits on its own player, so with a
   slow connection a blow can miss there that seemed to hit here.
5. **The end:** when the time is up, the same results in both games. Then the preparation screen comes back for the next
   match, on another stage if you like, until somebody chooses to go back to the lobby.
6. Quit once in the middle of a fight (Mirage Link → *Leave the match*): the other player should read who left and be back
   in the lobby shortly after.
7. **What lies around:** a player who is knocked out loses the commands of their deck. The same ones should lie in both games, and one
   that somebody picks up should go in both. A crate that breaks should be gone in both games and come back after a while.

**With the game's preset decks (up to six players):** the same page, *Decks: Preset Deck*. New, and not yet played:

1. On the preparation screen there is now also *Deck Type*: Attacks, Magic, Support, Balanced or Random.
2. In the fight you have three commands of that kind, not your own. Get hit: you should lose one, and it lies there **in both games**.
   Get knocked out: all of them. Pick some up on both sides: it is in the deck of the one who got it, and gone from the other
   game's stage. Break crates: now and then a command lies there.
3. Look at the results: *+* and *-* come from the commands Gold and Black in your deck at the end.
4. Back in the lobby open the main menu: **your own command deck, keyblade and level are as before.** The log says `VersusMatch: preset decks;
   this player's own deck is put away until the match is over` and later `this player's own deck is back`.
5. With three copies (below) also try teams. More than three on one PC will hardly run; `tests/VersusTests.cs` and `tests/PrizeTests.cs`
   play it with up to six simulated games.

After each fight the log has a line like `SharedPrizes: 9 dropped in this game, 12 from the others; this player picked up 7`, and at the end
`GimmickSync: 5 gimmicks had network handles, 0 more have no place in a layout`.

The log lines start with `VersusMatch:`: `phase 4 (fight) step 6, ..., players 2 of 2, ... points 120/85/0, 143 s left`. `MatchNet: remote match player
in net slot 1 set up (... opponent)` says that the other player counts as an opponent. After each fight `VersusMatch: this player was
hurt by state 0x10 command 0x5A: 7 hits, 43 health; ...` lists what cost this player health, by the action state and command of
whoever hit them. `VersusMenu: the stages' pictures had ...; now ...` names the textures of the preparation screen's pictures.

### The in-game Mirage Link

At the arena terminal, use its command (Triangle): the game asks **Terminal** or **Mirage Link**. **F9** opens it
anywhere you control your character, and holding **Select (Back)** does where the game maps that button (the log
lists the button bits your controller sends: `InGameLink: the controller sends button bit(s) ...`). The game's own
window opens with Mirage Link's pages. Up/Down choose, Confirm opens or does, Cancel goes back (and closes on the first
page), Left/Right change the character or move between the address fields, L/R change an address field by ten.
Please check that the text fits the window on every page, that hosting and joining (Steam, LAN and by address),
chat (quick lines and typing on the keyboard: Enter sends, Esc cancels), the character and ready switches,
*Leave* and the question before joining a session marked *can't join* (No selected) behave as in the Mirage Link
window, and that the window closes cleanly (by itself too when a match starts while it is open). The log lines start with
`InGameLink:` (they never contain names or chat text).
