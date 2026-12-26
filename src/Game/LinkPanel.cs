using System;
using System.Collections.Generic;
using System.Text;
using MirageNet.Net;

namespace MirageNet.Game
{
    /// <summary>The pages of the in-game Mirage Link.</summary>
    public enum LinkPage { Main, Host, Join, SteamList, LanList, Address, Players, Chat, Testing, ConfirmLeave, Typing, ConfirmJoin, ConfirmLeaveMatch, Games, Board, Race, Versus }

    /// <summary>What a choice in the in-game Mirage Link asks the game side to do.</summary>
    public enum LinkCommand
    {
        None, Close, HostSteamFriends, HostSteamPublic, HostLan, SetRoom, RefreshSteam, ScanLan, JoinSteam, JoinAddress, Invite,
        Leave, JoinMatch, LeaveMatch, CreateMatch, SetCharacter, SetReady, Say, SetName, ToggleOnline, ToggleGhost, ToggleSync
    }

    public struct LinkAction
    {
        public LinkCommand Command;
        public string Text;     // chat line or name
        public ulong Id;        // Steam lobby
        public string Host;     // address to join
        public int Port;
        public int Value;       // character, ready (0/1), session slot of a match, players a session has room for
        public byte[] Settings; // of the match to recruit for

        public static LinkAction Of(LinkCommand c) { return new LinkAction { Command = c }; }
    }

    /// <summary>A copy of everything the in-game Mirage Link shows (built on the game thread each frame it is open).</summary>
    public sealed class LinkState
    {
        public string Name = "Player";
        public byte Character = 2;          // 1 Terra, 2 Ventus, 3 Aqua
        public bool CharacterKnown;         // it is the one they play: nothing to choose
        public bool InSession, IsHost, Ready, SteamSession, SteamEnabled, SteamReady, SteamBusy, Scanning;
        public string Status = "Not connected"; // in one short line
        public LinkPlayer[] Players = new LinkPlayer[0];
        public LinkSession[] SteamLobbies = new LinkSession[0];
        public LinkSession[] LanSessions = new LinkSession[0];
        public int OfferSlot = -1;          // a player recruiting for an arena match (session slot), -1 none
        public bool OfferRejoin;            // ... whose match already runs, and this player has a seat in it to go back to
        public string OfferName = "";
        public string OfferWhat = "arena match"; // or "versus match", "game of Command Board", "game of Rumble Racing"
        public bool CanJoinMatch;
        public bool InMatch, HostsMatch;    // a match runs that this player can leave; it is their own
        public bool NoWayBack;              // ... and nobody can come back into it (versus)
        public string MatchStatus = "";
        public bool LobbyAvailable, Online, Ghost, Sync, VersusAvailable;
        public string[] Recent = new string[0];
        public int LanPort = 7777;
        public int Room = Session.MaxSlots;  // players this session has room for, or the next one hosted here
    }

    public sealed class LinkPlayer
    {
        public int Number;
        public string Name = "", Character = "", Ping = "", Where = "";
        public bool Ready, You, Host;
    }

    public sealed class LinkSession
    {
        public string Label = "";
        public bool Joinable = true;
        public string Reason = "";  // why it can't be joined ("" when it can)
        public ulong Id;
        public string Host = "";
        public int Port;
    }

    /// <summary>
    /// The in-game Mirage Link's menus, without any game memory (unit-tested, tests/LinkPanelTests.cs). It offers what
    /// the Mirage Link window offers: name, character and ready; hosting on Steam (friends or public) or on the LAN or
    /// internet; joining a Steam lobby, a LAN session or an address; inviting Steam friends; the players with their
    /// ping and where they are; chat (quick lines with the pad, any text with the keyboard); joining another player's
    /// match, or leaving a running one; recruiting for a versus match, a game of Command Board or a race; leaving; and the
    /// testing switches. The game side shows <see cref="Render"/> in one of the game's own windows and feeds it the game's buttons.
    /// </summary>
    public sealed class LinkPanel
    {
        public const int MaxLines = 6;          // the game's window shows six lines (sixth test); lists scroll past that
        public const int LineChars = 44;        // longer lines are cut so the window never grows past the screen
        public const int MaxTyped = 60;
        public static readonly string[] Characters = { "Terra", "Ventus", "Aqua" };
        public static readonly string[] QuickLines =
        {
            "Hello!", "Ready when you are.", "Let's start!", "Good game!", "One moment, please.", "Thanks!",
        };

