using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Game;
using MirageNet.Net;

/// <summary>
/// Versus between players (docs/RE-NOTES.md §26). <see cref="Player"/> is the versus mode's own network code, ported from the
/// game (NetGame::CNetGameVSMode: who is there, the steps everyone waits at, the preparation screen's choices, the stage, the
/// fight, the results and the next match); <see cref="Lobby"/> connects several of them the way LobbyNet does, over a network
/// that is late and loses packets. No game memory is touched.
/// </summary>
internal static unsafe class VersusTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    /// <summary>One game: the six buffers of channel A, the match info and the versus object at the game's own offsets.</summary>
    private sealed class Player : IDisposable
    {
        public readonly int Number, Humans;
        public readonly byte* V;                              // the versus object; Where says whether there is one
        public readonly byte*[] A = new byte*[6];
        public readonly float[] Age = new float[6];
        public readonly bool[] Seen = new bool[6], Elsewhere = new bool[6];
        public readonly int[] Away = new int[6], Quiet = new int[6];
        public readonly VersusMatch.StageWish Wish = new VersusMatch.StageWish();
        public string Where = "lobby", Lost;                  // lobby, map (changing), stage, home
        public int Speed = 6, LateBy, LoadFrames = 60, ReadyAfter = 30, Fights, FightFrames = 240, Handle, PickedTeam = -1, PicksStage = -1;
        public bool LeavesAfterResults, Over;
        public int Told; // how often this game was told that someone left
        public readonly List<int> Stages = new List<int>(), Shown = new List<int>(); // stages fought on; net slots with a character now
        private readonly IntPtr _memory = Marshal.AllocHGlobal(6 * 0x404 + 0x2E0);
        private readonly byte[] _info = new byte[12];
        private int _menu, _menuFrames, _together, _load, _pose;

        public Player(int number, int humans, byte[] settings)
        {
            Number = number; Humans = humans;
            for (int i = 0; i < 6; i++) { A[i] = (byte*)_memory + i * 0x404; NetLib.Clear(A[i], 0x404); }
            V = (byte*)_memory + 6 * 0x404;
            Array.Copy(settings, _info, 8);
            _info[8] = (byte)number; _info[9] = (byte)humans; _info[10] = (byte)(settings[1] != 0 ? (number & 1) + 1 : 0); // the launcher
            Make();
            SetUp();
        }

        public void Dispose() { Marshal.FreeHGlobal(_memory); }

        public bool HasObject { get { return Where == "lobby" || Where == "stage"; } }
        public int Phase { get { return V[0x70]; } }
        public int FightStep { get { return Phase == 4 ? V[0x75] : -1; } }
        public bool Fighting { get { return FightStep == 6; } }
        public int Points { get { return *(int*)(V + 0xBC); } }
        public bool ScreenOpen { get { return _menu != 0; } }

        private bool Flag(uint bit) { return (*(uint*)(V + 0x60) & bit) != 0; }
        private void Set(uint bit, bool on = true) { uint* f = (uint*)(V + 0x60); *f = on ? *f | bit : *f & ~bit; }
        private float Timer { get { return *(float*)(V + 0x68); } set { *(float*)(V + 0x68) = value; } }
        private float Left { get { return *(float*)(V + 0x6C); } set { *(float*)(V + 0x6C) = value; } }
        private bool Here(int i) { return V[0x98 + i] == 1 || V[0x98 + i] == 2; }
        private bool Master { get { return Number == 0; } }

        private void Make() // sub_14035D020
        {
            NetLib.Clear(V, 0x2E0);
            for (int i = 0; i < 6; i++) V[0xAD + i] = V[0xA7 + i] = _info[i];
            V[0xB4] = _info[10]; V[0xB6] = _info[8];
            V[0xA3] = V[0xB7] = V[0x9E] = _info[9];
            V[0xB3] = 0xFF;
            V[0xA1] = (byte)(Master ? 0 : 0xFF);
        }

        private void SetUp() // sub_14035F880: in the lobby, and again on the stage for the next match
        {
            Set(1); V[0x70] = 2; V[0x73] = 2; V[0xA4] = 1;
            for (int i = 0; i < 6; i++) V[0xAD + i] = _info[i];
            V[0xB4] = _info[10];
            Set(2, Master);
            V[0xA3] = (byte)(Master ? _info[9] : 0);
            Set(4, _info[1] != 0);
            Set(8, _info[2] != 0);
            for (int i = 0; i < 0xA8; i++) A[0][0xBA + i] = (byte)(Number * 16 + i % 8);
            if (!Flag(0x10)) { V[0x70] = 1; V[0x72] = 1; }
            Left = Timer = 3600;
        }

        private void OnStage() // sub_14035ED40
        {
            Set(1); V[0x70] = 3; V[0x74] = 1; V[0xA4] = 2;
            Set(2, Master); Set(4, _info[1] != 0); Set(8);
            Timer = 3600;
        }

        // sub_14035ADB0: who is there; true: this match is over for me
        private bool Stops()
        {
            V[0x98] = 1; V[0x9F] = 1; V[0xA0] = 0;
            for (int i = 1; i < 6; i++)
            {
                if (V[0xA1] == 0xFF && A[i][0x9A] == 0) { V[0xA3] = V[0x9E] = A[i][0x47]; V[0xA1] = (byte)i; }
                byte* s = V + 0x98 + i;
                switch (*s)
                {
                    case 0:
                        if ((byte)(A[i][1] - 1) >= 3) break;
                        if (Age[i] < 600) { *s = 1; V[0x9F]++; } else { *s = 3; V[0xA0]++; }
                        break;
                    case 1: if (Age[i] < 300) V[0x9F]++; else *s = 2; break;
                    case 2: if (Age[i] >= 600) { *s = 3; V[0xA0]++; } else if (Age[i] < 300) *s = 1; break;
                    case 3: V[0xA0]++; if (Age[i] >= 3600) *s = 4; break;
                    default: V[0xA0]++; break;
                }
            }
            if (V[0xA1] != 0xFF && !Here(V[0xA1])) V[0xA1] = 0xFF;
            if (!Flag(0x100000)) return false;
            if (V[0xA1] == 0xFF || (V[0x9F] <= 1 && V[0x9E] - V[0xA0] <= 1)) return true;
            if (V[0xB4] != 0 && Phase == 4)
            {
                int opponents = 0;
                for (int i = 0; i < 6; i++) if (Here(i) && A[i][0x9D] != V[0xB4]) opponents++;
                if (opponents == 0) return true;
            }
            int gone = 0, unwanted = 0;
            for (int i = 1; i < 6; i++)
            {
                A[i][2] = 1;
                if (Here(i)) { if (A[i][1] == 2) A[i][2] = 0; unwanted |= A[i][0xB2] & 1 << V[0xB6]; }
                else if (V[0x98 + i] >= 3) { if (A[i][1] == 2) A[i][2] = 3; gone = 1 << A[i][0x9A]; }
            }
            A[0][0xB2] = (byte)gone;
            return unwanted != 0;
        }

        // sub_14035AAA0: everyone who is there says how many they see at this step
        private bool Agree(int step)
        {
            int at = 0xB3 + step / 2, shift = step % 2 * 4, same = 0, want = V[0x9F];
            for (int i = 0; i < 6; i++) if (Here(i) && (A[i][at] >> shift & 15) == want) same++;
            if (same == want && want == V[0x9E] - V[0xA0]) return true;
            A[0][at] = (byte)(A[0][at] & ~(15 << shift) | want << shift);
            if (step > 0 && Timer <= 0) Stop("timed out at step " + step); // sub_14035B0C0
            return false;
        }

        private void Stop(string why)
        {
            V[0x70] = 7;
            Lost = why;
        }

        public void StopWith(string why) { if (Phase != 7) Stop(why); }

        private void Read()
        {
            if (V[0xA4] == 1) ReadLobby(); else ReadStage();
        }

        private void ReadLobby() // sub_14035D8A0
        {
            int ready = Flag(0x80) ? 1 : 0, wish = -1;
            Set(0x100, false);
            for (int i = 1; i < 6; i++) if (Here(i) && A[i][1] == 1 && (A[i][0x99] & 2) != 0) ready++;
            if (V[0xA1] != 0xFF && Flag(0x100000) && ready == V[0x9F]) Set(0x100);
            for (int i = 1; i < _info[4]; i++)
            {
                if (A[i][1] != 1) continue;
                if (Master && A[i][0x9F] != A[i][0x4D]) wish = A[i][0x9F];
                for (int k = 0; k < 12; k++) V[0xBC + 12 * i + k] = A[i][0xA0 + k];
                V[0x13C + 0x44 * i] = A[i][0x9D];
            }
            V[0x13C] = V[0xB4];
            if (_info[10] != 0) // teams nobody is in can't fight
            {
                var there = new int[3];
                for (int i = 0; i < 6; i++) if (Here(i)) there[V[0x13C + 0x44 * i]]++;
                Set(0x2000, there[1] == 0 || there[2] == 0);
            }
            if (A[0][0x44] != 2) return;
            if (Master && wish >= 0) A[0][0x4D] = (byte)wish;
            for (int i = 0; i < 6; i++) V[0xA7 + i] = A[0][0x48 + i];
            for (int i = 0; i < 5; i++) V[0xAD + i] = A[0][0x48 + i];
            if (!Master) Left = *(float*)(A[0] + 0x54);
        }

        private void ReadStage() // sub_14035D5D0
        {
            int fighting = V[0x75] == 5 || V[0x75] == 6 ? 1 : 0;
            for (int i = 1; i < _info[4]; i++)
            {
                if (A[i][1] != 2) continue;
                if (Here(i)) for (int k = 0; k < 12; k++) V[0xBC + 12 * i + k] = A[i][0xA0 + k];
                if (A[i][0x99] == 5 || A[i][0x99] == 6) fighting++;
            }
            Set(0x8000, fighting >= V[0x9F]);
            Set(0x100, false);
            if (!Master && (A[0][0x44] == 3 || A[0][0x44] == 4)) Left = *(float*)(A[0] + 0x54);
        }

        private void Write() // sub_14035FBC0
        {
            byte* a = A[0];
            if (V[0xA4] == 1)
            {
                a[0] = _info[8];
                if (Master)
                {
                    a[0x44] = 2;
                    for (int i = 0; i < 6; i++) a[0x48 + i] = V[0xAD + i];
                    *(float*)(a + 0x54) = Left;
                    a[0x47] = V[0xA3];
                }
                a[1] = 1; a[2] = 0; a[0x98] = 2;
                a[0x99] = (byte)(V[0x73] == 0 ? 0 : 1 | (Flag(0x80) ? 2 : 0));
                a[0x9A] = _info[8]; a[0x9B] = (byte)(4 + Number % 3); a[0x9D] = V[0xB4]; a[0x9E] = V[0xB5]; a[0x9F] = V[0xB2];
            }
            else
            {
                a[1] = 2; a[2] = 0;
                if (Master) { a[0x44] = V[0x70]; a[0x45] = V[0x75]; *(float*)(a + 0x54) = Left; a[0x46] = V[0xB3]; }
                a[0x98] = V[0x70]; a[0x99] = V[0x75];
            }
            for (int k = 0; k < 12; k++) a[0xA0 + k] = V[0xBC + k];
        }

        private void Handshake() // sub_14035B360
        {
            Read();
            switch (V[0x72])
            {
                case 1: V[0x72] = 2; break;
                case 2: if (V[0xA1] != 0xFF) V[0x72] = 3; else if (Timer <= 0) { Stop("no host"); return; } break;
                case 3:
                    if (V[0x9F] == V[0x9E] && Agree(0)) { Set(0x100000); V[0x72] = 4; V[0x73] = 1; V[0x70] = 2; break; }
                    if (Timer <= 0 || V[0xA1] == 0xFF) { Stop("handshake"); return; }
                    break;
            }
            Write();
        }

        private void Prepare() // sub_14035C710 and the preparation screen (sub_140441AC0)
        {
            if (_menu == 1) Screen();
            switch (V[0x73])
            {
                case 1: Left = Timer = 3600; V[0x73] = 3; return;
                case 2: Read(); Write(); if (Agree(1)) { V[0x73] = 3; Timer = 3600; } return;
                case 3: case 4: Read(); Write(); Timer = 3600; _menu = 1; _menuFrames = _together = 0; V[0x73] = 5; return;
                case 5: case 6:
                    V[0x73] = (byte)(Flag(0x80) ? 6 : 5);
                    if (Flag(0x20000)) { GoHome(); return; }
                    if (_menu != 0 || Flag(0x2000) || !Agree(2)) return;
                    for (int i = 0; i < 6; i++) // sub_14035E600 loads what everyone brings
                        if (Here(i) && (A[i][0x9B] == 0 || A[i][0x98] != A[i][0x44])) { Stop("the data of slot " + i + " was not there"); return; }
                    for (int i = 0; i < 6; i++) _info[i] = V[0xAD + i];
                    _info[10] = V[0xB4];
                    V[0x73] = 7; Timer = 3600;
                    return;
                case 7: Read(); Write(); if (Agree(3)) V[0x73] = 8; return;
                case 8: Stages.Add(V[0xB2]); V[0x73] = 0; ChangeMap(); return;
            }
        }

        private void Screen()
        {
            Read();
            V[0xB2] = V[0xAC];
            _menuFrames++;
            if (_menuFrames == 10 && PicksStage >= 0) V[0xB2] = (byte)PicksStage; // for this one frame
            if (_menuFrames == 12 && PickedTeam >= 0 && V[0xB4] != 0) V[0xB4] = (byte)PickedTeam;
            if (_menuFrames == ReadyAfter || Left <= 0) Set(0x80);
            Write();
            _together = Flag(0x100) && !Flag(0x2000) ? _together + 1 : 0;
            if (_together > 180) _menu = 0;
        }

        private void ChangeMap() { Where = "map"; _load = LoadFrames; Shown.Clear(); }

        public void GoHome() { Where = "home"; Over = true; Shown.Clear(); } // sub_14035EB10

        private void Arrive() // sub_14035BE10
        {
            switch (V[0x74])
            {
                case 1: if (Agree(4)) V[0x74] = 2; return;
                case 2:
                    Handle = Number * 1000 + Stages.Count; // a new character for me; MirageNet packs its state from the next frame on
                    Set(0x100000); Timer = 3600;
                    Write();
                    V[0x74] = 3;
                    return;
                case 3:
                    Read();
                    int waiting = 1, posing = 1;
                    for (int i = 1; i < 6; i++)
                    {
                        if (!Here(i) || A[i][0x9B] == 0 || A[i][0x98] < 3 || A[i][0x98] > 5) continue;
                        if (!Shown.Contains(i))
                        {
                            if (*(int*)(A[i] + 0x94) <= 0) continue;
                            Check(*(int*)(A[i] + 0x94) == A[i][0x9A] * 1000 + Stages.Count, "player " + Number + " shows player " + A[i][0x9A] + "'s character of this stage, not an old one");
                            Shown.Add(i);
                        }
                        if (A[i][0x99] == 1) waiting++;
                        if (A[i][0xC4] == 0x1C) posing++;
                    }
                    if (V[0x9F] <= (Master ? waiting : posing)) V[0x74] = 4;
                    break;
                case 4: // sub_14035EBB0
                    Read();
                    V[0x75] = 1;
                    if (!Master && A[0][0x44] != 4) break;
                    V[0x70] = 4; V[0x75] = 2; V[0xA4] = 2; Set(0x8000, false); Timer = 3600; _pose = 0;
                    break;
            }
            Write();
        }

        private void Fight() // sub_14035B590
        {
            Read();
            switch (V[0x75])
            {
                case 2: if (Agree(5)) { Timer = 3600; V[0x75] = 4; } break;
                case 4: if (Master ? ++_pose > 90 : A[0][0x44] == 4 && A[0][0x45] > 4) { V[0x75] = 5; Timer = 3600; } Left = FightFrames; break;
                case 5: Left = FightFrames; if (Timer <= 3510 && Flag(0x8000) && Agree(6)) { Timer = 3600; V[0x75] = 6; Fights++; } break;
                case 6: *(int*)(V + 0xBC) = Math.Min(9999, *(int*)(V + 0xBC) + Number + 1); if (Left <= 0) { V[0x75] = 7; _pose = 0; } break;
                case 7: if (++_pose > 60) { V[0x75] = 8; Timer = 3600; } break;
                case 8:
                    if (!Agree(7)) break;
                    Timer = 3600;
                    int done = 1;
                    for (int i = 1; i < 6; i++) if (Here(i) && A[i][0x99] == 8) done++;
                    if (Master ? done < V[0x9F] : A[0][0x44] != 5) break; // sub_14035EE00
                    V[0x70] = 5; V[0x75] = 0; V[0x76] = 2; _menuFrames = 0;
                    break;
            }
            Write();
        }

        private void Results() // sub_14035C200
        {
            switch (V[0x76])
            {
                case 2: if (Agree(8) && Timer <= 3420) V[0x76] = 3; break;
                case 3:
                    if (++_menuFrames < 60) break;
                    if (LeavesAfterResults) { GoHome(); return; }
                    V[0x76] = 4; Timer = 3600;
                    break;
                case 4:
                    if (!Agree(9)) break;
                    Handle = 0; // sub_140271400: my character is out of the network game, so nothing packs its state over the deck
                    NetLib.Clear(V + 0x70, 8);
                    Set(0x10); Set(0x80, false);
                    SetUp();
                    break;
            }
        }

        public void Update()
        {
            for (int i = 1; i < 6; i++) Age[i]++;
            if (LateBy > 0) { LateBy--; return; }
            if (Where == "home") return;
            if (Where == "map")
            {
                if (--_load > 0) return;
                Where = "stage";
                Make();
                OnStage();
                return;
            }
            if (Phase == 7) { if (V[0x77]++ > 30) GoHome(); return; }
            if (Timer > 0) Timer--;
            if (Master && Left > 0) Left--;
            if (Stops()) { Stop("Connection with other players lost"); return; }
            switch (Phase)
            {
                case 1: Handshake(); break;
                case 2: Prepare(); break;
                case 3: Arrive(); break;
                case 4: Fight(); break;
                case 5: Results(); break;
            }
        }

        /// <summary>PlayerSync's part: my state goes over the deck, but only while my character is in the network game.</summary>
        public void Pack()
        {
            if (Handle == 0 || Where != "stage") return;
            *(int*)(A[0] + 0x94) = Handle;
            for (int i = 0xBA; i < 0x162; i++) A[0][i] = 0;
            A[0][0xC4] = (byte)(Phase == 3 ? 0x1C : 0);
            A[0][0x13E] = 0xFF;
        }

        public override string ToString()
        {
            return "player " + Number + ": " + Where + " phase " + Phase + " steps " + V[0x72] + "/" + V[0x73] + "/" + V[0x74] + "/" + V[0x75] + "/" + V[0x76] + " " + V[0x9F] + " of " + V[0x9E] + " " + Lost;
        }
    }

    /// <summary>Several games, each with LobbyNet's part of a frame, and what is on its way between them.</summary>
    private sealed class Lobby : IDisposable
    {
        public readonly List<Player> Players = new List<Player>();
        public int Delay = 3, LossPercent;
        public readonly HashSet<int> LeftSession = new HashSet<int>();
        private readonly Random _random = new Random(23);
        private readonly Queue<byte[][]> _wire = new Queue<byte[][]>();
        private int _frame;

        public Lobby(int humans, bool teams = false, bool ownDecks = true) { for (int i = 0; i < humans; i++) Players.Add(new Player(i, humans, MatchWire.VersusSettings(teams, ownDecks, 2))); }
        public void Dispose() { foreach (Player p in Players) p.Dispose(); }

        private static int SlotFor(Player p, int number) { return number < p.Number ? number + 1 : number; }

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
                        bool here = !LeftSession.Contains(n);
                        p.Quiet[slot]++;
                        if (here && came != null && _random.Next(100) >= LossPercent)
                        {
                            byte[] b = (byte[])came[n].Clone();
                            p.Quiet[slot] = 0;
                            p.Elsewhere[slot] = !VersusMatch.IsPayload(b); // LobbyNet.LeftArena: until something else comes
                            if (!p.Elsewhere[slot])
                            {
                                Check(VersusMatch.Accepts(b, n == 0), "a buffer of the match is taken: " + Players[n]);
                                for (int i = 0; i < 0x400; i++) p.A[slot][i] = b[i];
                                if (n == 0) for (int i = 0x44; i < 0x94; i++) p.A[0][i] = b[i];
                                p.Age[slot] = 0;
                                p.Seen[slot] = true;
                            }
                        }
                        if (here && !p.Elsewhere[slot] && p.Quiet[slot] >= 30 && p.Seen[slot]) p.Age[slot] = 0; // PlayerHold
                        // LobbyNet.DropVersusLeavers
                        p.Away[slot] = p.HasObject && MatchReturn.IsAway(p.Seen[slot], p.Elsewhere[slot], here) ? p.Away[slot] + 1 : 0;
                        if (!p.HasObject) continue;
                        if (p.Away[slot] == MatchReturn.LeaveFrames && !VersusMatch.IsGone(p.V, slot))
                        {
                            p.Told++;
                            p.Age[slot] = 610;
                            if (VersusMatch.EndsWithout(p.V, slot, s => p.A[s][0x9D])) p.StopWith("player " + n + " left the match.");
                        }
                        if (VersusMatch.IsGone(p.V, slot)) p.Shown.Remove(slot);
                    }
                    if (p.HasObject) VersusMatch.KeepPatience(p.V, p.ScreenOpen);
                    p.Pack();
                    p.A[0][0x05] = 1;
                    byte[] mine = NetLib.Copy(p.A[0], 0x400);
                    p.Wish.Keep(mine, p.Number == 0);
                    if (p.Over || p.Phase == 7) { p.Over = true; mine[1] = 0; }
                    sent[p.Number] = mine;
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
                if (f >= most) Check(false, message + " (after " + most + " frames; " + string.Join("; ", Players) + ")");
                f++;
                Run(1);
            }
            return f;
        }

        public bool All(Predicate<Player> what) { return Players.TrueForAll(what); }
        public bool Others(Player but, Predicate<Player> what) { return Players.TrueForAll(p => p == but || what(p)); }
        public void Undisturbed() { foreach (Player p in Players) Check(p.Lost == null, p.ToString()); }
    }

    /// <summary>From the lobby into the fight for two and three, with a late game, a slow one and lost packets; the stage is a guest's choice.</summary>
    public static void Start()
    {
        for (int humans = 2; humans <= 3; humans++)
            foreach (bool teams in new[] { false, true })
                for (int loss = 0; loss <= 40; loss += 40)
                    using (var l = new Lobby(humans, teams) { LossPercent = loss })
                    {
                        l.Players[humans - 1].LateBy = 150;
                        l.Players[1].LoadFrames = 900;
                        l.Players[1].PicksStage = 4;
                        int frames = l.Until(() => l.All(p => p.Fighting || p.Lost != null), 4000, humans + " players, " + loss + "% lost: they fight");
                        l.Undisturbed();
                        Check(l.All(p => p.Stages.Count == 1 && p.Stages[0] == 4), "all on the stage a guest chose: " + string.Join(",", l.Players.ConvertAll(p => p.Stages[0].ToString())));
                        Check(l.All(p => p.Shown.Count == humans - 1), "everyone sees everyone");
                        foreach (Player p in l.Players)
                            foreach (int slot in p.Shown)
                                Check(VersusMatch.IsAlly(p.V[0xB4], p.A[slot][0x9D]) == (teams && p.A[slot][0x9A] % 2 == p.Number % 2), "sides as numbered: player " + p.Number + " and " + p.A[slot][0x9A]);
                        Check(frames < 1700, "without long waits: " + frames);
                    }
        using (var l = new Lobby(2, true)) // both want the red team: it can't start until one of them changes
        {
            l.Players[1].PickedTeam = 1;
            l.Run(900);
            Check(l.All(p => p.Phase == 2 && p.Where == "lobby"), "nobody to fight against: " + string.Join("; ", l.Players));
        }
        using (var l = new Lobby(2) { LossPercent = 20 }) // nobody gets ready: the clock does it after a minute
        {
            foreach (Player p in l.Players) p.ReadyAfter = -1;
            int frames = l.Until(() => l.All(p => p.Fighting), 6000, "the preparation screen does not wait forever");
            Check(frames > 3600, "but a minute: " + frames);
        }
    }

    /// <summary>A whole match, a second one on another stage without going back to the lobby, a third, and then home.</summary>
    public static void Rematch()
    {
        for (int loss = 0; loss <= 30; loss += 30)
            using (var l = new Lobby(3) { LossPercent = loss, Delay = 8 })
            {
                l.Players[2].LoadFrames = 300;
                for (int match = 1; match <= 3; match++)
                {
                    l.Players[0].PicksStage = match == 2 ? 3 : -1;
                    l.Players[2].PicksStage = match == 3 ? 5 : -1;
                    l.Until(() => l.All(p => p.Fights == match && p.Fighting), 4000, "match " + match + ", " + loss + "% lost");
                    l.Undisturbed();
                    int stage = match == 1 ? 0 : match == 2 ? 3 : 5;
                    Check(l.All(p => p.Stages.Count == match && p.Stages[match - 1] == stage), "match " + match + " is on stage " + stage);
                    Check(l.All(p => p.Shown.Count == 2), "with everyone's character");
                    l.Players[1].Speed = 0; // a game that hangs for five seconds does not end it
                    l.Run(100);
                    l.Players[1].Speed = 6;
                    if (match == 3) l.Players[1].LeavesAfterResults = true;
                    l.Until(() => l.All(p => p.Phase == 5), 3000, "the results");
                    foreach (Player p in l.Players)
                        for (int slot = 1; slot < 3; slot++)
                            Check(*(int*)(p.V + 0xBC + 12 * slot) == l.Players[p.A[slot][0x9A]].Points, "everyone has the same points for player " + p.A[slot][0x9A]);
                }
                l.Until(() => l.Players[1].Where == "home", 1000, "one goes home");
                l.Run(200);
                Check(l.Others(l.Players[1], p => p.Lost == null && p.Phase == 2), "the other two go on: " + string.Join("; ", l.Players));
                l.Until(() => l.Others(l.Players[1], p => p.Fights == 4 && p.Fighting), 4000, "and play their next match");
                Check(l.Others(l.Players[1], p => p.Shown.Count == 1 && p.Told == 1), "alone, and were told once: " + l.Players[0].Told + ", " + l.Players[2].Told);
            }
    }

    /// <summary>
    /// The PSP's versus for six, with the game's preset decks: four to six players, alone and in teams, also over a bad connection.
    /// Everyone is on the same stage and sees everyone; the points agree; those who leave don't stop the others, down to the
    /// last two; and a second match goes the same way.
    /// </summary>
    public static void Six()
    {
        for (int humans = 4; humans <= 6; humans++)
            foreach (bool teams in new[] { false, true })
                using (var l = new Lobby(humans, teams, false) { LossPercent = humans == 6 ? 30 : 0, Delay = humans })
                {
                    string label = humans + " players" + (teams ? " in teams" : "") + ": ";
                    l.Players[humans - 1].LateBy = 120;
                    l.Players[2].LoadFrames = 600;
                    l.Players[humans - 1].PicksStage = 2;
                    int frames = l.Until(() => l.All(p => p.Fighting || p.Lost != null), 4000, label + "they fight");
                    l.Undisturbed();
                    Check(frames < 1700, label + "without long waits: " + frames);
                    Check(l.All(p => p.Stages.Count == 1 && p.Stages[0] == 2), label + "on the stage the last one chose");
                    Check(l.All(p => p.Shown.Count == humans - 1), label + "everyone sees everyone");
                    foreach (Player p in l.Players)
                        foreach (int slot in p.Shown)
                            Check(VersusMatch.IsAlly(p.V[0xB4], p.A[slot][0x9D]) == (teams && p.A[slot][0x9A] % 2 == p.Number % 2), label + "sides as numbered");
                    l.Until(() => l.All(p => p.Phase == 5), 3000, label + "the results");
                    foreach (Player p in l.Players)
                        for (int slot = 1; slot < humans; slot++)
                            Check(*(int*)(p.V + 0xBC + 12 * slot) == l.Players[p.A[slot][0x9A]].Points, label + "the same points everywhere");
                    foreach (Player p in l.Players) p.FightFrames = 100000;
                    l.Until(() => l.All(p => p.Fights == 2 && p.Fighting), 4000, label + "a second match");
                    l.Undisturbed();
                    // one after the other goes, the host stays; two are left at last (in teams 0 and 1: one of each)
                    for (int gone = humans - 1; gone >= 2; gone--)
                    {
                        l.Players[gone].GoHome();
                        l.Run(150);
                        for (int i = 0; i < gone; i++)
                            Check(l.Players[i].Lost == null && l.Players[i].Fighting && l.Players[i].Shown.Count == gone - 1, label + gone + " go on: " + l.Players[i]);
                    }
                    l.Players[1].GoHome();
                    l.Until(() => l.Players[0].Lost != null, 200, label + "alone it is over");
                }
    }

    /// <summary>A preset deck is where the player's own is; that one is written down before and there again afterwards.</summary>
    public static void OwnDeck()
    {
        IntPtr memory = Marshal.AllocHGlobal(0x400);
        byte* saved = PlayerSync.Status;
        Action store = VersusMatch.StoreStatus, load = VersusMatch.LoadStatus;
        try
        {
            byte* status = (byte*)memory, data = status + 0x200; // the save status, and the save data as old as the last visit to the menu
            NetLib.Clear(status, 0x400);
            PlayerSync.Status = status;
            int stored = 0, loaded = 0;
            VersusMatch.StoreStatus = () => { stored++; for (int i = 0; i < 0x1D8; i++) data[i] = status[i]; };
            VersusMatch.LoadStatus = () => { loaded++; for (int i = 0; i < 0x1D8; i++) status[i] = data[i]; };
            Action own = () => { status[0x35] = 21; for (int i = 0x44; i < 0xF0; i++) status[i] = (byte)i; };
            Action preset = () => { status[0x35] = 2; for (int i = 0x48; i < 0xF0; i++) status[i] = (byte)(i % 8 == 0 ? 0x5B : 0); };
            Func<bool> isOwn = () => { bool same = status[0x35] == 21; for (int i = 0x44; i < 0xF0; i++) same &= status[i] == (byte)i; return same; };
            own();
            VersusMatch.PutOwnDeckAway();
            Check(stored == 1 && isOwn(), "written down as it is now");
            preset();
            VersusMatch.LoadStatus(); loaded = 0; // the game on its way back (sub_14035EB10)
            VersusMatch.TakeOwnDeckBack();
            Check(isOwn() && loaded == 0, "the game has seen to it");
            VersusMatch.PutOwnDeckAway();
            preset();
            VersusMatch.TakeOwnDeckBack();
            Check(isOwn() && loaded == 1, "it has not: done here");
            preset();
            VersusMatch.TakeOwnDeckBack();
            Check(!isOwn() && loaded == 1 && stored == 2, "only after a match with preset decks");
        }
        finally
        {
            PlayerSync.Status = saved;
            VersusMatch.StoreStatus = store; VersusMatch.LoadStatus = load;
            Marshal.FreeHGlobal(memory);
        }
    }

    /// <summary>Quitting in a fight, on the preparation screen, by leaving the session, and the host's way out.</summary>
    public static void Leaving()
    {
        for (int how = 0; how < 2; how++) // back to the lobby, or out of the session
            using (var l = new Lobby(2))
            {
                foreach (Player p in l.Players) p.FightFrames = 100000;
                l.Until(() => l.All(p => p.Fighting), 2000, "they fight");
                if (how == 0) l.Players[1].GoHome(); else { l.Players[1].Speed = 0; l.LeftSession.Add(1); }
                int frames = l.Until(() => l.Players[0].Lost != null, 400, "the other one hears about it");
                Check(l.Players[0].Lost == "player 1 left the match.", l.Players[0].Lost);
                Check(frames < 90, "in a second and a half: " + frames);
                l.Until(() => l.Players[0].Where == "home", 100, "and goes home");
            }
        foreach (bool teams in new[] { false, true })
            using (var l = new Lobby(3, teams))
            {
                foreach (Player p in l.Players) p.FightFrames = 1200;
                l.Until(() => l.All(p => p.Fighting), 2000, "three fight");
                l.Players[2].GoHome();
                l.Run(120);
                Check(l.Others(l.Players[2], p => p.Lost == null && p.Fighting && p.Shown.Count == 1), "two go on without them: " + string.Join("; ", l.Players));
                l.Until(() => l.Others(l.Players[2], p => p.Phase == 5), 3000, "to the results");
            }
        using (var l = new Lobby(3, true)) // two against one, and the one leaves: nobody to fight against
        {
            foreach (Player p in l.Players) p.FightFrames = 100000;
            l.Until(() => l.All(p => p.Fighting), 2000, "three fight");
            l.Players[1].GoHome();
            l.Until(() => l.Others(l.Players[1], p => p.Lost != null), 200, "the team without opponents stops");
            Check(l.Others(l.Players[1], p => p.Lost == "player 1 left the match."), "and says why");
        }
        using (var l = new Lobby(3)) // the host leaves
        {
            l.Until(() => l.All(p => p.Fighting), 2000, "three fight");
            l.Players[0].GoHome();
            int frames = l.Until(() => l.Others(l.Players[0], p => p.Lost != null), 400, "without its host the match is over");
            Check(frames < 90 && l.Others(l.Players[0], p => p.Lost == "player 0 left the match."), "for both, and they know why: " + string.Join("; ", l.Players));
        }
        using (var l = new Lobby(2)) // on the preparation screen
        {
            l.Players[0].ReadyAfter = -1;
            l.Until(() => l.All(p => p.Phase == 2 && p.V[0x73] >= 5), 1000, "the preparation screen");
            l.Players[1].GoHome();
            int frames = l.Until(() => l.Players[0].Lost != null, 400, "nobody waits there for someone who left");
            Check(frames < 90 && l.Players[0].Lost == "player 1 left the match.", frames + " frames, " + l.Players[0].Lost);
        }
    }

    /// <summary>Which buffers reach the game, what the settings can be, sides, and a stage chosen by a guest.</summary>
    public static void Accepted()
    {
        Func<Action<byte[]>, bool, bool> takes = (change, host) =>
        {
            var b = new byte[0x400];
            b[1] = 2; b[0x9A] = 1; b[0x9B] = 5; b[0x44] = 4; b[0x4A] = 1; b[0x4B] = 2; b[0x4C] = 3; b[0x4D] = 5; b[0x13E] = 0xFF; b[0x12A] = 0xFF;
            change(b);
            return VersusMatch.Accepts(b, host);
        };
        Check(takes(b => { }, true) && takes(b => { }, false) && takes(b => b[1] = 1, true), "a versus match's buffers");
        Check(!takes(b => b[1] = 0, false) && !takes(b => b[1] = 4, false) && !takes(b => b[1] = 5, false) && !takes(b => b[1] = 7, false), "none, the arena's or a race's");
        Check(!takes(b => b[0x9A] = 6, false) && !takes(b => b[0x9B] = 7, false) && !takes(b => b[0x9D] = 3, false), "a number, a class or a team the game does not have");
        Check(!takes(b => b[0x9F] = 6, false), "a wish for a seventh stage");
        Check(!takes(b => b[0x4D] = 6, true) && !takes(b => b[0x4B] = 5, true) && !takes(b => b[0x4C] = 7, true) && !takes(b => b[0x44] = 8, true), "a host's settings outside the game's tables");
        Check(takes(b => b[0x4D] = 200, false), "in a guest's buffer nobody reads those");
        Check(takes(b => { for (int i = 0x44; i < 0x50; i++) b[i] = 0; }, true), "a host who has not written them yet");
        Check(!takes(b => b[0xA1] = 0x28, false) && !takes(b => b[0xA3] = 0x80, false) && takes(b => { b[0xA0] = 0x0F; b[0xA1] = 0x27; }, false), "0 to 9999 points");
        var odd = new byte[0x400];
        odd[1] = 2; odd[0x9B] = 4; odd[0x20C] = 200; odd[0xDC] = 0xFF; odd[0xDD] = 0xFF; odd[0x13E] = 77;
        Check(VersusMatch.Accepts(odd, false) && odd[0x20C] == 0 && odd[0xDD] == 0 && odd[0x13E] == 0xFF, "no enemies, no command the game does not have, no such target");
        Check(!VersusMatch.Accepts(null, false) && !VersusMatch.Accepts(new byte[0x3FF], false), "none, or a short one");

        for (int time = 0; time < MatchWire.VersusMinutes.Length; time++)
            foreach (bool teams in new[] { false, true })
                foreach (bool own in new[] { false, true })
                {
                    byte[] s = MatchWire.VersusSettings(teams, own, time);
                    Check(MatchWire.ValidSettings(s) && MatchWire.IsShared(s[0]) && MatchWire.What(s) == "versus match" && MatchWire.Places(s) == (own ? 3 : 6), "versus, time " + time);
                    Check(MatchWire.HasPresetDecks(s) != own && s[2] == (own ? 1 : 0), "whose decks");
                }
        byte[] six = MatchWire.VersusSettings(false, false, 1);
        MatchWire.Message start;
        Check(MatchWire.TryRead(MatchWire.StartMessage(six, new byte[] { 0, 1, 2, 3, 4, 5 }, new byte[] { 0, 1, 2, 3, 4, 5 }), out start) && start.MemberSlots.Length == 6 && MatchWire.ValidStart(start, six), "six start with preset decks");
        byte[] forged = MatchWire.StartMessage(six, new byte[] { 0, 1, 2, 3 }, new byte[] { 0, 1, 2, 3 });
        forged[2 + 2] = 1;
        Check(!MatchWire.TryRead(forged, out start), "but not four with their own");
        six[4] = 7;
        Check(!MatchWire.ValidSettings(six) && !MatchWire.HasPresetDecks(null) && !MatchWire.HasPresetDecks(MatchWire.RaceSettings(0, 1, 6)), "seven; no settings; a race");
        byte[] bad = MatchWire.VersusSettings(true, true, 0);
        foreach (var change in new[] { new[] { 1, 2 }, new[] { 2, 2 }, new[] { 3, 5 }, new[] { 4, 1 }, new[] { 4, 4 }, new[] { 5, 6 }, new[] { 6, 1 }, new[] { 7, 1 } })
        {
            var s = (byte[])bad.Clone();
            s[change[0]] = (byte)change[1];
            Check(!MatchWire.ValidSettings(s), "setting " + change[0] + " = " + change[1]);
        }
        Check(!MatchWire.ValidSettings(new byte[8]), "settings nobody chose");
        foreach (bool teams in new[] { false, true })
            for (int joined = 0; joined < 6; joined++)
                foreach (bool own in new[] { false, true })
                {
                    string[] lines = MatchRules.StartQuestion(MatchWire.VersusSettings(teams, own, 2), joined).Split('\n');
                    foreach (string line in lines) Check(line.Length <= 46, "fits the game's box: " + line);
                    Check(lines.Length <= 3 && Array.Exists(lines, l => l.Contains("preset deck")) == (!own && joined > 0), "says so when it is preset decks: " + string.Join("/", lines));
                }

        // the flags of a player object, on both sides of a change
        IntPtr memory = Marshal.AllocHGlobal(0x800);
        try
        {
            byte* player = (byte*)memory;
            NetLib.Clear(player, 0x800);
            *(uint*)(player + 0x318) = 0xC0000100; *(uint*)(player + 0x190) = 0x20040;
            VersusMatch.SetSide(player, false);
            Check(*(uint*)(player + 0x318) == 0xE0000100 && *(uint*)(player + 0x190) == 0x10042, "an opponent: can be locked on to and hit");
            VersusMatch.SetSide(player, true);
            Check(*(uint*)(player + 0x318) == 0xC0000100 && *(uint*)(player + 0x190) == 0x20040, "a friend again");
        }
        finally { Marshal.FreeHGlobal(memory); }
        Check(!VersusMatch.IsAlly(0, 0) && VersusMatch.IsAlly(2, 2) && !VersusMatch.IsAlly(1, 2), "without teams nobody is on the same side");

        // a guest's choice stays in the buffer until the host has it, and not longer than a second. Each step: what the game wrote
        // in its last update, and the host's stage as it came in since.
        var wish = new VersusMatch.StageWish();
        Func<byte, byte, byte> goes = (wanted, hosts) => { var b = new byte[0x400]; b[1] = 1; b[0x9F] = wanted; b[0x4D] = hosts; wish.Keep(b, false); return b[0x9F]; };
        Check(goes(0, 0) == 0 && goes(4, 0) == 4 && goes(0, 0) == 4 && goes(0, 0) == 4, "said once, sent on");
        Check(goes(0, 4) == 4 && goes(4, 4) == 4, "taken over");
        Check(goes(4, 2) == 2 && goes(4, 2) == 2 && goes(2, 2) == 2, "the host changes it: nobody wants the old one back, also when a frame of the game is late");
        Check(goes(3, 2) == 3 && goes(5, 2) == 5 && goes(2, 2) == 5, "a newer choice counts");
        for (int i = 0; i < 70; i++) goes(2, 2);
        Check(goes(2, 2) == 2, "a host who never takes it over is not asked forever");
        var hostsOwn = new byte[0x400];
        hostsOwn[1] = 1; hostsOwn[0x9F] = 3;
        wish.Keep(hostsOwn, true);
        Check(hostsOwn[0x9F] == 3 && goes(0, 0) == 0, "the host just sets it");
    }

    private static void Text(byte* at, string text) { for (int i = 0; i < text.Length; i++) at[i] = (byte)text[i]; at[text.Length] = 0; }

    /// <summary>
    /// The bar at the top right is told whenever the health of the opponent it shows has changed: the 2026-12-25 test had it full
    /// while the opponent was down. And the log's count of what hurt this player.
    /// </summary>
    public static void HealthBar()
    {
        IntPtr memory = Marshal.AllocHGlobal(0x1000);
        try
        {
            byte* pl = (byte*)memory, slot = pl + 0x800, gauge = slot + 0x404;
            NetLib.Clear(pl, 0x1000);
            *(uint*)(pl + 0x318) = 0xC0000000u;
            pl[PlayerSync.Kind] = 4; pl[PlayerSync.Number] = 1;
            slot[1] = 2; slot[0x9A] = 1; slot[0x9B] = 4; slot[0x13E] = 0xFF; slot[0x12A] = 0xFF;
            Func<short, bool> moved = health =>
            {
                *(short*)(slot + 0xBA) = health;
                Check(PlayerSync.Unpack(pl, slot, 1f, 0), "a versus player's state is read");
                return PlayerSync.HealthMoved;
            };
            *(short*)(slot + 0xBC) = 111;
            Check(moved(111) && !moved(111) && moved(80) && !moved(80) && moved(0), "told when it changes");
            Check(PlayerSync.HealthOf(pl) == 0 && moved(111), "and when they are up again");
            *(int*)(pl + 0x304) = 0x23;
            Check(moved(111) && moved(111), "in this state the bar shows something else that changes all the time");

            *(int*)(gauge + 0x3C) = 77; *(uint*)(gauge + 0x38) = 0x90;
            VersusMatch.LookAgain(gauge, 78);
            Check(*(uint*)(gauge + 0x38) == 0x90, "it shows somebody else");
            VersusMatch.LookAgain(gauge, 77);
            Check(*(uint*)(gauge + 0x38) == 0x98, "it reads the health again");
            VersusMatch.LookAgain(gauge, 0);
            VersusMatch.LookAgain(null, 77);

            VersusMatch.Begin();
            slot[0xC4] = 0x18; *(ushort*)(slot + 0xDC) = 0x120;
            VersusMatch.CountHit(12, slot);
            VersusMatch.CountHit(30, slot);
            slot[0xC4] = 0x10; *(ushort*)(slot + 0xDC) = 0x5A;
            VersusMatch.CountHit(7, slot);
            VersusMatch.CountHit(1, null);
            Check(VersusMatch.HurtBy() == "nobody known: 1 hits, 1 health; state 0x10 command 0x5A: 1 hits, 7 health; state 0x18 command 0x120: 2 hits, 42 health", VersusMatch.HurtBy());
            VersusMatch.Begin();
            Check(VersusMatch.HurtBy() == "", "each match for itself");
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    /// <summary>The preparation screen and the results, on fake game memory (VersusMenu).</summary>
    public static void Screens()
    {
        IntPtr memory = Marshal.AllocHGlobal(0x1000);
        try
        {
            // ---- who is ready, next to the names in the versus object's list
            byte* v = (byte*)memory;
            NetLib.Clear(v, 0x1000);
            Func<int, string> name = i => NetLib.ReadCString(v + 0x114 + 0x44 * i, 0x26);
            Text(v + 0x114, "Me"); Text(v + 0x158, "Somebody Else 15"); v[0x158 + 0x26] = 9; v[0x158 + 0x27] = 1;
            VersusMenu.MarkReady(v, true);
            Check(name(0) == "Me" && name(1) == "Somebody Else 15" && name(2) == "", "nobody is");
            v[0x158 + 0x29] = 1;
            VersusMenu.MarkReady(v, true);
            VersusMenu.MarkReady(v, true);
            Check(name(0) == "Me" && name(1) == "Somebody Else 15 - ready", "one is: " + name(1));
            *(uint*)(v + 0x60) = 0x80; v[0x158 + 0x29] = 0;
            VersusMenu.MarkReady(v, true);
            Check(name(0) == "Me - ready" && name(1) == "Somebody Else 15" && v[0x158 + 0x26] == 9 && v[0x158 + 0x27] == 1, "the other one now");
            VersusMenu.MarkReady(v, false);
            Check(name(0) == "Me", "only while the screen is open");
            Text(v + 0x114, "A name that fills the whole field....");
            VersusMenu.MarkReady(v, true);
            Check(name(0) == "A name that fills the whole field....", "no room: " + name(0));

            // ---- the stand-ins: texts below part 0x50 in the rows of the lists
            byte* layouts = (byte*)memory, nodes = layouts + 0x100;
            NetLib.Clear(layouts, 0x1000);
            short* numbers = (short*)(layouts + 0xF00);
            Action<int, short, int, int> layout = (i, number, first, count) => { numbers[i] = number; *(int*)(layouts + 0x10 * i + 4) = first; *(ushort*)(layouts + 0x10 * i + 8) = (ushort)count; };
            Action<int, ushort, short, ushort> node = (i, type, x, part) => { *(ushort*)(nodes + 0x20 * i + 0x0C) = type; *(short*)(nodes + 0x20 * i + 0x16) = x; *(ushort*)(nodes + 0x20 * i + 0x1A) = part; };
            Func<int, int> at = i => *(short*)(nodes + 0x20 * i + 0x16);
            layout(0, 0x0B, 0, 1); layout(1, 0x2C, 1, 4); layout(2, 0x3E, 5, 2);
            node(0, 1, 15, 4);                                                      // a text in another layout
            node(1, 0, 12, 2); node(2, 1, 47, 4); node(3, 1, 64, 0x5A); node(4, 0, 30, 3); // crown, stand-in, name, picture
            node(5, 1, 33, 0x16); node(6, 1, 195, 0x64);                            // stand-in, points
            Check(VersusMenu.HideStandIns(3, layouts, nodes, numbers) == 2 && at(2) >= 0x800 && at(5) >= 0x800, "both are out of the picture");
            Check(at(0) == 15 && at(1) == 12 && at(3) == 64 && at(4) == 30 && at(6) == 195, "everything else is where it was");
            Check(VersusMenu.HideStandIns(3, layouts, nodes, numbers) == 0 && at(2) == 47 + 0x800, "once");
            Check(VersusMenu.HideStandIns(3, layouts, nodes, null) == 0 && VersusMenu.HideStandIns(0, layouts, nodes, numbers) == 0, "not loaded");

            // ---- the order in which a file's pictures were used
            byte* table = (byte*)memory;
            NetLib.Clear(table, 0x1000);
            var order = new[] { 0x110, 0x4950, 0x9190 };
            Action<int, int> used = (i, offset) => { *(int*)(table + 0x20C + 4 * i) = offset | 0x20000000; *(int*)(table + 0x208) = i + 1; };
            Check(!VersusMenu.InOrder(table, order), "none yet");
            used(0, 0x9190);
            Check(!VersusMenu.InOrder(table, order), "the last one first");
            Check(VersusMenu.Forget(table) && *(int*)(table + 0x208) == 0 && *(int*)(table + 0x20C) == 0, "forgotten");
            for (int i = 0; i < 3; i++) used(i, order[i]);
            Check(VersusMenu.InOrder(table, order), "as they lie in the file");
            *(int*)(table + 0x208) = -1;
            Check(!VersusMenu.Forget(table) && *(int*)(table + 0x20C) != 0, "a fixed order is left alone");
            *(int*)(table + 0x208) = 257;
            Check(!VersusMenu.Forget(table), "no such table");
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    /// <summary>The names in the buffers are the session's (PlayerNames), each where its mode has them, and nothing else changes.</summary>
    public static void Names()
    {
        Check(PlayerNames.Field(null) == null && PlayerNames.Field("  ") == null, "no name: the character's stays");
        Func<string, string> shown = n => NetLib.ReadCString(PlayerNames.Field(n), 0, 0x26);
        Check(PlayerNames.Field("Kairi").Length == 0x26 && shown("Kairi") == "Kairi", shown("Kairi"));
        Check(shown("A name of twenty-two c") == "A name of twent", "15 characters fit the game's nickname: " + shown("A name of twenty-two c"));
        Check(shown("100% \u30BD\u30E9") == "100? ??", "only what the game can draw: " + shown("100% \u30BD\u30E9"));

        byte[] name = PlayerNames.Field("Kairi");
        for (int kind = 0; kind <= 7; kind++)
        {
            var b = new byte[0x400];
            for (int i = 0; i < b.Length; i++) b[i] = 0xEE;
            b[1] = (byte)kind;
            PlayerNames.PutInMatch(b, name);
            int place = kind == 0 ? -1 : kind == 6 ? 0x9C : 0x10; // 6: Command Board
            for (int i = 0; i < b.Length; i++)
            {
                byte want = i == 1 ? (byte)kind : place >= 0 && i >= place && i < place + 0x26 ? name[i - place] : (byte)0xEE;
                Check(b[i] == want, "payload " + kind + ", byte 0x" + i.ToString("X"));
            }
        }
        var lobby = new byte[0x400];
        PlayerNames.PutInLobby(lobby, name);
        Check(NetLib.ReadCString(lobby, 0x10, 0x26) == "Kairi", "in the lobby");
        PlayerNames.PutInLobby(lobby, null);
        PlayerNames.PutInMatch(null, name);
        PlayerNames.PutInMatch(new byte[4], name);
        Check(NetLib.ReadCString(lobby, 0x10, 0x26) == "Kairi", "without a name nothing changes");

        var view = new NetView { Members = new[] { new Member { Slot = 1, Name = "Riku" } } };
        Check(NetLib.ReadCString(PlayerNames.Of(view, 1), 0, 0x26) == "Riku" && PlayerNames.Of(view, 2) == null, "as the session has them");
        view.Members[0].Name = "Riku 2";
        Check(NetLib.ReadCString(PlayerNames.Of(view, 1), 0, 0x26) == "Riku 2", "also after a change");
    }
}
