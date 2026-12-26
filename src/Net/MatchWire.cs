using System;
using System.Collections.Generic;

namespace MirageNet.Net
{
    /// <summary>
    /// The arena-match messages that replace the PSP's ad-hoc matching layer (docs/RE-NOTES.md §12). They travel as
    /// reliable session events (<see cref="Session.SendEvent"/>), addressed by session slot.
    ///
    /// PSP flow, which these restore: a player who creates a match at the lobby terminal recruits (matching state
    /// 0x19 -> 0x1A); others join it (0xE, accepted -> 0x15) and step into the lit centre circle; the recruiter
    /// confirms, sends the member list to everyone in the circle (0x16 -> 0x17 -> 0x18 on all sides), and every
    /// game then runs its own match start from the lobby.
    ///
    /// Layout: [Tag][kind][fields]. Pure data, so it is unit-tested (tests/MatchTests.cs).
    /// </summary>
    public static class MatchWire
    {
        public const byte Tag = 0x4D; // 'M': other event users must pick another first byte

        public const byte Recruit = 1;     // recruiter -> all: [settings 8]
        public const byte RecruitEnd = 2;  // recruiter -> all: recruiting stopped (started or cancelled)
        public const byte Join = 3;        // joiner -> recruiter
        public const byte Accept = 4;      // recruiter -> joiner: [settings 8]
        public const byte Deny = 5;        // recruiter -> joiner: [reason]
        public const byte Ready = 6;       // member -> recruiter: [1 in the centre circle / 0 not]
        public const byte Leave = 7;       // member -> recruiter: left the match before it started
        public const byte Start = 8;       // recruiter -> members: [settings 8][n][n x (session slot, player number)]
        public const byte Cancel = 9;      // recruiter -> members: the match was called off
        // Coming back into a running match (MirageNet's own; the PSP had no way back, docs/RE-NOTES.md §22):
        public const byte Running = 10;    // host -> all, every few seconds: [settings 8][round][n][n x (session slot, number, class, playing)]
        public const byte Return = 11;     // player -> host: take my seat again: [class][deck]
        public const byte ReturnGo = 12;   // host -> player: [settings 8][n][n x (session slot, number)][n-1 x (number, class, keyblade, deck)]
        public const byte Seat = 13;       // host -> all: [number][session slot]: this seat now belongs to that player

        public const byte DenyFull = 1, DenyNotRecruiting = 2, DenyBusy = 3;
        /// <summary>Answers to <see cref="Return"/>: the match is over or ending; nobody's seat is free; another character than
        /// the seat's; commands the running match has not loaded; a battle that changes rooms.</summary>
        public const byte DenyOver = 4, DenySeat = 5, DenyCharacter = 6, DenyDeck = 7, DenyRooms = 8;

        /// <summary>Match settings: lobby +0xB8..+0xBF (type, options, max players at +4, match index at +5...).</summary>
        public const int SettingsBytes = 8;
        /// <summary>The arena's battles, and the entries of the game's bonus challenge table (MABonusData.mbd).</summary>
        public const int ArenaBattles = 16;

        /// <summary>Players in one arena match: the match code reads net slots 1..2 only (three per match, as on PSP). A board is for three as well.</summary>
        public const int MaxMembers = 3;
        /// <summary>Players in one race, or in versus with the game's preset decks: all six net slots.</summary>
        public const int MostMembers = 6;

        /// <summary>Session slots run 0..5 (<see cref="Session.MaxSlots"/>).</summary>
        public const int MaxSessionSlots = 6;

        /// <summary>A command deck as the arena's handshake carries it: 21 entries of 8 bytes, the command id first.</summary>
        public const int DeckBytes = 0xA8, DeckEntryBytes = 8;
        /// <summary>What the arena's set-up needs of another player: number, class, keyblade and deck.</summary>
        public const int PlayerDataBytes = 3 + DeckBytes;

        /// <summary>The longest match message: a ReturnGo with <see cref="MaxMembers"/> members (only arena matches have one).</summary>
        public const int MaxMessageBytes = 3 + SettingsBytes + 2 * MaxMembers + (MaxMembers - 1) * PlayerDataBytes;

        /// <summary>settings[0], the game's own numbers: versus, an arena match, a Command Board game and a race.</summary>
        public const byte VersusType = 0, ArenaType = 1, BoardType = 2, RaceType = 3;

        /// <summary>The time limits of a versus match in minutes (the game's table 0x14081B5D0), and its stages in the game's order.</summary>
        public static readonly int[] VersusMinutes = { 1, 3, 5, 10, 15 };
        public const int VersusStages = 6;

