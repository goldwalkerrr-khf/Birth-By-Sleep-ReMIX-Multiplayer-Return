using System;
using System.Collections.Generic;
using System.Net;

namespace MirageNet.Net
{
    /// <summary>
    /// Fair turns for new handshakes. HELLOs that passed the cookie (so their address is proven) wait here, at most one
    /// per address, and each serving round takes them in turn: an address not served within the last MemoryMs before
    /// any served one (the one waiting longest first), then the address served longest ago. So a flood from a few
    /// real addresses can't keep a new address out by arriving first: it only gets the turns nobody else wants.
    /// </summary>
    /// <remarks>
    /// Both tables are bounded. At most MaxWaiting addresses wait at once (a new address takes the place of the one
    /// whose turn is furthest away, or isn't added); an address that stops waiting before its turn is forgotten. The
    /// memory of past turns keeps an address for MemoryMs after its turn, at most MaxRemembered of them; it is swept
    /// only when full, and with handshakes limited to a few a second (480 a minute at 8 a second) it stays below that.
    /// If it is full anyway, a turn is not remembered, which only lets that address go earlier next time.
    /// </remarks>
    internal sealed class HandshakeQueue<T>
    {
        internal const int MaxWaiting = 64, MaxRemembered = 1024;
        internal const long MemoryMs = 60000;

        private sealed class Waiting
        {
            public IPAddress Address;
            public T Item;
            public long ReceivedMs, LastServedMs, WaitingSinceMs;
        }

        private readonly Dictionary<IPAddress, Waiting> _waiting = new Dictionary<IPAddress, Waiting>();
        private readonly Dictionary<IPAddress, long> _lastServed = new Dictionary<IPAddress, long>();
        private readonly List<IPAddress> _sweep = new List<IPAddress>();

        /// <summary>Addresses waiting for a turn.</summary>
        public int Count { get { return _waiting.Count; } }

        /// <summary>Addresses whose last turn is remembered, for the tests.</summary>
        internal int Remembered { get { return _lastServed.Count; } }

        /// <summary>True when x's turn comes before y's.</summary>
        private static bool Before(Waiting x, Waiting y)
        {
            return x.LastServedMs < y.LastServedMs || (x.LastServedMs == y.LastServedMs && x.WaitingSinceMs < y.WaitingSinceMs);
        }

        /// <summary>A HELLO from address waits for its turn (it replaces the address's earlier one).</summary>
        public void Offer(IPAddress address, T item, long now)
        {
            Waiting w;
            if (_waiting.TryGetValue(address, out w))
            {
                w.Item = item;
                w.ReceivedMs = now;
                return;
            }
            long last;
            if (!_lastServed.TryGetValue(address, out last) || now - last > MemoryMs) last = long.MinValue;
            w = new Waiting { Address = address, Item = item, ReceivedMs = now, LastServedMs = last, WaitingSinceMs = now };
            if (_waiting.Count >= MaxWaiting)
            {
                Waiting furthest = null;
                foreach (Waiting x in _waiting.Values) if (furthest == null || Before(furthest, x)) furthest = x;
                if (!Before(w, furthest)) return;
                _waiting.Remove(furthest.Address);
            }
            _waiting[address] = w;
        }

        /// <summary>The waiting HELLOs in turn order, with their addresses.</summary>
        public List<KeyValuePair<IPAddress, T>> InTurn()
        {
            var list = new List<Waiting>(_waiting.Values);
            list.Sort((x, y) => Before(x, y) ? -1 : Before(y, x) ? 1 : 0);
            var r = new List<KeyValuePair<IPAddress, T>>(list.Count);
            foreach (Waiting w in list) r.Add(new KeyValuePair<IPAddress, T>(w.Address, w.Item));
            return r;
        }

        /// <summary>The address had its turn (a handshake started for it).</summary>
        public void Served(IPAddress address, long now)
        {
            if (!_waiting.Remove(address)) return;
            if (!_lastServed.ContainsKey(address) && _lastServed.Count >= MaxRemembered)
            {
                _sweep.Clear();
                foreach (KeyValuePair<IPAddress, long> e in _lastServed) if (now - e.Value > MemoryMs) _sweep.Add(e.Key);
                foreach (IPAddress a in _sweep) _lastServed.Remove(a);
                if (_lastServed.Count >= MaxRemembered) return;
            }
            _lastServed[address] = now;
        }

        /// <summary>The address no longer waits (its HELLO is no longer wanted).</summary>
        public void Drop(IPAddress address)
        {
            _waiting.Remove(address);
        }

        /// <summary>Forgets HELLOs older than maxAgeMs: a guest still trying has resent by then.</summary>
        public void Expire(long now, long maxAgeMs)
        {
            _sweep.Clear();
            foreach (Waiting w in _waiting.Values) if (now - w.ReceivedMs > maxAgeMs) _sweep.Add(w.Address);
            foreach (IPAddress a in _sweep) _waiting.Remove(a);
        }
    }
}