        private struct Item
        {
            public string Label;
            public LinkCommand Command;
            public LinkPage To;
            public bool Opens;          // goes to page To
            public bool Inert;          // shown only (players)
            public Setting Turns;       // Confirm or Left/Right changes it in place
            public byte[] Settings;     // of a match to recruit for
            public LinkSession Session;
            public int Value;
            public string Text;
        }

        private LinkPage _page = LinkPage.Main;
        private readonly Stack<KeyValuePair<LinkPage, int>> _back = new Stack<KeyValuePair<LinkPage, int>>();
        private int _cursor;
        private bool _typingName;
        private readonly StringBuilder _typed = new StringBuilder();
        private readonly int[] _address = { 127, 0, 0, 1, 7777 };
        private int _field;
        private LinkSession _joining;   // the session the join question is about
        private enum Setting { None, Length, Laps, Racers, Rules, Decks, Time }
        private int _length = 1;        // of a board game
        private int _laps = 5, _racers = MatchWire.MostRacers; // of a race; the game's own choice at the terminal
        private static readonly string[] Lengths = { "short", "normal", "long" };
        private bool _teams, _ownDecks = true;
        private int _time = 2;          // of a versus match, as the game had it: 5 minutes

        public LinkPage Page { get { return _page; } }
        public int Cursor { get { return _cursor; } }
        public int AddressField { get { return _field; } }

        /// <summary>True while text is typed on the keyboard (the pad's buttons are ignored then).</summary>
        public bool WantsKeyboard { get { return _page == LinkPage.Typing; } }

        /// <summary>The address the address page starts from ("a.b.c.d:port"; anything unreadable is ignored).</summary>
        public void SetAddress(string text, int defaultPort)
        {
            _address[4] = defaultPort;
            int[] parsed;
            if (TryParseAddress(text, defaultPort, out parsed)) Array.Copy(parsed, _address, 5);
        }

        public string AddressText { get { return _address[0] + "." + _address[1] + "." + _address[2] + "." + _address[3] + ":" + _address[4]; } }

        public static bool TryParseAddress(string text, int defaultPort, out int[] fields)
        {
            fields = null;
            if (string.IsNullOrEmpty(text)) return false;
            string host = text.Trim();
            int port = defaultPort;
            int colon = host.IndexOf(':');
            if (colon >= 0)
            {
                if (!int.TryParse(host.Substring(colon + 1), out port) || port < 1 || port > 65535) return false;
                host = host.Substring(0, colon);
            }
            string[] parts = host.Split('.');
            if (parts.Length != 4) return false;
            var f = new int[5];
            for (int i = 0; i < 4; i++)
                if (!int.TryParse(parts[i], out f[i]) || f[i] < 0 || f[i] > 255) return false;
            f[4] = port;
            fields = f;
            return true;
        }

        // ------------------------------------------------------------------ pages

