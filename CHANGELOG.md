# Changelog

All notable changes to MirageNet are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/),
and versions follow [Semantic Versioning](https://semver.org/). This file is the single source of release notes:
each GitHub release starts with its version's section (see [docs/RELEASING.md](docs/RELEASING.md)).

Players can only play together on the same MirageNet build; a change listed under "Protocol" means every player
must update.

## [Unreleased]

### Added

- **Rejoin a running arena match.** A player who drops out (lost connection, hang, crash, or *Leave the match*) can go
  back while the match runs: the game asks right after you are thrown out, and the lobby's centre circle, the arena
  terminal and Mirage Link offer it too. Your game starts the match again, skips to the round the others are in and joins
  them there; they don't stop for you. It needs the same character and no new commands in your deck, and the match's
  creator must still be in it. The one battle that changes rooms has no way back.
- A player whose game hangs for a moment keeps their place for 30 seconds (it was the PSP's 10, meant for a lost ad-hoc
  connection). After a longer hang the game catches up with the others by itself, without going through the lobby.
- *Leave the match* in Mirage Link, in the game (F9, or a held Select) and in the window.
- **Command Board together**: in the online lobby choose *Command Board* at the arena terminal as always, or in Mirage
  Link under *Play together* (arena terminal or F9), with a length and one of the seven boards; the others join at their
  centre circle or terminal as for an arena match, and the circle asks you when to start. Computer players take the free
  places. The game's own online mode for the board was still in the PC version; MirageNet opens it and carries what it
  sends. Played between two copies of the game: a whole game with the same board and results in both. The log says at
  the end whether every game had the same board all along. (The terminal's own page is new here and not yet tried
  together.)
- **Rumble Racing together**: *Rumble Racing* at the arena terminal, or in Mirage Link under *Play together*: four courses, one
  to nine laps, two to six racers. Up to six players; the computer drives the rest. Whoever quits is taken out of the race
  and the others race on. Played between two copies of the game: a whole race, with the same results in both.
- **Versus**: in Mirage Link under *Play together*, for two or three players with their own command decks, everyone for themselves
  or in teams, 1 to 15 minutes. The game's own preparation screen (team, stage, ready), points, results and next match, which
  the PC version has but offers no way to. Opponents can be locked on to and hit again; the port had taken that out of the
  player sync. Played between two copies of the game: a whole five-minute match, with the same points in both.
- **Versus for up to six players, with the game's preset decks** *(built, not yet played)*: *Decks: Preset Deck* on Mirage Link's versus page.
  Everyone picks a deck on the preparation screen (Attacks, Magic, Support, Balanced or Random) and starts with three commands;
  whoever is knocked down loses one, whoever is knocked out all of them, and anybody can pick them up. The crates on the stages hold more,
  among them five commands that exist only here, such as Deck Scramble and Vanish. Your own deck comes back when the match is over.
- **Versus: everyone sees the same commands on the ground**, and each goes to one player, also those your own deck loses in a knock-out.
- **Crates, balls and shocking floors are the same for everyone** in arena and versus matches, as on PSP. A broken crate comes back; it used to be gone
  for good. *(Not yet seen in the game.)*
- *Room for ... players* under *Host a session* in the game's Mirage Link: how many can be in the next session, 2 to 6.
- **The players' own names** instead of the characters': over an opponent's health bar, on the versus screens and results, over
  the racers and in a race's results, and on the board. The PC version calls everyone Ventus, Terra or Aqua there.
- Versus: the preparation screen says who is ready. The PSP's mark for it is not in the PC's files.
- **Everyone sees the whole finisher.** The discs, the ring and the last disc of Rhythm Mixer's finisher, the glow and the
  release of Shotlocks, and most of what D-Link finishers show existed only in the game of the player doing the move, on
  the PSP as well. The others' games show them too now, and a player who vanishes for a move vanishes for everyone.
  `[Arena] ShowMoveEffects` turns it off.
- `launch-instance3.cmd` starts a third copy of the game for tests with three players on one PC.
- `share.cmd` makes a ZIP of your MirageNet for another PC or another player: extract it there, double-click `install.cmd`
  and press Enter twice.

- Mirage Link inside the game: press F9 or hold Select (Back) wherever you have control, and one of the game's own
  windows offers everything the Mirage Link window does: host on Steam (friends or public) or on the LAN/internet,
  join a Steam lobby, a LAN session or an address, invite Steam friends, the players with ping and location, chat
  (quick lines with the pad, any text with the keyboard), your name, character and ready, joining another player's
  arena match, leaving, and the testing switches. It uses the game's buttons, including your own key bindings.
  `[UI] InGameLink` turns it off. The Mirage Link window follows the character and ready chosen in the game.
- Group commands (Unison Rush, Voltage Stack, Trinity Limit) reach the other players: their games show the whole
  command and offer to join it, as on PSP. The PC still had all of it; what was missing is the data one game needs
  to know about the other's.
- Helping up an ally with no health left works between players, as on PSP: the game's own banner says an ally is down,
  and every press counts exactly once.
- In the online lobby the other players hold their own keyblades instead of yours; the game loads them on demand.
- `[Network] SendRate` (60): how many times a second your player goes out to the others.

- Arena matches together (experimental: the start runs with two players, the match itself is not yet confirmed
  in-game): while the Mirage Arena lobby is online, a match created at the lobby terminal can be joined by the others
  **in the game**: their centre circle lights up, the game's info banner says who is recruiting, and the circle's
  command (or the terminal) asks *Join ...'s arena match?* in the game's own message box. Everyone who joined starts
  the match together when the recruiter confirms; with nobody joined, or for other match types, it starts solo as
  before. See [docs/TESTING.md](docs/TESTING.md).
- MirageNet's notices in the game's own windows (info banner and message box), for recruiting and joining.
- Joining at the lobby terminal: while someone recruits, the terminal first asks whether to join (*No* opens it as
  usual), like the PSP terminal's join choice.
- `[Arena] AutoOnline` (on by default): while you are connected to other players, the Mirage Arena lobby goes online
  by itself when you enter it.
- In network matches the prize manager's network sync is skipped: the PC port left it reading from address 0, which
  would crash the game on the first match frame.
- Shared enemies in arena matches: the recruiter's game now hosts the match, as on PSP. The game's own enemy sync
  (still in the PC game) then makes everyone else's enemies follow the host's, instead of each player fighting their
  own. The script command `IsNowGameMaster`, which the PC answered with "yes" everywhere, answers "yes" only for the
  host during a network match; single player is unchanged.
- Different characters together: in the lobby MirageNet loads the model of another player's character (Ventus,
  Aqua or Terra) when they arrive, with the game's own loader (`[Arena] LoadOtherCharacters`). The arena loads every
  player's character by itself.
