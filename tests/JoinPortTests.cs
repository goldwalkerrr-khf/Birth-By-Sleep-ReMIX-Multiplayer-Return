using System;
using System.Collections.Generic;
using System.Reflection;
using MirageNet.Net;

/// <summary>
/// A direct-IP join with a port outside 1-65535 is refused with a message before any session starts: no exception,
/// no guest session left waiting in Connecting.
/// </summary>
internal static class JoinPortTests
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void OutOfRangePortStartsNoSession()
    {
        FieldInfo session = typeof(NetService).GetField("_session", Any);
        string line;
        while (NetService.TryDequeueUiLine(out line)) { }
        try
        {
            foreach (int port in new[] { 70000, 65536, 0, -1 })
            {
                try
                {
                    NetService.JoinUdp("127.0.0.1", port);
                }
                catch (Exception ex)
                {
                    throw new Exception("port " + port + ": JoinUdp threw " + ex.GetType().Name + " (" + ex.Message + ")");
                }
                Check(session.GetValue(null) == null, "port " + port + ": a session started and waits in Connecting");
                var lines = new List<string>();
                while (NetService.TryDequeueUiLine(out line)) lines.Add(line);
                string all = string.Join("\n", lines.ToArray());
                Check(all.Contains("port") && all.Contains("65535"), "port " + port + ": no clear message: " + all);
            }
        }
        finally
        {
            NetService.LeaveSession("test done");
        }
    }
}
