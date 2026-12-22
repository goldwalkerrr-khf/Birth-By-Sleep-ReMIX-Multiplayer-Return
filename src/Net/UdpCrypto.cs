using System;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Agreement.Srp;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Prng;
using Org.BouncyCastle.Security;
using BigInteger = Org.BouncyCastle.Math.BigInteger;

namespace MirageNet.Net
{
    /// <summary>How a UDP session's keys were agreed.</summary>
    public enum HandshakeMode : byte
    {
        /// <summary>SRP-6a with the session password: both sides proved they know it.</summary>
        Password = 1,
        /// <summary>Ephemeral X25519 without a password: encrypted, but nobody is verified.</summary>
        NoPassword = 2,
    }

    /// <summary>What the host made of a guest's proof.</summary>
    public enum ProofResult
    {
        Ok,
        /// <summary>A well-formed proof that doesn't match: the password is wrong (counts toward the lockout).</summary>
        WrongPassword,
        /// <summary>Not a proof at all (wrong length, a refused public value, wrong mode).</summary>
        Malformed,
    }

    /// <summary>
    /// The cryptography of LAN and direct-IP sessions (docs/PROTOCOL-SECURITY.md): SRP-6a (RFC 5054, 2048-bit group,
    /// SHA-256) or X25519, then HKDF-SHA256 and AES-256-GCM records. Every primitive is BouncyCastle's; this class only
    /// chooses, frames and binds them. All secrets come from the operating system's random source.
    /// </summary>
    public static class UdpCrypto
    {
        public const int RandLen = 16, SaltLen = 16, SrpPublicLen = 256, X25519PublicLen = 32, ProofLen = 32;
        public const int KeyLen = 32, IvLen = 4, PacketNumberLen = 8, TagLen = 16;
        /// <summary>Bytes a record adds after the 8-byte datagram header: packet number and tag.</summary>
        public const int RecordOverhead = PacketNumberLen + TagLen;
        /// <summary>
        /// A channel never seals packet number 2^24 or later; the connection closes before that. With records of at most
        /// 1400 bytes that is under 2^31 AES blocks per key (docs/PROTOCOL-SECURITY.md, section 5).
        /// </summary>
        public const ulong PacketNumberLimit = 1UL << 24;
        /// <summary>The SRP identity I: there are no user names, one password per session.</summary>
        public const string SrpIdentity = "MirageNet-v2";

        private static readonly Srp6GroupParameters Group = Org.BouncyCastle.Crypto.Agreement.Srp.Srp6StandardGroups.rfc5054_2048;
        // One OS generator for the whole process, always used under its lock (also through OsRandom).
        private static readonly RandomNumberGenerator Os = new RNGCryptoServiceProvider();
        private static readonly RandomNumberGenerator SharedOs = new LockedOsRandom();

        private sealed class LockedOsRandom : RandomNumberGenerator
        {
            public override void GetBytes(byte[] data)
            {
                lock (Os) Os.GetBytes(data);
            }

            public override void GetNonZeroBytes(byte[] data)
            {
                lock (Os) Os.GetNonZeroBytes(data);
            }
        }

        /// <summary>RFC 5054's 2048-bit group, g = 2. Fixed: never sent, so it can't be negotiated down.</summary>
        public static Srp6GroupParameters SrpGroup { get { return Group; } }

        /// <summary>Bytes from the operating system's random source (RNGCryptoServiceProvider).</summary>
        public static byte[] RandomBytes(int n)
        {
            var b = new byte[n];
            lock (Os) Os.GetBytes(b);
            return b;
        }

        /// <summary>A BouncyCastle SecureRandom that draws from the operating system's random source.</summary>
        internal static SecureRandom OsRandom()
        {
            return new SecureRandom(new CryptoApiRandomGenerator(SharedOs));
        }

        /// <summary>HMAC-SHA256 (BouncyCastle), for the stateless handshake cookie.</summary>
        public static byte[] HmacSha256(byte[] key, byte[] data)
        {
            var mac = new Org.BouncyCastle.Crypto.Macs.HMac(new Sha256Digest());
            mac.Init(new KeyParameter(key));
            mac.BlockUpdate(data, 0, data.Length);
            var r = new byte[mac.GetMacSize()];
            mac.DoFinal(r, 0);
            return r;
        }

