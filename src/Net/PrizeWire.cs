using System;
using System.Collections.Generic;

namespace MirageNet.Net
{
    /// <summary>
    /// The command prizes of a versus match, which every player sees and only one gets (docs/RE-NOTES.md §27). They travel as
    /// reliable session events. The player whose game dropped a prize tells the others that it is there, and later who picked
    /// it up; both in one order, so nobody hears of a pick-up before the prize.
    ///
    /// Layout: [Tag][fight][n][n x drop][m][m x take]
    /// drop: [id 2][command 2][position 3 x 2][velocity 3 x 2]    take: [id 2][player number, or Nobody]
    /// Pure data, so it is unit-tested (tests/PrizeTests.cs).
    /// </summary>
    public static class PrizeWire
    {
        public const byte Tag = 0x50; // 'P': other event users pick another first byte (MatchWire.Tag is 'M')

        /// <summary>A take by nobody: the prize is gone from its owner's game.</summary>
        public const byte Nobody = 0xFF;

        /// <summary>Drops, and takes, in one message. A knock-out drops eight at once.</summary>
        public const int Most = 16;

        /// <summary>Rows in the game's command table (0x140814900).</summary>
        public const int Commands = 0x27B;

        private const int DropBytes = 16, TakeBytes = 3, HeadBytes = 3;
        public const int MaxBytes = HeadBytes + Most * DropBytes + 1 + Most * TakeBytes;
        private const float PositionScale = 100f, VelocityScale = 1000f;

        public struct Drop
        {
            /// <summary>The number of the player whose game dropped it in the upper byte, a count in the lower one.</summary>
            public ushort Id;
            public ushort Command;
            public float X, Y, Z;
            public float SpeedX, SpeedY, SpeedZ; // a frame
        }

        public struct Take
        {
            public ushort Id;
            public byte Player;
        }

        public sealed class Message
        {
            /// <summary>Which fight of this versus match it is about: a match can have several, and nobody ends one in the same moment.</summary>
            public byte Fight;
            public readonly List<Drop> Drops = new List<Drop>();
            public readonly List<Take> Takes = new List<Take>();

            public bool IsEmpty { get { return Drops.Count == 0 && Takes.Count == 0; } }
        }

        /// <summary>The number of the player whose game dropped the prize with this id.</summary>
        public static byte OwnerOf(ushort id) { return (byte)(id >> 8); }

        public static byte[] Write(Message m)
        {
            if (m.Drops.Count > Most || m.Takes.Count > Most) throw new ArgumentException("at most " + Most + " of each in one message");
            var b = new List<byte>(HeadBytes + m.Drops.Count * DropBytes + 1 + m.Takes.Count * TakeBytes) { Tag, m.Fight, (byte)m.Drops.Count };
            foreach (Drop d in m.Drops)
            {
                Add16(b, d.Id);
                Add16(b, d.Command);
                Add16(b, Fixed(d.X, PositionScale)); Add16(b, Fixed(d.Y, PositionScale)); Add16(b, Fixed(d.Z, PositionScale));
                Add16(b, Fixed(d.SpeedX, VelocityScale)); Add16(b, Fixed(d.SpeedY, VelocityScale)); Add16(b, Fixed(d.SpeedZ, VelocityScale));
            }
            b.Add((byte)m.Takes.Count);
            foreach (Take t in m.Takes)
            {
                Add16(b, t.Id);
                b.Add(t.Player);
            }
            return b.ToArray();
        }

        /// <summary>
        /// Reads a message. False for anything else, anything short or long, an empty one, and any value out of range: a command
        /// the game has no row for, or a player number no match has.
        /// </summary>
        public static bool TryRead(byte[] p, out Message message)
        {
            message = null;
            if (p == null || p.Length < HeadBytes + 1 || p.Length > MaxBytes || p[0] != Tag) return false;
            int drops = p[2], at = HeadBytes + drops * DropBytes;
            if (drops > Most || p.Length < at + 1) return false;
            int takes = p[at];
            if (takes > Most || drops + takes == 0 || p.Length != at + 1 + takes * TakeBytes) return false;
            var m = new Message { Fight = p[1] };
            for (int i = 0, o = HeadBytes; i < drops; i++, o += DropBytes)
            {
                var d = new Drop
                {
                    Id = Read16(p, o), Command = Read16(p, o + 2),
                    X = (short)Read16(p, o + 4) / PositionScale, Y = (short)Read16(p, o + 6) / PositionScale, Z = (short)Read16(p, o + 8) / PositionScale,
                    SpeedX = (short)Read16(p, o + 10) / VelocityScale, SpeedY = (short)Read16(p, o + 12) / VelocityScale, SpeedZ = (short)Read16(p, o + 14) / VelocityScale,
                };
                if (OwnerOf(d.Id) >= MatchWire.MostMembers || d.Command == 0 || d.Command >= Commands) return false;
                m.Drops.Add(d);
            }
            for (int i = 0, o = at + 1; i < takes; i++, o += TakeBytes)
            {
                var t = new Take { Id = Read16(p, o), Player = p[o + 2] };
                if (OwnerOf(t.Id) >= MatchWire.MostMembers || (t.Player >= MatchWire.MostMembers && t.Player != Nobody)) return false;
                m.Takes.Add(t);
            }
            message = m;
            return true;
        }

        private static ushort Fixed(float v, float scale)
        {
            if (float.IsNaN(v)) return 0;
            return (ushort)(short)Math.Max(short.MinValue, Math.Min(short.MaxValue, Math.Round(v * scale)));
        }

        private static void Add16(List<byte> b, ushort v) { b.Add((byte)v); b.Add((byte)(v >> 8)); }
        private static ushort Read16(byte[] p, int at) { return (ushort)(p[at] | p[at + 1] << 8); }
    }
}