        /// <summary>
        /// The settings of a versus match: type, teams, everyone's own command deck (1) or the game's preset ones (0), time
        /// limit, players, stage (the first; the game's preparation screen changes it). The PC's terminal has no page that writes
        /// them, only the code and the texts for one. Those give preset decks to up to six players, and one's own to up to three.
        /// </summary>
        public static byte[] VersusSettings(bool teams, bool ownDecks, int time)
        {
            if (time < 0 || time >= VersusMinutes.Length) throw new ArgumentException("no such time limit");
            return new byte[] { VersusType, (byte)(teams ? 1 : 0), (byte)(ownDecks ? 1 : 0), (byte)time, (byte)(ownDecks ? MaxMembers : MostMembers), 0, 0, 0 };
        }

        /// <summary>Versus with the game's preset decks (settings[2] is 0): the players get those for the match instead of their own.</summary>
        public static bool HasPresetDecks(byte[] settings)
        {
            return settings != null && settings.Length >= SettingsBytes && settings[0] == VersusType && settings[2] == 0;
        }

        /// <summary>The most players the game takes for a match of this kind: six in a race and with preset decks, else three.</summary>
        public static int MostPlayers(byte[] settings) { return settings[0] == RaceType || HasPresetDecks(settings) ? MostMembers : MaxMembers; }

        /// <summary>The Command Boards (the game's table 0x14081B690) in its order, and the goals each has: short, normal, long.</summary>
        public static readonly string[] BoardNames =
        {
            "Keyblade Board", "Royal Board", "Spaceship Board", "Toon Board", "Hunny Pot Board", "Secret Board", "Skull Board",
        };
        public const int BoardLengths = 3;

        /// <summary>The most players of a board (table +3). At the terminal a game for three can be made one for two.</summary>
        public static byte BoardPlayers(int board) { return (byte)(board == 1 ? 2 : 3); }

        /// <summary>The settings the terminal writes for a board game: type, players (free places go to the computer), board, length.</summary>
        public static byte[] BoardSettings(int board, int length)
        {
            if (board < 0 || board >= BoardNames.Length || length < 0 || length >= BoardLengths) throw new ArgumentException("no such board");
            return new byte[] { BoardType, 0, 0, 0, BoardPlayers(board), (byte)board, (byte)length, 0 };
        }

        /// <summary>The racecourses in the game's order (message 0x36CD8000 + 0x100 each).</summary>
        public static readonly string[] CourseNames = { "Country Chase", "Disney Drive", "Grand Spree", "Castle Circuit" };
        public const int MostLaps = 9, FewestRacers = 2, MostRacers = 6;

        /// <summary>The settings the terminal writes for a race: type, racers (free places go to the computer), course, laps - 1.</summary>
        public static byte[] RaceSettings(int course, int laps, int racers)
        {
            if (course < 0 || course >= CourseNames.Length || laps < 1 || laps > MostLaps || racers < FewestRacers || racers > MostRacers)
                throw new ArgumentException("no such race");
            return new byte[] { RaceType, 0, 0, 0, (byte)racers, (byte)course, (byte)(laps - 1), 0 };
        }

        /// <summary>The most players the match with these <paramref name="settings"/> takes, its recruiter included.</summary>
        public static int Places(byte[] settings)
        {
            return Math.Min(MostPlayers(settings), Math.Max(2, (int)settings[4]));
        }

        /// <summary>Whether players can start a match of this type together.</summary>
        public static bool IsShared(byte type) { return type <= RaceType; }

        /// <summary>What a match is called in a sentence: "arena match", "versus match", "game of Command Board" or "game of Rumble Racing".</summary>
        public static string What(byte[] settings)
        {
            byte type = settings != null && settings.Length > 0 ? settings[0] : ArenaType;
            return type == BoardType ? "game of Command Board" : type == RaceType ? "game of Rumble Racing" : type == VersusType ? "versus match" : "arena match";
        }

        public sealed class Message
        {
            public byte Kind;
            public byte[] Settings;      // Recruit, Accept, Start
            public byte Value;           // Deny reason, Ready flag
            public byte[] MemberSlots;   // Start: session slots, recruiter first
            public byte[] MemberNumbers; // Start: player number of each (recruiter 0)
            public byte Round;           // Running
            public byte[] MemberClasses; // Running: 4 Ventus, 5 Aqua, 6 Terra
            public bool[] MemberPlaying; // Running: false = the seat is free
            public PlayerData[] Players; // Return: the sender (number 0xFF); ReturnGo: the others in the match
        }

