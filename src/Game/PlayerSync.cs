using System;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// Restores the PSP's per-frame player synchronisation (docs/RE-NOTES.md §10).
    ///
    /// On PSP every player object ran two small routines each frame:
    ///   * the local player packed its state into its own network buffer (B[0] in the Mirage Arena lobby, A[0] in a
    ///     network match): PSP 0x08989DE8, called from the player's post-update;
    ///   * every remote player unpacked its sender's buffer into the fields its network controller reads:
    ///     PSP 0x0898A580, called at the start of the network controller's update.
    /// The PC port kept the network controller (control mode 2: update 0x1402710F0 with all of its per-state
    /// handlers) but compiled both routines out, leaving only their opening "is this a network game" check
    /// (0x140271440, and the call at 0x14027115C). Remote players therefore never move.
    ///
    /// <see cref="Pack"/> and <see cref="Unpack"/> are line-by-line ports of the two routines with PC field offsets
    /// (PSP offsets in the comments). Fields whose PC location is not confirmed yet are left alone; they are listed in
    /// the notes and only matter for combat in network matches.
    /// </summary>
    public static unsafe class PlayerSync
    {
        /// <summary>Set from Mirage Link: run the restored sync while the online lobby is active.</summary>
        public static volatile bool Enabled = true;

        /// <summary>The match info block (sub_14034DC00; +4 players in the match), set by <see cref="Bind"/>.</summary>
        public static byte* NetInfo;

        // ---- player object (PC offset; PSP offset)
        private const int HandleAlt = 0x08;          // GetHandle (vfunc +0x38) = [+0x1D8] or else [+0x08]
        private const int Model = 0x70;              // PSP +0x48: the drawn model
        private const int ModelColour = 0xB0;        // in the model (PSP +0x80): body colour, 0xAABBGGRR; alpha 0 hides the body
        private const int MotionPlayer = 0x78;       // PSP +0x4C
        private const int Transform = 0x80;          // PSP +0x50: +0x20 previous position, +0x30 position, +0xB0 velocity, +0x170 flags
        private const int Rotation = 0x100;          // PSP +0xA0 (x, y, z, w)
        private const int Scale = 0x110;             // PSP +0xB0
        private const int Flags130 = 0x190;          // PSP +0x130
        private const int MotionSpeed = 0x1A8;       // PSP +0x148 (SetMotionSpeed)
        private const int Handle = 0x1D8;
        private const int ActionState = 0x304;       // PSP +0x220
        private const int MotionCounter = 0x30A;     // PSP +0x226
        private const int StateTime = 0x30C;         // PSP +0x228
        private const int SubState = 0x310;          // PSP +0x22C
        private const int ActionEntry = 0x312;       // PSP +0x22E
        private const int Field314 = 0x314;          // PSP +0x230
        private const int Flags = 0x318;             // PSP +0x234 (bit 31 network player, bit 30 remote)
        private const int Flags2 = 0x31C;            // PSP +0x238
        private const int Flags3 = 0x320;            // PSP +0x23C
        private const int Flags4 = 0x324;            // PSP +0x240
        private const int Class = 0x33C;             // PSP +0x258 (4/5/6 in the Mirage Arena)
        private const int Keyblade = 0x33E;          // PSP +0x25A
        private const int MotionRequest = 0x34C;     // PSP +0x268: u16 id, u8, u8, u16, u16
        private const int Field354 = 0x354;          // PSP +0x270
        private const int Manager = 0x360;           // PSP +0x27C: +0x154 mode (6 lobby), +0x1C8/+0x1CC per-player bytes
        private const int Weapon = 0x378;            // PSP +0x288: +0x246 keyblade id (PSP +0x1C6)
        private const int ScaleTarget = 0x3E8;       // PSP +0x2D8
        private const int Motion = 0x422;            // PSP +0x30A
        private const int MotionArg1 = 0x43C;        // PSP +0x324
        private const int MotionArg2 = 0x43E;        // PSP +0x326
        private const int MotionArg3 = 0x440;        // PSP +0x328
        private const int Field444 = 0x444;          // PSP +0x32C..+0x32F
        private const int Field448 = 0x448;          // PSP +0x330
        private const int TargetHandle = 0x464;      // PSP +0x34C
        private const int Request6F4 = 0x6F4;        // PSP +0x5B0
        private const int Profile = 0x710;           // PSP +0x5C8, 0x26 bytes (nickname...)
        private const int Profile2 = 0x736;          // PSP +0x5EE, 8 bytes
        public const int Kind = 0x73E;               // PSP +0x5F6: 1 local lobby, 2 remote lobby, 3 local match, 4 remote match
        public const int NetId = 0x73F;              // PSP +0x5F7
        public const int Number = 0x740;             // PSP +0x5F8
        private const int Field741 = 0x741;          // PSP +0x5F9
        private const int Field742 = 0x742;          // PSP +0x5FA
        private const int Field744 = 0x744;          // PSP +0x5FC
        private const int Field745 = 0x745;          // PSP +0x5FD
        private const int Colour = 0x749;            // PSP +0x601
        public const int StateBlock = 0x750;         // PSP +0x608: pointer to the sender's buffer + 0x94
        private const int TargetPos = 0x760;         // PSP +0x610: received position + velocity
        private const int TargetRotY = 0x770;        // PSP +0x620
        public const int Budget = 0x774;             // PSP +0x624: frames of movement still to interpolate
        private const int Sequence = 0x778;          // PSP +0x628

        // ---- manager (player +0x360; PSP +0x27C)
        private const int ManagerMode = 0x154;       // PSP +0xD4: 6 lobby, 7/8 matches
        private const int ManagerBytesA = 0x1C8;     // PSP +0x140 (+number)
        private const int ManagerBytesB = 0x1CC;     // PSP +0x144 (+number)

        // ---- network buffer (identical on both platforms)
        public const int BlockOffset = 0x94;         // state block = buffer + 0x94

        private static short S16(byte* p, int o) { return *(short*)(p + o); }
        private static void W16(byte* p, int o, float v) { *(short*)(p + o) = ToShort(v); }

        /// <summary>Float to the buffer's 16-bit fixed point, saturating instead of wrapping like the PSP cast would.</summary>
        public static short ToShort(float v)
        {
            if (float.IsNaN(v)) return 0;
            if (v >= short.MaxValue) return short.MaxValue;
            if (v <= short.MinValue) return short.MinValue;
            return (short)v;
        }

        // ---- checks on received buffers, before anything from them reaches game memory

        /// <summary>
        /// True if a received buffer's numbers and codes are ones a writer can produce: player number (+0x9A) and
        /// target's player number (+0x13E) below <see cref="NetLib.MaxSlots"/> or 0xFF (none), class code (+0x9B) 0..6.
        /// The lobby spawns from the class code; it holds 4..6 in world 15 and the character codes 1..3 elsewhere
        /// (docs/RE-NOTES.md §9 "Character codes in the buffers" and §10 "Buffer layout"). Other fields have no known
        /// limit yet.
        /// </summary>
        public static bool IsValidRemote(byte* slot)
        {
            byte number = slot[0x9A], target = slot[0x13E], cls = slot[0x9B];
            if (number >= NetLib.MaxSlots && number != 0xFF) return false;
            if (target >= NetLib.MaxSlots && target != 0xFF) return false;
            return cls <= 6;
        }

        /// <summary>The same check on a received 0x400-byte buffer; false if it is missing or short.</summary>
        public static bool IsValidRemote(byte[] buffer)
        {
            if (buffer == null || buffer.Length < NetLib.SlotBytes) return false;
            fixed (byte* p = buffer) return IsValidRemote(p);
        }

        /// <summary>Enemy records in a channel-A buffer (+0x20C): at most 12 of 0x24 bytes from +0x210.</summary>
        public const int MaxEnemyRecords = 12;

        /// <summary>The host block (+0x44..+0x93) that a host's buffer refreshes in A[0]: its phase is at +0x44.</summary>
        public const int HostPhase = 0x44;

        /// <summary>
        /// The arena's phases (+0x80, written into the host block): 1 handshake, 2 setup and sync, 3..5 in the arena room,
        /// 7 stopped with a message (sub_1403540F0, e.g. a communication error); 6 has a case in the dispatcher but nothing
        /// sets it (docs/RE-NOTES.md §12). A host that stops sends 7, so its partners see why.
        /// </summary>
        public const int MaxHostPhase = 7;

        /// <summary>
        /// Channel A buffers of a network match carry the arena's own payload kind at +0x01 (written by
        /// sub_140355090): 4 while the players handshake in the lobby (+0xBA..+0x162 then hold the sender's command
        /// decks, so +0x13E is a deck byte, not a target number) and 5 in the arena (the player state of
        /// <see cref="Pack"/> from +0x94). For 4 only the number and class are checked. For 5 a target number that is
        /// out of range (deck data left over from 4 before the sender's first state) is cleared to 0xFF, "no target",
        /// in <paramref name="buffer"/> before the full check. Anything else is not an arena match payload (an empty
        /// buffer before the sender's arena exists or after it left the match; 1/2, 6 and 7 belong to the race, the
        /// board and versus) and is not taken, so a player who left stops counting as present, as on PSP.
        /// Both kinds need an enemy record count (+0x20C) of 0..<see cref="MaxEnemyRecords"/>, the rule the enemies'
        /// reader follows. The keyblade id (+0x9C) and the deck bytes (+0xBA..+0x162) are not range-checked yet: the
        /// sizes of the game's keyblade and command tables (the ones the match preload reads) are not known, so there is
        /// no range to check them against. The enemy records' fields from +0x210 (state index, motion, HP, flags) and
        /// the style tokens at +0x11C..+0x11F are not range-checked either: their valid ranges (the enemies' state
        /// and motion tables, the style table's tokens) are not mapped yet. Open item: check them once those sizes
        /// and ranges are in docs/RE-NOTES.md.
        /// </summary>
        public static bool AcceptMatchBuffer(byte[] buffer)
        {
            return AcceptMatchBuffer(buffer, false);
        }

        /// <summary>
        /// <see cref="AcceptMatchBuffer(byte[])"/> for a buffer from the match's host (<paramref name="fromHost"/>), whose
        /// host block is also copied into A[0]: its phase (+0x44) must be 0..<see cref="MaxHostPhase"/>. ASSUMPTION:
        /// 0 is the value before the host's arena wrote its first phase. The notes don't give the offsets of the
        /// sub-step and the host's settings inside the block, so those are not checked here.
        /// </summary>
        public static bool AcceptMatchBuffer(byte[] buffer, bool fromHost)
        {
            if (buffer == null || buffer.Length < NetLib.SlotBytes) return false;
            int enemies = BitConverter.ToInt32(buffer, 0x20C);
            if (enemies < 0 || enemies > MaxEnemyRecords) return false;
            if (fromHost && buffer[HostPhase] > MaxHostPhase) return false;
            if (buffer[0x01] == 4)
            {
                byte number = buffer[0x9A], cls = buffer[0x9B];
                return (number < NetLib.MaxSlots || number == 0xFF) && cls <= 6;
            }
            if (buffer[0x01] != 5) return false;
            byte target = buffer[0x13E];
            if (target >= NetLib.MaxSlots && target != 0xFF) buffer[0x13E] = 0xFF;
            return IsValidRemote(buffer);
        }

        /// <summary>The arena's payload kinds (+0x01): 4 while handshaking in the lobby, 5 in the arena room.</summary>
        public static bool IsArenaPayload(byte[] buffer)
        {
            return buffer != null && buffer.Length > 1 && (buffer[0x01] == 4 || buffer[0x01] == 5);
        }

        /// <summary>Forces a NUL into the last byte of a copied 0x26-byte profile, so the nickname always ends.</summary>
        public static void TerminateNickname(byte* profile)
        {
            profile[NetLib.ProfileBytes - 1] = 0;
        }

        public static int GetHandle(byte* pl)
        {
            int h = *(int*)(pl + Handle);
            return h != 0 ? h : *(int*)(pl + HandleAlt);
        }

        /// <summary>The motion player's current frame (PC 0x1401D49D0 / 0x1400EE440; PSP 0x08929D28).</summary>
        public static float MotionFrame(byte* pl)
        {
            byte* mo = *(byte**)(pl + MotionPlayer);
            if (mo == null) return 0f;
            float now = *(float*)(mo + 0x3C), start = *(float*)(mo + 0x50);
            if (-0.499f < now - start) return now;
            return *(float*)(mo + 0x4C) - start + now;
        }

        /// <summary>
        /// PSP 0x08989DE8, network-game branch: the local player (kind 1 in the lobby, 3 in a match) packs its state
        /// into <paramref name="slot"/> (B[0] or A[0]). Returns false for other kinds.
        /// </summary>
        public static bool Pack(byte* pl, byte* slot)
        {
            byte kind = pl[Kind];
            if ((*(uint*)(pl + Flags) & 0x80000000u) == 0) return false;
            if (kind == 1)
            {
                for (int i = 0; i < 0x26; i++) slot[0x10 + i] = pl[Profile + i];
                for (int i = 0; i < 8; i++) slot[0x36 + i] = pl[Profile2 + i];
                slot[0x03] = pl[Field741];
            }
            else if (kind != 3) return false;

            byte* transform = *(byte**)(pl + Transform);
            if (transform == null) return false;

            // +0x0C: the player's own body colour (the character colour setting), in the lobby and in matches alike
            // (PSP 0x08989878 writes it to B[0] and A[0]). The PC's setup only kept the lobby's.
            byte* model = *(byte**)(pl + Model);
            if (model != null) *(uint*)(slot + 0x0C) = *(uint*)(model + ModelColour);

            *(int*)(slot + 0x08) += 1;
            *(int*)(slot + 0x94) = GetHandle(pl);
            int cls = *(ushort*)(pl + Class);
            slot[0x9B] = (byte)(cls >= 1 ? (cls - 1) % 3 + 4 : 0);
            byte* weapon = *(byte**)(pl + Weapon);
            slot[0x9C] = weapon == null ? (byte)*(ushort*)(pl + Keyblade) : weapon[0x246];
            // +0xAD/+0xAE/+0xBF (save status) and +0xBA/+0xBC (PSP +0x390/+0x392): not mapped yet.
            W16(slot, 0xC2, *(float*)(pl + StateTime) * 0.5f);
            slot[0xC4] = (byte)*(int*)(pl + ActionState);
            slot[0xC5] = (byte)S16(pl, SubState);
            *(short*)(slot + 0x108) = S16(pl, MotionCounter);
            *(uint*)(slot + 0xC8) = *(uint*)(pl + Flags);
            *(uint*)(slot + 0xCC) = *(uint*)(pl + Flags2);
            *(uint*)(slot + 0xD0) = *(uint*)(pl + Flags3);
            *(uint*)(slot + 0xD4) = *(uint*)(pl + Flags4);
            // +0xD8: packed colour of player+0x70 +0x80 (PSP 0x088343E0): not ported.
            *(ushort*)(slot + 0xDC) = *(ushort*)(pl + MotionRequest);
            slot[0xDE] = pl[MotionRequest + 2];
            slot[0xDF] = (byte)*(ushort*)(pl + Field354);
            // +0xE0 command id (PSP +0x164) and +0xE3 (PSP +0x552): not mapped yet.
            slot[0xE2] = pl[Field742];
            *(short*)(slot + 0x140) = S16(pl, Field314);
            // +0xBE attack strength (PSP 0x0892ADC4): not ported.
            slot[0xC0] = pl[Colour];
            // +0x10A..+0x10F (PSP +0x4A8..+0x4B0): not mapped yet.
            *(short*)(slot + 0xE4) = S16(pl, Motion);
            W16(slot, 0xE6, MotionFrame(pl));
            slot[0x133] = (byte)*(int*)(pl + MotionArg3);
            for (int i = 0; i < 4; i++) slot[0xE8 + i] = pl[Field444 + i];
            *(short*)(slot + 0xEC) = S16(pl, MotionArg1);
            *(short*)(slot + 0xEE) = S16(pl, MotionArg2);
            *(short*)(slot + 0x13C) = S16(pl, Field448);
            W16(slot, 0x144, *(float*)(pl + MotionSpeed) * 100f);

            float* pos = (float*)(transform + 0x30);
            float* prev = (float*)(transform + 0x20);
            float* vel = (float*)(transform + 0xB0);
            W16(slot, 0xF0, pos[0] * 100f); W16(slot, 0xF2, pos[1] * 100f); W16(slot, 0xF4, pos[2] * 100f);
            W16(slot, 0xF6, *(float*)(pl + Rotation) * 10000f);
            W16(slot, 0xF8, *(float*)(pl + Rotation + 4) * 10000f);
            W16(slot, 0xFA, *(float*)(pl + Scale) * 100f);
            W16(slot, 0xFC, prev[0] * 100f); W16(slot, 0xFE, prev[1] * 100f); W16(slot, 0x100, prev[2] * 100f);
            W16(slot, 0x102, vel[0] * 100f); W16(slot, 0x104, vel[1] * 100f); W16(slot, 0x106, vel[2] * 100f);

            *(uint*)(slot + 0x110) = *(uint*)(pl + TargetHandle);
            *(uint*)(pl + Flags3) &= 0xDFFFFFFFu;
            slot[0x13E] = 0xFF;
            // The PSP then resolved the target handle to see whether it is a player (+0x13E = its number) and wrote
            // +0x114/+0x118/+0x11A/+0x11B from combat fields: not mapped yet.

            byte number = pl[Number];
            if (number != 0xFF)
            {
                *(byte**)(pl + StateBlock) = slot + BlockOffset;
                // +0x132 comes from an object not mapped yet.
                // Block +0x88..: the player manager's style tokens of every player in the match (PSP +0x140 + n),
                // which this game's copies of the others wrote when they showed their style changes. Each player's
                // arena (sub_140353B40) reads its own entry back from everyone: a style change goes on only once all
                // of them have shown it (StyleSync). Without this copy nobody ever confirmed one.
                byte* manager = *(byte**)(pl + Manager);
                int players = NetInfo == null ? 0 : NetInfo[4];
                if (manager != null)
                    for (int k = 0; k < players && k < 6; k++) slot[BlockOffset + 0x88 + k] = manager[ManagerBytesA + k];
                slot[0x11F] = pl[Field744];
                if (number < 6) slot[BlockOffset + 0x88 + number] = pl[Field745];
                *(short*)(slot + 0x130) = S16(pl, Request6F4);
                // +0x120..+0x12F (command info) and +0x13F (PSP +0x5A0): not mapped yet.
            }
            return true;
        }

        /// <summary>
        /// Whether a received body colour may be shown. The draw routine (sub_140105B20) multiplies the model's opacity
        /// by the colour's alpha and leaves the body out at 0: the word 0 of a buffer without a colour made every arena
        /// opponent and ally invisible except for the keyblade (2026-12-22 tests). A colour from the game is opaque.
        /// </summary>
        public static bool IsBodyColour(uint colour) { return (colour >> 24) >= 0x80; }

        /// <summary>A remote player's body colour from its sender's buffer; without a usable one the model keeps its own.</summary>
        private static void TakeColour(byte* pl, byte* slot)
        {
            byte* model = *(byte**)(pl + Model);
            uint colour = *(uint*)(slot + 0x0C);
            if (model != null && IsBodyColour(colour)) *(uint*)(model + ModelColour) = colour;
        }

        /// <summary>
        /// PSP 0x0898A580: a remote player (kind 2 in the lobby, 4 in a match) takes its sender's state from
        /// <paramref name="slot"/> (B[net] or A[net]). <paramref name="interval"/> is the library's per-player packet
        /// interval; <paramref name="localState"/> is the local player's action state (-1 if there is none).
        /// Returns false if the PSP would have skipped this frame.
        /// </summary>
        public static bool Unpack(byte* pl, byte* slot, float interval, int localState)
        {
            byte kind = pl[Kind];
            if ((*(uint*)(pl + Flags) & 0x80000000u) == 0) return false;
            if (!IsValidRemote(slot)) return false;
            if (kind == 2)
            {
                for (int i = 0; i < 0x26; i++) pl[Profile + i] = slot[0x10 + i];
                TerminateNickname(pl + Profile);
                for (int i = 0; i < 8; i++) pl[Profile2 + i] = slot[0x36 + i];
                *(ushort*)(pl + Keyblade) = slot[0x9C];
                TakeColour(pl, slot);
                pl[Field741] = slot[0x03];
            }
            else if (kind == 4)
            {
                if (slot[0x01] != 2 && slot[0x01] != 5) return false;
                *(ushort*)(pl + Keyblade) = slot[0x9C];
                if (pl[Number] != slot[0x9A]) return false; // PSP: the player number changed, remove the player
                TakeColour(pl, slot);
            }
            else return false;

            *(int*)(pl + Sequence) = *(int*)(slot + 0x08);
            *(byte**)(pl + StateBlock) = slot + BlockOffset;
            *(float*)(pl + Budget) += interval;

            float* target = (float*)(pl + TargetPos);
            target[0] = (S16(slot, 0xF0) + S16(slot, 0x102)) * 0.01f;
            target[1] = (S16(slot, 0xF2) + S16(slot, 0x104)) * 0.01f;
            target[2] = (S16(slot, 0xF4) + S16(slot, 0x106)) * 0.01f;
            target[3] = 1f;
            *(float*)(pl + TargetRotY) = S16(slot, 0xF8) * 0.0001f;

            byte* manager = *(byte**)(pl + Manager);
            if (manager != null && *(int*)(manager + ManagerMode) == 7)
            {
                *(float*)(pl + ScaleTarget) = S16(slot, 0xFA) * 0.01f;
                float s;
                if (*(int*)(pl + ActionState) == 0x23) s = *(float*)(pl + ScaleTarget);
                else if ((*(uint*)(slot + 0xD0) & 0x4000) == 0 || S16(pl, ActionEntry) == 0x1C)
                {
                    *(float*)(pl + ScaleTarget) = 1f; // (the PSP also reset the colour fade here)
                    s = 1f;
                }
                else s = *(float*)(pl + ScaleTarget);
                float* scale = (float*)(pl + Scale);
                scale[0] = s; scale[1] = s; scale[2] = s; scale[3] = 1f;
            }

            // +0xBA/+0xBC -> PSP +0x390/+0x392: not mapped yet (only used for remote players in matches).
            *(ushort*)(pl + MotionRequest) = *(ushort*)(slot + 0xDC);   // PSP 0x088E1FFC(p+0x268, id, b, 0, 0, 0)
            pl[MotionRequest + 2] = slot[0xDE];
            pl[MotionRequest + 3] = 0;
            *(ushort*)(pl + MotionRequest + 4) = 0;
            *(ushort*)(pl + MotionRequest + 6) = 0;
            // +0xE0 command id -> PSP +0x160..+0x16A: not mapped yet.
            pl[Field742] = slot[0xE2];
            *(ushort*)(pl + Request6F4) = *(ushort*)(slot + 0x130);       // PSP 0x088E1FFC(p+0x5B0, v, 0, 0, 0, 0)
            pl[Request6F4 + 2] = 0;
            pl[Request6F4 + 3] = 0;
            *(ushort*)(pl + Request6F4 + 4) = 0;
            *(ushort*)(pl + Request6F4 + 6) = 0;
            byte number = pl[Number];
            if (number < 6 && manager != null) manager[ManagerBytesB + number] = slot[0x132];

            uint flags = (*(uint*)(pl + Flags) & 0xFFFFDFFCu) | (*(uint*)(slot + 0xC8) & 0x2003u);
            if (kind == 2)
            {
                flags &= ~2u;
                int st = *(int*)(pl + ActionState);
                if (st == 0x1C || st == 0x1B || localState < 0 || localState == 0x1C || localState == 0x1B) flags |= 2u;
            }
            *(uint*)(pl + Flags) = flags;
            *(uint*)(pl + Flags2) = (*(uint*)(pl + Flags2) & 0x7FFFFFFFu) | (*(uint*)(slot + 0xCC) & 0x80000000u);
            *(uint*)(pl + Flags3) = (*(uint*)(pl + Flags3) & 0x1CC000u) | (*(uint*)(slot + 0xD0) & 0xFFE33FFFu);

            if (slot[0x01] != 2)
            {
                // not in a match: friendly (PSP LAB_0898AE44)
                *(uint*)(pl + Flags) &= 0xDFFFFFFFu;
                uint f = *(uint*)(pl + Flags130);
                *(uint*)(pl + Flags130) = (f & 0xFFFEFFFDu) | 0x20000u;
            }
            // In a match the PSP compared teams and set the hostile flags: not ported yet.
            pl[Colour] = slot[0xC0];   // PSP 0x0892AF38 side effect for remote players
            return true;
        }

        // ---- game-side wrapper ----------------------------------------------------------------------------------

        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate void PlayerFn(IntPtr player);

        private static PlayerFn _createWeapon;
        private static readonly bool[] Reported = new bool[NetLib.MaxSlots];
        private static readonly int[] WeaponsCreated = new int[NetLib.MaxSlots];
        private const int WeaponLogLimit = 3;

        /// <summary>
        /// Points <see cref="NetInfo"/> at the match info block and binds the PSP's weapon creator (PC 0x14021B570;
        /// PSP 0x08928B10), kept intact but unused on PC.
        /// </summary>
        public static void Bind()
        {
            NetInfo = (byte*)Native.Rva(0x10FA0550);
            byte[] want = { 0x40, 0x57, 0x48, 0x83, 0xEC, 0x40, 0x48, 0xC7, 0x44, 0x24, 0x30, 0xFE, 0xFF, 0xFF, 0xFF };
            byte* p = (byte*)Native.Rva(0x21B570);
            for (int i = 0; i < want.Length; i++)
                if (p[i] != want[i]) throw new InvalidOperationException("weapon creator at RVA 0x21B570 does not match");
            _createWeapon = (PlayerFn)System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer(Native.Rva(0x21B570), typeof(PlayerFn));
        }

        public static void ResetReports()
        {
            ResetDrawing();
            for (int i = 0; i < Reported.Length; i++)
            {
                Reported[i] = false;
                WeaponsCreated[i] = 0;
            }
        }

        /// <summary>Game thread only. Packs the local lobby/match player into its buffer.</summary>
        public static void WriteLocal(IntPtr player)
        {
            byte* pl = (byte*)player;
            byte kind = pl[Kind];
            byte* slot = kind == 1 ? NetLib.SlotB(0) : kind == 3 ? NetLib.SlotA(0) : null;
            if (slot != null) Pack(pl, slot);
        }

        /// <summary>Game thread only. Feeds one remote player from its buffer, creating its weapon if it has none.</summary>
        public static void ReadRemote(IntPtr player, int localState)
        {
            byte* pl = (byte*)player;
            byte kind = pl[Kind];
            int net = pl[NetId];
            if (net < 1 || net >= NetLib.MaxSlots) return;
            byte* slot = kind == 2 ? NetLib.SlotB(net) : kind == 4 ? NetLib.SlotA(net) : null;
            // Nothing to apply until the sender's writer has filled the buffer at least once (handle and sequence).
            if (slot == null || *(int*)(slot + 0x94) == 0 || *(int*)(slot + 0x08) == 0) return;

            if (!Reported[net])
            {
                Reported[net] = true;
                Log.Info(string.Format("PlayerSync: remote net slot {0}: kind={1} class={2} keyblade={3} weapon={4} transform={5} mode={6}",
                    net, kind, *(ushort*)(pl + Class), *(ushort*)(pl + Keyblade), Native.Hex(*(IntPtr*)(pl + Weapon)),
                    Native.Hex(*(IntPtr*)(pl + Transform)), *(IntPtr*)(pl + Manager) == IntPtr.Zero ? -1 : *(int*)(*(byte**)(pl + Manager) + ManagerMode)));
            }

            if (!Unpack(pl, slot, NetLib.Interval(net), localState)) return;

            // Keyblades: on PSP the reader loaded the sender's keyblade into a per-player resource set before using
            // it. Those per-player sets are still stubbed on PC (0x140279A30 always answers set 0), and the network
            // handlers switch the weapon model whenever player+0x33E differs from it. Keep remote players on the
            // local player's keyblade, which is loaded for sure; the sender's id stays in its buffer (+0x9C).
            byte local = NetLib.LocalKeyblade();
            ushort wanted = *(ushort*)(pl + Keyblade);
            if (local != 0 && wanted != local) *(ushort*)(pl + Keyblade) = local;

            // The network update (0x1402710F0) does nothing without a weapon object; the PSP reader created it
            // (0x08928B10) once the keyblade was loaded.
            if (*(IntPtr*)(pl + Weapon) == IntPtr.Zero && _createWeapon != null && local != 0)
            {
                bool log = WeaponsCreated[net]++ < WeaponLogLimit;
                if (log) Log.Info("PlayerSync: net slot " + net + " has no weapon; creating one with the game's own routine");
                _createWeapon(player);
                // (The PSP reader also called its show/hide routine 0x08927E7C(1, 1, 1, player, 1) here. On PC that
                // starts a fade, sub_14021FBF0, which remote players never finish: in the sixth test (2026-12-22) it
                // left the lobby's other players see-through, keyblade only. Not called.)
                *(uint*)(pl + Flags) &= ~3u;
                *(float*)(pl + Budget) = 0f;
                byte* transform = *(byte**)(pl + Transform);
                if (transform != null) *(uint*)(transform + 0x170) |= 0x80u;
                if (log)
                    Log.Info(string.Format("PlayerSync: created a weapon for net slot {0} (keyblade {1}{2}) -> {3}{4}",
                        net, local, wanted != local ? ", sender has " + wanted : "", Native.Hex(*(IntPtr*)(pl + Weapon)),
                        WeaponsCreated[net] == WeaponLogLimit ? " (further ones for this slot are not logged)" : ""));
            }
            if (kind == 4) KeepMatchPlayerDrawn(pl, net);
            ProbeDrawing(pl, net);
        }

        // ---- drawing of remote players (docs/RE-NOTES.md §17)
        private const int FadeFrom = 0x58, FadeTo = 0x5C, FadeTime = 0x60, FadeLeft = 0x64, ObjectFlags = 0x194, FrameTime = 0x20;
        private const int ModelFlags = 0x40, ModelAlpha = 0x8C;   // the model (player +0x70): sub_1401D1FE0 fades +0x8C
        private static readonly bool[] AlphaRestored = new bool[NetLib.MaxSlots];
        private static readonly IntPtr[] ProbedObject = new IntPtr[NetLib.MaxSlots];
        private static readonly long[] ProbedSinceMs = new long[NetLib.MaxSlots];
        private static readonly int[] ProbeStage = new int[NetLib.MaxSlots];
        private static readonly long[] ProbeAtMs = { 2000, 15000 };
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>
        /// A safety net; the arena's invisible bodies came from the body colour (IsBodyColour, docs/RE-NOTES.md §17).
        /// A body's opacity is its model's +0x8C, which only the game's fade (sub_1401D1FE0) writes. Unless the game is
        /// fading the player out on purpose, a remote match player's body is kept opaque.
        /// </summary>
        private static void KeepMatchPlayerDrawn(byte* pl, int net)
        {
            byte* model = *(byte**)(pl + Model);
            if (model == null) return;
            float alpha = *(float*)(model + ModelAlpha);
            bool fading = (*(uint*)(pl + ObjectFlags) & 2u) != 0;
            if (alpha >= 0.5f || float.IsNaN(alpha) || (fading && *(float*)(pl + FadeTo) < 0.5f)) return;
            *(float*)(model + ModelAlpha) = 1f;
            if (fading) *(uint*)(pl + ObjectFlags) &= ~2u;
            if (AlphaRestored[net]) return;
            AlphaRestored[net] = true;
            Log.Info("PlayerSync: net slot " + net + "'s body was see-through (opacity " + alpha.ToString("0.00") + (fading ? ", fade stuck" : "") +
                     "); made opaque");
        }

        /// <summary>Logs a remote player's drawing state (and the local player's) 2 s and 15 s after it appears.</summary>
        private static void ProbeDrawing(byte* pl, int net)
        {
            long now = Clock.ElapsedMilliseconds;
            IntPtr me = new IntPtr(pl);
            if (ProbedObject[net] != me) { ProbedObject[net] = me; ProbedSinceMs[net] = now; ProbeStage[net] = 0; }
            if (ProbeStage[net] >= ProbeAtMs.Length || now - ProbedSinceMs[net] < ProbeAtMs[ProbeStage[net]]) return;
            ProbeStage[net]++;
            byte* manager = NetPlayers.Manager;
            byte* local = manager == null ? null : *(byte**)(manager + 0x118);
            Log.Info("PlayerSync: drawing of net slot " + net + " (kind " + pl[Kind] + "): " + DrawState(pl) + " | local player: " + DrawState(local));
        }

        private static string DrawState(byte* pl)
        {
            if (pl == null) return "none";
            byte* model = *(byte**)(pl + Model);
            return string.Format("+0x190 {0:X8} +0x194 {1:X8} fade {2:0.00}->{3:0.00} ({4:0.0} of {5:0.0}) dt {6:0.000} +0x318 {7:X8}; model {8}",
                *(uint*)(pl + Flags130), *(uint*)(pl + ObjectFlags), *(float*)(pl + FadeFrom), *(float*)(pl + FadeTo),
                *(float*)(pl + FadeLeft), *(float*)(pl + FadeTime), *(float*)(pl + FrameTime), *(uint*)(pl + Flags),
                model == null ? "none" : string.Format("{0}, opacity {1:0.00} flags {2:X8} colour {3:X8} hidden parts {4:X} tint {5:0.00} x {6:0.00}{7}",
                    (*(uint*)(model + ModelFlags) & 0x30000u) == 0 ? "drawn" : "NOT DRAWN", *(float*)(model + ModelAlpha), *(uint*)(model + ModelFlags),
                    *(uint*)(model + ModelColour), *(uint*)(model + 0x44), *(float*)(model + 0x9C), *(float*)(model + 0xF0),
                    *(long*)(model + 0xF8) == 0 ? "" : ", part opacities set"));
        }

        public static void ResetDrawing()
        {
            for (int i = 0; i < NetLib.MaxSlots; i++) { AlphaRestored[i] = false; ProbedObject[i] = IntPtr.Zero; }
        }
    }
}
