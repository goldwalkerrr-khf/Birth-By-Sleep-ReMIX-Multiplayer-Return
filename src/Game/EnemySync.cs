using System;
using System.Collections.Generic;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// Enemies shared in network matches (docs/RE-NOTES.md §16).
    ///
    /// Every game runs the arena's scripts and spawns its own copy of each enemy; the scripts make the host's copies
    /// the network masters (IsNowGameMaster, MatchNet), and the others' copies follow the host's records in channel A
    /// (CEnemy vfuncs 0x198/0x1A0). Both need the enemy's network handle (+0x1D8): the writer skips enemies without
    /// one, and the reader finds its record by the handle's low 28 bits. The object factory (sub_1401D81F0) asks the
    /// enemy manager for that handle (vfunc 0x18), and the PC stubbed it to 0 (0x1402DD050: "xor eax, eax; ret"),
    /// so no enemy ever sent a record (fifth test, 2026-12-22: "enemy records mine 0"). This patch hands out handles
    /// in the format the game's other network objects use (prizes 0x1401CF02C, players 0x140270E76): player number
    /// in bits 28-31, the object's category (+0x28) in bits 24-27, and an index that counts the enemies spawned
    /// since the match started, the same in every game because every game spawns the same enemies in the same
    /// order. Outside network games, or without the game's network-id table, the answer stays 0.
    /// The index relies on that order: the handle carries no kind of enemy, so if one game spawns an enemy the others
    /// don't, or in another order, its later enemies pair with other enemies' records, and nothing detects the
    /// mismatch yet. Open item.
    /// </summary>
    public static unsafe class EnemySync
    {
        public static bool Installed { get; private set; }

        private const long RvaHandleStub = 0x2DD050;     // enemy manager vfunc 0x18 (vtable 0x140655978)
        private const long RvaIdTable = 0x10FA0788;      // network-id table (sub_1403588B0: "has table")
        private const long RvaPlayerWords = 0x8F88068;   // sub_1401AD4C0(i): the library's player words

        private static int* _index;                      // enemies spawned since the match started
        private static int _reported;

        public static void Install()
        {
            Verify(0x2DD050, "33 C0 C3 CC CC CC CC CC CC CC CC CC CC CC CC CC"); // the stub and its padding
            Verify(0x1D82A0, "8B D0 48 8B CB E8 46 F0 FF FF");                       // factory: SetNetHandle(obj, that)
            Verify(0x3586D0, "85 C9 0F 84 8E 00 00 00");                             // the table insert skips handle 0
            _index = (int*)CodePatch.AllocateCode(new byte[8]);
            *_index = 0;

            long netGame = Native.Rva(NetPlayers.RvaNetGameFlag).ToInt64();
            long table = Native.Rva(RvaIdTable).ToInt64();
            long words = Native.Rva(RvaPlayerWords).ToInt64();
            long index = new IntPtr(_index).ToInt64();
            CodePatch.Install("enemy network handles (PSP)", RvaHandleStub, Hex("33 C0 C3 CC CC"), cave =>
            {
                // rcx = enemy manager, rdx = the new enemy, r8 = its spawn data; eax = the handle (0 = none)
                var b = new List<byte>();
                var toNone = new List<int>();
                b.AddRange(Hex("49 BA")); b.AddRange(BitConverter.GetBytes(netGame));  // mov r10, &network-game flag
                b.AddRange(Hex("41 83 3A 00"));                                      // cmp dword [r10], 0
                b.Add(0x74); toNone.Add(b.Count); b.Add(0);                          // je none
                b.AddRange(Hex("49 BA")); b.AddRange(BitConverter.GetBytes(table));    // mov r10, &id table
                b.AddRange(Hex("4D 8B 12"));                                         // mov r10, [r10]
                b.AddRange(Hex("4D 85 D2"));                                         // test r10, r10
                b.Add(0x74); toNone.Add(b.Count); b.Add(0);                          // je none
                b.AddRange(Hex("4D 8B 12"));                                         // mov r10, [r10] (buckets)
                b.AddRange(Hex("4D 85 D2"));                                         // test r10, r10
                b.Add(0x74); toNone.Add(b.Count); b.Add(0);                          // je none
                b.AddRange(Hex("41 83 7A 08 00"));                                   // cmp dword [r10+8], 0 (bucket count)
                b.Add(0x7E); toNone.Add(b.Count); b.Add(0);                          // jle none
                b.AddRange(Hex("49 BA")); b.AddRange(BitConverter.GetBytes(index));    // mov r10, &index
                b.AddRange(Hex("41 8B 02"));                                         // mov eax, [r10]
                b.AddRange(Hex("FF C0"));                                            // inc eax
                b.AddRange(Hex("25 FF FF FF 00"));                                   // and eax, 0xFFFFFF
                b.AddRange(Hex("41 89 02"));                                         // mov [r10], eax
                b.AddRange(Hex("44 8B 52 28"));                                      // mov r10d, [rdx+0x28] (category)
                b.AddRange(Hex("41 83 E2 0F"));                                      // and r10d, 0xF
                b.AddRange(Hex("41 C1 E2 18"));                                      // shl r10d, 24
                b.AddRange(Hex("44 09 D0"));                                         // or eax, r10d
                b.AddRange(Hex("49 BA")); b.AddRange(BitConverter.GetBytes(words));    // mov r10, &player words
                b.AddRange(Hex("45 8B 12"));                                         // mov r10d, [r10] (my player word)
                b.AddRange(Hex("41 C1 E2 1C"));                                      // shl r10d, 28
                b.AddRange(Hex("44 09 D0"));                                         // or eax, r10d
                b.AddRange(Hex("C3"));                                               // ret
                int none = b.Count;
                b.AddRange(Hex("33 C0"));                                            // none: xor eax, eax
                b.AddRange(Hex("C3"));                                               // ret
                foreach (int at in toNone) b[at] = (byte)(none - (at + 1));
                return b.ToArray();
            });
            Installed = true;
        }

        /// <summary>A new match (every player at the same point, before the arena spawns anything) or its end.</summary>
        public static void ResetIndex(string why)
        {
            if (_index == null) return;
            if (*_index != 0) Log.Info("EnemySync: " + *_index + " enemies had network handles; counting from 0 again (" + why + ")");
            *_index = 0;
            _reported = 0;
        }

        /// <summary>Every match frame: says when the first enemy got a handle (once per match).</summary>
        public static void Tick()
        {
            if (_index == null) return;
            int n = *_index;
            if (n > 0 && _reported == 0)
            {
                _reported = n;
                Log.Info("EnemySync: the first enemy of the match got a network handle; the host's enemies now send their records");
            }
        }

        private static void Verify(long rva, string expected)
        {
            byte[] want = Hex(expected);
            byte* p = (byte*)Native.Rva(rva);
            for (int i = 0; i < want.Length; i++)
                if (p[i] != want[i]) throw new InvalidOperationException("code at RVA 0x" + rva.ToString("X") + " does not match");
        }

        private static byte[] Hex(string s)
        {
            string[] parts = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var b = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++) b[i] = Convert.ToByte(parts[i], 16);
            return b;
        }
    }
}
