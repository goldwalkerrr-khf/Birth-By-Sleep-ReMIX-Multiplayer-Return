using System;
using System.Collections.Generic;
using System.Reflection;
using MirageNet.Net;

/// <summary>
/// The Steam host's lobby member poll: a member it has not seen is accepted and probed once; one who left the lobby is
/// forgotten, so coming back is accepted and probed again. The helper is reached through reflection, so this test
/// builds against the code before it too, and fails there.
/// </summary>
internal static class LobbyMemberTests
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void RejoinedMemberIsProbedAgain()
    {
        MethodInfo update = typeof(NetService).GetMethod("NewLobbyMembers", Any);
        Check(update != null, "no NetService.NewLobbyMembers: the member poll can't forget members who left");
        var known = new HashSet<ulong>();
        const ulong self = 1;
        Func<ulong[], string> poll = members =>
        {
            var fresh = (List<ulong>)update.Invoke(null, new object[] { known, members, self });
            return string.Join(",", fresh.ConvertAll(m => m.ToString()).ToArray());
        };
        string got = poll(new ulong[] { 1, 2, 3 });
        Check(got == "2,3", "first poll: " + got + ", expected 2,3 (never the host itself)");
        got = poll(new ulong[] { 1, 2, 3 });
        Check(got == "", "a second poll probed " + got + " again");
        got = poll(new ulong[] { 1, 3 });
        Check(got == "", "a poll after 2 left probed " + got);
        Check(!known.Contains(2), "member 2 left the lobby but is still known");
        got = poll(new ulong[] { 1, 3, 2 });
        Check(got == "2", "member 2 came back: probed " + (got.Length == 0 ? "nobody" : got) + ", expected 2");
        got = poll(new ulong[0]);
        Check(got == "" && known.Count == 0, "an empty lobby left " + known.Count + " members known");
    }
}