        /// <summary>
        /// True when both arrays have the same length and bytes. Its time depends only on the length, not on where the
        /// bytes differ, so a proof can't be guessed byte by byte from response times.
        /// </summary>
        public static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        /// <summary>HKDF-SHA256 (RFC 5869): extract with salt, expand with info, to len bytes.</summary>
        public static byte[] Hkdf(byte[] ikm, byte[] salt, byte[] info, int len)
        {
            var g = new HkdfBytesGenerator(new Sha256Digest());
            g.Init(new HkdfParameters(ikm, salt, info));
            var okm = new byte[len];
            g.GenerateBytes(okm, 0, len);
            return okm;
        }

        /// <summary>
        /// The transcript hash th: SHA-256 over a label and each part with a 4-byte little-endian length in front.
        /// The parts are the exact first two datagrams and the guest's public value.
        /// </summary>
        public static byte[] TranscriptHash(byte[] msg1, byte[] msg2, byte[] guestPublic)
        {
            var d = new Sha256Digest();
            byte[] label = Encoding.ASCII.GetBytes("MirageNet v2 transcript");
            d.BlockUpdate(label, 0, label.Length);
            foreach (byte[] part in new[] { msg1, msg2, guestPublic })
            {
                byte[] len = BitConverter.GetBytes(part.Length);
                if (!BitConverter.IsLittleEndian) Array.Reverse(len);
                d.BlockUpdate(len, 0, 4);
                d.BlockUpdate(part, 0, part.Length);
            }
            var th = new byte[32];
            d.DoFinal(th, 0);
            return th;
        }

        /// <summary>SRP's K = SHA-256(PAD(S)), S padded to the group's 256 bytes (the same as BouncyCastle's CalculateKey).</summary>
        public static byte[] SrpSessionKey(BigInteger s)
        {
            byte[] padded = Org.BouncyCastle.Utilities.BigIntegers.AsUnsignedByteArray(SrpPublicLen, s);
            var d = new Sha256Digest();
            d.BlockUpdate(padded, 0, padded.Length);
            var k = new byte[32];
            d.DoFinal(k, 0);
            Array.Clear(padded, 0, padded.Length);
            return k;
        }

        internal static byte[] Encode(BigInteger n)
        {
            return Org.BouncyCastle.Utilities.BigIntegers.AsUnsignedByteArray(SrpPublicLen, n);
        }

        internal static byte[] Slice(byte[] b, int off, int len)
        {
            var r = new byte[len];
            Buffer.BlockCopy(b, off, r, 0, len);
            return r;
        }

        /// <summary>The six values every handshake derives from its shared secret, salted with both randoms and bound
        /// to the transcript hash.</summary>
        internal sealed class Keys
        {
            public byte[] GuestProof, HostProof, GuestToHostKey, HostToGuestKey, GuestToHostIv, HostToGuestIv;

            public void Clear()
            {
                foreach (byte[] b in new[] { GuestToHostKey, HostToGuestKey, GuestToHostIv, HostToGuestIv })
                    if (b != null) Array.Clear(b, 0, b.Length);
            }
        }

        internal static Keys Derive(byte[] ikm, byte[] crand, byte[] hrand, byte[] th)
        {
            byte[] salt = new byte[crand.Length + hrand.Length];
            Buffer.BlockCopy(crand, 0, salt, 0, crand.Length);
            Buffer.BlockCopy(hrand, 0, salt, crand.Length, hrand.Length);
            var k = new Keys();
            k.GuestProof = Hkdf(ikm, salt, Info("MirageNet v2 guest proof", th), ProofLen);
            k.HostProof = Hkdf(ikm, salt, Info("MirageNet v2 host proof", th), ProofLen);
            k.GuestToHostKey = Hkdf(ikm, salt, Info("MirageNet v2 key guest->host", th), KeyLen);
            k.HostToGuestKey = Hkdf(ikm, salt, Info("MirageNet v2 key host->guest", th), KeyLen);
            k.GuestToHostIv = Hkdf(ikm, salt, Info("MirageNet v2 iv guest->host", th), IvLen);
            k.HostToGuestIv = Hkdf(ikm, salt, Info("MirageNet v2 iv host->guest", th), IvLen);
            return k;
        }

        private static byte[] Info(string label, byte[] th)
        {
            byte[] l = Encoding.ASCII.GetBytes(label);
            var info = new byte[l.Length + th.Length];
            Buffer.BlockCopy(l, 0, info, 0, l.Length);
            Buffer.BlockCopy(th, 0, info, l.Length, th.Length);
            return info;
        }

