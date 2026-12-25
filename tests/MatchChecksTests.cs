using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using MirageNet.Game;
using MirageNet.Net;

/// <summary>
/// Arena match data from other players is checked against what a recruiter or a player's own writer can produce
/// before it reaches the game's memory: match settings, match buffers and the host block, the match message queue,
/// the in-game banners, and the text shown in the game's windows. New checks are called through reflection, so these
/// tests also build against the code before them (and fail there).
/// </summary>
internal static class MatchChecksTests
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static object Call(Type type, string name, params object[] args)
    {
        var types = new Type[args.Length];
        for (int i = 0; i < args.Length; i++) types[i] = args[i] == null ? typeof(byte[]) : args[i].GetType();
        MethodInfo m = null;
        foreach (MethodInfo c in type.GetMethods(Any))
        {
            if (c.Name != name || c.GetParameters().Length != args.Length) continue;
            m = c;
            break;
        }
        Check(m != null, type.Name + "." + name + " (" + args.Length + " arguments) is missing");
        try { return m.Invoke(null, args); }
        catch (TargetInvocationException ex) { throw ex.InnerException; }
    }

    private static bool ValidSettings(byte[] s) { return (bool)Call(typeof(MatchWire), "ValidSettings", s); }

    private static readonly byte[] Settings = { 1, 1, 1, 0, 3, 7, 0, 0 };

    private static byte[] With(byte[] s, int index, byte value)
    {
        var r = (byte[])s.Clone();
        r[index] = value;
        return r;
    }

    public static void SettingsAreThoseARecruiterSends()
    {
        Check(ValidSettings(Settings), "a recruiter's settings (arena, 3 players)");
        Check(ValidSettings(With(Settings, 4, 2)), "2 players");
        Check(!ValidSettings(With(Settings, 0, 0)), "type 0 (only arena matches are recruited)");
        Check(!ValidSettings(With(Settings, 0, 2)), "type 2");
        Check(!ValidSettings(With(Settings, 4, 1)), "1 player (the recruiter raises it to 3)");
        Check(!ValidSettings(With(Settings, 4, 4)), "4 players (the arena reads 3)");
        Check(!ValidSettings(With(Settings, 4, 255)), "255 players");
        Check(ValidSettings(With(Settings, 5, 0)) && ValidSettings(With(Settings, 5, 15)), "the arena's 16 battles");
        Check(!ValidSettings(With(Settings, 5, 16)) && !ValidSettings(With(Settings, 5, 255)), "a battle past the game's tables");
        Check(!ValidSettings(new byte[7]), "7 bytes");
        Check(!ValidSettings(null), "none");

        // A joiner starts only with the settings it was accepted with, and no more members than they allow.
        MatchWire.Message start;
        Check(MatchWire.TryRead(MatchWire.StartMessage(Settings, new byte[] { 0, 2, 4 }, new byte[] { 0, 1, 2 }), out start), "start");
        Check((bool)Call(typeof(MatchWire), "ValidStart", start, Settings), "the accepted settings");
        Check(!(bool)Call(typeof(MatchWire), "ValidStart", start, With(Settings, 5, 8)), "another match index than accepted");
        byte[] two = With(Settings, 4, 2);
        Check(MatchWire.TryRead(MatchWire.StartMessage(two, new byte[] { 0, 2, 4 }, new byte[] { 0, 1, 2 }), out start), "start for 2");
        Check(!(bool)Call(typeof(MatchWire), "ValidStart", start, two), "3 members in a 2-player match");
        Check(MatchWire.TryRead(MatchWire.StartMessage(two, new byte[] { 0, 2 }, new byte[] { 0, 1 }), out start), "start for 2 with 2");
        Check((bool)Call(typeof(MatchWire), "ValidStart", start, two), "2 members in a 2-player match");
        Check(!(bool)Call(typeof(MatchWire), "ValidStart", start, null), "no accepted settings");
        byte[] bad = With(Settings, 0, 3);
        Check(MatchWire.TryRead(MatchWire.StartMessage(bad, new byte[] { 0, 2 }, new byte[] { 0, 1 }), out start), "start of type 3");
        Check(!(bool)Call(typeof(MatchWire), "ValidStart", start, bad), "settings outside the range even when equal");
    }

    private static byte[] MatchBuffer(byte payload)
    {
        var b = new byte[NetLib.SlotBytes];
        b[0x01] = payload;
        b[0x9A] = 1;
        b[0x9B] = 5;
        b[0x44] = 2; // host block: the host's phase
        return b;
    }

    public static void MatchBuffersHaveValidEnemyCountsAndHostBlock()
    {
        foreach (byte payload in new byte[] { 4, 5 })
        {
            foreach (int n in new[] { 0, 1, 12 })
            {
                byte[] b = MatchBuffer(payload);
                BitConverter.GetBytes(n).CopyTo(b, 0x20C);
                Check(PlayerSync.AcceptMatchBuffer(b), "payload " + payload + " with " + n + " enemy records is taken");
            }
            foreach (int n in new[] { 13, -1, 1000, int.MinValue })
            {
                byte[] b = MatchBuffer(payload);
                BitConverter.GetBytes(n).CopyTo(b, 0x20C);
                Check(!PlayerSync.AcceptMatchBuffer(b), "payload " + payload + " with " + n + " enemy records is dropped");
            }
            // the host's buffer also refreshes the host block in A[0]: its phase must be one the arena has
            for (byte phase = 0; phase <= 7; phase++)
                Check((bool)Call(typeof(PlayerSync), "AcceptMatchBuffer", With(MatchBuffer(payload), 0x44, phase), true),
                      "host buffer with phase " + phase + " is taken");
            foreach (byte phase in new byte[] { 8, 0x7F, 0xFF })
            {
                byte[] b = With(MatchBuffer(payload), 0x44, phase);
                Check(!(bool)Call(typeof(PlayerSync), "AcceptMatchBuffer", b, true), "host buffer with phase " + phase + " is dropped");
                Check((bool)Call(typeof(PlayerSync), "AcceptMatchBuffer", b, false), "another member's +0x44 is not the host block");
            }
        }
    }

    private static IEnumerable Inbox()
    {
        FieldInfo f = typeof(MatchNet).GetField("Inbox", Any);
        Check(f != null, "MatchNet.Inbox is missing");
        return (IEnumerable)f.GetValue(null);
    }

    private static int Queued()
    {
        int n = 0;
        foreach (object o in Inbox()) n++;
        return n;
    }

    private static int QueuedFrom(byte slot)
    {
        int n = 0;
        foreach (KeyValuePair<byte, byte[]> e in Inbox()) if (e.Key == slot) n++;
        return n;
    }

    /// <summary>Empties the queue the way the game thread does (TakeQueued), or directly on code without it.</summary>
    private static void Drain()
    {
        MethodInfo own = typeof(MatchNet).GetMethod("TakeQueued", Any);
        var args = new object[1];
        if (own != null)
        {
            while ((bool)own.Invoke(null, args)) { }
            return;
        }
        object q = Inbox();
        MethodInfo take = q.GetType().GetMethod("TryDequeue");
        while ((bool)take.Invoke(q, args)) { }
    }

    public static void MatchMessageQueueIsBounded()
    {
        Drain();
        try
        {
            byte[] start = MatchWire.StartMessage(Settings, new byte[] { 0, 2, 4 }, new byte[] { 0, 1, 2 });
            var deck = new byte[MatchWire.DeckBytes];
            byte[] go = MatchWire.ReturnGoMessage(Settings, new byte[] { 0, 2, 4 }, new byte[] { 0, 1, 2 }, new[]
            {
                new MatchWire.PlayerData { Number = 0, Class = 4, Deck = deck }, new MatchWire.PlayerData { Number = 1, Class = 5, Deck = deck },
            });
            Check(start.Length == 17 && go.Length == 359 && go.Length == MatchWire.MaxMessageBytes,
                "the longest match message (the way back into a 3-player match) is " + go.Length + " bytes, the cap " + MatchWire.MaxMessageBytes);
            MatchNet.OnEvent(1, start);
            Check(Queued() == 1, "a full Start is queued");

            // Every kind of message with bytes added after it, up to past the length of the longest one, is unreadable
            // and not queued. So nothing longer than that is ever read, with or without the length cap.
            byte[][] readable =
            {
                MatchWire.RecruitMessage(Settings), MatchWire.AcceptMessage(Settings),
                MatchWire.Simple(MatchWire.RecruitEnd), MatchWire.Simple(MatchWire.Join),
                MatchWire.Simple(MatchWire.Leave), MatchWire.Simple(MatchWire.Cancel),
                MatchWire.DenyMessage(MatchWire.DenyFull), MatchWire.ReadyMessage(true), MatchWire.ReadyMessage(false),
                MatchWire.StartMessage(Settings, new byte[] { 0 }, new byte[] { 0 }),
                MatchWire.StartMessage(Settings, new byte[] { 0, 2 }, new byte[] { 0, 1 }), start,
                MatchWire.RunningMessage(Settings, 1, new byte[] { 0, 2 }, new byte[] { 0, 1 }, new byte[] { 4, 5 }, new[] { true, false }),
                MatchWire.ReturnMessage(4, deck), MatchWire.SeatMessage(1, 2), go,
            };
            MatchWire.Message m;
            foreach (byte[] msg in readable)
            {
                Check(MatchWire.TryRead(msg, out m), MatchWire.KindName(msg[1]) + " is not readable");
                for (int extra = 1; msg.Length + extra <= MatchWire.MaxMessageBytes + 2; extra++)
                {
                    var longer = new byte[msg.Length + extra];
                    Buffer.BlockCopy(msg, 0, longer, 0, msg.Length);
                    Check(!MatchWire.TryRead(longer, out m),
                        MatchWire.KindName(msg[1]) + " of " + msg.Length + " bytes is readable with " + extra + " more");
                    MatchNet.OnEvent(1, longer);
                }
            }
            // A Start listing one member more than a match has, its length matching that count.
            byte[] four = new byte[3 + MatchWire.SettingsBytes + 2 * (MatchWire.MaxMembers + 1)];
            Buffer.BlockCopy(start, 0, four, 0, start.Length);
            four[2 + MatchWire.SettingsBytes] = (byte)(MatchWire.MaxMembers + 1);
            four[four.Length - 2] = 5;
            four[four.Length - 1] = (byte)MatchWire.MaxMembers;
            Check(!MatchWire.TryRead(four, out m), "a Start with " + (MatchWire.MaxMembers + 1) + " members is readable");
            MatchNet.OnEvent(1, four);
            var huge = new byte[4096];
            huge[0] = MatchWire.Tag;
            huge[1] = MatchWire.Recruit;
            Buffer.BlockCopy(Settings, 0, huge, 2, Settings.Length);
            Check(!MatchWire.TryRead(huge, out m), "a 4096-byte Recruit is readable");
            MatchNet.OnEvent(1, huge);
            Check(Queued() == 1, "longer messages are not queued (" + Queued() + " queued)");
            for (int i = 0; i < 200; i++) MatchNet.OnEvent(1, MatchWire.ReadyMessage(i % 2 == 0));
            int n = QueuedFrom(1);
            Check(n == 16, n + " messages queued from one player, expected the cap of 16");
        }
        finally
        {
            Drain();
        }
    }

    public static void MatchMessageQueueKeepsRoomForEachPlayer()
    {
        Drain();
        try
        {
            // messages that start like match messages but are not ones (wrong length, unknown kind, bad member list)
            byte[][] unreadable =
            {
                new byte[] { MatchWire.Tag, MatchWire.Recruit, 1, 1, 1 },
                new byte[] { MatchWire.Tag, 99 },
                new byte[] { MatchWire.Tag, MatchWire.Ready, 7 },
                new byte[] { MatchWire.Tag, MatchWire.Start, 1, 1, 1, 0, 3, 7, 0, 0, 2, 0, 0, 0, 0 },
            };
            for (int i = 0; i < 200; i++) MatchNet.OnEvent(1, unreadable[i % unreadable.Length]);
            Check(Queued() == 0, Queued() + " unreadable messages were queued");
            byte[] start = MatchWire.StartMessage(Settings, new byte[] { 2, 0 }, new byte[] { 0, 1 });
            MatchNet.OnEvent(2, start);
            Check(QueuedFrom(2) == 1, "a valid Start after 200 unreadable messages from another player was not queued");

            for (int i = 0; i < 200; i++) MatchNet.OnEvent(1, MatchWire.ReadyMessage(i % 2 == 0));
            MatchNet.OnEvent(2, MatchWire.Simple(MatchWire.Cancel));
            Check(QueuedFrom(2) == 2, "a Cancel after 200 messages from another player was not queued");
            MatchNet.OnEvent((byte)MatchWire.MaxSessionSlots, MatchWire.Simple(MatchWire.Cancel));
            Check(QueuedFrom((byte)MatchWire.MaxSessionSlots) == 0, "a message from outside the session slots was queued");

            Drain();
            MatchNet.OnEvent(1, MatchWire.Simple(MatchWire.Leave));
            Check(QueuedFrom(1) == 1, "a player's room in the queue is not given back once its messages are read");
        }
        finally
        {
            Drain();
        }
    }

    private static object Kind(string name)
    {
        Type t = typeof(MatchRules).GetNestedType("BannerKind", BindingFlags.Public | BindingFlags.NonPublic);
        Check(t != null, "MatchRules.BannerKind is missing");
        return Enum.Parse(t, name);
    }

    /// <summary>A paced banner about <paramref name="slot"/>; <paramref name="works"/> is whether the game shows it.</summary>
    private static bool Banner(IDictionary<int, long> shown, byte slot, string kind, long now, bool works, List<string> seen)
    {
        Func<bool> show = () => { if (works) seen.Add(slot + " " + kind + " " + now); return works; };
        return (bool)Call(typeof(MatchRules), "ShowPaced", shown, slot, Kind(kind), now, show);
    }

    private static bool RecruitTaken(IDictionary<byte, long> ended, byte slot, long now)
    {
        return (bool)Call(typeof(MatchRules), "RecruitAllowed", ended, slot, now);
    }

    public static void BannersAndRecruitsArePaced()
    {
        // a scripted clock in milliseconds
        IDictionary<int, long> shown = new Dictionary<int, long>();
        var seen = new List<string>();
        int banners = 0;
        for (long now = 0; now < 30000; now += 100) // stepping in every 100 ms for 30 s
            if (Banner(shown, 2, "InCircle", now, true, seen)) banners++;
        Check(banners >= 6 && banners <= 11, banners + " banners of one kind for one sender in 30 s (one every 3 s at most)");
        Check(Banner(shown, 3, "InCircle", 29950, true, seen), "another sender has its own pace");

        // a joiner's Join, Ready and Leave follow each other within milliseconds: each is shown once
        shown = new Dictionary<int, long>();
        seen.Clear();
        Check(Banner(shown, 4, "Joined", 0, true, seen), "joined");
        Check(Banner(shown, 4, "InCircle", 5, true, seen), "in the circle right after joining");
        Check(Banner(shown, 4, "OutOfCircle", 20, true, seen), "out of the circle right after");
        Check(Banner(shown, 4, "Left", 30, true, seen), "left right after");
        Check(!Banner(shown, 4, "InCircle", 40, true, seen), "a second one of the same kind within 3 s");
        Check(seen.Count == 4, seen.Count + " banners shown, expected 4");

        // a banner the game could not show does not count towards the pace
        shown = new Dictionary<int, long>();
        seen.Clear();
        Check(!Banner(shown, 5, "Joined", 0, false, seen), "not shown");
        Check(Banner(shown, 5, "Joined", 16, true, seen), "shown on the next try after a failed one");

        // the recruiting banner: said once per recruitment, but only once it was really shown
        MethodInfo announce = typeof(MatchRules).GetMethod("Announce", Any);
        Check(announce != null, "MatchRules.Announce is missing");
        int calls = 0;
        bool ok = false;
        Func<bool> say = () => { calls++; return ok; };
        var a = new object[] { 2, -1, say };
        announce.Invoke(null, a);
        Check((int)a[1] == -1 && calls == 1, "a banner not shown counted as said (announced " + a[1] + ")");
        ok = true;
        announce.Invoke(null, a);
        Check((int)a[1] == 2 && calls == 2, "the banner was not said on the next try");
        announce.Invoke(null, a);
        Check(calls == 2, "said again for the same recruitment");
        a[0] = -1;
        announce.Invoke(null, a);
        Check(calls == 2, "said with nobody recruiting");

        IDictionary<byte, long> ended = new Dictionary<byte, long>();
        Check(RecruitTaken(ended, 2, 0), "a first recruitment");
        ended[2] = 1000; // its recruitment ended at 1 s
        Check(!RecruitTaken(ended, 2, 1500), "a new one 0.5 s after the end is ignored");
        Check(!RecruitTaken(ended, 2, 2999), "and up to 2 s after it");
        Check(RecruitTaken(ended, 2, 3000), "2 s after the end it is taken (the recruiter repeats every 3 s)");
        Check(RecruitTaken(ended, 4, 1500), "other senders are not affected");
    }

    public static void JoinerGivesUpWhenTheRecruiterGoesQuiet()
    {
        Func<long, long, bool> quiet = (heard, now) => (bool)Call(typeof(MatchRules), "RecruiterQuiet", heard, now);
        Check(!quiet(0, 3000), "one repeat (3 s) is normal");
        Check(MatchRules.RecruiterQuietMs >= 30000, "the wait outlasts a long hitch on the recruiter's game thread");
        Check(!quiet(0, MatchRules.RecruiterQuietMs - 1), "just under the wait without a repeat");
        Check(quiet(0, MatchRules.RecruiterQuietMs + 1), "over the wait without the recruiter's repeat or start: the joiner gives up");
        Check(!quiet(50000, 55000), "measured from the last message heard");
    }

    public static void GameWindowTextHasNoFormatCharacters()
    {
        string t = System.Text.Encoding.ASCII.GetString(GameUi.ToGameText("100% sure %s%d%n"));
        Check(t == "100? sure ?s?d?n", "a percent sign reaches the game's text: " + t);
        Check(GameUi.Name("%n%n%n") == "?n?n?n", "in a name too");
    }
}
