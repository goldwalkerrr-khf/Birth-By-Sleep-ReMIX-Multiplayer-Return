# Roadmap

The goal is the full PSP *Birth by Sleep Final Mix* multiplayer in the PC port, playable on LAN and over the
internet, and stable. This is a multi-stage reverse-engineering project. Each phase ends with something testable,
and nothing ships to players until it has been tested in real two-PC sessions.

## Phase 0: feasibility ✅
Confirmed that the PSP multiplayer game code is still in the PC exe and only the ad-hoc layer and some entry points
were removed. Found a safe way to run code inside the game with no extra toolchain. See `RE-NOTES.md`.

## Phase 1: foundation ✅ (code complete and tested outside the game; in-game confirmation pending)
Loader, build gate, per-frame hook, game-state reader, UDP transport (LAN + direct IP), Steam lobbies and P2P,
sessions (6 slots, roster, chat, heartbeats, version checks), Mirage Link window, research mode, test-suite.

## Phase 2: in-game confirmation and dynamic RE (mostly done)
1. ✅ Loads in the real game (title screen, lobby, a solo arena match and results; 2026-12-19).
2. ✅ Research run through one solo Mirage Arena match: lobby task `CMirageArena`, match task `CNetGameArena`
   (created in the lobby), HUD `CGameCockpit`, results `CArenaResult`; world 15 room 1 = lobby, room 3 = arena.
3. ✅ The PSP original was analysed from a dump of the game (see RE-NOTES §8). **The PC port kept the PSP network
   library's state and accessors; only the transport is missing.**
4. ⏳ Still to do: a Command Board game and a Rumble Racing race with research mode on (`[Research] Enabled=true`),
   and a two-PC (or friend) test of hosting/joining.

## Phase 3: emulate the PSP network library (replaces "build new sync")
The PSP game broadcast one 1 KB state buffer per player about 25 times a second over two ad-hoc PDP channels
(port 333 = lobby presence, port 777 = match). Every receiver filled per-player slots and mirrored the host's shared
block. The PC still fills and reads the same buffers, so MirageNet re-creates the missing layer:
* Channel A/B emulation: send slot 0 (`0x148F88170` / `0x148F899F0`) to every peer through the existing
  UDP/Steam session; write received buffers into slots 1–5; update arrival times, intervals and profiles; mirror the
  host's `+0x44` block, exactly as PSP `0x088C4D90` / `0x088C55D0` did.
* Drive the connection state machine (`0x148F8B228`, flags `0x148F8B210`, events `0x148F8B20C` consumed by
  `0x1401ACC10`) and fill the player table, MAC table, host flag and player count. Restore the hard-wired
  `IsNowGameMaster` and the per-player resource stub (`0x140279A30`).
* Re-enable the lobby's host/join flow. On PSP that's the matching library plus `MENU_TERM.ELF`; on PC it's merged
  into the exe and needs mapping.
* Exit criterion: two players see each other in the Mirage Arena lobby, then three clear an arena match together on
  LAN and over Steam with no desync in 10 consecutive runs.

### Phase 3 progress
* ✅ Two copies of the game run on one PC; the second copy is sandboxed (`launch-instance2.cmd`, saves in
  `MirageNet\instance2`).
* ✅ Lobby online flow mapped on PC and PSP (RE-NOTES §9). The gutted lobby code is patched, with the patches verified
  in-game.
* ✅ Milestone 1a — the lobby goes online on PC: `LobbyNet` starts the orphaned network library, answers the missing
  ad-hoc steps, and the lobby reaches its presence loop (state 7). The **ghost self-test spawns a remote player through
  the game's own spawn code** (first time on PC).
* ✅ Milestone 1b — remote players move. The PC kept the PSP's network-player controller and all its per-state
  handlers but compiled out the two routines that fed it (the local writer `0x08989DE8` and the remote reader
  `0x0898A580`; RE-NOTES §10). `PlayerSync` ports both back. **Confirmed in-game (2026-12-20):** the ghost mirrors
  running, jumping and keyblade combos.
* ✅ Milestone 1c — stay online through transporters. A transporter takes the lobby offline (original behaviour),
  and the PC never removed remote players, so the ghost froze. Restored the PSP despawn and added an automatic rejoin
  that skips the spawn-point teleport (RE-NOTES §9), plus the lobby name-lookup fix the restored despawn needed.
  Confirmed in-game 2026-12-21: four transporter trips in a row, the ghost back each time.
