using System;
using System.Collections.Generic;
using System.Diagnostics;
using MirageNet.Core;

namespace MirageNet.Net
{
    public enum SessionRole { Host, Guest }

    public enum SessionState { Connecting, Joined, Closed }

    /// <summary>One participant. Slot 0 is always the host.</summary>
    public sealed class Member
    {
        public byte Slot;
        public string Name = "";
        public byte Character;
        public bool Ready;
        public int PingMs = -1;
        internal int Connection = -1;     // host side: transport connection of this guest
        public byte[] LastState;          // latest opaque game-state blob from this player
        public DateTime LastStateUtc;

        public Member Clone()
        {
            return (Member)MemberwiseClone();
        }
    }

    public sealed class LocalPlayerInfo
    {
        public string Name = "Player";
        public byte Character;
        public string Password = "";
        public string BuildId = Mod.BuildId;
        /// <summary>[General] FilterText: other players' names and chat pass through <see cref="WordFilter"/>.</summary>
        public bool FilterText = true;
    }

    /// <summary>
    /// Transport-independent multiplayer session (star topology: guests talk to the host, the host relays).
    /// Handles the join handshake with version/build checks, player slots, roster, chat, heartbeats and
    /// routing of game state (unreliable) and game events (reliable). Runs on the network thread only.
    /// </summary>
    public sealed class Session
    {
        // 3: HELLO carries the build id and the host requires it to match. 4: HELLO no longer carries the password: over
        // UDP the transport proves it (SRP-6a) before the session sees the connection, and everything is encrypted.
        public const ushort ProtocolVersion = 4;
        public const int MaxSlots = 6;
        public const byte ToAll = 255;

        // Control messages (channel 0, reliable)
        private const byte MHello = 1, MWelcome = 2, MReject = 3, MRoster = 4, MChat = 5, MUpdateSelf = 6,
                           MPing = 7, MPong = 8, MLeave = 9, MMode = 10;
        // Game traffic
        private const byte MState = 20;   // channel 1, unreliable
        private const byte MEvent = 30;   // channel 2, reliable

        /// <summary>Largest state payload; the host relays state unreliably, so it must fit one datagram.</summary>
        public const int MaxStatePayload = UdpTransport.MaxUnreliablePayload - 8;

        public static int HeartbeatIntervalMs = 1000;
        public static int SilenceTimeoutMs = 12000;
        public static int JoinTimeoutMs = 20000;

        // LAN / direct IP only. A rejected connection gets RejectGraceMs for the reliable reject to arrive, then the
        // host drops it (the disconnect carries the reason too). An address that gives PasswordAttemptLimit wrong
        // password proofs within PasswordLockoutMs has every new connection refused by the transport for
        // PasswordLockoutMs after the last of them.
        public static int RejectGraceMs = 1000;
        // A UDP connection that has not joined (or been rejected) within HandshakeTimeoutMs is dropped, so silent
        // connections that only answer heartbeats cannot hold the connection cap and block real joins.
        public static int HandshakeTimeoutMs = 10000;
        public static int PasswordAttemptLimit = 5;
        public static int PasswordLockoutMs = 60000;
        private const int ConnectionMargin = 4; // UDP connections allowed beyond the guest slots (joins, rejects, rejoins)

