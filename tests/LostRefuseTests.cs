using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using MirageNet.Net;

/// <summary>
/// A lost REFUSE: the host answers a repeated PROOF of a refused attempt from its recent refusals. The table is reached
/// through reflection, so these tests build against the code before it too, and fail there. Scripted clock.
/// </summary>
internal static class LostRefuseTests
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private const byte TChallenge = 10, TProof = 11, TRefuse = 9;
    private static int _nextPort = 49500 + NetTests.PortShift;
    private static int Port() { return _nextPort++; }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    // ------------------------------------------------------------------ a lost REFUSE

    /// <summary>
    /// A guest's PROOF is refused (a wrong password, or a lockout that started while its handshake was open), and that
    /// one REFUSE is lost. The guest resends its PROOF every 250 ms; the host answers the repeat with the same REFUSE
    /// from its recent refusals, so the guest shows the real reason within a second instead of giving up after 15 s with
    /// "the host is busy or not answering". The repeat is not counted as another wrong password, and repeats are
    /// answered only within the refusal budget (a burst of ReplyBurstPerSource per address). Scripted clock, 25 ms steps.
    /// </summary>
    private static void LostRefuse(bool lockout, string expected)
    {
        long fakeNow = 0;
        UdpTransport.TestClock = () => fakeNow;
        int port = Port();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        host.SetHostPassword("secret");
        guest.SetGuestPassword(lockout ? "secret" : "nope");
        bool locked = false;
        host.AdmissionCheck = a => locked ? "too many wrong passwords from your address; try again in a minute" : null;
        int wrong = 0, refuses = 0;
        long firstRefuseAt = -1, closedAt = -1;
        string closed = null;
        byte[] proof = null;
        host.WrongPassword += a => wrong++;
        guest.Disconnected += (h, r) => { closed = r; closedAt = fakeNow; };
        UdpTransport.TestDropFilter = (buf, len) => buf[3] == TRefuse && refuses == 0; // the first REFUSE is lost (the tap counts it after)
        UdpTransport.TestWireTap = (buf, len) =>
        {
            if (buf[3] == TChallenge && lockout) locked = true; // the lock starts while the handshake is open
            if (buf[3] == TProof && proof == null) { proof = new byte[len]; Buffer.BlockCopy(buf, 0, proof, 0, len); }
            if (buf[3] == TRefuse && ++refuses == 1) firstRefuseAt = fakeNow;
        };
        try
        {
            guest.Connect(new IPEndPoint(IPAddress.Loopback, port));
            for (; fakeNow <= 16000 && closed == null; fakeNow += 25)
            {
                guest.Poll();
                host.Poll();
            }
            Console.Write("[REFUSE lost at " + firstRefuseAt + " ms; guest closed at " + closedAt + " ms: " + (closed ?? "never") + "] ");
            Check(firstRefuseAt >= 0, "the host never refused");
            Check(closed != null && closed.Contains(expected), "the guest did not show the refusal: " + (closed ?? "still waiting"));
            Check(closedAt - firstRefuseAt <= 1000, "the guest took " + (closedAt - firstRefuseAt) + " ms after the lost REFUSE");
            Check(wrong == (lockout ? 0 : 1), wrong + " wrong passwords counted for one attempt");

            // Many repeats of the same PROOF from the guest's address and port: answered within the refusal budget only.
            var socket = (Socket)typeof(UdpTransport).GetField("_socket", Any).GetValue(guest);
            int before = refuses;
            for (int i = 0; i < 40; i++) socket.SendTo(proof, new IPEndPoint(IPAddress.Loopback, port));
            for (int i = 0; i < 20; i++) { host.Poll(); System.Threading.Thread.Sleep(1); }
            int answered = refuses - before;
            Console.Write("[40 repeats: " + answered + " answered] ");
            Check(answered >= 1, "a repeated PROOF of a refused attempt got no answer");
            Check(answered <= (int)UdpTransport.ReplyBurstPerSource, answered + " answers to 40 repeats: over the refusal budget");
            Check(wrong == (lockout ? 0 : 1), "repeats were counted as wrong passwords (" + wrong + ")");
        }
        finally
        {
            UdpTransport.TestClock = null;
            UdpTransport.TestDropFilter = null;
            UdpTransport.TestWireTap = null;
            host.Dispose();
            guest.Dispose();
        }
    }

    public static void LostRefuseWrongPassword() { LostRefuse(false, "wrong session password"); }

    public static void LostRefuseLockout() { LostRefuse(true, "too many wrong passwords"); }

    /// <summary>
    /// The recent-refusals table: a repeat must match address, port, nonce and connection id; entries expire after
    /// KeepMs; and the table never holds more than Max, the newest kept.
    /// </summary>
    public static void RecentRefusalsBounded()
    {
        Type t = typeof(UdpTransport).Assembly.GetType("MirageNet.Net.RecentRefusals");
        Check(t != null, "no RecentRefusals table");
        object table = Activator.CreateInstance(t, true);
        MethodInfo add = t.GetMethod("Add", Any), find = t.GetMethod("Find", Any);
        PropertyInfo count = t.GetProperty("Count", Any);
        int max = (int)t.GetField("Max", Any).GetValue(null);
        long keep = (long)t.GetField("KeepMs", Any).GetValue(null);
        Func<int, IPEndPoint> ep = i => new IPEndPoint(new IPAddress(new byte[] { 10, 1, (byte)(i >> 8), (byte)i }), 40000 + i);
        Func<IPEndPoint, uint, uint, long, string> lookup = (e, n, c, now) => (string)find.Invoke(table, new object[] { e, n, c, now });

        add.Invoke(table, new object[] { ep(1), 11u, 21u, "wrong session password", 0L });
        Check(lookup(ep(1), 11u, 21u, 100) == "wrong session password", "the refusal is not found");
        Check(lookup(new IPEndPoint(ep(1).Address, ep(1).Port + 1), 11u, 21u, 100) == null, "found for another port");
        Check(lookup(ep(2), 11u, 21u, 100) == null, "found for another address");
        Check(lookup(ep(1), 12u, 21u, 100) == null, "found for another nonce");
        Check(lookup(ep(1), 11u, 22u, 100) == null, "found for another connection id");
        Check(lookup(ep(1), 11u, 21u, keep + 1) == null, "still found after " + keep + " ms");

        for (int i = 0; i < 5 * max; i++)
        {
            add.Invoke(table, new object[] { ep(i), (uint)i, (uint)(1000 + i), "r" + i, 200L + i });
            Check((int)count.GetValue(table, null) <= max, "more than " + max + " refusals held");
        }
        long at = 200 + 5 * max;
        Check(lookup(ep(5 * max - 1), (uint)(5 * max - 1), (uint)(1000 + 5 * max - 1), at) == "r" + (5 * max - 1), "the newest refusal is gone");
        Check(lookup(ep(4 * max), (uint)(4 * max), (uint)(1000 + 4 * max), at) == "r" + 4 * max, "the oldest kept refusal is gone");
        Check(lookup(ep(4 * max - 1), (uint)(4 * max - 1), (uint)(1000 + 4 * max - 1), at) == null, "more than " + max + " refusals answered");
        Console.Write("[held " + count.GetValue(table, null) + " of " + max + ", kept " + keep + " ms] ");
    }

    /// <summary>
    /// The most refusals that can fall within KeepMs, from the transport's own limits: every refusal ends one handshake,
    /// so it is one of the MaxPendingTotal handshakes already open when the window starts, or one started inside it
    /// (a burst of HandshakeBurst, then HandshakeRatePerSecond). The ring holds twice that, so no refusal still being
    /// answered is pushed out, even with rounding at the window's edges; and the worst case itself, spread over KeepMs,
    /// is all still answered at its end.
    /// </summary>
    public static void RecentRefusalsHoldWorstCase()
    {
        Type t = typeof(UdpTransport).Assembly.GetType("MirageNet.Net.RecentRefusals");
        Check(t != null, "no RecentRefusals table");
        int max = (int)t.GetField("Max", Any).GetValue(null);
        long keep = (long)t.GetField("KeepMs", Any).GetValue(null);
        int pending = (int)typeof(UdpTransport).GetField("MaxPendingTotal", Any).GetValue(null);
        double burst = (double)typeof(UdpTransport).GetField("HandshakeBurst", Any).GetValue(null);
        double rate = (double)typeof(UdpTransport).GetField("HandshakeRatePerSecond", Any).GetValue(null);
        int worst = pending + (int)Math.Floor(burst) + (int)Math.Floor(rate * keep / 1000.0);
        Console.Write("[worst case " + worst + " refusals in " + keep + " ms (" + pending + " open + " + burst + " + " + rate + "/s); ring " + max + "] ");
        Check(max >= 2 * worst, "the ring holds " + max + " refusals, less than twice the worst case of " + worst);

        object table = Activator.CreateInstance(t, true);
        MethodInfo add = t.GetMethod("Add", Any), find = t.GetMethod("Find", Any);
        Func<int, IPEndPoint> ep = i => new IPEndPoint(new IPAddress(new byte[] { 10, 2, (byte)(i >> 8), (byte)i }), 41000 + i);
        for (int i = 0; i < worst; i++)
            add.Invoke(table, new object[] { ep(i), (uint)i, (uint)(5000 + i), "w" + i, i * keep / (worst - 1) });
        for (int i = 0; i < worst; i++)
        {
            var got = (string)find.Invoke(table, new object[] { ep(i), (uint)i, (uint)(5000 + i), keep });
            Check(got == "w" + i, "refusal " + i + " of the worst case is no longer answered at " + keep + " ms");
        }
    }
}