* ✅ Network buffers are sent packed (zero runs skipped): about a third of the bytes in the lobby, important for
  internet play with several players.
* ✅ Milestone 1d — **two players in the online lobby.** Two copies of the game on one PC, connected over LAN
  (host + direct IP 127.0.0.1), each see the other player move around the Mirage Arena lobby (2026-12-21, clips and
  both logs).
* 🧪 Milestone 2a — **enter an arena match together** (built 2026-12-22; with two copies on one PC, the start
  ran with two players from the third test on, and from the fifth both were in one arena and round 1 started).
  The PC kept the PSP's whole match start except the recruit and join steps and the library's match states
  (RE-NOTES §12). `MatchNet` restores them: the recruiter creates a match at the lobby terminal, the others join **in
  the game** at the lit centre circle (the game's own message box asks; RE-NOTES §13), and the recruiter's
  confirmation runs the game's own launcher on every side. It also completes the player setup the PC cut from
  matches, and skips the prize sync, which the port left pointing at address 0 (a crash on the first match frame).
  First test (2026-12-22): the solo fallback start worked; joining was never offered because of a menu-state check,
  fixed together with the move to in-game joining. Second test: the offer appeared, but the joiner's lobby had never
  looked up its hub (no arrival pad), so its circle could not be used and the start left the joiner out; also found
  in the review: the host block a joiner's arena reads from its own buffer, and the empty channel A at match-mode
  entry. All three are fixed. Third test: both games started the match together and reached the arena, but
  MirageNet ended the match when the arena object was rebuilt for the arena room, so each game ran its own match;
  and the joiner's input stayed locked (the centre circle's lock is released only by the recruiter's start
  question). Both fixed (RE-NOTES §12, §13).
* 🧪 Milestone 2b — the match itself (built 2026-12-22, not yet run): the match runs through the map change; the
  recruiter hosts it (the PSP's host flag and `IsNowGameMaster`), so the game's own enemy sync, still in the PC game,
  shares the host's enemies; the arena's own preload loads every player's character, and the lobby loads another
  player's character on demand. Fourth test: both games loaded the arena room but nothing spawned, because the PC
  builds the arena room's match object only with the network off; MirageNet restores the PSP's rule (RE-NOTES §12),
  and prizes are created locally. Fifth test: both players in one arena and round 1 started; the other player's body
  was invisible (the PSP reader's "show" call was missing) and the first Command Style change froze both games (the
  style confirmations were never sent back); both fixed, and the others' styles load into groups of their own as on
  PSP (RE-NOTES §14). The host's enemies sent no records because the PC never gave enemies a network handle;
  restored (RE-NOTES §16). Sixth test: the per-player style groups crashed the invited player's loader (back to the
  shared group), and the show call hid the lobby's players (removed; RE-NOTES §17). Seventh test: a whole
  four-round match won together, enemies shared, results and back to the lobby. Left over: invisible bodies in the
  arena (the body colour was never sent in matches; RE-NOTES §17) and the joiner's results (RE-NOTES §18), both fixed.
  Eighth test (2026-12-24): two whole matches in a row, both bodies visible, the same results on both sides.
* ✅ Milestone 2c — fighting together (built and played 2026-12-24): the rest of the PSP's player writer. Health
  (the ally ring was always full), attack data and projectiles, targets, the group commands with their prompt to join
  (a Trinity Limit showed only its circles, and only to its owner), and reviving (RE-NOTES §19). Also a packet per frame,
  the others' own keyblades in the lobby, and Command Styles that no longer unload each other (RE-NOTES §20). Ninth test
  (2026-12-24): HP rings, a Trinity Limit joined on both sides and Command Styles worked, and Ventus and Aqua played a whole
  match. The same change also froze the second copy for half a minute (RE-NOTES §21). Tenth test (2026-12-25): reviving
  works, and so does Terra.
* ✅ Milestone 2d — staying together (built and played 2026-12-25): no more freezes from long frames, 30 seconds of
  patience for a game that hangs, catching up after a longer hang, and rejoining a running match from the lobby
  (RE-NOTES §22). Tenth test: two whole matches without a hitch, and a player who left in round 2 was back in round 3.
