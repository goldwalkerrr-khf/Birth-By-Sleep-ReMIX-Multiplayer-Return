using System;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// The PSP game's network library as it survives in the PC port: its state and per-player buffers are intact
    /// (see docs/RE-NOTES.md §8); only the ad-hoc transport was removed. MirageNet re-creates that transport by
    /// reading and writing these globals from the game thread.
    /// </summary>
    public static unsafe class NetLib
    {
        // RVAs (Steam build 0x669E3897)
        public const long RvaMode = 0x8F8B208;          // int: current library mode (0 off, 1 joining, 2 lobby presence, 3 match)
        public const long RvaRequestedMode = 0x8F8B20C; // int: pending mode change (-1 none), consumed by sub_1401ACC10
        public const long RvaFlags = 0x8F8B210;         // uint: 0x4 connected, 0x80 net game on, 0x200 want presence, 0x400 presence up...
        public const long RvaConnState = 0x8F8B228;     // int: 1 init, 2 joining, 5 joined, 12 connected, 19 net game, 20 disconnected...
        public const long RvaNickname = 0x8F8B218;      // char[16]: local nickname (set by sub_1401AD860)
        public const long RvaProfiles = 0x8F88080;      // 6 x 0x26: per-player profile (nickname...)
        public const long RvaSlotsA = 0x8F88170;        // 6 x 0x404: match buffers (slot 0 = me)
        public const long RvaSlotsB = 0x8F899F0;        // 6 x 0x404: lobby presence buffers (slot 0 = me)
        public const long RvaLastTime = 0x8F89988;      // 6 x float: network clock at last packet
        public const long RvaInterval = 0x8F899A0;      // 6 x float: interval between packets
        public const long RvaClock = 0x8F881B0;         // float: network clock of channel A (slot A0 + 0x40)
        public const long RvaClockB = 0x8F89A30;        // float: network clock of channel B (slot B0 + 0x40)
        public const long RvaFrameDelta = 0x86A400;     // float: game frame delta in frames (1.0 per frame at full speed)
        public const long RvaStatus = 0x10F9EEB0;       // save status (sub_140285550; PSP 0x09F19AE0): +0x35 keyblade id
        public const long RvaPlayerCount = 0x8F88054;   // int: players in the match (sub_1401AD4E0; PSP 0x09F3A0BC)
        public const long RvaPlayerWords = 0x8F88068;   // int[6]: player number of the player in each slot, [0] = me (sub_1401AD4C0; PSP 0x09F3A0E8)
        public const long RvaGameMaster = 0x8F88058;    // int: this player hosts the match (sub_1401AD6D0; PSP IsGameMaster 0x09F3A0A8)

        public const int SlotStride = 0x404;
        public const int SlotBytes = 0x400;
        public const int ProfileBytes = 0x26;
        public const int MaxSlots = 6;

        public static int Mode { get { return *(int*)Native.Rva(RvaMode); } }
        public static int RequestedMode { get { return *(int*)Native.Rva(RvaRequestedMode); } set { *(int*)Native.Rva(RvaRequestedMode) = value; } }
        public static uint Flags { get { return *(uint*)Native.Rva(RvaFlags); } set { *(uint*)Native.Rva(RvaFlags) = value; } }
        public static int ConnState { get { return *(int*)Native.Rva(RvaConnState); } set { *(int*)Native.Rva(RvaConnState) = value; } }

        /// <summary>
        /// The match host flag. The PSP's NetPdpA_Create set it for the recruiter when the match connection opened;
        /// the PC's match-mode entry (0x1401AC7C0) still clears it but nothing sets it. The enemies' takeover check
        /// reads it (0x1402D7111).
        /// </summary>
        public static int GameMaster { get { return *(int*)Native.Rva(RvaGameMaster); } set { *(int*)Native.Rva(RvaGameMaster) = value; } }

        public static byte* SlotA(int i) { return (byte*)Native.Rva(RvaSlotsA + (long)i * SlotStride); }
        public static byte* SlotB(int i) { return (byte*)Native.Rva(RvaSlotsB + (long)i * SlotStride); }
        public static byte* Profile(int i) { return (byte*)Native.Rva(RvaProfiles + (long)i * ProfileBytes); }

        public static float Clock { get { return *(float*)Native.Rva(RvaClock); } set { *(float*)Native.Rva(RvaClock) = value; } }

        /// <summary>The game's frame delta, which the PSP library added to its clocks every frame (task 40000).</summary>
        public static float FrameDelta
        {
            get
            {
                float d = *(float*)Native.Rva(RvaFrameDelta);
                return d >= 0f && d <= 10f ? d : 1f;
            }
        }

        /// <summary>Advances both channel clocks by one game frame, as the PSP's receive functions did.</summary>
        public static void AdvanceClocks() { AdvanceClocks(FrameDelta); }

        /// <summary>The real time the last frame took, in frames, also while a lockstep game stands still and its own step is 0.</summary>
        public static float RealDelta
        {
            get
            {
                float d = *(float*)Native.Rva(0x86A404);
                return d > 0f && d <= 60f ? d : 1f;
            }
        }

        public static void AdvanceClocks(float d)
        {
            *(float*)Native.Rva(RvaClock) += d;
            *(float*)Native.Rva(RvaClockB) += d;
            _time += d;
        }

        // ---- how regularly each player's packets come, for PlayerSync.MoveSmoothing: in game time (1 = 1/60 s), the unit
        //      the movement is applied in. A frame that took three times as long is a gap of 3, not of 1.
        private const int GapsKept = 32;
        private static double _time;
        private static readonly double[] LastPacketTime = new double[MaxSlots];
        private static readonly float[][] Gaps = NewGaps();
        private static readonly int[] GapCount = new int[MaxSlots], GapNext = new int[MaxSlots];
        private static readonly float[] SmoothingOf = new float[MaxSlots];

        private static float[][] NewGaps()
        {
            var g = new float[MaxSlots][];
            for (int i = 0; i < g.Length; i++) g[i] = new float[GapsKept];
            return g;
        }

        /// <summary>Over how many frames player <paramref name="i"/> closes in on its received position now.</summary>
        public static float Smoothing(int i) { return Math.Max(1f, SmoothingOf[i]); }

        /// <summary>Notes a packet of player <paramref name="i"/> that this frame applies.</summary>
        private static void NoteGap(int i)
        {
            double gap = _time - LastPacketTime[i];
            LastPacketTime[i] = _time;
            if (gap <= 0 || gap > 60) return; // the first one, or a pause
            Gaps[i][GapNext[i]] = (float)gap;
            GapNext[i] = (GapNext[i] + 1) % GapsKept;
            if (GapCount[i] < GapsKept) GapCount[i]++;
            SmoothingOf[i] = PlayerSync.MoveSmoothing(Gaps[i], GapCount[i]);
        }

        /// <summary>Forgets how player <paramref name="i"/>'s packets came (another player may get the slot).</summary>
        public static void ForgetGaps(int i) { GapCount[i] = GapNext[i] = 0; SmoothingOf[i] = 1f; }

        /// <summary>Clock time between the last two packets of player <paramref name="i"/> (PSP 0x088C5208).</summary>
        public static float Interval(int i) { return *((float*)Native.Rva(RvaInterval) + i); }

        /// <summary>Keyblade id in the local save status (status +0x35).</summary>
        public static byte LocalKeyblade() { return *((byte*)Native.Rva(RvaStatus) + 0x35); }

        /// <summary>Records a new packet for player <paramref name="i"/>: interval = now - last, last = now.</summary>
        public static void MarkReceived(int i)
        {
            float now = Clock;
            float* last = (float*)Native.Rva(RvaLastTime) + i;
            float* interval = (float*)Native.Rva(RvaInterval) + i;
            *interval = now - *last;
            *last = now;
            NoteGap(i);
        }

        /// <summary>
        /// Player <paramref name="i"/> is still there although no packet came: its age starts again at 0 (the arena counts
        /// a player as gone at 600, see <see cref="PlayerHold"/>), and nothing else changes.
        /// </summary>
        public static void KeepPresent(int i) { *((float*)Native.Rva(RvaLastTime) + i) = Clock; }

        /// <summary>Player <paramref name="i"/> is not there any more: for the game their last packet is older than the 600 frames it waits.</summary>
        public static void CountAsSilent(int i, float age = 610f) { *((float*)Native.Rva(RvaLastTime) + i) = Clock - age; }

        public static byte[] Copy(byte* src, int count)
        {
            var b = new byte[count];
            for (int i = 0; i < count; i++) b[i] = src[i];
            return b;
        }

        public static void Write(byte* dst, byte[] src, int count)
        {
            for (int i = 0; i < count; i++) dst[i] = src[i];
        }

        public static void Clear(byte* dst, int count)
        {
            for (int i = 0; i < count; i++) dst[i] = 0;
        }

        public static string ReadCString(byte* p, int max)
        {
            int n = 0;
            while (n < max && p[n] != 0) n++;
            return new string((sbyte*)p, 0, n, System.Text.Encoding.ASCII);
        }

        public static string ReadCString(byte[] buf, int offset, int max)
        {
            int n = 0;
            while (n < max && offset + n < buf.Length && buf[offset + n] != 0) n++;
            return System.Text.Encoding.ASCII.GetString(buf, offset, n);
        }

        public static string Describe()
        {
            return string.Format("mode={0} req={1} conn={2} flags=0x{3:X}", Mode, RequestedMode, ConnState, Flags);
        }

        // ---- the library's own lifecycle functions (all orphaned in the PC port: nothing calls the start function)
        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate void GameFn();

        private static GameFn _start, _stop, _update, _term;

        /// <summary>
        /// Binds sub_1401AD600 (start: register the library task id 40000 + init), sub_1401AD3D0 (stop: unregister),
        /// sub_1401ACC10 (the per-frame state machine) and sub_1401AD1E0 (reset). Entry bytes are verified first.
        /// </summary>
        public static void BindGameFunctions()
        {
            _start = Bind(0x1AD600, "48 83 EC 28 4C 8D 0D 25 F4 FF FF BA");
            _stop = Bind(0x1AD3D0, "48 83 EC 28 33 C9 E8 15 1D 1A 00 B9");
            _update = Bind(0x1ACC10, "48 83 EC 28 8B 0D F2 E5 DD 08 85 C9");
            _term = Bind(0x1AD1E0, "48 83 EC 28 F7 05 22 E0 DD 08 00 00");
        }

        private static GameFn Bind(long rva, string expected)
        {
            byte[] want = Hex(expected);
            byte* p = (byte*)Native.Rva(rva);
            for (int i = 0; i < want.Length; i++)
            {
                if (p[i] != want[i]) throw new InvalidOperationException("network library function at RVA 0x" + rva.ToString("X") + " does not match");
            }
            return (GameFn)System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer(Native.Rva(rva), typeof(GameFn));
        }

        /// <summary>Game thread only. Registers the library task and initialises the library (conn 1, mode 0).</summary>
        public static void GameStart() { _start(); }
        /// <summary>Game thread only. Unregisters the library task.</summary>
        public static void GameStop() { _stop(); }
        /// <summary>Game thread only. Runs the library state machine once (processes a pending mode request).</summary>
        public static void GameUpdate() { _update(); }
        /// <summary>Game thread only. Resets the library state.</summary>
        public static void GameTerm() { _term(); }

        /// <summary>
        /// The PC port folded the lobby branch of the network-player setup (sub_140270EB0, PSP 0x08989878) onto a NULL
        /// buffer: it writes the local appearance data to address 0x168 and a value to address 0xC, which would crash
        /// the moment the lobby goes online. These two patches point those writes back at presence buffer B[0],
        /// exactly as the PSP did. They change nothing in normal (offline) play because that branch never runs.
        /// </summary>
        public static void InstallLobbyRepairs()
        {
            long slotB0 = Native.Rva(RvaSlotsB).ToInt64();

            // 0x140270FAE: mov edi,0x168 | mov [rsi+0x736],cl | xor edx,edx | mov ecx,edi | lea r8d,[rdi-0x5C]
            CodePatch.Install("lobby appearance buffer", 0x270FAE,
                Hex("BF 68 01 00 00 88 8E 36 07 00 00 33 D2 8B CF 44 8D 47 A4"),
                cave =>
                {
                    var b = new System.Collections.Generic.List<byte>();
                    b.AddRange(Hex("88 8E 36 07 00 00"));              // mov byte ptr [rsi+0x736], cl
                    b.AddRange(Hex("48 BF")); b.AddRange(BitConverter.GetBytes(slotB0 + 0x168)); // mov rdi, &B0[0x168]
                    b.AddRange(Hex("33 D2"));                          // xor edx, edx
                    b.AddRange(Hex("48 8B CF"));                       // mov rcx, rdi
                    b.AddRange(Hex("41 B8 0C 01 00 00"));              // mov r8d, 0x10C   (memset size)
                    return b.ToArray();                                // → back to the memset call
                });

            // 0x140271046: mov dword ptr [0xC], ebx
            CodePatch.Install("lobby presence word", 0x271046,
                Hex("89 1C 25 0C 00 00 00"),
                cave =>
                {
                    var b = new System.Collections.Generic.List<byte>();
                    b.AddRange(Hex("48 B8")); b.AddRange(BitConverter.GetBytes(slotB0 + 0xC));  // mov rax, &B0[0xC]
                    b.AddRange(Hex("89 18"));                          // mov dword ptr [rax], ebx
                    return b.ToArray();
                });

            // sub_140520E00 is the PSP's immediate-mode "get N vertices" call (sceGu-style). The PC stubbed it to
            // return NULL; the online-wait overlay (CGOnlineWait::Draw) and the old FontEx text renderer write vertices
            // through it without a NULL check, so the online lobby crashed writing to address 0 (crash dump,
            // 2026-12-19). Return a private scratch buffer instead: those draws become invisible no-ops.
            const int ScratchBytes = 1 << 20;
            IntPtr scratch = Native.VirtualAlloc(IntPtr.Zero, new UIntPtr(ScratchBytes), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
            if (scratch == IntPtr.Zero) throw new InvalidOperationException("could not allocate the vertex scratch buffer");
            var stub = new System.Collections.Generic.List<byte>();
            stub.AddRange(Hex("48 B8")); stub.AddRange(BitConverter.GetBytes(scratch.ToInt64()));       // mov rax, scratch
            stub.AddRange(Hex("C3"));                                                                  // ret
            CodePatch.Replace("legacy vertex buffer", 0x520E00, Hex("33 C0 C3 CC CC CC CC CC CC CC CC"), stub.ToArray());
        }

        private static byte[] Hex(string s)
        {
            string[] parts = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var b = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++) b[i] = Convert.ToByte(parts[i], 16);
            return b;
        }
    }
}
