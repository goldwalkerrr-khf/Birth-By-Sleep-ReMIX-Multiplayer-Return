using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using MirageNet.Core;
using MirageNet.Game;

namespace MirageNet.Net
{
    /// <summary>A LAN session found by discovery.</summary>
    public sealed class LanHostInfo
    {
        public IPEndPoint EndPoint;
        public string Name;
        public string HostName;
        public int Players;
        public int MaxPlayers;
        public string Mode;
        public bool Compatible;
        /// <summary>The same in every reply of one hosted session (0 from hosts that don't send it).</summary>
        public uint HostTag;
        public string Reason = ""; // why it can't be joined ("" when it can)

        public override string ToString()
        {
            return Name + " (" + HostName + ") " + Players + "/" + MaxPlayers + " @ " + EndPoint + (Compatible ? "" : "  [can't join: " + Reason + "]");
        }
    }

    /// <summary>LAN discovery datagrams: a scanner's query 'Q' and a host's reply 'R'.</summary>
    public static class LanDiscovery
    {
        public static byte[] Query(uint nonce)
        {
            return new WireWriter(16).U8((byte)'Q').U32(nonce).ToArray();
        }

        public static bool TryReadQuery(byte[] data, int offset, int count, out uint nonce)
        {
            nonce = 0;
            if (count < 5 || data[offset] != (byte)'Q') return false;
            nonce = new WireReader(data, offset + 1, count - 1).U32();
            return true;
        }

        /// <summary>
        /// <paramref name="hostTag"/> is a random number per hosted session: a PC with several network adapters answers a scan
        /// once from each of its addresses, and only the tag shows that they are one session.
        /// </summary>
        public static byte[] Reply(uint nonce, string sessionName, string hostName, int players, int maxPlayers, string mode, int port, string buildId, uint hostTag = 0)
        {
            var w = new WireWriter(128);
            w.U8((byte)'R').U32(nonce).U16(Session.ProtocolVersion).U32(GameBuild.Fingerprint)
             .Str(sessionName, 64).Str(hostName, 32).U8((byte)players)
             .U8((byte)maxPlayers).Str(mode, 32).U16((ushort)port)
             .Str(buildId, 64)  // added later: older scanners stop reading before it
             .U32(hostTag);     // and this one after that
            return w.ToArray();
        }

        /// <summary>The host a reply describes, with whether it can be joined; null if it isn't a reply to <paramref name="nonce"/>.</summary>
        public static LanHostInfo ReadReply(IPEndPoint from, byte[] data, int offset, int count, uint nonce)
        {
            try
            {
                if (count < 5 || data[offset] != (byte)'R') return null;
                var r = new WireReader(data, offset + 1, count - 1);
                if (r.U32() != nonce) return null;
                ushort proto = r.U16();
                uint build = r.U32();
                var info = new LanHostInfo
                {
                    Name = r.Str(),
                    HostName = r.Str(),
                    Players = r.U8(),
                    MaxPlayers = r.U8(),
                    Mode = r.Str(),
                };
                info.EndPoint = new IPEndPoint(from.Address, r.U16());
                string buildId = r.Remaining > 0 ? r.Str() : ""; // older hosts don't send it
                info.HostTag = r.Remaining >= 4 ? r.U32() : 0;
                info.Reason = SessionCompat.WhyNotJoinable(proto, build, buildId);
                info.Compatible = info.Reason.Length == 0;
                return info;
            }
            catch (WireException)
            {
                return null;
            }
        }
    }

    /// <summary>Latest network-library buffers received from one remote player (see Game/LobbyNet).</summary>
    public sealed class RemoteSlots
    {
        public byte[] A;
        public byte[] B;
        /// <summary>When the last buffer came, on <see cref="NetService"/>'s monotonic clock (milliseconds).</summary>
        public long LastMs;
        /// <summary>When the last B buffer came: players send those only while they are in the lobby.</summary>
        public long LastPresenceMs;
        /// <summary>Channel A packets received so far: in a match every packet counts for the arena's clocks.</summary>
        public int ACount;
        /// <summary>Revive presses in the A packets since the game last took them (<see cref="NetService.TakePresses"/>).</summary>
        public int Presses;
        /// <summary>What their game last told about the effects of their moves, and when; null: nothing yet.</summary>
        public EffectWire.Message Effects;
        public long EffectsMs;
    }

    /// <summary>Immutable picture of the network state for the UI thread.</summary>
    public sealed class NetView
    {
        public string Status = "Not connected";
        public bool InSession;
        public bool IsHost;
        public bool Joined;
        public string SessionName = "";
        public string TransportName = "";
        public int MaxPlayers;
        public byte LocalSlot;
        public Member[] Members = new Member[0];
        public bool SteamReady;
        public ulong SteamLobby;
        public bool Scanning;
        public bool SteamBusy;
        /// <summary>How the session is protected (UDP), or null.</summary>
        public string Security;
    }