        private readonly ITransport _transport;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly WireWriter _w = new WireWriter(512);
        private readonly LocalPlayerInfo _local;
        private readonly Dictionary<int, long> _lastHeard = new Dictionary<int, long>();
        private readonly Dictionary<int, long> _lastPing = new Dictionary<int, long>();
        private readonly Dictionary<int, long> _dropAt = new Dictionary<int, long>();      // rejected connections
        private readonly Dictionary<int, string> _dropReason = new Dictionary<int, string>();
        private readonly Dictionary<int, long> _handshakeDeadline = new Dictionary<int, long>(); // host, UDP: not joined yet
        // Wrong-password bookkeeping, per remote address (UDP hosts). Only a wrong password proof adds an entry; the
        // table holds at most MaxTrackedAddresses (the least recently failed one makes room) and is swept every
        // LockoutSweepMs. LockoutWork counts entries touched, scanned or evicted, for the tests.
        private const int MaxTrackedAddresses = 4096;
        private const int LockoutSweepMs = 10000;
        private readonly Dictionary<string, PasswordAttempts> _attempts = new Dictionary<string, PasswordAttempts>();
        private readonly LinkedList<string> _attemptOrder = new LinkedList<string>();
        private long _nextLockoutSweepMs;
        internal long LockoutWork;
        internal int LockoutSweeps; // sweeps run, for the tests
        private int _hostConnection = -1;
        private long _joinStartedMs;
        private long _lastHelloMs = -100000;
        private string _sentName = "";
        private long _lastRosterMs;
        private bool _rosterDirty;
        private bool _warnedOversizedState;

        public SessionRole Role { get; private set; }
        public SessionState State { get; private set; }
        public string SessionName { get; private set; }
        public int MaxPlayers { get; private set; }
        public byte LocalSlot { get; private set; }
        public string CloseReason { get; private set; }
        public byte Mode { get; private set; }
        public string ModeParams { get; private set; }
        public ITransport Transport { get { return _transport; } }

        /// <summary>Indexed by slot; null entries are free.</summary>
        public readonly Member[] Members = new Member[MaxSlots];

        public event Action<string> SystemMessage;
        public event Action<byte, string, string> ChatReceived;        // slot, name, text
        public event Action<byte, byte[]> StateReceived;               // from slot, payload
        public event Action<byte, byte[]> EventReceived;               // from slot, payload
        public event Action<byte, string> ModeChanged;
        public event Action RosterChanged;
        public event Action<string> Closed;

        private Session(ITransport transport, LocalPlayerInfo local, SessionRole role)
        {
            _transport = transport;
            _local = local;
            Role = role;
            _transport.Connected += OnConnected;
            _transport.Disconnected += OnDisconnected;
            _transport.Received += OnReceived;
        }

        private sealed class PasswordAttempts
        {
            public int Wrong;
            public long WindowStartMs, LockedUntilMs;
            public LinkedListNode<string> Order;
        }

        public static Session CreateHost(ITransport transport, LocalPlayerInfo local, string name, int maxPlayers)
        {
            var s = new Session(transport, local, SessionRole.Host);
            s.SessionName = string.IsNullOrEmpty(name) ? "Mirage Arena" : name;
            s.MaxPlayers = Math.Max(2, Math.Min(MaxSlots, maxPlayers));
            var udp = transport as UdpTransport;
            if (udp != null)
            {
                udp.MaxConnections = s.MaxPlayers - 1 + ConnectionMargin;
                // The transport keeps only the SRP salt and verifier; the password itself stays in the settings.
                udp.SetHostPassword(local.Password);
                udp.AdmissionCheck = s.CheckAdmission;
                udp.WrongPassword += s.CountWrongPassword;
            }
            s.LocalSlot = 0;
            s.Members[0] = new Member { Slot = 0, Name = local.Name, Character = local.Character, PingMs = 0 };
            s.State = SessionState.Joined;
            return s;
        }

        /// <summary>Guest: the transport connection to the host may still be establishing.</summary>
        public static Session CreateGuest(ITransport transport, LocalPlayerInfo local, int hostConnection)
        {
            var s = new Session(transport, local, SessionRole.Guest);
            var udp = transport as UdpTransport;
            if (udp != null) udp.SetGuestPassword(local.Password);
            s._hostConnection = hostConnection;
            s.State = SessionState.Connecting;
            s._joinStartedMs = s.Now;
            s.SessionName = "";
            return s;
        }

        /// <summary>Guest with a transport that connects asynchronously (UDP): the host connection id arrives later.</summary>
        public void SetHostConnection(int connection)
        {
            _hostConnection = connection;
        }

        private long Now
        {
            get
            {
                Func<long> clock = TestClock;
                return clock != null ? clock() : _clock.ElapsedMilliseconds;
            }
        }

