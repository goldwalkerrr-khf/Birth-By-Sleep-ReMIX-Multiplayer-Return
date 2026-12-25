using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using MirageNet.Core;
using MirageNet.Game;
using MirageNet.Net;

namespace MirageNet.UI
{
    /// <summary>
    /// "Mirage Link": the companion window for hosting and joining sessions (Steam / LAN / direct IP), the player
    /// list, chat and diagnostics. Runs on its own UI thread; Ctrl+F12 shows or hides it from inside the game.
    /// </summary>
    public sealed class LinkWindow : Form
    {
        private const int WmHotkey = 0x0312;
        private const int HotkeyId = 0x4D4E;
        private const uint ModControl = 0x2, ModNoRepeat = 0x4000;
        private const uint VkF12 = 0x7B;
        private const uint VkF11 = 0x7A;

        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private static LinkWindow _instance;

        private readonly TextBox _name = new TextBox();
        private readonly ComboBox _character = new ComboBox();
        private readonly CheckBox _ready = new CheckBox();
        private readonly TabControl _tabs = new TabControl();
        private readonly ListBox _steamList = new ListBox();
        private readonly ListBox _lanList = new ListBox();
        private readonly TextBox _sessionName = new TextBox();
        private readonly TextBox _directAddress = new TextBox();
        private readonly Label _steamStatus = new Label();
        private readonly Label _sessionStatus = new Label();
        private readonly ListView _players = new ListView();
        private readonly TextBox _log = new TextBox();
        private readonly TextBox _chatInput = new TextBox();
        private readonly Label _gameStatus = new Label();
        private readonly CheckBox _lobbyOnline = new CheckBox();
        private readonly CheckBox _ghostTest = new CheckBox();
        private readonly CheckBox _playerSync = new CheckBox();
        private readonly Label _lobbyStatus = new Label();
        private readonly Button _joinMatch = new Button();
        private readonly Label _matchStatus = new Label();
        private readonly Label _arenaStatus = new Label();
        private readonly ToolTip _tips = new ToolTip();
        private int _joinMatchSlot = -1;
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        private readonly bool _startVisible;
        private List<LobbyInfo> _shownLobbies;
        private List<LanHostInfo> _shownLan;
        private bool _syncing;   // SyncSelf is setting the controls: don't send them back
        private string _shownRosterKey = "";
        private bool _nameEdited;

