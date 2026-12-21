using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using MirageNet.Core;

namespace MirageNet.Net
{
    /// <summary>
    /// ITransport over ISteamNetworkingMessages: Steam handles NAT traversal, encryption and relaying through
    /// Valve's network, so internet play needs no port forwarding. Peers are identified by SteamID.
    /// There is no transport-level handshake; the session layer's HELLO/WELCOME does that job.
    /// </summary>
    public sealed class SteamTransport : ITransport
    {
        private const int ProbeChannel = 3;
        private const int PeerTimeoutMs = 20000;

        private sealed class Peer
        {
            public int Handle;
            public ulong SteamId;
            public long LastRecvMs;
        }

        private readonly Dictionary<int, Peer> _byHandle = new Dictionary<int, Peer>();
        private readonly Dictionary<ulong, Peer> _bySteamId = new Dictionary<ulong, Peer>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private int _nextHandle = 1;
        private bool _disposed;

        public string Name { get { return "Steam"; } }

        /// <summary>Host side: decides whether an unknown sender may open a connection (lobby members only).</summary>
        public Func<ulong, bool> AcceptFrom { get; set; }

        public event Action<int> Connected;
        public event Action<int, string> Disconnected;
        public event Action<int, byte, byte[], int, int> Received;

        public int AddPeer(ulong steamId)
        {
            Peer p;
            if (_bySteamId.TryGetValue(steamId, out p)) return p.Handle;
            p = new Peer { Handle = _nextHandle++, SteamId = steamId, LastRecvMs = _clock.ElapsedMilliseconds };
            _byHandle[p.Handle] = p;
            _bySteamId[steamId] = p;
            SteamApi.AcceptSession(steamId);
            var h = Connected;
            if (h != null) h(p.Handle);
            return p.Handle;
        }

        public ulong SteamIdOf(int connection)
        {
            Peer p;
            return _byHandle.TryGetValue(connection, out p) ? p.SteamId : 0;
        }

        /// <summary>Sends an empty probe; sending to a user implicitly accepts their pending session request.</summary>
        public void Probe(ulong steamId)
        {
            SteamApi.SendTo(steamId, new byte[] { 0 }, 0, 1, SteamApi.SendUnreliableNoNagle, ProbeChannel);
        }

        public void Poll()
        {
            if (_disposed) return;
            long now = _clock.ElapsedMilliseconds;
            for (int ch = 0; ch < Channels.Count; ch++)
            {
                byte channel = (byte)ch;
                for (int batch = 0; batch < 16; batch++)
                {
                    int n = SteamApi.Receive(ch, (sender, data) => OnMessage(sender, channel, data, now));
                    if (n < 64) break;
                }
            }
            SteamApi.Receive(ProbeChannel, (sender, data) =>
            {
                Peer p;
                if (_bySteamId.TryGetValue(sender, out p)) p.LastRecvMs = now;
            });

            foreach (Peer p in new List<Peer>(_byHandle.Values))
            {
                if (now - p.LastRecvMs > PeerTimeoutMs) Remove(p, "connection timed out");
            }
        }

        private void OnMessage(ulong sender, byte channel, byte[] data, long now)
        {
            if (_disposed) return; // the session may close this transport while a receive batch is being handled
            Peer p;
            if (!_bySteamId.TryGetValue(sender, out p))
            {
                Func<ulong, bool> accept = AcceptFrom;
                if (accept == null || !accept(sender)) return;
                AddPeer(sender);
                if (!_bySteamId.TryGetValue(sender, out p)) return;
            }
            p.LastRecvMs = now;
            var h = Received;
            if (h != null) h(p.Handle, channel, data, 0, data.Length);
        }

        public void Send(int connection, byte channel, Delivery delivery, byte[] data, int offset, int count)
        {
            Peer p;
            if (!_byHandle.TryGetValue(connection, out p)) return;
            int flags = delivery == Delivery.Reliable ? SteamApi.SendReliable : SteamApi.SendUnreliableNoNagle;
            SteamApi.SendTo(p.SteamId, data, offset, count, flags, channel);
        }

