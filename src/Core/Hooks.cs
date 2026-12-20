using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Game;

namespace MirageNet.Core
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void NativeVoidFn();

    /// <summary>
    /// Replaces one import-address-table slot of the game executable with a managed function.
    /// No game code bytes are modified, so this is the least invasive hook possible.
    /// </summary>
    public sealed unsafe class IatHook
    {
        private readonly IntPtr _slot;
        private readonly IntPtr _original;
        private readonly Delegate _replacement; // kept alive for the lifetime of the process
        private bool _installed;

        /// <summary>The original function as a no-argument delegate (only meaningful for void() imports).</summary>
        public NativeVoidFn Original { get; private set; }

        public IntPtr OriginalPointer { get { return _original; } }

        /// <summary>The original function as a delegate of the replacement's signature.</summary>
        public T OriginalAs<T>() where T : class
        {
            return Marshal.GetDelegateForFunctionPointer(_original, typeof(T)) as T;
        }

        public IatHook(long slotRva, Delegate replacement, string expectedModule)
        {
            _slot = Native.Rva(slotRva);
            _original = *(IntPtr*)_slot;
            _replacement = replacement;

            // expectedModule may list several DLLs ("a.dll,b.dll") for imports that Windows forwards elsewhere.
            bool inside = false, anyLoaded = false;
            foreach (string name in expectedModule.Split(','))
            {
                IntPtr module = Native.GetModuleHandle(name.Trim());
                if (module == IntPtr.Zero) continue;
                anyLoaded = true;
                long delta = _original.ToInt64() - module.ToInt64();
                if (delta >= 0 && delta < 64L * 1024 * 1024) inside = true;
            }
            if (!anyLoaded)
                throw new InvalidOperationException(expectedModule + " is not loaded");
            if (!inside)
                throw new InvalidOperationException("IAT slot 0x" + slotRva.ToString("X") + " does not point into " +
                                                    expectedModule + " (already hooked by another mod?)");
            Original = (NativeVoidFn)Marshal.GetDelegateForFunctionPointer(_original, typeof(NativeVoidFn));
        }

        public void Install()
        {
            if (_installed) return;
            Native.WriteProtectedPointer(_slot, Marshal.GetFunctionPointerForDelegate(_replacement));
            _installed = true;
        }

        public void Uninstall()
        {
            if (!_installed) return;
            Native.WriteProtectedPointer(_slot, _original);
            _installed = false;
        }
    }

    /// <summary>
    /// Research instrumentation: wraps virtual-table slots with tiny native stubs that count calls and
    /// remember the last "this" pointer, then jump to the original function. The stubs never call into
    /// managed code, so they are safe on any game thread; managed code polls the counters once per frame.
    ///
    /// Stub (44 bytes):   lock inc qword [rip+counter]
    ///                    mov [rip+lastThis], rcx
    ///                    mov rax, gs:[0x48]          ; current thread id (rax is free at function entry on x64)
    ///                    mov [rip+threadId], eax
    ///                    jmp qword [rip+0] ; dq original
    /// </summary>
    public sealed unsafe class VtableCounters
    {
        private const int StubSize = 48;
        private const int DataSize = 24;

        public sealed class Slot
        {
            public string ClassName;
            public int Index;
            public IntPtr Entry;      // address of the vtable entry
            public IntPtr Original;   // original function
            public long* Counter;
            public IntPtr* LastThis;
            public uint* LastThreadId;
            public long LastSeenCount;
        }

        private readonly List<Slot> _slots = new List<Slot>();
        public IList<Slot> Slots { get { return _slots; } }

        public void Install(IList<VtableInfo> tables)
        {
            var plan = new List<KeyValuePair<VtableInfo, int>>();
            foreach (VtableInfo table in tables)
            {
                for (int i = 0; i < table.ExpectedSlots.Length; i++)
                {
                    IntPtr entry = Native.Rva(table.Rva + 8L * i);
                    long expected = Native.ImageBase.ToInt64() + table.ExpectedSlots[i];
                    long actual = *(long*)entry;
                    if (actual != expected)
                    {
                        Log.Warn(string.Format("Research: {0} slot {1} holds 0x{2:X}, expected 0x{3:X}; skipping",
                            table.Name, i, actual, expected));
                        continue;
                    }
                    plan.Add(new KeyValuePair<VtableInfo, int>(table, i));
                }
            }
            if (plan.Count == 0) return;

            int codeBytes = Align(plan.Count * StubSize, 4096);
            int dataBytes = Align(plan.Count * DataSize, 4096);
            IntPtr block = Native.VirtualAlloc(IntPtr.Zero, new UIntPtr((uint)(codeBytes + dataBytes)),
                Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
            if (block == IntPtr.Zero) throw new InvalidOperationException("VirtualAlloc failed for research stubs");

            byte* code = (byte*)block;
            byte* dataArea = code + codeBytes;
            for (int n = 0; n < plan.Count; n++)
            {
                VtableInfo table = plan[n].Key;
                int index = plan[n].Value;
                IntPtr entry = Native.Rva(table.Rva + 8L * index);
                byte* stub = code + n * StubSize;
                long* counter = (long*)(dataArea + n * DataSize);
                IntPtr* lastThis = (IntPtr*)(dataArea + n * DataSize + 8);
                uint* threadId = (uint*)(dataArea + n * DataSize + 16);
                long original = *(long*)entry;

                // lock inc qword ptr [rip + rel32]
                stub[0] = 0xF0; stub[1] = 0x48; stub[2] = 0xFF; stub[3] = 0x05;
                *(int*)(stub + 4) = (int)((byte*)counter - (stub + 8));
                // mov qword ptr [rip + rel32], rcx
                stub[8] = 0x48; stub[9] = 0x89; stub[10] = 0x0D;
                *(int*)(stub + 11) = (int)((byte*)lastThis - (stub + 15));
                // mov rax, qword ptr gs:[0x48]   (TEB ClientId.UniqueThread)
                stub[15] = 0x65; stub[16] = 0x48; stub[17] = 0x8B; stub[18] = 0x04; stub[19] = 0x25;
                stub[20] = 0x48; stub[21] = 0x00; stub[22] = 0x00; stub[23] = 0x00;
                // mov dword ptr [rip + rel32], eax
                stub[24] = 0x89; stub[25] = 0x05;
                *(int*)(stub + 26) = (int)((byte*)threadId - (stub + 30));
                // jmp qword ptr [rip + 0]
                stub[30] = 0xFF; stub[31] = 0x25; *(int*)(stub + 32) = 0;
                *(long*)(stub + 36) = original;

                _slots.Add(new Slot
                {
                    ClassName = table.Name,
                    Index = index,
                    Entry = entry,
                    Original = new IntPtr(original),
                    Counter = counter,
                    LastThis = lastThis,
                    LastThreadId = threadId,
                });
            }

            uint oldProtect;
            if (!Native.VirtualProtect(block, new UIntPtr((uint)codeBytes), Native.PAGE_EXECUTE_READ, out oldProtect))
                throw new InvalidOperationException("VirtualProtect(RX) failed for research stubs");
            Native.FlushInstructionCache(Native.GetCurrentProcess(), block, new UIntPtr((uint)codeBytes));

            for (int n = 0; n < _slots.Count; n++)
            {
                Native.WriteProtectedPointer(_slots[n].Entry, new IntPtr((long)(code + n * StubSize)));
            }
            Log.Info("Research: instrumented " + _slots.Count + " virtual functions across " + tables.Count + " classes");
        }

        public void Uninstall()
        {
            foreach (Slot slot in _slots)
            {
                try { Native.WriteProtectedPointer(slot.Entry, slot.Original); } catch { }
            }
            // Stub memory is intentionally leaked: a game thread could still be executing inside it.
        }

        private static int Align(int value, int alignment)
        {
            return (value + alignment - 1) / alignment * alignment;
        }
    }
}