- One third-party library, shipped unmodified next to `MirageNet.dll`: BouncyCastle.Cryptography 2.7.0 (MIT), for
  the encryption of LAN and direct-IP connections. It is never committed: `build.cmd` downloads the NuGet
  package into `deps\`, checks the package's and the DLL's SHA-256 against pins in `src/Core/Dependencies.cs`, and
  stops with a named error on a failed download or any mismatch. A package placed in `deps\` by hand allows offline
  builds. The pins are part of the build id.
- The installers copy `BouncyCastle.Cryptography.dll` after checking its pinned SHA-256, record its hash in
  `install.json`, and the uninstallers remove it only when it matches (without a record: only the pinned file, and
  only when a MirageNet assembly is next to it; otherwise it is kept and listed under Kept). A
  `BouncyCastle.Cryptography.dll` already in a game folder without MirageNet (no `MirageNet.dll`, no install record)
  belongs to someone else: a different file stops the install before any change, and the pinned file is kept,
  recorded as there before MirageNet (also across reinstalls), and left by uninstall. It is MirageNet's own, and is
  replaced (so a release with a new pin updates it), only if the install record lists it with the same SHA-256, or
  if MirageNet is there (also a hand install) and the file is one of the BouncyCastle DLLs MirageNet releases have
  shipped (a list in the scripts); any other file stops the install with nothing changed. The release ZIP
  carries it with `THIRD-PARTY-NOTICES.txt`; a manual install now copies three files.
- At start, MirageNet checks that BouncyCastle loaded and is the pinned file; if not, it says so, and LAN and
  direct-IP hosting and joining are refused while Steam play still works.
- The Mirage Link window's session line shows how a LAN or direct-IP session is protected: "encrypted,
  password-verified" or "encrypted, not verified (no password)".

### Changed

- A session has room for six players now instead of three (`[Network] MaxPlayers`; a file that never changed the setting moves to the
  new default). Races and versus with preset decks take six; arena matches, Command Board and versus with own decks three, as on PSP.
- The Mirage Link window no longer opens with the game: everything it offers is in the game now. **Ctrl+F12** still opens
  it (`[UI] ShowWindow`; a file that never changed the setting moves to the new default).
- Installing takes two presses of Enter: Enter in the menu installs, and Enter at the question means yes. Uninstalling
  still needs a typed `y`.
- A LAN scan lists a session once, however many network adapters its host has.
- Arena matches: the figure of a player who has dropped out disappears after 10 seconds, with their HP ring, as on PSP.
  One who *leaves* is gone after one second, and the game's banner says who left or lost the connection.
- The log records the round and its step, every frame that takes half a second or more and where the game was then, and
  the frame rate of each match, also apart for the time the game was behind another window.
- Your player goes out to the others once per frame (it was every other frame) and without waiting for the network
  thread's next turn, as on PSP. That doubles the bandwidth of a match: for each other player about 30 KB/s from the
  recruiter (up to 45 with 12 enemies) and 20 KB/s from the others.
- `[Arena] KeepStyleResources` (on) replaces the experimental `SeparateStyleResources`: a player's Command Style change
  leaves the files of the others' styles loaded.
- Mirage Link: the layout sizes itself, follows Windows display scaling and uses a larger font, so nothing is cut
  off; a *Mirage Arena* box says in plain words what the lobby and a match are doing; the test switches moved to a
  *Testing* row (*Go online without a session*, ghost test, PSP movement sync). Session lists no longer overlap their
  rows.
- The release ZIP also carries MirageNet's licence and the notices of the code it adapts, as `LICENSE.txt` and
  `NOTICE.txt` (listed in `SHA256SUMS.txt`); `THIRD-PARTY-NOTICES.txt` and `INSTALL.txt` point to them. The ZIP's
  text files are written as UTF-8 (unchanged bytes for ASCII text).
- The release workflow packs the ZIP right after the test-suite, so the ZIP holds the DLL the tests ran against; the
  install test, which builds again, now runs after it.

### Fixed

- Versus: the opponent's health bar follows their health. It stayed as it was when you locked on to them, full even while they
  were down.
- Versus: no more untranslated "X" in front of the names on the results and in the list of the next match, and the Olympus
  Coliseum has its own picture on the preparation screen instead of Castle of Dreams'. Whoever closes the results first reads
  that the others are not through yet.
- The second copy of the game (`launch-instance2.cmd`) takes over the settings of the normal game when those are newer. It kept
  the ones of its first start, and with VSync off it ran at 52 frames a second where the first copy had 60.
- After a player left a match, whoever stayed stood at the end of the round for up to 13 seconds before the next one came.
- The player list showed the character last chosen in Mirage Link, not the one you play. The game's own answer counts
  now, and there is nothing left to choose once it is known.
- **A short hitch could freeze the game for half a minute** and cost the player their place in the match (a fault of the
  previous change to how other players move). In a long frame the other player's body was thrown beyond its target, five
  times further with every frame, until the game spent seconds testing the way it had "moved" for collisions.
- The release ZIP's `SHA256SUMS.txt` works with `sha256sum -c` on Linux (it had Windows line endings).
- A second copy of the game behind other windows no longer runs slower: Windows 11 cut the timer the game paces its
  frames with.
- Arena matches: enemies keep the same number in every game even if one game missed or repeated a wave, so they no longer
  mix up; an enemy that only one game still had no longer holds up its round.
- Arena matches: the ally health rings show the other players' real health (they were always full).
- Arena matches: attacks look right on the other screens. Every combo swing was played with the data of the first entry
  of the game's attack table, and spells, projectiles and thrown keyblades did not appear at all.
- Other players no longer trail behind and jump: MirageNet sent too rarely for the game's movement smoothing, which
  built up a delay of up to eight frames and then skipped ahead.
- Arena matches: one player's Command Style change no longer ends the effects of the other player's style or unloads
  the files it is using, which could also hold up the change itself.
- In the online lobby, changing your keyblade while another player holds the same one no longer leaves you
  empty-handed.
- Loading a character the lobby does not have could have crashed the game (a full memory pool). MirageNet now sets aside
  memory of its own in the Mirage Arena for the other players' characters, keyblades and styles.
- Commands, attacks and group commands outside the game's tables are dropped when they arrive from another player.
- Arena matches: the other players' bodies are drawn. Each player now sends their character colour in matches too, as
  the PSP did; without it the body was drawn fully transparent, with only the keyblade showing.
- Arena matches: a joined player's results screen shows the battle's real bonus challenge and medals. Joiners never
  learned which battle's challenge applied, so the screen read random memory (huge multipliers, 9999 medals).
- At the arena terminal, choosing *Mirage Link* no longer opens the arena terminal as well: the press that answers a
  question, or is meant for Mirage Link's window, is no longer taken as another use of the terminal or circle.
- A match whose battle number is outside the arena's 16 is refused when it arrives from another player.
- The in-game Mirage Link's text stays within the game's 0x200-byte text buffers: the window takes at most 0x1F0
  bytes, and each line is cut on its game text, so lobby, session and host names whose characters grow there (an
  ellipsis becomes three dots) no longer make a line wider than 44 characters.
- The in-game Mirage Link asks before joining a Steam lobby or LAN session marked *can't join*, as the Mirage Link
  window does: the reason, then *Try anyway?* with No selected.
- The in-game Mirage Link's window closes by itself when an arena match starts while it is open, so it no longer
  keeps the player stopped over the arena's load.
- A join from the in-game Mirage Link saves its address (`[Network] LastAddress`) only when it is an IPv4 address with
  a port from 1 to 65535, so a LAN reply naming port 0 no longer replaces the last good address.
- The in-game Mirage Link's list position (such as *(2/8)*) stays visible behind a long chat or status line: the
  line is cut before the position is added.
- The other players are visible in the lobby again (only their keyblades showed after the previous change), and in
  matches a remote player's body is kept opaque; the log now records how both players are drawn.
- Arena matches: the invited player's game crashed two seconds after the host's first Command Style change, while
  loading the host's style into a per-player resource group the PC never set up. Everyone shares the game's group
  again.
- The in-game Mirage Link opens from the arena terminal (Terminal or Mirage Link), so any controller reaches it;
  its window shows six lines, and dashes and quotes in status texts no longer show as "?".
- Arena matches: the enemies are shared again. The PC's enemy manager never gave enemies a network handle (the PSP
  did), so the host's enemies sent nothing and every game ran its own. Every game now numbers the match's enemies the
  PSP way; the host's enemies send their records and the others' copies follow them, and damage from any player
  counts.
- Arena matches: the first Command Style change froze both games. MirageNet's state writer never sent back the
  confirmations of the other players' style changes, so the change waited forever with the world stopped. They are
  sent now, and a change goes on after `[Arena] StyleWaitMs` (1.5 s) should a confirmation still be missing.
- The info banner's texts are one line: the banner is a scrolling one-line ticker, and the second line of the
  join and recruitment notices was cut off.

- The way to join a match could never be used: it waited for the lobby's menu to be idle at 0, but the online lobby
  idles at 6.
- Joining at the centre circle failed for a player who went online without using the lobby's arrival pad: the
  lobby had never looked up its hub (circle, terminal, transporter). MirageNet now does that when the lobby goes
  online, and lights the circle with the reaction range the game uses.
- A joined player was left out of the match unless they stood in the centre circle when the recruiter started (the
  match then started solo). Everyone who joined now goes along; their game steps them into the circle.
- Match data the arena needs was missing: like the PSP library, a joiner's own buffer now carries the host's block
  (phase, timer, settings), and channel A starts empty when the match mode begins. Without it the setup step would
  stall and the players would not appear to each other.
- The other player's name in a match no longer falls back to a placeholder (the buffer's name flag is set).
- Two-player matches could not load into the arena: both games showed the arena's sky, but no player, HUD or
  match ever appeared. The PC port builds the arena room's match object only when the network is off (it kept only
  the solo arena), and in a match only that object spawns the players. MirageNet restores the PSP's rule: with the
  network on, the match object is built too.
- No prizes (HP orbs, munny, command prizes) would have dropped in a network match: online the game queues them for
  a network sync the PC port broke (MirageNet skips it). Each player's game now creates its own prizes, as in single
  player.
- A host's packets were refused once its arena stopped with a message (phase 7), so the partner only noticed after a
  timeout; phase 7 is now accepted.
- Both players ended up in separate arena matches: when the game loaded the arena map, its match object was briefly
  gone (the arena room builds a new one) and MirageNet took that for the end of the match. It stopped the connection
  on both sides, and each game ran a match of its own. The match now runs through the map change and ends when the
  game is back in the lobby (or has left the Mirage Arena).
- A joined player could not use any button or the controller again, in the match and back in the lobby: stepping
  into the centre circle sets the game's input lock, which only the recruiter's start question releases. MirageNet
  now releases it for joiners. It also releases this lock in the Mirage Arena whenever nothing else would.
- A player who left a match kept appearing present to the others: an empty buffer is no longer taken as match data.
- After a match, nothing of it is left behind: the player numbers, the host flag and the player's number in the match
  info are reset, so a later solo match starts clean.
- The game's info banner shows at most one notice of each kind about the same player every 3 seconds (recruiting,
  joining, stepping into or out of the circle, leaving); a notice the game could not show is tried again rather than
  counted. A new recruitment from a player whose last one ended under 2 seconds earlier is taken at its next repeat,
  so the circle light and the banner change at a steady pace.
- A joined player no longer waits without end when the recruiter's start never arrives: after 30 seconds without
  any message from the recruiter (which repeats its recruitment every 3 seconds) the joiner leaves the match and
  says why.
- A settings change is no longer lost when the settings file can't be written at that moment (for example, another
  program has it open). The change is kept, MirageNet tries again a moment later up to three times after each change,
  and once more when the game exits.
- A match member whose packets stopped for more than 5 seconds lost its net slot for the rest of the match, so its
  buffers (and the host's block, for the match's host) never reached the arena again. Members now keep their slots
  until the match ends; the arena's own packet clocks decide when a member has left. In the lobby, players who stop
  sending are still released.
- The 5-second age of other players' buffers is measured on a monotonic clock, so a change of the system time no
  longer ages them.
- Test instance: the copy of the player's saves goes into a `<folder>.partial` folder and is renamed into place once
  every file is copied, so a copy that stopped part-way is no longer used as the sandbox. The next start copies over
  that partial folder again.
- `tools/check-repo.ps1` now checks files with non-ASCII characters or quotes in their names; before, git listed
  such names quoted and the check skipped them. A listed file that can't be opened is reported as a problem.
- Reinstalling after the `MirageNet` folder was deleted now records the earlier config backup again, so uninstall
  still puts the original config back. When the install record doesn't name a config backup that is on disk,
  uninstall lists it under Kept (the newest one with the hint to run `-RestoreBackup`) and no longer says the folder
  is as it was before.
- `uninstall -Purge` in Windows PowerShell 5.1 removes a junction or symbolic link (the `MirageNet` folder itself or
  anything inside it) as a link only, and leaves the folder it points to as it is. The Linux uninstaller already
  worked this way.
- LAN and direct IP: when the host's refusal of a password proof is lost on the way (wrong password, lockout, a
  failed handshake, host full), the guest's next resend of its proof gets the same refusal again. The guest shows the
  real reason within about a second instead of "the host is busy or not answering" after 15 s.
- Steam hosting: a lobby member who leaves and joins the lobby again is accepted and contacted again, also with
  `SteamCallbacks=false`.
- LAN scan: the list holds at most 64 sessions (the first that answer), and duplicates are found with one lookup
  each; when the list is full, the scan's finish line says so.
- Direct IP: a port outside 1-65535 is refused with a message, in the Mirage Link window and in the join itself,
  before anything changes: the current session is kept, and no new one is left waiting in Connecting.

### Protocol

- LAN and direct IP use UDP protocol version 2, and the session protocol is 4: every player must update. An older
  build that tries to join a new host is refused with "different MirageNet build"; a new build that tries to join an
  old host gets "the host is busy or not answering". LAN discovery still lists sessions of either version (greyed
  out).
- The session HELLO no longer carries the password; the transport handshake proves it before the session starts.
- The handshake starts with a stateless cookie round trip (HELLO, COOKIE, HELLO with the cookie).
- New reliable session events for arena matches (recruit, join, accept, deny, ready, leave, start, cancel; and for
  rejoining: running, return, return-go, seat). Every player must update; different builds are refused at the handshake
  anyway.
- Match buffers carry the low byte of the sender's enemy clock in `+0x06`, which the game leaves 0, and enemy handles are
  made from the round and the place in its layout.
- LAN discovery replies end with a random number per hosted session.

### Security

- Every LAN and direct-IP connection is encrypted and integrity-protected (AES-256-GCM records with replay
  protection). With a session password, guest and host prove the password to each other with SRP-6a: the password
  never goes on the wire and can't be tested offline from recorded traffic, and a wrong password is refused at
  once. Without a password, an ephemeral X25519 exchange encrypts the traffic but can't tell who is on the other
  end, so someone on the network path could sit in the middle; such sessions are shown as "not verified". There is
  no unencrypted mode. Design, threat model and open risks: [docs/PROTOCOL-SECURITY.md](docs/PROTOCOL-SECURITY.md).
- A guest with a password refuses a host that has none. Wrong passwords still lock an address out: exactly five
  checked per minute, now counted by the handshake, also for handshakes opened before the lock started. The lockout
  table only grows on wrong passwords and is bounded.
- Spoofed packets get no further than a small stateless reply: the host does no handshake work, keeps no state and
  takes no connection slot until the sender returns a cookie that proves it receives at its address. Unfinished
  handshakes don't count toward the connection limit. Connection ids and nonces come from the OS random generator.
  A first datagram must be padded to 320 bytes, every handshake reply is smaller than what it answers, and the two
  larger replies (to older builds, and to LAN discovery) each have a budget of 20 a second, and per source address
  2 a second for refusals and 4 a second (8 at once, two LAN scans) for discovery, taken only by a valid request, so
  the host can't be used to amplify traffic and junk can't silence it.
- Handshake work is limited to 8 new handshakes a second, 0.5 a second per address (burst 4), served in fair turns:
  an address that hasn't had a turn in the last minute goes first, so a flood from a few addresses can't keep a new
  guest out. A guest keeps trying for 15 s and then says "the host is busy or not answering". In a password session
  a malformed proof counts toward the lockout like a wrong one. SRP's private values are 256 bits (RFC 5054's
  minimum), which makes a password handshake about five times cheaper for the host.
- When a connection ends, its keys are zeroed and dropped (best effort: the library keeps its own copy until the
  garbage collector reclaims it).
- A slow join no longer fails with "wrong session password" when the host's cookie key changes during it: the
  cookie is left out of the handshake transcript.
- Long sessions never have to reconnect: each direction moves to a new key every 2^24 records. Reasons received from
  the network are cut to 100 characters without control characters.
- Three independent reviews of the protocol found the design sound and reported availability, packaging and test
  issues, all fixed with regression tests; the list is in
  [docs/PROTOCOL-SECURITY.md](docs/PROTOCOL-SECURITY.md#11-review-findings-and-fixes).
- `MirageNet.ini` still stores the password in plain text.
- Arena match settings are checked against the values a recruiter can send (an arena match for 2 or 3 players)
  before they reach game memory; a joiner starts only with the settings it was accepted with.
- Arena match buffers are taken only with 0 to 12 enemy records, and the host's buffer only with an arena phase of
  0 to 7 (7: the arena stopped with a message), before they reach game memory.
- Only readable arena match messages from session slots are queued, none longer than the longest one (17 bytes),
  and at most 16 per player at a time, so each player keeps room in the queue.
- A guest passes session events and state on only once it has joined, and only from session slots.
- Text in the game's windows and banners carries no `%` (shown as `?`).
- A repeated proof of a refused attempt is answered from a table of recent refusals: address, port, nonce and
  connection id must all match; at most 128 entries, each kept 5 s, twice the most refusals the handshake limits
  allow in that time. The refusal sent again is smaller than the proof, goes only to that attempt's address and port,
  shares the refusal budget and is not checked or counted again. Guests already handle a refusal at that step, so
  this needs no update on their side.
- The key and IV arrays a handshake derives are zeroed once the channel has its own copies (both sides), on the host
  when a proof is wrong, and on the guest when its attempt ends without a connection (refused, timed out, a wrong
  host proof). Best effort, as for closed connections.

## [0.1.0]

The first release. MirageNet is in early development: the online Mirage Arena lobby starts and shows remote players,
but matches (co-op Arena, Versus, Command Board, Rumble Racing) don't work yet. It supports only the Steam release
of KINGDOM HEARTS HD 1.5+2.5 ReMIX of July 2024 (Birth by Sleep exe build `0x669E3897`).

### Protocol

- Protocol 3: the handshake carries a hash of the source code, and the host refuses peers running a different
  MirageNet build (#1).
- UDP ACKs can add a bitmap (up to 60 bytes) of everything the receiver holds in the 512-sequence window, so
  scattered losses resend only the lost segments. It works both ways with builds without the bitmap, which read only
  the first part, so the protocol number stays 3; different builds are still refused at the handshake by build id.

### Security

- Steam IDs, names and chat are kept out of the log files, so logs can be shared (#3).
- Received buffers are checked before they reach game memory: out-of-range player numbers, targets or class codes
  are dropped, and nicknames are always terminated (#7).
- LAN and direct IP: rejected guests are dropped, five wrong passwords a minute lock an address out, and the number
  of connections is capped (#8).
- A guest closes the session when the host sends an out-of-range slot (#14).

### Added

- Loads into the game through an `.exe.config` next to the Birth by Sleep exe, without changing any game file. It
  checks the exact game build and stays passive on any other build.
- A per-frame hook on the game thread and a live game-state reader.
- Networking over LAN, direct IP (UDP, reliable and unreliable) and Steam (lobbies with relayed peer-to-peer
  connections), with LAN discovery.
- Sessions of up to 6 players: roster, chat, heartbeats, and version and build checks.
- The Mirage Link window (Ctrl+F12), and a sandboxed second copy of the game for two-player tests on one PC
  (`launch-instance2.cmd`).
- Experimental online Mirage Arena lobby: the PSP's lobby presence mode, remote players spawned by the game's own
  code, and the PSP's per-frame player sync restored (tested with the single-PC ghost test).
- Session lists show which sessions can be joined, and why not, before joining (#15).
- Names, chat lines and session names from other players are shown as `***` when they contain a listed word or a
  link; `[General] FilterText=false` turns this off (#13).
- `install.cmd` and `uninstall.cmd`: the installer checks the exe build, backs up another mod's config, writes an
  install record and supports `-WhatIf`; the uninstaller removes only what it can identify as MirageNet's (#11).
- A release ZIP for installs without building, made by CI on `v*` tags as a draft release (#11).
- A guided mode: double-clicking `install.cmd` or `uninstall.cmd` shows a menu (install, uninstall, check only),
  finds the game in every Steam library (a choice if there are several, a pasted folder if none), shows the plan and
  asks before changing anything. With any option, in CI or with redirected input or output, they ask nothing.
- Experimental Linux and Steam Deck scripts, `scripts/install.sh` and `scripts/uninstall.sh` (bash), with the same
  checks and install record as the Windows scripts, so either uninstaller can remove the other's install. MirageNet
  under Proton is untested so far; reports are welcome.
- Name and character changes made in the Mirage Link window are saved to `MirageNet.ini`, rewriting only the
  changed lines so comments are kept; settings added in a later version are added to older files with their
  comments (#16).
- Safe mode: holding Shift while the game starts, or `[General] Enabled=false`, makes MirageNet log one line and do
  nothing else (no hooks, networking or window) (#17).
- Documentation: every setting in `docs/SETTINGS.md` (#16, #17), and a code map with diagrams in
  `docs/CODEMAP.md` (#18).
- Tests for log privacy (names, chat and Steam IDs stay out of the logs), fuzz tests of the wire reader, session
  handlers and slot decoder, seeded simulated packet loss (`MIRAGENET_TEST_SEED` replays a failure), and a test
  runner name filter with `--list` (#19).
- Contributors list, code of conduct, security policy, and issue and pull request templates (#9, #12).
- `tools/re/check-game.py` says whether a Birth by Sleep exe is the supported build, and what differs if not
  (Python 3, read-only, prints no full path unless asked); `docs/GAME-UPDATES.md` explains what happens when Steam
  updates the game, how to report a new build and how a maintainer supports it.
- Player guides: troubleshooting from the messages MirageNet shows (`docs/TROUBLESHOOTING.md`), known issues and
  limits (`docs/KNOWN_ISSUES.md`), updating (`docs/UPGRADING.md`) and privacy (`docs/PRIVACY.md`), listed under
  "Help" in the README.
- `.editorconfig` with the repository's formatting conventions.
- `tools/test-check-repo.ps1`, a test for the repository check on fixture folders.

### Fixed

- `install.cmd` always builds before copying the DLL, so a stale build is never installed (#2).
- `uninstall.cmd` restores a config backup that the installer named with a `-2` suffix (made when the first name was
  taken) instead of refusing it.
- The session password applies to LAN and direct IP only; Steam lobbies no longer ask for it (#4).
- An oversized state message from a guest is dropped instead of stalling the host (#5).
- Leaving cancels a Steam lobby create or join still in progress, and refreshing the lobby list no longer loses
  them (#6).
- The session packet-loss test waits for reliable chat to catch up (up to 6 s) instead of a fixed 2.5 s (#19).
- A reliable UDP connection no longer drops under heavy loss when its retransmit timeout is high: the wait between
  resends is capped at 1 s. The UDP loss test now fails at once on a disconnect.
- The reliable UDP sender no longer sends sequence numbers past the receiver's window while an earlier segment is
  missing; the receiver dropped them, and those tries still counted toward the give-up.
- A pause of more than 100 ms between polls (a long frame, a burst of sends) no longer raises the UDP retransmit
  timeout: replies that waited in the socket during it are not used as round-trip samples.
- `tools/check-repo.ps1` works in PowerShell on Linux and macOS: it no longer stops at dotfiles such as
  `.gitattributes`, and outside git it checks dotfiles and hidden files and skips `bin/` and `.git/` on every system.

### Changed

- The PowerShell scripts moved to `scripts/`; the `.cmd` files at the root run them (#11).
- Research mode is off by default, because it writes memory dumps; settings files that never changed it move to
  off (#17).
- The licence is the plain MIT text (#9).

[Unreleased]: https://github.com/goldwalkerrr-khf/MirageNet/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/goldwalkerrr-khf/MirageNet/releases/tag/v0.1.0