        private List<Item> Items(LinkState s)
        {
            var items = new List<Item>();
            switch (_page)
            {
                case LinkPage.Main:
                    if (s.InMatch) items.Add(Go("Leave the match", LinkPage.ConfirmLeaveMatch));
                    if (s.OfferSlot >= 0 && s.OfferRejoin)
                        items.Add(Do("Rejoin " + s.OfferName + "'s match" + (s.CanJoinMatch ? "" : " (in the online lobby)"), LinkCommand.JoinMatch, s.OfferSlot));
                    items.Add(Go("Players (" + s.Players.Length + ")", LinkPage.Players));
                    if (!s.InSession)
                    {
                        items.Add(Go("Host a session", LinkPage.Host));
                        items.Add(Go("Join a session", LinkPage.Join));
                    }
                    if (s.OfferSlot >= 0 && !s.OfferRejoin)
                        items.Add(Do("Join " + s.OfferName + "'s " + s.OfferWhat + (s.CanJoinMatch ? "" : " (in the online lobby)"),
                                     LinkCommand.JoinMatch, s.OfferSlot));
                    if (s.CanJoinMatch) items.Add(Go("Play together", LinkPage.Games));
                    if (!s.CharacterKnown) items.Add(Do("Character: " + CharacterName(s.Character), LinkCommand.SetCharacter, NextCharacter(s.Character, 1)));
                    if (s.InSession) items.Add(Do("Ready: " + (s.Ready ? "yes" : "no"), LinkCommand.SetReady, s.Ready ? 0 : 1));
                    items.Add(Go("Chat", LinkPage.Chat));
                    items.Add(Go("Name: " + s.Name, LinkPage.Typing, "name"));
                    if (s.InSession && s.SteamSession) items.Add(Do("Invite Steam friends", LinkCommand.Invite, 0));
                    if (s.InSession) items.Add(Go("Leave the session", LinkPage.ConfirmLeave));
                    items.Add(Go("Testing options", LinkPage.Testing));
                    items.Add(Do("Close", LinkCommand.Close, 0));
                    break;
                case LinkPage.Games:
                    items.Add(Go("Command Board", LinkPage.Board));
                    items.Add(Go("Rumble Racing", LinkPage.Race));
                    if (s.VersusAvailable) items.Add(Go("Versus", LinkPage.Versus));
                    items.Add(new Item { Label = "Arena matches: at the terminal", Inert = true });
                    items.Add(Back());
                    break;
                case LinkPage.Board:
                    items.Add(new Item { Label = "Length: " + Lengths[_length], Turns = Setting.Length });
                    for (int i = 0; i < MatchWire.BoardNames.Length; i++)
                        items.Add(Recruit(MatchWire.BoardNames[i] + " (" + MatchWire.BoardPlayers(i) + " players)", MatchWire.BoardSettings(i, _length)));
                    items.Add(Back());
                    break;
                case LinkPage.Race:
                    items.Add(new Item { Label = "Laps: " + _laps, Turns = Setting.Laps });
                    items.Add(new Item { Label = "Racers: " + _racers + " (free places: computer)", Turns = Setting.Racers });
                    for (int i = 0; i < MatchWire.CourseNames.Length; i++) items.Add(Recruit(MatchWire.CourseNames[i], MatchWire.RaceSettings(i, _laps, _racers)));
                    items.Add(Back());
                    break;
                case LinkPage.Versus:
                    // the game's own words for these (its terminal lost the page they were on)
                    items.Add(new Item { Label = "Rules: " + (_teams ? "Team Match" : "Free-for-All"), Turns = Setting.Rules });
                    items.Add(new Item { Label = "Decks: " + (_ownDecks ? "Your Deck (up to " + MatchWire.MaxMembers : "Preset Deck (up to " + MatchWire.MostMembers) + " players)", Turns = Setting.Decks });
                    items.Add(new Item { Label = "Time: " + MatchWire.VersusMinutes[_time] + (_time == 0 ? " minute" : " minutes"), Turns = Setting.Time });
                    items.Add(Recruit("Create the match", MatchWire.VersusSettings(_teams, _ownDecks, _time)));
                    items.Add(Back());
                    break;
                case LinkPage.Host:
                    if (s.SteamEnabled)
                    {
                        string wait = s.SteamReady ? "" : " (Steam not ready)";
                        items.Add(Do("On Steam, friends only" + wait, LinkCommand.HostSteamFriends, 0));
                        items.Add(Do("On Steam, public" + wait, LinkCommand.HostSteamPublic, 0));
                    }
                    items.Add(Do("On the LAN or internet (UDP " + s.LanPort + ")", LinkCommand.HostLan, 0));
                    items.Add(Do("Room for " + s.Room + " players", LinkCommand.SetRoom, NextRoom(s.Room, 1)));
                    items.Add(Back());
                    break;
                case LinkPage.Join:
                    if (s.SteamEnabled) items.Add(Go("Steam lobbies", LinkPage.SteamList));
                    items.Add(Go("LAN sessions", LinkPage.LanList));
                    items.Add(Go("Enter an address", LinkPage.Address));
                    items.Add(Back());
                    break;
                case LinkPage.SteamList:
                    foreach (LinkSession l in s.SteamLobbies) items.Add(Join(l));
                    items.Add(Do(s.SteamBusy ? "Searching..." : "Search again", LinkCommand.RefreshSteam, 0));
                    items.Add(Back());
                    break;
                case LinkPage.LanList:
                    foreach (LinkSession l in s.LanSessions) items.Add(Join(l));
                    items.Add(Do(s.Scanning ? "Scanning..." : "Scan again", LinkCommand.ScanLan, 0));
                    items.Add(Back());
                    break;
                case LinkPage.Players:
                    foreach (LinkPlayer p in s.Players)
                    {
                        string who = p.Number + ". " + p.Name + (p.You ? " (you)" : p.Host ? " (host)" : "");
                        string what = p.Character + ", " + p.Ping + (p.Ready ? ", ready" : "") + (p.Where.Length > 0 ? ", " + p.Where : "");
                        items.Add(new Item { Label = who + " - " + what, Inert = true });
                    }
                    if (s.Players.Length == 0) items.Add(new Item { Label = "Nobody yet: host or join a session.", Inert = true });
                    items.Add(Back());
                    break;
                case LinkPage.Chat:
                    foreach (string q in QuickLines) items.Add(new Item { Label = "Say \"" + q + "\"", Command = LinkCommand.Say, Text = q });
                    items.Add(Go("Type a message (keyboard)", LinkPage.Typing, "chat"));
                    items.Add(Back());
                    break;
                case LinkPage.Testing:
                    items.Add(Do("Go online without a session: " + OnOff(s.Online), LinkCommand.ToggleOnline, 0));
                    items.Add(Do("Ghost self-test: " + OnOff(s.Ghost), LinkCommand.ToggleGhost, 0));
                    items.Add(Do("PSP movement sync: " + OnOff(s.Sync), LinkCommand.ToggleSync, 0));
                    items.Add(Back());
                    break;
                case LinkPage.ConfirmLeave:
                    items.Add(Back("No, stay"));
                    items.Add(Do("Yes, leave the session", LinkCommand.Leave, 0));
                    break;
                case LinkPage.ConfirmLeaveMatch:
                    items.Add(Back("No, stay"));
                    if (s.InMatch) items.Add(Do("Yes, leave the match", LinkCommand.LeaveMatch, 0));
                    break;
                case LinkPage.ConfirmJoin:
                    items.Add(Back("No, go back"));
                    if (_joining != null)
                    {
                        Item yes = Join(_joining);
                        yes.Label = "Yes, try anyway";
                        items.Add(yes);
                    }
                    break;
            }
            return items;
        }

