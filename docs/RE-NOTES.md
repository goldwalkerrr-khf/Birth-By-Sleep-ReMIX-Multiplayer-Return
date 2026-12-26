# Reverse-engineering notes: Birth by Sleep FINAL MIX (PC, Steam)

Target: `KINGDOM HEARTS Birth by Sleep FINAL MIX.exe`: 9,346,320 bytes, PE timestamp `0x669E3897` (linked
2024-07-22), SizeOfImage `0x111BC000`, Steam app 2552430, buildid 15194255. Addresses are given as VAs at the default
image base `0x140000000`; the exe is ASLR-relocated, so code uses RVAs (VA − `0x140000000`). Everything here comes
from static analysis with the scripts in `tools/re/` unless marked *(runtime)*.

## 1. The executable

* **Mixed native/.NET (C++/CLI) image.** It has a CLR header (runtime v4.0.30319, managed entry token
  `0x600012B`) and imports `mscoree!_CorExeMain`. The .NET Framework 4 runtime therefore starts first and reads
  `<exe>.config`; MirageNet uses this to load as an AppDomainManager. Managed metadata includes `Axa.*` port-layer
  types (e.g. `Axa.AppInterface.steamworks_is_steamdeck`).
* **No networking imports at all** (no ws2_32). Steam is used only for user, friends, utils, remote storage,
  user stats, apps and input (`SteamUser023`, `SteamFriends017`, `SteamUtils010`, …).
* The bundled `steam_api64.dll` exports the flat API for `ISteamMatchmaking` v009, `ISteamNetworkingMessages` v002,
  `ISteamNetworkingUtils` v004, `SteamAPI_RegisterCallback`, etc. MirageNet uses these for lobbies and P2P.
* `DllCharacteristics = 0x8160`: ASLR + NX, **no Control Flow Guard**. Virtual calls are plain `call [reg+off]`, so
  vtable patching is safe.
* `.data` is 0x108FF028 bytes in memory (large static arenas, as in the PSP original).

## 2. PSP multiplayer code still present

RTTI type descriptors and vtables (13-slot `CTreeTask` layout unless noted):

| Class | vtable | Notes |
|---|---|---|
| `NetGame::CMirageArena` | `0x140665F18` | ctor `0x14034ACD0`, created from `0x14034B950`. Lobby task (`NotifyLobbyLightingOfCenter`, `comm_00.l2d`) |
| `NetGame::CNetGameArena` | `0x140666138` | ctor `0x140350090`, created from `0x140350E60`. Still used by the HD single-player arena |
| `NetGame::CNetGameVSMode` | `0x1406667F0` | **ctor `0x14035A0C0` has no callers** (only `.pdata` refers to it): Versus entry was cut |
| `NetGame::CNetGameRace` | `0x140666688` | **ctor `0x140358D90` has no callers**: multiplayer Rumble Racing entry was cut |
| `NetGame::CGameCockpit` | `0x140666450` | Net-game HUD |
| `NetGame::CNickNameGauge` | `0x1406663E0` | Name tags over remote players (`s_gage00.l2d`) |
| `CGOnlineWait` | `0x1406365D8` (4 slots) | "Waiting for other players" UI (`onlinewait`) |
| `CBdNetwork` | `0x14066C510` (dtor only) | Command Board network glue; ctor `0x140396640` called from `0x140370540`; ~2.8 KB of code left |
| `CMgRrNetCar` | `0x14066FFF8` | Remote racing car (Rumble Racing) |
| `MirageArena::CBonusMgr`, `CArenaQuest`, `CArenaResult(Top)`, `CTermMemberBtn`, `Shop::CShopMedal` | — | Arena flow, results, member UI, medal shop |
| `PL::CPlayerManager` | `0x1406487B0` | Has a `PL::CPlayerPad` at +88 |
| `PL::CPlayerVentus/Terra/Aqua` | `0x14064A0D8` / `0x140649EC8` / `0x140646FF8` | Player classes |

Other leftovers: layout/asset names `p10lobby`, `p10vsteam`, `p10vssolo`, `p10arena`, `p11-13vsgmdc`, `comm_00..04`,
`G_VS_0xx_*` gimmicks, `vs00_ms000s.exa` / `ex%02d_ms000s.exa` mission scripts, message category `network`, and the
`minigame/MirageArena/%s` path. `ArenaData.bin` is loaded by name.

## 3. Script VM: network commands

Script command tables are arrays of `{const char* name, handler}` in `.rdata`. Relevant handlers:

| Command | Handler | Behaviour on PC |
|---|---|---|
| `IsNowGameMaster` | `0x1402CB000` | **Hard-wired to return 1** (PSP `0x089EAE30` returned the library's IsGameMaster); MirageNet patches it, §12 |
| `GetNetMyPlayerNum` | `0x1402C7E30` | Local player (type `0x10001`, `+0x73F == 0`), returns byte `+0x740` |
| `GetNetworkID` | `0x1402C8170` | Returns player byte `+0x73F` |
| `IsPlayerFlagNetPlayer` | `0x1402C8FB0` | Bit 31 of player dword `+0x318` |
| `GetPlayers` | `0x1402C95F0` | Fills **3** player handles (PSP co-op max) from object list 0x0D |
| `HasNetGameHandle` / `GetHandleForNet` | `0x1402BC4E0` / `0x1402C7DE0` | Net-handle table at `0x150FA0788`; translation `0x140358850`; "has table" `0x1403588B0` |
| `SetNetworkMaster` (gimmick) | `0x1402B6470` | Gimmick word `+0x206` bit 0 |
| `SetNoNetworkRecvPos` / `RecvRot` / `HpCheck` | `0x1402B6530` / `…6590` / `…65F0` | Gimmick `+0x206` bits 2 / 3 / … |
| `EnableNetwork` / `IsNetworkMaster` / `SetNetworkMaster` (enemy) | `0x1402C2960` / `0x1402C29C0` / `0x1402C2A20` | Enemy dword `+0x200` bit 21 (enabled), bit 22 (master) |
| `SetSendPos` / `GetRecvPos` / `SetSendPosCompleted` | `0x1402F7390` / `0x1402F74A0` / `0x1402F7550` | Per-object send/recv vectors at `obj + (idx+0x58)*16` |
| `Limit_SetEntry`, `JoinLimitCommand`, `Limit_GetMember`, … | `0x1402C9F80`, `0x1402C9BA0`, `0x1402C9F40` | Trinity Limit "join" mechanic |
| `SetArenaRoundEnd`, `IsBattleFlagArenaBattlePlay` | `0x1402C7940`, `0x1402C8910` | Arena round control |
| `ResetPacket` | `0x1402C3780` → `0x140307290` | Clears per-player command records (not a network packet) |

Readers of the enemy flags exist (e.g. `0x1402D01A8`, `0x1402D3994`, `0x1402D41F1`), so enemy/gimmick logic still
branches on "am I master". **No serialization code that sends this state has been found yet**; it was presumably in
the removed network layer.

## 4. Object model

* **Object lists:** `0x148F6D550` holds 0x1C list pointers indexed by category (`sub_1401128B0`). List: `+0x10`
  first node, `+0x20` count. Node: `+0x08` object, `+0x10` next. Category `0x0D` = players.
* **Object vfuncs:** `+0x28` GetType (players return `0x10001`), `+0x38` GetHandle.
* **Player fields:** `+0x73F` net id / slot (0 = local; PSP `+0x5F7`), `+0x740` player number (255 in solo play),
  `+0x318` flags (PSP `+0x234`): bit 31 = taking part in a network game (set for the *local* player too, e.g. in the
  HD solo arena), bit 30 = remote player. `+0x4A0/+0x4A2` returned by vfuncs 15/16. The PSP network player setup is
  `0x08989878`.
* **Entity:** `+0x100` float3 rotation (`GetRot`); `+0x68` skeleton → `+0x10` joint-block array → joint *n* block at
  `n*0x100`, world position at `+0xF0` (`sub_1401D4AB0`, `GetWorldPos`).
* **World:** byte `0x140818120` = current world (`GetCurrentWorld`), `0x140818121` = room (24 references),
  `0x140818122` = another map byte.
* **Stub left by the port:** `0x140279A30` (`xor eax,eax; ret`) is called with the player's net id at several
  places (e.g. `0x140219BC9`, `0x14021D87F`) to choose a per-player resource set ("801" lookups). The PC version
  always returns set 0, which is likely one reason extra players would currently share resources.

## 5. Frame hook

* IAT slot for `SteamAPI_RunCallbacks`: `0x140632D40` (RVA `0x632D40`).
* Called from the platform tick `0x14058B0B0` / `0x14058B100` (guarded by Steam-initialised flag `0x151100450`),
  which is called from `0x1404CC760` (callers `0x1400E3460`, `0x1404C6570`, `0x1405525B0`: main-loop frame functions).
* MirageNet replaces the IAT entry, calls the original, then runs its per-frame work on the game thread.

## 6. Steam networking notes

* Lobbies use polled call results (`IsAPICallCompleted` / `GetAPICallResult`), so no callbacks are needed for
  create/list/join.
* Callbacks for in-game invites (`GameLobbyJoinRequested_t`, 333) and P2P session requests (1251) use a
  `CCallbackBase` emulation: object `{vptr, u8 flags, i32 id}` with the MSVC vtable order `Run(param, ioFailure, call)`,
  `Run(param)`, `GetCallbackSizeBytes()`, as Steamworks.NET did. Disable with `SteamCallbacks=false` if it
  misbehaves. *(Needs runtime confirmation.)*
* `SteamNetworkingMessage_t`: data `+0`, size `+8`, peer identity `+16` (type `+16`, SteamID `+24`).

## 7. Runtime confirmations

*(runtime, 2026-12-19)* Started directly with `SteamAppId=2552430` set. MirageNet loads, the build gate passes, the
IAT frame hook ticks about 4 s after start, all 236 research vtable slots across 22 classes are patched without
mismatches, Steam interfaces and `CCallbackBase` callbacks register, and the game stays stable at the title screen.
The frame tick runs on a **game-created native thread** (managed id 5), not the CLR main thread. Game-object work
must stay on that thread. At the title screen the world/room bytes read `255/255` and no player objects exist.

## 8. The PSP original (ULJM-05775 Final Mix) and the PC network shim

Source: a dump of the Japanese Final Mix (ULJM-05775) converted from CHD with MAME `chdman extractdvd`. In the
analysed image `PSP_GAME/SYSDIR/EBOOT.BIN` is already decrypted (some fan-translation patches ship it that way): plain
ELF, ET_EXEC, MIPS, loaded at `0x08804000`, gp `0x08BBC830`; `BOOT.BIN` is zero-filled. Retail images need the
EBOOT decrypted first (see `tools/re/psp/README.md`). Overlay modules in `USRDIR/MODULE/*.ELF` are plain ELFs too:
`BATTLE_DICE` (Command Board), `MENU_TERM` (Mirage Arena terminal), `MISSION`, `KEYBLADE_RIDE`, `FRUIT_BALL`,
`SHOP`, `TITLE`, `CAMP_MAIN`, `MENU_CAMP`, `CHARA_REPORT`. Game data is in `USRDIR/BBS0.DAT`…`BBS4.DAT`.

**PSP network imports:** `sceNetAdhoc` (PDP only: `PdpCreate`/`Send`/`Recv`/`Delete`; no PTP), `sceNetAdhocctl`
(10 functions), `sceNetAdhocMatching` (11: Create/Start/SelectTarget/CancelTargetWithOpt/SetHelloOpt/GetMembers/
SendData…), `sceNet` (4), `sceWlanGetSwitchState`, and the `sceUtilityNetconf*` dialog. All of the game's network
code is one library at `0x088C2484`–`0x088C6E4C` (143 functions). It has two PDP channels: A at `0x088C48F8` (create),
`…4BBC` (send), `…4C64` (recv); B at `0x088C5248`, `…5428`, `…54CC`.

**The PC port kept that library's state and accessors as globals**; only the transport was deleted:

| Meaning | PSP | PC global | PC accessor (callers) |
|---|---|---|---|
| Per-player **send** buffers, 6 × 0x404 | `0x09F3A1E8` (`0x088C51DC`, 78 callers) | `0x148F88170` | `0x1401AD5B0` (135) |
| Per-player **receive** buffers, 6 × 0x404 | `0x09F3BA60` (`0x088C5800`) | `0x148F899F0` | `0x1401AD500` (4) |
| Time of last packet per player (`now` at send[0]+0x40) | `0x09F3BA00` (`0x088C5220`) | `0x148F89988` | `0x1401AD570` (18) |
| Per-player float | `0x09F3BA18` (`0x088C5208`) | `0x148F899A0` | `0x1401AD4D0` |
| Per-player word | `0x09F3A0E8` (`0x088C4FB4`, 21 callers) | `0x148F88068` | `0x1401AD4C0` (17) |
| Host ("game master") flag | `0x09F3A0A8` (`0x088C51FC`) | `0x148F88058` (cleared at match-mode entry `0x1401AC7C0`, never set) | `0x1401AD6D0` (enemy takeover check) |
| Connection state (0…27) | `0x09D66E0C` (`0x088C3204`) | `0x148F8B228` | `0x1401AD550`; `≤2` `0x1401AD660`; `==11` `0x1401AD680`; `==0x1B` `0x1401AD6E0` |
| Network flags (bit 0x80 = network on, 0x4, 0x8, 0x10, 0x20, 0x40, 0x400, 0x800) | `0x08B42D04` | `0x148F8B210` | `0x1401AD6C0`, `0x1401AD630`… |
| Pending ad-hoc event / mode | — | `0x148F8B20C` / `0x148F8B208` | consumed by `0x1401ACC10` |
| Player count / index | — | `0x148F88040` / `0x148F8804C` | `0x1401AD530`, `0x1401AD5E0` |
| Group name | — | `"BBS-8"` | `0x1401AD4F0` |
| Reset/disconnect (state → 20, clear flags) | — | — | `0x1401AD9D0` (25) |

`0x1401ACC10` is the network library's per-frame state machine, still present on PC. It consumes the pending event
(`0x148F8B20C`) and moves the connection state (2, 12 = connected, 20 = disconnected, 26, 27…). On PSP the ad-hoc
handler produced those events; on PC nothing does. Matching lobby code: PSP `0x08A3A09C` ↔ PC `0x14034B9A0` (lobby
"hello" info copied to `0x150FA0550` on PC). Struct offsets differ by the 64-bit pointer growth (e.g. +0x94 → +0xB8).

**Consequence for MirageNet:** the PC game still prepares all of its sync data every frame in the send buffers.
Recreating multiplayer means re-implementing the PSP network library underneath that layer. Drive the connection
events and state, fill the player tables and host flag, transmit the send buffers, and write received data into the
receive buffers with timestamps. The game's original sync logic then runs unchanged.

## 9. The Mirage Arena lobby's online flow on PC

The lobby object is `NetGame::CMirageArena`. Its online state machine (`+0x70`) is `sub_14034E5E0`, run every frame
from vfunc 1 (`0x14034DE30`). It is the PSP's (`+0x4C`, `0x08A3EFA0`) almost line for line:

| State | Action (PC) |
|---|---|
| 1 | `sub_1401AD860`: needs library mode 0; flags \|= 0x700001, conn = 1, nickname = character default ("Ventus"/"Aqua"/"Terra"), request mode 1 → state 2 |
| 2 | waits for conn 5 (PSP: ad-hoc group joined) → `sub_1401ADAC0(1)`: flags \|= 0x200, request mode 2 (PC jumps to conn 12, flag 4) → state 4 |
| 4 | waits for flag 0x400 (PSP: presence socket created) → game mode 6, place the player (spawn 3/4 by host flag `+0x58 & 0x40000`), `sub_140270EB0(player, 0, 1)` → state 7 |
| 7 | presence loop over slots 1–5: profile `sub_1401AD420(i,0,0)`, buffer `sub_1401AD500(i)`; spawn `sub_14026AB60(i, B[i]+0x9B, -1)` when `B[i]+0x9B ≠ 0` and `B[i]+0x94 > 0`; keep while nickname (player `+0x710`) and character (`sub_140219DC0`) match; despawn `sub_14026B220(i)` |
| 9 / 10 | despawn all, game mode 1, `sub_1401AD9D0(0)` (library reset) |

* Nothing on PC sets state 1; the PSP's "go online at the lobby centre" entry was cut. Only 9 and 8 are written
  elsewhere.
* *(runtime, 2026-12-19)* **The network library is never started on PC.** Its start function `sub_1401AD600`
  registers the library state machine `sub_1401ACC10` as game task id 40000 (`sub_140111660`, terminate callback →
  `sub_1401AD1E0`), clears `0x150FA0548` and runs init `sub_1401ACAC0`. It has **no callers**, nor does its stop
  function `sub_1401AD3D0`. So when the lobby requests mode 1, the request (`0x148F8B20C`) is never consumed, the
  connection state stays 1, and lobby state 2 shows the HD port's error text **"Play offline."** (state 3). The PSP
  start (`0x088C5B44`) also sets conn 1, so the PSP relied on its library task answering first. The lobby update and
  MirageNet's frame hook run on the same native thread (logged), so MirageNet calls the start/stop functions itself
  and runs the state machine once at the end of any frame that leaves a request pending.
* The library state machine `sub_1401ACC10` (PC): a pending request 1 → conn 2 (clears flag 0x800); 2 → flag 4,
  conn 12; 3 → conn 27. Per frame, mode 1: conn 2 → **3** ("join in progress": on PSP the system ad-hoc dialog ran
  here and finished with conn 5), and **nothing advances 3** on PC. Conn 11 → disconnect (flags &= 0xFFFFFF21,
  conn 20); 29 → reset + init. Mode 2: 18 → 12 (flag 4); 25 → 26 (flags (&~0x20)\|0x18); 11 → 20. Mode 3: 11 → 20;
  29 → reset. When the timer `0x148F8B214` > 0 it reads task 40000's delta (so the task must be registered).
  MirageNet answers mode 1 / conn 2–3 with conn 5 + flag 2 (PSP state-5 entry).
* The age check `sub_1401AD590` is a stub returning 0, so remote players never time out by themselves.
* Character codes in the buffers: 1 = Ventus, 2 = Aqua, 3 = Terra (classes 4/5/6 in world 15).
* **Gutted code:** the lobby branch of `sub_140270EB0` writes the local appearance through a folded NULL base
  (`memset(0x168)`, a 0xE0 copy to `0x168`, a store to `[0xC]`), which crashes if reached. A whole-exe scan for
  constant-base memory accesses found only that block and five `[0xC4]/[0xC8]` accesses in match code
  (`sub_1401CF720`, `sub_1401CFFC0`, called from `0x1401D0810`). MirageNet patches the lobby block (RVA `0x270FAE`
  and `0x271046`) to write into presence buffer B[0], as the PSP did.
* **The nickname** comes from `0x148F8B218` (16 bytes), and `sub_1401AD420(slot, 1, 0)` is what every mode asks for a name: that
  place for slot 0 offline, else the profile of the slot (`0x148F88080 + 0x26 * slot`), or the text `0x1C008400` when the sender's
  buffer has 0 at `+0x05`. On PSP it was the console's nickname; the PC writes the character's name there. MirageNet puts the
  player's own name into it (15 characters) while the lobby or a match is online, and the session's name of each sender into
  their profile and into what arrives from them: `+0x10`, on the board `+0x9C` (`PlayerNames`).
* The PSP copied a remote player's nickname from its buffer into the player (`+0x5C8`, PC `+0x710`) at spawn; the
  PC branch lost that, so MirageNet writes it (otherwise the lobby check fails and the player respawns every frame).
* *(runtime crash, 2026-12-19)* With the library answering, lobby state 4 drew the online-wait overlay
  (`CGOnlineWait` vfunc 2, `0x1400F8EA0`) for the first time. It crashed writing to address 0 at `0x1400F9028` (WER
  full dump: exception write to 0x0). Cause: `sub_140520E00`, the PSP's immediate-mode vertex allocator, is a stub
  returning NULL on PC. Its 7 callers (the overlay and 6 old `FontEx` text routines) have no NULL check. A scan of
  all 271 `xor eax,eax; ret` stubs, following each result through copies, `lea` and callee-saved registers, found
  only that site written through directly. MirageNet now makes the stub return a private 1 MB scratch buffer, so
  those legacy draws become invisible no-ops.

* **Transporters take the lobby offline (as on PSP).** The lobby's menu state machine (`+0x6E`, `sub_14034D030`;
  PSP `+0x4A`, `0x08A3E58C`) runs the transporter. Case 7 starts it (effect `g_vs_xxx_00`). Case 8 is an optional
  confirmation. Case 9 waits for the use animation; if the lobby is online (`+0x98 > 0`) and the player's action
  entry (`+0x312`) is `0x14B`, it sends the online state machine to 9. The warp to spawn point 2 only runs once the
  online state reads 0. Case 10 waits for the arrival animation, then returns to 0 (idle). State 9 despawns slots
  1–5 and runs the local player's network cleanup (`sub_140271400`); state 10 resets the library (`sub_1401AD9D0`)
  and sets arena mode 1. On PSP you then walked back to the lobby centre to go online; on PC that entry was cut.
