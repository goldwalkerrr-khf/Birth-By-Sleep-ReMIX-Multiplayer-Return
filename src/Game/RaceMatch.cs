using System;
using System.Runtime.InteropServices;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// A Rumble Racing race between players (docs/RE-NOTES.md §25).
    ///
    /// As with Command Board, the PC kept the PSP's online race as a whole: for match type 3 the lobby creates
    /// NetGame::CNetGameRace, which numbers the players, spreads who drives and which computer racers fill the rest, and
    /// changes the map; on the racecourse every game drives its own car, the host the computer's as well, and the others'
    /// cars (CMgRrNetCar) follow channel A's buffers. What is here: which received buffers may reach the game, whether a race
    /// is there, and what the log needs to show how it went.
    /// </summary>
    public static unsafe class RaceMatch
    {
        /// <summary>The payload kind (+0x01) of a race's buffers, from the lobby to the finish.</summary>
        public const byte Kind = 7;

        // ---- the game's state
        private const long RvaStart = 0x10FA0790;     // NetGame::CNetGameRace: the start in the lobby, gone with it
        private const long RvaArenaRace = 0x10FB48D4; // int: a race of the Mirage Arena (sub_1403AA050); set by the start, cleared when it is over
        private const long RvaFactory = 0x10FB48F0;   // int: the race room's CMgRrFactory (handle)
        private const long RvaFind = 0x112870;        // sub_140112870: object by handle
        private const int FactoryManager = 0x264;     // its CMgRrManager (handle)
        private const int State = 0x1CD8, Racers = 0x1CBC, Me = 0x1D10, Laps = 0x1D44, MyLap = 0x1D48, Places = 0x948;
        private const int StartState = 0x58, StartFailed = 0x270;

        // ---- a buffer
        public const int Number = 0x00, HostSteps = 0x44, HostAgreed = 0x46, HostComputer = 0x48, HostPlayers = 0x49, HostDrivers = 0x4C, HostPlacing = 0x58;
        public const int Steps = 0x94, There = 0x96, Class = 0x97, AllThere = 0x98, Racer = 0xA0, Gone = 0x3B4;
        /// <summary>A number nobody has: what the start writes into every buffer first.</summary>
        public const byte Nobody = 0xFE;
        public const int MostRacers = 6;
        /// <summary>Computer racers have numbers from here on.</summary>
        public const int FirstComputer = 10;

        /// <summary>How old the last packet of someone who left has to look (frames): the start waits up to 3600 for everyone.</summary>
        public const float LeftAge = 3700f;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FindFn(int handle);
        private static FindFn _find;

        public static void Install()
        {
            byte* p = (byte*)Native.Rva(RvaFind);
            byte[] want = { 0x48, 0x83, 0xEC, 0x28, 0x8B, 0xD1, 0x48, 0x8B, 0x0D, 0xC3, 0xAC, 0xE5, 0x08, 0x48, 0x85, 0xC9 };
            for (int i = 0; i < want.Length; i++) if (p[i] != want[i]) throw new InvalidOperationException("code at RVA 0x112870 does not match");
            _find = (FindFn)Marshal.GetDelegateForFunctionPointer(Native.Rva(RvaFind), typeof(FindFn));
        }

        /// <summary>A race is being started or runs: from the lobby's start to the way back.</summary>
        public static bool Running { get { return Start != null || *(int*)Native.Rva(RvaArenaRace) != 0; } }

        private static byte* Start { get { return *(byte**)Native.Rva(RvaStart); } }

        /// <summary>The race on the course, or null.</summary>
        private static byte* Manager
        {
            get
            {
                int factory = *(int*)Native.Rva(RvaFactory);
                if (_find == null || factory == 0) return null;
                byte* f = (byte*)_find(factory);
                return f == null || *(int*)(f + FactoryManager) == 0 ? null : (byte*)_find(*(int*)(f + FactoryManager));
            }
        }

        /// <summary>
        /// True if a received match buffer is one a race writes and its numbers stay inside the game's own lists: player numbers
        /// index lists of six, the host's counts are loop limits, and its computer racers are looked up in the list of
        /// characters. The rest (where a car is and what it does) is taken as it comes.
        /// </summary>
        public static bool Accepts(byte[] buffer, bool fromHost)
        {
            if (buffer == null || buffer.Length < NetLib.SlotBytes || buffer[1] != Kind) return false;
            if (!IsNumber(buffer[Number]) || !IsNumber(buffer[Racer])) return false;
            if (!fromHost) return true;
            int computer = buffer[HostComputer];
            if (computer > MostRacers - 1 || buffer[HostPlayers] > MostRacers || computer + buffer[HostPlayers] > MostRacers) return false;
            for (int i = 0; i < computer; i++)
            {
                byte driver = buffer[HostDrivers + 2 * i], number = buffer[HostDrivers + 2 * i + 1];
                if (driver == 0 && number == 0) continue; // counted, but not filled in yet
                if (!IsComputerDriver(driver) || number < FirstComputer || number >= FirstComputer + MostRacers) return false;
            }
            return true;
        }

        private static bool IsNumber(byte n) { return n < MostRacers || n == Nobody; }

        /// <summary>Captain Dark, one of the nephews, or an Unversed (sub_1403AAC60).</summary>
        private static bool IsComputerDriver(byte c) { return c == 10 || (c >= 0x14 && c <= 0x16) || (c >= 0x1E && c <= 0x20); }

        // ================================================================ every frame

        private static string _logged = "";
        private static string _last = "";
        private static bool _onCourse;

        public static void Begin()
        {
            _logged = _last = "";
            _onCourse = false;
        }

        /// <summary>What the race does now, for the log: only changes are written.</summary>
        public static void LogState(byte* mine)
        {
            byte* m = Manager;
            string s;
            if (m != null)
            {
                _onCourse = true;
                int racers = *(int*)(m + Racers), me = *(int*)(m + Me);
                bool known = racers >= 1 && racers <= MostRacers && me >= 0 && me < racers;
                s = string.Format("on the course, state {0} ({1}), {2} racers, lap {3} of {4}, place {5}", *(int*)(m + State), Name(*(int*)(m + State)), racers,
                    *(int*)(m + MyLap), *(int*)(m + Laps), known ? *(int*)(m + Places + 4 * me) + 1 : 0);
                _last = s;
            }
            else
            {
                byte* start = Start;
                if (start == null) return;
                s = string.Format("start step {0}{1}, {2} players and {3} computer racers, host's steps 0x{4:X}/0x{5:X}, mine 0x{6:X}/0x{7:X}", *(int*)(start + StartState),
                    *(int*)(start + StartFailed) != 0 ? " (failed, step " + *(int*)(start + StartFailed) + ")" : "", mine[HostPlayers], mine[HostComputer],
                    *(ushort*)(mine + HostSteps), *(ushort*)(mine + HostAgreed), *(ushort*)(mine + Steps), *(ushort*)(mine + AllThere));
            }
            if (s == _logged) return;
            _logged = s;
            Log.Info("RaceMatch: " + s);
        }

        private static string Name(int state)
        {
            switch (state)
            {
                case 0: case 1: case 2: case 3: return "getting ready";
                case 4: return "showing the course";
                case 5: return "waiting for everyone, countdown";
                case 6: return "racing";
                case 7: return "finished, waiting for the others";
                case 8: return "results";
                case 9: return "connection lost or time up";
                case 10: return "leaving";
                default: return "?";
            }
        }

        /// <summary>One line for the log once it is over.</summary>
        public static string Summary()
        {
            return !_onCourse ? "the race never got to the course" : "the race is over; last seen " + _last;
        }
    }
}
