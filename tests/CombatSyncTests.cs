using System;
using System.Runtime.InteropServices;
using MirageNet.Core;
using MirageNet.Game;

/// <summary>
/// What a player's fight looks like to the others: health, attack data, targets, group commands, calls for help and
/// revive presses on fake game memory, how evenly a moving player is followed, and the resources both need.
/// </summary>
internal static unsafe class CombatSyncTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    /// <summary>Zeroed fake game memory, freed together.</summary>
    private sealed class Memory : IDisposable
    {
        private readonly System.Collections.Generic.List<IntPtr> _blocks = new System.Collections.Generic.List<IntPtr>();

        public byte* Take(int size)
        {
            IntPtr p = Marshal.AllocHGlobal(size);
            _blocks.Add(p);
            for (int i = 0; i < size; i++) ((byte*)p)[i] = 0;
            return (byte*)p;
        }

        /// <summary>A player with a transform, a model and the shared manager.</summary>
        public byte* Player(byte kind, byte number, byte* manager)
        {
            byte* pl = Take(0x800);
            *(int*)(pl + 0x28) = 1; // a player object
            *(uint*)(pl + 0x318) = kind == 3 ? 0x80000000u : 0xC0000000u;
            pl[PlayerSync.Kind] = kind;
            pl[PlayerSync.Number] = number;
            *(byte**)(pl + 0x80) = Take(0x200);
            *(byte**)(pl + 0x70) = Take(0x100);
            *(byte**)(pl + 0x360) = manager;
            return pl;
        }

        public void Dispose() { foreach (IntPtr p in _blocks) Marshal.FreeHGlobal(p); }
    }

    private static byte[] Copy(byte* slot)
    {
        var b = new byte[0x400];
        for (int i = 0; i < b.Length; i++) b[i] = slot[i];
        return b;
    }

    /// <summary>Runs <paramref name="test"/> with the game routines Pack uses replaced, and puts them back.</summary>
    private static void WithGame(Func<int, IntPtr> find, Func<IntPtr, int> strength, Action test)
    {
        Func<int, IntPtr> savedFind = PlayerSync.FindObject;
        Func<IntPtr, int> savedStrength = PlayerSync.AttackStrength;
        PlayerSync.FindObject = find;
        PlayerSync.AttackStrength = strength;
        try { test(); }
        finally { PlayerSync.FindObject = savedFind; PlayerSync.AttackStrength = savedStrength; }
    }

    /// <summary>Every combat field leaves the player's object and lands where the game's network handlers read it.</summary>
    public static void CombatFieldsAreSent()
    {
        using (var m = new Memory())
        {
            byte* manager = m.Take(0x400), slot = m.Take(0x404);
            byte* pl = m.Player(3, 1, manager);
            *(short*)(pl + 0x4A0) = 73; *(short*)(pl + 0x4A2) = 120;      // health
            *(ushort*)(pl + 0x1C4) = 0x149;                              // offers to be helped up
            *(ushort*)(pl + 0x696) = 0x21;
            *(short*)(pl + 0x5D4) = 150; *(ushort*)(pl + 0x5D6) = 7; *(short*)(pl + 0x5D8) = -4; *(uint*)(pl + 0x5DC) = 9;
            *(uint*)(pl + 0x600) = 0x10000123;                           // what a spell flies at
            *(uint*)(pl + 0x548) = 0x10000456;                           // what is ridden
            *(ushort*)(pl + 0x5A8) = 0x2C1;                              // the swing's attack data
            pl[0x638] = 3; pl[0x639] = 0x6C;                             // third projectile, a thrown keyblade
            *(ushort*)(pl + 0x6E4) = 5;
            WithGame(h => IntPtr.Zero, p => 42, () =>
            {
                Check(PlayerSync.Pack(pl, slot), "pack refused a match player");
                Check(*(short*)(slot + 0xBA) == 73 && *(short*)(slot + 0xBC) == 120, "health");
                Check(slot[0xBE] == 42, "attack strength");
                Check(*(ushort*)(slot + 0xE0) == 0x149, "reaction");
                Check(slot[0xE3] == 0x21, "+0xE3");
                Check(*(short*)(slot + 0x10A) == 150 && *(short*)(slot + 0x10C) == -4 && slot[0x10E] == 7 && slot[0x10F] == 9, "attack values");
                Check(*(uint*)(slot + 0x114) == 0x10000123, "spell target");
                Check(*(ushort*)(slot + 0x118) == 0x2C1 && slot[0x11A] == 3 && slot[0x11B] == 0x6C, "attack and projectiles");
                Check(slot[0x13F] == 5, "+0x13F");
                *(int*)(pl + 0x304) = 0x1E;
                Check(PlayerSync.Pack(pl, slot) && *(uint*)(slot + 0x114) == 0x10000456, "in state 0x1E the ridden object goes out instead");
            });
        }
    }

    /// <summary>A target that is a player goes out as its number: its handle means nothing to another game.</summary>
    public static void TargetsGoOutAsPlayerNumbers()
    {
        using (var m = new Memory())
        {
            byte* manager = m.Take(0x400), slot = m.Take(0x404);
            byte* pl = m.Player(3, 0, manager), ally = m.Player(4, 1, manager), other = m.Player(4, 2, manager), enemy = m.Take(0x800);
            *(int*)(enemy + 0x28) = 2;
            enemy[PlayerSync.Number] = 4;
            Func<int, IntPtr> find = h => (IntPtr)(h == 0x11 ? ally : h == 0x22 ? other : h == 0x33 ? enemy : null);
            WithGame(find, p => 0, () =>
            {
                *(int*)(pl + 0x464) = 0x33;
                PlayerSync.Pack(pl, slot);
                Check(slot[0x13E] == 0xFF && (*(uint*)(pl + 0x320) & 0x20000000) == 0, "an enemy is not a player target");
                *(int*)(pl + 0x464) = 0x11;
                PlayerSync.Pack(pl, slot);
                Check(slot[0x13E] == 1 && (*(uint*)(pl + 0x320) & 0x20000000) != 0, "locked onto player 1");
                PlayerSync.Pack(pl, slot);
                Check((*(uint*)(slot + 0xD0) & 0x20000000) != 0, "and the flag for it goes out with the next frame");
                *(int*)(pl + 0x46C) = 0x22;                   // the target of the current action, e.g. who is helped up
                PlayerSync.Pack(pl, slot);
                Check(slot[0x13E] == 2, "the action's own target counts more");
                *(int*)(pl + 0x304) = 0x1E;
                PlayerSync.Pack(pl, slot);
                Check(slot[0x13E] == 1, "except in state 0x1E");
                *(int*)(pl + 0x464) = 0x99; *(int*)(pl + 0x304) = 0; *(int*)(pl + 0x46C) = 0;
                PlayerSync.Pack(pl, slot);
                Check(slot[0x13E] == 0xFF && (*(uint*)(pl + 0x320) & 0x20000000) == 0, "a target that is gone is no target");
            });
        }
    }

    /// <summary>The group command as its owner's game has it, from which the others make their copy and offer to join.</summary>
    public static void GroupCommandsAreSent()
    {
        using (var m = new Memory())
        {
            byte* manager = m.Take(0x400), slot = m.Take(0x404), limit = m.Take(0xA0);
            byte* pl = m.Player(3, 1, manager);
            WithGame(null, null, () =>
            {
                Check(PlayerSync.Pack(pl, slot), "pack");
                Check(*(ushort*)(slot + 0x128) == 0 && slot[0x12A] == 0xFF && slot[0x12B] == 0, "no group command");
                *(byte**)(manager + 0x1B8) = limit;
                float* centre = (float*)limit;
                centre[0] = 1.5f; centre[1] = -2f; centre[2] = 30.25f; centre[3] = 0.5f;
                *(ushort*)(limit + 0x90) = 0xDF;                      // Trinity Limit
                limit[0x92] = 2; limit[0x93] = 1;                     // waiting for others, one lined up
                limit[0x94] = 0; limit[0x95] = 1; limit[0x96] = 3;
                limit[0x9B] = 1;                                      // started by player 1
                slot[0x134] = 0x77;                                   // written by the game itself: a member's position
                Check(PlayerSync.Pack(pl, slot), "pack");
                Check(*(short*)(slot + 0x120) == 150 && *(short*)(slot + 0x122) == -200 && *(short*)(slot + 0x124) == 3025 && *(short*)(slot + 0x126) == 50, "place");
                Check(*(ushort*)(slot + 0x128) == 0xDF && slot[0x12A] == 1 && slot[0x12B] == 2 && slot[0x12C] == 1, "command, owner, phase, lined up");
                Check(slot[0x12D] == 0 && slot[0x12E] == 1 && slot[0x12F] == 3, "members");
                Check(slot[0x134] == 0x77, "the positions are the game's to write");
                byte[] sent = Copy(slot);
                sent[0x01] = 5; sent[0x9A] = 1; sent[0x13E] = 0xFF;
                Check(PlayerSync.AcceptMatchBuffer(sent) && sent[0x128] == 0xDF && sent[0x12A] == 1 && sent[0x12F] == 3, "and it arrives unchanged");
            });
        }
    }

    /// <summary>Health and the offer to be helped up on the receiving side, with values no game sends kept out.</summary>
    public static void HealthAndHelpArrive()
    {
        using (var m = new Memory())
        {
            byte* manager = m.Take(0x400), slot = m.Take(0x404);
            byte* pl = m.Player(4, 1, manager);
            *(short*)(pl + 0x4A0) = 100; *(short*)(pl + 0x4A2) = 100;    // as the game creates players
            slot[0x01] = 5; slot[0x9A] = 1; slot[0x9B] = 4; slot[0x13E] = 0xFF;
            Check(PlayerSync.Unpack(pl, slot, 1f, 0) && *(short*)(pl + 0x4A0) == 100 && *(short*)(pl + 0x4A2) == 100, "nothing sent yet: unchanged");
            *(short*)(slot + 0xBA) = 35; *(short*)(slot + 0xBC) = 140;
            Check(PlayerSync.Unpack(pl, slot, 1f, 0) && *(short*)(pl + 0x4A0) == 35 && *(short*)(pl + 0x4A2) == 140, "health arrives");
            *(short*)(slot + 0xBA) = 999;
            Check(PlayerSync.Unpack(pl, slot, 1f, 0) && *(short*)(pl + 0x4A0) == 140, "never more than the maximum");
            *(short*)(slot + 0xBA) = -5;
            Check(PlayerSync.Unpack(pl, slot, 1f, 0) && *(short*)(pl + 0x4A0) == 0, "never below 0");

            Check(!PlayerSync.CalledForHelp, "nobody called for help yet");
            *(ushort*)(slot + 0xE0) = 0x149;
            Check(PlayerSync.Unpack(pl, slot, 1f, 0) && PlayerSync.CalledForHelp, "the call for help is noticed");
            Check(*(ushort*)(pl + 0x1C4) == 0x149 && *(float*)(pl + 0x1C0) == 9f, "the player offers to be helped up");
            Check(PlayerSync.Unpack(pl, slot, 1f, 0) && !PlayerSync.CalledForHelp && *(ushort*)(pl + 0x1C4) == 0x149, "once, while the offer stays");
            *(ushort*)(slot + 0xE0) = 0;
            Check(PlayerSync.Unpack(pl, slot, 1f, 0) && *(ushort*)(pl + 0x1C4) == 0 && *(float*)(pl + 0x1C0) == 0f, "the offer ends");
            foreach (ushort odd in new ushort[] { 1, 0x148, 0x14A, 0xFFFF })
            {
                *(ushort*)(slot + 0xE0) = odd;
                Check(PlayerSync.Unpack(pl, slot, 1f, 0) && *(ushort*)(pl + 0x1C4) == 0 && !PlayerSync.CalledForHelp, "command " + odd.ToString("X") + " is not offered");
            }
        }
    }

    /// <summary>Received commands, attacks and group commands outside the game's tables never reach it.</summary>
    public static void BadCombatValuesAreCleaned()
    {
        var buffer = new byte[0x400];
        buffer[0x01] = 5; buffer[0x9A] = 1; buffer[0x9B] = 4; buffer[0x13E] = 0xFF; buffer[0x44] = 3;
        Action<int, int> put16 = (o, v) => { buffer[o] = (byte)v; buffer[o + 1] = (byte)(v >> 8); };
        Func<int, int> get16 = o => buffer[o] | buffer[o + 1] << 8;

        put16(0xDC, 0x27A); put16(0x118, 888); buffer[0x11A] = 2; buffer[0x11B] = 9; put16(0x128, 0x142); buffer[0x12A] = 5; buffer[0x12B] = 3;
        Check(PlayerSync.AcceptMatchBuffer(buffer), "the last rows of the tables");
        Check(get16(0xDC) == 0x27A && get16(0x118) == 888 && buffer[0x11B] == 9 && get16(0x128) == 0x142 && buffer[0x12B] == 3, "pass unchanged");

        put16(0xDC, 0x27B);
        Check(PlayerSync.AcceptMatchBuffer(buffer) && get16(0xDC) == 0, "a command outside the table is none, but the buffer still counts");
        put16(0x118, 889);
        Check(PlayerSync.AcceptMatchBuffer(buffer) && get16(0x118) == 0 && buffer[0x11B] == 0, "an attack outside the table is dropped with its projectile");
        buffer[0x11B] = 151;
        Check(PlayerSync.AcceptMatchBuffer(buffer) && buffer[0x11B] == 151, "the last kind of projectile");
        buffer[0x11B] = 152;
        Check(PlayerSync.AcceptMatchBuffer(buffer) && buffer[0x11B] == 0, "a kind outside the table is none");
        buffer[0x12A] = 6;
        Check(PlayerSync.AcceptMatchBuffer(buffer) && get16(0x128) == 0 && buffer[0x12A] == 0xFF && buffer[0x12B] == 0, "a group command needs an owner");
        foreach (int id in new[] { 1, 0xDC, 0xE0, 0x141, 0x8000 })
        {
            put16(0x128, id); buffer[0x12A] = 1; buffer[0x12F] = 1;
            Check(PlayerSync.AcceptMatchBuffer(buffer) && get16(0x128) == 0 && buffer[0x12F] == 0, "0x" + id.ToString("X") + " is not a group command");
        }
        foreach (int id in new[] { 0xDD, 0xDE, 0xDF, 0x142 })
        {
            put16(0x128, id); buffer[0x12A] = 0;
            Check(PlayerSync.AcceptMatchBuffer(buffer) && get16(0x128) == id, "0x" + id.ToString("X") + " is one");
        }
        Check(buffer[0x44] == 3, "the match's phase is never touched");

        buffer[0x01] = 4; put16(0x118, 0xFFFF); put16(0xDC, 0xFFFF);
        Check(PlayerSync.AcceptMatchBuffer(buffer) && get16(0x118) == 0xFFFF && get16(0xDC) == 0xFFFF, "in the lobby handshake these bytes are deck data");
    }

    /// <summary>Every press to help an ally up counts once, however frames and packets fall together.</summary>
    public static void RevivePressesCountOnce()
    {
        Func<int, int, byte[]> frame = (state, presses) =>
        {
            var b = new byte[0x400];
            b[0x01] = 5; b[0xC4] = (byte)state; b[0xE2] = (byte)presses;
            return b;
        };
        Check(PlayerSync.Presses(frame(0x13, 1)) == 1, "a press");
        Check(PlayerSync.Presses(frame(PlayerSync.FallenState, 60)) == 0, "a fallen player's gauge is not a press");
        byte[] deck = frame(0x13, 9);
        deck[0x01] = 4;
        Check(PlayerSync.Presses(deck) == 0 && PlayerSync.Presses(null) == 0, "nor is deck data");

        byte[] next = frame(0x13, 0);
        PlayerSync.CarryPresses(frame(0x13, 1), next);
        Check(next[0xE2] == 1, "the press of a frame that was never sent moves on");
        PlayerSync.CarryPresses(frame(0x13, 1), next);
        Check(next[0xE2] == 2, "and adds up");
        PlayerSync.CarryPresses(null, next);
        Check(next[0xE2] == 2, "nothing waiting");
        byte[] fallen = frame(PlayerSync.FallenState, 40);
        PlayerSync.CarryPresses(frame(0x13, 1), fallen);
        Check(fallen[0xE2] == 40, "a gauge is left alone");
        byte[] many = frame(0x13, 250);
        PlayerSync.CarryPresses(frame(0x13, 20), many);
        Check(many[0xE2] == 255, "no wrap-around");
    }

    /// <summary>
    /// The game's mover (sub_14026FF90) in one dimension, fed the way MirageNet feeds it: a player running at a steady
    /// speed must be followed steadily, whether packets come every frame, every other frame or unevenly.
    /// </summary>
    public static void MovingPlayersAreFollowedEvenly()
    {
        int[][] patterns = { new[] { 1 }, new[] { 2 }, new[] { 1, 2, 1, 1, 2 }, new[] { 1, 1, 1, 3 }, new[] { 3 } };
        foreach (int[] pattern in patterns)
        {
            var gaps = new float[32];
            int count = 0, at = 0, step = 0, wait = 0, since = 0;
            float speed = 0.2f, real = 0f, target = 0f, shown = 0f, velocity = 0f, slowest = float.MaxValue, fastest = 0f, behind = 0f;
            for (int f = 0; f < 600; f++)
            {
                real += speed;
                since++;
                if (wait-- <= 0)
                {
                    wait = pattern[step++ % pattern.Length] - 1;
                    gaps[at] = since; at = (at + 1) % gaps.Length; count = Math.Min(count + 1, gaps.Length);
                    since = 0;
                    target = real + speed;   // position + velocity, as the reader sets it
                }
                float budget = PlayerSync.MoveSmoothing(gaps, count);
                shown += velocity;
                velocity = (target - shown) * (budget <= 1f ? 1f : budget >= 8f ? 0.125f : 1f / budget);
                if (f < 100) continue;
                slowest = Math.Min(slowest, velocity); fastest = Math.Max(fastest, velocity); behind = Math.Max(behind, real - shown);
            }
            string what = "packets every " + string.Join(",", Array.ConvertAll(pattern, x => x.ToString())) + " frame(s): ";
            Check(behind < speed * 5, what + "the player trails " + (behind / speed).ToString("0.0") + " frames");
            Check(slowest > speed * 0.4f && fastest < speed * 1.75f, what + "speed varies from " + (slowest / speed).ToString("0.00") + " to " + (fastest / speed).ToString("0.00"));
            if (pattern.Length == 1 && pattern[0] == 1)
                Check(Math.Abs(slowest - speed) < 1e-3f && Math.Abs(fastest - speed) < 1e-3f, "with a packet every frame the motion is exact");
        }
        Check(PlayerSync.MoveSmoothing(null, 0) == 1f && PlayerSync.MoveSmoothing(new float[4], 0) == 1f, "nothing known yet");
        var hitch = new float[32];
        for (int i = 0; i < 32; i++) hitch[i] = 1f;
        hitch[7] = 40f;
        Check(PlayerSync.MoveSmoothing(hitch, 32) == 1f, "one hitch does not slow what follows");
        for (int i = 0; i < 32; i++) hitch[i] = 50f;
        Check(PlayerSync.MoveSmoothing(hitch, 32) == 6f, "but never more than 6 frames");
    }

    /// <summary>A remote player only ever holds a keyblade whose model is loaded here.</summary>
    public static void KeybladesWaitForTheirModel()
    {
        Func<int, bool> none = id => false, all = id => true;
        Check(KeybladeModels.Choose(47, 0, 5, none) == 5, "not loaded, empty hands: the local player's keyblade");
        Check(KeybladeModels.Choose(47, 12, 5, none) == 12, "not loaded: keep the one in hand");
        Check(KeybladeModels.Choose(47, 12, 5, all) == 47, "loaded: their own");
        Check(KeybladeModels.Choose(47, 47, 5, none) == 47, "already in hand");
        Check(KeybladeModels.Choose(0, 12, 5, all) == 12 && KeybladeModels.Choose(0, 0, 5, all) == 5, "no keyblade sent");
        Check(KeybladeModels.Choose(200, 0, 5, all) == 5 && KeybladeModels.Choose(KeybladeModels.LastWeapon + 1, 9, 5, all) == 9, "ids outside the table are never asked for");
        int asked = 0;
        KeybladeModels.Choose(3, 3, 5, id => { asked++; return true; });
        Check(asked == 0, "a keyblade already in hand needs no lookup");
    }

    /// <summary>
    /// Where keyblades are loaded in the lobby: the local player's own change always gets an empty group behind all
    /// others, once per change however many frames it loads, until the room is used up.
    /// </summary>
    public static void KeybladesNeverGetInEachOthersWay()
    {
        const int first = ResourceRoom.KeybladeGroup, last = ResourceRoom.LastKeybladeGroup, game = KeybladeGroups.Game;
        var g = new KeybladeGroups();
        Check(g.ForOwnChange(false, game, false) == game, "alone, or without room, the game does it its own way");
        int offered = g.ForOwnChange(false, game, true);
        Check(offered == first + 1, "with others there: behind their keyblades");
        Check(g.ForOthers() == first && g.Loads == 1, "another player's keyblade");
        for (int frame = 0; frame < 30; frame++) offered = g.ForOwnChange(true, offered, true);
        Check(offered == first + 2 && g.Last == first + 1 && g.Loads == 2, "one change takes one group, not one per frame (last 0x" + g.Last.ToString("X") + ", " + g.Loads + " loads)");
        offered = g.ForOwnChange(false, offered, true);
        Check(offered == first + 2 && g.ForOthers() == first + 1, "the next one of another player goes behind mine");
        offered = g.ForOwnChange(true, game, true);
        Check(g.Last == first + 1 && offered == first + 2, "a change in the game's own group takes none of ours");
        offered = g.ForOwnChange(false, offered, true);

        var used = new System.Collections.Generic.HashSet<int> { first, first + 1 };
        while (!g.Full)
        {
            Check(offered > g.Last && offered <= last && used.Add(offered), "an empty group behind all others: 0x" + offered.ToString("X"));
            offered = g.ForOwnChange(true, offered, true);
            offered = g.ForOwnChange(false, offered, true);
        }
        Check(offered == game && g.Loads == KeybladeGroups.Most, "and the game's own once the room is used up");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetSizeFn(uint pool, long bytes);

    /// <summary>The machine code that sets the pools' sizes, run on tables of its own.</summary>
    public static void ResourcePoolsAreSetAside()
    {
        using (var m = new Memory())
        {
            long* sizes = (long*)m.Take(8 * 20), bases = (long*)m.Take(8 * 20);
            byte* world = m.Take(16);
            byte[] code = ResourceRoom.SetSizeCode((long)sizes, (long)world);
            IntPtr at = Native.VirtualAlloc(IntPtr.Zero, new UIntPtr(4096), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_EXECUTE_READWRITE);
            Marshal.Copy(code, 0, at, code.Length);
            var set = (SetSizeFn)Marshal.GetDelegateForFunctionPointer(at, typeof(SetSizeFn));

            world[0] = 3;                                       // another world: exactly what the game asked for
            set(3, 0x300000); set(4, 0x180000); set(16, 0x1000); set(17, 0x1234); set(0xFFFFFFFF, 0x1234);
            Check(sizes[3] == 0x300000 && sizes[4] == 0x180000 && sizes[16] == 0x1000, "the game's own sizes");
            for (int i = 0; i < 20; i++) Check(i == 3 || i == 4 || i == 16 || sizes[i] == 0, "pool " + i + " changed in another world");

            for (int i = 0; i < 20; i++) sizes[i] = 0;
            world[0] = 0x0F;                                    // the Mirage Arena
            set(3, 0x300000);
            Check(sizes[3] == ResourceRoom.StyleBytes && sizes[5] == 0 && sizes[6] == 0, "room for everyone's styles");
            set(4, 0x180000);
            Check(sizes[4] == 0x180000 && sizes[5] == ResourceRoom.KeybladeBytes && sizes[6] == ResourceRoom.CharacterBytes, "keyblades and characters");
            set(17, 0x1234);
            foreach (int i in new[] { 0, 1, 2, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19 }) Check(sizes[i] == 0, "pool " + i + " must stay as it is");

            Check(!ResourceRoom.Fits(bases, sizes, 5, ResourceRoom.KeybladeBytes), "not usable before the map's memory is laid out");
            long end = 0x10000;
            for (int i = 0; i < 17; i++) { bases[i] = end; end += sizes[i]; }
            Check(ResourceRoom.Fits(bases, sizes, 5, ResourceRoom.KeybladeBytes) && ResourceRoom.Fits(bases, sizes, 3, ResourceRoom.StyleBytes), "laid out");
            Check(!ResourceRoom.Fits(bases, sizes, 7, 0x1000), "a pool nobody set aside");
            bases[6] = bases[5] + 0x1000;
            Check(!ResourceRoom.Fits(bases, sizes, 5, ResourceRoom.KeybladeBytes), "a size without the room behind it");
            Native.VirtualFree(at, UIntPtr.Zero, Native.MEM_RELEASE);
        }
        long total = ResourceRoom.StyleBytes + ResourceRoom.KeybladeBytes + ResourceRoom.CharacterBytes;
        Check(total < 16 << 20, "a small part of the 100 MB that are free there");
        Check(ResourceRoom.KeybladeGroup >= 0x145A && ResourceRoom.KeybladeGroup < 0x1464, "the keyblades' group is in pool 5");
        Check(ResourceRoom.CharacterGroup >= 0x1464 && ResourceRoom.CharacterGroup < 0x146E, "the characters' group is in pool 6");
    }
}