* **Remote players were never removed.** The despawn `sub_14026B220` (PSP `0x089866CC`) should kill slot i's player
  (PSP vfunc `+0x48`, PC `+0x40`: sets bit 15 of `+0x18`, and the object list deletes it later) and clear its handle
  in the manager table (`+0x138 + 4i`; PSP `+0xB8`). The PC version still does this for story mode, but in lobby and
  match mode (manager `+0x154` ≥ 5) it returns at once for every slot except 0 (`0x14026B296`). Remote players
  therefore stayed behind, frozen, after the lobby went offline. MirageNet patches that return to run the PSP
  logic (`NetPlayers`). Callers are all lobby/match code (`0x14034xxxx`, `0x14035xxxx`); the teardown paths pass
  `0x10` ("all"), for which MirageNet removes slots 1–5 and leaves slot 0 to the PC's code.
* **The presence check needs the network-game flag.** Each frame the presence loop compares a remote player's
  name (`+0x710`) with `sub_1401AD420(slot, 0, 0)`. When the network-game flag (`0x150FA0548`, PSP `0x08B5BE74`,
  mirrors lobby `+0x58` bit 0) is 0, that lookup returns a placeholder system message (`0x1C008400`) instead of the
  slot's profile name. On PSP the terminal set the flag when you chose to go online; on PC nothing sets it, so the
  check failed for every remote player every frame. While the despawn was gutted that was invisible, but with the
  despawn restored it became a spawn/kill loop: 4,512 kills in two minutes on 2026-12-20. Setting the flag itself
  would enable about 80 other readers. Some of them index by the player number, which is 255 because the library's
  "network on" flag `0x80` (which `sub_140270E30` needs to assign numbers) is never set. So MirageNet patches only
  this lookup (`0x1401AD436`) to read "flag OR MirageNet lobby online", plus a guard that pauses the despawn for a
  slot if it repeats more than 8 times in 3 s.
* **Rejoining without the teleport.** Lobby state 4 is: arena mode 6 (`sub_14026CB20`, which also keeps the previous
  mode at `+0x158`), manager flags `0x150F9EE48` |= `0x80000000`, a teleport to spawn point 3/4 (the transform's
  position and previous position, the player's warp method vfunc `+0x110` → `0x1401D1D40`, camera snap
  `sub_14022E0D0(manager+0x120, 0)`), the local network setup `sub_140270EB0(player, 0, 1)`, then `+0x98` = handle and
  state 7. After a transporter MirageNet waits until the menu state has been 0 for 20 frames, restarts the library,
  runs states 1–4, and replays state 4 without the teleport, so you come back online where you stand.
* *(runtime, 2026-12-20)* With the restored sync, the ghost self-test mirrors the player's running, jumping and
  keyblade combos in the lobby (clip and log). Using the transporter took the lobby offline (7 → 10 → 0) and left the
  ghost frozen; that is what the two items above fix.
* *(runtime, 2026-12-21)* Two copies on one PC (the second through `launch-instance2.cmd`), connected over LAN with
  protocol 3: the guest joins as player 2 and is mapped to net slot 1 on the host, the host to net slot 1 on the
  guest; each lobby spawns the other player through its own presence loop, PlayerSync feeds it, and it moves with
  the right states and motions. Four transporter trips in a row each rejoined in about 0.4 s.

## 10. Per-frame player sync and the network controller

Every player object has three control modes, each with enter/update/exit methods. On PSP they sit at player `+0x1BC`
(32 bytes each, active one at `+0x194`, chosen by `0x08928360`); on PC at `+0x240` (0x40 bytes each, active one at
`+0x210`, chosen by `sub_140216FC0`). The PC method tables are filled at startup into `0x150F9ECA0` (enter),
`0x150F9ECD0` (update) and `0x150F9ED00` (exit), 16 bytes per mode. Mode 0 is local input; mode 2 is the network
controller: enter `0x14026D620` (PSP `0x08988D00`), update `0x1402710F0` (PSP `0x089895EC`), exit `0x14026DBF0`
(PSP `0x08988DF8`). The network setup (`sub_140270EB0`, PSP `0x08989878`) selects mode 2 for remote players.

