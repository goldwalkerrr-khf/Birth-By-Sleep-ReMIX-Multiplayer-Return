using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using MirageNet.Core;
using MirageNet.Net;

namespace MirageNet.Game
{
    /// <summary>
    /// The command prizes of a versus match, shared between the players (docs/RE-NOTES.md §27): what <see cref="PrizeShare"/>
    /// decides, done to the game's own prizes (Prize::CCommandPrize).
    ///
    /// A player who is knocked down loses commands, a broken crate can hold one, and whoever comes close first gets it. The PC
    /// kept all of that, but not the way the games agreed on it: the code is there with a buffer at address 0, so it is
    /// skipped and every prize is made as in single player (MatchNet.Install). A prize made like that is given away by
    /// the game that made it. Here the others make the same prize with that switched off, and hear who got it.
    /// </summary>
    public static unsafe class SharedPrizes
    {
        private const long RvaTaskLists = 0x8F6D550;    // the task lists by category (sub_1401128B0)
        private const int PrizeCategory = 0xF;
        private const long RvaPrizeTable = 0x643DA8;    // Prize::CCommandPrize's functions
        private const long RvaPrizeManager = 0x10F8C3E8; // Prize::CCommandPrizeManager*, or null
        private const int PrizesOnStage = 0x38;         // in the manager: what sub_14035DDF0 counts against its limit of 24

        // ---- a task list and its nodes
        private const int First = 0x10, NodeObject = 0x08, NodeNext = 0x10;
        private const int MostNodes = 512;

        // ---- a command prize (Prize::CCommandPrize, 0x230 bytes)
        public const int ObjectId = 0x08, Transform = 0x80, Wait = 0x1A0, State = 0x220, Command = 0x224, Taker = 0x228;
        public const int Position = 0x30, Velocity = 0xB0; // in the transform
        /// <summary>In the upper half of the word whose lower one is the command. A prize made in single player has both.</summary>
        public const uint GivesAway = 0x80000, OwnRules = 0x200000;

        /// <summary>The step of a fight (<see cref="VersusMatch.Steps"/>) in which the clock runs.</summary>
        private const int Running = 6;

        /// <summary>Messages of one player waiting for the game thread. One comes a frame at most, and only with news.</summary>
        private const int MostWaiting = 64;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void CreateFn(ushort command, float* position, float* velocity);

        private struct Waiting { public byte Slot; public PrizeWire.Message Message; }
        private static readonly ConcurrentQueue<Waiting> Inbox = new ConcurrentQueue<Waiting>();
        private static readonly int[] WaitingOf = new int[MatchWire.MaxSessionSlots];

        private static readonly PrizeShare Share = new PrizeShare();
        private static GameStage _stage;
        private static byte _fight;
        private static bool _fighting;
        private static int _dropped, _shown, _failed, _got;

        public static bool Installed { get; private set; }

        public static void Install()
        {
            // a prize with this command flies off from there
            var create = MatchNet.Bind<CreateFn>(0x1D0290, "40 56 57 41 56 48 83 EC 30 48 C7 44 24 20 FE FF FF FF 48 89 5C 24 50");
            _stage = new GameStage((byte**)Native.Rva(RvaTaskLists) + PrizeCategory, Native.Rva(RvaPrizeTable).ToInt64(),
                (command, vectors) => create(command, (float*)vectors, (float*)vectors + 4), HandleOf, NetPlayers.Kill);
            Installed = true;
        }

        /// <summary>A match begins, or is over.</summary>
        public static void Reset()
        {
            Report();
            Waiting w;
            while (Take(out w)) { }
            Share.Clear();
            _fight = 0;
            _fighting = false;
        }

        // =============================================================== network thread

        public static void OnEvent(byte slot, byte[] payload)
        {
            PrizeWire.Message m;
            if (slot >= WaitingOf.Length || !PrizeWire.TryRead(payload, out m)) return;
            if (Interlocked.Increment(ref WaitingOf[slot]) > MostWaiting)
            {
                Interlocked.Decrement(ref WaitingOf[slot]);
                return;
            }
            Inbox.Enqueue(new Waiting { Slot = slot, Message = m });
        }

