using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using MirageNet.Core;
using MirageNet.Net;

namespace MirageNet.Game
{
    /// <summary>
    /// Mirage Link inside the game: everything the Mirage Link window does (see <see cref="LinkPanel"/>), in one of
    /// the game's own windows (a message box without buttons whose text MirageNet replaces), steered with the game's
    /// own buttons: Up/Down to choose, Confirm, Cancel to go back, Left/Right to change a value, L/R for steps of
    /// ten. Opens from the arena terminal (its reaction command asks "Terminal" or "Mirage Link", so any controller
    /// reaches it), with F9, or by holding Select (Back) where the game maps that button. Names and chat are typed on
    /// the keyboard while the game has the focus. Game thread only.
    /// </summary>
    public static unsafe class InGameLink
    {
        /// <summary>[UI] InGameLink: false turns the in-game Mirage Link off.</summary>
        public static bool Enabled = true;

        public static bool Available { get; private set; }
        public static bool IsOpen { get { return _handle != 0; } }

        /// <summary>The window is open, or was asked for and opens as soon as the game is free.</summary>
        public static bool Busy { get { return _handle != 0 || _requested != null; } }

        // the game's pad state (docs/RE-NOTES.md §15): PSP button bits, read through sub_1400ECD90 / sub_1400ECD40
        private const long RvaPadPressed = 0x8F64930, RvaPadEdge = 0x8F64934, RvaPadRepeat = 0x8F6493C, RvaPadLock = 0x8F6499C;
        private const long RvaConfirmButton = 0x8221C0, RvaCancelButton = 0x8221C4; // words (sub_140547C70 / C60)
        private const long RvaGameWindow = 0x110DE358;                               // the game's window (sub_14053ACD0)
        private const uint PadUp = 0x100010, PadDown = 0x400040, PadLeft = 0x800080, PadRight = 0x200020;
        private const uint PadL = 0x100, PadR = 0x200, PadSelect = 0x1;
        private const int HoldToOpenMs = 700, IgnoreInputMs = 300, RefreshMs = 250;
        private const int VkF9 = 0x78, VkBack = 0x08, VkReturn = 0x0D, VkEscape = 0x1B, VkShift = 0x10, VkCapital = 0x14;

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] private static extern short GetKeyState(int vk);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ToUnicode(uint vk, uint scan, byte[] state, StringBuilder buffer, int size, uint flags);

        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        private static LinkPanel _panel;
        private static int _handle;
        private static string _shown;
        private static long _ignoreUntilMs, _selectSinceMs = -1, _refreshedMs;
        private static bool _f9Down, _typing;
        private static readonly bool[] KeyDown = new bool[256];
        private static readonly byte[] KeyState = new byte[256];
        private static string[] _recent = new string[0];
        private static int _recentVersion = -1;
        private static string _requested;          // asked for elsewhere (the terminal): opens once the game is free
        private static long _requestedAtMs;
        private const uint KnownButtons = 0x00F000F0u | 0xF000u | 0x0300u | 0x0008u | 0x0001u;
        private static uint _seenButtons;
        private static MatchNet.Phase _matchPhase = MatchNet.Phase.Idle;

        /// <summary>Opens the window as soon as the game is free (game thread; the terminal's question closes first).</summary>
        public static void RequestOpen(string how)
        {
            _requested = how;
            _requestedAtMs = Clock.ElapsedMilliseconds;
        }

        public static void Install()
        {
            if (!GameUi.PanelAvailable) throw new InvalidOperationException("the game's window functions are not bound");
            Verify(0x0ECD90, "45 33 C0 66 44 3B 05 01 7C E7 08 41 8B C0 0F 44 05 8B 7B E7 08"); // edges: lock, pressed, edge
            Verify(0x0ECD40, "33 C0 66 3B 05 53 7C E7 08 0F 44 05 EC 7B E7 08 23 C1 C3");      // repeats
            Verify(0x547C70, "0F B7 05 49 A5 2D 00 C3");                                       // confirm button
            Verify(0x547C60, "0F B7 05 5D A5 2D 00 C3");                                       // cancel button
            Verify(0x53ACD0, "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 8B 3D 72 36 BA 10"); // window check
            Available = true;
            Log.Info("InGameLink: ready (the arena terminal, F9, or holding Select/Back opens Mirage Link in the game)");
        }

