# LAN and direct-IP protocol security (UDP protocol v2)

This document specifies how MirageNet protects LAN and direct-IP connections, what it protects against and what it
doesn't. It is written for review: it should be enough, together with the code it names, to check the design and the
implementation without any other material. Reports go through [SECURITY.md](../SECURITY.md).

Code: `src/Net/UdpCrypto.cs` (handshake and records), `src/Net/UdpTransport.cs` (messages, states, limits),
`src/Net/Session.cs` (lockout, status text). Every cryptographic primitive is taken from BouncyCastle.Cryptography
2.7.0 (net461, MIT), fetched by pinned SHA-256 at build time (`src/Core/Dependencies.cs`). MirageNet implements no
primitive itself; it composes them, which is what review should focus on.

## 1. Scope

- Covers every connection over `UdpTransport`: LAN play and direct IP. Each connection is encrypted; there is no
  plaintext mode, not even for debugging.
- Steam play (`SteamTransport`) is unchanged: Steam networking carries and encrypts it, and the session password is
  not used there.
- LAN discovery (connectionless datagrams on the host's port) stays unencrypted. It carries listing data only: the
  session name, the host's player name, player counts, the mode, the port, the protocol, the game fingerprint and the
  build id.

## 2. Threat model

**Assets.**
1. The session password.
2. Chat text and player names.
3. Game state and events. Integrity matters more than secrecy here: events are written into game memory through
   the slot buffers.
4. The host's availability.

**Attackers.**
- **A1, passive:** on the LAN or the network path; reads every datagram.
- **A2, active on the path:** drops, changes, replays, reorders and injects datagrams, and spoofs source addresses.
- **A3, stranger:** can reach the host's port, doesn't know the password, may run modified code.
- **A4, member:** knows the password and is in the session (host or guest).

**Goals.**
- **G1:** the password never goes on the wire, and no attacker can test password guesses offline from what it
  sees or provokes. Online guesses are limited by the lockout (section 8).
- **G2:** in a password session, A1-A3 can neither read nor change any connected traffic, nor join.
- **G3:** a changed, replayed, reflected or truncated record is dropped before any of its content is parsed.
- **G4:** each connection has fresh keys; one connection's keys reveal nothing about another's.
- **G5:** no downgrade. A guest with a password never connects to a host that doesn't prove the same password; a
  host never accepts unencrypted or older-protocol connections.

**Non-goals.**
- No protection from A4. A member who knows the password is trusted with the session's content; the host sees and
  relays everything in clear, since it is the hub. Cheating between members is out of scope.
- **Sessions without a password are encrypted but not authenticated** (section 6). They stop A1, not A2: anyone on
  the path can sit in the middle, read and change everything. The UI shows such sessions as "encrypted, not verified
  (no password)".
- No identity beyond "knows the session password"; no hiding of traffic sizes, timing or IP addresses; no protection
  of LAN discovery; no protection of the password stored on disk (`MirageNet.ini` holds it in plain text).
- Denial of service is damped (section 8), not prevented.

## 3. Primitives and parameters

| Use | Choice (BouncyCastle class) |
|---|---|
| Password authentication and key agreement | SRP-6a (`Srp6Client`, `Srp6Server`, `Srp6VerifierGenerator`), RFC 5054 2048-bit group (`Srp6StandardGroups.rfc5054_2048`), SHA-256 |
| Key agreement without a password | X25519 (`X25519PrivateKeyParameters`, `X25519Agreement`), ephemeral on both sides |
| Key schedule and proofs | HKDF-SHA256 (`HkdfBytesGenerator`, RFC 5869) |
| Transcript hash | SHA-256 (`Sha256Digest`) |
| Records | AES-256-GCM (`GcmBlockCipher(AesEngine)`), 96-bit nonce, 128-bit tag |
| Randomness | the operating system's generator (`RNGCryptoServiceProvider`, wrapped as `SecureRandom(CryptoApiRandomGenerator)`) for every secret: SRP's a and b, X25519 keys, salts, the two 16-byte randoms |
| Proof comparison | `UdpCrypto.FixedTimeEquals`: a constant-time byte compare of MirageNet's own (not `BigInteger` equality) |

SRP details: identity I = ASCII `MirageNet-v2` (fixed; there are no user names), password P = UTF-8 bytes of the
password as typed, salt 16 random bytes made fresh each time a host starts hosting, x = SHA-256(salt | SHA-256(I |
":" | P)), v = g^x mod N, k and u as BouncyCastle's SRP-6a computes them (SHA-256 over padded values). The premaster
secret S is padded to 256 bytes and hashed: K = SHA-256(PAD(S)). BouncyCastle refuses A = 0 and B = 0 (mod N).

The published test vectors for each part pass in the test program (RFC 5054 appendix B, which uses the 1024-bit group
and SHA-1, plus a check of the 2048-bit group's prime; RFC 5869 cases A.1-A.3; RFC 7748 section 6.1; GCM
specification cases 13 and 14).

## 4. Handshake

All integers in the wire format are little-endian, except the record packet number (big-endian, section 5). Every
datagram starts with an 8-byte header: `'M' 'N'`, version, type, connection id (u32). Handshake messages carry
connection id 0 in the header; the guest's nonce (u32, random, chosen per connection attempt) matches answers to
attempts.

| # | Message | Type | Sender | Body after the header |
|---|---|---|---|---|
| 1 | HELLO | 1 | guest | nonce, crand (16), zero padding up to 320 bytes in all |
| 2 | CHALLENGE | 10 | host | nonce, connId (u32, random, not 0), mode (1 = password, 2 = no password), hrand (16), then salt (16) and B (256, padded) or the host's X25519 public value (32) |
| 3 | PROOF | 11 | guest | nonce, connId, then A (256, padded) or the guest's X25519 public value (32), then M1 (32) |
| 4 | ACCEPT | 2 | host | nonce, connId, M2 (32) |
| - | REFUSE | 9 | host | nonce, reason (u16 length, UTF-8, at most 100 bytes) |

**Transcript.** th = SHA-256("MirageNet v2 transcript" | len(m1) | m1 | len(m2) | m2 | len(gp) | gp), where m1 and m2
are the exact datagrams of messages 1 and 2 (header and padding included) as each side sent or received them, gp is
the guest's public value from message 3, and each length is a u32 little-endian. The host chooses the mode and the
connection id in message 2, so both are in the transcript.

**Key schedule.** IKM = K (password) or the raw 32-byte X25519 shared secret (no password). Salt = crand | hrand. Each
output is HKDF-SHA256(IKM, salt, info = label | th):

| Label (ASCII) | Bytes | Use |
|---|---|---|
| `MirageNet v2 guest proof` | 32 | M1 |
| `MirageNet v2 host proof` | 32 | M2 |
| `MirageNet v2 key guest->host` | 32 | record key, guest to host |
| `MirageNet v2 key host->guest` | 32 | record key, host to guest |
| `MirageNet v2 iv guest->host` | 4 | nonce prefix, guest to host |
| `MirageNet v2 iv host->guest` | 4 | nonce prefix, host to guest |

So the proofs (M1, M2) and the keys are both bound to the whole transcript. Standard SRP M1/M2 are not used; these
HKDF outputs take their place, and each side proves it holds K for this exact transcript.

**Steps.**
1. The guest sends HELLO and resends the same bytes every 250 ms until a CHALLENGE comes.
2. The host checks the limits of section 8 and the lockout, then makes hrand and either b and B (password) or an
   X25519 key pair, assigns the connection id, sends CHALLENGE and keeps its exact bytes. A repeated HELLO (same
   address, same nonce) gets the same CHALLENGE again; nothing is recomputed.
3. The guest checks the mode against its own setting (section 7), computes its public value and K (or the shared
   secret), th and the keys, sends PROOF with M1, and resends it every 250 ms until ACCEPT or REFUSE comes.
4. The host computes K (or the shared secret), th and the keys, and compares M1 in constant time.
   - Wrong in a password session: the host forgets the attempt, counts a wrong password for the guest's address,
     and sends REFUSE "wrong session password". The guest shows it at once.
   - Wrong without a password, or a malformed proof: REFUSE "the handshake failed (damaged or changed on the way)".
   - Right: the connection is up on the host, which sends ACCEPT with M2 and keeps its bytes for repeats of PROOF.
5. The guest compares M2 in constant time. Wrong: it closes with "the host could not prove the session password".
   Right: the connection is up.

Everything sent after step 4 (host) and step 5 (guest) is a record. Nothing from a connection reaches the session
layer before the handshake is complete; the session then runs its own HELLO (protocol, game fingerprint, build id,
name, character; no password) inside the records.

Unfinished host-side handshakes are not announced to the session, count toward the connection cap, and are forgotten
after 8 seconds. A guest gives up after 8 seconds without a connection.

## 5. Records

```
header (8) | packet number (u64, big-endian) | ciphertext | tag (16)
```

- Per direction: its own key and 4-byte nonce prefix. Nonce = prefix (4) | packet number (8, big-endian).
- Associated data: the header and the packet number (16 bytes). The type and connection id are therefore protected.
- Packet numbers start at 0 and go up by one for every record sent, resends included. A connection that reaches
  2^48 records is closed ("used up its packet numbers"); no rekeying.
- Receiving: a record is opened only if its connection id belongs to a connected connection from the same address
  and port. The receiver keeps the highest packet number seen and a 64-bit window below it. A packet number already
  seen, or 64 or more below the highest, is dropped before decryption. The window moves only after the tag checks.
  Any failure drops the datagram silently and counts it (`RejectedRecords`); the connection stays up.
- Overhead: 24 bytes per datagram. The largest unreliable payload drops to 1364 bytes.
- Reflection: each direction has its own key, so a record sent back to its sender fails the tag.

The reliable-delivery layer (sequence numbers, ACKs, fragments) is inside the records and unchanged.

## 6. Sessions without a password

A host without `[Network] Password` answers with an ephemeral X25519 public value instead of SRP. Both sides derive
the keys the same way, and M1 and M2 still prove that both hold the same shared secret for the same transcript.

This stops A1: a passive listener can't read anything, and records can't be changed or replayed on the way unless
someone sat in the middle from the start. It does **not** stop A2. Nothing ties the X25519 values to anyone, so an
active attacker on the path can complete one exchange with the guest and another with the host and relay
everything, reading and changing it. Such a session is anyone's to join anyway, so it has no password to protect; what
is lost is the privacy and integrity of chat and game traffic against someone on the path.

The UI says so: the Mirage Link window's session line ends with "encrypted, not verified (no password)", and a
password session's with "encrypted, password-verified". Use a password whenever you play over a network you don't
control.

## 7. Downgrade and compatibility

- A guest with a password refuses a host that answers in no-password mode ("the host has no password, but you set
  one ..."), since such a host proves nothing. A guest without a password that reaches a password host is told "this
  session needs a password".
- A host never answers version-2 handshakes in any weaker way; there is no negotiation.
- Older builds (header version 1, no encryption): their CONNECT gets a version-1 REFUSE in their own format, at most
  one per address per second, which they show as "host refused the connection: different MirageNet build (the host's
  is newer and encrypted); install the same release". Its body is short, so it can't amplify.
- A new guest that joins an old host gets no answer (the old host ignores version 2) and times out with "no answer
  from host". LAN discovery stays version 1 in both directions, and its reply carries the session protocol (now 4),
  so the browser already greys out sessions of the other version.
- The session protocol (`Session.ProtocolVersion`) is 4: its HELLO no longer carries the password.

## 8. Damping and lockout

- **Wrong passwords:** five wrong password proofs from one IP address within 60 s lock that address out for 60 s.
  During the lockout a HELLO gets REFUSE "too many wrong passwords from this address; try again later" before any
  exponentiation. The count is per IP address, so players behind one router share it.
- **Cost per handshake:** a password handshake costs the host two 2048-bit exponentiations (B at HELLO, S at PROOF);
  a no-password one two X25519 operations.
- **Limits:** at most 4 unfinished handshakes per IP address, at most 32 new handshakes per second in all, and the
  connection cap (`MaxPlayers` - 1 + 4, joined and unfinished together). A HELLO over a limit gets no answer (or
  "the host is full" for the cap).
- **Amplification:** a HELLO shorter than 320 bytes gets no answer. The largest answer to a HELLO is the 305-byte
  CHALLENGE, and repeats of it are only sent for repeats of the HELLO, so a spoofed sender gets out no more than it
  puts in.
- There is no stateless cookie round trip; an attacker that spoofs many addresses can keep the 32-per-second budget
  busy and delay real joins (section 10).

## 9. Decisions

| # | Question | Decision |
|---|---|---|
| 1 | Bind the transcript into the keys only, or also into explicit proofs? | Both: the keys and M1/M2 are HKDF outputs over th |
| 2 | Where does the password check live? | In the transport handshake. The password left the session HELLO; a wrong M1 counts toward the existing lockout |
| 3 | Does the host keep the password? | Only in the settings, for the UI. The transport keeps the salt and verifier; the password is never sent |
| 4 | Proof comparison | A constant-time compare of MirageNet's own over the HKDF outputs |
| 5 | A plaintext mode for debugging? | No |
| 6 | Forward secrecy | To be checked in review (section 10) |
| 7 | Randomness | The OS generator for every secret |
| 8 | Cookie round trip before the exponentiation? | No: rate limits and the lockout |
| 9 | Group size | 2048-bit |
| 10 | DTLS instead of this record layer? | No |
| 11 | How the library ships | Fetched by pinned hash at build time; not in the repository; the release ZIP and the installers carry it |

## 10. Open risks and questions for review

1. **Forward secrecy.** The intent: a recording of a password session stays unreadable even if the password becomes
   known later, because K depends on the ephemeral a and b; and an attacker who learns the password can still
   impersonate either side in new sessions. No-password sessions use ephemeral X25519 on both sides. Please check.
2. **No-password sessions are open to a man in the middle** (section 6). Accepted and shown in the UI.
3. **REFUSE is not authenticated.** Anyone on the path (A2), or anyone who sees a nonce, can make a guest give up a
   join with a false reason. It can't make a guest connect to the wrong host. A2 can block traffic anyway.
4. **A changed handshake counts as a wrong password.** The host can't tell a changed HELLO, CHALLENGE or PROOF from a
   wrong password, so an attacker on the path can lock a guest's address out by tampering with five joins. Again
   no worse than dropping its traffic.
5. **Spoofed-address floods** can use up the per-second handshake budget, so real guests wait and retry. A cookie
   round trip would fix this at the cost of one round trip; not done (decision 8).
6. **Online guessing** is limited per IP address; an attacker with many addresses gets five guesses a minute for
   each. A weak password stays weak.
7. **The password is stored in plain text** in `MirageNet.ini` on each player's PC, and a host keeps it in memory
   for the UI. Anyone with access to that file has it.
8. **The verifier and salt are made once per hosting**, so a host's v is the same for every guest of one session.
   v is never sent.
9. **Repeated HELLOs.** A HELLO repeated while its attempt is unfinished gets the stored CHALLENGE, not a new one;
   while the connection is up it is ignored; after the connection or attempt has ended, a replayed HELLO starts a new
   attempt that can't finish without the guest's secrets (bounded by section 8).
10. **Wine and older .NET.** On Windows `RNGCryptoServiceProvider` is the OS generator; under Wine or Proton it is
    Wine's implementation. The game runs on Windows, but players also use Proton.
11. **Library trust.** BouncyCastle is trusted as fetched: the package and DLL hashes are pinned and checked at build,
    install and start, but nobody here audited BouncyCastle itself.

## 11. Tests

In `tests/` (`MirageNet.Tests.exe`; see [TESTING.md](TESTING.md)):

- the published vectors above, and the handshake and record rules (`UdpCryptoTests.cs`);
- fuzzing of the challenge, proof and record decoders (`FuzzTests.cs`);
- over real sockets (`NetTests.cs`, "UDP security" tests): no payload, name, build id or password (UTF-8 and
  UTF-16) appears in any datagram, and every connection datagram is version 2; a wrong password is refused in under
  2.5 s without reaching the session; changed and replayed records are dropped by the record layer and the
  connection stays up; an old build's CONNECT gets the version-1 different-build refusal; a no-password session is
  shown as "not verified"; a guest with a password refuses a host without one; a short HELLO gets no answer;
- the log check, extended: the password and anything that looks like 16 or more bytes of hex never reach the log;
- the 20% packet-loss test and the rest of the network tests, all over encrypted connections.

Each security test was checked against a build with the protection removed, and failed there.
