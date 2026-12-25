using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Core;
using MirageNet.Game;

/// <summary>
/// The long-frame repairs (the machine code itself runs here), the watcher that finds the place where a game hangs, and
/// how enemies are recognised in the other games. docs/RE-NOTES.md §21 and §22.
/// </summary>
internal static unsafe class LongFrameTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate float MoverFn(IntPtr player, float share);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int StepsFn(float ratio);

    private static T Code<T>(params byte[][] parts) where T : class
    {
        var all = new List<byte>();
        foreach (byte[] p in parts) all.AddRange(p);
        IntPtr at = Native.VirtualAlloc(IntPtr.Zero, new UIntPtr(4096), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_EXECUTE_READWRITE);
        Marshal.Copy(all.ToArray(), 0, at, all.Count);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(at, typeof(T));
    }

    /// <summary>The mover's patched instruction with its surroundings: rbx = player, xmm6 = 1, xmm2 = the share of the way.</summary>
    private static MoverFn Mover()
    {
        return Code<MoverFn>(
            new byte[] { 0x53 },                               // push rbx
            new byte[] { 0x48, 0x83, 0xEC, 0x20 },             // sub rsp, 0x20
            new byte[] { 0x0F, 0x29, 0x34, 0x24 },             // movaps [rsp], xmm6
            new byte[] { 0x48, 0x89, 0xCB },                   // mov rbx, rcx
            new byte[] { 0xB8, 0x00, 0x00, 0x80, 0x3F },       // mov eax, 1.0f
            new byte[] { 0x66, 0x0F, 0x6E, 0xF0 },             // movd xmm6, eax
            new byte[] { 0x0F, 0x28, 0xD1 },                   // movaps xmm2, xmm1
            LongFrames.MoverCode(),
            new byte[] { 0x0F, 0x28, 0xC2 },                   // movaps xmm0, xmm2
            new byte[] { 0x0F, 0x28, 0x34, 0x24 },             // movaps xmm6, [rsp]
            new byte[] { 0x48, 0x83, 0xC4, 0x20, 0x5B, 0xC3 }); // add rsp, 0x20; pop rbx; ret
    }

    public static void NeverBeyondTheTarget()
    {
        MoverFn mover = Mover();
        IntPtr player = Marshal.AllocHGlobal(0x800);
        try
        {
            Func<float, float, float> share = (frame, given) => { *(float*)((byte*)player + 0x20) = frame; return mover(player, given); };
            Check(share(1f, 1f) == 1f && share(1f, 0.25f) == 0.25f, "a normal frame is as before");
            Check(share(0f, 1f) == 1f && share(0.5f, 0.5f) == 0.5f, "a shorter one too");
            Check(share(2f, 1f) == 0.5f && share(6f, 1f) == 1f / 6f, "a long frame goes the whole way, not two or six times");
            Check(share(2f, 0.125f) == 0.125f, "a small share stays");
            Check(share(float.NaN, 1f) == 1f, "no number, no change");

            // the game's own rule for the velocity, frame after frame of the length that froze the second copy
            foreach (float frame in new[] { 1f, 2f, 3f, 4f, 6f })
            {
                double with = 100, without = 100;
                for (int i = 0; i < 40; i++)
                {
                    with -= with * share(frame, 1f) * frame;
                    without -= without * frame;
                }
                Check(Math.Abs(with) < 0.001, "at frames of " + frame + " the player is where its game has it");
                if (frame >= 3) Check(Math.Abs(without) > 1e9, "and without the repair " + Math.Abs(without).ToString("0") + " units away");
            }
            byte[] code = LongFrames.MoverCode();
            Check(code[8] == 0x76 && code[10 + code[9]] == 0xF2, "the jump inside the code lands on the replaced instruction");
        }
        finally { Marshal.FreeHGlobal(player); }
    }

    public static void ShortWalks()
    {
        StepsFn esi = Code<StepsFn>(new byte[] { 0x56, 0x0F, 0x28, 0xC8 }, LongFrames.StepsCode(false), new byte[] { 0x89, 0xF0, 0x5E, 0xC3 }); // push rsi; movaps xmm1, xmm0; ..; mov eax, esi; pop rsi; ret
        StepsFn ebx = Code<StepsFn>(new byte[] { 0x53, 0x0F, 0x28, 0xC8 }, LongFrames.StepsCode(true), new byte[] { 0x89, 0xD8, 0x5B, 0xC3 });
        foreach (StepsFn steps in new[] { esi, ebx })
        {
            Check(steps(0f) == 1 && steps(0.4f) == 1 && steps(1f) == 2 && steps(37.9f) == 38 && steps(99f) == 100, "a normal way in the game's own steps");
            Check(steps(100f) == 100 && steps(5000f) == 100 && steps(2e9f) == 100, "a way of millions of steps takes 100");
            Check(steps(3e9f) < 1 && steps(float.PositiveInfinity) < 1 && steps(float.NaN) < 1, "a number beyond all counts goes no way, as before");
        }
    }

    public static void Watcher()
    {
        Check(FrameWatch.Summary(3600, 60000, 340, 7) == "this match ran at " + (60.0).ToString("0.0") + " frames a second here; the longest took " + (0.34).ToString("0.00") + " s, 7 over 0.1 s",
            FrameWatch.Summary(3600, 60000, 340, 7));
        Check(FrameWatch.Summary(0, 0, 0, 0).Contains((0.0).ToString("0.0") + " frames"), "a match without frames is no division by zero");
        Check(FrameWatch.Behind(5400, 100000, 2400, 50000) == "; behind another window (50% of the time) at " + (48.0).ToString("0.0") + ", in front at " + (60.0).ToString("0.0"),
            FrameWatch.Behind(5400, 100000, 2400, 50000));
        Check(FrameWatch.Behind(5400, 100000, 5400, 100000).EndsWith((54.0).ToString("0.0")) && FrameWatch.Behind(600, 10000, 40, 700) == "" && FrameWatch.Behind(0, 0, 0, 0) == "",
            "always behind, hardly ever, no time at all");
        // what stands before a return address
        Check(FrameWatch.AfterCall(new byte[] { 0x90, 0x90, 0xE8, 1, 2, 3, 4 }), "call rel32");
        Check(FrameWatch.AfterCall(new byte[] { 0x90, 0x90, 0x90, 0x90, 0x90, 0xFF, 0xD0 }), "call rax");
        Check(FrameWatch.AfterCall(new byte[] { 0x90, 0x90, 0x90, 0x90, 0xFF, 0x50, 0x18 }), "call [rax+0x18]");
        Check(FrameWatch.AfterCall(new byte[] { 0x90, 0xFF, 0x90, 0x10, 0x01, 0, 0 }), "call [rax+0x110]");
        Check(FrameWatch.AfterCall(new byte[] { 0x90, 0xFF, 0x15, 1, 2, 3, 4 }), "call [rip+..]");
        Check(FrameWatch.AfterCall(new byte[] { 0xFF, 0x94, 0x24, 1, 2, 3, 4 }), "call [rsp+..]");
        Check(!FrameWatch.AfterCall(new byte[] { 0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90 }) && !FrameWatch.AfterCall(null) && !FrameWatch.AfterCall(new byte[3]), "no call");
        Check(!FrameWatch.AfterCall(new byte[] { 0x90, 0x90, 0x90, 0x90, 0x90, 0xFF, 0xE0 }), "jmp rax is no call");
        // it can look at a thread that waits, and at one that does not exist
        uint id = 0;
        var ready = new System.Threading.ManualResetEvent(false);
        var done = new System.Threading.ManualResetEvent(false);
        var t = new System.Threading.Thread(() => { id = Native.GetCurrentThreadId(); ready.Set(); done.WaitOne(); }) { IsBackground = true };
        t.Start();
        ready.WaitOne();
        System.Threading.Thread.Sleep(50);
        Check(FrameWatch.Where(id).StartsWith("a wait or a system call"), "a waiting thread: " + FrameWatch.Where(id));
        done.Set();
        Check(FrameWatch.Where(0xFFFFFFF0) == "?", "no such thread");
    }

    // ------------------------------------------------------------------------------------------------ enemies

    /// <summary>A layout file in memory: groups of objects, found through "PSP-sized" pointers (here: offsets into one block).</summary>
    private sealed class Layouts : IDisposable
    {
        private readonly byte* _block = (byte*)Marshal.AllocHGlobal(0x20000);
        private int _used = 0x100;
        public readonly byte* List;
        private byte* _last;

        public Layouts()
        {
            for (int i = 0; i < 0x20000; i++) _block[i] = 0;
            List = Take(0x20);
        }

        public byte* Take(int size) { byte* p = _block + _used; _used += (size + 15) & ~15; return p; }
        public IntPtr Wide(uint offset) { return offset == 0 ? IntPtr.Zero : (IntPtr)(_block + offset); }
        private uint Narrow(byte* p) { return (uint)(p - _block); }

        public byte*[] File(params int[] objects)
        {
            byte* node = Take(0x40), file = Take(0x40), groups = Take(0x30 * Math.Max(1, objects.Length));
            *(byte**)(node + 0x28) = file;
            if (_last == null) *(byte**)(List + 8) = node; else *(byte**)(_last + 8) = node;
            _last = node;
            *(int*)(file + 0x30) = objects.Length;
            *(uint*)(file + 0x34) = Narrow(groups);
            var first = new byte*[objects.Length];
            for (int g = 0; g < objects.Length; g++)
            {
                first[g] = Take(0x50 * Math.Max(1, objects[g]));
                *(int*)(groups + g * 0x30 + 0x28) = objects[g];
                *(uint*)(groups + g * 0x30 + 0x2C) = Narrow(first[g]);
            }
            return first;
        }

        public void Dispose() { Marshal.FreeHGlobal((IntPtr)_block); }
    }

    public static void EnemiesByPlace()
    {
        using (var l = new Layouts())
        {
            byte*[] map = l.File(3, 0, 2);
            byte*[] round = l.File(6, 8, 4);
            int objects;
            Check(EnemySync.Place(l.List, round[0], l.Wide, out objects) == 0 && objects == 18, "the first of a round's file");
            Check(EnemySync.Place(l.List, round[1] + 7 * 0x50, l.Wide, out objects) == 13, "the eighth of its second wave");
            Check(EnemySync.Place(l.List, round[2] + 3 * 0x50, l.Wide, out objects) == 17, "the last one");
            Check(EnemySync.Place(l.List, map[2] + 0x50, l.Wide, out objects) == 4 && objects == 5, "another file, with a group without objects");
            Check(EnemySync.Place(l.List, round[0] + 8, l.Wide, out objects) == -1 && EnemySync.Place(l.List, round[2] + 4 * 0x50, l.Wide, out objects) == -1, "not an object");
            Check(EnemySync.Place(l.List, null, l.Wide, out objects) == -1 && EnemySync.Place(null, round[0], l.Wide, out objects) == -1, "an enemy no layout has, or no layouts");
        }
        using (var l = new Layouts()) // loops and broken counts end
        {
            byte*[] f = l.File(2);
            byte* node = *(byte**)(l.List + 8);
            *(byte**)(node + 8) = node;
            int objects;
            Check(EnemySync.Place(l.List, f[0] + 0x5000, l.Wide, out objects) == -1, "a list that runs in circles");
            *(int*)(*(byte**)(node + 0x28) + 0x30) = 100000;
            Check(EnemySync.Place(l.List, f[0], l.Wide, out objects) == -1, "a file with an impossible number of groups");
        }

        var seen = new HashSet<uint>();
        for (int r = 0; r < 10; r++)
        {
            for (int place = 0; place < 60; place++) Check(seen.Add(EnemySync.Handle(1, 9, EnemySync.LayoutIndex(r, 40, place)) & 0xFFFFFFF), "every place of every round once");
            for (int n = 1; n < 30; n++) Check(seen.Add(EnemySync.Handle(1, 9, EnemySync.ExtraIndex(r, n)) & 0xFFFFFFF), "the ones without a place too");
        }
        Check(seen.Add(EnemySync.Handle(1, 9, EnemySync.LayoutIndex(3, 41, 5)) & 0xFFFFFFF), "and another file loaded at the same time");
        Check((EnemySync.Handle(0, 9, EnemySync.LayoutIndex(3, 40, 5)) & 0xFFFFFFF) == (EnemySync.Handle(2, 9, EnemySync.LayoutIndex(3, 40, 5)) & 0xFFFFFFF), "the same enemy in every game");
        Check(EnemySync.Handle(2, 9, EnemySync.LayoutIndex(1, 2, 3)) >> 24 == 0x29, "player and category as the game's own handles");
    }

    private static void Enemy(byte* buffer, int i, uint handle, short health)
    {
        byte* r = buffer + EnemySync.Records + i * EnemySync.RecordBytes;
        for (int k = 0; k < EnemySync.RecordBytes; k++) r[k] = (byte)(k + 1);
        *(uint*)r = handle;
        *(short*)(r + EnemySync.RecordHealth) = health;
        *(int*)(buffer + EnemySync.RecordCount) = Math.Max(*(int*)(buffer + EnemySync.RecordCount), i + 1);
    }

    public static void OrphansDie()
    {
        byte* mine = (byte*)Marshal.AllocHGlobal(0x1000), host = mine + 0x800;
        try
        {
            Action clear = () => { for (int i = 0; i < 0x1000; i++) mine[i] = 0; EnemySync.ForgetOrphans(); };
            Func<int, float, int> die = (received, passed) => EnemySync.LetOrphansDie(mine, host, received, passed);
            uint first = EnemySync.Handle(0, 9, EnemySync.LayoutIndex(2, 40, 1)), second = first + 1, third = first + 2, mineToo = 0x10000000u; // round 2, places 1 to 3

            clear(); // the host is past the first two of this layout
            Enemy(host, 0, third, 80);
            Enemy(mine, 0, first | mineToo, 100); Enemy(mine, 1, third | mineToo, 100);
            for (int f = 0; f < 59; f++) Check(die(1, 1f) == 0, "not yet");
            for (int f = 0; f < 500; f++) Check(die(1, 0f) == 0, "time in which the host is paused or silent does not count");
            Check(die(1, 1f) == 1 && *(int*)(host + EnemySync.RecordCount) == 2, "after 60 frames it is gone here too");
            byte* dead = host + EnemySync.Records + EnemySync.RecordBytes;
            Check((*(uint*)dead & 0xFFFFFFF) == (first & 0xFFFFFFF) && *(short*)(dead + EnemySync.RecordHealth) == 0 && dead[0x1F] == 0xFF && (dead[EnemySync.RecordFlags] & 1) == 0, "a record without health");
            Check(die(1, 1f) == 1 && *(int*)(host + EnemySync.RecordCount) == 2, "the added record is not taken for the host's");
            Enemy(host, 1, first, 80);
            Check(die(2, 1f) == 0, "the host has it after all");
            Check(die(1, 1f) == 0, "and its time starts anew");

            clear(); // a wave that appeared here first: the host may just be slower
            Enemy(host, 0, first, 80);
            Enemy(mine, 0, second | mineToo, 100);
            for (int f = 0; f < 299; f++) Check(die(1, 1f) == 0, "a wave the host has not told of yet lives for 5 s");
            Check(die(1, 1f) == 1, "not for ever");
            clear();
            Enemy(mine, 0, EnemySync.Handle(1, 9, EnemySync.ExtraIndex(2, 1)), 100);
            Enemy(host, 0, third, 80);
            for (int f = 0; f < 299; f++) Check(die(1, 1f) == 0, "one without a place in the layout has no order: it gets the long time");

            clear();
            for (int i = 0; i < 12; i++) Enemy(host, i, third + (uint)i, 50);
            Enemy(mine, 0, first | mineToo, 100);
            for (int f = 0; f < 700; f++) Check(die(12, 1f) == 0, "with 12 records the host may have more enemies than it can tell");
            clear();
            Enemy(mine, 0, first | mineToo, 0);
            for (int f = 0; f < 700; f++) Check(die(0, 1f) == 0, "one that is dying anyway is left alone");
            clear();
            for (int i = 0; i < 12; i++) Enemy(mine, i, (first | mineToo) + (uint)i, 100);
            Enemy(host, 0, first + 40, 10);
            for (int f = 0; f < 70; f++) die(1, 1f);
            Check(*(int*)(host + EnemySync.RecordCount) == 12, "never more records than fit");
            clear();
        }
        finally { Marshal.FreeHGlobal((IntPtr)mine); }
    }

    public static void Hold()
    {
        Check(PlayerHold.Holds(true, false, 0) && PlayerHold.Holds(true, false, 24000), "a hang of 24 s keeps the place");
        Check(!PlayerHold.Holds(true, false, PlayerHold.GraceMs), "not for ever");
        Check(!PlayerHold.Holds(false, false, 1000), "not without a connection");
        Check(!PlayerHold.Holds(true, true, 1000), "not for a player who left the arena");
    }
}