    /// <summary>
    /// Owns the network thread, the active transport/session and Steam lobby state. Everything network-related
    /// runs on that one thread, except that a second one sends the game's buffers (<see cref="SendLoop"/>, one at a
    /// time with it); other threads talk to it through Enqueue() and read NetService.View.
    /// </summary>
    public static class NetService
    {
        public const int StateRateHz = 15;

        private static readonly ConcurrentQueue<Action> Commands = new ConcurrentQueue<Action>();
        private static readonly ConcurrentQueue<string> UiLines = new ConcurrentQueue<string>();
        private static Thread _thread;
        private static volatile bool _stop;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();

        private static Session _session;
        private static UdpTransport _udpHost;     // LAN/direct host transport (answers discovery)
        private static SteamTransport _steamTransport;
        private static readonly SteamLobby Lobby = new SteamLobby();
        private static UdpTransport _scanner;
        private static long _scanEndsMs;
        private static uint _scanNonce;
        private static readonly List<LanHostInfo> ScanResults = new List<LanHostInfo>();
        private static readonly HashSet<IPEndPoint> ScanSeen = new HashSet<IPEndPoint>();
        private static readonly HashSet<string> ScanSessions = new HashSet<string>(); // host tag, port and names of what is listed
        private static uint _hostTag;
        /// <summary>Sessions one LAN scan lists at most; further replies are dropped, so the list stays small.</summary>
        internal const int MaxScanResults = 64;
        private static long _nextSteamInitMs;
        private static long _nextMemberPollMs;
        private static long _nextStateMs;
        private static long _nextViewMs;
        private static readonly HashSet<ulong> KnownLobbyMembers = new HashSet<ulong>();
        private static SteamApi.Callback _joinRequestedCallback;
        private static SteamApi.Callback _sessionRequestCallback;
        private static ulong _pendingConnectLobby;

        public static LocalPlayerInfo Local = new LocalPlayerInfo();
        public static int LanPort = UdpTransport.DefaultPort;
        public static int MaxPlayers = Session.MaxSlots;
        public static bool SteamEnabled = true;
        public static bool SteamCallbacksEnabled = true;

        public static volatile NetView View = new NetView();
        public static volatile List<LanHostInfo> LanHosts = new List<LanHostInfo>();
        public static volatile List<LobbyInfo> SteamLobbies = new List<LobbyInfo>();

        /// <summary>Set by the game thread every frame; read here to publish our presence/state.</summary>
        public static volatile GameSnapshot LatestGame;

        // Network-library buffer exchange (game thread <-> network thread).
        /// <summary>
        /// 2/3: raw 0x400-byte buffers (protocol 1); 4/5: <see cref="SlotCodec"/>-packed (protocol 2+); 6: the effects of
        /// the player's moves (<see cref="EffectWire"/>).
        /// </summary>
        public const byte PayloadPresence = 1, PayloadSlotA = 2, PayloadSlotB = 3, PayloadSlotAPacked = 4, PayloadSlotBPacked = 5, PayloadEffects = 6;
        /// <summary>
        /// [Network] SendRate: how many times a second the game's own buffers go out, at most once per game frame. The
        /// PSP sent one per frame, and the game's movement smoothing is made for that.
        /// </summary>
        public static int SlotRateHz = 60;
        public const int MinSlotRateHz = 15, MaxSlotRateHz = 60;
        private const int SlotPaceSlackMs = 3; // frames are not exactly 1/60 s apart; without it every other one would wait
        private const long RemoteSlotsFreshMs = 5000;
        private static readonly object SlotLock = new object();
        private static byte[] _pendingLocalA, _pendingLocalB, _pendingEffects;
        private static long _nextSlotSendMs;
        private static readonly Dictionary<int, RemoteSlots> Remote = new Dictionary<int, RemoteSlots>();

        /// <summary>
        /// Game thread: hands over this frame's local buffers A[0]/B[0] for sending, which starts right away. Buffers
        /// that did not go out yet are replaced; their revive presses, each in one frame only, move into the new one.
        /// <paramref name="effects"/>, if there are any to tell about, go along with them.
        /// </summary>
        public static void PublishLocalSlots(byte[] a, byte[] b, EffectWire.Message effects = null)
        {
            byte[] packed = effects == null ? null : EffectWire.Write(effects);
            lock (SlotLock)
            {
                PlayerSync.CarryPresses(_pendingLocalA, a);
                _pendingLocalA = a;
                _pendingLocalB = b;
                _pendingEffects = packed ?? _pendingEffects; // the last words must go out, too
            }
            SlotsReady.Set();
        }

        /// <summary>How long what a player's game told about their effects holds without anything new.</summary>
        public const long EffectsFreshMs = 500;

