using System;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// A Command Board game between players (docs/RE-NOTES.md §24).
    ///
    /// The PC kept the PSP's online board as a whole: the lobby starts it for match type 2, and the board's own network class
    /// (CBdNetwork) gathers the players, exchanges their board data and then plays in lockstep: whoever decides sends their
    /// buttons, and every game plays the same steps with them. It reads and writes channel A's buffers, payload kind 6, which
    /// MirageNet carries as it does for the arena. What is here: which received buffers may reach the game, what the log
    /// needs to show in a first test, and a comparison that says so should two games ever play different steps.
    /// </summary>
    public static unsafe class BoardMatch
    {
        /// <summary>The payload kind (+0x01) of a board game's buffers.</summary>
        public const byte Kind = 6;

        // ---- the game's object (CBdGame) and its network object (CBdNetwork)
        private const long RvaGame = 0x10FB4798;
        private const int State = 0x18, Turn = 0x20, Players = 0x28, Me = 0xEC, Decides = 0xF0, Net = 0x198;
        private const int WhoseTurn = 0x0D;                 // in the turn data
        private const int StartState = 5;                   // the lockstep runs after it (sub_1403978F0)
        private const int PlayerBytes = 0x960, Score = 0x940, ScoreBytes = 0x24;
        private const int NetFlags = 0x08, NetStalled = 0x0C;

        // ---- a buffer
        public const int HostStep = 0x44, HostSlots = 0x46, HostIn = 0x47, HostExpected = 0x48;
        public const int Step = 0x94, Number = 0x96, Steps = 0xCC, Buttons = 0xD0;
        /// <summary>The buttons of the last steps in every buffer: how far one game may run ahead of another.</summary>
        public const int KeptSteps = 192;
        public const int MostPlayers = 3;

        // ---- MirageNet's own words behind the buttons, where the game has nothing: what the board looked like at some steps
        public const int Checks = Buttons + KeptSteps * 4 + 8, CheckBytes = 8, ChecksSent = 4;
        /// <summary>The board is compared at every step with a multiple of this number.</summary>
        public const uint CheckEvery = 64;

        /// <summary>The running board game, or null.</summary>
        public static byte* Game { get { return *(byte**)Native.Rva(RvaGame); } }

        /// <summary>Its network object, or null: not there yet, over, or everyone else is gone.</summary>
        public static byte* Network
        {
            get
            {
                byte* g = Game;
                return g == null ? null : *(byte**)(g + Net);
            }
        }

        /// <summary>
        /// True if a received match buffer is one a board game writes and its numbers stay inside the game's own lists: the
        /// player number indexes a list of three (3 is "not said yet"), and the host's counts are loop limits. Everything
        /// else is checked by the game (sizes and block numbers) or only compared (step words).
        /// Open: the board data each player sends at the start (their cards) is taken as it comes.
        /// </summary>
        public static bool Accepts(byte[] buffer, bool fromHost)
        {
            if (buffer == null || buffer.Length < NetLib.SlotBytes || buffer[1] != Kind || buffer[Number] > MostPlayers) return false;
            return !fromHost || (buffer[HostSlots] <= MostPlayers && buffer[HostIn] <= MostPlayers && buffer[HostExpected] <= MostPlayers);
        }

        // ================================================================ the same board everywhere?

        /// <summary>What the board looked like at the last steps that count, here and in the other games.</summary>
        internal sealed class Comparison
        {
            private const int Kept = 16; // more than 192 / 64 on both sides
            private readonly uint[] _steps = new uint[Kept], _sums = new uint[Kept];
            private int _next;

            /// <summary>The first step whose board differed, or 0.</summary>
            public uint DifferentAt { get; private set; }
            /// <summary>The last step whose board was the same in another game.</summary>
            public uint SameAt { get; private set; }

            /// <summary>This game's board after <paramref name="step"/> steps; only every 64th counts, and once.</summary>
            public void Add(uint step, uint sum)
            {
                if (step == 0 || step % CheckEvery != 0 || Array.IndexOf(_steps, step) >= 0) return;
                _steps[_next] = step;
                _sums[_next] = sum;
                _next = (_next + 1) % Kept;
            }

            /// <summary>Writes the last ones into an outgoing buffer.</summary>
            public void Write(byte* buffer)
            {
                for (int i = 0; i < ChecksSent; i++)
                {
                    int k = (_next + Kept - 1 - i) % Kept;
                    *(uint*)(buffer + Checks + i * CheckBytes) = _steps[k];
                    *(uint*)(buffer + Checks + i * CheckBytes + 4) = _sums[k];
                }
            }

            /// <summary>Compares with another game's buffer. True if a difference was found that was not known yet.</summary>
            public bool Differs(byte* buffer)
            {
                for (int i = 0; i < ChecksSent; i++)
                {
                    uint step = *(uint*)(buffer + Checks + i * CheckBytes), sum = *(uint*)(buffer + Checks + i * CheckBytes + 4);
                    int k = step == 0 ? -1 : Array.IndexOf(_steps, step);
                    if (k < 0) continue;
                    if (_sums[k] == sum) { SameAt = Math.Max(SameAt, step); continue; }
                    if (DifferentAt != 0) continue;
                    DifferentAt = step;
                    return true;
                }
                return false;
            }
        }

        /// <summary>FNV-1a over <paramref name="count"/> bytes, going on from <paramref name="sum"/>.</summary>
        internal static uint Sum(uint sum, byte* p, int count)
        {
            for (int i = 0; i < count; i++) sum = (sum ^ p[i]) * 16777619u;
            return sum;
        }

        /// <summary>Whose turn it is and everyone's score, cards and level: what must be the same in every game.</summary>
        internal static uint SumOf(byte* game)
        {
            uint sum = 2166136261u;
            byte* turn = *(byte**)(game + Turn);
            if (turn != null) sum = Sum(sum, turn + WhoseTurn, 1);
            byte* players = *(byte**)(game + Players);
            for (int i = 0; players != null && i < MostPlayers; i++)
            {
                byte* score = *(byte**)(players + i * PlayerBytes + Score);
                if (score != null) sum = Sum(sum, score, ScoreBytes);
            }
            return sum;
        }

        // ================================================================ every frame

        private static Comparison _boards = new Comparison();
        private static bool _connected;     // CBdNetwork has been there
        private static string _logged = "";
        private static uint _lastSteps;
        private static int _waited;         // frames in a row without a step
        private const int TellWaitFrames = 120;

        public static void Begin()
        {
            _boards = new Comparison();
            _connected = false;
            _logged = "";
            _lastSteps = 0;
            _waited = 0;
        }

        /// <summary>The game's network part is over (the results were shown, or everyone else is gone); it plays on alone.</summary>
        public static bool NetworkOver { get { return _connected && Network == null; } }

        /// <summary>
        /// Before the own buffer goes out (<paramref name="mine"/> is A[0]): notes what the board looks like and adds it.
        /// </summary>
        public static void BeforeSend(byte* mine)
        {
            byte* net = Network;
            if (net == null || mine[1] != Kind) return;
            _connected = true;
            byte* game = Game;
            if (*(int*)(game + State) > StartState && *(byte**)(game + Players) != null)
            {
                uint steps = *(uint*)(mine + Steps);
                _boards.Add(steps, SumOf(game));
                _waited = steps == _lastSteps ? _waited + 1 : 0;
                _lastSteps = steps;
                if (_waited == TellWaitFrames)
                    Log.Info("BoardMatch: waiting for the others at step " + steps + " (" + Describe(game, net, mine) + ")");
            }
            _boards.Write(mine);
            LogState(game, net, mine);
        }

        /// <summary>Another player's buffer as it is in the game's slot now.</summary>
        public static void Compare(byte* slot, int net)
        {
            if (slot[1] != Kind || Network == null) return;
            if (_boards.Differs(slot))
                Log.Warn("BoardMatch: the board of net slot " + net + " differs from this one since step " + _boards.DifferentAt +
                         " (the last one that was the same: " + _boards.SameAt + ")");
        }

        private const int FirstTurnState = 8, LastTurnState = 17, CopyStep = 0x1000;

        /// <summary>The start, each turn and the end: a line when one of them begins, not for every step of a turn.</summary>
        private static void LogState(byte* game, byte* net, byte* mine)
        {
            int state = *(int*)(game + State);
            bool turns = state >= FirstTurnState && state <= LastTurnState;
            // The players' cards go around in 13 blocks at the start, each with two steps of its own.
            if (!turns && ((*(ushort*)(mine + HostStep) | *(ushort*)(mine + Step)) & CopyStep) != 0) return;
            byte* turn = *(byte**)(game + Turn);
            string s = !turns ? Describe(game, net, mine) : "turn of player " + (turn == null ? -1 : (sbyte)turn[WhoseTurn]) + ", network flags 0x" + (*(uint*)(net + NetFlags) & 0xFFu).ToString("X");
            if (s == _logged) return;
            _logged = s;
            Log.Info("BoardMatch: " + s + (state > StartState ? ", step " + *(uint*)(mine + Steps) : ""));
        }

        private static string Describe(byte* game, byte* net, byte* mine)
        {
            byte* turn = *(byte**)(game + Turn);
            return string.Format("state {0}, me {1}, turn {2}, decides {3}; network flags 0x{4:X}, host step 0x{5:X} ({6} of {7} in), my step 0x{8:X}, slots {9} {10} {11}",
                *(int*)(game + State), *(int*)(game + Me), turn == null ? -1 : (sbyte)turn[WhoseTurn], *(int*)(game + Decides),
                *(uint*)(net + NetFlags) & 0xFFu, *(ushort*)(mine + HostStep), mine[HostIn], mine[HostExpected], *(ushort*)(mine + Step),
                (sbyte)net[0x14], (sbyte)net[0x15], (sbyte)net[0x16]);
        }

        /// <summary>One line for the log once it is over.</summary>
        public static string Summary()
        {
            return "the board game took " + _lastSteps + " steps; " + (_boards.DifferentAt != 0 ? "the boards differed since step " + _boards.DifferentAt :
                _boards.SameAt != 0 ? "the boards were the same in every game (last compared at step " + _boards.SameAt + ")" : "nothing to compare");
        }
    }
}
