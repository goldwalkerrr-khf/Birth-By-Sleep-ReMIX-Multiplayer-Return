using System;
using System.Collections.Generic;

namespace MirageNet.Net
{
    /// <summary>
    /// What a player's own game shows of them that its network code never passed on (docs/RE-NOTES.md §23): the effects
    /// of finishers, D-Links and Shotlocks, and how far their body is faded out. One message per frame while there is
    /// something to tell, always with everything that is there at the moment, so a lost one does no harm.
    ///
    /// Layout: [sequence 2][opacity][size][n][n x effect]
    /// effect: [id][file][number][kind][age][bits]([node])[position 6]([turn 8])([scale 6])([colour 4])([fade])
    /// Pure data, so it is unit-tested (tests/EffectTests.cs).
    /// </summary>
    public static class EffectWire
    {
        /// <summary>Effects in one message. The most any move makes at a time is 17.</summary>
        public const int MaxEffects = 32;

        /// <summary>The longest message: every effect with every part.</summary>
        public const int MaxBytes = HeadBytes + MaxEffects * MaxEffectBytes;
        private const int HeadBytes = 5, MaxEffectBytes = 6 + 1 + 6 + 8 + 6 + 4 + 1;

        /// <summary>
        /// The effect files these can come from; a message names one by its place here, so nothing else can be asked for.
        /// Command Styles (p_st), D-Links (p_dl, b11ex), Shotlocks (p_sl, p_so, p_ss) and single commands. New ones go to
        /// the end: both players have the same build, but logs name them by number.
        /// </summary>
        public static readonly string[] Files =
        {
            "p_st_20_rmr", "p_st_13_gsd",
            "p_dl_do0_00", "p_dl_do1_00", "p_dl_go0_00", "p_dl_go1_00", "p_dl_cd0_00", "p_dl_cd1_00", "p_dl_ma0_00",
            "p_dl_ma1_00", "p_dl_pe0_00", "p_dl_pe1_00", "p_dl_pt1_00", "p_dl_st1_00", "p_dl_te1_00", "b11ex00",
            "p_sl_com_00", "p_sl_stb_00", "p_sl_rag_00", "p_sl_fls_00", "p_sl_chg_00", "p_so_sts_00", "p_so_bib_00",
            "p_so_psp_00", "p_ss_ult_00",
            "p_ju_car_00", "p_cl_mgb_00", "p_cl_bsl_00", "e_ex210", "B20cd00", "n04yt_000",
        };

        /// <summary>The place of a file in <see cref="Files"/>, or -1.</summary>
        public static int FileIndex(string name) { return Array.IndexOf(Files, name); }

        /// <summary>The game keeps what it pauses as a bit per kind.</summary>
        private const int Kinds = 32;

        private const byte Attached = 1, Turned = 2, Scaled = 4, Coloured = 8, Ending = 16, Gone = 32, AllBits = 63;

        /// <summary>One effect as it is this frame.</summary>
        public struct Effect
        {
            /// <summary>Counts up with every effect the sender makes; free again once the effect is out of the messages.</summary>
            public byte Id;
            public byte File;      // place in Files
            public byte Number;    // of the effect in its file
            public byte Kind;      // what the game made it as (1: a player's; the game pauses effects by kind)
            public byte Age;       // frames since it was made, at most 255
            /// <summary>It moves with this node of the player's skeleton, and the place below is relative to that; else in the world.</summary>
            public bool IsAttached;
            public byte Node;
            /// <summary>Told to end: at once with its particles running out (<see cref="Fade"/> 0) or fading over so many frames.</summary>
            public bool IsEnding;
            public byte Fade;
            /// <summary>It does not exist any more in the sender's game (only told while it is young: it may be news).</summary>
            public bool IsGone;
            public float X, Y, Z;
            public float TurnX, TurnY, TurnZ, TurnW;   // quaternion; 0, 0, 0, 1 is no turn
            public float ScaleX, ScaleY, ScaleZ;
            public float Red, Green, Blue, Alpha;      // 1 is the effect's own colour; up to 4 times as bright

