using System;

namespace MirageNet.Net
{
    public enum Delivery : byte
    {
        /// <summary>Guaranteed, ordered per channel (handshake, events, chat).</summary>
        Reliable = 0,
        /// <summary>Best effort; stale packets are dropped (continuous state such as positions).</summary>
        Unreliable = 1,
    }

    public static class Channels
    {
        public const byte Control = 0;   // session control (reliable)
        public const byte State = 1;     // game state snapshots (unreliable)
        public const byte Events = 2;    // game events (reliable)
        public const int Count = 3;
    }

    /// <summary>
    /// A message transport between this machine and its peers. Implementations: UDP (LAN / direct IP) and
    /// Steam networking (internet, NAT traversal and relays). All members are called from the network thread only.
    /// Connection ids are small positive integers local to a transport instance.
    /// </summary>
    public interface ITransport : IDisposable
    {
        string Name { get; }

        /// <summary>Processes incoming data and timers; raises the events below.</summary>
        void Poll();

        void Send(int connection, byte channel, Delivery delivery, byte[] data, int offset, int count);

        void Disconnect(int connection, string reason);

        /// <summary>Round-trip time estimate in milliseconds, or -1 if unknown.</summary>
        int GetRtt(int connection);

        string Describe(int connection);

        event Action<int> Connected;
        event Action<int, string> Disconnected;
        event Action<int, byte, byte[], int, int> Received;
    }
}
