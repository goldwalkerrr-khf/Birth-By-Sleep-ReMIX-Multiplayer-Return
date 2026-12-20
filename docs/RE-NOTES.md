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
| `IsNowGameMaster` | `0x1402CB000` | **Hard-wired to return 1** (PSP asked the network layer) |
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
| Host ("game master") flag | `0x09F3A0A8` (`0x088C51FC`) | — (script `IsNowGameMaster` hard-wired to 1) | — |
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
* The PSP copied a remote player's nickname from its buffer into the player (`+0x5C8`, PC `+0x710`) at spawn; the
  PC branch lost that, so MirageNet writes it (otherwise the lobby check fails and the player respawns every frame).
* *(runtime crash, 2026-12-19)* With the library answering, lobby state 4 drew the online-wait overlay
  (`CGOnlineWait` vfunc 2, `0x1400F8EA0`) for the first time. It crashed writing to address 0 at `0x1400F9028` (WER
  full dump: exception write to 0x0). Cause: `sub_140520E00`, the PSP's immediate-mode vertex allocator, is a stub
  returning NULL on PC. Its 7 callers (the overlay and 6 old `FontEx` text routines) have no NULL check. A scan of
  all 271 `xor eax,eax; ret` stubs, following each result through copies, `lea` and callee-saved registers, found
  only that site written through directly. MirageNet now makes the stub return a private 1 MB scratch buffer, so
  those legacy draws become invisible no-ops.

## 10. Open questions for research mode (runtime)

1. Confirm the frame tick fires exactly once per rendered frame (log FPS during gameplay).
2. Which `NetGame::*` vfuncs run in the HD solo arena (lobby → match → result), and what the objects contain.
3. How the solo arena creates the player and the `CNetGameArena` task. That spawn path is the template for spawning
   remote players with the net-player flag set.
4. Whether `CNetGameVSMode` can be constructed and run with the existing VS maps (are the `vs` arena files still in
   `bbs_*.pkg`?).
5. Where per-player resources are chosen (`0x140279A30` callers), and what breaks with more than one player object.
