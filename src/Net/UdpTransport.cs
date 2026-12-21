using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

// The test hooks below are internal so that other code loaded in the game cannot set them; the test program sees them.
[assembly: InternalsVisibleTo("MirageNet.Tests")]

namespace MirageNet.Net
{
    /// <summary>
    /// Connection-oriented messaging over a single UDP socket, used for LAN and direct-IP play.
    ///
    /// Datagram header (8 bytes): 'M' 'N' version type connId(u32)
    /// Per channel it provides either reliable-ordered delivery (selective-repeat ARQ with RTT-based
    /// retransmission, ordering, duplicate suppression and fragmentation) or unreliable-sequenced delivery
    /// (late packets dropped). Connections time out after 10 s of silence; reliable data that cannot be
    /// delivered for 15 s drops the connection instead of stalling forever.
    /// </summary>
    public sealed class UdpTransport : ITransport
    {
        public const byte ProtocolVersion = 1;
        public const int DefaultPort = 47821;
        public const int DefaultMaxConnections = 16;

        private const byte Magic0 = (byte)'M';
        private const byte Magic1 = (byte)'N';
        private const byte TConnect = 1, TAccept = 2, TData = 3, TAck = 4, TPing = 5, TPong = 6,
                           TDisconnect = 7, TUnconnected = 8, TRefuse = 9;
        private const byte FReliable = 1, FFirst = 2, FLast = 4;

        private const int HeaderSize = 8;
        private const int MaxDatagram = 1400;
        private const int FragmentPayload = 1100;
        public const int MaxUnreliablePayload = MaxDatagram - HeaderSize - 4;
        private const int Window = 512;
        private const int MaxMessageBytes = 1 << 20;
        private const int ConnectRetryMs = 250;
        private const int ConnectTimeoutMs = 8000;
        private const int IdleTimeoutMs = 10000;
        private const int ReliableGiveUpMs = 15000;
        private const int MaxRetransmitMs = 1000;
        private const int LongPollGapMs = 100;
        private const int PingIntervalMs = 500;
        private const int SIO_UDP_CONNRESET = -1744830452;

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

        private enum ConnState { Connecting, Connected }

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
        private readonly Random _random = new Random();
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

        public event Action<int> Connected;
        public event Action<int, string> Disconnected;
        public event Action<int, byte, byte[], int, int> Received;

        /// <summary>Connectionless datagrams (LAN discovery).</summary>
        public event Action<IPEndPoint, byte[], int, int> UnconnectedReceived;

        public UdpTransport(int port)
        {
            _dropRandom = _testDropSeed.HasValue ? new Random(_testDropSeed.Value + _seededTransports++) : _random;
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
            };
            _byHandle[c.Handle] = c;
            SendConnect(c);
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
                Flush(c.Remote);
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

