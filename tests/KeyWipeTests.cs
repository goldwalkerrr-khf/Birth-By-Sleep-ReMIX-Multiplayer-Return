using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using MirageNet.Net;

/// <summary>
/// The key sets a handshake derives (both sides, with and without a password) have their key and IV arrays zeroed once
/// the channel has its own copies (docs/PROTOCOL-SECURITY.md, section 10, item 16), and the channels still work.
/// </summary>
internal static class KeyWipeTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static bool AllZero(byte[] b)
    {
        foreach (byte x in b) if (x != 0) return false;
        return true;
    }

    public static void HandshakeKeysZeroed()
    {
        var seen = new List<UdpCrypto.Keys>();
        UdpCrypto.TestDerived = k => seen.Add(k);
        byte[] header = { (byte)'M', (byte)'N', 2, 3, 1, 0, 0, 0 };
        try
        {
            foreach (string password in new[] { "correct horse", "" })
            {
                string what = password.Length > 0 ? "password" : "no password";
                seen.Clear();
                UdpCryptoTests.Run r = UdpCryptoTests.Handshake(password, password, null, null);
                Check(r.Guest != null && r.Host != null, what + ": no channels");
                Check(seen.Count == 2, what + ": " + seen.Count + " key sets derived, expected 2 (guest and host)");
                for (int i = 0; i < seen.Count; i++)
                {
                    UdpCrypto.Keys k = seen[i];
                    string side = i == 0 ? "guest" : "host";
                    Check(AllZero(k.GuestToHostKey) && AllZero(k.HostToGuestKey), what + ": the " + side + "'s derived keys are not zeroed");
                    Check(AllZero(k.GuestToHostIv) && AllZero(k.HostToGuestIv), what + ": the " + side + "'s derived IVs are not zeroed");
                }
                byte[] payload = Encoding.ASCII.GetBytes("still works");
                byte[] rec = r.Guest.Seal(header, payload, 0, payload.Length);
                byte[] got = r.Host.Open(rec, rec.Length);
                Check(got != null && Encoding.ASCII.GetString(got) == "still works", what + ": guest -> host broke");
                rec = r.Host.Seal(header, payload, 0, payload.Length);
                got = r.Guest.Open(rec, rec.Length);
                Check(got != null && Encoding.ASCII.GetString(got) == "still works", what + ": host -> guest broke");
            }
        }
        finally
        {
            UdpCrypto.TestDerived = null;
        }
    }

    private const byte TAccept = 2, TRefuse = 9, TProof = 11;
    private static int _nextPort = 49700 + NetTests.PortShift;

    /// <summary>
    /// A guest whose attempt fails after it derived its keys (the host refuses its PROOF, the host never answers it, or
    /// the host's proof in ACCEPT is wrong) has that key set's key and IV arrays zeroed when the attempt is removed.
    /// Over loopback, scripted clock in 25 ms steps.
    /// </summary>
    public static void GuestKeysZeroedOnFailure()
    {
        var failed = new List<string>();
        Action<Action> each = run =>
        {
            try { run(); }
            catch (Exception ex) { failed.Add(ex.Message); }
        };
        each(() => GuestFails("refused", "nope", null, "wrong session password"));
        each(() => GuestFails("timeout", "secret", (buf, len) => buf[3] == TProof, "not answering"));
        each(() => GuestFails("wrong host proof", "secret", (buf, len) =>
        {
            if (buf[3] == TAccept) buf[len - 1] ^= 1; // the last byte of the host's proof
            return false;
        }, "could not prove"));
        Check(failed.Count == 0, string.Join("; ", failed.ToArray()));
    }

    private static void GuestFails(string what, string guestPassword, Func<byte[], int, bool> filter, string expected)
    {
        var seen = new List<UdpCrypto.Keys>();
        bool derivedNonZero = true;
        UdpCrypto.TestDerived = k =>
        {
            if (AllZero(k.GuestToHostKey)) derivedNonZero = false;
            seen.Add(k);
        };
        long fakeNow = 0;
        UdpTransport.TestClock = () => fakeNow;
        UdpTransport.TestDropFilter = filter;
        int port = _nextPort++;
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        host.SetHostPassword("secret");
        guest.SetGuestPassword(guestPassword);
        string closed = null;
        guest.Disconnected += (h, r) => closed = r;
        try
        {
            guest.Connect(new IPEndPoint(IPAddress.Loopback, port));
            for (; fakeNow <= 16000 && closed == null; fakeNow += 25)
            {
                guest.Poll();
                host.Poll();
            }
            Check(closed != null && closed.Contains(expected), what + ": the guest did not fail as expected: " + (closed ?? "still waiting"));
            Check(seen.Count >= 1 && derivedNonZero, what + ": the guest derived no key set");
            UdpCrypto.Keys g = seen[0]; // the guest derives at CHALLENGE, before the host can at PROOF
            Check(AllZero(g.GuestToHostKey) && AllZero(g.HostToGuestKey), what + ": the guest's derived keys are not zeroed");
            Check(AllZero(g.GuestToHostIv) && AllZero(g.HostToGuestIv), what + ": the guest's derived IVs are not zeroed");
        }
        finally
        {
            UdpCrypto.TestDerived = null;
            UdpTransport.TestClock = null;
            UdpTransport.TestDropFilter = null;
            host.Dispose();
            guest.Dispose();
        }
    }
}
