using System;
using MirageNet.Game;

/// <summary>
/// The lobby rejoin after a transporter, replayed frame by frame the way the game moves its two state machines
/// (online state +0x70, menu state +0x6E) in the clip of 2026-12-20.
/// </summary>
internal static class RejoinTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static long _frame;

    private static RejoinTracker.Action Step(RejoinTracker t, int online, int menu, bool want)
    {
        return t.Update(++_frame, online, menu, want);
    }

    public static void Transporter()
    {
        var t = new RejoinTracker();
        _frame = 0;
        for (int i = 0; i < 10; i++) Check(Step(t, 7, 0, true) == RejoinTracker.Action.None, "online: nothing to do");

        // the transporter: menu 7 -> 9, the lobby leaves online mode (9 -> 10 -> 0)
        Check(Step(t, 7, 9, true) == RejoinTracker.Action.None, "transporter starts while online");
        Check(Step(t, 9, 9, true) == RejoinTracker.Action.None && t.Pending, "leaving is noticed");
        Check(t.LeftWithMenuState == 9, "menu state recorded");
        Check(Step(t, 10, 9, true) == RejoinTracker.Action.None, "state 10");
        for (int i = 0; i < 30; i++) Check(Step(t, 0, 9, true) == RejoinTracker.Action.None, "warp not done yet");
        for (int i = 0; i < 25; i++) Check(Step(t, 0, 10, true) == RejoinTracker.Action.None, "arrival animation");

        // menu idle: rejoin after IdleFramesBeforeRejoin frames
        for (int i = 1; i < RejoinTracker.IdleFramesBeforeRejoin; i++)
            Check(Step(t, 0, 0, true) == RejoinTracker.Action.None, "waiting for a stable idle menu");
        Check(Step(t, 0, 0, true) == RejoinTracker.Action.StopLibrary, "library restarted after the idle wait");
        for (int i = 1; i < RejoinTracker.RestartGapFrames; i++)
            Check(Step(t, 0, 0, true) == RejoinTracker.Action.None, "gap between stop and start");
        Check(Step(t, 0, 0, true) == RejoinTracker.Action.StartFlow, "flow restarted");
        Check(t.Rejoining && !t.Pending, "rejoining");
        Check(Step(t, 1, 0, true) == RejoinTracker.Action.None && Step(t, 2, 0, true) == RejoinTracker.Action.None &&
              Step(t, 4, 0, true) == RejoinTracker.Action.None && t.Rejoining, "rejoin flow keeps the no-teleport mark until state 7");
        t.RejoinCompleted();
        Check(Step(t, 7, 0, true) == RejoinTracker.Action.None && !t.Rejoining && !t.Pending, "back online");
    }

    public static void MenuActivityRestartsTheWait()
    {
        var t = new RejoinTracker();
        _frame = 0;
        Step(t, 7, 0, true);
        Step(t, 0, 9, true);
        for (int i = 0; i < RejoinTracker.IdleFramesBeforeRejoin - 1; i++) Step(t, 0, 0, true);
        Check(Step(t, 0, 10, true) == RejoinTracker.Action.None, "menu busy again");
        for (int i = 1; i < RejoinTracker.IdleFramesBeforeRejoin; i++)
            Check(Step(t, 0, 0, true) == RejoinTracker.Action.None, "the idle count starts over");
        Check(Step(t, 0, 0, true) == RejoinTracker.Action.StopLibrary, "then rejoins");
    }

    public static void NoRejoinWhenTheUserLeaves()
    {
        var t = new RejoinTracker();
        _frame = 0;
        Step(t, 7, 0, true);
        // unticked: MirageNet itself sends the lobby to 9
        Check(Step(t, 9, 0, false) == RejoinTracker.Action.None, "user leaving");
        Check(Step(t, 10, 0, false) == RejoinTracker.Action.None, "user leaving");
        for (int i = 0; i < 100; i++) Check(Step(t, 0, 0, false) == RejoinTracker.Action.None, "stays offline");
        Check(!t.Pending && !t.Rejoining, "nothing pending");
        // ticked again later: a fresh first join is the normal path, not a rejoin
        Check(Step(t, 0, 0, true) == RejoinTracker.Action.None && !t.Pending, "first join is not a rejoin");
    }

    public static void ErrorsBeforeOnlineAreNotRejoined()
    {
        var t = new RejoinTracker();
        _frame = 0;
        Step(t, 1, 0, true);
        Step(t, 2, 0, true);
        Step(t, 3, 0, true);
        for (int i = 0; i < 100; i++) Check(Step(t, 0, 0, true) == RejoinTracker.Action.None, "never online, nothing to rejoin");
        Check(!t.Pending, "no rejoin after a failed first join");
    }

    public static void DespawnGuardStopsLoops()
    {
        var g = new DespawnGuard(6);
        int now = 1000;
        for (int i = 0; i < DespawnGuard.MaxDespawns; i++, now += 33)
            Check(g.Check(5, now) == DespawnGuard.Verdict.Despawn, "normal despawns pass");
        Check(g.Check(5, now) == DespawnGuard.Verdict.SkipAndWarn, "a loop is stopped once with a warning");
        Check(g.Check(5, now + 100) == DespawnGuard.Verdict.Skip, "then kept quietly");
        Check(g.Check(4, now + 100) == DespawnGuard.Verdict.Despawn, "other slots are not affected");
        Check(g.Check(5, now + DespawnGuard.PauseMs + 1) == DespawnGuard.Verdict.Despawn, "resumes after the pause");
    }

    public static void DespawnGuardAllowsNormalLeaves()
    {
        var g = new DespawnGuard(6);
        int now = int.MaxValue - 5000; // TickCount wraps after ~25 days
        for (int i = 0; i < 50; i++, now = unchecked(now + DespawnGuard.WindowMs + 500))
            Check(g.Check(1, now) == DespawnGuard.Verdict.Despawn, "spaced-out despawns always pass (incl. clock wrap)");
    }
}
