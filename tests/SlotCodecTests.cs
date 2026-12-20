using System;
using MirageNet.Net;

/// <summary>The packed network-library buffers: exact round trips, real-world sizes, and rejection of bad input.</summary>
internal static class SlotCodecTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void RoundTrip(byte[] buffer, string what)
    {
        byte[] packed = SlotCodec.Encode(buffer);
        byte[] back;
        Check(SlotCodec.TryDecode(packed, 0, packed.Length, out back), what + ": decode failed");
        for (int i = 0; i < SlotCodec.BufferBytes; i++)
        {
            byte want = i < buffer.Length ? buffer[i] : (byte)0;
            if (back[i] != want) throw new Exception(string.Format("{0}: byte 0x{1:X} differs", what, i));
        }
    }

    public static void RoundTrips()
    {
        var rng = new Random(1234);
        RoundTrip(new byte[0x400], "all zero");
        Check(SlotCodec.Encode(new byte[0x400]).Length == 0, "an empty buffer packs to nothing");
        var full = new byte[0x400];
        for (int i = 0; i < full.Length; i++) full[i] = (byte)(1 + rng.Next(255));
        RoundTrip(full, "no zeros");
        Check(SlotCodec.Encode(full).Length <= 0x400 + 6, "no-zero overhead stays tiny");
        foreach (double density in new[] { 0.01, 0.1, 0.3, 0.5, 0.9 })
        {
            for (int n = 0; n < 50; n++)
            {
                var b = new byte[0x400];
                for (int i = 0; i < b.Length; i++) if (rng.NextDouble() < density) b[i] = (byte)(1 + rng.Next(255));
                RoundTrip(b, "random density " + density);
            }
        }
        var edges = new byte[0x400];
        edges[0] = 1; edges[0x3FF] = 2; edges[0x200] = 3; edges[0x202] = 4; // short and long zero runs, both ends
        RoundTrip(edges, "edges");
    }

    public static void LobbyBufferIsSmall()
    {
        // Shape of a lobby B[0]: header with nickname, the state block, the appearance copy; the rest zero.
        var b = new byte[0x400];
        var rng = new Random(7);
        b[0x03] = 1; b[0x08] = 0x2A; b[0x0C] = 0x77;
        for (int i = 0; i < 6; i++) b[0x10 + i] = (byte)"Ventus"[i];
        for (int i = 0x94; i < 0x14C; i++) if (rng.NextDouble() < 0.6) b[i] = (byte)rng.Next(256);
        for (int i = 0x168; i < 0x274; i++) if (rng.NextDouble() < 0.7) b[i] = (byte)rng.Next(256);
        byte[] packed = SlotCodec.Encode(b);
        Check(packed.Length < 0x400 / 2, "lobby buffer packs below half (" + packed.Length + " bytes)");
        RoundTrip(b, "lobby buffer");
        var a = new byte[0x400];
        a[0x40] = 0x12; a[0x41] = 0x34; // match buffer in the lobby: only the clock
        Check(SlotCodec.Encode(a).Length < 16, "an idle match buffer packs to a few bytes");
    }

    public static void RejectsBadInput()
    {
        byte[] data;
        Check(!SlotCodec.TryDecode(new byte[] { 0x80 }, 0, 1, out data), "truncated varint");
        Check(!SlotCodec.TryDecode(new byte[] { 0x00, 0x05, 1, 2 }, 0, 4, out data), "literal longer than the input");
        Check(!SlotCodec.TryDecode(new byte[] { 0x80, 0x08, 0x01, 9 }, 0, 4, out data), "zero run past the end of the buffer");
        Check(!SlotCodec.TryDecode(new byte[] { 0xFF, 0x07, 0x02, 9, 9 }, 0, 5, out data), "literal past the end of the buffer");
        Check(!SlotCodec.TryDecode(new byte[] { 0x80, 0x80, 0x80, 0x01, 0x00 }, 0, 5, out data), "overlong varint");
        Check(SlotCodec.TryDecode(new byte[] { 0xFF, 0x07, 0x01, 9 }, 0, 4, out data) && data[0x3FF] == 9, "last byte reachable");

        // payload routing: raw (protocol 1) and packed (protocol 2) both decode; other types do not
        var raw = new byte[1 + 0x400]; raw[0] = NetService.PayloadSlotB; raw[1 + 0x10] = 0x56;
        Check(NetService.TryDecodeSlot(raw, out data) && data[0x10] == 0x56, "raw payload");
        byte[] packed = SlotCodec.Encode(new byte[] { 0, 0, 0, 0, 7 });
        var p = new byte[1 + packed.Length]; p[0] = NetService.PayloadSlotAPacked; Buffer.BlockCopy(packed, 0, p, 1, packed.Length);
        Check(NetService.TryDecodeSlot(p, out data) && data[4] == 7, "packed payload");
        Check(!NetService.TryDecodeSlot(new byte[] { NetService.PayloadPresence, 1, 2 }, out data), "presence is not a buffer");
        Check(!NetService.TryDecodeSlot(new byte[] { NetService.PayloadSlotB, 1 }, out data), "short raw payload");
    }
}
