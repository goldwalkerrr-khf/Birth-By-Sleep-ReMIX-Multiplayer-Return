using System;
using MirageNet.Core;

namespace MirageNet.Game
{
    public enum Character : byte
    {
        Unknown = 0,
        Terra = 1,
        Ventus = 2,
        Aqua = 3,
    }

    public struct PlayerSample
    {
        public IntPtr Address;
        public Character Character;
        public byte NetId;
        public byte Number;
        /// <summary>Flag bit 31: the player takes part in a network game (set for the local player too, e.g. in the arena).</summary>
        public bool InNetGame;
        /// <summary>Flag bit 30: the player belongs to another console.</summary>
        public bool IsRemote;
        /// <summary>The object was killed (word +0x18 bit 15) and the object list will delete it.</summary>
        public bool Dying;
        public float X, Y, Z;
        public float RotX, RotY, RotZ;
    }

    /// <summary>Immutable snapshot of what the game is doing, captured on the game thread once per frame.</summary>
    public sealed class GameSnapshot
    {
        public long Frame;
        public DateTime TimeUtc;
        public byte World;
        public byte Room;
        public bool NetGameActive;
        public int PlayerObjectCount;
        public bool HasLocalPlayer;
        public PlayerSample LocalPlayer;

        public string WorldText
        {
            get { return WorldNames.Describe(World, Room); }
        }
    }

    /// <summary>
    /// Reads game state using only pointer-safe reads (an invalid pointer yields "no data", never a crash).
    /// Must be called from the game thread (FrameHook) so the object lists are not mid-update.
    /// </summary>
    public static unsafe class GameState
    {
        private static long _frame;
        private static volatile GameSnapshot _latest = new GameSnapshot();

        public static GameSnapshot Latest { get { return _latest; } }

        private static long _vtVentus, _vtTerra, _vtAqua;

        public static void Init()
        {
            long b = Native.ImageBase.ToInt64();
            _vtVentus = b + 0x64A0D8;
            _vtTerra = b + 0x649EC8;
            _vtAqua = b + 0x646FF8;
        }

        public static void Capture()
        {
            var s = new GameSnapshot();
            s.Frame = ++_frame;
            s.TimeUtc = DateTime.UtcNow;

            byte world, room;
            if (Native.TryReadByte(Native.Rva(Addresses.CurrentWorld), out world)) s.World = world;
            if (Native.TryReadByte(Native.Rva(Addresses.CurrentWorld + 1), out room)) s.Room = room;

            IntPtr netTable;
            s.NetGameActive = Native.TryReadPtr(Native.Rva(Addresses.NetHandleTable), out netTable) && netTable != IntPtr.Zero;

            IntPtr list;
            if (Native.TryReadPtr(Native.Rva(Addresses.ObjectListTable + 8L * Addresses.CategoryPlayers), out list) &&
                list != IntPtr.Zero)
            {
                IntPtr node;
                Native.TryReadPtr(list + 0x10, out node);
                int guard = 0;
                while (node != IntPtr.Zero && guard++ < 256)
                {
                    IntPtr obj;
                    if (Native.TryReadPtr(node + 0x08, out obj) && obj != IntPtr.Zero)
                    {
                        PlayerSample p;
                        if (TryReadPlayer(obj, out p))
                        {
                            s.PlayerObjectCount++;
                            if (!s.HasLocalPlayer && p.NetId == 0 && !p.IsRemote && !p.Dying)
                            {
                                s.HasLocalPlayer = true;
                                s.LocalPlayer = p;
                            }
                        }
                    }
                    if (!Native.TryReadPtr(node + 0x10, out node)) break;
                }
            }
            _latest = s;
        }

        /// <summary>Calls back for every player object in the player list (game thread only).</summary>
        public static void ForEachPlayer(Action<PlayerSample> visit)
        {
            IntPtr list;
            if (!Native.TryReadPtr(Native.Rva(Addresses.ObjectListTable + 8L * Addresses.CategoryPlayers), out list) || list == IntPtr.Zero) return;
            IntPtr node;
            Native.TryReadPtr(list + 0x10, out node);
            int guard = 0;
            while (node != IntPtr.Zero && guard++ < 256)
            {
                IntPtr obj;
                PlayerSample p;
                if (Native.TryReadPtr(node + 0x08, out obj) && obj != IntPtr.Zero && TryReadPlayer(obj, out p)) visit(p);
                if (!Native.TryReadPtr(node + 0x10, out node)) break;
            }
        }

        public static bool TryReadPlayer(IntPtr obj, out PlayerSample p)
        {
            p = new PlayerSample();
            IntPtr vt;
            if (!Native.TryReadPtr(obj, out vt)) return false;
            long v = vt.ToInt64();
            if (v == _vtVentus) p.Character = Character.Ventus;
            else if (v == _vtTerra) p.Character = Character.Terra;
            else if (v == _vtAqua) p.Character = Character.Aqua;
            else return false;

            p.Address = obj;
            int word18;
            if (Native.TryReadInt32(obj + 0x18, out word18)) p.Dying = (word18 & 0x8000) != 0;
            Native.TryReadByte(obj + Addresses.PlayerNetId, out p.NetId);
            Native.TryReadByte(obj + Addresses.PlayerNumber, out p.Number);
            int flags;
            if (Native.TryReadInt32(obj + Addresses.PlayerFlags, out flags))
            {
                // Matches the PSP original (player +0x234): bit 31 = in network game, bit 30 = remote player.
                p.InNetGame = flags < 0;
                p.IsRemote = (flags & 0x40000000) != 0;
            }
            Native.TryReadFloat3(obj + Addresses.EntityRotation, out p.RotX, out p.RotY, out p.RotZ);

            IntPtr skeleton, jointArray, joints;
            if (Native.TryReadPtr(obj + Addresses.EntitySkeleton, out skeleton) && skeleton != IntPtr.Zero &&
                Native.TryReadPtr(skeleton + 0x10, out jointArray) && jointArray != IntPtr.Zero &&
                Native.TryReadPtr(jointArray, out joints) && joints != IntPtr.Zero)
            {
                Native.TryReadFloat3(joints + 0xF0, out p.X, out p.Y, out p.Z);
            }
            return true;
        }
    }

    public static class WorldNames
    {
        // World ids follow the internal BBS world table; names are best-effort and verified in-game over time.
        public static string Describe(byte world, byte room)
        {
            return "world " + world + " / room " + room;
        }
    }
}
