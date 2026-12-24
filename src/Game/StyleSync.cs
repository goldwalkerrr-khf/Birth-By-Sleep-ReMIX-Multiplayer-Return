using System;
using System.Collections.Generic;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// Command Style changes in network matches (docs/RE-NOTES.md §14).
    ///
    /// Agreement: a player who starts a Command Style online (PC sub_140286380, PSP 0x0898B6A4) stops the world for
    /// the change and waits until every other player has shown the same change. Each remote copy of that player
    /// shows it (sub_1402702E0) and writes the style's token into its player manager's table (+0x1C8 + number).
    /// Every writer sends that table in its state block (+0x88..; PlayerSync.Pack), and the arena (sub_140353B40)
    /// agrees on a token only when all live players sent it back. The table copy was missing, so no game ever saw
    /// a confirmation and both froze at their first style change (2026-12-22 test). <see cref="AfterReceive"/> is
    /// the safety net: should the confirmation still not come (a player whose game cannot show the change), the
    /// change goes on after <see cref="WaitLimitMs"/> instead of keeping the world stopped.
    ///
    /// Resources: on PSP each player loaded their styles into memory of their own (0x089979E0: net id 0, 1, 2 ->
    /// groups 0x14B4, 0x1518, 0x157C). The PC puts everyone's into group 0x13EC (0x14027AFC0, and inlined in the loader
    /// sub_14027BF20), and starting or ending a style ends every effect of that group and frees its files: one player's
    /// style change took away the effects and moves of the other's style, and a change could wait on effects the other
    /// kept using. Separate groups are no answer on PC: the HD textures are found by file name alone
    /// (sub_1405279E0), so freeing one of two copies of a file would take the other's textures. Instead the files stay
    /// shared and are simply kept: while anyone else in the match uses a style, the group the game ends and frees is
    /// one that is always empty (<see cref="StyleRules.EmptyGroup"/>). All styles together fit into the pool
    /// (<see cref="ResourceRoom"/>), and once nobody else uses one, the next change cleans up as usual.
    /// </summary>
    public static unsafe class StyleSync
    {
        /// <summary>[Arena] KeepStyleResources: a style change leaves the files of the other players' styles loaded.</summary>
        public static bool KeepResources = true;

        /// <summary>[Arena] StyleWaitMs: how long a style change waits for the others' confirmation.</summary>
        public static int WaitLimitMs = 1500;

        public static bool Installed { get; private set; }

        private const long RvaNetInfo = 0x10FA0550;     // +4 players in the match, +8 my number
        private const long RvaGroupGetter = 0x27AFC0;   // sub_14027AFC0(net id): "mov eax, 0x13EC; ret"
        private const long RvaStyleLoader = 0x27BF20;   // sub_14027BF20(style, class, kind, flag, net id, ...)

        // player and manager fields (PSP offsets in PlayerSync)
        private const int Token = 0x744;                // the style's token (style table byte 7; PSP +0x5FC)
        private const int ManagerLocalPlayer = 0x118, ManagerTokens = 0x1C8;
        private const int SlotTokens = PlayerSync.BlockOffset + 0x88;

        private struct Site
        {
            public readonly long Rva;
            public readonly string Bytes;
            public Site(long rva, string bytes) { Rva = rva; Bytes = bytes; }
        }

        // sub_14027BF20's "mov ecx, 0x13EC" where it ends and frees the group; where it loads, the group stays 0x13EC.
        private static readonly Site[] LoaderSites =
        {
            new Site(0x27BF52, "B9 EC 13 00 00"),       // the "group still busy" check
            new Site(0x27BF5C, "B9 EC 13 00 00"),       // ending its effects, or freeing it
        };

        private static int* _groups;   // int[6]: the group a style change of each net id ends and frees (the patched getter's answer)
        private static int* _current;  // the same for the loader call in progress
        private static bool _kept;
        private static readonly StyleRules.Wait Waiting = new StyleRules.Wait();
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        private static byte _confirmedToken;
        private static long _confirmedAtMs = -1;

        public static void Install()
        {
            // Everything is checked before anything is patched.
            Verify(0x27AFC0, "B8 EC 13 00 00 C3");          // RvaGroupGetter
            Verify(0x27BF20, "40 53 55 56 57 48 83 EC 48"); // RvaStyleLoader
            foreach (Site s in LoaderSites) Verify(s.Rva, s.Bytes);

            _groups = (int*)CodePatch.AllocateCode(new byte[4 * NetLib.MaxSlots]);
            _current = (int*)CodePatch.AllocateCode(new byte[8]);
            *_current = StyleRules.SharedGroup;
            for (int id = 0; id < NetLib.MaxSlots; id++) _groups[id] = StyleRules.SharedGroup;

            long netGame = Native.Rva(NetPlayers.RvaNetGameFlag).ToInt64();
            long groups = new IntPtr(_groups).ToInt64();
            long current = new IntPtr(_current).ToInt64();
            long getter = Native.Rva(RvaGroupGetter).ToInt64();

            // the getter: the shared group outside network games, else the table. Its callers end effects with it or look
            // files up; a lookup that finds nothing in the named group goes on to all the others.
            CodePatch.Install("style resource group by player (PSP 0x089979E0)", RvaGroupGetter, Hex("B8 EC 13 00 00 C3"), cave =>
            {
                var b = new List<byte>();
                b.AddRange(Hex("0F B6 C1"));                                        // movzx eax, cl
                b.AddRange(Hex("49 BA")); b.AddRange(BitConverter.GetBytes(netGame)); // mov r10, &network-game flag
                b.AddRange(Hex("41 83 3A 00"));                                     // cmp dword [r10], 0
                b.AddRange(Hex("74 14"));                                           // je shared
                b.AddRange(Hex("83 F8 06"));                                        // cmp eax, 6
                b.AddRange(Hex("73 0F"));                                           // jae shared
                b.AddRange(Hex("49 BA")); b.AddRange(BitConverter.GetBytes(groups)); // mov r10, &groups
                b.AddRange(Hex("41 8B 04 82"));                                     // mov eax, [r10 + rax*4]
                b.AddRange(Hex("C3"));                                              // ret
                b.AddRange(Hex("B8 EC 13 00 00"));                                  // shared: mov eax, 0x13EC
                b.AddRange(Hex("C3"));                                              // ret
                return b.ToArray();
            });

            // the loader's entry: the group for the player it loads for (its 5th argument, the net id)
            CodePatch.Install("style loader: which group to end", RvaStyleLoader, Hex("40 53 55 56 57 48 83 EC 48"), cave =>
            {
                var b = new List<byte>();
                b.AddRange(Hex("51"));                                              // push rcx
                b.AddRange(Hex("8B 4C 24 30"));                                     // mov ecx, [rsp+0x30] (net id)
                b.Add(0xE8); b.AddRange(BitConverter.GetBytes(CodePatch.Rel32(cave + 10, getter))); // call the getter
                b.AddRange(Hex("59"));                                              // pop rcx
                b.AddRange(Hex("49 BB")); b.AddRange(BitConverter.GetBytes(current)); // mov r11, &current
                b.AddRange(Hex("41 89 03"));                                        // mov [r11], eax
                b.AddRange(Hex("40 53 55 56 57 48 83 EC 48"));                      // the original prologue
                return b.ToArray();
            });

            // a helper that loads the current group into ecx, called where the loader had the constant
            long stub = CodePatch.AllocateCode(new byte[16]);
            var code = new List<byte>();
            code.AddRange(Hex("8B 0D")); code.AddRange(BitConverter.GetBytes(CodePatch.Rel32(stub + 6, current)));  // mov ecx, [current]
            code.Add(0xC3);                                                                                         // ret
            byte[] stubCode = code.ToArray();
            for (int i = 0; i < stubCode.Length; i++) ((byte*)stub)[i] = stubCode[i];
            Native.FlushInstructionCache(Native.GetCurrentProcess(), new IntPtr(stub), new UIntPtr((uint)stubCode.Length));

            foreach (Site s in LoaderSites)
            {
                byte[] want = Hex(s.Bytes);
                byte[] call = CodePatch.CallTo(Native.Rva(s.Rva).ToInt64(), stub, want.Length);
                CodePatch.Replace("style loader group at 0x" + s.Rva.ToString("X"), s.Rva, want, call);
            }
            Installed = true;
        }

        private const int State = 0x304, ActiveToken = 0x745, StyleChange = 0x19;

        /// <summary>
        /// Game thread, every match frame: for each player, whether a style change of theirs may clean up the shared
        /// files (nobody else uses a style) or leaves them.
        /// </summary>
        public static void KeepOthersStyles()
        {
            if (_groups == null) return;
            int users = 0;
            GameState.ForEachPlayer(p =>
            {
                if (p.Dying || p.NetId >= NetLib.MaxSlots) return;
                byte* pl = (byte*)p.Address;
                if (pl[Token] != 0 || pl[ActiveToken] != 0 || *(int*)(pl + State) == StyleChange) users |= 1 << p.NetId;
            });
            bool room = KeepResources && ResourceRoom.Has(ResourceRoom.StylePool, ResourceRoom.StyleBytes);
            bool kept = false;
            for (int id = 0; id < NetLib.MaxSlots; id++)
            {
                _groups[id] = StyleRules.GroupToEnd(id, users, room);
                kept |= _groups[id] != StyleRules.SharedGroup;
            }
            if (kept && !_kept) Log.Info("StyleSync: a player uses a Command Style; its files stay while others change theirs");
            _kept = kept;
        }

        /// <summary>The match is over: everything as the PC has it.</summary>
        public static void Reset()
        {
            if (_groups == null) return;
            for (int id = 0; id < NetLib.MaxSlots; id++) _groups[id] = StyleRules.SharedGroup;
            _kept = false;
        }

        /// <summary>
        /// Game thread, every match frame, after the others' buffers were copied in and before the game's update:
        /// lets a local style change go on once the others had <see cref="WaitLimitMs"/> to confirm it.
        /// </summary>
        public static void AfterReceive()
        {
            byte* manager = NetPlayers.Manager;
            byte* local = manager == null ? null : *(byte**)(manager + ManagerLocalPlayer);
            if (local == null || local[PlayerSync.Kind] != 3) { Waiting.Reset(); return; }
            int number = local[PlayerSync.Number];
            int players = ((byte*)Native.Rva(RvaNetInfo))[4];
            if (number >= 6 || players < 2) { Waiting.Reset(); return; }

            byte token = local[Token];
            byte agreed = manager[ManagerTokens + number];
            long now = Clock.ElapsedMilliseconds;
            long since = Waiting.Token == token ? Waiting.SinceMs : -1;
            bool forcing = Waiting.Forcing && Waiting.Token == token;
            if (!StyleRules.ShouldForce(Waiting, token, agreed, now, WaitLimitMs))
            {
                if (since >= 0 && Waiting.SinceMs < 0 && (token != _confirmedToken || now - _confirmedAtMs > 5000))
                {
                    _confirmedToken = token;
                    _confirmedAtMs = now;
                    Log.Info("StyleSync: the others confirmed the local style change (token " + token + ") after " + (now - since) + " ms");
                }
                return;
            }
            int live = 0;
            for (int i = 1; i < players && i < NetLib.MaxSlots; i++)
            {
                byte* slot = NetLib.SlotA(i);
                if (slot[0x01] != 5) continue; // only players in the match count (sub_140353B40)
                slot[SlotTokens + number] = token;
                live++;
            }
            if (!forcing)
                Log.Warn("StyleSync: no confirmation of the local style change (token " + token + ", " + live + " other player(s)) within " +
                         WaitLimitMs + " ms; it goes on without it");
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

    /// <summary>Decisions of <see cref="StyleSync"/> that need no game memory: unit-tested (tests/StyleTests.cs).</summary>
    public static class StyleRules
    {
        public const int SharedGroup = 0x13EC;

        /// <summary>A group of the same pool that the game never uses, so there is nothing in it to end or free.</summary>
        public const int EmptyGroup = 0x13ED;

        /// <summary>
        /// The group a style change of net id <paramref name="netId"/> ends and frees: the shared one, or the empty one
        /// while any other player uses a style (<paramref name="users"/>: a bit per net id) and there is
        /// <paramref name="room"/> to keep the files.
        /// </summary>
        public static int GroupToEnd(int netId, int users, bool room)
        {
            return room && (users & ~(1 << netId)) != 0 ? EmptyGroup : SharedGroup;
        }

        /// <summary>The watch on one style token.</summary>
        public sealed class Wait
        {
            public byte Token;
            public long SinceMs = -1;   // since when the token has been waiting (-1: not waiting)
            public bool Forcing;        // the wait ran out: confirm this token until it changes

            public void Reset() { Token = 0; SinceMs = -1; Forcing = false; }
        }

        /// <summary>
        /// True while the local style change with <paramref name="token"/> should be confirmed for the others:
        /// from <paramref name="limitMs"/> after it started waiting (the arena's agreement differs from it) until
        /// the token changes. Token 0 (no style) never waits.
        /// </summary>
        public static bool ShouldForce(Wait w, byte token, byte agreed, long nowMs, int limitMs)
        {
            if (token != w.Token) { w.Token = token; w.SinceMs = -1; w.Forcing = false; }
            if (token == 0) return false;
            if (w.Forcing) return true;
            if (agreed == token) { w.SinceMs = -1; return false; }
            if (w.SinceMs < 0) { w.SinceMs = nowMs; return false; }
            if (nowMs - w.SinceMs < limitMs) return false;
            w.Forcing = true;
            return true;
        }
    }
}