* **The network update survived; its input did not.** `0x1402710F0` follows the PSP update almost line for line, but
  the call to the per-frame reader (PSP `0x0898A580`) is reduced to a call of the "network game" getter
  (`sub_14034DD50` → dword `0x150FA0548`; PSP `0x08A3DC48` → `0x08B5BE74`) whose result is unused (call site
  `0x14027115C`). Everything after it needs player `+0x750` (PSP `+0x608`, pointer to the sender's buffer + 0x94)
  and the weapon object `+0x378` (PSP `+0x288`). Nothing sets `+0x750`, so remote players never move.
* **The local writer is gone too.** PSP `0x08989DE8` (called at the end of the player post-update `0x08927F60`;
  PC `sub_140221110`) packs the local player into B[0] (lobby, kind 1) or A[0] (match, kind 3). PC `sub_140271440`
  keeps only its non-network branch (a match player with a number below 6 copies `+0x745` to manager `+0x1C8+n`).
* **The per-state handlers are intact:** PC `0x14026F670` / `0x14026DF60` / `0x1402702E0` / `0x14026FC40` /
  `0x14026FF90` correspond to PSP `0x0898C090` / `0x0898C560` / `0x0898B6A4` / `0x0898AF04` / `0x0898BCE0`. The last
  one applies the received position, previous position and rotation. While the frame budget `+0x774` is positive it
  instead moves toward `+0x760` (position + velocity) with factor 1/budget (clamped to 1/8..1) through the transform
  velocity, spending 1 per frame.
* **Buffer layout** (same on both platforms; the state block the handlers read starts at +0x94): +0x08 sequence
  (bumped every frame by the writer), +0x0C body colour (§17), +0x10 profile (0x26 bytes, nickname), +0x36 (8 bytes), +0x94
  handle, +0x9B class code (4 Ventus, 5 Aqua, 6 Terra; the lobby compares it with the **raw** class at player
  `+0x33C`, so codes 1–3 fail the check), +0x9C keyblade, +0xC2 state time/2, +0xC4 action state, +0xC5 sub-state,
  +0xC8…+0xD4 flags, +0xDC/+0xDE motion request, +0xE4 motion, +0xE6 motion frame, +0xEC/+0xEE motion arguments,
  +0xF0…+0xF4 position ×100, +0xF6/+0xF8 rotation ×10000, +0xFA scale ×100, +0xFC… previous position ×100, +0x102…
  velocity ×100, +0x108 motion counter, +0x110 target handle, +0x130, +0x133, +0x13C, +0x13E target's player number,
  +0x144 motion speed ×100 (0 stops the animation). The combat fields between them are in §19.
* **Player field map (PC ← PSP)**, each confirmed from a matched pair of functions: `+0x70` ← `+0x48`; `+0x78`
  motion player ← `+0x4C`; `+0x80` transform ← `+0x50` (position `+0x30` ← `+0x20`, previous `+0x20` ← `+0x10`,
  velocity `+0xB0` ← `+0xA0`, flags `+0x170` ← `+0x160`); `+0x100` rotation ← `+0xA0`; `+0x190` ← `+0x130`; `+0x1A8`
  motion speed ← `+0x148`; `+0x210` ← `+0x194`; `+0x300` ← `+0x21C`; `+0x304`…`+0x354` ← `+0x220`…`+0x270` (+0xE4);
  `+0x360` arena manager ← `+0x27C`; `+0x378`/`+0x380` weapons ← `+0x288`/`+0x28C`; `+0x3A8`/`+0x3B8`/`+0x3C0` ←
  `+0x2A0`/`+0x2A8`/`+0x2AC`; `+0x3E4`…`+0x3EC` ← `+0x2D4`…`+0x2DC`; `+0x422`…`+0x46C` ← `+0x30A`…`+0x354` (+0x118);
  `+0x4E8` ← `+0x3D0`; `+0x54C` ← `+0x43C`; `+0x5B8` ← `+0x498`; `+0x5E0` ← `+0x4B4`; `+0x680` ← `+0x544`; `+0x6F4` ←
  `+0x5B0`; `+0x710`…`+0x749` ← `+0x5C8`…`+0x601` (+0x148); `+0x750`…`+0x778` ← `+0x608`…`+0x628`. The offset is not
  monotonic across the object (some PSP fields changed size or order), so every field needs its own confirmation.
* **Clocks:** the PSP receive functions added the game frame delta (task 40000) to the channel clocks (A[0]+0x40,
  B[0]+0x40) every frame. On PC the delta is float `0x14086A400` (1.0 per frame at full speed). On a packet,
  interval[i] = clock − last[i]; the reader adds interval[i] to the budget **every** frame. The 600 timeout is in
  these units (10 s). That addition only balances the 1 per frame the mover takes off when a packet comes every frame.
  At MirageNet's former 30 packets a second it grew by one a frame up to 8 and then dropped 9 at once: remote players
  trailed up to eight frames behind and jumped. MirageNet now sends a packet per frame and sets the budget outright
  from the recent gaps between packets (`PlayerSync.MoveSmoothing`). A budget shorter than the frame makes the mover
  overshoot, which needed a repair of its own (§21).
* **A silent player's character.** The last lines of the PSP reader remove the character once nothing has come for more
  than 600 frames (`0x089866CC`), in lobby and match alike. In matches MirageNet does it when the arena counts the
  player as gone (§22).
* **Weapons:** `sub_14021B570` (PSP `0x08928B10`) creates the keyblade object. It has no callers on PC (the player
  init inlines a copy). Before creating it the PSP reader loaded the sender's keyblade into a per-player resource set,
  which PC still stubs (`0x140279A30`); MirageNet loads it too (§20).
* MirageNet's `PlayerSync` ports the writer and reader with this map and runs them from the frame tick, in lobby
  state 7 and in matches. Left out: `+0xD8` (packed model colour), which nothing on PC reads. (`+0x132`, how many commands
  are in the deck, is for preset decks: §27. Versus teams: §26.)

## 11. Open questions for research mode (runtime)

1. Confirm the frame tick fires exactly once per rendered frame (log FPS during gameplay).
2. Which `NetGame::*` vfuncs run in the HD solo arena (lobby → match → result), and what the objects contain.
3. How the solo arena creates the player and the `CNetGameArena` task. That spawn path is the template for spawning
   remote players with the net-player flag set.
4. Whether `CNetGameVSMode` can be constructed and run with the existing VS maps (are the `vs` arena files still in
   `bbs_*.pkg`?).
5. Where per-player resources are chosen (`0x140279A30` callers), and what breaks with more than one player object.

## 12. Arena matches between players (milestone 2)

How the PSP took players from the online lobby into one arena match, what the PC kept, and what MirageNet restores
(`MatchNet`, `MatchWire`). Mapped statically on 2026-12-22; nothing in this section has run in-game yet.

* **The lobby's match state** is `+0x74` (PSP `+0x50`), dispatched each frame from the lobby update through the jump
  table at `0x14034E36E`:

  | State | PSP | PC |
  |---|---|---|
  | 1 chosen (solo) | `0x08A3A4B8`: on `+0x58` bit `0x200` start | same (`0x14034E37B` → `sub_14034EF90`) |
  | 2 recruiting | `0x08A3A4F4`: accept joiners; on `0x200` mark the members standing in the circle, send the list (`0x088C5F24`: library 0x1A → 0x16), start | **empty** |
  | 3 joining | `0x08A3A670`: on library 0x15 take the recruiter's settings, light the circle, state 4; time out after 600 frames | **empty** |
  | 4 joined | `0x08A3A8B4`: wait while 0x15; on 0x18 with flag 0x40 start, else cancel | `sub_14034CB20`, same check (flags 0x20 and 0x40) |
  | 5 network on | library 0x18 → 0x13 (`0x088C5F68`), then 6 | same (`sub_1401ADAF0`: flag 0x80, conn 0x13) |
  | 6 launch | `0x08A3FCDC` | `sub_14034C7A0` (below) |

* **Creating and joining.** The terminal's menu machine (`+0x72`, `sub_14034BE20`; PSP `+0x4E`, `0x08A3F5B8`) offered
  "create" (2) and "join" (3). "Create" runs `sub_14034B9A0` (PSP `0x08A3A09C`): while the library is in the lobby
  (conn 0x0C) it sets `+0x58` bit `0x40` (recruiter) and state 2, else it writes the match info and state 1. PC dropped
  the "join" entry; its target `sub_14034DD90` (PSP `0x08A3ABD0`: conn 0x0C → state 3, 600-frame timer, waiting pose)
  is intact but has no caller. The library calls behind both (`0x1401AD9C0`, `0x1401ADA60`) are stubs returning 1.
* **The centre circle** is the lobby gimmick `+0x7C`; lighting it is `+0x190` |= `0x20000`, `+0x1C4` = `0x14C` and
  the script message `NotifyLobbyLightingOfCenter` (`sub_1402C4300`, text at `0x140665F80`). Its reactions: enter
  `sub_14034F8F0` (states 1/2/4: player `+0x31C` bit 31, library flag 0x20, `+0x58` |= `0x80`, and `0x800` for the
  recruiter), leave `sub_14034F7D0`, terminal `sub_14034F790`. The recruiter's start question is `sub_14034CD40`
  (needs `0x800`; *Yes* sets `0x200`).
* **Library matching states** (PSP `FUN_088C30AC` sets them, with flag side effects): 0x19 → 0x1A recruiting (flags
  |= 8 \| 0x10, &= ~0x20), 0x0E joining, 0x15 joined (flag 0x10, &= ~0x20), 0x16 send the member list, 0x17 wait for
  every member, 0x18 members set (flag 0x40; a joiner goes there when the list arrives, matching event 11), 0x13
  network on (flag 0x80). The PSP then left the lobby's ad-hoc group (`BBS00`), created or joined the match group
  (`BBS%02d`), requested mode 3 and reached 0x1B. PC keeps only request 3 → 0x1B (`0x1401AC7C0`) and the orphaned
  0x1A → 0x16 (`0x1401ADA80`).
* **Launcher** `sub_14034C7A0`: online (`+0x58` bit 0) it waits for conn 0x1B; the recruiter (`0x40`) then waits until
  the player count equals `+0x96` with a 20-frame grace, a joiner until the count is ≥ 2 and its own number ≠ 0. It
  copies the settings `+0xB8..+0xBF` and the number into the match info `0x150FA0550` (`sub_14034DC00`: `+4` players
  per match, `+8` my number, `+9` players, `+0xA` team, 1 for an arena match) and creates `NetGame::CNetGameArena`
  (`sub_140350E60`, `sub_140354E60`).
* **Player numbers:** `0x148F88068` int[6] (`sub_1401AD4C0`; PSP `0x09F3A0E8`) is the number of the player in each
  slot, [0] = me; `0x148F88054` (`sub_1401AD4E0`; PSP `0x09F3A0BC`) the player count. The PSP's `NetPdpA_Create`
  (`0x088C48F8`) took them from the match group's peer list (recruiter first) and set `IsGameMaster` for the recruiter.
* **The match object's network code is intact.** `sub_140354E60` takes the online branch when the network-game flag
  `0x150FA0548` is set (`sub_14034DD50`). Channel A buffers carry the arena's payload kind at `+0x01`
  (`sub_140355090`): 4 while handshaking in the lobby (number `+0x9A`, class `+0x9B`, the recruiter's settings
  `+0x44..+0x4F`, sync nibbles `+0xB3..+0xB7`, the command decks `+0xBA..+0x162`), 5 in the arena (phase, scores,
  the player state of §10 from `+0x94`). `sub_140350B60` tracks each of slots 1–2 by its packet age
  (`sub_1401AD570`: 300/600/3600 frames) and finds the recruiter's slot from `+0x9A` = 0; `sub_1403507A0` runs the
  sync counters; phase 2 step 5 changes the map (world 15, the match's room, spawn point = my number + 1). Phase 3
  creates each remote player (`sub_14026AB60`) once its buffer has a handle (`+0x94` > 0), a class and
  `+0x9A` = the slot's player number.
* **Gutted: the match branch of the player setup.** `sub_140270EB0` in manager modes 7/8 only calls
  `sub_140270C80`. PSP `0x08989878` also set the local player to kind 3 (name into A[0] `+0x10`, `+0x9A/+0x9D/+0x9E`
  from the match info) and each remote player to kind 4 (remote flag, the sender's name and body colour, and ally flags
  when its payload is 5 or its team matches, opponent flags otherwise).
* **Crash trap: the prize sync.** `Prize::CCommandPrizeManager` vfunc 1 (`0x1401D0810`, vtable `0x140643F30`) runs
  `0x1401CEF10`, `0x1401CF720` and `0x1401CFFC0` whenever library flag 0x80 is set. The port folded their buffer to
  address 0: they read `[player number + 0xCC]` (the number is used as a pointer) and write `[0xC4]`/`[0xC8]`, so the
  first network-match frame with a prize manager would crash. A scan for player numbers used as pointers found only
  these three. The other code gated by flag 0x80 is safe (`0x1401ED380` builds the network-id table `0x150FA0788` at
  map load, `0x1402EBB60` registers ids in it).
* **The terminal writes 1 player** (`+0xBC`) when the lobby's online bit is clear, 3 when it is set; the arena uses
  that value (match info `+4`) as its number of player slots.
* **The host block.** The PSP's receive routine (`0x088C4D90`, per channel-A packet) copies the packet into the
  sender's slot, stamps the slot's clock, copies its profile, and, **when the sender is the match host**, also copies
  the host's `+0x44..+0x93` (0x50 bytes: phase, sub-step, the host's settings and timer) into the receiver's own
  A[0]. Only the host's arena writes that block (`sub_140355090` when `+0x60` bit 2), and every player's arena reads
  it from A[0]: the setup step (`sub_1403545F0`) waits until each present buffer has `+0x98` = `+0x44`, joiners
  take the host's timer from A[0] (`+0x54`, `sub_140353E80`/`sub_140353B40`), and phase 3 creates a remote player
  only while its buffer shows the host's phase 3–5 at `+0x44`. Without the copy a joiner stalls in setup and the
  host never spawns the joiner.
* **Match-mode entry** (PSP `0x088C48AC` → `NetPdpA_Create`) clears all six channel-A buffers and every slot's
  packet stamps, and puts the local profile in slot 0. `NetPdpA_Send` refreshes A[0] `+0x10` (the name) and `+0x05`
  (the name option; the name lookup `sub_1401AD420` shows a placeholder for a buffer whose `+0x05` is 0).
* **Character models:** phase 3 checks `sub_140279850(class)` (the class's model resource, names at `0x140818BB0`)
  before creating a remote player and stops the match with `0x1C008001` if it is not loaded.
* *(runtime, 2026-12-22, second test)* The joiner's game never had the hub (menu step 0 all along, §13), so its
  centre circle could not be lit or used; joining through Mirage Link's button worked (accepted at once), but the
  joiner could not step into the circle, the recruiter's start took only joiners in the circle, and the match started
  solo. The arena part of a two-player match has therefore still not run.
* *(runtime, 2026-12-22, third test)* The start ran on both sides: handshake (phase 1), setup and sync (phase 2, steps
  1–5) and the map change, with the host found on both sides and the host block copied. MirageNet then ended the match
  because the arena object was gone for the map change, stopped the library on both sides, and each game ran its own
  (offline) match. The joiner also lost all input (§13).
* **The arena object is rebuilt in the arena room.** `0x150FA0758` is cleared by the object's destructor
  (`0x1403502C1`/`0x140350378`) when the map changes. In the arena room the player manager (`sub_14026A260`) sets mode
  8, creates a new `CNetGameArena` (`0x14026A493`, `sub_140350E60`) and sets it up with `sub_140354D90`: online (the
  network-game flag) phase 3, payload kind 5 (`+0xA9`); the lobby's launcher uses `sub_140354E60` (phase 1, payload
  4). After the match the arena room's object goes away and the lobby is rebuilt; its constructor copies the
  network-game flag into its online bit (`0x14034ADD9`), and menu step 12 then takes it online by itself (online state
  1, step 13). MirageNet keeps the match running while there is no arena object and ends it when a lobby is back (or
  after the player left world 15, or 90 s without an arena); it clears the network-game flag as the arena room's
  object goes, so MirageNet's own lobby flow takes the lobby online.
* **Mixed characters are the arena's own.** Phase 2 step 3 (`sub_1403545F0`) collects every present player's class
  code (`A[i]+0x9B`) into the match info's class mask (`0x150FA0550+0x1D1`), their keyblades (`+0x1C8`, count
  `+0x1D0`) and their decks' commands (`+0x18…`, count `+0x1CE`); step 5 sets the player manager flag `0x20000000`
  (`0x150F9EE48`) and changes the map. At the arena room's load the player resource loader (`sub_14027BB90`, PSP
  `0x08998A9C`) sees that flag and runs the match preload `sub_14034F270` (PSP `0x08A40CEC`): the stage (`p10lobby`,
  `p10vsteam`, `p10vssolo`, `p10arena`, table `0x140818D30`), the base model of every class in the mask (`p11base`,
  `p12base`, `p13base`, table `0x140818BB0` by class), every keyblade and every command, other players' commands into
  their own areas. All loads go through `sub_14011FD30(0x4350, name, 0x8FC, 0)` (PSP `0x08843400`), which queues
  `<name>.arc`. Phase 3's model check (`sub_140279850`) therefore passes for any character in the match. The lobby
  loads only the local character (PSP the same); MirageNet loads another player's character there with the same
  loader before letting the presence loop spawn them (`CharacterModels`).
