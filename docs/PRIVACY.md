# Privacy

What MirageNet sends, to whom, and what it keeps on your PC. In short: it sends what multiplayer needs to the players
you play with, nothing to anyone else, and keeps its logs free of names, chat and Steam IDs so they can be shared.

This page describes MirageNet 0.1.0. When the code and this page disagree, the code wins; please report it.

## What other players receive

### Players in your session

Everything goes through the host: guests send to the host, and the host passes it on to the others. The host's
MirageNet therefore receives everything every player sends.

| What | When | Notes |
|---|---|---|
| Your player name (at most 32 characters) and character | When you join, and in the player list the host sends to everyone | `[General] PlayerName`; when empty, your Steam name (if Steam is running) or `Player` |
| The MirageNet protocol version, a fingerprint of your game exe and the MirageNet build id | When you join | So the host can refuse different builds |
| Proof that you know the session password | When you join a LAN or direct-IP session with one | The password itself is never sent: the join proves it (SRP-6a). Not used over Steam |
| Your ready flag and ping | In the player list | |
| Where you are: world, room, character, position and facing | About 15 times a second while in a session | |
| The game's own network buffers for your player | About 60 times a second (`[Network] SendRate`), only while you are in the online Mirage Arena lobby (automatic while connected, or *Go online without a session*) or in a match together | What the PSP game exchanged: character, position, movement, equipment and the nickname the game keeps there; in a match also your health, attacks and group commands and the game's match data (the command decks you play with, scores and ready flags) |
| The effects of your moves in a match | While there are any | Which of the game's effects, where and in which colour, and whether your character is hidden for the move |
| Arena match messages | When you create, join, leave or start a match | Which match (type, options and its index in the match list), whether you stand in the centre circle, and the players' numbers in the match |
| Messages for rejoining a match | Every 3 seconds while a match you created runs; when you go back into one | The match, its round, and each player's number, character and whether they are playing. Going back: your character and command deck; you get the other players' (character, keyblade, deck) as they were at the start. All of it is kept in memory only, until the match ends |
| Chat lines (at most 300 characters) | When you send one | Relayed to every player in the session |
| A reason when you leave | When you leave | For example `left` or `game closing` |

### Anyone who scans your LAN while you host

When you click *Host on LAN*, MirageNet answers LAN scans on your `[Network] LanPort` (default UDP 47821). The answer
holds the session name, your player name, the number of players and the maximum, the mode, the port, the protocol
version, the game fingerprint, the MirageNet build id and a random number, new for every session you host, by which a
scan recognises one session that answers from several addresses of your PC. Anyone who can reach that port can ask: everyone on your
local network, and anyone on the internet if you forwarded the port.

### Steam lobbies

When you host through Steam, MirageNet stores these values in the Steam lobby, where everyone who can see the lobby can
read them:

| Lobby key | Value |
|---|---|
| `mn` | `1` (marks a MirageNet lobby) |
| `mn_proto` | The MirageNet protocol version |
| `mn_build` | The fingerprint of your game exe |
| `mn_mod` | The MirageNet build id |
| `mn_name` | The session name |
| `mn_host` | **Your Steam name** (not `PlayerName`) |
| `mn_mode` | The mode, for example `Lobby` |

*Host (public)* lists the lobby for everyone running MirageNet who refreshes the public lobby list; *Host (friends
only)* only for your Steam friends. Players in a Steam lobby can see each other's Steam accounts, as in any Steam
lobby. While you host or are in a Steam session, MirageNet sets your Steam rich presence to "Hosting a Mirage Arena
session" or "In a Mirage Arena session", which Steam can show to your friends; leaving clears it.

## Your IP address

* **LAN and direct IP (UDP):** MirageNet talks to the other PC directly, so the host sees each guest's IP address and
  each guest sees the host's. Guests don't talk to each other, so they don't see each other's addresses. Over the
  internet that is your public IP address. This traffic is **encrypted** (AES-256-GCM), and the session password
  never goes on the wire ([PROTOCOL-SECURITY.md](PROTOCOL-SECURITY.md)). How much that protects depends on the
  password:
  * **With a session password** ("encrypted, password-verified" in the Mirage Link window): only players who know
    the password can join, read or change the traffic.
  * **Without one** ("encrypted, not verified (no password)"): a passive listener can't read the traffic, but nothing
    proves who is on the other end, so someone on the network path could sit in the middle and read or change
    everything, chat included. Set a password when you play over a network you don't control.

  What stays visible on the network: the IP addresses and ports, the size and timing of the traffic, and LAN
  discovery replies (session name, host name, player counts, mode and build id), which are not encrypted. Discovery
  never carries the password, anything derived from it, or whether the session has one.
