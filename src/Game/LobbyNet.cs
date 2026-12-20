using System;
using System.Collections.Generic;
using MirageNet.Core;
using MirageNet.Net;

namespace MirageNet.Game
{
    /// <summary>
    /// Phase 3, milestone 1 (EXPERIMENTAL): the Mirage Arena lobby "presence" mode of the original game.
    ///
    /// The PC lobby (NetGame::CMirageArena, state at +0x70) still contains the PSP's online flow (states 1..10, see
    /// sub_14034E5E0) and its presence loop (state 7) that spawns/updates other players from presence buffers
    /// B[1..5]. Nothing on PC starts that flow and the ad-hoc layer that used to answer it is gone. This class:
    ///   1. starts the flow (lobby +0x70 = 1) when the user asks for it,
    ///   2. answers where the ad-hoc layer used to: "group joined" (conn state 5) and "presence socket up" (flag 0x400),
    ///   3. ships the local buffers A[0]/B[0] through the MirageNet session and writes remote ones into slots 1..5,
    ///   4. optionally mirrors the local player into slot 5 ("ghost test") to exercise the game's side with one copy.
    /// Everything runs on the game's frame thread and only while the user has enabled it in Mirage Link.
    /// </summary>
    public static unsafe class LobbyNet
    {
        private const short LobbyStateOffset = 0x70;
        private const int WorldMirageArena = 15;
        private const int GhostSlot = 5;

        /// <summary>Set from the UI: take the Mirage Arena lobby online.</summary>
        public static volatile bool WantOnline;
        /// <summary>Set from the UI: mirror myself into slot 5 to test the game's remote-player path.</summary>
        public static volatile bool GhostTest;

        public static volatile string Status = "off";

        private static VtableCounters _tracker;
        private static VtableCounters.Slot _lobbyUpdate;
        private static long _lobbyVtable;
        private static string _lastLogged = "";
        private static readonly Dictionary<int, int> NetSlotOfSession = new Dictionary<int, int>();
        private static readonly bool[] SlotInUse = new bool[NetLib.MaxSlots];
        private static int _positionOffsetA = -1, _positionOffsetB = -1;
        private static long _frames;

        public static bool Installed { get; private set; }

        public static void Install()
        {
            _lobbyVtable = Native.ImageBase.ToInt64() + 0x665F18; // NetGame::CMirageArena
            _tracker = new VtableCounters();
            _tracker.Install(new[]
            {
                new VtableInfo("NetGame::CMirageArena(lobby tracker)", 0x665F18, new long[] { 0x34AF80, 0x34DE30 }),
            });
            foreach (VtableCounters.Slot s in _tracker.Slots) if (s.Index == 1) _lobbyUpdate = s;
            if (_lobbyUpdate == null) throw new InvalidOperationException("could not track the Mirage Arena lobby");
            NetLib.BindGameFunctions();
            NetLib.InstallLobbyRepairs();
            Installed = true;
        }

        private static bool _libraryStarted;

        /// <summary>Set when the lobby reported an error; the UI unticks "online" so the flow is not retried in a loop.</summary>
        public static volatile string LastError = "";

        private static void StartLibrary()
        {
            NetLib.GameStart();
            _libraryStarted = true;
            Log.Info("LobbyNet: network library started (task 40000 registered) -> " + NetLib.Describe());
        }

        private static void StopLibrary(string why)
        {
            if (!_libraryStarted) return;
            try
            {
                NetLib.GameStop();
                NetLib.GameTerm();
            }
            catch (Exception ex)
            {
                Log.Error("LobbyNet: stopping the network library failed", ex);
            }
            _libraryStarted = false;
            for (int i = 1; i < NetLib.MaxSlots; i++) if (SlotInUse[i]) ClearSlot(i);
            NetSlotOfSession.Clear();
            Log.Info("LobbyNet: network library stopped (" + why + ") -> " + NetLib.Describe());
        }

        public static uint LobbyThreadId { get { return _lobbyUpdate == null ? 0 : *_lobbyUpdate.LastThreadId; } }

