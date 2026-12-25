using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Game;
using MirageNet.Net;

/// <summary>
/// Rumble Racing between players (docs/RE-NOTES.md §25). <see cref="Player"/> is the race's own network code, ported from the
/// game (NetGame::CNetGameRace's start in the lobby, the steps everyone agrees on, and who is taken out of the race when their
/// packets stop); <see cref="Course"/> connects several of them the way LobbyNet does, over a network that is late and loses
/// packets. No game memory is touched.
/// </summary>
internal static unsafe class RaceTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    /// <summary>One game: the six buffers of channel A, and the race working on them.</summary>
    private sealed class Player : IDisposable
    {
        public readonly int Number, Humans, Racers;
        public readonly byte*[] A = new byte*[6];
        public readonly float[] Age = new float[6];
        public readonly bool[] Seen = new bool[6];           // LobbyNet.LastMatchBuffer: their game has been in the race
        public readonly int[] Away = new int[6], Quiet = new int[6];
        public readonly List<int> Driving = new List<int>();  // numbers, computer racers first (10 and up)
        public readonly bool[] Out = new bool[6];             // taken out, by place in Driving
        public int State, OnCourse = -1, Speed = 6, LateBy, LoadFrames = 60, Finishes = 900;
        public bool Lobby = true, Results;
        public string Lost;
        private readonly IntPtr _memory = Marshal.AllocHGlobal(6 * 0x404);
        private int _players, _wait, _raced;
        private readonly bool _master;

        public Player(int number, int humans, int racers)
        {
            Number = number; Humans = humans; Racers = racers; _master = number == 0;
            for (int i = 0; i < 6; i++) { A[i] = (byte*)_memory + i * 0x404; NetLib.Clear(A[i], 0x404); }
        }

        public void Dispose() { Marshal.FreeHGlobal(_memory); }

        private static ushort* Word(byte* p, int at) { return (ushort*)(p + at); }

        private int Count(int at, int bit)
        {
            int n = 0;
            for (int i = 0; i < 6; i++) if (A[i][0x96] != 0 && (*Word(A[i], at) & bit) != 0) n++;
            return n;
        }

        // sub_140359D90: 0 not yet, 1 everyone is here, 2 someone's packets stopped
        private int Agree(int step, float limit = 3600f)
        {
            for (int i = 1; i < _players; i++) if (Age[i] >= limit) return 2;
            int bit = 1 << (step - 1);
            byte* me = A[0];
            *Word(me, 0x94) |= (ushort)bit;
            if (!_master)
            {
                if (Count(0x94, bit) != _players) return 0;
                *Word(me, 0x98) |= (ushort)bit;
                return (*Word(me, 0x46) & bit) != 0 ? 1 : 0;
            }
            *Word(me, 0x44) |= (ushort)bit;
            *Word(me, 0x98) |= (ushort)bit;
            if (Count(0x98, bit) != _players) return 0;
            *Word(me, 0x46) |= (ushort)bit;
            return 1;
        }

        // sub_140359230, the cases of the online race
        private void Begin()
        {
            byte* me = A[0];
            switch (State)
            {
                case 0:
                    for (int i = 0; i < 6; i++) { A[i][0] = 0xFE; A[i][0xA0] = 0xFE; }
                    if (_master) for (int i = 0; i < 6; i++) *(uint*)(me + 0x58 + 8 * i) = 0x1E;
                    me[1] = 7; me[0] = (byte)Number; me[0x97] = (byte)(4 + Number % 3); *Word(me, 0x94) |= 1; me[0x96] = 1; me[0xA0] = (byte)Number;
                    State++;
                    goto case 1;
                case 1: if (_master) _players = Humans; State++; goto case 2;
                case 2: if (_master) me[0x49] = (byte)_players; State++; goto case 3;
                case 3:
                    if (!_master && (_players = me[0x49]) == 0) return;
                    State++;
                    goto case 4;
                case 4: case 6: case 8:
                    int r = Agree(State / 2);
                    if (r == 2) Lost = "Connection lost.";
                    if (r != 1) return;
                    State++;
                    return;
                case 5:
                    for (int i = 1; i < _players; i++) if (A[i][0xA0] == Number) return; // two with one number: ask again
                    State++;
                    return;
                case 7:
                    if (_master)
                    {
                        me[0x48] = (byte)(Racers - _players);
                        byte[] drivers = { 0x14, 0x16, 0x20, 0x1E, 0x15, 0x1F };
                        for (int i = 0; i < me[0x48]; i++) { me[0x4C + 2 * i] = drivers[i]; me[0x4D + 2 * i] = (byte)(10 + i); }
                    }
                    State++;
                    return;
                case 9:
                    var humans = new List<int>();
                    for (int i = 0; i < 6; i++) if (A[i][0x96] != 0) humans.Add((sbyte)A[i][0xA0]);
                    humans.Sort();
                    for (int i = 0; i < me[0x48]; i++) Driving.Add(me[0x4D + 2 * i]);
                    Driving.AddRange(humans);
                    if (_master) for (int i = 0; i < Driving.Count; i++) *(uint*)(me + 0x58 + 8 * i) = (uint)(Driving[i] & 0x1F);
                    State++;
                    return;
                default:
                    if (++_wait < 60) return;
                    _wait = 0;
                    Lobby = false;
                    OnCourse = 0;
                    return;
            }
        }

        // CMgRrManager (sub_1403CCED0): the countdown, the race and the end, and sub_1403CA0C0
        private void Race()
        {
            byte* me = A[0];
            switch (OnCourse)
            {
                case 0: if (++_wait >= LoadFrames) OnCourse++; return;
                case 1: case 2:
                    int r = Agree(OnCourse == 1 ? 5 : 6);
                    if (r == 2) Lost = "Connection lost.";
                    if (r == 1) OnCourse++;
                    return;
                case 3:
                    if (++_raced >= Finishes) *Word(me, 0x98) |= 0x100; // over the line (the game reads it from the cars)
                    break;
                default: return;
            }
            for (int car = 0; car < Driving.Count; car++)
            {
                int slot = SlotOf(Driving[car]);
                if (slot > 0 && !Out[car] && Age[slot] > 96f) me[0x3B4 + car] = 1;
            }
            if (!_master)
            {
                if (Age[SlotOf(0)] > 96f) { Lost = "Connection lost."; return; }
                for (int car = 0; car < Driving.Count; car++) if ((*(uint*)(me + 0x58 + 8 * car) & 0x4000) != 0) Out[car] = true;
                if ((*Word(me, 0x44) & 0x40) != 0) { Results = true; OnCourse++; }
                return;
            }
            for (int car = 0; car < Driving.Count; car++)
                for (int i = 0; i < 6; i++)
                    if (A[i][0x96] != 0 && A[i][0x3B4 + car] != 0 && !Out[car]) { Out[car] = true; *(uint*)(me + 0x58 + 8 * car) |= 0x4000; }
            for (int car = 0; car < Driving.Count; car++)
            {
                int slot = SlotOf(Driving[car]);
                if (slot >= 0 && !Out[car] && (*Word(A[slot], 0x98) & 0x100) == 0) return;
            }
            *Word(me, 0x44) |= 0x40;
            Results = true;
            OnCourse++;
        }

        /// <summary>The net slot of a player number, -1 for a computer racer.</summary>
        private int SlotOf(int number)
        {
            if (number == Number) return 0;
            for (int i = 1; i < 6; i++) if ((sbyte)A[i][0] == number) return i;
            return -1;
        }

        public void Update()
        {
            for (int i = 1; i < 6; i++) Age[i]++;
            if (Lost != null) return;
            if (LateBy > 0) { LateBy--; return; }
            if (OnCourse < 0) Begin(); else Race();
        }

        /// <summary>Back in the lobby: what this game sends is no race's any more.</summary>
        public void Leave() { NetLib.Clear(A[0], 0x404); Speed = 0; }
    }

    /// <summary>Several games, each with LobbyNet's part of a frame (TickOwnNetcode), and what is on its way between them.</summary>
    private sealed class Course : IDisposable
    {
        public readonly List<Player> Players = new List<Player>();
        public int Delay = 3, LossPercent;
        public readonly HashSet<int> LeftSession = new HashSet<int>();
        private readonly Random _random = new Random(11);
        private readonly Queue<byte[][]> _wire = new Queue<byte[][]>();

        public Course(int humans, int racers) { for (int i = 0; i < humans; i++) Players.Add(new Player(i, humans, racers)); }
        public void Dispose() { foreach (Player p in Players) p.Dispose(); }

        private static int SlotFor(Player p, int number) { return number < p.Number ? number + 1 : number; }

        private int _frame;

        public void Run(int frames)
        {
            for (int f = 0; f < frames; f++)
            {
                _frame++;
                byte[][] came = _wire.Count >= Delay ? _wire.Dequeue() : null;
                var sent = new byte[Players.Count][];
                foreach (Player p in Players)
                {
                    for (int n = 0; n < Players.Count; n++)
                    {
                        if (n == p.Number) continue;
                        int slot = SlotFor(p, n);
                        bool here = !LeftSession.Contains(n), left = false;
                        p.Quiet[slot]++;
                        if (here && came != null && _random.Next(100) >= LossPercent)
                        {
                            byte[] b = came[n];
                            p.Quiet[slot] = 0;
                            left = b[1] != RaceMatch.Kind;
                            if (!left)
                            {
                                Check(RaceMatch.Accepts(b, n == 0), "a buffer of the race is taken (player " + n + ", state " + Players[n].State + ")");
                                for (int i = 0; i < 0x400; i++) p.A[slot][i] = b[i];
                                if (n == 0) for (int i = 0x44; i < 0x94; i++) p.A[0][i] = b[i];
                                p.Age[slot] = 0;
                                p.Seen[slot] = true;
                                p.Away[slot] = 0;
                            }
                        }
                        else left = p.Away[slot] > 0 && here; // nothing new: still what it was
                        if (here && !left && p.Quiet[slot] >= 30 && p.Seen[slot]) p.Age[slot] = 0; // PlayerHold
                        if (MatchReturn.IsAway(p.Seen[slot], left, here) && ++p.Away[slot] == MatchReturn.LeaveFrames) p.Age[slot] = RaceMatch.LeftAge;
                    }
                    p.A[0][0x05] = 1;
                    sent[p.Number] = NetLib.Copy(p.A[0], 0x400);
                    if (_frame % 6 < p.Speed) p.Update();
                }
                _wire.Enqueue(sent);
            }
        }

        public int Until(Func<bool> what, int most, string message)
        {
            int f = 0;
            while (!what())
            {
                var parts = new List<string>();
                if (f >= most) foreach (Player p in Players) parts.Add("player " + p.Number + ": state " + p.State + " course " + p.OnCourse + " " + p.Lost);
                Check(f++ < most, message + " (after " + most + " frames; " + string.Join("; ", parts.ToArray()) + ")");
                Run(1);
            }
            return f;
        }

        public bool All(Predicate<Player> what) { return Players.TrueForAll(what); }
        public bool Others(Player but, Predicate<Player> what) { return Players.TrueForAll(p => p == but || what(p)); }
    }

    /// <summary>The start in the lobby and on the course, for two to six players, late ones and lost packets.</summary>
    public static void Start()
    {
        for (int humans = 2; humans <= 6; humans++)
            for (int loss = 0; loss <= 40; loss += 40)
                using (var c = new Course(humans, 6) { LossPercent = loss })
                {
                    c.Players[humans - 1].LateBy = 150;       // starts 2.5 seconds after the others: that is no leaving
                    c.Players[1].LoadFrames = 900;            // loads the course 14 seconds longer
                    int frames = c.Until(() => c.All(p => p.OnCourse == 3 || p.Lost != null), 3000, humans + " players, " + loss + "% lost: the race starts");
                    foreach (Player p in c.Players)
                    {
                        Check(p.Lost == null, "player " + p.Number + ": " + p.Lost);
                        Check(p.Driving.Count == 6 && string.Join(",", p.Driving) == string.Join(",", c.Players[0].Driving), "player " + p.Number + " has the racers " + string.Join(",", p.Driving));
                    }
                    for (int n = 0; n < humans; n++) Check(c.Players[0].Driving.Contains(n), "player " + n + " drives");
                    Check(c.Players[0].Driving.FindAll(n => n >= 10).Count == 6 - humans, "the computer has the rest");
                    Check(frames < 1700, "without long waits: " + frames);
                }
        using (var c = new Course(2, 2)) // no computer racers at all
        {
            c.Until(() => c.All(p => p.OnCourse == 3), 1000, "a race of two");
            Check(c.Players[1].Driving.Count == 2, "two");
        }
    }

    /// <summary>A whole race; one with a game that hangs; and players who quit, at any time.</summary>
    public static void Leaving()
    {
        using (var c = new Course(3, 6) { LossPercent = 15, Delay = 10 })
        {
            c.Until(() => c.All(p => p.OnCourse == 3), 1500, "they race");
            c.Players[1].Speed = 0; // hangs for ten seconds: MirageNet still answers for it
            c.Run(600);
            Check(c.Players[0].OnCourse == 3 && Array.IndexOf(c.Players[0].Out, true) < 0, "nobody is taken out for that");
            c.Players[1].Speed = 6;
            c.Until(() => c.All(p => p.Results), 3000, "everyone gets to the results");
            Check(c.All(p => p.Lost == null && Array.IndexOf(p.Out, true) < 0), "with everyone");
        }
        for (int how = 0; how < 2; how++) // back to the lobby, or out of the session
            using (var c = new Course(4, 6))
            {
                c.Until(() => c.All(p => p.OnCourse == 3), 1500, "they race");
                Player quits = c.Players[2];
                if (how == 0) quits.Leave(); else { quits.Speed = 0; c.LeftSession.Add(2); }
                int car = c.Players[0].Driving.IndexOf(2);
                int frames = c.Until(() => c.Others(quits, p => p.Out[car]), 400, "their car is gone everywhere");
                Check(frames <= 120, "in two seconds: " + frames + " frames");
                c.Until(() => c.Others(quits, p => p.Results), 3000, "the others finish");
                Check(c.Others(quits, p => p.Lost == null), "undisturbed");
            }
        using (var c = new Course(3, 3))
        {
            c.Until(() => c.All(p => p.OnCourse == 3), 1500, "they race");
            c.Players[0].Leave();
            int frames = c.Until(() => c.Others(c.Players[0], p => p.Lost != null), 400, "without its host the race is over");
            Check(frames <= 120, "in two seconds: " + frames + " frames");
        }
        using (var c = new Course(3, 3))
        {
            c.Players[2].LoadFrames = 100000; // never gets there, and quits
            c.Until(() => c.Others(c.Players[2], p => p.OnCourse == 1), 1500, "the others wait on the course");
            c.Players[2].Leave();
            c.Run(90);
            Check(c.Others(c.Players[2], p => p.Lost != null), "nobody waits a minute for a player who left at the start");
        }
    }

    /// <summary>What may reach the game, the settings of a race and what the players read.</summary>
    public static void Accepted()
    {
        Func<Action<byte[]>, bool, bool> takes = (change, host) =>
        {
            var b = new byte[0x400];
            b[1] = 7; b[0] = 1; b[0xA0] = 1; b[0x49] = 2; b[0x48] = 2; b[0x4C] = 0x14; b[0x4D] = 10; b[0x4E] = 0x20; b[0x4F] = 11;
            change(b);
            return RaceMatch.Accepts(b, host);
        };
        Check(takes(b => { }, true) && takes(b => { b[0] = 0xFE; b[0xA0] = 0xFE; }, false), "a race's buffer, also before it has a number");
        Check(!takes(b => b[1] = 6, false) && !takes(b => b[1] = 0, false), "a board's or none");
        Check(!takes(b => b[0] = 6, false) && !takes(b => b[0xA0] = 9, false) && !takes(b => b[0] = 0xFF, false), "a number outside the game's lists");
        Check(!takes(b => b[0x48] = 6, true) && !takes(b => b[0x49] = 7, true) && !takes(b => b[0x49] = 5, true), "more racers than six");
        Check(!takes(b => b[0x4C] = 0x17, true) && !takes(b => b[0x4F] = 16, true) && !takes(b => b[0x4F] = 3, true), "a computer racer the game does not have");
        Check(takes(b => { b[0x4C] = 0; b[0x4D] = 0; }, true), "counted, but not filled in yet");
        Check(takes(b => b[0x48] = 200, false), "in a guest's buffer nobody reads them");
        Check(!RaceMatch.Accepts(null, false) && !RaceMatch.Accepts(new byte[0x3FF], false), "none, or a short one");

        for (int course = 0; course < MatchWire.CourseNames.Length; course++)
            for (int laps = 1; laps <= 9; laps++)
                for (int racers = 2; racers <= 6; racers++)
                {
                    byte[] s = MatchWire.RaceSettings(course, laps, racers);
                    Check(MatchWire.ValidSettings(s) && MatchWire.IsShared(s[0]) && MatchWire.What(s) == "game of Rumble Racing" && MatchWire.Places(s) == racers, "course " + course);
                    Check(s[0] == 3 && s[4] == racers && s[5] == course && s[6] == laps - 1, "as the terminal writes them");
                }
        byte[] odd = MatchWire.RaceSettings(0, 5, 6);
        odd[5] = 4; Check(!MatchWire.ValidSettings(odd), "a fifth course");
        odd[5] = 0; odd[6] = 9; Check(!MatchWire.ValidSettings(odd), "ten laps");
        odd[6] = 0; odd[4] = 7; Check(!MatchWire.ValidSettings(odd), "seven racers");
        odd[4] = 1; Check(!MatchWire.ValidSettings(odd), "one racer");

        // six players fit in a race's start, but not in another match's
        var six = new byte[] { 3, 0, 1, 2, 4, 5 }; var numbers = new byte[] { 0, 1, 2, 3, 4, 5 };
        byte[] race = MatchWire.RaceSettings(2, 3, 6);
        MatchWire.Message start;
        Check(MatchWire.TryRead(MatchWire.StartMessage(race, six, numbers), out start) && start.MemberSlots.Length == 6 && MatchWire.ValidStart(start, race), "six players");
        byte[] forged = MatchWire.StartMessage(race, six, numbers);
        forged[2] = 1; forged[6] = 3;
        Check(!MatchWire.TryRead(forged, out start), "six in an arena match");
        race[4] = 4;
        Check(MatchWire.TryRead(MatchWire.StartMessage(race, six, numbers), out start) && !MatchWire.ValidStart(start, race), "more than the race has places");
        Check(MatchWire.StartMessage(race, six, numbers).Length <= MatchWire.MaxMessageBytes, "and the message is not too long");

        foreach (string course in MatchWire.CourseNames)
            for (int joined = 0; joined < 6; joined++)
                foreach (string line in MatchRules.StartQuestion(MatchWire.RaceSettings(Array.IndexOf(MatchWire.CourseNames, course), 5, 6), joined).Split('\n'))
                    Check(line.Length <= 46, "fits the game's box: " + line);
        Check(MatchRules.StartQuestion(MatchWire.RaceSettings(1, 5, 3), 1) == "1 player has joined, the computer fills in.\nStart the race on Disney Drive?", "one free place");
        Check(MatchRules.StartQuestion(MatchWire.RaceSettings(3, 5, 3), 2) == "2 players have joined.\nStart the race on Castle Circuit?", "none");
        Check(MatchRules.StartQuestion(MatchWire.RaceSettings(0, 5, 3), 0) == "Nobody has joined yet.\nRace on Country Chase against the computer?", "alone");
    }
}