        /// <summary>Game thread: what a player's game told last about the effects of their moves, null for nothing or nothing lately.</summary>
        public static EffectWire.Message EffectsOf(int sessionSlot)
        {
            lock (SlotLock)
            {
                RemoteSlots r;
                if (!Remote.TryGetValue(sessionSlot, out r) || r.Effects == null) return null;
                return Clock.ElapsedMilliseconds - r.EffectsMs <= EffectsFreshMs ? r.Effects : null;
            }
        }

        /// <summary>
        /// Game thread: the revive presses a player sent since the last call. Several packets can arrive within one of
        /// our frames, and the buffer only holds the last one.
        /// </summary>
        public static int TakePresses(int sessionSlot)
        {
            lock (SlotLock)
            {
                RemoteSlots r;
                if (!Remote.TryGetValue(sessionSlot, out r)) return 0;
                int n = r.Presses;
                r.Presses = 0;
                return n;
            }
        }

        /// <summary>
        /// Game thread: latest buffers per remote session slot (entries older than 5 s are left out, measured on a
        /// monotonic clock so a change of the system time doesn't age them). For the lobby
        /// (<paramref name="inLobby"/>) only players who still send that they are there: one who went into the arena goes
        /// on sending match buffers, and their last lobby buffer would keep them standing around.
        /// </summary>
        public static Dictionary<int, RemoteSlots> SnapshotRemoteSlots(bool inLobby = false)
        {
            var result = new Dictionary<int, RemoteSlots>();
            long cutoff = Clock.ElapsedMilliseconds - RemoteSlotsFreshMs;
            lock (SlotLock)
            {
                foreach (KeyValuePair<int, RemoteSlots> kv in Remote)
                {
                    if ((inLobby ? kv.Value.LastPresenceMs : kv.Value.LastMs) >= cutoff) result[kv.Key] = kv.Value;
                }
            }
            return result;
        }

        private static void OnStateReceived(byte slot, byte[] payload)
        {
            if (payload.Length > 0 && payload[0] == PayloadEffects)
            {
                TakeEffects(slot, payload);
                return;
            }
            byte[] data;
            if (!TryDecodeSlot(payload, out data)) return;
            bool isA = payload[0] == PayloadSlotA || payload[0] == PayloadSlotAPacked;
            lock (SlotLock)
            {
                RemoteSlots r;
                if (!Remote.TryGetValue(slot, out r)) { r = new RemoteSlots(); Remote[slot] = r; }
                if (isA) { r.A = data; r.ACount++; r.Presses = Math.Min(255, r.Presses + PlayerSync.Presses(data)); }
                r.LastMs = Clock.ElapsedMilliseconds;
                if (!isA) { r.B = data; r.LastPresenceMs = r.LastMs; }
            }
        }

        private static void TakeEffects(byte slot, byte[] payload)
        {
            EffectWire.Message m;
            if (!EffectWire.TryRead(payload, 1, out m)) return;
            lock (SlotLock)
            {
                RemoteSlots r;
                if (!Remote.TryGetValue(slot, out r)) return; // their player comes first
                long now = Clock.ElapsedMilliseconds;
                // An older message that arrives late is dropped. After a pause anything goes: their game may have restarted.
                if (r.Effects != null && now - r.EffectsMs <= EffectsFreshMs && !EffectWire.IsNewer(m.Sequence, r.Effects.Sequence)) return;
                r.Effects = m;
                r.EffectsMs = now;
            }
        }

        /// <summary>Decodes a buffer payload (raw or packed); false for anything else or anything malformed.</summary>
        public static bool TryDecodeSlot(byte[] payload, out byte[] data)
        {
            data = null;
            if (payload == null || payload.Length < 1) return false;
            switch (payload[0])
            {
                case PayloadSlotA:
                case PayloadSlotB:
                    if (payload.Length < 1 + SlotCodec.BufferBytes) return false;
                    data = new byte[SlotCodec.BufferBytes];
                    Buffer.BlockCopy(payload, 1, data, 0, SlotCodec.BufferBytes);
                    return true;
                case PayloadSlotAPacked:
                case PayloadSlotBPacked:
                    return SlotCodec.TryDecode(payload, 1, payload.Length - 1, out data);
                default:
                    return false;
            }
        }

        private static void SendLocalSlots(long now)
        {
            if (_session == null || _session.State != SessionState.Joined || now < _nextSlotSendMs) return;
            byte[] a, b, effects;
            lock (SlotLock)
            {
                a = _pendingLocalA; b = _pendingLocalB; effects = _pendingEffects;
                _pendingLocalA = null; _pendingLocalB = null; _pendingEffects = null;
            }
            if (a == null && b == null) return;
            _nextSlotSendMs = now + 1000 / SlotRateHz - SlotPaceSlackMs;
            if (a != null) _session.BroadcastState(Tag(PayloadSlotAPacked, SlotCodec.Encode(a)));
            if (b != null) _session.BroadcastState(Tag(PayloadSlotBPacked, SlotCodec.Encode(b)));
            if (effects != null) _session.BroadcastState(Tag(PayloadEffects, effects));
        }