        private static Item Go(string label, LinkPage to, string text = null) { return new Item { Label = label, Opens = true, To = to, Text = text }; }
        private static Item Do(string label, LinkCommand c, int value) { return new Item { Label = label, Command = c, Value = value }; }
        private static Item Recruit(string label, byte[] settings) { return new Item { Label = label, Command = LinkCommand.CreateMatch, Settings = settings }; }
        private static Item Back(string label = "Back") { return new Item { Label = label, Opens = true, To = (LinkPage)(-1) }; }
        private static Item Join(LinkSession l)
        {
            return new Item { Label = l.Label, Command = l.Id != 0 ? LinkCommand.JoinSteam : LinkCommand.JoinAddress, Session = l };
        }

        /// <summary>The session in one line that fits the window: that it is one's own, or whose it is.</summary>
        public static string ShortStatus(bool joined, bool isHost, string transport, string hostName)
        {
            if (!joined) return "Connecting via " + transport + "...";
            if (isHost) return "You host this session (" + transport + ")";
            return string.IsNullOrEmpty(hostName) ? "Connected (" + transport + ")" : "In " + hostName + "'s session (" + transport + ")";
        }

        private static string OnOff(bool on) { return on ? "on" : "off"; }

        /// <summary>What leaving a running match means, before the player does it (here and in the Mirage Link window).</summary>
        public static string LeaveQuestion(bool host, bool noWayBack)
        {
            return "Leave the match? " + (host ? "It ends for everyone." : noWayBack ? "There is no way back in." : "You can rejoin it later.");
        }

