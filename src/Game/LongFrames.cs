using System.Collections.Generic;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// Keeps one long frame from turning into a frozen game (docs/RE-NOTES.md §21).
    ///
    /// The mover of the other players (sub_14026FF90) sets a velocity of (received position - own position) / budget,
    /// and the transform then applies it for the length of the frame, which the game counts as up to 6 normal ones. With
    /// a budget shorter than the frame the player lands beyond the target, further off than before, and every further
    /// long frame multiplies the distance by up to 5. Such a body has "moved" millions of units, and the game's test of
    /// bodies against each other (sub_1402015D0) walks that way in steps of the body's radius: seconds for one frame,
    /// which keeps the frames long (2026-12-24, ninth test: frames of 2.8 s and 15 s in the second copy, and after 10 s
    /// without a packet the other player's arena counted it as gone).
    ///
    /// Two repairs: the mover never goes further than the target, however long the frame; and the walk takes at most as
    /// many steps as the game allows itself for the same walk through the map.
    /// </summary>
    public static class LongFrames
    {
        /// <summary>The game's own limit for a body's walk through the map (0x1401FB0CE: cmp edi, 0x64).</summary>
        public const int MostSteps = 100;

        public static void Install()
        {
            // movsd xmm3, [rbx+0x760]: xmm2 = share of the way, rbx = player, xmm6 = 1
            CodePatch.Install("other players never overshoot in a long frame", 0x2701A0, "F2 0F 10 9B 60 07 00 00", cave => MoverCode());
            // cvttss2si esi, xmm1 | inc esi: the steps of sub_1402015D0
            CodePatch.Install("bodies: at most " + MostSteps + " steps (1 of 2)", 0x2016F1, "F3 0F 2C F1 FF C6", cave => StepsCode(false));
            // cvttss2si ebx, xmm1 | inc ebx: the same walk against the bodies with flag 0x400
            CodePatch.Install("bodies: at most " + MostSteps + " steps (2 of 2)", 0x1FEDF9, "F3 0F 2C D9 FF C3", cave => StepsCode(true));
        }

        /// <summary>
        /// xmm2 (the share of the way to cover) = min(xmm2, 1 / frame time): the velocity is applied for the whole frame,
        /// so the player ends at the target at the furthest. Frames of normal length or shorter are as before.
        /// </summary>
        public static byte[] MoverCode()
        {
            var b = new List<byte>();
            b.AddRange(new byte[] { 0xF3, 0x0F, 0x10, 0x43, 0x20 });                   // movss xmm0, [rbx+0x20]  ; the object's frame time
            b.AddRange(new byte[] { 0x0F, 0x2F, 0xC6 });                               // comiss xmm0, xmm6       ; 1.0
            b.AddRange(new byte[] { 0x76, 0x0B });                                     // jbe done                ; also when it is no number
            b.AddRange(new byte[] { 0x0F, 0x28, 0xCE });                               // movaps xmm1, xmm6
            b.AddRange(new byte[] { 0xF3, 0x0F, 0x5E, 0xC8 });                         // divss xmm1, xmm0
            b.AddRange(new byte[] { 0xF3, 0x0F, 0x5D, 0xD1 });                         // minss xmm2, xmm1
            b.AddRange(new byte[] { 0xF2, 0x0F, 0x10, 0x9B, 0x60, 0x07, 0x00, 0x00 }); // done: the replaced movsd xmm3, [rbx+0x760]
            return b.ToArray();
        }

        /// <summary>
        /// The replaced "steps = (int)(distance / radius) + 1", at most <see cref="MostSteps"/>. The walk still ends at
        /// the body's new place, in longer steps. A count below 1 (a distance beyond int) goes no way at all, as before.
        /// </summary>
        public static byte[] StepsCode(bool ebx)
        {
            var b = new List<byte>();
            b.AddRange(new byte[] { 0xF3, 0x0F, 0x2C, (byte)(ebx ? 0xD9 : 0xF1) });    // cvttss2si steps, xmm1
            b.AddRange(new byte[] { 0xFF, (byte)(ebx ? 0xC3 : 0xC6) });                // inc steps
            b.AddRange(new byte[] { 0x83, (byte)(ebx ? 0xFB : 0xFE), MostSteps });     // cmp steps, 100
            b.AddRange(new byte[] { 0x7E, 0x05 });                                     // jle done
            b.Add((byte)(ebx ? 0xBB : 0xBE));                                          // mov steps, 100
            b.AddRange(new byte[] { MostSteps, 0, 0, 0 });
            return b.ToArray();
        }
    }
}
