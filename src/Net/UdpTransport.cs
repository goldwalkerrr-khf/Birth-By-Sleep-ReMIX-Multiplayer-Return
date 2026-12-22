using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;

// The test hooks below are internal so that other code loaded in the game cannot set them; the test program sees them.
[assembly: InternalsVisibleTo("MirageNet.Tests")]

namespace MirageNet.Net
{
    /// <summary>
    /// Connection-oriented messaging over a single UDP socket, used for LAN and direct-IP play.
    ///
    /// Datagram header (8 bytes): 'M' 'N' version type connId(u32). Every connection is encrypted (version 2,
    /// docs/PROTOCOL-SECURITY.md): a stateless cookie round trip (HELLO, COOKIE) and a four-message handshake (HELLO
    /// with the cookie, CHALLENGE, PROOF, ACCEPT; SRP-6a with the session password, X25519 without one) agree on keys, then every datagram of the connection is an AES-256-GCM record
    /// (UdpCrypto.SecureChannel). There is no plaintext mode. Connectionless datagrams (LAN discovery) stay version 1,
    /// so builds of either version still see each other's sessions, and a version-1 CONNECT from an older build gets
    /// a version-1 refusal that it can show.
    /// Per channel it provides either reliable-ordered delivery (selective-repeat ARQ with RTT-based
    /// retransmission, ordering, duplicate suppression and fragmentation) or unreliable-sequenced delivery
    /// (late packets dropped). Connections time out after 10 s of silence; reliable data that cannot be
    /// delivered for 15 s drops the connection instead of stalling forever.
    /// </summary>
    public sealed class UdpTransport : ITransport
    {
        /// <summary>The header version of connections (handshake and records).</summary>
        public const byte ProtocolVersion = 2;
        /// <summary>The header version of connectionless datagrams (LAN discovery) and of the refusal to older builds.</summary>
        public const byte UnconnectedVersion = 1;
        /// <summary>
        /// A HELLO is padded to at least this many bytes, and shorter ones get no answer: the COOKIE (44 bytes) and the
        /// CHALLENGE (305 bytes with a password) are never larger than the HELLO they answer.
        /// </summary>
        public const int MinHelloLength = 320;
        /// <summary>The cookie's HMAC key changes this often; a cookie is accepted under the current and the previous key.</summary>
        public const int CookieRotateMs = 5000;
        /// <summary>The longest a cookie stays valid (two key periods); the shortest is one period.</summary>
        public const int CookieLifetimeMs = 2 * CookieRotateMs;
        /// <summary>Cookie length (HMAC-SHA256).</summary>
        public const int CookieLen = 32;
        public const int DefaultPort = 47821;
        public const int DefaultMaxConnections = 16;

        private const byte Magic0 = (byte)'M';
        private const byte Magic1 = (byte)'N';
        private const byte THello = 1, TAccept = 2, TData = 3, TAck = 4, TPing = 5, TPong = 6,
                           TDisconnect = 7, TUnconnected = 8, TRefuse = 9, TChallenge = 10, TProof = 11, TCookie = 12;
        private const byte FReliable = 1, FFirst = 2, FLast = 4;

        private const int HeaderSize = 8;
        private const int HelloCookieOffset = HeaderSize + 4 + UdpCrypto.RandLen; // header, nonce, crand
        private const int MaxDatagram = 1400;
        private const int FragmentPayload = 1100;
        public const int MaxUnreliablePayload = MaxDatagram - HeaderSize - 4 - UdpCrypto.RecordOverhead;
        private const int Window = 512;
        private const int MaxMessageBytes = 1 << 20;
        private const int ConnectRetryMs = 250;
        // A guest keeps trying for 15 s: a host under a flood serves new addresses in turn (at most 64 wait, 8 a
        // second, so 8 s for a full queue), and the session's join timeout (20 s) still leaves time for the join.
        private const int ConnectTimeoutMs = 15000;
        private const int HostHandshakeTimeoutMs = 8000; // an unfinished handshake on the host is forgotten after this
        private const int IdleTimeoutMs = 10000;
        private const int ReliableGiveUpMs = 15000;
        private const int MaxRetransmitMs = 1000;
        private const int LongPollGapMs = 100;
        private const int PingIntervalMs = 500;
        private const int SIO_UDP_CONNRESET = -1744830452;
        // Damping for handshakes, which cost the host three 256-bit exponentiations in the 2048-bit group each (with a
        // password; about 13 ms on Mono, docs/PROTOCOL-SECURITY.md section 8). Only a HELLO with a valid cookie gets
        // this far (the sender receives at its address). At most this many unfinished handshakes per remote address
        // (over it the HELLO gets no answer; the guest's resend tries again), this many in all (the oldest one makes
        // room), and new ones within two token buckets: HandshakeRatePerSecond for all addresses (about a fifth of the
        // network thread at saturation), and HandshakeRatePerAddress per address, so 8 addresses take at most half.
        // HELLOs wait for a serving round every HandshakeTickMs and are served in fair turns (HandshakeQueue): an address
        // served longest ago first, one never served before any, so addresses that flood can't keep a new one out.
        // Unfinished handshakes don't count toward MaxConnections.
        private const int MaxPendingPerAddress = 4;
        private const int MaxPendingTotal = 16;
        internal const double HandshakeRatePerSecond = 8, HandshakeBurst = 8;
        internal const double HandshakeRatePerAddress = 0.5, HandshakeBurstPerAddress = 4;
        internal const int HandshakeTickMs = 125, HelloWaitMs = 1000;
        // While hosting, LAN discovery replies and refusals (to older builds, and again to a repeated PROOF of a refused
        // attempt) each have their own budget (a burst, then a rate), and each source address its own small share of it.
        // Only a valid query, CONNECT or repeat takes from a budget; over it, the datagram is dropped unanswered.
        internal const double ReplyRatePerSecond = 20, ReplyBurst = 40;
        internal const double ReplyRatePerSource = 2, ReplyBurstPerSource = 4;
        // A LAN scan sends 4 queries (2 to each of two broadcast targets); a source's discovery share lets two scans in
        // a row through, and refills faster than a slow spoofer of that source's address can drain it.
        internal const double DiscoveryRatePerSource = 4, DiscoveryBurstPerSource = 8;
        private const int MaxReasonBytes = 100;
        private const string OlderBuildRefusal = "different MirageNet build (the host's is newer and encrypted); install the same release";

        /// <summary>Test hook: fraction of outgoing datagrams to drop (0 in production).</summary>
        internal static double TestDropRate;

        /// <summary>
        /// Test hook: seed for the simulated loss (null in production: unseeded). Transports created after it is set
        /// get seed, seed + 1, ... in creation order, so a test's loss pattern can be replayed.
        /// </summary>
        internal static int? TestDropSeed
        {
            get { return _testDropSeed; }
            set { _testDropSeed = value; _seededTransports = 0; }
        }

