using System;
using System.Collections.Generic;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// Room in the game's resource memory for what the other players bring (docs/RE-NOTES.md §20).
    ///
    /// The game keeps loaded files in one static block (0x14086A440, 136 MB) that is cut into pools by resource group
    /// (sub_14011C8C0). A map load sets the sizes of pools 3 (Command Styles) and 4 (keyblade changes) with
    /// sub_14011C1E0, the placement pass (sub_14011B9A0) lays all pools out, and from then on no pool can grow: a file
    /// that does not fit gets no address and the loader writes to a garbage one. The PSP also set aside pools 5..10 in
    /// the Mirage Arena lobby and 11..13 in the arena, one per player for their keyblade and Command Style; the PC
    /// kept those group numbers but not the pools, so anything loaded there crashed the loader thread (sixth test,
    /// 2026-12-22).
    ///
    /// In the Mirage Arena MirageNet sets aside what it needs when the game sets its own sizes: a larger pool 3, so
    /// everyone's styles fit at once (all of them together are about 5 MB), pool 5 for the other players' keyblades and
    /// pool 6 for their characters. About 110 MB of the block are free there. Other worlds are left as they are.
    /// </summary>
    public static unsafe class ResourceRoom
    {
        public const int StylePool = 3, KeybladePool = 5, CharacterPool = 6;
        public const int StyleBytes = 0x800000, KeybladeBytes = 0x180000, CharacterBytes = 0x200000;

        /// <summary>The first and last group of pool 5 and the first of pool 6 (the PC game never uses them).</summary>
        public const int KeybladeGroup = 0x145A, LastKeybladeGroup = 0x1463, CharacterGroup = 0x1464;

        /// <summary>
        /// The game keeps track of at most 0x3FF loaded files (sub_140118460) and fails to load more. An arena match
        /// has about 580; nothing extra is kept or loaded beyond this many, so the rest stays for the game itself.
        /// </summary>
        public const int MostFiles = 850;
        private const long RvaManager = 0x8F7DC10;   // the resource manager; +0x50: files it keeps track of

        private const long RvaBases = 0x8A6A440;     // byte*[17]: each pool's start, set by the placement pass
        private const long RvaSizes = 0x8A6A4D0;     // long[17]: each pool's size
        private const long RvaWorld = 0x818120;      // byte: the world being loaded
        private const byte MirageArena = 0x0F;

        public static bool Installed { get; private set; }

        public static void Install()
        {
            long sizes = Native.Rva(RvaSizes).ToInt64(), world = Native.Rva(RvaWorld).ToInt64();
            // sub_1400E3F20(pool, bytes), called only by sub_14011C1E0
            CodePatch.Install("resource pools for the other players (PSP pools 5-13)", 0x0E3F20, "83 F9 11 73 0D",
                cave => SetSizeCode(sizes, world));
            Installed = true;
        }

        /// <summary>
        /// sub_1400E3F20 again, and in the Mirage Arena pool 3 gets its larger size, and pools 5 and 6 theirs along with
        /// pool 4 (the last one the game sets).
        /// </summary>
        internal static byte[] SetSizeCode(long sizes, long world)
        {
            var b = new List<byte>();
            b.AddRange(new byte[] { 0x83, 0xF9, 0x11 });                    // cmp ecx, 17
            b.AddRange(new byte[] { 0x73, 0x42 });                          // jae done
            b.AddRange(new byte[] { 0x8B, 0xC1 });                          // mov eax, ecx
            b.AddRange(new byte[] { 0x49, 0xBA }); b.AddRange(BitConverter.GetBytes(sizes)); // mov r10, &sizes
            b.AddRange(new byte[] { 0x49, 0x89, 0x14, 0xC2 });              // mov [r10 + rax*8], rdx
            b.AddRange(new byte[] { 0x49, 0xBB }); b.AddRange(BitConverter.GetBytes(world)); // mov r11, &world
            b.AddRange(new byte[] { 0x41, 0x80, 0x3B, MirageArena });       // cmp byte [r11], 0x0F
            b.AddRange(new byte[] { 0x75, 0x22 });                          // jne done
            b.AddRange(new byte[] { 0x83, 0xF9, 0x03 });                    // cmp ecx, 3
            b.AddRange(new byte[] { 0x75, 0x08 });                          // jne not3
            b.AddRange(SetPool(StylePool, StyleBytes));                     // mov qword [r10 + 3*8], StyleBytes
            b.AddRange(new byte[] { 0x83, 0xF9, 0x04 });                    // not3: cmp ecx, 4
            b.AddRange(new byte[] { 0x75, 0x10 });                          // jne done
            b.AddRange(SetPool(KeybladePool, KeybladeBytes));
            b.AddRange(SetPool(CharacterPool, CharacterBytes));
            b.Add(0xC3);                                                    // done: ret
            return b.ToArray();
        }

        private static byte[] SetPool(int pool, int bytes)
        {
            byte[] n = BitConverter.GetBytes(bytes);
            return new byte[] { 0x49, 0xC7, 0x42, (byte)(pool * 8), n[0], n[1], n[2], n[3] }; // mov qword [r10 + pool*8], imm32
        }

        /// <summary>Files the game has loaded.</summary>
        public static long FilesLoaded
        {
            get
            {
                byte* manager = *(byte**)Native.Rva(RvaManager);
                return manager == null ? 0 : *(long*)(manager + 0x50);
            }
        }

        /// <summary>
        /// Whether the map that is loaded has <paramref name="pool"/> with the size set above, and the game can keep track
        /// of more files. False in other worlds, and until the map's memory is laid out.
        /// </summary>
        public static bool Has(int pool, int bytes)
        {
            if (!Installed || FilesLoaded >= MostFiles) return false;
            return Fits((long*)Native.Rva(RvaBases), (long*)Native.Rva(RvaSizes), pool, bytes);
        }

        /// <summary><see cref="Has"/> on the two tables: the size is set and the next pool starts behind it.</summary>
        internal static bool Fits(long* bases, long* sizes, int pool, int bytes)
        {
            return bases[pool] != 0 && sizes[pool] >= bytes && bases[pool + 1] - bases[pool] >= bytes;
        }
    }
}