        public void SendUnconnected(IPEndPoint remote, byte[] data, int offset, int count)
        {
            if (count > MaxUnreliablePayload) throw new ArgumentException("unconnected payload too large");
            BeginPacket(TUnconnected, 0);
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
                    Flush(c.Remote);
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
            var snapshot = new List<Conn>(_byHandle.Values);
            foreach (Conn c in snapshot)
            {
                if (!_byHandle.ContainsKey(c.Handle)) continue;
                if (c.State == ConnState.Connecting)
                {
                    if (now - c.CreatedMs > ConnectTimeoutMs)
                    {
                        Remove(c, "no answer from host (check the address, port and firewall)");
                        continue;
                    }
                    if (now - c.LastConnectSendMs >= ConnectRetryMs) SendConnect(c);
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
                    Flush(c.Remote);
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

        private uint NonZeroRandom()
        {
            var b = new byte[4];
            uint v;
            do
            {
                _random.NextBytes(b);
                v = BitConverter.ToUInt32(b, 0);
            } while (v == 0 || _byConnId.ContainsKey(v));
            return v;
        }

        private void BeginPacket(byte type, uint connId)
        {
            _out.Reset();
            _out.U8(Magic0).U8(Magic1).U8(ProtocolVersion).U8(type).U32(connId);
        }

        private void Flush(EndPoint remote)
        {
            if (TestDropRate > 0 && _dropRandom.NextDouble() < TestDropRate) return;
            Func<byte[], int, bool> filter = TestDropFilter;
            if (filter != null && filter(_out.Buffer, _out.Length)) return;
            try
            {
                _socket.SendTo(_out.Buffer, 0, _out.Length, SocketFlags.None, remote);
            }
            catch (SocketException)
            {
                // Transient (no route, buffer full); reliability layer retries where it matters.
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void SendConnect(Conn c)
        {
            c.LastConnectSendMs = Now;
            BeginPacket(TConnect, 0);
            _out.U32(c.Nonce);
            Flush(c.Remote);
        }

        private void Transmit(Conn c, byte channel, Segment seg)
        {
            long now = Now;
            if (seg.SendCount == 0) seg.FirstSentMs = now;
            seg.LastSentMs = now;
            seg.SendCount++;
            BeginPacket(TData, c.ConnId);
            _out.U8(channel).U8(seg.Flags).U16(seg.Seq).Raw(seg.Payload, 0, seg.Payload.Length);
            Flush(c.Remote);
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
                Flush(c.Remote);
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
            if (_recvBuffer[2] != ProtocolVersion) return;
            byte type = _recvBuffer[3];
            var r = new WireReader(_recvBuffer, 4, length - 4);
            uint connId = r.U32();

            if (type == TUnconnected)
            {
                var h = UnconnectedReceived;
                if (h != null) h(from, _recvBuffer, HeaderSize, length - HeaderSize);
                return;
            }
            if (type == TConnect)
            {
                HandleConnect(from, r.U32());
                return;
            }
            if (type == TAccept || type == TRefuse)
            {
                uint nonce = r.U32();
                foreach (Conn pending in _byHandle.Values)
                {
                    if (pending.State != ConnState.Connecting || pending.Nonce != nonce || !SameEndpoint(pending.Remote, from)) continue;
                    if (type == TRefuse)
                    {
                        Remove(pending, "host refused the connection: " + r.Str());
                        return;
                    }
                    pending.ConnId = r.U32();
                    pending.State = ConnState.Connected;
                    pending.LastRecvMs = Now;
                    _byConnId[pending.ConnId] = pending;
                    var h = Connected;
                    if (h != null) h(pending.Handle);
                    return;
                }
                return;
            }

            Conn c;
            if (!_byConnId.TryGetValue(connId, out c) || !SameEndpoint(c.Remote, from)) return;
            c.LastRecvMs = Now;

            switch (type)
            {
                case TData:
                    HandleData(c, r);
                    break;
                case TAck:
                    HandleAck(c, r);
                    break;
                case TPing:
                {
                    uint t = r.U32();
                    BeginPacket(TPong, c.ConnId);
                    _out.U32(t);
                    Flush(c.Remote);
                    break;
                }
                case TPong:
                {
                    uint t = r.U32();
                    long sample = (long)((uint)Now - t);
                    if (sample >= 0 && sample < 10000) AddRttSample(c, sample);
                    break;
                }
                case TDisconnect:
                    Remove(c, "peer disconnected: " + (r.Remaining > 0 ? r.Str() : ""));
                    break;
            }
        }

        private void HandleConnect(IPEndPoint from, uint nonce)
        {
            foreach (Conn existing in _byHandle.Values)
            {
                if (existing.Nonce == nonce && SameEndpoint(existing.Remote, from))
                {
                    if (existing.State == ConnState.Connected) SendAccept(existing); // our ACCEPT was lost
                    return;
                }
            }
            if (!AcceptIncoming)
            {
                BeginPacket(TRefuse, 0);
                _out.U32(nonce).Str("not hosting", 100);
                Flush(from);
                return;
            }
            if (_byHandle.Count >= MaxConnections)
            {
                BeginPacket(TRefuse, 0);
                _out.U32(nonce).Str("the host is full", 100);
                Flush(from);
                return;
            }
            var c = new Conn
            {
                Handle = _nextHandle++,
                ConnId = NonZeroRandom(),
                Nonce = nonce,
                Remote = from,
                State = ConnState.Connected,
                CreatedMs = Now,
                LastRecvMs = Now,
            };
            _byHandle[c.Handle] = c;
            _byConnId[c.ConnId] = c;
            SendAccept(c);
            var h = Connected;
            if (h != null) h(c.Handle);
        }

        private void SendAccept(Conn c)
        {
            BeginPacket(TAccept, 0);
            _out.U32(c.Nonce).U32(c.ConnId);
            Flush(c.Remote);
        }

        private void HandleData(Conn c, WireReader r)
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
                RaiseReceived(c, channel, _recvBuffer, payloadOffset, payloadLength);
                return;
            }

            Receiver rx = c.Receivers[channel];
            rx.AckPending = true;
            int distance = (short)(seq - rx.Expected);
            if (distance < 0 || distance >= Window) return; // duplicate or far ahead (ack still goes out)
            var seg = new Segment { Seq = seq, Flags = flags, Payload = new byte[payloadLength] };
            Buffer.BlockCopy(_recvBuffer, payloadOffset, seg.Payload, 0, payloadLength);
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
            if (c.ConnId != 0) _byConnId.Remove(c.ConnId);
            var h = Disconnected;
            if (h != null) h(c.Handle, reason);
        }

        private static bool SameEndpoint(IPEndPoint a, IPEndPoint b)
        {
            return a.Port == b.Port && a.Address.Equals(b.Address);
        }
    }
}