        private static byte[] Tag(byte type, byte[] data)
        {
            var p = new byte[data.Length + 1];
            p[0] = type;
            Buffer.BlockCopy(data, 0, p, 1, data.Length);
            return p;
        }

        public static bool TryDequeueUiLine(out string line) { return UiLines.TryDequeue(out line); }

        private const int RecentLimit = 20;
        private static readonly List<string> Recent = new List<string>();
        private static int _recentVersion;

        /// <summary>
        /// Any thread: the last chat and event lines (without times), oldest first, for the in-game Mirage Link. The
        /// window's own queue is drained by the window, so this keeps a copy. <paramref name="version"/> changes with
        /// every new line.
        /// </summary>
        public static string[] RecentLines(out int version)
        {
            lock (Recent)
            {
                version = _recentVersion;
                return Recent.ToArray();
            }
        }

        /// <summary>Reliable game events from other players (network thread): session slot, payload.</summary>
        public static event Action<byte, byte[]> GameEventReceived;

        /// <summary>Any thread: sends a reliable game event to one session slot or to everyone (<see cref="Session.ToAll"/>).</summary>
        public static void SendEvent(byte toSlot, byte[] payload)
        {
            Enqueue(() =>
            {
                Session s = _session;
                if (s != null && s.State == SessionState.Joined) s.SendEvent(toSlot, payload);
            });
        }

        private static void OnEventReceived(byte slot, byte[] payload)
        {
            var h = GameEventReceived;
            if (h == null) return;
            try { h(slot, payload); }
            catch (Exception ex) { Log.Error("Game event handler failed", ex); }
        }

        public static void Start()
        {
            if (_thread != null) return;
            _pendingConnectLobby = ParseConnectLobbyArgument();
            _thread = new Thread(Run) { IsBackground = true, Name = "MirageNet.Network" };
            _thread.Start();
            new Thread(SendLoop) { IsBackground = true, Name = "MirageNet.Send" }.Start();
        }

        // The network thread waits for incoming data (or a moment) between steps, and Windows may stretch that wait to
        // 16 ms: a frame's buffers would go out a frame late, unevenly. This thread sends them as soon as the game hands
        // them over. StepLock keeps the two apart: the session and its transport are only ever used by one of them.
        private static readonly object StepLock = new object();
        private static readonly AutoResetEvent SlotsReady = new AutoResetEvent(false);

        private static void SendLoop()
        {
            while (!_stop)
            {
                SlotsReady.WaitOne(500);
                if (_stop) return;
                try
                {
                    lock (StepLock) SendLocalSlots(Clock.ElapsedMilliseconds);
                }
                catch (Exception ex)
                {
                    Log.Error("Sending the game's buffers failed", ex);
                    Thread.Sleep(50);
                }
            }
        }

        public static void Stop()
        {
            Enqueue(() => LeaveSession("game closing"));
            _stop = true;
            if (_thread != null) _thread.Join(1500);
        }

        public static void Enqueue(Action command)
        {
            Commands.Enqueue(command);
        }

        // ------------------------------------------------------------------ commands (network thread)

        /// <summary>
        /// LAN and direct IP are encrypted with BouncyCastle; without the pinned file they are refused (Steam play, which
        /// Steam encrypts, still works). Returns false after telling the player.
        /// </summary>
        private static bool EncryptionAvailable()
        {
            string problem = Dependencies.CheckBouncyCastle();
            if (problem == null) return true;
            Ui("LAN and direct-IP play are off: " + problem + ". They need the encryption library; Steam play still works. " +
               "Reinstall this MirageNet release to restore BouncyCastle.Cryptography.dll.");
            return false;
        }

        public static void HostLan(string sessionName)
        {
            LeaveSession("starting a new session");
            if (!EncryptionAvailable()) return;
            try
            {
                _udpHost = new UdpTransport(LanPort) { AcceptIncoming = true };
            }
            catch (SocketException ex)
            {
                Ui("Could not open UDP port " + LanPort + ": " + ex.Message + " (is another copy hosting?)");
                return;
            }
            _udpHost.UnconnectedReceived += OnHostUnconnected;
            _hostTag = BitConverter.ToUInt32(UdpCrypto.RandomBytes(4), 0) | 1; // never 0
            StartSession(Session.CreateHost(_udpHost, Local, sessionName, MaxPlayers));
            string hint = " on UDP port " + LanPort + ". LAN players can find it with Scan; " +
                          "internet players need this port forwarded, or use Steam hosting instead.";
            Ui("Hosting \"" + sessionName + "\"" + hint, "Hosting" + hint);
        }

        /// <summary>True for a UDP port a host can be reached on: 1 to 65535.</summary>
        public static bool IsValidPort(int port)
        {
            return port >= 1 && port <= 65535;
        }

