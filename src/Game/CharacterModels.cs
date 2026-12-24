using System;
using System.Runtime.InteropServices;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// The characters' base models in the Mirage Arena (docs/RE-NOTES.md §12): class codes 4/5/6 are Ventus, Aqua
    /// and Terra, their models "p11base"/"p12base"/"p13base" (the name table at 0x140818BB0, indexed by class).
    ///
    /// The arena handles mixed characters by itself: its setup step (sub_1403545F0) collects every player's class
    /// into the match info's class mask (+0x1D1), and when the arena map loads the player resource loader
    /// (sub_14027BB90) runs the match preload (sub_14034F270, PSP 0x08A40CEC), which loads each class in that mask.
    /// The lobby loads only the local character's model, so a remote player of another character would be created
    /// without one. In the tests so far the lobby had all three characters loaded already; should one be missing,
    /// MirageNet loads it with the game's own loader (sub_14011FD30(0x4350, name, group, 0)) into memory set aside for
    /// it (<see cref="ResourceRoom"/>: the preload's group 0x8FC cannot grow once the map is laid out), and holds that
    /// player's class back from the lobby until the model is there. Game thread only.
    /// </summary>
    public static unsafe class CharacterModels
    {
        /// <summary>[Arena] LoadOtherCharacters: load another character's model in the lobby when one joins.</summary>
        public static volatile bool LoadOthers = true;

        public const int FirstClass = 4, LastClass = 6;
        private const long RvaNames = 0x818BB0;      // char*[]: base model name by class (sub_140279850)
        private const int ResourceType = 0x4350;     // what the match preload passes
        private const int GiveUpMs = 20000;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ClassFn(int cls);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate long LoadFn(int type, IntPtr name, int area, int flags);
        private static ClassFn _loaded;  // sub_140279850: the class's base model resource is loaded
        private static LoadFn _load;     // sub_14011FD30: request "<name>.arc"

        private static readonly long[] RequestedAt = new long[LastClass + 1];
        private static readonly bool[] Reported = new bool[LastClass + 1];
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        public static bool Available { get; private set; }

        public static void Bind()
        {
            _loaded = Native.Bind<ClassFn>(0x279850, "40 53 48 83 EC 40 8B C1 BA 01 00 00 00 48 8D 0D");
            _load = Native.Bind<LoadFn>(0x11FD30, "40 53 55 56 57 48 81 EC D8 00 00 00 48 8B 05 F5");
            GameLoader.Bind();
            for (int c = FirstClass; c <= LastClass; c++)
                if (Name(c) == IntPtr.Zero) throw new InvalidOperationException("no model name for class " + c);
            Available = true;
        }

        /// <summary>The character a class code stands for.</summary>
        public static string Describe(int cls)
        {
            switch (cls)
            {
                case 4: return "Ventus";
                case 5: return "Aqua";
                case 6: return "Terra";
                default: return "class " + cls;
            }
        }

        /// <summary>Whether the model of <paramref name="cls"/> is loaded here (false if unknown).</summary>
        public static bool IsLoaded(int cls)
        {
            return Available && cls >= 1 && cls <= LastClass && _loaded(cls) != 0;
        }

        /// <summary>Which of the three characters' models the current map holds, for the log.</summary>
        public static string Summary()
        {
            if (!Available) return "unknown";
            var sb = new System.Text.StringBuilder();
            for (int c = FirstClass; c <= LastClass; c++)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(Describe(c)).Append(IsLoaded(c) ? " yes" : " no");
            }
            return sb.ToString();
        }

        /// <summary>Forget the requests: models belong to a map, and a new map starts without the extra ones.</summary>
        public static void Reset()
        {
            for (int c = 0; c <= LastClass; c++) { RequestedAt[c] = 0; Reported[c] = false; }
        }

        /// <summary>
        /// True once the model of <paramref name="cls"/> can be used here. Otherwise asks the game to load it (once
        /// per map) and returns false until it is there; gives up after <see cref="GiveUpMs"/> and says so once.
        /// </summary>
        public static bool Ready(int cls)
        {
            if (cls < FirstClass || cls > LastClass || !Available) return true; // nothing MirageNet knows how to load
            if (_loaded(cls) != 0)
            {
                if (RequestedAt[cls] > 0 && !Reported[cls])
                {
                    Reported[cls] = true;
                    Log.Info("CharacterModels: " + Describe(cls) + "'s model is loaded (" + (Clock.ElapsedMilliseconds - RequestedAt[cls]) + " ms)");
                }
                return true;
            }
            if (!LoadOthers) return false;
            long now = Clock.ElapsedMilliseconds;
            if (RequestedAt[cls] == 0)
            {
                if (GameLoader.Busy) return false; // asked again next frame
                if (!ResourceRoom.Has(ResourceRoom.CharacterPool, ResourceRoom.CharacterBytes))
                {
                    if (!Reported[cls])
                        Log.Warn("CharacterModels: " + Describe(cls) + "'s model is not loaded in this map and there is no room for it; players using " +
                                 Describe(cls) + " stay hidden in this lobby");
                    Reported[cls] = true;
                    return false;
                }
                RequestedAt[cls] = Math.Max(1, now);
                bool ok = (_load(ResourceType, Name(cls), ResourceRoom.CharacterGroup, 0) & 0xFF) != 0;
                if (ok) GameLoader.Start();
                Log.Info("CharacterModels: loading " + Describe(cls) + "'s model for the lobby (" + (ok ? "requested" : "the game refused") + ")");
            }
            else if (now - RequestedAt[cls] > GiveUpMs && !Reported[cls])
            {
                Reported[cls] = true;
                Log.Warn("CharacterModels: " + Describe(cls) + "'s model did not load; players using " + Describe(cls) + " stay hidden in this lobby");
            }
            return false;
        }

        /// <summary>
        /// A remote player's presence buffer as the lobby may see it: unchanged when its character's model is there,
        /// otherwise a copy with the class code cleared, which the lobby's presence loop does not spawn (it needs
        /// +0x9B ≠ 0) until the model has loaded.
        /// </summary>
        public static byte[] HoldUntilLoaded(byte[] buffer)
        {
            return Hold(buffer, Ready);
        }

        /// <summary><see cref="HoldUntilLoaded"/> with the model check passed in (unit-tested).</summary>
        public static byte[] Hold(byte[] buffer, Func<int, bool> ready)
        {
            if (buffer == null || buffer.Length <= 0x9B) return buffer;
            int cls = buffer[0x9B];
            if (cls == 0 || ready(cls)) return buffer;
            var held = (byte[])buffer.Clone();
            held[0x9B] = 0;
            return held;
        }

        private static IntPtr Name(int cls) { return *(IntPtr*)Native.Rva(RvaNames + 8L * cls); }
    }
}
