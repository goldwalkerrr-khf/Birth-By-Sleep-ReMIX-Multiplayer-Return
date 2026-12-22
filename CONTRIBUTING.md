# Contributing to MirageNet

Thanks for helping. MirageNet only works if the repository stays legally clean and nobody's personal data ends up in
it, so please read the two rule sections first. Everyone taking part follows the [code of conduct](CODE_OF_CONDUCT.md).
Security problems go through [SECURITY.md](SECURITY.md), never a public issue.

## Rule 1: nothing from the game

* Never commit or attach game files, disc images, extracted data, textures, audio, video, save files, or tools'
  output generated from the game (disassembly listings, decompiled code, string dumps, symbol tables, Ghidra
  projects). `.gitignore` blocks the usual file types and `tools/check-repo.ps1` checks again.
* Write down **what the game does** instead: addresses, field offsets, state machines and data layouts, in your own
  words. `docs/RE-NOTES.md` is the place. Short byte signatures that MirageNet uses to verify it's running on the
  right build (a few instruction bytes) are fine. Pasting decompiled functions is not.
* Anyone testing needs their own legally purchased Steam copy. Research on the PSP original uses a dump of your own
  copy, and stays on your PC.

## Rule 2: nothing personal

* Don't commit your `MirageNet.ini`, logs, research dumps, sandbox save copies or crash dumps (`.gitignore` covers
  them).
* MirageNet's logs are designed to be shareable: no Steam ID, no Steam name, no full paths, public IPs masked
  ([docs/PRIVACY.md](docs/PRIVACY.md) lists what they hold). Still, read an excerpt before pasting it into an issue.
* **Never upload crash dumps** (`.dmp`). They contain the game's memory, which can include account data. For a crash,
  give the *fault offset* from Windows Event Viewer instead: Windows Logs → Application → "Application Error" for
  `KINGDOM HEARTS Birth by Sleep FINAL MIX.exe`, the line `Fault offset: 0x...`.
* Before pushing, run `powershell -ExecutionPolicy Bypass -File tools\check-repo.ps1` (on Linux or macOS:
  `pwsh -File tools/check-repo.ps1`). Add your own identifiers (real name, Steam name, Windows user name...) one per
  line to `.private-strings.txt` in the repository root. That file is ignored by git and makes the check refuse
  anything containing them. `tools\test-check-repo.ps1` tests the check itself.
* Use a private commit e-mail address: on GitHub, Settings → Emails → "Keep my email addresses private", then
  `git config user.email <id>+<username>@users.noreply.github.com` in your clone.

## Getting set up

1. Requirements: Windows 10/11, the Steam version of KINGDOM HEARTS HD 1.5+2.5 ReMIX (Birth by Sleep exe build
   `0x669E3897`). Nothing else; MirageNet builds with the C# compiler that ships with Windows.
2. `build.cmd -Test` builds and runs the test-suite (no game needed).
3. `install.cmd` installs into the game (it finds the game through your Steam libraries). `uninstall.cmd` removes it.
4. `launch-instance2.cmd` starts a second, sandboxed copy of the game for two-player tests on one PC. Its saves are
   kept apart from yours.

## Reporting a bug or test result

First check [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md) for the message you see and
[docs/KNOWN_ISSUES.md](docs/KNOWN_ISSUES.md) for what doesn't work yet. Then use the issue forms (**Bug report**,
**Test result** or **Feature request**); they ask for the details below.
Include:
* the MirageNet version (window title) and what you did, step by step;
* the relevant part of `<game>\MirageNet\logs\MirageNet.log` (or `MirageNet.instance2.log` for the test copy);
* for crashes, the exception code and fault offset from Event Viewer (see Rule 2).

## Code guidelines

[docs/CODEMAP.md](docs/CODEMAP.md) maps the code: what each file does, how the parts connect (with diagrams), and
where to make common changes.

* C# 5 / .NET Framework 4.8 (it must build with `csc.exe` from Windows). The one third-party library is
  BouncyCastle.Cryptography, pinned by version and SHA-256 in `src/Core/Dependencies.cs` and fetched into `deps\` by
  `build.cmd` ([docs/INSTALL.md](docs/INSTALL.md#building-from-the-sources-the-bouncycastle-download)).
* Touch game memory only from the game thread (`FrameHook.Frame` subscribers). The network thread never reads or
  writes game objects.
* Every address belongs in `src/Game/Addresses.cs` or `src/Game/NetLib.cs`, with a comment saying how it was found.
* Verify bytes before patching anything (`CodePatch` does this). On an unknown game build, MirageNet must stay passive.
* Experimental behaviour stays behind a Mirage Link toggle or a setting, off by default.
* Add tests to `tests/` for anything that can be tested without the game. `build.cmd -Test` must pass.
* Formatting follows [.editorconfig](.editorconfig): UTF-8, spaces (4; 2 in YAML, XML configs and Markdown), CRLF in
  `.cs`, `.ps1`, `.cmd` and `.config` files and LF in `.sh`, `.py` and `.yml` files (as `.gitattributes` sets), lines
  of about 120 characters.
* Player-facing text belongs in the player docs too: a new message or log line in
  [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md), a change to what is sent, stored or logged in
  [docs/PRIVACY.md](docs/PRIVACY.md), and a new limit in [docs/KNOWN_ISSUES.md](docs/KNOWN_ISSUES.md).

## Reverse-engineering workflow

* `tools/re/`: Python + capstone scripts for the PC executable (see `tools/re/README.md`).
* `tools/re/psp/`: the same for the PSP original, plus Ghidra helper scripts.
* `tools/re/check-game.py`: whether an exe is the supported build (Python 3 only). After a game update, follow
  [docs/GAME-UPDATES.md](docs/GAME-UPDATES.md) to support the new build.
* MirageNet's research mode logs which multiplayer classes run and records their objects; it is off by default,
  `[Research] Enabled=true` in `MirageNet.ini` turns it on. See `src/Game/Research.cs`.
* Record findings in `docs/RE-NOTES.md`, and update `docs/ROADMAP.md` when a milestone moves.

## Pull requests

* Branch from `main`, keep each pull request to one change, and fill in the pull request checklist.
* The `build` workflow runs `tools\check-repo.ps1`, `tools\release\check-version.ps1`, `scripts\build.ps1 -Test`,
  `tools\test-install.ps1` and `tools\test-release.ps1` on Windows; it must pass before a merge.
  Reviews are requested automatically from the code owners in `.github/CODEOWNERS`.
* Add a line under `## [Unreleased]` in [CHANGELOG.md](CHANGELOG.md) for anything players notice. It is the source
  of the release notes.
* Commit with your private GitHub e-mail address (Rule 2) or the shared `MirageNet contributors
  <noreply@miragenet.invalid>` identity the history uses.
* A change to the network protocol bumps `Session.ProtocolVersion`, says so in the pull request and gets the
  `protocol-change` label: every player must update.

## Releases

Maintainers release by tagging `main`; the steps, and how players can verify a download, are in
[docs/RELEASING.md](docs/RELEASING.md).

## Getting credited

Add your GitHub handle to [CONTRIBUTORS.md](CONTRIBUTORS.md) in your pull request if you want to be named. It's
opt-in, handles only.
