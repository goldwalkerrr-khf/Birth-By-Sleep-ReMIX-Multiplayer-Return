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
    ///   3. runs the restored PSP player sync (<see cref="PlayerSync"/>): the local player packs its state into B[0]
    ///      and every remote player is fed from its slot, so the game's own network controller moves it,
    ///   4. ships the local buffers A[0]/B[0] through the MirageNet session and writes remote ones into slots 1..5,
    ///   5. optionally mirrors the local player into slot 5 ("ghost test") to exercise the game's side with one copy.
    /// Everything runs on the game's frame thread and only while the user has enabled it in Mirage Link.
    /// </summary>
    public static unsafe class LobbyNet
    {
        private const short LobbyStateOffset = 0x70;
        private const int WorldMirageArena = 15;
        private const int GhostSlot = 5;

        /// <summary>Set from the UI: take the Mirage Arena lobby online (also without a session, for the ghost test).</summary>
        public static volatile bool WantOnline;
        /// <summary>[Arena] AutoOnline: while connected to a session the lobby goes online by itself.</summary>
        public static volatile bool AutoOnline = true;
        /// <summary>Set when the automatic online flow hit an error; cleared when the player leaves the lobby.</summary>
        private static bool _autoBlocked;

        /// <summary>Whether the lobby should be online now: ticked in Mirage Link, or automatic while in a session.</summary>
        public static bool OnlineWanted
        {
            get
            {
                if (WantOnline) return true;
                if (!AutoOnline || _autoBlocked) return false;
                NetView v = NetService.View;
                return v.InSession && v.Joined;
            }
        }
        /// <summary>Set from the UI: mirror myself into slot 5 to test the game's remote-player path.</summary>
        public static volatile bool GhostTest;

        public static volatile string Status = "off";
        /// <summary>What the lobby is doing, in plain words for Mirage Link.</summary>
        public static volatile string Summary = "Not in the Mirage Arena lobby.";

        private static VtableCounters _tracker;
        private static VtableCounters.Slot _lobbyUpdate;
        private static long _lobbyVtable;
        private static string _lastLogged = "";
        private static readonly Dictionary<int, int> NetSlotOfSession = new Dictionary<int, int>();
        /// <summary>
        /// The other members of the running match (session slots). <see cref="ApplyRemoteSlots"/> keeps their net
        /// slots while their packets pause, so their buffers reach the arena again when they resume. Set at the match
        /// start by <see cref="PlaceMatchMembers"/>, emptied by <see cref="ResetRemote"/> when the match or lobby ends.
        /// </summary>
        private static readonly HashSet<int> MatchMembers = new HashSet<int>();
        private static readonly bool[] SlotInUse = new bool[NetLib.MaxSlots];
        private static long _frames;

        public static bool Installed { get; private set; }

        private static bool _linkHinted;
        private static long _linkHintAtFrame = -1;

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
            try
            {
                PlayerSync.Bind();
            }
            catch (Exception ex)
            {
                Log.Warn("PlayerSync: weapon creator not bound (" + ex.Message + "); remote players without a weapon will not move");
            }
            try
            {
                ResourceRoom.Install();
            }
            catch (Exception ex)
            {
                Log.Warn("ResourceRoom: not available (" + ex.Message + "); other players' keyblades may not be shown in the lobby");
            }
            try
            {
                LongFrames.Install();
            }
            catch (Exception ex)
            {
                Log.Warn("LongFrames: not available (" + ex.Message + "); long frames can throw the other players far off");
            }
            try
            {
                KeybladeModels.Bind();
                if (ResourceRoom.Installed) KeybladeModels.InstallOwnChange();
            }
            catch (Exception ex)
            {
                Log.Warn("KeybladeModels: not available (" + ex.Message + "); other players may hold your keyblade");
            }
            try
            {
                CharacterModels.Bind();
            }
            catch (Exception ex)
            {
                Log.Warn("CharacterModels: not available (" + ex.Message + "); a player using another character may not appear in the lobby");
            }
            try
            {
                NetPlayers.Bind();
                NetPlayers.InstallProfileNameRepair(); // must succeed before the despawn repair (see NetPlayers)
                NetPlayers.InstallDespawnRepair();
            }
            catch (Exception ex)
            {
                Log.Warn("NetPlayers: not available (" + ex.Message + "); remote players are not removed and rejoins teleport you to the spawn point");
            }
            try
            {
                GameUi.Install();
            }
            catch (Exception ex)
            {
                Log.Warn("GameUi: not available (" + ex.Message + "); MirageNet's notices stay in Mirage Link");
            }
            try
            {
                if (!NetPlayers.Available) throw new InvalidOperationException("needs the player-manager functions");
                MatchNet.Install();
                NetService.GameEventReceived += MatchNet.OnEvent;
            }
            catch (Exception ex)
            {
                Log.Warn("MatchNet: not available (" + ex.Message + "); arena matches stay single-player");
            }
            try
            {
                if (MatchNet.Installed) RaceMatch.Install();
            }
            catch (Exception ex)
            {
                Log.Warn("RaceMatch: the log will say less about races (" + ex.Message + ")");
            }
            try
            {
                if (MatchNet.Installed) VersusMatch.Install();
            }
            catch (Exception ex)
            {
                Log.Warn("VersusMatch: not available (" + ex.Message + "); versus matches can't be created");
            }
            try
            {
                if (VersusMatch.Installed) VersusMenu.Install();
            }
            catch (Exception ex)
            {
                Log.Warn("VersusMenu: not available (" + ex.Message + "); its screens stay as the port left them");
            }
            try
            {
                if (VersusMatch.Installed)
                {
                    SharedPrizes.Install();
                    NetService.GameEventReceived += SharedPrizes.OnEvent;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("SharedPrizes: not available (" + ex.Message + "); in a versus match every player has their own command prizes");
            }
            try
            {
                if (GameUi.Available) InGameLink.Install();
            }
            catch (Exception ex)
            {
                Log.Warn("InGameLink: not available (" + ex.Message + "); use the Mirage Link window (Ctrl+F12)");
            }
            try
            {
                if (MatchNet.Installed) StyleSync.Install();
            }
            catch (Exception ex)
            {
                Log.Warn("StyleSync: not available (" + ex.Message + "); in matches the others' Command Styles share your style's files");
            }
            try
            {
                if (MatchNet.Installed) EnemySync.Install();
            }
            catch (Exception ex)
            {
                Log.Warn("EnemySync: not available (" + ex.Message + "); in matches every player runs their own enemies");
            }
            try
            {
                if (EnemySync.Installed) GimmickSync.Install();
            }
            catch (Exception ex)
            {
                Log.Warn("GimmickSync: not available (" + ex.Message + "); in matches every player has their own crates and balls");
            }
            try
            {
                if (MatchNet.Installed) EffectSync.Install();
            }
            catch (Exception ex)
            {
                Log.Warn("EffectSync: not available (" + ex.Message + "); some effects of the others' finishers are not shown");
            }
            Installed = true;
        }

        private static string Describe(IntPtr lobby, int state)
        {
            if (MatchNet.Active) return MatchNet.IsBoard ? "At the Command Board with the other players." :
                MatchNet.IsRace ? "In a race with the other players." : MatchNet.IsVersus ? "In a versus match with the other players." :
                "In an arena match with the other players.";
            if (lobby == IntPtr.Zero) return "Not in the Mirage Arena lobby.";
            NetView v = NetService.View;
            bool session = v.InSession && v.Joined;
            switch (state)
            {
                case 0:
                    if (_autoBlocked) return "In the lobby, offline: going online failed (details in the log). Leave and re-enter the lobby to retry.";
                    if (OnlineWanted) return "In the lobby, going online...";
                    return session ? "In the lobby, offline ([Arena] AutoOnline is off: tick \"Go online\" below)."
                        : "In the lobby, offline. Connect to other players above to play together.";
                case 7:
                    int others = 0;
                    foreach (int net in NetSlotOfSession.Values) if (SlotInUse[net]) others++;
                    return others == 0 ? "Online in the lobby. Nobody else is in the lobby yet."
                        : others == 1 ? "Online in the lobby with 1 other player."
                        : "Online in the lobby with " + others + " other players.";
                case 8: return "Starting a match...";
                case 9:
                case 10: return "The lobby is going offline (transporter)...";
                default: return state >= 1 && state <= 6 ? "Going online in the lobby..." : "In the lobby.";
            }
        }

        /// <summary>Brings the lobby back online after a transporter (or anything else) took it offline.</summary>
        private static readonly RejoinTracker Rejoin = new RejoinTracker();
        private const short MenuStateOffset = 0x6E;

        private static bool _libraryStarted;
        private static IntPtr _lastLobby;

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
            PlayerNames.Restore();
            PlayerSync.ResetReports();
            Log.Info("LobbyNet: network library stopped (" + why + ") -> " + NetLib.Describe());
        }

        public static uint LobbyThreadId { get { return _lobbyUpdate == null ? 0 : *_lobbyUpdate.LastThreadId; } }

        /// <summary>Called once per frame on the game thread.</summary>
        public static void Tick(GameSnapshot g)
        {
            if (!Installed) return;
            _frames++;
            if (InGameLink.Available)
            {
                try { InGameLink.Tick(g); }
                catch (Exception ex) { InGameLink.Fail(ex); }
            }
            IntPtr lobby = CurrentLobby();
            short state = lobby == IntPtr.Zero ? (short)-1 : *(short*)(lobby + LobbyStateOffset);
            short menu = lobby == IntPtr.Zero ? (short)-1 : *(short*)(lobby + MenuStateOffset);
            int mode = NetLib.Mode, conn = NetLib.ConnState;
            uint flags = NetLib.Flags;

            string summary = string.Format("lobby={0} menu={1} {2}", state, menu, NetLib.Describe());
            if (summary != _lastLogged)
            {
                Log.Info("LobbyNet: " + summary + (lobby != IntPtr.Zero ? " obj=" + Native.Hex(lobby) : "") +
                         " gameThread=" + LobbyThreadId + " frameThread=" + Native.GetCurrentThreadId());
                _lastLogged = summary;
            }
            Status = state < 0 ? "not in the Mirage Arena lobby" : "lobby state " + state + ", " + NetLib.Describe();
            Summary = Describe(lobby, state);
            if (lobby != _lastLobby)
            {
                _lastLobby = lobby;
                CharacterModels.Reset(); // extra models belong to the map they were loaded in
                KeybladeModels.Reset();
                _linkHintAtFrame = lobby != IntPtr.Zero ? _frames + 180 : -1; // once the lobby has settled
            }
            // Once per game: say where Mirage Link is in the game (the banner needs the lobby's messages).
            if (!_linkHinted && _linkHintAtFrame >= 0 && _frames >= _linkHintAtFrame && InGameLink.Available && InGameLink.Enabled &&
                GameUi.Info("Mirage Link is in the game too: use the arena terminal, or press F9."))
                _linkHinted = true;

            // Arena matches (milestone 2): recruiting and joining run in the online lobby; from the start until the
            // arena is gone the library and channel A keep running wherever the player is (lobby object or not).
            if (MatchNet.Installed)
            {
                MatchNet.Tick(g, lobby, state);
                if (MatchNet.Active)
                {
                    Status = "arena match: " + MatchNet.CurrentPhase + ", " + NetLib.Describe();
                    TickMatch(g);
                    return;
                }
            }

            if (lobby == IntPtr.Zero || g.World != WorldMirageArena)
            {
                NetPlayers.LobbyOnline = false;
                if (_loggedOnline) ReleaseLocalBlock(g);
                _loggedOnline = false;
                StopLibrary("left the Mirage Arena lobby");
                ResetRemote();
                Rejoin.Reset();
                _autoBlocked = false;
                return;
            }

            // The lobby's name lookup must answer as online while its presence loop runs (see NetPlayers).
            NetPlayers.LobbyOnline = state == 7;
            bool want = OnlineWanted;

            // 0. the game takes the lobby offline by itself when the player uses a transporter (the warp only runs
            //    once the online state reads 0, as on PSP). Rejoin once its menu state machine is idle again.
            switch (Rejoin.Update(_frames, state, menu, want))
            {
                case RejoinTracker.Action.StopLibrary:
                    Log.Info("LobbyNet: the lobby went offline by itself (menu state " + Rejoin.LeftWithMenuState +
                             ", e.g. a transporter); rejoining where you stand");
                    StopLibrary("rejoin");
                    break;
                case RejoinTracker.Action.StartFlow:
                    StartLibrary();
                    if (NetLib.Mode == 0)
                    {
                        *(short*)(lobby + LobbyStateOffset) = 1;
                        Log.Info("LobbyNet: rejoining the online lobby (state 0 -> 1)");
                    }
                    break;
            }

            // 1. start / stop the lobby's online flow.
            //    The PC never starts the PSP network library, so the lobby's request would never be answered
            //    ("Play offline."): start it with the game's own (orphaned) start function first.
            if (want && state == 0)
            {
                if (!Rejoin.Pending)
                {
                    if (!_libraryStarted) StartLibrary();
                    if (NetLib.Mode == 0 && *(short*)(lobby + LobbyStateOffset) == 0)
                    {
                        LastError = "";
                        *(short*)(lobby + LobbyStateOffset) = 1;
                        Log.Info("LobbyNet: starting the lobby online flow (state 0 -> 1)");
                    }
                }
            }
            else if (!want && state == 7)
            {
                *(short*)(lobby + LobbyStateOffset) = 9;
                Log.Info("LobbyNet: leaving the online lobby (state 7 -> 9)");
                ResetRemote();
                return;
            }
            else if (!want && state == 0)
            {
                StopLibrary("went offline");
            }

            // The lobby showed an error dialog (state 3 / 6): stop instead of retrying in a loop.
            if ((state == 3 || state == 6) && want)
            {
                LastError = "the lobby reported an error at " + NetLib.Describe();
                if (WantOnline)
                {
                    WantOnline = false;
                    Log.Warn("LobbyNet: " + LastError + "; stopping (tick the box again to retry)");
                }
                else
                {
                    _autoBlocked = true;
                    Log.Warn("LobbyNet: " + LastError + "; not going online again until you re-enter the lobby");
                }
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
                    if (Rejoin.Rejoining && state == 4 && FinishRejoin(lobby))
                    {
                        Rejoin.RejoinCompleted();
                        Log.Info("LobbyNet: back online where you stand (lobby state 4 without its spawn-point teleport -> 7)");
                    }
                }
            }

            // The PSP's receive functions advanced the library clocks by the game's frame delta every frame.
            if (_libraryStarted) NetLib.AdvanceClocks();

            if (state != 7)
            {
                if (_loggedOnline) ReleaseLocalBlock(g);
                _loggedOnline = false;
                return;
            }

            // 3. the local player packs its state into B[0] (restored PSP writer), then the buffers are exchanged
            bool sync = PlayerSync.Enabled;
            PlayerNames.KeepOwn(g.HasLocalPlayer ? g.LocalPlayer.Address : IntPtr.Zero);
            if (sync && g.HasLocalPlayer && *((byte*)g.LocalPlayer.Address + PlayerSync.Kind) == 1)
                PlayerSync.WriteLocal(g.LocalPlayer.Address);
            LogOnlineDiagnostics(g);

            byte[] localA = NetLib.Copy(NetLib.SlotA(0), NetLib.SlotBytes);
            byte[] localB = NetLib.Copy(NetLib.SlotB(0), NetLib.SlotBytes);
            NetService.PublishLocalSlots(localA, localB);

            ApplyRemoteSlots(false);

            // 4. ghost self-test: mirrors what the writer packed. Without it (PSP movement sync off) B[0] holds no state
            //    and the ghost would be a nameless copy at the map origin, so keep it away until there is state.
            bool haveState = BitConverter.ToInt32(localB, 0x94) != 0 && BitConverter.ToInt32(localB, 0x08) != 0;
            if (GhostTest && haveState)
            {
                _ghostWaitLogged = false;
                WriteGhost(g, localA, localB);
            }
            else
            {
                if (GhostTest && !_ghostWaitLogged)
                {
                    _ghostWaitLogged = true;
                    Log.Info("LobbyNet: ghost self-test is waiting for your state (it needs PSP movement sync)");
                }
                if (SlotInUse[GhostSlot] && !NetSlotOfSession.ContainsValue(GhostSlot)) ClearSlot(GhostSlot);
            }

            // 5. every remote player takes its sender's state (restored PSP reader); without it they stand still
            if (sync)
            {
                bool others = false;
                for (int i = 1; i < NetLib.MaxSlots; i++) others |= SlotInUse[i];
                KeybladeModels.OwnChange(g.HasLocalPlayer ? *(byte**)((byte*)g.LocalPlayer.Address + PlayerSync.Weapon) : null, others);
                int localState = g.HasLocalPlayer ? *(int*)((byte*)g.LocalPlayer.Address + 0x304) : -1;
                GameState.ForEachPlayer(p =>
                {
                    if (p.IsRemote && !p.Dying && p.NetId >= 1 && p.NetId < NetLib.MaxSlots && SlotInUse[p.NetId])
                        PlayerSync.ReadRemote(p.Address, localState);
                });
            }
            else SyncRemoteNicknames();
        }

        /// <summary>
        /// Lobby state 4 (sub_14034E5E0) minus its teleport to the spawn point, for a rejoin: arena mode 6, the
        /// manager's online flag, the local player's network setup and its handle, then the presence loop (state 7).
        /// Returns false (and lets the game's own state 4 run, teleport included) if anything is missing.
        /// </summary>
        private static bool FinishRejoin(IntPtr lobby)
        {
            if (!NetPlayers.Available) return false;
            IntPtr local = NetPlayers.ManagerLocalPlayer;
            if (local == IntPtr.Zero) return false;
            byte* lob = (byte*)lobby;
            *(uint*)(lob + 0x58) |= 0x2000000u;
            NetPlayers.SetMode(6);
            NetPlayers.ManagerFlags = NetPlayers.ManagerFlags | 0x80000000u;
            NetPlayers.SetupLocal(local);
            *(int*)(lob + 0x98) = PlayerSync.GetHandle((byte*)local);
            *(short*)(lob + LobbyStateOffset) = 7;
            NetPlayers.LobbyOnline = true; // the presence loop runs later in this same frame
            return true;
        }

        /// <summary>
        /// The restored writer points the local player's state-block field at B[0] (as the PSP did when the player has
        /// a number); clear it when the lobby goes offline so nothing keeps reading the buffer.
        /// </summary>
        private static void ReleaseLocalBlock(GameSnapshot g)
        {
            if (!g.HasLocalPlayer) return;
            byte** block = (byte**)((byte*)g.LocalPlayer.Address + PlayerSync.StateBlock);
            byte* p = *block;
            byte* a0 = NetLib.SlotA(0), b0 = NetLib.SlotB(0);
            bool ours = (p >= a0 && p < a0 + NetLib.MaxSlots * NetLib.SlotStride) || (p >= b0 && p < b0 + NetLib.MaxSlots * NetLib.SlotStride);
            if (ours)
            {
                *block = null;
                Log.Info("LobbyNet: released the local player's state block");
            }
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
                if (!p.IsRemote || p.Dying || p.NetId < 1 || p.NetId >= NetLib.MaxSlots || !SlotInUse[p.NetId]) return;
                byte* profile = NetLib.Profile(p.NetId);
                byte* name = (byte*)(p.Address + 0x710);
                bool same = name[NetLib.ProfileBytes - 1] == 0;
                for (int i = 0; same && i < NetLib.ProfileBytes - 1; i++)
                {
                    if (name[i] != profile[i]) { same = false; break; }
                    if (profile[i] == 0) break;
                }
                if (same) return;
                for (int i = 0; i < NetLib.ProfileBytes; i++) name[i] = profile[i];
                PlayerSync.TerminateNickname(name);
                Log.Info("LobbyNet: set nickname of remote player in net slot " + p.NetId);
            });
        }

        private static bool _loggedOnline;
        private static long _nextDiagnosticFrame;
        private static string _lastRemoteSummary = "";

        /// <summary>What went into my buffers, and which remote player objects exist and where (for the ghost test).</summary>
        private static void LogOnlineDiagnostics(GameSnapshot g)
        {
            if (!_loggedOnline)
            {
                _loggedOnline = true;
                byte* b0 = NetLib.SlotB(0);
                string local = "no local player";
                if (g.HasLocalPlayer)
                {
                    byte* pl = (byte*)g.LocalPlayer.Address;
                    local = string.Format("local kind={0} number={1} class={2} keyblade={3}", pl[PlayerSync.Kind], pl[PlayerSync.Number],
                        *(ushort*)(pl + 0x33C), *(ushort*)(pl + 0x33E));
                }
                Log.Info(string.Format("LobbyNet: ONLINE lobby (state 7), sync {0}. {1}. B0: handle={2} class={3} keyblade={4} pos=({5},{6},{7}) nick {8}; frame delta={9}; character models here: {10}; input mask 0x{11:X}",
                    PlayerSync.Enabled ? "on" : "off", local, *(int*)(b0 + 0x94), b0[0x9B], b0[0x9C], *(short*)(b0 + 0xF0),
                    *(short*)(b0 + 0xF2), *(short*)(b0 + 0xF4), NickState(NetLib.ReadCString(b0 + 0x10, NetLib.ProfileBytes)), NetLib.FrameDelta,
                    CharacterModels.Summary(), GameUi.InputMask));
            }
            if (_frames < _nextDiagnosticFrame) return;
            _nextDiagnosticFrame = _frames + 120;
            var sb = new System.Text.StringBuilder();
            GameState.ForEachPlayer(p =>
            {
                if (!p.IsRemote) return;
                byte* pl = (byte*)p.Address;
                byte* transform = *(byte**)(pl + 0x80);
                float x = 0, y = 0, z = 0;
                if (transform != null) { x = *(float*)(transform + 0x30); y = *(float*)(transform + 0x34); z = *(float*)(transform + 0x38); }
                sb.AppendFormat("[slot {0} {1} at ({2:0.0},{3:0.0},{4:0.0}) state={5} motion={6} block={7} name {8}{9}] ", p.NetId, p.Character,
                    x, y, z, *(int*)(pl + 0x304), *(short*)(pl + 0x422), *(IntPtr*)(pl + PlayerSync.StateBlock) != IntPtr.Zero ? "yes" : "no",
                    NickState(NetLib.ReadCString(pl + 0x710, NetLib.ProfileBytes)), p.Dying ? " dying" : "");
            });
            string summary = sb.Length == 0 ? "no remote player objects" : sb.ToString();
            if (summary != _lastRemoteSummary)
            {
                _lastRemoteSummary = summary;
                byte* g5 = NetLib.SlotB(GhostSlot);
                Log.Info(string.Format("LobbyNet: remote players: {0}| slot5 handle={1} class={2} nick {3}",
                    summary, *(int*)(g5 + 0x94), g5[0x9B], NickState(NetLib.ReadCString(NetLib.Profile(GhostSlot), NetLib.ProfileBytes))));
            }
        }

        /// <summary>Nicknames stay out of the logs; whether one is there is what diagnosis needs.</summary>
        private static string NickState(string nick) { return nick.Length == 0 ? "empty" : "set"; }

        /// <summary>The lobby's object, or zero.</summary>
        internal static IntPtr Lobby { get { return CurrentLobby(); } }

        private static IntPtr CurrentLobby()
        {
            if (_lobbyUpdate == null) return IntPtr.Zero;
            IntPtr candidate = *_lobbyUpdate.LastThis;
            IntPtr vt;
            if (candidate == IntPtr.Zero || !Native.TryReadPtr(candidate, out vt) || vt.ToInt64() != _lobbyVtable) return IntPtr.Zero;
            return candidate;
        }

        /// <summary>
        /// Writes the latest remote buffers into their net slots. In a <paramref name="match"/> channel A carries the
        /// arena's payloads (<see cref="PlayerSync.AcceptMatchBuffer(byte[], bool)"/>) and every A packet counts as received for the
        /// arena's per-player clocks, as on PSP; in the lobby a packet counts when the sender's sequence moved.
        /// </summary>
        private static void ApplyRemoteSlots(bool match)
        {
            Dictionary<int, RemoteSlots> remotes = NetService.SnapshotRemoteSlots(!match);
            NetView view = NetService.View;
            // release slots of players that left; match members keep theirs through a pause in their packets
            foreach (int session in MatchRoster.Released(NetSlotOfSession.Keys, remotes.Keys, match ? MatchMembers : null))
            {
                ClearSlot(NetSlotOfSession[session]);
                NetSlotOfSession.Remove(session);
            }
            foreach (KeyValuePair<int, RemoteSlots> kv in remotes)
            {
                int net;
                if (!NetSlotOfSession.TryGetValue(kv.Key, out net))
                {
                    // In a match the members got their slots at the start (PlaceMatchMembers); a player who connects
                    // meanwhile waits for the lobby, so the arena never reads someone who is not playing.
                    if (match) continue;
                    net = FreeSlot();
                    if (net < 0) continue;
                    NetSlotOfSession[kv.Key] = net;
                    Log.Info("LobbyNet: session player " + kv.Key + " -> net slot " + net);
                }
                RemoteSlots r = kv.Value;
                // In a match a packet is written once, as the PSP's receive did, not again every frame until the next:
                // the game clears what it has used up (a revive press counts once, sub_14023CFC0).
                int packets = r.ACount; // read before the buffer: the network thread may be putting a new one in
                if (match && SlotInUse[net] && packets == LastACount[net]) continue;
                // A buffer whose numbers or codes are out of range never reaches game memory; the slot keeps the
                // last good one. Nicknames are NUL-terminated wherever they are copied.
                byte[] b = match ? null : Accept(net, r.B, "B");
                // A player of another character spawns only once that character's model is loaded here.
                if (b != null && CharacterModels.Available) b = CharacterModels.HoldUntilLoaded(b);
                byte[] a = match ? AcceptMatch(net, r.A, kv.Key == MatchNet.HostSessionSlot) : Accept(net, r.A, "A");
                byte[] name = PlayerNames.Of(view, kv.Key);
                PlayerNames.PutInLobby(b, name);
                PlayerNames.PutInMatch(a, name);
                if (match && r.A != null)
                {
                    LeftArena[net] = !IsMatchPayload(r.A); // sends, but not from the arena (or the board)
                    if (LeftArena[net] && MatchArena.InRounds) WasAway[net] = true;
                    // A player this arena counts as gone is taken back only at the right moment (MatchReturn).
                    if (a != null && !MatchNet.TakesPacket(net, kv.Key, a)) a = null;
                    if (a != null)
                    {
                        byte[] before = LastMatchBuffer[net];
                        Passed[net] = before == null ? 0 : (byte)(a[EnemySync.WorldClock] - before[EnemySync.WorldClock]);
                        LastMatchBuffer[net] = a;
                        LastMatchMs[net] = Clock.ElapsedMilliseconds;
                    }
                }
                if (b != null)
                {
                    NetLib.Write(NetLib.SlotB(net), b, NetLib.SlotBytes);
                    PlayerSync.TerminateNickname(NetLib.SlotB(net) + 0x10);
                }
                if (a != null)
                {
                    NetLib.Write(NetLib.SlotA(net), a, NetLib.SlotBytes);
                    PlayerSync.TerminateNickname(NetLib.SlotA(net) + 0x10);
                    if (match && a[0x01] == 5 && a[0xC4] != PlayerSync.FallenState)
                        NetLib.SlotA(net)[0xE2] = (byte)NetService.TakePresses(kv.Key);
                    // PSP 0x088C4D90: a packet from the match's host also refreshes the host block (+0x44..+0x93: its
                    // phase, timer and settings) in the receiver's own buffer A[0]. The arena's setup step, its timer and
                    // the spawn of the other players read the host block from there.
                    if (match && kv.Key == MatchNet.HostSessionSlot)
                    {
                        byte* a0 = NetLib.SlotA(0);
                        for (int i = HostBlock; i < HostBlock + HostBlockBytes; i++) a0[i] = a[i];
                        if (!_hostBlockLogged)
                        {
                            _hostBlockLogged = true;
                            Log.Info("LobbyNet: host block from net slot " + net + " (host phase " + a[HostBlock] + ") now copied into A[0]");
                        }
                    }
                }
                if (match) LastACount[net] = packets;
                byte[] source = b ?? a;
                if (source != null)
                {
                    byte* profile = NetLib.Profile(net);
                    for (int i = 0; i < NetLib.ProfileBytes; i++) profile[i] = name != null ? name[i] : source[0x10 + i];
                    PlayerSync.TerminateNickname(profile);
                    if (match)
                    {
                        // The PSP library stamped every received match packet (NetPdpA_Recv); the arena's presence
                        // and disconnect checks (sub_140350B60, 300/600/3600 frames) read those stamps.
                        NetLib.MarkReceived(net);
                    }
                    else
                    {
                        // A new packet is one whose sequence (+8, bumped by the sender's writer every frame) changed;
                        // only then does the per-player packet interval move, as on PSP.
                        int seq = BitConverter.ToInt32(source, 0x08);
                        if (!SlotInUse[net] || seq != LastSequence[net])
                        {
                            LastSequence[net] = seq;
                            NetLib.MarkReceived(net);
                        }
                    }
                }
                SlotInUse[net] = true;
            }
        }

        /// <summary>Whether the sender of a buffer is in the kind of match that runs here.</summary>
        private static bool IsMatchPayload(byte[] buffer)
        {
            return MatchNet.IsBoard ? buffer[1] == BoardMatch.Kind : MatchNet.IsRace ? buffer[1] == RaceMatch.Kind :
                MatchNet.IsVersus ? VersusMatch.IsPayload(buffer) : PlayerSync.IsArenaPayload(buffer);
        }

        /// <summary>A match buffer if <see cref="PlayerSync.AcceptMatchBuffer(byte[], bool)"/> takes it, else null (logged once per slot).</summary>
        private static byte[] AcceptMatch(int net, byte[] buffer, bool fromHost)
        {
            if (buffer == null || (MatchNet.IsBoard ? BoardMatch.Accepts(buffer, fromHost) : MatchNet.IsRace ? RaceMatch.Accepts(buffer, fromHost) :
                MatchNet.IsVersus ? VersusMatch.Accepts(buffer, fromHost) : PlayerSync.AcceptMatchBuffer(buffer, fromHost))) return buffer;
            if (!IsMatchPayload(buffer)) return null; // not (or no longer) in the match: expected, not logged
            if (!RejectLogged[net])
            {
                RejectLogged[net] = true;
                Log.Info("LobbyNet: dropped a match buffer for net slot " + net + " (payload " + buffer[1] + ") with out-of-range fields (further ones are not logged)");
            }
            return null;
        }

        // ---------------------------------------------------------------- arena matches (MatchNet)

        /// <summary>
        /// One frame of a network match (from the start in the lobby until the arena is gone): the library request
        /// and clocks, the local player's state into A[0], A[0] out, the other members' A buffers in, and the
        /// restored reader for the remote match players. Channel B (presence) stays quiet.
        /// </summary>
        private static void TickMatch(GameSnapshot g)
        {
            NetPlayers.LobbyOnline = false;
            if (!_libraryStarted) return; // a match only starts from the online lobby, so the library is running
            if (NetLib.RequestedMode >= 0)
            {
                NetLib.GameUpdate();
                Log.Info("LobbyNet: processed library request -> " + NetLib.Describe());
            }
            NetLib.AdvanceClocks(MatchNet.IsBoard ? NetLib.RealDelta : NetLib.FrameDelta);
            PlayerNames.KeepOwn(IntPtr.Zero); // (a match player takes profile 0 when it is set up)

            // Receive first: what the others say decides whether this frame's own state may go out at all (MatchReturn).
            for (int i = 0; i < NetLib.MaxSlots; i++) Passed[i] = 0;
            ApplyRemoteSlots(true);
            HoldQuietMembers();
            if (MatchNet.HasOwnNetcode)
            {
                TickOwnNetcode();
                return;
            }
            bool versus = MatchNet.IsVersus, visible;
            if (versus)
            {
                DropVersusLeavers();
                MatchNet.BeforeVersusUpdate();
                visible = VersusMatch.Visible(VersusMatch.Object, MatchNet.NetworkOn);
            }
            else
            {
                DropLeavers();
                MatchNet.BeforeUpdate(Peers());
                KeepFigures();
                visible = MatchReturn.Visible(MatchArena.Object);
            }

            bool sync = PlayerSync.Enabled;
            byte* mine = NetLib.SlotA(0);
            bool playing = sync && g.HasLocalPlayer && *((byte*)g.LocalPlayer.Address + PlayerSync.Kind) == 3;
            if (playing) PlayerSync.WriteLocal(g.LocalPlayer.Address);
            EffectWire.Message effects = EffectSync.Tell(playing ? g.LocalPlayer.Address : IntPtr.Zero);
            // PSP NetPdpA_Send set +0x05 from the player's name option: the others' name lookup (sub_1401AD420 with
            // a count) shows a placeholder for a buffer whose +0x05 is 0.
            mine[0x05] = 1;
            if (EnemySync.Installed) EnemySync.Stamp(mine);
            byte[] buffer = NetLib.Copy(mine, NetLib.SlotBytes);
            if (versus) VersusMatch.Wish.Keep(buffer, MatchNet.IsHost);
            if (!visible)
            {
                buffer[MatchArena.BufKind] = 0; // nobody may wait for this player
                effects = null;
            }
            NetService.PublishLocalSlots(buffer, null, effects);
            if (StyleSync.Installed)
            {
                StyleSync.KeepOthersStyles();
                StyleSync.AfterReceive();
            }
            if (!sync) return;
            int localState = g.HasLocalPlayer ? *(int*)((byte*)g.LocalPlayer.Address + 0x304) : -1;
            for (int i = 0; i < NetLib.MaxSlots; i++) Here[i] = false;
            GameState.ForEachPlayer(p =>
            {
                if (!p.IsRemote || p.Dying || p.NetId < 1 || p.NetId >= NetLib.MaxSlots || !SlotInUse[p.NetId]) return;
                Here[p.NetId] = true;
                EffectSync.Show(p.Address, p.NetId, EffectsOf(p.NetId));
                PlayerSync.ReadRemote(p.Address, localState);
            });
            for (int i = 1; i < NetLib.MaxSlots; i++) if (!Here[i]) EffectSync.Forget(i);
        }

        private static readonly bool[] Here = new bool[NetLib.MaxSlots]; // has a character in this frame

        /// <summary>The effects of the moves of the player in a net slot, as their game told them last; null for none.</summary>
        private static EffectWire.Message EffectsOf(int net)
        {
            foreach (KeyValuePair<int, int> kv in NetSlotOfSession) if (kv.Value == net) return NetService.EffectsOf(kv.Key);
            return null;
        }

        /// <summary>
        /// A frame of a Command Board game or a race: the game's own network code fills A[0] and reads the others' buffers;
        /// they only have to get there. Nothing may be written into them where the game has something (BoardMatch says where
        /// a board leaves room; a race's buffers stay as they are).
        /// </summary>
        private static void TickOwnNetcode()
        {
            bool board = MatchNet.IsBoard;
            byte* mine = NetLib.SlotA(0);
            NetView view = NetService.View;
            foreach (KeyValuePair<int, int> kv in NetSlotOfSession)
            {
                int net = kv.Value;
                if (!MatchMembers.Contains(kv.Key)) continue;
                if (board) BoardMatch.Compare(NetLib.SlotA(net), net);
                // Someone who quit, or left the session: the others' games say so now instead of waiting ten seconds or a minute.
                bool inSession = false;
                foreach (Member m in view.Members) inSession |= m.Slot == kv.Key;
                bool away = MatchReturn.IsAway(LastMatchBuffer[net] != null, LeftArena[net], inSession) && (!board || BoardMatch.Network != null);
                AwayFrames[net] = away ? AwayFrames[net] + 1 : 0;
                if (AwayFrames[net] != MatchReturn.LeaveFrames) continue;
                if (board) NetLib.CountAsSilent(net);
                else NetLib.CountAsSilent(net, RaceMatch.LeftAge);
                Log.Info("LobbyNet: net slot " + net + (board ? " is not at the board any more" : " is not in the race any more"));
            }
            mine[0x05] = 1; // the name in the buffer may be shown
            if (board) BoardMatch.BeforeSend(mine);
            else RaceMatch.LogState(mine);
            NetService.PublishLocalSlots(NetLib.Copy(mine, NetLib.SlotBytes), null);
        }

        // ---- the other members of a running match, per net slot
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        private static readonly byte[][] LastMatchBuffer = new byte[NetLib.MaxSlots][]; // the last one taken, as it came
        private static readonly long[] LastMatchMs = new long[NetLib.MaxSlots];
        private static readonly int[] Passed = new int[NetLib.MaxSlots];                // frames of their world since the one before
        private static readonly bool[] LeftArena = new bool[NetLib.MaxSlots];
        private static readonly int[] HoldTold = new int[NetLib.MaxSlots];              // 0 no, 1 held, 2 given up
        private const long QuietMs = 500, TellQuietMs = 2000;
        private static readonly List<MatchReturn.Peer> PeerList = new List<MatchReturn.Peer>();

        /// <summary>The member in net slot <paramref name="net"/> sends, but not from the arena.</summary>
        internal static bool HasLeftArena(int net) { return LeftArena[net]; }

        /// <summary>
        /// How many frames the world of the player in net slot <paramref name="net"/> went on between the match buffer taken
        /// this frame and the one before: 0 without a new one, and while their game is paused.
        /// </summary>
        internal static float WorldPassed(int net) { return Math.Min(10, Passed[net]); }

        // ---- members who are not in the match any more, although their game still sends
        private static readonly int[] AwayFrames = new int[NetLib.MaxSlots];
        private static readonly Dictionary<int, string> MemberNames = new Dictionary<int, string>(); // by session slot, also of those who quit

        /// <summary>Players who left the match are gone after a second (<see cref="MatchReturn.CountsAsLeft"/>).</summary>
        private static void DropLeavers()
        {
            foreach (Member m in NetService.View.Members) if (MatchMembers.Contains(m.Slot)) MemberNames[m.Slot] = m.Name;
            byte* arena = MatchArena.Object;
            foreach (KeyValuePair<int, int> kv in NetSlotOfSession)
            {
                int net = kv.Value;
                if (net < 1 || net >= 3 || !MatchMembers.Contains(kv.Key)) continue;
                AwayFrames[net] = LeftArena[net] ? AwayFrames[net] + 1 : 0;
                if (!MatchReturn.CountsAsLeft(arena, net, AwayFrames[net], NetPlayers.GroupCommandRuns)) continue;
                NetLib.CountAsSilent(net);
                Log.Info("LobbyNet: net slot " + net + " is not in the match any more; nobody waits for them");
            }
        }

        /// <summary>
        /// The same for a versus match: someone who left is gone after a second. If it can't go on without them, it stops and
        /// says who left, where the game would report a lost connection ten seconds later. The character of a player who is gone goes.
        /// </summary>
        private static void DropVersusLeavers()
        {
            NetView view = NetService.View;
            foreach (Member m in view.Members) if (MatchMembers.Contains(m.Slot)) MemberNames[m.Slot] = m.Name;
            byte* versus = VersusMatch.Object;
            foreach (KeyValuePair<int, int> kv in NetSlotOfSession)
            {
                int net = kv.Value;
                if (!MatchMembers.Contains(kv.Key)) continue;
                bool inSession = false;
                foreach (Member m in view.Members) inSession |= m.Slot == kv.Key;
                bool away = versus != null && MatchReturn.IsAway(LastMatchBuffer[net] != null, LeftArena[net], inSession);
                AwayFrames[net] = away ? AwayFrames[net] + 1 : 0;
                if (AwayFrames[net] == MatchReturn.LeaveFrames && !VersusMatch.IsGone(versus, net)) // (gone already: on the next stage it was said before)
                {
                    NetLib.CountAsSilent(net);
                    bool ends = VersusMatch.EndsWithout(versus, net, slot => NetLib.SlotA(slot)[VersusMatch.BufTeam]);
                    Log.Info("LobbyNet: net slot " + net + " is not in the versus match any more; " + (ends ? "it ends" : "the others go on"));
                    string name;
                    MemberNames.TryGetValue(kv.Key, out name);
                    name = GameUi.Name(name) + " left the match.";
                    if (ends) MatchNet.StopWith(name);
                    else GameUi.Info(name);
                }
                if (!NetPlayers.Available || !VersusMatch.IsGone(versus, net) || NetPlayers.CharacterHandle(net) == 0) continue;
                NetPlayers.RemoveCharacter(net);
                PlayerSync.ForgetDeck(NetPlayers.Manager, ((int*)Native.Rva(NetLib.RvaPlayerWords))[net]);
            }
        }

        /// <summary>Tells the player that someone's character is gone, and why.</summary>
        private static void TellGone(int session, int net)
        {
            string name;
            MemberNames.TryGetValue(session, out name);
            name = GameUi.Name(name);
            GameUi.Info(LeftArena[net] ? name + " left the match." : "The connection to " + name + " was lost. They can still come back.");
        }

        /// <summary>The other members whose buffers this game has.</summary>
        private static List<MatchReturn.Peer> Peers()
        {
            PeerList.Clear();
            int* words = (int*)Native.Rva(NetLib.RvaPlayerWords);
            foreach (KeyValuePair<int, int> kv in NetSlotOfSession)
            {
                if (!MatchMembers.Contains(kv.Key) || words[kv.Value] < 0) continue;
                PeerList.Add(new MatchReturn.Peer { Net = kv.Value, Number = words[kv.Value], Slot = NetLib.SlotA(kv.Value), Last = LastMatchBuffer[kv.Value] });
            }
            return PeerList;
        }

        /// <summary>
        /// A member whose game sends nothing for a moment keeps its place in the arena while its MirageNet still answers in
        /// the session (<see cref="PlayerHold"/>).
        /// </summary>
        private static void HoldQuietMembers()
        {
            long now = Clock.ElapsedMilliseconds;
            NetView view = NetService.View;
            foreach (KeyValuePair<int, int> kv in NetSlotOfSession)
            {
                int net = kv.Value;
                if (!MatchMembers.Contains(kv.Key) || LastMatchBuffer[net] == null || LeftArena[net]) continue;
                long quiet = now - LastMatchMs[net];
                if (quiet < QuietMs)
                {
                    if (HoldTold[net] != 0) Log.Info("LobbyNet: net slot " + net + " sends again");
                    HoldTold[net] = 0;
                    continue;
                }
                bool inSession = false;
                foreach (Member m in view.Members) inSession |= m.Slot == kv.Key;
                if (PlayerHold.Holds(inSession, false, quiet))
                {
                    NetLib.KeepPresent(net);
                    if (quiet < TellQuietMs || HoldTold[net] != 0) continue;
                    HoldTold[net] = 1;
                    Log.Info("LobbyNet: net slot " + net + "'s game stopped sending; keeping its place for up to " + PlayerHold.GraceMs / 1000 + " s");
                }
                else if (HoldTold[net] == 1)
                {
                    HoldTold[net] = 2;
                    Log.Info("LobbyNet: net slot " + net + " sent nothing for " + quiet / 1000 + " s" + (inSession ? "" : " and left the session") + "; the arena decides now");
                }
            }
        }

        private static readonly bool[] MissesFigure = new bool[NetLib.MaxSlots]; // back in the match, but not yet to be seen
        private static readonly bool[] WasAway = new bool[NetLib.MaxSlots];      // their game was out of the match since the last figure
        private static readonly int[] FigureTries = new int[NetLib.MaxSlots], FiguresMade = new int[NetLib.MaxSlots];
        private const int MostFigureTries = 300, MostFigures = 20;

        /// <summary>The player in net slot <paramref name="net"/> was gone and is back: they need a character again.</summary>
        internal static void NeedsFigure(int net)
        {
            MissesFigure[net] = true;
            FigureTries[net] = 0;
        }

        /// <summary>Characters of players who are gone go, and those of players who are back come (<see cref="MatchReturn.FigureOf"/>).</summary>
        private static void KeepFigures()
        {
            byte* arena = MatchArena.Object;
            if (arena == null || !NetPlayers.Available) return;
            foreach (KeyValuePair<int, int> kv in NetSlotOfSession)
            {
                int net = kv.Value;
                if (net < 1 || net >= 3 || !MatchMembers.Contains(kv.Key)) continue;
                byte* slot = NetLib.SlotA(net);
                switch (MatchReturn.FigureOf(arena, net, slot, NetPlayers.CharacterHandle(net), MissesFigure[net], WasAway[net]))
                {
                    case MatchReturn.Figure.Remove:
                        NetPlayers.RemoveCharacter(net);
                        TellGone(kv.Key, net);
                        break;
                    case MatchReturn.Figure.Create:
                        if (FigureTries[net] >= MostFigureTries || FiguresMade[net] >= MostFigures) break;
                        int cls = slot[MatchArena.BufClass];
                        uint handle = *(uint*)(slot + MatchArena.BufHandle);
                        if (!CharacterModels.IsLoaded(cls) || !NetPlayers.CreateCharacter(net, cls, handle))
                        {
                            if (++FigureTries[net] == MostFigureTries) Log.Warn("LobbyNet: net slot " + net + " can't be shown: the game makes no character of class " + cls);
                            break; // again next frame
                        }
                        MatchNet.RepairMatchPlayers(); // before this frame's read below, which puts it where its player is
                        MissesFigure[net] = WasAway[net] = false;
                        FigureTries[net] = 0;
                        FiguresMade[net]++;
                        PlayerSync.ShowRing(net);
                        Log.Info("LobbyNet: net slot " + net + " has a character again (" + CharacterModels.Describe(cls) + ", handle 0x" + handle.ToString("X") + ")");
                        break;
                }
            }
        }

        /// <summary>A seat of the running match now belongs to another session slot (its player came back in a new session).</summary>
        internal static void MoveMember(int oldSession, int newSession)
        {
            int net;
            if (oldSession == newSession || !NetSlotOfSession.TryGetValue(oldSession, out net)) return;
            NetSlotOfSession.Remove(oldSession);
            NetSlotOfSession[newSession] = net;
            MatchMembers.Remove(oldSession);
            MatchMembers.Add(newSession);
            Log.Info("LobbyNet: net slot " + net + " now follows session player " + newSession + " (was " + oldSession + ")");
        }

        private static void ForgetMatchBuffers()
        {
            for (int i = 0; i < NetLib.MaxSlots; i++)
            {
                LastMatchBuffer[i] = null;
                LastMatchMs[i] = 0;
                LeftArena[i] = MissesFigure[i] = WasAway[i] = false;
                HoldTold[i] = Passed[i] = FigureTries[i] = FiguresMade[i] = AwayFrames[i] = 0;
            }
            MemberNames.Clear();
        }

        /// <summary>The net slot of a session slot's player in the lobby, or -1.</summary>
        public static int NetSlotOf(int sessionSlot)
        {
            int net;
            return NetSlotOfSession.TryGetValue(sessionSlot, out net) ? net : -1;
        }

        /// <summary>
        /// At a match start: the other members (session slots, in player-number order) move to net slots 1..n,
        /// which the arena reads. Slots that change are cleared and refilled from the next buffers.
        /// </summary>
        public static void PlaceMatchMembers(IList<int> membersInOrder)
        {
            // remember the members: in the match they keep these slots through a pause in their packets
            ForgetMatchBuffers();
            MatchMembers.Clear();
            foreach (int session in membersInOrder) MatchMembers.Add(session);
            Dictionary<int, int> placed = MatchRoster.PlaceMembers(NetSlotOfSession, membersInOrder, NetLib.MaxSlots);
            bool changed = placed.Count != NetSlotOfSession.Count;
            foreach (KeyValuePair<int, int> kv in placed)
            {
                int old;
                if (!NetSlotOfSession.TryGetValue(kv.Key, out old) || old != kv.Value) changed = true;
            }
            if (!changed) return;
            for (int i = 1; i < NetLib.MaxSlots; i++) if (SlotInUse[i]) ClearSlot(i);
            NetSlotOfSession.Clear();
            foreach (KeyValuePair<int, int> kv in placed)
            {
                NetSlotOfSession[kv.Key] = kv.Value;
                Log.Info("LobbyNet: session player " + kv.Key + " -> net slot " + kv.Value + " (match)");
            }
        }

        /// <summary>The match is over (or never launched): back to the lobby flow, which rejoins if "online" is ticked.</summary>
        public static void MatchEnded(string why)
        {
            _hostBlockLogged = false;
            StyleSync.Reset();
            EffectSync.Reset();
            IntPtr lobby = CurrentLobby();
            if (lobby != IntPtr.Zero) *(uint*)((byte*)lobby + 0x58) &= ~1u; // the online bit MatchNet set at the start
            _loggedOnline = false;
            StopLibrary("match ended: " + why);
            ResetRemote();
            Rejoin.Reset();
        }

        private static readonly int[] LastSequence = new int[NetLib.MaxSlots];
        private static readonly int[] LastACount = new int[NetLib.MaxSlots];
        private const int HostBlock = 0x44, HostBlockBytes = 0x50;
        private static bool _hostBlockLogged;
        private static readonly bool[] RejectLogged = new bool[NetLib.MaxSlots];

        /// <summary>The buffer if its checked fields are in range (<see cref="PlayerSync.IsValidRemote(byte[])"/>), else null.</summary>
        private static byte[] Accept(int net, byte[] buffer, string channel)
        {
            if (buffer == null || PlayerSync.IsValidRemote(buffer)) return buffer;
            if (!RejectLogged[net])
            {
                RejectLogged[net] = true;
                Log.Info("LobbyNet: dropped a " + channel + " buffer for net slot " + net + " with out-of-range fields (further ones are not logged)");
            }
            return null;
        }

        private static bool _ghostWaitLogged;

        /// <summary>Ghost x offset from the real player, in the buffers' fixed point (1/100 unit).</summary>
        private const int GhostShift = 300;

        private static void WriteGhost(GameSnapshot g, byte[] localA, byte[] localB)
        {
            var a = (byte[])localA.Clone();
            var b = (byte[])localB.Clone();
            // Make the ghost a distinct "player": same character, its own nickname, a step to the side.
            const string suffix = "*";
            string nick = NetLib.ReadCString(b, 0x10, NetLib.ProfileBytes);
            if (nick.Length == 0) nick = NetLib.ReadCString(NetLib.Profile(0), NetLib.ProfileBytes);
            if (nick.Length == 0) nick = "Ghost";
            WriteName(a, 0x10, nick + suffix);
            WriteName(b, 0x10, nick + suffix);
            if (b[0x9B] == 0) b[0x9B] = ClassCode(g); // the lobby needs the class code to keep the player
            ShiftFixed(a, 0xF0, GhostShift); ShiftFixed(a, 0xFC, GhostShift);
            ShiftFixed(b, 0xF0, GhostShift); ShiftFixed(b, 0xFC, GhostShift);
            NetLib.Write(NetLib.SlotA(GhostSlot), a, NetLib.SlotBytes);
            NetLib.Write(NetLib.SlotB(GhostSlot), b, NetLib.SlotBytes);
            byte* profile = NetLib.Profile(GhostSlot);
            for (int i = 0; i < NetLib.ProfileBytes; i++) profile[i] = b[0x10 + i];
            NetLib.MarkReceived(GhostSlot);
            SlotInUse[GhostSlot] = true;
            if (_frames % 600 == 1)
                Log.Info(string.Format("LobbyNet ghost: nick {0} class={1} handle={2} pos=({3},{4},{5}) state={6} motion={7}",
                    NickState(nick), b[0x9B], BitConverter.ToInt32(b, 0x94), BitConverter.ToInt16(b, 0xF0), BitConverter.ToInt16(b, 0xF2),
                    BitConverter.ToInt16(b, 0xF4), b[0xC4], BitConverter.ToInt16(b, 0xE4)));
        }

        /// <summary>Adds to a 16-bit fixed-point field, saturating.</summary>
        private static void ShiftFixed(byte[] buf, int offset, int delta)
        {
            int v = BitConverter.ToInt16(buf, offset) + delta;
            short s = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, v));
            buf[offset] = (byte)s;
            buf[offset + 1] = (byte)(s >> 8);
        }

        /// <summary>The Mirage Arena class code the lobby expects in +0x9B (4 Ventus, 5 Aqua, 6 Terra).</summary>
        private static byte ClassCode(GameSnapshot g)
        {
            if (g.HasLocalPlayer)
            {
                int cls = *(ushort*)((byte*)g.LocalPlayer.Address + 0x33C);
                if (cls >= 1) return (byte)((cls - 1) % 3 + 4);
            }
            return (byte)(CharacterCode(g.LocalPlayer.Character) + 3);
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
            NetLib.ForgetGaps(i);
            SlotInUse[i] = false;
            RejectLogged[i] = false;
            Log.Info("LobbyNet: cleared net slot " + i);
        }

        private static void ResetRemote()
        {
            MatchMembers.Clear(); // no match any more: nobody keeps a net slot without sending
            ForgetMatchBuffers();
            if (NetSlotOfSession.Count == 0 && !SlotInUse[GhostSlot]) return;
            foreach (int net in NetSlotOfSession.Values) SlotInUse[net] = false;
            NetSlotOfSession.Clear();
            SlotInUse[GhostSlot] = false;
        }
    }
}
