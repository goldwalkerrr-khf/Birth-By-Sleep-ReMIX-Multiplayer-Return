using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// Enemies shared in network matches (docs/RE-NOTES.md §16 and §22).
    ///
    /// Every game runs the arena's scripts and spawns its own copy of each enemy; the scripts make the host's copies
    /// the network masters (IsNowGameMaster, MatchNet), and the others' copies follow the host's records in channel A
    /// (CEnemy vfuncs 0x198/0x1A0). Both need the enemy's network handle (+0x1D8): the writer skips enemies without
    /// one, and the reader finds its record by the handle's low 28 bits. The object factory (sub_1401D81F0) asks the
    /// enemy manager for that handle (vfunc 0x18), and the PC stubbed it to 0 (0x1402DD050: "xor eax, eax; ret"),
    /// so no enemy ever sent a record (fifth test, 2026-12-22: "enemy records mine 0"). This patch hands out handles
    /// in the format the game's other network objects use (prizes 0x1401CF02C, players 0x140270E76): player number
    /// in bits 28-31, the object's category (+0x28) in bits 24-27, and an index in the low 24 bits.
    ///
    /// The index is the round and the enemy's place in that round's layout file ("@OLO"), which the factory stores in
    /// the enemy (+0xA0) before it asks. It is the same in every game whatever happened there before: which of a
    /// wave's enemies appeared first, how many earlier waves a game skipped because another player had finished them, or
    /// that a player came back into the running match. (Counting the spawns since the match started, as before, only
    /// held while every game spawned exactly the same enemies in the same order.) An enemy without a layout entry, one
    /// a script or a boss calls in, is counted within its round. Outside network games, or without the game's network-id
    /// table, the answer stays 0.
    /// </summary>
    public static unsafe class EnemySync
    {
        public static bool Installed { get; private set; }

        private const long RvaHandleStub = 0x2DD050;     // enemy manager vfunc 0x18 (vtable 0x140655978)
        private const long RvaIdTable = 0x10FA0788;      // network-id table (sub_1403588B0: "has table")
        private const long RvaLayouts = 0x10F9EC10;      // the loaded layouts: +0x38 -> list, +8 first; node +8 next, +0x28 file
        private const long RvaEnemyManager = 0x10F9F118; // Enemy::CEnemyManager* (sub_1402DD980): +0x64 its clock, +0x6C records written this frame
        private const int LayoutEntry = 0xA0;            // enemy -> its entry in the layout file, or null
        private const int Category = 0x28;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint HandleFn(IntPtr manager, IntPtr enemy, IntPtr name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr WideFn(uint pointer);
        private static HandleFn _callback;               // kept alive for the patched stub
        private static WideFn _wide;                     // sub_14053F640: a PSP-sized pointer inside a file -> address

        private static int _count, _extra, _extraRound, _reported;

        public static void Install()
        {
            Verify(0x2DD050, "33 C0 C3 CC CC CC CC CC CC CC CC CC CC CC CC CC"); // the stub and its padding
            Verify(0x1D82A0, "8B D0 48 8B CB E8 46 F0 FF FF");                       // factory: SetNetHandle(obj, that)
            Verify(0x3586D0, "85 C9 0F 84 8E 00 00 00");                             // the table insert skips handle 0
            _wide = Native.Bind<WideFn>(0x53F640, "85 C9 75 03 33 C0 C3 E9 74 01 00 00");
            _callback = HandleFor;
            long callback = Marshal.GetFunctionPointerForDelegate(_callback).ToInt64();
            CodePatch.Install("enemy network handles (PSP)", RvaHandleStub, "33 C0 C3 CC CC", cave =>
            {
                // rcx = enemy manager, rdx = the new enemy, r8 = its name; eax = the handle (0 = none)
                var b = new List<byte> { 0x48, 0xB8 };
                b.AddRange(BitConverter.GetBytes(callback)); // mov rax, HandleFor
                b.AddRange(new byte[] { 0xFF, 0xE0 });       // jmp rax: it returns to the factory
                return b.ToArray();
            });
            Installed = true;
        }

        /// <summary>The factory asks for a new enemy's network handle (game thread, once per enemy).</summary>
        private static uint HandleFor(IntPtr manager, IntPtr enemy, IntPtr name)
        {
            try
            {
                if (enemy == IntPtr.Zero || *(int*)Native.Rva(NetPlayers.RvaNetGameFlag) == 0 || !HasTable()) return 0;
                byte* e = (byte*)enemy;
                int round = MatchArena.CurrentRound;
                if (round != _extraRound) { _extraRound = round; _extra = 0; }
                int objects, place = PlaceOf(e, out objects);
                uint index = place >= 0 ? LayoutIndex(round, objects, place) : ExtraIndex(round, ++_extra);
                _count++;
                return Handle(*(int*)Native.Rva(NetLib.RvaPlayerWords), *(int*)(e + Category), index);
            }
            catch (Exception ex)
            {
                if (_reported >= 0) Log.Error("EnemySync: no handle for an enemy (further ones are not logged)", ex);
                _reported = -1;
                return 0;
            }
        }

        internal static bool HasTable()
        {
            byte* table = *(byte**)Native.Rva(RvaIdTable);
            byte* buckets = table == null ? null : *(byte**)table;
            return buckets != null && *(int*)(buckets + 8) > 0;
        }

        /// <summary>The place of an object the factory just made in the layout file it comes from, or -1 (<see cref="Place"/>).</summary>
        internal static int PlaceOf(byte* thing, out int objects)
        {
            byte* layouts = *(byte**)Native.Rva(RvaLayouts);
            return Place(layouts == null ? null : *(byte**)(layouts + 0x38), *(byte**)(thing + LayoutEntry), p => _wide(p), out objects);
        }

        // ---- pure parts, unit-tested (tests/EnemyTests.cs)

        internal static uint Handle(int player, int category, uint index)
        {
            return (uint)(player & 0xF) << 28 | (uint)(category & 0xF) << 24 | (index & 0xFFFFFF);
        }

        /// <summary>Bits 0-9 the place in the layout, 10-15 the round, 16-21 the size of the layout (two can be loaded at once).</summary>
        internal static uint LayoutIndex(int round, int objects, int place)
        {
            return (uint)(objects & 0x3F) << 16 | (uint)(round & 0x3F) << 10 | (uint)(place & 0x3FF);
        }

        /// <summary>Bit 23, the round, and the how-manieth enemy without a layout entry it is in that round.</summary>
        internal static uint ExtraIndex(int round, int number)
        {
            return 0x800000u | (uint)(round & 0x3F) << 10 | (uint)(number & 0x3FF);
        }

        /// <summary>
        /// Which object of which loaded layout file <paramref name="entry"/> is: its number in that file, or -1.
        /// <paramref name="list"/> is the list of loaded layouts; a file has +0x30 groups at +0x34 (0x30 bytes each), a
        /// group +0x28 objects at +0x2C (0x50 bytes each). <paramref name="objects"/> is the file's number of objects.
        /// </summary>
        internal static int Place(byte* list, byte* entry, Func<uint, IntPtr> wide, out int objects)
        {
            objects = 0;
            if (list == null || entry == null) return -1;
            int files = 0;
            for (byte* node = *(byte**)(list + 8); node != null && files < 64; node = *(byte**)(node + 8), files++)
            {
                byte* file = *(byte**)(node + 0x28);
                if (file == null) continue;
                int groups = *(int*)(file + 0x30), before = 0, found = -1;
                byte* group = groups <= 0 || groups > 256 ? null : (byte*)wide(*(uint*)(file + 0x34));
                for (int g = 0; group != null && g < groups; g++, group += 0x30)
                {
                    int count = *(int*)(group + 0x28);
                    byte* first = (byte*)wide(*(uint*)(group + 0x2C));
                    if (count < 0 || count > 4096) break;
                    if (found < 0 && first != null && entry >= first && entry < first + count * 0x50L && (entry - first) % 0x50 == 0)
                        found = before + (int)((entry - first) / 0x50);
                    before += count;
                }
                if (found < 0) continue;
                objects = before;
                return found;
            }
            return -1;
        }

        /// <summary>A new match (every player at the same point, before the arena spawns anything) or its end.</summary>
        public static void Reset(string why)
        {
            if (_count != 0) Log.Info("EnemySync: " + _count + " enemies had network handles (" + why + ")");
            _count = _extra = _extraRound = _reported = 0;
            ForgetOrphans();
        }

        /// <summary>Every match frame: says when the first enemy got a handle (once per match).</summary>
        public static void Tick()
        {
            if (_count == 0 || _reported != 0) return;
            _reported = 1;
            Log.Info("EnemySync: the first enemy of the match got a network handle; the host's enemies now send their records");
        }

        // ---- the records (A[0] +0x20C: how many, +0x210: 0x24 bytes each)
        internal const int RecordCount = 0x20C, Records = 0x210, RecordBytes = 0x24, RecordHealth = 0x1C, RecordFlags = 0x22;

        /// <summary>MirageNet's own byte in a match buffer (the game leaves it 0): the low byte of the sender's world clock.</summary>
        internal const int WorldClock = 0x06;

        /// <summary>
        /// Before this player's buffer goes out: how many enemies it tells of, and whether its world runs at all.
        ///
        /// Every living enemy writes its record, but nothing ever writes "none": after the last one the old number stayed,
        /// and the others could not tell a finished wave from one whose packets are late. The enemy manager counts the
        /// writers of each frame (+0x6C): its update sets 0 (task list 8) before the enemies write (list 9), so 0 after a
        /// frame means there are none. While the game is paused neither runs, and the count and the manager's clock keep
        /// their values: that is what the others see a pause by.
        /// </summary>
        public static void Stamp(byte* mine)
        {
            byte* manager = *(byte**)Native.Rva(RvaEnemyManager);
            if (manager == null) return;
            if (*(int*)(manager + 0x6C) == 0) *(int*)(mine + RecordCount) = 0;
            mine[WorldClock] = (byte)*(int*)(manager + 0x64);
        }

        /// <summary>Frames an enemy that only this game has may live: one the host is already past, and any other.</summary>
        internal const float QuickPatience = 60f, Patience = 300f;

        private static readonly Dictionary<uint, float> Orphans = new Dictionary<uint, float>();
        private static readonly List<uint> Seen = new List<uint>();
        private static uint _reached; // the furthest enemy the host told of: round and place in the layout

        internal static void ForgetOrphans()
        {
            Orphans.Clear();
            _reached = 0;
        }

        /// <summary>Round and place of an enemy from a layout, comparable; 0 for one without a place.</summary>
        private static uint Order(uint id) { return (id & 0x800000) != 0 ? 0 : id & 0xFFFF; }

        /// <summary>
        /// Lets the enemies die that only this game still has. An enemy that dies in the host's game is seen dying by the
        /// others through its record; a game that missed those packets, or that spawns a round's first waves again after
        /// coming back into the match, keeps enemies nobody else has, and the round can't end for it. Such an enemy gets a
        /// record without health in <paramref name="host"/> (this game's copy of the host's buffer), and the game's own
        /// reader lets it die: soon if it comes before one the host already told of, else only after
        /// <see cref="Patience"/>, because the host may just be slower.
        /// <paramref name="received"/> is the number of records the host really sent and <paramref name="passed"/> how many
        /// frames its world went on since its last packet (0 while it is paused or silent). With as many records as fit the
        /// host may have more enemies than it can tell, so nothing is done. Returns how many were added.
        /// </summary>
        internal static int LetOrphansDie(byte* mine, byte* host, int received, float passed)
        {
            if (received < 0 || received >= PlayerSync.MaxEnemyRecords) { Orphans.Clear(); return 0; }
            for (int i = 0; i < received; i++) _reached = Math.Max(_reached, Order(*(uint*)(host + Records + i * RecordBytes)));
            int own = Math.Max(0, Math.Min(PlayerSync.MaxEnemyRecords, *(int*)(mine + RecordCount)));
            int count = received;
            Seen.Clear();
            for (int i = 0; i < own; i++)
            {
                byte* r = mine + Records + i * RecordBytes;
                uint id = *(uint*)r & 0xFFFFFFF;
                if (id == 0 || *(short*)(r + RecordHealth) <= 0 || Has(host, received, id)) continue;
                float gone;
                Orphans.TryGetValue(id, out gone);
                gone += passed;
                Orphans[id] = gone;
                Seen.Add(id);
                bool past = Order(id) != 0 && Order(id) < _reached;
                if (gone < (past ? QuickPatience : Patience) || count >= PlayerSync.MaxEnemyRecords) continue;
                byte* dead = host + Records + count * RecordBytes;
                for (int k = 0; k < RecordBytes; k++) dead[k] = r[k];
                *(short*)(dead + RecordHealth) = 0;
                dead[0x1F] = 0xFF;           // no state to go to
                dead[RecordFlags] = 2 | 4;   // handled already, no movement
                count++;
            }
            *(int*)(host + RecordCount) = count;
            if (Orphans.Count > Seen.Count)
                foreach (uint id in new List<uint>(Orphans.Keys)) if (!Seen.Contains(id)) Orphans.Remove(id);
            return count - received;
        }

        private static bool Has(byte* buffer, int count, uint id)
        {
            for (int i = 0; i < count; i++) if ((*(uint*)(buffer + Records + i * RecordBytes) & 0xFFFFFFF) == id) return true;
            return false;
        }

        private static void Verify(long rva, string expected)
        {
            string[] want = expected.Split(' ');
            byte* p = (byte*)Native.Rva(rva);
            for (int i = 0; i < want.Length; i++)
                if (p[i] != Convert.ToByte(want[i], 16)) throw new InvalidOperationException("code at RVA 0x" + rva.ToString("X") + " does not match");
        }
    }
}