        public static void JoinUdp(string host, int port)
        {
            // Checked before anything changes: a bad port is refused with a message, and no session starts.
            if (!IsValidPort(port)) { Ui("Invalid port " + port + ": use a port from 1 to 65535"); return; }
            LeaveSession("joining another session");
            if (!EncryptionAvailable()) return;
            IPAddress address;
            if (!IPAddress.TryParse(host, out address))
            {
                try
                {
                    address = Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                }
                catch (Exception ex)
                {
                    Ui("Could not resolve \"" + host + "\": " + ex.Message);
                    return;
                }
                if (address == null) { Ui("No IPv4 address for \"" + host + "\""); return; }
            }
            var remote = new IPEndPoint(address, port);
            var transport = new UdpTransport(0);
            Session s = Session.CreateGuest(transport, Local, -1);
            StartSession(s);
            s.SetHostConnection(transport.Connect(remote));
            Ui("Connecting to " + address + ":" + port + " ...");
        }

        public static void ScanLan()
        {
            if (_scanner != null) return;
            try
            {
                _scanner = new UdpTransport(0);
            }
            catch (SocketException ex)
            {
                Ui("LAN scan failed: " + ex.Message);
                return;
            }
            _scanNonce = BitConverter.ToUInt32(UdpCrypto.RandomBytes(4), 0); // matches replies to this scan; not guessable
            ScanResults.Clear();
            ScanSeen.Clear();
            ScanSessions.Clear();
            _scanner.UnconnectedReceived += OnScanReply;
            byte[] query = LanDiscovery.Query(_scanNonce);
            foreach (IPAddress target in BroadcastTargets())
            {
                for (int i = 0; i < 2; i++) _scanner.SendUnconnected(new IPEndPoint(target, LanPort), query, 0, query.Length);
            }
            _scanEndsMs = Clock.ElapsedMilliseconds + 1500;
            Ui("Scanning the local network...");
        }

        public static void HostSteam(string sessionName, bool publicLobby)
        {
            if (!SteamApi.IsReady) { Ui("Steam is not available yet (is Steam running and the game started through Steam?)"); return; }
            LeaveSession("starting a new session");
            Lobby.BeginCreate(publicLobby, MaxPlayers, sessionName, "Lobby");
            _pendingHostName = sessionName;
            Ui("Creating a " + (publicLobby ? "public" : "friends-only") + " Steam lobby...");
        }

        private static string _pendingHostName = "Mirage Arena";

        public static void RefreshSteamLobbies()
        {
            if (!SteamApi.IsReady) { Ui("Steam is not available yet"); return; }
            Lobby.BeginList();
        }

        public static void JoinSteam(ulong lobby)
        {
            if (!SteamApi.IsReady) { Ui("Steam is not available yet"); return; }
            LeaveSession("joining another session");
            Lobby.BeginJoin(lobby);
            Ui("Joining Steam lobby " + lobby + " ...", "Joining a Steam lobby ...");
        }

        public static void InviteSteamFriends()
        {
            if (!SteamApi.IsReady || Lobby.LobbyId == 0) { Ui("Host a Steam lobby first, then invite friends."); return; }
            SteamApi.OpenInviteDialog(Lobby.LobbyId);
            Ui("Opened the Steam invite dialog (needs the Steam overlay to be enabled).");
        }

        public static void LeaveSession(string reason)
        {
            if (_session != null)
            {
                _session.Leave(reason);
                _session = null;
            }
            if (_udpHost != null)
            {
                _udpHost.UnconnectedReceived -= OnHostUnconnected;
                _udpHost.Dispose();
                _udpHost = null;
            }
            if (_steamTransport != null)
            {
                _steamTransport.Dispose();
                _steamTransport = null;
            }
            if (SteamApi.IsReady) Lobby.Leave();
            KnownLobbyMembers.Clear();
            if (SteamApi.IsReady) SteamApi.SetRichPresence("status", "");
        }

        public static void SendChat(string text)
        {
            if (_session != null) _session.SendChat(text);
        }

        public static void UpdateSelf(byte character, bool ready)
        {
            Local.Character = character;
            if (_session != null) _session.UpdateSelf(character, ready);
        }

        private static volatile byte _playsAs;

        /// <summary>The game has said which character this player plays: it counts, whatever was chosen in Mirage Link.</summary>
        public static bool CharacterKnown { get { return _playsAs != 0; } }

        /// <summary>
        /// Game thread, every frame with a player: the character they play (1 Terra, 2 Ventus, 3 Aqua). The player list
        /// shows it from then on; before, everyone was there as the one last chosen in Mirage Link (tenth test).
        /// </summary>
        public static void PlaysAs(byte character)
        {
            if (character < 1 || character > 3 || character == _playsAs) return;
            _playsAs = character;
            Enqueue(() =>
            {
                Local.Character = character;
                if (_session != null) _session.UpdateCharacter(character);
            });
        }