        /// <summary>Called once per frame on the game thread.</summary>
        public static void Tick(GameSnapshot g)
        {
            if (!Installed) return;
            _frames++;
            IntPtr lobby = CurrentLobby();
            short state = lobby == IntPtr.Zero ? (short)-1 : *(short*)(lobby + LobbyStateOffset);
            int mode = NetLib.Mode, conn = NetLib.ConnState;
            uint flags = NetLib.Flags;

            string summary = string.Format("lobby={0} {1}", state, NetLib.Describe());
            if (summary != _lastLogged)
            {
                Log.Info("LobbyNet: " + summary + (lobby != IntPtr.Zero ? " obj=" + Native.Hex(lobby) : "") +
                         " gameThread=" + LobbyThreadId + " frameThread=" + Native.GetCurrentThreadId());
                _lastLogged = summary;
            }
            Status = state < 0 ? "not in the Mirage Arena lobby" : "lobby state " + state + ", " + NetLib.Describe();

            if (lobby == IntPtr.Zero || g.World != WorldMirageArena)
            {
                StopLibrary("left the Mirage Arena lobby");
                ResetRemote();
                return;
            }

            // 1. start / stop the lobby's online flow.
            //    The PC never starts the PSP network library, so the lobby's request would never be answered
            //    ("Play offline."): start it with the game's own (orphaned) start function first.
            if (WantOnline && state == 0)
            {
                if (!_libraryStarted) StartLibrary();
                if (NetLib.Mode == 0)
                {
                    LastError = "";
                    *(short*)(lobby + LobbyStateOffset) = 1;
                    Log.Info("LobbyNet: starting the lobby online flow (state 0 -> 1)");
                }
            }
            else if (!WantOnline && state == 7)
            {
                *(short*)(lobby + LobbyStateOffset) = 9;
                Log.Info("LobbyNet: leaving the online lobby (state 7 -> 9)");
                ResetRemote();
                return;
            }
            else if (!WantOnline && state == 0)
            {
                StopLibrary("went offline");
            }

            // The lobby showed an error dialog (state 3 / 6): stop instead of retrying in a loop.
            if ((state == 3 || state == 6) && WantOnline)
            {
                WantOnline = false;
                LastError = "the lobby reported an error at " + NetLib.Describe();
                Log.Warn("LobbyNet: " + LastError + "; stopping (tick the box again to retry)");
            }

            // 2. run the library state machine now if the lobby left a request pending, so the lobby sees the
            //    result on its next update regardless of task order; then answer for the missing ad-hoc layer.
            if (_libraryStarted && NetLib.RequestedMode >= 0)
            {
                NetLib.GameUpdate();
                Log.Info("LobbyNet: processed library request -> " + NetLib.Describe());
            }
            mode = NetLib.Mode;
            conn = NetLib.ConnState;
            flags = NetLib.Flags;
            if (_libraryStarted && state >= 1 && state <= 7)
            {
                // Mode 1 moves conn 2 -> 3 ("join in progress") at once and then waits for the PSP system join
                // dialog, which does not exist on PC. Answer as that dialog did: group joined (conn 5, flag 2).
                if (mode == 1 && (conn == 2 || conn == 3))
                {
                    NetLib.ConnState = 5;
                    NetLib.Flags = NetLib.Flags | 0x2;
                    Log.Info("LobbyNet: ad-hoc group 'joined' (conn " + conn + " -> 5)");
                }
                if (mode == 2 && (flags & 0x200) != 0 && (flags & 0x400) == 0)
                {
                    NetLib.Flags = flags | 0x400;
                    Log.Info("LobbyNet: presence channel 'up' (flag 0x400)");
                }
            }

            if (state != 7)
            {
                _loggedOnline = false;
                return;
            }
            LogOnlineDiagnostics();

            // 3. exchange buffers
            NetLib.Clock = NetLib.Clock + 1f / 60f;
            byte[] localA = NetLib.Copy(NetLib.SlotA(0), NetLib.SlotBytes);
            byte[] localB = NetLib.Copy(NetLib.SlotB(0), NetLib.SlotBytes);
            NetService.PublishLocalSlots(localA, localB);
            DiscoverPositionOffsets(g, localA, localB);

            ApplyRemoteSlots();

            // 4. ghost self-test
            if (GhostTest) WriteGhost(localA, localB);
            else if (SlotInUse[GhostSlot] && !NetSlotOfSession.ContainsValue(GhostSlot)) ClearSlot(GhostSlot);

            SyncRemoteNicknames();
        }

        /// <summary>
        /// The PSP copied a remote player's nickname from its buffer into the player object (+0x5C8; PC +0x710) when it
        /// spawned; the PC branch lost that copy, which would make the lobby's nickname check fail and respawn the
        /// player every frame. Restore it for every remote player whose slot MirageNet is feeding.
        /// </summary>
        private static void SyncRemoteNicknames()
        {
            GameState.ForEachPlayer(p =>
            {
                if (!p.IsRemote || p.NetId < 1 || p.NetId >= NetLib.MaxSlots || !SlotInUse[p.NetId]) return;
                byte* profile = NetLib.Profile(p.NetId);
                byte* name = (byte*)(p.Address + 0x710);
                bool same = true;
                for (int i = 0; i < NetLib.ProfileBytes; i++)
                {
                    if (name[i] != profile[i]) { same = false; break; }
                    if (profile[i] == 0) break;
                }
                if (same) return;
                for (int i = 0; i < NetLib.ProfileBytes; i++) name[i] = profile[i];
                Log.Info("LobbyNet: set nickname of remote player in net slot " + p.NetId + " to '" +
                         NetLib.ReadCString(profile, NetLib.ProfileBytes) + "'");
            });
        }

