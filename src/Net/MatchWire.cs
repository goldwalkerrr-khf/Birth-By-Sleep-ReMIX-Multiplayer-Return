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

        public const byte DenyFull = 1, DenyNotRecruiting = 2, DenyBusy = 3;

        /// <summary>Match settings: lobby +0xB8..+0xBF (type, options, max players at +4, match index at +5...).</summary>
        public const int SettingsBytes = 8;
        /// <summary>The arena's battles, and the entries of the game's bonus challenge table (MABonusData.mbd).</summary>
        public const int ArenaBattles = 16;

        /// <summary>Players in one arena match: the match code reads net slots 1..2 only (three per match, as on PSP).</summary>
        public const int MaxMembers = 3;

        /// <summary>Session slots run 0..5 (<see cref="Session.MaxSlots"/>).</summary>
        public const int MaxSessionSlots = 6;

        /// <summary>The longest match message: a Start with <see cref="MaxMembers"/> members (17 bytes).</summary>
        public const int MaxMessageBytes = 3 + SettingsBytes + 2 * MaxMembers;

        /// <summary>settings[0] of an arena match, the only type recruited between players (terminal state 0xB).</summary>
        public const byte ArenaType = 1;

        public sealed class Message
        {
            public byte Kind;
            public byte[] Settings;      // Recruit, Accept, Start
            public byte Value;           // Deny reason, Ready flag
            public byte[] MemberSlots;   // Start: session slots, recruiter first
            public byte[] MemberNumbers; // Start: player number of each (recruiter 0)
        }

        public static byte[] RecruitMessage(byte[] settings) { return WithSettings(Recruit, settings); }
        public static byte[] AcceptMessage(byte[] settings) { return WithSettings(Accept, settings); }
        public static byte[] Simple(byte kind) { return new[] { Tag, kind }; }
        public static byte[] DenyMessage(byte reason) { return new[] { Tag, Deny, reason }; }
        public static byte[] ReadyMessage(bool ready) { return new[] { Tag, Ready, (byte)(ready ? 1 : 0) }; }

        public static byte[] StartMessage(byte[] settings, IList<byte> slots, IList<byte> numbers)
        {
            CheckSettings(settings);
            if (slots == null || numbers == null || slots.Count != numbers.Count || slots.Count < 1 || slots.Count > MaxMembers)
                throw new ArgumentException("a match has 1 to " + MaxMembers + " members, each with a number");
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
                case Start:
                {
                    if (payload.Length < 3 + SettingsBytes) return false;
                    int n = payload[2 + SettingsBytes];
                    if (n < 1 || n > MaxMembers || payload.Length != 3 + SettingsBytes + 2 * n) return false;
                    m.Settings = Slice(payload, 2, SettingsBytes);
                    m.MemberSlots = new byte[n];
                    m.MemberNumbers = new byte[n];
                    for (int i = 0; i < n; i++)
                    {
                        byte slot = payload[3 + SettingsBytes + 2 * i], number = payload[4 + SettingsBytes + 2 * i];
                        if (slot >= MaxSessionSlots || number >= MaxMembers) return false;
                        for (int j = 0; j < i; j++)
                            if (m.MemberSlots[j] == slot || m.MemberNumbers[j] == number) return false;
                        m.MemberSlots[i] = slot;
                        m.MemberNumbers[i] = number;
                    }
                    if (m.MemberNumbers[0] != 0) return false; // the recruiter is listed first, as player 0
                    break;
                }
                default:
                    return false;
            }
            message = m;
            return true;
        }

        /// <summary>
        /// True if <paramref name="settings"/> are ones a recruiter sends (MatchNet.BeginRecruiting): an arena match
        /// (type 1) for 2 or 3 players (+4; the recruiter raises the terminal's 1 to 3, the arena reads at most 3).
        /// The match index (+5) picks one of the arena's 16 battles: the game reads two tables with it unchecked
        /// (docs/RE-NOTES.md §18). The other bytes (options and the rest) are the terminal's own, copied unchanged;
        /// no range is known for them, so any value a terminal can write is passed on.
        /// </summary>
        public static bool ValidSettings(byte[] settings)
        {
            if (settings == null || settings.Length != SettingsBytes) return false;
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