        /// <summary>A player as the others' arenas set them up: from their handshake buffer (kind 4).</summary>
        public sealed class PlayerData
        {
            public byte Number, Class, Keyblade;
            public byte[] Deck;

            /// <summary>The command ids of the deck, empty places left out.</summary>
            public HashSet<ushort> Commands()
            {
                var ids = new HashSet<ushort>();
                for (int i = 0; Deck != null && i + 1 < Deck.Length; i += DeckEntryBytes)
                {
                    ushort id = (ushort)(Deck[i] | Deck[i + 1] << 8);
                    if (id != 0) ids.Add(id);
                }
                return ids;
            }
        }

        public static byte[] RecruitMessage(byte[] settings) { return WithSettings(Recruit, settings); }
        public static byte[] AcceptMessage(byte[] settings) { return WithSettings(Accept, settings); }
        public static byte[] Simple(byte kind) { return new[] { Tag, kind }; }
        public static byte[] DenyMessage(byte reason) { return new[] { Tag, Deny, reason }; }
        public static byte[] ReadyMessage(bool ready) { return new[] { Tag, Ready, (byte)(ready ? 1 : 0) }; }

        public static byte[] StartMessage(byte[] settings, IList<byte> slots, IList<byte> numbers)
        {
            CheckSettings(settings);
            int most = MostPlayers(settings);
            if (slots == null || numbers == null || slots.Count != numbers.Count || slots.Count < 1 || slots.Count > most)
                throw new ArgumentException("a match has 1 to " + most + " members, each with a number");
            var p = new byte[2 + SettingsBytes + 1 + 2 * slots.Count];
            p[0] = Tag;
            p[1] = Start;
            Buffer.BlockCopy(settings, 0, p, 2, SettingsBytes);
            p[2 + SettingsBytes] = (byte)slots.Count;
            for (int i = 0; i < slots.Count; i++)
            {
                p[3 + SettingsBytes + 2 * i] = slots[i];
                p[4 + SettingsBytes + 2 * i] = numbers[i];
            }
            return p;
        }

        public static byte[] RunningMessage(byte[] settings, byte round, IList<byte> slots, IList<byte> numbers, IList<byte> classes, IList<bool> playing)
        {
            CheckSettings(settings);
            int n = slots.Count;
            if (n < 1 || n > MaxMembers || numbers.Count != n || classes.Count != n || playing.Count != n) throw new ArgumentException("a match has 1 to " + MaxMembers + " members");
            var p = new List<byte> { Tag, Running };
            p.AddRange(settings);
            p.Add(round);
            p.Add((byte)n);
            for (int i = 0; i < n; i++) { p.Add(slots[i]); p.Add(numbers[i]); p.Add(classes[i]); p.Add((byte)(playing[i] ? 1 : 0)); }
            return p.ToArray();
        }

        public static byte[] ReturnMessage(byte cls, byte[] deck)
        {
            if (deck == null || deck.Length != DeckBytes) throw new ArgumentException("a deck is " + DeckBytes + " bytes");
            var p = new byte[3 + DeckBytes];
            p[0] = Tag; p[1] = Return; p[2] = cls;
            Buffer.BlockCopy(deck, 0, p, 3, DeckBytes);
            return p;
        }

        public static byte[] ReturnGoMessage(byte[] settings, IList<byte> slots, IList<byte> numbers, IList<PlayerData> others)
        {
            byte[] start = StartMessage(settings, slots, numbers); // the same head, checked there
            if (others == null || others.Count != slots.Count - 1) throw new ArgumentException("every other member's data is needed");
            var p = new List<byte>(start);
            p[1] = ReturnGo;
            foreach (PlayerData d in others)
            {
                if (d == null || d.Deck == null || d.Deck.Length != DeckBytes) throw new ArgumentException("a deck is " + DeckBytes + " bytes");
                p.Add(d.Number); p.Add(d.Class); p.Add(d.Keyblade);
                p.AddRange(d.Deck);
            }
            return p.ToArray();
        }

        public static byte[] SeatMessage(byte number, byte slot) { return new[] { Tag, Seat, number, slot }; }

        /// <summary>True if <paramref name="payload"/> is a match message (it starts with <see cref="Tag"/>).</summary>
        public static bool IsMatch(byte[] payload)
        {
            return payload != null && payload.Length >= 2 && payload[0] == Tag;
        }