        public static void Launch(bool visible)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    try { Application.EnableVisualStyles(); } catch { }
                    _instance = new LinkWindow(visible);
                    Application.Run(_instance);
                }
                catch (Exception ex)
                {
                    Log.Error("Mirage Link window crashed", ex);
                }
            });
            thread.Name = "MirageNet.UI";
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        private LinkWindow(bool startVisible)
        {
            _startVisible = startVisible;
            Text = Sandbox.IsTestInstance
                ? "Mirage Link [TEST INSTANCE " + Sandbox.Instance + "] — MirageNet " + Mod.Version + "  (Ctrl+F11 to show/hide)"
                : "Mirage Link — MirageNet " + Mod.Version + "  (Ctrl+F12 to show/hide)";
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi; // follow Windows display scaling
            Font = new Font("Segoe UI", 10f);
            ClientSize = new Size(960, 840);
            MinimumSize = new Size(820, 740);
            StartPosition = FormStartPosition.Manual;
            Location = new Point(40, 40);
            BuildLayout();
            _timer.Interval = 200;
            _timer.Tick += (s, e) => Refresh_();
            _timer.Start();
        }

        protected override bool ShowWithoutActivation { get { return true; } } // never steal focus from the game

        protected override void SetVisibleCore(bool value)
        {
            if (!IsHandleCreated)
            {
                CreateHandle();
                if (!_startVisible) value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            uint key = Sandbox.IsTestInstance ? VkF11 : VkF12;
            if (!RegisterHotKey(Handle, HotkeyId, ModControl | ModNoRepeat, key))
                Log.Warn("Could not register the Mirage Link hotkey (another program uses it)");
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmHotkey && m.WParam.ToInt32() == HotkeyId)
            {
                if (Visible) Hide();
                else { Show(); Activate(); }
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true; // the game keeps running; just hide
                Hide();
                return;
            }
            UnregisterHotKey(Handle, HotkeyId);
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------------ layout

        private void BuildLayout()
        {
            // Every section sizes itself (AutoSize rows) or shares what is left (percent rows), so nothing is clipped at
            // any window size or display scaling.
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(8) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // you
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 36));    // connect
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 34));    // session
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Mirage Arena
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 30));    // chat
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // game
            Controls.Add(root);

            // Row 0: identity
            var identity = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            identity.Controls.Add(MakeLabel("Name"));
            _name.Width = 180;
            _name.Text = NetService.Local.Name;
            _name.KeyPress += (s, e) => _nameEdited = true;
            _name.Leave += (s, e) =>
            {
                string n = _name.Text.Trim();
                if (n.Length == 0) return;
                NetService.Enqueue(() => NetService.Local.Name = n);
                // Only a name the player typed: the Steam name shown by default stays "empty = Steam name" in the file.
                if (_nameEdited) Mod.SaveSetting("General.PlayerName", n);
            };
            identity.Controls.Add(_name);
            identity.Controls.Add(MakeLabel("Character"));
            _character.DropDownStyle = ComboBoxStyle.DropDownList;
            _character.Items.AddRange(new object[] { "Terra", "Ventus", "Aqua" });
            _character.SelectedIndex = Math.Max(0, NetService.Local.Character - 1);
            _character.SelectedIndexChanged += (s, e) =>
            {
                if (_syncing) return;
                PushSelf();
                Mod.SaveSetting("General.Character", ((Character)(_character.SelectedIndex + 1)).ToString());
            };
            identity.Controls.Add(_character);
            _ready.Text = "Ready";
            _ready.AutoSize = true;
            _ready.Margin = new Padding(12, 6, 0, 0);
            _ready.CheckedChanged += (s, e) => { if (!_syncing) PushSelf(); };
            identity.Controls.Add(_ready);
            root.Controls.Add(identity, 0, 0);

            // Row 1: connect tabs
            _tabs.Dock = DockStyle.Fill;
            _tabs.TabPages.Add(BuildSteamTab());
            _tabs.TabPages.Add(BuildLanTab());
            _tabs.TabPages.Add(BuildDirectTab());
            root.Controls.Add(_tabs, 0, 1);

            // Row 2: session + players
            var sessionBox = new GroupBox { Text = "Session", Dock = DockStyle.Fill };
            var sessionTop = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            _sessionStatus.AutoSize = true;
            _sessionStatus.Margin = new Padding(0, 7, 12, 0);
            _sessionStatus.Text = "Not connected";
            sessionTop.Controls.Add(_sessionStatus);
            sessionTop.Controls.Add(MakeButton("Leave", () => NetService.Enqueue(() => NetService.LeaveSession("left"))));
            _players.Dock = DockStyle.Fill;
            _players.View = View.Details;
            _players.FullRowSelect = true;
            _players.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _players.Columns.Add("#", 36);
            _players.Columns.Add("Name", 170);
            _players.Columns.Add("Character", 90);
            _players.Columns.Add("Ping", 70);
            _players.Columns.Add("Ready", 60);
            _players.Columns.Add("Location", 400);
            sessionBox.Controls.Add(_players);
            sessionBox.Controls.Add(sessionTop);
            root.Controls.Add(sessionBox, 0, 2);

            // Row 3: Mirage Arena - what the lobby and a match are doing, in plain words; the joining itself happens
            // in the game (the centre circle), the button is a fallback.
            var arenaBox = new GroupBox { Text = "Mirage Arena", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var arena = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            _arenaStatus.AutoSize = true;
            _arenaStatus.Margin = new Padding(3, 4, 3, 2);
            _arenaStatus.Font = new Font(Font, FontStyle.Bold);
            arena.Controls.Add(_arenaStatus);
            _matchStatus.AutoSize = true;
            _matchStatus.Margin = new Padding(3, 2, 3, 4);
            arena.Controls.Add(_matchStatus);
            var arenaButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            _joinMatch.Text = "Join a match";
            _joinMatch.AutoSize = true;
            _joinMatch.Enabled = false;
            _joinMatch.Click += (s, e) =>
            {
                if (MatchNet.CanLeave) LeaveMatch();
                else if (_joinMatchSlot >= 0) MatchNet.RequestJoin(_joinMatchSlot);
            };
            arenaButtons.Controls.Add(_joinMatch);
            arena.Controls.Add(arenaButtons);
            var testing = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 0) };
            testing.Controls.Add(new Label { Text = "Testing:", AutoSize = true, Margin = new Padding(3, 6, 3, 0), ForeColor = SystemColors.GrayText });
            _lobbyOnline.Text = "Go online without a session";
            _lobbyOnline.AutoSize = true;
            _lobbyOnline.Margin = new Padding(6, 4, 0, 0);
            _lobbyOnline.CheckedChanged += (s, e) => LobbyNet.WantOnline = _lobbyOnline.Checked;
            testing.Controls.Add(_lobbyOnline);
            _ghostTest.Text = "Ghost self-test";
            _ghostTest.AutoSize = true;
            _ghostTest.Margin = new Padding(8, 4, 0, 0);
            _ghostTest.CheckedChanged += (s, e) => LobbyNet.GhostTest = _ghostTest.Checked;
            testing.Controls.Add(_ghostTest);
            _playerSync.Text = "PSP movement sync";
            _playerSync.AutoSize = true;
            _playerSync.Checked = PlayerSync.Enabled;
            _playerSync.Margin = new Padding(8, 4, 0, 0);
            _playerSync.CheckedChanged += (s, e) => PlayerSync.Enabled = _playerSync.Checked;
            testing.Controls.Add(_playerSync);
            _lobbyStatus.AutoSize = true;
            _lobbyStatus.Margin = new Padding(12, 6, 0, 0);
            _lobbyStatus.ForeColor = SystemColors.GrayText;
            testing.Controls.Add(_lobbyStatus);
            arena.Controls.Add(testing);
            arenaBox.Controls.Add(arena);
            root.Controls.Add(arenaBox, 0, 3);
            _tips.SetToolTip(_lobbyOnline, "For tests with one copy of the game (ghost test). While you are connected to other players the lobby goes online by itself.");
            _tips.SetToolTip(_joinMatch, "You can also join in the game: walk into the lit centre circle of the lobby.");

            // Row 4: log + chat
            var chatBox = new GroupBox { Text = "Chat and events", Dock = DockStyle.Fill };
            _log.Multiline = true;
            _log.ReadOnly = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.Dock = DockStyle.Fill;
            _log.BackColor = SystemColors.Window;
            var chatRow = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2 };
            chatRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            chatRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _chatInput.Dock = DockStyle.Fill;
            _chatInput.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { SendChat(); e.SuppressKeyPress = true; }
            };
            chatRow.Controls.Add(_chatInput, 0, 0);
            chatRow.Controls.Add(MakeButton("Send", SendChat), 1, 0);
            chatBox.Controls.Add(_log);
            chatBox.Controls.Add(chatRow);
            root.Controls.Add(chatBox, 0, 4);

            // Row 5: game status
            _gameStatus.AutoSize = true;
            _gameStatus.Margin = new Padding(3, 4, 3, 0);
            root.Controls.Add(_gameStatus, 0, 5);
        }

        private TabPage BuildSteamTab()
        {
            var page = new TabPage("Online (Steam)");
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            buttons.Controls.Add(MakeLabel("Session name"));
            _sessionName.Width = 170;
            _sessionName.Text = NetService.Local.Name + "'s Mirage Arena";
            buttons.Controls.Add(_sessionName);
            buttons.Controls.Add(MakeButton("Host (friends only)", () => { string n = SessionNameText(); NetService.Enqueue(() => NetService.HostSteam(n, false)); }));
            buttons.Controls.Add(MakeButton("Host (public)", () => { string n = SessionNameText(); NetService.Enqueue(() => NetService.HostSteam(n, true)); }));
            buttons.Controls.Add(MakeButton("Invite friends", () => NetService.Enqueue(NetService.InviteSteamFriends)));
            buttons.Controls.Add(MakeButton("Refresh public lobbies", () => NetService.Enqueue(NetService.RefreshSteamLobbies)));
            buttons.Controls.Add(MakeButton("Join selected", () =>
            {
                var lobby = _steamList.SelectedItem as LobbyInfo;
                if (lobby == null) { Append("Select a lobby first (or accept a friend's Steam invite)."); return; }
                if (!ConfirmJoin(lobby.Reason)) return;
                ulong id = lobby.Id;
                NetService.Enqueue(() => NetService.JoinSteam(id));
            }));
            _steamStatus.Dock = DockStyle.Bottom;
            _steamStatus.AutoSize = true;
            _steamList.Dock = DockStyle.Fill;
            _steamList.DrawMode = DrawMode.OwnerDrawVariable;
            _steamList.MeasureItem += MeasureSessionRow;
            _steamList.DrawItem += DrawSessionRow;
            page.Controls.Add(_steamList);
            page.Controls.Add(_steamStatus);
            page.Controls.Add(buttons);
            return page;
        }

        private TabPage BuildLanTab()
        {
            var page = new TabPage("LAN");
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            buttons.Controls.Add(MakeButton("Host on LAN", () => { string n = SessionNameText(); NetService.Enqueue(() => NetService.HostLan(n)); }));
            buttons.Controls.Add(MakeButton("Scan", () => NetService.Enqueue(NetService.ScanLan)));
            buttons.Controls.Add(MakeButton("Join selected", () =>
            {
                var host = _lanList.SelectedItem as LanHostInfo;
                if (host == null) { Append("Scan, then select a session first."); return; }
                if (!ConfirmJoin(host.Reason)) return;
                string address = host.EndPoint.Address.ToString();
                int port = host.EndPoint.Port;
                NetService.Enqueue(() => NetService.JoinUdp(address, port));
            }));
            _lanList.Dock = DockStyle.Fill;
            _lanList.DrawMode = DrawMode.OwnerDrawVariable;
            _lanList.MeasureItem += MeasureSessionRow;
            _lanList.DrawItem += DrawSessionRow;
            page.Controls.Add(_lanList);
            page.Controls.Add(buttons);
            return page;
        }

        private TabPage BuildDirectTab()
        {
            var page = new TabPage("Direct IP");
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            panel.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(860, 0),
                Text = "Host: click \"Host on LAN\" (LAN tab). Internet players then connect to your public IP; forward UDP port " +
                       NetService.LanPort + " on your router. Steam hosting needs no port forwarding.\r\nJoin: enter the host's address (IP or IP:port).",
            });
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            _directAddress.Width = 260;
            _directAddress.Text = "127.0.0.1:" + NetService.LanPort;
            row.Controls.Add(_directAddress);
            row.Controls.Add(MakeButton("Connect", () =>
            {
                string text = _directAddress.Text.Trim();
                string host = text;
                int port = NetService.LanPort;
                int colon = text.LastIndexOf(':');
                if (colon > 0 && text.IndexOf(':') == colon)
                {
                    host = text.Substring(0, colon);
                    if (!int.TryParse(text.Substring(colon + 1), out port) || !NetService.IsValidPort(port))
                    {
                        Append("Invalid port in \"" + text + "\" (use a port from 1 to 65535)");
                        return;
                    }
                }
                NetService.Enqueue(() => NetService.JoinUdp(host, port));
            }));
            panel.Controls.Add(row);
            page.Controls.Add(panel);
            return page;
        }

        private static Label MakeLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(6, 7, 3, 0) };
        }

        private static Button MakeButton(string text, Action onClick)
        {
            var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 2, 6, 2) };
            b.Click += (s, e) => onClick();
            return b;
        }

        /// <summary>Session rows as tall as the list's font needs (a fixed owner-draw height overlapped the text).</summary>
        private static void MeasureSessionRow(object sender, MeasureItemEventArgs e)
        {
            e.ItemHeight = TextRenderer.MeasureText(e.Graphics, "Ag", ((ListBox)sender).Font).Height + 6;
        }

        /// <summary>Session rows: the ones that can't be joined are greyed (their text says why).</summary>
        private static void DrawSessionRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            object item = ((ListBox)sender).Items[e.Index];
            var lobby = item as LobbyInfo;
            var lan = item as LanHostInfo;
            bool joinable = lobby != null ? lobby.Compatible : lan == null || lan.Compatible;
            e.DrawBackground();
            Color color = (e.State & DrawItemState.Selected) != 0 ? SystemColors.HighlightText : joinable ? e.ForeColor : SystemColors.GrayText;
            TextRenderer.DrawText(e.Graphics, item.ToString(), e.Font, e.Bounds, color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            e.DrawFocusRectangle();
        }

        /// <summary>Joining a session that looks incompatible is allowed (the host's check is the real answer), after a warning.</summary>
        private bool ConfirmJoin(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return true;
            return MessageBox.Show(this, "This session can't be joined from here: " + reason + ".\r\n\r\nTry anyway? The host checks again and will most likely refuse.",
                "Mirage Link", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        // ------------------------------------------------------------------ behaviour

        private string SessionNameText()
        {
            string n = _sessionName.Text.Trim();
            return n.Length > 0 ? n : "Mirage Arena";
        }

        private void PushSelf()
        {
            byte character = (byte)(_character.SelectedIndex + 1);
            bool ready = _ready.Checked;
            NetService.Enqueue(() => NetService.UpdateSelf(character, ready));
        }

        private void SendChat()
        {
            string text = _chatInput.Text.Trim();
            if (text.Length == 0) return;
            _chatInput.Clear();
            NetService.Enqueue(() => NetService.SendChat(text));
        }

        private void Append(string line)
        {
            if (_log.TextLength > 60000) _log.Text = _log.Text.Substring(_log.TextLength - 30000);
            _log.AppendText(line + Environment.NewLine);
        }

        private void Refresh_()
        {
            string line;
            int budget = 50;
            while (budget-- > 0 && NetService.TryDequeueUiLine(out line)) Append(line);

            NetView v = NetService.View;
            _sessionStatus.Text = v.InSession ? v.Status : "Not connected";
            // Adopt the Steam persona name once Steam is up, unless the user typed a name.
            string currentName = NetService.Local.Name;
            if (!_nameEdited && !_name.Focused && _name.Text != currentName)
            {
                string oldDefault = _name.Text + "'s Mirage Arena";
                _name.Text = currentName;
                if (_sessionName.Text == oldDefault) _sessionName.Text = currentName + "'s Mirage Arena";
            }
            _steamStatus.Text = !NetService.SteamEnabled ? "Steam networking disabled in MirageNet.ini"
                : v.SteamReady ? (v.SteamLobby != 0 ? "In Steam lobby " + v.SteamLobby : "Steam ready") + (v.SteamBusy ? " (working...)" : "")
                : "Waiting for Steam (start the game through Steam)";

            List<LobbyInfo> lobbies = NetService.SteamLobbies;
            if (!ReferenceEquals(lobbies, _shownLobbies))
            {
                _shownLobbies = lobbies;
                _steamList.Items.Clear();
                foreach (LobbyInfo l in lobbies.OrderBy(x => x.Compatible ? 0 : 1)) _steamList.Items.Add(l); // joinable first
            }
            List<LanHostInfo> lan = NetService.LanHosts;
            if (!ReferenceEquals(lan, _shownLan))
            {
                _shownLan = lan;
                _lanList.Items.Clear();
                foreach (LanHostInfo h in lan.OrderBy(x => x.Compatible ? 0 : 1)) _lanList.Items.Add(h); // joinable first
            }

            UpdatePlayers(v);
            SyncSelf(v);
            _lobbyOnline.Enabled = LobbyNet.Installed;
            _ghostTest.Enabled = LobbyNet.Installed;
            _playerSync.Enabled = LobbyNet.Installed;
            if (_lobbyOnline.Checked != LobbyNet.WantOnline) _lobbyOnline.Checked = LobbyNet.WantOnline; // unticked after an error
            string arenaText = LobbyNet.Installed ? LobbyNet.Summary : "Mirage Arena networking is unavailable on this game build.";
            if (_arenaStatus.Text != arenaText) _arenaStatus.Text = arenaText;
            string lobbyText = LobbyNet.Installed ? "(" + LobbyNet.Status + ")" : "";
            if (LobbyNet.LastError.Length > 0) lobbyText += "  last error: " + LobbyNet.LastError;
            if (_lobbyStatus.Text != lobbyText) _lobbyStatus.Text = lobbyText;
            UpdateMatch(v);

            GameSnapshot g = GameState.Latest;
            string game = GameBuild.IsSupported ? "Game: " + (g.HasLocalPlayer
                    ? string.Format("{0}, {1} at ({2:0}, {3:0}, {4:0})", g.WorldText, g.LocalPlayer.Character, g.LocalPlayer.X, g.LocalPlayer.Y, g.LocalPlayer.Z)
                    : g.WorldText + ", no player object (menu or loading)")
                  + string.Format("   |   {0:0} fps{1}", FrameHook.FramesPerSecond, Research.Enabled ? "   |   research mode on" : "")
                : (GameBuild.Description ?? "Game build not checked");
            _gameStatus.Text = game;
        }

        /// <summary>
        /// The in-game Mirage Link changes the character and ready too: follow them here, so the window never sends
        /// back an old choice.
        /// </summary>
        private void SyncSelf(NetView v)
        {
            _syncing = true;
            try
            {
                int character = Math.Max(0, Math.Min(2, NetService.Local.Character - 1));
                _character.Enabled = !NetService.CharacterKnown; // then it is the one they play
                if (!_character.Focused && !_character.DroppedDown && _character.SelectedIndex != character) _character.SelectedIndex = character;
                foreach (Member m in v.Members)
                    if (m.Slot == v.LocalSlot && v.InSession && !_ready.Focused && _ready.Checked != m.Ready) _ready.Checked = m.Ready;
            }
            finally { _syncing = false; }
        }

        /// <summary>The same button during a match: leave it, after a question.</summary>
        private void LeaveMatch()
        {
            string question = MatchNet.IsHost ? "Leave the match? It ends for everyone." : "Leave the match? You can rejoin it later.";
            if (MessageBox.Show(this, question, "Mirage Link", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                MatchNet.LeaveMatch();
        }

        /// <summary>The "Join" button for a match another player recruits for, and what MatchNet is doing.</summary>
        private void UpdateMatch(NetView v)
        {
            MatchNet.Recruitment pick = MatchNet.Offer(v.LocalSlot);
            string name = null;
            if (pick != null) foreach (Member m in v.Members) if (m.Slot == pick.Slot) name = m.Name;
            _joinMatchSlot = pick != null && name != null ? pick.Slot : -1;
            bool rejoin = pick != null && pick.Running;
            bool canLeave = MatchNet.CanLeave;
            string text = canLeave ? "Leave the match" : _joinMatchSlot >= 0 ? (rejoin ? "Rejoin " : "Join ") + name + "'s " + MatchWire.What(pick.Settings) : "Join a match";
            if (_joinMatch.Text != text) _joinMatch.Text = text;
            _joinMatch.Enabled = MatchNet.Installed && (canLeave || (_joinMatchSlot >= 0 && MatchNet.CanJoin));
            string status = !MatchNet.Installed ? "" : MatchNet.Status.Length > 0 ? MatchNet.Status
                : rejoin && _joinMatchSlot >= 0 ? name + "'s match is still running. To rejoin it, stand in the online lobby with no menu open."
                : _joinMatchSlot >= 0 && !MatchNet.CanJoin ? name + " is recruiting. To join, stand in the online lobby with no menu open."
                : _joinMatchSlot >= 0 ? name + " is recruiting: walk into the lit centre circle in the game to join."
                : "To play together: one player creates a match at the lobby terminal; the others join at the centre circle.";
            if (_matchStatus.Text != status) _matchStatus.Text = status;
        }

        private void UpdatePlayers(NetView v)
        {
            var key = new System.Text.StringBuilder();
            foreach (Member m in v.Members)
            {
                key.Append(m.Slot).Append('|').Append(m.Name).Append('|').Append(m.Character).Append('|')
                   .Append(m.PingMs / 10).Append('|').Append(m.Ready).Append('|').Append(PresenceCodec.Describe(m.LastState)).Append(';');
            }
            string k = key.ToString();
            if (k == _shownRosterKey) return;
            _shownRosterKey = k;
            _players.BeginUpdate();
            _players.Items.Clear();
            foreach (Member m in v.Members)
            {
                var item = new ListViewItem((m.Slot + 1).ToString());
                item.SubItems.Add(m.Name + (m.Slot == v.LocalSlot ? " (you)" : m.Slot == 0 ? " (host)" : ""));
                item.SubItems.Add(((Character)m.Character).ToString());
                item.SubItems.Add(m.Slot == v.LocalSlot && v.IsHost ? "-" : m.PingMs < 0 ? "?" : m.PingMs + " ms");
                item.SubItems.Add(m.Ready ? "yes" : "");
                item.SubItems.Add(PresenceCodec.Describe(m.LastState));
                _players.Items.Add(item);
            }
            _players.EndUpdate();
        }
    }
}
