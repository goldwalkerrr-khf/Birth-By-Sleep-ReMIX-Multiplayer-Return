using System;
using System.Collections;
using System.Net;
using System.Reflection;
using MirageNet.Net;

/// <summary>
/// The list of one LAN scan: replies carrying the scan's nonce from many endpoints (one address can name any port)
/// fill it only up to its cap, duplicates are dropped, and the first sessions found are the ones kept. Drives
/// NetService's own reply handler through reflection.
/// </summary>
internal static class ScanListTests
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void ScanListIsCapped()
    {
        FieldInfo nonceField = typeof(NetService).GetField("_scanNonce", Any);
        FieldInfo listField = typeof(NetService).GetField("ScanResults", Any);
        MethodInfo onReply = typeof(NetService).GetMethod("OnScanReply", Any);
        FieldInfo capField = typeof(NetService).GetField("MaxScanResults", Any);
        Check(nonceField != null && listField != null && onReply != null, "the scan handler changed shape");
        int cap = capField != null ? (int)capField.GetValue(null) : 64;
        var list = (IList)listField.GetValue(null);
        object savedNonce = nonceField.GetValue(null);
        const uint nonce = 0x5CA9u;
        nonceField.SetValue(null, nonce);
        list.Clear();
        ClearSeen();
        try
        {
            var from = new IPEndPoint(IPAddress.Parse("192.168.7.9"), 47821);
            Action<int, uint> reply = (port, n) =>
            {
                byte[] r = LanDiscovery.Reply(n, "Session " + port, "Host", 1, 3, "Lobby", port, "build");
                onReply.Invoke(null, new object[] { from, r, 0, r.Length });
            };
            reply(1000, nonce);
            reply(1000, nonce); // the same endpoint again
            reply(1001, nonce + 1); // another scan's nonce
            Check(list.Count == 1, list.Count + " entries after one session, a duplicate and a foreign nonce");
            Action<string, int, string, uint> tagged = (address, port, name, tag) =>
            {
                byte[] r = LanDiscovery.Reply(nonce, name, "Host", 1, 3, "Lobby", port, "build", tag);
                onReply.Invoke(null, new object[] { new IPEndPoint(IPAddress.Parse(address), port), r, 0, r.Length });
            };
            foreach (string address in new[] { "192.168.68.77", "192.168.75.1", "192.168.56.1", "127.0.0.1" }) tagged(address, 47821, "Arena", 77);
            Check(list.Count == 2 && ((LanHostInfo)list[1]).EndPoint.Address.ToString() == "192.168.68.77", "one session, answered from four addresses of its PC, is listed once, with the first: " + list.Count);
            tagged("192.168.68.80", 47821, "Arena", 78);
            tagged("192.168.68.81", 47821, "Other arena", 77);
            Check(list.Count == 4, "another host, and one that only copies the number, stay separate entries: " + list.Count);
            list.Clear();
            ClearSeen();
            reply(1000, nonce);
            for (int port = 1001; port < 1001 + 20 * cap; port++) reply(port, nonce);
            Console.Write("[" + (20 * cap + 1) + " distinct replies: " + list.Count + " kept, cap " + cap + "] ");
            Check(list.Count <= cap, list.Count + " sessions listed, more than the cap of " + cap);
            Check(list.Count == cap, "only " + list.Count + " of " + cap + " listed");
            var first = (LanHostInfo)list[0];
            var last = (LanHostInfo)list[cap - 1];
            Check(first.EndPoint.Port == 1000 && last.EndPoint.Port == 1000 + cap - 1, "not the first sessions found were kept");
        }
        finally
        {
            list.Clear();
            ClearSeen();
            nonceField.SetValue(null, savedNonce);
        }
    }

    /// <summary>Clears the endpoints the scan has seen, as a new scan does (no such set before the cap).</summary>
    private static void ClearSeen()
    {
        foreach (string name in new[] { "ScanSeen", "ScanSessions" })
        {
            FieldInfo seen = typeof(NetService).GetField(name, Any);
            if (seen == null) continue;
            object set = seen.GetValue(null);
            set.GetType().GetMethod("Clear").Invoke(set, null);
        }
    }
}
