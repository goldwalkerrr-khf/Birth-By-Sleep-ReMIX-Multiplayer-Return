using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Game;
using MirageNet.Net;

/// <summary>
/// The command prizes of a versus match (docs/RE-NOTES.md §27): the messages, the rules between up to six simulated games
/// (<see cref="Table"/>), and what SharedPrizes does to the game's own objects, on fake game memory.
/// </summary>
internal static unsafe class PrizeTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    // ================================================================ messages

    public static void Messages()
    {
        var m = new PrizeWire.Message { Fight = 3 };
        m.Drops.Add(new PrizeWire.Drop { Id = 0x0512, Command = 0x5B, X = 12.34f, Y = -0.5f, Z = -300.25f, SpeedX = 0.123f, SpeedY = -0.4f, SpeedZ = 0f });
        m.Drops.Add(new PrizeWire.Drop { Id = 0x0001, Command = PrizeWire.Commands - 1, X = 9999f, Y = float.NaN, Z = -9999f });
        m.Takes.Add(new PrizeWire.Take { Id = 0x0203, Player = 5 });
        m.Takes.Add(new PrizeWire.Take { Id = 0x0204, Player = PrizeWire.Nobody });
        byte[] b = PrizeWire.Write(m);
        PrizeWire.Message r;
        Check(PrizeWire.TryRead(b, out r) && r.Fight == 3 && r.Drops.Count == 2 && r.Takes.Count == 2, "read back");
        PrizeWire.Drop d = r.Drops[0];
        Check(d.Id == 0x0512 && PrizeWire.OwnerOf(d.Id) == 5 && d.Command == 0x5B, "whose, and which command");
        Check(Near(d.X, 12.34f) && Near(d.Y, -0.5f) && Near(d.Z, -300.25f) && Near(d.SpeedX, 0.123f) && Near(d.SpeedY, -0.4f) && d.SpeedZ == 0f, "place and speed");
        Check(r.Drops[1].X > 327f && r.Drops[1].Y == 0f && r.Drops[1].Z < -327f, "too far off, or no number at all: as good as it gets");
        Check(r.Takes[0].Id == 0x0203 && r.Takes[0].Player == 5 && r.Takes[1].Player == PrizeWire.Nobody, "who got which");
        Check(!MatchWire.IsMatch(b) && b.Length <= PrizeWire.MaxBytes, "no match message");
        MatchWire.Message no;
        Check(!MatchWire.TryRead(b, out no), "nor taken for one");

        for (int cut = 0; cut < b.Length; cut++) Check(!Reads(Cut(b, cut)), "short by " + (b.Length - cut));
        var longer = new byte[b.Length + 1];
        Buffer.BlockCopy(b, 0, longer, 0, b.Length);
        Check(!Reads(longer) && !Reads(null), "too long, or none");
        Check(!Reads(Changed(b, 0, 0x4D)) && !Reads(Changed(b, 2, 17)) && !Reads(Changed(b, 2, 1)), "another tag, more than fit, another count");
        Check(!Reads(Changed(b, 4, 6)), "a drop of a seventh player");
        Check(!Reads(Changed(Changed(b, 5, 0), 6, 0)) && !Reads(Changed(b, 6, 3)), "no command, or one the game has no row for");
        int takes = 3 + 2 * 16;
        Check(!Reads(Changed(b, takes + 2, 6)) && !Reads(Changed(b, takes + 3, 6)), "a prize or a taker outside the match");
        Check(!Reads(PrizeWire.Write(new PrizeWire.Message())), "one that says nothing");

        var full = new PrizeWire.Message();
        for (int i = 0; i < PrizeWire.Most; i++)
        {
            full.Drops.Add(new PrizeWire.Drop { Id = (ushort)(i + 1), Command = 1 });
            full.Takes.Add(new PrizeWire.Take { Id = (ushort)(i + 1) });
        }
        Check(PrizeWire.Write(full).Length == PrizeWire.MaxBytes && Reads(PrizeWire.Write(full)), "the longest one");
        var random = new Random(5);
        for (int i = 0; i < 20000; i++) // whatever comes in: read or refused, never an error
        {
            var junk = new byte[random.Next(PrizeWire.MaxBytes + 4)];
            random.NextBytes(junk);
            if (junk.Length > 2) { junk[0] = PrizeWire.Tag; junk[2] = (byte)random.Next(20); }
            if (PrizeWire.TryRead(junk, out r)) Check(Same(PrizeWire.Write(r), junk), "what is read is what was written");
        }
    }

    private static bool Near(float a, float b) { return Math.Abs(a - b) < 0.006f; }
    private static bool Reads(byte[] b) { PrizeWire.Message m; return PrizeWire.TryRead(b, out m); }
    private static byte[] Cut(byte[] b, int n) { var c = new byte[n]; Buffer.BlockCopy(b, 0, c, 0, n); return c; }
    private static byte[] Changed(byte[] b, int at, byte to) { var c = (byte[])b.Clone(); c[at] = to; return c; }
    private static bool Same(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    // ================================================================ up to six games

    /// <summary>A prize as the game itself runs it (sub_1401CF940, sub_1401CFC30): it lies there for three seconds, then whoever comes close gets it.</summary>
    private sealed class Thing
    {
        public ushort Command;
        public float X, Z, Wait = 180;
        public bool GivesAway = true;
        public int Taker = -1, Flight, Over;
    }

    /// <summary>One game of the match: its stage, its player's deck, and MirageNet's part.</summary>
    private sealed class Game : PrizeShare.IStage
    {
        public readonly int Number;
        public readonly SortedDictionary<int, Thing> Stage = new SortedDictionary<int, Thing>();
        public readonly List<ushort> Deck = new List<ushort>(), Lost = new List<ushort>();
        public readonly float[] X = new float[6], Z = new float[6]; // where this game has the players: late, for the others
        public readonly PrizeShare Share = new PrizeShare();
        public readonly Queue<KeyValuePair<int, byte[]>> Mail = new Queue<KeyValuePair<int, byte[]>>(); // when it arrives
        public readonly List<KeyValuePair<int, byte[]>> Letters = new List<KeyValuePair<int, byte[]>>();
        public int Got, MostThere;
        public bool Full; // makes no prizes any more
        private int _next = 1;

        public Game(int number) { Number = number; }

        public void Drop(ushort command, Random random)
        {
            Stage.Add(_next++, new Thing { Command = command, X = X[Number] + random.Next(-20, 20) / 10f, Z = Z[Number] + random.Next(-20, 20) / 10f });
        }

        // ---- the game's update
        public void Update(int present)
        {
            foreach (int id in new List<int>(Stage.Keys))
            {
                Thing t = Stage[id];
                if (t.Over > 0) { if (--t.Over == 0) Stage.Remove(id); continue; }
                if (t.Wait > 0) t.Wait--;
                if (t.Flight == 0)
                {
                    if (t.Wait > 0) continue;
                    if (t.Taker < 0 && t.GivesAway)
                    {
                        float near = 3.5f * 3.5f;
                        for (int n = 0; n < 6; n++)
                        {
                            float dx = X[n] - t.X, dz = Z[n] - t.Z, far = dx * dx + dz * dz;
                            if ((present >> n & 1) != 0 && far < near) { near = far; t.Taker = n; }
                        }
                    }
                    if (t.Taker >= 0) t.Flight = 40;
                    continue;
                }
                if (--t.Flight > 0) continue;
                if (t.Taker == Number) // sub_1402733D0: into the deck; with eight in it the oldest goes
                {
                    if (Deck.Count == 8) { Lost.Add(Deck[0]); Deck.RemoveAt(0); }
                    Deck.Add(t.Command);
                    Got++;
                }
                t.Over = 600;
            }
        }

        // ---- PrizeShare.IStage
        void PrizeShare.IStage.List(List<int> ids) { ids.AddRange(Stage.Keys); }
        PrizeWire.Drop PrizeShare.IStage.Look(int p) { return new PrizeWire.Drop { Command = Stage[p].Command, X = Stage[p].X, Z = Stage[p].Z }; }
        int PrizeShare.IStage.Make(PrizeWire.Drop d)
        {
            if (Full) return 0;
            Stage.Add(_next, new Thing { Command = d.Command, X = d.X, Z = d.Z, GivesAway = false });
            return _next++;
        }
        void PrizeShare.IStage.Guard(int p, bool on) { Stage[p].GivesAway = on; }
        int PrizeShare.IStage.TakenBy(int p) { return Stage[p].Taker; }
        void PrizeShare.IStage.Give(int p, byte player)
        {
            if (player == PrizeWire.Nobody) { Stage.Remove(p); return; }
            Stage[p].Taker = player;
            Stage[p].Wait = 0;
        }

        public IEnumerable<ushort> Lying { get { foreach (Thing t in Stage.Values) if (t.Taker < 0) yield return t.Command; } }
    }

    /// <summary>Several games and the reliable messages between them, all through the session's host, late and unevenly.</summary>
    private sealed class Table
    {
        public readonly List<Game> Games = new List<Game>();
        public int Present, Frame, SessionHost, Latency = 12;
        public ushort NextCommand = 1;
        public readonly List<ushort> Made = new List<ushort>();
        private readonly Random _random;
        private readonly int[,] _last = new int[7, 7]; // when the last message arrives on each way: none overtakes another

        public Table(int players, int seed)
        {
            _random = new Random(seed);
            for (int i = 0; i < players; i++)
            {
                var g = new Game(i);
                Games.Add(g);
                Present |= 1 << i;
                for (int n = 0; n < 6; n++) g.X[n] = n * 10;
                for (int c = 0; c < 3; c++) g.Deck.Add(New());
            }
        }

        /// <summary>A command that exists once, so it can be followed.</summary>
        public ushort New() { Made.Add(NextCommand); return NextCommand++; }

        private int Arrives(int from, int to, int sent)
        {
            int at = Math.Max(_last[from, to], sent + 1 + _random.Next(Latency));
            return _last[from, to] = at;
        }

        private void Send(int from, byte[] letter)
        {
            int atHost = from == SessionHost ? Frame : Arrives(from, SessionHost, Frame);
            foreach (Game g in Games)
            {
                if (g.Number == from) continue;
                g.Letters.Add(new KeyValuePair<int, byte[]>(g.Number == SessionHost ? atHost : Arrives(6, g.Number, atHost), letter));
            }
        }

        public void Leave(int number)
        {
            Present &= ~(1 << number);
        }

        public bool Here(int n) { return (Present >> n & 1) != 0; }

        public void Run(int frames, bool walk, bool drop)
        {
            for (int f = 0; f < frames; f++)
            {
                Frame++;
                foreach (Game g in Games)
                {
                    if (!Here(g.Number)) continue;
                    if (walk)
                    {
                        g.X[g.Number] = Math.Max(0, Math.Min(40, g.X[g.Number] + _random.Next(-5, 6) / 10f));
                        g.Z[g.Number] = Math.Max(0, Math.Min(40, g.Z[g.Number] + _random.Next(-5, 6) / 10f));
                    }
                    if (Frame % 4 == g.Number % 4) // the others see it a little later
                        foreach (Game o in Games) { o.X[g.Number] = g.X[g.Number]; o.Z[g.Number] = g.Z[g.Number]; }
                    // MirageNet, ahead of the game's update
                    PrizeWire.Message news = g.Share.Tick(g, (byte)g.Number, Present);
                    if (!news.IsEmpty) Send(g.Number, PrizeWire.Write(news));
                    for (int i = 0; i < g.Letters.Count;)
                    {
                        if (g.Letters[i].Key > Frame) { i++; continue; }
                        PrizeWire.Message m;
                        Check(PrizeWire.TryRead(g.Letters[i].Value, out m), "a message is readable");
                        int from = m.Drops.Count > 0 ? PrizeWire.OwnerOf(m.Drops[0].Id) : 0; // (who sent it only matters for drops)
                        g.Share.Receive(g, (byte)from, m);
                        g.Letters.RemoveAt(i);
                    }
                    g.Update(Present);
                    g.MostThere = Math.Max(g.MostThere, new List<ushort>(g.Lying).Count);
                    if (!drop) continue;
                    if (g.Deck.Count > 0 && _random.Next(300) == 0) // knocked down: a random one
                    {
                        int i = _random.Next(g.Deck.Count);
                        g.Drop(g.Deck[i], _random);
                        g.Deck.RemoveAt(i);
                    }
                    if (_random.Next(1500) == 0) // knocked out: all of them
                    {
                        foreach (ushort c in g.Deck) g.Drop(c, _random);
                        g.Deck.Clear();
                    }
                    if (g.Number == 0 && _random.Next(200) == 0 && new List<ushort>(g.Lying).Count < 24) g.Drop(New(), _random); // a crate
                }
            }
        }

        public string Difference()
        {
            var sets = new List<string>();
            foreach (Game g in Games)
            {
                if (!Here(g.Number)) continue;
                var lying = new List<ushort>(g.Lying);
                lying.Sort();
                sets.Add(string.Join(" ", lying));
            }
            return sets.TrueForAll(s => s == sets[0]) ? null : string.Join(" | ", sets);
        }
    }

    /// <summary>Two minutes of a wild fight: everyone sees the same prizes, each goes to one player, none is lost and none doubled.</summary>
    public static void Fights()
    {
        for (int players = 2; players <= 6; players++)
            foreach (int latency in new[] { 1, 40 })
            {
                var t = new Table(players, players * 10 + latency) { Latency = latency, SessionHost = players - 1 };
                t.Run(7200, true, true);
                t.Run(latency * 4 + 300, false, false); // whoever stands next to a prize gets it, and what is on its way arrives
                string label = players + " players, " + latency + " frames late: ";
                Check(t.Difference() == null, label + "the same prizes on every stage: " + t.Difference());
                int got = 0;
                foreach (Game g in t.Games) got += g.Got;
                Check(got > 20, label + "there was something to pick up: " + got);
                Account(t, label);
                Collect(t, label);
            }
    }

    /// <summary>Someone leaves while their prizes lie around: those can still be taken, by one player each.</summary>
    public static void Leaving()
    {
        for (int seed = 1; seed <= 6; seed++)
        {
            var t = new Table(4, seed);
            t.Run(1500, true, true);
            foreach (ushort c in t.Games[2].Deck) t.Games[2].Drop(c, new Random(seed)); // the last thing they do: they are knocked out
            t.Games[2].Deck.Clear();
            t.Run(30, false, false);
            t.Leave(2);
            t.Run(200, false, false);
            Check(t.Difference() == null, "the same prizes everywhere: " + t.Difference());
            Collect(t, "after one left (" + seed + "): ");
            foreach (Game g in t.Games)
                if (t.Here(g.Number)) Check(new List<ushort>(g.Lying).Count == 0, "nothing stays that nobody can take");
        }
    }

    /// <summary>Every command is in one deck or lies on the stage, once.</summary>
    private static void Account(Table t, string label)
    {
        var where = new Dictionary<ushort, string>();
        Action<ushort, string> add = (c, place) =>
        {
            Check(!where.ContainsKey(c), label + "command " + c + " is there twice: " + (where.ContainsKey(c) ? where[c] : "") + " and " + place);
            where[c] = place;
        };
        foreach (Game g in t.Games)
        {
            foreach (ushort c in g.Deck) add(c, "player " + g.Number + "'s deck");
            foreach (ushort c in g.Lost) add(c, "pushed out by player " + g.Number);
        }
        foreach (Game g in t.Games) if (t.Here(g.Number)) { foreach (ushort c in g.Lying) add(c, "the stage"); break; }
        foreach (Game g in t.Games) foreach (Thing o in g.Stage.Values) if (o.Flight > 0 && o.Taker == g.Number) add(o.Command, "on its way to player " + g.Number);
        foreach (ushort c in t.Made) Check(where.ContainsKey(c), label + "command " + c + " is gone");
    }

    /// <summary>The players who are there walk from prize to prize until nothing is left.</summary>
    private static void Collect(Table t, string label)
    {
        for (int round = 0; round < 200; round++)
        {
            Game any = t.Games.Find(g => t.Here(g.Number));
            Thing next = null;
            foreach (Thing o in any.Stage.Values) if (o.Taker < 0) { next = o; break; }
            if (next == null) break;
            Game goes = t.Games[(round % 5 + 1) % t.Games.Count];
            if (!t.Here(goes.Number)) goes = any;
            goes.X[goes.Number] = next.X;
            goes.Z[goes.Number] = next.Z;
            t.Run(200, false, false);
        }
        t.Run(300, false, false);
        Check(t.Difference() == null, label + "empty stages: " + t.Difference());
        foreach (Game g in t.Games) if (t.Here(g.Number)) Check(new List<ushort>(g.Lying).Count == 0 && g.Share.Count == 0, label + "everything is picked up");
    }

    /// <summary>The rules one by one.</summary>
    public static void Rules()
    {
        var random = new Random(1);
        // a drop is told once, with the place it has, and a pick-up once
        var a = new Game(0); var b = new Game(3);
        a.Drop(0x5B, random);
        PrizeWire.Message m = a.Share.Tick(a, 0, 9);
        Check(m.Drops.Count == 1 && m.Takes.Count == 0 && m.Drops[0].Command == 0x5B && PrizeWire.OwnerOf(m.Drops[0].Id) == 0, "told");
        Check(a.Share.Tick(a, 0, 9).IsEmpty, "once");
        Check(b.Share.Tick(b, 3, 9).IsEmpty && b.Share.Receive(b, 0, m) == 0 && b.Stage.Count == 1 && !b.Stage[1].GivesAway, "the other game shows it and gives it to nobody");
        Check(b.Share.Tick(b, 3, 9).IsEmpty, "nor says that it has it");
        b.Share.Receive(b, 0, m);
        Check(b.Stage.Count == 1, "the same one twice is one");
        a.Stage[1].Taker = 3;
        m = a.Share.Tick(a, 0, 9);
        Check(m.Takes.Count == 1 && m.Takes[0].Player == 3 && a.Share.Tick(a, 0, 9).IsEmpty, "who got it");
        b.Share.Receive(b, 0, m);
        Check(b.Stage[1].Taker == 3 && b.Stage[1].Wait == 0, "flies there, too");
        a.Stage.Clear(); b.Stage.Clear();
        Check(a.Share.Tick(a, 0, 9).IsEmpty && b.Share.Tick(b, 3, 9).IsEmpty && a.Share.Count == 0 && b.Share.Count == 0, "and that is all");

        // nobody can drop in someone else's name, or more than there can be
        var fake = new PrizeWire.Message();
        fake.Drops.Add(new PrizeWire.Drop { Id = 0x0107, Command = 1 });
        b.Share.Receive(b, 0, fake);
        Check(b.Stage.Count == 0, "player 0 says player 1 dropped something");
        for (int i = 0; i < 20; i++)
        {
            var flood = new PrizeWire.Message();
            for (int k = 0; k < PrizeWire.Most; k++) flood.Drops.Add(new PrizeWire.Drop { Id = (ushort)(i * PrizeWire.Most + k), Command = 1 });
            b.Share.Receive(b, 0, flood);
        }
        Check(b.Stage.Count == PrizeShare.MostPrizes, "a flood ends somewhere: " + b.Stage.Count);

        // eight at once, more than a message holds in the next frame
        a = new Game(1);
        for (int i = 0; i < 20; i++) a.Drop((ushort)(i + 1), random);
        Check(a.Share.Tick(a, 1, 3).Drops.Count == PrizeWire.Most && a.Share.Tick(a, 1, 3).Drops.Count == 20 - PrizeWire.Most && a.Share.Tick(a, 1, 3).IsEmpty, "twenty in two messages");

        // gone without being taken: the others hear that nobody gets it
        a = new Game(0); b = new Game(1);
        a.Drop(7, random);
        b.Share.Tick(b, 1, 3);
        b.Share.Receive(b, 0, a.Share.Tick(a, 0, 3));
        a.Stage.Clear();
        m = a.Share.Tick(a, 0, 3);
        Check(m.Takes.Count == 1 && m.Takes[0].Player == PrizeWire.Nobody, "nobody");
        b.Share.Receive(b, 0, m);
        Check(b.Stage.Count == 0, "it goes there as well");

        // a new prize with the object id of one that was taken is news
        a = new Game(0);
        a.Drop(7, random);
        a.Share.Tick(a, 0, 3);
        a.Stage[1].Taker = 1;
        a.Share.Tick(a, 0, 3);
        a.Stage[1] = new Thing { Command = 8 };
        m = a.Share.Tick(a, 0, 3);
        Check(m.Drops.Count == 1 && m.Drops[0].Command == 8, "another one with the same id");

        // the owner is gone: only the lowest number there is gives it away
        b = new Game(1); var c = new Game(2);
        m = new PrizeWire.Message();
        m.Drops.Add(new PrizeWire.Drop { Id = 0x0401, Command = 9 });
        foreach (Game g in new[] { b, c }) { g.Share.Tick(g, (byte)g.Number, 0x16); g.Share.Receive(g, 4, m); g.Share.Tick(g, (byte)g.Number, 0x16); }
        Check(!b.Stage[1].GivesAway && !c.Stage[1].GivesAway, "its owner is there");
        foreach (Game g in new[] { b, c }) g.Share.Tick(g, (byte)g.Number, 0x06);
        Check(b.Stage[1].GivesAway && !c.Stage[1].GivesAway, "one of them looks after it now");
        b.Stage[1].Taker = 2;
        m = b.Share.Tick(b, 1, 0x06);
        Check(m.Takes.Count == 1 && m.Takes[0].Id == 0x0401, "and tells the other");
        c.Share.Receive(c, 1, m);
        Check(c.Stage[1].Taker == 2, "who takes their word for it");

        // a game that can't show a prize says how many, and does not mind hearing of it later
        b = new Game(1) { Full = true };
        b.Share.Tick(b, 1, 3);
        m = new PrizeWire.Message();
        m.Drops.Add(new PrizeWire.Drop { Id = 1, Command = 9 });
        Check(b.Share.Receive(b, 0, m) == 1 && b.Share.Count == 0, "counted");
        m = new PrizeWire.Message();
        m.Takes.Add(new PrizeWire.Take { Id = 1, Player = 1 });
        b.Share.Receive(b, 0, m);
    }

    // ================================================================ the game's objects

    /// <summary>The list of prizes and the prizes as the game has them, made of plain memory.</summary>
    public static void Objects()
    {
        const long Table = 0x1234567890;
        IntPtr memory = Marshal.AllocHGlobal(0x8000);
        try
        {
            byte* at = (byte*)memory;
            NetLib.Clear(at, 0x8000);
            byte** head = (byte**)at;             // where the game keeps the pointer to the list
            byte* list = at + 0x40;
            int made = 0, killed = 0;
            byte* lastNode = null;
            Func<ushort, long, IntPtr> put = (command, table) =>
            {
                made++;
                byte* node = at + 0x100 + made * 0x20, prize = at + 0x1000 + made * 0x400, transform = prize + 0x240;
                *(int*)node = 500 + made; *(byte**)(node + 8) = prize;
                if (lastNode == null) *(byte**)(list + 0x10) = node; else *(byte**)(lastNode + 0x10) = node;
                lastNode = node;
                *(long*)prize = table; *(int*)(prize + 8) = 500 + made; *(byte**)(prize + 0x80) = transform;
                *(uint*)(prize + 0x224) = 0x380000u | command; *(float*)(prize + 0x1A0) = 180f;
                return (IntPtr)prize;
            };
            Action<ushort, IntPtr> create = (command, vectors) =>
            {
                Check(vectors.ToInt64() % 16 == 0, "the game loads vectors from 16-byte boundaries");
                byte* p = (byte*)put(command, Table), t = *(byte**)(p + 0x80);
                float* v = (float*)vectors;
                Check(v[3] == 1f && v[7] == 1f, "fourth parts as the game's own callers have them");
                for (int i = 0; i < 4; i++) { ((float*)(t + 0x30))[i] = v[i]; ((float*)(t + 0xB0))[i] = v[4 + i]; }
            };
            PrizeShare.IStage stage = new SharedPrizes.GameStage(head, Table, create, n => n == 0 ? 71 : n == 4 ? 74 : 0,
                o => { killed++; *(ushort*)((byte*)o + 0x18) |= 0x8000; });
            var ids = new List<int>();
            stage.List(ids);
            Check(ids.Count == 0, "no list yet: nothing has dropped since the game started");
            *head = list;
            stage.List(ids);
            Check(ids.Count == 0, "an empty one");

            put(0x5B, 0x77); // something else in the same list
            byte* own = (byte*)put(0x102, Table), place = *(byte**)(own + 0x80);
            ((float*)(place + 0x30))[0] = 1.5f; ((float*)(place + 0x30))[1] = 2.5f; ((float*)(place + 0x30))[2] = 3.5f; ((float*)(place + 0xB0))[1] = 0.25f;
            stage.List(ids);
            Check(ids.Count == 1 && ids[0] == 502, "only prizes");
            PrizeWire.Drop d = stage.Look(502);
            Check(d.Command == 0x102 && d.X == 1.5f && d.Y == 2.5f && d.Z == 3.5f && d.SpeedX == 0f && d.SpeedY == 0.25f, "what it is, and where");
            Check(stage.TakenBy(502) == -1 && stage.Look(999).Command == 0, "nobody has it; one that is not there");

            int id = stage.Make(d);
            byte* copy = at + 0x1000 + 3 * 0x400;
            Check(id == 503 && *(uint*)(copy + 0x224) == 0x300102u, "made, and given to nobody: 0x" + (*(uint*)(copy + 0x224)).ToString("X"));
            Check((*(uint*)(copy + 0x224) & 0x100000) != 0 && (*(uint*)(copy + 0x224) & 0x200000) != 0, "with the two bits that keep the game off its buffers at address 0");
            d = stage.Look(id);
            Check(d.Command == 0x102 && d.X == 1.5f && d.SpeedY == 0.25f, "where the other one is");
            stage.Guard(id, true);
            Check(*(uint*)(copy + 0x224) == 0x380102u, "this game gives it away now");
            stage.Guard(id, false);

            stage.Give(id, 4);
            Check(*(int*)(copy + 0x228) == 74 && *(float*)(copy + 0x1A0) == 0f && *(int*)(copy + 0x220) == 0 && stage.TakenBy(id) == 4, "the game lets it fly in its next update");
            *(int*)(copy + 0x220) = 1;
            Check(stage.TakenBy(id) == 4, "on its way");
            *(int*)(copy + 0x228) = 99;
            Check(stage.TakenBy(id) == PrizeWire.Nobody, "to somebody who is gone");
            *(int*)(own + 0x220) = 1; *(int*)(own + 0x228) = 71;
            Check(stage.TakenBy(502) == 0, "to this player");

            int other = stage.Make(d), third = stage.Make(d);
            stage.Give(other, PrizeWire.Nobody);
            stage.Give(third, 2);
            ids.Clear();
            stage.List(ids);
            Check(killed == 2 && ids.Count == 2 && !ids.Contains(other) && !ids.Contains(third), "gone: for nobody, or for a player without a character here");
            stage.Give(other, 4); stage.Guard(other, true); // (that they are gone does no harm)
            var nothing = new SharedPrizes.GameStage(head, Table, (c, v) => { }, n => 0, o => { }) as PrizeShare.IStage;
            Check(nothing.Make(d) == 0, "a game that refuses");
        }
        finally { Marshal.FreeHGlobal(memory); }
    }
}