        private static int? _testDropSeed;
        private static int _seededTransports;

        /// <summary>Test hook: replaces the clock in milliseconds (null in production), so timing can be scripted.</summary>
        internal static Func<long> TestClock;

        /// <summary>Test hook: returns true to drop an outgoing datagram (buffer, length); null in production.</summary>
        internal static Func<byte[], int, bool> TestDropFilter;

        /// <summary>
        /// Test hook: sees every datagram exactly as it goes on the wire (records sealed), also those the drop hooks
        /// then drop; null in production. TestDropFilter sees the datagram before sealing.
        /// </summary>
        internal static Action<byte[], int> TestWireTap;

        /// <summary>Records of a live connection that failed to open (changed, replayed, too old): dropped silently.</summary>
        internal int RejectedRecords { get; private set; }

        // Guest: Connecting (HELLO sent), Proving (PROOF sent). Host: Handshaking (CHALLENGE sent). Both: Connected.
        private enum ConnState { Connecting, Proving, Handshaking, Connected }

        private sealed class Segment
        {
            public ushort Seq;
            public byte Flags;
            public byte[] Payload;
            public long FirstSentMs;
            public long LastSentMs;
            public int SendCount;
        }

        /// <summary>
        /// An ACK: channel u8, next u16 (the receiver's next expected sequence number), mask u32 (bit i: it holds
        /// next + 1 + i), then, only when it holds something further ahead, a length u8 (1-60) and that many bitmap
        /// bytes (bit j of byte k: it holds next + 33 + 8k + j), so one ACK covers the whole window. Builds from before
        /// the bitmap read the first three fields and ignore the rest, and their ACKs read here as having no bitmap.
        /// </summary>
        internal sealed class Ack
        {
            public const int MaxExtraBytes = (Window - 33 + 7) / 8;

            public byte Channel;
            public ushort Next;
            public uint Mask;
            public int ExtraLength;
            public readonly byte[] Extra = new byte[MaxExtraBytes];

            /// <summary>True when the receiver holds next + distance; false outside 1 .. Window - 1.</summary>
            public bool Holds(int distance)
            {
                if (distance >= 1 && distance <= 32) return (Mask & (1u << (distance - 1))) != 0;
                int bit = distance - 33;
                if (bit < 0 || distance >= Window || bit >= ExtraLength * 8) return false;
                return (Extra[bit >> 3] & (1 << (bit & 7))) != 0;
            }

            /// <summary>Decodes an ACK; throws WireException when it is cut short or its bitmap is too long.</summary>
            public static void Read(WireReader r, Ack ack)
            {
                ack.Channel = r.U8();
                ack.Next = r.U16();
                ack.Mask = r.U32();
                ack.ExtraLength = 0;
                if (r.Remaining == 0) return; // an older build's ACK
                int n = r.U8();
                if (n < 1 || n > MaxExtraBytes) throw new WireException("ACK bitmap length " + n);
                for (int i = 0; i < n; i++) ack.Extra[i] = r.U8();
                ack.ExtraLength = n;
            }

            /// <summary>Encodes an ACK for the sequence numbers held after next; scratch needs MaxExtraBytes.</summary>
            public static void Write(WireWriter w, byte channel, ushort next, IEnumerable<ushort> held, byte[] scratch)
            {
                uint mask = 0;
                int extra = 0;
                Array.Clear(scratch, 0, MaxExtraBytes);
                foreach (ushort seq in held)
                {
                    int d = (ushort)(seq - next);
                    if (d >= 1 && d <= 32)
                    {
                        mask |= 1u << (d - 1);
                    }
                    else if (d > 32 && d < Window)
                    {
                        int bit = d - 33;
                        scratch[bit >> 3] |= (byte)(1 << (bit & 7));
                        extra = Math.Max(extra, (bit >> 3) + 1);
                    }
                }
                w.U8(channel).U16(next).U32(mask);
                if (extra > 0) w.U8((byte)extra).Raw(scratch, 0, extra);
            }
        }

        private sealed class Sender
        {
            public ushort NextSeq;
            public readonly Dictionary<ushort, Segment> InFlight = new Dictionary<ushort, Segment>();
            public readonly Queue<Segment> Backlog = new Queue<Segment>();
        }

        private sealed class Receiver
        {
            public ushort Expected;
            public readonly Dictionary<ushort, Segment> OutOfOrder = new Dictionary<ushort, Segment>();
            public bool AckPending;
            public MemoryStream Assembly;
        }

        private sealed class Conn
        {
            public int Handle;
            public uint ConnId;
            public uint Nonce;
            public IPEndPoint Remote;
            public ConnState State;
            public long CreatedMs, LastRecvMs, LastConnectSendMs, LastPingMs;
            public double Srtt = 100, RttVar = 50;
            public bool HasRtt;
            public readonly Sender[] Senders = new Sender[Channels.Count];
            public readonly Receiver[] Receivers = new Receiver[Channels.Count];
            public readonly ushort[] UnreliableSendSeq = new ushort[Channels.Count];
            public readonly ushort[] UnreliableRecvSeq = new ushort[Channels.Count];
            public readonly bool[] UnreliableHasRecv = new bool[Channels.Count];
            public SecureChannel Channel;        // set once connected; every datagram after that goes through it
            public GuestHandshake Guest;         // guest, until connected
            public HostHandshake Host;           // host, until connected
            public byte[] Hello, Challenge;      // the first two datagrams (host: the HELLO with its cookie zeroed), until connected
            public long CookieMs = -1;           // guest: when the cookie in Hello came (-1: none yet)
            public byte[] Proof, Accept;         // kept to resend: the guest's PROOF, the host's ACCEPT
            public bool Announced;               // Connected was raised (guests: from the start), so Disconnected is too

            public Conn()
            {
                for (int i = 0; i < Channels.Count; i++)
                {
                    Senders[i] = new Sender();
                    Receivers[i] = new Receiver();
                }
            }

            public int RtoMs
            {
                get { return (int)Math.Max(40, Math.Min(1000, Srtt + 4 * RttVar)); }
            }
        }