        internal static byte[] PasswordBytes(string password)
        {
            return Encoding.UTF8.GetBytes(password ?? "");
        }
    }

    /// <summary>
    /// What a host needs to answer guests: for a password, a fresh salt and the SRP verifier made from it (the password
    /// itself is not kept here); without one, nothing.
    /// </summary>
    public sealed class HostCredentials
    {
        internal readonly HandshakeMode Mode;
        internal readonly byte[] Salt;
        internal readonly BigInteger Verifier;

        private HostCredentials(HandshakeMode mode, byte[] salt, BigInteger verifier)
        {
            Mode = mode;
            Salt = salt;
            Verifier = verifier;
        }

        /// <summary>Credentials for hosting with this password; null or empty means no password (X25519).</summary>
        public static HostCredentials For(string password)
        {
            if (string.IsNullOrEmpty(password)) return new HostCredentials(HandshakeMode.NoPassword, null, null);
            byte[] salt = UdpCrypto.RandomBytes(UdpCrypto.SaltLen);
            var gen = new Srp6VerifierGenerator();
            gen.Init(UdpCrypto.SrpGroup, new Sha256Digest());
            BigInteger v = gen.GenerateVerifier(salt, Encoding.ASCII.GetBytes(UdpCrypto.SrpIdentity), UdpCrypto.PasswordBytes(password));
            return new HostCredentials(HandshakeMode.Password, salt, v);
        }

        public bool HasPassword { get { return Mode == HandshakeMode.Password; } }
    }

    /// <summary>
    /// The host's side of one connection attempt. The constructor makes the challenge body (message 2 after the
    /// transport's fields): mode(1) | hrand(16) | then salt(16) | B(256) with a password, or the X25519 public value(32)
    /// without. OnProof checks message 3's body: the guest's public value (A(256) or X25519(32)) | M1(32).
    /// </summary>
    public sealed class HostHandshake
    {
        private readonly HostCredentials _cred;
        private readonly byte[] _crand, _hrand;
        private readonly Srp6Server _srp;
        private readonly X25519PrivateKeyParameters _x;
        private bool _done;

        /// <summary>The challenge body; the transport sends the same bytes again for a repeated message 1.</summary>
        public readonly byte[] ChallengeBody;

        public HostHandshake(HostCredentials cred, byte[] crand)
        {
            if (cred == null) throw new ArgumentNullException("cred");
            if (crand == null || crand.Length != UdpCrypto.RandLen) throw new ArgumentException("crand");
            _cred = cred;
            _crand = (byte[])crand.Clone();
            _hrand = UdpCrypto.RandomBytes(UdpCrypto.RandLen);
            byte[] body;
            if (cred.Mode == HandshakeMode.Password)
            {
                _srp = new Srp6Server();
                _srp.Init(UdpCrypto.SrpGroup, cred.Verifier, new Sha256Digest(), UdpCrypto.OsRandom());
                byte[] b = UdpCrypto.Encode(_srp.GenerateServerCredentials());
                body = new byte[1 + UdpCrypto.RandLen + UdpCrypto.SaltLen + UdpCrypto.SrpPublicLen];
                Buffer.BlockCopy(cred.Salt, 0, body, 1 + UdpCrypto.RandLen, UdpCrypto.SaltLen);
                Buffer.BlockCopy(b, 0, body, 1 + UdpCrypto.RandLen + UdpCrypto.SaltLen, UdpCrypto.SrpPublicLen);
            }
            else
            {
                _x = new X25519PrivateKeyParameters(UdpCrypto.OsRandom());
                byte[] pub = _x.GeneratePublicKey().GetEncoded();
                body = new byte[1 + UdpCrypto.RandLen + UdpCrypto.X25519PublicLen];
                Buffer.BlockCopy(pub, 0, body, 1 + UdpCrypto.RandLen, UdpCrypto.X25519PublicLen);
            }
            body[0] = (byte)cred.Mode;
            Buffer.BlockCopy(_hrand, 0, body, 1, UdpCrypto.RandLen);
            ChallengeBody = body;
        }

        public HandshakeMode Mode { get { return _cred.Mode; } }