        // ------------------------------------------------------------------ thread

        private static void Run()
        {
            Log.Info("Network thread started");
            while (!_stop)
            {
                try
                {
                    Step();
                }
                catch (Exception ex)
                {
                    Log.Error("Network step failed", ex);
                    Thread.Sleep(50);
                }
                UdpTransport waitOn = _udpHost ?? (_session != null ? _session.Transport as UdpTransport : null) ?? _scanner;
                if (waitOn != null) waitOn.WaitForData(2000);
                else Thread.Sleep(2);
            }
            try { Step(); } catch { }
            Log.Info("Network thread stopped");
        }

        private static void Step()
        {
            lock (StepLock) StepLocked();
        }

        private static void StepLocked()
        {
            Action command;
            while (Commands.TryDequeue(out command))
            {
                try { command(); }
                catch (Exception ex) { Log.Error("Network command failed", ex); Ui("Error: " + ex.Message); }
            }

            long now = Clock.ElapsedMilliseconds;
            PollSteam(now);

            if (_session != null)
            {
                _session.Poll();
                if (_session != null && _session.State == SessionState.Closed)
                {
                    Ui("Session ended: " + _session.CloseReason);
                    _session = null;
                    LeaveSession("session closed");
                }
            }

            if (_scanner != null)
            {
                _scanner.Poll();
                if (now >= _scanEndsMs)
                {
                    _scanner.UnconnectedReceived -= OnScanReply;
                    _scanner.Dispose();
                    _scanner = null;
                    LanHosts = new List<LanHostInfo>(ScanResults);
                    Ui("LAN scan finished: " + ScanResults.Count + " session(s) found" +
                       (ScanResults.Count >= MaxScanResults ? " (the list is full; the first " + MaxScanResults + " are shown)." : "."));
                }
            }

            if (_session != null && _session.State == SessionState.Joined && now >= _nextStateMs)
            {
                _nextStateMs = now + 1000 / StateRateHz;
                GameSnapshot game = LatestGame;
                if (game != null) _session.BroadcastState(PresenceCodec.Encode(game));
            }
            SendLocalSlots(now);

            if (now >= _nextViewMs)
            {
                _nextViewMs = now + 100;
                PublishView();
            }
        }

        private static void PollSteam(long now)
        {
            if (!SteamEnabled) return;
            if (!SteamApi.IsReady)
            {
                // Steam is initialized by the game during startup; wait for the first frame before probing it.
                if (FrameHook.FrameCount == 0 && Mod.InGame) return;
                if (now < _nextSteamInitMs) return;
                _nextSteamInitMs = now + 2000;
                if (!SteamApi.TryInit()) return;
                if (Mod.Settings != null && Mod.Settings.GetString("General.PlayerName", "").Length == 0)
                {
                    string persona = SteamApi.PersonaName();
                    if (persona.Length > 0) Local.Name = persona;
                }
                HookLobbyEvents();
                RegisterSteamCallbacks();
                if (_pendingConnectLobby != 0)
                {
                    Ui("Joining the Steam lobby from your invite...");
                    JoinSteam(_pendingConnectLobby);
                    _pendingConnectLobby = 0;
                }
            }
            Lobby.Poll();

            if (_steamTransport != null && Lobby.IsOwner && now >= _nextMemberPollMs)
            {
                _nextMemberPollMs = now + 1000;
                foreach (ulong member in NewLobbyMembers(KnownLobbyMembers, Lobby.Members(), SteamApi.LocalSteamId))
                {
                    SteamApi.AcceptSession(member);
                    _steamTransport.Probe(member);
                }
            }
        }

        /// <summary>
        /// The host's member poll: forgets members who are no longer in the lobby, so one who leaves and comes back is
        /// accepted and probed again (their session was closed when their peer was removed), and returns the members not
        /// seen before (never self).
        /// </summary>
        internal static List<ulong> NewLobbyMembers(HashSet<ulong> known, IEnumerable<ulong> members, ulong self)
        {
            var present = new HashSet<ulong>(members);
            known.IntersectWith(present);
            var fresh = new List<ulong>();
            foreach (ulong member in members)
            {
                if (member != self && known.Add(member)) fresh.Add(member);
            }
            return fresh;
        }

        private static bool _lobbyEventsHooked;

