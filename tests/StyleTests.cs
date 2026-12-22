using System;
using MirageNet.Game;

/// <summary>Command Style changes in network matches (StyleSync): resource groups and the confirmation wait.</summary>
internal static class StyleTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void GroupsByPlayer()
    {
        Check(StyleRules.GroupFor(0, true) == 0x13EC, "the local player keeps the PC's shared group");
        Check(StyleRules.GroupFor(1, true) == 0x13ED && StyleRules.GroupFor(2, true) == 0x13EE, "net ids 1 and 2 in the PC's own pool");
        for (int id = 3; id < 6; id++) Check(StyleRules.GroupFor(id, true) == 0x13EF, "net id " + id);
        for (int id = 0; id < 6; id++)
            Check(StyleRules.GroupFor(id, true) <= 0x144F && StyleRules.GroupFor(id, true) > 0xA8B, "pool 3 only (the PSP's pools 11-13 crash on PC): " + id);
        for (int id = 0; id < 6; id++) Check(StyleRules.GroupFor(id, false) == 0x13EC, "shared when turned off: net id " + id);
        var seen = new System.Collections.Generic.HashSet<int>();
        for (int id = 0; id < 3; id++) Check(seen.Add(StyleRules.GroupFor(id, true)), "the three players of a match share a group");
    }

    public static void StyleChangeNeverWaitsForever()
    {
        var w = new StyleRules.Wait();
        const int limit = 1500;
        Check(!StyleRules.ShouldForce(w, 0, 0, 0, limit), "no style, no wait");
        Check(!StyleRules.ShouldForce(w, 0, 5, 100, limit), "no style: whatever the agreement");

        // confirmed in time: nothing forced
        Check(!StyleRules.ShouldForce(w, 12, 0, 1000, limit) && w.SinceMs == 1000, "the wait starts");
        Check(!StyleRules.ShouldForce(w, 12, 0, 2400, limit), "still within the limit");
        Check(!StyleRules.ShouldForce(w, 12, 12, 2450, limit) && w.SinceMs < 0, "confirmed");
        Check(!StyleRules.ShouldForce(w, 12, 12, 9000, limit), "staying confirmed forces nothing");

        // never confirmed: forced from the limit until the token changes
        Check(!StyleRules.ShouldForce(w, 20, 12, 10000, limit), "a new style waits");
        Check(!StyleRules.ShouldForce(w, 20, 0, 11499, limit), "just inside the limit");
        Check(StyleRules.ShouldForce(w, 20, 0, 11500, limit), "the limit forces it");
        Check(StyleRules.ShouldForce(w, 20, 20, 11516, limit), "kept while the token lasts, even once agreed");
        Check(StyleRules.ShouldForce(w, 20, 0, 30000, limit), "and if the agreement drops again");
        Check(!StyleRules.ShouldForce(w, 0, 0, 30016, limit) && !w.Forcing, "the style ended");
        Check(!StyleRules.ShouldForce(w, 20, 0, 30032, limit), "the same token again waits anew");

        w.Reset();
        Check(w.Token == 0 && w.SinceMs < 0 && !w.Forcing, "reset");
    }
}