        /// <summary>Test hook: replaces the session clock in milliseconds (null in production).</summary>
        internal static Func<long> TestClock;

        /// <summary>
        /// How this session is protected, for the UI: over UDP "encrypted, password-verified" or "encrypted, not
        /// verified (no password)" (for a guest, once the transport connected); null over Steam, which handles it.
        /// </summary>
        public string SecurityText
        {
            get
            {
                var udp = _transport as UdpTransport;
                if (udp == null) return null;
                return Role == SessionRole.Host ? udp.HostSecurityText : udp.SecurityText(_hostConnection);
            }
        }

        public int PlayerCount
        {
            get
            {
                int n = 0;
                foreach (Member m in Members) if (m != null) n++;
                return n;
            }
        }

        // ------------------------------------------------------------------ public commands

        public void Poll()
        {
            if (State == SessionState.Closed) return;
            _transport.Poll();
            if (State == SessionState.Closed) return;
            long now = Now;
            if (Role == SessionRole.Host) SweepLockouts(now);

            if (Role == SessionRole.Guest && State == SessionState.Connecting)
            {
                if (now - _joinStartedMs > JoinTimeoutMs)
                {
                    Close("the host did not answer");
                    return;
                }
                if (_hostConnection > 0 && now - _lastHelloMs >= 2000) SendHello();
            }

            foreach (int conn in new List<int>(_handshakeDeadline.Keys))
            {
                if (now < _handshakeDeadline[conn]) continue;
                _handshakeDeadline.Remove(conn);
                _transport.Disconnect(conn, "no join handshake within " + HandshakeTimeoutMs / 1000 + " s");
            }

            foreach (int conn in new List<int>(_dropAt.Keys))
            {
                if (now < _dropAt[conn]) continue;
                string reason = _dropReason[conn];
                _dropAt.Remove(conn);
                _dropReason.Remove(conn);
                _transport.Disconnect(conn, reason);
            }

            foreach (int conn in new List<int>(_lastHeard.Keys))
            {
                if (now - _lastHeard[conn] > SilenceTimeoutMs)
                {
                    _transport.Disconnect(conn, "no response for " + SilenceTimeoutMs / 1000 + " s");
                    continue;
                }
                long last;
                if (!_lastPing.TryGetValue(conn, out last) || now - last >= HeartbeatIntervalMs)
                {
                    _lastPing[conn] = now;
                    Begin(MPing).U32((uint)now);
                    SendControl(conn);
                }
            }

            if (Role == SessionRole.Host && (_rosterDirty || now - _lastRosterMs > 2000))
            {
                BroadcastRoster();
            }
        }

        public void SendChat(string text)
        {
            if (string.IsNullOrEmpty(text) || State != SessionState.Joined) return;
            if (text.Length > 300) text = text.Substring(0, 300);
            if (Role == SessionRole.Host)
            {
                DeliverChat(0, text);
                Begin(MChat).U8(0).Str(text);
                BroadcastControl(-1);
            }
            else
            {
                Begin(MChat).U8(LocalSlot).Str(text);
                SendControl(_hostConnection);
            }
        }

        /// <summary><see cref="UpdateSelf"/> with this player as ready as they were.</summary>
        public void UpdateCharacter(byte character)
        {
            Member me = Members[LocalSlot];
            UpdateSelf(character, me != null && me.Ready);
        }

        public void UpdateSelf(byte character, bool ready)
        {
            _local.Character = character;
            if (Role == SessionRole.Host)
            {
                Members[0].Character = character;
                Members[0].Ready = ready;
                _rosterDirty = true;
            }
            else if (State == SessionState.Joined)
            {
                Begin(MUpdateSelf).U8(character).Bool(ready);
                SendControl(_hostConnection);
            }
        }

        /// <summary>Host only: announces the activity everyone should start (arena match, versus, board...).</summary>
        public void SetMode(byte mode, string parameters)
        {
            if (Role != SessionRole.Host) return;
            Mode = mode;
            ModeParams = parameters ?? "";
            Begin(MMode).U8(mode).Str(ModeParams);
            BroadcastControl(-1);
            var h = ModeChanged;
            if (h != null) h(mode, ModeParams);
        }