        /// <summary>
        /// Checks the guest's proof. msg1 and msg2 are the exact datagrams of messages 1 and 2 as the host received and
        /// sent them. On Ok, acceptBody is message 4's body (M2) and channel is ready; otherwise both are null.
        /// </summary>
        public ProofResult OnProof(byte[] msg1, byte[] msg2, byte[] proof, int off, int len, out byte[] acceptBody, out SecureChannel channel)
        {
            acceptBody = null;
            channel = null;
            if (_done || proof == null || off < 0 || len < 0 || off + len > proof.Length) return ProofResult.Malformed;
            int pubLen = _cred.Mode == HandshakeMode.Password ? UdpCrypto.SrpPublicLen : UdpCrypto.X25519PublicLen;
            if (len != pubLen + UdpCrypto.ProofLen) return ProofResult.Malformed;
            byte[] guestPublic = UdpCrypto.Slice(proof, off, pubLen);
            byte[] m1 = UdpCrypto.Slice(proof, off + pubLen, UdpCrypto.ProofLen);
            byte[] ikm;
            try
            {
                if (_cred.Mode == HandshakeMode.Password)
                {
                    // BouncyCastle refuses A = 0 (mod N), which would force S = 0.
                    BigInteger s = _srp.CalculateSecret(new BigInteger(1, guestPublic));
                    ikm = UdpCrypto.SrpSessionKey(s);
                }
                else
                {
                    var agree = new X25519Agreement();
                    agree.Init(_x);
                    ikm = new byte[agree.AgreementSize];
                    // BouncyCastle refuses a public value that gives the all-zero shared secret.
                    agree.CalculateAgreement(new X25519PublicKeyParameters(guestPublic, 0), ikm, 0);
                }
            }
            catch (Exception)
            {
                return ProofResult.Malformed;
            }
            byte[] th = UdpCrypto.TranscriptHash(msg1, msg2, guestPublic);
            UdpCrypto.Keys k = UdpCrypto.Derive(ikm, _crand, _hrand, th);
            Array.Clear(ikm, 0, ikm.Length);
            if (!UdpCrypto.FixedTimeEquals(m1, k.GuestProof))
            {
                k.Clear();
                return _cred.Mode == HandshakeMode.Password ? ProofResult.WrongPassword : ProofResult.Malformed;
            }
            _done = true;
            acceptBody = k.HostProof;
            channel = new SecureChannel(k.HostToGuestKey, k.HostToGuestIv, k.GuestToHostKey, k.GuestToHostIv, _cred.Mode);
            return ProofResult.Ok;
        }
    }

    /// <summary>
    /// The guest's side of one connection attempt: Crand goes into message 1, OnChallenge answers message 2 with
    /// message 3's body, and OnAccept checks message 4 (the host's proof) and returns the channel.
    /// </summary>
    public sealed class GuestHandshake
    {
        private readonly string _password;
        private UdpCrypto.Keys _keys;
        private HandshakeMode _mode;

        /// <summary>The guest's 16 random bytes for message 1; the same for every resend of it.</summary>
        public readonly byte[] Crand;

        public GuestHandshake(string password)
        {
            _password = password ?? "";
            Crand = UdpCrypto.RandomBytes(UdpCrypto.RandLen);
        }

