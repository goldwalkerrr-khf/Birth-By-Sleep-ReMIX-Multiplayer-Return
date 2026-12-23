using System;
using System.Collections.Generic;
using MirageNet.Game;
using MirageNet.Net;

/// <summary>
/// Arena matches (milestone 2): the recruit/join/start messages, who plays with which number, where the members
/// go in the net slots, and which match buffers may reach game memory.
/// </summary>
internal static class MatchTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static readonly byte[] Settings = { 1, 1, 1, 0, 3, 7, 0, 0 };

    public static void WireRoundTrips()
    {
        MatchWire.Message m;
        Check(MatchWire.TryRead(MatchWire.RecruitMessage(Settings), out m) && m.Kind == MatchWire.Recruit, "recruit");
        Check(BitConverter.ToString(m.Settings) == BitConverter.ToString(Settings), "recruit settings");
        Check(MatchWire.TryRead(MatchWire.AcceptMessage(Settings), out m) && m.Kind == MatchWire.Accept && m.Settings[5] == 7, "accept");
        foreach (byte k in new[] { MatchWire.RecruitEnd, MatchWire.Join, MatchWire.Leave, MatchWire.Cancel })
            Check(MatchWire.TryRead(MatchWire.Simple(k), out m) && m.Kind == k, "simple " + MatchWire.KindName(k));
        Check(MatchWire.TryRead(MatchWire.DenyMessage(MatchWire.DenyFull), out m) && m.Kind == MatchWire.Deny && m.Value == MatchWire.DenyFull, "deny");
        Check(MatchWire.TryRead(MatchWire.ReadyMessage(true), out m) && m.Value == 1, "ready on");
        Check(MatchWire.TryRead(MatchWire.ReadyMessage(false), out m) && m.Value == 0, "ready off");

        byte[] start = MatchWire.StartMessage(Settings, new byte[] { 2, 0, 4 }, new byte[] { 0, 1, 2 });
        Check(MatchWire.TryRead(start, out m) && m.Kind == MatchWire.Start, "start");
        Check(m.MemberSlots.Length == 3 && m.MemberSlots[0] == 2 && m.MemberSlots[2] == 4, "start slots");
        Check(m.MemberNumbers[0] == 0 && m.MemberNumbers[1] == 1 && m.MemberNumbers[2] == 2, "start numbers");
        Check(MatchWire.TryRead(MatchWire.StartMessage(Settings, new byte[] { 1 }, new byte[] { 0 }), out m) && m.MemberSlots.Length == 1, "solo start");
    }

    public static void WireRejectsBadInput()
    {
        MatchWire.Message m;
        Check(!MatchWire.TryRead(null, out m), "null");
        Check(!MatchWire.TryRead(new byte[] { MatchWire.Tag }, out m), "tag only");
        Check(!MatchWire.TryRead(new byte[] { 0x4E, MatchWire.Join }, out m), "other tag");
        Check(!MatchWire.TryRead(new byte[] { MatchWire.Tag, 0 }, out m), "kind 0");
        Check(!MatchWire.TryRead(new byte[] { MatchWire.Tag, 42 }, out m), "unknown kind");
        Check(!MatchWire.TryRead(new byte[] { MatchWire.Tag, MatchWire.Join, 0 }, out m), "join with a tail");
        Check(!MatchWire.TryRead(new byte[] { MatchWire.Tag, MatchWire.Recruit, 1, 2, 3 }, out m), "short settings");
        Check(!MatchWire.TryRead(new byte[] { MatchWire.Tag, MatchWire.Ready, 2 }, out m), "ready 2");
        Check(!MatchWire.TryRead(new byte[] { MatchWire.Tag, MatchWire.Deny }, out m), "deny without reason");

        byte[] good = MatchWire.StartMessage(Settings, new byte[] { 0, 3 }, new byte[] { 0, 1 });
        Check(MatchWire.TryRead(good, out m), "good start");
        Check(!MatchWire.TryRead(Cut(good, 1), out m), "start cut short");
        Check(!MatchWire.TryRead(Grow(good), out m), "start with a tail");
        Check(!MatchWire.TryRead(WithMembers(0, new byte[0]), out m), "no members");
        Check(!MatchWire.TryRead(WithMembers(4, new byte[] { 0, 0, 1, 1, 2, 2, 3, 3 }), out m), "four members");
        Check(!MatchWire.TryRead(WithMembers(2, new byte[] { 0, 0, 0, 1 }), out m), "duplicate slot");
        Check(!MatchWire.TryRead(WithMembers(2, new byte[] { 0, 0, 1, 0 }), out m), "duplicate number");
        Check(!MatchWire.TryRead(WithMembers(2, new byte[] { 0, 0, 6, 1 }), out m), "slot 6");
        Check(!MatchWire.TryRead(WithMembers(2, new byte[] { 0, 0, 1, 3 }), out m), "number 3");
        Check(!MatchWire.TryRead(WithMembers(2, new byte[] { 0, 1, 1, 0 }), out m), "recruiter not first");

        bool threw = false;
        try { MatchWire.StartMessage(Settings, new byte[] { 0, 1, 2, 3 }, new byte[] { 0, 1, 2, 3 }); } catch (ArgumentException) { threw = true; }
        Check(threw, "a four-player start must not be built");
    }

    public static void RosterNumbersReadyJoinersInOrder()
    {
        var joined = new List<MatchRoster.Member>
        {
            new MatchRoster.Member { Slot = 3, Ready = true },
            new MatchRoster.Member { Slot = 1, Ready = false },
            new MatchRoster.Member { Slot = 5, Ready = true },
            new MatchRoster.Member { Slot = 2, Ready = true },
        };
        List<MatchRoster.Member> playing = MatchRoster.Playing(joined, 2);
        Check(playing.Count == 2 && playing[0].Slot == 3 && playing[1].Slot == 5, "ready joiners in join order, at most 2");
        byte[] slots, numbers;
        MatchRoster.Number(4, playing, out slots, out numbers);
        Check(slots.Length == 3 && slots[0] == 4 && slots[1] == 3 && slots[2] == 5, "recruiter first");
        Check(numbers[0] == 0 && numbers[1] == 1 && numbers[2] == 2, "numbers 0..2");
        MatchWire.Message m;
        Check(MatchWire.TryRead(MatchWire.StartMessage(Settings, slots, numbers), out m), "the roster makes a valid start");
        Check(MatchRoster.Playing(new List<MatchRoster.Member>(), 2).Count == 0, "nobody joined");

        // The start takes everyone who joined, standing in the circle or not (their game steps them in).
        List<MatchRoster.Member> all = MatchRoster.Joined(joined, 2);
        Check(all.Count == 2 && all[0].Slot == 3 && all[1].Slot == 1, "everyone who joined, in join order, at most 2");
        Check(MatchRoster.Joined(joined, 5).Count == 4, "the limit is the only cut");
    }

    public static void MembersTakeTheSlotsTheArenaReads()
    {
        // lobby: session 1 -> net 1, session 2 -> net 2, session 4 -> net 3, session 5 -> net 4
        var lobby = new Dictionary<int, int> { { 1, 1 }, { 2, 2 }, { 4, 3 }, { 5, 4 } };
        Dictionary<int, int> placed = MatchRoster.PlaceMembers(lobby, new List<int> { 5, 2 }, 6);
        Check(placed[5] == 1 && placed[2] == 2, "members in net slots 1 and 2, in number order");
        Check(placed.Count == 4, "everyone keeps a slot");
        var used = new HashSet<int>();
        foreach (int net in placed.Values)
        {
            Check(net >= 1 && net < 6, "net slot in range: " + net);
            Check(used.Add(net), "net slot used twice: " + net);
        }
        Check(placed[4] == 3, "a non-member keeps its free slot");

        Dictionary<int, int> same = MatchRoster.PlaceMembers(new Dictionary<int, int> { { 0, 1 } }, new List<int> { 0 }, 6);
        Check(same.Count == 1 && same[0] == 1, "two players: nothing moves");
        Dictionary<int, int> fresh = MatchRoster.PlaceMembers(new Dictionary<int, int>(), new List<int> { 3 }, 6);
        Check(fresh[3] == 1, "a member without lobby data still gets its slot");
    }

    public static void MembersKeepTheirSlotsThroughAGap()
    {
        var mapped = new List<int> { 2, 4, 5 };   // sessions with a net slot
        var members = new HashSet<int> { 2, 4 };  // the match's other members
        var sending = new HashSet<int>();         // nobody sent anything for a while
        List<int> released = MatchRoster.Released(mapped, sending, members);
        Check(!released.Contains(2) && !released.Contains(4), "a member keeps its net slot while its packets pause");
        Check(released.Count == 1 && released[0] == 5, "a session outside the match is released");

        sending.Add(4);
        released = MatchRoster.Released(mapped, sending, members);
        Check(released.Count == 1 && released[0] == 5, "a returning member is still mapped");

        released = MatchRoster.Released(mapped, new HashSet<int> { 2 }, null);
        Check(released.Count == 2 && released.Contains(4) && released.Contains(5), "in the lobby everyone who stopped sending is released");
        Check(MatchRoster.Released(mapped, new HashSet<int> { 2, 4, 5 }, members).Count == 0, "nobody is released while all send");
    }

    public static void MatchBuffersReachGameMemoryOnlyWhenSafe()
    {
        var setup = new byte[0x400];
        setup[0x01] = 4;      // arena payload 4: decks from +0xBA
        setup[0x9A] = 1;      // sender's player number
        setup[0x9B] = 5;      // class
        setup[0x13E] = 0x37;  // a deck byte where the player state keeps its target number
        Check(PlayerSync.AcceptMatchBuffer(setup), "setup buffer with deck data is taken");
        Check(setup[0x13E] == 0x37, "deck data is not changed");
        Check(!PlayerSync.IsValidRemote(setup), "the lobby check would have dropped it");

        var badNumber = (byte[])setup.Clone();
        badNumber[0x9A] = 9;
        Check(!PlayerSync.AcceptMatchBuffer(badNumber), "setup buffer with player number 9 is dropped");
        var badClass = (byte[])setup.Clone();
        badClass[0x9B] = 7;
        Check(!PlayerSync.AcceptMatchBuffer(badClass), "setup buffer with class 7 is dropped");
        var badEnemies = (byte[])setup.Clone();
        BitConverter.GetBytes(13).CopyTo(badEnemies, 0x20C);
        Check(!PlayerSync.AcceptMatchBuffer(badEnemies), "setup buffer with 13 enemy records is dropped");

        var inMatch = (byte[])setup.Clone();
        inMatch[0x01] = 5;    // in the arena, before the sender's first player state
        Check(PlayerSync.AcceptMatchBuffer(inMatch), "match buffer is taken");
        Check(inMatch[0x13E] == 0xFF, "leftover target number becomes 'no target'");
        Check(PlayerSync.IsValidRemote(inMatch), "and then passes the full check");
        inMatch[0x9A] = 8;
        Check(!PlayerSync.AcceptMatchBuffer(inMatch), "match buffer with player number 8 is dropped");
        inMatch[0x9A] = 1;
        BitConverter.GetBytes(-1).CopyTo(inMatch, 0x20C);
        Check(!PlayerSync.AcceptMatchBuffer(inMatch), "match buffer with a negative enemy count is dropped");

        var lobby = (byte[])setup.Clone();
        lobby[0x01] = 2;
        Check(!PlayerSync.AcceptMatchBuffer(lobby), "other payloads keep the full check");
        Check(!PlayerSync.AcceptMatchBuffer(new byte[0x10]), "short buffer");
        Check(!PlayerSync.AcceptMatchBuffer(null), "no buffer");

        // A player who left the match sends an empty buffer: it is not a match payload, so it never refreshes the
        // others' view of that player (their arena then notices the departure, as on PSP).
        var empty = new byte[NetLib.SlotBytes];
        Check(PlayerSync.IsValidRemote(empty), "an empty buffer would pass the lobby check");
        Check(!PlayerSync.AcceptMatchBuffer(empty), "but is not taken in a match");
        Check(!PlayerSync.IsArenaPayload(empty), "and is not an arena payload");
        foreach (byte kind in new byte[] { 1, 2, 6, 7 })
        {
            var other = new byte[NetLib.SlotBytes];
            other[0x01] = kind;
            Check(!PlayerSync.AcceptMatchBuffer(other), "payload " + kind + " (race, board, versus) is not taken in an arena match");
        }
        Check(PlayerSync.IsArenaPayload(setup) && PlayerSync.IsArenaPayload(inMatch), "4 and 5 are arena payloads");
    }

    public static void MatchSurvivesTheMapChange()
    {
        const int arena = 15;
        var l = new MatchRules.GapLimits { ArenaWorld = arena, SameLobbyMs = 10000, LeftWorldMs = 15000, TimeoutMs = 90000 };
        var wait = MatchRules.ArenaGap.Wait;
        // the arena object is rebuilt in the arena room: while the map changes, the match goes on
        Check(MatchRules.Gap(false, false, false, arena, 0, l) == wait, "a gap in the arena's world waits");
        Check(MatchRules.Gap(false, false, false, arena, 60000, l) == wait, "even a long load waits");
        Check(MatchRules.Gap(false, false, false, 255, 5000, l) == wait, "a loading screen (world 255) waits");
        Check(MatchRules.Gap(true, true, false, arena, 0, l) == wait, "the start's own lobby can outlast the launcher's arena for a moment");
        Check(MatchRules.Gap(false, false, true, arena, 1000, l) == wait, "leaving the arena room waits for the lobby");
        // the end
        var back = MatchRules.ArenaGap.BackInLobby;
        Check(MatchRules.Gap(true, false, true, arena, 0, l) == back, "the lobby back after the arena room ends the match");
        Check(MatchRules.Gap(true, false, false, arena, 0, l) == back, "a new lobby object ends it too");
        Check(MatchRules.Gap(true, true, false, arena, 10001, l) == back, "the start's lobby without an arena for long: the start failed");
        Check(MatchRules.Gap(false, false, true, 255, 15001, l) == MatchRules.ArenaGap.LeftWorld, "the title screen ends it");
        Check(MatchRules.Gap(false, false, true, 3, 20000, l) == MatchRules.ArenaGap.LeftWorld, "another world ends it");
        Check(MatchRules.Gap(false, false, true, arena, 90001, l) == MatchRules.ArenaGap.TimedOut, "no arena at all for too long ends it");
    }

    public static void AnswersDoNotReachTheTerminal()
    {
        Check(!MatchRules.ReactionTaken(false, false, false, false), "a free player uses the terminal");
        Check(MatchRules.ReactionTaken(true, true, false, false), "a question is open");
        Check(MatchRules.ReactionTaken(false, true, false, false), "a message box is still closing");
        Check(MatchRules.ReactionTaken(false, false, true, false), "Mirage Link is open or about to open");
        Check(MatchRules.ReactionTaken(false, false, false, true), "the terminal is about to open");
    }

    public static void InputLockIsReleasedOnlyWhenNothingElseWould()
    {
        // the joiner in the circle (match state 4): nothing would release it
        Check(MatchRules.InputLockStuck(4, false, false, true, 4, true), "a joiner in the circle");
        Check(MatchRules.InputLockStuck(4, false, false, true, 0, false), "an idle lobby");
        Check(MatchRules.InputLockStuck(4, false, false, false, -1, false), "the arena room without a menu");
        Check(MatchRules.InputLockStuck(0x6, false, false, true, 0, false), "with other bits set too");
        // legitimate
        Check(!MatchRules.InputLockStuck(0, false, false, true, 0, false), "no lock");
        Check(!MatchRules.InputLockStuck(2, false, false, true, 0, false), "other bits are not ours");
        Check(!MatchRules.InputLockStuck(4, true, false, true, 0, false), "a menu is open");
        Check(!MatchRules.InputLockStuck(4, false, true, true, 0, false), "a message box is open");
        Check(!MatchRules.InputLockStuck(4, false, false, true, 2, true), "the recruiter in the circle waits for the start question");
        Check(!MatchRules.InputLockStuck(4, false, false, true, 1, true), "a solo player in the circle too");
        Check(MatchRules.InputLockStuck(4, false, false, true, 2, false), "but not once out of the circle");
    }

    public static void OtherCharactersWaitForTheirModel()
    {
        var b = new byte[NetLib.SlotBytes];
        b[0x9B] = 5; // Aqua
        b[0x94] = 0x10;
        byte[] held = CharacterModels.Hold(b, cls => false);
        Check(held != b && held[0x9B] == 0, "a character whose model is missing is held back (class cleared in a copy)");
        Check(b[0x9B] == 5, "the received buffer itself is not changed");
        Check(held[0x94] == 0x10, "everything else is kept");
        Check(CharacterModels.Hold(b, cls => cls == 5) == b, "once loaded the buffer passes unchanged");
        var none = new byte[NetLib.SlotBytes];
        Check(CharacterModels.Hold(none, cls => { throw new Exception("no class, no check"); }) == none, "no character, nothing to load");
        Check(CharacterModels.Hold(null, cls => false) == null, "no buffer");
        Check(CharacterModels.Describe(4) == "Ventus" && CharacterModels.Describe(5) == "Aqua" && CharacterModels.Describe(6) == "Terra", "names");
    }

    public static void GameWindowTextIsPlainAscii()
    {
        byte[] t = GameUi.ToGameText("Join Vent\u00FAs's match?\nYes\r\tno");
        foreach (byte c in t) Check(c == (byte)'\n' || (c >= 0x20 && c < 0x7F), "only printable ASCII and line breaks: " + c);
        Check(System.Text.Encoding.ASCII.GetString(t) == "Join Vent?s's match?\nYes  no", "accents become ?, CR and tab become spaces");
        Check(GameUi.ToGameText(new string('x', 1000)).Length == GameUi.MaxText, "long text is cut to the window limit");
        Check(GameUi.ToGameText(null).Length == 0, "no text");

        Check(GameUi.Name("GoldWalkerrr") == "GoldWalkerrr", "ASCII names stay");
        Check(GameUi.Name("A name that is far too long") == "A name that is f", "names are cut to 16 characters");
        Check(GameUi.Name("two\nlines") == "two lines", "a name never breaks the line");
        Check(GameUi.Name(null) == "Another player" && GameUi.Name("   ") == "Another player", "an empty name still reads");

        // the info banner is a one-line ticker: a second line would be cut off by the bar
        Check(GameUi.OneLine("You joined X's match.\nWait for X to start it.") == "You joined X's match. Wait for X to start it.", "banner text is one line");
        Check(GameUi.OneLine("  a \r\n\t b  ") == "a b", "runs of blanks become one space, none at the ends");
        Check(GameUi.OneLine(null) == "" && GameUi.OneLine("\n") == "", "no text");

        // status texts carry typographic punctuation, which the game's font lacks (sixth test: "UDP ? GoldWalkerrr")
        Check(System.Text.Encoding.ASCII.GetString(GameUi.ToGameText("Connected via UDP \u2014 Ven\u2019s \u201CArena\u201D\u2026")) ==
              "Connected via UDP - Ven's \"Arena\"...", "punctuation becomes ASCII");
    }

    private static byte[] WithMembers(int n, byte[] pairs)
    {
        var p = new byte[3 + MatchWire.SettingsBytes + pairs.Length];
        p[0] = MatchWire.Tag;
        p[1] = MatchWire.Start;
        Buffer.BlockCopy(Settings, 0, p, 2, MatchWire.SettingsBytes);
        p[2 + MatchWire.SettingsBytes] = (byte)n;
        Buffer.BlockCopy(pairs, 0, p, 3 + MatchWire.SettingsBytes, pairs.Length);
        return p;
    }

    private static byte[] Cut(byte[] b, int by)
    {
        var r = new byte[b.Length - by];
        Buffer.BlockCopy(b, 0, r, 0, r.Length);
        return r;
    }

    private static byte[] Grow(byte[] b)
    {
        var r = new byte[b.Length + 1];
        Buffer.BlockCopy(b, 0, r, 0, b.Length);
        return r;
    }
}