        /// <summary>Sends this player's game state to everyone (unreliable, latest wins).</summary>
        public void BroadcastState(byte[] payload)
        {
            if (State != SessionState.Joined || payload.Length > MaxStatePayload) return;
            Member self = Members[LocalSlot];
            if (self != null && IsPresence(payload))
            {
                self.LastState = payload;
                self.LastStateUtc = DateTime.UtcNow;
            }
            _w.Reset();
            _w.U8(MState).U8(LocalSlot).Raw(payload, 0, payload.Length);
            if (Role == SessionRole.Host) BroadcastRaw(Channels.State, Delivery.Unreliable, -1);
            else _transport.Send(_hostConnection, Channels.State, Delivery.Unreliable, _w.Buffer, 0, _w.Length);
        }

        /// <summary>Sends a reliable game event to one slot or to everyone (ToAll).</summary>
        public void SendEvent(byte toSlot, byte[] payload)
        {
            if (State != SessionState.Joined) return;
            _w.Reset();
            _w.U8(MEvent).U8(LocalSlot).U8(toSlot).Raw(payload, 0, payload.Length);
            if (Role == SessionRole.Guest)
            {
                _transport.Send(_hostConnection, Channels.Events, Delivery.Reliable, _w.Buffer, 0, _w.Length);
                return;
            }
            if (toSlot == ToAll) BroadcastRaw(Channels.Events, Delivery.Reliable, -1);
            else if (toSlot < MaxSlots && Members[toSlot] != null && Members[toSlot].Connection > 0)
                _transport.Send(Members[toSlot].Connection, Channels.Events, Delivery.Reliable, _w.Buffer, 0, _w.Length);
        }

        public void Leave(string reason)
        {
            if (State == SessionState.Closed) return;
            Begin(MLeave).Str(reason ?? "left");
            if (Role == SessionRole.Host) BroadcastControl(-1);
            else if (_hostConnection > 0) SendControl(_hostConnection);
            _transport.Poll(); // flush what we can
            Close(reason ?? "left the session");
        }

        // ------------------------------------------------------------------ transport events

        private void OnConnected(int conn)
        {
            _lastHeard[conn] = Now;
            if (Role == SessionRole.Host && _transport is UdpTransport) _handshakeDeadline[conn] = Now + HandshakeTimeoutMs;
            if (Role == SessionRole.Guest)
            {
                if (_hostConnection <= 0) _hostConnection = conn;
                if (conn == _hostConnection) SendHello();
            }
        }

        private void OnDisconnected(int conn, string reason)
        {
            _lastHeard.Remove(conn);
            _lastPing.Remove(conn);
            _dropAt.Remove(conn);
            _dropReason.Remove(conn);
            _handshakeDeadline.Remove(conn);
            if (State == SessionState.Closed) return;
            if (Role == SessionRole.Guest)
            {
                if (conn == _hostConnection) Close(State == SessionState.Joined ? "lost connection to host (" + reason + ")" : reason);
                return;
            }
            Member m = FindByConnection(conn);
            if (m == null) return;
            Members[m.Slot] = null;
            _rosterDirty = true;
            Notify(m.Name + " left (" + reason + ")", "player " + (m.Slot + 1) + " left (" + reason + ")");
        }

        private void OnReceived(int conn, byte channel, byte[] data, int offset, int count)
        {
            if (State == SessionState.Closed || count < 1 || _dropAt.ContainsKey(conn)) return; // rejected: ignored until dropped
            _lastHeard[conn] = Now;
            try
            {
                var r = new WireReader(data, offset, count);
                byte type = r.U8();
                if (Role == SessionRole.Host) HandleAsHost(conn, type, r, data, offset, count);
                else if (conn == _hostConnection) HandleAsGuest(type, r);
            }
            catch (WireException ex)
            {
                Log.Warn("Dropped malformed message from " + _transport.Describe(conn) + ": " + ex.Message);
            }
        }