        private readonly Socket _socket;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        // Test-only loss simulation (TestDropRate); never used for ids, nonces or keys, which come from the OS RNG.
        private readonly Random _dropRandom;
        private readonly byte[] _recvBuffer = new byte[2048];
        private readonly WireWriter _out = new WireWriter(MaxDatagram);
        private readonly Ack _ack = new Ack();
        private readonly byte[] _ackScratch = new byte[Ack.MaxExtraBytes];
        private readonly Dictionary<uint, Conn> _byConnId = new Dictionary<uint, Conn>();
        private readonly Dictionary<int, Conn> _byHandle = new Dictionary<int, Conn>();
        private int _nextHandle = 1;
        private bool _disposed;
        private long _lastPollMs;
        private bool _pollGapWasLong;
        private string _guestPassword = "";
        private HostCredentials _hostCredentials = HostCredentials.For(null);
        private readonly RateLimit _handshakeLimit = new RateLimit(HandshakeRatePerSecond, HandshakeBurst, HandshakeRatePerAddress, HandshakeBurstPerAddress);
        private readonly RateLimit _discoveryLimit = new RateLimit(ReplyRatePerSecond, ReplyBurst, DiscoveryRatePerSource, DiscoveryBurstPerSource);
        private readonly HandshakeQueue<WaitingHello> _helloQueue = new HandshakeQueue<WaitingHello>();
        private long _lastServeMs = long.MinValue;
        private readonly RateLimit _refusalLimit = new RateLimit(ReplyRatePerSecond, ReplyBurst, ReplyRatePerSource, ReplyBurstPerSource);
        private readonly RecentRefusals _recentRefusals = new RecentRefusals();
        private byte[] _cookieKey, _previousCookieKey;
        private long _cookieKeyMs;
        private ulong _cookieSlot;

        public string Name { get { return "UDP"; } }
        public int LocalPort { get; private set; }

        /// <summary>When false, incoming connection attempts are refused (guests).</summary>
        public bool AcceptIncoming { get; set; }

        /// <summary>
        /// Most connections (live or still handshaking) a host keeps at once; further CONNECTs are refused so a
        /// flood of connection attempts cannot grow memory without bound. A hosting Session sets it from its
        /// player count.
        /// </summary>
        public int MaxConnections { get; set; }

        /// <summary>
        /// Asked for each new connection attempt before any work is done; a non-null reason refuses it (the session's
        /// wrong-password lockout).
        /// </summary>
        public Func<IPAddress, string> AdmissionCheck;

        /// <summary>
        /// A guest's password proof failed (the address, for the lockout): a wrong password, or, with a password, a proof
        /// that isn't one at all. The guest was refused.
        /// </summary>
        public event Action<IPAddress> WrongPassword;

        /// <summary>
        /// Hosting: guests must prove this password (SRP-6a); null or empty means no password (X25519, not verified).
        /// Only a random salt and the SRP verifier are kept, never the password.
        /// </summary>
        public void SetHostPassword(string password)
        {
            _hostCredentials = HostCredentials.For(password);
        }

        /// <summary>Joining: the password the next Connect proves; null or empty for a host without one.</summary>
        public void SetGuestPassword(string password)
        {
            _guestPassword = password ?? "";
        }

        /// <summary>How this host's connections are protected, for the UI.</summary>
        public string HostSecurityText
        {
            get { return _hostCredentials.HasPassword ? "encrypted, password-verified" : "encrypted, not verified (no password)"; }
        }

        /// <summary>How one connection is protected, for the UI; null until it is connected.</summary>
        public string SecurityText(int connection)
        {
            Conn c;
            return _byHandle.TryGetValue(connection, out c) && c.Channel != null ? c.Channel.StatusText : null;
        }

        public event Action<int> Connected;
        public event Action<int, string> Disconnected;
        public event Action<int, byte, byte[], int, int> Received;

        /// <summary>Connectionless datagrams (LAN discovery).</summary>
        public event Action<IPEndPoint, byte[], int, int> UnconnectedReceived;

        public UdpTransport(int port)
        {
            _dropRandom = _testDropSeed.HasValue ? new Random(_testDropSeed.Value + _seededTransports++) : new Random();
            MaxConnections = DefaultMaxConnections;
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                _socket.IOControl(SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null);
            }
            catch
            {
                // Not fatal: only affects how ICMP "port unreachable" is reported.
            }
            _socket.EnableBroadcast = true;
            _socket.ReceiveBufferSize = 1 << 20;
            _socket.SendBufferSize = 1 << 20;
            _socket.Bind(new IPEndPoint(IPAddress.Any, port));
            _socket.Blocking = false;
            LocalPort = ((IPEndPoint)_socket.LocalEndPoint).Port;
            _lastPollMs = Now;
            _cookieKeyMs = Now;
            _cookieKey = UdpCrypto.RandomBytes(32);
            _previousCookieKey = UdpCrypto.RandomBytes(32);
        }

        private long Now
        {
            get
            {
                Func<long> clock = TestClock;
                return clock != null ? clock() : _clock.ElapsedMilliseconds;
            }
        }

        // ------------------------------------------------------------------ public API

        /// <summary>Starts connecting to a host. Completion is reported through Connected / Disconnected.</summary>
        public int Connect(IPEndPoint remote)
        {
            var c = new Conn
            {
                Handle = _nextHandle++,
                Nonce = NonZeroRandom(),
                Remote = remote,
                State = ConnState.Connecting,
                CreatedMs = Now,
                LastRecvMs = Now,
                Announced = true,
                Guest = new GuestHandshake(_guestPassword),
            };
            c.Hello = BuildHello(c, null);
            _byHandle[c.Handle] = c;
            SendHandshake(c.Hello, c);
            return c.Handle;
        }

        public void Send(int connection, byte channel, Delivery delivery, byte[] data, int offset, int count)
        {
            Conn c;
            if (!_byHandle.TryGetValue(connection, out c) || c.State != ConnState.Connected) return;
            if (channel >= Channels.Count) throw new ArgumentOutOfRangeException("channel");

            if (delivery == Delivery.Unreliable)
            {
                if (count > MaxUnreliablePayload)
                    throw new ArgumentException("unreliable message too large (" + count + " bytes)");
                ushort seq = ++c.UnreliableSendSeq[channel];
                BeginPacket(TData, c.ConnId);
                _out.U8(channel).U8(0).U16(seq).Raw(data, offset, count);
                Flush(c);
                return;
            }

            if (count > MaxMessageBytes) throw new ArgumentException("reliable message too large");
            Sender s = c.Senders[channel];
            ushort oldest = OldestUnacked(s);
            int pos = 0;
            do
            {
                int n = Math.Min(FragmentPayload, count - pos);
                var seg = new Segment
                {
                    Seq = s.NextSeq++,
                    Flags = (byte)(FReliable | (pos == 0 ? FFirst : 0) | (pos + n >= count ? FLast : 0)),
                    Payload = new byte[n],
                };
                Buffer.BlockCopy(data, offset + pos, seg.Payload, 0, n);
                pos += n;
                if (s.Backlog.Count == 0 && (ushort)(seg.Seq - oldest) < Window)
                {
                    s.InFlight[seg.Seq] = seg;
                    Transmit(c, channel, seg);
                }
                else
                {
                    s.Backlog.Enqueue(seg);
                }
            } while (pos < count);
        }

