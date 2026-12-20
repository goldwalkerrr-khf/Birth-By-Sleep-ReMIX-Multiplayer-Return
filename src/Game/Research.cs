using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// Research mode: records which multiplayer-related classes the game actually runs (and when), and dumps
    /// their objects to disk. This is how the remaining reverse-engineering is done: play through the Mirage
    /// Arena with research mode on, then the log shows exactly which code paths and objects are involved.
    /// </summary>
    public static unsafe class Research
    {
        private static VtableCounters _counters;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static long _nextReportMs;
        private static long _nextStateMs;
        private static string _dumpFolder;
        private static int _dumps;
        private const int MaxDumps = 400;
        private static readonly HashSet<string> DumpedObjects = new HashSet<string>();
        private static GameSnapshot _lastLogged;

        public static bool Enabled { get; private set; }

        public static void Install(string folder)
        {
            _dumpFolder = Path.Combine(folder, "research");
            Directory.CreateDirectory(_dumpFolder);
            _counters = new VtableCounters();
            _counters.Install(Addresses.ResearchVtables);
            Enabled = true;
        }

        public static void Uninstall()
        {
            if (_counters != null) _counters.Uninstall();
            Enabled = false;
        }

        /// <summary>Called once per frame on the game thread.</summary>
        public static void Tick(GameSnapshot snapshot)
        {
            if (!Enabled) return;
            long now = Clock.ElapsedMilliseconds;

            if (now >= _nextStateMs)
            {
                _nextStateMs = now + 1000;
                LogStateChanges(snapshot);
            }

            if (now < _nextReportMs) return;
            _nextReportMs = now + 500;

            foreach (VtableCounters.Slot slot in _counters.Slots)
            {
                long count = *slot.Counter;
                if (count == slot.LastSeenCount) continue;
                long delta = count - slot.LastSeenCount;
                bool first = slot.LastSeenCount == 0;
                slot.LastSeenCount = count;
                IntPtr self = *slot.LastThis;

                // Lifecycle slots (0-3) are always interesting; per-frame slots only when they start running.
                if (first || slot.Index <= 3 && delta < 5)
                {
                    Log.Info(string.Format("Research: {0} vfunc[{1}] {2} (+{3}, total {4}) this={5}",
                        slot.ClassName, slot.Index, first ? "FIRST CALL" : "called", delta, count, Native.Hex(self)));
                }
                if (self != IntPtr.Zero) DumpObject(slot.ClassName, self);
            }
        }

        private static void LogStateChanges(GameSnapshot s)
        {
            GameSnapshot last = _lastLogged;
            if (last == null || last.World != s.World || last.Room != s.Room || last.NetGameActive != s.NetGameActive ||
                last.PlayerObjectCount != s.PlayerObjectCount || last.HasLocalPlayer != s.HasLocalPlayer)
            {
                string player = s.HasLocalPlayer
                    ? string.Format("{0} netId={1} num={2} inNetGame={3} pos=({4:0.0}, {5:0.0}, {6:0.0}) rotY={7:0.00} obj={8}",
                        s.LocalPlayer.Character, s.LocalPlayer.NetId, s.LocalPlayer.Number, s.LocalPlayer.InNetGame,
                        s.LocalPlayer.X, s.LocalPlayer.Y, s.LocalPlayer.Z, s.LocalPlayer.RotY, Native.Hex(s.LocalPlayer.Address))
                    : "none";
                Log.Info(string.Format("State: {0}, netGame={1}, playerObjects={2}, local player: {3}",
                    s.WorldText, s.NetGameActive, s.PlayerObjectCount, player));
                _lastLogged = s;
            }
        }

        private static void DumpObject(string className, IntPtr self)
        {
            if (_dumps >= MaxDumps) return;
            string key = className + "@" + self.ToInt64().ToString("X");
            if (!DumpedObjects.Add(key)) return;
            byte[] bytes = Native.TryReadBytes(self, 0x800) ?? Native.TryReadBytes(self, 0x200);
            if (bytes == null) return;
            _dumps++;
            string safe = className.Replace(":", "_");
            string file = Path.Combine(_dumpFolder, string.Format("{0:D4}_{1}_{2:X}.bin", _dumps, safe, self.ToInt64()));
            try
            {
                File.WriteAllBytes(file, bytes);
            }
            catch (Exception ex)
            {
                Log.Warn("Research: could not write dump: " + ex.Message);
            }
        }
    }
}
