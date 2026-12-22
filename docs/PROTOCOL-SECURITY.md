# LAN and direct-IP protocol security (UDP protocol v2)

This document specifies how MirageNet protects LAN and direct-IP connections, what it protects against and what it
doesn't. It is written for review: it should be enough, together with the code it names, to check the design and the
implementation without any other material. Reports go through [SECURITY.md](../SECURITY.md).

Code: `src/Net/UdpCrypto.cs` (handshake and records), `src/Net/UdpTransport.cs` (messages, cookie, states, limits),
`src/Net/Session.cs` (lockout, status text), `src/Net/NetService.cs` (refusal without the library). Every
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
| Password authentication and key agreement | SRP-6a (`Srp6Client`, `Srp6Server`, `Srp6VerifierGenerator`), RFC 5054 2048-bit group (`Srp6StandardGroups.rfc5054_2048`), SHA-256 |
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
  The COOKIE is not authenticated: a forged one only earns the guest another COOKIE from the host.

**Transcript.** th = SHA-256("MirageNet v2 transcript" | len(m1) | m1 | len(m2) | m2 | len(gp) | gp), where m1 and m2
are the exact datagrams of messages 1 and 2 (header, cookie and padding included) as each side sent or received them,
gp is the guest's public value from message 3, and each length is a u32 little-endian. The host chooses the mode and
the connection id in message 2, so both are in the transcript. The cookie exchange (message 0 and 0') is not hashed
on its own: message 0 carries nothing that message 1 doesn't repeat (the same nonce and crand), and the cookie itself
is part of m1. The cookie only proves reachability; it isn't secret and needs no binding beyond what m1 gives it.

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
   until a CHALLENGE comes (a new COOKIE replaces the cookie).
2. With a valid cookie, the host checks the lockout and the limits of section 8, then makes hrand and either b and B
   (password) or an X25519 key pair, assigns the connection id, sends CHALLENGE and keeps its exact bytes. A repeated
   HELLO (same address, same nonce, valid cookie) gets the same CHALLENGE again; nothing is recomputed.
3. The guest checks the mode against its own setting (section 7), computes its public value and K (or the shared
   secret), th and the keys, sends PROOF with M1, and resends it every 250 ms until ACCEPT or REFUSE comes.
4. The host asks the lockout again: if the address was locked out while this handshake was open, it sends REFUSE
   "too many wrong passwords ..." without checking the proof. Otherwise it computes K (or the shared secret), th and
   the keys, and compares M1 in constant time.
   - Wrong in a password session: the host forgets the attempt, counts a wrong password for the guest's address,
     and sends REFUSE "wrong session password". The guest shows it at once.
   - Wrong without a password, or a malformed proof: REFUSE "the handshake failed (damaged or changed on the way)".
   - Right, but the connection cap is reached: REFUSE "the host is full".
   - Right: the connection is up on the host, which sends ACCEPT with M2 and keeps its bytes for repeats of PROOF.
5. The guest compares M2 in constant time. Wrong: it closes with "the host could not prove the session password".
   Right: the connection is up.

Everything sent after step 4 (host) and step 5 (guest) is a record. Nothing from a connection reaches the session
layer before the handshake is complete; the session then runs its own HELLO (protocol, game fingerprint, build id,
name, character; no password) inside the records.

Unfinished host-side handshakes are not announced to the session, don't count toward the connection cap, and are
forgotten after 8 seconds (or sooner, section 8). A guest gives up after 8 seconds without a connection. Reasons in a
REFUSE (and in a peer's disconnect) are cut to 100 characters and lose control characters before the UI or the log
shows them.

## 5. Records

```
header (8) | packet number (u64, big-endian) | ciphertext | tag (16)
```

- Per direction: its own key and 4-byte nonce prefix. Nonce = prefix (4) | packet number (8, big-endian).
- Associated data: the header and the packet number (16 bytes). The type and connection id are therefore protected.
- Packet numbers start at 0 and go up by one for every record sent, resends included. A connection that reaches
  2^24 records in either direction is closed ("used up its packet numbers; join again"); there is no rekeying.
  Why 2^24: records are at most 1400 bytes, so one key encrypts at most 2^24 x 89 < 2^31 AES blocks (s). The
  birthday-type term of AES-GCM's confidentiality bound with 96-bit nonces, about s^2/2^128, stays below 2^-66; the
  forgery bound per attempt stays near 2^-128 times the record length in blocks. At 100 records a second each way
  the limit is reached after about 46 hours of one connection.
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
- Older builds (header version 1, no encryption): while hosting, their CONNECT gets a version-1 REFUSE in their own
  format, which they show as "host refused the connection: different MirageNet build (the host's is newer and
  encrypted); install the same release". The refusal is larger than the 12-byte CONNECT (about 100 bytes), so it is
  rationed (section 8: the reply budget), and a transport that isn't hosting sends none.
- A new guest that joins an old host gets no answer (the old host ignores version 2) and times out with "no answer
  from host". LAN discovery stays version 1 in both directions, and its reply carries the session protocol (now 4),
  so the browser already greys out sessions of the other version.
- The session protocol (`Session.ProtocolVersion`) is 4: its HELLO no longer carries the password.

## 8. Damping and lockout

- **Cookie first.** Every HELLO without a valid cookie is answered statelessly, at the cost of a few HMACs
  (section 4). Spoofed HELLOs therefore start no handshake, create no lockout entry and take no place under any
  limit below: only a sender that receives at its address gets further.
- **Wrong passwords:** five wrong password proofs from one IP address within 60 s lock that address out for 60 s.
  The lockout is asked at HELLO (refused before any exponentiation) and again at PROOF (a handshake opened before the
  lock started is refused without its proof being checked), so exactly five proofs per address and window are
  checked. The count is per IP address, so players behind one router share it.
- **Lockout table:** only a wrong password proof adds an entry; a lookup never does. It holds at most 4096 addresses
  (the least recently failed one makes room) and is swept for quiet entries every 10 s, not on every insert.
- **Cost per handshake:** a password handshake costs the host two 2048-bit exponentiations (B at HELLO, S at PROOF);
  a no-password one two X25519 operations.
- **Limits** (after the cookie): at most 4 unfinished handshakes per IP address (more get no answer), at most 16 in
  all (the oldest gives way to a new one), and at most 32 new handshakes per second in all (more get no answer).
  The connection cap (`MaxPlayers` - 1 + 4) counts finished connections only: unfinished handshakes can't fill it.
  A HELLO or a proof that finds the cap full gets "the host is full"; since only finished connections count, that
  means it really is full, and the guest stops.
- **Amplification:** a HELLO shorter than 320 bytes gets no answer, the COOKIE (44 bytes) and the CHALLENGE (305
  bytes) are smaller than the HELLO they answer, and a CHALLENGE goes only to a sender that returned a valid cookie.
  Two replies are larger than their request: the version-1 refusal to older builds (12 bytes in, about 100 out) and
  LAN discovery replies. While hosting, both share one reply budget: a burst of 40, refilled at 20 a second; beyond
  it requests are dropped unanswered. A spoofer can therefore make the host send at most about 20 such replies a
  second, a few KB/s, to a victim.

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
   wrong password, so an attacker on the path can lock a guest's address out by tampering with five joins. No worse
   than dropping its traffic; off the path it is not possible (cookie, unguessable connection ids and nonces).
5. **Attackers at real addresses.** An attacker that receives at its addresses can pass the cookie. From each address
   it gets at most 4 unfinished handshakes and 5 password checks a minute; from many addresses it can use the 32
   handshakes a second (each a 2048-bit exponentiation on the host's network thread) and push the 16 unfinished
   slots around, which slows real joins. Players behind the same router as the attacker share its per-address limits.
6. **Spoofed requests can use up the reply budget**, so for a while a real older build gets no refusal (it times
   out) and a real LAN scan may miss the host. Nothing else depends on it.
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

## 11. Review findings and fixes

An independent review of the first implementation found the cryptographic design sound and reported the following.
Each fix has a test in `tests/HardeningTests.cs` (or the installer tests) that runs the attack; each test failed on
the code before its fix and passes after it.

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
| i5 | Info | The 2^48 record limit was not justified | Lowered to 2^24 with the bound in section 5 | "the record limit per direction is conservative" |

## 12. Tests

In `tests/` (`MirageNet.Tests.exe`; see [TESTING.md](TESTING.md)):

- the published vectors above, and the handshake and record rules (`UdpCryptoTests.cs`);
- fuzzing of the challenge, proof and record decoders (`FuzzTests.cs`);
- over real sockets (`NetTests.cs`, "UDP security" tests): no payload, name, build id or password (UTF-8 and
  UTF-16) appears in any datagram, and every connection datagram is version 2; a wrong password is refused in under
  2.5 s without reaching the session; changed and replayed records are dropped by the record layer and the
  connection stays up; an old build's CONNECT gets the version-1 different-build refusal; a no-password session is
  shown as "not verified"; a guest with a password refuses a host without one; a short HELLO gets no answer, and a
  padded one without a cookie only a smaller COOKIE;
- the review findings above (`HardeningTests.cs`);
- the log check, extended: the password and anything that looks like 16 or more bytes of hex never reach the log;
- the 20% packet-loss test and the rest of the network tests, all over encrypted connections.

Each security test was checked against a build with the protection removed, and failed there.