* ✅ Milestone 2e — the same picture for everyone (built and played 2026-12-25): the effects of finishers, D-Links and
  Shotlocks, which even the PSP showed only to whoever did them, and a body that fades out for a move (RE-NOTES §23).
  Whoever stays in a match no longer waits for a player who left. Eleventh test: Rhythm Mixer's finisher, whole on both
  screens. Next: two PCs and three players.
* 🧪 Mirage Link in the game (built 2026-12-22): F9 or a held Select opens every Mirage Link feature in the game's own
  window, steered with the game's buttons (RE-NOTES §15).

## Phase 3b: co-op Arena details
Once the library layer works, fix whatever the HD port broke above it. Built in milestone 2c: each player's own keyblade
and the **group commands** (Group Cure, Healing Light, joining Trinity Limit, Unison Rush and Voltage Stack). Left:
medals and MVP, and Taunt/Group Esuna (removed from the HD medal shop; their data comes back with Phase 6).

## Phase 4: Versus mode (up to 6)
* 🧪 **Versus for two or three with their own decks** (built and first played 2026-12-25). The PC kept the whole mode
  (`CNetGameVSMode`): preparation screen, six stages, clock, points, results, rematch (RE-NOTES §26). MirageNet adds a way
  in (Mirage Link → *Play together*), the player sync of the arena, and what makes others opponents. Every game decides the hits on
  its own player. `tests/VersusTests.cs` plays the mode's own network code, ported, between two and three simulated games.
  Twelfth test: a five-minute match between two copies, the same points in both, blows, a Shotlock and a finisher that hurt,
  and the next preparation screen. Fixed after it: the opponent's health bar, and what the port left undone on the mode's
  screens. Next: a second match in a row, three players, teams.
* 🧪 **Preset decks, and with them up to six players** (built 2026-12-25, not yet played). The mode was whole here, too; missing were the
  command prizes everyone shares (their buffer went to address 0) and the stages' crates, which had neither a handle nor a
  master (RE-NOTES §27). MirageNet shares prizes with its own messages (`PrizeShare`), gives the gimmicks handles
  (`GimmickSync`), and looks after the player's own deck. `tests/VersusTests.cs` plays it with four to six simulated games, and
  `tests/PrizeTests.cs` follows every command through two minutes of a wild fight between them. Next: two and three copies on one PC.

## Phase 5: Command Board (3) and Rumble Racing (6)
* ✅ **Command Board** (built and played 2026-12-25). The PC kept all of the PSP's online board: the launch from the lobby,
  `CBdNetwork` with its start, and the lockstep with a fixed step (RE-NOTES §24). MirageNet adds what was cut: joining a
  board match at the circle or terminal, and carrying the buffers (payload kind 6); it is created at the terminal or in
  Mirage Link. `tests/BoardTests.cs` plays the board's own network code, ported, between two and three simulated games with late
  and lost packets. Eleventh test: a whole game between two copies, the same board throughout. Next: three players.
* ✅ **Rumble Racing** (built and played 2026-12-25). Just as complete: `CNetGameRace` starts the race, and
  `CMgRrNetCar` shows the others' cars (RE-NOTES §25). Two to six racers, the computer drives the free ones.
  `tests/RaceTests.cs` runs its start, race and drop-outs between up to six simulated games. Twelfth test: a whole race between
  two copies, started at the terminal, with the same results in both. Next: quitting in the middle, more than two players.

## Phase 6: PSP Mirage Arena content (data from your own PSP dump)
The HD version re-tuned the arena for solo play. It replaced MVP/ranking with per-match bonus challenges and removed
Taunt and Group Esuna. Restoring the PSP version needs the PSP *BBS Final Mix* data (`ArenaData.bin`, arena enemy
tables, medal shop data) from **a dump of your own UMD**. MirageNet cannot download game data. The plan is to extract
those tables, convert them to the PC formats, and ship them as an optional "PSP Arena" data patch that every
player in a session must have (enforced by the handshake).

## Phase 7: hardening
Reconnecting the session by itself after short drops, desync detection with resync, latency compensation tuning, host leaving mid-match,
NAT edge cases on direct IP, and long-session soak tests. "Stable and consistent" is judged here against real play
logs, not assumed.

## Later ideas
Not planned for a phase yet; each is revisited when its reason comes up.
* An open-source relay/lobby server as an optional transport: revisit if Steam P2P becomes unavailable or
  players ask for non-Steam online play.
