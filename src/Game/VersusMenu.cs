using System;
using System.Runtime.InteropServices;
using System.Text;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// The versus match's own screens (docs/RE-NOTES.md §26): the preparation screen before each fight and the results after it.
    /// Nobody could reach them on PC, and so nobody went over them for the HD version. What was left undone there:
    ///   * nothing shows who is ready: the mark was a picture that is not in the PC's files any more. Now it is said next to the name;
    ///   * the results and the list of the next match had an "X" in front of every name, the stand-in for a word of the Japanese
    ///     version (the "place" of "1st place") that was never translated;
    ///   * the first stage came with the picture of another one: the HD pictures of a file belong to its small ones in the order in
    ///     which the game first uses these, and this screen starts with the file's last;
    ///   * whoever was through with the results waited for the others without a word.
    /// </summary>
    internal static unsafe class VersusMenu
    {
        // ---- the versus object's list of players: a record per net slot
        private const int Records = 0x114, RecordBytes = 0x44, RecordCount = 6; // +0x00 name, +0x26 deck, +0x27 number, +0x28 team
        private const int RecordReady = 0x29;
        private const uint IAmReady = 0x80;
        private const int NameBytes = 0x26;
        /// <summary>What follows the name of a player who is ready.</summary>
        public const string ReadyMark = " - ready";

        // ---- a layout file (.l2d) as the game has it: layouts of 0x10 bytes, their nodes of 0x20, and the layouts' numbers
        private const int FileLayouts = 0xA0, FileLayoutTable = 0xB8, FileNodes = 0xC0, FileNumbers = 0xE0;
        private const int LayoutFirst = 0x04, LayoutNodes = 0x08, LayoutBytes = 0x10;
        private const int NodeBytes = 0x20, NodeText = 0x0C, NodeX = 0x16, NodePart = 0x1A;
        private const int Aside = 0x800; // further right than any screen
        private const long RvaFiles = 0x8F87FF8;
        private static readonly short[] Rows = { 0x2C, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x3D, 0x3E, 0x3F, 0x40, 0x41, 0x42 }; // the results' and the list's, place 1 to 6 each
        /// <summary>The parts of a row the game fills in are numbered from here on; the stand-in is a text below it.</summary>
        private const int FirstFilledIn = 0x50;

        // ---- the stages' pictures (TIM2) and the HD textures' table of a file
        private const int Pictures = 6, Tim2 = 0x324D4954, TimSize = 0x10, TimHeader = 0x1C, TimMade = 0x0F, TimTexture = 0x28;
        private const int ResourceData = 0x70, PackageTable = 0x10, TableCount = 0x208, TableOffsets = 0x20C, TableEntries = 256, OffsetBits = 0x1FFFFFFF;
        private const int TextureName = 0x14;
        private const long RvaByOffset = 0x11169000; // int: the HD textures are numbered by offset, not by first use (0 in this game)

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FindFileFn(IntPtr name, out IntPtr file);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FindResourceFn(IntPtr name, uint type, uint group, int kind);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr MakeTextureFn(IntPtr to, IntPtr from, int size, uint flags);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr PackageOfFn(IntPtr address, int take);
        private static FindFileFn _findFile;           // sub_1401A63E0
        private static FindResourceFn _findResource;   // sub_14011A900
        private static MakeTextureFn _makeTexture;     // sub_14010C260
        private static PackageOfFn _packageOf;         // sub_140527D40: the file an address belongs to, with its HD textures
        private static IntPtr _layoutName;
        private static readonly IntPtr[] PictureNames = new IntPtr[Pictures];
        private static bool _installed;

        public static void Install()
        {
            _findFile = MatchNet.Bind<FindFileFn>(0x1A63E0, "48 89 5C 24 18 57 48 83 EC 40 48 8B 05 47 D9 67 00 48 33 C4 48 89 44 24 30 48 8B DA");
            _findResource = MatchNet.Bind<FindResourceFn>(0x11A900, "48 8B C4 57 41 56 41 57 48 83 EC 60 48 C7 40 B8 FE FF FF FF 48 89 58 08 48 89 68 10 48 89 70 18 41 8B D9");
            _makeTexture = MatchNet.Bind<MakeTextureFn>(0x10C260, "48 89 5C 24 20 57 48 81 EC D0 00 00 00 41 8B F9 48 8B D9 48 3B CA");
            _packageOf = MatchNet.Bind<PackageOfFn>(0x527D40, "4C 8B 1D 99 0C BA 10 4C 8B D1 4D 8B 43 08 4D 85 C0 74 06 4D 8B 48 08 EB 03");
            _layoutName = Marshal.StringToHGlobalAnsi("comm_01");
            for (int i = 0; i < Pictures; i++) PictureNames[i] = Marshal.StringToHGlobalAnsi("comm_01_" + (i + 1) + ".tm2");
            _installed = true;
        }

        private static bool _picturesDone;
        private static int _frames, _waited;
        private const int TellAfter = 120; // frames

        /// <summary>Every frame of a versus match, before the game's own update.</summary>
        public static void Tick(byte* versus)
        {
            int phase = versus[VersusMatch.Phase], step = versus[VersusMatch.Steps + VersusMatch.PhasePrepare - 1];
            bool preparing = phase == VersusMatch.PhasePrepare && step >= 5 && step <= 8;
            MarkReady(versus, preparing);
            // Whoever has closed the results stands on the empty stage until everyone has, and nothing said why.
            _waited = phase == VersusMatch.PhaseResults && versus[VersusMatch.Steps + VersusMatch.PhaseResults - 1] == 4 ? _waited + 1 : 0;
            if (_waited == TellAfter) GameUi.Info("Waiting for the others to close the results.");
            if (!_installed) return;
            if (!preparing) _picturesDone = false;
            if (!preparing && phase != VersusMatch.PhaseResults) return;
            try
            {
                if (_frames++ % 5 == 0) HideStandIns(); // looking it up by name every frame would be a waste
                if (preparing && !_picturesDone) _picturesDone = OrderPictures();
            }
            catch (Exception ex)
            {
                _installed = false;
                Log.Error("VersusMenu: left as it is from now on", ex);
            }
        }

        // ================================================================ who is ready

        /// <summary>The list shows the names as they are in the records, anew every frame.</summary>
        public static void MarkReady(byte* versus, bool screenOpen)
        {
            for (int i = 0; i < RecordCount; i++)
            {
                byte* record = versus + Records + i * RecordBytes;
                if (record[0] == 0) continue;
                bool ready = i == 0 ? (*(uint*)(versus + VersusMatch.Flags) & IAmReady) != 0 : record[RecordReady] != 0;
                SetMark(record, screenOpen && ready);
            }
        }

        private static void SetMark(byte* name, bool on)
        {
            int length = 0;
            while (length < NameBytes - 1 && name[length] != 0) length++;
            int before = length - ReadyMark.Length;
            bool has = before > 0;
            for (int i = 0; has && i < ReadyMark.Length; i++) has = name[before + i] == ReadyMark[i];
            if (has == on || (on && length + ReadyMark.Length >= NameBytes)) return;
            for (int i = 0; i < ReadyMark.Length; i++) name[(on ? length : before) + i] = on ? (byte)ReadyMark[i] : (byte)0;
            if (on) name[length + ReadyMark.Length] = 0;
        }

        // ================================================================ stand-ins

        private static void HideStandIns()
        {
            IntPtr file;
            if (*(IntPtr*)Native.Rva(RvaFiles) == IntPtr.Zero || _findFile(_layoutName, out file) == -1 || file == IntPtr.Zero) return;
            byte* f = (byte*)file;
            int hidden = HideStandIns(*(int*)(f + FileLayouts), *(byte**)(f + FileLayoutTable), *(byte**)(f + FileNodes), *(short**)(f + FileNumbers));
            if (hidden > 0) Log.Info("VersusMenu: took " + hidden + " untranslated stand-ins out of the lists");
        }

        /// <summary>
        /// Moves the texts that nothing fills in out of the picture. A row is made from the file each time it is shown, so the
        /// change is in the next one. Returns how many there were.
        /// </summary>
        public static int HideStandIns(int layouts, byte* table, byte* nodes, short* numbers)
        {
            if (layouts <= 0 || layouts > 1000 || table == null || nodes == null || numbers == null) return 0;
            int hidden = 0;
            for (int i = 0; i < layouts; i++)
            {
                if (Array.IndexOf(Rows, numbers[i]) < 0) continue;
                byte* layout = table + i * LayoutBytes;
                byte* node = nodes + *(int*)(layout + LayoutFirst) * NodeBytes;
                for (int n = *(ushort*)(layout + LayoutNodes); n > 0; n--, node += NodeBytes)
                {
                    if (*(ushort*)(node + NodeText) != 1 || *(ushort*)(node + NodePart) >= FirstFilledIn || *(short*)(node + NodeX) >= Aside / 2) continue;
                    *(short*)(node + NodeX) += Aside;
                    hidden++;
                }
            }
            return hidden;
        }

        // ================================================================ pictures

        /// <summary>
        /// The HD version of a small picture is found by a number: how many others of the same file were used before it. The
        /// files' HD pictures are numbered as they lie in the file, but this screen starts with stage 1, whose picture is the
        /// last one there, and so got the HD version of the first (Castle of Dreams for the Olympus Coliseum). Here they are used
        /// once in the order in which they lie there. Returns true once there is nothing left to do.
        /// </summary>
        private static bool OrderPictures()
        {
            if (*(int*)Native.Rva(RvaByOffset) != 0) return true;
            var pictures = new long[Pictures];
            for (int i = 0; i < Pictures; i++)
            {
                IntPtr resource = _findResource(PictureNames[i], 0, 1, 0);
                byte* tim = resource == IntPtr.Zero ? null : *(byte**)((byte*)resource + ResourceData);
                if (tim == null || *(int*)tim != Tim2) return false; // not loaded yet
                pictures[i] = (long)tim;
            }
            string before = Textures(pictures);
            Array.Sort(pictures);
            byte* package = (byte*)_packageOf(new IntPtr(Pixels((byte*)pictures[0])), 0);
            if (package == null || (byte*)_packageOf(new IntPtr(Pixels((byte*)pictures[Pictures - 1])), 0) != package) return true; // no HD textures
            byte* table = package + PackageTable;
            long start = *(long*)table;
            var offsets = new int[Pictures];
            for (int i = 0; i < Pictures; i++) offsets[i] = (int)(Pixels((byte*)pictures[i]) - start);
            if (InOrder(table, offsets) || !Forget(table)) return true;
            foreach (long p in pictures)
            {
                byte* tim = (byte*)p;
                tim[TimMade] &= 0xFE;
                if (_makeTexture(new IntPtr(tim), new IntPtr(tim), *(int*)(tim + TimSize) + 0x10, 0) != IntPtr.Zero) tim[TimMade] |= 1; // as sub_1401AC3C0 does
            }
            Log.Info("VersusMenu: the stages' pictures had " + before + "; now, as they lie in the file: " + Textures(pictures));
            return true;
        }

        private static long Pixels(byte* tim) { return (long)tim + 0x10 + *(ushort*)(tim + TimHeader); }

        /// <summary>Whether the file's small pictures were first used in the order of <paramref name="offsets"/>.</summary>
        public static bool InOrder(byte* table, int[] offsets)
        {
            if (*(int*)(table + TableCount) < offsets.Length) return false;
            for (int i = 0; i < offsets.Length; i++)
                if ((*(int*)(table + TableOffsets + 4 * i) & OffsetBits) != offsets[i]) return false;
            return true;
        }

        /// <summary>Starts the count of a file's used pictures again. False if this file's order is a fixed one.</summary>
        public static bool Forget(byte* table)
        {
            int count = *(int*)(table + TableCount);
            if (count < 0 || count > TableEntries) return false;
            for (int i = 0; i < count; i++) *(int*)(table + TableOffsets + 4 * i) = 0;
            *(int*)(table + TableCount) = 0;
            return true;
        }

        /// <summary>The textures the pictures have now, by name, for the log.</summary>
        private static string Textures(long[] pictures)
        {
            var names = new string[pictures.Length];
            for (int i = 0; i < names.Length; i++)
            {
                IntPtr texture = *(IntPtr*)(pictures[i] + TimTexture);
                byte[] name = (*(byte*)(pictures[i] + TimMade) & 1) == 0 || texture == IntPtr.Zero ? null : Native.TryReadBytes(texture + TextureName, 40);
                names[i] = name == null ? "none" : Printable(name);
            }
            return string.Join(", ", names);
        }

        private static string Printable(byte[] name)
        {
            var sb = new StringBuilder();
            foreach (byte b in name)
            {
                if (b == 0) break;
                sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '?');
            }
            return sb.Length == 0 ? "its own" : sb.ToString();
        }
    }
}
