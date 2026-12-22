# LAN and direct-IP protocol security (UDP protocol v2)

This document specifies how MirageNet protects LAN and direct-IP connections, what it protects against and what it
doesn't. It is written for review: it should be enough, together with the code it names, to check the design and the
implementation without any other material. Reports go through [SECURITY.md](../SECURITY.md).

Code: `src/Net/UdpCrypto.cs` (handshake and records), `src/Net/UdpTransport.cs` (messages, cookie, states, limits),
`src/Net/RateLimit.cs` (the token buckets of section 8), `src/Net/Session.cs` (lockout, status text),
`src/Net/NetService.cs` (refusal without the library). Every
cryptographic primitive is taken from BouncyCastle.Cryptography 2.7.0 (net461, MIT), fetched by pinned SHA-256 at
build time (`src/Core/Dependencies.cs`). MirageNet implements no primitive itself; it composes them, which is what
review should focus on.

## 1. Scope

- Covers every connection over `UdpTransport`: LAN play and direct IP. Each connection is encrypted; there is no
  plaintext mode, not even for debugging.
- Steam play (`SteamTransport`) is unchanged: Steam networking carries and encrypts it, and the session password is
  not used there.
- LAN discovery (connectionless datagrams on the host's port) stays unencrypted. It carries listing data only: the
  session name, the host's player name, player counts, the mode, the port, the protocol, the game fingerprint and the
  build id. It never carries the password or anything derived from it, nor whether the session has one.
- MirageNet checks at start that BouncyCastle.Cryptography.dll next to it is the pinned file (SHA-256). If it isn't,
  LAN and direct-IP hosting and joining are refused with a message saying so; Steam play still works.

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
| Password authentication and key agreement | SRP-6a (`Srp6Client`, `Srp6Server`, `Srp6VerifierGenerator`), RFC 5054 2048-bit group (`Srp6StandardGroups.rfc5054_2048`), SHA-256, 256-bit private values a and b |
| Key agreement without a password | X25519 (`X25519PrivateKeyParameters`, `X25519Agreement`), ephemeral on both sides |
| Key schedule and proofs | HKDF-SHA256 (`HkdfBytesGenerator`, RFC 5869) |
| Transcript hash | SHA-256 (`Sha256Digest`) |
| Records | AES-256-GCM (`GcmBlockCipher(AesEngine)`), 96-bit nonce, 128-bit tag |
| Handshake cookie | HMAC-SHA256 (`HMac(Sha256Digest)`) under a random key that rotates (section 4) |
| Randomness | the operating system's generator: one `RNGCryptoServiceProvider` per process, always used under a lock, also through `SecureRandom(CryptoApiRandomGenerator)`. It makes every secret (SRP's a and b, X25519 keys, salts, the two 16-byte randoms, the cookie keys) and every value an attacker must not guess (connection ids, guest nonces, the LAN scan nonce). `System.Random` remains only in the test-only loss simulation (`UdpTransport.TestDropRate`) |
| Proof comparison | `UdpCrypto.FixedTimeEquals`: a constant-time byte compare of MirageNet's own (not `BigInteger` equality) |

SRP details: identity I = ASCII `MirageNet-v2` (fixed; there are no user names), password P = UTF-8 bytes of the
password as typed, salt 16 random bytes made fresh each time a host starts hosting, x = SHA-256(salt | SHA-256(I |
":" | P)), v = g^x mod N, k and u as BouncyCastle's SRP-6a computes them (SHA-256 over padded values). The premaster
secret S is padded to 256 bytes and hashed: K = SHA-256(PAD(S)). BouncyCastle refuses A = 0 and B = 0 (mod N).