        /// <summary>
        /// Reads a match message. False for anything else, anything short or long, and any value out of range:
        /// unknown kinds, a Start whose member count, slots or numbers could not have been sent by a recruiter.
        /// </summary>
        public static bool TryRead(byte[] payload, out Message message)
        {
            message = null;
            if (!IsMatch(payload)) return false;
            byte kind = payload[1];
            var m = new Message { Kind = kind };
            switch (kind)
            {
                case Recruit:
                case Accept:
                    if (payload.Length != 2 + SettingsBytes) return false;
                    m.Settings = Slice(payload, 2, SettingsBytes);
                    break;
                case RecruitEnd:
                case Join:
                case Leave:
                case Cancel:
                    if (payload.Length != 2) return false;
                    break;
                case Deny:
                    if (payload.Length != 3) return false;
                    m.Value = payload[2];
                    break;
                case Ready:
                    if (payload.Length != 3 || payload[2] > 1) return false;
                    m.Value = payload[2];
                    break;
                case Running:
                {
                    if (payload.Length < 4 + SettingsBytes) return false;
                    int n = payload[3 + SettingsBytes];
                    if (n < 1 || n > MaxMembers || payload.Length != 4 + SettingsBytes + 4 * n) return false;
                    m.Settings = Slice(payload, 2, SettingsBytes);
                    m.Round = payload[2 + SettingsBytes];
                    m.MemberSlots = new byte[n]; m.MemberNumbers = new byte[n]; m.MemberClasses = new byte[n]; m.MemberPlaying = new bool[n];
                    for (int i = 0; i < n; i++)
                    {
                        int at = 4 + SettingsBytes + 4 * i;
                        if (!AddMember(m, i, payload[at], payload[at + 1]) || !IsClass(payload[at + 2]) || payload[at + 3] > 1) return false;
                        m.MemberClasses[i] = payload[at + 2];
                        m.MemberPlaying[i] = payload[at + 3] == 1;
                    }
                    if (m.MemberNumbers[0] != 0) return false; // the host is listed first
                    break;
                }
                case Return:
                    if (payload.Length != 3 + DeckBytes || !IsClass(payload[2])) return false;
                    m.Players = new[] { new PlayerData { Number = 0xFF, Class = payload[2], Deck = Slice(payload, 3, DeckBytes) } };
                    break;
                case ReturnGo:
                {
                    if (payload.Length < 3 + SettingsBytes) return false;
                    int n = payload[2 + SettingsBytes];
                    if (n < 2 || n > MaxMembers || payload.Length != 3 + SettingsBytes + 2 * n + (n - 1) * PlayerDataBytes) return false;
                    m.Settings = Slice(payload, 2, SettingsBytes);
                    m.MemberSlots = new byte[n];
                    m.MemberNumbers = new byte[n];
                    for (int i = 0; i < n; i++)
                        if (!AddMember(m, i, payload[3 + SettingsBytes + 2 * i], payload[4 + SettingsBytes + 2 * i])) return false;
                    if (m.MemberNumbers[0] != 0) return false;
                    m.Players = new PlayerData[n - 1];
                    for (int i = 0; i < n - 1; i++)
                    {
                        int at = 3 + SettingsBytes + 2 * n + i * PlayerDataBytes;
                        var d = new PlayerData { Number = payload[at], Class = payload[at + 1], Keyblade = payload[at + 2], Deck = Slice(payload, at + 3, DeckBytes) };
                        if (Array.IndexOf(m.MemberNumbers, d.Number) < 0 || !IsClass(d.Class)) return false;
                        for (int j = 0; j < i; j++) if (m.Players[j].Number == d.Number) return false;
                        m.Players[i] = d;
                    }
                    break;
                }
                case Seat:
                    if (payload.Length != 4 || payload[2] >= MaxMembers || payload[3] >= MaxSessionSlots) return false;
                    m.MemberNumbers = new[] { payload[2] };
                    m.MemberSlots = new[] { payload[3] };
                    break;
                case Start:
                {
                    if (payload.Length < 3 + SettingsBytes) return false;
                    m.Settings = Slice(payload, 2, SettingsBytes);
                    int n = payload[2 + SettingsBytes], most = MostPlayers(m.Settings);
                    if (n < 1 || n > most || payload.Length != 3 + SettingsBytes + 2 * n) return false;
                    m.MemberSlots = new byte[n];
                    m.MemberNumbers = new byte[n];
                    for (int i = 0; i < n; i++)
                        if (!AddMember(m, i, payload[3 + SettingsBytes + 2 * i], payload[4 + SettingsBytes + 2 * i], most)) return false;
                    if (m.MemberNumbers[0] != 0) return false; // the recruiter is listed first, as player 0
                    break;
                }
                default:
                    return false;
            }
            message = m;
            return true;
        }

