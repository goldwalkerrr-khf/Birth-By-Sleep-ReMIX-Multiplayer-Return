using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;
using MirageNet.Net;

/// <summary>
/// Regression tests for the third protocol review (docs/PROTOCOL-SECURITY.md, "Review findings and fixes", R3-1 to
/// R3-5). Like the earlier hardening tests they use raw sockets and reflection for anything new, so they build against
/// the code before the fixes too, and fail there. Everything timing-dependent runs on a scripted clock.
/// </summary>
internal static class Hardening3Tests
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private const int CookieType = 12, CookieLen = 32;
    private const int HelloCookieOffset = 8 + 4 + 16;
    private static int _nextPort = 49300 + NetTests.PortShift;
    private static int Port() { return _nextPort++; }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    // ------------------------------------------------------------------ helpers

    private static Socket From(string ip)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        s.Bind(new IPEndPoint(IPAddress.Parse(ip), 0));
        s.Blocking = false;
        return s;
    }

    private static byte[] Hello(uint nonce, byte[] cookie)
    {
        var b = new byte[UdpTransport.MinHelloLength];
        b[0] = (byte)'M'; b[1] = (byte)'N'; b[2] = 2; b[3] = 1;
        BitConverter.GetBytes(nonce).CopyTo(b, 8);
        if (cookie != null) Buffer.BlockCopy(cookie, 0, b, HelloCookieOffset, CookieLen);
        return b;
    }

    private static byte[] TryReceive(Socket s)
    {
        if (s.Available <= 0) return null;
        var buf = new byte[2048];
        EndPoint f = new IPEndPoint(IPAddress.Any, 0);
        int n = s.ReceiveFrom(buf, ref f);
        var r = new byte[n];
        Buffer.BlockCopy(buf, 0, r, 0, n);
        return r;
    }

    private static byte[] Slice(byte[] b, int off, int len)
    {
        var r = new byte[len];
        Buffer.BlockCopy(b, off, r, 0, len);
        return r;
    }

    private static string SourceDir()
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int up = 0; up < 4 && dir != null; up++, dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)))
        {
            if (Directory.Exists(Path.Combine(dir, "src")) && Directory.Exists(Path.Combine(dir, "tests"))) return Path.Combine(dir, "src");
        }
        throw new Exception("src/ not found above " + AppDomain.CurrentDomain.BaseDirectory);
    }

    // ------------------------------------------------------------------ R3-1: fair handshake service

    /// <summary>
    /// K real addresses send cookie-valid HELLOs as fast as the test steps (40 a second each, every one with a fresh
    /// nonce and its own cookie) and never prove. After 3 s a guest connects. With first-come service the attackers
    /// take every token (16 addresses at 0.5 a second each are the whole 8 a second) and the guest gives up; with fair
    /// turns the guest, an address not served before, goes ahead of every attacker address already served. With 64
    /// addresses about half have not been served yet when the guest arrives; they waited longer, so they go first, and
    /// the bound is the documented one: a full queue (64 at 8 a second) plus a second. Scripted clock, 25 ms steps;
    /// the attackers send before the guest in every step, so they are first in the host's queue.
    /// </summary>
    private static void FairHandshakes(int k, long boundMs)
    {
        long fakeNow = 0;
        UdpTransport.TestClock = () => fakeNow;
        int port = Port();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        var socks = new List<Socket>();
        long connectAt = -1, joinedAt = -1;
        string closed = null;
        int challenges = 0;
        guest.Connected += h => joinedAt = fakeNow;
        guest.Disconnected += (h, r) => closed = r;
        try
        {
            for (int i = 0; i < k; i++) socks.Add(From("127.0." + (12 + i / 200) + "." + (10 + i % 200)));
            uint nonce = 0xB000;
            for (int step = 0; step < 520 && joinedAt < 0 && closed == null; step++, fakeNow += 25)
            {
                foreach (Socket s in socks)
                {
                    byte[] r;
                    while ((r = TryReceive(s)) != null)
                    {
                        if (r[3] == CookieType) s.SendTo(Hello(BitConverter.ToUInt32(r, 8), Slice(r, 12, CookieLen)), ep);
                        else if (r[3] == 10) challenges++;
                    }
                    s.SendTo(Hello(nonce++, null), ep);
                }
                if (step == 120) { guest.Connect(ep); connectAt = fakeNow; }
                guest.Poll();
                host.Poll();
            }
            long took = joinedAt >= 0 ? joinedAt - connectAt : -1;
            Console.Write("[" + k + " addresses at 40 HELLOs/s each: attacker CHALLENGEs " + challenges + " in " + fakeNow / 1000.0 +
                          " s; guest " + (took >= 0 ? "joined after " + took + " ms" : "did not join: " + (closed ?? "pending")) + "] ");
            Check(took >= 0, "the guest did not join: " + (closed ?? "still waiting after " + (fakeNow - connectAt) + " ms"));
            Check(took <= boundMs, "the guest took " + took + " ms to join (bound " + boundMs + ")");
            Check(challenges <= UdpTransport.HandshakeBurst + UdpTransport.HandshakeRatePerSecond * (fakeNow / 1000.0) + 1,
                  challenges + " handshakes in " + fakeNow + " ms: over the global rate");
        }
        finally
        {
            UdpTransport.TestClock = null;
            host.Dispose();
            guest.Dispose();
            foreach (Socket s in socks) s.Close();
        }
    }

    public static void FairHandshakes16() { FairHandshakes(16, 1000); }

    public static void FairHandshakes32() { FairHandshakes(32, 1000); }

    public static void FairHandshakes64()
    {
        FairHandshakes(64, (long)(1000 * 64 / UdpTransport.HandshakeRatePerSecond) + 1000);
    }

    /// <summary>
    /// A guest whose host never answers keeps trying for 15 s (a full queue of 64 waiting addresses takes 8 s at 8
    /// handshakes a second), and then says the host is busy or not answering, not only that it didn't answer.
    /// </summary>
    public static void GuestTimeoutText()
    {
        long fakeNow = 0;
        UdpTransport.TestClock = () => fakeNow;
        Socket silent = From("127.0.0.1");
        var guest = new UdpTransport(0);
        string closed = null;
        long closedAt = -1;
        guest.Disconnected += (h, r) => { closed = r; closedAt = fakeNow; };
        try
        {
            guest.Connect((IPEndPoint)silent.LocalEndPoint);
            int hellos = 0;
            for (; fakeNow <= 20000 && closed == null; fakeNow += 50)
            {
                guest.Poll();
                while (TryReceive(silent) != null) hellos++;
            }
            Console.Write("[gave up after " + closedAt + " ms and " + hellos + " HELLOs: " + (closed ?? "never") + "] ");
            Check(closed != null, "the guest never gave up");
            Check(closedAt > 14000 && closedAt <= 15100, "the guest gave up after " + closedAt + " ms, not 15 s");
            Check(closed.Contains("busy or not answering"), "the reason does not say the host may be busy: " + closed);
        }
        finally
        {
            UdpTransport.TestClock = null;
            guest.Dispose();
            silent.Close();
        }
    }

    /// <summary>
    /// The fair-turn table stays bounded and orders turns as documented: never served first (longest waiting first),
    /// then served longest ago. Drives the internal HandshakeQueue through reflection.
    /// </summary>
    public static void HandshakeQueueBounded()
    {
        Type open = typeof(UdpTransport).Assembly.GetType("MirageNet.Net.HandshakeQueue`1");
        Check(open != null, "no HandshakeQueue");
        Type t = open.MakeGenericType(typeof(int));
        object q = Activator.CreateInstance(t, true);
        MethodInfo offer = t.GetMethod("Offer", Any), inTurn = t.GetMethod("InTurn", Any), served = t.GetMethod("Served", Any);
        PropertyInfo count = t.GetProperty("Count", Any), remembered = t.GetProperty("Remembered", Any);
        int maxWaiting = (int)t.GetField("MaxWaiting", Any).GetValue(null), maxRemembered = (int)t.GetField("MaxRemembered", Any).GetValue(null);
        Func<int, IPAddress> addr = i => new IPAddress(new byte[] { 10, (byte)(i >> 16), (byte)(i >> 8), (byte)i });
        Func<List<KeyValuePair<IPAddress, int>>> order = () => (List<KeyValuePair<IPAddress, int>>)inTurn.Invoke(q, null);

        // Served long ago (1), served recently (2), never served (4 waiting since 305, 3 since 320): the never-served
        // ones go first, the one waiting longest first, then the oldest turn.
        offer.Invoke(q, new object[] { addr(1), 1, 0L });
        offer.Invoke(q, new object[] { addr(2), 2, 0L });
        served.Invoke(q, new object[] { addr(1), 100L });
        served.Invoke(q, new object[] { addr(2), 200L });
        offer.Invoke(q, new object[] { addr(2), 2, 300L });
        offer.Invoke(q, new object[] { addr(4), 4, 305L });
        offer.Invoke(q, new object[] { addr(1), 1, 310L });
        offer.Invoke(q, new object[] { addr(3), 3, 320L });
        offer.Invoke(q, new object[] { addr(4), 4, 330L }); // a resend keeps the place
        List<KeyValuePair<IPAddress, int>> o = order();
        string got = string.Join(",", o.ConvertAll(e => e.Value.ToString()).ToArray());
        Check(got == "4,3,1,2", "turn order " + got + ", expected 4,3,1,2");

        // A flood of new addresses: the waiting table and the memory stay bounded.
        for (int i = 10; i < 5000; i++)
        {
            long now = 400 + i;
            offer.Invoke(q, new object[] { addr(i), i, now });
            if (i % 2 == 0)
            {
                List<KeyValuePair<IPAddress, int>> w = order();
                if (w.Count > 0) served.Invoke(q, new object[] { w[0].Key, now });
            }
            Check((int)count.GetValue(q, null) <= maxWaiting, "more than " + maxWaiting + " addresses waiting");
            Check((int)remembered.GetValue(q, null) <= maxRemembered, "more than " + maxRemembered + " addresses remembered");
        }
        Console.Write("[waiting " + count.GetValue(q, null) + " of " + maxWaiting + ", remembered " + remembered.GetValue(q, null) + " of " + maxRemembered + "] ");
    }

    // ------------------------------------------------------------------ R3-3: a scan survives a slow spoofer

    private static UdpTransport DiscoveryHost(int port)
    {
        var t = new UdpTransport(port) { AcceptIncoming = true };
        t.UnconnectedReceived += (from, data, off, len) =>
        {
            uint n;
            if (!LanDiscovery.TryReadQuery(data, off, len, out n)) return;
            byte[] reply = LanDiscovery.Reply(n, "Session", "Host", 1, 4, "Lobby", t.LocalPort, "build");
            t.SendUnconnected(from, reply, 0, reply.Length);
        };
        return t;
    }

    private static byte[] Unconnected(byte[] payload)
    {
        var d = new byte[8 + payload.Length];
        d[0] = (byte)'M'; d[1] = (byte)'N'; d[2] = 1; d[3] = 8;
        Buffer.BlockCopy(payload, 0, d, 8, payload.Length);
        return d;
    }

    private static void PollFor(UdpTransport t, Socket s, int expect)
    {
        for (int i = 0; i < 50 && s.Available < expect; i++) { t.Poll(); System.Threading.Thread.Sleep(1); }
        t.Poll();
    }

    /// <summary>
    /// Someone spoofing queries from a player's address (here: a second socket on the same address, which is all the
    /// per-source budget sees) first sends one scan's worth (4 queries), then 2 a second. The player then scans twice
    /// in a row, 4 queries each, as the mod does (2 per broadcast target, two targets). Every query of both scans must
    /// be answered. Scripted clock. Before the fix the per-source burst was 4 at 2 a second, which the spoofer held
    /// empty.
    /// </summary>
    public static void ScanSurvivesSpoofer()
    {
        long fakeNow = 0;
        UdpTransport.TestClock = () => fakeNow;
        int port = Port();
        UdpTransport t = DiscoveryHost(port);
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        Socket spoofer = From("127.0.8.60"), player = From("127.0.8.60");
        try
        {
            uint qn = 5000;
            for (int i = 0; i < 4; i++) spoofer.SendTo(Unconnected(LanDiscovery.Query(qn++)), ep);
            PollFor(t, spoofer, 1);
            var scans = new List<string>();
            bool ok = true;
            for (fakeNow = 500; fakeNow <= 13000; fakeNow += 250)
            {
                if (fakeNow % 500 == 0)
                {
                    spoofer.SendTo(Unconnected(LanDiscovery.Query(qn++)), ep);
                    PollFor(t, spoofer, 1);
                }
                if (fakeNow == 10250 || fakeNow == 11750)
                {
                    for (int i = 0; i < 4; i++) player.SendTo(Unconnected(LanDiscovery.Query(qn++)), ep);
                    PollFor(t, player, 4);
                    int answered = 0;
                    while (TryReceive(player) != null) answered++;
                    scans.Add(answered + " of 4");
                    if (answered != 4) ok = false;
                }
                while (TryReceive(spoofer) != null) { }
            }
            Console.Write("[two scans under a 2/s spoofer: " + string.Join(", ", scans.ToArray()) + " answered] ");
            Check(scans.Count == 2 && ok, "a scan lost answers to the spoofer: " + string.Join(", ", scans.ToArray()));
        }
        finally
        {
            UdpTransport.TestClock = null;
            t.Dispose();
            spoofer.Close();
            player.Close();
        }
    }

    // ------------------------------------------------------------------ R3-4: keys wiped when a channel closes

    private static object ChannelOf(UdpTransport t, int handle)
    {
        var map = (IDictionary)typeof(UdpTransport).GetField("_byHandle", Any).GetValue(t);
        object conn = map[handle];
        Check(conn != null, "no connection " + handle);
        return conn.GetType().GetField("Channel", Any).GetValue(conn);
    }

    private static List<byte[]> KeyArrays(SecureChannel ch)
    {
        var r = new List<byte[]>();
        foreach (string name in new[] { "_send", "_recv", "_recvPrevious", "_recvNext" })
        {
            object e = typeof(SecureChannel).GetField(name, Any).GetValue(ch);
            if (e == null) continue;
            r.Add((byte[])e.GetType().GetField("Key", Any).GetValue(e));
            r.Add((byte[])e.GetType().GetField("Iv", Any).GetValue(e));
        }
        return r;
    }

    /// <summary>
    /// When a connection ends (disconnect on one side, Dispose on the other) its SecureChannel's key and IV arrays are
    /// zeroed and the channel drops its epochs; a Seal after that throws instead of using the zeroed key, and an Open
    /// returns null.
    /// </summary>
    public static void ChannelWipedOnClose()
    {
        int port = Port();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        int hostHandle = -1, guestHandle = -1;
        host.Connected += h => hostHandle = h;
        try
        {
            guest.Connected += h => guestHandle = h;
            guest.Connect(new IPEndPoint(IPAddress.Loopback, port));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while ((hostHandle < 0 || guestHandle < 0) && sw.ElapsedMilliseconds < 5000)
            {
                host.Poll(); guest.Poll(); System.Threading.Thread.Sleep(1);
            }
            Check(hostHandle > 0 && guestHandle > 0, "no connection");
            var hostCh = (SecureChannel)ChannelOf(host, hostHandle);
            var guestCh = (SecureChannel)ChannelOf(guest, guestHandle);
            List<byte[]> hostKeys = KeyArrays(hostCh), guestKeys = KeyArrays(guestCh);
            Check(hostKeys.Count >= 4 && guestKeys.Count >= 4, "no key arrays found");
            Check(!hostKeys[0].TrueForAllBytes(0), "the host's key is zero before the close");

            host.Disconnect(hostHandle, "done");
            guest.Dispose();
            foreach (KeyValuePair<string, KeyValuePair<SecureChannel, List<byte[]>>> side in new[]
            {
                new KeyValuePair<string, KeyValuePair<SecureChannel, List<byte[]>>>("host", new KeyValuePair<SecureChannel, List<byte[]>>(hostCh, hostKeys)),
                new KeyValuePair<string, KeyValuePair<SecureChannel, List<byte[]>>>("guest", new KeyValuePair<SecureChannel, List<byte[]>>(guestCh, guestKeys)),
            })
            {
                SecureChannel ch = side.Value.Key;
                int i = 0;
                foreach (byte[] k in side.Value.Value) Check(k.TrueForAllBytes(0), side.Key + ": key array " + i++ + " not zeroed after the close");
                Check(KeyArrays(ch).Count == 0, side.Key + ": the channel still holds its epochs");
                bool threw = false;
                try { ch.Seal(new byte[] { (byte)'M', (byte)'N', 2, 3, 1, 0, 0, 0 }, new byte[1], 0, 1); }
                catch (ObjectDisposedException) { threw = true; }
                Check(threw, side.Key + ": Seal after the close did not throw");
                Check(ch.Open(new byte[64], 64) == null, side.Key + ": Open after the close returned something");
            }
        }
        finally
        {
            host.Dispose();
            guest.Dispose();
        }
    }

    private static bool TrueForAllBytes(this byte[] b, byte v)
    {
        foreach (byte x in b) if (x != v) return false;
        return true;
    }

    // ------------------------------------------------------------------ R3-5: only the 256-bit SRP classes are built

    /// <summary>
    /// The SRP private values are 256 bits only because UdpCrypto.SrpServer and SrpClient override how they are
    /// chosen. Nothing in the sources may construct BouncyCastle's Srp6Server or Srp6Client directly, or derive another
    /// class from them, and the two classes must declare the override. Source scan plus reflection.
    /// </summary>
    public static void OnlyShortExponentSrp()
    {
        string src = SourceDir();
        var direct = new Regex(@"new\s+(?:[A-Za-z_][A-Za-z0-9_]*\.)*Srp6(?:Server|Client)\s*\(");
        var derived = new Regex(@"class\s+([A-Za-z_][A-Za-z0-9_]*)\s*:\s*(?:[A-Za-z_][A-Za-z0-9_]*\.)*Srp6(?:Server|Client)\b");
        var ours = new Regex(@"new\s+(?:UdpCrypto\.)?Srp(?:Server|Client)\s*\(");
        var found = new List<string>();
        var classes = new List<string>();
        int ourNews = 0;
        foreach (string f in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            string[] lines = File.ReadAllLines(f);
            for (int i = 0; i < lines.Length; i++)
            {
                string where = f.Substring(src.Length + 1) + ":" + (i + 1) + ": " + lines[i].Trim();
                if (direct.IsMatch(lines[i])) found.Add(where);
                Match m = derived.Match(lines[i]);
                if (m.Success) classes.Add(m.Groups[1].Value);
                ourNews += ours.Matches(lines[i]).Count;
            }
        }
        classes.Sort();
        Console.Write("[subclasses: " + string.Join(", ", classes.ToArray()) + "; constructions of them: " + ourNews + "] ");
        Check(found.Count == 0, "BouncyCastle's SRP classes constructed directly:\n      " + string.Join("\n      ", found.ToArray()));
        Check(classes.Count == 2 && classes[0] == "SrpClient" && classes[1] == "SrpServer",
              "unexpected SRP subclasses: " + string.Join(", ", classes.ToArray()));
        Check(ourNews >= 2, "the host and the guest don't both construct the 256-bit classes (" + ourNews + " found)");
        foreach (string name in new[] { "SrpServer", "SrpClient" })
        {
            Type t = typeof(UdpCrypto).GetNestedType(name, Any);
            Check(t != null, "no UdpCrypto." + name);
            MethodInfo m = t.GetMethod("SelectPrivateValue", Any);
            Check(m != null && m.DeclaringType == t, "UdpCrypto." + name + " does not override SelectPrivateValue");
        }
    }
}
