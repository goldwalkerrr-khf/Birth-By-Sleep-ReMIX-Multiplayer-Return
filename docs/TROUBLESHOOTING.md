# Troubleshooting

Find your symptom, check the log line it names, and try the fix. The messages below are quoted from the code; the
numbers in them (ports, players, build ids) are yours.

Before reporting a problem, check [KNOWN_ISSUES.md](KNOWN_ISSUES.md): many things simply don't work yet.

## Where the log is

* `<game>\MirageNet\logs\MirageNet.log`, where `<game>` is the folder with the Birth by Sleep exe (in Steam:
  right-click the game > Manage > Browse local files). Under Proton it is the same folder inside your Steam library.
* `MirageNet.prev.log` is the run before; each game start begins a new `MirageNet.log`.
* The test copy started with `launch-instance2.cmd` writes `MirageNet.instance2.log`, a third one (`launch-instance3.cmd`)
  `MirageNet.instance3.log`.
* The first line shows the MirageNet build id, for example `MirageNet 0.1.0+0123456789ab loading into ...`. A
  `Game build check passed: ...` line or an `Unsupported build: ...` warning follows.
* The *Chat and events* box in the Mirage Link window shows the same messages as they happen. Messages that name a
  player are logged without the name.
* For more detail, set `VerboseLog=true` under `[Debug]` in `MirageNet.ini` and start the game again.
* A log stops at 64 MB per run with `[log size cap reached; further lines dropped]`.

Logs are designed to be shareable, but read an excerpt before posting it ([PRIVACY.md](PRIVACY.md),
[CONTRIBUTING.md](../CONTRIBUTING.md) Rule 2).

## MirageNet doesn't seem to run

The arena terminal doesn't offer *Mirage Link*, and neither **F9** nor **Ctrl+F12** does anything. (That no window opens
with the game is normal: Mirage Link is in the game, and its window opens only with Ctrl+F12.)

| Log | Cause | Fix |
|---|---|---|
| No `MirageNet` folder or no log at all | MirageNet wasn't loaded: its files aren't next to the exe, or the game was started from a different exe | Run `install.cmd` again, or check that `MirageNet.dll` and `KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config` are next to the Birth by Sleep exe ([INSTALL.md](INSTALL.md)) |
| `...: safe mode (Shift held); nothing else runs (no hooks, network or window)` | Shift was held while the game started (also a stuck key, or a tool that holds Shift) | Start the game without holding Shift |
| `...: turned off ([General] Enabled=false in MirageNet.ini); nothing else runs ...` | MirageNet is switched off in the settings | Set `Enabled=true` under `[General]` in `MirageNet\MirageNet.ini` |
| `BouncyCastle check failed, so LAN and direct-IP play are off (Steam play still works): BouncyCastle.Cryptography.dll is missing ...` or `... is not the file this MirageNet build was made with ...` (and `LAN and direct-IP play are off: ...` in the window when you host or join) | `BouncyCastle.Cryptography.dll`, the encryption library, isn't next to `MirageNet.dll`, or it is a different file (another mod's version, a damaged copy). Without it MirageNet refuses LAN and direct-IP play | Run `install.cmd` again, or copy the DLL from the same release ZIP as `MirageNet.dll` ([INSTALL.md](INSTALL.md)). Steam play doesn't need it |
| `MirageNet failed to start; the game will run without it` | An error while starting | Report it with the "Bug report" form and the log lines around it |
| `Could not register the Mirage Link hotkey (another program uses it)` | Another program owns Ctrl+F12 (Ctrl+F11 for the test copy) | Use Mirage Link in the game (F9), close that program, or set `[UI] ShowWindow=true` so the window opens at start |
| `Mirage Link window crashed` | An error in the window | Report it with the log; the game itself keeps running |

**Ruling MirageNet out:** if the game misbehaves, hold **Shift** while it starts. MirageNet then logs one line and
does nothing else for that run (no hooks, networking or window). `Enabled=false` under `[General]` in
`MirageNet\MirageNet.ini` does the same on every start, until you set it back to `true` ([SETTINGS.md](SETTINGS.md)).

