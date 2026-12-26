using System;
using MirageNet.Game;
using MirageNet.Net;

/// <summary>The in-game Mirage Link's menus (LinkPanel): what it offers, how it is steered and what it shows.</summary>
internal static class LinkPanelTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static LinkState Alone()
    {
        return new LinkState { Name = "Ven", Character = 2, SteamEnabled = true, SteamReady = true, LanPort = 7777 };
    }

    private static LinkState InSteamSession()
    {
        LinkState s = Alone();
        s.InSession = true;
        s.SteamSession = true;
        s.IsHost = true;
        s.Status = "Steam session: 2 players";
        s.Players = new[]
        {
            new LinkPlayer { Number = 1, Name = "Ven", Character = "Ventus", Ping = "host", You = true, Host = true, Where = "Mirage Arena lobby" },
            new LinkPlayer { Number = 2, Name = "Aqua", Character = "Aqua", Ping = "40 ms", Ready = true, Where = "Mirage Arena lobby" },
        };
        return s;
    }

    /// <summary>Moves the cursor to the first choice whose text starts with <paramref name="label"/>.</summary>
    private static void Select(LinkPanel p, LinkState s, string label)
    {
        for (int i = 0; i < 40; i++)
        {
            string text = p.Render(s);
            foreach (string line in text.Split('\n'))
                if (line.StartsWith("> " + label)) return;
            p.Down(s);
        }
        throw new Exception("no choice \"" + label + "\" on page " + p.Page + ":\n" + p.Render(s));
    }

    /// <summary>All lines of the page, scrolled through.</summary>
    private static string Everything(LinkPanel p, LinkState s)
    {
        string all = "";
        for (int i = 0; i < 14; i++) { all += p.Render(s) + "\n"; p.Down(s); }
        return all;
    }

    public static void OffersWhatTheWindowOffers()
    {
        var p = new LinkPanel();
        LinkState alone = Alone();
        string text = p.Render(alone);
        Check(text.Contains("Host a session") && text.Contains("Join a session"), "alone: host and join");
        Check(!text.Contains("Leave the session") && !text.Contains("Ready:"), "alone: nothing to leave or be ready for");

        LinkState s = InSteamSession();
        for (int i = 0; i < 12; i++) p.Down(s);
        string all = "";
        for (int i = 0; i < 12; i++) { all += p.Render(s) + "\n"; p.Down(s); }
        foreach (string want in new[] { "Players (2)", "Character: Ventus", "Ready: no", "Chat", "Name: Ven", "Invite Steam friends", "Leave the session", "Testing options", "Close" })
            Check(all.Contains(want), "in a session the main page offers \"" + want + "\"");
        Check(!all.Contains("Host a session"), "no hosting while in a session");

        s.OfferSlot = 1;
        s.OfferName = "Aqua";
        s.CanJoinMatch = true;
        p = new LinkPanel();
        Select(p, s, "Join Aqua's arena match");
        LinkAction a = p.Confirm(s);
        Check(a.Command == LinkCommand.JoinMatch && a.Value == 1, "joining the recruiter's match");

        s.OfferRejoin = true;
        p = new LinkPanel();
        text = p.Render(s);
        Check(text.IndexOf("Rejoin Aqua's match") >= 0 && text.IndexOf("Rejoin Aqua's match") < text.IndexOf("Players (2)"), "a running match to go back into is the first choice");
        Check(!text.Contains("Join Aqua's arena match"), "and is not offered twice");
        a = p.Confirm(s);
        Check(a.Command == LinkCommand.JoinMatch && a.Value == 1, "rejoining it");

        s.OfferSlot = -1;
        s.InMatch = true;
        p = new LinkPanel();
        Check(p.Render(s).Contains("> Leave the match"), "in a match, leaving it is the first choice");
        Check(p.Confirm(s).Command == LinkCommand.None && p.Render(s).Contains("You can rejoin it later.") && p.Render(s).Contains("> No, stay"), "after a question, with no as the answer");
        Check(p.Confirm(s).Command == LinkCommand.None && p.Page == LinkPage.Main, "no");
        p.Confirm(s);
        p.Down(s);
        s.HostsMatch = true;
        Check(p.Render(s).Contains("It ends for everyone."), "the creator is told what it means");
        Check(p.Confirm(s).Command == LinkCommand.LeaveMatch && p.Page == LinkPage.Main, "yes");
        p.Confirm(s);
        p.Down(s);
        s.InMatch = false;
        Check(p.Render(s).Contains("The match is over.") && p.Confirm(s).Command == LinkCommand.None, "it ended while the question was open");
    }

    public static void SteeringAndPages()
    {
        var p = new LinkPanel();
        LinkState s = Alone();
        Check(p.Cancel().Command == LinkCommand.Close, "Cancel on the first page closes");

        Select(p, s, "Host a session");
        int cursor = p.Cursor;
        Check(p.Confirm(s).Command == LinkCommand.None && p.Page == LinkPage.Host, "host page");
        Select(p, s, "On Steam, friends only");
        Check(p.Confirm(s).Command == LinkCommand.HostSteamFriends, "host on Steam for friends");
        Select(p, s, "On Steam, public");
        Check(p.Confirm(s).Command == LinkCommand.HostSteamPublic, "host a public Steam lobby");
        Select(p, s, "On the LAN or internet (UDP 7777)");
        Check(p.Confirm(s).Command == LinkCommand.HostLan, "host on the LAN");
        Check(p.Cancel().Command == LinkCommand.None && p.Page == LinkPage.Main && p.Cursor == cursor, "back where it was");

        // the cursor wraps both ways
        var w = new LinkPanel();
        w.Up(s);
        Check(w.Render(s).Contains("> Close"), "up from the top reaches the last choice");
        w.Down(s);
        Check(w.Cursor == 0, "and down comes back: " + w.Cursor);

        // lists fetch as they open, and joining uses what was picked
        Select(p, s, "Join a session");
        p.Confirm(s);
        Select(p, s, "Steam lobbies");
        Check(p.Confirm(s).Command == LinkCommand.RefreshSteam && p.Page == LinkPage.SteamList, "Steam lobbies are searched when the list opens");
        s.SteamLobbies = new[] { new LinkSession { Label = "Terra's Mirage Arena (1/3)", Id = 42 } };
        Select(p, s, "Terra's Mirage Arena");
        LinkAction a = p.Confirm(s);
        Check(a.Command == LinkCommand.JoinSteam && a.Id == 42, "joining the picked lobby");
        p.Cancel();
        Select(p, s, "LAN sessions");
        Check(p.Confirm(s).Command == LinkCommand.ScanLan, "the LAN is scanned when the list opens");
        s.LanSessions = new[] { new LinkSession { Label = "LAN game (1/3)", Host = "192.168.1.5", Port = 7777 } };
        Select(p, s, "LAN game");
        a = p.Confirm(s);
        Check(a.Command == LinkCommand.JoinAddress && a.Host == "192.168.1.5" && a.Port == 7777, "joining the picked LAN session");

        // leaving asks first, and "No" is where the cursor starts
        p = new LinkPanel();
        s = InSteamSession();
        Select(p, s, "Leave the session");
        p.Confirm(s);
        Check(p.Page == LinkPage.ConfirmLeave && p.Render(s).Contains("> No, stay"), "leaving asks, No first");
        p.Confirm(s);
        Check(p.Page == LinkPage.Main, "No goes back");
        Select(p, s, "Leave the session");
        p.Confirm(s);
        p.Down(s);
        Check(p.Confirm(s).Command == LinkCommand.Leave && p.Page == LinkPage.Main, "Yes leaves");

        // character: Confirm or Left/Right
        p = new LinkPanel();
        Select(p, s, "Character: Ventus");
        Check(p.Side(s, 1).Value == 3 && p.Side(s, -1).Value == 1 && p.Confirm(s).Value == 3, "Ventus -> Aqua / Terra");
        // a game of Command Board: only where a match can start, a length, seven boards
        LinkState lobby = InSteamSession();
        var link = new LinkPanel();
        Check(!Everything(link, lobby).Contains("Play together"), "not outside the online lobby");
        lobby.CanJoinMatch = true;
        Select(link, lobby, "Play together");
        link.Confirm(lobby);
        Check(Everything(link, lobby).Contains("Command Board") && Everything(link, lobby).Contains("Rumble Racing"), "both games");
        Select(link, lobby, "Command Board");
        link.Confirm(lobby);
        string boards = Everything(link, lobby);
        Check(link.Page == LinkPage.Board && boards.Contains("Length: normal") && boards.Contains("Royal Board (2 players)") && boards.Contains("Skull Board (3 players)"), boards);
        Select(link, lobby, "Length: normal");
        Check(link.Confirm(lobby).Command == LinkCommand.None && link.Render(lobby).Contains("Length: long"), "Confirm turns the length");
        link.Side(lobby, 1);
        Check(link.Render(lobby).Contains("Length: short"), "Right too, and it goes round");
        Select(link, lobby, "Toon Board");
        LinkAction board = link.Confirm(lobby);
        Check(board.Command == LinkCommand.CreateMatch && BitConverter.ToString(board.Settings) == BitConverter.ToString(MatchWire.BoardSettings(3, 0)), "the fourth board, short");
        // a race: laps, racers, four courses
        link.Cancel();
        Select(link, lobby, "Rumble Racing");
        link.Confirm(lobby);
        string courses = Everything(link, lobby);
        Check(link.Page == LinkPage.Race && courses.Contains("Laps: 5") && courses.Contains("Racers: 6") && courses.Contains("Country Chase") && courses.Contains("Castle Circuit"), courses);
        Select(link, lobby, "Laps: 5");
        for (int i = 0; i < 5; i++) link.Confirm(lobby);
        Check(link.Render(lobby).Contains("Laps: 1"), "nine laps at most, then it starts over");
        link.Side(lobby, -1);
        Check(link.Render(lobby).Contains("Laps: 9"), "and the other way");
        Select(link, lobby, "Racers: 6");
        link.Side(lobby, 1);
        Check(link.Render(lobby).Contains("Racers: 2"), "two to six racers");
        Select(link, lobby, "Grand Spree");
        LinkAction race = link.Confirm(lobby);
        Check(race.Command == LinkCommand.CreateMatch && BitConverter.ToString(race.Settings) == BitConverter.ToString(MatchWire.RaceSettings(2, 9, 2)), "the third course, nine laps, two racers");
        // versus: rules, decks and time, and only where the game has it
        link.Cancel();
        Check(!Everything(link, lobby).Contains("Versus"), "no page for a versus match that can't be made");
        lobby.VersusAvailable = true;
        Select(link, lobby, "Versus");
        link.Confirm(lobby);
        string rules = Everything(link, lobby);
        Check(link.Page == LinkPage.Versus && rules.Contains("Rules: Free-for-All") && rules.Contains("Decks: Your Deck (up to 3 players)") && rules.Contains("Time: 5 minutes"), rules);
        Select(link, lobby, "Create the match");
        Check(BitConverter.ToString(link.Confirm(lobby).Settings) == BitConverter.ToString(MatchWire.VersusSettings(false, true, 2)), "with their own decks for five minutes");
        Select(link, lobby, "Rules: Free");
        link.Confirm(lobby);
        Check(link.Render(lobby).Contains("Rules: Team Match"), "the other rules");
        lobby.Room = 4;
        Check(!link.Render(lobby).Contains("up to 4"), "own decks: three, whatever the session has room for");
        Select(link, lobby, "Decks: Your");
        link.Confirm(lobby);
        Check(link.Render(lobby).Contains("Decks: Preset Deck (up to 6 players)") && link.Render(lobby).Contains("(this session: up to 4)"), "the game's own decks: " + link.Render(lobby));
        lobby.Room = 6;
        Check(!link.Render(lobby).Contains("this session"), "a session for six needs no word about it");
        Select(link, lobby, "Time: 5 minutes");
        link.Side(lobby, 1); link.Side(lobby, 1); link.Side(lobby, 1);
        Check(link.Render(lobby).Contains("Time: 1 minute") && !link.Render(lobby).Contains("1 minutes"), "10, 15, and around to 1 minute");
        Select(link, lobby, "Create the match");
        LinkAction fight = link.Confirm(lobby);
        Check(fight.Command == LinkCommand.CreateMatch && BitConverter.ToString(fight.Settings) == BitConverter.ToString(MatchWire.VersusSettings(true, false, 0)), "in teams, with preset decks, for a minute");
        Check(LinkPanel.LeaveQuestion(true, true) == "Leave the match? It ends for everyone." && LinkPanel.LeaveQuestion(false, true) == "Leave the match? There is no way back in." &&
              LinkPanel.LeaveQuestion(false, false) == "Leave the match? You can rejoin it later.", "what leaving means");
        Check(LinkPanel.LeaveQuestion(false, true).Length <= LinkPanel.LineChars, "in one line");
        foreach (string status in new[] { LinkPanel.ShortStatus(true, true, "Steam", null), LinkPanel.ShortStatus(true, false, "UDP", new string('W', 16)), LinkPanel.ShortStatus(false, false, "Steam", "") })
            Check(status.Length + " (12/12)".Length <= LinkPanel.LineChars && !status.Contains("..") | status.StartsWith("Connecting"), "a status that is not cut: " + status);
        lobby.OfferSlot = 1; lobby.OfferName = "Aqua"; lobby.OfferWhat = "game of Command Board";
        Check(Everything(new LinkPanel(), lobby).Contains("Join Aqua's game of Command Board"), "someone else's");

        LinkState known = InSteamSession();
        known.CharacterKnown = true;
        var page = new LinkPanel();
        string all = "";
        for (int i = 0; i < 12; i++) { all += page.Render(known) + "\n"; page.Down(known); }
        Check(all.Contains("Ready: no") && !all.Contains("Character:"), "once the game says who they play there is nothing to choose");
        Check(LinkPanel.NextCharacter(3, 1) == 1 && LinkPanel.NextCharacter(1, -1) == 3 && LinkPanel.NextCharacter(0, 1) == 3, "wraps");
        Select(p, s, "Ready: no");
        a = p.Confirm(s);
        Check(a.Command == LinkCommand.SetReady && a.Value == 1, "ready");
    }

    /// <summary>A session marked as not joinable asks first, as the Mirage Link window does: the reason, then No first.</summary>
    public static void IncompatibleSessionsAskFirst()
    {
        LinkState s = Alone();
        s.SteamLobbies = new[]
        {
            new LinkSession { Label = "Terra's Mirage Arena (1/3)", Id = 42 },
            new LinkSession { Label = "Aqua's Mirage Arena  [can't join: different game version]", Id = 43, Joinable = false, Reason = "different game version" },
        };
        s.LanSessions = new[] { new LinkSession { Label = "LAN game  [can't join: older MirageNet protocol]", Host = "192.168.1.5", Port = 7777, Joinable = false, Reason = "older MirageNet protocol (host 3, you 4)" } };
        var p = new LinkPanel();
        Select(p, s, "Join a session"); p.Confirm(s);
        Select(p, s, "Steam lobbies"); p.Confirm(s);
        Select(p, s, "Terra's Mirage Arena");
        Check(p.Confirm(s).Command == LinkCommand.JoinSteam, "a joinable lobby joins at once");

        Select(p, s, "Aqua's Mirage Arena");
        int cursor = p.Cursor;
        LinkAction a = p.Confirm(s);
        string text = p.Render(s);
        Check(a.Command == LinkCommand.None && p.Page == LinkPage.ConfirmJoin, "a lobby that can't be joined asks first: " + a.Command + ", " + p.Page);
        Check(text.Contains("different game version") && text.Contains("> No"), "the question gives the reason, No first:\n" + text);
        Check(p.Confirm(s).Command == LinkCommand.None && p.Page == LinkPage.SteamList && p.Cursor == cursor, "No goes back to the list");
        p.Confirm(s);
        p.Down(s);
        a = p.Confirm(s);
        Check(a.Command == LinkCommand.JoinSteam && a.Id == 43, "Yes tries the join: " + a.Command + " " + a.Id);

        p = new LinkPanel();
        Select(p, s, "Join a session"); p.Confirm(s);
        Select(p, s, "LAN sessions"); p.Confirm(s);
        Select(p, s, "LAN game");
        Check(p.Confirm(s).Command == LinkCommand.None && p.Page == LinkPage.ConfirmJoin, "a LAN session that can't be joined asks first");
        Check(p.Render(s).Contains("older MirageNet protocol"), "with the reason:\n" + p.Render(s));
        Check(p.Cancel().Command == LinkCommand.None && p.Page == LinkPage.LanList, "Cancel goes back to the list");
        p.Confirm(s);
        p.Down(s);
        a = p.Confirm(s);
        Check(a.Command == LinkCommand.JoinAddress && a.Host == "192.168.1.5" && a.Port == 7777, "Yes tries the LAN join");
    }

    /// <summary>An open window closes when a match starts (the arena loads), and only then: it can be opened in a match.</summary>
    public static void WindowClosesWhenAMatchStarts()
    {
        foreach (MatchNet.Phase was in new[] { MatchNet.Phase.Idle, MatchNet.Phase.Recruiting, MatchNet.Phase.Joining, MatchNet.Phase.Joined })
        {
            Check(InGameLink.ClosesForMatch(was, MatchNet.Phase.Starting), "the start from " + was + " closes the window");
            Check(InGameLink.ClosesForMatch(was, MatchNet.Phase.Launched), "the launch from " + was + " closes the window");
            Check(!InGameLink.ClosesForMatch(was, was), "no change in " + was + ": the window stays");
        }
        Check(InGameLink.ClosesForMatch(MatchNet.Phase.Starting, MatchNet.Phase.Launched), "the arena appearing closes a window opened during the start");
        Check(!InGameLink.ClosesForMatch(MatchNet.Phase.Launched, MatchNet.Phase.Launched), "a window opened in the match stays");
        Check(!InGameLink.ClosesForMatch(MatchNet.Phase.Launched, MatchNet.Phase.Idle), "the match ending does not close it");
        Check(!InGameLink.ClosesForMatch(MatchNet.Phase.Idle, MatchNet.Phase.Joining), "asking to join does not close it");
    }

    /// <summary>A join saves its address for next time only when the address page can read it back.</summary>
    public static void OnlyReadableAddressesAreSaved()
    {
        Check(InGameLink.AddressToSave("192.168.1.5", 7777) == "192.168.1.5:7777", "a LAN host's address is saved");
        Check(InGameLink.AddressToSave("10.0.0.2", 65535) == "10.0.0.2:65535" && InGameLink.AddressToSave("10.0.0.2", 1) == "10.0.0.2:1", "ports 1 and 65535");
        foreach (int port in new[] { 0, -1, 65536 })
            Check(InGameLink.AddressToSave("192.168.1.5", port) == null, "port " + port + " is not saved");
        Check(InGameLink.AddressToSave("fe80::1", 7777) == null && InGameLink.AddressToSave("", 7777) == null, "an address the page can't show is not saved");
    }

    /// <summary>A long list's position stays visible when the line it is added to is long (chat, status).</summary>
    public static void ListPositionShowsBehindLongLines()
    {
        LinkState s = InSteamSession();
        s.Status = "Connected via Steam - " + new string('S', 60);
        s.Recent = new[] { "Terra joined", "Aqua: " + new string('x', 60) };
        var p = new LinkPanel();
        string[] lines = p.Render(s).Split('\n');
        Check(lines[0].EndsWith(" (1/9)") && lines[0].Length <= LinkPanel.LineChars, "main page: " + lines[0]);
        Select(p, s, "Chat");
        p.Confirm(s);
        p.Down(s);
        lines = p.Render(s).Split('\n');
        Check(lines[0].StartsWith("Terra joined"), "the older chat line first: " + lines[0]);
        Check(lines[1].EndsWith("... (2/8)") && lines[1].Length <= LinkPanel.LineChars, "chat page: " + lines[1]);
    }

    public static void AddressAndTyping()
    {
        int[] f;
        Check(LinkPanel.TryParseAddress("192.168.1.23:7000", 7777, out f) && f[0] == 192 && f[3] == 23 && f[4] == 7000, "address with port");
        Check(LinkPanel.TryParseAddress("10.0.0.2", 7777, out f) && f[4] == 7777, "address without port");
        foreach (string bad in new[] { "", "1.2.3", "1.2.3.256", "a.b.c.d", "1.2.3.4:0", "1.2.3.4:70000", "1.2.3.4:x" })
            Check(!LinkPanel.TryParseAddress(bad, 7777, out f), "not an address: " + bad);

        var p = new LinkPanel();
        LinkState s = Alone();
        p.SetAddress("192.168.1.255:7000", 7777);
        Select(p, s, "Join a session");
        p.Confirm(s);
        Select(p, s, "Enter an address");
        p.Confirm(s);
        Check(p.Page == LinkPage.Address && p.Render(s).Contains("[192] . 168 . 1 . 255 : 7000"), "address page:\n" + p.Render(s));
        p.Side(s, 1); p.Side(s, 1); p.Side(s, 1);
        p.Up(s);
        Check(p.AddressText == "192.168.1.0:7000", "255 + 1 wraps to 0: " + p.AddressText);
        p.Down(s);
        p.Shoulder(-1);
        Check(p.AddressText == "192.168.1.245:7000", "L takes 10: " + p.AddressText);
        p.Side(s, 1); p.Side(s, 1);
        Check(p.AddressField == 4, "the port is the last field");
        p.Shoulder(1);
        LinkAction a = p.Confirm(s);
        Check(a.Command == LinkCommand.JoinAddress && a.Host == "192.168.1.245" && a.Port == 7100, "joins " + a.Host + ":" + a.Port);

        // typing a name on the keyboard
        p = new LinkPanel();
        Select(p, s, "Name: Ven");
        p.Confirm(s);
        Check(p.WantsKeyboard, "typing");
        foreach (char c in " Terra%\u00e9!") p.Typed(c);
        p.Backspace();
        Check(p.Render(s).Contains(" Terra_"), "typed text, % and accents dropped, backspace: " + p.Render(s));
        a = p.TypedEnter();
        Check(a.Command == LinkCommand.SetName && a.Text == "Terra" && p.Page == LinkPage.Main && !p.WantsKeyboard, "name set");

        // a chat line; an empty one sends nothing
        Select(p, s, "Chat");
        p.Confirm(s);
        Select(p, s, "Say \"Good game!\"");
        a = p.Confirm(s);
        Check(a.Command == LinkCommand.Say && a.Text == "Good game!", "quick chat line");
        Select(p, s, "Type a message");
        p.Confirm(s);
        Check(p.TypedEnter().Command == LinkCommand.None && p.Page == LinkPage.Chat, "nothing typed: nothing sent");
        for (int i = 0; i < 100; i++) p.Typed('x');
        Select(p, s, "Type a message");
        p.Confirm(s);
        for (int i = 0; i < 100; i++) p.Typed('x');
        Check(p.TypedEnter().Text.Length == LinkPanel.MaxTyped, "typed text is limited");
    }

    public static void FitsTheGameWindow()
    {
        LinkState s = InSteamSession();
        s.Name = new string('N', 80);
        var lobbies = new LinkSession[20];
        for (int i = 0; i < lobbies.Length; i++) lobbies[i] = new LinkSession { Label = "A very long lobby name that goes on and on number " + i, Id = (ulong)(i + 1) };
        s.SteamLobbies = lobbies;
        s.Recent = new[] { "Aqua: hello there, this is a rather long chat line", "Terra joined" };

        foreach (LinkPage page in new[] { LinkPage.Main, LinkPage.SteamList, LinkPage.Chat })
        {
            var p = new LinkPanel();
            if (page == LinkPage.SteamList)
            {
                s.InSession = false;
                Select(p, s, "Join a session"); p.Confirm(s);
                Select(p, s, "Steam lobbies"); p.Confirm(s);
                for (int i = 0; i < 9; i++) p.Down(s);
            }
            if (page == LinkPage.Chat) { Select(p, s, "Chat"); p.Confirm(s); }
            string text = p.Render(s);
            string[] lines = text.Split('\n');
            Check(lines.Length <= LinkPanel.MaxLines, page + ": " + lines.Length + " lines");
            foreach (string l in lines) Check(l.Length <= LinkPanel.LineChars, page + ": line too long: " + l);
            Check(Array.FindAll(lines, l => l.StartsWith("> ")).Length == 1, page + ": exactly one choice is marked");
            byte[] game = GameUi.ToGameText(text, 1024);
            Check(game.Length == text.Length, page + ": plain game text");
            if (page == LinkPage.SteamList) Check(lines[0].Contains("(10/22)"), "a long list says where the cursor is: " + lines[0]);
            s.InSession = true;
        }

        // what can be played together: every line of every page whole, and no page the player has to scroll without need
        s.CanJoinMatch = s.VersusAvailable = true;
        foreach (string game in new[] { "", "Command Board", "Rumble Racing", "Versus" })
        {
            var p = new LinkPanel();
            Select(p, s, "Play together"); p.Confirm(s);
            if (game.Length > 0) { Select(p, s, game); p.Confirm(s); }
            for (int i = 0; i < 14; i++, p.Down(s))
            {
                string text = p.Render(s);
                Check(text.Split('\n').Length <= LinkPanel.MaxLines && !text.Contains("..."), "Play together, " + game + ":\n" + text);
                if (game.Length == 0 || game == "Versus") Check(!text.Contains("/"), "it all fits: " + text);
            }
        }
    }

    /// <summary>
    /// Other players' lobby, session and host names reach the window as they were sent, and some characters grow in
    /// game text (an ellipsis is three dots): every line and every page stays within the limits in game text bytes,
    /// and the whole page with its NUL fits the game's 0x200-byte text buffers.
    /// </summary>
    public static void FitsTheGameTextBuffers()
    {
        Check(GameUi.PanelTextBytes < 0x200, "the window's text and its NUL fit 0x200 bytes: " + GameUi.PanelTextBytes);
        string dots = new string('\u2026', 60);
        string mixed = "";
        for (int i = 0; i < 12; i++) mixed += "\u2026\u00e9\u6f22\u2014\u201c\ud83d\ude00";
        LinkState s = InSteamSession();
        s.Status = "Connected via Steam \u2014 " + dots;
        s.MatchStatus = dots;
        s.OfferSlot = 1;
        s.OfferName = dots;
        s.Recent = new[] { "Aqua: " + dots, mixed };
        s.Players[1].Name = dots;
        s.Players[1].Where = mixed;
        var lobbies = new LinkSession[8];
        for (int i = 0; i < lobbies.Length; i++) lobbies[i] = new LinkSession { Label = (i % 2 == 0 ? dots : mixed) + i, Id = (ulong)(i + 1) };
        s.SteamLobbies = lobbies;
        var lan = new LinkSession[8];
        for (int i = 0; i < lan.Length; i++) lan[i] = new LinkSession { Label = (i % 2 == 0 ? mixed : dots) + i, Host = "192.168.1." + (i + 2), Port = 7777 };
        s.LanSessions = lan;

        foreach (LinkPage page in new[] { LinkPage.Main, LinkPage.SteamList, LinkPage.LanList, LinkPage.Players, LinkPage.Chat })
        {
            var p = new LinkPanel();
            s.InSession = page != LinkPage.SteamList && page != LinkPage.LanList;
            if (page != LinkPage.Main)
            {
                if (page == LinkPage.SteamList || page == LinkPage.LanList) { Select(p, s, "Join a session"); p.Confirm(s); }
                Select(p, s, page == LinkPage.SteamList ? "Steam lobbies" : page == LinkPage.LanList ? "LAN sessions" : page == LinkPage.Players ? "Players (" : "Chat");
                p.Confirm(s);
            }
            for (int step = 0; step < 12; step++, p.Down(s))
            {
                string text = p.Render(s);
                byte[] game = GameUi.ToGameText(text, int.MaxValue);
                string shown = System.Text.Encoding.ASCII.GetString(game);
                Check(game.Length <= LinkPanel.MaxLines * (LinkPanel.LineChars + 1) && game.Length <= GameUi.PanelTextBytes,
                    page + ": " + game.Length + " bytes of game text:\n" + shown);
                string[] lines = shown.Split('\n');
                Check(lines.Length <= LinkPanel.MaxLines, page + ": " + lines.Length + " lines");
                foreach (string l in lines) Check(l.Length <= LinkPanel.LineChars, page + ": line of " + l.Length + " bytes: " + l);
                Check(Array.FindAll(lines, l => l.StartsWith("> ")).Length == 1, page + ": exactly one choice is marked");
            }
        }
    }
}