        public static string CharacterName(byte c) { return c >= 1 && c <= 3 ? Characters[c - 1] : "Ventus"; }

        /// <summary>The next character in Terra, Ventus, Aqua order (wrapping), <paramref name="step"/> = +1 or -1.</summary>
        public static int NextCharacter(byte c, int step)
        {
            int i = (c >= 1 && c <= 3 ? c - 1 : 1) + step;
            return (i % 3 + 3) % 3 + 1;
        }

        // ------------------------------------------------------------------ input

        public LinkAction Up(LinkState s) { return Move(s, -1); }
        public LinkAction Down(LinkState s) { return Move(s, 1); }

        private LinkAction Move(LinkState s, int step)
        {
            if (_page == LinkPage.Address)
            {
                ChangeField(-step); // up (-1) raises the number
                return default(LinkAction);
            }
            int n = Items(s).Count;
            if (n > 0) _cursor = ((_cursor + step) % n + n) % n;
            return default(LinkAction);
        }

        /// <summary>Left/right: the address page moves between its fields; on "Character" it changes the character.</summary>
        public LinkAction Side(LinkState s, int step)
        {
            if (_page == LinkPage.Address)
            {
                _field = Math.Max(0, Math.Min(4, _field + step));
                return default(LinkAction);
            }
            List<Item> items = Items(s);
            if (_cursor < items.Count) Turn(items[_cursor].Turns, step);
            if (_cursor < items.Count && items[_cursor].Command == LinkCommand.SetCharacter)
                return new LinkAction { Command = LinkCommand.SetCharacter, Value = NextCharacter(s.Character, step) };
            if (_cursor < items.Count && items[_cursor].Command == LinkCommand.SetRoom)
                return new LinkAction { Command = LinkCommand.SetRoom, Value = NextRoom(s.Room, step) };
            return default(LinkAction);
        }

        private static int NextRoom(int room, int step) { return Wrap(room + step, 2, Session.MaxSlots); }

        private void Turn(Setting what, int step)
        {
            if (what == Setting.Length) _length = Wrap(_length + step, 0, Lengths.Length - 1);
            if (what == Setting.Laps) _laps = Wrap(_laps + step, 1, MatchWire.MostLaps);
            if (what == Setting.Racers) _racers = Wrap(_racers + step, MatchWire.FewestRacers, MatchWire.MostRacers);
            if (what == Setting.Rules) _teams = !_teams;
            if (what == Setting.Decks) _ownDecks = !_ownDecks;
            if (what == Setting.Time) _time = Wrap(_time + step, 0, MatchWire.VersusMinutes.Length - 1);
        }

        private static int Wrap(int v, int min, int max) { return v < min ? max : v > max ? min : v; }

        /// <summary>The shoulder buttons change an address field by 10 (the port by 100).</summary>
        public void Shoulder(int step) { if (_page == LinkPage.Address) ChangeField(step * (_field == 4 ? 100 : 10)); }

        /// <summary>Adds <paramref name="delta"/> to the selected address field, wrapping around its range.</summary>
        private void ChangeField(int delta)
        {
            int max = _field == 4 ? 65535 : 255, min = _field == 4 ? 1 : 0;
            int v = _address[_field] + delta;
            if (v > max) v = min + (v - max - 1);
            if (v < min) v = max - (min - v - 1);
            _address[_field] = v;
        }

