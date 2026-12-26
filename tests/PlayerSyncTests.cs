using System;
using System.Runtime.InteropServices;
using MirageNet.Game;

/// <summary>
/// The restored PSP player sync on fake game memory: a local player packs into a buffer, a remote player unpacks
/// from it, and every field the PC network controller reads must come out right.
/// </summary>
internal static unsafe class PlayerSyncTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static byte* Alloc(int size)
    {
        IntPtr p = Marshal.AllocHGlobal(size);
        byte* b = (byte*)p;
        for (int i = 0; i < size; i++) b[i] = 0;
        return b;
    }

    private static bool Near(float a, float b) { return Math.Abs(a - b) < 0.011f; }

    public static void RoundTrip()
    {
        byte* local = Alloc(0x800), remote = Alloc(0x800), slot = Alloc(0x404);
        byte* transform = Alloc(0x200), motion = Alloc(0x80), weapon = Alloc(0x300), manager = Alloc(0x200);
        byte* remoteTransform = Alloc(0x200), gauge = Alloc(0x100), localModel = Alloc(0x100);

        // ---- local player in the online lobby (kind 1)
        *(uint*)(local + 0x318) = 0x80000000u | 0x2001u;
        local[PlayerSync.Kind] = 1;
        local[PlayerSync.Number] = 0xFF;
        *(ushort*)(local + 0x33C) = 1;                 // class 1 -> lobby code 4
        *(int*)(local + 0x1D8) = 0x1234;               // handle
        *(byte**)(local + 0x80) = transform;
        *(byte**)(local + 0x78) = motion;
        *(byte**)(local + 0x70) = localModel;
        *(uint*)(localModel + 0xB0) = 0xFF4060A0u;    // body colour
        *(byte**)(local + 0x378) = weapon;
        weapon[0x246] = 9;                             // keyblade id held by the weapon
        float* pos = (float*)(transform + 0x30); pos[0] = 12.34f; pos[1] = -5.6f; pos[2] = 78.9f;
        float* prev = (float*)(transform + 0x20); prev[0] = 12.0f; prev[1] = -5.6f; prev[2] = 78.5f;
        float* vel = (float*)(transform + 0xB0); vel[0] = 0.25f; vel[1] = 0f; vel[2] = -0.5f;
        *(float*)(local + 0x100) = 0.1f; *(float*)(local + 0x104) = -2.5f;   // rotation x, y
        *(float*)(local + 0x110) = 1f;                                       // scale
        *(float*)(local + 0x1A8) = 1.5f;                                     // motion speed
        *(int*)(local + 0x304) = 3;                                          // action state
        *(short*)(local + 0x310) = 2;
        *(short*)(local + 0x30A) = 7;                                        // motion counter
        *(short*)(local + 0x422) = 0x55;                                     // motion
        *(ushort*)(local + 0x34C) = 0x101; local[0x34E] = 4;                 // motion request
        *(float*)(motion + 0x3C) = 20f; *(float*)(motion + 0x50) = 0f;       // motion frame 20
        for (int i = 0; i < 6; i++) local[0x710 + i] = (byte)"Ventus"[i];

        Check(PlayerSync.Pack(local, slot), "pack refused a lobby player");
        Check(*(int*)(slot + 0x08) == 1, "sequence not bumped");
        Check(*(int*)(slot + 0x94) == 0x1234, "handle");
        Check(*(uint*)(slot + 0x0C) == 0xFF4060A0u, "the player's own body colour");
        Check(slot[0x9B] == 4, "class code " + slot[0x9B]);
        Check(slot[0x9C] == 9, "keyblade from the weapon");
        Check(*(short*)(slot + 0xF0) == 1234 && *(short*)(slot + 0xF2) == -560 && *(short*)(slot + 0xF4) == 7890, "position");
        Check(*(short*)(slot + 0xF8) == -25000, "rotation y " + *(short*)(slot + 0xF8));
        Check(*(short*)(slot + 0x102) == 25 && *(short*)(slot + 0x106) == -50, "velocity");
        Check(*(short*)(slot + 0x144) == 150, "motion speed");
        Check(*(short*)(slot + 0xE4) == 0x55 && *(short*)(slot + 0xE6) == 20, "motion and frame");
        Check(slot[0xC4] == 3 && slot[0xC5] == 2 && *(short*)(slot + 0x108) == 7, "state");
        Check(*(ushort*)(slot + 0xDC) == 0x101 && slot[0xDE] == 4, "motion request");
        Check(slot[0x10] == (byte)'V' && slot[0x15] == (byte)'s', "profile");
        Check(*(IntPtr*)(local + PlayerSync.StateBlock) == IntPtr.Zero, "a player without a number must not get a state block");
        Check(PlayerSync.Pack(local, slot) && *(int*)(slot + 0x08) == 2, "second frame");

        // ---- remote player fed from that buffer (kind 2)
        *(uint*)(remote + 0x318) = 0xC0000000u;
        remote[PlayerSync.Kind] = 2;
        remote[PlayerSync.NetId] = 1;
        remote[PlayerSync.Number] = 1;
        *(byte**)(remote + 0x80) = remoteTransform;
        *(byte**)(remote + 0x360) = manager;
        *(byte**)(remote + 0x70) = gauge;
        *(int*)(manager + 0x154) = 6;                  // lobby
        slot[0x132] = 0x42;

        Check(PlayerSync.Unpack(remote, slot, 2f, 0), "unpack refused a remote lobby player");
        Check(*(byte**)(remote + PlayerSync.StateBlock) == slot + PlayerSync.BlockOffset, "state block pointer");
        Check(*(float*)(remote + PlayerSync.Budget) == 2f, "frame budget");
        float* target = (float*)(remote + 0x760);
        Check(Near(target[0], 12.59f) && Near(target[1], -5.6f) && Near(target[2], 78.4f), "target = position + velocity");
        Check(Near(*(float*)(remote + 0x770), -2.5f), "target rotation");
        Check(*(ushort*)(remote + 0x34C) == 0x101 && remote[0x34E] == 4, "motion request");
        Check(*(ushort*)(remote + 0x33E) == 9, "keyblade id");
        Check(remote[0x710] == (byte)'V', "nickname");
        Check(*(uint*)(gauge + 0xB0) == 0xFF4060A0u, "the sender's body colour");
        Check(manager[0x1CC + 1] == 0x42, "manager byte");
        uint flags = *(uint*)(remote + 0x318);
        Check((flags & 0xC0000000u) == 0xC0000000u, "network/remote bits must survive");
        Check((flags & 0x2001u) == 0x2001u, "flags taken from the sender");
        Check((flags & 0x2u) == 0, "bit 1 only for states 0x1B/0x1C");
        Check((*(uint*)(remote + 0x190) & 0x20000u) != 0, "friendly in the lobby");
        Check(PlayerSync.Unpack(remote, slot, 2f, 0x1C) && (*(uint*)(remote + 0x318) & 2u) != 0, "bit 1 when the local player is busy");
        Check(*(float*)(remote + PlayerSync.Budget) == 2f, "the smoothing is set, not added up, so a player never trails further and further");

        // ---- refusals
        remote[PlayerSync.Kind] = 1;
        Check(!PlayerSync.Unpack(remote, slot, 1f, 0), "a local player must not be unpacked");
        local[PlayerSync.Kind] = 2;
        Check(!PlayerSync.Pack(local, slot), "a remote player must not pack");
        Check(PlayerSync.ToShort(1e9f) == short.MaxValue && PlayerSync.ToShort(-1e9f) == short.MinValue && PlayerSync.ToShort(float.NaN) == 0,
            "fixed point saturates");

        foreach (byte* p in new[] { local, remote, slot, transform, motion, weapon, manager, remoteTransform, gauge, localModel })
            Marshal.FreeHGlobal((IntPtr)p);
    }

    /// <summary>
    /// A local match player sends the player manager's style tokens of everyone in the match (block +0x88..), then
    /// its own token (+0x11F) and its own entry: the confirmations the others' arenas wait for.
    /// </summary>
    public static void MatchPackSendsStyleConfirmations()
    {
        byte* local = Alloc(0x800), slot = Alloc(0x404), transform = Alloc(0x200), manager = Alloc(0x200), info = Alloc(0x40);
        byte* saved = PlayerSync.NetInfo;
        try
        {
            *(uint*)(local + 0x318) = 0x80000000u;
            local[PlayerSync.Kind] = 3;
            local[PlayerSync.Number] = 0;
            *(byte**)(local + 0x80) = transform;
            *(byte**)(local + 0x360) = manager;
            local[0x744] = 12;                       // the token of the style the player is changing to
            local[0x745] = 12;                       // the token as the arena's check copied it
            manager[0x1C8 + 0] = 3;                  // agreement on my own last style
            manager[0x1C8 + 1] = 7;                  // the other player's style change, shown here
            manager[0x1C8 + 2] = 9;                  // (not in a 2-player match)
            info[4] = 2;                             // players in the match
            PlayerSync.NetInfo = info;

            Check(PlayerSync.Pack(local, slot), "pack refused a match player");
            Check(slot[0x11C + 1] == 7, "the other player's style change is not confirmed: " + slot[0x11C + 1]);
            Check(slot[0x11C + 0] == 12, "my own entry carries my token: " + slot[0x11C + 0]);
            Check(slot[0x11F] == 12, "my token");
            Check(slot[0x11C + 2] == 0, "players outside the match are not sent");
            Check(slot[0x132] == 0 && manager[0x1CC] == 0, "no deck, no commands");
            byte* deck = Alloc(0x300);
            *(ushort*)(deck + 0x220) = 5;
            *(byte**)(local + 0x390) = deck;
            Check(PlayerSync.Pack(local, slot) && slot[0x132] == 5 && manager[0x1CC] == 5 && manager[0x1C8 + 1] == 7, "how many commands are in this player's deck, for the others and for this game");
            *(byte**)(local + 0x390) = null;
            Marshal.FreeHGlobal((IntPtr)deck);
            manager[0x1CC + 4] = 8;
            PlayerSync.ForgetDeck(manager, 4); PlayerSync.ForgetDeck(manager, -1); PlayerSync.ForgetDeck(null, 0);
            Check(manager[0x1CC + 4] == 0 && manager[0x1CC] == 5, "someone who left has none");

            PlayerSync.NetInfo = null;                // no match info: nothing but the player's own fields
            for (int i = 0; i < 0x404; i++) slot[i] = 0;
            Check(PlayerSync.Pack(local, slot) && slot[0x11C + 1] == 0 && slot[0x11C] == 12, "without match info");
        }
        finally
        {
            PlayerSync.NetInfo = saved;
            foreach (byte* p in new[] { local, slot, transform, manager, info }) Marshal.FreeHGlobal((IntPtr)p);
        }
    }

    /// <summary>
    /// A match player's body takes the colour its own game sends; a buffer without one (0: fully transparent) or with a
    /// see-through one must not touch the model, which would then not be drawn at all.
    /// </summary>
    public static void MatchPlayerKeepsAVisibleColour()
    {
        byte* local = Alloc(0x800), remote = Alloc(0x800), slot = Alloc(0x404), manager = Alloc(0x200);
        byte* transform = Alloc(0x200), localModel = Alloc(0x100), remoteModel = Alloc(0x100);
        MakeRemote(remote, manager, slot);
        remote[PlayerSync.Kind] = 4;
        *(byte**)(remote + 0x70) = remoteModel;
        *(int*)(manager + 0x154) = 7;
        slot[0x01] = 5;                                // co-op match payload
        slot[0x9A] = 1;
        *(uint*)(remoteModel + 0xB0) = 0xFF808080u;    // what the game creates the model with
        foreach (uint hidden in new[] { 0u, 0x00808080u, 0x01FFFFFFu, 0x7F808080u })
        {
            *(uint*)(slot + 0x0C) = hidden;
            Check(PlayerSync.Unpack(remote, slot, 1f, 0), "unpack refused a match player");
            Check(*(uint*)(remoteModel + 0xB0) == 0xFF808080u, "colour " + hidden.ToString("X8") + " would hide the body");
        }
        *(uint*)(slot + 0x0C) = 0;

        // the sender's side of a match (kind 3) fills the colour in
        *(uint*)(local + 0x318) = 0x80000000u;
        local[PlayerSync.Kind] = 3;
        *(byte**)(local + 0x80) = transform;
        *(byte**)(local + 0x70) = localModel;
        *(uint*)(localModel + 0xB0) = 0xFF2040C0u;
        byte* sent = Alloc(0x404);
        Check(PlayerSync.Pack(local, sent) && *(uint*)(sent + 0x0C) == 0xFF2040C0u, "a match player must send its colour");
        *(uint*)(slot + 0x0C) = *(uint*)(sent + 0x0C);
        Check(PlayerSync.Unpack(remote, slot, 1f, 0) && *(uint*)(remoteModel + 0xB0) == 0xFF2040C0u, "the sender's colour arrives");

        foreach (byte* p in new[] { local, remote, slot, manager, transform, localModel, remoteModel, sent }) Marshal.FreeHGlobal((IntPtr)p);
    }

    /// <summary>A remote lobby player (kind 2, number 1) with a manager, and a sender buffer that unpacks cleanly.</summary>
    private static void MakeRemote(byte* remote, byte* manager, byte* slot)
    {
        *(uint*)(remote + 0x318) = 0xC0000000u;
        remote[PlayerSync.Kind] = 2;
        remote[PlayerSync.NetId] = 1;
        remote[PlayerSync.Number] = 1;
        *(byte**)(remote + 0x360) = manager;
        *(int*)(manager + 0x154) = 6;
        *(int*)(slot + 0x08) = 5;                      // sequence
        *(int*)(slot + 0x94) = 0x1234;                 // handle
        slot[0x9B] = 5;                                // class code (Aqua)
        slot[0x9C] = 9;                                // keyblade
        slot[0x13E] = 0xFF;                            // no target player
        slot[0x132] = 0x42;
        *(short*)(slot + 0xF0) = 100;
    }

    public static void NicknameIsTerminated()
    {
        byte* remote = Alloc(0x800), slot = Alloc(0x404), manager = Alloc(0x200), table = Alloc(0x30);
        MakeRemote(remote, manager, slot);
        for (int i = 0; i < 0x26; i++) slot[0x10 + i] = (byte)'A';   // a nickname with no NUL in its 0x26 bytes
        slot[0x36] = 0x11;                                            // first byte after it (+0x736 in the player)

        Check(PlayerSync.Unpack(remote, slot, 1f, 0), "unpack refused a valid buffer");
        Check(remote[0x710] == (byte)'A' && remote[0x710 + 0x24] == (byte)'A', "nickname copied");
        Check(remote[0x710 + 0x25] == 0, "nickname in the player is not NUL-terminated: last byte " + remote[0x710 + 0x25]);
        Check(remote[0x736] == 0x11, "the field after the nickname must still be copied");

        // the profile table copy uses the same helper
        for (int i = 0; i < 0x30; i++) table[i] = (byte)'B';
        PlayerSync.TerminateNickname(table);
        Check(table[0x24] == (byte)'B' && table[0x25] == 0 && table[0x26] == (byte)'B', "profile copy terminated at byte 0x25 only");

        foreach (byte* p in new[] { remote, slot, manager, table }) Marshal.FreeHGlobal((IntPtr)p);
    }

    public static void OutOfRangeBufferIsNotWritten()
    {
        byte* remote = Alloc(0x800), slot = Alloc(0x404), manager = Alloc(0x200), before = Alloc(0x800), managerBefore = Alloc(0x200);
        // buffer offset and an out-of-range value for it
        int[,] bad = { { 0x9A, 6 }, { 0x9A, 0x80 }, { 0x9B, 7 }, { 0x9B, 0xFF }, { 0x13E, 6 }, { 0x13E, 0xFE } };
        string[] what = { "player number 6", "player number 0x80", "class code 7", "class code 0xFF", "target number 6", "target number 0xFE" };
        for (int c = 0; c < what.Length; c++)
        {
            for (int i = 0; i < 0x800; i++) remote[i] = 0;
            for (int i = 0; i < 0x404; i++) slot[i] = 0;
            for (int i = 0; i < 0x200; i++) manager[i] = 0;
            MakeRemote(remote, manager, slot);
            slot[bad[c, 0]] = (byte)bad[c, 1];
            for (int i = 0; i < 0x800; i++) before[i] = remote[i];
            for (int i = 0; i < 0x200; i++) managerBefore[i] = manager[i];

            byte[] copy = new byte[0x400];
            for (int i = 0; i < 0x400; i++) copy[i] = slot[i];
            Check(!PlayerSync.IsValidRemote(copy), what[c] + ": received buffer accepted");
            Check(!PlayerSync.Unpack(remote, slot, 1f, 0), what[c] + ": unpack accepted the buffer");
            for (int i = 0; i < 0x800; i++)
                Check(remote[i] == before[i], what[c] + ": player byte +0x" + i.ToString("X") + " changed");
            for (int i = 0; i < 0x200; i++)
                Check(manager[i] == managerBefore[i], what[c] + ": manager byte +0x" + i.ToString("X") + " changed");
        }

        // the in-range limits themselves pass: number 0/5/0xFF, class 0..6 (1..3 outside world 15), target 0/5/0xFF
        for (int i = 0; i < 0x800; i++) remote[i] = 0;
        for (int i = 0; i < 0x404; i++) slot[i] = 0;
        MakeRemote(remote, manager, slot);
        byte[] ok = new byte[0x400];
        foreach (int number in new[] { 0, 5, 0xFF })
            for (int cls = 0; cls <= 6; cls++)
                foreach (int target in new[] { 0, 5, 0xFF })
                {
                    slot[0x9A] = (byte)number; slot[0x9B] = (byte)cls; slot[0x13E] = (byte)target;
                    for (int i = 0; i < 0x400; i++) ok[i] = slot[i];
                    Check(PlayerSync.IsValidRemote(ok), "valid buffer rejected: number " + number + " class " + cls + " target " + target);
                }
        slot[0x9A] = 0; slot[0x9B] = 5; slot[0x13E] = 0xFF;
        Check(PlayerSync.Unpack(remote, slot, 1f, 0) && manager[0x1CC + 1] == 0x42, "a valid buffer must still unpack");
        Check(PlayerSync.IsValidRemote(new byte[0x400]), "an empty buffer is valid");
        Check(!PlayerSync.IsValidRemote((byte[])null) && !PlayerSync.IsValidRemote(new byte[0x3FF]), "missing or short buffers are rejected");

        foreach (byte* p in new[] { remote, slot, manager, before, managerBefore }) Marshal.FreeHGlobal((IntPtr)p);
    }
}