        private static bool _loggedOnline;
        private static long _nextDiagnosticFrame;
        private static string _lastRemoteSummary = "";

        /// <summary>What the game put into my buffers, and which remote player objects exist (for the ghost test).</summary>
        private static void LogOnlineDiagnostics()
        {
            if (!_loggedOnline)
            {
                _loggedOnline = true;
                byte* b0 = NetLib.SlotB(0);
                byte* a0 = NetLib.SlotA(0);
                Log.Info(string.Format("LobbyNet: ONLINE lobby (state 7). B0: presence={0} char={1} nick='{2}' +0x36={3}; A0 nick='{4}'; profile0='{5}'",
                    *(int*)(b0 + 0x94), b0[0x9B], NetLib.ReadCString(b0 + 0x10, NetLib.ProfileBytes), b0[0x36],
                    NetLib.ReadCString(a0 + 0x10, NetLib.ProfileBytes), NetLib.ReadCString(NetLib.Profile(0), NetLib.ProfileBytes)));
            }
            if (_frames < _nextDiagnosticFrame) return;
            _nextDiagnosticFrame = _frames + 120;
            var sb = new System.Text.StringBuilder();
            GameState.ForEachPlayer(p =>
            {
                if (!p.IsRemote) return;
                sb.AppendFormat("[slot {0} {1} at ({2:0.0},{3:0.0},{4:0.0}) name='{5}'] ", p.NetId, p.Character, p.X, p.Y, p.Z,
                    NetLib.ReadCString((byte*)(p.Address + 0x710), NetLib.ProfileBytes));
            });
            string summary = sb.Length == 0 ? "no remote player objects" : sb.ToString();
            if (summary != _lastRemoteSummary)
            {
                _lastRemoteSummary = summary;
                byte* g5 = NetLib.SlotB(GhostSlot);
                Log.Info(string.Format("LobbyNet: remote players: {0}| slot5 presence={1} char={2} nick='{3}'",
                    summary, *(int*)(g5 + 0x94), g5[0x9B], NetLib.ReadCString(NetLib.Profile(GhostSlot), NetLib.ProfileBytes)));
            }
        }

        private static IntPtr CurrentLobby()
        {
            if (_lobbyUpdate == null) return IntPtr.Zero;
            IntPtr candidate = *_lobbyUpdate.LastThis;
            IntPtr vt;
            if (candidate == IntPtr.Zero || !Native.TryReadPtr(candidate, out vt) || vt.ToInt64() != _lobbyVtable) return IntPtr.Zero;
            return candidate;
        }

        private static void ApplyRemoteSlots()
        {
            Dictionary<int, RemoteSlots> remotes = NetService.SnapshotRemoteSlots();
            // release slots of players that left
            foreach (int session in new List<int>(NetSlotOfSession.Keys))
            {
                if (remotes.ContainsKey(session)) continue;
                ClearSlot(NetSlotOfSession[session]);
                NetSlotOfSession.Remove(session);
            }
            foreach (KeyValuePair<int, RemoteSlots> kv in remotes)
            {
                int net;
                if (!NetSlotOfSession.TryGetValue(kv.Key, out net))
                {
                    net = FreeSlot();
                    if (net < 0) continue;
                    NetSlotOfSession[kv.Key] = net;
                    Log.Info("LobbyNet: session player " + kv.Key + " -> net slot " + net);
                }
                RemoteSlots r = kv.Value;
                if (r.B != null) NetLib.Write(NetLib.SlotB(net), r.B, NetLib.SlotBytes);
                if (r.A != null) NetLib.Write(NetLib.SlotA(net), r.A, NetLib.SlotBytes);
                byte[] source = r.B ?? r.A;
                if (source != null)
                {
                    byte* profile = NetLib.Profile(net);
                    for (int i = 0; i < NetLib.ProfileBytes; i++) profile[i] = source[0x10 + i];
                }
                NetLib.MarkReceived(net);
                SlotInUse[net] = true;
            }
        }

