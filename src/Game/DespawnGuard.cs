namespace MirageNet.Game
{
    /// <summary>
    /// Safety net for the restored PSP despawn. A real departure despawns a slot once; the same slot despawned again
    /// and again within seconds means the lobby keeps rejecting a player it just spawned (the 2026-12-20 regression
    /// was 4,500 kills in two minutes). Then the guard pauses the restored despawn for that slot, which falls back to
    /// the PC's original behaviour (the player is kept), and asks for one warning in the log instead of thousands
    /// of lines. Pure logic with a millisecond clock so it can be unit-tested.
    /// </summary>
    public sealed class DespawnGuard
    {
        public const int MaxDespawns = 8;
        public const int WindowMs = 3000;
        public const int PauseMs = 30000;

        private readonly int[] _count;
        private readonly int[] _windowStart;
        private readonly int[] _pausedUntil;
        private readonly bool[] _paused;

        public DespawnGuard(int slots)
        {
            _count = new int[slots];
            _windowStart = new int[slots];
            _pausedUntil = new int[slots];
            _paused = new bool[slots];
        }

        public enum Verdict { Despawn, Skip, SkipAndWarn }

        /// <summary>Called for every despawn request; <paramref name="nowMs"/> is Environment.TickCount.</summary>
        public Verdict Check(int slot, int nowMs)
        {
            if (slot < 0 || slot >= _count.Length) return Verdict.Despawn;
            if (_paused[slot])
            {
                if (unchecked(nowMs - _pausedUntil[slot]) < 0) return Verdict.Skip;
                _paused[slot] = false;
                _count[slot] = 0;
                _windowStart[slot] = nowMs;
            }
            if (_count[slot] == 0 || unchecked(nowMs - _windowStart[slot]) > WindowMs)
            {
                _windowStart[slot] = nowMs;
                _count[slot] = 0;
            }
            if (++_count[slot] <= MaxDespawns) return Verdict.Despawn;
            _paused[slot] = true;
            _pausedUntil[slot] = unchecked(nowMs + PauseMs);
            _count[slot] = 0;
            return Verdict.SkipAndWarn;
        }
    }
}
