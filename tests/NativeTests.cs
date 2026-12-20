using System;
using System.Runtime.InteropServices;
using MirageNet.Core;
using MirageNet.Game;

/// <summary>Exercises the hand-written machine-code stubs and hooks against fake tables in this process.</summary>
internal static unsafe class NativeTests
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate long MethodFn(IntPtr self, long arg);

    private static readonly MethodFn Original = (self, arg) => self.ToInt64() + arg;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void VtableStub()
    {
        IntPtr fn = Marshal.GetFunctionPointerForDelegate(Original);
        // A fake 2-slot vtable in read-only memory, like the game's .rdata.
        IntPtr table = Native.VirtualAlloc(IntPtr.Zero, new UIntPtr(4096), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
        *(IntPtr*)table = fn;
        *((IntPtr*)table + 1) = fn;
        uint old;
        Native.VirtualProtect(table, new UIntPtr(4096), 0x02 /* PAGE_READONLY */, out old);

        long b = Native.ImageBase.ToInt64();
        var info = new VtableInfo("Test::CFake", table.ToInt64() - b, new[] { fn.ToInt64() - b, fn.ToInt64() - b + 1 /* wrong on purpose */ });
        var counters = new VtableCounters();
        counters.Install(new[] { info });
        Check(counters.Slots.Count == 1, "slot with unexpected contents must be skipped (got " + counters.Slots.Count + " slots)");

        IntPtr patched = *(IntPtr*)table;
        Check(patched != fn, "vtable entry was not patched");
        Check(*((IntPtr*)table + 1) == fn, "skipped slot must stay untouched");
        var call = (MethodFn)Marshal.GetDelegateForFunctionPointer(patched, typeof(MethodFn));
        long r1 = call(new IntPtr(0x1000), 5);
        long r2 = call(new IntPtr(0x2000), 7);
        VtableCounters.Slot slot = counters.Slots[0];
        Check(r1 == 0x1005 && r2 == 0x2007, "stub did not forward arguments/return value (" + r1 + ", " + r2 + ")");
        Check(*slot.Counter == 2, "counter is " + *slot.Counter + ", expected 2");
        Check(*slot.LastThis == new IntPtr(0x2000), "lastThis is " + Native.Hex(*slot.LastThis));

        counters.Uninstall();
        Check(*(IntPtr*)table == fn, "uninstall did not restore the vtable entry");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint UIntFn();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProcAddress(IntPtr module, [MarshalAs(UnmanagedType.LPStr)] string name);

    private static int _hookCalls;
    private static IatHook _hook;

    public static void ImportSlotHook()
    {
        IntPtr kernel32 = Native.GetModuleHandle("kernel32.dll");
        IntPtr real = GetProcAddress(kernel32, "GetCurrentProcessId");
        IntPtr slotMem = Native.VirtualAlloc(IntPtr.Zero, new UIntPtr(4096), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
        *(IntPtr*)slotMem = real;
        uint old;
        Native.VirtualProtect(slotMem, new UIntPtr(4096), 0x02 /* PAGE_READONLY */, out old);

        _hook = new IatHook(slotMem.ToInt64() - Native.ImageBase.ToInt64(), (NativeVoidFn)(() =>
        {
            _hookCalls++;
            _hook.Original();
        }), "kernel32.dll");
        _hook.Install();
        // Call through the slot from native code, exactly like the game's "call qword ptr [IAT]":
        //   mov rax, <slot> ; jmp qword ptr [rax]
        IntPtr code = Native.VirtualAlloc(IntPtr.Zero, new UIntPtr(4096), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
        byte* c = (byte*)code;
        c[0] = 0x48; c[1] = 0xB8; *(long*)(c + 2) = slotMem.ToInt64();
        c[10] = 0xFF; c[11] = 0x20;
        Native.VirtualProtect(code, new UIntPtr(4096), Native.PAGE_EXECUTE_READ, out old);
        var viaSlot = (UIntFn)Marshal.GetDelegateForFunctionPointer(code, typeof(UIntFn));
        viaSlot();
        viaSlot();
        Check(_hookCalls == 2, "replacement ran " + _hookCalls + " times, expected 2");
        _hook.Uninstall();
        Check(*(IntPtr*)slotMem == real, "uninstall did not restore the slot");

        bool threw = false;
        try { new IatHook(slotMem.ToInt64() - Native.ImageBase.ToInt64(), (NativeVoidFn)(() => { }), "steam_api64.dll"); }
        catch (InvalidOperationException) { threw = true; }
        Check(threw, "hooking a slot that does not point into the expected module must be refused");
    }

    public static void CodePatchRoundTrip()
    {
        // A tiny function near the image:  mov eax, 1 ; ret
        IntPtr fn = CodePatch.AllocNear(Native.ImageBase, 4096);
        Check(fn != IntPtr.Zero, "could not allocate near the image");
        byte* f = (byte*)fn;
        f[0] = 0xB8; f[1] = 1; f[2] = 0; f[3] = 0; f[4] = 0; f[5] = 0xC3;
        var call = (UIntFn)Marshal.GetDelegateForFunctionPointer(fn, typeof(UIntFn));
        Check(call() == 1, "unpatched function should return 1");

        long rva = fn.ToInt64() - Native.ImageBase.ToInt64();
        bool refused = false;
        try { CodePatch.Install("wrong bytes", rva, new byte[] { 0xB8, 2, 0, 0, 0 }, cave => new byte[0]); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused, "a patch must be refused when the original bytes differ");

        // Replace "mov eax, 1" with a cave doing "mov eax, 42"; execution continues at the original ret.
        CodePatch.Install("test patch", rva, new byte[] { 0xB8, 1, 0, 0, 0 }, cave => new byte[] { 0xB8, 42, 0, 0, 0 });
        Check(f[0] == 0xE9, "patch site should start with a jmp");
        Check(call() == 42, "patched function returned " + call());
        CodePatch.RemoveAll();
        Check(call() == 1 && f[0] == 0xB8, "RemoveAll did not restore the original code");

        // In-place replacement: "mov eax, 1 ; ret" -> "mov eax, 7 ; ret"
        CodePatch.Replace("test replace", rva, new byte[] { 0xB8, 1, 0, 0, 0, 0xC3 }, new byte[] { 0xB8, 7, 0, 0, 0, 0xC3 });
        Check(call() == 7, "in-place replacement returned " + call());
        CodePatch.RemoveAll();
        Check(call() == 1, "RemoveAll did not undo the in-place replacement");
    }

    public static void SafeReads()
    {
        IntPtr value;
        Check(!Native.TryReadPtr(new IntPtr(0x10), out value), "read of address 0x10 should fail");
        Check(!Native.TryReadPtr(new IntPtr(unchecked((long)0x7FFFFFFFFFF0)), out value), "read of an unmapped high address should fail");
        long x = 0x1122334455667788;
        Check(Native.TryReadPtr(new IntPtr(&x), out value) && value.ToInt64() == x, "read of a valid address failed");
        PlayerSample p;
        Check(!GameState.TryReadPlayer(new IntPtr(0x20), out p), "player read from a bad pointer should fail cleanly");
    }
}