        public void Disconnect(int connection, string reason)
        {
            Peer p;
            if (_byHandle.TryGetValue(connection, out p)) Remove(p, reason ?? "disconnected");
        }

        public int GetRtt(int connection) { return -1; }

        public string Describe(int connection)
        {
            Peer p;
            return _byHandle.TryGetValue(connection, out p) ? "steam peer " + p.Handle : "steam ?"; // goes to logs: no SteamID
        }

        private void Remove(Peer p, string reason)
        {
            if (!_byHandle.Remove(p.Handle)) return;
            _bySteamId.Remove(p.SteamId);
            try { SteamApi.CloseSession(p.SteamId); } catch { }
            var h = Disconnected;
            if (h != null) h(p.Handle, reason);
        }

        public void Dispose()
        {
            if (_disposed) return;
            foreach (Peer p in new List<Peer>(_byHandle.Values)) Remove(p, "closed");
            _disposed = true;
        }
    }

    public sealed class LobbyInfo
    {
        public ulong Id;
        public string Name;
        public string HostName;
        public int Members;
        public int MaxMembers;
        public string Mode;
        public string Build;
        public bool Compatible;
        public string Reason = ""; // why it can't be joined ("" when it can)

        public override string ToString()
        {
            return Name + " (" + HostName + ") " + Members + "/" + MaxMembers + "  " + Mode + (Compatible ? "" : "  [can't join: " + Reason + "]");
        }
    }

    /// <summary>The Steam calls <see cref="SteamLobby"/> makes, so its call handling can be tested without Steam.</summary>
    public interface ISteamLobbyApi
    {
        ulong CreateLobby(int type, int maxMembers);
        ulong RequestLobbyList(string key, string value);
        ulong JoinLobby(ulong lobby);
        void LeaveLobby(ulong lobby);
        byte[] PollCall(ulong call, int callbackId, int size);
        bool SetLobbyData(ulong lobby, string key, string value);
        string LobbyData(ulong lobby, string key);
        ulong LobbyOwner(ulong lobby);
        ulong LobbyByIndex(int i);
        int LobbyMemberLimit(ulong lobby);
        List<ulong> LobbyMembers(ulong lobby);
        string PersonaName();
    }

    /// <summary>Steam lobby lifecycle driven by polled call results (no callbacks required).</summary>
    public sealed class SteamLobby
    {
        private sealed class SteamworksApi : ISteamLobbyApi
        {
            public ulong CreateLobby(int type, int maxMembers) { return SteamApi.CreateLobby(type, maxMembers); }
            public ulong RequestLobbyList(string key, string value) { return SteamApi.RequestLobbyList(key, value); }
            public ulong JoinLobby(ulong lobby) { return SteamApi.JoinLobby(lobby); }
            public void LeaveLobby(ulong lobby) { SteamApi.LeaveLobby(lobby); }
            public byte[] PollCall(ulong call, int callbackId, int size) { return SteamApi.PollCall(call, callbackId, size); }
            public bool SetLobbyData(ulong lobby, string key, string value) { return SteamApi.SetLobbyData(lobby, key, value); }
            public string LobbyData(ulong lobby, string key) { return SteamApi.LobbyData(lobby, key); }
            public ulong LobbyOwner(ulong lobby) { return SteamApi.LobbyOwner(lobby); }
            public ulong LobbyByIndex(int i) { return SteamApi.LobbyByIndex(i); }
            public int LobbyMemberLimit(ulong lobby) { return SteamApi.LobbyMemberLimit(lobby); }
            public List<ulong> LobbyMembers(ulong lobby) { return SteamApi.LobbyMembers(lobby); }
            public string PersonaName() { return SteamApi.PersonaName(); }
        }

        public const string KeyMarker = "mn";
        public const string KeyProto = "mn_proto";
        public const string KeyBuild = "mn_build";     // game fingerprint
        public const string KeyModBuild = "mn_mod";    // MirageNet build id (Mod.BuildId)
        public const string KeyName = "mn_name";
        public const string KeyHost = "mn_host";
        public const string KeyMode = "mn_mode";

        private enum Pending { None, Create, Join }

