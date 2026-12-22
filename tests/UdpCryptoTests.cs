using System;
using System.Text;
using MirageNet.Net;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Agreement.Srp;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;

/// <summary>
/// UdpCrypto: published test vectors for the BouncyCastle primitives it uses (RFC 5054 SRP-6a, RFC 5869 HKDF,
/// RFC 7748 X25519, the GCM specification's AES-256 cases), then its own handshake, record layer and replay window.
/// </summary>
internal static class UdpCryptoTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static byte[] H(string hex)
    {
        if (hex.Length == 0) return new byte[0];
        return Org.BouncyCastle.Utilities.Encoders.Hex.Decode(hex);
    }

    private static string Hex(byte[] b)
    {
        return Org.BouncyCastle.Utilities.Encoders.Hex.ToHexString(b);
    }

    private static BigInteger Big(string hex)
    {
        return new BigInteger(hex, 16);
    }

    // ------------------------------------------------------------------ RFC 5054 Appendix B (1024-bit group, SHA-1)

    private const string SrpI = "alice";
    private const string SrpP = "password123";
    private const string SrpSalt = "BEB25379D1A8581EB5A727673A2441EE";
    private const string SrpK = "7556AA045AEF2CDD07ABAF0F665C3E818913186F";
    private const string SrpX = "94B7555AABE9127CC58CCF4993DB6CF84D16C124";
    private const string SrpV =
        "7E273DE8696FFC4F4E337D05B4B375BEB0DDE1569E8FA00A9886D8129BADA1F1822223CA1A605B530E379BA4729FDC59F105B4787E5186F5" +
        "C671085A1447B52A48CF1970B4FB6F8400BBF4CEBFBB168152E08AB5EA53D15C1AFF87B2B9DA6E04E058AD51CC72BFC9033B564E26480D78E9" +
        "55A5E29E7AB245DB2BE315E2099AFB";
    private const string SrpA = "60975527035CF2AD1989806F0407210BC81EDC04E2762A56AFD529DDDA2D4393";
    private const string SrpB = "E487CB59D31AC550471E81F00F6928E01DDA08E974A004F49E61F5D105284D20";
    private const string SrpAPub =
        "61D5E490F6F1B79547B0704C436F523DD0E560F0C64115BB72557EC44352E8903211C04692272D8B2D1A5358A2CF1B6E0BFCF99F921530EC" +
        "8E39356179EAE45E42BA92AEACED825171E1E8B9AF6D9C03E1327F44BE087EF06530E69F66615261EEF54073CA11CF5858F0EDFDFE15EFEAB3" +
        "49EF5D76988A3672FAC47B0769447B";
    private const string SrpBPub =
        "BD0C61512C692C0CB6D041FA01BB152D4916A1E77AF46AE105393011BAF38964DC46A0670DD125B95A981652236F99D9B681CBF87837EC99" +
        "6C6DA04453728610D0C6DDB58B318885D7D82C7F8DEB75CE7BD4FBAA37089E6F9C6059F388838E7A00030B331EB76840910440B1B27AAEAEEB" +
        "4012B7D7665238A8E3FB004B117B58";
    private const string SrpU = "CE38B9593487DA98554ED47D70A7AE5F462EF019";
    private const string SrpS =
        "B0DC82BABCF30674AE450C0287745E7990A3381F63B387AAF271A10D233861E359B48220F7C4693C9AE12B0A6F67809F0876E2D013800D6C" +
        "41BB59B6D5979B5C00A172B4A2A5903A0BDCAF8A709585EB2AFAFA8F3499B200210DCC1F10EB33943CD67FC88A2F39A4BE5BEC4EC0A3212DC3" +
        "46D7E474B29EDE8A469FFECA686E5A";

    private sealed class FixedClient : Srp6Client
    {
        private readonly BigInteger _a;
        public FixedClient(BigInteger a) { _a = a; }
        protected override BigInteger SelectPrivateValue() { return _a; }
        public BigInteger U { get { return u; } }
        public BigInteger X { get { return x; } }
    }

    private sealed class FixedServer : Srp6Server
    {
        private readonly BigInteger _b;
        public FixedServer(BigInteger b) { _b = b; }
        protected override BigInteger SelectPrivateValue() { return _b; }
        public BigInteger U { get { return u; } }
    }

    /// <summary>BouncyCastle's SRP-6a classes reproduce RFC 5054 Appendix B, and the 2048-bit group is RFC 5054's.</summary>
    public static void SrpRfc5054Vectors()
    {
        Srp6GroupParameters grp = Org.BouncyCastle.Crypto.Agreement.Srp.Srp6StandardGroups.rfc5054_1024;
        byte[] I = Encoding.UTF8.GetBytes(SrpI), P = Encoding.UTF8.GetBytes(SrpP), s = H(SrpSalt);
        Check(Srp6Utilities.CalculateK(new Sha1Digest(), grp.N, grp.G).Equals(Big(SrpK)), "k");
        var gen = new Srp6VerifierGenerator();
        gen.Init(grp, new Sha1Digest());
        BigInteger v = gen.GenerateVerifier(s, I, P);
        Check(v.Equals(Big(SrpV)), "v");
        var rnd = new SecureRandom();
        var client = new FixedClient(Big(SrpA));
        client.Init(grp, new Sha1Digest(), rnd);
        BigInteger A = client.GenerateClientCredentials(s, I, P);
        Check(client.X.Equals(Big(SrpX)), "x");
        Check(A.Equals(Big(SrpAPub)), "A");
        var server = new FixedServer(Big(SrpB));
        server.Init(grp, v, new Sha1Digest(), rnd);
        BigInteger B = server.GenerateServerCredentials();
        Check(B.Equals(Big(SrpBPub)), "B");
        Check(client.CalculateSecret(B).Equals(Big(SrpS)), "premaster S (client)");
        Check(server.CalculateSecret(A).Equals(Big(SrpS)), "premaster S (server)");
        Check(client.U.Equals(Big(SrpU)) && server.U.Equals(Big(SrpU)), "u");

        // The group UdpCrypto uses: RFC 5054's 2048-bit prime, g = 2, k = H(N | PAD(g)) with SHA-256.
        Srp6GroupParameters g2048 = UdpCrypto.SrpGroup;
        Check(g2048.N.BitLength == 2048 && g2048.G.Equals(BigInteger.Two), "2048-bit group");
        Check(g2048.N.Equals(Org.BouncyCastle.Crypto.Agreement.Srp.Srp6StandardGroups.rfc5054_2048.N), "the RFC 5054 2048-bit prime");

        // UdpCrypto's K = SHA-256(PAD(S)) equals BouncyCastle's own CalculateKey on the same S.
        BigInteger bcK = Srp6Utilities.CalculateKey(new Sha256Digest(), g2048.N, Big(SrpS));
        Check(Hex(UdpCrypto.SrpSessionKey(Big(SrpS))) == Hex(Org.BouncyCastle.Utilities.BigIntegers.AsUnsignedByteArray(32, bcK)),
              "K = SHA-256(PAD(S))");
    }

    // ------------------------------------------------------------------ RFC 5869 Appendix A.1-A.3 (SHA-256)

    private static readonly string[][] HkdfCases =
    {
        new[] { "0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b", "000102030405060708090a0b0c", "f0f1f2f3f4f5f6f7f8f9", "42",
                "3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865" },
        new[] { "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f202122232425262728292a2b2c2d2e2f303132333435363738393a3b3c3d3e3f404142434445464748494a4b4c4d4e4f",
                "606162636465666768696a6b6c6d6e6f707172737475767778797a7b7c7d7e7f808182838485868788898a8b8c8d8e8f909192939495969798999a9b9c9d9e9fa0a1a2a3a4a5a6a7a8a9aaabacadaeaf",
                "b0b1b2b3b4b5b6b7b8b9babbbcbdbebfc0c1c2c3c4c5c6c7c8c9cacbcccdcecfd0d1d2d3d4d5d6d7d8d9dadbdcdddedfe0e1e2e3e4e5e6e7e8e9eaebecedeeeff0f1f2f3f4f5f6f7f8f9fafbfcfdfeff",
                "82",
                "b11e398dc80327a1c8e7f78c596a49344f012eda2d4efad8a050cc4c19afa97c59045a99cac7827271cb41c65e590e09da3275600c2f09b8367793a9aca3db71cc30c58179ec3e87c14c01d5c1f3434f1d87" },
        new[] { "0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b", "", "", "42",
                "8da4e775a563c18f715f802a063c5a31b8a11f5c5ee1879ec3454e5f3c738d2d9d201395faa4b61a96c8" },
    };

    /// <summary>UdpCrypto.Hkdf reproduces RFC 5869's three SHA-256 cases.</summary>
    public static void HkdfRfc5869Vectors()
    {
        for (int n = 0; n < HkdfCases.Length; n++)
        {
            string[] c = HkdfCases[n];
            byte[] okm = UdpCrypto.Hkdf(H(c[0]), H(c[1]), H(c[2]), int.Parse(c[3]));
            Check(Hex(okm) == c[4], "HKDF case " + (n + 1) + ": " + Hex(okm));
        }
    }

    // ------------------------------------------------------------------ RFC 7748 section 6.1 (X25519)

    /// <summary>BouncyCastle's X25519 reproduces RFC 7748 section 6.1.</summary>
    public static void X25519Rfc7748Vector()
    {
        var alice = new X25519PrivateKeyParameters(H("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a"), 0);
        var bob = new X25519PrivateKeyParameters(H("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb"), 0);
        Check(Hex(alice.GeneratePublicKey().GetEncoded()) == "8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a", "Alice's public key");
        Check(Hex(bob.GeneratePublicKey().GetEncoded()) == "de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f", "Bob's public key");
        var ka = new X25519Agreement();
        ka.Init(alice);
        byte[] k1 = new byte[32];
        ka.CalculateAgreement(bob.GeneratePublicKey(), k1, 0);
        Check(Hex(k1) == "4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742", "shared secret");
    }

    // ------------------------------------------------------------------ The GCM specification, AES-256 test cases 13 and 14

    /// <summary>BouncyCastle's AES-256-GCM reproduces the GCM specification's test cases 13 and 14.</summary>
    public static void AesGcmKnownAnswers()
    {
        byte[] key = new byte[32], iv = new byte[12];
        var gcm = new GcmBlockCipher(new AesEngine());
        gcm.Init(true, new AeadParameters(new KeyParameter(key), 128, iv, null));
        byte[] t13 = new byte[16];
        gcm.DoFinal(t13, 0);
        Check(Hex(t13) == "530f8afbc74536b9a963b4f1c4cb738b", "case 13 tag " + Hex(t13));
        gcm = new GcmBlockCipher(new AesEngine());
        gcm.Init(true, new AeadParameters(new KeyParameter(key), 128, iv, null));
        byte[] p = new byte[16], c = new byte[32];
        int n = gcm.ProcessBytes(p, 0, 16, c, 0);
        gcm.DoFinal(c, n);
        Check(Hex(c) == "cea7403d4d606b6e074ec5d3baf39d18" + "d0d1c8a799996bf0265b98b5d48ab919", "case 14 " + Hex(c));
    }

    // ------------------------------------------------------------------ UdpCrypto's own handshake

    private static readonly byte[] Msg1 = Encoding.ASCII.GetBytes("message one, as sent");
    private static readonly byte[] Msg2Prefix = Encoding.ASCII.GetBytes("message two header");

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        Buffer.BlockCopy(a, 0, r, 0, a.Length);
        Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
        return r;
    }

    /// <summary>The result of one simulated handshake: each side's channel (null if it failed) and the error.</summary>
    internal sealed class Run
    {
        public SecureChannel Guest, Host;
        public ProofResult HostResult;
        public string GuestError;
    }

    /// <summary>
    /// Runs the four messages in memory. tamperChallenge and tamperAccept change what the guest receives (a MITM on the
    /// way); the messages are framed as the transport frames them (msg1 and msg2 are whole datagrams).
    /// </summary>
    internal static Run Handshake(string hostPassword, string guestPassword, Action<byte[]> tamperChallenge, Action<byte[]> tamperAccept)
    {
        var r = new Run();
        var guest = new GuestHandshake(guestPassword);
        byte[] msg1 = Concat(Msg1, guest.Crand);
        var host = new HostHandshake(HostCredentials.For(hostPassword), guest.Crand);
        byte[] msg2Host = Concat(Msg2Prefix, host.ChallengeBody);
        byte[] msg2Guest = (byte[])msg2Host.Clone();
        if (tamperChallenge != null) tamperChallenge(msg2Guest);
        byte[] proof;
        r.GuestError = guest.OnChallenge(msg1, msg2Guest, msg2Guest, Msg2Prefix.Length, msg2Guest.Length - Msg2Prefix.Length, out proof);
        if (r.GuestError != null) return r;
        byte[] accept;
        r.HostResult = host.OnProof(msg1, msg2Host, proof, 0, proof.Length, out accept, out r.Host);
        if (r.HostResult != ProofResult.Ok) return r;
        if (tamperAccept != null) tamperAccept(accept);
        r.Guest = guest.OnAccept(accept, 0, accept.Length);
        if (r.Guest == null) r.GuestError = "host proof refused";
        return r;
    }

    private static readonly byte[] Header = { (byte)'M', (byte)'N', 2, 3, 1, 0, 0, 0 };

    private static void ExpectTraffic(Run r, string what)
    {
        Check(r.Guest != null && r.Host != null, what + ": no channels (" + r.HostResult + ", " + r.GuestError + ")");
        byte[] payload = Encoding.UTF8.GetBytes("hello over " + what);
        byte[] rec = r.Guest.Seal(Header, payload, 0, payload.Length);
        byte[] got = r.Host.Open(rec, rec.Length);
        Check(got != null && Encoding.UTF8.GetString(got) == "hello over " + what, what + ": guest -> host");
        rec = r.Host.Seal(Header, payload, 0, payload.Length);
        got = r.Guest.Open(rec, rec.Length);
        Check(got != null && Encoding.UTF8.GetString(got) == "hello over " + what, what + ": host -> guest");
    }

    /// <summary>The right password connects both ways, password-verified; a wrong one is refused by the host at once.</summary>
    public static void PasswordHandshake()
    {
        Run ok = Handshake("correct horse", "correct horse", null, null);
        Check(ok.HostResult == ProofResult.Ok && ok.GuestError == null, "right password: " + ok.HostResult + ", " + ok.GuestError);
        ExpectTraffic(ok, "a password session");
        Check(ok.Guest.Mode == HandshakeMode.Password && ok.Guest.Verified && ok.Host.Verified, "password-verified");

        Run wrong = Handshake("correct horse", "correct horsf", null, null);
        Check(wrong.HostResult == ProofResult.WrongPassword && wrong.Host == null, "wrong password: " + wrong.HostResult);

        Run none = Handshake("correct horse", "", null, null);
        Check(none.GuestError != null && none.GuestError.Contains("password"), "a guest without a password: " + none.GuestError);

        // A guest with a password never accepts a host without one: that would let anyone on the path pose as the host.
        Run downgrade = Handshake("", "correct horse", null, null);
        Check(downgrade.GuestError != null && downgrade.GuestError.Contains("no password"), "downgrade: " + downgrade.GuestError);
    }

    /// <summary>No password: X25519, encrypted but not verified.</summary>
    public static void NoPasswordHandshake()
    {
        Run r = Handshake(null, null, null, null);
        ExpectTraffic(r, "a no-password session");
        Check(r.Guest.Mode == HandshakeMode.NoPassword && !r.Guest.Verified && !r.Host.Verified, "not verified");
        Check(r.Guest.StatusText.Contains("not verified") && r.Host.StatusText.Contains("not verified"), "status text: " + r.Guest.StatusText);
        Run p = Handshake("pw", "pw", null, null);
        Check(p.Guest.StatusText.Contains("password-verified") && !p.Guest.StatusText.Contains("not verified"), "status text: " + p.Guest.StatusText);
    }

    /// <summary>
    /// The proofs and keys are bound to the transcript: a challenge changed on the way (any field) makes the host refuse
    /// the proof, and a changed host proof makes the guest refuse the host.
    /// </summary>
    public static void TranscriptBinding()
    {
        int body = Msg2Prefix.Length;
        // [mode][hrand 16][salt 16][B 256] for a password host; flip a byte of the header, hrand, salt and B in turn.
        int[] offsets = { 0, body + 1, body + 1 + 16, body + 1 + 32 + 100 };
        foreach (int off in offsets)
        {
            int at = off;
            Run r = Handshake("pw", "pw", m => m[at] ^= 0x01, null);
            Check(r.Host == null && r.Guest == null, "a challenge changed at byte " + at + " still connected");
        }
        Run x = Handshake(null, null, m => m[body + 1 + 16 + 5] ^= 0x01, null);
        Check(x.Host == null && x.Guest == null, "a changed X25519 challenge still connected");
        Run m2 = Handshake("pw", "pw", null, a => a[3] ^= 0x80);
        Check(m2.Host != null && m2.Guest == null && m2.GuestError != null, "a changed host proof was accepted");
    }

    /// <summary>A replayed, reflected or changed record is dropped; records may arrive out of order within the window.</summary>
    public static void RecordTamperAndReplay()
    {
        Run r = Handshake("pw", "pw", null, null);
        byte[] payload = Encoding.UTF8.GetBytes("state update 0123456789");
        byte[] rec = r.Guest.Seal(Header, payload, 0, payload.Length);
        Check(rec.Length == Header.Length + payload.Length + UdpCrypto.RecordOverhead, "record length");
        Check(r.Host.Open(rec, rec.Length) != null, "first delivery");
        Check(r.Host.Open(rec, rec.Length) == null, "a replayed record was accepted");
        Check(r.Guest.Open(rec, rec.Length) == null, "a record reflected to its sender was accepted");
        for (int i = 0; i < rec.Length; i++)
        {
            byte[] t = r.Guest.Seal(Header, payload, 0, payload.Length);
            t[i] ^= 0x04;
            Check(r.Host.Open(t, t.Length) == null, "a record changed at byte " + i + " was accepted");
        }
        byte[] good = r.Guest.Seal(Header, payload, 0, payload.Length);
        Check(r.Host.Open(good, good.Length - 1) == null, "a truncated record was accepted");
        Check(r.Host.Open(good, good.Length) != null, "the channel still works after the drops");

        // Out of order inside the window is fine; older than the window, or seen, is dropped.
        var recs = new byte[70][];
        for (int i = 0; i < recs.Length; i++) recs[i] = r.Guest.Seal(Header, payload, 0, payload.Length);
        Check(r.Host.Open(recs[69], recs[69].Length) != null, "newest first");
        Check(r.Host.Open(recs[10], recs[10].Length) != null, "59 behind, inside the window");
        Check(r.Host.Open(recs[10], recs[10].Length) == null, "a replay inside the window");
        Check(r.Host.Open(recs[5], recs[5].Length) == null, "64 behind, outside the window");
    }

    /// <summary>The nonce is iv(4) | packet number (8, big-endian), the AAD the header plus the packet number; each record
    /// gets a new packet number, and at PacketNumberLimit (2^24) the sender moves to the next key epoch.</summary>
    public static void RecordNonces()
    {
        byte[] k1 = UdpCrypto.RandomBytes(32), k2 = UdpCrypto.RandomBytes(32), iv1 = UdpCrypto.RandomBytes(4), iv2 = UdpCrypto.RandomBytes(4);
        var a = new SecureChannel(k1, iv1, k2, iv2, HandshakeMode.Password);
        var b = new SecureChannel(k2, iv2, k1, iv1, HandshakeMode.Password);
        byte[] payload = { 1, 2, 3 };
        byte[] r0 = a.Seal(Header, payload, 0, payload.Length), r1 = a.Seal(Header, payload, 0, payload.Length);
        Check(Hex(r0) != Hex(r1), "two records of the same payload are equal");
        Check(r0[Header.Length + 7] == 0 && r1[Header.Length + 7] == 1 && r1[Header.Length] == 0, "packet numbers 0 and 1, big-endian");

        // Decrypt r1 independently with the documented nonce and AAD.
        byte[] nonce = new byte[12];
        Buffer.BlockCopy(iv1, 0, nonce, 0, 4);
        Buffer.BlockCopy(r1, Header.Length, nonce, 4, 8);
        byte[] aad = new byte[16];
        Buffer.BlockCopy(r1, 0, aad, 0, 16);
        var gcm = new GcmBlockCipher(new AesEngine());
        gcm.Init(false, new AeadParameters(new KeyParameter(k1), 128, nonce, aad));
        byte[] pt = new byte[gcm.GetOutputSize(r1.Length - 16)];
        int n = gcm.ProcessBytes(r1, 16, r1.Length - 16, pt, 0);
        n += gcm.DoFinal(pt, n);
        Check(n == 3 && pt[0] == 1 && pt[2] == 3, "independent decryption");

        // At the limit the sender moves to key epoch 1: packet numbers start again at 0, the field's top byte is 1.
        a.NextPacketNumber = UdpCrypto.PacketNumberLimit - 1;
        byte[] last = a.Seal(Header, payload, 0, payload.Length);
        Check(b.Open(last, last.Length) != null, "the last packet number of epoch 0 opens");
        byte[] first = a.Seal(Header, payload, 0, payload.Length);
        Check(first[Header.Length] == 1 && first[Header.Length + 7] == 0 && a.SendEpoch == 1, "epoch 1 starts at packet number 0");
        Check(b.Open(first, first.Length) != null && b.ReceiveEpoch == 1, "the receiver follows to epoch 1");
        // Epoch 1's key is HKDF over epoch 0's key (salt: its iv), labelled with the epoch number.
        byte[] k1e1, iv1e1;
        UdpCrypto.NextEpoch(k1, iv1, 1, out k1e1, out iv1e1);
        nonce = new byte[12];
        Buffer.BlockCopy(iv1e1, 0, nonce, 0, 4);
        Buffer.BlockCopy(first, Header.Length, nonce, 4, 8);
        Buffer.BlockCopy(first, 0, aad, 0, 16);
        gcm.Init(false, new AeadParameters(new KeyParameter(k1e1), 128, nonce, aad));
        pt = new byte[gcm.GetOutputSize(first.Length - 16)];
        n = gcm.ProcessBytes(first, 16, first.Length - 16, pt, 0);
        n += gcm.DoFinal(pt, n);
        Check(n == 3 && pt[0] == 1 && pt[2] == 3, "independent decryption in epoch 1");
    }

    /// <summary>The replay window on its own, against a list of what it has seen.</summary>
    public static void ReplayWindowRules()
    {
        var w = new ReplayWindow();
        var rng = new Random(77);
        var seen = new System.Collections.Generic.HashSet<ulong>();
        ulong top = 0;
        for (int i = 0; i < 20000; i++)
        {
            ulong pn = (ulong)Math.Max(0, (long)top + rng.Next(-80, 6));
            bool expect = !seen.Contains(pn) && (seen.Count == 0 || pn > top || top - pn < ReplayWindow.Size);
            bool got = w.MightAccept(pn);
            Check(got == expect, "pn " + pn + " (top " + top + "): window says " + got);
            if (got) { w.Accept(pn); seen.Add(pn); if (pn > top) top = pn; }
        }
        var big = new ReplayWindow();
        big.Accept(5);
        big.Accept(5 + 1000);
        Check(!big.MightAccept(5) && big.MightAccept(5 + 999 - 62) && !big.MightAccept(5 + 1000 - 64), "after a jump");
    }

    /// <summary>Our constant-time compare, the OS random source and the transcript hash's framing.</summary>
    public static void Helpers()
    {
        Check(UdpCrypto.FixedTimeEquals(new byte[] { 1, 2 }, new byte[] { 1, 2 }), "equal");
        Check(!UdpCrypto.FixedTimeEquals(new byte[] { 1, 2 }, new byte[] { 1, 3 }), "differ");
        Check(!UdpCrypto.FixedTimeEquals(new byte[] { 1, 2 }, new byte[] { 1, 2, 0 }), "lengths");
        Check(!UdpCrypto.FixedTimeEquals(null, new byte[0]), "null");
        byte[] r1 = UdpCrypto.RandomBytes(32), r2 = UdpCrypto.RandomBytes(32);
        Check(Hex(r1) != Hex(r2) && Hex(r1) != new string('0', 64), "random bytes");
        // Moving a byte from one transcript part to the next changes the hash (each part is length-prefixed).
        byte[] t1 = UdpCrypto.TranscriptHash(new byte[] { 1, 2 }, new byte[] { 3 }, new byte[] { 4 });
        byte[] t2 = UdpCrypto.TranscriptHash(new byte[] { 1 }, new byte[] { 2, 3 }, new byte[] { 4 });
        Check(t1.Length == 32 && Hex(t1) != Hex(t2), "transcript framing");
    }
}