        private static void WriteGhost(byte[] localA, byte[] localB)
        {
            var a = (byte[])localA.Clone();
            var b = (byte[])localB.Clone();
            // Make the ghost a distinct "player": same character, its own nickname, step to the side.
            const string suffix = "*";
            string nick = NetLib.ReadCString(b, 0x10, NetLib.ProfileBytes);
            if (nick.Length == 0) nick = NetLib.ReadCString(NetLib.Profile(0), NetLib.ProfileBytes);
            if (nick.Length == 0) nick = "Ghost";
            WriteName(a, 0x10, nick + suffix);
            WriteName(b, 0x10, nick + suffix);
            if (b[0x94] == 0 && b[0x95] == 0 && b[0x96] == 0 && b[0x97] == 0) b[0x94] = 1;
            if (b[0x9B] == 0) b[0x9B] = CharacterCode(GameState.Latest.LocalPlayer.Character);
            ShiftPosition(a, _positionOffsetA, 3f);
            ShiftPosition(b, _positionOffsetB, 3f);
            NetLib.Write(NetLib.SlotA(GhostSlot), a, NetLib.SlotBytes);
            NetLib.Write(NetLib.SlotB(GhostSlot), b, NetLib.SlotBytes);
            byte* profile = NetLib.Profile(GhostSlot);
            for (int i = 0; i < NetLib.ProfileBytes; i++) profile[i] = b[0x10 + i];
            NetLib.MarkReceived(GhostSlot);
            SlotInUse[GhostSlot] = true;
            if (_frames % 600 == 1)
                Log.Info(string.Format("LobbyNet ghost: nick='{0}' char={1} presence={2} posOffsetA={3} posOffsetB={4}",
                    nick + suffix, b[0x9B], BitConverter.ToInt32(b, 0x94), _positionOffsetA, _positionOffsetB));
        }

        /// <summary>Finds where the local player's position sits inside A[0]/B[0] (logged once; used to offset the ghost).</summary>
        private static void DiscoverPositionOffsets(GameSnapshot g, byte[] a, byte[] b)
        {
            if (!g.HasLocalPlayer || (_positionOffsetA >= 0 && _positionOffsetB >= 0)) return;
            if (Math.Abs(g.LocalPlayer.X) + Math.Abs(g.LocalPlayer.Z) < 0.5f) return;
            if (_positionOffsetA < 0) _positionOffsetA = FindFloat3(a, g.LocalPlayer.X, g.LocalPlayer.Y, g.LocalPlayer.Z);
            if (_positionOffsetB < 0) _positionOffsetB = FindFloat3(b, g.LocalPlayer.X, g.LocalPlayer.Y, g.LocalPlayer.Z);
            if (_positionOffsetA >= 0 || _positionOffsetB >= 0)
                Log.Info("LobbyNet: local position found in buffers at A+0x" + _positionOffsetA.ToString("X") + " B+0x" + _positionOffsetB.ToString("X"));
        }

        private static int FindFloat3(byte[] buf, float x, float y, float z)
        {
            for (int o = 0x40; o + 12 <= buf.Length; o += 4)
            {
                float fx = BitConverter.ToSingle(buf, o), fy = BitConverter.ToSingle(buf, o + 4), fz = BitConverter.ToSingle(buf, o + 8);
                if (Math.Abs(fx - x) < 0.05f && Math.Abs(fy - y) < 0.05f && Math.Abs(fz - z) < 0.05f) return o;
            }
            return -1;
        }

        private static void ShiftPosition(byte[] buf, int offset, float dx)
        {
            if (offset < 0) return;
            float x = BitConverter.ToSingle(buf, offset) + dx;
            Buffer.BlockCopy(BitConverter.GetBytes(x), 0, buf, offset, 4);
        }

        private static void WriteName(byte[] buf, int offset, string name)
        {
            byte[] n = System.Text.Encoding.ASCII.GetBytes(name);
            int len = Math.Min(n.Length, NetLib.ProfileBytes - 1);
            for (int i = 0; i < NetLib.ProfileBytes; i++) buf[offset + i] = 0;
            Buffer.BlockCopy(n, 0, buf, offset, len);
        }

        private static byte CharacterCode(Character c)
        {
            switch (c)
            {
                case Character.Ventus: return 1;
                case Character.Aqua: return 2;
                case Character.Terra: return 3;
                default: return 1;
            }
        }

        private static int FreeSlot()
        {
            for (int i = 1; i < NetLib.MaxSlots; i++)
            {
                if (i == GhostSlot && GhostTest) continue;
                if (!SlotInUse[i]) return i;
            }
            return -1;
        }

        private static void ClearSlot(int i)
        {
            NetLib.Clear(NetLib.SlotA(i), NetLib.SlotStride);
            NetLib.Clear(NetLib.SlotB(i), NetLib.SlotStride);
            NetLib.Clear(NetLib.Profile(i), NetLib.ProfileBytes);
            SlotInUse[i] = false;
            Log.Info("LobbyNet: cleared net slot " + i);
        }

        private static void ResetRemote()
        {
            if (NetSlotOfSession.Count == 0 && !SlotInUse[GhostSlot]) return;
            foreach (int net in NetSlotOfSession.Values) SlotInUse[net] = false;
            NetSlotOfSession.Clear();
            SlotInUse[GhostSlot] = false;
        }
    }
}
