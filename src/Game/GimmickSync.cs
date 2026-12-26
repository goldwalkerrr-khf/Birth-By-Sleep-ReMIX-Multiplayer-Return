using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// The things on a stage that every player should see alike (docs/RE-NOTES.md §27): crates that break and come back, balls to
    /// ride on, panels that give a shock.
    ///
    /// The PC kept how the games tell each other about them (records in channel A at +0x168 and +0x388) and lost the two things
    /// it starts from. Their factory's handle function returns 0 like the enemies' one did (<see cref="EnemySync"/>), so
    /// nothing was ever told. And the PSP made the host's copy of each the master as it was set up (0x08A1E79C): only a master goes on
    /// from one state to the next, the others follow. Without one a broken crate was gone for good and never held anything.
    ///
    /// The number of a gimmick is its place in the stage's layout file, the same in every game. Those a script calls in have
    /// no place there; they stay as they were, each game with its own. Outside network matches nothing changes.
    /// </summary>
    public static unsafe class GimmickSync
    {
        private const long RvaHandleStub = 0x306DD0; // gimmick factory vfunc 0x18 (vtable 0x1406444A8)
        private const int Category = 0x28;
        private const int GimmickFlags = 0x200;
        private const uint Master = 0x400000;        // bit 21 next to it: the script wants it shared (Gimmick.EnableNetwork)

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint HandleFn(IntPtr factory, IntPtr gimmick, IntPtr name);
        private static HandleFn _callback;           // kept alive for the patched stub
        private static int _count, _without;
        private static bool _failed;

        public static bool Installed { get; private set; }

        public static void Install()
        {
            Verify(0x306DD0, "33 C0 C3 CC CC CC CC CC CC CC CC CC CC CC CC CC"); // the stub and its padding
            _callback = HandleFor;
            long callback = Marshal.GetFunctionPointerForDelegate(_callback).ToInt64();
            CodePatch.Install("gimmick network handles (PSP)", RvaHandleStub, "33 C0 C3 CC CC", cave =>
            {
                // rcx = the factory, rdx = the new gimmick, r8 = its name; eax = the handle (0 = none)
                var b = new List<byte> { 0x48, 0xB8 };
                b.AddRange(BitConverter.GetBytes(callback)); // mov rax, HandleFor
                b.AddRange(new byte[] { 0xFF, 0xE0 });       // jmp rax: it returns to the factory
                return b.ToArray();
            });
            Installed = true;
        }

        /// <summary>The factory asks for a new gimmick's network handle (game thread, once per gimmick, before its script starts).</summary>
        private static uint HandleFor(IntPtr factory, IntPtr gimmick, IntPtr name)
        {
            try
            {
                if (gimmick == IntPtr.Zero || !MatchNet.Active || MatchNet.HasOwnNetcode || *(int*)Native.Rva(NetPlayers.RvaNetGameFlag) == 0 || !EnemySync.HasTable()) return 0;
                byte* g = (byte*)gimmick;
                int objects, place = EnemySync.PlaceOf(g, out objects);
                if (place < 0) { _without++; return 0; }
                if (NetLib.GameMaster != 0) *(uint*)(g + GimmickFlags) |= Master;
                _count++;
                return EnemySync.Handle(*(int*)Native.Rva(NetLib.RvaPlayerWords), *(int*)(g + Category), EnemySync.LayoutIndex(NameBits((byte*)name), objects, place));
            }
            catch (Exception ex)
            {
                if (!_failed) Log.Error("GimmickSync: no handle for a gimmick (further ones are not logged)", ex);
                _failed = true;
                return 0;
            }
        }

        /// <summary>
        /// Six bits of a gimmick's name ("g15vs00"), where an enemy's handle has the round: a stage can have two layouts of the same
        /// size loaded, and what is at the same place in both is something else.
        /// </summary>
        internal static int NameBits(byte* name)
        {
            uint h = 0;
            for (int i = 0; name != null && i < 16 && name[i] != 0; i++) h = h * 31 + name[i];
            return (int)((h ^ h >> 6 ^ h >> 12) & 0x3F);
        }

        /// <summary>A match begins, or is over.</summary>
        public static void Reset(string why)
        {
            if (_count + _without != 0) Log.Info("GimmickSync: " + _count + " gimmicks had network handles, " + _without + " more have no place in a layout (" + why + ")");
            _count = _without = 0;
            _failed = false;
        }

        private static void Verify(long rva, string expected)
        {
            string[] want = expected.Split(' ');
            byte* p = (byte*)Native.Rva(rva);
            for (int i = 0; i < want.Length; i++)
                if (p[i] != Convert.ToByte(want[i], 16)) throw new InvalidOperationException("code at RVA 0x" + rva.ToString("X") + " does not match");
        }
    }
}
