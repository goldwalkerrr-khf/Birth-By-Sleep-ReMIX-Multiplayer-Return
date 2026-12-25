using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using MirageNet.Net;
using Org.BouncyCastle.Crypto.Agreement.Srp;
using BigInteger = Org.BouncyCastle.Math.BigInteger;

/// <summary>
/// Regression tests for the second protocol review (docs/PROTOCOL-SECURITY.md, "Review findings and fixes", R2-1 to
/// R2-7). Like HardeningTests they use raw sockets and reflection for anything new, so they build against the code
/// before the fixes too, and fail there. Timing-dependent attacks run on a scripted clock and are bounded by counts.
/// </summary>
internal static class Hardening2Tests
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private const int CookieType = 12, ChallengeType = 10, ProofType = 11, AcceptType = 2, RefuseType = 9, CookieLen = 32;
    private const int HelloCookieOffset = 8 + 4 + 16;
    private static int _nextPort = 49100 + NetTests.PortShift;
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

    private static byte[] Hello(uint nonce, byte[] crand, byte[] cookie)
    {
        var b = new byte[UdpTransport.MinHelloLength];
        b[0] = (byte)'M'; b[1] = (byte)'N'; b[2] = 2; b[3] = 1;
        BitConverter.GetBytes(nonce).CopyTo(b, 8);
        if (crand != null) Buffer.BlockCopy(crand, 0, b, 12, 16);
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

    /// <summary>Pumps until s has a datagram for this nonce (others are skipped); null after timeoutMs.</summary>
    private static byte[] ReceiveFor(Socket s, uint nonce, int timeoutMs, Action pump)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            pump();
            byte[] r;
            while ((r = TryReceive(s)) != null)
            {
                if (r.Length >= 12 && BitConverter.ToUInt32(r, 8) == nonce) return r;
            }
            System.Threading.Thread.Sleep(1);
        }
        return null;
    }

    private static byte[] Slice(byte[] b, int off, int len)
    {
        var r = new byte[len];
        Buffer.BlockCopy(b, off, r, 0, len);
        return r;
    }

    private static string RefuseReason(byte[] reply)
    {
        if (reply == null || reply.Length < 14 || reply[3] != RefuseType) return null;
        int n = reply[12] | reply[13] << 8;
        return Encoding.UTF8.GetString(reply, 14, Math.Min(n, reply.Length - 14));
    }

    /// <summary>
    /// A guest's HELLO exchange from s, as a real guest does it: the cookie-less HELLO, then the HELLO with the cookie,
    /// resent every 250 ms until the host answers (it may be over a rate budget for a while). Returns the CHALLENGE or
    /// REFUSE, or null.
    /// </summary>
    private static byte[] Open(Socket s, IPEndPoint host, uint nonce, Action pump)
    {
        s.SendTo(Hello(nonce, null, null), host);
        byte[] reply = ReceiveFor(s, nonce, 2000, pump);
        if (reply == null || reply[3] != CookieType) return reply;
        byte[] hello = Hello(nonce, null, Slice(reply, 12, CookieLen));
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 5000)
        {
            s.SendTo(hello, host);
            reply = ReceiveFor(s, nonce, 250, pump);
            if (reply != null) return reply;
        }
        return null;
    }

    private static byte[] Proof(uint nonce, uint connId, byte[] body)
    {
        var p = new byte[16 + body.Length];
        p[0] = (byte)'M'; p[1] = (byte)'N'; p[2] = 2; p[3] = ProofType;
        BitConverter.GetBytes(nonce).CopyTo(p, 8);
        BitConverter.GetBytes(connId).CopyTo(p, 12);
        Buffer.BlockCopy(body, 0, p, 16, body.Length);
        return p;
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

    private static int LockoutEntries(Session s)
    {
        return ((ICollection)typeof(Session).GetField("_attempts", Any).GetValue(s)).Count;
    }

    private static FieldInfo Field(Type t, string name)
    {
        FieldInfo f = t.GetField(name, Any);
        Check(f != null, t.Name + " has no " + name);
        return f;
    }

    // ------------------------------------------------------------------ R2-1: cookie rotation during a slow join

    /// <summary>
    /// A guest with a round trip over 250 ms sends its cookie-less HELLO twice; the host's cookie key rotates between
    /// the two copies, so the guest gets two different COOKIEs. It must still join with the right password, and nothing
    /// may count toward the lockout.
    /// </summary>
    private static void CookieRotationMidJoin(string password)
    {
        long fakeNow = 0;
        var script = new Queue<long>();
        UdpTransport.TestClock = () => script.Count > 0 ? script.Dequeue() : fakeNow;
        Session host = null;
        try
        {
            int port = Port();
            host = Host(port, password, 3);
            string reason = null;
            Session g = Guest(port, password, r => reason = r); // HELLO copy 1 at t = 0
            fakeNow = 300;
            g.Poll();                                           // no COOKIE yet: HELLO copy 2
            // The host reads both copies in one poll; its key rotates between them (Poll's start, copy 1, copy 2).
            script.Enqueue(4999); script.Enqueue(4999); script.Enqueue(5001);
            System.Threading.Thread.Sleep(20);
            host.Poll();
            Check(script.Count == 0, "the scripted clock was not used as planned");
            fakeNow = 5001;
            var sw = Stopwatch.StartNew();
            while (reason == null && g.State != SessionState.Joined && sw.ElapsedMilliseconds < 5000)
            {
                g.Poll(); System.Threading.Thread.Sleep(2); host.Poll(); System.Threading.Thread.Sleep(2);
            }
            Check(g.State == SessionState.Joined, "the guest with the right password was refused: " + (reason ?? g.State.ToString()));
            Check(LockoutEntries(host) == 0, "the join counted toward the lockout");
            g.Leave("done");
        }
        finally
        {
            UdpTransport.TestClock = null;
            if (host != null) host.Leave("done");
        }
    }

    public static void CookieRotationPassword() { CookieRotationMidJoin("secret"); }

    public static void CookieRotationNoPassword() { CookieRotationMidJoin(""); }

    /// <summary>
    /// Only the cookie is left out of the transcript: a HELLO whose crand, padding or header connection id was changed
    /// on the path (the cookie still valid) fails the handshake. A guest built by hand from GuestHandshake proves
    /// against the HELLO it sent, cookie zeroed; unchanged, it connects.
    /// </summary>
    public static void HelloFieldsStayInTranscript()
    {
        int port = Port();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        Action pump = host.Poll;
        try
        {
            string[] cases = { "unchanged", "crand", "padding", "connection id" };
            for (int k = 0; k < cases.Length; k++)
            {
                using (Socket s = From("127.0.8." + (k + 1)))
                {
                    var guest = new GuestHandshake("");
                    uint nonce = (uint)(0x7700 + k);
                    s.SendTo(Hello(nonce, guest.Crand, null), ep);
                    byte[] cookieReply = ReceiveFor(s, nonce, 2000, pump);
                    Check(cookieReply != null && cookieReply[3] == CookieType, cases[k] + ": no COOKIE");
                    byte[] sent = Hello(nonce, guest.Crand, Slice(cookieReply, 12, CookieLen));
                    byte[] onPath = (byte[])sent.Clone();
                    if (k == 1) onPath[12 + 5] ^= 0x10;
                    if (k == 2) onPath[UdpTransport.MinHelloLength - 1] = 0x55;
                    if (k == 3) onPath[4] = 7;
                    s.SendTo(onPath, ep);
                    byte[] challenge = ReceiveFor(s, nonce, 3000, pump);
                    Check(challenge != null && challenge[3] == ChallengeType, cases[k] + ": no CHALLENGE (" + (RefuseReason(challenge) ?? "none") + ")");
                    byte[] msg1 = (byte[])sent.Clone();
                    Array.Clear(msg1, HelloCookieOffset, CookieLen);
                    byte[] body;
                    string error = guest.OnChallenge(msg1, challenge, challenge, 16, challenge.Length - 16, out body);
                    Check(error == null, cases[k] + ": " + error);
                    s.SendTo(Proof(nonce, BitConverter.ToUInt32(challenge, 12), body), ep);
                    byte[] answer = ReceiveFor(s, nonce, 3000, pump);
                    Check(answer != null, cases[k] + ": no answer to the PROOF");
                    if (k == 0)
                    {
                        Check(answer[3] == AcceptType && guest.OnAccept(answer, 16, answer.Length - 16) != null,
                              "the unchanged HELLO did not connect: " + (RefuseReason(answer) ?? "type " + answer[3]));
                    }
                    else
                    {
                        Check(answer[3] == RefuseType, "a HELLO with its " + cases[k] + " changed on the path still connected");
                    }
                }
            }
        }
        finally
        {
            host.Dispose();
        }
    }

    /// <summary>
    /// A guest keeps the cookie it first got: a second COOKIE soon after (an answer to an older copy of its HELLO) doesn't
    /// change the HELLO it resends. Once its cookie may have expired (CookieRotateMs later), a new COOKIE replaces it.
    /// </summary>
    public static void GuestKeepsFirstCookie()
    {
        long fakeNow = 0;
        UdpTransport.TestClock = () => fakeNow;
        Socket fakeHost = From("127.0.0.1");
        int port = ((IPEndPoint)fakeHost.LocalEndPoint).Port;
        var t = new UdpTransport(0);
        try
        {
            t.Connect(new IPEndPoint(IPAddress.Loopback, port));
            Action pump = t.Poll;
            byte[] hello = ReceiveAny(fakeHost, pump);
            Check(hello != null && hello[3] == 1, "no HELLO");
            uint nonce = BitConverter.ToUInt32(hello, 8);
            var guestEp = new IPEndPoint(IPAddress.Loopback, t.LocalPort);
            Func<byte, byte[]> cookie = fill =>
            {
                var c = new byte[12 + CookieLen];
                c[0] = (byte)'M'; c[1] = (byte)'N'; c[2] = 2; c[3] = CookieType;
                BitConverter.GetBytes(nonce).CopyTo(c, 8);
                for (int i = 12; i < c.Length; i++) c[i] = fill;
                return c;
            };
            Func<byte> lastCookieByte = () =>
            {
                byte[] last = null, r;
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 300) { pump(); while ((r = TryReceive(fakeHost)) != null) last = r; System.Threading.Thread.Sleep(1); }
                return last == null ? (byte)0 : last[HelloCookieOffset];
            };
            fakeHost.SendTo(cookie(0xA1), guestEp);
            fakeHost.SendTo(cookie(0xB2), guestEp);
            fakeNow += 300; // a resend is due
            Check(lastCookieByte() == 0xA1, "the guest took the second COOKIE instead of keeping its first");
            fakeNow += UdpTransport.CookieRotateMs;
            fakeHost.SendTo(cookie(0xC3), guestEp);
            fakeNow += 300;
            Check(lastCookieByte() == 0xC3, "the guest kept a cookie that may have expired");
        }
        finally
        {
            UdpTransport.TestClock = null;
            t.Dispose();
            fakeHost.Close();
        }
    }

    private static byte[] ReceiveAny(Socket s, Action pump)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000)
        {
            pump();
            byte[] r = TryReceive(s);
            if (r != null) return r;
            System.Threading.Thread.Sleep(1);
        }
        return null;
    }

    // ------------------------------------------------------------------ R2-2: CPU from real addresses

    /// <summary>
    /// With a password, PROOFs that aren't proofs (A = 0 mod N, or the wrong length) count toward the lockout like
    /// wrong passwords: after five, the address's next HELLO is refused before any work.
    /// </summary>
    public static void MalformedProofsCounted()
    {
        int port = Port();
        Session host = Host(port, "secret", 3);
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        Socket s = From("127.0.8.20");
        try
        {
            for (uint k = 0; k < 5; k++)
            {
                uint nonce = 0x8800 + k;
                byte[] ch = Open(s, ep, nonce, host.Poll);
                Check(ch != null && ch[3] == ChallengeType, "attempt " + (k + 1) + " got no CHALLENGE: " + (RefuseReason(ch) ?? "none"));
                // A = 0 three times, then a PROOF one byte short twice.
                byte[] body = new byte[k < 3 ? UdpCrypto.SrpPublicLen + UdpCrypto.ProofLen : UdpCrypto.SrpPublicLen + UdpCrypto.ProofLen - 1];
                s.SendTo(Proof(nonce, BitConverter.ToUInt32(ch, 12), body), ep);
                byte[] answer = ReceiveFor(s, nonce, 3000, host.Poll);
                Check(answer != null && answer[3] == RefuseType, "a malformed PROOF was not refused");
            }
            byte[] sixth = Open(s, ep, 0x88FF, host.Poll);
            string why = RefuseReason(sixth);
            Check(why != null && why.Contains("too many"), "after five malformed PROOFs the address is not locked out: " +
                  (sixth == null ? "no answer" : why ?? "type " + sixth[3]));
            Check(LockoutEntries(host) == 1, LockoutEntries(host) + " lockout entries");
        }
        finally
        {
            host.Leave("done");
            s.Close();
        }
    }

    /// <summary>
    /// One real address loops HELLO, COOKIE, HELLO, CHALLENGE, malformed PROOF, as fast as the host answers, on a
    /// scripted clock for 10 s (no password, so no lockout stops it). The host starts at most the per-address burst
    /// plus its rate in handshakes: 4 + 0.5 x 10. Before the fix it was the global 32 a second.
    /// </summary>
    public static void OneAddressHandshakeRate()
    {
        long fakeNow = 0;
        UdpTransport.TestClock = () => fakeNow;
        int port = Port();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        Socket a = From("127.0.8.30");
        try
        {
            var connIds = new HashSet<uint>();
            uint nonce = 0x9900;
            for (int k = 0; k < 4; k++) a.SendTo(Hello(nonce++, null, null), ep);
            for (int step = 0; step < 200; step++, fakeNow += 50)
            {
                host.Poll();
                System.Threading.Thread.Sleep(1);
                byte[] r;
                while ((r = TryReceive(a)) != null)
                {
                    uint n = BitConverter.ToUInt32(r, 8);
                    if (r[3] == CookieType) a.SendTo(Hello(n, null, Slice(r, 12, CookieLen)), ep);
                    else if (r[3] == ChallengeType)
                    {
                        connIds.Add(BitConverter.ToUInt32(r, 12));
                        a.SendTo(Proof(n, BitConverter.ToUInt32(r, 12), new byte[UdpCrypto.X25519PublicLen + UdpCrypto.ProofLen]), ep);
                    }
                    else if (r[3] == RefuseType) a.SendTo(Hello(nonce++, null, null), ep);
                }
                // Over budget the host doesn't answer: the attacker starts again, as a guest's resend would.
                if (step % 5 == 4) a.SendTo(Hello(nonce++, null, null), ep);
            }
            Console.Write("[one address, 10 s: " + connIds.Count + " handshakes] ");
            Check(connIds.Count <= 4 + 5, connIds.Count + " handshakes from one address in 10 s (bound 9)");
            Check(connIds.Count >= 5, "only " + connIds.Count + " handshakes: the loop did not run");
        }
        finally
        {
            UdpTransport.TestClock = null;
            host.Dispose();
            a.Close();
        }
    }

    /// <summary>
    /// Eight real addresses open cookie-valid handshakes as fast as the host allows and never finish them, on a
    /// scripted clock for 10 s, while a real guest joins. The guest joins; the attacker gets at most 8 x (4 + 0.5 x 10)
    /// handshakes: after the first bursts, 4 a second, half the global budget of 8. Before the fix the attacker had the
    /// whole global budget, 32 a second.
    /// </summary>
    public static void PendingChurnBounded()
    {
        long fakeNow = 0;
        UdpTransport.TestClock = () => fakeNow;
        int port = Port();
        var host = new UdpTransport(port) { AcceptIncoming = true, MaxConnections = 6 };
        var guest = new UdpTransport(0);
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        var socks = new List<Socket>();
        int connected = 0, handle = -1;
        string closed = null;
        host.Connected += h => connected++;
        guest.Disconnected += (h, r) => closed = r;
        try
        {
            for (int i = 0; i < 8; i++) socks.Add(From("127.0.9." + (20 + i)));
            var connIds = new HashSet<uint>();
            uint nonce = 0xA000;
            var poll = Stopwatch.StartNew();
            long hostMs = 0;
            for (int step = 0; step < 200; step++, fakeNow += 50)
            {
                foreach (Socket s in socks)
                {
                    s.SendTo(Hello(nonce++, null, null), ep);
                    byte[] r;
                    while ((r = TryReceive(s)) != null)
                    {
                        if (r[3] == CookieType) s.SendTo(Hello(BitConverter.ToUInt32(r, 8), null, Slice(r, 12, CookieLen)), ep);
                        else if (r[3] == ChallengeType) connIds.Add(BitConverter.ToUInt32(r, 12));
                    }
                }
                if (step == 40) handle = guest.Connect(ep);
                long t0 = poll.ElapsedMilliseconds;
                host.Poll();
                hostMs += poll.ElapsedMilliseconds - t0;
                guest.Poll();
                System.Threading.Thread.Sleep(1);
            }
            Console.Write("[8 addresses, 10 s: " + connIds.Count + " handshakes for the attacker; host poll time " + hostMs + " ms; guest " +
                          (connected > 0 ? "joined" : "not joined: " + (closed ?? "pending")) + "] ");
            Check(handle > 0 && connected == 1 && closed == null, "the guest did not join: " + (closed ?? "no answer"));
            Check(connIds.Count <= 8 * (4 + 5), connIds.Count + " handshakes for 8 addresses in 10 s (bound 72)");
        }
        finally
        {
            UdpTransport.TestClock = null;
            host.Dispose();
            guest.Dispose();
            foreach (Socket s in socks) s.Close();
        }
    }

    private static int PrivateValueBits(object srp, string field)
    {
        Type t = srp.GetType();
        while (t != null && t.GetField(field, Any) == null) t = t.BaseType;
        Check(t != null, "no " + field + " in " + srp.GetType().Name);
        return ((BigInteger)t.GetField(field, Any).GetValue(srp)).BitLength;
    }

    private static long Median(List<long> v)
    {
        v.Sort();
        return v[v.Count / 2];
    }

    /// <summary>
    /// The SRP private values a and b are 256 bits (RFC 5054's minimum), not as long as the group. Prints the measured
    /// cost of one password handshake for the host and the guest (a timing note, not a pass/fail bound).
    /// </summary>
    public static void SrpExponentsAre256Bits()
    {
        HostCredentials cred = HostCredentials.For("secret");
        var hostTimes = new List<long>();
        var guestTimes = new List<long>();
        int hostBits = 0;
        for (int i = 0; i < 9; i++)
        {
            var guest = new GuestHandshake("secret");
            var sw = Stopwatch.StartNew();
            var host = new HostHandshake(cred, guest.Crand);
            long hostCtor = sw.ElapsedTicks;
            if (i == 0) hostBits = PrivateValueBits(Field(typeof(HostHandshake), "_srp").GetValue(host), "privB");
            byte[] msg1 = new byte[UdpTransport.MinHelloLength], msg2 = new byte[1 + host.ChallengeBody.Length], body;
            Buffer.BlockCopy(host.ChallengeBody, 0, msg2, 1, host.ChallengeBody.Length);
            sw.Restart();
            Check(guest.OnChallenge(msg1, msg2, host.ChallengeBody, 0, host.ChallengeBody.Length, out body) == null, "challenge");
            guestTimes.Add(sw.ElapsedTicks);
            byte[] accept;
            SecureChannel ch;
            sw.Restart();
            ProofResult pr = host.OnProof(msg1, msg2, body, 0, body.Length, out accept, out ch);
            hostTimes.Add(hostCtor + sw.ElapsedTicks);
            Check(pr == ProofResult.Ok, "proof: " + pr);
        }
        double hostMs = Median(hostTimes) * 1000.0 / Stopwatch.Frequency, guestMs = Median(guestTimes) * 1000.0 / Stopwatch.Frequency;
        Console.Write("[median of 9 on this runtime: host " + hostMs.ToString("F1") + " ms, guest " + guestMs.ToString("F1") +
                      " ms per password handshake; host crypto alone is " + (hostMs * 32 / 10).ToString("F0") + "% of a thread at 32 handshakes a second, " +
                      (hostMs * 8 / 10).ToString("F0") + "% at 8] ");
        Check(hostBits == 256, "the host's private value b is " + hostBits + " bits, not 256");
        Type client = typeof(UdpCrypto).GetNestedType("SrpClient", Any);
        Check(client != null && typeof(Srp6Client).IsAssignableFrom(client), "no SRP client with a short private value");
        var c = (Srp6Client)Activator.CreateInstance(client, true);
        c.Init(UdpCrypto.SrpGroup, new Org.BouncyCastle.Crypto.Digests.Sha256Digest(), new Org.BouncyCastle.Security.SecureRandom());
        c.GenerateClientCredentials(new byte[16], Encoding.ASCII.GetBytes(UdpCrypto.SrpIdentity), Encoding.UTF8.GetBytes("secret"));
        Check(PrivateValueBits(c, "privA") == 256, "the guest's private value a is not 256 bits");
    }

    // ------------------------------------------------------------------ R2-3: reply budgets

    private static UdpTransport DiscoveryHost(int port)
    {
        var t = new UdpTransport(port) { AcceptIncoming = true };
        t.UnconnectedReceived += (from, data, off, len) =>
        {
            uint n;
            if (!LanDiscovery.TryReadQuery(data, off, len, out n)) return; // as NetService: only real queries get a reply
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

    private static byte[] OldConnect(uint nonce, int length)
    {
        var d = new byte[length];
        d[0] = (byte)'M'; d[1] = (byte)'N'; d[2] = 1; d[3] = 1;
        if (length >= 12) BitConverter.GetBytes(nonce).CopyTo(d, 8);
        return d;
    }

    private static int Drain(Socket s)
    {
        int n = 0;
        while (TryReceive(s) != null) n++;
        return n;
    }

    /// <summary>
    /// 100 junk datagrams a second (headers without a query) don't drain the discovery budget: a scanner scanning as
    /// the mod does (two queries per scan, a scan a second) gets every answer. A source sending 100 valid queries a
    /// second gets only its own share, and the scanner still gets every answer. Before the fix every datagram took a
    /// token before it was read.
    /// </summary>
    public static void JunkDoesNotDrainDiscovery()
    {
        int port = Port();
        UdpTransport t = DiscoveryHost(port);
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        Socket attacker = From("127.0.8.40"), scanner = From("127.0.8.41");
        try
        {
            byte[] junk = Unconnected(new byte[0]);
            foreach (bool validFlood in new[] { false, true })
            {
                int asked = 0, answered = 0, attackerAnswers = 0;
                var run = Stopwatch.StartNew();
                long nextScan = 0, nextJunk = 0;
                uint qn = validFlood ? 2000u : 1000u;
                while (run.ElapsedMilliseconds < 4000)
                {
                    long now = run.ElapsedMilliseconds;
                    while (nextJunk <= now)
                    {
                        attacker.SendTo(validFlood ? Unconnected(LanDiscovery.Query(qn++)) : junk, ep);
                        nextJunk += 10;
                    }
                    if (now >= nextScan)
                    {
                        byte[] q = Unconnected(LanDiscovery.Query(qn++));
                        scanner.SendTo(q, ep); scanner.SendTo(q, ep); asked += 2;
                        nextScan += 1000;
                    }
                    t.Poll();
                    answered += Drain(scanner);
                    attackerAnswers += Drain(attacker);
                    System.Threading.Thread.Sleep(1);
                }
                for (int i = 0; i < 20; i++) { t.Poll(); System.Threading.Thread.Sleep(1); }
                answered += Drain(scanner);
                attackerAnswers += Drain(attacker);
                Console.Write("\n    " + (validFlood ? "100 valid queries/s from one source" : "100 junk datagrams/s") + ": scanner answered " +
                              answered + " of " + asked + ", flooding source answered " + attackerAnswers);
                Check(answered >= asked - 1, "the scanner got " + answered + " of " + asked + " answers");
                if (validFlood)
                {
                    double bound = UdpTransport.DiscoveryBurstPerSource + UdpTransport.DiscoveryRatePerSource * 5;
                    Check(attackerAnswers <= bound, "one source got " + attackerAnswers + " answers in about 4 s (bound " + bound + ")");
                }
                else Check(attackerAnswers == 0, "junk was answered");
            }
        }
        finally
        {
            t.Dispose();
            attacker.Close();
            scanner.Close();
        }
    }

    /// <summary>
    /// Refusals to older builds have their own budget and take from it only for a valid CONNECT (exactly 12 bytes,
    /// connection id 0, a nonzero nonce): a flood of discovery queries from many addresses and of malformed CONNECTs
    /// leaves an old build's CONNECT its refusal.
    /// </summary>
    public static void RefusalBudgetSeparate()
    {
        int port = Port();
        UdpTransport t = DiscoveryHost(port);
        var ep = new IPEndPoint(IPAddress.Loopback, port);
        Socket oldBuild = From("127.0.8.50");
        try
        {
            var flood = new List<Socket>();
            for (int i = 0; i < 100; i++) flood.Add(From("127.0.10." + (i + 1)));
            try
            {
                uint n = 1;
                int malformedAnswers = 0;
                for (int round = 0; round < 3; round++)
                {
                    foreach (Socket s in flood)
                    {
                        s.SendTo(Unconnected(LanDiscovery.Query(n++)), ep);  // drains the discovery budget
                        s.SendTo(OldConnect(n++, 13), ep);                  // not a CONNECT: one byte too long
                        s.SendTo(OldConnect(0, 12), ep);                    // not a CONNECT: nonce 0
                    }
                    t.Poll();
                    foreach (Socket s in flood)
                    {
                        byte[] r;
                        while ((r = TryReceive(s)) != null) if (r[3] == RefuseType) malformedAnswers++;
                    }
                }
                Check(malformedAnswers == 0, malformedAnswers + " refusals for malformed CONNECTs");
                oldBuild.SendTo(OldConnect(0x1234, 12), ep);
                byte[] reply = ReceiveFor(oldBuild, 0x1234, 2000, t.Poll);
                Check(reply != null && reply[3] == RefuseType, "an old build's CONNECT got no refusal after the flood");
            }
            finally
            {
                foreach (Socket s in flood) s.Close();
            }
        }
        finally
        {
            t.Dispose();
            oldBuild.Close();
        }
    }

    // ------------------------------------------------------------------ R2-5: tests that guard more

    /// <summary>
    /// The lockout table on a scripted session clock: 10000 wrong passwords from 10000 addresses keep it at its bound
    /// (counted in the dictionary itself), Poll sweeps it once per sweep interval and no more, and once the lockout
    /// window is over the sweeps empty it.
    /// </summary>
    public static void LockoutSweptOnSchedule()
    {
        FieldInfo clock = Field(typeof(Session), "TestClock");
        long fakeNow = 0;
        clock.SetValue(null, (Func<long>)(() => fakeNow));
        Session host = Host(Port(), "secret", 3);
        try
        {
            MethodInfo count = typeof(Session).GetMethod("CountWrongPassword", Any, null, new[] { typeof(IPAddress) }, null);
            FieldInfo sweeps = Field(typeof(Session), "LockoutSweeps");
            var order = (ICollection)Field(typeof(Session), "_attemptOrder").GetValue(host);
            for (int i = 0; i < 10000; i++)
            {
                count.Invoke(host, new object[] { new IPAddress(new byte[] { 10, 8, (byte)(i >> 8), (byte)i }) });
                Check(LockoutEntries(host) <= 4096 && order.Count == LockoutEntries(host), LockoutEntries(host) + " entries, " + order.Count + " in order");
            }
            Check(LockoutEntries(host) == 4096, LockoutEntries(host) + " entries after 10000 addresses, expected the bound 4096");
            int before = (int)sweeps.GetValue(host);
            // 75 s in 100 ms steps: 750 polls, but a sweep only every 10 s.
            for (int step = 0; step < 750; step++)
            {
                fakeNow += 100;
                host.Poll();
            }
            int ran = (int)sweeps.GetValue(host) - before;
            Check(ran >= 7 && ran <= 8, ran + " sweeps in 75 s of polls (expected one per 10 s)");
            Check(LockoutEntries(host) == 0 && order.Count == 0, LockoutEntries(host) + " entries left after the lockout window");
        }
        finally
        {
            clock.SetValue(null, null);
            host.Leave("done");
        }
    }

    /// <summary>
    /// A source scan: nothing under src/ uses System.Random (new Random(...), System.Random or a Random field) except
    /// the transport's test-only loss filter, _dropRandom.
    /// </summary>
    public static void NoSystemRandomInSources()
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        string src = null;
        for (int up = 0; up < 4 && dir != null; up++, dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)))
        {
            if (Directory.Exists(Path.Combine(dir, "src")) && Directory.Exists(Path.Combine(dir, "tests"))) { src = Path.Combine(dir, "src"); break; }
        }
        Check(src != null, "src/ not found above " + AppDomain.CurrentDomain.BaseDirectory);
        var word = new Regex(@"(?<![A-Za-z0-9_])Random(?![A-Za-z0-9_])");
        int files = 0, allowed = 0;
        var found = new List<string>();
        foreach (string f in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            files++;
            string[] lines = File.ReadAllLines(f);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!word.IsMatch(lines[i])) continue;
                if (f.EndsWith("UdpTransport.cs") && lines[i].Contains("_dropRandom")) { allowed++; continue; }
                found.Add(f.Substring(src.Length + 1) + ":" + (i + 1) + ": " + lines[i].Trim());
            }
        }
        Check(files >= 10, "only " + files + " source files found");
        Check(found.Count == 0, "System.Random in the sources:\n      " + string.Join("\n      ", found.ToArray()));
        Check(allowed == 2, "expected the loss filter's field and its constructor call, found " + allowed + " lines");
    }

    // ------------------------------------------------------------------ R2-6: key epochs instead of a record limit

    private static void SetRecordsPerKey(ulong n)
    {
        Field(typeof(UdpCrypto), "TestRecordsPerKey").SetValue(null, n);
    }

    private static readonly byte[] Header = { (byte)'M', (byte)'N', 2, 3, 1, 0, 0, 0 };

    /// <summary>
    /// With 50 records per key: 15000 records (300 epochs, so the epoch byte wraps) all open in order. With 100: around
    /// a change of epoch, late records of the previous epoch still open until the new epoch is a replay window (64
    /// records) old; replays, records two epochs back and records two epochs ahead are dropped.
    /// </summary>
    public static void KeyEpochsLowLimit()
    {
        SetRecordsPerKey(50);
        try
        {
            byte[] k1 = UdpCrypto.RandomBytes(32), k2 = UdpCrypto.RandomBytes(32), iv1 = UdpCrypto.RandomBytes(4), iv2 = UdpCrypto.RandomBytes(4);
            var a = new SecureChannel(k1, iv1, k2, iv2, HandshakeMode.Password);
            var b = new SecureChannel(k2, iv2, k1, iv1, HandshakeMode.Password);
            byte[] payload = { 1, 2, 3 };
            var epochs = new HashSet<byte>();
            for (int i = 0; i < 15000; i++)
            {
                byte[] r = a.Seal(Header, payload, 0, payload.Length);
                epochs.Add(r[8]);
                Check(b.Open(r, r.Length) != null, "record " + i + " did not open");
            }
            Check(epochs.Count == 256, "the epoch byte took " + epochs.Count + " values in 300 epochs");

            // Reordering across a change of epoch, 100 records per key: records 0-99 are epoch 0, 100-199 epoch 1, ...
            SetRecordsPerKey(100);
            var a2 = new SecureChannel(k1, iv1, k2, iv2, HandshakeMode.Password);
            var b2 = new SecureChannel(k2, iv2, k1, iv1, HandshakeMode.Password);
            var recs = new byte[300][];
            for (int i = 0; i < recs.Length; i++) recs[i] = a2.Seal(Header, payload, 0, payload.Length);
            for (int i = 0; i < 90; i++) Check(b2.Open(recs[i], recs[i].Length) != null, "in order " + i);
            Check(b2.Open(recs[210], recs[210].Length) == null, "a record two epochs ahead opened");
            Check(b2.Open(recs[100], recs[100].Length) != null, "the first record of the next epoch");
            Check(b2.Open(recs[95], recs[95].Length) != null, "a late record of the previous epoch");
            Check(b2.Open(recs[95], recs[95].Length) == null, "a replay from the previous epoch");
            for (int i = 101; i < 164; i++) Check(b2.Open(recs[i], recs[i].Length) != null, "next epoch " + i);
            Check(b2.Open(recs[96], recs[96].Length) != null, "the previous epoch while the new one is younger than a window");
            Check(b2.Open(recs[164], recs[164].Length) != null, "packet number 64 of the new epoch");
            Check(b2.Open(recs[97], recs[97].Length) == null, "the previous epoch once the new one is a window old");
            Check(b2.Open(recs[210], recs[210].Length) != null, "the following epoch once it is next");
            Check(b2.Open(recs[98], recs[98].Length) == null, "two epochs back opened");
            Check(b2.Open(recs[165], recs[165].Length) != null, "a late record of the previous epoch, again");
            Check(b2.Open(recs[164], recs[164].Length) == null, "a replay from the previous epoch, again");
            for (int i = 200; i < 300; i++) if (i != 210) Check(b2.Open(recs[i], recs[i].Length) != null, "epoch 2 " + i);
        }
        finally
        {
            SetRecordsPerKey(0);
        }
    }

    /// <summary>
    /// Two transports with 100 records per key exchange 1500 reliable messages each way (dozens of epochs, with ACKs
    /// and pings in between): the connection stays up and every message arrives in order.
    /// </summary>
    public static void KeyEpochsEndToEnd()
    {
        SetRecordsPerKey(100);
        int port = Port();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        string closed = null;
        int hostConn = -1;
        var got = new int[2];
        bool inOrder = true;
        host.Connected += h => hostConn = h;
        host.Disconnected += (h, r) => closed = "host: " + r;
        guest.Disconnected += (h, r) => closed = "guest: " + r;
        host.Received += (h, ch, data, off, len) => { if (BitConverter.ToInt32(data, off) != got[0]) inOrder = false; got[0]++; };
        guest.Received += (h, ch, data, off, len) => { if (BitConverter.ToInt32(data, off) != got[1]) inOrder = false; got[1]++; };
        try
        {
            int g = guest.Connect(new IPEndPoint(IPAddress.Loopback, port));
            var sw = Stopwatch.StartNew();
            while (hostConn < 0 && closed == null && sw.ElapsedMilliseconds < 5000) { host.Poll(); guest.Poll(); System.Threading.Thread.Sleep(1); }
            Check(hostConn > 0, "no connection: " + closed);
            int sent = 0;
            while ((got[0] < 1500 || got[1] < 1500) && closed == null && sw.ElapsedMilliseconds < 30000)
            {
                for (int i = 0; i < 20 && sent < 1500; i++, sent++)
                {
                    byte[] m = BitConverter.GetBytes(sent);
                    guest.Send(g, 0, Delivery.Reliable, m, 0, m.Length);
                    host.Send(hostConn, 0, Delivery.Reliable, m, 0, m.Length);
                }
                host.Poll(); guest.Poll();
                System.Threading.Thread.Sleep(1);
            }
            Check(closed == null, "the connection closed: " + closed);
            Check(got[0] == 1500 && got[1] == 1500 && inOrder, "delivered " + got[0] + " and " + got[1] + " of 1500" + (inOrder ? "" : ", out of order"));
        }
        finally
        {
            SetRecordsPerKey(0);
            host.Dispose();
            guest.Dispose();
        }
    }
}
