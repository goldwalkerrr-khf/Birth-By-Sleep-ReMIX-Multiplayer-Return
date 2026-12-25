using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// The arena object of a running match (NetGame::CNetGameArena, `0x150FA0758`) and the fields of a match buffer, as
    /// far as MirageNet reads or changes them (docs/RE-NOTES.md §12 and §22).
    /// </summary>
    public static unsafe class MatchArena
    {
        private const long RvaArena = 0x10FA0758;
        private const long RvaEntries = 0x10FA0768;     // ArenaData.bin: 16 bytes per battle

        // ---- the arena object
        public const int Flags = 0x60;       // 0x2000 the presence rules apply (from the arena room on)
        public const int Phase = 0x80;       // 1 handshake, 2 set-up, 3 arena room, 4 rounds, 5 results, 7 stopped
        public const int RoundStep = 0x85;   // in phase 4: 2 unload, 3 load, 4 intro, 5 "ROUND n", 6 ready, 7 fight, 8 round over, 9.. room change, 12.. end
        public const int SlotStates = 0xA0;  // per net slot: 0 nobody, 1 there, 2 quiet for 300 frames, 3 gone (600), 4 gone for good (3600)
        public const int Present = 0xA4;     // players there, me included
        public const int Kind = 0xA9;        // payload kind: 4 set up in the lobby, 5 in the arena room
        public const int Round = 0x15C, NextRound = 0x15D, RoundsDone = 0x15E, Rounds = 0x15F;

        public const int PhaseRoom = 3, PhaseRounds = 4, PhaseResults = 5, PhaseStopped = 7;
        public const int StepFight = 7, StepOver = 8;

        // ---- a match buffer (channel A)
        public const int BufKind = 0x01, BufName = 0x10;
        public const int BufHostPhase = 0x44, BufHostStep = 0x45, BufHostPlayers = 0x47, BufHostSettings = 0x48, BufHostTimer = 0x54;
        public const int BufHandle = 0x94;   // network handle of the sender's character
        public const int BufPhase = 0x98, BufStep = 0x99, BufNumber = 0x9A, BufClass = 0x9B, BufKeyblade = 0x9C;
        public const int BufRoundsDone = 0xAF;
        public const int BufGoneMask = 0xB2; // a bit per player number the sender counts as gone; the player it names stops
        public const int BufSyncs = 0xB3;    // 5 bytes, 10 half-byte counters: "I am at this step with so many players"
        public const int BufDeck = 0xBA;     // kind 4 only: the sender's command deck
        public const int DeckBytes = 0xA8, DeckEntry = 8;
        public const int BufState = 0xC4;    // kind 5: the player's action state (0x1C: waiting pose)

        /// <summary>The running match's arena object, or null.</summary>
        public static byte* Object { get { return *(byte**)Native.Rva(RvaArena); } }

        /// <summary>The rounds of a match are running here.</summary>
        public static bool InRounds
        {
            get
            {
                byte* a = Object;
                return a != null && a[Phase] == PhaseRounds;
            }
        }

        /// <summary>The round being prepared or fought, 0 outside the rounds.</summary>
        public static int CurrentRound
        {
            get
            {
                byte* a = Object;
                return a != null && a[Phase] == PhaseRounds ? a[NextRound] : 0;
            }
        }

        /// <summary>
        /// Whether a battle changes rooms between its rounds (entry +0x0F: how many rooms its list has). Only the
        /// thirteenth battle does.
        /// </summary>
        public static bool ChangesRooms(int battle)
        {
            byte* entries = *(byte**)Native.Rva(RvaEntries);
            return entries == null || battle < 0 || battle >= 16 || entries[battle * 16 + 0x0F] != 0;
        }
    }
}
