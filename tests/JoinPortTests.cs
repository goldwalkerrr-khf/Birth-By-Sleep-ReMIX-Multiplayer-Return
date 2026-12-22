using System;
using System.Collections.Generic;
using System.Reflection;
using MirageNet.Net;

/// <summary>
/// A direct-IP join with a port outside 1-65535 is refused with a message before anything changes: no exception, no
/// guest session left waiting in Connecting, and a session already running (here a host session over an in-memory
/// transport, no sockets) is kept as it was.
/// </summary>
internal static class JoinPortTests
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    /// <summary>An in-memory transport that sends nowhere and raises no events.</summary>
    private sealed class NullTransport : ITransport
    {
        public bool Disposed;
        public string Name { get { return "null"; } }
        public void Poll() { }
        public void Send(int connection, byte channel, Delivery delivery, byte[] data, int offset, int count) { }
        public void Disconnect(int connection, string reason) { }
        public int GetRtt(int connection) { return -1; }
        public string Describe(int connection) { return "null " + connection; }
        public void Dispose() { Disposed = true; }
        public event Action<int> Connected { add { } remove { } }
        public event Action<int, string> Disconnected { add { } remove { } }
        public event Action<int, byte, byte[], int, int> Received { add { } remove { } }
    }

    public static void OutOfRangePortStartsNoSession()
    {
        FieldInfo session = typeof(NetService).GetField("_session", Any);
        Check(session != null, "NetService changed shape");
        NetService.LeaveSession("test start"); // no session left over from an earlier test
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

            // A session already running is kept: the bad port is refused before the current session is left.
            var transport = new NullTransport();
            Session running = Session.CreateHost(transport, new LocalPlayerInfo { Name = "Terra" }, "Kept", 4);
            session.SetValue(null, running);
            NetService.JoinUdp("127.0.0.1", 70000);
            Check(session.GetValue(null) == running, "a bad-port join replaced the running session");
            Check(running.State != SessionState.Closed && !transport.Disposed, "a bad-port join closed the running session");
            while (NetService.TryDequeueUiLine(out line)) { }
        }
        finally
        {
            NetService.LeaveSession("test done");
            while (NetService.TryDequeueUiLine(out line)) { }
        }
    }
}