        /// <summary>Every frame on the game thread (after GameUi's own tick).</summary>
        public static void Tick(GameSnapshot g)
        {
            if (!Available) return;
            long now = Clock.ElapsedMilliseconds;
            bool focused = GetForegroundWindow() == *(IntPtr*)Native.Rva(RvaGameWindow);
            ushort padLock = *(ushort*)Native.Rva(RvaPadLock);
            uint pressed = padLock == 0 ? *(uint*)Native.Rva(RvaPadPressed) : 0;
            MatchNet.Phase phase = MatchNet.CurrentPhase;
            bool matchStarted = ClosesForMatch(_matchPhase, phase);
            _matchPhase = phase;

            // Which buttons the player's controller sends, once each: tells which ones could open the window.
            uint unknown = pressed & ~KnownButtons & ~_seenButtons;
            if (unknown != 0)
            {
                _seenButtons |= unknown;
                Log.Info("InGameLink: the controller sends button bit(s) 0x" + unknown.ToString("X") + ", which MirageNet does not use yet");
            }

            if (_handle == 0)
            {
                if (_requested != null)
                {
                    if (now - _requestedAtMs > 5000) _requested = null; // the game never became free
                    else if (Enabled && g.HasLocalPlayer && padLock == 0 && GameUi.Idle)
                    {
                        string how = _requested;
                        _requested = null;
                        Open(now, how);
                        return;
                    }
                }
                bool f9 = focused && (GetAsyncKeyState(VkF9) & 0x8000) != 0;
                bool f9Pressed = f9 && !_f9Down;
                _f9Down = f9;
                if ((pressed & PadSelect) != 0) { if (_selectSinceMs < 0) _selectSinceMs = now; }
                else _selectSinceMs = -1;
                bool held = _selectSinceMs >= 0 && now - _selectSinceMs >= HoldToOpenMs;
                if ((f9Pressed || held) && Enabled && g.HasLocalPlayer && padLock == 0 && GameUi.Idle) Open(now, f9Pressed ? "F9" : "Select");
                return;
            }

            if (!GameUi.PanelOpen(_handle))
            {
                Log.Info("InGameLink: the window closed");
                _handle = 0;
                _typing = false;
                _selectSinceMs = -1; // a Select still held must be released before it opens again
                _f9Down = true;
                return;
            }
            if (matchStarted)
            {
                Log.Info("InGameLink: closed for the match start");
                Close();
                return;
            }

            LinkState s = Snapshot();
            LinkAction a = default(LinkAction);
            if (now >= _ignoreUntilMs)
            {
                if (_panel.WantsKeyboard)
                {
                    if (!_typing) { StartTyping(); _typing = true; }
                    else if (focused) a = ReadKeyboard(now);
                }
                else
                {
                    _typing = false;
                    a = ReadPad(s, pressed, padLock);
                }
            }
            if (a.Command != LinkCommand.None) Execute(a, s);
            if (_handle == 0) return;

            if (a.Command != LinkCommand.None || now - _refreshedMs >= RefreshMs || _shown == null)
            {
                _refreshedMs = now;
                string text = _panel.Render(s);
                if (text != _shown)
                {
                    _shown = text;
                    GameUi.SetPanelText(_handle, GameUi.PanelBody, text);
                }
            }
        }

        /// <summary>
        /// True when a match starts (or its arena appears) between two ticks: an open window closes then, since it
        /// keeps the player stopped and the arena loads. A window opened during the match stays.
        /// </summary>
        public static bool ClosesForMatch(MatchNet.Phase was, MatchNet.Phase now)
        {
            return now != was && (now == MatchNet.Phase.Starting || now == MatchNet.Phase.Launched);
        }

        /// <summary>A failure in the tick turns the in-game Mirage Link off (the window keeps working).</summary>
        public static void Fail(Exception ex)
        {
            Available = false;
            Log.Error("InGameLink: turned off after an error (the Mirage Link window still works)", ex);
            try { if (_handle != 0) GameUi.ClosePanel(_handle); } catch { }
            _handle = 0;
        }

