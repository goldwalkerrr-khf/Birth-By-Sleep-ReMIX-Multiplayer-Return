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
            for (byte phase = 0; phase <= 5; phase++)
                Check((bool)Call(typeof(PlayerSync), "AcceptMatchBuffer", With(MatchBuffer(payload), 0x44, phase), true),
                      "host buffer with phase " + phase + " is taken");
            foreach (byte phase in new byte[] { 6, 0x7F, 0xFF })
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
            Check(start.Length == 17, "the longest match message (a 3-player Start) is " + start.Length + " bytes");
            MatchNet.OnEvent(1, start);
            Check(Queued() == 1, "a full Start is queued");
            var longer = new byte[start.Length + 1];
            Buffer.BlockCopy(start, 0, longer, 0, start.Length);
            MatchNet.OnEvent(1, longer);
            var huge = new byte[4096];
            huge[0] = MatchWire.Tag;
            huge[1] = MatchWire.Recruit;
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

    private static bool Banner(IDictionary<byte, long> shown, byte slot, long now)
    {
        return (bool)Call(typeof(MatchRules), "BannerAllowed", shown, slot, now);
    }

    private static bool RecruitTaken(IDictionary<byte, long> ended, byte slot, long now)
    {
        return (bool)Call(typeof(MatchRules), "RecruitAllowed", ended, slot, now);
    }

    public static void BannersAndRecruitsArePaced()
    {
        // a scripted clock in milliseconds
        IDictionary<byte, long> shown = new Dictionary<byte, long>();
        int banners = 0;
        for (long now = 0; now < 30000; now += 100) // a Ready flip every 100 ms for 30 s
            if (Banner(shown, 2, now)) banners++;
        Check(banners >= 6 && banners <= 11, banners + " banners for one sender in 30 s (one every 3 s at most)");
        Check(Banner(shown, 3, 29950), "another sender has its own pace");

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
        Check(!quiet(0, 9999), "under 10 s without a repeat");
        Check(quiet(0, 10001), "over 10 s without the recruiter's repeat or start: the joiner gives up");
        Check(!quiet(50000, 55000), "measured from the last message heard");
    }

    public static void GameWindowTextHasNoFormatCharacters()
    {
        string t = System.Text.Encoding.ASCII.GetString(GameUi.ToGameText("100% sure %s%d%n"));
        Check(t == "100? sure ?s?d?n", "a percent sign reaches the game's text: " + t);
        Check(GameUi.Name("%n%n%n") == "?n?n?n", "in a name too");
    }
}