* **Enemies are shared through channel A, and the code survived.** `Enemy::CEnemy` vfunc `0x198` (`sub_1402DA350`)
  writes the enemy's record into A[0] when the enemy has a network handle (`+0x1D8`, from the network-id table built
  at map load while library flag 0x80 is on): the index comes from the enemy manager's counter (`+0x6C`, reset every
  frame by its update `0x1402DDCD0`; PSP `+0x48`), the count goes to `+0x20C`, and each 0x24-byte record from `+0x210`
  holds the handle, target handle, change count, velocity, position and rotation ×100, HP (`+0x1C`), motion, state
  index (`+0x1F`) and flags (`+0x22`). Vfunc `0x1A0` (`sub_1402D6DA0`) reads the others' records
  (`sub_1402D4380`: a fresh buffer, age ≤ 300, `+0x02` not 1/3): an enemy that is not the network master (`+0x206`
  bit 0, set by the scripts' `SetNetworkMaster`) takes position, motion and state (`GotoStateIndex`), and every enemy
  takes the lowest HP any player reports. After 600 frames without a record it becomes master only if the library's
  host flag is set (`0x1401AD6D0`, PSP `Net_IsGameMaster`). The scripts choose the master with `IsNowGameMaster`.
  On PC that answered 1 everywhere and nothing set the host flag (`0x148F88058`; the PSP's `NetPdpA_Create` set
  IsGameMaster for the recruiter), so every player ran their own enemies. MirageNet sets the host flag for player 0
  at the match-mode entry and patches `IsNowGameMaster` (`0x1402CB004`) to answer the host flag during a network
  match and 1 otherwise.
* *(runtime, 2026-12-22, fourth test)* With the network kept on through the map change, both games loaded the
  arena room (its sky was drawn, the pause menu worked) but no match object and no player ever appeared; Mirage Link
  showed "no player object" for 47 s on both sides.
* **The arena room's match object, PC vs PSP.** The player manager's constructor (`sub_14026A260`) builds it in world
  15 outside the lobby: mode 8, `sub_140350E60`, `sub_140354D90` (mode 7 and `CNetGameVSMode` for type 0). The PC
  does that only when the library's "network on" flag is clear (`0x14026A40B`: `sub_1401AD710` = flags & 0x80, then
  `jne` past it) and the match-load flag `0x20000000` is set; the PSP (`0x08987C40`, `0x088C601C`) built it when the
  network was on, or else when that flag was set. The HD port kept only the solo arena. In match mode the scene
  set-up's player spawn (`sub_14026AD90`) returns at once (it needs the match-load flag clear); the match object's
  phase 3 (`sub_140352660`) clears that flag, spawns the local player in the waiting pose (state 0x1C), creates each
  remote player and starts phase 4 once everyone present is in the waiting pose (`A[i]+0xC4`). So without the match
  object nobody spawns. MirageNet points the `jne` at the match branch (`0x14026A412`), which restores the PSP's
  condition; with the network off the solo check that follows is unchanged.
* **Prizes online.** With the network on, `sub_1401CF250` and `sub_1401D0290` don't create an enemy's prize (HP orbs,
  munny, command prizes) but queue a `CMD_PRIZE_CREATE_ENTRY` for the prize manager's network sync, the only code
  that empties that queue. With the sync skipped (the crash trap above) no prize would appear online and the queue
  would grow, so MirageNet makes both create the prize locally (`0x1401CF27F`, `0x1401D02BD`): each player gets
  their own, as in single player. In versus they are shared (§27).
* **Arena phases:** `+0x80` is 1 (handshake), 2 (set-up and sync), 3 (arena room: spawn), 4 (rounds), 5 (results), 7
  (stopped with a message, `sub_1403540F0`, e.g. `0x1C008001` communication error); the dispatcher has an empty case
  6 that nothing sets. The host writes its phase into the host block (`+0x44`).
* **Other match payloads:** channel A's `+0x01` is 4/5 for the arena, 1/2 for the race (`0x14035FBE5…`), 6 for the
  Command Board (`0x140396F90`) and 7 for versus (`0x140359337`). In an arena match MirageNet now takes only 4 and 5,
  so a member who left (an empty buffer) stops being stamped and their arena notices it as on PSP.

**What MirageNet does:** the recruiter's state 2 announces the match (session events, `MatchWire`), accepts joiners
and, when the recruiter confirms in the circle, sends the member list with player numbers (recruiter 0, joiners in
join order) to everyone who joined (their game steps them into the circle) and starts through `sub_14034EF90`.
At the library's match-mode entry it clears channel A and the stamps, and every host packet refreshes the host block
in a joiner's A[0]. Mirage Link's *Join* calls `sub_14034DD90`;
on acceptance MirageNet does what state 3 did. At the start both sides set the lobby's online bit, the network-game
flag and library 0x18; at 0x13 they write the numbers and count and request mode 3 (0x1B), so the game's launcher
runs, and the recruiter takes the host flag (`IsNowGameMaster` answers it). The arena room builds its match object
with the network on (the PSP's rule, restored), and prizes are created locally. Channel A then keeps flowing (every
arena packet stamps the slot's clock) through the map change until a lobby is back, the members sit in net slots 1–2
(and keep them through a pause in their packets; when a member is gone, and how one comes back, is in §22),
the player setup is completed for players the arena creates, and the prize sync is skipped. A joiner's circle entry
does not keep the input lock. At the end the numbers, host flag and my match number are reset and A[0] is emptied.
Recruiting anything but an arena match, or nobody having joined at the start, falls back to the solo start.

## 13. The game's own windows and the lobby's reactions (in-game UI)

What MirageNet uses to talk to the player inside the game, in its own windows (`GameUi`). Mapped 2026-12-22.

* **Messages** are `@CTD`-style resources (type 0x1A) found by id range (`+0xB0..+0xB4`); `sub_1401B3D80(id, line)`
  and `sub_1401B3750` return a pointer into the file (12-byte entries: id, text offset, style index into 32-byte
  styles) and leave the entry, file and style in `0x150F8B3B0/3A0/3A8`. Ids pack a two-letter category from the
  32-entry table at `0x140810810`, a number and a line (`sub_1401B3630` parses "XXnnnmm"). `sub_1401B3E30` returns
  the plain ASCII string `"(NO DATA)"` for an unknown id, so the text renderer draws ASCII as is.
* **Layout text:** `sub_1401A8170(window, element, message id, ...)` sets an element from a message;
  `sub_1401A8330(window, element, char* text, ..., format argument)` sets it from a raw string (about 500 callers:
  names, numbers).
* **Message box** (layout `iwr_00`): `sub_1401B4490(type, message id, char* text, lock, delay, yes first)`, a wrapper
  that returns 0 while another box is open (state `0x140810910` ≥ 0), else `sub_1401B4590`. Type 0 has no buttons,
  1 is OK, 2 is Yes/No. A non-null `text` replaces the message's text (element 0x5B). `lock` takes input focus and
  stops the player (flag 0x1000) until it closes. The update `sub_1401B3F20` moves the cursor `0x150F8B3D5` (0 = Yes)
  and closes through `sub_1401B44B0`, which clears the handle `0x150F8B3B8` (`sub_1401B4900`: no box open).
* **Info banner** (`CInfoWnd`, layout `info_00`): `sub_1401B5880(id)` → `sub_1401B5AB0` loads the message's text
  pointer into `0x150F8B590` and (re)starts the banner, whose update `sub_1401B5C20` draws whatever that pointer
  points to a moment later. The lobby itself uses message `0x1C008200` this way when you step out of the circle.
* **Terminal menu:** the PSP's `MENU_TERM.ELF` overlay was compiled into the exe (the opener `sub_1403EE940` still
  "loads" `menu_term.elf` by name). The classes are all there (`CTerm*`, vtables `0x1406795B0..0x14067B460`), but the
  PC terminal page `CTermTop` (`sub_14043B0E0`) goes straight to "new match" (`CTermNewTop`) or the current match's
  details (`CTermListDetail`); the PSP top menu's buttons (`CTermTopCmd`, ctor `0x14043AC50`) and the list of open
  matches (`CTermList`, `CTermEventListBtn`) are never created. Joining is therefore restored at the centre circle
  instead (below), with the game's message box asking the question.
* **The hub's gimmicks are map objects.** `sub_1401DE840(name, n)` does not create anything: it returns the id of the
  n-th *active* gimmick (`+0x190` bit `0x20000`) whose name starts with `name` (5 characters, `+0xF0`), from the
  gimmick manager `0x150F8CC20`. Menu step 5 (after the arrival pad) and step 11 (back from a match) look up the
  terminal `g10vs00` (`+0x80`), the centre circle `g11vs00` (`+0x7C`, then deactivated), the transporters `g12vs00`
  (`+0x88`, the second one) and `n13ex00` (`+0x8C`). Before that (step 0) the lobby holds no ids, so it can neither
  light the circle nor react to it. Going online moves the player to the hub's spawn point (online state 4), so
  MirageNet looks the gimmicks up itself when a player goes online at step 0.
* **The pad's lock mask** `0x148F6499C` (word): while any bit is set, the pad accessors (`0x1400EC980…`,
  `0x1400ECCD0`, `0x1400ECD90`, `0x1400ECDC0`) read every button and stick as released. `sub_1400ECEF0` sets bits,
  `sub_1400ED030` clears them, `sub_1400ECBF0` (boot only) resets the pad. Bit 2 comes and goes with events
  (`0x1401CC1C9`/`0x1401CBE8F`). Bit 4 is "a menu is open": the menu openers `sub_1403EEB00` (terminal, task
  `0x19A28`) and `sub_1403EF370` set it together with the menu flag `0x150FB4FA0` (read by `sub_1403EF360`), and only
  the menu's close `sub_1403EEF60` clears it. The PC's centre-circle entry `sub_14034F8F0` also sets bit 4 (the
  PSP's, `0x08A3B1C4`, did not: it made the circle's command "leave", `0x14D`): the recruiter's and solo player's
  start question (a menu) releases it on closing, but a joiner gets no question, so a joiner stepped into the circle
  kept every button dead, through the match and back in the lobby (third test). MirageNet releases bit 4 after a
  joiner's circle entry, and in world 15 whenever it is set with no menu, no message box and no recruiter or solo
  player waiting in the circle. `0x150FB4FE8` is a different word (pause-menu locks).
* **Reactions:** each frame the gimmick manager (`sub_1401DEAB0`) picks the nearest gimmick with `+0x190` bit
  `0x20000` (and bit 2 clear) whose squared range `+0x1C0` holds the player, and the player copies it into `+0x46C`
  (`0x140264B2D`); the prompt shows that gimmick's command `+0x1C4`. The lobby resets the circle to range 9.0 with
  command `0x14C`. `0x150FB4FE8` is not a reaction lock but the pause-menu lock (bit `0x10` set during warps and in
  the circle).
* **Lobby reactions:** the player's reaction id (`+0x34C`) is dispatched at `0x140251BD9` through the tables at
  `0x140251EE0` (bytes) and `0x140251EB8`: `0x14A` terminal (`sub_14034F790`), `0x14B` transporter / go online
  (`sub_14034F9F0`), `0x14C` enter the centre circle (`sub_14034F8F0`), `0x14D` leave it (`sub_14034F7D0`). A gimmick
  offers its reaction while `+0x190` has bit `0x20000`, with the id at `+0x1C4` and the range at `+0x1C0`;
  `sub_14034B9A0` lights the centre for a new match with `+0x190 |= 0x20000`, `+0x1C4 = 0x14C` and the script message
  `NotifyLobbyLightingOfCenter` 1 (`sub_14034BB50` turns it off with 0). `sub_14034F8F0` refuses anyone whose match
  state is not 1, 2 or 4, so MirageNet routes the call at `0x140251E0F` through its own check and offers the join there.
* **The lobby's menu machine** (`+0x6E`) idles at 6 after arriving (0 → 2 → 4 → 5 → 6) and at 0 after a transporter
  (6 → 7..10 → 0); the first two-player test (2026-12-22) waited for 0 and never offered the join.
* **The info banner is a one-line ticker.** It scrolls a long line sideways; a second line (`\n`) is drawn squashed
  under the first and cut off by the bar (fifth test, 2026-12-22), so `GameUi.Info` always sends one line.

## 14. Command Styles in network matches

Mapped 2026-12-22 after the fifth test, where both games froze at each player's first Command Style change.

* **The agreement.** A style change by the local player (`sub_140286380`; PSP `0x0898B6A4`) stops the world in
  sub-state 1 (`sub_14026CAD0(manager, 1)`), loads the style's files (`sub_14027BF20`), and after 30 frames, in a
  network game (`sub_14034DD50`), waits in sub-state 3 until `sub_140270C20` answers non-zero: that copies the
  player's token `+0x744` (style table byte 7, `0x140814907 + id * 0x18`) to `+0x745` and compares it with the
  player manager's table `+0x1C8 + number` (PSP `+0x140`). Manager flag `0x80000` or a player without a number skips
  the wait. Only sub-state 4 restarts the world (`sub_14026CAD0(manager, 0)`).
* **Who fills the table.** Each game's copy of a remote player shows the change (`sub_140270850` when its state
  block's token `+0x8B` changes, then `sub_1402702E0`) and, once the files are loaded (`sub_14011FB90`), writes the
  token to its manager's table at the sender's number. Every writer copies that table into its state block
  `+0x88 + k` (buffer `+0x11C + k`) for each player k of the match (`netinfo +4`), then its own token at `+0x11F`
  and its own `+0x745` at `+0x88 + number` (PSP writer `0x08989DE8`). The arena (`sub_140353B40`, PSP
  `0x08A45FE8`) reads its own entry `+0x11C + my number` from every live player in the match (A slot `+0x01` = 5,
  packet age under 600) and sets the table entry to the token only if all of them sent it back, else 0.
  MirageNet's writer lacked the table copy, so nobody ever confirmed and the world stayed stopped. `StyleSync` also
  confirms a change itself after `[Arena] StyleWaitMs` should the others still not answer.