        /// <summary>
        /// Answers the challenge in msg2 (the body at off, len). msg1 and msg2 are the exact datagrams sent and received.
        /// Returns null and message 3's body, or an error for the player (and a null body).
        /// </summary>
        public string OnChallenge(byte[] msg1, byte[] msg2, byte[] body, int off, int len, out byte[] proofBody)
        {
            proofBody = null;
            if (body == null || off < 0 || len < 1 + UdpCrypto.RandLen || off + len > body.Length) return "the host sent a damaged challenge";
            var mode = (HandshakeMode)body[off];
            byte[] hrand = UdpCrypto.Slice(body, off + 1, UdpCrypto.RandLen);
            byte[] guestPublic, ikm;
            if (mode == HandshakeMode.Password)
            {
                if (len != 1 + UdpCrypto.RandLen + UdpCrypto.SaltLen + UdpCrypto.SrpPublicLen) return "the host sent a damaged challenge";
                if (_password.Length == 0) return "this session needs a password: set [Network] Password in MirageNet.ini";
                byte[] salt = UdpCrypto.Slice(body, off + 1 + UdpCrypto.RandLen, UdpCrypto.SaltLen);
                byte[] b = UdpCrypto.Slice(body, off + 1 + UdpCrypto.RandLen + UdpCrypto.SaltLen, UdpCrypto.SrpPublicLen);
                try
                {
                    var client = new Srp6Client();
                    client.Init(UdpCrypto.SrpGroup, new Sha256Digest(), UdpCrypto.OsRandom());
                    guestPublic = UdpCrypto.Encode(client.GenerateClientCredentials(salt, Encoding.ASCII.GetBytes(UdpCrypto.SrpIdentity),
                                                                                    UdpCrypto.PasswordBytes(_password)));
                    // BouncyCastle refuses B = 0 (mod N).
                    ikm = UdpCrypto.SrpSessionKey(client.CalculateSecret(new BigInteger(1, b)));
                }
                catch (Exception)
                {
                    return "the host sent a damaged challenge";
                }
            }
            else if (mode == HandshakeMode.NoPassword)
            {
                if (len != 1 + UdpCrypto.RandLen + UdpCrypto.X25519PublicLen) return "the host sent a damaged challenge";
                // A guest that has a password never accepts a host without one: anyone on the path could pose as it.
                if (_password.Length > 0) return "the host has no password, but you set one ([Network] Password); refused, as this host can't prove who it is";
                try
                {
                    var x = new X25519PrivateKeyParameters(UdpCrypto.OsRandom());
                    guestPublic = x.GeneratePublicKey().GetEncoded();
                    var agree = new X25519Agreement();
                    agree.Init(x);
                    ikm = new byte[agree.AgreementSize];
                    agree.CalculateAgreement(new X25519PublicKeyParameters(body, off + 1 + UdpCrypto.RandLen), ikm, 0);
                }
                catch (Exception)
                {
                    return "the host sent a damaged challenge";
                }
            }
            else
            {
                return "the host sent a damaged challenge";
            }
            byte[] th = UdpCrypto.TranscriptHash(msg1, msg2, guestPublic);
            if (_keys != null) _keys.Clear();
            _keys = UdpCrypto.Derive(ikm, Crand, hrand, th);
            Array.Clear(ikm, 0, ikm.Length);
            _mode = mode;
            proofBody = new byte[guestPublic.Length + UdpCrypto.ProofLen];
            Buffer.BlockCopy(guestPublic, 0, proofBody, 0, guestPublic.Length);
            Buffer.BlockCopy(_keys.GuestProof, 0, proofBody, guestPublic.Length, UdpCrypto.ProofLen);
            return null;
        }

        /// <summary>Checks the host's proof (message 4's body, M2). Returns the channel, or null if it is wrong.</summary>
        public SecureChannel OnAccept(byte[] body, int off, int len)
        {
            if (_keys == null || body == null || off < 0 || len != UdpCrypto.ProofLen || off + len > body.Length) return null;
            if (!UdpCrypto.FixedTimeEquals(UdpCrypto.Slice(body, off, len), _keys.HostProof)) return null;
            var ch = new SecureChannel(_keys.GuestToHostKey, _keys.GuestToHostIv, _keys.HostToGuestKey, _keys.HostToGuestIv, _mode);
            _keys = null;
            return ch;
        }
    }

    /// <summary>
    /// One connection's AES-256-GCM records: header(8) | packet number (u64, big-endian) | ciphertext | tag(16). The
    /// nonce is the direction's 4-byte iv followed by the packet number; the header and packet number are the AAD.
    /// Each direction has its own key, so a record sent back to its sender does not open.
    /// </summary>
    public sealed class SecureChannel
    {
        private readonly KeyParameter _sendKey, _recvKey;
        private readonly byte[] _sendIv, _recvIv;
        private readonly GcmBlockCipher _enc = new GcmBlockCipher(new AesEngine());
        private readonly GcmBlockCipher _dec = new GcmBlockCipher(new AesEngine());
        private readonly ReplayWindow _window = new ReplayWindow();
        private readonly object _sendLock = new object(), _recvLock = new object();
        private ulong _nextPn;

        internal SecureChannel(byte[] sendKey, byte[] sendIv, byte[] recvKey, byte[] recvIv, HandshakeMode mode)
        {
            _sendKey = new KeyParameter(sendKey);
            _recvKey = new KeyParameter(recvKey);
            _sendIv = (byte[])sendIv.Clone();
            _recvIv = (byte[])recvIv.Clone();
            Mode = mode;
        }

        public readonly HandshakeMode Mode;

        /// <summary>True when both sides proved the session password; false without a password.</summary>
        public bool Verified { get { return Mode == HandshakeMode.Password; } }

