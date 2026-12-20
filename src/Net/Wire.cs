using System;
using System.Text;

namespace MirageNet.Net
{
    public sealed class WireException : Exception
    {
        public WireException(string message) : base(message) { }
    }

    /// <summary>Little-endian binary writer over a growable buffer.</summary>
    public sealed class WireWriter
    {
        private byte[] _buffer;
        private int _length;

        public WireWriter(int capacity = 256)
        {
            _buffer = new byte[Math.Max(16, capacity)];
        }

        public byte[] Buffer { get { return _buffer; } }
        public int Length { get { return _length; } }

        public void Reset() { _length = 0; }

        private void Ensure(int extra)
        {
            int need = _length + extra;
            if (need <= _buffer.Length) return;
            int size = _buffer.Length * 2;
            while (size < need) size *= 2;
            Array.Resize(ref _buffer, size);
        }

        public WireWriter U8(byte v) { Ensure(1); _buffer[_length++] = v; return this; }
        public WireWriter Bool(bool v) { return U8(v ? (byte)1 : (byte)0); }

        public WireWriter U16(ushort v)
        {
            Ensure(2);
            _buffer[_length++] = (byte)v;
            _buffer[_length++] = (byte)(v >> 8);
            return this;
        }

        public WireWriter U32(uint v)
        {
            Ensure(4);
            _buffer[_length++] = (byte)v;
            _buffer[_length++] = (byte)(v >> 8);
            _buffer[_length++] = (byte)(v >> 16);
            _buffer[_length++] = (byte)(v >> 24);
            return this;
        }

        public WireWriter I32(int v) { return U32((uint)v); }
        public WireWriter U64(ulong v) { U32((uint)v); return U32((uint)(v >> 32)); }

        public WireWriter F32(float v)
        {
            byte[] b = BitConverter.GetBytes(v);
            if (!BitConverter.IsLittleEndian) Array.Reverse(b);
            return Raw(b, 0, 4);
        }

        public WireWriter Str(string s, int maxBytes = 512)
        {
            byte[] b = Encoding.UTF8.GetBytes(s ?? "");
            int n = Math.Min(b.Length, maxBytes);
            U16((ushort)n);
            return Raw(b, 0, n);
        }

        public WireWriter Blob(byte[] b, int offset, int count)
        {
            U32((uint)count);
            return Raw(b, offset, count);
        }

        public WireWriter Raw(byte[] b, int offset, int count)
        {
            if (count <= 0) return this;
            Ensure(count);
            System.Buffer.BlockCopy(b, offset, _buffer, _length, count);
            _length += count;
            return this;
        }

        public byte[] ToArray()
        {
            var copy = new byte[_length];
            System.Buffer.BlockCopy(_buffer, 0, copy, 0, _length);
            return copy;
        }
    }

    /// <summary>Little-endian reader; throws WireException on malformed input (callers drop the message).</summary>
    public sealed class WireReader
    {
        private readonly byte[] _buffer;
        private int _pos;
        private readonly int _end;

        public WireReader(byte[] buffer, int offset, int count)
        {
            if (offset < 0 || count < 0 || offset + count > buffer.Length) throw new WireException("bad slice");
            _buffer = buffer;
            _pos = offset;
            _end = offset + count;
        }

        public int Remaining { get { return _end - _pos; } }
        public int Position { get { return _pos; } }

        private void Need(int n)
        {
            if (n < 0 || _pos + n > _end) throw new WireException("message truncated");
        }

        public byte U8() { Need(1); return _buffer[_pos++]; }
        public bool Bool() { return U8() != 0; }

        public ushort U16()
        {
            Need(2);
            ushort v = (ushort)(_buffer[_pos] | _buffer[_pos + 1] << 8);
            _pos += 2;
            return v;
        }

        public uint U32()
        {
            Need(4);
            uint v = (uint)(_buffer[_pos] | _buffer[_pos + 1] << 8 | _buffer[_pos + 2] << 16 | _buffer[_pos + 3] << 24);
            _pos += 4;
            return v;
        }

        public int I32() { return (int)U32(); }
        public ulong U64() { ulong lo = U32(); ulong hi = U32(); return lo | hi << 32; }

        public float F32()
        {
            Need(4);
            float v;
            if (BitConverter.IsLittleEndian)
            {
                v = BitConverter.ToSingle(_buffer, _pos);
            }
            else
            {
                var tmp = new byte[4];
                System.Buffer.BlockCopy(_buffer, _pos, tmp, 0, 4);
                Array.Reverse(tmp);
                v = BitConverter.ToSingle(tmp, 0);
            }
            _pos += 4;
            return v;
        }

        public string Str()
        {
            int n = U16();
            Need(n);
            string s = Encoding.UTF8.GetString(_buffer, _pos, n);
            _pos += n;
            return s;
        }

        public byte[] Blob(int maxBytes = 1 << 20)
        {
            int n = (int)U32();
            if (n > maxBytes) throw new WireException("blob too large");
            Need(n);
            var b = new byte[n];
            System.Buffer.BlockCopy(_buffer, _pos, b, 0, n);
            _pos += n;
            return b;
        }

        public byte[] Rest()
        {
            var b = new byte[Remaining];
            System.Buffer.BlockCopy(_buffer, _pos, b, 0, b.Length);
            _pos = _end;
            return b;
        }
    }
}
