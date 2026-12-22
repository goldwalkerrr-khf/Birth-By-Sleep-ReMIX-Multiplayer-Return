# Security

MirageNet runs inside the game and accepts network traffic from other players, so security problems matter.

## Reporting a vulnerability

Please **don't open a public issue**. Report it privately through GitHub's
[private vulnerability reporting](https://github.com/goldwalkerrr-khf/MirageNet/security/advisories/new) (the
repository's **Security** tab, then **Report a vulnerability**). Include the MirageNet version, what an attacker
needs (for example: joined to your session, or only able to send packets to your port) and what they can do.
Never attach crash dumps or game files.

A maintainer answers within a week, works on a fix privately, and credits you in the release notes and
[CONTRIBUTORS.md](CONTRIBUTORS.md) if you want.

## In scope

* Anything a remote player or a stranger on the network can do through MirageNet: crashing or stalling a host or a
  guest, writing unexpected data into game memory, joining without the session password, exhausting connections.
* The LAN and direct-IP encryption: its design, threat model and open risks are in
  [docs/PROTOCOL-SECURITY.md](docs/PROTOCOL-SECURITY.md), written for review. Findings against it, or against how
  the code follows it, are welcome.
* Personal data leaking into logs, research dumps or the network (Steam IDs, names, paths, public IP addresses).
* The install and uninstall scripts touching anything outside the files they document.

## Out of scope

* The game itself and Steam. Report those to their publishers.
* Cheating between consenting players in a private session.

## Supported versions

Only the latest release and `main` get fixes. Every player must run the same build anyway; the handshake refuses
different ones.