        private Pending _pending;   // the create or join in progress
        private ulong _call;
        private ulong _listCall;    // tracked apart, so a refresh never drops a create or join
        // Creates and joins cancelled while in progress: polled until done, then any lobby they produced is left.
        private readonly List<KeyValuePair<ulong, Pending>> _cancelled = new List<KeyValuePair<ulong, Pending>>();
        private string _createName;
        private string _createMode;
        private readonly ISteamLobbyApi _api;

        public SteamLobby() : this(new SteamworksApi()) { }

        public SteamLobby(ISteamLobbyApi api)
        {
            _api = api;
        }

        public ulong LobbyId { get; private set; }
        public bool IsOwner { get; private set; }

        public event Action<ulong> Created;
        public event Action<ulong, ulong> Entered;          // lobby, owner
        public event Action<List<LobbyInfo>> ListReady;
        public event Action<string> Failed;

        public bool Busy { get { return _pending != Pending.None || _listCall != 0; } }

        public void BeginCreate(bool publicLobby, int maxMembers, string name, string mode)
        {
            Leave();
            _createName = name;
            _createMode = mode;
            _call = _api.CreateLobby(publicLobby ? SteamApi.LobbyTypePublic : SteamApi.LobbyTypeFriendsOnly, maxMembers);
            _pending = _call == 0 ? Pending.None : Pending.Create;
            if (_call == 0) Fail("Steam refused to create a lobby");
        }

        public void BeginList()
        {
            _listCall = _api.RequestLobbyList(KeyProto, Session.ProtocolVersion.ToString());
            if (_listCall == 0) Fail("Steam refused the lobby search");
        }

        public void BeginJoin(ulong lobby)
        {
            Leave();
            _call = _api.JoinLobby(lobby);
            _pending = _call == 0 ? Pending.None : Pending.Join;
            if (_call == 0) Fail("Steam refused to join the lobby");
        }

        public void SetMode(string mode)
        {
            if (LobbyId != 0 && IsOwner) _api.SetLobbyData(LobbyId, KeyMode, mode);
        }

        public List<ulong> Members()
        {
            return LobbyId == 0 ? new List<ulong>() : _api.LobbyMembers(LobbyId);
        }

        /// <summary>Leaves the current lobby and cancels a create or join still in progress.</summary>
        public void Leave()
        {
            if (_pending != Pending.None)
            {
                _cancelled.Add(new KeyValuePair<ulong, Pending>(_call, _pending));
                _pending = Pending.None;
                Log.Info("Cancelled a pending Steam lobby request");
            }
            if (LobbyId != 0)
            {
                try { _api.LeaveLobby(LobbyId); } catch { }
                Log.Info("Left the Steam lobby");
            }
            LobbyId = 0;
            IsOwner = false;
        }

        public void Poll()
        {
            PollCancelled();
            PollList();
            if (_pending == Pending.None) return;
            switch (_pending)
            {
                case Pending.Create:
                {
                    byte[] r = _api.PollCall(_call, SteamApi.CallbackLobbyCreated, 16);
                    if (r == null) return;
                    _pending = Pending.None;
                    if (r.Length == 0 || BitConverter.ToInt32(r, 0) != 1) { Fail("lobby creation failed (Steam result " + (r.Length == 0 ? "?" : BitConverter.ToInt32(r, 0).ToString()) + ")"); return; }
                    LobbyId = BitConverter.ToUInt64(r, 8);
                    IsOwner = true;
                    _api.SetLobbyData(LobbyId, KeyMarker, "1");
                    _api.SetLobbyData(LobbyId, KeyProto, Session.ProtocolVersion.ToString());
                    _api.SetLobbyData(LobbyId, KeyBuild, GameBuild.Fingerprint.ToString("X8"));
                    _api.SetLobbyData(LobbyId, KeyModBuild, Mod.BuildId);
                    _api.SetLobbyData(LobbyId, KeyName, _createName ?? "Mirage Arena");
                    _api.SetLobbyData(LobbyId, KeyHost, _api.PersonaName());
                    _api.SetLobbyData(LobbyId, KeyMode, _createMode ?? "Lobby");
                    Log.Info("Created a Steam lobby");
                    var h = Created;
                    if (h != null) h(LobbyId);
                    break;
                }
                case Pending.Join:
                {
                    byte[] r = _api.PollCall(_call, SteamApi.CallbackLobbyEnter, 24);
                    if (r == null) return;
                    _pending = Pending.None;
                    if (r.Length == 0) { Fail("could not join the lobby"); return; }
                    ulong lobby = BitConverter.ToUInt64(r, 0);
                    uint response = BitConverter.ToUInt32(r, 16);
                    if (response != 1) { Fail("lobby refused entry (code " + response + "; full or closed?)"); return; }
                    LobbyId = lobby;
                    IsOwner = false;
                    string build = _api.LobbyData(lobby, KeyBuild);
                    if (build.Length > 0 && build != GameBuild.Fingerprint.ToString("X8"))
                    {
                        Leave();
                        Fail("the host runs a different game build (" + build + ")");
                        return;
                    }
                    ulong owner = _api.LobbyOwner(lobby);
                    Log.Info("Entered a Steam lobby");
                    var h = Entered;
                    if (h != null) h(lobby, owner);
                    break;
                }
            }
        }