        private void HandleAsHost(int conn, byte type, WireReader r, byte[] data, int offset, int count)
        {
            Member sender = FindByConnection(conn);
            switch (type)
            {
                case MHello:
                    HandleHello(conn, r);
                    return;
                case MPing:
                    Begin(MPong).U32(r.U32());
                    SendControl(conn);
                    return;
                case MPong:
                    if (sender != null) { sender.PingMs = (int)((uint)Now - r.U32()); }
                    return;
            }
            if (sender == null) return; // everything else requires a completed handshake

            switch (type)
            {
                case MChat:
                {
                    r.U8();
                    string text = Trim(r.Str(), 300);
                    DeliverChat(sender.Slot, text);
                    Begin(MChat).U8(sender.Slot).Str(text);
                    BroadcastControl(-1);
                    break;
                }
                case MUpdateSelf:
                    sender.Character = r.U8();
                    sender.Ready = r.Bool();
                    _rosterDirty = true;
                    break;
                case MLeave:
                    _transport.Disconnect(conn, Shown(Trim(r.Str(), 100)));
                    break;
                case MState:
                {
                    r.U8();
                    byte[] payload = r.Rest();
                    if (payload.Length > MaxStatePayload)
                    {
                        // Honest clients never send this much; it could not be relayed unreliably anyway.
                        if (!_warnedOversizedState)
                        {
                            _warnedOversizedState = true;
                            Log.Warn("Dropped an oversized state message (" + payload.Length + " bytes) from player " + (sender.Slot + 1));
                        }
                        break;
                    }
                    if (IsPresence(payload))
                    {
                        sender.LastState = payload;
                        sender.LastStateUtc = DateTime.UtcNow;
                    }
                    RaiseState(sender.Slot, payload);
                    _w.Reset();
                    _w.U8(MState).U8(sender.Slot).Raw(payload, 0, payload.Length);
                    BroadcastRaw(Channels.State, Delivery.Unreliable, conn);
                    break;
                }
                case MEvent:
                {
                    r.U8();
                    byte to = r.U8();
                    byte[] payload = r.Rest();
                    if (to == ToAll || to == 0) RaiseEvent(sender.Slot, payload);
                    _w.Reset();
                    _w.U8(MEvent).U8(sender.Slot).U8(to).Raw(payload, 0, payload.Length);
                    if (to == ToAll) BroadcastRaw(Channels.Events, Delivery.Reliable, conn);
                    else if (to < MaxSlots && to != 0 && Members[to] != null && Members[to].Connection > 0)
                        _transport.Send(Members[to].Connection, Channels.Events, Delivery.Reliable, _w.Buffer, 0, _w.Length);
                    break;
                }
            }
        }

        private void HandleHello(int conn, WireReader r)
        {
            ushort proto = r.U16();
            uint build = r.U32();
            string modVersion = Trim(r.Str(), 40);
            string name = Trim(r.Str(), 32);
            byte character = r.U8();

            Member existing = FindByConnection(conn);
            if (existing != null)
            {
                SendWelcome(conn, existing.Slot); // duplicate HELLO (retry): answer again
                return;
            }
            if (proto != ProtocolVersion) { Reject(conn, "MirageNet protocol mismatch (host " + ProtocolVersion + ", you " + proto + "). Install the same MirageNet version."); return; }
            if (build != GameBuild.Fingerprint) { Reject(conn, "different game build. Both players need the same game version and MirageNet version."); return; }
            if (modVersion != _local.BuildId) { Reject(conn, "different MirageNet build (host " + _local.BuildId + ", you " + modVersion + "). Both players need to install the same code."); return; }

            int slot = -1;
            for (int i = 1; i < MaxPlayers; i++)
            {
                if (Members[i] == null) { slot = i; break; }
            }
            if (slot < 0) { Reject(conn, "the session is full (" + MaxPlayers + " players)"); return; }

            // Names go into the roster everyone gets, so the host masks them once (each player still filters on display).
            if (_local.FilterText) name = WordFilter.Clean(name);
            if (name.Length == 0) name = "Player " + (slot + 1);
            Members[slot] = new Member { Slot = (byte)slot, Name = name, Character = character, Connection = conn };
            _handshakeDeadline.Remove(conn);
            SendWelcome(conn, (byte)slot);
            _rosterDirty = true;
            Notify(name + " joined (" + _transport.Describe(conn) + ", MirageNet " + modVersion + ")",
                   "player " + (slot + 1) + " joined (" + _transport.Describe(conn) + ", MirageNet " + modVersion + ")");
        }