* **Resource groups.** The PSP gave each player a group of their own in the Mirage Arena (`0x089979E0`: with the
  mode `0x08B5AB80` not 0x1388, net id 0/1/2 -> `0x14B4`/`0x1518`/`0x157C`; the mode is set to 0x8FC in world 15
  by `0x08998B48`). The PC stubbed the getter (`0x14027AFC0`: `mov eax, 0x13EC; ret`, called by `0x14022DDF1`,
  `0x140260A2F`, `0x14027087A`, `0x14028A9A7`, `0x14028B591`) and inlined 0x13EC eight times in the loader
  `sub_14027BF20` (`0x14027BF52` … `0x14027C138`), whose 5th argument is still the player's net id (all six
  callers). The resource manager still maps those groups to pools 11..13 (`sub_14011C8C0`). With one group, a
  remote player's style change killed the effects (`sub_1401311C0`) and freed the files (`sub_140119120`) of the
  local player's style, and the end of theirs killed the local style's effects (`sub_140270850`). `StyleSync` makes
  the getter answer from a table (net id 0 and outside network games: 0x13EC) and the loader use the getter.
  (A file that was released but is still cached, group 10000 and up, moves to the group that asks for it again,
  `sub_140115610`; a file in use elsewhere stays where it is.)
  *(runtime, sixth test)* Loading into the PSP's groups crashes the PC: the loader thread died two seconds after the
  host's style change (access violation at `0x1400E96F4`, `mov rbx, [rsi+0x18]` with `rsi = 0x9C00`, while opening
  `arc/pc/xcs06vx.arc`); those groups' pools (11..13) are not set up on PC (§20 explains the bad pointer). Since then
  everyone shares 0x13EC again. Groups of their own inside pool 3 would not do either: the placement pass cannot put a
  growing group in front of one that is in use, and the HD textures of a file loaded twice are found by its name alone
  (`sub_1405279E0`), so freeing one copy would take the other's.
* **Files stay while someone else uses a style** (eighth test's fix; not yet confirmed in-game). While any other player
  of the match has a style token (`+0x744`/`+0x745`) or is in state 0x19, the getter answers `0x13ED`, a group nothing
  is ever in, and the loader ends and frees that one; it still loads into 0x13EC, behind the files that are there.
  Lookups fall back to all groups (`sub_14011ACA0`), so nothing else notices. With nobody else in a style, the next
  change cleans up as the PC does. A style's files take up to 0.4 MB, all of them about 5 MB; §20 makes the room.
* **Show/hide (corrected, see §17).** The PSP reader called `0x08927E7C(1, 1, 1, player, 1)` after creating a remote
  player's weapon; the PC's `sub_14021FBF0(player, 1, 1.0, 1.0, 1.0)` only records the mode in `+0x190` bit 0 and
  starts a fade. Calling it made the lobby's other players see-through (sixth test), so MirageNet doesn't.

## 15. The in-game Mirage Link: a window and the pad

* **Window:** a message box of type 0 (`sub_1401B4490(0, ...)`) has no buttons and its update closes it only when
  the flag `0x150F8B3D6` is set (then states 3 → 5 and `sub_1401B44B0`); `sub_1401A8330(handle, 0x5B, text, 0, 0)`
  replaces its text while it is open and element 0x5A is its title. The box state `0x140810910` is 0..2 while it
  opens or is open.
* **Text size:** the game formats window text into 0x200-byte buffers, and the setter `sub_1401A8330` reserves 0x230
  bytes of stack (ASSUMPTION: it copies or formats the text into one such buffer; not traced). MirageNet's window text
  is game text of at most 0x1F0 bytes plus its NUL (`GameUi.PanelTextBytes`), and `LinkPanel` cuts each line on its
  game text, where an ellipsis (U+2026) is three bytes, so a page of six 44-byte lines stays near 270 bytes.
* **Pad state** (PSP button bits: Select 0x1, Start 0x8, Up 0x10, Right 0x20, Down 0x40, Left 0x80, L 0x100,
  R 0x200, Triangle 0x1000, Circle 0x2000, Cross 0x4000, Square 0x8000; the left stick adds the same directions
  shifted by 16): pressed `0x148F64930`, new presses `& 0x148F64934` (`sub_1400ECD90`), released `0x148F64938`,
  auto-repeat `0x148F6493C` (`sub_1400ECD40`), all read as 0 while the lock mask `0x148F6499C` is set. The confirm and
  cancel buttons are the words `0x1408221C0` and `0x1408221C4` (`sub_140547C70`, `sub_140547C60`).
* **Keyboard:** the exe has no message loop of its own (no `TranslateMessage`/`PeekMessage` import), so typed text is
  read with `GetAsyncKeyState`/`ToUnicode`, only while the game's window (`0x1510DE358`, `sub_14053ACD0`) has the focus.

## 16. Enemy network handles

Mapped 2026-12-22 after the fifth test showed "enemy records mine 0" on the host for the whole match.

* The object factory `sub_1401D81F0` picks a manager by the name's first letter (`b` boss and `m` monster ->
  `0x150F8C3F0`, category 9; `g` gimmick -> `0x150F8C3F8`, 4; `n` NPC -> `0x150F8C408`, 7), creates the object, asks
  the manager for a network handle (vfunc 0x18) and hands it to `sub_1401D72F0`, which registers it in the network-id
  table (`sub_1403586D0`, which needs the table `0x150FA0788` to exist and skips 0) and stores it at `+0x1D8`.
* The enemy manager's vfunc 0x18 (vtable `0x140655978`, `0x1402DD050`) is stubbed on PC: `xor eax, eax; ret`. So no
  enemy had a handle, `sub_1402DA350` (vfunc 0x198, the record writer) skipped every enemy and the others' copies
  found no record (`sub_1402D4380`).
* The game's other handles say the format: player word (`sub_1401AD4C0(0)`, `0x148F88068`) << 28 | object category
  (`+0x28`) << 24 | an index (prizes `0x1401CF02C`, players `0x140270E76`; a fixed gimmick `0x1402EBC6F`). The reader
  compares only the low 28 bits, so every game gives the same enemy the same index and category and its own player
  word on top. `EnemySync` patches the stub to answer that in network games (with the table present).
* **The index** is the round and the enemy's place in that round's layout file, so it does not depend on what a game went
  through before. (Counting the enemies since the match started, as at first, goes wrong for good after one skipped or
  repeated wave.) A round's enemies come from a layout file (`@OLO`): `sub_1401F1FD0` counts all its `m` and `b` objects
  into the manager's `+0x5E` up front, so a round never ends between two waves. The factory stores the layout entry at
  the enemy's `+0xA0` before it asks for the handle. The loaded layouts are a list at `*0x150F9EC10` `+0x38` (`+8` first
  node; node `+8` next, `+0x28` file); a file has `+0x30` groups at `+0x34` (32-bit pointer, `sub_14053F640`), a group
  (0x30 bytes) `+0x28` objects at `+0x2C`, an object 0x50 bytes. Index bits 0–9: the place; 10–15: the round; 16–21: the
  number of objects in the file (two can be loaded at once); bit 23 instead of a place for enemies without an entry,
  counted within the round. The id table is a hash with chains and has no limit an index could reach.
* **Nobody writes "no enemies left".** Every living enemy writes its record; after the last one the old number stays in
  the buffer. The manager (`*0x150F9F118`) counts the writers of a frame at `+0x6C` (its own update, task list 8, sets 0
  before the enemies in list 9 write), so `EnemySync.Stamp` sends 0 when that is 0. `+0x64` is the manager's clock, which
  stands still while the game is paused (`+0x58` bit 0 freezes the enemies between rounds); its low byte goes out in the
  buffer's unused byte `+0x06`, which is how the others tell a paused game from a slow connection.
* The writer and reader run around every enemy's state update (`0x140003A40` and siblings: vfunc 0x198, the state,
  vfunc 0x1A0). The reader skips a buffer whose `+0x02` is 1 or 3 and records older than 300 frames.
* `+0x02` is a local mark, not something the sender says: the arena (`sub_140350B60`, PSP `0x08A463B0`, the same
  logic) sets it to 1 in every other player's buffer once per frame, and senders write 0 (`sub_140355090`). MirageNet
  copies the whole received buffer in again before the game's update, so the reader sees 0.
* *(runtime, seventh test)* Both copies counted the same number of living enemies for 178 of the 185 seconds of the
  rounds and never differed for more than 0.8 s, 49 enemies each.

## 17. Drawing remote players

* **Opacity.** `sub_14021FBF0(object, mode, from, to, time)` stores the fade (`+0x58` from, `+0x5C` to, `+0x60`
  duration, `+0x64` left), sets `+0x194` bit 1 (fading) and records the mode in `+0x190` bit 0 (also tested by
  two player toggles, `0x140291E40`/`0x140292030`, and weapon code such as `0x140292EB8`; the game shows a player with
  `(1, 1.0, 1.0, 1.0)` and hides one with `(0, 0, 0, 1.0)`, `sub_1402175A0`). The fade step (`sub_1401D1FE0`, also at
  the end of `sub_1401D5EC0`) counts `+0x64` down by the frame time `+0x20` and writes the model's (`+0x70`) opacity
  `+0x8C`; `sub_140299880` sets the same opacity directly (with model `+0x40` bit 1).
* *(runtime)* In the fifth test the lobby showed the other player and the arena did not; in the sixth, after
  MirageNet called the show routine for remote players, the lobby lost them too: remote players apparently never run
  the fade step. MirageNet no longer calls it, keeps a remote match player's model opaque unless the game fades it
  out (`PlayerSync.KeepMatchPlayerDrawn`), and logs both players' drawing state 2 s and 15 s after a remote player
  appears ("PlayerSync: drawing of net slot ...").
* **What leaves a model out.** The draw routine `sub_140105B20(model)` clears bits `0x70000` of model `+0x40` and sets
  `0x10000` (not drawn) when bit 0 is set, the opacity `+0x8C` is 0, the hidden-part mask `+0x44` covers every part
  (table `0x140636F60`), or `sub_140104DE0` finds nothing visible; `0x20000` when `+0xF0` is 0; `0x40000` when off
  screen. `sub_140104DE0` multiplies the colours `+0x80`, `+0x90`, `+0xA0`, the **body colour `+0xB0`** (0xAABBGGRR,
  unless it is the neutral `0xFF808080`) and up to three group colours (`sub_1401EE010`), then the per-part opacities
  at `+0xF8`; a result of 0 means not drawn.
