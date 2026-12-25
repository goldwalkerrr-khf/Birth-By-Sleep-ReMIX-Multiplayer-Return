using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// The arena/lobby player manager (DAT_150F9EE40; PSP 0x08B5A4B0) and the parts of its network-player handling
    /// that the PC port gutted (docs/RE-NOTES.md §9).
    ///
    /// Remote-player despawn: the PSP's 0x089866CC looked up player slot i, killed that object and cleared its
    /// handle. The PC version (sub_14026B220) still does this for the local player in story mode, but in lobby and
    /// match mode it returns at once for every other slot, so remote players were never removed (the frozen
    /// leftover ghost after a transporter warp). MirageNet patches that early return to run the PSP logic.
    /// </summary>
    public static unsafe class NetPlayers
    {
        public const long RvaManager = 0x10F9EE40;       // player manager pointer (PSP 0x08B5A4B0)
        public const long RvaManagerFlags = 0x10F9EE48;  // bit 31 set while the lobby is online (PSP 0x08B5A4B4)
        public const long RvaNetGameFlag = 0x10FA0548;   // "network game" flag read by sub_14034DD50 (PSP 0x08B5BE74)

        // manager fields
        private const int LocalPlayer = 0x118;            // PSP +0xA8
        private const int Handles = 0x138;                // int[6] player handles per slot (PSP +0xB8)
        private const int Mode = 0x154;                   // 6 lobby, 7/8 matches (PSP +0xD4)
        private const int PreviousMode = 0x158;
        private const int NetHandle = 0x1D8;              // object: its network handle (sub_1401D72F0)

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FindFn(long slot, int alive);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetupFn(IntPtr player, byte netId, int lobby);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SlotFn(int slot);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ObjectFn(IntPtr obj);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr CreateFn(uint slot, int cls, uint handle);

        private static FindFn _find;
        private static SetupFn _setup;
        private static CreateFn _create;
        private static SlotFn _despawnCallback; // kept alive for the patched code
        private static readonly Dictionary<long, ObjectFn> Methods = new Dictionary<long, ObjectFn>();

        /// <summary>True once the game functions are bound (verified entry bytes).</summary>
        public static bool Available { get; private set; }

        public static byte* Manager { get { return *(byte**)Native.Rva(RvaManager); } }

        /// <summary>A group command runs here, this player's or one they can see (docs/RE-NOTES.md §19).</summary>
        public static bool GroupCommandRuns { get { byte* m = Manager; return m != null && *(byte**)(m + 0x1B8) != null; } }

        public static uint ManagerFlags
        {
            get { return *(uint*)Native.Rva(RvaManagerFlags); }
            set { *(uint*)Native.Rva(RvaManagerFlags) = value; }
        }

        /// <summary>
        /// Binds sub_14026B900 (player of slot i; PSP 0x0898621C), sub_140270EB0 (network setup; PSP 0x08989878) and
        /// sub_14026AB60 (create the character of slot i; PSP 0x08985F80).
        /// </summary>
        public static void Bind()
        {
            _find = Bind<FindFn>(0x26B900, "40 53 48 83 EC 20 4C 8B 05 33 35 D3 10 8B DA");
            _setup = Bind<SetupFn>(0x270EB0, "40 56 48 83 EC 30 81 89 18 03 00 00 00 00 00 80");
            _create = Bind<CreateFn>(0x26AB60, "40 57 41 56 41 57 48 83 EC 30 48 C7 44 24 20 FE FF FF FF 48 89 5C 24 50");
            Available = true;
        }

        private static int* _lobbyOnline; // read by the patched profile-name lookup for the whole process lifetime

        /// <summary>
        /// While true, the lobby's profile-name lookup answers as in a network game. Set from the frame tick while the
        /// online lobby is in its presence loop (state 7).
        /// </summary>
        public static bool LobbyOnline
        {
            get { return _lobbyOnline != null && *_lobbyOnline != 0; }
            set { if (_lobbyOnline != null) *_lobbyOnline = value ? 1 : 0; }
        }

        /// <summary>
        /// sub_1401AD420(slot, ...) gives the lobby the name it expects on a remote player. When the network-game flag
        /// (0x150FA0548) is 0 it returns a placeholder system message (0x1C008400) for every slot other than 0, and
        /// that flag stays 0 in MirageNet's lobby (on PSP the terminal set it when you chose to go online; the PC cut
        /// that). The presence loop then sees a name mismatch on every remote player and despawns it: harmless while
        /// the despawn was gutted, a spawn/kill loop since it is restored (2026-12-20 test). This patch makes only this
        /// lookup read "flag OR lobby online", so the real profile name is returned while MirageNet's lobby is online;
        /// every other reader of the flag is unchanged.
        /// </summary>
        public static void InstallProfileNameRepair()
        {
            _lobbyOnline = (int*)Marshal.AllocHGlobal(16);
            *_lobbyOnline = 0;
            long flag = Native.Rva(RvaNetGameFlag).ToInt64();
            long ours = (long)_lobbyOnline;
            // 0x1401AD436: call sub_14034DD50 (mov eax, [0x150FA0548]; ret)
            CodePatch.Install("lobby profile names", 0x1AD436, Hex("E8 15 09 1A 00"), cave =>
            {
                var b = new List<byte>();
                b.AddRange(Hex("48 B8")); b.AddRange(BitConverter.GetBytes(flag)); // mov rax, &network-game flag
                b.AddRange(Hex("8B 00"));                                          // mov eax, [rax]
                b.AddRange(Hex("48 B9")); b.AddRange(BitConverter.GetBytes(ours)); // mov rcx, &lobbyOnline
                b.AddRange(Hex("0B 01"));                                          // or  eax, [rcx]
                return b.ToArray();                                                // -> back to "test eax, eax"
            });
        }

        /// <summary>
        /// Patches sub_14026B220's "slot != 0 in lobby/match mode: return" (0x14026B296) so those slots go through
        /// <see cref="Despawn"/>; slot 0 continues into the original code unchanged. Install only together with
        /// <see cref="InstallProfileNameRepair"/>, otherwise the lobby's name check despawns every remote player.
        /// </summary>
        public static void InstallDespawnRepair()
        {
            _despawnCallback = Despawn;
            long callback = Marshal.GetFunctionPointerForDelegate(_despawnCallback).ToInt64();
            long returnPath = Native.Rva(0x26B2B0).ToInt64(); // restores rbx, pops rdi, returns
            // 0x14026B296: test edi,edi | jne 0x14026B2B0 | mov rcx,[rbx+0x120]
            CodePatch.Install("remote player despawn", 0x26B296, Hex("85 FF 75 16 48 8B 8B 20 01 00 00"), cave =>
            {
                var b = new List<byte>();
                b.AddRange(Hex("85 FF"));                                              // test edi, edi
                b.AddRange(Hex("74 1A"));                                              // jz  slot0
                b.AddRange(Hex("89 F9"));                                              // mov ecx, edi
                b.AddRange(Hex("48 B8")); b.AddRange(BitConverter.GetBytes(callback)); // mov rax, Despawn
                b.AddRange(Hex("FF D0"));                                              // call rax (rsp is 16-aligned, home space reserved)
                b.AddRange(Hex("48 B8")); b.AddRange(BitConverter.GetBytes(returnPath));
                b.AddRange(Hex("FF E0"));                                              // jmp the function's return path
                b.AddRange(Hex("48 8B 8B 20 01 00 00"));                               // slot0: mov rcx, [rbx+0x120]
                return b.ToArray();                                                    // -> back to 0x14026B2A1
            });
        }

        /// <summary>Slot value the game passes to mean "every player" (lobby and match teardown paths).</summary>
        private const int AllSlots = 0x10;

        /// <summary>
        /// PSP 0x089866CC for remote slots: kill the slot's player object and clear its handle. Slot 0x10 ("all", used
        /// by the teardown paths) removes slots 1..5; the local player (slot 0) stays with the PC's own code.
        /// Called from the patched sub_14026B220 on the game thread.
        /// </summary>
        private static void Despawn(int slot)
        {
            try
            {
                if (slot == AllSlots)
                {
                    for (int s = 1; s < NetLib.MaxSlots; s++) DespawnOne(s);
                }
                else if (slot >= 1 && slot < NetLib.MaxSlots)
                {
                    DespawnOne(slot);
                }
            }
            catch (Exception ex)
            {
                Log.Error("NetPlayers: despawn of slot " + slot + " failed", ex);
            }
        }

        private static readonly DespawnGuard Guard = new DespawnGuard(NetLib.MaxSlots);

        private static void DespawnOne(int slot)
        {
            switch (Guard.Check(slot, Environment.TickCount))
            {
                case DespawnGuard.Verdict.Skip:
                    return;
                case DespawnGuard.Verdict.SkipAndWarn:
                    Log.Warn(string.Format("NetPlayers: net slot {0} was despawned more than {1} times in {2} s (the lobby keeps " +
                        "rejecting it); keeping that player for {3} s instead", slot, DespawnGuard.MaxDespawns,
                        DespawnGuard.WindowMs / 1000, DespawnGuard.PauseMs / 1000));
                    return;
            }
            byte* manager = Manager;
            IntPtr obj = _find(slot, 0);
            if (obj != IntPtr.Zero) Kill(obj);
            if (manager != null) *(int*)(manager + Handles + slot * 4) = 0;
            if (obj != IntPtr.Zero) Log.Info("NetPlayers: removed the remote player in net slot " + slot + " (restored PSP despawn)");
        }

        /// <summary>The network handle of the character the player in net slot <paramref name="slot"/> has in this game; 0: none.</summary>
        public static uint CharacterHandle(int slot)
        {
            byte* p = (byte*)_find(slot, 0);
            return p == null ? 0 : *(uint*)(p + NetHandle);
        }

        /// <summary>Removes the character of a match player who is gone, as <see cref="Despawn"/> does.</summary>
        public static void RemoveCharacter(int slot) { DespawnOne(slot); }

        /// <summary>
        /// Creates the character of a match player from what their game sends, the way the arena room does it for everyone
        /// (sub_140352740): <paramref name="cls"/> must be loaded and the slot's last packet younger than 600 frames. An
        /// older character in that slot goes. False if the game refused.
        /// </summary>
        public static bool CreateCharacter(int slot, int cls, uint handle) { return _create((uint)slot, cls, handle) != IntPtr.Zero; }

        /// <summary>The object's own kill method (vfunc +0x40: sets the "dead" bit, the object list deletes it).</summary>
        public static void Kill(IntPtr obj)
        {
            long fn = *(long*)(*(byte**)obj + 0x40);
            ObjectFn kill;
            if (!Methods.TryGetValue(fn, out kill))
            {
                kill = (ObjectFn)Marshal.GetDelegateForFunctionPointer(new IntPtr(fn), typeof(ObjectFn));
                Methods[fn] = kill;
            }
            kill(obj);
        }

        /// <summary>True once an object has been killed and is waiting for the object list to delete it.</summary>
        public static bool IsDying(IntPtr obj) { return (*(ushort*)((byte*)obj + 0x18) & 0x8000) != 0; }

        /// <summary>sub_14026CB20: remember the current arena mode and switch to <paramref name="mode"/>.</summary>
        public static void SetMode(int mode)
        {
            byte* m = Manager;
            if (m == null) return;
            *(int*)(m + PreviousMode) = *(int*)(m + Mode);
            *(int*)(m + Mode) = mode;
        }

        public static IntPtr ManagerLocalPlayer
        {
            get
            {
                byte* m = Manager;
                return m == null ? IntPtr.Zero : *(IntPtr*)(m + LocalPlayer);
            }
        }

        /// <summary>sub_140270EB0(player, 0, 1): the local player's network setup for the online lobby. Game thread.</summary>
        public static void SetupLocal(IntPtr player) { _setup(player, 0, 1); }

        private static T Bind<T>(long rva, string expected) where T : class
        {
            byte[] want = Hex(expected);
            byte* p = (byte*)Native.Rva(rva);
            for (int i = 0; i < want.Length; i++)
                if (p[i] != want[i]) throw new InvalidOperationException("function at RVA 0x" + rva.ToString("X") + " does not match");
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Native.Rva(rva), typeof(T));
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
