using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Core;
using MirageNet.Game;
using MirageNet.Net;

/// <summary>
/// The effects of finishers, D-Links and Shotlocks for the other players: the message, the hook's machine code, and both
/// sides of EffectSync against a small stand-in for the game's effect system. docs/RE-NOTES.md §23.
/// </summary>
internal static unsafe class EffectTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static bool Near(float a, float b, float by) { return Math.Abs(a - b) <= by; }

    // ------------------------------------------------------------------------------------------------ the message

    private static EffectWire.Effect Some(Random r, byte id)
    {
        EffectWire.Effect e = EffectWire.Effect.Plain();
        e.Id = id;
        e.File = (byte)r.Next(EffectWire.Files.Length);
        e.Number = (byte)r.Next(256);
        e.Kind = (byte)r.Next(32);
        e.Age = (byte)r.Next(256);
        if (r.Next(2) == 0) { e.IsAttached = true; e.Node = (byte)r.Next(256); }
        e.X = r.Next(-32000, 32000) / 100f; e.Y = r.Next(-32000, 32000) / 100f; e.Z = r.Next(-32000, 32000) / 100f;
        if (r.Next(2) == 0)
        {
            e.TurnX = r.Next(-100, 100) / 100f; e.TurnY = r.Next(-100, 100) / 100f; e.TurnZ = 0.5f; e.TurnW = r.Next(-100, 100) / 100f;
        }
        if (r.Next(2) == 0) { e.ScaleX = r.Next(0, 3000) / 100f; e.ScaleY = r.Next(0, 3000) / 100f; e.ScaleZ = 2f; }
        if (r.Next(2) == 0) { e.Red = r.Next(256) / 64f; e.Green = r.Next(256) / 64f; e.Blue = 0f; e.Alpha = 0.5f; }
        if (r.Next(3) == 0) { e.IsEnding = true; e.Fade = (byte)r.Next(256); }
        e.IsGone = r.Next(4) == 0;
        return e;
    }

    public static void Message()
    {
        var r = new Random(5);
        for (int round = 0; round < 200; round++)
        {
            var m = new EffectWire.Message { Sequence = (ushort)r.Next(65536), Opacity = (byte)r.Next(256), Size = (byte)r.Next(256) };
            int n = r.Next(EffectWire.MaxEffects + 1);
            for (int i = 0; i < n; i++) m.Effects.Add(Some(r, (byte)(i * 7)));
            byte[] p = EffectWire.Write(m);
            Check(p.Length <= EffectWire.MaxBytes, "no message is longer than it says");
            EffectWire.Message back;
            var framed = new byte[p.Length + 1]; // as in a packet: one byte in front
            Buffer.BlockCopy(p, 0, framed, 1, p.Length);
            Check(EffectWire.TryRead(framed, 1, out back), "it can be read");
            Check(back.Sequence == m.Sequence && back.Opacity == m.Opacity && back.Size == m.Size && back.Effects.Count == n, "the head arrives");
            for (int i = 0; i < n; i++)
            {
                EffectWire.Effect a = m.Effects[i], b = back.Effects[i];
                Check(a.Id == b.Id && a.File == b.File && a.Number == b.Number && a.Kind == b.Kind && a.Age == b.Age, "what it is arrives");
                Check(a.IsAttached == b.IsAttached && (!a.IsAttached || a.Node == b.Node) && a.IsEnding == b.IsEnding && (!a.IsEnding || a.Fade == b.Fade) && a.IsGone == b.IsGone, "its state arrives");
                Check(a.LooksLike(b) && Near(a.X, b.X, 0.006f) && Near(a.ScaleX, b.ScaleX, 0.006f) && Near(a.Red, b.Red, 0.01f) && Near(a.TurnW, b.TurnW, 0.0001f), "its place, size and colour arrive");
            }
            // cut anywhere, or with something behind it: refused
            for (int cut = 0; cut < p.Length; cut += 1 + p.Length / 40)
            {
                var part = new byte[cut];
                Buffer.BlockCopy(p, 0, part, 0, cut);
                Check(!EffectWire.TryRead(part, 0, out back), "a short one is refused");
            }
            Array.Resize(ref p, p.Length + 1);
            Check(!EffectWire.TryRead(p, 0, out back), "a long one too");
        }

        // The biggest one still goes out in one piece.
        var big = new EffectWire.Message();
        for (int i = 0; i < EffectWire.MaxEffects; i++)
        {
            EffectWire.Effect e = EffectWire.Effect.Plain();
            e.Id = (byte)i; e.IsAttached = e.IsEnding = true; e.TurnX = 1f; e.ScaleX = 2f; e.Red = 2f;
            big.Effects.Add(e);
        }
        Check(EffectWire.Write(big).Length == EffectWire.MaxBytes && EffectWire.MaxBytes + 1 <= Session.MaxStatePayload,
            "the biggest message has " + EffectWire.Write(big).Length + " bytes, a state packet holds " + Session.MaxStatePayload);
        big.Effects.Add(EffectWire.Effect.Plain());
        EffectWire.Message read;
        Check(EffectWire.TryRead(EffectWire.Write(big), 0, out read) && read.Effects.Count == EffectWire.MaxEffects, "more than fit are left out");

        // what no sender writes
        Func<Action<byte[]>, bool> with = change =>
        {
            var m = new EffectWire.Message();
            m.Effects.Add(Some(new Random(1), 1)); m.Effects.Add(EffectWire.Effect.Plain());
            m.Effects[1] = Named(m.Effects[1], 2);
            byte[] p = EffectWire.Write(m);
            change(p);
            EffectWire.Message x;
            return EffectWire.TryRead(p, 0, out x);
        };
        int second = EffectWire.Write(new EffectWire.Message { Effects = { Some(new Random(1), 1) } }).Length; // where the second one starts
        Check(with(p => { }), "unchanged it is fine");
        Check(!with(p => p[4] = 33), "33 effects");
        Check(!with(p => p[second] = 1), "the same id twice");
        Check(!with(p => p[second + 1] = (byte)EffectWire.Files.Length), "an unknown file");
        Check(!with(p => p[second + 3] = 32), "an unknown kind");
        Check(!with(p => p[second + 5] = 64), "an unknown bit");
        Check(!EffectWire.TryRead(null, 0, out read) && !EffectWire.TryRead(new byte[9], 10, out read) && !EffectWire.TryRead(new byte[9], -1, out read), "nothing to read");

        Check(EffectWire.IsNewer(5, 4) && EffectWire.IsNewer(0, 65535) && EffectWire.IsNewer(100, 65500), "newer, also after 65535");
        Check(!EffectWire.IsNewer(4, 4) && !EffectWire.IsNewer(3, 4) && !EffectWire.IsNewer(65535, 0), "the same or older");
        Check(new HashSet<string>(EffectWire.Files).Count == EffectWire.Files.Length, "every file once");
        // values a game could have by mistake
        EffectWire.Effect odd = EffectWire.Effect.Plain();
        odd.X = float.NaN; odd.Y = float.PositiveInfinity; odd.Z = float.NegativeInfinity; odd.ScaleX = 1e9f; odd.Red = float.NaN; odd.Green = -1f; odd.Blue = 1e9f;
        Check(EffectWire.TryRead(EffectWire.Write(new EffectWire.Message { Effects = { odd } }), 0, out read), "odd numbers can be written");
        odd = read.Effects[0];
        Check(odd.X == 0f && odd.Y > 327f && odd.Z < -327f && odd.ScaleX > 327f && odd.Red == 0f && odd.Green == 0f && odd.Blue > 3.9f, "and arrive as something finite");
    }

    private static EffectWire.Effect Named(EffectWire.Effect e, byte id) { e.Id = id; return e; }

    public static void TurnsRoundTrip()
    {
        var r = new Random(9);
        IntPtr memory = Marshal.AllocHGlobal(256);
        try
        {
            float* m = (float*)memory, back = m + 16;
            for (int i = 0; i < 2000; i++)
            {
                // rotations around x, y and z one after the other, among them half turns, where the usual formula divides by 0
                float x = i % 3 == 0 ? (float)Math.PI * r.Next(-2, 3) / 2 : (float)(r.NextDouble() * 6.3 - 3.15);
                float y = i % 4 == 0 ? (float)Math.PI * r.Next(-2, 3) / 2 : (float)(r.NextDouble() * 6.3 - 3.15);
                float z = i % 5 == 0 ? 0f : (float)(r.NextDouble() * 6.3 - 3.15);
                Rows(m, x, y, z, i % 7 == 0 ? 3f : 1f);
                EffectWire.Effect e = EffectWire.Effect.Plain();
                Turns.FromRows(m, ref e);
                EffectWire.Message read;
                Check(EffectWire.TryRead(EffectWire.Write(new EffectWire.Message { Effects = { e } }), 0, out read), "it can be sent");
                Turns.ToRows(read.Effects[0], back);
                float size = i % 7 == 0 ? 3f : 1f;
                for (int k = 0; k < 11; k++)
                    if (k % 4 != 3) Check(Near(m[k] / size, back[k], 0.0005f), "turn " + i + ": number " + k + " is " + back[k] + ", not " + m[k] / size);
                Check(back[3] == 0f && back[7] == 0f && back[11] == 0f, "the fourth numbers are 0");
            }
            for (int k = 0; k < 16; k++) m[k] = k == 5 ? float.NaN : 0f;
            EffectWire.Effect none = EffectWire.Effect.Plain();
            Turns.FromRows(m, ref none);
            Check(none.TurnW == 1f && none.TurnX == 0f, "no rotation at all counts as none");
            none.TurnW = 0f;
            Turns.ToRows(none, back);
            Check(back[0] == 1f && back[5] == 1f && back[10] == 1f, "and four zeros too");
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    /// <summary>Row vectors: x, then y, then z, each row <paramref name="size"/> long.</summary>
    private static void Rows(float* m, float x, float y, float z, float size)
    {
        double cx = Math.Cos(x), sx = Math.Sin(x), cy = Math.Cos(y), sy = Math.Sin(y), cz = Math.Cos(z), sz = Math.Sin(z);
        double[,] rx = { { 1, 0, 0 }, { 0, cx, sx }, { 0, -sx, cx } }, ry = { { cy, 0, -sy }, { 0, 1, 0 }, { sy, 0, cy } }, rz = { { cz, sz, 0 }, { -sz, cz, 0 }, { 0, 0, 1 } };
        double[,] all = Times(Times(rx, ry), rz);
        for (int a = 0; a < 3; a++) { for (int b = 0; b < 3; b++) m[4 * a + b] = (float)(all[a, b] * size); m[4 * a + 3] = 0f; }
        m[12] = m[13] = m[14] = 0f; m[15] = 1f;
    }

    private static double[,] Times(double[,] a, double[,] b)
    {
        var c = new double[3, 3];
        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) for (int k = 0; k < 3; k++) c[i, j] += a[i, k] * b[k, j];
        return c;
    }

    // ------------------------------------------------------------------------------------------------ the hook

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int MakerFn(IntPtr file, int number, int kind, IntPtr node, IntPtr offset, IntPtr rotation, int start, int layer);

    private static long Code(params byte[][] parts)
    {
        var all = new List<byte>();
        foreach (byte[] p in parts) all.AddRange(p);
        IntPtr at = Native.VirtualAlloc(IntPtr.Zero, new UIntPtr(4096), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_EXECUTE_READWRITE);
        Marshal.Copy(all.ToArray(), 0, at, all.Count);
        return at.ToInt64();
    }

    private static T Function<T>(long at) where T : class { return (T)(object)Marshal.GetDelegateForFunctionPointer(new IntPtr(at), typeof(T)); }

    /// <summary>A place in "the game" that calls <paramref name="target"/> with the eight values it is given; <paramref name="returnsTo"/> is where that call returns to.</summary>
    private static MakerFn CallSite(long target, out long returnsTo)
    {
        var b = new List<byte>();
        b.AddRange(new byte[] { 0x48, 0x83, 0xEC, 0x48 });                                   // sub rsp, 0x48
        for (int i = 0; i < 4; i++)
        {
            b.AddRange(new byte[] { 0x48, 0x8B, 0x84, 0x24, (byte)(0x70 + 8 * i), 0, 0, 0 }); // mov rax, [rsp+0x70+8i]
            b.AddRange(new byte[] { 0x48, 0x89, 0x44, 0x24, (byte)(0x20 + 8 * i) });          // mov [rsp+0x20+8i], rax
        }
        b.AddRange(new byte[] { 0x48, 0xB8 }); b.AddRange(BitConverter.GetBytes(target));     // mov rax, target
        b.AddRange(new byte[] { 0xFF, 0xD0 });                                               // call rax
        int after = b.Count;
        b.AddRange(new byte[] { 0x48, 0x83, 0xC4, 0x48, 0xC3 });                             // add rsp, 0x48; ret
        long at = Code(b.ToArray());
        returnsTo = at + after;
        return Function<MakerFn>(at);
    }

    public static void Hook()
    {
        IntPtr table = Marshal.AllocHGlobal(8 * 4);
        var seen = new List<string>();
        MakerFn managed = (file, number, kind, node, offset, rotation, start, layer) =>
        {
            seen.Add(file + "," + number + "," + kind + "," + node + "," + offset + "," + rotation + "," + start + "," + layer);
            return 777;
        };
        long target = Marshal.GetFunctionPointerForDelegate(managed).ToInt64();
        byte[] start0 = { 0x48, 0x8B, 0xC4, 0x48, 0x89, 0x58, 0x08 };                        // mov rax, rsp | mov [rax+8], rbx: as both of the game's functions begin
        int plain;
        byte[] filter = EffectSync.FilterCode(table.ToInt64(), target, start0, out plain);
        long maker = Code(filter, new byte[]
        {
            0x89, 0xD3,                    // mov ebx, edx            the number
            0x03, 0x58, 0x40,              // add ebx, [rax+0x40]     and the eighth value
            0x89, 0xD8,                    // mov eax, ebx
            0x48, 0x8B, 0x5C, 0x24, 0x08,  // mov rbx, [rsp+8]
            0xC3
        });
        long known, second, other;
        MakerFn a = CallSite(maker, out known), b = CallSite(maker, out second), c = CallSite(maker, out other);
        long* t = (long*)table;
        t[0] = 12345; t[1] = known; t[2] = second; t[3] = 0;

        Func<MakerFn, int> call = f => f(new IntPtr(0x1122334455), 7, 1, new IntPtr(-4), new IntPtr(5), new IntPtr(6), 0x3F800000, 100);
        Check(call(c) == 107 && seen.Count == 0, "a call from elsewhere goes on into the function");
        Check(call(a) == 777 && call(b) == 777 && seen.Count == 2, "a known one goes to MirageNet");
        Check(seen[0] == "73588229205,7,1,-4,5,6,1065353216,100" && seen[1] == seen[0], "with everything it was called with: " + seen[0]);
        Check(call(Function<MakerFn>(maker + plain)) == 107 && seen.Count == 2, "MirageNet itself calls the function without the test");
        t[0] = 0;
        Check(call(a) == 107 && seen.Count == 2, "an empty table catches nothing");
        GC.KeepAlive(managed);
        Marshal.FreeHGlobal(table);
    }

    public static void CallsAreListedOnce()
    {
        var all = new List<int>(EffectSync.FreeCalls);
        all.AddRange(EffectSync.AttachedCalls);
        Check(all.Count == 40 && new HashSet<int>(all).Count == 40, "40 calls, each once");
        Check(all.TrueForAll(x => x > 0x210000 && x < 0x298000), "all in the player code");
    }

    // ------------------------------------------------------------------------------------------------ a stand-in for the game

    /// <summary>One game's effects and one body in it, laid out as the game has them.</summary>
    private sealed class World : EffectSync.IGame, IDisposable
    {
        public const int NodeCount = 5;
        public readonly byte* Player, Weapon;
        public readonly Dictionary<int, IntPtr> Effects = new Dictionary<int, IntPtr>();
        public readonly Dictionary<int, string> Names = new Dictionary<int, string>();
        public readonly HashSet<string> NotLoaded = new HashSet<string>();
        public readonly List<int> Made = new List<int>();
        private readonly List<IntPtr> _blocks = new List<IntPtr>();
        private int _next = 100;

        public World(float x, float z)
        {
            Player = Body(NodeCount);
            Weapon = Body(1);
            *(byte**)(Player + PlayerSync.Weapon) = Weapon;
            *(uint*)(Weapon + 0x24C) = 1;       // out
            *(uint*)(Player + 0x318) = 0x80000000;
            Player[0x746] = 2;
            for (int i = 0; i < NodeCount; i++) Put(PlayerNode(i), x + i, 1f, z);
        }

        public void Dispose() { foreach (IntPtr p in _blocks) Marshal.FreeHGlobal(p); }

        private byte* Take(int size)
        {
            IntPtr p = Marshal.AllocHGlobal(size + 16);
            _blocks.Add(p);
            byte* b = (byte*)((p.ToInt64() + 15) & ~15L);
            for (int i = 0; i < size; i++) b[i] = 0;
            return b;
        }

        private byte* Scene(int nodes)
        {
            byte* scene = Take(0x28);
            byte** list = (byte**)Take(8);
            *list = Take(nodes * 0x100);
            *(byte***)(scene + 0x10) = list;
            *(ushort*)(scene + 0x18) = (ushort)nodes;
            for (int i = 0; i < nodes; i++) Put(*list + i * 0x100, 0, 0, 0);
            return scene;
        }

        private byte* Body(int nodes)
        {
            byte* b = Take(0x800), model = Take(0x100);
            *(byte**)(b + 0x68) = Scene(nodes);
            *(byte**)(b + 0x70) = model;
            *(float*)(model + 0x8C) = 1f;
            for (int i = 0; i < 4; i++) ((float*)(b + 0x110))[i] = 1f;
            return b;
        }

        public byte* PlayerNode(int i) { return **(byte***)(*(byte**)(Player + 0x68) + 0x10) + i * 0x100; }
        public byte* NodeOf(int handle) { return **(byte***)(*(byte**)((byte*)Effects[handle] + 0x40) + 0x10); }
        public static float Alpha(byte* body) { return *(float*)(*(byte**)(body + 0x70) + 0x8C); }
        public static void SetAlpha(byte* body, float v) { *(float*)(*(byte**)(body + 0x70) + 0x8C) = v; }

        /// <summary>A node at a place in the world, without a turn.</summary>
        public static void Put(byte* node, float x, float y, float z)
        {
            foreach (int at in new[] { 0x00, 0xC0 })
            {
                float* m = (float*)(node + at);
                for (int i = 0; i < 16; i++) m[i] = i % 5 == 0 ? 1f : 0f;
                m[12] = x; m[13] = y; m[14] = z;
            }
        }

        public IntPtr Find(int handle)
        {
            IntPtr e;
            return Effects.TryGetValue(handle, out e) ? e : IntPtr.Zero;
        }

        public int Make(string file, int number, int kind, IntPtr node, byte owner)
        {
            if (NotLoaded.Contains(file)) return 0;
            byte* e = Take(0x90);
            for (int i = 0; i < 8; i++) ((float*)(e + 0x10))[i] = 1f;
            int handle = _next++;
            *(int*)(e + 0x30) = handle;
            *(byte**)(e + 0x40) = Scene(1);
            *(uint*)(e + 0x50) = (uint)(owner & 0xF) | (node == IntPtr.Zero ? 0u : 0x10u);
            *(int*)(e + 0x54) = kind;
            *(float*)(e + 0x58) = 1f;
            Effects[handle] = (IntPtr)e;
            Names[handle] = file + "#" + number;
            Made.Add(handle);
            *(byte**)(NodeOf(handle) + 0x50) = (byte*)node;
            Placed((IntPtr)NodeOf(handle));
            return handle;
        }

        /// <summary>The player's own code makes an effect, and MirageNet hears of it as the hook tells it.</summary>
        public int OwnMove(string file, int number, float x, float y, float z, byte* node = null)
        {
            int h = Make(file, number, 1, (IntPtr)node, 0);
            if (h != 0) { float* m = (float*)NodeOf(h); m[12] = x; m[13] = y; m[14] = z; Placed((IntPtr)NodeOf(h)); }
            EffectSync.OnMade(h, file, number, 1, (IntPtr)node);
            return h;
        }

        public void Placed(IntPtr at)
        {
            byte* node = (byte*)at, parent = *(byte**)(node + 0x50);
            float* l = (float*)node, w = (float*)(node + 0xC0);
            for (int i = 0; i < 16; i++) w[i] = l[i];
            if (parent == null) return;
            float* p = (float*)(parent + 0xC0);
            for (int row = 0; row < 4; row++)
                for (int col = 0; col < 4; col++)
                    w[4 * row + col] = l[4 * row] * p[col] + l[4 * row + 1] * p[4 + col] + l[4 * row + 2] * p[8 + col] + l[4 * row + 3] * p[12 + col];
        }

        public void Detach(IntPtr effect)
        {
            byte* e = (byte*)effect, node = **(byte***)(*(byte**)(e + 0x40) + 0x10);
            for (int i = 0; i < 16; i++) ((float*)node)[i] = ((float*)(node + 0xC0))[i];
            *(byte**)(node + 0x50) = null;
            *(uint*)(e + 0x50) &= ~0x10u;
        }

        public void RunOut(IntPtr effect) { *(uint*)((byte*)effect + 0x50) |= 0x1000000; }

        public void FadeOut(IntPtr effect, int frames)
        {
            byte* e = (byte*)effect;
            if ((*(uint*)(e + 0x50) & 0x10000) != 0) return;
            *(uint*)(e + 0x50) |= 0x10000;
            *(float*)(e + 0x5C) = -*(float*)(e + 0x58) / frames;
        }

        public void Kill(int handle) { Effects.Remove(handle); }

        /// <summary>A frame: what is attached moves along, what is told to end does.</summary>
        public void Step()
        {
            foreach (int h in new List<int>(Effects.Keys))
            {
                byte* e = (byte*)Effects[h];
                uint flags = *(uint*)(e + 0x50);
                if ((flags & 0x10000) != 0)
                {
                    *(float*)(e + 0x58) += *(float*)(e + 0x5C);
                    if (*(float*)(e + 0x58) <= 0.001f) { Kill(h); continue; }
                }
                else if ((flags & 0x1000000) != 0 && ++*(int*)(e + 0x88) > 20) { Kill(h); continue; } // its last particles
                Placed((IntPtr)NodeOf(h));
            }
        }

        public List<string> Showing(bool alsoEnding)
        {
            var l = new List<string>();
            foreach (KeyValuePair<int, IntPtr> kv in Effects)
                if (alsoEnding || (*(uint*)((byte*)kv.Value + 0x50) & 0x1010000) == 0) l.Add(Names[kv.Key]);
            l.Sort();
            return l;
        }
    }

    /// <summary>Two games: the one of the player who moves (A) and one that watches (B), with messages in between.</summary>
    private sealed class Two : IDisposable
    {
        public readonly World A = new World(10f, 20f), B = new World(10f, 20f);
        public EffectWire.Message Last;
        public int Sent;
        public Func<bool> Loses = () => false;
        public const int Net = 1;

        public Two() { EffectSync.Reset(); EffectSync.ShowOthers = true; EffectSync.Game = A; EffectSync.Tell((IntPtr)A.Player); }
        public void Dispose() { EffectSync.Reset(); EffectSync.Game = null; A.Dispose(); B.Dispose(); }

        /// <summary>A frame of both games: A's tells, B's shows, then both games' own updates (<paramref name="move"/> is A's player).</summary>
        public void Frame(Action move = null)
        {
            EffectSync.Game = A;
            EffectWire.Message m = EffectSync.Tell((IntPtr)A.Player);
            if (m != null)
            {
                Sent++;
                EffectWire.Message read;
                Check(EffectWire.TryRead(EffectWire.Write(m), 0, out read), "every message can be read");
                if (!Loses()) Last = read;
            }
            else Last = null; // (after half a second without one)
            EffectSync.Game = B;
            EffectSync.Show((IntPtr)B.Player, Net, Last);
            EffectSync.FadeBody(B.Player, Net);
            B.Step();
            EffectSync.Game = A;
            if (move != null) move();
            A.Step();
        }

        public void Same(string when)
        {
            string a = string.Join(" ", A.Showing(false).ToArray()), b = string.Join(" ", B.Showing(false).ToArray());
            Check(a == b, when + ": the player sees [" + a + "], the others [" + b + "]");
        }
    }

    /// <summary>
    /// The finisher the tenth test missed (sub_1402885E0): three discs on the floor in their colours, a ring that jumps
    /// from one to the next, the discs closing in, the last disc, and a body that is gone meanwhile.
    /// </summary>
    public static void RhythmMixer()
    {
        for (int loss = 0; loss <= 30; loss += 30)
            using (var g = new Two())
            {
                var r = new Random(loss);
                g.Loses = () => r.Next(100) < loss;
                World a = g.A, b = g.B;
                float[][] colours = { new[] { 1.5f, 0.6f, 0f, 1f }, new[] { 0.4f, 1.1f, 1f, 1f }, new[] { 0.9f, 1f, 0.3f, 1f } };
                var discs = new int[3];
                Func<int, float, float[]> place = (k, radius) => new[] { 10f + (float)Math.Sin(0.7 - k * 2.0943952) * radius, 0f, 20f + (float)Math.Cos(0.7 - k * 2.0943952) * radius };
                g.Frame(() =>
                {
                    for (int k = 0; k < 3; k++)
                    {
                        float[] p = place(k, 3.5f);
                        discs[k] = a.OwnMove("p_st_20_rmr", 7, p[0], p[1], p[2]);
                        for (int c = 0; c < 4; c++) ((float*)((byte*)a.Effects[discs[k]] + 0x20))[c] = colours[k][c]; // set after it was made
                    }
                });
                for (int i = 0; i < 20; i++) g.Frame();
                g.Same("the discs are there");
                Check(b.Effects.Count == 3, "three of them");
                for (int k = 0; k < 3; k++)
                {
                    float[] p = place(k, 3.5f);
                    int h = b.Made[k];
                    float* m = (float*)(b.NodeOf(h) + 0xC0), col = (float*)((byte*)b.Effects[h] + 0x20);
                    Check(Near(m[12], p[0], 0.01f) && Near(m[13], p[1], 0.01f) && Near(m[14], p[2], 0.01f), "disc " + k + " lies where the player sees it");
                    for (int c = 0; c < 4; c++) Check(Near(col[c], colours[k][c], 0.01f), "in its colour");
                    Check((*(uint*)((byte*)b.Effects[h] + 0x50) & 0xF) == 2, "as an effect of that player");
                }

                // the player rises and fades out over 8 frames
                *(uint*)(a.Player + 0x318) |= 0x10;
                for (int i = 1; i <= 8; i++) { float v = 1f - i / 8f; g.Frame(() => World.SetAlpha(a.Player, v)); }
                for (int i = 0; i < 12; i++) g.Frame();
                Check(World.Alpha(b.Player) == 0f && World.Alpha(b.Weapon) == 0f, "the others don't see the player any more, nor the keyblade");

                // the ring on one disc after the other
                for (int beat = 0; beat < 3; beat++)
                {
                    int ring = 0, k = beat;
                    g.Frame(() => { float[] p = place(k, 3.5f); ring = a.OwnMove("p_st_20_rmr", 0x10, p[0], p[1], p[2]); });
                    for (int i = 0; i < 15; i++) g.Frame();
                    g.Same("beat " + beat);
                    Check(b.Showing(false).Contains("p_st_20_rmr#16"), "the ring shows");
                    g.Frame(() => a.RunOut(a.Effects[ring]));
                    for (int i = 0; i < 12; i++) g.Frame();
                    Check(!b.Showing(false).Contains("p_st_20_rmr#16"), "and goes");
                }

                // the discs close in
                for (int i = 24; i >= 0; i--)
                {
                    float radius = i / 24f * 1.75f + 1.75f;
                    g.Frame(() => { for (int k = 0; k < 3; k++) { float[] p = place(k, radius); float* m = (float*)a.NodeOf(discs[k]); m[12] = p[0]; m[14] = p[2]; } });
                }
                for (int i = 0; i < 10; i++) g.Frame();
                for (int k = 0; k < 3; k++)
                {
                    float[] p = place(k, 1.75f);
                    float* m = (float*)(b.NodeOf(b.Made[k]) + 0xC0);
                    Check(Near(m[12], p[0], 0.01f) && Near(m[14], p[2], 0.01f), "disc " + k + " closed in for the others, too");
                }
                int last = 0;
                g.Frame(() => last = a.OwnMove("p_st_20_rmr", 8, 10f, 0f, 20f));
                for (int i = 0; i < 15; i++) g.Frame();
                g.Same("the last disc");

                // the end: everything runs out, the player is back
                g.Frame(() =>
                {
                    *(uint*)(a.Player + 0x318) &= ~0x10u;
                    a.RunOut(a.Effects[last]);
                    foreach (int d in discs) a.RunOut(a.Effects[d]);
                });
                for (int i = 1; i <= 8; i++) { float v = i / 8f; g.Frame(() => World.SetAlpha(a.Player, v)); }
                Check(loss > 0 || World.Alpha(b.Player) > 0.7f && World.Alpha(b.Player) < 1f, "the player fades back in, not at once");
                for (int i = 0; i < 80; i++) g.Frame();
                Check(b.Effects.Count == 0 && a.Effects.Count == 0, "nothing is left: " + string.Join(" ", b.Showing(true).ToArray()));
                Check(World.Alpha(b.Player) == 1f && World.Alpha(b.Weapon) == 1f, "the player is there again, all of them");
                Check(b.Made.Count == 7, "every effect was made once: " + b.Made.Count);
                Check(g.Last == null, "and nothing more is sent");
                int sent = g.Sent;
                for (int i = 0; i < 50; i++) g.Frame();
                Check(g.Sent == sent, "as long as nothing happens");
            }
    }

    /// <summary>Attached to a node of the player, to something else (a projectile), let go, growing, fading.</summary>
    public static void AttachedAndMoving()
    {
        using (var g = new Two())
        {
            World a = g.A, b = g.B;
            World.Put(b.PlayerNode(3), 50f, 5f, 60f); // the others' picture of the player is a little behind: somewhere else
            int glow = 0;
            g.Frame(() =>
            {
                glow = a.OwnMove("p_sl_com_00", 0, 0f, 0f, 0.4f, a.PlayerNode(3));
                for (int i = 0; i < 3; i++) ((float*)((byte*)a.Effects[glow] + 0x10))[i] = 0f; // it starts at size 0
            });
            g.Frame();
            int there = b.Made[0];
            float* m = (float*)(b.NodeOf(there) + 0xC0);
            Check(*(byte**)(b.NodeOf(there) + 0x50) == b.PlayerNode(3), "it hangs on the same node of the player there");
            Check(Near(m[12], 50f, 0.01f) && Near(m[13], 5f, 0.01f) && Near(m[14], 60.4f, 0.01f), "at the same place on it");
            for (int i = 1; i <= 10; i++)
            {
                float size = i / 10f;
                g.Frame(() => { for (int k = 0; k < 3; k++) ((float*)((byte*)a.Effects[glow] + 0x10))[k] = size; });
            }
            g.Frame();
            Check(Near(((float*)((byte*)b.Effects[there] + 0x10))[1], 1f, 0.01f), "it grows with the player's");
            World.Put(b.PlayerNode(3), 51f, 5f, 61f);
            g.Frame();
            Check(Near(m[12], 51f, 0.01f), "and moves with the player there");

            // let go: it stays where the player's game has it
            g.Frame(() => a.Detach(a.Effects[glow]));
            g.Frame();
            float* own = (float*)(a.NodeOf(glow) + 0xC0);
            Check(*(byte**)(b.NodeOf(there) + 0x50) == null && Near(m[12], own[12], 0.01f) && Near(m[14], own[14], 0.01f), "then it stays in the world, where the player let it go");
            g.Frame(() => a.FadeOut(a.Effects[glow], 30));
            for (int i = 0; i < 5; i++) g.Frame();
            float left = *(float*)((byte*)b.Effects[there] + 0x58), mine = *(float*)((byte*)a.Effects[glow] + 0x58);
            Check(Near(left, mine, 0.12f), "it fades as fast as the player's: " + left + ", " + mine);
            for (int i = 0; i < 40; i++) g.Frame();
            Check(b.Effects.Count == 0, "and is gone");

            // on something that is not the player
            World.Put(a.Weapon + 0x400, 0, 0, 0);
            byte* shot = a.Weapon + 0x400; // (any node will do)
            World.Put(shot, 1f, 2f, 3f);
            g.Frame(() => a.OwnMove("p_dl_ma0_00", 3, 0f, 3f, 0f, shot));
            g.Frame();
            float* f = (float*)(b.NodeOf(b.Made[1]) + 0xC0);
            Check(*(byte**)(b.NodeOf(b.Made[1]) + 0x50) == null && Near(f[12], 1f, 0.01f) && Near(f[13], 5f, 0.01f), "on a projectile: free in the world");
            for (int i = 0; i < 10; i++) { float x = 1f + i; g.Frame(() => World.Put(shot, x, 2f, 3f)); }
            g.Frame();
            Check(Near(f[12], 10f, 0.01f), "following it");
            g.Frame(() => a.Kill(a.Made[1])); // it hits: gone without a word
            for (int i = 0; i < EffectSync.CutFade + 4; i++) g.Frame();
            Check(b.Effects.Count == 0, "and soon gone for the others");
        }
    }

    /// <summary>Short ones, lost packets, files that are not there, players who leave.</summary>
    public static void OddCases()
    {
        using (var g = new Two())
        {
            World a = g.A, b = g.B;
            // over before the others heard of it: it plays there all the same, but not for ever
            bool lose = true;
            g.Loses = () => lose;
            int flash = 0;
            g.Frame(() => flash = a.OwnMove("p_dl_go0_00", 2, 0, 0, 0));
            g.Frame(); g.Frame();
            g.Frame(() => a.Kill(flash));
            lose = false;
            for (int i = 0; i < 5; i++) g.Frame();
            Check(b.Showing(false).Contains("p_dl_go0_00#2"), "a short effect whose first packets were lost is made up for");
            for (int i = 0; i < 60; i++) g.Frame();
            Check(b.Showing(false).Count == 1, "it plays to its own end");
            for (int i = 0; i < EffectSync.LateFrames; i++) g.Frame();
            Check(b.Effects.Count == 0 && b.Made.Count == 1, "or, if it has none, for two seconds");

            // one that is already on its way out is not worth it
            lose = true;
            g.Frame(() => flash = a.OwnMove("p_dl_go1_00", 4, 0, 0, 0));
            g.Frame(() => a.RunOut(a.Effects[flash]));
            g.Frame();
            lose = false;
            for (int i = 0; i < 60; i++) g.Frame();
            Check(b.Made.Count == 1, "an ending one is not started any more");

            // a file that is not loaded here: tried for a second, then left alone
            b.NotLoaded.Add("p_dl_st1_00");
            g.Frame(() => flash = a.OwnMove("p_dl_st1_00", 3, 0, 0, 0));
            for (int i = 0; i < 20; i++) g.Frame();
            Check(b.Effects.Count == 0, "not shown");
            b.NotLoaded.Clear();
            g.Frame();
            Check(b.Effects.Count == 1, "but as soon as it is there");
            g.Frame(() => a.Kill(flash));
            for (int i = 0; i < 40; i++) g.Frame();

            // an unknown file, or one that could not be made: nothing to tell
            g.Frame(() => { a.OwnMove("p_new_00", 1, 0, 0, 0); EffectSync.OnMade(0, "p_dl_go0_00", 1, 1, IntPtr.Zero); EffectSync.OnMade(5000, "p_dl_go0_00", 300, 1, IntPtr.Zero); });
            g.Frame();
            Check(g.Last == null || g.Last.Effects.Count == 0, "nothing the others could show");

            // the player leaves: what was there fades
            g.Frame(() => { for (int i = 0; i < 40; i++) a.OwnMove("p_dl_te1_00", 0, i, 0, 0); });
            for (int i = 0; i < 3; i++) g.Frame();
            Check(b.Effects.Count == EffectWire.MaxEffects, "never more than " + EffectWire.MaxEffects + " at a time: " + b.Effects.Count);
            EffectSync.Game = b;
            EffectSync.Forget(Two.Net);
            for (int i = 0; i < EffectSync.CutFade + 1; i++) b.Step();
            Check(b.Effects.Count == 0, "gone with their player");
        }
        using (var g = new Two()) // turned off: still told, not shown
        {
            EffectSync.ShowOthers = false;
            g.Frame(() => g.A.OwnMove("p_st_13_gsd", 7, 0, 0, 0));
            for (int i = 0; i < 5; i++) g.Frame();
            Check(g.Last.Effects.Count == 1 && g.B.Effects.Count == 0, "[Arena] ShowMoveEffects=false");
            EffectSync.ShowOthers = true;
        }
        using (var g = new Two()) // hundreds one after the other: the ids go round
        {
            for (int i = 0; i < 600; i++)
            {
                int h = 0;
                g.Frame(() => h = g.A.OwnMove("p_dl_pe0_00", i % 50, 0, 0, 0));
                g.Frame(); g.Frame();
                Check(g.B.Showing(false).Contains("p_dl_pe0_00#" + i % 50), "effect " + i + " shows");
                g.A.Kill(h);
            }
            Check(g.B.Made.Count == 600, "each once");
            Check(g.B.Effects.Count < 20, "and none stays: " + g.B.Effects.Count);
        }
        EffectSync.Tell(IntPtr.Zero); // no match: the game's effects are nobody's business
        EffectSync.OnMade(1, "p_st_20_rmr", 7, 1, IntPtr.Zero);
        Check(EffectSync.Tell(IntPtr.Zero) == null, "nothing without a player");
    }

    /// <summary>The game also hides a player whose camera is too close; the others must not lose sight of them for that.</summary>
    public static void OnlyWhatIsMeant()
    {
        using (var g = new Two())
        {
            World a = g.A, b = g.B;
            World.SetAlpha(a.Player, 0f);
            for (int i = 0; i < 20; i++) g.Frame();
            Check(World.Alpha(b.Player) == 1f && g.Sent == 0, "the camera behind the player is nobody else's business");
            *(uint*)(a.Player + 0x318) |= 0x2000000; // Ghost Drive's finisher: gone, and a little bigger
            *(float*)(a.Player + 0x110) = 1.75f;
            for (int i = 0; i < 3; i++) g.Frame();
            Check(World.Alpha(b.Player) == 0f && Near(*(float*)(b.Player + 0x114), 1.75f, 0.01f) && Near(*(float*)(b.Weapon + 0x110), 1.75f, 0.01f), "but a move is");
            *(uint*)(a.Player + 0x318) &= ~0x2000000u;
            *(float*)(a.Player + 0x110) = 1f;
            World.SetAlpha(a.Player, 0.5f);
            g.Frame(); g.Frame();
            Check(Near(World.Alpha(b.Player), 0.5f, 0.01f), "also while they come back");
            World.SetAlpha(a.Player, 1f);
            g.Frame(); g.Frame();
            Check(World.Alpha(b.Player) == 1f && *(float*)(b.Player + 0x114) == 1f && *(float*)(b.Weapon + 0x110) == 1f, "and then they are there");
            World.SetAlpha(a.Player, 0.3f);
            g.Frame(); g.Frame();
            Check(World.Alpha(b.Player) == 1f, "the camera again: nothing");

            // a keyblade that is put away stays put away
            *(uint*)(b.Weapon + 0x24C) = 0;
            World.SetAlpha(b.Weapon, 0f);
            *(uint*)(a.Player + 0x318) |= 0x10;
            g.Frame(); g.Frame();
            World.SetAlpha(a.Player, 1f);
            g.Frame(); g.Frame();
            Check(World.Alpha(b.Player) == 1f && World.Alpha(b.Weapon) == 0f, "the keyblade is not shown by it");
            // a fade of the remote copy's own does not get in the way
            *(uint*)(b.Player + 0x194) |= 2;
            World.SetAlpha(a.Player, 0.2f);
            g.Frame(); g.Frame();
            Check((*(uint*)(b.Player + 0x194) & 2) == 0 && Near(World.Alpha(b.Player), 0.2f, 0.01f), "their own game decides");
            // gone while they were hidden: the next character of theirs is as usual
            EffectSync.Forget(Two.Net);
            World.SetAlpha(b.Player, 1f);
            Check(!EffectSync.FadeBody(b.Player, Two.Net) && World.Alpha(b.Player) == 1f, "a new character is not touched");
        }
    }
}
