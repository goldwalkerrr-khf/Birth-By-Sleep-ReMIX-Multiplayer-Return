using System;
using System.Runtime.InteropServices;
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
    /// (PSP offsets in the comments), complete except for a field nothing on PC reads (the packed model colour +0xD8) and
    /// the target gauge's shake. Since the combat fields are in (docs/RE-NOTES.md
    /// §19) the others see a player's health, the attack data of every swing, spells and thrown keyblades, targets,
    /// group commands and calls for help. Whose side a player is on in a versus match: <see cref="VersusMatch.KeepSide"/>.
    /// </summary>
    public static unsafe class PlayerSync
    {
        /// <summary>Set from Mirage Link: run the restored sync while the online lobby is active.</summary>
        public static volatile bool Enabled = true;

        /// <summary>The match info block (sub_14034DC00; +4 players in the match), set by <see cref="Bind"/>.</summary>
        public static byte* NetInfo;

        /// <summary>The save status (sub_140285550), set by <see cref="Bind"/>.</summary>
        public static byte* Status;

        /// <summary>The object with a handle, or null (sub_1401D45C0), set by <see cref="Bind"/>.</summary>
        public static Func<int, IntPtr> FindObject;

        /// <summary>A player's attack strength (sub_140219FE0; PSP 0x0892ADC4), set by <see cref="Bind"/>.</summary>
        public static Func<IntPtr, int> AttackStrength;

        // ---- player object (PC offset; PSP offset)
        private const int HandleAlt = 0x08;          // GetHandle (vfunc +0x38) = [+0x1D8] or else [+0x08]
        private const int ObjectKind = 0x28;         // any object: 1 = a player (PSP: type 0x10001)
        private const int Model = 0x70;              // PSP +0x48: the drawn model
        private const int ModelColour = 0xB0;        // in the model (PSP +0x80): body colour, 0xAABBGGRR; alpha 0 hides the body
        private const int MotionPlayer = 0x78;       // PSP +0x4C
        private const int Transform = 0x80;          // PSP +0x50: +0x20 previous position, +0x30 position, +0xB0 velocity, +0x170 flags
        private const int Rotation = 0x100;          // PSP +0xA0 (x, y, z, w)
        private const int Scale = 0x110;             // PSP +0xB0
        private const int Flags130 = 0x190;          // PSP +0x130
        private const int MotionSpeed = 0x1A8;       // PSP +0x148 (SetMotionSpeed)
        private const int ReactionRange = 0x1C0;     // PSP +0x160: float, 9 while the reaction below is offered
        private const int Reaction = 0x1C4;          // PSP +0x164: u16 command id others get next to this player, 3 more u16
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
        internal const int Weapon = 0x378;           // PSP +0x288: +0x246 keyblade id (PSP +0x1C6)
        private const int ScaleTarget = 0x3E8;       // PSP +0x2D8
        private const int Motion = 0x422;            // PSP +0x30A
        private const int MotionArg1 = 0x43C;        // PSP +0x324
        private const int MotionArg2 = 0x43E;        // PSP +0x326
        private const int MotionArg3 = 0x440;        // PSP +0x328
        private const int Field444 = 0x444;          // PSP +0x32C..+0x32F
        private const int Field448 = 0x448;          // PSP +0x330
        private const int TargetHandle = 0x464;      // PSP +0x34C
        private const int Target2Handle = 0x46C;     // PSP +0x354
        private const int Health = 0x4A0;            // PSP +0x390: s16 (vfunc +0x78; the ally rings read it)
        private const int MaxHealth = 0x4A2;         // PSP +0x392: s16 (vfunc +0x80)
        private const int RideTarget = 0x548;        // PSP +0x438: the object of action state 0x1E
        private const int AttackId = 0x5A8;          // PSP +0x490: u16, the swing's entry in the attack table (PAtkData)
        private const int Attack5D4 = 0x5D4;         // PSP +0x4A8: s16, power in percent
        private const int Attack5D6 = 0x5D6;         // PSP +0x4AA: u16
        private const int Attack5D8 = 0x5D8;         // PSP +0x4AC: s16
        private const int Attack5DC = 0x5DC;         // PSP +0x4B0: u32
        private const int ShotTarget = 0x600;        // PSP +0x4D0: handle
        private const int ShotCount = 0x638;         // PSP +0x500: u8, projectiles and effects of this action so far
        private const int ShotKind = 0x639;          // PSP +0x501: u8, the last one's kind
        private const int Field696 = 0x696;          // PSP +0x552: u16
        private const int Field6E4 = 0x6E4;          // PSP +0x5A0: u16
        private const int Request6F4 = 0x6F4;        // PSP +0x5B0
        private const int Profile = 0x710;           // PSP +0x5C8, 0x26 bytes (nickname...)
        private const int Profile2 = 0x736;          // PSP +0x5EE, 8 bytes
        public const int Kind = 0x73E;               // PSP +0x5F6: 1 local lobby, 2 remote lobby, 3 local match, 4 remote match
        public const int NetId = 0x73F;              // PSP +0x5F7
        public const int Number = 0x740;             // PSP +0x5F8
        private const int Field741 = 0x741;          // PSP +0x5F9
        private const int Field742 = 0x742;          // PSP +0x5FA: revive presses of a helper, or a fallen player's gauge
        private const int Field744 = 0x744;          // PSP +0x5FC
        private const int Field745 = 0x745;          // PSP +0x5FD
        private const int Defence = 0x749;           // PSP +0x601 (sub_14021A110; a copy of the save status' +0x34)
        public const int StateBlock = 0x750;         // PSP +0x608: pointer to the sender's buffer + 0x94
        private const int TargetPos = 0x760;         // PSP +0x610: received position + velocity
        private const int TargetRotY = 0x770;        // PSP +0x620
        public const int Budget = 0x774;             // PSP +0x624: frames of movement still to interpolate
        private const int Sequence = 0x778;          // PSP +0x628

        // ---- manager (player +0x360; PSP +0x27C)
        private const int ManagerMode = 0x154;       // PSP +0xD4: 6 lobby, 7/8 matches
        private const int ManagerBytesA = 0x1C8;     // PSP +0x140 (+number)
        private const int ManagerBytesB = 0x1CC;     // PSP +0x144 (+number): commands in each player's deck
        private const int Deck = 0x390;              // PSP +0x294: the command deck of a player of this game
        private const int DeckCount = 0x220;         // in the deck (PSP +0x1C0): u16
        private const int ManagerLimit = 0x1B8;      // PSP +0x134: the running group command (0xA0 bytes), or null

        // ---- the group command object (docs/RE-NOTES.md §19; the same on both platforms)
        private const int LimitId = 0x90, LimitPhase = 0x92, LimitLinedUp = 0x93, LimitMembers = 0x94, LimitOwner = 0x9B;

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

        /// <summary>The reaction a fallen player offers ("help them up"), the only one players have.</summary>
        public const ushort ReviveReaction = 0x149;

        /// <summary>Action state of a player with no health left (sub_14023CFC0).</summary>
        public const int FallenState = 0x0F;

        /// <summary>Rows of the game's command table (0x140814900, 0x18 bytes each, up to the next table).</summary>
        public const int CommandRows = 0x27B;

        /// <summary>Entries of the attack table (PAtkData.bin: 35560 bytes of 0x28 each).</summary>
        public const int AttackEntries = 889;

        /// <summary>Kinds of projectiles and effects an attack can make (BltData.bin: 3040 bytes of 0x14 each).</summary>
        public const int ShotKinds = 152;

        /// <summary>The group commands a limit object can be made for (sub_14026C8F0).</summary>
        public static bool IsGroupCommand(int id) { return id == 0xDD || id == 0xDE || id == 0xDF || id == 0x142; }

        /// <summary>
        /// Puts combat values no game would send out of harm's way in a match payload (kind 5): a command outside its
        /// table is none, an attack or a projectile outside theirs is none, and a group command that is not one, or has no
        /// owner, is none. The game uses all of them as they come. (Leftover deck data from kind 4 is in these
        /// bytes until the sender's first state, so the buffer itself, with the match's phase, is still taken.)
        /// </summary>
        public static void CleanCombat(byte[] buffer)
        {
            if (BitConverter.ToUInt16(buffer, 0xDC) >= CommandRows) { buffer[0xDC] = 0; buffer[0xDD] = 0; }
            if (BitConverter.ToUInt16(buffer, 0x118) >= AttackEntries) { buffer[0x118] = 0; buffer[0x119] = 0; buffer[0x11B] = 0; }
            if (buffer[0x11B] >= ShotKinds) buffer[0x11B] = 0; // 0 is none
            int limit = BitConverter.ToUInt16(buffer, 0x128);
            if (limit == 0 || (IsGroupCommand(limit) && buffer[0x12A] < NetLib.MaxSlots)) return;
            buffer[0x128] = 0; buffer[0x129] = 0; buffer[0x12A] = 0xFF;
            for (int i = 0x12B; i <= 0x12F; i++) buffer[i] = 0;
        }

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
        /// reader follows. For 5 the command, attack and group command are cleaned (<see cref="CleanCombat"/>). The keyblade id (+0x9C) is checked where it is used
        /// (<see cref="KeybladeModels"/>). The deck bytes of kind 4 (+0xBA..+0x162) are not range-checked yet. The enemy records' fields from +0x210 (state index, motion, HP, flags) and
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
            CleanCombat(buffer);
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

        /// <summary>The player with this number is gone, and their commands with them (<see cref="ManagerBytesB"/>).</summary>
        public static void ForgetDeck(byte* manager, int number)
        {
            if (manager != null && number >= 0 && number < NetLib.MaxSlots) manager[ManagerBytesB + number] = 0;
        }

        /// <summary>A player's health, in this game.</summary>
        public static int HealthOf(byte* pl) { return S16(pl, Health); }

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
            if (Status != null)
            {
                slot[0xAD] = Status[0x37];
                slot[0xAE] = Status[0x31];
                slot[0xBF] = Status[0x33];
            }
            *(short*)(slot + 0xBA) = S16(pl, Health);
            *(short*)(slot + 0xBC) = S16(pl, MaxHealth);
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
            *(ushort*)(slot + 0xE0) = *(ushort*)(pl + Reaction);
            slot[0xE2] = pl[Field742];
            slot[0xE3] = (byte)*(ushort*)(pl + Field696);
            *(short*)(slot + 0x140) = S16(pl, Field314);
            if (AttackStrength != null) slot[0xBE] = (byte)AttackStrength((IntPtr)pl);
            slot[0xC0] = pl[Defence];
            *(short*)(slot + 0x10A) = S16(pl, Attack5D4);
            *(short*)(slot + 0x10C) = S16(pl, Attack5D8);
            slot[0x10E] = (byte)*(ushort*)(pl + Attack5D6);
            slot[0x10F] = (byte)*(uint*)(pl + Attack5DC);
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

            // Targets: handles only mean something on the game that made them, so a target that is a player goes out
            // as its number (+0x13E) with a flag the others see from the next frame on (+0xD0 is already written).
            *(uint*)(slot + 0x110) = *(uint*)(pl + TargetHandle);
            *(uint*)(pl + Flags3) &= 0xDFFFFFFFu;
            slot[0x13E] = 0xFF;
            byte* target = PlayerByHandle(*(int*)(pl + TargetHandle));
            if (target != null)
            {
                *(uint*)(pl + Flags3) |= 0x20000000u;
                slot[0x13E] = target[Number];
            }
            if (*(int*)(pl + ActionState) == 0x1E) *(uint*)(slot + 0x114) = *(uint*)(pl + RideTarget);
            else
            {
                *(uint*)(slot + 0x114) = *(uint*)(pl + ShotTarget);
                target = PlayerByHandle(*(int*)(pl + Target2Handle));
                if (target != null) slot[0x13E] = target[Number];
            }
            slot[0x11A] = pl[ShotCount];
            slot[0x11B] = pl[ShotKind];
            *(ushort*)(slot + 0x118) = *(ushort*)(pl + AttackId);

            byte number = pl[Number];
            if (number != 0xFF)
            {
                *(byte**)(pl + StateBlock) = slot + BlockOffset;
                // Block +0x88..: the player manager's style tokens of every player in the match (PSP +0x140 + n),
                // which this game's copies of the others wrote when they showed their style changes. Each player's
                // arena (sub_140353B40) reads its own entry back from everyone: a style change goes on only once all
                // of them have shown it (StyleSync). Without this copy nobody ever confirmed one.
                byte* manager = *(byte**)(pl + Manager);
                // How many commands are in this player's deck: with preset decks a crate only holds another command while
                // there are fewer than 24 in play (sub_14035DDF0 adds up the manager's table).
                byte* deck = *(byte**)(pl + Deck);
                slot[0x132] = deck == null ? (byte)0 : (byte)*(ushort*)(deck + DeckCount);
                if (manager != null && number < 6) manager[ManagerBytesB + number] = slot[0x132];
                int players = NetInfo == null ? 0 : NetInfo[4];
                if (manager != null)
                    for (int k = 0; k < players && k < 6; k++) slot[BlockOffset + 0x88 + k] = manager[ManagerBytesA + k];
                slot[0x11F] = pl[Field744];
                if (number < 6) slot[BlockOffset + 0x88 + number] = pl[Field745];
                *(short*)(slot + 0x130) = S16(pl, Request6F4);
                slot[0x13F] = (byte)*(ushort*)(pl + Field6E4);
                PackGroupCommand(manager == null ? null : *(byte**)(manager + ManagerLimit), slot);
            }
            return true;
        }

        /// <summary>
        /// The running group command (Unison Rush, Voltage Stack, Trinity Limit) as this game has it: where it is, its
        /// owner, its phase and who has joined. From it the others' games make their own copy, show their player the
        /// prompt to join and wait for each other. Its members' positions (+0x134..+0x13A) the game itself writes here.
        /// </summary>
        private static void PackGroupCommand(byte* limit, byte* slot)
        {
            if (limit == null)
            {
                *(ushort*)(slot + 0x128) = 0;
                slot[0x12A] = 0xFF;
                for (int i = 0x12B; i <= 0x12F; i++) slot[i] = 0;
                return;
            }
            for (int i = 0; i < 4; i++) W16(slot, 0x120 + 2 * i, ((float*)limit)[i] * 100f);
            *(ushort*)(slot + 0x128) = *(ushort*)(limit + LimitId);
            slot[0x12A] = limit[LimitOwner];
            slot[0x12B] = limit[LimitPhase];
            slot[0x12C] = limit[LimitLinedUp];
            for (int i = 0; i < 3; i++) slot[0x12D + i] = limit[LimitMembers + i];
        }

        /// <summary>The player object with a handle, or null (no handle, gone, or not a player).</summary>
        private static byte* PlayerByHandle(int handle)
        {
            if (handle <= 0 || FindObject == null) return null;
            byte* o = (byte*)FindObject(handle);
            return o != null && *(int*)(o + ObjectKind) == 1 ? o : null;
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
        /// <paramref name="slot"/> (B[net] or A[net]). <paramref name="smoothing"/> is over how many frames the player
        /// closes in on the received position (<see cref="MoveSmoothing"/>); <paramref name="localState"/> is the local
        /// player's action state (-1 if there is none). Returns false if the PSP would have skipped this frame.
        /// </summary>
        public static bool Unpack(byte* pl, byte* slot, float smoothing, int localState)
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
            // The PSP added the last packet interval here every frame, and the mover (sub_14026FF90) takes off 1 a frame
            // and moves 1/budget of the way. That only holds steady with one packet per frame: with one every other
            // frame the budget climbed to 8, so players trailed behind and then jumped. Now it is set outright.
            *(float*)(pl + Budget) = smoothing;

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

            // Health: the ally rings (sub_1403560C0) and the fallen/revive logic read these two.
            short maxHealth = S16(slot, 0xBC), healthBefore = S16(pl, Health);
            if (maxHealth > 0) // 0: nothing sent yet, keep what the game created the player with
            {
                *(short*)(pl + MaxHealth) = maxHealth;
                *(short*)(pl + Health) = Math.Max((short)0, Math.Min(maxHealth, S16(slot, 0xBA)));
            }
            HealthMoved = S16(pl, Health) != healthBefore || *(int*)(pl + ActionState) == 0x23; // (0x23 shows another gauge there)
            *(ushort*)(pl + MotionRequest) = *(ushort*)(slot + 0xDC);   // PSP 0x088E1FFC(p+0x268, id, b, 0, 0, 0)
            pl[MotionRequest + 2] = slot[0xDE];
            pl[MotionRequest + 3] = 0;
            *(ushort*)(pl + MotionRequest + 4) = 0;
            *(ushort*)(pl + MotionRequest + 6) = 0;
            // The command others get next to this player: a fallen one offers "help them up". The game's prompt code
            // looks the id up as it comes, so nothing else is taken over.
            ushort reaction = *(ushort*)(slot + 0xE0) == ReviveReaction ? ReviveReaction : (ushort)0;
            CalledForHelp = reaction != 0 && *(ushort*)(pl + Reaction) == 0;
            *(ushort*)(pl + Reaction) = reaction;
            for (int i = 1; i < 4; i++) *(ushort*)(pl + Reaction + 2 * i) = 0;
            *(float*)(pl + ReactionRange) = reaction == 0 ? 0f : 9f;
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

            pl[Defence] = slot[0xC0];   // PSP 0x0892AF38 side effect for remote players
            if (kind == 4 && slot[0x01] == VersusMatch.StageKind) VersusMatch.KeepSide(pl, NetInfo == null ? (byte)0 : NetInfo[0x0A], slot[VersusMatch.BufTeam], slot[0xC0]);
            else VersusMatch.SetSide(pl, true); // friends everywhere else (PSP LAB_0898AE44)
            return true;
        }

        /// <summary>
        /// The revive presses in a match buffer (+0xE2). A player helping another up counts each press there for one
        /// frame; in a fallen player's buffer the same byte is their gauge, not presses.
        /// </summary>
        public static int Presses(byte[] buffer)
        {
            return buffer != null && buffer.Length > 0xE2 && buffer[0x01] == 5 && buffer[0xC4] != FallenState ? buffer[0xE2] : 0;
        }

        /// <summary>Adds the presses of a buffer that was never sent to the one that replaces it.</summary>
        public static void CarryPresses(byte[] unsent, byte[] next)
        {
            int n = Presses(unsent);
            if (n == 0 || next == null || next.Length <= 0xE2 || next[0x01] != 5 || next[0xC4] == FallenState) return;
            next[0xE2] = (byte)Math.Min(255, next[0xE2] + n);
        }

        /// <summary>Set by <see cref="Unpack"/>: this frame the player started offering to be helped up.</summary>
        internal static bool CalledForHelp;

        /// <summary>Set by <see cref="Unpack"/>: the player's health is not what it was a frame ago.</summary>
        internal static bool HealthMoved;

        /// <summary>
        /// Over how many frames a remote player closes in on its received position, from the gaps between its last
        /// packets (in frames): 1 while a packet comes every frame, so it is exactly where its own game has it; more
        /// when they come irregularly, so a late one is not seen as a stop and a jump. A tenth of the gaps may be
        /// longer: a single hitch does not slow everything after it. 1 to 6.
        /// </summary>
        public static float MoveSmoothing(float[] gaps, int count)
        {
            if (gaps == null || count <= 0) return 1f;
            count = Math.Min(count, gaps.Length);
            var sorted = new float[count];
            Array.Copy(gaps, sorted, count);
            Array.Sort(sorted);
            float gap = sorted[(count * 9 - 1) / 10];
            return float.IsNaN(gap) ? 1f : Math.Max(1f, Math.Min(6f, gap));
        }

        // ---- game-side wrapper ----------------------------------------------------------------------------------

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PlayerFn(IntPtr player);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int PlayerValueFn(IntPtr player);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr ObjectFn(int handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ShowPartFn(int hud, ushort part, int show);

        private static PlayerFn _createWeapon;
        private static ShowPartFn _showPart;      // sub_1401A5B80: show or hide one part of a HUD layer
        private static readonly bool[] Reported = new bool[NetLib.MaxSlots];
        private static readonly int[] WeaponsCreated = new int[NetLib.MaxSlots];
        private const int WeaponLogLimit = 3;

        /// <summary>
        /// Points <see cref="NetInfo"/> and <see cref="Status"/> at the match info block and the save status, and binds
        /// the routines both sides use: the object lookup and the attack strength (<see cref="Pack"/>), and the PSP's
        /// weapon creator (PC 0x14021B570; PSP 0x08928B10), kept intact but unused on PC.
        /// </summary>
        public static void Bind()
        {
            NetInfo = (byte*)Native.Rva(0x10FA0550);
            Status = (byte*)Native.Rva(NetLib.RvaStatus);
            _createWeapon = Native.Bind<PlayerFn>(0x21B570, "40 57 48 83 EC 40 48 C7 44 24 30 FE FF FF FF");
            var find = Native.Bind<ObjectFn>(0x1D45C0, "40 53 48 83 EC 20 8B D9 E8 E3 42 18 00 85 C0 74");
            FindObject = handle => find(handle);
            var strength = Native.Bind<PlayerValueFn>(0x219FE0, "40 53 48 83 EC 20 48 8B D9 E8 62 B5 06 00 33 C9");
            AttackStrength = player => strength(player);
            _showPart = Native.Bind<ShowPartFn>(0x1A5B80, "48 89 5C 24 08 57 48 83 EC 20 0F B7 FA 41 8B D8");
        }

        public static void ResetReports()
        {
            ResetDrawing();
            for (int i = 0; i < Reported.Length; i++)
            {
                Reported[i] = false;
                WeaponsCreated[i] = 0;
                LastState[i] = LastLimit[i] = LastHealth[i] = LimitLogs[i] = 0;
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

            if (!Unpack(pl, slot, NetLib.Smoothing(net), localState)) return;
            if (CalledForHelp && kind == 4) TellCallForHelp(net, localState);
            if (HealthMoved && kind == 4) VersusMatch.ShowHealth(pl);
            LogCombat(pl, slot, net);

            // Keyblades: the network handlers switch the weapon model whenever player+0x33E differs from it, so only a
            // keyblade whose model is loaded here may go there. The arena loads everyone's before a match; in the lobby
            // KeybladeModels asks the game for it (as the PSP's reader did), and until it is there the player keeps the
            // one it has, or the local player's, which is loaded for sure.
            byte local = NetLib.LocalKeyblade();
            int wanted = *(ushort*)(pl + Keyblade);
            byte* weapon = *(byte**)(pl + Weapon);
            int show = KeybladeModels.Choose(wanted, weapon == null ? 0 : weapon[0x246], local, KeybladeModels.Ready);
            *(ushort*)(pl + Keyblade) = (ushort)show;

            // The network update (0x1402710F0) does nothing without a weapon object; the PSP reader created it
            // (0x08928B10) once the keyblade was loaded.
            if (weapon == null && _createWeapon != null && show != 0)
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
                        net, show, wanted != show ? ", sender has " + wanted : "", Native.Hex(*(IntPtr*)(pl + Weapon)),
                        WeaponsCreated[net] == WeaponLogLimit ? " (further ones for this slot are not logged)" : ""));
            }
            if (kind == 4)
            {
                KeepMatchPlayerDrawn(pl, net);
                KeepRingScale(pl);
            }
            ProbeDrawing(pl, net);
        }

        // ---- the arena's ally rings and calls for help (docs/RE-NOTES.md §19)
        private const long RvaCockpit = 0x10FA0780;  // NetGame::CGameCockpit*: the arena's HUD, or null
        private const int RingCount = 0x2B0, Rings = 0x290, RingBytes = 8; // each: s16 health shown, s16 maximum, s16 angle, u8, u8 net slot
        private const int HudLayer = 0x284, RingParts = 11, PartsPerRing = 10; // ring i: parts 11 + 10i ... 18 + 10i of the layer
        private const uint HelpMessage = 0x1C008202; // the arena's own message for it, which the PC never shows

        /// <summary>
        /// The HUD takes each ally's maximum health once, when it makes the ring. Should that have been before the
        /// ally's state arrived (the game creates players with 100), the ring would run full at the wrong health.
        /// </summary>
        private static void KeepRingScale(byte* pl)
        {
            byte* hud = *(byte**)Native.Rva(RvaCockpit);
            short max = S16(pl, MaxHealth);
            if (hud == null || max <= 0) return;
            int count = *(int*)(hud + RingCount);
            for (int i = 0; i < count && i < 4; i++)
            {
                byte* ring = hud + Rings + i * RingBytes;
                if (ring[7] != pl[NetId] || *(short*)(ring + 2) == max) continue;
                Log.Info("PlayerSync: ally ring of net slot " + pl[NetId] + " rescaled from " + *(short*)(ring + 2) + " to " + max + " health");
                *(short*)(ring + 2) = max;
                *(short*)ring = -1; // redraw at the right angle
            }
        }

        /// <summary>
        /// Shows the health ring of the player in net slot <paramref name="net"/> again. The HUD hides a ring (its eight
        /// parts) once its player has no character and sent nothing for 600 frames, and has no way back; these are the parts
        /// it shows when it adds a ring (sub_140357160). Part 2, the trail of lost health, comes with the next hit.
        /// </summary>
        public static void ShowRing(int net)
        {
            byte* hud = *(byte**)Native.Rva(RvaCockpit);
            if (hud == null || _showPart == null) return;
            int count = *(int*)(hud + RingCount);
            for (int i = 0; i < count && i < 4; i++)
            {
                byte* ring = hud + Rings + i * RingBytes;
                if (ring[7] != net) continue;
                for (int part = 0; part < 8; part++)
                    if (part != 2) _showPart(*(int*)(hud + HudLayer), (ushort)(RingParts + PartsPerRing * i + part), 1);
                *(short*)ring = -1; // redraw at the right angle
            }
        }

        /// <summary>
        /// An ally ran out of health and can be helped up: the PSP's reader said so in the game's info banner, unless
        /// this player is down too.
        /// </summary>
        private static void TellCallForHelp(int net, int localState)
        {
            byte* manager = NetPlayers.Manager;
            byte* local = manager == null ? null : *(byte**)(manager + 0x118);
            bool busy = localState == FallenState || (local != null && (*(uint*)(local + Flags) & 0x2000) != 0);
            Log.Info("PlayerSync: net slot " + net + " is down and can be helped up" + (busy ? " (no notice: this player is down too)" : ""));
            if (!busy) GameUi.InfoMessage(HelpMessage, "An ally is down! Go to them and press the button to help them up.");
        }

        private static readonly int[] LastState = new int[NetLib.MaxSlots], LastLimit = new int[NetLib.MaxSlots], LastHealth = new int[NetLib.MaxSlots];
        private static readonly int[] LimitLogs = new int[NetLib.MaxSlots];

        /// <summary>The moments a test needs to see in the log: an ally falling or getting up, and group commands.</summary>
        private static void LogCombat(byte* pl, byte* slot, int net)
        {
            if (pl[Kind] != 4) return;
            int health = S16(slot, 0xBA), state = slot[0xC4], limit = *(ushort*)(slot + 0x128);
            if ((state == FallenState) != (LastState[net] == FallenState))
                Log.Info("PlayerSync: net slot " + net + (state == FallenState ? " fell" : " is up again") + " (health " + health + " of " + S16(slot, 0xBC) + ")");
            if (LastHealth[net] == 0 && health > 0) Log.Info("PlayerSync: net slot " + net + " sends its health: " + health + " of " + S16(slot, 0xBC));
            int stage = limit == 0 ? 0 : limit << 8 | slot[0x12B] << 4 | (slot[0x12D] != 0 ? 1 : 0) | (slot[0x12E] != 0 ? 2 : 0) | (slot[0x12F] != 0 ? 4 : 0);
            if (stage != LastLimit[net] && LimitLogs[net] < 60)
            {
                LimitLogs[net]++;
                Log.Info(limit == 0 ? "PlayerSync: net slot " + net + " has no group command any more" :
                    string.Format("PlayerSync: net slot {0} has group command 0x{1:X}: owner player {2}, phase {3}, members {4}/{5}/{6}, lined up {7}",
                        net, limit, slot[0x12A], slot[0x12B], slot[0x12D], slot[0x12E], slot[0x12F], slot[0x12C]));
            }
            LastState[net] = state; LastLimit[net] = stage; LastHealth[net] = health;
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
        /// A body's opacity is its model's +0x8C, which only the game's fade (sub_1401D1FE0) writes. Unless the player's own
        /// game fades them out for a move (<see cref="EffectSync.FadeBody"/>), a remote match player's body is kept opaque.
        /// </summary>
        private static void KeepMatchPlayerDrawn(byte* pl, int net)
        {
            byte* model = *(byte**)(pl + Model);
            if (model == null || EffectSync.FadeBody(pl, net)) return;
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
