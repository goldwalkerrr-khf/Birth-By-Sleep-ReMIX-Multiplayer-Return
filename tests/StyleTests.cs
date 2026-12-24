using System;
using MirageNet.Game;

/// <summary>Command Style changes in network matches (StyleSync): whose files stay loaded and the confirmation wait.</summary>
internal static class StyleTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void OthersStylesStayLoaded()
    {
        const int shared = StyleRules.SharedGroup, empty = StyleRules.EmptyGroup;
        for (int id = 0; id < 6; id++) Check(StyleRules.GroupToEnd(id, 0, true) == shared, "nobody uses a style: clean up as the PC does, net id " + id);
        for (int id = 0; id < 6; id++)
            Check(StyleRules.GroupToEnd(id, 1 << id, true) == shared, "only the changing player uses one: its own files may go, net id " + id);
        Check(StyleRules.GroupToEnd(0, 0x3, true) == empty && StyleRules.GroupToEnd(1, 0x3, true) == empty, "both use one: neither change ends the other's");
        Check(StyleRules.GroupToEnd(0, 0x2, true) == empty, "my change must not end the other player's style");
        Check(StyleRules.GroupToEnd(2, 0x1, true) == empty, "another player's change must not end mine");
        for (int users = 0; users < 64; users++)
            for (int id = 0; id < 6; id++) Check(StyleRules.GroupToEnd(id, users, false) == shared, "without room everything is cleaned up as before");
        Check(empty > 0xA8B && empty <= 0x144F && empty != shared, "the empty group is in the styles' own pool");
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