        /// <summary>
        /// Sends a connectionless datagram. While hosting these are discovery replies: each takes from the discovery
        /// budget (all sources, and remote's own share), and over it nothing is sent.
        /// </summary>
        public void SendUnconnected(IPEndPoint remote, byte[] data, int offset, int count)
        {
            if (count > MaxUnreliablePayload) throw new ArgumentException("unconnected payload too large");
            if (AcceptIncoming && !_discoveryLimit.Take(remote.Address, Now)) return;
            BeginPacket(TUnconnected, 0, UnconnectedVersion);
            _out.Raw(data, offset, count);
            Flush(remote);
        }

        public void Disconnect(int connection, string reason)
        {
            Conn c;
            if (!_byHandle.TryGetValue(connection, out c)) return;
            if (c.State == ConnState.Connected)
            {
                for (int i = 0; i < 3; i++)
                {
                    BeginPacket(TDisconnect, c.ConnId);
                    _out.Str(reason ?? "", 200);
                    Flush(c);
                }
            }
            Remove(c, reason ?? "disconnected");
        }

        /// <summary>The remote IP address of a connection, or null if it is unknown.</summary>
        public IPAddress RemoteAddress(int connection)
        {
            Conn c;
            return _byHandle.TryGetValue(connection, out c) ? c.Remote.Address : null;
        }

        public int GetRtt(int connection)
        {
            Conn c;
            if (!_byHandle.TryGetValue(connection, out c) || !c.HasRtt) return -1;
            return (int)Math.Round(c.Srtt);
        }

        /// <summary>The current retransmit timeout of a connection in milliseconds, or -1 (for tests).</summary>
        internal int GetRtoMs(int connection)
        {
            Conn c;
            return _byHandle.TryGetValue(connection, out c) ? c.RtoMs : -1;
        }

        public string Describe(int connection)
        {
            Conn c;
            return _byHandle.TryGetValue(connection, out c) ? "udp " + c.Remote : "udp ?";
        }

        public bool WaitForData(int microseconds)
        {
            try { return _socket.Poll(microseconds, SelectMode.SelectRead); }
            catch { return false; }
        }