        /// <summary>What the UI shows for this connection.</summary>
        public string StatusText
        {
            get { return Verified ? "encrypted, password-verified" : "encrypted, not verified (no password)"; }
        }

        /// <summary>The packet number the next Seal uses.</summary>
        public ulong NextPacketNumber
        {
            get { lock (_sendLock) return _nextPn; }
            internal set { lock (_sendLock) _nextPn = value; }
        }

        /// <summary>True once every packet number below PacketNumberLimit is used: the connection must close.</summary>
        public bool Exhausted { get { return NextPacketNumber >= UdpCrypto.PacketNumberLimit; } }

        private static byte[] Nonce(byte[] iv, ulong pn)
        {
            var n = new byte[12];
            Buffer.BlockCopy(iv, 0, n, 0, 4);
            for (int i = 0; i < 8; i++) n[4 + i] = (byte)(pn >> (56 - 8 * i));
            return n;
        }

        /// <summary>Encrypts payload[off, off + len) under header (8 bytes) into a whole datagram.</summary>
        public byte[] Seal(byte[] header, byte[] payload, int off, int len)
        {
            if (header == null || header.Length != 8) throw new ArgumentException("header");
            lock (_sendLock)
            {
                if (_nextPn >= UdpCrypto.PacketNumberLimit) throw new InvalidOperationException("packet numbers used up; close the connection");
                ulong pn = _nextPn++;
                var rec = new byte[8 + UdpCrypto.PacketNumberLen + len + UdpCrypto.TagLen];
                Buffer.BlockCopy(header, 0, rec, 0, 8);
                for (int i = 0; i < 8; i++) rec[8 + i] = (byte)(pn >> (56 - 8 * i));
                byte[] aad = UdpCrypto.Slice(rec, 0, 16);
                _enc.Init(true, new AeadParameters(_sendKey, UdpCrypto.TagLen * 8, Nonce(_sendIv, pn), aad));
                int n = _enc.ProcessBytes(payload, off, len, rec, 16);
                _enc.DoFinal(rec, 16 + n);
                return rec;
            }
        }

        /// <summary>
        /// Opens the datagram data[0, len). Returns the payload, or null for anything damaged, replayed, too old or
        /// not for this direction. The replay window moves only after the tag checked out.
        /// </summary>
        public byte[] Open(byte[] data, int len)
        {
            if (data == null || len < 8 + UdpCrypto.RecordOverhead || len > data.Length) return null;
            ulong pn = 0;
            for (int i = 0; i < 8; i++) pn = (pn << 8) | data[8 + i];
            if (pn >= UdpCrypto.PacketNumberLimit) return null;
            lock (_recvLock)
            {
                if (!_window.MightAccept(pn)) return null;
                byte[] aad = UdpCrypto.Slice(data, 0, 16);
                try
                {
                    _dec.Init(false, new AeadParameters(_recvKey, UdpCrypto.TagLen * 8, Nonce(_recvIv, pn), aad));
                    var pt = new byte[len - 16 - UdpCrypto.TagLen];
                    int n = _dec.ProcessBytes(data, 16, len - 16, pt, 0);
                    n += _dec.DoFinal(pt, n);
                    if (n != pt.Length) return null;
                    _window.Accept(pn);
                    return pt;
                }
                catch (InvalidCipherTextException)
                {
                    return null;
                }
                catch (ArgumentException)
                {
                    return null;
                }
            }
        }
    }

    /// <summary>
    /// Which packet numbers were seen: the highest plus a 64-bit map of the 64 below it (bit 0 = the highest). Anything
    /// 64 or more below the highest is refused, as is anything already seen.
    /// </summary>
    public sealed class ReplayWindow
    {
        public const int Size = 64;
        private ulong _highest, _bits;
        private bool _any;

        public bool MightAccept(ulong pn)
        {
            if (!_any || pn > _highest) return true;
            ulong back = _highest - pn;
            if (back >= Size) return false;
            return (_bits & (1UL << (int)back)) == 0;
        }

        public void Accept(ulong pn)
        {
            if (!_any)
            {
                _any = true;
                _highest = pn;
                _bits = 1;
                return;
            }
            if (pn > _highest)
            {
                ulong shift = pn - _highest;
                _bits = shift >= Size ? 1UL : (_bits << (int)shift) | 1UL;
                _highest = pn;
            }
            else
            {
                ulong back = _highest - pn;
                if (back < Size) _bits |= 1UL << (int)back;
            }
        }
    }
}
