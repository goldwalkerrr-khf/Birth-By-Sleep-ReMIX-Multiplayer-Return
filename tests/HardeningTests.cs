using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using MirageNet.Net;

/// <summary>
/// Regression tests for the findings of the protocol review (docs/PROTOCOL-SECURITY.md, "Review findings and fixes").
/// Each test runs the attack and passes only if it no longer works. They use raw sockets and reflection only, so they
/// build against the code before the fixes too, and fail there.
/// </summary>
internal static class HardeningTests
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static int _nextPort = 48960 + NetTests.PortShift;
    private static int Port() { return _nextPort++; }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    // ------------------------------------------------------------------ helpers

    private const int CookieType = 12, ChallengeType = 10, RefuseType = 9, CookieLen = 32;
    private const int HelloCookieOffset = 8 + 4 + 16; // header, nonce, crand

    /// <summary>A version-2 HELLO as a guest sends it: padded to MinHelloLength, with the cookie when it has one.</summary>
    private static byte[] Hello(uint nonce, byte[] cookie)
    {
        var b = new byte[UdpTransport.MinHelloLength];
        b[0] = (byte)'M'; b[1] = (byte)'N'; b[2] = 2; b[3] = 1;
        BitConverter.GetBytes(nonce).CopyTo(b, 8);
        if (cookie != null) Buffer.BlockCopy(cookie, 0, b, HelloCookieOffset, CookieLen);
        return b;
    }

    private static Socket From(string ip)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        s.Bind(new IPEndPoint(IPAddress.Parse(ip), 0));
        s.Blocking = false;
        return s;
    }

    /// <summary>Pumps until s has a datagram, then returns it (null after timeoutMs).</summary>
    private static byte[] Receive(Socket s, int timeoutMs, params Action[] pumps)
    {
        var sw = Stopwatch.StartNew();
        var buf = new byte[2048];
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            foreach (Action p in pumps) p();
            if (s.Available > 0)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int n = s.ReceiveFrom(buf, ref from);
                var r = new byte[n];
                Buffer.BlockCopy(buf, 0, r, 0, n);
                return r;
            }
            System.Threading.Thread.Sleep(1);
        }
        return null;
    }

    private static byte[] CookieOf(byte[] reply)
    {
        if (reply == null || reply.Length < 12 + CookieLen || reply[3] != CookieType) return null;
        var c = new byte[CookieLen];
        Buffer.BlockCopy(reply, 12, c, 0, CookieLen);
        return c;
    }

    /// <summary>
    /// What a guest at s's own address gets for a HELLO with this nonce: it answers a COOKIE by repeating the HELLO
    /// with the cookie, every 250 ms until the host answers, as a guest does (the host may be over a rate budget for a
    /// while; a build without cookies answers the first HELLO directly). Returns the CHALLENGE or REFUSE.
    /// </summary>
    private static byte[] Handshake(Socket s, IPEndPoint host, uint nonce, Action pump)
    {
        s.SendTo(Hello(nonce, null), host);
        byte[] reply = ReceiveFor(s, nonce, pump, 2000);
        byte[] cookie = CookieOf(reply);
        if (cookie == null) return reply;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 5000)
        {
            s.SendTo(Hello(nonce, cookie), host);
            reply = ReceiveFor(s, nonce, pump, 250);
            if (reply != null) return reply;
        }
        return null;
    }

    /// <summary>The next answer for this nonce; answers to earlier HELLOs still queued on s are skipped.</summary>
    private static byte[] ReceiveFor(Socket s, uint nonce, Action pump, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            byte[] r = Receive(s, timeoutMs - (int)sw.ElapsedMilliseconds, pump);
            if (r == null) return null;
            if (r.Length >= 12 && BitConverter.ToUInt32(r, 8) == nonce) return r;
        }
        return null;
    }

    private static string RefuseReason(byte[] reply)
    {
        if (reply == null || reply.Length < 14 || reply[3] != RefuseType) return null;
        int n = reply[12] | reply[13] << 8;
        return Encoding.UTF8.GetString(reply, 14, Math.Min(n, reply.Length - 14));
    }

    /// <summary>A PROOF with a valid-looking A (2) and a wrong M1, for a password host.</summary>
    private static byte[] WrongProof(uint nonce, uint connId)
    {
        var p = new byte[16 + UdpCrypto.SrpPublicLen + UdpCrypto.ProofLen];
        p[0] = (byte)'M'; p[1] = (byte)'N'; p[2] = 2; p[3] = 11;
        BitConverter.GetBytes(nonce).CopyTo(p, 8);
        BitConverter.GetBytes(connId).CopyTo(p, 12);
        p[16 + UdpCrypto.SrpPublicLen - 1] = 2;
        return p;
    }

    private static int Connections(UdpTransport t)
    {
        return ((ICollection)typeof(UdpTransport).GetField("_byHandle", Any).GetValue(t)).Count;
    }

    private static int LockoutEntries(Session s)
    {
        return ((ICollection)typeof(Session).GetField("_attempts", Any).GetValue(s)).Count;
    }

    private static Session Host(int port, string password, int maxPlayers)
    {
        var t = new UdpTransport(port) { AcceptIncoming = true };
        return Session.CreateHost(t, new LocalPlayerInfo { Name = "Host", Character = 2, Password = password }, "T", maxPlayers);
    }

    private static Session Guest(int port, string password, Action<string> closed)
    {
        var t = new UdpTransport(0);
        Session s = Session.CreateGuest(t, new LocalPlayerInfo { Name = "Guest", Character = 3, Password = password }, -1);
        s.Closed += r => closed(r);
        s.SetHostConnection(t.Connect(new IPEndPoint(IPAddress.Loopback, port)));
        return s;
    }

    private static string JoinResult(Session host, Session guest, Func<string> reason, int timeoutMs, Action extra)
    {
        var sw = Stopwatch.StartNew();
        while (reason() == null && guest.State != SessionState.Joined && sw.ElapsedMilliseconds < timeoutMs)
        {
            if (extra != null) extra();
            host.Poll();
            guest.Poll();
            System.Threading.Thread.Sleep(1);
        }
        return guest.State == SessionState.Joined ? "joined" : (reason() ?? guest.State.ToString());
    }

    // ------------------------------------------------------------------ finding 1: lockout table

    /// <summary>
    /// Admission checks (one per HELLO) and HELLOs from 2000 addresses create no lockout entries; only wrong password
    /// proofs do. Before the fix every HELLO from a new address added an entry and swept the whole table.
    /// </summary>
    public static void LockoutTableNotGrownByHellos()
    {
        int port = Port();
        Session host = Host(port, "", 3);
        var t = (UdpTransport)host.Transport;
        try
        {
            Func<IPAddress, string> admission = t.AdmissionCheck;
            for (int i = 0; i < 20000; i++)
            {
                admission(new IPAddress(new byte[] { 10, (byte)(i >> 16), (byte)(i >> 8), (byte)i }));
                if (i % 2500 == 2499) Check(LockoutEntries(host) == 0, LockoutEntries(host) + " lockout entries after " + (i + 1) + " admission checks");
            }
            var ep = new IPEndPoint(IPAddress.Loopback, port);
            byte[] hello = Hello(7, null);
            for (int i = 0; i < 2000; i++)
            {
                using (Socket s = From("127.3." + (i >> 8) + "." + (i & 255))) s.SendTo(hello, ep);
                if (i % 250 == 249) host.Poll();
            }
            for (int i = 0; i < 20; i++) host.Poll();
            Check(LockoutEntries(host) == 0, LockoutEntries(host) + " lockout entries after 2000 spoofed HELLOs");
        }
        finally
        {
            host.Leave("done");
        }
    }

    /// <summary>
    /// 20000 wrong passwords from 20000 addresses: the table stays at its bound, and the work it does (entries scanned
    /// or evicted, counted by the session) grows linearly, not with the square of the table.
    /// </summary>
    public static void LockoutTableBounded()
    {
        Session host = Host(Port(), "secret", 3);
        try
        {
            MethodInfo count = typeof(Session).GetMethod("CountWrongPassword", Any, null, new[] { typeof(IPAddress) }, null);
            Check(count != null, "no CountWrongPassword(IPAddress)");
            FieldInfo work = typeof(Session).GetField("LockoutWork", Any);
            for (int i = 0; i < 20000; i++)
            {
                count.Invoke(host, new object[] { new IPAddress(new byte[] { 10, 9, (byte)(i >> 8), (byte)i }) });
                if (i % 2500 == 2499)
                {
                    Check(LockoutEntries(host) <= 4096, LockoutEntries(host) + " lockout entries after " + (i + 1) + " wrong passwords (bound 4096)");
                    Check(work != null, "the session does not count its lockout-table work");
                    long w = Convert.ToInt64(work.GetValue(host));
                    Check(w <= 4L * (i + 1), w + " table operations for " + (i + 1) + " wrong passwords");
                }
            }
            // The address that just failed is still counted, so the lockout keeps working at the bound.
            var last = new IPAddress(new byte[] { 10, 9, 1, 1 });
            for (int i = 0; i < 5; i++) count.Invoke(host, new object[] { last });
            Check(((UdpTransport)host.Transport).AdmissionCheck(last) != null, "a full table forgot the lockout");
        }
        finally
        {
            host.Leave("done");
        }
    }

    // ------------------------------------------------------------------ finding 2: predictable ids

    /// <summary>No System.Random behind connection ids, nonces or handshakes; only the test loss filter may keep one.</summary>
    public static void NoSystemRandomInHandshake()
    {
        var types = new List<Type> { typeof(UdpTransport), typeof(HostHandshake), typeof(GuestHandshake), typeof(SecureChannel), typeof(Session) };
        types.AddRange(typeof(UdpTransport).GetNestedTypes(Any));
        foreach (Type ty in types)
        {
            foreach (FieldInfo f in ty.GetFields(Any))
            {
                if (f.FieldType != typeof(Random)) continue;
                Check(ty == typeof(UdpTransport) && f.Name == "_dropRandom", ty.Name + "." + f.Name + " is a System.Random");
            }
        }
    }

    /// <summary>
    /// The off-path lockout: on .NET Framework, new Random() is seeded from Environment.TickCount. The attacker learns
    /// one connection id from its own join, searches the seed, predicts the id of a HELLO it spoofs from the victim's
    /// address, and sends five wrong PROOFs for it without seeing any reply. The victim must still join.
    /// </summary>
    public static void OffPathLockout()
    {
        int port = Port();
        Session host = Host(port, "secret", 3);
        var transport = (UdpTransport)host.Transport;
        // Emulate .NET Framework's seeding wherever a System.Random still drives the ids.
        FieldInfo rf = typeof(UdpTransport).GetField("_random", Any);
        if (rf != null && rf.FieldType == typeof(Random)) rf.SetValue(transport, new Random(Environment.TickCount));
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        Socket me = From("127.0.0.2"), spoof = From("127.0.0.1");
        try
        {
            byte[] challenge = Handshake(me, ep, 1, host.Poll);
            Check(challenge != null && challenge[3] == ChallengeType, "the attacker's own join got no CHALLENGE");
            uint seen = BitConverter.ToUInt32(challenge, 12);
            int now = Environment.TickCount, found = int.MinValue;
            var four = new byte[4];
            for (int s = now; s >= now - 20000; s--) // the transport was made moments ago
            {
                new Random(s).NextBytes(four);
                if (BitConverter.ToUInt32(four, 0) == seen) { found = s; break; }
            }
            Random predictor = found != int.MinValue ? new Random(found) : new Random();
            if (found != int.MinValue) predictor.NextBytes(four);
            for (uint k = 0; k < 5; k++)
            {
                uint nonce = 0xABC00 + k;
                spoof.SendTo(Hello(nonce, null), ep); // spoofed: the attacker never reads what goes to this address
                host.Poll();
                predictor.NextBytes(four);
                spoof.SendTo(WrongProof(nonce, BitConverter.ToUInt32(four, 0)), ep);
                host.Poll();
            }
            string reason = null;
            Session g = Guest(port, "secret", r => reason = r);
            string result = JoinResult(host, g, () => reason, 5000, null);
            Check(result == "joined", "the victim was kept out: " + result + (found != int.MinValue ? " (seed found)" : ""));
            g.Leave("done");
        }
        finally
        {
            host.Leave("done");
            me.Close();
            spoof.Close();
        }
    }

    // ------------------------------------------------------------------ finding 3: stateless cookie

    /// <summary>A HELLO without a cookie gets a COOKIE no larger than itself, and the host keeps nothing.</summary>
    public static void CookieReplySmallAndStateless()
    {
        int port = Port();
        Session host = Host(port, "secret", 3);
        var t = (UdpTransport)host.Transport;
        Socket s = From("127.0.0.1");
        try
        {
            byte[] hello = Hello(42, null);
            s.SendTo(hello, new IPEndPoint(IPAddress.Loopback, port));
            byte[] reply = Receive(s, 2000, host.Poll);
            Check(reply != null, "no reply");
            Check(reply.Length <= hello.Length, "the reply (" + reply.Length + " bytes) is larger than the HELLO (" + hello.Length + ")");
            Check(reply[3] == CookieType, "the reply to a HELLO without a cookie is type " + reply[3] + ", not a COOKIE");
            Check(Connections(t) == 0, "the host keeps state for a HELLO without a cookie");
        }
        finally
        {
            host.Leave("done");
            s.Close();
        }
    }

    /// <summary>A cookie only works from the address and port it was made for, for the same nonce, and only for a while.</summary>
    public static void CookieBinding()
    {
        int port = Port();
        long fakeNow = 0;
        UdpTransport.TestClock = () => fakeNow;
        Session host = Host(port, "secret", 3);
        var t = (UdpTransport)host.Transport;
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        Socket a = From("127.0.0.1"), b = From("127.0.0.1"), c = From("127.0.0.2");
        try
        {
            a.SendTo(Hello(5, null), ep);
            byte[] cookie = CookieOf(Receive(a, 2000, host.Poll));
            Check(cookie != null, "no COOKIE");
            // Another port, another address, another nonce: a new COOKIE, nothing kept.
            b.SendTo(Hello(5, cookie), ep);
            Check(Receive(b, 2000, host.Poll)[3] == CookieType && Connections(t) == 0, "a cookie worked from another port");
            c.SendTo(Hello(5, cookie), ep);
            Check(Receive(c, 2000, host.Poll)[3] == CookieType && Connections(t) == 0, "a cookie worked from another address");
            a.SendTo(Hello(6, cookie), ep);
            Check(Receive(a, 2000, host.Poll)[3] == CookieType && Connections(t) == 0, "a cookie worked for another nonce");
            // Expired: past the lifetime the host asks again.
            FieldInfo life = typeof(UdpTransport).GetField("CookieLifetimeMs", Any);
            fakeNow += (life != null ? Convert.ToInt64(life.GetValue(null)) : 60000) + 1;
            a.SendTo(Hello(5, cookie), ep);
            Check(Receive(a, 2000, host.Poll)[3] == CookieType && Connections(t) == 0, "an expired cookie worked");
            // A fresh one works.
            a.SendTo(Hello(5, null), ep);
            byte[] fresh = CookieOf(Receive(a, 2000, host.Poll));
            a.SendTo(Hello(5, fresh), ep);
            byte[] challenge = Receive(a, 2000, host.Poll);
            Check(challenge != null && challenge[3] == ChallengeType && Connections(t) == 1, "a fresh cookie did not start the handshake");
        }
        finally
        {
            UdpTransport.TestClock = null;
            host.Leave("done");
            a.Close(); b.Close(); c.Close();
        }
    }

    /// <summary>Spoofed HELLOs from two other addresses must not fill the cap: the victim joins.</summary>
    public static void SpoofedHellosDontFillCap()
    {
        int port = Port();
        Session host = Host(port, "secret", 3); // cap 3 - 1 + 4 = 6
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        Socket a = From("127.0.0.2"), b = From("127.0.0.3");
        try
        {
            for (uint i = 0; i < 4; i++) { a.SendTo(Hello(100 + i, null), ep); b.SendTo(Hello(200 + i, null), ep); }
            host.Poll();
            // Unfinished handshakes from real addresses don't count toward the cap either.
            int open = 0;
            for (uint i = 0; i < 4; i++)
            {
                byte[] r1 = Handshake(a, ep, 300 + i, host.Poll), r2 = Handshake(b, ep, 400 + i, host.Poll);
                if (r1 != null && r1[3] == ChallengeType) open++;
                if (r2 != null && r2[3] == ChallengeType) open++;
            }
            Check(open == 8, "the attacker opened " + open + " handshakes, not 8");
            string reason = null;
            Session g = Guest(port, "secret", r => reason = r);
            string result = JoinResult(host, g, () => reason, 5000, null);
            Check(result == "joined", "victim: " + result);
            g.Leave("done");
        }
        finally
        {
            host.Leave("done");
            a.Close(); b.Close();
        }
    }

    /// <summary>Spoofed HELLOs from the victim's own address, sent all the time, must not keep it from joining.</summary>
    public static void SpoofedHellosDontBlockVictim()
    {
        int port = Port();
        Session host = Host(port, "secret", 3);
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        Socket spoof = From("127.0.0.1");
        uint n = 0x1000;
        try
        {
            for (int i = 0; i < 4; i++) spoof.SendTo(Hello(n++, null), ep);
            host.Poll();
            string reason = null;
            Session g = Guest(port, "secret", r => reason = r);
            string result = JoinResult(host, g, () => reason, 6000, () =>
            {
                spoof.SendTo(Hello(n++, null), ep);
                spoof.SendTo(Hello(n++, null), ep);
            });
            Check(result == "joined", "victim: " + result);
            g.Leave("done");
        }
        finally
        {
            host.Leave("done");
            spoof.Close();
        }
    }

    /// <summary>
    /// 32 spoofed HELLOs a second from fresh addresses against a password host with a guest in the session: no
    /// handshake (and so no 2048-bit exponentiation) is started for them, and the session stays up.
    /// </summary>
    public static void SpoofedHellosDontStallHost()
    {
        int port = Port();
        Session host = Host(port, "secret", 3);
        var ht = (UdpTransport)host.Transport;
        string reason = null;
        Session g = Guest(port, "secret", r => reason = r);
        try
        {
            Check(JoinResult(host, g, () => reason, 5000, null) == "joined", "setup");
            var ep = new IPEndPoint(IPAddress.Loopback, port);
            int addr = 0, maxPending = 0;
            byte[] hello = Hello(9, null);
            for (int second = 0; second < 3; second++)
            {
                for (int i = 0; i < 32; i++, addr++)
                {
                    using (Socket s = From("127.6." + (addr >> 8) + "." + (addr & 255))) s.SendTo(hello, ep);
                }
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 300)
                {
                    host.Poll();
                    g.Poll();
                    maxPending = Math.Max(maxPending, Connections(ht) - 1);
                    System.Threading.Thread.Sleep(1);
                }
            }
            Check(maxPending == 0, maxPending + " handshakes started for spoofed HELLOs");
            Check(g.State == SessionState.Joined, "the guest dropped: " + reason);
        }
        finally
        {
            host.Leave("done");
        }
    }

    // ------------------------------------------------------------------ finding 4: amplification

    private static int CountReplies(List<Socket> sockets)
    {
        int got = 0;
        var buf = new byte[2048];
        foreach (Socket s in sockets)
        {
            while (s.Available > 0)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                s.ReceiveFrom(buf, ref from);
                got++;
            }
        }
        return got;
    }

    /// <summary>
    /// Sends datagram from 1000 addresses in batches of 250 (so few sockets are open at once), polling the transport
    /// after each batch, and returns how many replies came back in all.
    /// </summary>
    private static int Spray(byte[] datagram, UdpTransport t, string prefix)
    {
        var to = new IPEndPoint(IPAddress.Loopback, t.LocalPort);
        int got = 0;
        for (int batch = 0; batch < 4; batch++)
        {
            var sockets = new List<Socket>();
            try
            {
                for (int i = 0; i < 250; i++)
                {
                    Socket s = From(prefix + batch + "." + i);
                    sockets.Add(s);
                    s.SendTo(datagram, to);
                }
                for (int i = 0; i < 10; i++) { t.Poll(); System.Threading.Thread.Sleep(1); }
                got += CountReplies(sockets);
            }
            finally
            {
                foreach (Socket s in sockets) s.Close();
            }
        }
        return got;
    }

    private static byte[] OldConnect()
    {
        var req = new byte[12];
        req[0] = (byte)'M'; req[1] = (byte)'N'; req[2] = 1; req[3] = 1;
        req[8] = 0x2A; // an old build's CONNECT: connection id 0, a nonzero nonce
        return req;
    }

    /// <summary>1000 old-build CONNECTs from 1000 addresses get at most the reply budget (burst 40, then 20 a second).</summary>
    public static void OldBuildRefusalsBudgeted()
    {
        int port = Port();
        var t = new UdpTransport(port) { AcceptIncoming = true };
        var sw = Stopwatch.StartNew();
        try
        {
            int got = Spray(OldConnect(), t, "127.4.");
            long seconds = sw.ElapsedMilliseconds / 1000 + 1;
            Check(got <= 40 + 20 * seconds, got + " refusals for 1000 CONNECTs in about " + seconds + " s");
            Check(got > 0, "no refusal at all");
        }
        finally
        {
            t.Dispose();
        }
    }

    /// <summary>A transport that is not hosting answers no old-build CONNECT.</summary>
    public static void OldBuildRefusalOnlyWhileHosting()
    {
        int port = Port();
        var t = new UdpTransport(port) { AcceptIncoming = false };
        Socket s = From("127.0.0.1");
        try
        {
            s.SendTo(OldConnect(), new IPEndPoint(IPAddress.Loopback, port));
            Check(Receive(s, 300, t.Poll) == null, "a transport that is not hosting answered an old-build CONNECT");
        }
        finally
        {
            t.Dispose();
            s.Close();
        }
    }

    /// <summary>1000 LAN discovery queries from 1000 addresses reach the reply handler at most budget-many times.</summary>
    public static void DiscoveryRepliesBudgeted()
    {
        int port = Port();
        var t = new UdpTransport(port) { AcceptIncoming = true };
        t.UnconnectedReceived += (from, data, off, len) =>
        {
            byte[] reply = Encoding.ASCII.GetBytes("a much longer discovery reply with the session name, the host and the build id");
            t.SendUnconnected(from, reply, 0, reply.Length);
        };
        var query = new byte[12];
        query[0] = (byte)'M'; query[1] = (byte)'N'; query[2] = 1; query[3] = 8;
        var sw = Stopwatch.StartNew();
        try
        {
            int got = Spray(query, t, "127.5.");
            long seconds = sw.ElapsedMilliseconds / 1000 + 1;
            Check(got <= 40 + 20 * seconds, got + " discovery replies for 1000 queries in about " + seconds + " s");
            Check(got > 0, "no reply at all");
        }
        finally
        {
            t.Dispose();
        }
    }

    // ------------------------------------------------------------------ finding 5: BouncyCastle check

    /// <summary>When the BouncyCastle check failed at start, LAN and direct-IP hosting and joining are refused.</summary>
    public static void BouncyCastleMismatchRefusesUdp()
    {
        FieldInfo cached = typeof(MirageNet.Core.Dependencies).GetField("_checked", Any);
        FieldInfo udpHost = typeof(NetService).GetField("_udpHost", Any);
        FieldInfo session = typeof(NetService).GetField("_session", Any);
        int savedPort = NetService.LanPort;
        string line;
        while (NetService.TryDequeueUiLine(out line)) { }
        cached.SetValue(null, "BouncyCastle.Cryptography.dll is not the file this MirageNet build was made with (SHA-256 differs)");
        try
        {
            NetService.LanPort = Port();
            NetService.HostLan("Test");
            Check(udpHost.GetValue(null) == null && session.GetValue(null) == null, "hosting on LAN started without BouncyCastle");
            NetService.JoinUdp("127.0.0.1", NetService.LanPort);
            Check(session.GetValue(null) == null, "a direct-IP join started without BouncyCastle");
            var lines = new List<string>();
            while (NetService.TryDequeueUiLine(out line)) lines.Add(line);
            string all = string.Join("\n", lines.ToArray());
            Check(all.Contains("BouncyCastle") && all.Contains("Steam"), "no clear message: " + all);
        }
        finally
        {
            NetService.LeaveSession("test done");
            cached.SetValue(null, null);
            NetService.LanPort = savedPort;
        }
    }

    // ------------------------------------------------------------------ info items

    /// <summary>
    /// The lockout allows exactly 5 wrong passwords per window, also when an attacker keeps handshakes open: PROOFs that
    /// arrive after the lock starts are refused without being checked.
    /// </summary>
    public static void LockoutExactlyFive()
    {
        int port = Port();
        Session host = Host(port, "secret", 3);
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        Socket s = From("127.0.0.9");
        try
        {
            var open = new List<KeyValuePair<uint, uint>>();
            int wrong = 0, locked = 0;
            Action<KeyValuePair<uint, uint>> prove = h =>
            {
                s.SendTo(WrongProof(h.Key, h.Value), ep);
                string why = RefuseReason(Receive(s, 3000, host.Poll));
                if (why != null && why.Contains("wrong session password")) wrong++;
                else if (why != null && why.Contains("too many")) locked++;
                else throw new Exception("unexpected answer to a wrong PROOF: " + (why ?? "none"));
            };
            for (uint round = 0; round < 2; round++)
            {
                open.Clear();
                for (uint i = 0; i < 4; i++)
                {
                    uint nonce = 0x5000 + round * 16 + i;
                    byte[] ch = Handshake(s, ep, nonce, host.Poll);
                    Check(ch != null && ch[3] == ChallengeType, "handshake " + nonce + " got no CHALLENGE: " + (RefuseReason(ch) ?? "none"));
                    open.Add(new KeyValuePair<uint, uint>(nonce, BitConverter.ToUInt32(ch, 12)));
                }
                foreach (KeyValuePair<uint, uint> h in open) prove(h);
            }
            Check(wrong == 5 && locked == 3, wrong + " proofs checked and " + locked + " refused as locked; expected 5 and 3");
        }
        finally
        {
            host.Leave("done");
            s.Close();
        }
    }

    /// <summary>A REFUSE reason is capped at 100 bytes and loses its control characters before the UI and log see it.</summary>
    public static void RefuseReasonSanitised()
    {
        var fakeHost = From("127.0.0.1");
        int port = ((IPEndPoint)fakeHost.LocalEndPoint).Port;
        string reason = null;
        var t = new UdpTransport(0);
        Session g = Session.CreateGuest(t, new LocalPlayerInfo { Name = "Guest", Character = 3 }, -1);
        g.Closed += r => reason = r;
        try
        {
            g.SetHostConnection(t.Connect(new IPEndPoint(IPAddress.Loopback, port)));
            byte[] hello = Receive(fakeHost, 2000, g.Poll);
            Check(hello != null && hello[3] == 1, "no HELLO");
            uint nonce = BitConverter.ToUInt32(hello, 8);
            var sb = new StringBuilder("forged\r\n\u001b[31mreason\u0007 ");
            while (sb.Length < 500) sb.Append('x');
            byte[] text = Encoding.UTF8.GetBytes(sb.ToString());
            var w = new WireWriter(600);
            w.U8((byte)'M').U8((byte)'N').U8(2).U8(RefuseType).U32(0).U32(nonce).U16((ushort)text.Length).Raw(text, 0, text.Length);
            fakeHost.SendTo(w.ToArray(), new IPEndPoint(IPAddress.Loopback, t.LocalPort));
            var sw = Stopwatch.StartNew();
            while (reason == null && sw.ElapsedMilliseconds < 2000) { g.Poll(); System.Threading.Thread.Sleep(1); }
            Check(reason != null, "the guest ignored the REFUSE");
            foreach (char ch in reason) Check(ch >= ' ' && ch != '\u007f', "a control character reached the reason: " + (int)ch);
            Check(reason.Length <= 200, "the reason is " + reason.Length + " characters");
        }
        finally
        {
            t.Dispose();
            fakeHost.Close();
        }
    }

    /// <summary>The record limit is conservative (2^24 records per direction; see the spec).</summary>
    public static void RecordLimitConservative()
    {
        Check(UdpCrypto.PacketNumberLimit <= 1UL << 24, "the packet number limit is " + UdpCrypto.PacketNumberLimit);
    }
}