        private static void HookLobbyEvents()
        {
            if (_lobbyEventsHooked) return;
            _lobbyEventsHooked = true;
            Lobby.Failed += why => Ui("Steam: " + why);
            Lobby.ListReady += list =>
            {
                foreach (LobbyInfo l in list)
                {
                    if (l.Id == Lobby.LobbyId) continue; // our own lobby
                    l.Name = Shown(l.Name);
                    l.HostName = Shown(l.HostName);
                    l.Mode = Shown(l.Mode);
                }
                SteamLobbies = list;
                Ui("Steam: found " + list.Count + " public lobby(ies).");
            };
            Lobby.Created += lobby =>
            {
                _steamTransport = new SteamTransport();
                _steamTransport.AcceptFrom = id => Lobby.Members().Contains(id);
                StartSession(Session.CreateHost(_steamTransport, Local, _pendingHostName, MaxPlayers));
                SteamApi.SetRichPresence("status", "Hosting a Mirage Arena session");
                Ui("Steam lobby ready. Use \"Invite\" to invite friends, or they can join from the lobby list / your Steam profile.");
            };
            Lobby.Entered += (lobby, owner) =>
            {
                _steamTransport = new SteamTransport();
                Session s = Session.CreateGuest(_steamTransport, Local, -1);
                StartSession(s);
                _steamTransport.AddPeer(owner);
                SteamApi.SetRichPresence("status", "In a Mirage Arena session");
                Ui("Entered the lobby; contacting host " + Shown(SteamApi.FriendName(owner)) + " ...", "Entered the lobby; contacting the host ...");
            };
        }

        private static void RegisterSteamCallbacks()
        {
            if (!SteamCallbacksEnabled || _joinRequestedCallback != null) return;
            try
            {
                // GameLobbyJoinRequested_t: { CSteamID lobby; CSteamID friend; } (accepting an invite while in game)
                _joinRequestedCallback = new SteamApi.Callback(SteamApi.CallbackGameLobbyJoinRequested, 16, p =>
                {
                    ulong lobby = (ulong)System.Runtime.InteropServices.Marshal.ReadInt64(p, 0);
                    Enqueue(() => JoinSteam(lobby));
                });
                // SteamNetworkingMessagesSessionRequest_t: { SteamNetworkingIdentity remote; }
                _sessionRequestCallback = new SteamApi.Callback(SteamApi.CallbackSessionRequest, 136, p =>
                {
                    int type = System.Runtime.InteropServices.Marshal.ReadInt32(p, 0);
                    ulong remote = (ulong)System.Runtime.InteropServices.Marshal.ReadInt64(p, 8);
                    if (type != 16) return;
                    Enqueue(() =>
                    {
                        if (Lobby.LobbyId != 0 && Lobby.Members().Contains(remote)) SteamApi.AcceptSession(remote);
                    });
                });
                Log.Info("Steam callbacks registered (lobby invites, session requests)");
            }
            catch (Exception ex)
            {
                Log.Warn("Steam callbacks unavailable: " + ex.Message);
            }
        }

        private static void StartSession(Session s)
        {
            _session = s;
            lock (SlotLock) Remote.Clear();
            s.StateReceived += OnStateReceived;
            s.EventReceived += OnEventReceived;
            s.SystemMessage += Show; // the session logs its own name-free version
            s.ChatReceived += (slot, name, text) => Show(name + ": " + text); // chat is never logged
            s.ModeChanged += (mode, p) => Ui("Host selected mode " + mode + " " + (s.Role == SessionRole.Host ? p : Shown(p)));
            s.Closed += reason => { };
        }

        // ------------------------------------------------------------------ LAN discovery

        private static void OnHostUnconnected(IPEndPoint from, byte[] data, int offset, int count)
        {
            uint nonce;
            if (_session == null || _session.Role != SessionRole.Host || !LanDiscovery.TryReadQuery(data, offset, count, out nonce)) return;
            byte[] reply = LanDiscovery.Reply(nonce, _session.SessionName, Local.Name, _session.PlayerCount, _session.MaxPlayers,
                "Lobby", _udpHost.LocalPort, Local.BuildId, _hostTag);
            _udpHost.SendUnconnected(from, reply, 0, reply.Length);
        }

        /// <summary>
        /// One reply to the running scan: listed once per endpoint and once per session (sets, so each reply costs one or two lookups), and only
        /// while the list has room (MaxScanResults); names are filtered only for replies that are kept.
        /// </summary>
        private static void OnScanReply(IPEndPoint from, byte[] data, int offset, int count)
        {
            if (ScanResults.Count >= MaxScanResults) return;
            LanHostInfo info = LanDiscovery.ReadReply(from, data, offset, count, _scanNonce);
            if (info == null || !ScanSeen.Add(info.EndPoint)) return;
            // The same session through another address of its PC: the first answer is the one that got here fastest.
            if (info.HostTag != 0 && !ScanSessions.Add(info.HostTag + "|" + info.EndPoint.Port + "|" + info.Name + "|" + info.HostName)) return;
            // Names other players typed go through the word filter; the build id and the join reason are left alone.
            info.Name = Shown(info.Name);
            info.HostName = Shown(info.HostName);
            info.Mode = Shown(info.Mode);
            ScanResults.Add(info);
        }

