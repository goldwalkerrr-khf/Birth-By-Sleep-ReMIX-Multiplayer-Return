using System.Net;

namespace MirageNet.Net
{
    /// <summary>
    /// The host's last refusals of a PROOF (wrong password, failed handshake, lockout, host full), so that a repeated
    /// PROOF, sent because the REFUSE was lost, gets the same REFUSE again instead of no answer. An entry is added only
    /// when a handshake is refused, and a handshake only starts after the cookie (the address is proven); a lookup
    /// never adds one. A repeat must match the address, port, nonce and connection id of the refused attempt.
    /// </summary>
    /// <remarks>
    /// Bounded: at most Max entries in a ring (a new refusal takes the place of the oldest), each kept for KeepMs. New
    /// handshakes are limited to 8 a second after a burst of 8 (UdpTransport), so at most 48 refusals fall within KeepMs.
    /// </remarks>
    internal sealed class RecentRefusals
    {
        internal const int Max = 64;
        internal const long KeepMs = 5000;

        private sealed class Entry
        {
            public IPEndPoint From;
            public uint Nonce, ConnId;
            public string Reason;
            public long Ms;
        }

        private readonly Entry[] _ring = new Entry[Max];
        private int _next;

        /// <summary>Entries held, expired ones included, for the tests.</summary>
        internal int Count
        {
            get
            {
                int n = 0;
                foreach (Entry e in _ring) if (e != null) n++;
                return n;
            }
        }

        /// <summary>Records that the attempt (from, nonce, connId) was refused with reason.</summary>
        public void Add(IPEndPoint from, uint nonce, uint connId, string reason, long now)
        {
            _ring[_next] = new Entry { From = from, Nonce = nonce, ConnId = connId, Reason = reason, Ms = now };
            _next = (_next + 1) % Max;
        }

        /// <summary>The reason the attempt was refused within the last KeepMs, or null.</summary>
        public string Find(IPEndPoint from, uint nonce, uint connId, long now)
        {
            foreach (Entry e in _ring)
            {
                if (e == null || e.ConnId != connId || e.Nonce != nonce || now - e.Ms > KeepMs) continue;
                if (e.From.Port == from.Port && e.From.Address.Equals(from.Address)) return e.Reason;
            }
            return null;
        }
    }
}
