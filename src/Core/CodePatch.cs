using System;
using System.Collections.Generic;

namespace MirageNet.Core
{
    /// <summary>
    /// Small, verified code patches: the original bytes at the patch site are checked first (any mismatch aborts
    /// the patch), the site is replaced with "jmp cave" (+ NOP padding), and the cave runs replacement code then
    /// jumps back. Caves are allocated within ±1.5 GB of the game so 5-byte relative jumps reach them.
    /// </summary>
    public static unsafe class CodePatch
    {
        private sealed class Applied
        {
            public string Name;
            public IntPtr Site;
            public byte[] Original;
        }

        private static readonly List<Applied> Patches = new List<Applied>();
        private static IntPtr _caveBlock;
        private static int _caveUsed;
        private const int CaveBlockSize = 0x10000;
        private const int PatchCaveBytes = 192; // for each Install: its body and the jump back

        public static int Count { get { return Patches.Count; } }

        /// <summary>
        /// Patches <paramref name="expected"/>.Length bytes at <paramref name="rva"/>.
        /// <paramref name="buildBody"/> receives the cave address and returns the cave code (without the jump back).
        /// </summary>
        public static void Install(string name, long rva, byte[] expected, Func<long, byte[]> buildBody)
        {
            if (expected.Length < 5) throw new ArgumentException("a patch site needs at least 5 bytes");
            IntPtr site = Native.Rva(rva);
            byte* p = (byte*)site;
            for (int i = 0; i < expected.Length; i++)
            {
                if (p[i] != expected[i])
                    throw new InvalidOperationException(string.Format("{0}: unexpected bytes at RVA 0x{1:X} (offset {2}); patch not applied", name, rva, i));
            }

            long cave = AllocateCave(PatchCaveBytes);
            byte[] body = buildBody(cave);
            if (body.Length + 5 > PatchCaveBytes) throw new InvalidOperationException(name + ": the patch code does not fit its cave");
            long back = site.ToInt64() + expected.Length;
            var code = new byte[body.Length + 5];
            Buffer.BlockCopy(body, 0, code, 0, body.Length);
            code[body.Length] = 0xE9;
            WriteRel32(code, body.Length + 1, cave + body.Length + 5, back);
            fixed (byte* src = code)
            {
                for (int i = 0; i < code.Length; i++) ((byte*)cave)[i] = src[i];
            }

            var original = new byte[expected.Length];
            for (int i = 0; i < original.Length; i++) original[i] = p[i];

            var jump = new byte[expected.Length];
            jump[0] = 0xE9;
            WriteRel32(jump, 1, site.ToInt64() + 5, cave);
            for (int i = 5; i < jump.Length; i++) jump[i] = 0x90;
            WriteCode(site, jump);
            Patches.Add(new Applied { Name = name, Site = site, Original = original });
            Log.Info(string.Format("Code patch '{0}' applied at RVA 0x{1:X} (cave 0x{2:X})", name, rva, cave));
        }

        /// <summary><see cref="Install(string, long, byte[], Func{long, byte[]})"/> with the expected bytes as hex text.</summary>
        public static void Install(string name, long rva, string expected, Func<long, byte[]> buildBody)
        {
            Install(name, rva, Array.ConvertAll(expected.Split(' '), x => Convert.ToByte(x, 16)), buildBody);
        }

        /// <summary>Overwrites code in place with same-length replacement bytes (original bytes verified first).</summary>
        public static void Replace(string name, long rva, byte[] expected, byte[] replacement)
        {
            if (replacement.Length != expected.Length) throw new ArgumentException("replacement must be as long as the original");
            IntPtr site = Native.Rva(rva);
            byte* p = (byte*)site;
            for (int i = 0; i < expected.Length; i++)
            {
                if (p[i] != expected[i])
                    throw new InvalidOperationException(string.Format("{0}: unexpected bytes at RVA 0x{1:X} (offset {2}); patch not applied", name, rva, i));
            }
            var original = new byte[expected.Length];
            for (int i = 0; i < original.Length; i++) original[i] = p[i];
            WriteCode(site, replacement);
            Patches.Add(new Applied { Name = name, Site = site, Original = original });
            Log.Info(string.Format("Code patch '{0}' applied in place at RVA 0x{1:X}", name, rva));
        }