* **The arena's invisible bodies.** The body colour is the player's own character colour (save block `+0x2534`,
  `sub_14041D980`). The PSP's player setup (`0x08989878`) wrote it to B[0] `+0x0C` in the lobby **and** to A[0]
  `+0x0C` in a match, and took the sender's word for a remote player's model in both. The PC's setup only has the
  lobby half; MirageNet had restored the reading half for matches but not the writing one, so every remote arena
  model got colour 0: alpha 0, not drawn, while the keyblade (a model of its own) showed. *(runtime, seventh test:
  remote kind 4, opacity 1.00, flags `0x00010000`, on both copies; in the lobby both players' flags were alike.)*
  `PlayerSync.Pack` now sends the colour in both modes, and a received colour that is not opaque is ignored.
* **Controllers.** The game reads pads through XInput, DirectInput and Steam Input (`SteamInput006`). A PS5 controller
  goes through Steam Input, whose actions need not include the PSP Select button, so the in-game Mirage Link also
  opens from the lobby terminal's reaction command, and MirageNet logs any button bit it does not know.

## 18. The bonus challenge and the results screen

* `MirageArena::CBonusMgr` (object pointer `0x14083E6F8`, constructor `sub_1400D1DA0`) copies 16 entries of 16 bytes
  from `MABonusData.mbd` to `+0x0C..+0x10B`, one per arena battle; for the first, type at `+0x10` (also picks its texts; 0
  and 1: at most the goal, 2..4: at least), goal at `+0x14`, payout in percent at `+0x18`. The counters are `+0x08`
  and, for type 1, `+0x10C`/`+0x110`.
  `sub_1400D28F0(type, ...)` counts, `sub_1400D2650` tells whether the goal is met, `sub_1400D1FA0` gives the medal
  multiplier, and `CArenaResultTop` (`sub_14042F960`, `sub_14042F2A0`) shows them and pays the medals.
* The entry is chosen by the dword `0x14080E088`, which the exe initialises to **16**, one past the table. Its only
  writer is the recruiter's start (`sub_14034CD40`, `0x14034CE96`: lobby `+0xBD`, the battle's index). A joiner starts
  through `sub_14034CB20` instead and kept 16 (or the battle of an earlier match), so the counters were read as an
  entry. *(runtime, seventh test: the joiner's results showed "Times Healed 1 / -1040461440", "Bonus x19123176.00"
  and 9999 medals; the host's 2/5, x1.50 and 75.)* `MatchNet.BeginMatch` stores the index for everyone.
* The same index is used unchecked for `ArenaData.bin` (`sub_140355590`), so `MatchWire.ValidSettings` refuses a battle
  above 15 from the network.

## 19. Combat fields, group commands and reviving

Mapped 2026-12-24 after the eighth test: the ally ring stayed full on both copies, and a Trinity Limit showed its circles
only on the host, with no way to join. The network handlers for all of it are intact on PC; they read values the missing
writer never sent.

* **The rest of the writer** (PSP `0x08989DE8`; buffer ← PC player [PSP player]). `+0xAD`/`+0xAE`/`+0xBF` ← save status
  `+0x37`/`+0x31`/`+0x33`. `+0xBA`/`+0xBC` ← health `+0x4A0` and maximum `+0x4A2` [`+0x390`/`+0x392`]; the reader writes
  both back, and `CGameCockpit`'s rings (`sub_1403560C0`) read them through vfuncs `+0x78`/`+0x80`. `+0xBE` ← attack
  strength `sub_140219FE0`. `+0xE0` ← reaction command `+0x1C4` [`+0x164`]; the reader also sets its range `+0x1C0` to 9
  or 0. `+0xE2` ← `+0x742`. `+0xE3` ← `+0x696`. `+0x10A`/`+0x10C`/`+0x10E`/`+0x10F` ← `+0x5D4`/`+0x5D8`/`+0x5D6`/`+0x5DC`.
  `+0x114` ← `+0x600` (state 0x1E: `+0x548`). `+0x118` ← attack `+0x5A8`. `+0x11A`/`+0x11B` ← `+0x638`/`+0x639`. `+0x13F`
  ← `+0x6E4`. `+0x13E` ← the number `+0x740` of the target `+0x464` if it is a player (`*(int*)(object + 0x28) == 1`;
  flag `+0x320` bit 29 says so), or of the action's target `+0x46C`.
* **Attacks.** `sub_14026DF60` looks the swing's data up in `PAtkData.bin` (889 entries of 0x28 bytes, `sub_14026B950`)
  by `+0x118`: without it every ordinary combo ran on entry 0. Spells, projectiles and thrown keyblades are replayed by
  `sub_140217AA0`, once for each step of the counter `+0x11A`, with the kind in `+0x11B`. In the arena (manager mode 8)
  a remote player's hits count as strength 1 except for healing; enemy damage goes through the enemies' own records.
* **Group commands.** A running one is an object of 0xA0 bytes at manager `+0x1B8` [`+0x134`], made and removed by
  `sub_14026C8F0`: centre and rotation `+0x00`, members' positions `+0x10 + 16n`, target `+0x58`, owner handle `+0x6C`,
  member handles `+0x80 + 4n`, timer `+0x8C`, command `+0x90` (0xDD Unison Rush, 0xDE Voltage Stack, 0xDF Trinity Limit,
  0x142), phase `+0x92` (1 made, 2 waiting for others, 3 running … 6 over), lined up `+0x93`, member states `+0x94`,
  member count `+0x97`, strength `+0x9A`, owner's number `+0x9B`. The buffer carries it at `+0x120` (centre and rotation
  ×100), `+0x128` command, `+0x12A` owner, `+0x12B` phase, `+0x12C` lined up, `+0x12D`…`+0x12F` member states; without
  one, command 0 and owner 0xFF. The game itself writes the members' positions at `+0x134`…`+0x13A` through player
  `+0x750`. The other games make their copy from it (`sub_14026EAF0`), put up the prompt to join while it waits
  (`sub_14026BF60` → `sub_1402790F0`), and a joining player enters state 0x1D (`sub_140273990`, `sub_14026F1F0` on the
  others' side). Network games wait 180 frames longer (`sub_14020EFF0`).
* **Reviving.** A player without health is in state 0x0F (`sub_14023CFC0`): from step 5 they offer reaction 0x149, and
  while a player whose motion request is 0x149 and whose target number is theirs keeps pressing, each press adds 5 to
  their gauge `+0x742` until it passes 100. The helper's `+0x742` is 1 for the one frame of a press (`sub_14025A840`);
  the fallen player's game clears it in the received buffer once counted, so a packet must be written to the slot once,
  not every frame. The PSP's reader showed message `0x1C008202` when an ally started offering it. The arena is lost when
  every player is down (`+0xD4` bit 29).
* The reader's side is `PlayerSync.Unpack`; values outside the command table (635 rows at `0x140814900`), the attack
  table, the projectile table (`BltData.bin`, 152 entries of 0x14 bytes, `sub_140300F90`) or the four group commands are
  cleaned first (`PlayerSync.CleanCombat`).

## 20. Resource memory: pools, groups and who may load what

* The game keeps loaded files in one static block, `0x14086A440`…`0x148A6A440` (136 MB). A file belongs to a **group**;
  `sub_14011C8C0` maps groups to **pools**: 0 up to 0x8FB, 1 up to 0x95F, 2 up to 0xA8B, 3 up to 0x144F, 4 up to 0x1459,
  then ten groups each for 5…9, 10 up to 0x14B3, 11…13 for 100 each from 0x14B4, 15 from 10000 (released but cached), and
  16 for negative groups (allocated from the end of the block downwards; menus use −200). Tables: bases `0x148A6A440`,
  sizes `0x148A6A4D0`, used `0x148A6A560`.
* The placement pass `sub_14011B9A0` runs with every load. It walks the files in order of group (new ones go behind
  those of the same group, `sub_140118460`), packs what is not in use (`+0x14`) and leaves the rest where it is. Once a
  map is loaded the layout is **fixed** (`0x148F7E310` bit 0, `sub_14011B8D0`): pools keep their base and size, and the
  pass stops at the first file that does not fit or that a file in use is in the way of. Files after that point keep no
  or an old address, and the loader writes there. That was the sixth test's crash: pools 11…13 have size 0.
* `sub_14011C1E0(pool, bytes)` sets a size before the layout; the PC sets pool 3 to 0x300000 and 4 to 0x180000 for every
  map. The PSP (`0x0883E550`) also set 5…10 to 0x34000 each in the Mirage Arena lobby and 11/12/13 to
  0x78000/0x68000/0x68000 in the arena, one per player. *(dump of the sixth test: pools 0 and 1 use 9.3 MB, pool 3 is
  empty at the start of a match, about 110 MB between pool 4 and the negative groups are free.)*
* `ResourceRoom` patches the size setter `sub_1400E3F20`: in world 15, pool 3 gets 8 MB, pool 5 1.5 MB (others'
  keyblades, groups 0x145A…0x1463) and pool 6 2 MB (others' characters, 0x1464).
* The game keeps track of at most 0x3FF files (`sub_140118460`; count at `*(0x148F7DC10) + 0x50`, 577 in the dump). Beyond
  that a load fails, so MirageNet stops keeping or adding files at 850.
* **Keyblades.** A weapon's model is resource type 4 by the names at `0x140819060`; `sub_14027C170(id, group)` requests
  its file (names at `0x140818E70`, ids 1…0x3C), `sub_14011F6A0(0, 0)` starts the loader and `sub_14011FB90` says whether
  it runs. The arena's preload loads every player's keyblade; in the lobby `KeybladeModels` asks for them. The local
  player's own change (`sub_140295AF0`) loads into group 0x1450 after freeing it, and waits as long as anything in it is
  in use, which a remote player holding the same keyblade keeps up for good. While others are in the lobby, its getter
  `sub_14027AFD0` therefore answers with the next unused group of pool 5.

## 21. Long frames: how one hitch froze a game

Mapped 2026-12-24 after the ninth test: the second copy stood still for 25 seconds and lost its place in the match.

* The mover of the other players, `sub_14026FF90`, sets the transform's velocity (`+0xB0`) to (received position
  `+0x760` − position) / budget, the budget `+0x774` clamped to 1…8. `sub_1401E3B90` then moves the body by velocity ×
  the object's frame time (`+0x20`; the global one is `0x14086A400`, capped at `0x14086A3F8` = 6 normal frames).
* With a budget of 1 and a frame as long as *n* normal ones the body therefore goes *n* times the way. It ends (n − 1)
  times the distance beyond the target, and from n > 2 on every such frame makes it worse, up to five times per frame.
  On PSP the budget grew with the time between packets, so it never got there.
* The test of bodies against each other, `sub_1402015D0` (`0x1401D64A0` → `0x1401F69D3` → `0x1401FEA9A` → here), walks from a
  body's old place to its new one in steps of its radius: `(int)(distance / radius) + 1` steps (`0x1402016F1`), each
  against every other body. A second walk of the same kind, against the bodies with flag 0x400, is at `0x1401FEDF9`. The
  walk through the map (`0x1401FB0CE`) has a limit of 100 steps; these two have none. So a body that "moved" millions of
  units costs seconds, the frame stays long, and the next one is five times worse.
* *(runtime, ninth test)* The second copy's game thread spent 98% of its time in `sub_1402015D0`; the frames took 2.83 s
  and then 15.17 s.
* **Repairs (`LongFrames`):** the mover's share of the way is at most 1 / frame time (patch at `0x1402701A0`), so the body
  ends at the target at the furthest; both walks take at most 100 steps.
* **What starts it:** any hitch. Loading does it, and Windows 11 ignores the timer resolution of a program whose windows
  are all covered, while the game paces its frames with a multimedia timer (`timeSetEvent`, thread `sub_1404F16F0`).
  While in a session MirageNet asks Windows not to do that to the game (`BackgroundSpeed`,
  `SetProcessInformation(ProcessPowerThrottling)`). `FrameWatch` logs every frame of half a second and more and, from
  another thread, the code address the game sits at after 1.5 s without a frame.

## 22. The rounds of a match, players who drop out, and the way back

**The arena object** (`*0x150FA0758`; there is one in the lobby for phases 1 and 2 and a new one in the arena room):

| Offset | Meaning |
|---|---|
| `+0x60` | flags: 1 online, 2 host, 0x40 another player has finished more rounds, 0x80 all have finished equally many, 0x100 all ready, 0x200 last round, 0x400 lost, 0x2000 the presence rules apply |
| `+0x68` | timer, 3600 frames at every step; a wait that uses it up stops the match (`sub_140350DF0`) |
| `+0x80` | phase: 1 handshake, 2 set-up, 3 arena room, 4 rounds, 5 results, 7 stopped with a message (`sub_1403540F0`) |
| `+0x82`…`+0x85` | the step within phase 1…4 |
| `+0xA0`…`+0xA2` | per net slot: 0 nobody, 1 there, 2 quiet (300 frames without a packet), 3 gone (600), 4 gone for good (3600) |
| `+0xA3`, `+0xA4`, `+0xA5` | players expected (from the host's `+0x47`), there, gone |
| `+0xA6`, `+0xA9`, `+0xAA` | the host's slot; the payload kind this object sends (4 lobby, 5 arena room); my number |
| `+0x15C`…`+0x15F` | round, next round, rounds finished, rounds of the battle |

**The steps of the rounds** (`sub_140351220`, `+0x85`): 2 unload and agree, 3 load the next round and agree, 4 its event, 5
"ROUND n" (a joiner goes on when the host is past 5), 6 ready (90 frames, everyone at 6 or 7) and agree, 7 fight, 8 round
over: wait until all have finished equally many, agree, and go on with finished + 1; 9…11 change of room; 12…13 the end's
events, 14 to the results; 15 lost. A fight also ends when another player has finished more rounds (flag 0x40).

**Agreeing** (`sub_1403507A0`): every step has a half-byte in the buffer (`+0xB3`…`+0xB7`). A player writes how many players
it sees there and goes on once everyone there shows the same number and nobody is missing.

**Dropping out** (`sub_140350B60`): a player whose packets stop is quiet after 300 frames and gone after 600. The others then
set the bit of their number in `+0xB2` of their own buffers, and the player who reads its own bit stops with
`0x1C008001`, "Connection with other players lost". The rest play on. Without the host everyone stops. The reader removes
the gone player's character (PSP only; §10), and the HUD hides the HP ring of a player without a character
(`sub_1403560C0`; ring *i* is parts 11 + 10*i* … 18 + 10*i* of the HUD layer `+0x284`, keyed by net slot at `+0x297 + 8i`).

**Battles** (`ArenaData.bin` at `*0x150FA0768`, 16 bytes each): `+4` room, `+0x0C` rounds, `+0x0F` length of a list of rooms. Only
the thirteenth battle has such a list and changes rooms between its rounds.

*(runtime, ninth test)* Both games had each wave on screen within 0.2 s of each other, and a wave takes 0.1…0.7 s to
appear. The 3…6 s between the last kill of a wave and the next one are the game's own.

*(runtime, tenth test)* The slow motion after the last hit is one of the game's scripted scenes (step 12 waits for
`sub_140297010` to say it is over): 9.06 s in both matches, on both sides, whoever strikes.

**What MirageNet adds** (none of it existed on PSP):

* **A pause is not a loss** (`PlayerHold`): while a player's MirageNet still answers in the session, their slot's clock is
  held for up to 30 s; the PSP's 600 frames start after that.
* **The way back** (`MatchReturn`). The host announces every 3 s that its match runs and which seats are free, and keeps
  everyone's handshake data from the start (character, keyblade, deck; payload kind 4 is only in the buffers for a
  moment). A player who gets their seat runs the game's normal match start, with that data written into the others'
  slots and every agreement answered locally. Once phase 4 begins, `+0x15D` is set to the host's round and `+0x15C`, `+0x15E`
  to the one before (all three: with fewer rounds finished than the others the game ends the round at once). Until it
  fights in the same round as everyone else the game goes out with payload kind 0, so nobody waits for it. A player more
  than one round behind takes the host's number of finished rounds at step 8, where the game would otherwise wait for a
  number that never comes again.
* **Leaving is not a lost connection** (`MatchReturn.CountsAsLeft`). In the tenth test the host stood at step 8 for 12 s after
  the other player had left: the 600 frames, and more, because in the 2 s between the stopped arena and the lobby that game
  has no arena object, and its last buffer went out again as if the player were there. A stopped match is remembered now,
  and a player whose game has said for 60 frames that it is not in the match (payload kind 0) is gone at once: their last
  packet counts as 610 frames old, and the game does the rest. Not during a group command, nor from step 12 on.
* **Taking a player back** (`MatchReturn.TakesBack`): a slot that is gone goes back to "there" only while both sides are at step
  7 of the same round, the one step where nobody waits for anybody.
* **Their character** (`MatchReturn.FigureOf`): removed when they are gone, as on PSP, and created again with the arena room's
  own function (`sub_14026AB60`) when they are back. It has to be a new one even after a short absence: a network handle
  holds the number the player's own game gave their character (`sub_140270E30`), and after the lobby that is another one. The
  HUD never shows a hidden ring again, so MirageNet shows its parts.
* **Enemies only one game still has** (`EnemySync.LetOrphansDie`): a player who comes back spawns the round's first waves again,
  and one whose game hung may have missed the last hits. An enemy the host does not report dies here after a second if
  it comes before one the host already reported, else after five, counted on the host's world clock (§16).
* **Limits:** the same character, and no command that was not in the deck at the start, because the others' games loaded
  exactly those. Not the battle that changes rooms. Not without the host. With three players, one who came back while
  another was missing has an arena without that player, so that seat stays closed (`MatchRules.SeatsTaken`); two such players
  would wait for each other's agreement for good.

## 23. Moves whose effects only their player saw

Mapped 2026-12-25 after the tenth test: Rhythm Mixer's finisher showed the other player a figure hovering in the air and,
at the end, an explosion.

* **Actions and commands.** The local player's update (`sub_140220550`) calls one function per action state (`+0x304`): 0x10
  `sub_140224310` commands, 0x14 `sub_140253A50` finishers, 0x18 `sub_14027E460` Shotlocks, 0x19 `sub_140286380` style changes,
  0x1A `sub_14028A6C0` D-Link changes, 0x1D `sub_140273990` joining a group command, 0x1F `sub_14024E760`. State 0x14 goes on by
  the command at `+0x312`: 0x1D is Rhythm Mixer's finisher, `sub_1402885E0`. In the command table (`0x140814900`, 0x18 bytes a
  row: `+0` category, `+1` type, `+3` action state, `+4` level, `+7` style token) rows 0x11…0x20 are the finishers of Command
  Styles, 0x21…0x3C other finishers, among them the D-Links', 0xF8…0x108 the Command Styles, 0x11C…0x12D Shotlocks.