        private static bool Take(out Waiting w)
        {
            if (!Inbox.TryDequeue(out w)) return false;
            Interlocked.Decrement(ref WaitingOf[w.Slot]);
            return true;
        }

        // =============================================================== game thread

        /// <summary>
        /// Once a frame before the game's update, while there is a versus object. <paramref name="numbers"/> are the player
        /// numbers by net slot, this player's first; <paramref name="numberOf"/> gives them by session slot, -1 for nobody's.
        /// </summary>
        public static void Tick(byte* versus, int* numbers, Func<byte, int> numberOf)
        {
            if (!Installed) return;
            bool fight = versus[VersusMatch.Phase] == VersusMatch.PhaseFight;
            int step = versus[VersusMatch.Steps + VersusMatch.PhaseFight - 1];
            if (fight != _fighting)
            {
                _fighting = fight;
                if (fight) _fight++;
                Report();
                Share.Clear();
            }
            bool running = fight && step == Running;
            if (running)
            {
                int present = 1 << numbers[0];
                for (int i = 1; i < NetLib.MaxSlots; i++)
                    if (numbers[i] >= 0 && numbers[i] < NetLib.MaxSlots && versus[VersusMatch.SlotStates + i] >= 1 && versus[VersusMatch.SlotStates + i] <= 2) present |= 1 << numbers[i];
                PrizeWire.Message news = Share.Tick(_stage, (byte)numbers[0], present);
                if (!news.IsEmpty)
                {
                    news.Fight = _fight;
                    NetService.SendEvent(Session.ToAll, PrizeWire.Write(news));
                    _dropped += news.Drops.Count;
                    foreach (PrizeWire.Take t in news.Takes) if (t.Player == numbers[0]) _got++;
                }
                Count();
            }
            Waiting w;
            while (Inbox.TryPeek(out w))
            {
                int ahead = (sbyte)(w.Message.Fight - _fight);
                if (ahead > 0 || (ahead == 0 && fight && step < Running)) break; // this game gets there in a moment
                if (!Take(out w)) break;
                int from = numberOf(w.Slot);
                if (ahead < 0 || !running || from < 0) continue;
                int failed = Share.Receive(_stage, (byte)from, w.Message);
                _shown += w.Message.Drops.Count - failed;
                _failed += failed;
                foreach (PrizeWire.Take t in w.Message.Takes) if (t.Player == numbers[0]) _got++;
            }
        }

        /// <summary>
        /// The game drops something from a crate only while less than 24 commands are in play: on the stage and in everyone's deck
        /// (sub_14035DDF0). It counted the ones on the stage where it made shared prizes; the decks are in PlayerSync.
        /// </summary>
        private static void Count()
        {
            byte* manager = *(byte**)Native.Rva(RvaPrizeManager);
            if (manager != null) *(int*)(manager + PrizesOnStage) = Share.Count;
        }

        private static void Report()
        {
            if (_dropped + _shown + _failed + _got > 0)
                Log.Info("SharedPrizes: " + _dropped + " dropped in this game, " + _shown + " from the others" + (_failed > 0 ? " and " + _failed + " more that could not be shown" : "") +
                         "; this player picked up " + _got);
            _dropped = _shown = _failed = _got = 0;
        }

        /// <summary>The character of the player with this number in this game: its handle, or 0.</summary>
        private static int HandleOf(byte player)
        {
            int* numbers = (int*)Native.Rva(NetLib.RvaPlayerWords);
            byte* mine = (byte*)NetPlayers.ManagerLocalPlayer;
            if (numbers[0] == player) return mine == null ? 0 : PlayerSync.GetHandle(mine);
            for (int i = 1; i < NetLib.MaxSlots; i++) if (numbers[i] == player) return (int)NetPlayers.CharacterHandle(i);
            return 0;
        }

        /// <summary>The game's own prizes, in its list of them. The addresses and what it calls come from outside: the tests have others.</summary>
        internal sealed class GameStage : PrizeShare.IStage
        {
            private readonly byte** _list;
            private readonly long _table;
            private readonly Action<ushort, IntPtr> _create;
            private readonly Func<byte, int> _handleOf;
            private readonly Action<IntPtr> _kill;
            private readonly float* _vectors; // two of them, on a 16-byte boundary: the place and the speed
            private readonly List<int> _before = new List<int>(), _after = new List<int>();

