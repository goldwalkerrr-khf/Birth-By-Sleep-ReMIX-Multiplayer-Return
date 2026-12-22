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
        private int _joinMatchSlot = -1;
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        private readonly bool _startVisible;
        private List<LobbyInfo> _shownLobbies;
        private List<LanHostInfo> _shownLan;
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
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(820, 600);
            MinimumSize = new Size(700, 520);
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
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(8) };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            Controls.Add(root);

            // Row 0: identity
            var identity = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            identity.Controls.Add(MakeLabel("Name"));
            _name.Width = 160;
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
                PushSelf();
                Mod.SaveSetting("General.Character", ((Character)(_character.SelectedIndex + 1)).ToString());
            };
            identity.Controls.Add(_character);
            _ready.Text = "Ready";
            _ready.AutoSize = true;
            _ready.Margin = new Padding(12, 6, 0, 0);
            _ready.CheckedChanged += (s, e) => PushSelf();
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
            var sessionTop = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 90, WrapContents = true };
            _sessionStatus.AutoSize = true;
            _sessionStatus.Margin = new Padding(0, 7, 12, 0);
            _sessionStatus.Text = "Not connected";
            sessionTop.Controls.Add(_sessionStatus);
            sessionTop.Controls.Add(MakeButton("Leave", () => NetService.Enqueue(() => NetService.LeaveSession("left"))));
            _lobbyOnline.Text = "Online Mirage Arena lobby (experimental)";
            _lobbyOnline.AutoSize = true;
            _lobbyOnline.Margin = new Padding(16, 6, 0, 0);
            _lobbyOnline.CheckedChanged += (s, e) => LobbyNet.WantOnline = _lobbyOnline.Checked;
            sessionTop.Controls.Add(_lobbyOnline);
            _ghostTest.Text = "Ghost self-test";
            _ghostTest.AutoSize = true;
            _ghostTest.Margin = new Padding(8, 6, 0, 0);
            _ghostTest.CheckedChanged += (s, e) => LobbyNet.GhostTest = _ghostTest.Checked;
            sessionTop.Controls.Add(_ghostTest);
            _playerSync.Text = "PSP movement sync";
            _playerSync.AutoSize = true;
            _playerSync.Checked = PlayerSync.Enabled;
            _playerSync.Margin = new Padding(8, 6, 0, 0);
            _playerSync.CheckedChanged += (s, e) => PlayerSync.Enabled = _playerSync.Checked;
            sessionTop.Controls.Add(_playerSync);
            _lobbyStatus.AutoSize = true;
            _lobbyStatus.Margin = new Padding(8, 7, 0, 0);
            _lobbyStatus.ForeColor = SystemColors.GrayText;
            sessionTop.Controls.Add(_lobbyStatus);
            _joinMatch.Text = "Join arena match";
            _joinMatch.AutoSize = true;
            _joinMatch.Height = 26;
            _joinMatch.Enabled = false;
            _joinMatch.Click += (s, e) => { if (_joinMatchSlot >= 0) MatchNet.RequestJoin(_joinMatchSlot); };
            sessionTop.SetFlowBreak(_lobbyStatus, true);
            sessionTop.Controls.Add(_joinMatch);
            _matchStatus.AutoSize = true;
            _matchStatus.Margin = new Padding(8, 7, 0, 0);
            sessionTop.Controls.Add(_matchStatus);
            _players.Dock = DockStyle.Fill;
            _players.View = View.Details;
            _players.FullRowSelect = true;
            _players.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _players.Columns.Add("#", 32);
            _players.Columns.Add("Name", 150);
            _players.Columns.Add("Character", 80);
            _players.Columns.Add("Ping", 60);
            _players.Columns.Add("Ready", 55);
            _players.Columns.Add("Location", 380);
            sessionBox.Controls.Add(_players);
            sessionBox.Controls.Add(sessionTop);
            root.Controls.Add(sessionBox, 0, 2);

            // Row 3: log + chat
            var chatBox = new GroupBox { Text = "Chat and events", Dock = DockStyle.Fill };
            _log.Multiline = true;
            _log.ReadOnly = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.Dock = DockStyle.Fill;
            _log.BackColor = SystemColors.Window;
            var chatRow = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 30, ColumnCount = 2 };
            chatRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            chatRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            _chatInput.Dock = DockStyle.Fill;
            _chatInput.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { SendChat(); e.SuppressKeyPress = true; }
            };
            chatRow.Controls.Add(_chatInput, 0, 0);
            chatRow.Controls.Add(MakeButton("Send", SendChat), 1, 0);
            chatBox.Controls.Add(_log);
            chatBox.Controls.Add(chatRow);
            root.Controls.Add(chatBox, 0, 3);

            // Row 4: game status
            _gameStatus.Dock = DockStyle.Fill;
            _gameStatus.TextAlign = ContentAlignment.MiddleLeft;
            root.Controls.Add(_gameStatus, 0, 4);
        }

        private TabPage BuildSteamTab()
        {
            var page = new TabPage("Online (Steam)");
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 64 };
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
            _steamStatus.Height = 20;
            _steamList.Dock = DockStyle.Fill;
            _steamList.DrawMode = DrawMode.OwnerDrawFixed;
            _steamList.DrawItem += DrawSessionRow;
            page.Controls.Add(_steamList);
            page.Controls.Add(_steamStatus);
            page.Controls.Add(buttons);
            return page;
        }

        private TabPage BuildLanTab()
        {
            var page = new TabPage("LAN");
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34 };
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
            _lanList.DrawMode = DrawMode.OwnerDrawFixed;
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
                MaximumSize = new Size(760, 0),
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
                    if (!int.TryParse(text.Substring(colon + 1), out port)) { Append("Invalid port in \"" + text + "\""); return; }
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
            var b = new Button { Text = text, AutoSize = true, Height = 26 };
            b.Click += (s, e) => onClick();
            return b;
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
            _lobbyOnline.Enabled = LobbyNet.Installed;
            _ghostTest.Enabled = LobbyNet.Installed;
            _playerSync.Enabled = LobbyNet.Installed;
            if (_lobbyOnline.Checked != LobbyNet.WantOnline) _lobbyOnline.Checked = LobbyNet.WantOnline; // unticked after an error
            string lobbyText = LobbyNet.Installed ? LobbyNet.Status : "(lobby networking unavailable on this build)";
            if (LobbyNet.LastError.Length > 0) lobbyText += "  — stopped: " + LobbyNet.LastError;
            _lobbyStatus.Text = lobbyText;
            UpdateMatch(v);

            GameSnapshot g = GameState.Latest;
            string game = GameBuild.IsSupported ? "Game: " + (g.HasLocalPlayer
                    ? string.Format("{0}, {1} at ({2:0}, {3:0}, {4:0})", g.WorldText, g.LocalPlayer.Character, g.LocalPlayer.X, g.LocalPlayer.Y, g.LocalPlayer.Z)
                    : g.WorldText + ", no player object (menu or loading)")
                  + string.Format("   |   {0:0} fps{1}", FrameHook.FramesPerSecond, Research.Enabled ? "   |   research mode on" : "")
                : (GameBuild.Description ?? "Game build not checked");
            _gameStatus.Text = game;
        }

        /// <summary>The "Join" button for a match another player recruits for, and what MatchNet is doing.</summary>
        private void UpdateMatch(NetView v)
        {
            MatchNet.Recruitment[] open = MatchNet.Recruitments;
            MatchNet.Recruitment pick = null;
            foreach (MatchNet.Recruitment r in open)
            {
                if (r.Slot == v.LocalSlot) continue;
                if (pick == null || r.Slot < pick.Slot) pick = r;
            }
            string name = null;
            if (pick != null) foreach (Member m in v.Members) if (m.Slot == pick.Slot) name = m.Name;
            _joinMatchSlot = pick != null && name != null ? pick.Slot : -1;
            string text = _joinMatchSlot >= 0 ? "Join " + name + "'s arena match" : "Join arena match";
            if (_joinMatch.Text != text) _joinMatch.Text = text;
            _joinMatch.Enabled = MatchNet.Installed && _joinMatchSlot >= 0 && MatchNet.CanJoin;
            string status = !MatchNet.Installed ? "" : MatchNet.Status.Length > 0 ? MatchNet.Status
                : _joinMatchSlot >= 0 && !MatchNet.CanJoin ? "To join, stand in the online lobby with no menu open."
                : _joinMatchSlot < 0 ? "Create a match at the lobby terminal to recruit; others join here." : "";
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
