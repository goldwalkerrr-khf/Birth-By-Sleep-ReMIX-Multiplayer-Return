using System;
using System.Diagnostics;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// Gives MirageNet a callback once per game frame, on the game thread, by wrapping the game's call to
    /// SteamAPI_RunCallbacks (made from its platform tick). Everything that touches live game objects runs here.
    /// </summary>
    public static class FrameHook
    {
        private static IatHook _hook;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static long _frames;
        private static long _lastRateMs;
        private static long _framesAtLastRate;
        private static int _errorCount;

        public static int GameThreadId { get; private set; }
        public static double FramesPerSecond { get; private set; }
        public static long FrameCount { get { return _frames; } }

        /// <summary>Per-frame subscribers (run on the game thread, after the game's Steam callbacks).</summary>
        public static event Action<GameSnapshot> Frame;

        public static void Install()
        {
            _hook = new IatHook(Addresses.Iat_SteamAPI_RunCallbacks, (NativeVoidFn)OnRunCallbacks, "steam_api64.dll");
            _hook.Install();
            Log.Info("Frame hook installed on SteamAPI_RunCallbacks");
        }

        public static void Uninstall()
        {
            if (_hook != null) _hook.Uninstall();
        }

        private static void OnRunCallbacks()
        {
            _hook.Original();
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                // Never let an exception cross back into native code. Log the first few, then go quiet.
                if (_errorCount++ < 20) Log.Error("Frame tick failed", ex);
            }
        }

        private static void Tick()
        {
            _frames++;
            if (GameThreadId == 0)
            {
                GameThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
                Log.Info("First frame tick on managed thread " + GameThreadId + " (native " + Native.GetCurrentThreadId() + ")");
            }
            FrameWatch.Frame();
            long now = Clock.ElapsedMilliseconds;
            if (now - _lastRateMs >= 2000)
            {
                FramesPerSecond = (_frames - _framesAtLastRate) * 1000.0 / Math.Max(1, now - _lastRateMs);
                _framesAtLastRate = _frames;
                _lastRateMs = now;
            }

            GameState.Capture();
            GameSnapshot snapshot = GameState.Latest;
            Research.Tick(snapshot);

            var handler = Frame;
            if (handler != null) handler(snapshot);
        }
    }
}
