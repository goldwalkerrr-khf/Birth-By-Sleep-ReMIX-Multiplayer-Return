using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Game;
using MirageNet.Net;

/// <summary>
/// Command Board between players (docs/RE-NOTES.md §24). <see cref="Player"/> is the board's own network code, ported from
/// the game (CBdNetwork: the start in five steps and the lockstep); <see cref="Table"/> connects several of them the way
/// LobbyNet does, over a network that is late and loses packets. No game memory is touched.
/// </summary>
internal static unsafe class BoardTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private const int DataBytes = 0x18CA; // each player's board data (cards)

    /// <summary>
    /// A stand-in for the board itself: turns with decisions, whose result depends on the buttons and the random numbers,
    /// and stretches in between in which nobody decides. Two of them stay the same only if every step is.
    /// </summary>
    private sealed class Board
    {
        public uint Random;
        public readonly int[] Score = new int[3];
        public int Turn, Free = 30, Deciding, Taken;

        public int Decides { get { return Free > 0 ? -1 : Turn; } }

        public void Step(uint buttons)
        {
            Random = Random * 1103515245u + 12345u;
            Taken++;
            if (Free > 0)
            {
                Score[(Random >> 16) % 3] += (int)(Random >> 20) % 5;
                if (--Free == 0) Deciding = 20 + (int)((Random >> 16) % 60);
                return;
            }
            Score[Turn] += (int)((buttons * 2654435761u ^ Random) >> 24);
            if (--Deciding > 0) return;
            Turn = (Turn + 1) % 3;
            Free = 15 + (int)((Random >> 16) % 70);
        }

        public string Text { get { return Turn + ":" + Score[0] + "," + Score[1] + "," + Score[2] + ":" + Random; } }

        public uint Sum
        {
            get { fixed (int* s = Score) return BoardMatch.Sum(2166136261u ^ (uint)Turn, (byte*)s, 12); }
        }
    }

    /// <summary>One game: the six buffers of channel A, and CBdNetwork (sub_140396640) working on them.</summary>
    private sealed class Player : IDisposable
    {
        public readonly int Number, Humans, Most;
        public readonly byte*[] A = new byte*[6];
        public readonly float[] Age = new float[6];
        public readonly byte[] Data = new byte[DataBytes];
        public readonly byte[][] Others = new byte[3][];     // by net slot
        public readonly sbyte[] SlotOf = { -1, -1, -1 };     // +0x14
        public readonly Board Board = new Board();
        public readonly BoardMatch.Comparison Checks = new BoardMatch.Comparison();
        public readonly Dictionary<int, string> Seen = new Dictionary<int, string>();
        public readonly int[] Away = new int[6];             // LobbyNet.AwayFrames, by net slot
        public int Stage, Speed = 6, LoadFrames;             // Speed: frames it manages out of six
        public string Lost;
        private readonly IntPtr _memory = Marshal.AllocHGlobal(6 * 0x404);
        private readonly Random _buttons;
        private uint _flags;
        private float _timer, _stalled;
        private int _block;

        public Player(int number, int humans, int most)
        {
            Number = number; Humans = humans; Most = most;
            _buttons = new Random(77 + number);
            for (int i = 0; i < 6; i++) { A[i] = (byte*)_memory + i * 0x404; NetLib.Clear(A[i], 0x404); }
            for (int i = 0; i < DataBytes; i++) Data[i] = (byte)(number * 85 + i * 7);
        }

        public void Dispose() { Marshal.FreeHGlobal(_memory); }

        private bool Host { get { return Number == 0; } }
        private static ushort* Word(byte* p, int at) { return (ushort*)(p + at); }
        private bool In(int slot, ushort step) { return (sbyte)A[slot][0x96] >= 0 && A[0][0x49 + A[slot][0x96]] != 0 && *Word(A[slot], 0x94) == step; }

        // sub_140397170
        private void Open()
        {
            if (Host) { *Word(A[0], 0x44) = 1; *(uint*)(A[0] + 0x50) = 987654321; A[0][0x48] = (byte)Humans; }
            for (int i = 0; i < 3; i++) A[i][0x96] = 3;
            _timer = 0;
        }

        // sub_140396F50: 1 everyone is in, 0 not yet, -1 no
        private int Gather()
        {
            byte* me = A[0];
            _timer++;
            me[1] = 6; *Word(me, 0x94) = 1; me[0x96] = (byte)Number; me[0x97] = (byte)(4 + Number);
            int result = 0;
            if (Host)
            {
                int n = 1;
                me[0x49] = 1;
                for (int i = 1; i < Most; i++)
                    if (A[i][1] == 6 && *Word(A[i], 0x94) == 1) { n++; me[0x49 + (sbyte)A[i][0x96]] = 1; }
                if (n < me[0x48] && _timer < 3600f) return 0;
                byte count = 0;
                for (int i = 0; i < Most; i++) if (me[0x49 + i] != 0) count++;
                me[0x46] = (byte)Most; me[0x47] = count; *Word(me, 0x44) = 2;
                result = 1;
            }
            else
            {
                bool late = _timer >= 3600f;
                if (*Word(me, 0x44) == 2) result = 1;
                else if (!late) return 0;
                else result = 1;
            }
            int found = 0;
            for (int i = 0; i < 3; i++)
                if (A[i][1] == 6 && me[0x49 + (sbyte)A[i][0x96]] != 0) { SlotOf[A[i][0x96]] = (sbyte)i; found++; }
            _timer = 0;
            return found == me[0x47] ? result : -1;
        }

        // sub_1403971F0
        private bool Agree()
        {
            _timer++;
            *Word(A[0], 0x94) = 2;
            bool done = false;
            if (Host)
            {
                int n = 0;
                for (int i = 0; i < A[0][0x46]; i++) if (In(i, 2)) n++;
                if (n == A[0][0x47]) { *Word(A[0], 0x44) = 0; done = true; }
            }
            if (!done && *Word(A[0], 0x44) != 0)
            {
                if (_timer < 600f) return false;
                *Word(A[0], 0x46) = 0;
                return true;
            }
            *Word(A[0], 0x94) = 0;
            _timer = 0;
            return true;
        }

        // sub_140397640
        private bool Prepare()
        {
            bool go = false;
            if (Host)
            {
                int n = 0;
                for (int i = 0; i < A[0][0x46]; i++) if (In(i, 0)) n++;
                if (n == A[0][0x47]) { *Word(A[0], 0x44) = 0x1000; go = true; }
            }
            if (!go && *Word(A[0], 0x44) != 0x1000) return Slow();
            for (int i = 1; i < A[0][0x46]; i++) Others[i] = new byte[DataBytes];
            _block = -1;
            _timer = 0;
            return true;
        }

        private bool Slow() { if (++_timer >= 3600f) _flags |= 1; return false; }

        // sub_140397320
        private bool Exchange()
        {
            byte* me = A[0];
            int slots = me[0x46], players = me[0x47], step = *Word(me, 0x44);
            bool end = false;
            if (step == 0x1000) _block = 0;
            else if (step == 3) end = true;
            else if (_block >= 0) _block = Math.Max(0, step - 0x1000);
            if (_block >= 0 && !end)
            {
                *Word(me, 0x94) = (ushort)(_block + 0x1000);
                int at = _block * 0x200;
                if (at < DataBytes)
                {
                    int size = Math.Min(0x200, DataBytes - at);
                    *Word(me, 0xCE) = (ushort)_block;
                    *(int*)(me + 0xD0) = size;
                    for (int i = 0; i < size; i++) me[0xD4 + i] = Data[at + i];
                    int got = 0;
                    for (int i = 1; i < slots; i++)
                    {
                        if (!In(i, *Word(me, 0x94)) || *Word(A[i], 0xCE) != _block || *(int*)(A[i] + 0xD0) != size) continue;
                        for (int k = 0; k < size; k++) Others[i][at + k] = A[i][0xD4 + k];
                        got++;
                    }
                    *Word(me, 0xCC) = (ushort)got;
                    if (Host)
                    {
                        int n = 0;
                        for (int i = 0; i < slots; i++) if (In(i, *Word(me, 0x94)) && *Word(A[i], 0xCC) == players - 1) n++;
                        if (n == players) ++*Word(me, 0x44);
                    }
                }
                else
                {
                    if (Host) *Word(me, 0x44) = 3;
                    end = true;
                }
            }
            if (!end) return Slow();
            _timer = 0;
            return true;
        }

        // sub_140397770
        private bool Finish()
        {
            *Word(A[0], 0x94) = 3;
            for (int i = 0; i < 0x208; i++) A[0][0xCC + i] = 0;
            bool go = false;
            if (Host)
            {
                int n = 0;
                for (int i = 0; i < A[0][0x46]; i++) if (In(i, 3)) n++;
                if (n == A[0][0x47]) { *Word(A[0], 0x44) = 0; go = true; }
            }
            if (!go && *Word(A[0], 0x44) != 0) return Slow();
            *Word(A[0], 0x94) = 0;
            _timer = 0;
            return true;
        }

        /// <summary>sub_1403969D0: whether this frame takes a step, and with which buttons.</summary>
        private bool Lockstep(uint buttons, out uint used)
        {
            int decides = Board.Decides, whom = decides;
            bool mine = A[0][0x49 + decides] == 0 ? Number == 0 : Number == decides;
            if (A[0][0x49 + decides] == 0) whom = 0;
            uint* my = (uint*)(A[0] + 0xCC);
            *(short*)(A[0] + 0xC8) = (short)decides;
            *(short*)(A[0] + 0xC6) = (short)Board.Turn;
            used = 0;
            if (mine)
            {
                _flags &= ~0x200u;
                uint own = *my, least = own, most = own;
                uint* ahead = null;
                for (int i = 0; i < A[0][0x46]; i++)
                {
                    if (i == Number || A[0][0x49 + i] == 0) continue;
                    uint* p = (uint*)(A[SlotOf[i]] + 0xCC);
                    if (*p < least) least = *p; else if (most < *p) { ahead = p; most = *p; }
                }
                if ((_flags & 0x100) == 0)
                {
                    if (own - least < 0xC0)
                    {
                        *my = own + 1;
                        if (most <= own) my[(own + 1) % 0xC0 + 1] = used = buttons;
                        else used = ahead[(own + 1) % 0xC0 + 1];
                        return true;
                    }
                    _flags |= 0x100;
                }
                else if (own - least < 0x60) _flags &= ~0x100u;
                return false;
            }
            _flags &= ~0x100u;
            byte* slot = A[SlotOf[whom]];
            uint* their = (uint*)(slot + 0xCC);
            uint theirs = *their, mySteps = *my;
            uint behind = (int)their[theirs % 0xC0 + 1] >= 0 && *(short*)(slot + 0xC8) == decides ? 1u : 0u;
            if ((_flags & 0x200) == 0)
            {
                if (mySteps < theirs)
                {
                    *my = mySteps + 1;
                    used = their[(mySteps + 1) % 0xC0 + 1];
                    return true;
                }
                if (behind != 0) _flags |= 0x200;
            }
            else if (behind << 5 <= theirs - mySteps) _flags &= ~0x200u;
            return false;
        }

        /// <summary>One frame of the board's own update.</summary>
        public void Update()
        {
            for (int i = 1; i < 6; i++) Age[i]++;
            if (Lost != null) return;
            if (LoadFrames > 0) { LoadFrames--; return; }
            switch (Stage)
            {
                case 0: Open(); Stage++; return;
                case 1:
                    int r = Gather();
                    if (r < 0) Lost = "not everyone is there";
                    if (r == 1) Stage++;
                    return;
                case 2:
                    if (!Agree()) return;
                    if (A[0][0x46] < 2 || A[0][0x47] < 2 || A[0][0x49 + Number] == 0) { Lost = "nobody else is there"; return; }
                    Board.Random = *(uint*)(A[0] + 0x50);
                    Stage++;
                    return;
                case 3: if (Prepare()) Stage++; break;
                case 4: if (Exchange()) Stage++; break;
                case 5: if (Finish()) Stage++; break;
                default:
                    // sub_1403978F0
                    uint used = 0, buttons = (uint)_buttons.Next(0, 1 << 20);
                    if (Board.Decides < 0 || Lockstep(buttons, out used))
                    {
                        Board.Step(used);
                        _stalled = 0;
                        if (Board.Taken % 500 == 0) Seen[Board.Taken] = Board.Text;
                    }
                    else if (++_stalled > 3600f) _flags |= 1;
                    break;
            }
            // sub_140396E00: a player who is in and sends nothing for 600 frames, or a wait that is over
            for (int n = 0; n < A[0][0x46]; n++) if (A[0][0x49 + n] != 0 && SlotOf[n] > 0 && Age[SlotOf[n]] > 600f) _flags |= 1;
            if ((_flags & 3) != 0) Lost = "Connection with other players lost.";
        }
    }

    /// <summary>Several games, each with LobbyNet's part of a frame (TickBoard), and what is on its way between them.</summary>
    private sealed class Table : IDisposable
    {
        public readonly List<Player> Players = new List<Player>();
        public int Frame, Delay = 3, LossPercent;
        private readonly Random _random = new Random(4);
        private readonly Queue<byte[][]> _wire = new Queue<byte[][]>();

        public Table(int humans, int most) { for (int i = 0; i < humans; i++) Players.Add(new Player(i, humans, most)); }
        public void Dispose() { foreach (Player p in Players) p.Dispose(); }

        /// <summary>The net slot in which <paramref name="p"/> has the player with this number: the others in order.</summary>
        private static int SlotFor(Player p, int number) { return number < p.Number ? number + 1 : number; }

        public void Run(int frames)
        {
            for (int f = 0; f < frames; f++)
            {
                Frame++;
                byte[][] came = _wire.Count >= Delay ? _wire.Dequeue() : null;
                var sent = new byte[Players.Count][];
                foreach (Player p in Players)
                {
                    for (int n = 0; came != null && n < Players.Count; n++)
                    {
                        if (n == p.Number || came[n] == null || _random.Next(100) < LossPercent) continue;
                        byte[] b = came[n];
                        int slot = SlotFor(p, n);
                        if (b[1] != BoardMatch.Kind) { if (++p.Away[slot] == MatchReturn.LeaveFrames) p.Age[slot] = 610; continue; }
                        p.Away[slot] = 0;
                        if (!BoardMatch.Accepts(b, n == 0)) continue;
                        for (int i = 0; i < 0x400; i++) p.A[slot][i] = b[i];
                        if (n == 0) for (int i = 0x44; i < 0x94; i++) p.A[0][i] = b[i];
                        p.Age[slot] = 0;
                        if (p.Checks.Differs(p.A[slot])) throw new Exception("the boards differ at step " + p.Checks.DifferentAt);
                    }
                    if (p.Stage > 5) p.Checks.Add(*(uint*)(p.A[0] + BoardMatch.Steps), p.Board.Sum);
                    p.Checks.Write(p.A[0]);
                    sent[p.Number] = NetLib.Copy(p.A[0], 0x400);
                    if (Frame % 6 < p.Speed) p.Update();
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
                if (f >= most) foreach (Player p in Players) parts.Add("player " + p.Number + ": stage " + p.Stage + " step " + *(uint*)(p.A[0] + 0xCC) + " taken " + p.Board.Taken + " " + p.Lost);
                Check(f++ < most, message + " (after " + most + " frames; " + string.Join("; ", parts.ToArray()) + ")");
                Run(1);
            }
            return f;
        }

        public bool All(Predicate<Player> what) { return Players.TrueForAll(what); }

        /// <summary>Every board went through the same states.</summary>
        public void Same(int taken)
        {
            foreach (Player p in Players)
                for (int t = 500; t <= taken; t += 500)
                    Check(p.Seen[t] == Players[0].Seen[t], "after " + t + " steps player " + p.Number + " has " + p.Seen[t] + ", the host " + Players[0].Seen[t]);
        }
    }

    /// <summary>The start: everyone in, the same random numbers, and everyone has everyone's cards.</summary>
    public static void Start()
    {
        for (int humans = 2; humans <= 3; humans++)
            for (int loss = 0; loss <= 40; loss += 20)
                using (var t = new Table(humans, 3) { LossPercent = loss })
                {
                    t.Players[1].LoadFrames = 700; // a PC that loads 12 seconds longer
                    int frames = t.Until(() => t.All(p => p.Stage > 5 || p.Lost != null), 3000, humans + " players, " + loss + "% lost: the board starts");
                    foreach (Player p in t.Players)
                    {
                        Check(p.Lost == null, "player " + p.Number + ": " + p.Lost);
                        foreach (Player o in t.Players)
                        {
                            if (o == p) continue;
                            byte[] got = p.Others[p.SlotOf[o.Number]];
                            for (int i = 0; i < DataBytes; i++) Check(got[i] == o.Data[i], "player " + p.Number + " has the cards of player " + o.Number + " (byte " + i + ")");
                        }
                    }
                    Check(frames > 700 && frames < 1500, "without long waits: " + frames + " frames");
                }
        using (var t = new Table(2, 2)) // the board for two
        {
            t.Until(() => t.All(p => p.Stage > 5), 1000, "two players on the board for two");
        }
        using (var t = new Table(2, 3)) // nobody else ever comes
        {
            t.Players[1].LoadFrames = 100000;
            t.Until(() => t.Players[0].Lost != null, 4500, "the host does not wait for ever");
            Check(t.Frame > 3600, "but for a minute");
        }
    }

    /// <summary>The game itself: the same board everywhere, whatever the network does.</summary>
    public static void Lockstep()
    {
        for (int humans = 2; humans <= 3; humans++)
            foreach (int loss in new[] { 0, 15, 50 })
                using (var t = new Table(humans, 3) { LossPercent = loss, Delay = loss == 15 ? 12 : 3 })
                {
                    t.Players[humans - 1].Speed = loss == 50 ? 5 : 6; // 50 frames a second instead of 60
                    t.Until(() => t.All(p => p.Board.Taken >= 6000), 12000, humans + " players, " + loss + "% lost: 100 seconds of play");
                    t.Same(6000);
                    foreach (Player p in t.Players)
                    {
                        Check(p.Lost == null && p.Checks.DifferentAt == 0, "nothing lost, nothing different");
                        Check(p.Checks.SameAt > 1000, "and the boards were compared (last at " + p.Checks.SameAt + ")");
                    }
                    Check(t.Players[0].Board.Score[2] > 100, "the computer plays the free place, through the host");
                }
    }

    /// <summary>A game that hangs, one that is closed, and a player who quits.</summary>
    public static void Losses()
    {
        using (var t = new Table(2, 3))
        {
            t.Until(() => t.All(p => p.Board.Taken >= 1000), 4000, "they play");
            t.Players[1].Speed = 0; // hangs for five seconds; MirageNet keeps sending its last buffer
            t.Run(300);
            t.Players[1].Speed = 6;
            t.Until(() => t.All(p => p.Board.Taken >= 3000), 6000, "and go on");
            t.Same(3000);
        }
        using (var t = new Table(3, 3))
        {
            t.Until(() => t.All(p => p.Board.Taken >= 1000), 4000, "they play");
            Player quits = t.Players[2];
            quits.Speed = 0;
            quits.A[0][1] = 0; // back in the lobby: its buffers are no board's
            int frames = t.Until(() => t.Players[0].Lost != null && t.Players[1].Lost != null, 1000, "the others are told");
            Check(frames <= MatchReturn.LeaveFrames + 10, "after a second, not " + frames + " frames");
        }
    }

    /// <summary>A step played with other buttons is noticed; so is one that only this game took, but not one still to come.</summary>
    public static void DifferencesAreFound()
    {
        byte* a = stackalloc byte[0x400], b = stackalloc byte[0x400];
        NetLib.Clear(a, 0x400); NetLib.Clear(b, 0x400);
        var here = new BoardMatch.Comparison();
        var there = new BoardMatch.Comparison();
        for (uint step = 1; step <= 1000; step++)
        {
            here.Add(step, step * 3);
            there.Add(step, step < 700 ? step * 3 : step * 3 + 1);
            there.Add(step, 12345); // asked again while the board waits: the first answer counts
            here.Write(a); there.Write(b);
            bool found = here.Differs(b);
            Check(found == (step == 704), "found at the first compared step after the difference: " + step);
            Check(!(step < 704 && there.Differs(a)), "nothing before");
        }
        Check(here.DifferentAt == 704 && here.SameAt == 640, here.DifferentAt + ", " + here.SameAt);
        // this game is behind: it has nothing to compare yet, later it has
        var behind = new BoardMatch.Comparison();
        Check(!behind.Differs(a), "a step this game has not taken");
        for (uint step = 1; step <= 960; step++) behind.Add(step, step * 3);
        Check(!behind.Differs(a) && behind.SameAt == 960, "taken later, and the same");
        Check(BoardMatch.Checks + BoardMatch.ChecksSent * BoardMatch.CheckBytes <= 0x400 && BoardMatch.Checks >= 0xCC + 4 * 193, "behind the game's own data");
    }

    /// <summary>What may reach the game, and the settings of a board game.</summary>
    public static void Accepted()
    {
        Func<Action<byte[]>, bool, bool> takes = (change, host) =>
        {
            var b = new byte[0x400];
            b[1] = 6; b[0x96] = 2; b[0x46] = 3; b[0x47] = 2; b[0x48] = 2;
            change(b);
            return BoardMatch.Accepts(b, host);
        };
        Check(takes(b => { }, true) && takes(b => b[0x96] = 3, false), "a board's buffer, also before it has a number");
        Check(!takes(b => b[1] = 5, false) && !takes(b => b[1] = 0, false), "an arena's or none");
        Check(!takes(b => b[0x96] = 4, false) && !takes(b => b[0x96] = 200, false), "a player number outside the game's list");
        Check(!takes(b => b[0x46] = 4, true) && !takes(b => b[0x47] = 9, true) && !takes(b => b[0x48] = 255, true), "counts the game would loop over");
        Check(takes(b => b[0x46] = 200, false), "in a guest's buffer nobody reads them");
        Check(!BoardMatch.Accepts(null, false) && !BoardMatch.Accepts(new byte[0x3FF], false), "none, or a short one");

        for (int board = 0; board < MatchWire.BoardNames.Length; board++)
            for (int length = 0; length < MatchWire.BoardLengths; length++)
            {
                byte[] s = MatchWire.BoardSettings(board, length);
                Check(s.Length == 8 && MatchWire.ValidSettings(s) && MatchWire.IsShared(s[0]) && MatchWire.What(s) == "game of Command Board", "board " + board + ", length " + length);
                Check(s[4] == (board == 1 ? 2 : 3) && s[5] == board && s[6] == length, "as the terminal writes them");
            }
        byte[] odd = MatchWire.BoardSettings(0, 0);
        odd[5] = 7; Check(!MatchWire.ValidSettings(odd), "an eighth board");
        odd[5] = 0; odd[6] = 3; Check(!MatchWire.ValidSettings(odd), "a fourth length");
        odd[6] = 0; odd[4] = 2; Check(MatchWire.ValidSettings(odd) && MatchWire.Places(odd) == 2, "the terminal also makes a game for two of a board for three");
        odd[4] = 4; Check(!MatchWire.ValidSettings(odd), "but not for four");
        odd[4] = 1; Check(!MatchWire.ValidSettings(odd), "or for one");
        odd = MatchWire.BoardSettings(1, 0);
        odd[4] = 3; Check(!MatchWire.ValidSettings(odd), "or for three where two fit");
        Check(MatchWire.What(new byte[] { 1, 1, 1, 0, 3, 0, 0, 0 }) == "arena match" && MatchWire.What(null) == "arena match" && !MatchWire.IsShared(0) && !MatchWire.IsShared(4), "the other kinds");
        for (int board = 0; board < MatchWire.BoardNames.Length; board++)
            for (int joined = 0; joined < 3; joined++)
                foreach (string line in MatchRules.StartQuestion(MatchWire.BoardSettings(board, 0), joined).Split('\n')) Check(line.Length <= 46, "fits the game's box: " + line);
        Check(MatchRules.StartQuestion(MatchWire.BoardSettings(3, 0), 1) == "1 player has joined, the computer fills in.\nStart on the Toon Board?", "one free place");
        Check(MatchRules.StartQuestion(MatchWire.BoardSettings(1, 0), 1) == "1 player has joined.\nStart on the Royal Board?", "none");
        Check(MatchRules.StartQuestion(MatchWire.BoardSettings(6, 0), 0) == "Nobody has joined yet.\nPlay the Skull Board against the computer?", "alone");
        // a start for more players than the board has places is no start
        MatchWire.Message start;
        byte[] royal = MatchWire.BoardSettings(1, 1);
        Check(MatchWire.TryRead(MatchWire.StartMessage(royal, new byte[] { 0, 1 }, new byte[] { 0, 1 }), out start) && MatchWire.ValidStart(start, royal), "two on the board for two");
        Check(MatchWire.TryRead(MatchWire.StartMessage(royal, new byte[] { 0, 1, 2 }, new byte[] { 0, 1, 2 }), out start) && !MatchWire.ValidStart(start, royal), "three are too many");
    }
}