* **Steam:** MirageNet sends through Steam networking (`ISteamNetworkingMessages`) and addresses other players by
  Steam account, not by IP address. MirageNet never sends your IP address itself. Steam carries and encrypts the
  traffic and normally relays it through Valve's network, so other players don't see your IP address. Whether Steam
  may connect two players directly is Steam's decision and follows Steam's own settings; MirageNet doesn't change
  them.

## What MirageNet sends to nobody else

* No telemetry, statistics, crash reports or update checks. MirageNet contains no code that talks to a server of its
  own; it has none.
* The only other network traffic it causes: Steam's own services handle Steam lobbies, invites and rich presence, and
  when you type a host name (not an IP address) in *Direct IP*, Windows looks that name up in DNS.

## What MirageNet keeps on your PC

Everything is in the `MirageNet` folder next to the game exe (`<game>\MirageNet\`). Nothing is uploaded.

* **`MirageNet.ini`**, your settings: your player name, character and the session password, **in plain text**:
  the encryption covers the network, not this file. Don't share it, and use a password you use nowhere else.
* **`logs\MirageNet.log`** (and `MirageNet.prev.log`, the run before; `MirageNet.instance2.log` for the test copy):
  what MirageNet did, at most 64 MB per run. Logs are meant to be shareable in bug reports, so:
  * player names, session and lobby names, chat, Steam IDs, Steam names and Steam lobby IDs are kept out. Lines
    that would name a player use the slot number instead ("player 2 joined"). The test-suite checks this with a
    3-player session, chat, a rejected join and the Steam code paths ("Logs keep player names, chat and Steam IDs out";
    see [TESTING.md](TESTING.md#log-privacy));
  * public IPv4 addresses are masked as `x.x.x.x`. Local network addresses (`192.168.x.x`, `10.x.x.x` and the like)
    and `127.0.0.1` are kept, because they help with LAN problems and identify nobody outside your network;
  * the game folder's full path is not written in normal runs. Error lines can include a file path when Windows
    reports one, for example when the settings file can't be read or saved.

  Still, read an excerpt before you post it (see [CONTRIBUTING.md](../CONTRIBUTING.md), Rule 2).
* **`install.json`**, the install record: MirageNet's version and build id, whether it came from the sources or a
  release ZIP, the installed files and their SHA-256, your game exe's timestamp and size, the install time and the
  name of a config backup.
* **`research\`**, only if you turned research mode on (below).
* **`instance2\`** and **`instance3\`**, only if you used `launch-instance2.cmd` or `launch-instance3.cmd`: the test copies' own
  saves and settings, copied once from yours; settings you change later are copied again.

## Research mode

Research mode is for reverse engineering and is **off by default** (`[Research] Enabled=false`). When it is on,
MirageNet writes up to 400 memory dumps of the game's multiplayer objects (at most 2 KB each) to
`<game>\MirageNet\research\`, and logs which game functions run and where your character is. The dumps are game memory,
so they stay on your PC: never attach them to an issue or commit them. MirageNet never sends them anywhere. Research
mode used to be on by default; settings files that still have that old default (`true`) are moved to `false`.

## The word filter

Other players choose their own names, session names and chat. With `[General] FilterText=true` (the default),
MirageNet shows such text as `***` when it contains a word from its list (also written with digits or symbols for
letters, or with spaced or dotted letters) or a link (`http`, `www.`, `example.com`, "example dot com"). The whole text
is replaced, not just the word. It covers other players' names and chat, session and lobby names in the LAN and Steam
lists, and the reasons a host gives when it refuses you or closes the session. As host, you also mask the names of
players who join before the player list goes to everyone.

Your own text is never changed on your screen, and the filter changes only what you see: other players' MirageNet
decides what they see. The list is English and matches only the letters A to Z. `FilterText=false` shows everything
as sent.

## Deleting everything

* **Windows:** `uninstall.cmd -Purge` removes MirageNet's three files next to the exe (`MirageNet.dll`,
  `BouncyCastle.Cryptography.dll` unless it may be another mod's, and the `.exe.config`) and the whole `MirageNet`
  folder: settings, logs, research dumps, the test copy's saves and the install record. Without `-Purge`, the
  uninstaller keeps the folder (except the install record). If `MirageNet` is itself a link (a junction or symbolic
  link) to another folder, `-Purge` removes the link only: delete that folder by hand. See
  [INSTALL.md](INSTALL.md#uninstall).
* **Linux and Steam Deck:** `bash scripts/uninstall.sh --purge` does the same.
* **By hand:** delete `MirageNet.dll`, `BouncyCastle.Cryptography.dll` (unless another mod uses it),
  `KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config` and the `MirageNet` folder from the game folder.

What other players' MirageNet showed them, and what Steam keeps about your lobbies and rich presence, is outside
MirageNet's reach.