        /// <summary><see cref="Replace(string, long, byte[], byte[])"/> with the expected bytes as hex text.</summary>
        public static void Replace(string name, long rva, string expected, byte[] replacement)
        {
            Replace(name, rva, Array.ConvertAll(expected.Split(' '), x => Convert.ToByte(x, 16)), replacement);
        }

        /// <summary>
        /// Writes <paramref name="code"/> to new executable memory near the game (for helpers that patched code calls)
        /// and returns its address. Also usable for small data that code near the game reads RIP-relative.
        /// </summary>
        public static long AllocateCode(byte[] code)
        {
            long at = AllocateCave(code.Length);
            for (int i = 0; i < code.Length; i++) ((byte*)at)[i] = code[i];
            Native.FlushInstructionCache(Native.GetCurrentProcess(), new IntPtr(at), new UIntPtr((uint)code.Length));
            return at;
        }

        /// <summary><c>call target</c> at <paramref name="site"/>, padded with NOPs to <paramref name="length"/> bytes.</summary>
        public static byte[] CallTo(long site, long target, int length)
        {
            if (length < 5) throw new ArgumentException("a call needs 5 bytes");
            var b = new byte[length];
            b[0] = 0xE8;
            WriteRel32(b, 1, site + 5, target);
            for (int i = 5; i < length; i++) b[i] = 0x90;
            return b;
        }

        /// <summary>The 32-bit displacement from the end of an instruction at <paramref name="nextInstruction"/>.</summary>
        public static int Rel32(long nextInstruction, long target)
        {
            long rel = target - nextInstruction;
            if (rel < int.MinValue || rel > int.MaxValue) throw new InvalidOperationException("target out of rel32 range");
            return (int)rel;
        }

        public static void RemoveAll()
        {
            foreach (Applied a in Patches)
            {
                try { WriteCode(a.Site, a.Original); } catch { }
            }
            Patches.Clear();
        }

        private static void WriteCode(IntPtr site, byte[] bytes)
        {
            uint old;
            if (!Native.VirtualProtect(site, new UIntPtr((uint)bytes.Length), Native.PAGE_EXECUTE_READWRITE, out old))
                throw new InvalidOperationException("VirtualProtect failed on code");
            for (int i = 0; i < bytes.Length; i++) ((byte*)site)[i] = bytes[i];
            uint ignored;
            Native.VirtualProtect(site, new UIntPtr((uint)bytes.Length), old, out ignored);
            Native.FlushInstructionCache(Native.GetCurrentProcess(), site, new UIntPtr((uint)bytes.Length));
        }

        private static void WriteRel32(byte[] buffer, int offset, long nextInstruction, long target)
        {
            long rel = target - nextInstruction;
            if (rel < int.MinValue || rel > int.MaxValue) throw new InvalidOperationException("jump target out of rel32 range");
            int r = (int)rel;
            buffer[offset] = (byte)r;
            buffer[offset + 1] = (byte)(r >> 8);
            buffer[offset + 2] = (byte)(r >> 16);
            buffer[offset + 3] = (byte)(r >> 24);
        }

        private static long AllocateCave(int size)
        {
            if (_caveBlock == IntPtr.Zero || _caveUsed + size > CaveBlockSize)
            {
                _caveBlock = AllocNear(Native.ImageBase, CaveBlockSize);
                if (_caveBlock == IntPtr.Zero) throw new InvalidOperationException("no free memory near the game for a code cave");
                _caveUsed = 0;
            }
            long cave = _caveBlock.ToInt64() + _caveUsed;
            _caveUsed += (size + 15) & ~15;
            return cave;
        }

        /// <summary>Executable memory within ±1.5 GB of <paramref name="near"/> (searched in 64 KB steps).</summary>
        public static IntPtr AllocNear(IntPtr near, int size)
        {
            const long Granularity = 0x10000;
            long origin = near.ToInt64() & ~(Granularity - 1);
            for (long delta = Granularity * 16; delta < 0x60000000L; delta += Granularity)
            {
                foreach (long candidate in new[] { origin - delta, origin + 0x12000000L + delta })
                {
                    if (candidate <= 0x100000) continue;
                    IntPtr p = Native.VirtualAlloc(new IntPtr(candidate), new UIntPtr((uint)size),
                        Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_EXECUTE_READWRITE);
                    if (p != IntPtr.Zero) return p;
                }
            }
            return IntPtr.Zero;
        }
    }
}