        private void SendWelcome(int conn, byte slot)
        {
            Begin(MWelcome).U8(slot).U8((byte)MaxPlayers).Str(SessionName).Str(Mod.Version).U8(Mode).Str(ModeParams ?? "");
            SendControl(conn);
        }

        private void Reject(int conn, string reason)
        {
            Log.Info("Rejecting " + _transport.Describe(conn) + ": " + reason);
            Begin(MReject).Str(reason);
            SendControl(conn);
            // Over Steam the guest closes itself. Over UDP a modified client could stay and keep guessing, so the
            // host stops listening to the connection and drops it once the reliable reject has had time to arrive.
            if (!(_transport is UdpTransport)) return;
            _lastHeard.Remove(conn);
            _lastPing.Remove(conn);
            _handshakeDeadline.Remove(conn); // the reject grace decides when it goes
            _dropAt[conn] = Now + RejectGraceMs;
            _dropReason[conn] = reason;
        }

        /// <summary>
        /// The transport asks before it starts a handshake and again before it checks a proof: a locked-out address is
        /// refused (UDP only). A lookup only; it never adds an entry.
        /// </summary>
        private string CheckAdmission(System.Net.IPAddress address)
        {
            LockoutWork++;
            PasswordAttempts a;
            if (!_attempts.TryGetValue(address.ToString(), out a)) return null;
            return Now < a.LockedUntilMs ? "too many wrong passwords from this address; try again later" : null;
        }

        /// <summary>Forgets addresses that are quiet again; runs every LockoutSweepMs from Poll.</summary>
        private void SweepLockouts(long now)
        {
            if (now < _nextLockoutSweepMs) return;
            _nextLockoutSweepMs = now + LockoutSweepMs;
            LockoutSweeps++;
            LinkedListNode<string> n = _attemptOrder.First;
            while (n != null)
            {
                LinkedListNode<string> next = n.Next;
                PasswordAttempts o = _attempts[n.Value];
                LockoutWork++;
                if (now >= o.LockedUntilMs && now - o.WindowStartMs > PasswordLockoutMs)
                {
                    _attempts.Remove(n.Value);
                    _attemptOrder.Remove(n);
                }
                n = next;
            }
        }

        /// <summary>The transport reports a wrong password proof from this address.</summary>
        private void CountWrongPassword(System.Net.IPAddress address)
        {
            string key = address.ToString();
            long now = Now;
            PasswordAttempts a;
            LockoutWork++;
            if (_attempts.TryGetValue(key, out a))
            {
                _attemptOrder.Remove(a.Order); // most recently failed goes last
                _attemptOrder.AddLast(a.Order);
            }
            else
            {
                if (_attempts.Count >= MaxTrackedAddresses)
                {
                    LockoutWork++;
                    _attempts.Remove(_attemptOrder.First.Value);
                    _attemptOrder.RemoveFirst();
                }
                a = new PasswordAttempts { WindowStartMs = now, Order = _attemptOrder.AddLast(key) };
                _attempts[key] = a;
            }
            Log.Info("Refused a connection: wrong session password");
            if (now - a.WindowStartMs > PasswordLockoutMs)
            {
                a.Wrong = 0;
                a.WindowStartMs = now;
            }
            if (++a.Wrong < PasswordAttemptLimit) return;
            a.LockedUntilMs = now + PasswordLockoutMs;
            a.Wrong = 0;
            a.WindowStartMs = now;
        }