            /// <summary>An effect with nothing special about it.</summary>
            public static Effect Plain()
            {
                var e = new Effect();
                e.TurnW = e.ScaleX = e.ScaleY = e.ScaleZ = e.Red = e.Green = e.Blue = e.Alpha = 1f;
                return e;
            }

            /// <summary>Same place, size and colour, as far as a message can tell.</summary>
            public bool LooksLike(Effect o)
            {
                return Fixed(X, 100f) == Fixed(o.X, 100f) && Fixed(Y, 100f) == Fixed(o.Y, 100f) && Fixed(Z, 100f) == Fixed(o.Z, 100f) &&
                    Fixed(TurnX, 32767f) == Fixed(o.TurnX, 32767f) && Fixed(TurnY, 32767f) == Fixed(o.TurnY, 32767f) &&
                    Fixed(TurnZ, 32767f) == Fixed(o.TurnZ, 32767f) && Fixed(TurnW, 32767f) == Fixed(o.TurnW, 32767f) &&
                    Fixed(ScaleX, 100f) == Fixed(o.ScaleX, 100f) && Fixed(ScaleY, 100f) == Fixed(o.ScaleY, 100f) && Fixed(ScaleZ, 100f) == Fixed(o.ScaleZ, 100f) &&
                    Shade(Red) == Shade(o.Red) && Shade(Green) == Shade(o.Green) && Shade(Blue) == Shade(o.Blue) && Shade(Alpha) == Shade(o.Alpha);
            }
        }

        public sealed class Message
        {
            /// <summary>Counts up with every message; an older one than the last is not used.</summary>
            public ushort Sequence;
            /// <summary>How visible the body is: 255 as usual, 0 gone.</summary>
            public byte Opacity = 255;
            /// <summary>The body's size in percent (a vanishing player grows a little), 100 as usual.</summary>
            public byte Size = 100;
            public readonly List<Effect> Effects = new List<Effect>();
        }

        public static byte[] Write(Message m)
        {
            int n = Math.Min(m.Effects.Count, MaxEffects);
            var b = new List<byte>(HeadBytes + n * 24);
            Add16(b, m.Sequence);
            b.Add(m.Opacity);
            b.Add(m.Size);
            b.Add((byte)n);
            for (int i = 0; i < n; i++)
            {
                Effect e = m.Effects[i];
                short tx = Fixed(e.TurnX, 32767f), ty = Fixed(e.TurnY, 32767f), tz = Fixed(e.TurnZ, 32767f), tw = Fixed(e.TurnW, 32767f);
                short sx = Fixed(e.ScaleX, 100f), sy = Fixed(e.ScaleY, 100f), sz = Fixed(e.ScaleZ, 100f);
                byte red = Shade(e.Red), green = Shade(e.Green), blue = Shade(e.Blue), alpha = Shade(e.Alpha);
                byte bits = 0;
                if (e.IsAttached) bits |= Attached;
                if (tx != 0 || ty != 0 || tz != 0) bits |= Turned;
                if (sx != 100 || sy != 100 || sz != 100) bits |= Scaled;
                if (red != NoShade || green != NoShade || blue != NoShade || alpha != NoShade) bits |= Coloured;
                if (e.IsEnding) bits |= Ending;
                if (e.IsGone) bits |= Gone;
                b.Add(e.Id); b.Add(e.File); b.Add(e.Number); b.Add(e.Kind); b.Add(e.Age); b.Add(bits);
                if (e.IsAttached) b.Add(e.Node);
                Add16(b, Fixed(e.X, 100f)); Add16(b, Fixed(e.Y, 100f)); Add16(b, Fixed(e.Z, 100f));
                if ((bits & Turned) != 0) { Add16(b, tx); Add16(b, ty); Add16(b, tz); Add16(b, tw); }
                if ((bits & Scaled) != 0) { Add16(b, sx); Add16(b, sy); Add16(b, sz); }
                if ((bits & Coloured) != 0) { b.Add(red); b.Add(green); b.Add(blue); b.Add(alpha); }
                if (e.IsEnding) b.Add(e.Fade);
            }
            return b.ToArray();
        }