**Private values a and b: 256 bits, a deliberate trade at RFC 5054's floor.** RFC 5054 (section 2.5) asks for SRP
private values of at least 256 bits. BouncyCastle's default draws them as long as the group (about 2048 bits).
MirageNet uses BouncyCastle's own extension point (`SelectPrivateValue`, overridden in `UdpCrypto.SrpServer` and
`UdpCrypto.SrpClient`) to draw exactly 256 bits from the OS generator with the top bit set
(`UdpCrypto.SrpPrivateExponent`). The 2048-bit group gives about 112 bits of security; a 256-bit exponent keeps
discrete-logarithm attacks on a or b (Pollard's kangaroo, about 2^128 steps) above that. What it buys is the host's
cost per handshake, measured on Mono 6 on the development machine (median of 9 runs, test "SRP private values are 256
bits"; Windows' .NET Framework is likely faster, not measured here):

| | full-size a and b (before) | 256-bit a and b (now) |
|---|---|---|
| host, per password handshake (B at HELLO, S at PROOF) | 61 ms | 12-13 ms |
| guest, per password handshake | 60 ms | 15 ms |

The RFC 5054 vectors still pass: they set a and b through the same extension point.

The published test vectors for each part pass in the test program (RFC 5054 appendix B, which uses the 1024-bit group
and SHA-1, plus a check of the 2048-bit group's prime; RFC 5869 cases A.1-A.3; RFC 7748 section 6.1; GCM
specification cases 13 and 14).

## 4. Handshake

All integers in the wire format are little-endian, except the record packet number (big-endian, section 5). Every
datagram starts with an 8-byte header: `'M' 'N'`, version, type, connection id (u32). Handshake messages carry
connection id 0 in the header; the guest's nonce (u32, from the OS generator, chosen per connection attempt) matches
answers to attempts.

| # | Message | Type | Sender | Body after the header |
|---|---|---|---|---|
| 0 | HELLO without a cookie | 1 | guest | nonce, crand (16), cookie (32 zero bytes), zero padding up to 320 bytes in all |
| 0' | COOKIE | 12 | host | nonce, cookie (32): 44 bytes in all |
| 1 | HELLO | 1 | guest | nonce, crand (16), cookie (32, as received), zero padding up to 320 bytes in all |
| 2 | CHALLENGE | 10 | host | nonce, connId (u32, from the OS generator, not 0), mode (1 = password, 2 = no password), hrand (16), then salt (16) and B (256, padded) or the host's X25519 public value (32) |
| 3 | PROOF | 11 | guest | nonce, connId, then A (256, padded) or the guest's X25519 public value (32), then M1 (32) |
| 4 | ACCEPT | 2 | host | nonce, connId, M2 (32) |
| - | REFUSE | 9 | host | nonce, reason (u16 length, UTF-8, at most 100 bytes) |

**Cookie.** Before it keeps any state, looks anything up, asks the lockout or computes anything beyond the cookie's
HMACs (at most three: checking against both keys and making a fresh one), the host makes the guest prove that it
receives datagrams at its source address and port:

- cookie = HMAC-SHA256(key, "MirageNet v2 cookie" | slot (u64) | address length (u8) | address bytes | port (u16) |
  nonce (u32)).
- The key is 32 bytes from the OS generator, made at start and replaced every 5 s; slot counts the replacements.
  Exactly one previous key is kept: a HELLO's cookie is accepted if it matches the current key with the current slot,
  or the previous key with the previous slot (both compared in constant time). A cookie therefore stays valid for at
  least 5 s and at most 10 s (`UdpTransport.CookieRotateMs`, `CookieLifetimeMs`); keys are per process and never
  leave it.
- A HELLO shorter than 320 bytes gets no answer. A HELLO whose cookie is missing, stale, or made for another address,
  port or nonce gets a fresh COOKIE (44 bytes, smaller than the 320-byte HELLO) and nothing else; nothing is stored.
- The guest answers a COOKIE by sending the HELLO again with the cookie in it (message 1), and keeps resending that.
  It keeps the first cookie it got: a later COOKIE (usually the answer to an earlier copy of its HELLO) replaces it
  only once the one it has is 5 s old and may have expired. The COOKIE is not authenticated: a forged one only earns
  the guest another COOKIE from the host.

**Transcript.** th = SHA-256("MirageNet v2 transcript" | len(m1) | m1 | len(m2) | m2 | len(gp) | gp), where m1 is the
exact datagram of message 1 with its 32-byte cookie field (bytes 28-59) set to zero, m2 the exact datagram of message
2, both as each side sent or received them, gp is the guest's public value from message 3, and each length is a u32
little-endian. Every other byte of message 1 is in m1: the header (its connection id included), the nonce, crand and
the padding, so a change to any of them on the path fails the handshake. The host chooses the mode and the connection
id in message 2, so both are in the transcript. The cookie exchange (message 0 and 0') is not hashed on its own:
message 0 carries nothing that message 1 doesn't repeat (the same nonce and crand).

Why the cookie is zeroed: it only proves that the guest receives at its address and port; it isn't secret and binds
nothing the transcript needs. And the two sides can't be sure to agree on it: a guest whose round trip is longer than
its 250 ms resend sends its cookie-less HELLO twice, and if the host's cookie key rotates between the two copies, the
guest gets two different COOKIEs. The host builds its handshake on the first HELLO with a valid cookie that arrives,
while the guest may have sent the other one. With the cookie in m1 the transcripts then differed, M1 didn't match,
and the right password was refused as wrong and counted toward the lockout (review finding R2-1). Zeroing the field on
both sides makes the transcript independent of which cookie got the guest in.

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
1. The guest sends HELLO without a cookie, takes the cookie from the COOKIE, and resends HELLO with it every 250 ms
   until a CHALLENGE comes (a later COOKIE replaces the cookie only once it is 5 s old).
2. With a valid cookie, the HELLO waits for the host's next serving round (every 125 ms), which takes the waiting
   addresses in fair turns (section 8). At its turn the host checks the lockout and the limits of section 8, then
   makes hrand and either b and B
   (password) or an X25519 key pair, assigns the connection id, sends CHALLENGE and keeps its exact bytes. A repeated
   HELLO (same address, same nonce, valid cookie) gets the same CHALLENGE again; nothing is recomputed.
3. The guest checks the mode against its own setting (section 7), computes its public value and K (or the shared
   secret), th and the keys, sends PROOF with M1, and resends it every 250 ms until ACCEPT or REFUSE comes.
4. The host asks the lockout again: if the address was locked out while this handshake was open, it sends REFUSE
   "too many wrong passwords ..." without checking the proof. Otherwise it computes K (or the shared secret), th and
   the keys, and compares M1 in constant time.
   - Wrong in a password session: the host forgets the attempt, counts a wrong password for the guest's address,
     and sends REFUSE "wrong session password". The guest shows it at once.
   - Malformed in a password session (the wrong length, or A = 0 mod N): the same, counted as a wrong password, but
     with REFUSE "the handshake failed (damaged or changed on the way)". The host paid for B either way, and only a
     sender that receives at the address can send a PROOF (it needs the connection id).
   - Wrong or malformed without a password: REFUSE "the handshake failed (damaged or changed on the way)"; nothing
     is counted (there is no lockout without a password).
   - Right, but the connection cap is reached: REFUSE "the host is full".
   - Right: the connection is up on the host, which sends ACCEPT with M2 and keeps its bytes for repeats of PROOF.

   On every refusal at this step the host forgets the attempt but keeps the refusal (section 8: the recent-refusals
   table). A repeated PROOF of that attempt (same address, port, nonce and connection id), which the guest sends when
   the REFUSE was lost, gets the same REFUSE again, within the refusal budget of section 8; it is not checked and
   counts toward nothing. So the guest still shows the reason within a few resends instead of timing out.
5. The guest compares M2 in constant time. Wrong: it closes with "the host could not prove the session password".
   Right: the connection is up.

Everything sent after step 4 (host) and step 5 (guest) is a record. Nothing from a connection reaches the session
layer before the handshake is complete; the session then runs its own HELLO (protocol, game fingerprint, build id,
name, character; no password) inside the records.

Unfinished host-side handshakes are not announced to the session, don't count toward the connection cap, and are
forgotten after 8 seconds (or sooner, section 8). A guest keeps trying for 15 seconds, enough to wait through a full
queue of section 8 (64 addresses at 8 a second) and still inside the session's 20 s join timeout, and then gives up
with "the host is busy or not answering". Reasons in a
REFUSE (and in a peer's disconnect) are cut to 100 characters and lose control characters before the UI or the log
shows them.

## 5. Records

```
header (8) | packet number field (u64, big-endian: epoch (8 bits) | packet number (56 bits)) | ciphertext | tag (16)
```

- Per direction: its own key and 4-byte nonce prefix, for the current key epoch. Nonce = prefix (4) | the packet
  number field (8, big-endian).
- Associated data: the header and the packet number field (16 bytes). The type, the connection id and the epoch are
  therefore protected.
- Packet numbers start at 0 in each epoch and go up by one for every record sent, resends included.
- **Key epochs instead of a record limit.** Each direction starts in epoch 0 with the key and prefix of section 4.
  After 2^24 records in an epoch (`UdpCrypto.PacketNumberLimit`), the sender moves to the next epoch e + 1 and starts
  again at packet number 0:
  key(e + 1) = HKDF-SHA256(IKM = key(e), salt = prefix(e), info = "MirageNet v2 rekey key" | e + 1 (u32), 32 bytes);
  prefix(e + 1) = HKDF-SHA256(IKM = key(e), salt = prefix(e), info = "MirageNet v2 rekey iv" | e + 1 (u32), 4 bytes).
  The field's top byte is the epoch mod 256. The receiver opens a record of epoch e + 1 with the derived next key;
  only when its tag checks out does the receiver move to e + 1 (with a fresh replay window). It keeps epoch e's key
  for records that arrive late, but only until the new epoch is a replay window old (a packet number of 64 or more
  has been accepted in it); then e's key is dropped, erased on a best-effort basis in managed memory (the library
  keeps its own copy). Records of any other epoch are dropped. The old key can't be computed from the new one.
- **When a connection ends** (either side, any reason) its channel zeroes the key and prefix arrays of every epoch it
  holds and drops them; a Seal after that throws and an Open returns nothing. This too is best effort: BouncyCastle's
  `KeyParameter` and the AES key schedule hold their own copies until the garbage collector reclaims them, and the
  runtime may have copied managed arrays. The next receive epoch, derived once when a record of it first arrives, is
  kept until that epoch starts or the connection ends; it follows from the current key, so keeping it exposes
  nothing more.
- Why 2^24 records per key: records are at most 1400 bytes, so one key encrypts at most 2^24 x 89 < 2^31 AES blocks
  (s). The birthday-type term of AES-GCM's confidentiality bound with 96-bit nonces, about s^2/2^128, stays below
  2^-66; the forgery bound per attempt stays near 2^-128 times the record length in blocks. Each epoch has its own
  key, so the bound applies per epoch, and a connection has no length limit: at 400 records a second in one direction
  an epoch lasts about 11.6 hours, and the change of epoch costs two HKDF calls and no round trip. (Before the review,
  a connection was closed at 2^24 records instead: review finding R2-6.)
- Receiving: a record is opened only if its connection id belongs to a connected connection from the same address
  and port. Per epoch, the receiver keeps the highest packet number seen and a 64-bit window below it. A packet number
  already seen, or 64 or more below the highest, is dropped before decryption. The window and the epoch move only
  after the tag checks. Any failure drops the datagram silently and counts it (`RejectedRecords`); the connection
  stays up.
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
- Older builds (header version 1, no encryption): while hosting, their CONNECT gets a version-1 REFUSE in their own
  format, which they show as "host refused the connection: different MirageNet build (the host's is newer and
  encrypted); install the same release". The refusal is larger than the 12-byte CONNECT (about 100 bytes), so it is
  rationed (section 8: the refusal budget), and a transport that isn't hosting sends none. Only a datagram that is
  exactly such a CONNECT (12 bytes, connection id 0, a nonzero nonce) gets one.
- A new guest that joins an old host gets no answer (the old host ignores version 2) and times out with "the host
  is busy or not answering". LAN discovery stays version 1 in both directions, and its reply carries the session protocol (now 4),
  so the browser already greys out sessions of the other version.
- The session protocol (`Session.ProtocolVersion`) is 4: its HELLO no longer carries the password.

## 8. Damping and lockout

- **Cookie first.** Every HELLO without a valid cookie is answered statelessly, at the cost of a few HMACs
  (section 4). Spoofed HELLOs therefore start no handshake, create no lockout entry and take no place under any
  limit below: only a sender that receives at its address gets further.
- **Wrong passwords:** five wrong password proofs from one IP address within 60 s lock that address out for 60 s.
  In a password session a malformed proof counts as a wrong one (section 4, step 4).
  The lockout is asked at HELLO (refused before any exponentiation) and again at PROOF (a handshake opened before the
  lock started is refused without its proof being checked), so exactly five proofs per address and window are
  checked. The count is per IP address, so players behind one router share it.
- **Lockout table:** only a wrong (or, with a password, malformed) proof adds an entry; a lookup never does. It holds
  at most 4096 addresses (the least recently failed one makes room) and is swept for quiet entries every 10 s, not on
  every insert.
- **Recent-refusals table** (`RecentRefusals`): only a refusal at PROOF (section 4, step 4) adds an entry: address,
  port, nonce, connection id and reason. That handshake started after a valid cookie, so the address is proven; a
  lookup never adds one. It holds at most 128 entries (the oldest makes room), each answered for 5 s. Each refusal
  ends one handshake, so the refusals within any 5 s are at most the 16 handshakes already open when it starts (the
  cap on unfinished handshakes below; an open one is forgotten after 8 s) plus those started within it (a burst of 8,
  then 8 a second: 48), 64 in all; the table holds twice that. If an entry were still pushed out, the only effect is
  the behaviour without the table for that guest: its repeated PROOF gets no answer, and it gives up after 15 s with
  "the host is busy or not answering". A repeat is answered only if all four fields match, and takes a token from
  the refusal budget below.
- **Cost per handshake:** a password handshake costs the host three 256-bit exponentiations in the 2048-bit group
  (B at HELLO; v^u and S at PROOF): about 12-13 ms on Mono (section 3). A no-password one costs two X25519
  operations, under 0.1 ms.
- **Rate limits** are token buckets (`RateLimit`): a burst, then a steady rate. Each kind of work has one bucket for
  all sources and one per source address, and a request is served only if both have a token. The per-source table
  only grows when a token is taken (so the shared bucket bounds it) and forgets sources whose bucket has refilled; it
  is swept only when it reaches 256 entries.
- **Handshake limits** (after the cookie): at most 4 unfinished handshakes per IP address (more get no answer), at
  most 16 in all (the oldest gives way to a new one), and new handshakes within 8 a second for all addresses (burst 8)
  and 0.5 a second per address (burst 4). Over a limit the HELLO gets no answer and the guest's resend tries again.
- **Fair turns** (`HandshakeQueue`). A HELLO with a valid cookie doesn't take a token when it arrives: it waits, one
  per address (a resend replaces it, and it is forgotten after 1 s without one), for the next serving round, every
  125 ms. Each round goes through the waiting addresses in turn while the budget lasts: first addresses not served in
  the last 60 s (the one waiting longest first), then the address served longest ago. An address over its own
  per-address share keeps its place. At most 64 addresses wait; a newcomer takes the place of the one whose turn is
  furthest away, or waits outside if every waiting address comes before it. The last-served times are kept for 60 s,
  at most 1024 of them (at 8 handshakes a second at most 480 are that recent). So addresses that send faster than
  anyone else gain nothing: a new guest goes ahead of every address that has already had a turn. (Before review
  finding R3-1 the budget was first come, first served, and 16 addresses at 0.5 a second each took all of it.)
  The connection cap (`MaxPlayers` - 1 + 4) counts finished connections only: unfinished handshakes can't fill it.
  A HELLO or a proof that finds the cap full gets "the host is full"; since only finished connections count, that
  means it really is full, and the guest stops.
- **Why 8 a second.** With 256-bit exponents, 8 password handshakes a second are about 10% of one core in crypto on
  Mono. Measured at saturation (40 loopback addresses running full password handshakes as fast as the host answers,
  no lockout, the host's poll loop timed over 10 s, Mono 6): the host served 8.7 handshakes a second and its network
  thread was busy 19-20% of the time in most runs; one run in three on the same machine measured about 50%, which
  matches the same work on a slower core. At 12 and 16 a second the same measurement gave 27-30% and 31-34%, above
  the 25% aimed for. The per-address rate is set so that 8 addresses take at most half of the steady budget (4 of 8 a
  second), leaving the rest to real guests; a test checks that a guest still joins under that load.
- **Amplification:** a HELLO shorter than 320 bytes gets no answer, the COOKIE (44 bytes) and the CHALLENGE (305
  bytes) are smaller than the HELLO they answer, and a CHALLENGE goes only to a sender that returned a valid cookie.
  Two replies are larger than their request: the version-1 refusal to older builds (12 bytes in, about 100 out) and
  LAN discovery replies (a 13-byte query, about 100-200 bytes out). A REFUSE sent again for a repeated PROOF (at most
  75 bytes) is smaller than that PROOF (80 bytes without a password, 304 with one), goes only to the address and port
  of a refused attempt, and shares the refusal budget. While hosting, each has its own budget: a burst of
  40, then 20 a second for all sources, and per source address a burst of 4, then 2 a second for refusals, and a
  burst of 8, then 4 a second for discovery replies (a LAN scan sends 4 queries, so two scans in a row get every
  answer, and a source's share refills faster than a slow spoofer of its address drains it). Only a valid request
  takes a token: a datagram that is exactly a version-1 CONNECT (section 7), or a PROOF that repeats a recently refused
  attempt, for a refusal, and a well-formed query for
  a discovery reply (the token is taken when the reply is sent, after `NetService` has parsed the query). Junk takes
  nothing, so it can't use up either budget, and one source can't use up the shared one. A spoofer can still make the
  host send at most 20 replies of each kind a second (a few KB/s) to victims, and to any one address at most 2
  refusals a second after a burst of 4 and 4 discovery replies a second after a burst of 8.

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
| 8 | Cookie round trip before the exponentiation? | Yes (changed after review): a stateless HMAC cookie before any state, admission work or exponentiation, plus the limits and the lockout |
| 9 | Group size | 2048-bit |
| 10 | DTLS instead of this record layer? | No |
| 11 | How the library ships | Fetched by pinned hash at build time; not in the repository; the release ZIP and the installers carry it |
| 12 | Size of the SRP private values a and b | 256 bits, RFC 5054's floor, through BouncyCastle's `SelectPrivateValue` (section 3); about a fifth of the host's cost with full-size values |
| 13 | Long connections | Key epochs: each direction derives its next key after 2^24 records (section 5); no forced reconnect |
| 14 | Cookie in the transcript? | No: m1 is message 1 with the cookie field zeroed; every other byte of it stays in (section 4) |

## 10. Open risks and questions for review

1. **Forward secrecy.** The intent: a recording of a password session stays unreadable even if the password becomes
   known later, because K depends on the ephemeral a and b; and an attacker who learns the password can still
   impersonate either side in new sessions. No-password sessions use ephemeral X25519 on both sides. Please check.
2. **No-password sessions are open to a man in the middle** (section 6). Accepted and shown in the UI.
3. **The guest gives up at the first bad CHALLENGE, ACCEPT or REFUSE.** None of them is authenticated before the
   handshake ends, so an attacker on the path (A2) can stop a join with a damaged message or a false reason. Off the
   path this needs the guest's nonce, which comes from the OS generator and is only sent to the host. It can't make
   a guest connect to the wrong host, and A2 can block traffic anyway. Kept.
4. **A changed handshake counts as a wrong password.** The host can't tell a changed HELLO, CHALLENGE or PROOF from a
   wrong password (and, with a password, counts a malformed proof too), so an attacker on the path can lock a guest's
   address out by tampering with five joins. No worse than dropping its traffic; off the path it is not possible
   (cookie, unguessable connection ids and nonces).
5. **Attackers at real addresses.** An attacker that receives at its addresses passes the cookie. Per address it gets
   at most 4 unfinished handshakes at a time and new ones at 0.5 a second after a burst of 4; with a password, its
   fifth failed proof (wrong or malformed) locks the address out for 60 s. Each handshake costs the host about 12-13
   ms of its network thread on Mono (section 8). With 16 or more addresses an attacker can still use the whole budget
   of 8 handshakes a second (measured at about 20% of the host's network thread on Mono) and push the 16 unfinished
   slots around, but it can't keep a new guest out by sending more: with fair turns (section 8) a guest that has not
   been served in the last minute goes ahead of every address that has, and is served within one or two rounds
   (tested with 16 and 32 flooding addresses: under 1 s). What remains: once the guest is waiting, only addresses that
   were waiting before it and haven't been served in the last minute go first, at most 63 of them, so it waits at
   most about 8 s of its 15 (tested with 64 addresses, about half not yet served when the guest arrives: 4.2 s). So
   the attacker doesn't have to keep the guest out for the whole 15 s: keeping all 64 places filled with such fresh
   addresses, replacing each one served (8 a second), for the first 15 - 8 = 7 s is enough, because the guest then
   waits its last 8 s behind them. That takes about 64 + 8 x 7 = 120 addresses it receives at to defeat one join
   attempt (measured: the guest joined with 120 flooding addresses and failed with 140, at about 3 Mbit/s), and
   about 64 + 480 = 544 to keep it up (an address counts as fresh again after 60 s), every one of them passing the
   cookie. A longer guest wait would raise the first figure (30 s: about 240). The guest's HELLO still gets in
   whenever it reaches a freed place first. Players behind the same router as the attacker share its per-address limits and its turns.
6. **Spoofed requests can use the reply budgets**, which only valid requests take from: an attacker that sends real
   discovery queries or old-build CONNECTs from many spoofed addresses can use up the shared 20 a second, so for a
   while a real older build gets no refusal (it times out) and a real LAN scan may miss the host. One source address
   can only take its own share. Spoofing a chosen player's address takes from that player's share: with 8 discovery
   replies a burst and 4 a second, a spoofer at 2 queries a second leaves the player's scans answered (tested), but a
   spoofer that keeps up 4 or more queries a second from the player's address (it needs no replies, so no real
   address) can still empty it and hide the host from that player's scans. Joining by address doesn't use discovery
   and isn't affected. Nothing else depends on these replies.
7. **Online guessing** is limited per IP address; an attacker with many addresses gets five guesses a minute for
   each. A weak password stays weak. A full lockout table (4096 addresses) forgets the least recently failed address
   first, so an attacker with thousands of addresses could make the host forget an older lock sooner.
8. **The password is stored in plain text** in `MirageNet.ini` on each player's PC, and a host keeps it in memory
   for the UI. Anyone with access to that file has it.
9. **The verifier and salt are made once per hosting**, so a host's v is the same for every guest of one session.
   v is never sent.
10. **Repeated HELLOs.** A HELLO with a valid cookie repeated while its attempt is unfinished gets the stored
    CHALLENGE; while the connection is up it is ignored; once the cookie expires (5 to 10 s) it gets a new COOKIE.
    A replayed HELLO with a still-valid cookie from the same address and port starts an attempt that can't finish
    without the guest's secrets, within the limits of section 8.
11. **Wine and older .NET.** On Windows `RNGCryptoServiceProvider` is the OS generator; under Wine or Proton it is
    Wine's implementation. The game runs on Windows, but players also use Proton.
12. **Library trust.** BouncyCastle is trusted as fetched: the package and DLL hashes are pinned and checked at build,
    install and start (where a mismatch turns LAN and direct IP off), but nobody here audited BouncyCastle itself.
13. **256-bit SRP private values** (section 3) sit exactly at RFC 5054's floor. They are a deliberate trade for the
    host's CPU against attackers at real addresses; the group itself (2048 bits, about 112-bit security) stays the
    weaker part. Please check.
14. **Key epochs** (section 5) are MirageNet's own construction from HKDF; the previous epoch's key is kept until the
    new epoch is 64 records old, for late records. Please check.
15. **The handshake budget was set from Mono measurements** on one machine (section 8). On Windows' .NET Framework
    the same budget probably costs less; on a slow PC it may cost more.
16. **Keys in memory.** Keys are dropped as soon as they aren't needed and their arrays zeroed (the key and IV
    arrays a handshake derives: on both sides as soon as the channel has its own copies, on the host when a proof is
    wrong, and on the guest when its attempt ends without a connection: refused, timed out, a wrong host proof or
    closed), but copies inside
    BouncyCastle and the runtime stay until the garbage collector reclaims them (section 5). Someone who can read the
    game process's memory can read the keys anyway while the connection is up.

## 11. Review findings and fixes

An independent review of the first implementation found the cryptographic design sound and reported the following
(rows 1-6 and i1-i5). A second review of the fixed code confirmed those fixes and reported rows R2-1 to R2-7, and a
third confirmed those and reported rows R3-1 to R3-5. A final pass over the third round's fixes found nothing
material and reported rows R4-1 and R4-2. Each fix has a test in `tests/HardeningTests.cs` (first
review), `tests/Hardening2Tests.cs` (second), `tests/Hardening3Tests.cs` (third) or the installer tests that runs the
attack; each test failed on the code before its fix and passes after it, unless the row says it is a guard (a test
that passes on both and fails when the fix is taken out).

| # | Severity | Finding | Fix | Test |
|---|---|---|---|---|
| 1 | Medium | Every HELLO from a new address added a lockout entry and swept the whole table: quadratic work from spoofed packets | Lookups never add entries; only a wrong proof does; the table is bounded (4096, least recently failed out) and swept on a 10 s timer | "HELLOs and admission checks create no lockout entries"; "the lockout table stays bounded, with linear work" (an operation counter, not a timer) |
| 2 | Medium | Connection ids and guest nonces came from `System.Random`, which .NET Framework seeds from the tick count: an off-path attacker could predict an id and lock a chosen player out with spoofed PROOFs | Ids, nonces and the LAN scan nonce come from the OS generator; no `System.Random` outside the test-only loss simulation | "no System.Random behind connection ids, nonces or handshakes"; "an off-path attacker can't predict a connection id and lock a player out" |
| 3 | Medium | A HELLO created state and cost an exponentiation before the sender proved its address: spoofed HELLOs could fill the cap, keep a player from joining, or stall the host | The stateless cookie round trip (section 4); unfinished handshakes no longer count toward the cap and are limited in all (16) | "a HELLO without a cookie gets a smaller COOKIE reply and leaves no state"; "a cookie works only for its address, port and nonce, and expires"; "spoofed HELLOs and unfinished handshakes don't fill the connection cap"; "spoofed HELLOs from a player's own address don't keep it from joining"; "spoofed HELLOs start no handshake work on a live host" |
| 4 | Low | The refusal to older builds (12 bytes in, about 100 out) and LAN discovery replies were amplifiers; the refusal's per-address limit reset after 256 addresses, and a transport that wasn't hosting answered too | One reply budget for both (burst 40, 20 a second), refusals only while hosting | "old-build refusals stay within the reply budget"; "a transport that is not hosting sends no old-build refusal"; "LAN discovery replies stay within the reply budget" |
| 5 | Low | A BouncyCastle hash mismatch at start only logged a warning | LAN and direct-IP hosting and joining are refused with a message; Steam play is unaffected | "without a matching BouncyCastle, LAN and direct-IP play are refused" |
| 6 | Low | The installers overwrote a different BouncyCastle.Cryptography.dll already in the game folder, and uninstall removed a matching one that was there before | A different file stops the install before any change; the pinned file already there is kept, recorded as pre-existing (also across reinstalls) and left by uninstall | test-install.ps1 and test-install.sh: "an existing BouncyCastle DLL: a different one stops the install; the pinned one is kept and left by uninstall" |
| i1 | Info | Proofs of handshakes opened before a lockout started were still checked, so more than five guesses fit in a window | The lockout is asked again at PROOF; such proofs are refused unchecked | "exactly five wrong passwords per window, even with handshakes held open" |
| i2 | Info | A REFUSE reason reached the UI and the log unbounded and with control characters | Cut to 100 characters, control characters removed | "a REFUSE reason is capped and loses control characters" |
| i3 | Info | A new `RNGCryptoServiceProvider` was made (and never disposed) for each `SecureRandom` | One generator per process, used under a lock | covered by the handshake tests |
| i4 | Info | The guest gives up at the first bad CHALLENGE, ACCEPT or REFUSE | Kept; documented (section 10, item 3) | - |
| i5 | Info | The 2^48 record limit was not justified | Lowered to 2^24 with the bound in section 5 (later replaced by key epochs, R2-6) | "the record limit per direction is conservative" (2^24 records per key) |
| R2-1 | Medium | A guest with a round trip over about 250 ms sends its cookie-less HELLO twice; when the cookie key rotated between the copies it got two COOKIEs, the host built its transcript on one cookie-HELLO and the guest on the other, and the right password was refused as wrong and counted toward the lockout | m1 is message 1 with the cookie field zeroed, on both sides (section 4, with the reason); the guest also keeps its first cookie until it is 5 s old | "a cookie key rotation during a slow join still lets the right password in"; "... still connects without a password"; guards: "a HELLO changed on the path (crand, padding, connection id) fails the handshake" (only the cookie is left out; it fails before the fix because the hand-built guest zeroes the cookie), "a guest keeps its first cookie until it may have expired" |
| R2-2 | Medium | CPU from real addresses: a password HELLO cost the host about 29 ms (a full-size b); a malformed PROOF (A = 0 mod N, wrong length) freed its slot uncounted; one address could use the whole 32-a-second budget, and 8 addresses kept the host's network thread 99% busy | Malformed proofs count toward the lockout in password sessions; a per-address handshake bucket (0.5 a second, burst 4); 256-bit SRP private values (section 3); the global budget lowered to 8 a second after measuring (section 8) | "malformed proofs count toward the password lockout"; "one address gets at most its own handshake rate" (a scripted clock: at most 4 + 0.5 x 10 in 10 s, 264 before); "unfinished handshakes from 8 addresses stay within their rates; a guest still joins" (at most 8 x 9 in 10 s, 319 before); "SRP private values are 256 bits" (prints the cost: 61 ms before, 12-13 ms after) |
| R2-3 | Low | Junk datagrams drained the shared reply budget: a token was taken before the datagram was read, so 100 junk datagrams a second left a real LAN scan 2 answers of 8 | Separate budgets for discovery replies and refusals; a token is taken only for a valid query (when the reply is sent) or an exact version-1 CONNECT; a per-source bucket (2 a second, burst 4) in each | "junk and one flooding source don't drain the LAN discovery replies"; "old-build refusals have their own budget, taken only by a valid CONNECT" |
| R2-4 | Info | After a hand install (INSTALL.txt step b), install.cmd or install.sh recorded MirageNet's own BouncyCastle DLL as pre-existing, so uninstall left it and a new pin stopped the install | The DLL counts as pre-existing only when there is neither a MirageNet.dll nor an install record (or the record already marks it); otherwise it is MirageNet's own and is replaced, also when a release changes the pin | test-install.ps1 and test-install.sh: "a hand install or an older pin: the BouncyCastle DLL is MirageNet's own and is replaced" |
| R2-5 | Info | Some tests guarded less than they seemed: the System.Random check only looked at fields by reflection, the off-path test searched 600000 seeds, and the lockout bound relied only on a counter the code increments itself | A source scan of `src/` for System.Random (the test loss filter is the one allowed use); the seed search cut to the last 20 s; a lockout test on a scripted session clock that counts the dictionary's own entries and the sweeps | "no System.Random in the sources except the test loss filter" (a guard); "an off-path attacker can't predict a connection id ..."; "the lockout table is swept on schedule and stays bounded (scripted clock)" |
| R2-6 | Info | 2^24 records per direction meant a forced disconnect after about 12 hours at 400 records a second | Key epochs: each direction moves to a new HKDF-derived key after 2^24 records, signalled by the epoch byte in the authenticated packet number field; the previous epoch is accepted only until the new one is 64 records old (section 5) | "key epochs replace the record limit (50 and 100 records per key)" and "a connection runs through dozens of key epochs without a drop" (an internal hook lowers the limit); "record nonces, packet numbers and the key epoch at the limit" (the real limit, with an independent decryption) |
| R2-7 | Info | Section 10 item 5 understated the cost per handshake and overstated the limits | Corrected (section 10, items 5 and 6) | - |
| R3-1 | Medium | Handshake starvation: the handshake budget was first come, first served, so 16 real addresses at their 0.5 a second each (about 0.5 Mbit/s of HELLOs in all) took all 8 a second, and a real guest never got a turn and failed after 8 s with a misleading "no answer from host" | Fair turns: cookie-valid HELLOs wait for a serving round every 125 ms, which serves never-served addresses first and then the one served longest ago (bounded tables; section 8); the global and per-address limits are unchanged. The guest keeps trying for 15 s and then says "the host is busy or not answering"; the residual is in section 10, item 5 | "a guest joins within 1 s while 16 addresses flood cookie-valid HELLOs" and "... 32 addresses ..." (scripted clock; the attackers are first in every batch); "a guest joins within 9 s while 64 addresses, half of them not yet served, ..." (the residual bound of section 10, item 5); "a guest keeps trying for 15 s and says the host may be busy"; "the fair-turn table orders turns and stays bounded" |
| R3-2 | Low | The installers treated a BouncyCastle DLL as MirageNet's own whenever MirageNet.dll or any install record was there, so another mod's different DLL next to a hand install, or next to an install whose record predates BouncyCastle, was overwritten (the consequence of R2-4's rule) | The DLL is MirageNet's only if the record lists it as MirageNet's with the file's SHA-256, or MirageNet was there and the file is one of MirageNet's published pins (`common.ps1`, `common.sh`); a file recorded as pre-existing, or the current pin with no MirageNet there, is kept as pre-existing; anything else stops the install with nothing changed | test-install.ps1 and test-install.sh: "a BouncyCastle DLL that is not provably MirageNet's stops the install, even next to MirageNet.dll" (MirageNet.dll and a foreign DLL; an old record without the DLL and a foreign DLL; a recorded DLL whose hash changed); "a hand install or a recorded older pin: the BouncyCastle DLL is MirageNet's own and is replaced"; the two pin lists are checked to be equal |
| R3-3 | Low | One scan sends 4 discovery queries, exactly the per-source burst, so a spoofer sending 2 queries a second from a chosen player's address kept that player's share empty and hid the host from their scans | The per-source discovery share is a burst of 8, then 4 a second (refusals keep 4 and 2); the global 20 a second still bounds replies; the residual is in section 10, item 6 | "two back-to-back scans are answered while a 2/s spoofer uses the same address" (scripted clock; 0 of 4 answered before) |
| R3-4 | Info | Key residue: `Epoch.Clear` zeroed the arrays but BouncyCastle's `KeyParameter` keeps its own copy, the derived next receive key lingered, and a closed connection's channel was never wiped | A closed connection's channel zeroes and drops every epoch, refuses to seal and opens nothing; cleared epochs drop their `KeyParameter`; section 5 now says erasure is best effort and why | "a closed connection's keys are zeroed and its channel refuses to seal" |
| R3-5 | Info | Nothing guarded that the guest's SRP client is the 256-bit `UdpCrypto.SrpClient` (it is built where it is used, and the exponent test builds its own) | A source scan: nothing in `src/` constructs BouncyCastle's `Srp6Server` or `Srp6Client` directly or derives another class from them, both host and guest construct the 256-bit classes, and both override `SelectPrivateValue` | "only the 256-bit SRP classes are constructed" (a guard) |
| R4-1 | Low | Section 10 item 5 said about 184 addresses were needed to defeat one join; a guest that gets a place still waits up to 8 s, so about 120 are enough | The figure is corrected (about 120; 140 measured to defeat a join) | none (documentation) |
| R4-2 | Info | With MirageNet already present, a byte-identical BouncyCastle DLL that another mod added later is taken as MirageNet's, and uninstall removes it | Documented in INSTALL.md: the file can be restored from that mod | none (documentation) |

## 12. Tests

In `tests/` (`MirageNet.Tests.exe`; see [TESTING.md](TESTING.md)):

- the published vectors above, and the handshake and record rules (`UdpCryptoTests.cs`);
- fuzzing of the challenge, proof and record decoders (`FuzzTests.cs`);
- over real sockets (`NetTests.cs`, "UDP security" tests): no payload, name, build id or password (UTF-8 and
  UTF-16) appears in any datagram, and every connection datagram is version 2; a wrong password is refused in under
  2.5 s without reaching the session, and within 1 s of a lost REFUSE (wrong password or lockout, scripted clock;
  `LostRefuseTests.cs`, which also checks that repeats stay within the refusal budget and the bounds of the
  recent-refusals table, and that it holds twice the most refusals the handshake limits allow within 5 s); the key
  and IV arrays a handshake derives are zeroed, on both sides once connected and on the guest after a refused, timed
  out or wrong-host-proof attempt (`KeyWipeTests.cs`); changed and replayed records are dropped by the record layer and the
  connection stays up; an old build's CONNECT gets the version-1 different-build refusal; a no-password session is
  shown as "not verified"; a guest with a password refuses a host without one; a short HELLO gets no answer, and a
  padded one without a cookie only a smaller COOKIE;
- the review findings above (`HardeningTests.cs`, `Hardening2Tests.cs` and `Hardening3Tests.cs`); attacks that depend
  on timing run on a scripted clock and are bounded by counts, not by time;
- the log check, extended: the password and anything that looks like 16 or more bytes of hex never reach the log;
- the 20% packet-loss test and the rest of the network tests, all over encrypted connections.

Each security test was checked against a build with the protection removed, and failed there.
