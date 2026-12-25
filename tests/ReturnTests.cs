using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Game;
using MirageNet.Net;

/// <summary>
/// Coming back into a running arena match. <see cref="Sim"/> plays matches between several games by the arena's own
/// rules, ported from the game's code (docs/RE-NOTES.md §12 and §22: sub_140350B60 who is there, sub_1403507A0 the step
/// counters, sub_140353660 the phases), with MirageNet's MatchReturn, PlayerHold and EnemySync in between as LobbyNet uses
/// them. No game memory is touched.
/// </summary>
internal static unsafe class ReturnTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    // ------------------------------------------------------------------------------------------------ the simulation

    /// <summary>The waves of a round: how many enemies each has. The same layout in every game.</summary>
    private static readonly int[][] Waves = { new[] { 6, 8 }, new[] { 5, 4, 6 }, new[] { 6, 6, 7 }, new[] { 1 } };

    private sealed class Enemy
    {
        public uint Handle;
        public int Health;
    }

    /// <summary>One player's game: its arena object, its three channel-A slots and its enemies.</summary>
    private sealed class Game : IDisposable
    {
        public readonly Sim Sim;
        public readonly int Number;
        public byte* Arena;                 // null: no arena object (lobby, or a map change)
        public readonly byte*[] Slot = new byte*[3];
        public readonly float[] Age = new float[3];
        public readonly int[] NumberOf = { -1, -1, -1 };  // player number of each slot
        public readonly byte[][] Last = new byte[3][];
        public readonly bool[] New = new bool[3], Left = new bool[3];
        public readonly int[] Quiet = new int[3], Gone = new int[3];
        public bool InMatch, Frozen;
        public int Leaving;                 // frames until the lobby, after the player chose to leave
        public string Stopped;              // the arena stopped with this
        public int LoadLeft, FramesInStep, RoomIn, Wave, WaveIn, Made; // Made: characters created during the rounds
        public float Timer;
        public readonly List<Enemy> Enemies = new List<Enemy>();
        public readonly int[] Figure = new int[3];      // the others' characters here, by the handle they were made with
        public readonly bool[] Misses = new bool[3], Away = new bool[3];
        public readonly List<string> Seen = new List<string>();
        public byte[] Published;
        // MatchReturn is static (one game per process): each simulated game swaps its own state in
        public object[] ReturnState;
        private readonly IntPtr _memory = Marshal.AllocHGlobal(0x200 + 3 * 0x404);

        public Game(Sim sim, int number)
        {
            Sim = sim;
            Number = number;
            for (int i = 0; i < 3; i++) { Slot[i] = (byte*)_memory + 0x200 + i * 0x404; NetLib.Clear(Slot[i], 0x404); }
        }

        public void Dispose() { Marshal.FreeHGlobal(_memory); }

        private byte* NewArena()
        {
            byte* a = (byte*)_memory;
            NetLib.Clear(a, 0x200);
            a[0xA6] = 0xFF;
            a[0xAA] = (byte)Number;
            if (Number == 0) { a[0xA6] = 0; a[0xA3] = (byte)Sim.PlayersAtStart; a[0xA8] = (byte)Sim.PlayersAtStart; }
            return a;
        }

        /// <summary>The lobby's start: the arena object of the handshake (sub_140354E60).</summary>
        public void Start(params int[] others)
        {
            InMatch = true;
            Stopped = null;
            for (int i = 0; i < 3; i++)
            {
                NetLib.Clear(Slot[i], 0x404);
                Age[i] = 0; Last[i] = null; Left[i] = false; Quiet[i] = Gone[i] = 0;
                Figure[i] = 0; Misses[i] = Away[i] = false;
                NumberOf[i] = i == 0 ? Number : i <= others.Length ? others[i - 1] : -1;
            }
            Enemies.Clear();
            Wave = WaveIn = 0;
            Arena = NewArena();
            Arena[0x60] = (byte)(Number == 0 ? 3 : 1);
            Arena[0x80] = 1; Arena[0x82] = 1; Arena[0x83] = 2; Arena[0xA9] = 4;
            Timer = 3600;
            for (int i = 0; i < MatchArena.DeckBytes; i++) Slot[0][MatchArena.BufDeck + i] = (byte)(Number * 16 + i % 8);
        }

        /// <summary>
        /// The player leaves the match: the arena stops with its message, goes, and only then comes the lobby. (Tenth
        /// test: 0.8 s and 2.1 s; in between the buffer of the last frame is still there and still goes out.)
        /// </summary>
        public void Quit() { Arena[0x80] = 7; Leaving = 48 + 125; }

        public void Leave()
        {
            InMatch = false;
            Arena = null;
            Enemies.Clear();
            NetLib.Clear(Slot[0], 0x404);
        }

        private bool Host { get { return Number == 0; } }
        private int State(int i) { return Arena[0xA0 + i]; }

        // sub_140350B60: who is there; true stops the match ("Connection with other players lost.")
        private bool SomeoneLost()
        {
            byte* a = Arena;
            a[0xA0] = 1; a[0xA4] = 1; a[0xA5] = 0;
            for (int i = 1; i < 3; i++)
            {
                if (a[0xA6] == 0xFF && Slot[i][0x9A] == 0) { a[0xA8] = a[0xA3] = Slot[i][0x47]; a[0xA6] = (byte)i; }
                switch (State(i))
                {
                    case 0:
                        if ((byte)(Slot[i][1] - 4) < 2)
                        {
                            if (Age[i] < 600) { a[0xA0 + i] = 1; a[0xA4]++; }
                            else { a[0xA0 + i] = 3; a[0xA5]++; Slot[i][0x10] = 0; }
                        }
                        break;
                    case 1:
                        if (Age[i] < 300) a[0xA4]++; else a[0xA0 + i] = 2;
                        break;
                    case 2:
                        if (Age[i] >= 600) { a[0xA0 + i] = 3; a[0xA5]++; }
                        else if (Age[i] < 300) a[0xA0 + i] = 1;
                        break;
                    case 3:
                        a[0xA5]++;
                        if (Age[i] >= 3600) a[0xA0 + i] = 4;
                        break;
                    default: a[0xA5]++; break;
                }
            }
            if (a[0xA6] != 0xFF && (State(a[0xA6]) == 0 || State(a[0xA6]) > 2)) a[0xA6] = 0xFF;
            if ((*(uint*)(a + 0x60) & 0x2000) == 0) return false;
            if (a[0xA6] == 0xFF) return true;
            int gone = 0, mask = 0;
            for (int i = 1; i < 3; i++)
            {
                Slot[i][2] = 1;
                if (State(i) == 0) continue;
                if (State(i) < 3) mask |= Slot[i][0xB2] & 1 << a[0xAA];
                else if (State(i) < 5) gone = 1 << Slot[i][0x9A];
            }
            Slot[0][0xB2] = (byte)gone;
            return mask != 0;
        }

        private static int Half(byte* slot, int step) { byte b = slot[0xB3 + step / 2]; return step % 2 == 0 ? b & 0xF : b >> 4; }
        private static void SetHalf(byte* slot, int step, int v)
        {
            byte* b = slot + 0xB3 + step / 2;
            *b = (byte)(step % 2 == 0 ? *b & 0xF0 | v & 0xF : *b & 0xF | v << 4);
        }

        // sub_1403507A0: true once everyone present is at this step
        private bool Everyone(int step)
        {
            int here = Arena[0xA4], n = 0;
            for (int i = 0; i < 3; i++) if (State(i) == 1 || State(i) == 2) if (Half(Slot[i], step) == here) n++;
            if (n == here && here == Arena[0xA3] - Arena[0xA5]) { Timer = 3600; return true; }
            SetHalf(Slot[0], step, here);
            if (step == 3) { SetHalf(Slot[0], 4, 0); SetHalf(Slot[0], 5, 0); }
            if (step == 5) { SetHalf(Slot[0], 6, 0); SetHalf(Slot[0], 7, 0); }
            if (step == 6) { SetHalf(Slot[0], 3, 0); SetHalf(Slot[0], 4, 0); SetHalf(Slot[0], 5, 0); }
            if (Timer <= 0) Stop("timed out waiting at step " + step);
            return false;
        }

        public void Stop(string why) { if (Stopped == null) Stopped = why; if (Arena != null) Arena[0x80] = 7; }

        // sub_140355090
        private void Write()
        {
            byte* s = Slot[0], a = Arena;
            s[1] = a[0xA9]; s[2] = 0;
            s[0x9A] = (byte)Number; s[0x9B] = (byte)(4 + Number);
            if (a[0xA9] == 4)
            {
                if (Host) { s[0x44] = 2; s[0x47] = a[0xA8]; for (int i = 0; i < 8; i++) s[0x48 + i] = Sim.Settings[i]; }
                s[0x98] = 2; s[0x99] = (byte)(Host ? 0 : 1); s[0x9C] = (byte)(47 + Number);
                return;
            }
            if (Host) { s[0x44] = a[0x80]; s[0x45] = a[0x85]; }
            s[0x98] = a[0x80]; s[0x99] = a[0x85]; s[0xAF] = a[0x15E];
        }

        // sub_140353B40
        private void ReadOthers()
        {
            byte* a = Arena;
            uint* flags = (uint*)(a + 0x60);
            *flags &= ~0x40u;
            int same = 1, ready = a[0x85] == 6 || a[0x85] == 7 ? 1 : 0;
            for (int i = 1; i < 3; i++)
            {
                if (Slot[i][1] != 5) continue;
                if (a[0x15E] < Slot[i][0xAF]) *flags |= 0x40;
                if (a[0x15E] == Slot[i][0xAF]) same++;
                if (Slot[i][0x99] == 6 || Slot[i][0x99] == 7) ready++;
            }
            *flags &= ~0x180u;
            if (a[0xA4] <= same) *flags |= 0x80;
            if (a[0xA4] <= ready) *flags |= 0x100;
        }

        private void Go(int step) { Arena[0x85] = (byte)step; FramesInStep = 0; if (step == 6 || step == 8) Timer = 3600; }

        /// <summary>One frame of the game's own update (sub_140353660).</summary>
        public void Update(float dt)
        {
            for (int i = 1; i < 3; i++) Age[i] += dt;
            if (!InMatch) return;
            Timer -= dt;
            FramesInStep++;
            if (Arena == null)
            {
                if (--RoomIn > 0) return;
                Arena = NewArena();                       // the arena room's object (sub_140354D90)
                Arena[0x60] = (byte)(Number == 0 ? 3 : 1);
                Arena[0x80] = 3; Arena[0x84] = 1; Arena[0xA9] = 5;
                LoadLeft = Sim.LoadFrames;
                Timer = 3600;
                return;
            }
            byte* a = Arena;
            uint* flags = (uint*)(a + 0x60);
            switch (a[0x80])
            {
                case 1:
                    if (SomeoneLost()) { Stop("lost in the handshake"); break; }
                    if (a[0x82] == 1) a[0x82] = 2;
                    else if (a[0x82] == 2) { if (a[0xA6] != 0xFF) a[0x82] = 3; }
                    else if (a[0x82] == 3 && a[0xA4] == a[0xA3] && Everyone(0)) { *flags |= 0x2000; a[0x82] = 4; a[0x83] = 1; a[0x80] = 2; }
                    Write();
                    break;
                case 2:
                    if (SomeoneLost()) { Stop("lost in the set-up"); break; }
                    if (a[0x83] == 1) a[0x83] = 3;
                    else if (a[0x83] == 3)
                    {
                        for (int i = 0; i < 3; i++) // sub_1403545F0: every present player's class and deck
                        {
                            if (State(i) != 1 && State(i) != 2) continue;
                            if (Slot[i][0x9B] == 0 || Slot[i][0x98] != Slot[i][0x44]) { if (i == 0) { Stop("own set-up data missing"); return; } continue; }
                            Sim.Loaded.Add(Number + ":" + Slot[i][0x9B] + ":" + Slot[i][MatchArena.BufDeck]);
                        }
                        a[0x83] = 4;
                    }
                    else if (a[0x83] == 4) { if (Everyone(1)) a[0x83] = 5; }
                    else if (a[0x83] == 5) { Arena = null; RoomIn = Sim.MapFrames; return; }
                    Write();
                    break;
                case 3:
                    if (SomeoneLost()) { Stop("lost in the arena room"); break; }
                    if (a[0x84] == 1) { if (LoadLeft > 0) LoadLeft--; else if (Everyone(2)) a[0x84] = 2; }
                    else if (a[0x84] == 2)
                    {
                        *flags |= 0x2000;
                        *(int*)(Slot[0] + 0x94) = Number << 28 | 1 << 24 | ++Sim.ObjectsMade; // this game's own character: another number every time
                        Slot[0][0xC4] = 0x1C; a[0x84] = 3; a[0x85] = 0;
                    }
                    else if (a[0x84] == 3)
                    {
                        a[0x85] = 1;
                        int waiting = 1, made = 1;
                        for (int i = 1; i < 3; i++)
                        {
                            if (State(i) != 1 && State(i) != 2) continue;
                            if (Slot[i][0x9B] == 0 || (byte)(Slot[i][0x44] - 3) >= 3 || *(int*)(Slot[i] + 0x94) <= 0) continue;
                            if (Slot[i][0x9A] != NumberOf[i]) { Stop("a player with a wrong number"); return; }
                            if (Figure[i] == 0) Figure[i] = *(int*)(Slot[i] + 0x94);
                            if (Slot[i][0x99] == 1) made++;
                            if (Slot[i][0xC4] == 0x1C) waiting++;
                        }
                        if (a[0xA4] <= (Host ? made : waiting)) a[0x84] = 4;
                    }
                    else if (Host || Slot[0][0x44] == 4)
                    {
                        a[0x80] = 4; Go(2); a[0x15C] = 0; a[0x15D] = 1; a[0x15E] = 0; a[0x15F] = (byte)Waves.Length;
                        Slot[0][0xC4] = 1;
                        Timer = 3600;
                    }
                    Write();
                    break;
                case 4: Rounds(dt); break;
            }
        }

        // sub_140351220, without the events between the rounds
        private void Rounds(float dt)
        {
            byte* a = Arena;
            uint* flags = (uint*)(a + 0x60);
            if (SomeoneLost()) { Stop("Connection with other players lost."); return; }
            ReadOthers();
            switch (a[0x85])
            {
                case 2:
                    if (FramesInStep > 5 && Everyone(3)) { if (a[0x15F] <= a[0x15D]) *flags |= 0x200; LoadLeft = 20; Go(3); }
                    break;
                case 3:
                    if (LoadLeft > 0) { LoadLeft--; break; }
                    if (Wave == 0 && Enemies.Count == 0) Spawn();
                    if (Everyone(4)) { a[0x15C] = a[0x15D]; Go(5); }
                    break;
                case 5:
                    if (FramesInStep < 60) break;
                    if (Host || (Slot[0][0x44] == 4 && Slot[0][0x45] > 5)) Go(6);
                    break;
                case 6:
                    if (FramesInStep > 90 && (*flags & 0x100) != 0 && Everyone(5)) { Go(7); Seen.Add("fights round " + a[0x15C]); }
                    break;
                case 7:
                    Fight(dt);
                    int left = 0;
                    for (int w = Wave; w < Waves[a[0x15C] - 1].Length; w++) left += Waves[a[0x15C] - 1][w];
                    if (left + Enemies.Count == 0 || (*flags & 0x40) != 0) { Enemies.Clear(); a[0x15E] = a[0x15C]; Go(8); }
                    break;
                case 8:
                    if ((*flags & 0x80) == 0) break;
                    if (!Everyone(6)) break;
                    Wave = 0;
                    if ((*flags & 0x200) != 0) { Go(12); break; }
                    a[0x15D] = (byte)(a[0x15E] + 1);
                    Go(2);
                    break;
                case 12:
                    if (FramesInStep > 60 && Everyone(8)) { a[0x80] = 5; Seen.Add("results"); }
                    break;
            }
            Write();
            WriteEnemies();
        }

        private void Spawn()
        {
            int round = Arena[0x15D], place = 0;
            for (int w = 0; w < Wave; w++) place += Waves[round - 1][w];
            for (int i = 0; i < Waves[round - 1][Wave]; i++)
                Enemies.Add(new Enemy { Handle = EnemySync.Handle(Number, 9, EnemySync.LayoutIndex(round, 40, place + i)), Health = 100 });
            Wave++;
            WaveIn = 0;
        }

        private void Fight(float dt)
        {
            int round = Arena[0x15C];
            if (Sim.Hits(Number) && Enemies.Count > 0) Enemies[0].Health -= 10;
            // sub_1402D6DA0: the lowest health any record of the others has; without health it dies
            foreach (Enemy e in Enemies)
                for (int i = 1; i < 3; i++)
                {
                    if (Slot[i][1] != 5 || Slot[i][2] == 3 || Age[i] > 300) continue;
                    int n = *(int*)(Slot[i] + 0x20C);
                    for (int k = 0; k < n && k < 12; k++)
                    {
                        byte* r = Slot[i] + 0x210 + k * 0x24;
                        if ((*(uint*)r & 0xFFFFFFF) == (e.Handle & 0xFFFFFFF)) { e.Health = Math.Min(e.Health, *(short*)(r + 0x1C)); break; }
                    }
                }
            // a dying enemy writes its record with 0 for a moment, then is gone
            Enemies.RemoveAll(e => e.Health <= -20);
            foreach (Enemy e in Enemies) if (e.Health <= 0) e.Health--;
            if (Enemies.Count == 0 && Wave < Waves[round - 1].Length && ++WaveIn > 120) Spawn();
        }

        private void WriteEnemies()
        {
            int n = 0;
            foreach (Enemy e in Enemies)
            {
                if (n >= 12) break;
                byte* r = Slot[0] + 0x210 + n++ * 0x24;
                NetLib.Clear(r, 0x24);
                *(uint*)r = e.Handle;
                *(short*)(r + 0x1C) = (short)Math.Max(0, e.Health);
                r[0x22] = 1;
            }
            if (n > 0) *(int*)(Slot[0] + 0x20C) = n; // the game never writes "none"
        }
    }

    /// <summary>Several games and what connects them: LobbyNet's part of a match frame, and a network with a little delay.</summary>
    private sealed class Sim : IDisposable
    {
        public readonly List<Game> Games = new List<Game>();
        public readonly byte[] Settings = { 1, 1, 1, 0, 3, 0, 0, 0 };
        public readonly HashSet<string> Loaded = new HashSet<string>();
        public readonly Dictionary<byte, MatchWire.PlayerData> AtStart = new Dictionary<byte, MatchWire.PlayerData>();
        public int PlayersAtStart, LoadFrames = 60, MapFrames = 90, Frame, ObjectsMade;
        public Func<int, bool> Hits = n => true;  // who hits this frame
        public bool Hold = true, Drop = true;
        private readonly Queue<byte[][]> _wire = new Queue<byte[][]>();
        private const int Delay = 3;

        public Sim(int players)
        {
            PlayersAtStart = players;
            for (int i = 0; i < players; i++) Games.Add(new Game(this, i));
            foreach (Game g in Games)
            {
                var others = new List<int>();
                for (int n = 0; n < players; n++) if (n != g.Number) others.Add(n);
                g.Start(others.ToArray());
                Use(g, () => MatchReturn.Begin(g.Number));
            }
        }

        public void Dispose() { foreach (Game g in Games) g.Dispose(); MatchReturn.End(); }

        private static readonly System.Reflection.FieldInfo[] Fields = Array.FindAll(
            typeof(MatchReturn).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public),
            f => !f.IsLiteral && !f.IsInitOnly);

        /// <summary>Runs <paramref name="act"/> with this game's MatchReturn state in place (in the real thing each game has its own process).</summary>
        public void Use(Game g, Action act)
        {
            if (g.ReturnState == null) MatchReturn.End();
            else for (int i = 0; i < Fields.Length; i++) Fields[i].SetValue(null, g.ReturnState[i]);
            act();
            g.ReturnState = Array.ConvertAll(Fields, f => f.GetValue(null));
        }

        public long NowMs { get { return (long)(Frame * 1000L / 60); } }

        public void Run(int frames, Action each = null)
        {
            for (int f = 0; f < frames; f++)
            {
                Frame++;
                if (each != null) each();
                byte[][] came = _wire.Count >= Delay ? _wire.Dequeue() : null;
                foreach (Game g in Games)
                {
                    Receive(g, came);
                    if (g.Frozen) continue;
                    Game game = g;
                    Use(g, () => Tick(game));
                }
                var sent = new byte[Games.Count][];
                foreach (Game g in Games) { sent[g.Number] = g.Published; g.Published = null; }
                _wire.Enqueue(sent);
            }
        }

        // the network thread keeps the newest buffer, also while the game hangs
        private readonly Dictionary<Game, byte[][]> _newest = new Dictionary<Game, byte[][]>();
        private void Receive(Game g, byte[][] came)
        {
            byte[][] mine;
            if (!_newest.TryGetValue(g, out mine)) _newest[g] = mine = new byte[3][];
            for (int i = 1; came != null && i < 3; i++)
                if (g.NumberOf[i] >= 0 && came[g.NumberOf[i]] != null) mine[i] = came[g.NumberOf[i]];
        }

        /// <summary>LobbyNet.TickMatch, then the game's update.</summary>
        private void Tick(Game g)
        {
            byte[][] newest = _newest[g];
            var peers = new List<MatchReturn.Peer>();
            for (int i = 1; i < 3; i++)
            {
                g.New[i] = false;
                byte[] b = newest[i];
                newest[i] = null;
                if (g.InMatch && b != null)
                {
                    g.Left[i] = !PlayerSync.IsArenaPayload(b);
                    if (!g.Left[i]) g.Gone[i] = 0;
                    g.Away[i] |= g.Left[i] && g.Arena != null && g.Arena[0x80] == 4;
                    bool back;
                    bool take = !g.Left[i] & MatchReturn.TakesBack(g.Arena, i, b, out back);
                    g.Misses[i] |= back;
                    if (take)
                    {
                        for (int k = 0; k < 0x400; k++) g.Slot[i][k] = b[k];
                        g.Last[i] = b; g.New[i] = true; g.Age[i] = 0; g.Quiet[i] = 0;
                        if (g.NumberOf[i] == 0) for (int k = 0x44; k < 0x94; k++) g.Slot[0][k] = b[k];
                    }
                }
                if (!g.New[i]) g.Quiet[i]++;
                if (Hold && g.Last[i] != null && !g.Left[i] && g.Quiet[i] > 30 && PlayerHold.Holds(true, false, g.Quiet[i] * 1000L / 60)) g.Age[i] = 0;
                if (g.Left[i] && Drop && MatchReturn.CountsAsLeft(g.Arena, i, ++g.Gone[i], false)) g.Age[i] = 610; // LobbyNet.DropLeavers
                if (g.NumberOf[i] >= 0) peers.Add(new MatchReturn.Peer { Net = i, Number = g.NumberOf[i], Slot = g.Slot[i], Last = g.Last[i] });
            }
            if (g.InMatch)
            {
                MatchReturn.BeforeUpdate(g.Arena, g.Slot[0], peers, NowMs);
                if (MatchReturn.Failed != null) g.Stop(MatchReturn.Failed);
                foreach (MatchReturn.Peer p in peers)
                    if (p.Host && g.Arena != null && g.Arena[0x80] == 4 && MatchReturn.AtSameSpot(g.Arena, p.Last))
                        EnemySync.LetOrphansDie(g.Slot[0], p.Slot, BitConverter.ToInt32(p.Last, 0x20C), g.New[p.Net] ? 1f : 0f);
                for (int i = 1; i < 3; i++) // LobbyNet.KeepFigures
                    switch (MatchReturn.FigureOf(g.Arena, i, g.Slot[i], (uint)g.Figure[i], g.Misses[i], g.Away[i]))
                    {
                        case MatchReturn.Figure.Remove: g.Figure[i] = 0; break;
                        case MatchReturn.Figure.Create: g.Figure[i] = *(int*)(g.Slot[i] + 0x94); g.Misses[i] = g.Away[i] = false; g.Made++; break;
                    }
                if (g.Enemies.Count == 0) *(int*)(g.Slot[0] + 0x20C) = 0; // EnemySync.Stamp
            }
            byte[] mine = NetLib.Copy(g.Slot[0], 0x400);
            if (!MatchReturn.Visible(g.Arena)) mine[1] = 0;
            g.Published = mine;
            if (g.Number == 0 && g.Arena != null && g.Arena[0xA9] == 4)
                for (int i = 0; i < 3; i++) { MatchWire.PlayerData d = MatchReturn.ReadHandshake(g.Slot[i]); if (d != null) AtStart[d.Number] = d; }
            if (g.Leaving > 0)
            {
                if (--g.Leaving == 125) g.Arena = null;
                if (g.Leaving == 0) g.Leave();
                return;
            }
            g.Update(1f);
            if (g.Stopped != null && g.InMatch) g.Leave();
        }

        /// <summary>The host's answer and the way back in, as MatchNet.GoBack starts it.</summary>
        public void GoBack(Game g, params int[] numbers)
        {
            var slots = new List<byte>(); var all = new List<byte>(); var others = new List<MatchWire.PlayerData>();
            foreach (int n in numbers) { slots.Add((byte)n); all.Add((byte)n); if (n != g.Number) others.Add(AtStart[(byte)n]); }
            MatchWire.Message go;
            Check(MatchWire.TryRead(MatchWire.ReturnGoMessage(Settings, slots, all, others), out go), "the host's answer can be read");
            var rest = new List<int>(numbers);
            rest.Remove(g.Number);
            g.Start(rest.ToArray());
            Use(g, () => { MatchReturn.Begin(g.Number); MatchReturn.FromLobby(go, g.Number, NowMs); });
        }

        public int Until(Func<bool> what, int most, string message)
        {
            int f = 0;
            while (!what()) { if (Environment.GetEnvironmentVariable("MNTRACE") != null && f % 300 == 0) Console.WriteLine("      " + f + ": " + Describe()); // TRACE
                Check(f++ < most, message + " (after " + most + " frames; " + Describe() + ")"); Run(1); }
            return f;
        }

        public string Describe()
        {
            var parts = new List<string>();
            foreach (Game g in Games)
                parts.Add("player " + g.Number + ": " + (g.Stopped ?? "") + (g.Arena == null ? " no arena" : " phase " + g.Arena[0x80] + " step " + g.Arena[0x85] +
                    " room " + g.Arena[0x84] + " round " + g.Arena[0x15C] + " done " + g.Arena[0x15E] + " states " + g.Arena[0xA1] + g.Arena[0xA2] + " there " + g.Arena[0xA4] + "/" + g.Arena[0xA3] + " gone " + g.Arena[0xA5] + " enemies " + g.Enemies.Count));
            return string.Join("; ", parts.ToArray());
        }
    }

    /// <summary>How <paramref name="g"/>'s arena sees net slot <paramref name="net"/> (0 without an arena).</summary>
    private static int Sees(Game g, int net) { return g.Arena == null ? 0 : g.Arena[0xA0 + net]; }
    private static int Round(Game g) { return g.Arena == null ? 0 : g.Arena[0x15C]; }
    private static bool Fights(Game g) { return g.Arena != null && g.Arena[0x80] == 4 && g.Arena[0x85] == 7; }
    private static bool Finished(Game g) { return g.Arena != null && g.Arena[0x80] == 5; }

    /// <summary>Everyone who plays sees everyone else who does, with the handle their own game uses now, and nobody else.</summary>
    private static void SeeEachOther(Sim s, string when)
    {
        foreach (Game g in s.Games)
        {
            if (g.Arena == null) continue;
            for (int i = 1; i < 3; i++)
            {
                if (g.NumberOf[i] < 0) continue;
                int expected = Sees(g, i) == 1 || Sees(g, i) == 2 ? *(int*)(s.Games[g.NumberOf[i]].Slot[0] + 0x94) : 0;
                Check(g.Figure[i] == expected, when + ": player " + g.Number + " shows player " + g.NumberOf[i] + " as 0x" + g.Figure[i].ToString("X") + ", not 0x" + expected.ToString("X"));
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ whole matches

    /// <summary>The port of the arena's rules plays a normal match to its end, as the real one does.</summary>
    public static void NormalMatch()
    {
        for (int players = 2; players <= 3; players++)
            using (var s = new Sim(players))
            {
                int frames = s.Until(() => s.Games.TrueForAll(Finished), 60000, players + " players finish their match");
                foreach (Game g in s.Games)
                    Check(string.Join(",", g.Seen.ToArray()) == "fights round 1,fights round 2,fights round 3,fights round 4,results", "every round once: " + string.Join(",", g.Seen.ToArray()));
                Check(s.Games.TrueForAll(g => g.Made == 0), "nobody's character was replaced");
                Check(frames > 1000, "it was a real match");
            }
    }

    /// <summary>The ninth test: the second game hangs for 24 s. Before, the others counted it as gone after 10 s and it left.</summary>
    public static void HangIsHeld()
    {
        using (var s = new Sim(2))
        {
            s.Until(() => s.Games[1].Seen.Contains("fights round 2"), 20000, "round 2 begins");
            s.Hits = n => false;
            s.Games[1].Frozen = true;
            s.Run(24 * 60);
            Check(Sees(s.Games[0], 1) == 1, "the host still has the player: " + s.Describe());
            s.Games[1].Frozen = false;
            s.Run(30);
            Check(s.Games[1].Stopped == null && Fights(s.Games[1]), "the player fights on: " + s.Describe());
            SeeEachOther(s, "after a short hang");
            s.Hits = n => true;
            s.Until(() => s.Games.TrueForAll(Finished), 40000, "both finish");
        }
        using (var s = new Sim(2) { Hold = false }) // what the same hang did before
        {
            s.Until(() => s.Games[1].Seen.Contains("fights round 2"), 20000, "round 2 begins");
            s.Hits = n => false;
            s.Games[1].Frozen = true;
            s.Run(24 * 60);
            Check(Sees(s.Games[0], 1) == 3, "without holding, the host counts the player as gone after 600 frames");
        }
    }

    /// <summary>A hang longer than the hold: the host plays on alone, even into later rounds, and the player catches up in the arena.</summary>
    public static void LongHangCatchesUp()
    {
        foreach (int seconds in new[] { 45, 90 })
            using (var s = new Sim(2))
            {
                Game host = s.Games[0], other = s.Games[1];
                s.Until(() => other.Seen.Contains("fights round 1"), 20000, "round 1 begins");
                s.Hits = n => s.Frame % 20 == 0; // slowly, so the rounds last
                other.Frozen = true;
                s.Run(seconds * 60);
                Check(Sees(host, 1) >= 3 && host.Figure[1] == 0, "the player is gone for the host, and so is their character");
                int round = Round(host);
                other.Frozen = false;
                s.Until(() => Sees(host, 1) == 1, 6000, "the host takes the player back");
                Check(other.Stopped == null, "it never left the arena");
                s.Run(5);
                SeeEachOther(s, "after a long hang");
                s.Until(() => Fights(host) && Fights(other) && Round(host) == Round(other), 6000, "both fight in the same round");
                Check(seconds == 45 || round > 1, "the host was a round ahead by then");
                s.Hits = n => true;
                s.Until(() => s.Games.TrueForAll(Finished), 60000, "both finish");
                Check(host.Stopped == null && other.Stopped == null, "nobody was thrown out");
            }
    }

    /// <summary>The others are two rounds or more ahead by then: the rounds in between are left out, not waited for.</summary>
    public static void RoundsAheadAreSkipped()
    {
        for (int players = 2; players <= 3; players++)
            using (var s = new Sim(players))
            {
                Game host = s.Games[0], other = s.Games[1];
                s.Until(() => other.Seen.Contains("fights round 1"), 20000, "round 1 begins");
                s.Hits = n => Round(host) < 3 && n == 0; // fast through two rounds, then they wait in the third
                other.Frozen = true;
                s.Until(() => Fights(host) && Round(host) == 3 && Sees(host, 1) >= 3, 9000, "the host is two rounds ahead");
                other.Frozen = false;
                s.Until(() => Sees(host, 1) == 1 && Fights(other) && Round(other) == 3, 4000, "the player is in the third round with them");
                Check(string.Join(",", other.Seen.ToArray()) == "fights round 1,fights round 3", "straight there: " + string.Join(",", other.Seen.ToArray()));
                s.Hits = n => true;
                s.Until(() => s.Games.TrueForAll(Finished), 60000, "all finish");
            }
        using (var s = new Sim(2)) // the same while coming back from the lobby: the host runs ahead during the first round there
        {
            Game host = s.Games[0], other = s.Games[1];
            s.Until(() => host.Seen.Contains("fights round 1"), 20000, "round 1 begins");
            s.Hits = n => false;
            other.Leave();
            s.Run(120);
            s.GoBack(other, 0, 1);
            s.Until(() => other.Arena != null && other.Arena[0x80] == 4, 6000, "the rounds begin for the player");
            other.Frozen = true;
            s.Hits = n => Round(host) < 3;
            s.Until(() => Fights(host) && Round(host) == 3, 9000, "the host runs ahead");
            other.Frozen = false;
            s.Until(() => Sees(host, 1) == 1 && Fights(other) && Round(other) == 3, 4000, "the player is in the third round with them");
            s.Hits = n => true;
            s.Until(() => s.Games.TrueForAll(Finished), 60000, "both finish");
        }
    }

    /// <summary>Thrown out or crashed: back from the lobby, in every round and at every moment of it.</summary>
    public static void BackFromTheLobby()
    {
        for (int round = 1; round <= 4; round++)
            for (int wait = 0; wait <= 400; wait += 80)
                using (var s = new Sim(2))
                {
                    Game host = s.Games[0], other = s.Games[1];
                    int r = round;
                    s.Hits = n => s.Frame % 6 == 0 && Round(host) < 4; // (the last round is one enemy: it must not fall meanwhile)
                    s.Until(() => host.Seen.Contains("fights round " + r), 60000, "round " + r + " begins");
                    s.Run(wait);
                    if (Finished(host)) continue;
                    s.Hits = n => n == 0 && r < 4 && s.Frame % 60 == 0;
                    other.Leave();
                    s.Run(120);
                    s.Loaded.Clear();
                    s.GoBack(other, 0, 1);
                    s.Until(() => Sees(host, 1) == 1 && Fights(other) && Round(host) == Round(other), 12000,
                        "round " + r + " + " + wait + ": the player is back in the match");
                    s.Run(5);
                    SeeEachOther(s, "back from the lobby");
                    Check(s.Loaded.Contains("1:4:0") && s.Loaded.Contains("1:5:16"), "the set-up loaded both characters and decks: " + string.Join(" ", new List<string>(s.Loaded).ToArray()));
                    s.Until(() => other.Enemies.Count == 0 || host.Enemies.Count == 0 || Same(host, other), 4000, "the enemies become the host's");
                    s.Hits = n => true;
                    s.Until(() => s.Games.TrueForAll(Finished), 60000, "round " + r + " + " + wait + ": both finish");
                    Check(host.Stopped == null && other.Stopped == null, "nobody was thrown out");
                }
    }

    private static bool Same(Game a, Game b)
    {
        if (a.Enemies.Count != b.Enemies.Count) return false;
        foreach (Enemy e in a.Enemies) if (!b.Enemies.Exists(x => (x.Handle & 0xFFFFFFF) == (e.Handle & 0xFFFFFFF))) return false;
        return true;
    }

    /// <summary>Three players: the two who stay don't stop for the third, who comes back; one who never does is no problem either.</summary>
    public static void ThreePlayers()
    {
        using (var s = new Sim(3))
        {
            Game host = s.Games[0], second = s.Games[1], third = s.Games[2];
            s.Hits = n => s.Frame % 8 == 0;
            s.Until(() => host.Seen.Contains("fights round 2"), 60000, "round 2 begins");
            second.Leave();
            s.Until(() => Sees(host, 1) == 3 && Sees(third, 2) == 3, 1200, "both count the player as gone");
            s.Until(() => host.Seen.Contains("fights round 3"), 60000, "they go on without them");
            s.Hits = n => n != 1 && s.Frame % 60 == 0;
            s.GoBack(second, 0, 1, 2);
            s.Until(() => Sees(host, 1) == 1 && Sees(third, 2) == 1 && Fights(second), 12000, "both take the player back");
            s.Run(5);
            SeeEachOther(s, "three players again");
            s.Hits = n => true;
            s.Until(() => s.Games.TrueForAll(Finished), 60000, "all three finish");
        }
        using (var s = new Sim(3)) // the third is gone for good when the second comes back
        {
            Game host = s.Games[0], second = s.Games[1], third = s.Games[2];
            s.Hits = n => s.Frame % 8 == 0;
            s.Until(() => host.Seen.Contains("fights round 1"), 60000, "round 1 begins");
            third.Leave();
            second.Leave();
            s.Run(1300);
            s.Hits = n => n == 0 && s.Frame % 60 == 0;
            s.GoBack(second, 0, 1);
            s.Until(() => Sees(host, 1) == 1 && Fights(second), 12000, "the second is back although the match started with three");
            s.Run(5);
            SeeEachOther(s, "without the third");
            s.Hits = n => true;
            s.Until(() => Finished(host) && Finished(second), 60000, "both finish without the third");
        }
    }

    /// <summary>
    /// The tenth test: the second player left in round 2, and the host stood at "round over" for 12 s. Whoever stays goes
    /// on after about a second now, and the player can still come back.
    /// </summary>
    public static void LeaversAreGone()
    {
        for (int players = 2; players <= 3; players++)
            foreach (bool drop in new[] { true, false })
                using (var s = new Sim(players) { Drop = drop })
                {
                    Game host = s.Games[0], other = s.Games[1];
                    s.Hits = n => s.Frame % 8 == 0;
                    s.Until(() => host.Seen.Contains("fights round 2"), 60000, "round 2 begins");
                    s.Run(60);
                    s.Hits = n => true; // the round is over long before 600 frames are
                    other.Quit();
                    int frames = s.Until(() => Sees(host, 1) >= 3, 1500, "the player is gone for the host");
                    if (!drop) { Check(frames > 590, "by the rule for lost connections: " + frames + " frames"); continue; }
                    Check(frames <= MatchReturn.LeaveFrames + 10, "a player who left is gone after a second, not after " + frames + " frames");
                    s.Run(3);
                    Check(host.Figure[1] == 0, "and so is their character");
                    s.Until(() => host.Seen.Contains("fights round 3"), 900, "the round after comes without waiting");
                    Check(host.Stopped == null, "the host plays on");
                    for (int i = 2; i < players; i++) Check(Sees(s.Games[i], 2) >= 3 && s.Games[i].Stopped == null, "so does everyone else");
                    s.Hits = n => n == 0 && s.Frame % 60 == 0;
                    Check(!other.InMatch, "they are in the lobby by now");
                    s.GoBack(other, players == 2 ? new[] { 0, 1 } : new[] { 0, 1, 2 });
                    s.Until(() => Sees(host, 1) == 1 && Fights(other), 12000, "and can come back");
                    s.Run(MatchReturn.LeaveFrames + 30);
                    Check(Sees(host, 1) == 1, "for good");
                    SeeEachOther(s, "after leaving and coming back");
                    s.Hits = n => true;
                    s.Until(() => s.Games.TrueForAll(Finished), 60000, "all finish");
                }

        // the rule itself
        byte* a = stackalloc byte[0x200];
        NetLib.Clear(a, 0x200);
        a[MatchArena.Phase] = MatchArena.PhaseRounds; a[MatchArena.RoundStep] = MatchArena.StepFight; a[MatchArena.SlotStates + 1] = 1;
        Check(MatchReturn.CountsAsLeft(a, 1, 60, false) && !MatchReturn.CountsAsLeft(a, 1, 59, false), "after a second");
        Check(!MatchReturn.CountsAsLeft(a, 1, 600, true), "not during a group command");
        Check(!MatchReturn.CountsAsLeft(null, 1, 600, false), "not without an arena");
        a[MatchArena.RoundStep] = MatchArena.StepOver;
        Check(MatchReturn.CountsAsLeft(a, 1, 60, false), "when a round is over");
        a[MatchArena.RoundStep] = 12;
        Check(!MatchReturn.CountsAsLeft(a, 1, 600, false), "not at the end of the match");
        a[MatchArena.RoundStep] = 7; a[MatchArena.Phase] = MatchArena.PhaseResults;
        Check(!MatchReturn.CountsAsLeft(a, 1, 600, false), "nor with the results");
        a[MatchArena.Phase] = MatchArena.PhaseRounds;
        for (byte state = 0; state < 5; state++)
        {
            a[MatchArena.SlotStates + 1] = state;
            Check(MatchReturn.CountsAsLeft(a, 1, 60, false) == (state == 1 || state == 2), "only one who is there: " + state);
        }
        // a stopped arena is seen by nobody, and neither is what comes after it
        MatchReturn.Begin(1);
        Check(MatchReturn.Visible(null) && MatchReturn.Visible(a), "as long as it runs");
        a[MatchArena.Phase] = MatchArena.PhaseStopped;
        Check(!MatchReturn.Visible(a) && !MatchReturn.Visible(null), "stopped, and on the way to the lobby");
        MatchReturn.Begin(1);
        Check(MatchReturn.Visible(null), "the next match starts afresh");
        MatchReturn.End();
    }

    /// <summary>The host finishes while the player is still loading: they get told, and nobody hangs.</summary>
    public static void TooLate()
    {
        using (var s = new Sim(2))
        {
            Game host = s.Games[0], other = s.Games[1];
            s.Until(() => host.Seen.Contains("fights round 4"), 60000, "the last round begins");
            other.Leave();
            s.Run(60);
            s.LoadFrames = 2000;
            s.GoBack(other, 0, 1);
            s.Until(() => Finished(host), 6000, "the host finishes");
            s.Until(() => other.Stopped != null, 6000, "the player hears about it");
            Check(other.Stopped.StartsWith("The match ended"), "in words: " + other.Stopped);
        }
    }

    // ------------------------------------------------------------------------------------------------ the messages and answers

    public static void Messages()
    {
        var settings = new byte[] { 1, 1, 1, 0, 3, 5, 0, 0 };
        byte[] running = MatchWire.RunningMessage(settings, 3, new byte[] { 0, 1 }, new byte[] { 0, 1 }, new byte[] { 4, 5 }, new[] { true, false });
        MatchWire.Message m;
        Check(MatchWire.TryRead(running, out m) && m.Kind == MatchWire.Running && m.Round == 3 && m.MemberSlots.Length == 2 && m.MemberClasses[1] == 5 &&
              m.MemberPlaying[0] && !m.MemberPlaying[1] && m.Settings[5] == 5, "Running round trip");
        var deck = new byte[MatchWire.DeckBytes];
        deck[0] = 0x34; deck[1] = 0x01; deck[8] = 0x50; deck[2] = 9;
        Check(MatchWire.TryRead(MatchWire.ReturnMessage(6, deck), out m) && m.Players.Length == 1 && m.Players[0].Class == 6 &&
              m.Players[0].Commands().SetEquals(new ushort[] { 0x134, 0x50 }), "Return round trip: the ids of the deck, not its levels");
        var others = new[] { new MatchWire.PlayerData { Number = 0, Class = 4, Keyblade = 47, Deck = deck }, new MatchWire.PlayerData { Number = 2, Class = 6, Keyblade = 9, Deck = deck } };
        byte[] go = MatchWire.ReturnGoMessage(settings, new byte[] { 0, 4, 2 }, new byte[] { 0, 1, 2 }, others);
        Check(go.Length == MatchWire.MaxMessageBytes, "the longest message is the declared one");
        Check(MatchWire.TryRead(go, out m) && m.MemberSlots[1] == 4 && m.Players.Length == 2 && m.Players[1].Number == 2 && m.Players[1].Keyblade == 9 && m.Players[0].Deck[0] == 0x34, "ReturnGo round trip");
        Check(MatchWire.TryRead(MatchWire.SeatMessage(1, 4), out m) && m.MemberNumbers[0] == 1 && m.MemberSlots[0] == 4, "Seat round trip");

        // every shorter or longer version, and values nobody sends, are refused
        foreach (byte[] good in new[] { running, MatchWire.ReturnMessage(6, deck), go, MatchWire.SeatMessage(1, 4) })
        {
            for (int n = 2; n < good.Length; n++) { var cut = new byte[n]; Array.Copy(good, cut, n); Check(!MatchWire.TryRead(cut, out m), MatchWire.KindName(good[1]) + " cut to " + n); }
            var longer = new byte[good.Length + 1]; Array.Copy(good, longer, good.Length); Check(!MatchWire.TryRead(longer, out m), "one byte too many");
        }
        int members = 4 + MatchWire.SettingsBytes;
        Refused(running, 3 + MatchWire.SettingsBytes, 0, "nobody in the match");
        Refused(running, 3 + MatchWire.SettingsBytes, 9, "more members than bytes");
        Refused(running, members, 6, "a session slot that does not exist");
        Refused(running, members + 1, 1, "the host is not listed first");
        Refused(running, members + 2, 3, "a class outside the arena");
        Refused(running, members + 3, 2, "neither playing nor not");
        Refused(running, members + 5, 0, "the same number twice");
        Refused(MatchWire.ReturnMessage(6, deck), 2, 7, "a character that does not exist");
        Refused(go, 3 + MatchWire.SettingsBytes + 6, 5, "data of someone who is not in the match");
        Refused(go, 3 + MatchWire.SettingsBytes + 6 + 1, 0, "a player without a character");
        Refused(MatchWire.SeatMessage(1, 4), 2, 3, "a player number that does not exist");
        Refused(MatchWire.SeatMessage(1, 4), 3, 6, "a session slot that does not exist");
    }

    private static void Refused(byte[] good, int at, byte value, string why)
    {
        var b = (byte[])good.Clone();
        b[at] = value;
        MatchWire.Message m;
        Check(!MatchWire.TryRead(b, out m), why);
    }

    public static void Answers()
    {
        byte[] slots = { 0, 1, 2 }, numbers = { 0, 1, 2 };
        var here = new HashSet<byte> { 0, 1, 2, 3 };
        Func<byte, bool> inSession = s => here.Contains(s);
        Check(MatchRules.FreeSeat(slots, numbers, new[] { true, false, true }, 1, inSession) == 1, "my own seat");
        Check(MatchRules.FreeSeat(slots, numbers, new[] { true, true, true }, 1, inSession) == -1, "I am playing");
        Check(MatchRules.FreeSeat(slots, numbers, new[] { true, false, true }, 3, inSession) == -1, "someone else's seat, and they are still around");
        here.Remove(1);
        Check(MatchRules.FreeSeat(slots, numbers, new[] { true, false, true }, 3, inSession) == 1, "its player left the session: I may be them again");
        Check(MatchRules.FreeSeat(slots, numbers, new[] { false, true, true }, 0, inSession) == -1, "never the host's");

        var deck = new byte[MatchWire.DeckBytes];
        deck[0] = 10; deck[8] = 20;
        var start = new Dictionary<byte, MatchWire.PlayerData> { { 1, new MatchWire.PlayerData { Number = 1, Class = 4, Deck = deck } } };
        var fewer = new byte[MatchWire.DeckBytes]; fewer[80] = 20;
        var more = (byte[])deck.Clone(); more[16] = 30;
        byte number;
        bool[] playing = { true, false, true };
        Func<bool, bool, byte, byte[], byte> ask = (running, rooms, cls, d) =>
            MatchRules.AnswerReturn(running, rooms, slots, numbers, playing, inSession, start, 1, new MatchWire.PlayerData { Class = cls, Deck = d }, out number);
        Check(ask(true, false, 4, deck) == 0 && MatchRules.AnswerReturn(true, false, slots, numbers, playing, inSession, start, 1, start[1], out number) == 0 && number == 1, "welcome back");
        Check(ask(true, false, 4, fewer) == 0, "fewer commands, or in other places, are fine");
        Check(ask(true, false, 4, more) == MatchWire.DenyDeck, "a command the others have not loaded");
        Check(ask(true, false, 5, deck) == MatchWire.DenyCharacter, "another character");
        Check(ask(false, false, 4, deck) == MatchWire.DenyOver, "the match is over");
        Check(ask(true, true, 4, deck) == MatchWire.DenyRooms, "the battle that changes rooms");
        playing[1] = true;
        Check(ask(true, false, 4, deck) == MatchWire.DenySeat, "nobody is missing");

        // three players, 1 and 2 dropped: the first one back gets an arena without the other, whose seat then stays closed
        var cameBack = new Dictionary<byte, MatchRules.CameBack> { { 1, new MatchRules.CameBack { Without = 1 << 2, AtMs = 1000 } } };
        Func<bool[], long, string> taken = (now, ms) => string.Join(",", Array.ConvertAll(MatchRules.SeatsTaken(numbers, now, cameBack, ms), t => t ? "1" : "0"));
        Check(taken(new[] { true, false, false }, 2000) == "1,0,1", "while 1 is on the way, 2 can't come; 1 can try again");
        Check(taken(new[] { true, true, false }, 9000000) == "1,1,1", "nor while 1 plays");
        Check(taken(new[] { true, false, false }, 1000 + MatchReturn.LimitMs + MatchReturn.GuardMs) == "1,0,0", "1 never made it, or is gone again: both seats are free");
        cameBack[1].Without = 0;
        Check(taken(new[] { true, true, false }, 2000) == "1,1,0", "2 dropped after 1 came back, so 1 knows them");
        foreach (byte reason in new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 200 }) Check(MatchRules.DenyText(reason).Length > 0, "every refusal has words");
    }
}