* **What a remote copy replays.** `sub_14026DF60` (PSP `0x0898C560`) plays the motion, everything `sub_140217AA0` makes (the
  projectiles of a move: every place that makes one counts `+0x638` up) and special cases for the commands 0x50, 0x59, 0x82,
  0xA6, 0xAB, 0xAE, 0xD3…0xD6, 0xD9 and 0xDD…0xDF. A plain effect made in a local handler is in none of that: the PSP had the
  same gap. Of all calls that make an effect, 43 are reached by the local player's update and not by a remote player's
  (`sub_1402710F0`); three of them are none of the others' business (a prize, after-images that a remote copy makes itself,
  leaving the lobby).
* **Rhythm Mixer's finisher** (step at `+0x314`): 0 three discs, `p_st_20_rmr` 7, 3.5 away from the player at a third of a turn
  each, colours at `0x14081B100`; 2 the player rises by 3 and fades out over 8 frames, ring (effect 0x10) on one disc and a
  button prompt; 3 a press makes the explosion (projectile kind 0x95 or, on time, 0x96), three times; 5 the discs close in to
  1.75 over 24 frames; the last disc (effect 8); 6 the last press; 7 back on the ground with the big explosion (0x97), and
  `sub_140283E40` ends the effects whose handles are at `+0x63C`.
* **Effects.** `sub_140131DC0(file, number, kind, position, rotation, start, layer)` makes a free one, `sub_14012FEE0(file, number,
  kind, node, offset, rotation, start, layer)` one on a node (both through `sub_14012F640`); `sub_1401322E0(player + 0x746)` before it
  marks whose it is. `sub_140130C00(handle)` finds one: `+0x10` size (3 floats), `+0x20` colour (4), `+0x40` its nodes, laid out as a
  player's at `+0x68` (`+0x10` pointer to the pointer to them, `+0x18` how many, 0x100 bytes each: `+0x00` place relative to the
  parent, `+0x44` bit 0 it changed, `+0x50` parent, `+0xC0` place in the world), `+0x50` flags (0x10 on a node, 0x8000 killed, 0x10000
  fading, 0x1000000 running out), `+0x54` kind (a bit number: the game pauses by kind), `+0x58` strength and `+0x5C` its change.
  `sub_14012B8A0(effect, 0, 0)` lets it run out, `sub_14012B4A0(effect, n, n)` fades it over n frames, `sub_14012B300(effect, -1)` takes
  it off its node, `sub_1400F2F50(node, 0)` works out a changed place.
* **The hidden body.** Every frame the local update hides a player whose camera is too close to them (`sub_14021FBF0`, 8
  frames), unless `+0x318` has one of the bits 0x2002010, `+0x320` one of 0x104000, or the state is 0x0F. Code that hides the
  player for a move sets one of those, so with them the opacity (model `+0x8C`) is meant for everyone. The PSP's reader passed it
  on only in versus matches (manager mode 7, `+0xD0` bit 0x4000).
* **What MirageNet adds** (`EffectSync`, `EffectWire`): the two functions are hooked for 40 of those calls, by return address. What
  they made is told in every frame while it exists (a list of at most 32: file and number, on which node or where in the
  world, turn, size, colour, ending or gone), with the body's opacity and size. The other games make the same effects with
  the same functions, put them where the sender has them, and end them the way they ended. *(not yet confirmed in the game;
  whether a D-Link's or Shotlock's effect file is loaded for a remote player is said in the log)*

## 24. Command Board between players

Mapped and first played 2026-12-25 (eleventh test, two copies on one PC: a whole game on the Royal Board, 52,233 steps in 15
minutes, the board the same in both games throughout and the same results). **The PC kept the whole online Command Board**: the
launch from the lobby, the network class with its handshake, the exchange of everyone's cards, and the lockstep itself. What is
missing is what MirageNet already has for the arena (someone to recruit and join, and the buffers' way to the others). A win
counts for the game's own Command Board achievement.

* **Match types.** The lobby's launcher `sub_14034C7A0` starts by settings byte `+0xB8`: 0 versus (`sub_14035B180`, `sub_14035F880`),
  1 arena, **2 Command Board** (`sub_1401ECC70(1, 0, 1)`: a jump to world 0x10 room 1, with "from the Mirage Arena" set, bit 1 of
  `0x150FB43EC`, read by `sub_1403643D0`), 3 Rumble Racing (`sub_140359010`).
* **The arena terminal has an entry for three of them**: ARENA MODE, COMMAND BOARD and RUMBLE RACING. `sub_14034BE20` state 2
  opens `sub_1403EF370(4, 0, 0)`, that is `CTermMenu` (`sub_140436410`) in mode 0 with the list `CTermNewTop` and the settings page
  `CTermNewVSTop` (constructor `sub_140437C20(page, entry + 1)`, frame `sub_140437C70`). On OK `sub_140436A00` puts the settings at
  `0x14081E6C8`, `sub_140436AF0` copies them to the lobby (`+0xB8`), and `sub_14034B9A0` makes the match: state 2 (recruiting) when
  the library is in the online lobby. So the terminal's own pages create matches for several players as they are. For the board
  the page writes 3 players (2 on the Royal Board), or 2 if chosen; for a race 2 to 6 racers. Mode 0 of the settings page is
  versus (§26): the code is there, but no entry of the list leads to it. The other modes of `CTermMenu` are 1 the versus
  preparation (`CVSPrepTop`), 2 the versus results, 3 the arena's results, 4 and 5 questions.
* **Settings** (`+0xB8`…; copied to the match info `0x150FA0550`): `+0` type 2, `+4` players the board is for, `+5` the board, `+6`
  how long (0…2). Boards: table `0x14081B690`, 7 rows of 0x18 bytes: `+1` world, `+2` variant, `+3` players (2 for the second, else 3),
  `+4` three goals in hundreds, `+0x14` name (message `0x30000700` + board): Land of Departure, Castle of Dreams, Deep Space, Disney
  Town, 100 Acre Wood, Land of Departure again (goals ten times as high), Never Land. The recruiter's start question
  (`sub_14034CD40`) shows the name.
* **The game** is `CBdGame`, `*0x150FB4798`: `+0x18` state (functions from `0x14081BCF0`), `+0x20` turn data (`+0x0D` whose turn), `+0x28`
  players (0x960 bytes each, `+0x940` their score block of 0x24 bytes), `+0xEC` my number, `+0xF0` who decides now, `+0xFC + 3i` character, CPU or
  not, model of player i, `+0x198` the network object, or null. From the Mirage Arena state 0 goes on to 4 (`sub_140370540`), which
  builds `CBdNetwork` if the network-game flag is set and runs the start below, with the game's own messages `0x30008201` and
  `0x30008202` meanwhile. State 0x13 (`sub_140371E40`) ends the network (`sub_1401AD9D0`); then the game goes back to the lobby.
* **CBdNetwork** (0x38 bytes: `+0x08` flags 1 timed out, 2 connection lost, 0x100/0x200 waiting, `+0x0C` time without progress, `+0x10` timer,
  `+0x14 + n` net slot of player n or -1, `+0x18` block being sent, `+0x20 + 8i` board data of slot i). It works on channel A's buffers,
  payload kind 6:

  | Offset | Meaning |
  |---|---|
  | `+0x44` | host: step word (1, 2, 0, 0x1000 + block, 3); everyone reads it from their own A[0], where the host's block is copied |
  | `+0x46`, `+0x47`, `+0x48`, `+0x49 + n` | host: slots, players in, players expected, player n is in |
  | `+0x50` | host: the random seed |
  | `+0x94`, `+0x96`, `+0x97`, `+0x98`, `+0x9C` | step word, number, character, colour, name (0x28 bytes) of the sender |
  | `+0xC6`, `+0xC8` | whose turn, who decides (-100: left) |
  | `+0xCC`… | start: blocks received, block, size, 0x200 bytes of the board data (0x18CA bytes, `0x150FA3D08`). Game: steps taken (32 bit), then the button words of the last 192 steps |

  The start: everyone in (`sub_140396F50`, 60 s, then without the missing), agree (`sub_1403971F0`), board data in 13 blocks
  (`sub_140397640`, `sub_140397320`), agree (`sub_140397770`).
* **Lockstep** (`sub_1403978F0`, `sub_1403969D0`, every frame from the board's task `sub_140394A60`). Whoever decides (or the host, for a CPU
  and for a player who is not in) takes a step with its own buttons and records them; the others take the same step with the
  recorded buttons, once they are there. The one in front waits when it is 192 steps ahead of the slowest, until it is
  only 96 ahead. Without a step the board stands still, and 60 s of that end the game. Every buffer carries the last 192
  steps, so lost packets don't matter.
* **The same steps everywhere:** `CBdNetwork` sets bit 1 of `0x14086A3F0`: the frame timer (`sub_1400E3460`) then counts every frame as the
  base step `0x14080E150`, however long it took; bit 0 lets the lockstep set the step itself, 0 while waiting. The library's
  clock must therefore not run on `0x14086A400` here, but on the real time `0x14086A404`.
* **Nothing else may write into the buffers:** MirageNet's enemy count and world clock (`+0x20C`, §16) lie inside the recorded buttons.
* **What MirageNet adds** (`MatchNet`, `LobbyNet.TickOwnNetcode`, `BoardMatch`): the terminal's page or, from Mirage Link, the same
  settings and the terminal's own `sub_14034B9A0` create it; from there on recruiting, joining and the start are the arena's. The start question is
  MirageNet's (the game's names the board from a text that need not be loaded in the lobby) and sets lobby flag 0x200 like
  the game's. While the board loads the network-game flag is held at 1, and it is cleared once `CBdNetwork` is gone, before
  the next lobby copies it. Behind the recorded buttons, at `+0x3D8`, every game notes a checksum of the turn and the score
  blocks at the last four steps divisible by 64; the others compare it with their own.
* Unlike in the arena nothing can be made up for here: the PSP ended the board for everyone when a player's packets were 600
  frames old. MirageNet's 30 s of patience for a hanging game (§22) applies before that.

## 25. Rumble Racing between players

Mapped 2026-12-25; built, not yet played online. **Complete on PC as well**, from the start in the lobby to the results. Again the
game's own code fills and reads channel A, and MirageNet only recruits, numbers the players and carries the buffers.

* **Settings** (`+0xB8`...): `+0` type 3, `+4` racers (2 to 6; free places go to the computer), `+5` the course (0 to 3: Country Chase, Disney
  Drive, Grand Spree, Castle Circuit), `+6` laps - 1 (up to 9). The terminal starts at 6 racers and 5 laps.
* **The start**: the launcher calls `sub_140359010`, which makes `NetGame::CNetGameRace` (0x290 bytes, `*0x150FA0790`) and sets the age a
  packet may have to 96 frames (`0x14081B650`). Its update `sub_140359B60` runs the start `sub_140359230` (`+0x58` step 0 to 10, `+0x268`
  racers, `+0x26C` players, `+0x270` the step that failed; 3600 frames at most for all of it) and then changes the map to
  world 0x0C, room 0x33 to 0x36. The steps everyone waits for go through `sub_140359D90(step, limit)`.
* **On the course**: `0x150FB48D4` an arena race (`sub_1403AA050`), `0x150FB48D0` I am the host, `0x150FB4864` racers, `0x150FB4868` players,
  `0x150FB4870` the racers (16 bytes: driver, human, 0 computer / 1 me / 2 someone else, number). `*0x150FB48F0` is the handle of
  `CMgRrFactory`, its `+0x264` that of `CMgRrManager` (objects by handle: `sub_140112870`): `+0x1CD8` state (5 countdown, 6 racing, 7
  finished, 8 results, 9 connection lost, 10 leaving), `+0x1CBC` racers, `+0x1D10` me, `+0x1D44` laps, `+0x1D48` my lap, `+0x948 + 4i` places.
* **Cars.** Every game drives its own car and packs it (`sub_1403DA850`), the host the computer's too; the others' cars are
  `CMgRrNetCar` (`sub_1403D17F0`), which follow the buffers. Whose packets stop for 96 frames is taken out by the host once anyone
  noticed (`sub_1403CA0C0`), and the race goes on without them; without the host it is over.
* **Buffers** (payload kind 7):

  | Offset | Meaning |
  |---|---|
  | `+0x00`, `+0x0C`, `+0x10` | number (0xFE nobody yet), colour, name |
  | `+0x44`, `+0x46` | host: the steps it has reached and those everyone agreed on (bit 0x40: the race is over) |
  | `+0x48`, `+0x49`, `+0x4C + 2i`, `+0x58 + 8i` | host: computer racers, players, driver and number of each computer racer (0x0A, 0x14 to 0x16, 0x1E to 0x20; 10 and up), placing (0x4000: taken out) |
  | `+0x94`, `+0x96`, `+0x97`, `+0x98` | steps, "I am here", character, the steps at which everyone was seen |
  | `+0xA0`, `+0xA4`, `+0xA8` | number, time, my car (0x68 bytes) |
  | `+0x110 + 0x74n` | host: the computer's cars |
  | `+0x3B4 + i` | "car i has stopped sending" |

  Nothing else may write into `+0x44` to `+0x3B9`.
* **What MirageNet adds** (`RaceMatch`, `LobbyNet.TickOwnNetcode`): checks on received buffers (numbers and counts are used as
  indexes and loop limits), six members for a race (`MatchWire.MostMembers`), and the leaver rule: whose game says it is not in
  the race any more is counted as silent after 60 frames, with an age (3700) that also ends the start's waits. Not checked yet:
  the contents of a car record (its waypoint and branch numbers are taken as they come).

## 26. Versus

Mapped 2026-12-25 and played the same day between two copies: a whole match with the same points in both. **The PC kept versus as a whole, too**: `NetGame::CNetGameVSMode` with its handshake, the
preparation screen, the change to the stage, the clock, the points, the results and the next match. The only thing gone is the
terminal's entry (§24). The players themselves need what the arena needs (§10, §12, §19), so the arena's player sync runs here
as it is, plus one part the port cut out: whose side somebody is on.

