using System;
using System.Collections.Generic;

namespace MirageNet.Net
{
    /// <summary>
    /// Compact encoding of one network-library buffer (0x400 bytes, sent up to 60 times a second to every peer). The
    /// buffers are mostly zero (in the lobby the match buffer A is almost empty and B uses about a third), so zero
    /// runs are skipped: repeated { varint zeroRun, varint literalLength, literal bytes }, trailing zeros omitted.
    /// Zero runs shorter than <see cref="MinZeroRun"/> stay inside literals. Decoding is bounds-checked and rejects
    /// anything that would write outside the buffer.
    /// </summary>
    public static class SlotCodec
    {
        public const int BufferBytes = 0x400;
        public const int MinZeroRun = 3;

        public static byte[] Encode(byte[] buffer)
        {
            if (buffer == null || buffer.Length > BufferBytes) throw new ArgumentException("buffer must be at most 0x400 bytes");
            int end = buffer.Length;
            while (end > 0 && buffer[end - 1] == 0) end--;
            var output = new List<byte>(end / 2 + 8);
            int i = 0;
            while (i < end)
            {
                int start = i;
                while (start < end && buffer[start] == 0) start++;
                int j = start;
                while (j < end)
                {
                    if (buffer[j] != 0) { j++; continue; }
                    int k = j;
                    while (k < end && buffer[k] == 0 && k - j < MinZeroRun) k++;
                    if (k - j >= MinZeroRun) break; // a long zero run starts at j
                    j = k;                          // a short one stays in the literal
                }
                WriteVarint(output, start - i);
                WriteVarint(output, j - start);
                for (int n = start; n < j; n++) output.Add(buffer[n]);
                i = j;
            }
            return output.ToArray();
        }

        /// <summary>Decodes <paramref name="count"/> bytes at <paramref name="offset"/> into a zeroed 0x400-byte buffer.</summary>
        public static bool TryDecode(byte[] source, int offset, int count, out byte[] buffer)
        {
            buffer = null;
            if (source == null || offset < 0 || count < 0 || offset + count > source.Length) return false;
            var result = new byte[BufferBytes];
            int p = offset, stop = offset + count, pos = 0;
            while (p < stop)
            {
                int zeros, literal;
                if (!TryReadVarint(source, ref p, stop, out zeros) || !TryReadVarint(source, ref p, stop, out literal)) return false;
                if (zeros > BufferBytes - pos) return false;
                pos += zeros;
                if (literal > BufferBytes - pos || literal > stop - p) return false;
                Buffer.BlockCopy(source, p, result, pos, literal);
                p += literal;
                pos += literal;
            }
            buffer = result;
            return true;
        }

        private static void WriteVarint(List<byte> output, int value)
        {
            while (value >= 0x80)
            {
                output.Add((byte)(value | 0x80));
                value >>= 7;
            }
            output.Add((byte)value);
        }

        private static bool TryReadVarint(byte[] source, ref int p, int stop, out int value)
        {
            value = 0;
            for (int shift = 0; shift <= 14; shift += 7)
            {
                if (p >= stop) return false;
                byte b = source[p++];
                value |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) return true;
            }
            return false; // longer than 3 bytes: not something this encoder writes
        }
    }
}
