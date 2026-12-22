using System;
using System.Collections.Generic;
using System.Net;

namespace MirageNet.Net
{
    /// <summary>
    /// Two token buckets for one kind of work a host does for others (a handshake, a discovery reply, a refusal): one
    /// shared by all sources and one per source address, so a single source can't use up the shared one. Take takes a
    /// token from both or from neither.
    /// </summary>
    /// <remarks>
    /// The per-source table only grows when a token is taken, which the shared bucket limits, and a source whose bucket
    /// has refilled is dropped (a new full bucket is the same), so the table stays small without any work per datagram
    /// beyond one lookup. It is swept only when it reaches MaxSources.
    /// </remarks>
    internal sealed class RateLimit
    {
        internal const int MaxSources = 256;

        private sealed class Bucket
        {
            public double Tokens;
            public long Ms;
        }

        private readonly double _rate, _burst, _sourceRate, _sourceBurst;
        private readonly long _sourceRefillMs;
        private readonly Dictionary<IPAddress, Bucket> _sources = new Dictionary<IPAddress, Bucket>();
        private readonly List<IPAddress> _sweep = new List<IPAddress>();
        private double _tokens;
        private long _ms = long.MinValue;

        /// <summary>Entries the per-source table visited while sweeping, for the tests.</summary>
        internal long SweepWork;

        public RateLimit(double ratePerSecond, double burst, double sourceRatePerSecond, double sourceBurst)
        {
            _rate = ratePerSecond;
            _burst = burst;
            _sourceRate = sourceRatePerSecond;
            _sourceBurst = sourceBurst;
            _sourceRefillMs = (long)Math.Ceiling(sourceBurst * 1000 / sourceRatePerSecond);
            _tokens = burst;
        }

        /// <summary>Sources with a bucket that is not full, for the tests.</summary>
        internal int Sources { get { return _sources.Count; } }

        /// <summary>Takes one token for work for source at time now (ms); false, and nothing taken, when over budget.</summary>
        public bool Take(IPAddress source, long now)
        {
            if (_ms != long.MinValue) _tokens = Math.Min(_burst, _tokens + Math.Max(0, now - _ms) * _rate / 1000.0);
            _ms = now;
            if (_tokens < 1) return false;
            Bucket b;
            if (_sources.TryGetValue(source, out b))
            {
                b.Tokens = Math.Min(_sourceBurst, b.Tokens + Math.Max(0, now - b.Ms) * _sourceRate / 1000.0);
                b.Ms = now;
            }
            else
            {
                if (_sources.Count >= MaxSources) Sweep(now);
                if (_sources.Count >= MaxSources) return false;
                b = new Bucket { Tokens = _sourceBurst, Ms = now };
                _sources[source] = b;
            }
            if (b.Tokens < 1) return false;
            b.Tokens -= 1;
            _tokens -= 1;
            return true;
        }

        private void Sweep(long now)
        {
            _sweep.Clear();
            foreach (KeyValuePair<IPAddress, Bucket> e in _sources)
            {
                SweepWork++;
                if (now - e.Value.Ms >= _sourceRefillMs) _sweep.Add(e.Key);
            }
            foreach (IPAddress a in _sweep) _sources.Remove(a);
        }
    }
}
