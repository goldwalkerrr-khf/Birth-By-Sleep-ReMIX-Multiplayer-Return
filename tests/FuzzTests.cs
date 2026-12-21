using System;
using System.Collections.Generic;
using System.Text;
using MirageNet.Net;

/// <summary>
/// Deterministic fuzzing of everything that reads bytes from the network: WireReader, the session's host and guest
/// message handlers (fed through a fake transport's Received event), SlotCodec.TryDecode, the UDP ACK decoder and the
/// UdpCrypto decoders (challenge, proof, host proof, records). Every case is built from
/// its own Random(Seed + case), so a failure names the seed and case and can be replayed alone.
/// </summary>
internal static class FuzzTests
{
    public const int Seed = 20261221;
    private const int WireCases = 5000, SessionCases = 5000, SlotCases = 5000, AckCases = 5000;
    // Handshake cases with a password cost up to two 2048-bit exponentiations each, so there are fewer of them.
    private const int SrpCases = 150, X25519Cases = 1500, RecordCases = 5000;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static string Hex(byte[] b, int offset, int count)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < count && i < 64; i++) sb.Append(b[offset + i].ToString("x2"));
        if (count > 64) sb.Append("...");
        return sb.ToString();
    }

    private static Exception Failure(string what, int index, byte[] b, int offset, int count, Exception ex)
    {
        return new Exception(what + " fuzz: seed " + Seed + ", case " + index + ", bytes [" + Hex(b, offset, count) +
                             "] (offset " + offset + ", count " + count + "): " + ex.GetType().Name + ": " + ex.Message);
    }

    private static byte[] RandomBytes(Random rng, int maxLength)
    {
        var b = new byte[rng.Next(maxLength + 1)];
        rng.NextBytes(b);
        return b;
    }

    /// <summary>Truncates, flips bytes in, or extends a valid message.</summary>
    private static byte[] Mutate(Random rng, byte[] valid)
    {
        var b = (byte[])valid.Clone();
        switch (rng.Next(4))
        {
            case 0:
                Array.Resize(ref b, rng.Next(b.Length + 1));
                break;
            case 1:
            case 2:
                for (int n = 1 + rng.Next(3); n > 0 && b.Length > 1; n--) b[1 + rng.Next(b.Length - 1)] = (byte)rng.Next(256);
                break;
            default:
                int keep = b.Length;
                Array.Resize(ref b, keep + 1 + rng.Next(16));
                for (int i = keep; i < b.Length; i++) b[i] = (byte)rng.Next(256);
                break;
        }
        return b;
    }

    // ------------------------------------------------------------------ WireReader

    public static void WireReaderFuzz()
    {
        for (int i = 0; i < WireCases; i++)
        {
            var rng = new Random(Seed + i);
            byte[] data = i % 4 == 0 ? Truncated(rng) : RandomBytes(rng, 48);
            int offset = data.Length == 0 ? 0 : rng.Next(data.Length + 1);
            int count = rng.Next(data.Length - offset + 1);
            try
            {
                var r = new WireReader(data, offset, count);
                int end = offset + count;
                for (int op = 0; op < 16; op++)
                {
                    switch (rng.Next(10))
                    {
                        case 0: r.U8(); break;
                        case 1: r.U16(); break;
                        case 2: r.U32(); break;
                        case 3: r.I32(); break;
                        case 4: r.U64(); break;
                        case 5: r.F32(); break;
                        case 6: r.Str(); break;
                        case 7: r.Bool(); break;
                        case 8: r.Blob(rng.Next(64)); break;
                        default: r.Rest(); break;
                    }
                    Check(r.Remaining >= 0 && r.Position <= end, "reader ran past its slice");
                }
            }
            catch (WireException)
            {
                // documented: malformed or truncated input
            }
            catch (Exception ex)
            {
                throw Failure("WireReader", i, data, offset, count, ex);
            }
        }

        // Slices outside the array are refused up front.
        var small = new byte[8];
        int[][] bad = { new[] { -1, 4 }, new[] { 0, -1 }, new[] { 4, 5 }, new[] { 9, 0 } };
        foreach (int[] s in bad)
        {
            bool refused = false;
            try { new WireReader(small, s[0], s[1]); }
            catch (WireException) { refused = true; }
            Check(refused, "slice (" + s[0] + ", " + s[1] + ") of an 8-byte array was accepted");
        }
    }

    /// <summary>A prefix of a valid message, so reads stop part-way through a field.</summary>
    private static byte[] Truncated(Random rng)
    {
        var w = new WireWriter(64);
        w.U8(7).U16(65000).U32(0xDEADBEEF).U64(0x0123456789ABCDEFUL).F32(3.25f).Str("Mirage").Bool(true);
        w.Blob(new byte[] { 1, 2, 3 }, 0, 3);
        byte[] full = w.ToArray();
        var b = new byte[rng.Next(full.Length)];
        Buffer.BlockCopy(full, 0, b, 0, b.Length);
        return b;
    }

    // ------------------------------------------------------------------ SlotCodec

    public static void SlotCodecFuzz()
    {
        for (int i = 0; i < SlotCases; i++)
        {
            var rng = new Random(Seed + i);
            byte[] data;
            if (i % 2 == 0)
            {
                data = RandomBytes(rng, 64);
            }
            else
            {
                var plain = new byte[rng.Next(SlotCodec.BufferBytes + 1)];
                for (int k = 0; k < plain.Length; k++) if (rng.Next(8) == 0) plain[k] = (byte)(1 + rng.Next(255));
                data = Mutate(rng, SlotCodec.Encode(plain));
            }
            int offset = data.Length == 0 ? 0 : rng.Next(data.Length + 1);
            int count = rng.Next(data.Length - offset + 1);
            try
            {
                byte[] decoded;
                bool ok = SlotCodec.TryDecode(data, offset, count, out decoded);
                if (!ok)
                {
                    Check(decoded == null, "a failed decode returned a buffer");
                    continue;
                }
                Check(decoded != null && decoded.Length == SlotCodec.BufferBytes, "decoded buffer is not 0x400 bytes");
                // Whatever decodes must survive a clean re-encode.
                byte[] again;
                byte[] packed = SlotCodec.Encode(decoded);
                Check(SlotCodec.TryDecode(packed, 0, packed.Length, out again), "re-encoded buffer does not decode");
                for (int k = 0; k < again.Length; k++) Check(again[k] == decoded[k], "re-encode changed byte " + k);
            }
            catch (Exception ex)
            {
                throw Failure("SlotCodec", i, data, offset, count, ex);
            }
        }
        byte[] none;
        Check(!SlotCodec.TryDecode(null, 0, 0, out none), "null source decoded");
        Check(!SlotCodec.TryDecode(new byte[4], 3, 2, out none), "slice past the end decoded");
        Check(!SlotCodec.TryDecode(new byte[4], -1, 1, out none), "negative offset decoded");
    }

    // ------------------------------------------------------------------ Session

    /// <summary>An in-memory transport: the test raises its events, and sent messages are only counted.</summary>
    private sealed class FakeTransport : ITransport
    {
        public int SentCount;
        public string Name { get { return "fake"; } }
        public void Poll() { }
        public void Send(int connection, byte channel, Delivery delivery, byte[] data, int offset, int count) { SentCount++; }

        public void Disconnect(int connection, string reason)
        {
            var h = Disconnected;
            if (h != null) h(connection, reason);
        }

        public int GetRtt(int connection) { return -1; }
        public string Describe(int connection) { return "fake " + connection; }
        public void Dispose() { }

        public event Action<int> Connected;
        public event Action<int, string> Disconnected;
        public event Action<int, byte, byte[], int, int> Received;

        public void Connect(int connection)
        {
            var h = Connected;
            if (h != null) h(connection);
        }

        public void Deliver(int connection, byte channel, byte[] data, int offset, int count)
        {
            var h = Received;
            if (h != null) h(connection, channel, data, offset, count);
        }
    }

    private static byte[] Msg(WireWriter w) { return w.ToArray(); }

    private static byte[] Hello(string name)
    {
        return Msg(new WireWriter().U8(1).U16(Session.ProtocolVersion).U32(MirageNet.Core.GameBuild.Fingerprint)
                                   .Str(MirageNet.Mod.BuildId).Str(name).U8(3).Str(""));
    }

    private static byte[] Welcome(byte slot)
    {
        return Msg(new WireWriter().U8(2).U8(slot).U8(3).Str("Fuzz").Str("0.1.0").U8(0).Str(""));
    }

    private static byte[] Chat(byte slot, string text) { return Msg(new WireWriter().U8(5).U8(slot).Str(text)); }

    /// <summary>Valid messages a guest sends to the host.</summary>
    private static byte[][] HostBound(Random rng)
    {
        return new[]
        {
            Hello("Fuzzer"),
            Msg(new WireWriter().U8(7).U32((uint)rng.Next())),
            Msg(new WireWriter().U8(8).U32((uint)rng.Next())),
            Chat(1, "hi"),
            Msg(new WireWriter().U8(6).U8(2).Bool(true)),
            Msg(new WireWriter().U8(9).Str("bye")),
            Msg(new WireWriter().U8(20).U8(1).U8(1).U32(7)),
            Msg(new WireWriter().U8(30).U8(1).U8((byte)rng.Next(8)).U32(9)),
        };
    }

    /// <summary>Valid messages the host sends to a guest.</summary>
    private static byte[][] GuestBound(Random rng)
    {
        return new[]
        {
            Welcome(1),
            Msg(new WireWriter().U8(3).Str("no")),
            Msg(new WireWriter().U8(4).U8(2).U8(0).Str("Host").U8(2).U8(1).U16(30).U8(1).Str("Me").U8(3).U8(0).U16(0xFFFF)),
            Chat(0, "hi"),
            Msg(new WireWriter().U8(7).U32((uint)rng.Next())),
            Msg(new WireWriter().U8(8).U32((uint)rng.Next())),
            Msg(new WireWriter().U8(9).Str("bye")),
            Msg(new WireWriter().U8(10).U8(1).Str("arena")),
            Msg(new WireWriter().U8(20).U8(0).U8(1).U32(7)),
            Msg(new WireWriter().U8(30).U8(0).U8(255).U32(9)),
        };
    }

    private static byte[] SessionCase(Random rng, byte[][] valid)
    {
        switch (rng.Next(3))
        {
            case 0: return RandomBytes(rng, 48);
            case 1:
            {
                byte[] tail = RandomBytes(rng, 40);
                var b = new byte[tail.Length + 1];
                byte[] types = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 20, 30 };
                b[0] = types[rng.Next(types.Length)];
                Buffer.BlockCopy(tail, 0, b, 1, tail.Length);
                return b;
            }
            default: return Mutate(rng, valid[rng.Next(valid.Length)]);
        }
    }

    /// <summary>Copies a message into a larger array at a random offset, as transports hand over slices.</summary>
    private static byte[] Embed(Random rng, byte[] message, out int offset)
    {
        offset = rng.Next(4);
        var b = new byte[offset + message.Length + rng.Next(4)];
        for (int i = 0; i < b.Length; i++) b[i] = 0xEE;
        Buffer.BlockCopy(message, 0, b, offset, message.Length);
        return b;
    }

    public static void SessionHostFuzz()
    {
        var fake = new FakeTransport();
        Session host = Session.CreateHost(fake, new LocalPlayerInfo { Name = "Host" }, "Fuzz", 6);
        var chats = new List<string>();
        host.ChatReceived += (slot, name, text) => chats.Add(text);
        fake.Connect(1);
        fake.Deliver(1, Channels.Control, Hello("Guest"), 0, Hello("Guest").Length);
        Check(host.Members[1] != null, "the guest did not join the fake host");

        for (int i = 0; i < SessionCases; i++)
        {
            var rng = new Random(Seed + i);
            byte[] message = SessionCase(rng, HostBound(rng));
            int offset;
            byte[] data = Embed(rng, message, out offset);
            int conn = rng.Next(8) == 0 ? 2 + rng.Next(3) : 1;
            byte channel = (byte)rng.Next(Channels.Count + 1);
            try
            {
                fake.Deliver(conn, channel, data, offset, message.Length);
                if (i % 16 == 0) host.Poll();
                Check(host.State == SessionState.Joined, "the host closed its session");
                if (host.Members[1] == null) // the guest left (LEAVE): join it again
                {
                    byte[] hello = Hello("Guest");
                    fake.Deliver(1, Channels.Control, hello, 0, hello.Length);
                    Check(host.Members[1] != null, "the guest could not join again");
                }
            }
            catch (Exception ex)
            {
                throw Failure("Session host", i, data, offset, message.Length, ex);
            }
        }

        // Still usable: an ordinary chat from the guest is delivered and relayed.
        int sentBefore = fake.SentCount;
        byte[] chat = Chat(1, "after fuzz");
        fake.Deliver(1, Channels.Control, chat, 0, chat.Length);
        host.Poll();
        Check(chats.Contains("after fuzz"), "the host no longer handles chat after the fuzz run");
        Check(fake.SentCount > sentBefore, "the host stopped sending");
    }

    public static void SessionGuestFuzz()
    {
        FakeTransport fake = null;
        Session guest = null;
        var chats = new List<string>();
        int restarts = 0;
        Action start = () =>
        {
            fake = new FakeTransport();
            guest = Session.CreateGuest(fake, new LocalPlayerInfo { Name = "Guest" }, 1);
            guest.ChatReceived += (slot, name, text) => chats.Add(text);
            fake.Connect(1);
            byte[] welcome = Welcome(1);
            fake.Deliver(1, Channels.Control, welcome, 0, welcome.Length);
        };
        start();
        Check(guest.State == SessionState.Joined, "the fake guest did not join");

        for (int i = 0; i < SessionCases; i++)
        {
            var rng = new Random(Seed + i);
            byte[] message = SessionCase(rng, GuestBound(rng));
            int offset;
            byte[] data = Embed(rng, message, out offset);
            int conn = rng.Next(8) == 0 ? 2 + rng.Next(3) : 1;
            byte channel = (byte)rng.Next(Channels.Count + 1);
            try
            {
                fake.Deliver(conn, channel, data, offset, message.Length);
                if (i % 16 == 0) guest.Poll();
                if (guest.State == SessionState.Closed)
                {
                    // Documented: the host may reject the guest or close the session, and a WELCOME with a slot or
                    // player count outside the session closes it.
                    string reason = guest.CloseReason;
                    Check(reason.StartsWith("host rejected the connection") || reason.StartsWith("host closed the session") ||
                          reason.StartsWith("the host sent an invalid"),
                          "the guest closed for another reason: " + reason);
                    restarts++;
                    start();
                }
            }
            catch (Exception ex)
            {
                throw Failure("Session guest", i, data, offset, message.Length, ex);
            }
        }

        // Still usable: ordinary traffic in both directions.
        byte[] chat = Chat(0, "after fuzz");
        fake.Deliver(1, Channels.Control, chat, 0, chat.Length);
        guest.Poll();
        guest.BroadcastState(new byte[] { 1, 2, 3 });
        guest.SendChat("reply");
        Check(chats.Contains("after fuzz"), "the guest no longer handles chat after the fuzz run");
        Check(restarts > 0, "no case exercised a reject or close");
    }

    // ------------------------------------------------------------------ UDP ACK

    /// <summary>
    /// Each case writes an ACK for a random set of held sequence numbers (some past the window) and checks the round
    /// trip, including that the first three fields read alone (as a build without the bitmap reads them) are intact.
    /// Then random or damaged bytes go through the decoder: only WireException may escape, and a decoded ACK never
    /// claims anything outside the window.
    /// </summary>
    public static void AckFuzz()
    {
        const int window = 512; // UdpTransport's receive window
        var ack = new UdpTransport.Ack();
        var scratch = new byte[UdpTransport.Ack.MaxExtraBytes];
        for (int i = 0; i < AckCases; i++)
        {
            var rng = new Random(Seed + i);
            ushort next = (ushort)rng.Next(65536);
            var held = new HashSet<ushort>();
            int n = rng.Next(4) == 0 ? rng.Next(4) : rng.Next(600);
            int spread = rng.Next(2) == 0 ? 40 : 560;
            for (int k = 0; k < n; k++) held.Add((ushort)(next + 1 + rng.Next(spread)));
            var w = new WireWriter(16);
            byte channel = (byte)rng.Next(3);
            UdpTransport.Ack.Write(w, channel, next, held, scratch);
            byte[] valid = w.ToArray();
            try
            {
                Check(valid.Length <= 7 + 1 + UdpTransport.Ack.MaxExtraBytes, "ACK of " + valid.Length + " bytes");
                UdpTransport.Ack.Read(new WireReader(valid, 0, valid.Length), ack);
                Check(ack.Channel == channel && ack.Next == next, "channel or next changed in the round trip");
                for (int d = 1; d < window; d++)
                {
                    if (ack.Holds(d) != held.Contains((ushort)(next + d))) Check(false, "round trip differs at next + " + d);
                }
                var old = new WireReader(valid, 0, valid.Length);
                Check(old.U8() == channel && old.U16() == next && old.U32() == ack.Mask, "the first three fields changed");
                UdpTransport.Ack.Read(new WireReader(valid, 0, 7), ack);
                Check(ack.ExtraLength == 0, "an ACK without the bitmap read as having one");
            }
            catch (Exception ex)
            {
                throw Failure("ACK round-trip", i, valid, 0, valid.Length, ex);
            }

            byte[] data = rng.Next(2) == 0 ? Mutate(rng, valid) : RandomBytes(rng, 80);
            try
            {
                UdpTransport.Ack.Read(new WireReader(data, 0, data.Length), ack);
            }
            catch (WireException)
            {
                continue;
            }
            catch (Exception ex)
            {
                throw Failure("ACK", i, data, 0, data.Length, ex);
            }
            try
            {
                Check(ack.ExtraLength >= 0 && ack.ExtraLength <= UdpTransport.Ack.MaxExtraBytes, "bitmap length " + ack.ExtraLength);
                for (int d = -70000; d < 70000; d += d < -16 || d > window + 16 ? 997 : 1)
                {
                    if ((d < 1 || d >= window) && ack.Holds(d)) Check(false, "claims next + " + d + ", outside the window");
                }
            }
            catch (Exception ex)
            {
                throw Failure("ACK", i, data, 0, data.Length, ex);
            }
        }
    }

    private static readonly byte[] FuzzMsg1 = { (byte)'M', (byte)'N', 2, 1, 0, 0, 0, 0 };
    private static readonly byte[] FuzzMsg2 = { (byte)'M', (byte)'N', 2, 10, 0, 0, 0, 0 };

    /// <summary>
    /// The guest's challenge decoder (GuestHandshake.OnChallenge) on damaged and random challenges, for both modes:
    /// it returns an error or a proof and never throws.
    /// </summary>
    public static void ChallengeFuzz()
    {
        var hostPw = new HostHandshake(HostCredentials.For("pw"), new byte[UdpCrypto.RandLen]);
        var hostNone = new HostHandshake(HostCredentials.For(null), new byte[UdpCrypto.RandLen]);
        for (int i = 0; i < SrpCases + X25519Cases; i++)
        {
            var rng = new Random(Seed + 50000 + i);
            bool srp = i < SrpCases;
            byte[] valid = srp ? hostPw.ChallengeBody : hostNone.ChallengeBody;
            byte[] data = rng.Next(3) == 0 ? RandomBytes(rng, 400) : Mutate(rng, valid);
            if (rng.Next(4) == 0 && data.Length > 0) data[0] = (byte)rng.Next(4);   // other mode bytes too
            var guest = new GuestHandshake(srp ? "pw" : null);
            try
            {
                byte[] proof;
                string err = guest.OnChallenge(FuzzMsg1, data, data, 0, data.Length, out proof);
                Check((err == null) == (proof != null), "error and proof both set or both missing");
            }
            catch (Exception ex)
            {
                throw Failure("challenge", i, data, 0, data.Length, ex);
            }
        }
    }

    /// <summary>
    /// The host's proof decoder (HostHandshake.OnProof) on damaged and random proofs: never Ok, never throws, and a
    /// damaged password proof of the right length counts as a wrong password.
    /// </summary>
    public static void ProofFuzz()
    {
        for (int pass = 0; pass < 2; pass++)
        {
            bool srp = pass == 0;
            string pw = srp ? "pw" : null;
            var guest = new GuestHandshake(pw);
            var host = new HostHandshake(HostCredentials.For(pw), guest.Crand);
            byte[] msg2 = host.ChallengeBody;
            byte[] valid;
            Check(guest.OnChallenge(FuzzMsg1, msg2, msg2, 0, msg2.Length, out valid) == null, "no valid proof to start from");
            int cases = srp ? SrpCases : X25519Cases;
            for (int i = 0; i < cases; i++)
            {
                var rng = new Random(Seed + 60000 + pass * 10000 + i);
                byte[] data = rng.Next(3) == 0 ? RandomBytes(rng, 400) : Mutate(rng, valid);
                if (data.Length == valid.Length && UdpCrypto.FixedTimeEquals(data, valid)) continue;
                try
                {
                    byte[] accept;
                    SecureChannel ch;
                    ProofResult r = host.OnProof(FuzzMsg1, msg2, data, 0, data.Length, out accept, out ch);
                    Check(r != ProofResult.Ok && accept == null && ch == null, "a damaged proof was accepted (" + r + ")");
                    if (srp && data.Length == valid.Length) Check(r == ProofResult.WrongPassword, "counted as " + r);
                }
                catch (Exception ex)
                {
                    throw Failure(srp ? "password proof" : "X25519 proof", i, data, 0, data.Length, ex);
                }
            }
        }
    }

    /// <summary>
    /// The guest's host-proof check (GuestHandshake.OnAccept) and the record decoder (SecureChannel.Open) on damaged
    /// and random input: nothing damaged is ever accepted, nothing throws, and the channel still works afterwards.
    /// </summary>
    public static void RecordFuzz()
    {
        var guest = new GuestHandshake("pw");
        var host = new HostHandshake(HostCredentials.For("pw"), guest.Crand);
        byte[] msg2 = host.ChallengeBody, proof, accept;
        guest.OnChallenge(FuzzMsg1, msg2, msg2, 0, msg2.Length, out proof);
        SecureChannel hostCh, guestCh;
        Check(host.OnProof(FuzzMsg1, msg2, proof, 0, proof.Length, out accept, out hostCh) == ProofResult.Ok, "handshake");
        for (int i = 0; i < 2000; i++)
        {
            var rng = new Random(Seed + 80000 + i);
            byte[] data = rng.Next(3) == 0 ? RandomBytes(rng, 64) : Mutate(rng, accept);
            if (data.Length == accept.Length && UdpCrypto.FixedTimeEquals(data, accept)) continue;
            try
            {
                Check(guest.OnAccept(data, 0, data.Length) == null, "a damaged host proof was accepted");
            }
            catch (Exception ex)
            {
                throw Failure("host proof", i, data, 0, data.Length, ex);
            }
        }
        guestCh = guest.OnAccept(accept, 0, accept.Length);
        Check(guestCh != null, "the real host proof after the fuzzing");

        byte[] header = { (byte)'M', (byte)'N', 2, 3, 1, 0, 0, 0 };
        for (int i = 0; i < RecordCases; i++)
        {
            var rng = new Random(Seed + 90000 + i);
            byte[] payload = RandomBytes(rng, 200);
            byte[] valid = guestCh.Seal(header, payload, 0, payload.Length);
            byte[] data = rng.Next(3) == 0 ? RandomBytes(rng, 260) : Mutate(rng, valid);
            bool same = data.Length == valid.Length && UdpCrypto.FixedTimeEquals(data, valid);
            try
            {
                byte[] got = hostCh.Open(data, data.Length);
                if (!same) Check(got == null, "a damaged record was accepted");
            }
            catch (Exception ex)
            {
                throw Failure("record", i, data, 0, data.Length, ex);
            }
        }
        byte[] last = guestCh.Seal(header, new byte[] { 9 }, 0, 1);
        byte[] back = hostCh.Open(last, last.Length);
        Check(back != null && back.Length == 1 && back[0] == 9, "the channel works after the fuzzing");
    }
}
