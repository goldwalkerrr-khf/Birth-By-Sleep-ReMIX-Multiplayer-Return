using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// Writes down when the game stops finishing frames, and where it is then: addresses inside the game's own code, which
    /// say nothing about the player. The freeze of the ninth test (2026-12-24) left no trace in the log; it was found only
    /// because someone watched the game from outside while it happened (docs/RE-NOTES.md §21).
    /// </summary>
    public static unsafe class FrameWatch
    {
        /// <summary>A frame this long gets a line once it is over.</summary>
        public const int SlowMs = 500;
        /// <summary>Without a new frame for this long, the watcher looks where the game is.</summary>
        public const int StuckMs = 1500;
        private const int MostLines = 60, MostPlaces = 14, StackBytes = 0x3000;

        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static long _lastMs = -1;     // when the last frame began (game thread writes, watcher reads)
        private static uint _threadId;
        private static int _lines;
        private static Thread _watcher;

        private static long _matchSinceMs;
        private static int _frames, _over100;
        private static long _longest;

        // the same, apart for the time another program's window was in front (two games on one PC)
        private const int LookEvery = 15; // frames
        private static bool _behind;
        private static int _behindFrames;
        private static long _behindMs;

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();

        /// <summary>Every frame on the game thread.</summary>
        public static void Frame()
        {
            long now = Clock.ElapsedMilliseconds, last = Interlocked.Read(ref _lastMs);
            Interlocked.Exchange(ref _lastMs, now);
            if (_watcher == null)
            {
                _threadId = Native.GetCurrentThreadId();
                _watcher = new Thread(Watch) { IsBackground = true, Name = "MirageNet.FrameWatch" };
                _watcher.Start();
            }
            if (last < 0) return;
            long took = now - last;
            if (_frames++ % LookEvery == 0)
            {
                uint process;
                GetWindowThreadProcessId(GetForegroundWindow(), out process);
                _behind = process != GetCurrentProcessId();
            }
            if (_behind) { _behindFrames++; _behindMs += took; }
            if (took > 100) _over100++;
            if (took > _longest) _longest = took;
            if (took >= SlowMs) Line("FrameWatch: one frame took " + (took / 1000.0).ToString("0.0") + " s");
        }

        public static void BeginMatch()
        {
            _matchSinceMs = Clock.ElapsedMilliseconds;
            _frames = _over100 = _behindFrames = 0;
            _longest = _behindMs = 0;
        }

        /// <summary>How smoothly the match ran on this computer.</summary>
        public static string EndMatch()
        {
            long ms = Clock.ElapsedMilliseconds - _matchSinceMs;
            return Summary(_frames, ms, _longest, _over100) + Behind(_frames, ms, _behindFrames, _behindMs);
        }

        /// <summary>How much slower the game was while its window was not the one in front; "" if that was hardly ever.</summary>
        internal static string Behind(int frames, long ms, int behindFrames, long behindMs)
        {
            if (behindMs < 1000 || ms <= 0) return "";
            long front = ms - behindMs;
            return "; behind another window (" + (100 * behindMs / ms) + "% of the time) at " + (behindFrames * 1000.0 / behindMs).ToString("0.0") +
                   (front < 1000 ? "" : ", in front at " + ((frames - behindFrames) * 1000.0 / front).ToString("0.0"));
        }

        internal static string Summary(int frames, long ms, long longest, int over100)
        {
            return "this match ran at " + (ms <= 0 ? 0.0 : frames * 1000.0 / ms).ToString("0.0") + " frames a second here; the longest took " +
                   (longest / 1000.0).ToString("0.00") + " s, " + over100 + " over 0.1 s";
        }

        private static void Line(string text)
        {
            if (_lines >= MostLines) return;
            Log.Info(text + (++_lines == MostLines ? " (further ones are not logged)" : ""));
        }

        private static void Watch()
        {
            long looked = -1;
            while (true)
            {
                Thread.Sleep(250);
                try
                {
                    long last = Interlocked.Read(ref _lastMs), stuck = Clock.ElapsedMilliseconds - last;
                    if (last < 0 || stuck < StuckMs || last == looked) continue;
                    looked = last; // once per long frame
                    Line("FrameWatch: no new frame for " + (stuck / 1000.0).ToString("0.0") + " s; the game is at " + Where(_threadId));
                }
                catch (Exception ex)
                {
                    Log.Warn("FrameWatch: stopped (" + ex.Message + ")");
                    return;
                }
            }
        }

        // ---- where a thread of this process is
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenThread(uint access, bool inherit, uint id);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetThreadContext(IntPtr thread, byte* context);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        private const uint ThreadGetContext = 0x0008;
        private const uint ContextControl = 0x100001; // CONTEXT_AMD64 | CONTEXT_CONTROL: rip and rsp
        private const int ContextBytes = 1232, ContextFlags = 0x30, ContextRsp = 0x98, ContextRip = 0xF8;

        /// <summary>
        /// The thread's place in the game's code and the calls that led there, innermost first, as offsets from the game's
        /// base. The thread is not stopped for it: while it hangs its stack stays as it is, and otherwise a wrong line is
        /// all that can come of it.
        /// </summary>
        internal static string Where(uint threadId)
        {
            IntPtr thread = OpenThread(ThreadGetContext, false, threadId);
            if (thread == IntPtr.Zero) return "?";
            long rip, rsp;
            IntPtr block = Marshal.AllocHGlobal(ContextBytes + 16);
            try
            {
                byte* context = (byte*)(((long)block + 15) & ~15L);
                for (int i = 0; i < ContextBytes; i++) context[i] = 0;
                *(uint*)(context + ContextFlags) = ContextControl;
                if (!GetThreadContext(thread, context)) return "?";
                rip = *(long*)(context + ContextRip);
                rsp = *(long*)(context + ContextRsp);
            }
            finally
            {
                Marshal.FreeHGlobal(block);
                CloseHandle(thread);
            }
            long low, high;
            CodeRange(Native.ImageBase, out low, out high);
            var places = new List<string> { rip >= low && rip < high ? Offset(rip) : "a wait or a system call" };
            for (int at = 0; at < StackBytes && places.Count < MostPlaces; at += 0x200)
            {
                byte[] part = Native.TryReadBytes(new IntPtr(rsp + at), 0x200);
                if (part == null) break;
                for (int i = 0; i < part.Length && places.Count < MostPlaces; i += 8)
                {
                    long v = BitConverter.ToInt64(part, i);
                    if (v > low + 8 && v < high && AfterCall(Native.TryReadBytes(new IntPtr(v - 7), 7))) places.Add(Offset(v));
                }
            }
            return string.Join(" < ", places.ToArray());
        }

        private static string Offset(long address) { return "0x" + (address - Native.ImageBase.ToInt64()).ToString("X"); }

        /// <summary>Whether the 7 bytes before an address end in a call instruction: only then it is where a call returns to.</summary>
        internal static bool AfterCall(byte[] before)
        {
            if (before == null || before.Length != 7) return false;
            if (before[2] == 0xE8) return true;                                                        // call rel32
            for (int start = 0; start <= 5; start++)                                                   // call r/m: FF /2, 2 to 7 bytes
            {
                if (before[start] != 0xFF || (before[start + 1] & 0x38) != 0x10) continue;
                int mod = before[start + 1] >> 6, rm = before[start + 1] & 7;
                int length = 2 + (mod != 3 && rm == 4 ? 1 : 0) + (mod == 1 ? 1 : mod == 2 || (mod == 0 && rm == 5) ? 4 : 0);
                if (start + length == 7) return true;
            }
            return false;
        }

        /// <summary>The range of the first section (.text) of the program loaded at <paramref name="image"/>.</summary>
        private static void CodeRange(IntPtr image, out long low, out long high)
        {
            byte* b = (byte*)image;
            byte* pe = b + *(int*)(b + 0x3C);
            byte* section = pe + 24 + *(ushort*)(pe + 20);
            low = image.ToInt64() + *(uint*)(section + 12);
            high = low + *(uint*)(section + 8);
        }
    }

    /// <summary>
    /// Keeps the game at full speed while its window is covered. The game paces its frames with a 60 Hz multimedia timer,
    /// and Windows 11 stops honouring a program's timer resolution once its window can't be seen: the frames then come late
    /// and unevenly, for everyone in the match. Only while connected to other players; Windows decides again after that.
    /// </summary>
    public static class BackgroundSpeed
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PowerThrottling { public uint Version, ControlMask, StateMask; }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(IntPtr process, int what, ref PowerThrottling state, int size);

        private const int ProcessPowerThrottling = 4;
        private const uint ExecutionSpeed = 1, IgnoreTimerResolution = 4;
        private static bool _on, _unavailable;

        /// <summary>Every frame: <paramref name="wanted"/> while connected.</summary>
        public static void Keep(bool wanted)
        {
            if (wanted == _on || _unavailable) return;
            _on = wanted;
            try
            {
                // Windows 10 does not know the timer flag and refuses both: ask for the other one alone there.
                bool done = Set(wanted ? ExecutionSpeed | IgnoreTimerResolution : 0) || Set(wanted ? ExecutionSpeed : 0);
                if (wanted) Log.Info("BackgroundSpeed: " + (done ? "the game keeps its speed while its window is covered" : "Windows refused to keep a covered game at full speed"));
            }
            catch (EntryPointNotFoundException)
            {
                _unavailable = true; // older than Windows 8
            }
        }

        private static bool Set(uint control)
        {
            var state = new PowerThrottling { Version = 1, ControlMask = control, StateMask = 0 };
            return SetProcessInformation(Native.GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf(typeof(PowerThrottling)));
        }
    }
}