        public LinkAction Confirm(LinkState s)
        {
            if (_page == LinkPage.Address)
                return new LinkAction { Command = LinkCommand.JoinAddress, Host = _address[0] + "." + _address[1] + "." + _address[2] + "." + _address[3], Port = _address[4] };
            List<Item> items = Items(s);
            if (items.Count == 0) return default(LinkAction);
            if (_cursor >= items.Count) _cursor = items.Count - 1;
            Item it = items[_cursor];
            if (it.Inert) return default(LinkAction);
            if (it.Turns != Setting.None) return Side(s, 1);
            if (it.Opens)
            {
                if ((int)it.To < 0) return Cancel();
                return Open(it.To, it.Text);
            }
            // a session that looks incompatible asks first, as the Mirage Link window does (the host checks again)
            if ((it.Command == LinkCommand.JoinSteam || it.Command == LinkCommand.JoinAddress) && !it.Session.Joinable && _page != LinkPage.ConfirmJoin)
            {
                _joining = it.Session;
                return Open(LinkPage.ConfirmJoin, null);
            }
            switch (it.Command)
            {
                case LinkCommand.JoinSteam:
                    return new LinkAction { Command = LinkCommand.JoinSteam, Id = it.Session.Id };
                case LinkCommand.JoinAddress:
                    return new LinkAction { Command = LinkCommand.JoinAddress, Host = it.Session.Host, Port = it.Session.Port };
                case LinkCommand.Say:
                    return new LinkAction { Command = LinkCommand.Say, Text = it.Text };
                case LinkCommand.CreateMatch:
                    return new LinkAction { Command = it.Command, Settings = it.Settings };
                case LinkCommand.Leave:
                case LinkCommand.LeaveMatch:
                    Home();
                    return LinkAction.Of(it.Command);
                default:
                    return new LinkAction { Command = it.Command, Value = it.Value };
            }
        }

        private LinkAction Open(LinkPage page, string text)
        {
            _back.Push(new KeyValuePair<LinkPage, int>(_page, _cursor));
            _page = page;
            _cursor = 0;
            _field = 0;
            if (page == LinkPage.Typing)
            {
                _typingName = text == "name";
                _typed.Length = 0;
            }
            // lists are fetched as they open, as the window's buttons do
            if (page == LinkPage.SteamList) return LinkAction.Of(LinkCommand.RefreshSteam);
            if (page == LinkPage.LanList) return LinkAction.Of(LinkCommand.ScanLan);
            return default(LinkAction);
        }

        /// <summary>Back one page; on the first page it closes the panel.</summary>
        public LinkAction Cancel()
        {
            if (_back.Count == 0) return LinkAction.Of(LinkCommand.Close);
            KeyValuePair<LinkPage, int> prev = _back.Pop();
            _page = prev.Key;
            _cursor = prev.Value;
            return default(LinkAction);
        }

        private void Home()
        {
            _back.Clear();
            _page = LinkPage.Main;
            _cursor = 0;
        }

        // ------------------------------------------------------------------ keyboard text

        public void Typed(char c)
        {
            if (_page != LinkPage.Typing || _typed.Length >= MaxTyped) return;
            if (c >= 0x20 && c < 0x7F && c != '%') _typed.Append(c);
        }

        public void Backspace() { if (_page == LinkPage.Typing && _typed.Length > 0) _typed.Length--; }

        /// <summary>Enter: the typed name or chat line (nothing if empty); back to the page before.</summary>
        public LinkAction TypedEnter()
        {
            if (_page != LinkPage.Typing) return default(LinkAction);
            string text = _typed.ToString().Trim();
            bool name = _typingName;
            Cancel();
            if (text.Length == 0) return default(LinkAction);
            return new LinkAction { Command = name ? LinkCommand.SetName : LinkCommand.Say, Text = text };
        }

        // ------------------------------------------------------------------ text

