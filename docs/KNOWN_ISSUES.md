# Known issues and limits

MirageNet is in early development (0.1.0). This page lists what doesn't work yet and the limits that are there by
design, so you don't need to report them. What is planned, and in which order, is in [ROADMAP.md](ROADMAP.md).

If you find something that isn't here, please use the issue forms: a
[Bug report](https://github.com/goldwalkerrr-khf/MirageNet/issues/new?template=bug_report.yml), a
[Test result](https://github.com/goldwalkerrr-khf/MirageNet/issues/new?template=test_result.yml) for a test session
(good or bad), or a [Feature request](https://github.com/goldwalkerrr-khf/MirageNet/issues/new?template=feature_request.yml).
Security problems go through [SECURITY.md](../SECURITY.md) instead. [TROUBLESHOOTING.md](TROUBLESHOOTING.md) explains
the messages MirageNet shows.

## Multiplayer gameplay isn't there yet

* **Matches run, but only between two copies on one PC so far.** Two players have played whole matches together,
  Ventus with Ventus, Aqua and Terra: shared enemies, both HP rings right, Trinity Limits joined on both sides, helping
  each other up, Command Styles, leaving and rejoining, the effects of Rhythm Mixer's finisher, and matching results
  (tenth and eleventh test, 2026-12-25). Not yet tested in the game: three players, two PCs, and the effects of other
  finishers, D-Links and Shotlocks. Prizes drop separately for each player
  ([TESTING.md](TESTING.md#experimental-an-arena-match-together)).
* **Voices of the others' Shotlocks and D-Links** are not heard: like the effects before, they exist only in the game of
  whoever does the move.
* **Rejoining a match has limits:** the same character as at the start and no command that wasn't in your deck then (the
  others' games loaded exactly those); not in the thirteenth battle, which changes rooms between its rounds; and with
  three players, not while someone plays who came back when you were already gone. When the match's creator leaves or
  loses the connection, the match ends for everyone: their game runs the enemies.
* **The menu stops a player's own game, also in a match.** While the recruiter has it open, the enemies stand still for
  everyone, because the recruiter's game runs them.
* **The in-game Mirage Link opens from the arena terminal or with F9.** Holding Select (Back) works only where the
  game maps that button; through Steam Input (PS5 controllers) it may not.
* **Command Board** has been played by two, a whole game on the board for two, started from Mirage Link. Not yet tried: three
  players, and starting it at the terminal's own *Command Board* page. When one player drops out, the board ends for
  everyone, as on PSP.
* **Rumble Racing** has been played by two, one whole race. Not yet tried: more players, and quitting in the middle. As on PSP, a
  race ends 20 seconds after the first racer is in (40 on the Castle Circuit): whoever is still driving then has no time in
  the results ([TESTING.md](TESTING.md#experimental-rumble-racing-together)).
* **Versus** has been played by two, one whole match with their own decks. Not yet tried: three players or more, teams, match after match,
  **preset decks** (with them up to six players), and since then the command prizes everyone shares and the crates that come back.
  Six players at once have only been simulated (`tests/VersusTests.cs`, `PrizeTests.cs`). Nobody can come back into a versus match, and it ends for everyone when its creator leaves. As on PSP, the clock shows only in the last
  minute, and the shots of some moves (a Shotlock's, for one) hurt without giving points. Some of its pictures are not in the PC's files: the headings of the
  results, the places after the first, the icons of the deck types, and a title of its own (the preparation screen says *Arena Mode*)
  ([TESTING.md](TESTING.md#experimental-versus)).
* **The online Mirage Arena lobby is experimental.** Two copies of the game on one PC see each other move around the
  lobby (2026-12-21), and the lobby comes back online after a transporter. It hasn't been tested between two PCs or
  over Steam yet. For a match on your own, untick the lobby boxes first
  ([TESTING.md](TESTING.md#experimental-online-mirage-arena-lobby)).
* **No PSP Mirage Arena content.** The PSP's match tuning, Taunt, Group Esuna and MVP ranking need data from a dump of
  your own PSP copy and are not started (Phase 6).
* **Hosting and joining haven't been tested between two PCs** (Phase 2).
* **Steam play needs a test with two Steam accounts.** Steam lobbies and Steam networking are unit-tested, not yet
  tested between two players.
* **The session does not reconnect by itself.** After a dropped connection join it again; a running arena match then
  offers to take you back. Desync detection, latency tuning, a host leaving mid-match and NAT edge cases on direct IP are
  later work (Phase 7).

## Game build

* **Only one game build is supported:** the Steam release of July 2024 (Steam buildid 15194255, Birth by Sleep exe
  `0x669E3897`). Other stores' releases, such as the Epic Games Store version, aren't supported.
* **A game update stops MirageNet** until a MirageNet release with addresses for the new build is out. MirageNet then
  logs "Unsupported build" and stays out of the game. [GAME-UPDATES.md](GAME-UPDATES.md) explains what happens, how to
  check your build and how to report a new one.

## Linux and Steam Deck

* **Unproven.** Nobody has confirmed yet that MirageNet works under Proton. The bash install scripts are tested
  against fake game folders only ([INSTALL.md](INSTALL.md#linux-and-steam-deck-experimental)). Reports are welcome,
  good or bad, with the "Test result" form.
* The Linux scripts never build: use a release ZIP, or a DLL built on Windows.

## Networking limits

* **Session size:** 2 to 6 players (`[Network] MaxPlayers`, or *Room for ... players* where you host in the game; default 6). The host
  relays everything, so its upload matters most: with six players about 0.6 MB/s in a match.
* **UDP connection limit (LAN and direct IP):** the host accepts as many connections as it has guest slots, plus four,
  counting connections that finished the encrypted handshake (joined, joining or just refused by the session).
  Unfinished handshakes don't count, and a sender has to prove it receives at its address (a cookie round trip)
  before the host does any work for it. The host starts at most 8 handshakes a second (one address: 0.5 a second
  after 4 at once), in fair turns: an address that hasn't had a turn in the last minute goes first, so flooding from
  a few addresses doesn't keep a new guest out. Someone with a few hundred real addresses can still delay or block
  joins; a guest keeps trying for 15 seconds and then says "the host is busy or not answering"
  ([PROTOCOL-SECURITY.md](PROTOCOL-SECURITY.md#10-open-risks-and-questions-for-review)).
* **Timeouts:** a UDP connection that is silent for 10 seconds, a Steam peer silent for 20 seconds, or a session peer
  that misses heartbeats for 12 seconds is dropped. A connection that hasn't finished joining in 10 seconds is dropped
  by the host, and a guest gives up joining after 20 seconds.
* **Wrong passwords:** five wrong passwords within a minute lock the sender's IP address out for a minute (a damaged
  password proof counts too). Players sharing one router or public IP address share that count. Someone on the network
  path who changes join attempts can also cause wrong-password counts
  ([PROTOCOL-SECURITY.md](PROTOCOL-SECURITY.md#10-open-risks-and-questions-for-review)).
* **LAN and direct-IP sessions without a password are encrypted but not verified:** nothing proves who is on the
  other end, so someone on the network path could sit in the middle and read or change the traffic. The Mirage Link
  window shows "encrypted, not verified (no password)". Set `[Network] Password` to get "encrypted,
  password-verified" ([PRIVACY.md](PRIVACY.md#your-ip-address)).
* **The password is stored in plain text** in `MirageNet.ini`. The encryption protects it on the network only.
* **LAN and direct IP show IP addresses:** the host and guests see each other's IP addresses. Steam play doesn't.
* **Mixed versions:** a build with encryption and an older one can't play together. An older guest joining a new
  host is told "different MirageNet build"; a new guest joining an older host only gets "the host is busy or not
  answering".
* **IPv4 only**, and internet play over direct IP needs the host to forward its UDP port (default 47821). Steam
  hosting needs no forwarding.
* **LAN scans** reach only the local network segment, and only hosts using the same `LanPort` as you. A scan
  lists at most 64 sessions (the first that answer).
* **The public Steam lobby list** shows at most 50 lobbies.
* **The test copy** (`launch-instance2.cmd`) has no Steam features; connect the two copies over LAN.

## Other limits

* **Research mode** is for reverse engineering only. It writes up to 400 memory dumps of game objects to
  `MirageNet\research` and logs much more. It is off by default; leave it off unless you are helping with reverse
  engineering, and never share the dumps ([PRIVACY.md](PRIVACY.md#research-mode)).
* **The DLL is not bit-for-bit reproducible.** Windows' built-in C# compiler writes a new module ID and timestamp into
  every build, so two builds of the same sources differ, and so do their ZIP hashes. What multiplayer compares is the
  build id, a hash of the sources, which is the same for everyone building the same tag
  ([RELEASING.md](RELEASING.md#reproducibility)).
* **The word filter** is an English list that matches only the letters A to Z, and it replaces the whole text with
  `***`, so it can hide harmless text and miss words in other scripts. `[General] FilterText=false` turns it off
  ([PRIVACY.md](PRIVACY.md#the-word-filter)).
* **Settings take effect at the next game start**, except the name and character set in the Mirage Link window,
  which change while the game runs (a new name is used from your next join). There is no password field in the window:
  set `[Network] Password` in `MirageNet.ini`.
* **Logs stop at 64 MB per run.**
