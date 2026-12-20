namespace MirageNet.Game
{
    /// <summary>
    /// Decides when to bring the Mirage Arena lobby back online after the game itself took it offline.
    ///
    /// The lobby leaves online mode on its own (online state 7 -> 9 -> 10 -> 0) whenever the player uses a
    /// transporter: the transporter's menu state (lobby +0x6E = 9) only performs the warp once the online state reads
    /// 0, exactly as on PSP, where you then walked back to the lobby centre to go online again. That entry point was
    /// cut from the PC version, so MirageNet rejoins by itself once the menu state machine is idle again: it stops the
    /// network library, waits a few frames, starts it and restarts the online flow. <see cref="Rejoining"/> tells the
    /// lobby code to finish that flow without the first-join teleport to the spawn point.
    ///
    /// Pure logic (no game memory) so it can be unit-tested frame by frame.
    /// </summary>
    public sealed class RejoinTracker
    {
        public enum Action
        {
            None,
            /// <summary>Stop the network library (the lobby left it in mode 2, which blocks a new start).</summary>
            StopLibrary,
            /// <summary>Start the library and set the lobby's online state to 1.</summary>
            StartFlow,
        }

        /// <summary>Menu state must stay idle (0) this many frames in a row before rejoining.</summary>
        public const int IdleFramesBeforeRejoin = 20;
        /// <summary>Frames between stopping and restarting the library task.</summary>
        public const int RestartGapFrames = 3;

        private bool _wasOnline;
        private int _idleFrames;
        private long _startAt = -1;

        /// <summary>The lobby went offline by itself and a rejoin is scheduled.</summary>
        public bool Pending { get; private set; }

        /// <summary>A rejoin flow is running: lobby state 4 must not teleport the player.</summary>
        public bool Rejoining { get; private set; }

        /// <summary>Why the last rejoin was scheduled (menu state seen when the lobby left online mode).</summary>
        public int LeftWithMenuState { get; private set; }

        public void Reset()
        {
            _wasOnline = false;
            _idleFrames = 0;
            _startAt = -1;
            Pending = false;
            Rejoining = false;
        }

        /// <summary>Called once per frame with the lobby's online state (+0x70) and menu state (+0x6E).</summary>
        public Action Update(long frame, int onlineState, int menuState, bool wantOnline)
        {
            if (!wantOnline)
            {
                Reset();
                return Action.None;
            }
            if (onlineState == 7)
            {
                _wasOnline = true;
                Pending = false;
                Rejoining = false;
                _startAt = -1;
                return Action.None;
            }
            if (_wasOnline && (onlineState == 9 || onlineState == 10 || onlineState == 0))
            {
                _wasOnline = false;
                Pending = true;
                Rejoining = false;
                _idleFrames = 0;
                _startAt = -1;
                LeftWithMenuState = menuState;
            }
            if (!Pending || onlineState != 0) return Action.None;

            if (_startAt >= 0)
            {
                if (frame < _startAt) return Action.None;
                _startAt = -1;
                Pending = false;
                Rejoining = true;
                return Action.StartFlow;
            }
            _idleFrames = menuState == 0 ? _idleFrames + 1 : 0;
            if (_idleFrames < IdleFramesBeforeRejoin) return Action.None;
            _startAt = frame + RestartGapFrames;
            return Action.StopLibrary;
        }

        /// <summary>The rejoin reached the presence loop without the teleport.</summary>
        public void RejoinCompleted()
        {
            Rejoining = false;
        }
    }
}