        private void PollCancelled()
        {
            for (int i = _cancelled.Count - 1; i >= 0; i--)
            {
                bool create = _cancelled[i].Value == Pending.Create;
                byte[] r = create
                    ? _api.PollCall(_cancelled[i].Key, SteamApi.CallbackLobbyCreated, 16)
                    : _api.PollCall(_cancelled[i].Key, SteamApi.CallbackLobbyEnter, 24);
                if (r == null) continue;
                _cancelled.RemoveAt(i);
                ulong lobby = 0;
                if (create && r.Length >= 16 && BitConverter.ToInt32(r, 0) == 1) lobby = BitConverter.ToUInt64(r, 8);
                if (!create && r.Length >= 24 && BitConverter.ToUInt32(r, 16) == 1) lobby = BitConverter.ToUInt64(r, 0);
                if (lobby == 0) continue;
                try { _api.LeaveLobby(lobby); } catch { }
                Log.Info("Left a Steam lobby whose request was cancelled");
            }
        }

        private void PollList()
        {
            if (_listCall == 0) return;
            byte[] r = _api.PollCall(_listCall, SteamApi.CallbackLobbyMatchList, 4);
            if (r == null) return;
            _listCall = 0;
            var list = new List<LobbyInfo>();
            int count = r.Length == 0 ? 0 : BitConverter.ToInt32(r, 0);
            for (int i = 0; i < count; i++)
            {
                ulong id = _api.LobbyByIndex(i);
                if (id == 0) continue;
                var info = new LobbyInfo
                {
                    Id = id,
                    Name = _api.LobbyData(id, KeyName),
                    HostName = _api.LobbyData(id, KeyHost),
                    Mode = _api.LobbyData(id, KeyMode),
                    Build = _api.LobbyData(id, KeyBuild),
                    Members = _api.LobbyMembers(id).Count,
                    MaxMembers = _api.LobbyMemberLimit(id),
                };
                info.Reason = WhyNotJoinable(id, info.Build);
                info.Compatible = info.Reason.Length == 0;
                list.Add(info);
            }
            var h = ListReady;
            if (h != null) h(list);
        }

        /// <summary>The join check for a listed lobby; missing or unreadable values count as different.</summary>
        private string WhyNotJoinable(ulong lobby, string game)
        {
            ushort proto;
            if (!ushort.TryParse(_api.LobbyData(lobby, KeyProto), NumberStyles.None, CultureInfo.InvariantCulture, out proto)) proto = 0;
            uint fingerprint;
            if (!uint.TryParse(game, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out fingerprint)) fingerprint = ~GameBuild.Fingerprint;
            return SessionCompat.WhyNotJoinable(proto, fingerprint, _api.LobbyData(lobby, KeyModBuild));
        }

        private void Fail(string why)
        {
            Log.Warn("Steam lobby: " + why);
            var h = Failed;
            if (h != null) h(why);
        }
    }
}
