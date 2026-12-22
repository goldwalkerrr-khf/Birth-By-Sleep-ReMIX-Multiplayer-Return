using System;
using System.Collections.Generic;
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
}
