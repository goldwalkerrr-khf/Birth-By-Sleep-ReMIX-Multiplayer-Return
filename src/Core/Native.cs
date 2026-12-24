using System;
using System.Runtime.InteropServices;

namespace MirageNet.Core
{
    /// <summary>Win32 imports and raw memory helpers.</summary>
    public static unsafe class Native
    {
        public const uint MEM_COMMIT = 0x1000;
        public const uint MEM_RESERVE = 0x2000;
        public const uint MEM_RELEASE = 0x8000;
        public const uint PAGE_READWRITE = 0x04;
        public const uint PAGE_EXECUTE_READ = 0x20;
        public const uint PAGE_EXECUTE_READWRITE = 0x40;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string moduleName);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint allocationType, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualFree(IntPtr address, UIntPtr size, uint freeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualProtect(IntPtr address, UIntPtr size, uint newProtect, out uint oldProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool FlushInstructionCache(IntPtr process, IntPtr address, UIntPtr size);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        public const int VK_SHIFT = 0x10;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);

        /// <summary>True while either Shift key is down (safe-mode check at game start).</summary>
        public static bool ShiftHeld()
        {
            try { return (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0; }
            catch { return false; }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte* buffer, UIntPtr size, out UIntPtr read);

        /// <summary>Base address of the game executable.</summary>
        public static readonly IntPtr ImageBase = GetModuleHandle(null);

        public static IntPtr Rva(long rva)
        {
            return new IntPtr(ImageBase.ToInt64() + rva);
        }

        /// <summary>
        /// The game function at <paramref name="rva"/> as a delegate, after checking that its first bytes are the
        /// <paramref name="expected"/> ones (hex, separated by spaces).
        /// </summary>
        public static T Bind<T>(long rva, string expected) where T : class
        {
            string[] parts = expected.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            byte* p = (byte*)Rva(rva);
            for (int i = 0; i < parts.Length; i++)
                if (p[i] != Convert.ToByte(parts[i], 16)) throw new InvalidOperationException("function at RVA 0x" + rva.ToString("X") + " does not match");
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Rva(rva), typeof(T));
        }

        /// <summary>
        /// Reads memory without risking an access violation (returns false for unmapped addresses).
        /// Slower than a direct pointer read; use for diagnostics and pointer chains that may be stale.
        /// </summary>
        public static bool TryRead(IntPtr address, byte* buffer, int size)
        {
            if (address == IntPtr.Zero || size <= 0) return false;
            UIntPtr read;
            bool ok = ReadProcessMemory(GetCurrentProcess(), address, buffer, new UIntPtr((uint)size), out read);
            return ok && read.ToUInt64() == (ulong)size;
        }

        public static bool TryReadPtr(IntPtr address, out IntPtr value)
        {
            long v = 0;
            bool ok = TryRead(address, (byte*)&v, 8);
            value = new IntPtr(v);
            return ok;
        }

        public static bool TryReadInt32(IntPtr address, out int value)
        {
            int v = 0;
            bool ok = TryRead(address, (byte*)&v, 4);
            value = v;
            return ok;
        }

        public static bool TryReadByte(IntPtr address, out byte value)
        {
            byte v = 0;
            bool ok = TryRead(address, &v, 1);
            value = v;
            return ok;
        }

        public static bool TryReadFloat3(IntPtr address, out float x, out float y, out float z)
        {
            float* f = stackalloc float[3];
            bool ok = TryRead(address, (byte*)f, 12);
            x = f[0]; y = f[1]; z = f[2];
            return ok;
        }

        public static byte[] TryReadBytes(IntPtr address, int size)
        {
            var bytes = new byte[size];
            fixed (byte* p = bytes)
            {
                return TryRead(address, p, size) ? bytes : null;
            }
        }

        /// <summary>Writes a pointer-sized value into (possibly read-only) memory.</summary>
        public static void WriteProtectedPointer(IntPtr address, IntPtr value)
        {
            uint old;
            if (!VirtualProtect(address, new UIntPtr(8), PAGE_READWRITE, out old))
                throw new InvalidOperationException("VirtualProtect failed at 0x" + address.ToInt64().ToString("X") +
                                                    " (error " + Marshal.GetLastWin32Error() + ")");
            *(long*)address = value.ToInt64();
            uint ignored;
            VirtualProtect(address, new UIntPtr(8), old, out ignored);
        }

        public static string Hex(IntPtr p)
        {
            return "0x" + p.ToInt64().ToString("X");
        }
    }
}
