using System;
using System.Collections.Generic;
using System.Text;
using MirageNet.Core;
using MirageNet.Net;

namespace MirageNet.Game
{
    /// <summary>
    /// The players' names wherever the game shows one: over an opponent's health bar, in the lists and results of a match, over
    /// the racers and on the board.
    ///
    /// The PSP took the nickname from the console's settings and sent it along in every buffer. The PC has none and puts the name
    /// of the character there (sub_1401AD860), so everybody was called Ventus, Terra or Aqua, and two of a kind the same. Here the
    /// player's own name goes to that place, and what a received buffer calls its sender is replaced by the name the session has
    /// for them: it is one the game's font can draw, and the word filter has seen it.
    /// </summary>
    internal static unsafe class PlayerNames
    {
        /// <summary>The game's own place for the nickname (<see cref="NetLib.RvaNickname"/>) has 16 bytes with the NUL.</summary>
        public const int MostChars = 15;
        private const int NicknameBytes = 16;

        /// <summary>Where a buffer has its sender's name: at +0x10, on the board (payload kind 6) at +0x9C.</summary>
        public const int InBuffer = 0x10, InBoard = 0x9C;
        private const int InPlayer = 0x710;

        private sealed class Entry { public string Name; public byte[] Field; }
        private static readonly Dictionary<int, Entry> Others = new Dictionary<int, Entry>(); // by session slot
        private static readonly Entry Own = new Entry();
        private static byte[] _before; // what the game had as the nickname

        /// <summary>A name as the game keeps it: 0x26 bytes, filled up with NULs. Null without a name.</summary>
        public static byte[] Field(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            byte[] text = Encoding.ASCII.GetBytes(GameUi.Name(name));
            var field = new byte[NetLib.ProfileBytes];
            Buffer.BlockCopy(text, 0, field, 0, Math.Min(MostChars, text.Length));
            return field;
        }

        private static byte[] FieldOf(Entry e, string name)
        {
            if (e.Name == name) return e.Field;
            e.Name = name;
            return e.Field = Field(name);
        }

        /// <summary>The name of the player in session slot <paramref name="slot"/> as the game keeps it, or null.</summary>
        public static byte[] Of(NetView view, int slot)
        {
            foreach (Member m in view.Members)
            {
                if (m.Slot != slot) continue;
                Entry e;
                if (!Others.TryGetValue(slot, out e)) Others[slot] = e = new Entry();
                return FieldOf(e, m.Name);
            }
            return null;
        }

        /// <summary>Puts a name into a received match buffer (channel A), at the place its payload has for it.</summary>
        public static void PutInMatch(byte[] buffer, byte[] name)
        {
            if (buffer == null || name == null || buffer.Length < NetLib.SlotBytes || buffer[1] == 0) return; // 0: not in a match, nothing in it
            Buffer.BlockCopy(name, 0, buffer, buffer[1] == BoardMatch.Kind ? InBoard : InBuffer, name.Length);
        }

        /// <summary>Puts a name into a received lobby buffer (channel B).</summary>
        public static void PutInLobby(byte[] buffer, byte[] name)
        {
            if (buffer != null && name != null && buffer.Length >= NetLib.SlotBytes) Buffer.BlockCopy(name, 0, buffer, InBuffer, name.Length);
        }

        /// <summary>
        /// Every frame online: this player's own name where the game takes its nickname from, for the buffers it writes itself
        /// (profile 0), and in the player object, which the lobby's buffer is filled from.
        /// </summary>
        public static void KeepOwn(IntPtr player)
        {
            byte[] name = FieldOf(Own, NetService.Local.Name);
            if (name == null) return;
            byte* nickname = (byte*)Native.Rva(NetLib.RvaNickname);
            if (!Same(nickname, name, NicknameBytes))
            {
                _before = NetLib.Copy(nickname, NicknameBytes);
                Put(nickname, name, NicknameBytes);
            }
            Put(NetLib.Profile(0), name, name.Length);
            if (player != IntPtr.Zero) Put((byte*)player + InPlayer, name, name.Length);
        }

        /// <summary>The network is off again: the game gets its own nickname back.</summary>
        public static void Restore()
        {
            if (_before == null) return;
            Put((byte*)Native.Rva(NetLib.RvaNickname), _before, NicknameBytes);
            _before = null;
        }

        private static bool Same(byte* at, byte[] text, int count)
        {
            for (int i = 0; i < count; i++) if (at[i] != text[i]) return false;
            return true;
        }

        private static void Put(byte* at, byte[] text, int count) { for (int i = 0; i < count; i++) at[i] = text[i]; }
    }
}