        /// <summary>Member <paramref name="i"/> of a roster; false for a slot or number out of range or already taken.</summary>
        private static bool AddMember(Message m, int i, byte slot, byte number, int most = MaxMembers)
        {
            if (slot >= MaxSessionSlots || number >= most) return false;
            for (int j = 0; j < i; j++)
                if (m.MemberSlots[j] == slot || m.MemberNumbers[j] == number) return false;
            m.MemberSlots[i] = slot;
            m.MemberNumbers[i] = number;
            return true;
        }

        /// <summary>A Mirage Arena class code: 4 Ventus, 5 Aqua, 6 Terra.</summary>
        public static bool IsClass(byte cls) { return cls >= 4 && cls <= 6; }

        /// <summary>
        /// True if <paramref name="settings"/> are ones a recruiter sends (MatchNet.BeginRecruiting): an arena match
        /// (type 1) for 2 or 3 players (+4; the recruiter raises the terminal's 1 to 3, the arena reads at most 3), a
        /// Command Board game (type 2) on one of the game's boards, for at most as many as it is made for, of one of its
        /// lengths, a race (type 3) of 2 to 6 on one of the game's courses over 1 to 9 laps, or versus (type 0) for 2 or 3
        /// with their own decks or 2 to 6 with preset ones, on one of its stages with one of its time limits.
        /// The match index (+5) picks one of the arena's 16 battles: the game reads two tables with it unchecked
        /// (docs/RE-NOTES.md §18). The other bytes (options and the rest) are the terminal's own, copied unchanged;
        /// no range is known for them, so any value a terminal can write is passed on.
        /// </summary>
        public static bool ValidSettings(byte[] settings)
        {
            if (settings == null || settings.Length != SettingsBytes) return false;
            if (settings[0] == BoardType)
                return settings[5] < BoardNames.Length && settings[6] < BoardLengths && settings[4] >= 2 && settings[4] <= BoardPlayers(settings[5]);
            if (settings[0] == RaceType)
                return settings[5] < CourseNames.Length && settings[6] < MostLaps && settings[4] >= FewestRacers && settings[4] <= MostRacers;
            if (settings[0] == VersusType)
                return settings[1] <= 1 && settings[2] <= 1 && settings[3] < VersusMinutes.Length && settings[4] >= 2 && settings[4] <= MostPlayers(settings) &&
                       settings[5] < VersusStages && settings[6] == 0 && settings[7] == 0;
            return settings[0] == ArenaType && settings[4] >= 2 && settings[4] <= MaxMembers && settings[5] < ArenaBattles;
        }

        /// <summary>
        /// True if a joiner may start with <paramref name="start"/>: its settings are valid and equal to the ones it
        /// was accepted with (<paramref name="accepted"/>), and it lists no more members than they allow.
        /// </summary>
        public static bool ValidStart(Message start, byte[] accepted)
        {
            if (start == null || start.Kind != Start || !ValidSettings(start.Settings) || accepted == null) return false;
            for (int i = 0; i < SettingsBytes; i++)
                if (i >= accepted.Length || start.Settings[i] != accepted[i]) return false;
            return start.MemberSlots != null && start.MemberSlots.Length <= start.Settings[4];
        }

        public static string KindName(byte kind)
        {
            switch (kind)
            {
                case Recruit: return "recruit";
                case RecruitEnd: return "recruit-end";
                case Join: return "join";
                case Accept: return "accept";
                case Deny: return "deny";
                case Ready: return "ready";
                case Leave: return "leave";
                case Start: return "start";
                case Cancel: return "cancel";
                case Running: return "running";
                case Return: return "return";
                case ReturnGo: return "return-go";
                case Seat: return "seat";
                default: return "kind " + kind;
            }
        }

        private static byte[] WithSettings(byte kind, byte[] settings)
        {
            CheckSettings(settings);
            var p = new byte[2 + SettingsBytes];
            p[0] = Tag;
            p[1] = kind;
            Buffer.BlockCopy(settings, 0, p, 2, SettingsBytes);
            return p;
        }

        private static void CheckSettings(byte[] settings)
        {
            if (settings == null || settings.Length != SettingsBytes) throw new ArgumentException("match settings are " + SettingsBytes + " bytes");
        }

        private static byte[] Slice(byte[] b, int offset, int count)
        {
            var r = new byte[count];
            Buffer.BlockCopy(b, offset, r, 0, count);
            return r;
        }
    }
}
