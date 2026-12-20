using System;
using System.Collections.Generic;
using System.Diagnostics;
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
            return _byHandle.TryGetValue(connection, out p) ? "steam " + p.SteamId : "steam ?";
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

        public override string ToString()
        {
            return Name + " (" + HostName + ") " + Members + "/" + MaxMembers + "  " + Mode;
        }
    }

    /// <summary>Steam lobby lifecycle driven by polled call results (no callbacks required).</summary>
    public sealed class SteamLobby
    {
        public const string KeyMarker = "mn";
        public const string KeyProto = "mn_proto";
        public const string KeyBuild = "mn_build";
        public const string KeyName = "mn_name";
        public const string KeyHost = "mn_host";
        public const string KeyMode = "mn_mode";

        private enum Pending { None, Create, List, Join }

        private Pending _pending;
        private ulong _call;
        private string _createName;
        private string _createMode;

        public ulong LobbyId { get; private set; }
        public bool IsOwner { get; private set; }

        public event Action<ulong> Created;
        public event Action<ulong, ulong> Entered;          // lobby, owner
        public event Action<List<LobbyInfo>> ListReady;
        public event Action<string> Failed;

        public bool Busy { get { return _pending != Pending.None; } }

        public void BeginCreate(bool publicLobby, int maxMembers, string name, string mode)
        {
            Leave();
            _createName = name;
            _createMode = mode;
            _call = SteamApi.CreateLobby(publicLobby ? SteamApi.LobbyTypePublic : SteamApi.LobbyTypeFriendsOnly, maxMembers);
            _pending = _call == 0 ? Pending.None : Pending.Create;
            if (_call == 0) Fail("Steam refused to create a lobby");
        }

        public void BeginList()
        {
            _call = SteamApi.RequestLobbyList(KeyProto, Session.ProtocolVersion.ToString());
            _pending = _call == 0 ? Pending.None : Pending.List;
            if (_call == 0) Fail("Steam refused the lobby search");
        }

        public void BeginJoin(ulong lobby)
        {
            Leave();
            _call = SteamApi.JoinLobby(lobby);
            _pending = _call == 0 ? Pending.None : Pending.Join;
            if (_call == 0) Fail("Steam refused to join the lobby");
        }

        public void SetMode(string mode)
        {
            if (LobbyId != 0 && IsOwner) SteamApi.SetLobbyData(LobbyId, KeyMode, mode);
        }

        public List<ulong> Members()
        {
            return LobbyId == 0 ? new List<ulong>() : SteamApi.LobbyMembers(LobbyId);
        }

        public void Leave()
        {
            if (LobbyId != 0)
            {
                try { SteamApi.LeaveLobby(LobbyId); } catch { }
                Log.Info("Left Steam lobby " + LobbyId);
            }
            LobbyId = 0;
            IsOwner = false;
        }

        public void Poll()
        {
            if (_pending == Pending.None) return;
            switch (_pending)
            {
                case Pending.Create:
                {
                    byte[] r = SteamApi.PollCall(_call, SteamApi.CallbackLobbyCreated, 16);
                    if (r == null) return;
                    _pending = Pending.None;
                    if (r.Length == 0 || BitConverter.ToInt32(r, 0) != 1) { Fail("lobby creation failed (Steam result " + (r.Length == 0 ? "?" : BitConverter.ToInt32(r, 0).ToString()) + ")"); return; }
                    LobbyId = BitConverter.ToUInt64(r, 8);
                    IsOwner = true;
                    SteamApi.SetLobbyData(LobbyId, KeyMarker, "1");
                    SteamApi.SetLobbyData(LobbyId, KeyProto, Session.ProtocolVersion.ToString());
                    SteamApi.SetLobbyData(LobbyId, KeyBuild, GameBuild.Fingerprint.ToString("X8"));
                    SteamApi.SetLobbyData(LobbyId, KeyName, _createName ?? "Mirage Arena");
                    SteamApi.SetLobbyData(LobbyId, KeyHost, SteamApi.PersonaName());
                    SteamApi.SetLobbyData(LobbyId, KeyMode, _createMode ?? "Lobby");
                    Log.Info("Created Steam lobby " + LobbyId);
                    var h = Created;
                    if (h != null) h(LobbyId);
                    break;
                }
                case Pending.List:
                {
                    byte[] r = SteamApi.PollCall(_call, SteamApi.CallbackLobbyMatchList, 4);
                    if (r == null) return;
                    _pending = Pending.None;
                    var list = new List<LobbyInfo>();
                    int count = r.Length == 0 ? 0 : BitConverter.ToInt32(r, 0);
                    for (int i = 0; i < count; i++)
                    {
                        ulong id = SteamApi.LobbyByIndex(i);
                        if (id == 0) continue;
                        list.Add(new LobbyInfo
                        {
                            Id = id,
                            Name = SteamApi.LobbyData(id, KeyName),
                            HostName = SteamApi.LobbyData(id, KeyHost),
                            Mode = SteamApi.LobbyData(id, KeyMode),
                            Build = SteamApi.LobbyData(id, KeyBuild),
                            Members = SteamApi.LobbyMembers(id).Count,
                            MaxMembers = SteamApi.LobbyMemberLimit(id),
                        });
                    }
                    var h = ListReady;
                    if (h != null) h(list);
                    break;
                }
                case Pending.Join:
                {
                    byte[] r = SteamApi.PollCall(_call, SteamApi.CallbackLobbyEnter, 24);
                    if (r == null) return;
                    _pending = Pending.None;
                    if (r.Length == 0) { Fail("could not join the lobby"); return; }
                    ulong lobby = BitConverter.ToUInt64(r, 0);
                    uint response = BitConverter.ToUInt32(r, 16);
                    if (response != 1) { Fail("lobby refused entry (code " + response + "; full or closed?)"); return; }
                    LobbyId = lobby;
                    IsOwner = false;
                    string build = SteamApi.LobbyData(lobby, KeyBuild);
                    if (build.Length > 0 && build != GameBuild.Fingerprint.ToString("X8"))
                    {
                        Leave();
                        Fail("the host runs a different game build (" + build + ")");
                        return;
                    }
                    ulong owner = SteamApi.LobbyOwner(lobby);
                    Log.Info("Entered Steam lobby " + lobby + " owned by " + owner);
                    var h = Entered;
                    if (h != null) h(lobby, owner);
                    break;
                }
            }
        }

        private void Fail(string why)
        {
            Log.Warn("Steam lobby: " + why);
            var h = Failed;
            if (h != null) h(why);
        }
    }
}