        /// <summary>
        /// The window's text: status lines, then the choices (the selected one marked with "&gt;"). At most
        /// <see cref="MaxLines"/> lines: a longer list shows the part around the cursor and its position.
        /// </summary>
        public string Render(LinkState s)
        {
            var head = new List<string>();
            switch (_page)
            {
                case LinkPage.Main:
                    head.Add(s.InSession ? s.Status : "Not connected to other players.");
                    if (s.MatchStatus.Length > 0) head.Add(s.MatchStatus);
                    break;
                case LinkPage.Host: head.Add("Host a session for others to join:"); break;
                case LinkPage.Games: head.Add("Play together:"); break;
                case LinkPage.Board: head.Add("Choose a board:"); break;
                case LinkPage.Race: head.Add("Choose a course:"); break;
                case LinkPage.Versus:
                    head.Add(s.InSession && !_ownDecks && s.Room < MatchWire.MostMembers ? "Fight each other (this session: up to " + s.Room + "):" : "Fight each other (stage: chosen later):");
                    break;
                case LinkPage.Join: head.Add("Join a session:"); break;
                case LinkPage.SteamList: head.Add(s.SteamLobbies.Length == 0 ? (s.SteamBusy ? "Looking for Steam lobbies..." : "No Steam lobbies found.") : "Steam lobbies:"); break;
                case LinkPage.LanList: head.Add(s.LanSessions.Length == 0 ? (s.Scanning ? "Looking on the LAN..." : "No LAN sessions found.") : "LAN sessions:"); break;
                case LinkPage.Players: head.Add(s.InSession ? s.Status : "Not connected."); break;
                case LinkPage.Chat:
                    if (s.Recent.Length == 0) head.Add("No messages yet.");
                    for (int i = Math.Max(0, s.Recent.Length - 2); i < s.Recent.Length; i++) head.Add(s.Recent[i]);
                    break;
                case LinkPage.Testing: head.Add("Testing options (as in the Mirage Link window):"); break;
                case LinkPage.ConfirmLeave: head.Add("Leave the session? Everyone else stays in it."); break;
                case LinkPage.ConfirmLeaveMatch:
                    head.Add(!s.InMatch ? "The match is over." : LeaveQuestion(s.HostsMatch, s.NoWayBack));
                    break;
                case LinkPage.ConfirmJoin:
                    head.Add("This session can't be joined from here:");
                    head.Add((_joining == null ? "" : _joining.Reason) + ".");
                    head.Add("Try anyway? The host checks again.");
                    break;
                case LinkPage.Address:
                    var a = new StringBuilder();
                    for (int i = 0; i < 5; i++)
                    {
                        if (i > 0) a.Append(i == 4 ? " : " : " . ");
                        a.Append(i == _field ? "[" + _address[i] + "]" : _address[i].ToString());
                    }
                    return Lines("Join by address (the host's IP and UDP port):", a.ToString(),
                                 "Up/Down: change, Left/Right: next field,", "L/R: by 10, Confirm: join, Back: return.");
                case LinkPage.Typing:
                    return Lines((_typingName ? "Type your name" : "Type a message") + " on the keyboard.",
                                 "> " + _typed + "_", "Enter: done, Esc: cancel.");
            }
            List<Item> items = Items(s);
            if (_cursor >= items.Count) _cursor = Math.Max(0, items.Count - 1);
            int room = Math.Max(3, MaxLines - head.Count);
            if (items.Count > room)
            {
                // the head line is cut first, so a long chat or status line keeps the position visible
                string position = " (" + (_cursor + 1) + "/" + items.Count + ")";
                head[head.Count - 1] = Cut(head[head.Count - 1], LineChars - position.Length) + position;
            }
            int first = Math.Max(0, Math.Min(_cursor - room / 2, items.Count - room));
            int last = Math.Min(items.Count, first + room);
            var lines = new List<string>(head);
            for (int i = first; i < last; i++) lines.Add((i == _cursor ? "> " : "   ") + items[i].Label);
            return Lines(lines.ToArray());
        }

        private static string Lines(params string[] lines)
        {
            var sb = new StringBuilder();
            foreach (string l in lines) Line(sb, l);
            return sb.ToString();
        }

        private static void Line(StringBuilder sb, string text)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(Cut(text, LineChars));
        }

        /// <summary>
        /// The text as one line of game text of at most <paramref name="chars"/> characters. It is cut on the game
        /// text: other players' names can hold characters that grow there (an ellipsis is three dots).
        /// </summary>
        private static string Cut(string text, int chars)
        {
            string t = Encoding.ASCII.GetString(GameUi.ToGameText((text ?? "").Replace('\n', ' '), int.MaxValue));
            return t.Length > chars ? t.Substring(0, chars - 3) + "..." : t;
        }
    }
}