## Unsupported game build

The log says:

```text
Unsupported build: unsupported executable (timestamp 0x........, size 0x........); expected 0x669E3897/0x111BC000. The game was probably updated; MirageNet needs new addresses for this build.
Game hooks disabled. Networking and chat still work, but no game state is shared.
```

or `Unsupported build: code signature mismatch at RVA 0x... (byte ...)`. The Mirage Link window shows the same text
in place of the game status.

* **Cause:** the exe isn't the one MirageNet supports, the Steam release of July 2024 (Birth by Sleep exe
  `0x669E3897`). Usually Steam updated the game; another store's release (such as the Epic Games Store version) or a
  modified exe gives the same message.
* **Effect:** MirageNet stays out of the game. The window, hosting, joining and chat still work, but nothing in the
  game is shared, so there is no multiplayer.
* **Fix:** MirageNet needs a new version with addresses for that build. Don't use `install.cmd -Force` to get around
  it: that only installs a MirageNet that stays out of the game. [GAME-UPDATES.md](GAME-UPDATES.md) shows how to
  check your build and report a new one; [UPGRADING.md](UPGRADING.md#after-a-game-update) covers updating afterwards.

On a supported build, `Lobby networking unavailable (continuing without it)` means the lobby repairs couldn't be
applied; the lobby then stays offline, and Mirage Link's *Mirage Arena* box says networking is unavailable on this
game build. Please report it with the log.

## Can't see a LAN session

*Scan* lists nothing (`LAN scan finished: 0 session(s) found.`), or not the session you expect.

* **The host isn't hosting on LAN.** Only *Host on LAN* answers scans; a Steam lobby doesn't.
* **Different ports.** A scan asks on the port in *your* `[Network] LanPort`; the host answers on the port in *its*
  `LanPort` (default UDP **47821** for both). Use the same value on every PC; settings take effect at the next game
  start.
* **Firewall.** The host's firewall must let UDP in on that port. On Windows, allow the game on **private** networks
  when asked, and check that your network is set to *Private*: on a *Public* network Windows blocks it.
* **Not the same local network.** A scan is a broadcast, so it reaches only the local network segment: not a guest
  Wi-Fi that keeps devices apart, another subnet or most VPNs. Use *Direct IP* with the host's address instead.
* **The scan was too short.** It waits 1.5 seconds; click *Scan* again.
* **The host couldn't open the port:** the host sees `Could not open UDP port 47821: ... (is another copy hosting?)`.
  Another program or a second game copy uses it; close it, or change `LanPort` on every PC and restart the games.

### Direct IP

* `the host is busy or not answering (check the address, port and firewall)` after 15 seconds: the address or port
  is wrong, the host isn't hosting, or a firewall or router drops the packets. Over the internet the host must forward
  the UDP port on the router to the hosting PC; Steam hosting needs no forwarding. Less often the host is being
  flooded with join attempts; try again later.
* A MirageNet that runs at that address but isn't hosting doesn't answer either, so this also ends in `the host is
  busy or not answering`. So does an older MirageNet build that is hosting (it ignores the new protocol).
* `Could not resolve "...": ...` or `No IPv4 address for "..."`: the host name can't be found. MirageNet uses IPv4
  only; type the IPv4 address.

## Greyed sessions

The LAN and Steam lists show sessions you can join first; the others are grey, with the reason in
`[can't join: ...]`:

| Reason | Meaning | Fix |
|---|---|---|
| `older MirageNet protocol (host 2, you 3)` or `newer MirageNet protocol (...)` | Your MirageNet versions speak different network protocols | The one with the older version updates ([UPGRADING.md](UPGRADING.md)) |
| `different game version` | The host runs a different game exe | Both need the supported game build |
| `different MirageNet build (host 0.1.0+...)` | Same protocol, but different MirageNet code | Install the same release, or build the same tag ([UPGRADING.md](UPGRADING.md)) |
| `different MirageNet build (host build unknown)` | The host runs a MirageNet that doesn't list its build id (older than 0.1.0) | The host updates |

*Join selected* on a grey session asks first ("This session can't be joined from here: ... Try anyway?"). The host
checks again when you join, so it will most likely refuse.

## Refused when joining

The window shows `Session ended: ...` with one of these:

| Message | Cause | Fix |
|---|---|---|
| `host rejected the connection: MirageNet protocol mismatch (host 3, you 2). ...` | Different MirageNet versions | Both install the same MirageNet version |
| `host rejected the connection: different game build. ...` | Different game exes | Both need the supported game build |
| `host rejected the connection: different MirageNet build (host ..., you ...). ...` | Different MirageNet code | Both install the same release, or build the same tag |
| `host refused the connection: wrong session password` | The password doesn't match the host's `[Network] Password` (LAN and direct IP only; Steam lobbies have none) | Ask the host for it and set it in your `MirageNet.ini`, then restart the game |
| `this session needs a password: set [Network] Password in MirageNet.ini` | The host has a password and you have none | As above |
| `the host has no password, but you set one ([Network] Password); refused, as this host can't prove who it is` | You set a password, the host has none. A host without a password can't prove who it is, so your MirageNet doesn't join it | If it is the right host, clear your `[Network] Password` (the session is then "not verified"), or ask the host to set the same password |
| `the host could not prove the session password ...` or `host refused the connection: the handshake failed (damaged or changed on the way)` | The join was changed on the way, or someone on the network path tried to sit in the middle | Try again; if it repeats, use another network, or Steam |
| `host refused the connection: different MirageNet build (the host's is newer and encrypted); install the same release` | Shown by an older MirageNet that joins a host with encryption | Both install the same release |
| `host refused the connection: too many wrong passwords from this address; try again later` | Five wrong passwords within a minute from your IP address lock it out for one minute after the fifth | Wait a minute, then join with the right password. Everyone behind the same router (or public IP address) shares this count |
| `host rejected the connection: the session is full (3 players)` | All of the host's player slots (`[Network] MaxPlayers`, 2-6) are taken | Wait for a free slot, or the host raises `MaxPlayers`, restarts the game and hosts again |
| `host refused the connection: the host is full` | LAN and direct IP: the host accepts as many connections as it has guest slots, plus four, counting joined players and connections that finished the encrypted handshake but haven't joined yet (unfinished handshakes don't count) | Wait about 10 seconds and try again |
| `the host did not answer` | No reply to the join within 20 seconds | See [Direct IP](#direct-ip) above |

Over Steam the window shows `Steam: ...` instead:

* `Steam: lobby refused entry (code ...; full or closed?)`: the lobby is full or was closed.
* `Steam: the host runs a different game build (...)`: different game exes.
* `Steam: could not join the lobby`, `Steam: lobby creation failed (Steam result ...)`, `Steam: Steam refused to
  create a lobby` or `Steam: Steam refused the lobby search`: Steam didn't do it, for example because Steam is
  offline. Try again.

## Disconnected

MirageNet doesn't reconnect by itself yet; join again. A guest sees `Session ended: lost connection to host (...)`
with one of these reasons:

* `connection timed out`: nothing arrived from the host for 10 seconds (LAN and direct IP) or 20 seconds (Steam);
* `no response for 12 s`: the host stopped answering heartbeats;
* `reliable data could not be delivered (connection lost)`: a message couldn't be delivered for 15 seconds;
* `peer disconnected: host closed`: the host's MirageNet shut its connections, for example when the game closed.

`Session ended: host closed the session (...)` means the host left. On the host, the log says `player 2 left (...)`
with a reason like those above, and `no join handshake within 10 s` drops a connection that never finished joining.

## Dropped out of an arena match

*Connection with other players lost* ends the match for you when nothing of you reached the others for a while: your
connection broke, or your game hung for more than about 40 seconds. If the match still runs, the game asks **Rejoin it?**
as soon as you are back in the lobby; later the centre circle, the arena terminal and Mirage Link offer it. If your
connection to the session is gone too, join the session again first.

| Message | Cause |
|---|---|
| `Could not rejoin: the match is over or about to end.` | The others finished it, or its last round is over |
| `Could not rejoin: your place in the match is not free.` | The others still see you in it (try again in a few seconds), someone else took the place, or another player came back while you were gone and their game doesn't know you |
| `Could not rejoin: you started the match with another character.` | Load the save of the character you started with; the others' games loaded that one. Rejoining is offered only with that character |
| `Could not rejoin: your command deck has commands it did not have when the match started.` | Take the new commands out of your deck |
| `Could not rejoin: this battle changes rooms, and there is no way back into it.` | Only the thirteenth battle; start it again together |
| `The match ended before you were back in it.` | The others finished while your game was still loading |
| `Could not get back into the match in time.` | Your game did not catch up within two minutes. Try again, and send both logs if it happens twice |

When the player who created the match leaves or loses the connection, it ends for everyone: their game runs the enemies.

If a game stutters or freezes in a match, the log says when and where: `FrameWatch: one frame took 2.8 s` and `FrameWatch:
no new frame for 1.5 s; the game is at ...`. Please send those lines.

## Steam not available

| Message | Cause | Fix |
|---|---|---|
| Window: `Waiting for Steam (start the game through Steam)`; when hosting: `Steam is not available yet (is Steam running and the game started through Steam?)` | Steam isn't running, the game wasn't started through Steam, or it is still starting (MirageNet waits for the first game frame, then retries every 2 seconds) | Start Steam, then the game from Steam. The log says `Steam networking ready` once it works |
| Log: `Steam API not usable: ...` | The game's Steam library couldn't be used | Report it with the log |
| Window: `Steam networking disabled in MirageNet.ini` | `[Network] Steam=false` | Set it to `true` and restart the game |
| `Opened the Steam invite dialog (needs the Steam overlay to be enabled).` but nothing opens | The Steam overlay is off | Turn on the Steam overlay for the game in Steam |
| Accepting an invite while in the game does nothing; log: `Steam callbacks unavailable: ...` | Invites can't be received in the running game | Check `[Network] SteamCallbacks=true` and restart the game. MirageNet also joins the lobby when Steam starts the game with an invite (`+connect_lobby`) |
| `Steam: found 0 public lobby(ies).` | The list shows only public MirageNet lobbies with your protocol version | Friends-only lobbies don't appear: join through an invite or the friend's Steam profile |

The test copy (`launch-instance2.cmd`) has Steam turned off on purpose: both copies share one Steam account. Connect
the two copies over LAN ([TESTING.md](TESTING.md#two-copies-of-the-game-on-one-pc)).

## Installing and removing

Messages from `install.cmd`, `uninstall.cmd` and the Linux scripts:

* **"Could not find ..."**: pass `-GameDir "<game folder>"` (`--game-dir` on Linux), or paste the folder in the guided
  mode. In Steam: right-click the game > Manage > Browse local files shows the folder.
* **"not the build MirageNet supports"**: the exe isn't the July 2024 Steam build. If Steam updated the game,
  MirageNet needs new addresses; `-Force` installs anyway, but the mod stays passive. See
  [Unsupported game build](#unsupported-game-build).
* **"Birth by Sleep is running"**: close the game (and a second test copy, if any) and run the script again.
* **"The build failed"**: nothing in the game folder was changed. Run `build.cmd` to see the compiler errors, or use
  a release ZIP.
* **Kept files after uninstall**: a `MirageNet.dll` that doesn't match the record (for example one copied by hand
  later), a `BouncyCastle.Cryptography.dll` that may be another mod's (without a record, one with no MirageNet
  assembly next to it) or a config that isn't MirageNet's is never deleted; remove it by hand if you're sure.
* **Windows blocked the download**: right-click the ZIP > Properties > Unblock, then extract it again.

## Still stuck

Open a **Bug report** (or a **Test result**, for a test session) on the
[issue forms](https://github.com/goldwalkerrr-khf/MirageNet/issues/new/choose), with the MirageNet version, the steps
and the relevant log lines. Never attach crash dumps, game files or your `MirageNet.ini`; for a crash, give the fault
offset from Event Viewer ([CONTRIBUTING.md](../CONTRIBUTING.md), Rule 2). Security problems go through
[SECURITY.md](../SECURITY.md), never a public issue.
