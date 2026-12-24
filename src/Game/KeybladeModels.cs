using System;
using System.Runtime.InteropServices;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// The other players' keyblades (docs/RE-NOTES.md §20). A weapon may only switch to a keyblade whose model is
    /// loaded: without it sub_140292C40 leaves the weapon without a model. The arena loads every player's keyblade
    /// before a match (sub_14034F270). The lobby loads only the local player's, so there the PSP's reader asked for the
    /// sender's; MirageNet does the same with the game's own loader, into memory set aside for it
    /// (<see cref="ResourceRoom"/>). Game thread only.
    ///
    /// The local player's own change (sub_140295AF0 and two like it) first frees the group it loads into, 0x1450, and
    /// waits as long as anything in it is in use. A remote player holding the same keyblade uses it, so the change would
    /// never finish and the player would stand there empty-handed. While others are in the lobby the game gets an empty
    /// group for it instead (<see cref="OwnChange"/>). Files are only ever added behind the ones already there: the
    /// placement pass cannot put one in front of another that is in use, so the groups go up with every step.
    /// </summary>
    public static unsafe class KeybladeModels
    {
        /// <summary>Keyblade ids a player can equip; above them come weapons that belong to a Command Style or D-Link.</summary>
        public const int LastKeyblade = 0x32;
        /// <summary>The loader's own limit (sub_14027C170).</summary>
        public const int LastWeapon = 0x3C;

        private const long RvaModelNames = 0x819060;   // char*[]: a weapon's model by its id (sub_1402937E0)
        private const int ModelResource = 4;           // resource type: a model
        private const int GiveUpMs = 20000;

        [StructLayout(LayoutKind.Sequential)]
        private struct ResourceName { public IntPtr Name; public long IsHash; }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FindFn(ResourceName* name, int type, int group, int flags, int more);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte LoadFn(uint keyblade, int group);

        private static FindFn _find;       // sub_14011A9D0: a loaded resource by name, or null
        private static LoadFn _load;       // sub_14027C170: requests a keyblade's file

        private static readonly long[] RequestedAt = new long[LastWeapon + 1];
        private static readonly bool[] Settled = new bool[LastWeapon + 1]; // the outcome has been logged
        private static KeybladeGroups _groups = new KeybladeGroups();
        private static int* _changeGroup;                         // where the game puts the local player's next one
        private const int GameGroup = KeybladeGroups.Game;
        private const int WeaponFlags = 0x24C, ChangeRunning = 0x200; // weapon: its new keyblade is being loaded
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        public static bool Available { get; private set; }

        public static void Bind()
        {
            _find = Native.Bind<FindFn>(0x11A9D0, "48 83 EC 38 8B 44 24 60 83 FA 01 75 0C 83 F8 FF");
            _load = Native.Bind<LoadFn>(0x27C170, "48 83 EC 28 8D 41 FF 44 8B C2 83 F8 3B 77 22 8B");
            GameLoader.Bind();
            Available = true;
        }

        /// <summary>
        /// Makes sub_14027AFD0, the group of a keyblade change ("mov eax, 0x1450; ret"), answer from a variable.
        /// </summary>
        public static void InstallOwnChange()
        {
            int* group = (int*)CodePatch.AllocateCode(new byte[4]);
            *group = GameGroup;
            long site = Native.Rva(0x27AFD0).ToInt64();
            byte[] rel = BitConverter.GetBytes(CodePatch.Rel32(site + 6, (long)group));
            CodePatch.Replace("group of the player's own keyblade change", 0x27AFD0, "B8 50 14 00 00 C3 CC",
                new byte[] { 0x8B, 0x05, rel[0], rel[1], rel[2], rel[3], 0xC3 }); // mov eax, [group]; ret
            _changeGroup = group;
        }

        /// <summary>Forget the requests: loaded files belong to a map.</summary>
        public static void Reset()
        {
            for (int i = 0; i <= LastWeapon; i++) { RequestedAt[i] = 0; Settled[i] = false; }
            _groups = new KeybladeGroups();
            if (_changeGroup != null) *_changeGroup = GameGroup;
        }

        /// <summary>
        /// Every lobby frame, with the local player's weapon (or null) and whether other players are there: says where
        /// the game may load the local player's next keyblade.
        /// </summary>
        public static void OwnChange(byte* weapon, bool others)
        {
            if (_changeGroup == null) return;
            bool running = weapon != null && (*(uint*)(weapon + WeaponFlags) & ChangeRunning) != 0;
            int before = _groups.Last;
            *_changeGroup = _groups.ForOwnChange(running, *_changeGroup, others && ResourceRoom.Has(ResourceRoom.KeybladePool, ResourceRoom.KeybladeBytes));
            if (_groups.Last != before)
                Log.Info("KeybladeModels: your new keyblade loads next to the others' (group 0x" + _groups.Last.ToString("X") + ")");
        }

        /// <summary>
        /// The keyblade to show for a remote player: the <paramref name="sent"/> one once it is <paramref name="ready"/>,
        /// until then the one it holds (<paramref name="held"/>, 0 = none yet), or the local player's.
        /// </summary>
        public static int Choose(int sent, int held, int local, Func<int, bool> ready)
        {
            if (sent > 0 && sent <= LastWeapon && (sent == held || ready(sent))) return sent;
            return held != 0 ? held : local;
        }

        /// <summary>True once keyblade <paramref name="id"/> can be shown here; otherwise asks the game to load it.</summary>
        public static bool Ready(int id)
        {
            if (!Available || id < 1 || id > LastWeapon) return false;
            var name = new ResourceName { Name = *(IntPtr*)Native.Rva(RvaModelNames + 8L * id) };
            if (name.Name == IntPtr.Zero) return false;
            long now = Clock.ElapsedMilliseconds;
            if (_find(&name, ModelResource, 0, 1, 0) != IntPtr.Zero)
            {
                if (RequestedAt[id] > 0 && !Settled[id])
                {
                    Settled[id] = true;
                    Log.Info("KeybladeModels: keyblade " + id + " is loaded (" + (now - RequestedAt[id]) + " ms)");
                }
                return true;
            }
            if (id > LastKeyblade || Settled[id]) return false; // comes with its Command Style, or gave up
            if (RequestedAt[id] > 0)
            {
                if (now - RequestedAt[id] < GiveUpMs) return false;
                Settled[id] = true;
                Log.Warn("KeybladeModels: keyblade " + id + " did not load; its player keeps another one here");
                return false;
            }
            if (GameLoader.Busy) return false; // one thing at a time, as the PSP did; asked again next frame
            if (_groups.Full || !ResourceRoom.Has(ResourceRoom.KeybladePool, ResourceRoom.KeybladeBytes))
            {
                Settled[id] = true;
                Log.Info("KeybladeModels: no room for keyblade " + id + " in this map (" + _groups.Loads + " loaded); its player keeps another one here");
                return false;
            }
            RequestedAt[id] = Math.Max(1, now);
            bool ok = _load((uint)id, _groups.ForOthers()) != 0;
            if (ok) GameLoader.Start();
            Log.Info("KeybladeModels: loading keyblade " + id + " for another player (" + (ok ? "requested" : "the game refused") + ")");
            return false;
        }
    }

    /// <summary>
    /// Which of pool 5's groups the next keyblade goes to, without game memory (unit-tested). Never one in front of a
    /// group that has something in it, and for the local player's own change always an empty one.
    /// </summary>
    public sealed class KeybladeGroups
    {
        /// <summary>The group the PC loads the local player's keyblade changes into.</summary>
        public const int Game = 0x1450;
        /// <summary>Keyblades loaded per map at most: 1.5 MB are set aside, each takes up to about 0.15 MB.</summary>
        public const int Most = 8;

        /// <summary>The last group with something in it, or the first one.</summary>
        public int Last { get; private set; }
        /// <summary>Keyblades loaded so far.</summary>
        public int Loads { get; private set; }
        private bool _running;

        public KeybladeGroups() { Last = ResourceRoom.KeybladeGroup; }

        public bool Full { get { return Loads >= Most; } }

        /// <summary>The group for another player's keyblade, which is loaded now.</summary>
        public int ForOthers()
        {
            Loads++;
            return Last;
        }

        /// <summary>
        /// Every frame: the group the game may use for the local player's next keyblade change.
        /// <paramref name="running"/>: such a change is loading; <paramref name="offered"/>: the group the last call
        /// gave, which the game took when the change began.
        /// </summary>
        public int ForOwnChange(bool running, int offered, bool room)
        {
            if (running && !_running && offered != Game) { Last = offered; Loads++; }
            _running = running;
            return room && !Full && Last < ResourceRoom.LastKeybladeGroup ? Last + 1 : Game;
        }
    }

    /// <summary>The game's file loader: requests wait in a queue until it is started. Game thread only.</summary>
    public static class GameLoader
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr StartFn(IntPtr done, IntPtr argument);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte BusyFn();

        private static StartFn _start;  // sub_14011F6A0: a task that loads everything requested so far
        private static BusyFn _busy;    // sub_14011FB90: that task is running

        public static void Bind()
        {
            if (_busy != null) return;
            _start = Native.Bind<StartFn>(0x11F6A0, "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 30 0F B6 05");
            _busy = Native.Bind<BusyFn>(0x11FB90, "0F B6 05 C9 6C E6 08 C3");
        }

        public static bool Busy { get { return _busy != null && _busy() != 0; } }

        public static void Start() { if (_start != null) _start(IntPtr.Zero, IntPtr.Zero); }
    }
}