        private void HandleAsGuest(byte type, WireReader r)
        {
            switch (type)
            {
                case MWelcome:
                {
                    byte slot = r.U8();
                    int maxPlayers = r.U8();
                    // Slots index Members, so a broken or modified host must not hand out one outside the session.
                    if (maxPlayers < 2 || maxPlayers > MaxSlots)
                    {
                        Close("the host sent an invalid player count (" + maxPlayers + ")");
                        break;
                    }
                    if (slot < 1 || slot >= maxPlayers)
                    {
                        Close("the host sent an invalid slot (" + slot + ")");
                        break;
                    }
                    LocalSlot = slot;
                    MaxPlayers = maxPlayers;
                    SessionName = Shown(r.Str());
                    string hostVersion = r.Str();
                    Mode = r.U8();
                    ModeParams = r.Str();
                    if (State != SessionState.Joined)
                    {
                        State = SessionState.Joined;
                        Notify("Joined \"" + SessionName + "\" as player " + (LocalSlot + 1) + " (host MirageNet " + hostVersion + ")",
                               "Joined as player " + (LocalSlot + 1) + " (host MirageNet " + hostVersion + ")");
                    }
                    break;
                }
                case MReject:
                    Close("host rejected the connection: " + Shown(r.Str()));
                    break;
                case MRoster:
                {
                    var seen = new bool[MaxSlots];
                    int n = r.U8();
                    for (int i = 0; i < n; i++)
                    {
                        byte slot = r.U8();
                        string name = r.Str();
                        byte character = r.U8();
                        byte flags = r.U8();
                        int ping = r.U16();
                        if (slot >= MaxSlots) continue;
                        // Our own name stays as we typed it even if the host masked it; other names pass our filter.
                        if (slot != LocalSlot) name = Shown(name);
                        else if (name == WordFilter.Mask && _sentName.Length > 0) name = _sentName;
                        seen[slot] = true;
                        Member m = Members[slot] ?? new Member { Slot = slot };
                        m.Name = name;
                        m.Character = character;
                        m.Ready = (flags & 1) != 0;
                        m.PingMs = ping == 0xFFFF ? -1 : ping;
                        Members[slot] = m;
                    }
                    for (int i = 0; i < MaxSlots; i++) if (!seen[i]) Members[i] = null;
                    var h = RosterChanged;
                    if (h != null) h();
                    break;
                }
                case MChat:
                {
                    byte slot = r.U8();
                    DeliverChat(slot, r.Str());
                    break;
                }
                case MPing:
                    Begin(MPong).U32(r.U32());
                    SendControl(_hostConnection);
                    break;
                case MPong:
                    if (Members[LocalSlot] != null) Members[LocalSlot].PingMs = (int)((uint)Now - r.U32());
                    break;
                case MLeave:
                    Close("host closed the session (" + Shown(r.Str()) + ")");
                    break;
                case MMode:
                {
                    Mode = r.U8();
                    ModeParams = r.Str();
                    var h = ModeChanged;
                    if (h != null) h(Mode, ModeParams);
                    break;
                }
                case MState:
                {
                    byte from = r.U8();
                    byte[] payload = r.Rest();
                    if (State != SessionState.Joined || from >= MaxSlots) break; // only once joined, only from session slots
                    if (Members[from] != null && IsPresence(payload))
                    {
                        Members[from].LastState = payload;
                        Members[from].LastStateUtc = DateTime.UtcNow;
                    }
                    RaiseState(from, payload);
                    break;
                }
                case MEvent:
                {
                    byte from = r.U8();
                    r.U8();
                    if (State != SessionState.Joined || from >= MaxSlots) break; // only once joined, only from session slots
                    RaiseEvent(from, r.Rest());
                    break;
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        private void SendHello()
        {
            _lastHelloMs = Now;
            _sentName = Trim(_local.Name, 32);
            Begin(MHello).U16(ProtocolVersion).U32(GameBuild.Fingerprint).Str(_local.BuildId)
                .Str(_sentName).U8(_local.Character);
            SendControl(_hostConnection);
        }

        private void BroadcastRoster()
        {
            _rosterDirty = false;
            _lastRosterMs = Now;
            Begin(MRoster).U8((byte)PlayerCount);
            foreach (Member m in Members)
            {
                if (m == null) continue;
                _w.U8(m.Slot).Str(m.Name).U8(m.Character).U8((byte)(m.Ready ? 1 : 0))
                  .U16((ushort)(m.PingMs < 0 ? 0xFFFF : Math.Min(m.PingMs, 0xFFFE)));
            }
            BroadcastControl(-1);
            var h = RosterChanged;
            if (h != null) h();
        }

        private WireWriter Begin(byte type)
        {
            _w.Reset();
            return _w.U8(type);
        }

        private void SendControl(int conn)
        {
            if (conn > 0) _transport.Send(conn, Channels.Control, Delivery.Reliable, _w.Buffer, 0, _w.Length);
        }

        private void BroadcastControl(int exceptConn)
        {
            BroadcastRaw(Channels.Control, Delivery.Reliable, exceptConn);
        }

        private void BroadcastRaw(byte channel, Delivery delivery, int exceptConn)
        {
            for (int i = 1; i < MaxSlots; i++)
            {
                Member m = Members[i];
                if (m == null || m.Connection <= 0 || m.Connection == exceptConn) continue;
                try
                {
                    _transport.Send(m.Connection, channel, delivery, _w.Buffer, 0, _w.Length);
                }
                catch (Exception ex)
                {
                    // One failed send must not stop the others (or the rest of the poll).
                    Log.Warn("Send to player " + (m.Slot + 1) + " failed: " + ex.Message);
                }
            }
        }

        private Member FindByConnection(int conn)
        {
            for (int i = 1; i < MaxSlots; i++)
            {
                if (Members[i] != null && Members[i].Connection == conn) return Members[i];
            }
            return null;
        }

        private void DeliverChat(byte slot, string text)
        {
            string name = slot < MaxSlots && Members[slot] != null ? Members[slot].Name : "?";
            if (slot != LocalSlot) text = Shown(text); // the chat is relayed as sent: each player filters what they see
            var h = ChatReceived;
            if (h != null) h(slot, name, text);
        }

        /// <summary>Text another player wrote, as this player sees it (see <see cref="WordFilter"/>).</summary>
        private string Shown(string text)
        {
            return _local.FilterText ? WordFilter.Clean(text) : text;
        }

        private void RaiseState(byte slot, byte[] payload)
        {
            var h = StateReceived;
            if (h != null) h(slot, payload);
        }

        private void RaiseEvent(byte slot, byte[] payload)
        {
            var h = EventReceived;
            if (h != null) h(slot, payload);
        }

        /// <summary>Shows <paramref name="text"/> to the user; only <paramref name="logText"/> (no names) is logged.</summary>
        private void Notify(string text, string logText)
        {
            Log.Info("Session: " + logText);
            var h = SystemMessage;
            if (h != null) h(text);
        }

        private void Close(string reason)
        {
            if (State == SessionState.Closed) return;
            State = SessionState.Closed;
            CloseReason = reason;
            Log.Info("Session closed: " + reason);
            _transport.Connected -= OnConnected;
            _transport.Disconnected -= OnDisconnected;
            _transport.Received -= OnReceived;
            try { _transport.Dispose(); } catch { }
            var h = Closed;
            if (h != null) h(reason);
        }

        /// <summary>State payloads start with a type byte; type 1 is the player's presence (location) summary.</summary>
        public const byte PresencePayloadType = 1;

        private static bool IsPresence(byte[] payload)
        {
            return payload != null && payload.Length > 0 && payload[0] == PresencePayloadType;
        }

        private static string Trim(string s, int max)
        {
            if (s == null) return "";
            s = s.Trim();
            return s.Length > max ? s.Substring(0, max) : s;
        }
    }
}