* **Settings** (`+0xB8`...): `+0` type 0, `+1` 0 everyone for themselves / 1 teams, `+2` 0 a ready-made deck (up to six players) / 1 one's own
  (up to three), `+3` the time limit (1, 3, 5, 10, 15 minutes: words at `0x14081B5D0`), `+4` players, `+5` the stage (0 to 5: Olympus
  Coliseum, Mirage Arena, The Badlands, Disney Town, Deep Space, Castle of Dreams; rooms 2 to 7 of world 0x0F, bytes at
  `0x14081B658`). In teams the launcher deals the players out by number: `(number & 1) + 1`.
* **The object** (0x2E0 bytes, `*0x150FA0860`): made by `sub_14035B180`, set up in the lobby by `sub_14035F880` and on the stage by
  `sub_14035ED40`. The arena room's player manager does the latter by itself once the network is on (§12), and is in mode 7
  instead of 8.

  | Offset | Meaning |
  |---|---|
  | `+0x60` | flags: 2 host, 4 teams, 8 own decks, 0x10 not the first match, 0x80 I am ready, 0x100 everyone is, 0x2000 nobody in one of the teams, 0x20000 back to the lobby, 0x40 the map changes, 0x100000 the presence rules apply |
  | `+0x68`, `+0x6C` | how long the current step still waits (3600 frames), the time left on the screen or in the fight |
  | `+0x70`, `+0x72`... | phase (1 handshake, 2 preparation, 3 on the stage, 4 fight, 5 results, 7 stopped) and a step for each |
  | `+0x98 + i` | net slot i: 1 there, 2 quiet for 300 frames, 3 gone (600), 4 gone for good (3600). Nobody comes back from 3 |
  | `+0x9E`, `+0x9F`, `+0xA0`, `+0xA1` | players expected, there, gone; the host's net slot |
  | `+0xA4` | payload kind: 1 until the stage, 2 on it |
  | `+0xAD`...`+0xB2`, `+0xB4`, `+0xB5`, `+0xB6` | the settings (`+0xB2` the stage), my team (1 red, 2 blue), deck, number |
  | `+0xBC + 12i`, `+0xFC + 8t` | points of the player in slot i, of team t |

* **How it runs** (`sub_14035D220`): handshake `sub_14035B360`; preparation `sub_14035C710`, which opens the screen `CVSPrepTop`
  (`sub_1403EF370(6, 1, 0)`; its frame `sub_140441AC0` also reads and writes the buffers), loads what everyone brings (`sub_14035E600`) and
  changes the map (`sub_14035E1C0`); on the stage `sub_14035BE10` makes the others' characters; fight `sub_14035B590`; results
  `sub_14035C200` with `CVSResultTop` (`sub_1403EF370(6, 2, 0)`). Then the preparation screen opens again, on the stage, until somebody
  goes back (`sub_14035EB10`: network off, map 0x010F). Who is there: `sub_14035ADB0`; without the host, without anyone else, or
  in a team fight without opponents it stops with "connection lost". Steps everyone waits at: `sub_14035AAA0(obj, n)`, ten
  half-byte counters in `+0xB3`...`+0xB7` of the buffers. They are never cleared, so from the second match on these steps pass at once;
  the readiness flags and `+0x98`/`+0x99` still hold everyone together.
* **Hits.** Each game decides the hits on its own player only: `sub_140241310` and its neighbours skip characters of other
  players (`+0x318` bit 0x40000000). A blow of the others hurts because their characters repeat it here with their attack data
  (§19). Points: `sub_14035A230(points)`, for the damage one's own blows do on one's own screen (`sub_140231900`), a quarter of the
  opponent's maximum health for whoever knocked them out (`sub_14026F670`; the buffers name them at `+0x143`, and whoever hit last at
  `+0x142`), and extras. A projectile gives points only if its object has bit 0x40 at `+0x200`, which its kind decides
  (`sub_1402FB6D0`, PSP `0x08A17950`): a Shotlock's shots hurt without. The results add 10% for each command 0xE0 in one's deck
  and take 10% for each 0xE1 (`+0xC2` and `+0xC4` of the object, "+0" and "-0" on the screen; `sub_140235360`).
* **An opponent's health bar** (`Gauge::CEnemyGauge`, `*0x150F9EC70`: `+0x38` flags, `+0x3C` the target's handle, `+0x48` health, `+0x4A` the
  trailing part) looks at its target's health only when it gets a new target or bit 8 of the flags is set. For an enemy
  the damage sets it. An opponent's damage happens in their own game, so the PSP's reader (`0x0898A580`) set it whenever
  their health had changed (`0x0891B184`), and every frame in state 0x23, where the bar shows `+0x14A` of the buffer. The
  PC lost both, and the bar stayed full.
* **Sides.** The PSP told opponents apart when it set a player up (`0x08989878`) and every frame (`0x0898A580`). Flags: `+0x318` bit
  0x20000000 and `+0x190` = `| 0x10002 & ~0x20000` for an opponent, the reverse for a friend. The PC still acts on them everywhere
  (an opponent's attacks go to group 2 from their first swing on: `sub_14021D830`, `sub_14021D980`), but nothing set them. Nor the rest of it:
  what can be hit on them belongs to group 2 (`sub_1401F8190(player+0x90, 2)`; group: body `+0x64` bits 3 and 4), carries their
  defence (`sub_1401F8270`, body `+0xAC`), their attacks are in group 2 (`sub_1401F5B90(player+0x88, 2)`), and without teams `+0x0C` of
  `player+0x90` gets bit 2 (healing does not reach them).
* **What MirageNet adds** (`VersusMatch`, `MatchNet`, `LobbyNet.TickMatch`): creating it from Mirage Link; the start question (the game's
  asks nothing for this type); the sides, above; following the object from the lobby to stage after stage (the network-game flag
  stays set until the network is switched off, not until the first stage is gone); checks on received buffers. Someone who
  leaves is counted as silent after 60 frames, and if the match can't go on without them, it stops with who left instead of
  "connection lost" ten seconds later.
* **Three things that don't fit the way buffers travel here**, found by playing the ported code (`tests/VersusTests.cs`):
  - A guest's choice of stage is in its buffer for one frame (`sub_140441040` sets `+0xB2`, `sub_14035D010` takes it back in the next).
    With that packet lost nobody saw it. It is repeated until the host has it.
  - The host takes over any stage in a guest's buffer (`+0x9F`) that differs from what the guest believes the host has (`+0x4D`).
    MirageNet sends between receiving and the game's update, so right after the host changed the stage the two differ, and the
    host went back to the old one. What goes out is made consistent.
  - The preparation screen's minute and the match's patience (`+0x68`) are started together, and nothing renews the latter: if
    nobody got ready, the match ended with "connection lost" as the screen closed. It is held while the screen is open.
* **The screens** (`comm_01.l2d`; layouts have numbers, in the table at file `+0x3C` of its LY2 part) were not reworked for the PC,
  as nothing opened them. The pictures for "ready", for the places and for the headings of the results are not in its
  texture any more. The rows of the results (layouts 0x2C to 0x31) and of the list before the next match (0x3D to 0x42)
  have a text part nothing fills in, whose content is an "X": the counter word behind the number of the place in Japanese.
  The list takes each name from the object's records (`+0x114 + 0x44 * slot`: name, `+0x26` deck, `+0x27` number, `+0x28` team, `+0x29`
  ready, `+0x2A` place) and is made anew in every frame, so MirageNet writes "- ready" behind the name there (`VersusMenu`).
* **HD textures by order of use.** `sub_140532DA0` finds the HD version of a small texture by a number, the position of its offset in
  a table of the file it is in (`sub_140527D40` finds that; the table is at `+0x10`: `+0x208` how many, `+0x20C` the offsets). A file
  without a fixed table gets each offset added when it is first used (`sub_140534800`), so the numbers are right only if the
  textures are used in the order in which they lie there. The stages' pictures (`comm_01_1.tm2` to `6`, `sub_1404425E0`) lie there
  as 6, 4, 5, 2, 3, 1 and the screen starts with 1, which got number 0: the HD picture of stage 6. MirageNet empties the table and
  uses all six once in their order *(not yet seen in the game)*.
* The intro `vs00_ms000s.exa` is not in the PC's files; the game goes on without it. Preset decks and what lies on the stages: §27.

## 27. Preset decks, command prizes, and what stands on the stages

Mapped and built 2026-12-25 *(not yet seen in the game)*. The PSP's versus for up to six players: settings `+2` = 0. The PC still has
all of it, down to the help texts, except the way players agreed on what lies on the stage.

* **The deck.** The launcher starts everyone with deck 4 (match info `+0xB`), so the preparation screen has a row *Deck Type*: 1 Attacks, 2
  Magic, 3 Support, 4 Balanced, 5 Random (messages 0x1C380200...). `sub_14035E400(obj, deck)` puts it where the player's own is, into
  the save status `0x150F9EEB0`: three commands (`+0x48`; `sub_14035CBC0` draws them from the table `0x140666860`: 16 attack commands, 16
  magic ones, and 20 for Support from the 25th on), five empty slots, the character's first keyblade (`+0x35`), its moves (`+0x98`..., table
  `0x1406668BA`), no Shotlock. `sub_14035E1C0` adds health for the match's length and for players fewer than the other team has.
  `sub_14035E600` lists what everyone brings under class code 0x10 and the stage's preload (`sub_14034F270`) then loads each command for
  every character in the match, because anyone can end up with any of them, and `p11vsgmdc`...`p13vsgmdc`, the commands that only exist
  here. All 48 together are about 256 files and 3 MB. (Terra's Deck Scramble, `xdc259tx`, is not in the PC's files. The loader drops
  what it does not find.)
* **And back.** On the way to the lobby `sub_14035EB10` calls `sub_14041F010(1)`: the save data in memory (`0x1403600F0`) goes into the
  save status, all but the munny. The other way round is `sub_140422760`, which the main menu, saving and some map changes (4th argument of
  `sub_1401ECA40` = 2; versus passes 0) call. So what the player got since the last of those would be lost with the preset
  deck. MirageNet calls it before the match and looks at the deck again afterwards (`VersusMatch.PutOwnDeckAway`, `TakeOwnDeckBack`).
* **The flag.** On the stage the player manager's constructor sets bit 0x10000000 of `0x150F9EE48` for preset decks (`0x14026A260`). With it
  a player who is knocked down loses a command, a knock-out costs all of them (`sub_14023E4E0` -> `sub_140232820(deck, command,
  remove, which, spread)`: -1 all, -3 all but the first three, 1 a random one), and whoever picks one up has it at once (`sub_140273420` ->
  `sub_140230E90`: into the first free of eight slots, else the oldest goes). With one's own deck a knock-out scatters it, too, and it has
  to be picked up again (bits 0x100000 and 0x200000 of deck `+0x64`).
* **A command prize** (`Prize::CCommandPrize`, 0x230 bytes, functions at `0x140643DA8`, task list 0xF at `0x148F6D550`) is made by
  `sub_1401D0290(command, position, velocity)`. `+0x1A0` a clock, `+0x220` 0 lying, 1 flying, 2 over (it stays ten seconds more), `+0x224` the
  command, `+0x228` the handle of who gets it, and in the upper half of `+0x224`: bit 0x10000 it has lain for three seconds and can be
  taken, 0x80000 this game gives it away, 0x100000 not listed for the others yet, 0x200000 single player: no agreeing.
  Its update (`sub_1401CF940`) looks for the nearest living player in reach if 0x80000 is set, and lets it fly once `+0x228` is not 0. Only the
  taker's own game hands out the command (`sub_1401CFC30`: player `+0x73F` = 0).
* **How the PSP shared them.** 0x17C bytes at `+0x20C` of every match buffer, where the arena has the enemies (`0x088E44E4`; the stage's
  set-up clears them in this mode): how many prizes this game has, 48 entries (id, who takes it, bits), a batch of up to ten new ones
  with its number, and for each player whether everybody has their batch and has made it. A prize appeared, and was
  taken, once all games said the same. On the PC the same functions work on address 0 (§12): `0x1401CEF10`, `0x1401CF720`, `0x1401CFFC0`, and for a
  single prize `0x1401CF940`, `0x1401D09D0`, `0x1401D0B50`. For prizes with bits 0x100000 and 0x200000, which every locally made one
  has, the latter leave the buffer alone.
* **How MirageNet shares them** (`PrizeShare`, `SharedPrizes`, `PrizeWire`; in versus, with either kind of deck). Every prize is made locally, by the
  game's own function, and the game it was dropped in gives it away exactly as in single player. It tells the others with reliable
  events: a prize was dropped (id, command, place, speed), and who got it. They make the same prize, take bit 0x80000 away and set
  `+0x228` when they hear who it is. If its owner leaves, the lowest player number still there takes over. Every message carries
  the number of the fight, because nobody ends one in the same moment.
* **At most 24 commands.** A crate holds another one only while there are fewer in play: on the stage (prize manager `*0x150F8C3E8` `+0x38`) and in all
  decks (player manager `+0x1CC` + player number; `+0x132` of the buffers, §10). Half of the time it is one of five that are only found
  here: Deck Scramble, Vanish, Gold, Black (10% more and less in the results) and Finish.
* **Gimmicks** (`Gimmick::CGimmick`; their scripts are `lua/g??vs00.lub`). Every stage has two or three crates (`g15vs00`); Disney Town, Deep
  Space and Castle of Dreams also have bumpers, shocking floors and a ball to ride (`g17`, `g19`, `g18`). For those with a network handle
  each game writes a record into its buffer (vfunc 0x160, `sub_140306630`: count at `+0x168`, at most 20 of 8 bytes: handle, change count, state, bits: 1
  master, 2 read) and reads the master's (vfunc 0x168, `sub_140306250` -> script `GotoStateIndex`); balls have 0x1C bytes from `+0x38C`, at most two,
  and the rider's game becomes the master. Two things were missing. The gimmick factory's handle function (vfunc 0x18,
  `0x140306DD0`; PSP `0x08A1EC38`) returns 0 like the enemies' (§16), and the PSP's set-up made the host's copy the master (`0x08A1E79C`:
  bit 0x400000 of `+0x200` if it has a handle and this is the host). Only a master's script goes on by itself: without one
  a crate that broke stayed away for good and held nothing. MirageNet gives out handles by the place in the stage's layout file, as for
  enemies, and the bit with it (`GimmickSync`), in the arena as well.
* **Not in the PC's texture any more:** the small icons next to the deck types.