        private static void Open(long now, string how)
        {
            _panel = new LinkPanel();
            _panel.SetAddress(Mod.Settings == null ? "" : Mod.Settings.GetString("Network.LastAddress", ""), NetService.LanPort);
            LinkState s = Snapshot();
            string text = _panel.Render(s);
            _handle = GameUi.OpenPanel(text);
            if (_handle == 0) { _selectSinceMs = -1; return; }
            _shown = text;
            _refreshedMs = now;
            _ignoreUntilMs = now + IgnoreInputMs; // the button that opened it must not choose anything
            _selectSinceMs = -1;
            _typing = false;
            GameUi.SetPanelText(_handle, GameUi.PanelTitle, "MIRAGE LINK");
            Log.Info("InGameLink: opened with " + how);
        }

        private static void Close()
        {
            GameUi.ClosePanel(_handle);
            _handle = 0;
            _typing = false;
            _selectSinceMs = -1;
            _f9Down = true;
        }

        // ------------------------------------------------------------------ input

        private static LinkAction ReadPad(LinkState s, uint pressed, ushort padLock)
        {
            if (padLock != 0) return default(LinkAction);
            uint edge = pressed & *(uint*)Native.Rva(RvaPadEdge);
            uint repeat = *(uint*)Native.Rva(RvaPadRepeat);
            uint confirm = *(ushort*)Native.Rva(RvaConfirmButton), cancel = *(ushort*)Native.Rva(RvaCancelButton);
            if ((edge & cancel) != 0) return _panel.Cancel();
            if ((edge & confirm) != 0) return _panel.Confirm(s);
            if ((repeat & PadUp) != 0) return _panel.Up(s);
            if ((repeat & PadDown) != 0) return _panel.Down(s);
            if ((repeat & PadLeft) != 0) return _panel.Side(s, -1);
            if ((repeat & PadRight) != 0) return _panel.Side(s, 1);
            if ((repeat & PadL) != 0) _panel.Shoulder(-1);
            else if ((repeat & PadR) != 0) _panel.Shoulder(1);
            return default(LinkAction);
        }