        /// <summary>
        /// Reads a message from <paramref name="offset"/> to the end. False for anything short or long, unknown files, kinds
        /// or bits, more effects than fit, or an id used twice: no sender writes that.
        /// </summary>
        public static bool TryRead(byte[] p, int offset, out Message message)
        {
            message = null;
            if (p == null || offset < 0 || p.Length - offset < HeadBytes) return false;
            var m = new Message { Sequence = (ushort)Get16(p, offset), Opacity = p[offset + 2], Size = p[offset + 3] };
            int n = p[offset + 4], at = offset + HeadBytes;
            if (n > MaxEffects) return false;
            var ids = new HashSet<byte>();
            for (int i = 0; i < n; i++)
            {
                if (p.Length - at < 6) return false;
                Effect e = Effect.Plain();
                e.Id = p[at]; e.File = p[at + 1]; e.Number = p[at + 2]; e.Kind = p[at + 3]; e.Age = p[at + 4];
                byte bits = p[at + 5];
                at += 6;
                if (e.File >= Files.Length || e.Kind >= Kinds || (bits & ~AllBits) != 0 || !ids.Add(e.Id)) return false;
                e.IsAttached = (bits & Attached) != 0;
                e.IsEnding = (bits & Ending) != 0;
                e.IsGone = (bits & Gone) != 0;
                int need = (e.IsAttached ? 1 : 0) + 6 + ((bits & Turned) != 0 ? 8 : 0) + ((bits & Scaled) != 0 ? 6 : 0) +
                           ((bits & Coloured) != 0 ? 4 : 0) + (e.IsEnding ? 1 : 0);
                if (p.Length - at < need) return false;
                if (e.IsAttached) e.Node = p[at++];
                e.X = Get16(p, at) / 100f; e.Y = Get16(p, at + 2) / 100f; e.Z = Get16(p, at + 4) / 100f;
                at += 6;
                if ((bits & Turned) != 0)
                {
                    e.TurnX = Get16(p, at) / 32767f; e.TurnY = Get16(p, at + 2) / 32767f;
                    e.TurnZ = Get16(p, at + 4) / 32767f; e.TurnW = Get16(p, at + 6) / 32767f;
                    at += 8;
                }
                if ((bits & Scaled) != 0)
                {
                    e.ScaleX = Get16(p, at) / 100f; e.ScaleY = Get16(p, at + 2) / 100f; e.ScaleZ = Get16(p, at + 4) / 100f;
                    at += 6;
                }
                if ((bits & Coloured) != 0)
                {
                    e.Red = p[at] / (float)NoShade; e.Green = p[at + 1] / (float)NoShade;
                    e.Blue = p[at + 2] / (float)NoShade; e.Alpha = p[at + 3] / (float)NoShade;
                    at += 4;
                }
                if (e.IsEnding) e.Fade = p[at++];
                m.Effects.Add(e);
            }
            if (at != p.Length) return false;
            message = m;
            return true;
        }

        /// <summary>True if <paramref name="sequence"/> comes after <paramref name="last"/>, also across the turn at 65536.</summary>
        public static bool IsNewer(ushort sequence, ushort last) { return (short)(sequence - last) > 0; }

        private const byte NoShade = 64; // a colour's 1.0

        private static byte Shade(float v)
        {
            if (float.IsNaN(v) || v <= 0f) return 0;
            return v >= 255f / NoShade ? (byte)255 : (byte)(v * NoShade + 0.5f);
        }

        private static short Fixed(float v, float by)
        {
            v *= by;
            if (float.IsNaN(v)) return 0;
            if (v >= short.MaxValue) return short.MaxValue;
            if (v <= -short.MaxValue) return -short.MaxValue;
            return (short)Math.Round(v);
        }

        private static void Add16(List<byte> b, int v) { b.Add((byte)v); b.Add((byte)(v >> 8)); }
        private static short Get16(byte[] p, int at) { return (short)(p[at] | p[at + 1] << 8); }
    }
}
