# Code map

> This map describes the code at the commit it was last updated with (`git log -1 -- docs/CODEMAP.md`). When the
> code and this page disagree, the code wins; a fix to this page is welcome.

A contributor's map of MirageNet: what each folder and main file is for, how the parts fit together, and where to
make a change.

How the game itself works (addresses, state machines, the PSP original) is in [RE-NOTES.md](RE-NOTES.md); install
and testing are in [INSTALL.md](INSTALL.md) and [TESTING.md](TESTING.md), and every setting in
[SETTINGS.md](SETTINGS.md).

## 1. Layout

| Path | What it is |
|---|---|
| `src/Mod.cs` | `Loader` (the `AppDomainManager` the runtime loads) and `Mod`: version, build id, `DefaultSettings`, `SettingsVersion` and `DefaultChanges`, `Mod.Start`, safe mode (`SafeModeReason`), `SaveSetting` |
| `loader/KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config` | Tells the game's .NET runtime to load `MirageNet.Loader` from `MirageNet.dll` |
| `src/Core/` | Game-independent plumbing |
| `src/Core/Dependencies.cs` | The one third-party library, BouncyCastle.Cryptography (MIT): its version and SHA-256 pins (read by `scripts/build.ps1`, part of the build id), the exact-name `AssemblyResolve` fallback (`InstallResolver`, `Resolve`) and the runtime check `CheckBouncyCastle` |
| `src/Core/Log.cs` | Size-capped file logger; `Log.Redact` masks public IPv4 addresses |
| `src/Core/Settings.cs` | INI settings, keys `Section.Key`: `Load` adds keys new in a release and moves changed defaults (`DefaultChange`, `settings_version`); `Save` and the debounced `SaveSoon` rewrite only changed lines; a failed write keeps the changes and is tried again (`MaxSaveRetries`) |
| `src/Core/GameBuild.cs` | Checks the exe's PE timestamp, image size and code signatures; `Fingerprint` for the handshake |
| `src/Core/Hooks.cs` | `IatHook` (one import slot) and `VtableCounters` (counting stubs on virtual-table slots) |
| `src/Core/CodePatch.cs` | Verified code patches: original bytes checked, `jmp` to a code cave, `RemoveAll` |
| `src/Core/Native.cs` | Win32 imports, pointer-safe memory reads, `ShiftHeld` for safe mode |
| `src/Game/` | Everything tied to the supported game build |
| `src/Game/Addresses.cs` | RVAs, build fingerprint values, code signatures and research vtables for the supported exe |
| `src/Game/FrameHook.cs` | Per-frame callback on the game thread, by wrapping the import of `SteamAPI_RunCallbacks` |
| `src/Game/GameState.cs` | `GameSnapshot` captured each frame (world, room, local player), `WorldNames` |
| `src/Game/LobbyNet.cs` | Starts and drives the Mirage Arena lobby's network flow; exchanges slot buffers with `NetService`; keeps the library and channel A running through a match |
| `src/Game/CharacterModels.cs` | Ventus/Aqua/Terra models in the Mirage Arena: whether one is loaded, loading another player's character in the lobby with the game's loader, holding that player back until it is there |
| `src/Game/KeybladeModels.cs` | The other players' keyblades: which one may be shown, loading it in the lobby, and the local player's own change next to them; `GameLoader` (the game's file loader) |
| `src/Game/ResourceRoom.cs` | Memory set aside in the Mirage Arena for the other players' styles, keyblades and characters (patch of the pool sizes), and how full the game's file table is |
| `src/Game/GameUi.cs` | MirageNet's notices and questions in the game's own windows (info banner, OK and Yes/No message box, the in-game Mirage Link's buttonless box); the pad's input lock (menu bit) and whether a menu or box is open |
| `src/Game/InGameLink.cs` | The in-game Mirage Link: opens with F9 or a held Select, reads the game's pad (and the keyboard for typing), runs the same NetService calls as the window; closes when an arena match starts |
| `src/Game/LinkPanel.cs` | The in-game Mirage Link's pages, choices, address editor and text, without game memory (unit-tested) |
| `src/Game/EnemySync.cs` | Enemy network handles in matches (the PC stubbed the enemy manager's handle function), so the host's enemies are shared; the number of enemies and the world clock in each buffer; letting enemies die that only this game still has |
| `src/Game/EffectSync.cs` | The effects of a player's finishers, D-Links and Shotlocks for the others (RE-NOTES §23): the hook of the two functions that make effects, for 40 listed calls; what this player's game made and how much of their body it shows; making, moving and ending the same effects for a remote player. `Turns`: rotation matrices and quaternions |
| `src/Game/StyleSync.cs` | Command Styles online: a change leaves the files of the others' styles loaded (getter and loader patches), and the confirmation safety net; `StyleRules` (pure, unit-tested) |
| `src/Game/MatchNet.cs` | Matches between players (arena, versus, Command Board, Rumble Racing): recruit, join and start from the online lobby, the library's match states, player numbers, the host flag and the `IsNowGameMaster` patch, the match through the arena map change until the lobby is back, the match player setup, the prize-sync patch, the input-lock watchdog; rejoining (announcing a running match, answering a player who wants back, the offers) and leaving; `MatchRoster` and `MatchRules` (pure, unit-tested) |
| `src/Game/MatchArena.cs` | The arena object of a running match and the fields of a match buffer: offsets and their meaning (RE-NOTES §22) |
| `src/Game/MatchReturn.cs` | Rejoining: catching up with a running match alone and unseen, when the others take a player back, when a character is removed and made again; `PlayerHold` (how long a hanging game keeps its place). No game functions are called, so `tests/ReturnTests.cs` plays whole matches with it |
| `src/Game/BoardMatch.cs` | A running Command Board game (RE-NOTES §24): which received buffers may reach the game, the log, and comparing the board between the games at every 64th step |
| `src/Game/RaceMatch.cs` | A running Rumble Racing race (RE-NOTES §25): which received buffers may reach the game, whether a race is there, and the log |
| `src/Game/VersusMatch.cs` | A versus match (RE-NOTES §26): the versus object's fields, which received buffers may reach the game, whose side a player is on (flags and collision groups), a guest's choice of stage, when someone's leaving ends the match, putting the player's own deck away for one with preset decks, and the log |
| `src/Game/PrizeShare.cs`, `SharedPrizes.cs` | The command prizes of a versus match (RE-NOTES §27): the rules by which every game has the same ones and one player gets each (no game memory, so `tests/PrizeTests.cs` runs six of them), and what they do to the game's own prizes |
| `src/Game/GimmickSync.cs` | Crates, balls and floors that are the same for everyone (RE-NOTES §27): network handles for the stage's gimmicks, and the host's copies as their masters |
| `src/Game/VersusMenu.cs` | What the port left undone on the versus screens (RE-NOTES §26): who is ready, untranslated stand-ins, the stages' pictures, waiting for the others after the results |
| `src/Game/PlayerNames.cs` | The players' own names where the PC version has the characters' (RE-NOTES §9): the game's nickname, and the name in every received buffer |
| `src/Game/LongFrames.cs` | Three code patches so that one long frame can't throw another player's body far away and freeze the game (RE-NOTES §21) |
| `src/Game/FrameWatch.cs` | Logs long frames and where the game is during one, and the frame rate of each match; `BackgroundSpeed` keeps Windows from slowing a covered window while in a session |
| `src/Game/NetLib.cs` | The PSP network library's globals and functions as they survive in the PC exe; lobby repairs |
| `src/Game/NetPlayers.cs` | Lobby player manager: profile-name and remote-player despawn repairs |
| `src/Game/PlayerSync.cs` | Restored per-frame pack and unpack of player state into the network buffers: movement, health, attacks, targets, group commands, calls for help; checks on received values, movement smoothing, revive presses |
| `src/Game/RejoinTracker.cs`, `DespawnGuard.cs` | Pure logic (unit-tested): when to rejoin the lobby, and the despawn-loop guard |
| `src/Game/Research.cs` | Research mode, off by default (`[Research] Enabled`): counts calls on listed vtables and dumps objects to `MirageNet\research` |
| `src/Game/Sandbox.cs` | Test instance (`MIRAGENET_INSTANCE`): redirects the save folder lookup |
| `src/Net/` | Networking; runs on the network thread (a second one only sends the game's buffers, never both at once) |
| `src/Net/NetService.cs` | The network thread, its command queue, host/join/scan, `NetView` for the UI, `LanDiscovery`, `PresenceCodec` |
| `src/Net/Session.cs` | Transport-independent session: handshake, slots, roster, chat, state and event relay, heartbeats |
| `src/Net/SessionCompat.cs` | `WhyNotJoinable`: the join check for listed sessions |
| `src/Net/Transport.cs` | `ITransport`, `Delivery` and `Channels` |
| `src/Net/UdpCrypto.cs` | The LAN and direct-IP cryptography ([PROTOCOL-SECURITY.md](PROTOCOL-SECURITY.md)): `HostHandshake` and `GuestHandshake` (SRP-6a with a password, X25519 without), the HKDF key schedule bound to the transcript, `SecureChannel` (AES-256-GCM records, packet numbers, key epochs) and `ReplayWindow`, SRP with 256-bit private values; every primitive is BouncyCastle's |
| `src/Net/UdpTransport.cs` | LAN and direct-IP transport over one UDP socket: the stateless cookie round trip and the encrypted handshake (HELLO, COOKIE, HELLO with the cookie, CHALLENGE, PROOF, ACCEPT), records sealed with `UdpCrypto.SecureChannel`, handshake limits, the reply budgets, the refusal to older builds |
| `src/Net/RateLimit.cs` | Token buckets for work a host does for others (handshakes, discovery replies, refusals): one for all sources and one per source address |
| `src/Net/HandshakeQueue.cs` | Fair turns for new handshakes: cookie-valid HELLOs wait one per address, and each serving round takes never-served addresses first, then the one served longest ago (bounded tables) |
| `src/Net/RecentRefusals.cs` | The host's last refusals at PROOF (bounded, kept 5 s), so a repeated PROOF whose REFUSE was lost gets the same REFUSE again |
| `src/Net/SteamTransport.cs` | `SteamTransport`, `SteamLobby` (with `ISteamLobbyApi` for tests) and `LobbyInfo` |
| `src/Net/SteamApi.cs` | Thin wrapper over the game's own `steam_api64.dll` flat API |
| `src/Net/Wire.cs` | `WireWriter` and `WireReader`, little-endian binary format |
| `src/Net/SlotCodec.cs` | Zero-run packing of the 0x400-byte network-library buffers |
| `src/Net/EffectWire.cs` | The message with a player's effects (`PayloadEffects`): layout, limits, the list of effect files it can name |
| `src/Net/MatchWire.cs` | The settings of each kind of match, and the session events of matches (recruit, join, accept, ready, start, ...; running, return, return-go and seat for rejoining) |
| `src/Net/PrizeWire.cs` | The session events about command prizes in a versus match: dropped ones, and who got which |
| `src/Net/WordFilter.cs`, `WordList.cs` | Masks other players' text that contains listed words or links |
| `src/UI/LinkWindow.cs` | The Mirage Link window (WinForms, own thread; Ctrl+F12 shows or hides it); saves name and character through `Mod.SaveSetting` |
| `tests/` | Standalone test program `MirageNet.Tests.exe`; `NetTests.Main` registers every test and runs all of them or those matching a filter (`FuzzTests.cs`: seeded fuzz tests of the network input, the crypto decoders included; `UdpCryptoTests.cs`: published vectors and the handshake and record rules; `HardeningTests.cs`, `Hardening2Tests.cs` and `Hardening3Tests.cs`: one regression test per finding of the three protocol checks, over raw sockets; `LongFrameTests.cs` and `ReturnTests.cs`: long frames, and simulated matches with players dropping out and coming back; `EffectTests.cs`: a player's effects in another game, with a stand-in for the game's effect system; `BoardTests.cs`: the Command Board's network code, ported, between simulated games; `RaceTests.cs` and `VersusTests.cs`: the same for Rumble Racing and versus; `LostRefuseTests.cs`: a lost REFUSE is sent again, and the recent-refusals table's bounds and size; `KeyWipeTests.cs`: the key and IV arrays a handshake derives are zeroed after a connection and after a failed attempt) |
| `tools/check-repo.ps1` | Repository safety check: no game files, no binaries, no personal data (names read from `git ls-files -z` unquoted, as UTF-8) |
| `tools/test-check-repo.ps1` | Test for `check-repo.ps1` on fixture folders, in a git work tree and outside one: clean fixtures with dotfiles pass, a planted e-mail address or Windows profile path fails, files with non-ASCII or quoted names are checked |
| `tools/test-install.ps1` | Install and uninstall round trip against fake game folders and a fake Steam root, including the guided mode with scripted answers |
| `tools/test-install.sh` | The same for the Linux scripts (fake `HOME` and Steam roots), plus install records shared with the PowerShell scripts |
| `tools/test-release.ps1` | Test for the version check and the stable release ZIP (with BouncyCastle and its notice, and MirageNet's `LICENSE.txt` and `NOTICE.txt`), on temporary copies |
| `tools/test-build-deps.ps1` | Test for the BouncyCastle fetch in `build.ps1 -DepsOnly`: offline use of `deps\`, a failed download, wrong package or DLL hashes (no network) |
| `tools/release/` | `make-package.ps1` builds the release ZIP (sorted entries dated from the tag commit); `check-version.ps1` checks `Mod.Version` against `CHANGELOG.md` and the tag and writes the release notes section; `INSTALL.txt` and `THIRD-PARTY-NOTICES.txt` (BouncyCastle's licence, with the pinned hash filled in) go into the ZIP, with the repository's `LICENSE` and `NOTICE.md` as `LICENSE.txt` and `NOTICE.txt` |
| `tools/re/` | Python static-analysis scripts for the PC exe (see its README) |
| `tools/re/check-game.py` | Read-only check of an exe against the supported build parsed from `Addresses.cs` (`--deep`: the code bytes the mod checks); tests in `test_check_game.py`, which also compare the installer constants with `Addresses.cs` |
| `tools/re/psp/` | The same for the PSP original, plus Ghidra scripts (see its README); `iso9660.py` lists and extracts an ISO image and refuses names and directory loops that would leave its output folder, nesting past 64 levels, walks past 1,000,000 records and truncated records (tests in `test_iso9660.py`) |
| `scripts/build.ps1` | Fetches BouncyCastle into `deps\` (ignored) and checks the package and DLL SHA-256 pins from `src/Core/Dependencies.cs`, copies the DLL to `bin\`, then builds `bin\MirageNet.dll` and `bin\MirageNet.Tests.exe` with Windows' `csc.exe`; stamps the build id |
| `scripts/common.ps1` | Shared installer helpers, the supported-build constants, the BouncyCastle DLL pin, Steam library discovery (`Get-SteamLibraryPaths`, `Get-GameCandidates`) and the guided mode (`Invoke-Guided`) |
| `scripts/install.ps1`, `uninstall.ps1` | Install into and remove from the game folder; with no options in an interactive console, the guided mode (see diagram e) |
| `scripts/common.sh` | Bash versions of the `common.ps1` helpers: the same constants, backup-name rule, `install.json` reader and writer helpers, discovery and guided mode |
| `scripts/install.sh`, `uninstall.sh` | Experimental Linux and Steam Deck installer and uninstaller (bash and coreutils; never builds), same checks and record as the PowerShell scripts |
| `scripts/launch-instance2.ps1` | Starts a second (`-Instance 3`: a third), sandboxed copy of the game for tests with more players on one PC |
| `scripts/share.ps1` | Builds and packs this copy into `dist\` with `tools/release/make-package.ps1`, for another PC or another player |
| `build.cmd`, `install.cmd`, `uninstall.cmd`, `share.cmd`, `launch-instance2.cmd`, `launch-instance3.cmd` | Run the matching script with the execution policy bypassed for that run |
| `.github/workflows/build.yml` | On push and pull request: check-repo, version check, build and test, install round trip, release tools test (Windows); the Linux install round trip and shellcheck (`linux-install-test`, ubuntu) |
| `.github/workflows/release.yml` | On a `v*` tag: version check against the tag, the repository check and the test-suite, the ZIP packed from that tested build, then the other checks and an attested draft release with the ZIP (see diagram e) |
| `.github/release.yml` | Categories for GitHub's generated release notes, protocol changes first |
| `.github/` (rest) | Issue forms, pull request template, `CODEOWNERS`, `dependabot.yml` (Actions updates, SHA pins) |
| `CHANGELOG.md` | The single source of release notes; `Mod.Version` needs a section in it |
| `docs/` | Install, settings, testing and releasing guides, what to do after a game update ([GAME-UPDATES.md](GAME-UPDATES.md)), reverse-engineering notes, roadmap, this map |
| `docs/TROUBLESHOOTING.md`, `KNOWN_ISSUES.md`, `UPGRADING.md`, `PRIVACY.md` | Player guides: messages and log lines with their causes and fixes; current limits; updating MirageNet and settings; what is sent, stored and logged |
| `.editorconfig` | Editor settings matching the repository's conventions: UTF-8, space indents, line endings as in `.gitattributes` |

## 2. Diagrams

### a) Component map

Who loads whom, and which thread each part runs on. Game memory is touched only from the game thread
(`FrameHook.Frame` subscribers); the network thread and the UI thread never read game objects.

```mermaid
flowchart TD
    exe["Game exe, mixed native and .NET"] -- "runtime reads" --> cfg["exe.config from loader/"]
    cfg -- "AppDomainManager" --> loader["MirageNet.Loader in MirageNet.dll"]
    loader -- "InitializeNewDomain" --> mod["Mod.Start"]
    mod --> core["Core: Log, Settings, GameBuild"]
    mod --> hooks["Game: FrameHook, LobbyNet, Research"]
    hooks --> patch["Core: IatHook, VtableCounters, CodePatch"]
    mod --> net["NetService, network thread"]
    hooks -- "snapshots and slot buffers" --> net
    net --> session["Session"]
    session --> itr["ITransport"]
    itr --> udp["UdpTransport"]
    itr --> steam["SteamTransport"]
    net --> lan["LanDiscovery"]
    net --> lobby["SteamLobby"]
    mod --> ui["LinkWindow, UI thread"]
    ui -- "NetService.Enqueue" --> net
    net -- "View, LanHosts, SteamLobbies" --> ui
```

### b) Startup sequence

`Mod.Start` in its real order. `Loader.InitializeNewDomain` runs it once and catches any exception, so a failed
start leaves the game running without the mod. Safe mode (Shift held at start, which also skips reading the settings
file) and `[General] Enabled=false` stop it before anything is hooked; see [SETTINGS.md](SETTINGS.md).

```mermaid
sequenceDiagram
    participant CLR as .NET runtime
    participant Mod
    participant Log as Log and Settings
    participant Build as GameBuild
    participant Game as FrameHook and LobbyNet
    participant Net as NetService
    participant UI as LinkWindow
    CLR->>Mod: Loader.InitializeNewDomain: Dependencies.InstallResolver, then Mod.Start
    Note over Mod: returns unless the process is the game exe
    Mod->>Mod: create the MirageNet folder, Sandbox.Detect
    Mod->>Log: Log.Init
    Mod->>Mod: Native.ShiftHeld, the safe-mode check
    opt Shift not held
        Mod->>Log: Settings.Load of MirageNet.ini, merge and migrate
    end
    opt Shift held or General.Enabled is false
        Note over Mod: log one line and return, no hooks, network or window
    end
    Mod->>Mod: ApplySettings
    Mod->>Mod: Dependencies.CheckBouncyCastle, logs OK or why LAN and direct IP are off
    opt test instance
        Mod->>Mod: Sandbox.Install, exit the game if it fails, Steam off
    end
    Mod->>Build: GameBuild.Check
    alt supported build
        Mod->>Game: GameState.Init, FrameHook.Install
        Mod->>Game: LobbyNet.Install, on failure CodePatch.RemoveAll
        Mod->>Game: Research.Install only when Research.Enabled is true
    else unknown build
        Note over Mod,Game: no hooks, networking and chat still run
    end
    Mod->>Net: NetService.Start, starts the network thread
    Mod->>UI: LinkWindow.Launch, visible when UI.ShowWindow
    Note over Mod,Net: ProcessExit calls Shutdown: NetService.Stop, then Settings.Save
```

### c) Session protocol

Star topology: guests talk only to the host, and the host relays. Message ids are the private constants at the top
of `Session` (`MHello` = 1 to `MMode` = 10 on channel `Control`, `MState` = 20 on `State`, `MEvent` = 30 on `Events`).

```mermaid
sequenceDiagram
    participant G as Guest
    participant H as Host
    participant O as Other guest
    Note over G,H: UDP only: the transport refuses connections past MaxPlayers - 1 + 4, and its encrypted handshake proves the password (with the lockout) first
    G->>H: HELLO protocol, game fingerprint, build id, name, character
    Note over H: a guest that sends no HELLO is dropped after HandshakeTimeoutMs, UDP only
    Note over H: checks protocol, fingerprint, build id, free slot
    alt accepted
        H->>G: WELCOME slot, max players, session name, version, mode
        Note over G: closes if max players is not 2 to 6 or the slot is not 1 to max - 1
        H->>G: ROSTER, every 2 s or when it changes
    else refused
        H->>G: REJECT with the reason
        Note over H: UDP: the connection is dropped after RejectGraceMs
    end
    G->>H: STATE, unreliable
    Note over H: a STATE larger than MaxStatePayload is dropped, warned once
    H->>O: STATE relayed with the sender's slot
    G->>H: CHAT or EVENT, reliable
    H->>O: relayed, an EVENT to one slot or to all
    H->>G: PING every second
    G->>H: PONG
    Note over G,H: both sides ping, and SilenceTimeoutMs of silence disconnects
    G->>H: LEAVE with a reason
    Note over H: the host disconnects the guest and frees the slot
```

Details worth knowing (`Session.HandleHello`, `HandleAsHost`, `HandleAsGuest`):

- The HELLO checks run in this order: a repeated HELLO from a joined connection gets its WELCOME again; then
  `ProtocolVersion`, `GameBuild.Fingerprint`, the build id (`Mod.BuildId`), and a free slot.
- The password is for LAN and direct IP only, and the session no longer checks it: `CreateHost` gives the transport
  the password (`SetHostPassword`, which keeps only an SRP salt and verifier) and two hooks, `AdmissionCheck` (the
  lockout, asked at HELLO and again at PROOF) and `WrongPassword` (counts a wrong proof); `CreateGuest` calls
  `SetGuestPassword`. `PasswordAttemptLimit` wrong passwords from one address within `PasswordLockoutMs` lock that
  address out for `PasswordLockoutMs`. Only `CountWrongPassword` adds to the table (`_attempts`, at most 4096
  addresses, least recently failed out); `SweepLockouts` clears quiet entries from `Poll` every 10 s.
- `NetService.HostLan` and `JoinUdp` refuse when `Dependencies.CheckBouncyCastle` failed (Steam is unaffected).
- `Session.SecurityText` gives the UI the connection's protection ("encrypted, password-verified" or "encrypted, not
  verified (no password)"; null over Steam); `NetService.FormatStatus` appends it to the window's session line.
- Everything other than HELLO, PING and PONG is ignored from a connection that has not joined.
- The guest also sends `UPDATE_SELF` (`MUpdateSelf`: character, ready), and the host sends `MODE` (`MMode`) from
  `Session.SetMode`. The host's own `Session.Leave` sends LEAVE to everyone, which closes each guest's session.
- `UdpTransport` has its own connect, ping (500 ms) and idle timeout (10 s) under the session's heartbeat.

### d) Transport layer and session lists

```mermaid
flowchart TD
    subgraph transports [Transports]
        itr["ITransport"] --> udp["UdpTransport"]
        itr --> steam["SteamTransport"]
        udp --> rel["Reliable: ordered, resent, 1100-byte fragments"]
        udp --> unrel["Unreliable: one datagram, stale dropped"]
        steam --> api["SteamApi: ISteamNetworkingMessages"]
    end
    subgraph lists [Session lists]
        scan["NetService.ScanLan"] --> disc["LanDiscovery.ReadReply"]
        slobby["SteamLobby.Poll, lobby data"] --> compat["SessionCompat.WhyNotJoinable"]
        disc --> compat
        compat --> lanl["NetService.LanHosts"]
        compat --> steaml["NetService.SteamLobbies"]
        lanl --> win["LinkWindow lists, joinable first"]
        steaml --> win
    end
    win -- "join" --> join["NetService.JoinUdp or JoinSteam"]
    join --> itr
```

- Channels (`Channels` in `Transport.cs`): `Control` 0 (reliable), `State` 1 (unreliable), `Events` 2 (reliable).
- `UdpTransport`: 8-byte header (`'M' 'N'`, version, type, connection id), datagrams of at most 1400 bytes. Connections
  use version 2: a cookie round trip and a four-message handshake (`UdpCrypto`, see
  [PROTOCOL-SECURITY.md](PROTOCOL-SECURITY.md)), then every datagram is a record sealed by the connection's
  `SecureChannel` (24 bytes of overhead; `TestDropFilter` sees the plaintext, `TestWireTap` the sealed bytes).
  Connectionless datagrams (LAN discovery) and the refusal to older builds stay version 1. The rest of this paragraph
  is inside the records:
  reliable messages up to 1 MB split into 1100-byte fragments, unreliable payloads up to `MaxUnreliablePayload`.
  Reliable channels use a 512-sequence window. An ACK (`UdpTransport.Ack`) carries the next expected sequence number,
  a 32-bit mask and, when the receiver holds more, a bitmap of up to 60 bytes for the rest of the window; builds
  without the bitmap read only the first part. Resends back off but wait at most 1 s, and reliable data that is not
  acknowledged within 15 s drops the connection.
  The host's socket also answers LAN discovery as unconnected datagrams (`UnconnectedReceived`).
- `SteamTransport`: no transport handshake; the host accepts senders that are members of its lobby (`AcceptFrom`).
- A LAN reply (`LanDiscovery.Reply`) and a Steam lobby's data (`mn_proto`, `mn_build`, `mn_mod`, set in
  `SteamLobby.Poll` after a create) carry the protocol, the game fingerprint and the build id, so
  `SessionCompat.WhyNotJoinable` can give the same reason the host's HELLO check would. The window greys sessions
  that fail it and asks before joining one anyway (`LinkWindow.ConfirmJoin`), as does the in-game Mirage Link
  (`LinkPage.ConfirmJoin`).

### e) Install and release flow

```mermaid
flowchart TD
    icmd["install.cmd"] --> argq{"no options, in an interactive console?"}
    argq -- "no" --> ips["scripts/install.ps1"]
    argq -- "yes" --> guided["guided mode: menu, game found in the Steam libraries, plan, question"]
    guided -- "Enter" --> ips
    ips --> find["find the game, check the exe build, game not running"]
    ish["scripts/install.sh, Linux and Steam Deck, experimental"] --> lfind["same checks; never builds: the ZIP's files or bin/"]
    lfind --> backup
    find --> srcq{"src folder present?"}
    srcq -- "yes" --> build["scripts/build.ps1: fetch BouncyCastle by hash, compile"]
    srcq -- "no, release ZIP" --> backup
    build --> backup["back up a config that is not MirageNet's"]
    backup --> copy["check the BouncyCastle pin, copy MirageNet.dll, BouncyCastle.Cryptography.dll and the exe.config"]
    copy --> rec["write MirageNet/install.json with SHA-256"]
    ucmd["uninstall.cmd"] --> ups["scripts/uninstall.ps1"]
    rec -. "read by" .-> ups
    ups --> rm["remove files that are MirageNet's, restore the backup"]
    ush["scripts/uninstall.sh"] --> rm
    rec -. "read by" .-> ush
    tag["push a v* tag"] --> rbuild["release.yml build job, Windows, read-only token"]
    rbuild --> vcheck["check-version: tag is v + Mod.Version, CHANGELOG.md has its section"]
    changelog["CHANGELOG.md"] -. "section becomes the notes" .-> vcheck
    vcheck --> rsteps["check-repo, build -Test"]
    rsteps --> pkg["make-package from the tested build: sorted ZIP dated from the tag commit, SHA256SUMS.txt"]
    pkg --> rafter["test-install, test-build-deps, test-release"]
    rafter --> rjob["draft-release job, runs no repository code"]
    rjob --> attest["attest the ZIP's build provenance"]
    attest --> draft["draft release: changelog section, build id and hash, generated list"]
    relcfg[".github/release.yml"] -. "categories" .-> draft
    draft --> publish["a maintainer reviews and publishes by hand"]
```

- `install.ps1` refuses an unsupported exe unless `-Force` (the mod then stays passive), and `-WhatIf` lists the
  changes without making them. The build check uses `Get-ExeBuild` and the constants in `scripts/common.ps1`.
- `uninstall.ps1` removes `MirageNet.dll` only when its SHA-256 matches `install.json` (or, without a record, when it
  is an assembly named MirageNet), `BouncyCastle.Cryptography.dll` only when its SHA-256 matches `install.json` (or,
  without a record, the pin next to a MirageNet assembly), and the config only when it names `MirageNet.Loader`. It
  keeps the `MirageNet` folder (settings, logs, research dumps) unless `-Purge`.
- Double-clicked (no options, an interactive console), `install.cmd` and `uninstall.cmd` run the guided mode: a menu
  (install, uninstall, check only), the game found through the Steam registry key and every library in
  `libraryfolders.vdf`, the `-WhatIf` plan, then a question. Enter alone installs in `install.cmd`; uninstalling needs a
  typed `y`. Any option, CI or redirected input or output means no questions.
- `scripts/install.sh` and `uninstall.sh` (experimental) do the same on Linux and the Steam Deck. They search the native
  and Flatpak Steam roots, never build, and write and read the same `install.json`, so either platform's uninstaller
  can undo the other's install.
- The release ZIP (`tools/release/make-package.ps1`) holds the DLL, the pinned `BouncyCastle.Cryptography.dll` with
  `THIRD-PARTY-NOTICES.txt`, MirageNet's `LICENSE` and `NOTICE.md` as `LICENSE.txt` and `NOTICE.txt`, the config,
  `install.cmd`, `uninstall.cmd`,
  `scripts/common.ps1`, `install.ps1`, `uninstall.ps1`, the Linux `scripts/common.sh`, `install.sh` and
  `uninstall.sh` (LF line endings), `INSTALL.txt`, `VERSION.txt` and `SHA256SUMS.txt`, sorted
  and all dated with the tag commit's time. The build job has a read-only token; only the `draft-release` job, which
  runs no repository code, can write: it attests the ZIP (`gh attestation verify` checks it) and creates a draft
  that a maintainer publishes by hand. The steps are in [RELEASING.md](RELEASING.md).

## 3. Where to change what

| Change | Where |
|---|---|
| Add a session message | A new `M...` constant in `Session`, a writer (see `SendChat`, `UpdateSelf`), and a case in `HandleAsHost` and/or `HandleAsGuest`. Bump `Session.ProtocolVersion` and say so in the pull request. Test: a loopback case in `tests/NetTests.cs` (see `SessionFlow`). |
| Add a kind of game state | A payload type byte in `NetService` (`PayloadPresence` ... `PayloadEffects`), its encoder, and the decoder in `TryDecodeSlot` or `OnStateReceived`. Keep it under `Session.MaxStatePayload`. |
| Change what LAN discovery or a Steam lobby advertises | `LanDiscovery.Reply` and `ReadReply` (append fields at the end; older scanners stop reading early), or the `Key...` constants and `SteamLobby.Poll`. The join check is `SessionCompat`; tests in `NetTests` (`DiscoveryShowsBuild`, `JoinCheckReasons`) and `SteamLobbyTests`. |
| Add a setting | A commented line in `Mod.DefaultSettings` (`Settings.Load` adds it, with its comment, to existing files), read in `Mod.ApplySettings` (`Settings.GetBool`, `GetInt`, `GetString`) with the same default, and a line in [SETTINGS.md](SETTINGS.md). To change a default, raise `Mod.SettingsVersion` and add a `DefaultChange` row to `Mod.DefaultChanges` and to the table in SETTINGS.md. A value the window changes is saved with `Mod.SaveSetting`. Tests: `tests/SettingsTests.cs`. |
| Add a per-frame game feature | A `FrameHook.Frame` subscriber added in `Mod.Start` inside the supported-build branch. Addresses go in `Addresses.cs` or `NetLib.cs` with how they were found, and patches go through `CodePatch`. |
| Add a UI control | `LinkWindow`. Send actions to the network thread with `NetService.Enqueue`; read state from `NetService.View`, `LanHosts` and `SteamLobbies`. |
| Support a new game build | The procedure is in [GAME-UPDATES.md](GAME-UPDATES.md); `tools/re/check-game.py --deep` gives the new exe's facts. `Addresses.PeTimeDateStamp`, `PeSizeOfImage`, `Signatures` and every RVA in `Addresses.cs` and `NetLib.cs`, plus the RVAs written inline in `LobbyNet.cs`, `NetPlayers.cs`, `PlayerSync.cs`, `MatchNet.cs`, `GameUi.cs`, `CharacterModels.cs`, `KeybladeModels.cs`, `ResourceRoom.cs`, `StyleSync.cs`, `EnemySync.cs`, `EffectSync.cs`, `LongFrames.cs`, `InGameLink.cs`, `GameState.cs` and `NetLib.InstallLobbyRepairs` (`git grep -n -E '0x[0-9A-Fa-f]{5,}' -- src/Game` lists them). Then `$script:SupportedTimeDateStamp`, `SupportedSizeOfImage` and `SupportedBuildText` in `scripts/common.ps1` and the `SUPPORTED_...` values in `scripts/common.sh` (`tools/test-install.ps1`, `test-install.sh` and `tools/re/test_check_game.py` check they match `Addresses.cs`), the build text in `tools/release/make-package.ps1` and `INSTALL.txt`, and the docs that name the build. |
| Add a test | A static method in a `tests/*.cs` class (each has its own `Check`), registered with `Add("description", ...)` in `NetTests.Main`, the only entry point (a filter argument runs a subset; see [TESTING.md](TESTING.md)). Code that reads network bytes also gets cases in `tests/FuzzTests.cs`. `scripts/build.ps1` compiles every file in `tests/`. Network tests run over loopback UDP. |
| Change install or uninstall | `scripts/install.ps1`, `uninstall.ps1`, helpers in `common.ps1`; cover it in `tools/test-install.ps1`. Make the same change in `scripts/install.sh`, `uninstall.sh` and `common.sh` and cover it in `tools/test-install.sh`; keep `install.json` readable by both. |
| Update BouncyCastle | The three constants in `src/Core/Dependencies.cs` (package version, package SHA-256, DLL SHA-256; check the package against nuget.org's signed hash), `$script:BouncyCastleSha256` in `scripts/common.ps1` and `BOUNCYCASTLE_SHA256` in `scripts/common.sh` (`tools/test-install.ps1` and `test-install.sh` check they match), the assembly version in `Dependencies.BouncyCastleAssembly` if it changed, the copyright year in `NOTICE.md` and `tools/release/THIRD-PARTY-NOTICES.txt`, and a CHANGELOG line (the build id changes). |
| Change the release | `tools/release/make-package.ps1`, `check-version.ps1`, `INSTALL.txt`, `.github/workflows/release.yml` and `.github/release.yml`; cover it in `tools/test-release.ps1`, and update [RELEASING.md](RELEASING.md). |
| Make a release | A `CHANGELOG.md` line under `[Unreleased]` with each change players notice; to release, follow [RELEASING.md](RELEASING.md). |
| Add a message players see | The message, then its cause and fix in [TROUBLESHOOTING.md](TROUBLESHOOTING.md); if it changes what is sent, stored or logged, [PRIVACY.md](PRIVACY.md) too. |

## 4. Data and privacy boundaries

Players paste logs into public issues, so the code keeps personal data out of them:

- `Log.Redact` masks public IPv4 addresses in every log line; loopback and private LAN ranges are kept.
- Text that names players goes to the window but not the log: `Session.Notify` and `NetService.Ui(line, logLine)`
  log a second, name-free version. Steam IDs and Steam names are not logged (`SteamApi.TryInit`).
- `WordFilter.Clean` masks other players' names, chat lines, session and lobby names (LAN and Steam lists) as `***`
  when they contain a listed word or a link, controlled by `[General] FilterText`. A host with the filter on also
  masks guest names once before they go into the roster. Your own text is never changed on your screen.
- Research mode writes memory dumps of game objects to `MirageNet\research`; it is off by default (settings version 2
  moved untouched old files to off) and its dumps are never shared ([TESTING.md](TESTING.md), research mode).
- `tools/check-repo.ps1` (also in CI) refuses game files, binaries and personal strings in the repository.

What this means for players (what is sent to whom, what is stored and logged) is in [PRIVACY.md](PRIVACY.md). The
rules themselves are in [CONTRIBUTING.md](../CONTRIBUTING.md) (Rule 1 and Rule 2) and
[SECURITY.md](../SECURITY.md); the filter's scope is in `src/Net/WordFilter.cs`.