        /// <summary>Keys already down when typing starts don't type.</summary>
        private static void StartTyping()
        {
            for (int vk = 0; vk < 256; vk++) KeyDown[vk] = (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        /// <summary>The keyboard while text is typed: edges of every key, turned into characters by the layout.</summary>
        private static LinkAction ReadKeyboard(long now)
        {
            LinkAction a = default(LinkAction);
            bool shift = (GetAsyncKeyState(VkShift) & 0x8000) != 0;
            bool caps = (GetKeyState(VkCapital) & 1) != 0;
            for (int vk = 8; vk < 256; vk++)
            {
                if (vk == VkShift || (vk >= 0x10 && vk <= 0x12) || (vk >= 0xA0 && vk <= 0xA5)) continue; // modifiers
                bool down = (GetAsyncKeyState(vk) & 0x8000) != 0;
                bool pressedNow = down && !KeyDown[vk];
                KeyDown[vk] = down;
                if (!pressedNow) continue;
                if (vk == VkReturn) { a = _panel.TypedEnter(); _ignoreUntilMs = now + IgnoreInputMs; break; }
                if (vk == VkEscape) { _panel.Cancel(); _ignoreUntilMs = now + IgnoreInputMs; break; }
                if (vk == VkBack) { _panel.Backspace(); continue; }
                char c = Translate(vk, shift, caps);
                if (c != '\0') _panel.Typed(c);
            }
            return a;
        }

        private static char Translate(int vk, bool shift, bool caps)
        {
            Array.Clear(KeyState, 0, KeyState.Length);
            if (shift) KeyState[VkShift] = 0x80;
            if (caps) KeyState[VkCapital] = 1;
            var buffer = new StringBuilder(4);
            int n = ToUnicode((uint)vk, MapVirtualKey((uint)vk, 0), KeyState, buffer, buffer.Capacity, 4); // 4: keep dead-key state
            return n == 1 ? buffer[0] : '\0';
        }

        // ------------------------------------------------------------------ actions (the same calls as the window)

        private static void Execute(LinkAction a, LinkState s)
        {
            string session = NetService.Local.Name + "'s Mirage Arena";
            switch (a.Command)
            {
                case LinkCommand.Close:
                    Close();
                    break;
                case LinkCommand.HostSteamFriends:
                case LinkCommand.HostSteamPublic:
                    bool open = a.Command == LinkCommand.HostSteamPublic;
                    NetService.Enqueue(() => NetService.HostSteam(session, open));
                    Said("host on Steam (" + (open ? "public" : "friends only") + ")");
                    _panel = Home();
                    break;
                case LinkCommand.HostLan:
                    NetService.Enqueue(() => NetService.HostLan(session));
                    Said("host on the LAN");
                    _panel = Home();
                    break;
                case LinkCommand.SetRoom:
                    int room = a.Value;
                    NetService.Enqueue(() => NetService.MaxPlayers = room);
                    Mod.SaveSetting("Network.MaxPlayers", room.ToString());
                    Said("room for " + room + " players in the next session");
                    break;
                case LinkCommand.RefreshSteam:
                    NetService.Enqueue(NetService.RefreshSteamLobbies);
                    break;
                case LinkCommand.ScanLan:
                    NetService.Enqueue(NetService.ScanLan);
                    break;
                case LinkCommand.JoinSteam:
                    ulong id = a.Id;
                    NetService.Enqueue(() => NetService.JoinSteam(id));
                    Said("join a Steam lobby");
                    _panel = Home();
                    break;
                case LinkCommand.JoinAddress:
                    string host = a.Host;
                    int port = a.Port;
                    NetService.Enqueue(() => NetService.JoinUdp(host, port));
                    string saved = AddressToSave(host, port);
                    if (saved != null) Mod.SaveSetting("Network.LastAddress", saved);
                    Said("join by address");
                    _panel = Home();
                    break;
                case LinkCommand.Invite:
                    NetService.Enqueue(NetService.InviteSteamFriends);
                    Said("invite Steam friends");
                    break;
                case LinkCommand.Leave:
                    NetService.Enqueue(() => NetService.LeaveSession("left"));
                    Said("leave the session");
                    break;
                case LinkCommand.CreateMatch:
                    MatchNet.RequestMatch(a.Settings);
                    Said("recruit for a " + MatchWire.What(a.Settings) + (MatchWire.HasPresetDecks(a.Settings) ? " with preset decks" : ""));
                    Close();
                    break;
                case LinkCommand.JoinMatch:
                    MatchNet.RequestJoin(a.Value);
                    Said("join a match");
                    Close(); // the join asks and tells in the game's own windows
                    break;
                case LinkCommand.LeaveMatch:
                    Said("leave the match");
                    Close();
                    MatchNet.LeaveMatch();
                    break;
                case LinkCommand.SetCharacter:
                    byte character = (byte)a.Value;
                    bool ready = s.Ready;
                    NetService.Enqueue(() => NetService.UpdateSelf(character, ready));
                    Mod.SaveSetting("General.Character", LinkPanel.CharacterName(character));
                    Said("character " + LinkPanel.CharacterName(character));
                    break;
                case LinkCommand.SetReady:
                    byte current = s.Character;
                    bool want = a.Value != 0;
                    NetService.Enqueue(() => NetService.UpdateSelf(current, want));
                    Said(want ? "ready" : "not ready");
                    break;
                case LinkCommand.Say:
                    string line = a.Text;
                    NetService.Enqueue(() => NetService.SendChat(line));
                    Said("chat line sent (" + line.Length + " characters)");
                    break;
                case LinkCommand.SetName:
                    string name = a.Text;
                    NetService.Enqueue(() => NetService.Local.Name = name);
                    Mod.SaveSetting("General.PlayerName", name);
                    Said("name changed (" + name.Length + " characters)");
                    break;
                case LinkCommand.ToggleOnline:
                    LobbyNet.WantOnline = !LobbyNet.WantOnline;
                    Said("go online without a session " + (LobbyNet.WantOnline ? "on" : "off"));
                    break;
                case LinkCommand.ToggleGhost:
                    LobbyNet.GhostTest = !LobbyNet.GhostTest;
                    Said("ghost self-test " + (LobbyNet.GhostTest ? "on" : "off"));
                    break;
                case LinkCommand.ToggleSync:
                    PlayerSync.Enabled = !PlayerSync.Enabled;
                    Said("PSP movement sync " + (PlayerSync.Enabled ? "on" : "off"));
                    break;
            }
        }

        /// <summary>
        /// The address a join saves as [Network] LastAddress, or null when the address page could not read it back (a
        /// LAN reply can name port 0): the last good address is kept then.
        /// </summary>
        public static string AddressToSave(string host, int port)
        {
            string text = host + ":" + port;
            int[] fields;
            return LinkPanel.TryParseAddress(text, port, out fields) ? text : null;
        }

        /// <summary>After a host or join the main page shows how it goes.</summary>
        private static LinkPanel Home()
        {
            var p = new LinkPanel();
            p.SetAddress(_panel.AddressText, NetService.LanPort);
            return p;
        }

        /// <summary>Logs a choice (never names or chat text: players share their logs).</summary>
        private static void Said(string what) { Log.Info("InGameLink: " + what); }

        // ------------------------------------------------------------------ what the panel shows

        private static LinkState Snapshot()
        {
            NetView v = NetService.View;
            var s = new LinkState
            {
                Name = NetService.Local.Name,
                Character = NetService.Local.Character >= 1 && NetService.Local.Character <= 3 ? NetService.Local.Character : (byte)2,
                CharacterKnown = NetService.CharacterKnown,
                InSession = v.InSession,
                IsHost = v.IsHost,
                SteamSession = v.SteamLobby != 0,
                SteamEnabled = NetService.SteamEnabled,
                SteamReady = v.SteamReady,
                SteamBusy = v.SteamBusy,
                Scanning = v.Scanning,
                CanJoinMatch = MatchNet.CanJoin,
                InMatch = MatchNet.CanLeave,
                HostsMatch = MatchNet.IsHost,
                NoWayBack = MatchNet.IsVersus,
                MatchStatus = MatchNet.Installed ? MatchNet.Status : "",
                LobbyAvailable = LobbyNet.Installed,
                VersusAvailable = VersusMatch.Installed,
                Online = LobbyNet.WantOnline,
                Ghost = LobbyNet.GhostTest,
                Sync = PlayerSync.Enabled,
                LanPort = NetService.LanPort,
                Room = v.InSession ? v.MaxPlayers : NetService.MaxPlayers,
            };
            var players = new List<LinkPlayer>();
            foreach (Member m in v.Members)
            {
                if (m.Slot == v.LocalSlot) s.Ready = m.Ready;
                players.Add(new LinkPlayer
                {
                    Number = m.Slot + 1,
                    Name = GameUi.Name(m.Name),
                    Character = LinkPanel.CharacterName(m.Character),
                    Ping = m.Slot == v.LocalSlot && v.IsHost ? "host" : m.PingMs < 0 ? "ping ?" : m.PingMs + " ms",
                    Ready = m.Ready,
                    You = m.Slot == v.LocalSlot,
                    Host = m.Slot == 0,
                    Where = PresenceCodec.Describe(m.LastState),
                });
            }
            s.Players = players.ToArray();
            if (v.InSession)
            {
                LinkPlayer host = players.Find(p => p.Host);
                s.Status = LinkPanel.ShortStatus(v.Joined, v.IsHost, v.TransportName, host == null ? null : host.Name);
            }
            s.SteamLobbies = NetService.SteamLobbies.OrderBy(l => l.Compatible ? 0 : 1)
                .Select(l => new LinkSession { Label = l.ToString(), Joinable = l.Compatible, Reason = l.Reason, Id = l.Id }).ToArray();
            s.LanSessions = NetService.LanHosts.OrderBy(h => h.Compatible ? 0 : 1)
                .Select(h => new LinkSession { Label = h.ToString(), Joinable = h.Compatible, Reason = h.Reason, Host = h.EndPoint.Address.ToString(), Port = h.EndPoint.Port }).ToArray();

            // another player's match to join, as the window's "Join arena match" button picks it
            MatchNet.Recruitment pick = MatchNet.Offer(v.LocalSlot);
            if (pick != null)
                foreach (Member m in v.Members)
                    if (m.Slot == pick.Slot) { s.OfferSlot = pick.Slot; s.OfferName = GameUi.Name(m.Name); s.OfferRejoin = pick.Running; s.OfferWhat = MatchWire.What(pick.Settings); }

            int version;
            string[] lines = NetService.RecentLines(out version);
            if (version != _recentVersion) { _recentVersion = version; _recent = lines; }
            s.Recent = _recent;
            return s;
        }

        private static void Verify(long rva, string expected)
        {
            string[] parts = expected.Split(' ');
            byte* p = (byte*)Native.Rva(rva);
            for (int i = 0; i < parts.Length; i++)
                if (p[i] != Convert.ToByte(parts[i], 16)) throw new InvalidOperationException("code at RVA 0x" + rva.ToString("X") + " does not match");
        }
    }
}