        private static IEnumerable<IPAddress> BroadcastTargets()
        {
            var targets = new List<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (UnicastIPAddressInformation ua in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                        byte[] ip = ua.Address.GetAddressBytes();
                        byte[] mask = ua.IPv4Mask.GetAddressBytes();
                        var b = new byte[4];
                        for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                        var addr = new IPAddress(b);
                        if (!targets.Contains(addr)) targets.Add(addr);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Could not enumerate network interfaces: " + ex.Message);
            }
            return targets;
        }

        // ------------------------------------------------------------------ view

        private static void PublishView()
        {
            var v = new NetView
            {
                SteamReady = SteamApi.IsReady,
                SteamLobby = SteamApi.IsReady ? Lobby.LobbyId : 0,
                Scanning = _scanner != null,
                SteamBusy = Lobby.Busy,
            };
            Session s = _session;
            if (s != null)
            {
                v.InSession = true;
                v.IsHost = s.Role == SessionRole.Host;
                v.Joined = s.State == SessionState.Joined;
                v.SessionName = s.SessionName;
                v.TransportName = s.Transport.Name;
                v.MaxPlayers = s.MaxPlayers;
                v.LocalSlot = s.LocalSlot;
                var members = new List<Member>();
                foreach (Member m in s.Members) if (m != null) members.Add(m.Clone());
                v.Members = members.ToArray();
                v.Security = s.SecurityText;
                v.Status = FormatStatus(v.Joined, v.IsHost, v.TransportName, v.SessionName, members.Count, v.MaxPlayers, v.Security);
            }
            View = v;
        }

        /// <summary>
        /// The session line of the Mirage Link window. Over LAN and direct IP it ends with how the session is protected:
        /// "encrypted, password-verified", or "encrypted, not verified (no password)" when anyone on the path could
        /// sit in the middle.
        /// </summary>
        internal static string FormatStatus(bool joined, bool isHost, string transport, string sessionName, int count, int max, string security)
        {
            string line = joined
                ? (isHost ? "Hosting" : "Connected") + " via " + transport + " \u2014 " + sessionName + " (" + count + "/" + max + ")"
                : "Connecting via " + transport + "...";
            if (!string.IsNullOrEmpty(security)) line += " \u2014 " + security;
            return line;
        }

        /// <summary>
        /// Text from other players (lobby and session names, host names) as this player sees it: through the word
        /// filter unless [General] FilterText=false. Text equal to our own name or hosted session name is ours (our
        /// own session in a LAN scan) and is never changed. Names and chat inside a session are filtered by Session.
        /// </summary>
        private static string Shown(string text)
        {
            if (!Local.FilterText || text == Local.Name) return text;
            if (_session != null && _session.Role == SessionRole.Host && text == _session.SessionName) return text;
            return WordFilter.Clean(text);
        }

        private static void Ui(string line) { Ui(line, line); }

        /// <summary>For lines with names or ids: players share logs publicly, so only <paramref name="logLine"/> is logged.</summary>
        private static void Ui(string line, string logLine)
        {
            Log.Info("UI: " + logLine);
            Show(line);
        }

        private static void Show(string line)
        {
            lock (Recent)
            {
                Recent.Add(line);
                if (Recent.Count > RecentLimit) Recent.RemoveAt(0);
                _recentVersion++;
            }
            UiLines.Enqueue(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
            while (UiLines.Count > 500)
            {
                string dropped;
                UiLines.TryDequeue(out dropped);
            }
        }

        private static ulong ParseConnectLobbyArgument()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                ulong id;
                if (args[i] == "+connect_lobby" && ulong.TryParse(args[i + 1], out id)) return id;
            }
            return 0;
        }
    }

    /// <summary>Phase-1 game state shared between players: where each player is (world, room, position).</summary>
    public static class PresenceCodec
    {
        public const byte Version = 1;

        public static byte[] Encode(GameSnapshot g)
        {
            var w = new WireWriter(32);
            byte flags = (byte)((g.HasLocalPlayer ? 1 : 0) | (g.NetGameActive ? 2 : 0));
            PlayerSample p = g.LocalPlayer;
            w.U8(Version).U8(g.World).U8(g.Room).U8((byte)p.Character).U8(flags)
             .F32(p.X).F32(p.Y).F32(p.Z).F32(p.RotY);
            return w.ToArray();
        }

        public static string Describe(byte[] blob)
        {
            if (blob == null || blob.Length < 5) return "";
            try
            {
                var r = new WireReader(blob, 0, blob.Length);
                if (r.U8() != Version) return "?";
                byte world = r.U8(), room = r.U8(), character = r.U8(), flags = r.U8();
                if ((flags & 1) == 0) return WorldNames.Describe(world, room) + " (menu / no player)";
                float x = r.F32(), y = r.F32(), z = r.F32();
                return string.Format("{0} as {1} at ({2:0}, {3:0}, {4:0}){5}", WorldNames.Describe(world, room),
                    (Character)character, x, y, z, (flags & 2) != 0 ? " [arena]" : "");
            }
            catch (WireException)
            {
                return "?";
            }
        }
    }
}