            /// <param name="list">where the game keeps the pointer to its list of prizes</param>
            /// <param name="table">the function table of a command prize, by which it is known</param>
            /// <param name="create">makes a prize with a command from two vectors: its place and its speed</param>
            /// <param name="handleOf">the handle of the character a player number has in this game, or 0</param>
            /// <param name="kill">removes a prize</param>
            public GameStage(byte** list, long table, Action<ushort, IntPtr> create, Func<byte, int> handleOf, Action<IntPtr> kill)
            {
                _list = list;
                _table = table;
                _create = create;
                _handleOf = handleOf;
                _kill = kill;
                _vectors = (float*)(Marshal.AllocHGlobal(48).ToInt64() + 15 & ~15L);
            }

            private byte* FirstNode() { return *_list == null ? null : *(byte**)(*_list + First); }

            private bool IsPrize(byte* o) { return o != null && *(long*)o == _table && !NetPlayers.IsDying((IntPtr)o); }

            private byte* Find(int id)
            {
                int guard = 0;
                for (byte* node = FirstNode(); node != null && guard < MostNodes; node = *(byte**)(node + NodeNext), guard++)
                {
                    byte* o = *(byte**)(node + NodeObject);
                    if (IsPrize(o) && *(int*)(o + ObjectId) == id) return o;
                }
                return null;
            }

            public void List(List<int> ids)
            {
                int guard = 0;
                for (byte* node = FirstNode(); node != null && guard < MostNodes; node = *(byte**)(node + NodeNext), guard++)
                {
                    byte* o = *(byte**)(node + NodeObject);
                    if (IsPrize(o)) ids.Add(*(int*)(o + ObjectId));
                }
            }

            public PrizeWire.Drop Look(int prize)
            {
                byte* p = Find(prize), t = p == null ? null : *(byte**)(p + Transform);
                if (t == null) return new PrizeWire.Drop();
                float* at = (float*)(t + Position), speed = (float*)(t + Velocity);
                return new PrizeWire.Drop { Command = *(ushort*)(p + Command), X = at[0], Y = at[1], Z = at[2], SpeedX = speed[0], SpeedY = speed[1], SpeedZ = speed[2] };
            }

            public int Make(PrizeWire.Drop d)
            {
                _before.Clear();
                List(_before);
                _vectors[0] = d.X; _vectors[1] = d.Y; _vectors[2] = d.Z; _vectors[3] = 1f;
                _vectors[4] = d.SpeedX; _vectors[5] = d.SpeedY; _vectors[6] = d.SpeedZ; _vectors[7] = 1f;
                _create(d.Command, (IntPtr)_vectors);
                _after.Clear();
                List(_after);
                foreach (int id in _after)
                {
                    if (_before.Contains(id)) continue;
                    Guard(id, false);
                    return id;
                }
                return 0;
            }

            public void Guard(int prize, bool on)
            {
                byte* p = Find(prize);
                if (p == null) return;
                if (on) *(uint*)(p + Command) |= GivesAway;
                else *(uint*)(p + Command) &= ~GivesAway;
            }

            public int TakenBy(int prize)
            {
                byte* p = Find(prize);
                int taker = p == null ? 0 : *(int*)(p + Taker);
                if (p == null || (*(int*)(p + State) == 0 && taker == 0)) return -1;
                for (byte n = 0; taker != 0 && n < MatchWire.MostMembers; n++) if (_handleOf(n) == taker) return n;
                return PrizeWire.Nobody;
            }

            /// <summary>
            /// The game itself lets a prize fly once it knows who gets it and it has lain there for three seconds (sub_1401CF940).
            /// Where it was dropped it has, so here nothing is left to wait for.
            /// </summary>
            public void Give(int prize, byte player)
            {
                byte* p = Find(prize);
                if (p == null) return;
                int handle = player == PrizeWire.Nobody ? 0 : _handleOf(player);
                if (handle == 0)
                {
                    _kill((IntPtr)p);
                    return;
                }
                *(int*)(p + Taker) = handle;
                *(float*)(p + Wait) = 0f;
            }
        }
    }
}