        public void Poll()
        {
            if (_disposed) return;
            // The network thread polls every few milliseconds; a longer gap means this side was busy, and replies
            // that waited in the socket meanwhile would measure that pause instead of the round trip.
            long start = Now;
            _pollGapWasLong = start - _lastPollMs > LongPollGapMs;
            _lastPollMs = start;
            ReceiveAll();
            long now = Now;
            ServeHandshakes(now);
            var snapshot = new List<Conn>(_byHandle.Values);
            foreach (Conn c in snapshot)
            {
                if (!_byHandle.ContainsKey(c.Handle)) continue;
                if (c.State != ConnState.Connected)
                {
                    if (c.State == ConnState.Handshaking && now - c.CreatedMs > HostHandshakeTimeoutMs)
                    {
                        Remove(c, "handshake timed out"); // never announced: nobody is told
                        continue;
                    }
                    if (now - c.CreatedMs > ConnectTimeoutMs)
                    {
                        Remove(c, "the host is busy or not answering (check the address, port and firewall)");
                        continue;
                    }
                    // The guest resends its last handshake message; the host answers repeats from what it kept.
                    if (c.State == ConnState.Handshaking || now - c.LastConnectSendMs < ConnectRetryMs) continue;
                    SendHandshake(c.State == ConnState.Connecting ? c.Hello : c.Proof, c);
                    continue;
                }
                if (now - c.LastRecvMs > IdleTimeoutMs)
                {
                    Remove(c, "connection timed out");
                    continue;
                }
                if (now - c.LastPingMs >= PingIntervalMs)
                {
                    c.LastPingMs = now;
                    BeginPacket(TPing, c.ConnId);
                    _out.U32((uint)now);
                    Flush(c);
                }
                if (!ServiceReliable(c, now)) continue;
                FlushAcks(c);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            foreach (Conn c in new List<Conn>(_byHandle.Values)) Disconnect(c.Handle, "host closed");
            _disposed = true;
            try { _socket.Close(); } catch { }
        }

        // ------------------------------------------------------------------ internals

        /// <summary>HELLO: nonce, the guest's random, the cookie (zeros before the host sent one), padding to MinHelloLength.</summary>
        private byte[] BuildHello(Conn c, byte[] cookie)
        {
            BeginPacket(THello, 0);
            _out.U32(c.Nonce).Raw(c.Guest.Crand, 0, c.Guest.Crand.Length).Raw(cookie ?? new byte[CookieLen], 0, CookieLen);
            while (_out.Length < MinHelloLength) _out.U8(0);
            return _out.ToArray();
        }

        /// <summary>Connection ids and nonces come from the OS RNG: an attacker who can't see them can't guess them.</summary>
        private uint NonZeroRandom()
        {
            uint v;
            do
            {
                v = BitConverter.ToUInt32(UdpCrypto.RandomBytes(4), 0);
            } while (v == 0 || _byConnId.ContainsKey(v));
            return v;
        }

        /// <summary>
        /// The HELLO as both sides put it in the transcript: the exact datagram with its cookie field zeroed. The cookie
        /// only shows that the guest receives at its address; a guest may get a new one while the host already answered
        /// an earlier copy, so it can't be part of what both sides must agree on. Every other byte is.
        /// </summary>
        internal static byte[] TranscriptHello(byte[] hello)
        {
            var t = (byte[])hello.Clone();
            Array.Clear(t, HelloCookieOffset, CookieLen);
            return t;
        }

        /// <summary>A reason from the network, for the UI and the log: at most MaxReasonBytes, no control characters.</summary>
        internal static string CleanReason(string reason)
        {
            if (reason == null) return "";
            var sb = new StringBuilder(Math.Min(reason.Length, MaxReasonBytes));
            foreach (char ch in reason)
            {
                if (sb.Length >= MaxReasonBytes) break;
                if (ch < ' ' || (ch >= '\u007f' && ch <= '\u009f') || ch == '\u2028' || ch == '\u2029') continue;
                sb.Append(ch);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ cookies

        private void RotateCookieKeys()
        {
            long periods = (Now - _cookieKeyMs) / CookieRotateMs;
            if (periods <= 0) return;
            _cookieKeyMs += periods * CookieRotateMs;
            _cookieSlot += (ulong)periods;
            _previousCookieKey = periods == 1 ? _cookieKey : UdpCrypto.RandomBytes(32);
            _cookieKey = UdpCrypto.RandomBytes(32);
        }

        /// <summary>HMAC-SHA256(key, label | slot | address | port | nonce): proves the sender receives at that address and port.</summary>
        private static byte[] Cookie(byte[] key, ulong slot, IPEndPoint from, uint nonce)
        {
            var w = new WireWriter(64);
            byte[] label = Encoding.ASCII.GetBytes("MirageNet v2 cookie");
            w.Raw(label, 0, label.Length).U32((uint)slot).U32((uint)(slot >> 32));
            byte[] address = from.Address.GetAddressBytes();
            w.U8((byte)address.Length).Raw(address, 0, address.Length).U16((ushort)from.Port).U32(nonce);
            return UdpCrypto.HmacSha256(key, w.ToArray());
        }

        private bool CookieValid(IPEndPoint from, uint nonce, byte[] hello, int offset)
        {
            var got = new byte[CookieLen];
            Buffer.BlockCopy(hello, offset, got, 0, CookieLen);
            return UdpCrypto.FixedTimeEquals(got, Cookie(_cookieKey, _cookieSlot, from, nonce)) |
                   UdpCrypto.FixedTimeEquals(got, Cookie(_previousCookieKey, _cookieSlot - 1, from, nonce));
        }

        private void BeginPacket(byte type, uint connId)
        {
            BeginPacket(type, connId, ProtocolVersion);
        }

        private void BeginPacket(byte type, uint connId, byte version)
        {
            _out.Reset();
            _out.U8(Magic0).U8(Magic1).U8(version).U8(type).U32(connId);
        }

        /// <summary>Sends the packet in _out as one of connection c's records (sealed with its channel).</summary>
        private void Flush(Conn c)
        {
            if (c.Channel == null) return;
            Emit(_out.Buffer, _out.Length, c.Remote, c.Channel);
        }

        /// <summary>Sends the packet in _out as it is: handshake, refusal or connectionless datagrams only.</summary>
        private void Flush(EndPoint remote)
        {
            Emit(_out.Buffer, _out.Length, remote, null);
        }

        private void SendHandshake(byte[] datagram, Conn c)
        {
            c.LastConnectSendMs = Now;
            Emit(datagram, datagram.Length, c.Remote, null);
        }

        private void Emit(byte[] buf, int len, EndPoint remote, SecureChannel seal)
        {
            bool drop = TestDropRate > 0 && _dropRandom.NextDouble() < TestDropRate;
            Func<byte[], int, bool> filter = TestDropFilter;
            if (!drop && filter != null && filter(buf, len)) drop = true;
            if (seal != null)
            {
                var header = new byte[HeaderSize];
                Buffer.BlockCopy(buf, 0, header, 0, HeaderSize);
                buf = seal.Seal(header, buf, HeaderSize, len - HeaderSize);
                len = buf.Length;
            }
            Action<byte[], int> tap = TestWireTap;
            if (tap != null) tap(buf, len);
            if (drop) return;
            try
            {
                _socket.SendTo(buf, 0, len, SocketFlags.None, remote);
            }
            catch (SocketException)
            {
                // Transient (no route, buffer full); reliability layer retries where it matters.
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void Transmit(Conn c, byte channel, Segment seg)
        {
            long now = Now;
            if (seg.SendCount == 0) seg.FirstSentMs = now;
            seg.LastSentMs = now;
            seg.SendCount++;
            BeginPacket(TData, c.ConnId);
            _out.U8(channel).U8(seg.Flags).U16(seg.Seq).Raw(seg.Payload, 0, seg.Payload.Length);
            Flush(c);
        }

        /// <summary>Retransmits overdue segments and drains backlogs. Returns false if the connection was dropped.</summary>
        private bool ServiceReliable(Conn c, long now)
        {
            for (byte ch = 0; ch < Channels.Count; ch++)
            {
                Sender s = c.Senders[ch];
                if (s.InFlight.Count > 0)
                {
                    int rto = c.RtoMs;
                    foreach (Segment seg in s.InFlight.Values)
                    {
                        if (now - seg.FirstSentMs > ReliableGiveUpMs)
                        {
                            Remove(c, "reliable data could not be delivered (connection lost)");
                            return false;
                        }
                        // Back off on repeated loss, but never wait more than MaxRetransmitMs between tries: at the
                        // timeout ceiling an 8x backoff left only 4-5 tries before the give-up, so a few losses in a
                        // row dropped a working connection.
                        int backoff = Math.Min(8, 1 << Math.Min(3, seg.SendCount - 1));
                        long wait = Math.Min((long)rto * backoff, MaxRetransmitMs);
                        if (now - seg.LastSentMs >= wait) Transmit(c, ch, seg);
                    }
                }
                ushort oldest = OldestUnacked(s);
                while (s.Backlog.Count > 0 && (ushort)(s.Backlog.Peek().Seq - oldest) < Window)
                {
                    Segment seg = s.Backlog.Dequeue();
                    s.InFlight[seg.Seq] = seg;
                    Transmit(c, ch, seg);
                }
            }
            return true;
        }

        /// <summary>
        /// The lowest sequence number not yet acknowledged. The receiver has everything before it, so its window starts
        /// there or later: sending only below oldest + Window keeps every segment inside it. Counting segments in flight
        /// instead let selective ACKs push sends past the window, where the receiver dropped them and each wasted try
        /// still counted toward the give-up.
        /// </summary>
        private static ushort OldestUnacked(Sender s)
        {
            if (s.InFlight.Count == 0) return s.Backlog.Count > 0 ? s.Backlog.Peek().Seq : s.NextSeq;
            bool found = false;
            ushort oldest = 0;
            foreach (ushort seq in s.InFlight.Keys)
            {
                if (!found || (short)(seq - oldest) < 0) oldest = seq;
                found = true;
            }
            return oldest;
        }

        private void FlushAcks(Conn c)
        {
            for (byte ch = 0; ch < Channels.Count; ch++)
            {
                Receiver r = c.Receivers[ch];
                if (!r.AckPending) continue;
                r.AckPending = false;
                BeginPacket(TAck, c.ConnId);
                Ack.Write(_out, ch, r.Expected, r.OutOfOrder.Keys, _ackScratch);
                Flush(c);
            }
        }

        private void ReceiveAll()
        {
            for (int guard = 0; guard < 4096; guard++)
            {
                int n;
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                try
                {
                    if (_socket.Available <= 0) return;
                    n = _socket.ReceiveFrom(_recvBuffer, 0, _recvBuffer.Length, SocketFlags.None, ref from);
                }
                catch (SocketException ex)
                {
                    if (ex.SocketErrorCode == SocketError.WouldBlock) return;
                    continue; // ConnectionReset / MessageSize etc.: ignore this datagram
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                try
                {
                    HandleDatagram((IPEndPoint)from, n);
                }
                catch (WireException)
                {
                    // Malformed datagram: drop it.
                }
            }
        }

        private void HandleDatagram(IPEndPoint from, int length)
        {
            if (length < HeaderSize || _recvBuffer[0] != Magic0 || _recvBuffer[1] != Magic1) return;
            byte version = _recvBuffer[2];
            byte type = _recvBuffer[3];
            var r = new WireReader(_recvBuffer, 4, length - 4);
            uint connId = r.U32();

            if (version == UnconnectedVersion)
            {
                if (type == TUnconnected)
                {
                    // The handler parses it; only a reply (SendUnconnected) takes from the discovery budget.
                    var h = UnconnectedReceived;
                    if (h != null) h(from, _recvBuffer, HeaderSize, length - HeaderSize);
                }
                else if (type == THello && AcceptIncoming && length == HeaderSize + 4 && connId == 0)
                {
                    // An unencrypted build's CONNECT: exactly a header with connection id 0 and a nonzero nonce.
                    uint nonce = r.U32();
                    if (nonce != 0 && _refusalLimit.Take(from.Address, Now)) RefuseOlderBuild(from, nonce);
                }
                return;
            }
            if (version != ProtocolVersion) return;

            switch (type)
            {
                case THello:
                {
                    if (length < MinHelloLength || !AcceptIncoming) return; // see MinHelloLength: no answer, so no amplification
                    uint nonce = r.U32();
                    RotateCookieKeys();
                    if (!CookieValid(from, nonce, _recvBuffer, HelloCookieOffset))
                    {
                        // Stateless: nothing is stored, looked up or computed beyond the HMAC until the cookie comes back.
                        BeginPacket(TCookie, 0);
                        _out.U32(nonce).Raw(Cookie(_cookieKey, _cookieSlot, from, nonce), 0, CookieLen);
                        Flush(from);
                        return;
                    }
                    HandleHello(from, nonce, Copy(_recvBuffer, HeaderSize + 4, UdpCrypto.RandLen), TranscriptHello(Copy(_recvBuffer, 0, length)));
                    return;
                }
                case TCookie:
                {
                    uint nonce = r.U32();
                    if (length != HeaderSize + 4 + CookieLen) return;
                    Conn pending = FindGuestHandshake(from, nonce);
                    if (pending == null || pending.State != ConnState.Connecting) return;
                    // Unauthenticated, like the first HELLO: a wrong cookie only earns another COOKIE from the host. A guest
                    // keeps the cookie it has while that can't have expired yet (a cookie lives at least CookieRotateMs);
                    // a second COOKIE then answers an older copy of the HELLO. The transcript doesn't depend on it.
                    long now = Now;
                    if (pending.CookieMs >= 0 && now - pending.CookieMs < CookieRotateMs) return;
                    pending.Hello = BuildHello(pending, Copy(_recvBuffer, HeaderSize + 4, CookieLen));
                    pending.CookieMs = now;
                    SendHandshake(pending.Hello, pending);
                    return;
                }
                case TChallenge:
                {
                    uint nonce = r.U32();
                    uint id = r.U32();
                    byte[] datagram = Copy(_recvBuffer, 0, length);
                    HandleChallenge(from, nonce, id, datagram, HeaderSize + 8, length - HeaderSize - 8);
                    return;
                }
                case TProof:
                {
                    uint nonce = r.U32();
                    HandleProof(from, nonce, r.U32(), _recvBuffer, HeaderSize + 8, length - HeaderSize - 8);
                    return;
                }
                case TAccept:
                {
                    uint nonce = r.U32();
                    HandleAccept(from, nonce, r.U32(), _recvBuffer, HeaderSize + 8, length - HeaderSize - 8);
                    return;
                }
                case TRefuse:
                {
                    uint nonce = r.U32();
                    Conn pending = FindGuestHandshake(from, nonce);
                    if (pending != null) Remove(pending, "host refused the connection: " + CleanReason(r.Remaining > 0 ? r.Str() : ""));
                    return;
                }
            }

            // Everything else is a record of a live connection: nothing in it is read before it opens.
            Conn c;
            if (!_byConnId.TryGetValue(connId, out c) || !SameEndpoint(c.Remote, from) || c.State != ConnState.Connected) return;
            byte[] plain = c.Channel.Open(_recvBuffer, length);
            if (plain == null)
            {
                RejectedRecords++;
                return;
            }
            c.LastRecvMs = Now;
            var p = new WireReader(plain, 0, plain.Length);
            switch (type)
            {
                case TData:
                    HandleData(c, plain, p);
                    break;
                case TAck:
                    HandleAck(c, p);
                    break;
                case TPing:
                {
                    uint t = p.U32();
                    BeginPacket(TPong, c.ConnId);
                    _out.U32(t);
                    Flush(c);
                    break;
                }
                case TPong:
                {
                    uint t = p.U32();
                    long sample = (long)((uint)Now - t);
                    if (sample >= 0 && sample < 10000) AddRttSample(c, sample);
                    break;
                }
                case TDisconnect:
                    Remove(c, "peer disconnected: " + CleanReason(p.Remaining > 0 ? p.Str() : ""));
                    break;
            }
        }

        private static byte[] Copy(byte[] b, int offset, int count)
        {
            var r = new byte[count];
            Buffer.BlockCopy(b, offset, r, 0, count);
            return r;
        }

        private int ConnectedCount()
        {
            int n = 0;
            foreach (Conn c in _byHandle.Values) if (c.State != ConnState.Handshaking) n++;
            return n;
        }

        private Conn FindGuestHandshake(IPEndPoint from, uint nonce)
        {
            foreach (Conn c in _byHandle.Values)
            {
                if (c.Guest != null && c.Nonce == nonce && SameEndpoint(c.Remote, from)) return c;
            }
            return null;
        }

        private Conn FindHostSide(IPEndPoint from, uint nonce)
        {
            foreach (Conn c in _byHandle.Values)
            {
                if (c.Accept != null || c.Host != null)
                {
                    if (c.Nonce == nonce && SameEndpoint(c.Remote, from)) return c;
                }
            }
            return null;
        }

        private void Refuse(IPEndPoint to, uint nonce, string reason)
        {
            BeginPacket(TRefuse, 0);
            _out.U32(nonce).Str(reason, 100);
            Flush(to);
        }

        /// <summary>
        /// A version-1 CONNECT comes from a build without encryption. While hosting, and within the reply budget, it gets
        /// a refusal in its own format, which it shows as "host refused the connection: different MirageNet build ...".
        /// </summary>
        private void RefuseOlderBuild(IPEndPoint from, uint nonce)
        {
            BeginPacket(TRefuse, 0, UnconnectedVersion);
            _out.U32(nonce).Str(OlderBuildRefusal, 100);
            Flush(from);
        }

        /// <summary>Host, message 1: refuse, or start a handshake and answer with the CHALLENGE (kept for repeats).</summary>
        private sealed class WaitingHello
        {
            public IPEndPoint From;
            public uint Nonce;
            public byte[] Crand, Hello;
        }

        private void HandleHello(IPEndPoint from, uint nonce, byte[] crand, byte[] hello)
        {
            Conn existing = FindHostSide(from, nonce);
            if (existing != null)
            {
                // A repeated HELLO: our CHALLENGE was lost. Once connected, the guest is past it.
                if (existing.State == ConnState.Handshaking) Emit(existing.Challenge, existing.Challenge.Length, from, null);
                return;
            }
            if (!MayStart(from, nonce)) return;
            // Waits for the next serving round, which takes the waiting addresses in fair turns.
            _helloQueue.Offer(from.Address, new WaitingHello { From = from, Nonce = nonce, Crand = crand, Hello = hello }, Now);
        }

        /// <summary>The checks before a handshake: admission, room, and the address's unfinished handshakes.</summary>
        private bool MayStart(IPEndPoint from, uint nonce)
        {
            Func<IPAddress, string> check = AdmissionCheck;
            string why = check != null ? check(from.Address) : null;
            if (why != null) { Refuse(from, nonce, why); return false; }
            if (ConnectedCount() >= MaxConnections) { Refuse(from, nonce, "the host is full"); return false; }
            int pendingHere = 0;
            foreach (Conn c2 in _byHandle.Values)
            {
                if (c2.State == ConnState.Handshaking && c2.Remote.Address.Equals(from.Address)) pendingHere++;
            }
            return pendingHere < MaxPendingPerAddress; // over it: no answer; the guest's resend tries again
        }

        /// <summary>
        /// A serving round every HandshakeTickMs: the waiting HELLOs in fair turns, each while the handshake budget
        /// (all addresses, and the address's own share) allows. An address over its own share keeps its place.
        /// </summary>
        private void ServeHandshakes(long now)
        {
            if (_helloQueue.Count == 0) return;
            if (_lastServeMs != long.MinValue && now - _lastServeMs < HandshakeTickMs) return;
            _lastServeMs = now;
            _helloQueue.Expire(now, HelloWaitMs);
            foreach (KeyValuePair<IPAddress, WaitingHello> turn in _helloQueue.InTurn())
            {
                WaitingHello w = turn.Value;
                if (FindHostSide(w.From, w.Nonce) != null || !MayStart(w.From, w.Nonce)) { _helloQueue.Drop(turn.Key); continue; }
                if (!_handshakeLimit.Take(turn.Key, now)) continue;
                _helloQueue.Served(turn.Key, now);
                StartHandshake(w, now);
            }
        }

        private void StartHandshake(WaitingHello w, long now)
        {
            int pendingAll = 0;
            Conn oldest = null;
            foreach (Conn c2 in _byHandle.Values)
            {
                if (c2.State != ConnState.Handshaking) continue;
                pendingAll++;
                if (oldest == null || c2.CreatedMs < oldest.CreatedMs) oldest = c2;
            }
            if (pendingAll >= MaxPendingTotal) Remove(oldest, "handshake displaced"); // never announced: nobody is told

            var c = new Conn
            {
                Handle = _nextHandle++,
                ConnId = NonZeroRandom(),
                Nonce = w.Nonce,
                Remote = w.From,
                State = ConnState.Handshaking,
                CreatedMs = now,
                LastRecvMs = now,
                Host = new HostHandshake(_hostCredentials, w.Crand),
                Hello = w.Hello,
            };
            BeginPacket(TChallenge, 0);
            _out.U32(w.Nonce).U32(c.ConnId).Raw(c.Host.ChallengeBody, 0, c.Host.ChallengeBody.Length);
            c.Challenge = _out.ToArray();
            _byHandle[c.Handle] = c;
            _byConnId[c.ConnId] = c;
            Emit(c.Challenge, c.Challenge.Length, w.From, null);
        }

        /// <summary>Guest, message 2: answer with the PROOF, or give up with the reason (wrong mode, damaged).</summary>
        private void HandleChallenge(IPEndPoint from, uint nonce, uint connId, byte[] challenge, int offset, int count)
        {
            Conn c = FindGuestHandshake(from, nonce);
            if (c == null || c.State != ConnState.Connecting) return; // a repeat: our PROOF is already on its way
            byte[] proof;
            string error = c.Guest.OnChallenge(TranscriptHello(c.Hello), challenge, challenge, offset, count, out proof);
            if (error != null)
            {
                Remove(c, error);
                return;
            }
            c.ConnId = connId;
            c.State = ConnState.Proving;
            BeginPacket(TProof, 0);
            _out.U32(nonce).U32(connId).Raw(proof, 0, proof.Length);
            c.Proof = _out.ToArray();
            SendHandshake(c.Proof, c);
        }

        /// <summary>
        /// Host, message 3: check the proof; connect and answer with ACCEPT, or refuse and forget the attempt (keeping
        /// only the refusal, for a repeat).
        /// </summary>
        private void HandleProof(IPEndPoint from, uint nonce, uint connId, byte[] buf, int offset, int count)
        {
            Conn c = FindHostSide(from, nonce);
            if (c == null)
            {
                // A repeated PROOF of an attempt refused within RecentRefusals.KeepMs: our REFUSE was lost. The same REFUSE
                // again, within the refusal budget; nothing is checked or counted again.
                string refused = AcceptIncoming ? _recentRefusals.Find(from, nonce, connId, Now) : null;
                if (refused != null && _refusalLimit.Take(from.Address, Now)) Refuse(from, nonce, refused);
                return;
            }
            if (c.ConnId != connId) return;
            if (c.State == ConnState.Connected)
            {
                Emit(c.Accept, c.Accept.Length, from, null); // a repeated PROOF: our ACCEPT was lost
                return;
            }
            Func<IPAddress, string> check = AdmissionCheck;
            string locked = check != null ? check(from.Address) : null;
            if (locked != null)
            {
                // The address was locked out while this handshake was open: refused without checking the proof, so
                // the lockout allows exactly PasswordAttemptLimit wrong passwords per window.
                RefuseProof(c, locked);
                return;
            }
            byte[] hostProof;
            SecureChannel channel;
            ProofResult result = c.Host.OnProof(c.Hello, c.Challenge, buf, offset, count, out hostProof, out channel);
            if (result != ProofResult.Ok)
            {
                // With a password, a proof that isn't one (wrong length, A = 0 mod N) counts toward the lockout like a
                // wrong one: either way the host paid for the exponentiations, and only the address's owner can send it.
                if (result == ProofResult.WrongPassword || c.Host.Mode == HandshakeMode.Password)
                {
                    var wp = WrongPassword;
                    if (wp != null) wp(from.Address);
                }
                RefuseProof(c, result == ProofResult.WrongPassword ? "wrong session password" : "the handshake failed (damaged or changed on the way)");
                return;
            }
            if (ConnectedCount() >= MaxConnections)
            {
                channel.Close();
                RefuseProof(c, "the host is full");
                return;
            }
            c.Channel = channel;
            c.State = ConnState.Connected;
            c.LastRecvMs = Now;
            c.Host = null;
            c.Hello = c.Challenge = null;
            BeginPacket(TAccept, 0);
            _out.U32(nonce).U32(c.ConnId).Raw(hostProof, 0, hostProof.Length);
            c.Accept = _out.ToArray();
            Emit(c.Accept, c.Accept.Length, from, null);
            c.Announced = true;
            var h = Connected;
            if (h != null) h(c.Handle);
        }

        /// <summary>Host: forgets a handshake refused at its PROOF and sends the REFUSE, remembering it for a repeat.</summary>
        private void RefuseProof(Conn c, string reason)
        {
            Remove(c, "handshake refused");
            _recentRefusals.Add(c.Remote, c.Nonce, c.ConnId, reason, Now);
            Refuse(c.Remote, c.Nonce, reason);
        }

        /// <summary>Guest, message 4: check the host's proof, then the connection is up.</summary>
        private void HandleAccept(IPEndPoint from, uint nonce, uint connId, byte[] buf, int offset, int count)
        {
            Conn c = FindGuestHandshake(from, nonce);
            if (c == null || c.State != ConnState.Proving || c.ConnId != connId) return;
            SecureChannel channel = c.Guest.OnAccept(buf, offset, count);
            if (channel == null)
            {
                Remove(c, "the host could not prove the session password (a changed handshake, or someone in between); not connected");
                return;
            }
            c.Channel = channel;
            c.Guest = null;
            c.Hello = c.Proof = null;
            c.State = ConnState.Connected;
            c.LastRecvMs = Now;
            _byConnId[c.ConnId] = c;
            var h = Connected;
            if (h != null) h(c.Handle);
        }

        private void HandleData(Conn c, byte[] buf, WireReader r)
        {
            byte channel = r.U8();
            byte flags = r.U8();
            ushort seq = r.U16();
            if (channel >= Channels.Count) return;
            int payloadOffset = r.Position;
            int payloadLength = r.Remaining;

            if ((flags & FReliable) == 0)
            {
                if (c.UnreliableHasRecv[channel] && (short)(seq - c.UnreliableRecvSeq[channel]) <= 0) return; // stale
                c.UnreliableHasRecv[channel] = true;
                c.UnreliableRecvSeq[channel] = seq;
                RaiseReceived(c, channel, buf, payloadOffset, payloadLength);
                return;
            }

            Receiver rx = c.Receivers[channel];
            rx.AckPending = true;
            int distance = (short)(seq - rx.Expected);
            if (distance < 0 || distance >= Window) return; // duplicate or far ahead (ack still goes out)
            var seg = new Segment { Seq = seq, Flags = flags, Payload = new byte[payloadLength] };
            Buffer.BlockCopy(buf, payloadOffset, seg.Payload, 0, payloadLength);
            if (distance > 0)
            {
                if (!rx.OutOfOrder.ContainsKey(seq)) rx.OutOfOrder[seq] = seg;
                return;
            }
            Deliver(c, channel, rx, seg);
            rx.Expected++;
            Segment next;
            while (_byHandle.ContainsKey(c.Handle) && rx.OutOfOrder.TryGetValue(rx.Expected, out next))
            {
                rx.OutOfOrder.Remove(rx.Expected);
                Deliver(c, channel, rx, next);
                rx.Expected++;
            }
        }

        private void Deliver(Conn c, byte channel, Receiver rx, Segment seg)
        {
            bool first = (seg.Flags & FFirst) != 0;
            bool last = (seg.Flags & FLast) != 0;
            if (first && last)
            {
                RaiseReceived(c, channel, seg.Payload, 0, seg.Payload.Length);
                return;
            }
            if (first) rx.Assembly = new MemoryStream();
            if (rx.Assembly == null) return; // protocol violation; ignore
            rx.Assembly.Write(seg.Payload, 0, seg.Payload.Length);
            if (rx.Assembly.Length > MaxMessageBytes)
            {
                Remove(c, "peer sent an oversized message");
                return;
            }
            if (last)
            {
                byte[] whole = rx.Assembly.ToArray();
                rx.Assembly = null;
                RaiseReceived(c, channel, whole, 0, whole.Length);
            }
        }

        private void HandleAck(Conn c, WireReader r)
        {
            Ack.Read(r, _ack);
            byte channel = _ack.Channel;
            ushort next = _ack.Next;
            if (channel >= Channels.Count) return;
            Sender s = c.Senders[channel];
            if (s.InFlight.Count == 0) return;
            long now = Now;
            var acked = new List<ushort>();
            foreach (Segment seg in s.InFlight.Values)
            {
                int d = (short)(seg.Seq - next);
                bool isAcked = d < 0 || _ack.Holds(d);
                if (!isAcked) continue;
                acked.Add(seg.Seq);
                if (seg.SendCount == 1) AddRttSample(c, now - seg.FirstSentMs); // Karn's rule
            }
            foreach (ushort seq in acked) s.InFlight.Remove(seq);
        }

        private void AddRttSample(Conn c, long sampleMs)
        {
            if (_pollGapWasLong) return; // see Poll: the sample would include our own pause
            if (!c.HasRtt)
            {
                c.Srtt = sampleMs;
                c.RttVar = sampleMs / 2.0;
                c.HasRtt = true;
                return;
            }
            c.RttVar = 0.75 * c.RttVar + 0.25 * Math.Abs(c.Srtt - sampleMs);
            c.Srtt = 0.875 * c.Srtt + 0.125 * sampleMs;
        }

        private void RaiseReceived(Conn c, byte channel, byte[] data, int offset, int count)
        {
            var h = Received;
            if (h == null) return;
            try
            {
                h(c.Handle, channel, data, offset, count);
            }
            catch (Exception ex)
            {
                // A failing handler must not leave the reliable receiver half-updated or abort the poll.
                MirageNet.Core.Log.Error("Network message handler failed", ex);
            }
        }

        private void Remove(Conn c, string reason)
        {
            if (!_byHandle.Remove(c.Handle)) return;
            Conn mapped;
            if (c.ConnId != 0 && _byConnId.TryGetValue(c.ConnId, out mapped) && mapped == c) _byConnId.Remove(c.ConnId);
            if (c.Channel != null) c.Channel.Close(); // keys zeroed (best effort; the library keeps its own copies)
            c.Channel = null;
            if (c.Guest != null) c.Guest.Clear(); // a guest's attempt that never connected: its derived keys are zeroed
            c.Guest = null;
            if (!c.Announced) return; // a host-side handshake that never connected: nobody knew about it
            var h = Disconnected;
            if (h != null) h(c.Handle, reason);
        }

        private static bool SameEndpoint(IPEndPoint a, IPEndPoint b)
        {
            return a.Port == b.Port && a.Address.Equals(b.Address);
        }
    }
}
