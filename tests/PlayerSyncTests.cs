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
        byte* remoteTransform = Alloc(0x200), gauge = Alloc(0x100);

        // ---- local player in the online lobby (kind 1)
        *(uint*)(local + 0x318) = 0x80000000u | 0x2001u;
        local[PlayerSync.Kind] = 1;
        local[PlayerSync.Number] = 0xFF;
        *(ushort*)(local + 0x33C) = 1;                 // class 1 -> lobby code 4
        *(int*)(local + 0x1D8) = 0x1234;               // handle
        *(byte**)(local + 0x80) = transform;
        *(byte**)(local + 0x78) = motion;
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
        *(int*)(slot + 0x0C) = 0x77;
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
        Check(*(int*)(gauge + 0xB0) == 0x77, "id word");
        Check(manager[0x1CC + 1] == 0x42, "manager byte");
        uint flags = *(uint*)(remote + 0x318);
        Check((flags & 0xC0000000u) == 0xC0000000u, "network/remote bits must survive");
        Check((flags & 0x2001u) == 0x2001u, "flags taken from the sender");
        Check((flags & 0x2u) == 0, "bit 1 only for states 0x1B/0x1C");
        Check((*(uint*)(remote + 0x190) & 0x20000u) != 0, "friendly in the lobby");
        Check(PlayerSync.Unpack(remote, slot, 2f, 0x1C) && (*(uint*)(remote + 0x318) & 2u) != 0, "bit 1 when the local player is busy");
        Check(*(float*)(remote + PlayerSync.Budget) == 4f, "budget accumulates every frame, as on PSP");

        // ---- refusals
        remote[PlayerSync.Kind] = 1;
        Check(!PlayerSync.Unpack(remote, slot, 1f, 0), "a local player must not be unpacked");
        local[PlayerSync.Kind] = 2;
        Check(!PlayerSync.Pack(local, slot), "a remote player must not pack");
        Check(PlayerSync.ToShort(1e9f) == short.MaxValue && PlayerSync.ToShort(-1e9f) == short.MinValue && PlayerSync.ToShort(float.NaN) == 0,
            "fixed point saturates");

        foreach (byte* p in new[] { local, remote, slot, transform, motion, weapon, manager, remoteTransform, gauge })
            Marshal.FreeHGlobal((IntPtr)p);
    }
}
