namespace MirageNet.Game
{
    /// <summary>
    /// Addresses for the Steam build of "KINGDOM HEARTS Birth by Sleep FINAL MIX.exe"
    /// (Steam buildid 15194255, PE timestamp 0x669E3897, linked 2024-07-22).
    /// All values are RVAs (offsets from the module base; the exe is ASLR-relocated).
    /// Every address here was located by static analysis; see docs/RE-NOTES.md for how each was found.
    /// </summary>
    public static class Addresses
    {
        // ---- Build fingerprint -------------------------------------------------------------
        public const uint PeTimeDateStamp = 0x669E3897;
        public const uint PeSizeOfImage = 0x111BC000;

        // ---- Imports -----------------------------------------------------------------------
        /// <summary>IAT slot for steam_api64!SteamAPI_RunCallbacks (called once per frame by the platform tick).</summary>
        public const long Iat_SteamAPI_RunCallbacks = 0x632D40;

        /// <summary>IAT slot for shell32!SHGetFolderPathA (save folder lookup, sub_1404CA790; test instances redirect it).</summary>
        public const long Iat_SHGetFolderPathA = 0x632510;

        // ---- Globals -----------------------------------------------------------------------
        /// <summary>byte: current world id (returned by script command GetCurrentWorld via sub_1401EC250).</summary>
        public const long CurrentWorld = 0x818120;

        /// <summary>
        /// Object list table: 0x1C pointers indexed by object category (sub_1401128B0).
        /// List layout: +0x10 first node, +0x20 count. Node layout: +0x08 object, +0x10 next.
        /// </summary>
        public const long ObjectListTable = 0x8F6D550;
        public const int ObjectListCount = 0x1C;
        public const int CategoryPlayers = 0x0D;

        /// <summary>Net handle -> local handle hash table pointer; non-null only while a NetGame session exists.</summary>
        public const long NetHandleTable = 0x10FA0788;

        // ---- Object layout -----------------------------------------------------------------
        public const int VfnGetType = 0x28;          // virtual int GetType()
        public const int VfnGetHandle = 0x38;        // virtual int GetHandle()
        public const int ObjTypePlayer = 0x10001;

        public const int EntitySkeleton = 0x68;      // -> skeleton; +0x10 -> joint block array; joint 0 world pos at +0xF0
        public const int EntityRotation = 0x100;     // float[3] euler rotation (script GetRot)
        public const int PlayerFlags = 0x318;        // bit 31: in network game (local too), bit 30: remote player (PSP +0x234)
        public const int PlayerNetId = 0x73F;        // byte: network id / player slot; 0 = local (script GetNetworkID)
        public const int PlayerNumber = 0x740;       // byte: player number (script GetNetMyPlayerNum)

        // ---- Code signatures used to verify the build ----------------------------------------
        public static readonly CodeSignature[] Signatures =
        {
            // Script command IsNowGameMaster: hard-wired to "true" in the PC port.
            new CodeSignature(0x2CB000, "48 83 EC 28 BA 01 00 00 00 E8 52 ED 2E 00"),
            // Platform Steam tick that calls SteamAPI_RunCallbacks through the IAT.
            new CodeSignature(0x58B0B0, "48 83 EC 28 83 3D 95 53 B7 10 01 75 2F FF 15 7D"),
            // HasNetGameHandle helper.
            new CodeSignature(0x3588B0, "33 C0 48 39 05 CF 7E C4 10 0F 95 C0 C3"),
        };

        // ---- Vtables of the multiplayer-related classes (from RTTI) -------------------------------
        public static readonly VtableInfo[] ResearchVtables =
        {
            new VtableInfo("NetGame::CMirageArena", 0x665F18, new long[] { 0x34AF80, 0x34DE30, 0xDBC70, 0x34BB10, 0xDBC40, 0xDB6D0, 0xDBC30, 0xDB6B0, 0xDBC50, 0x111E30, 0x111F70, 0x111D30, 0x112010 }),
            new VtableInfo("NetGame::CNetGameArena", 0x666138, new long[] { 0x350300, 0x353660, 0xDBC70, 0x350EE0, 0xDBC40, 0xDB6D0, 0xDBC30, 0xDB6B0, 0xDBC50, 0x111E30, 0x111F70, 0x111D30, 0x112010 }),
            new VtableInfo("NetGame::CNetGameVSMode", 0x6667F0, new long[] { 0x35A190, 0x35D220, 0xDBC70, 0x35B230, 0xDBC40, 0xDB6D0, 0xDBC30, 0xDB6B0, 0xDBC50, 0x111E30, 0x111F70, 0x111D30, 0x112010 }),
            new VtableInfo("NetGame::CNetGameRace", 0x666688, new long[] { 0x358F30, 0x359B60, 0xDBC70, 0x359150, 0xDBC40, 0xDB6D0, 0xDBC30, 0xDB6B0, 0xDBC50, 0x111E30, 0x111F70, 0x111D30, 0x112010 }),
            new VtableInfo("NetGame::CGameCockpit", 0x666450, new long[] { 0x355980, 0x3565B0, 0xDBC70, 0x355E50, 0xDBC40, 0xDB6D0, 0xDBC30, 0xDB6B0, 0xDBC50, 0x111E30, 0x111F70, 0x111D30, 0x112010 }),
            new VtableInfo("NetGame::CNickNameGauge", 0x6663E0, new long[] { 0x355AB0, 0x356630, 0x356640, 0x355E60, 0xDBC40, 0xDB6D0, 0xDBC30, 0xDB6B0, 0xDBC50, 0x111E30, 0x111F70, 0x111D30, 0x112010 }),
            new VtableInfo("CGOnlineWait", 0x6365D8, new long[] { 0xF62B0, 0xF7920, 0xF8EA0, 0xF6AA0 }),
            new VtableInfo("CBdNetwork", 0x66C510, new long[] { 0x396720 }),
            new VtableInfo("MirageArena::CBonusMgr", 0x6335A8, new long[] { 0xD1EB0 }),
            new VtableInfo("CArenaQuest", 0x67CCA0, new long[] { 0x44F0D0, 0x450590, 0x4504B0, 0x42AA70, 0x42B440, 0x4508E0, 0x42B310, 0x42B5F0, 0x450970, 0x42B630, 0x42B600, 0x42B2C0, 0x42B6F0, 0x42B6C0, 0x42B740, 0x42B720, 0x42B7A0, 0x42B770, 0x42B660, 0x42B650, 0x42B690, 0x42B670, 0x42B6B0, 0x42B6A0, 0xD6FD0 }),
            new VtableInfo("CArenaResult", 0x679440, new long[] { 0x42F050, 0x42AB80, 0x42AA60, 0x42AA70, 0x42B440, 0x42F960, 0x42B310, 0x42B5F0, 0x42FCA0, 0x42B630, 0x42B600, 0x42F900, 0x42B6F0, 0x42B6C0, 0x42B740, 0x42B720, 0x42B7A0, 0x42B770, 0x42B660, 0x42B650, 0x42B690, 0x42B670, 0x42B6B0, 0x42B6A0, 0xD6FD0 }),
            new VtableInfo("CArenaResultTop", 0x679370, new long[] { 0x42F120, 0x42F520, 0x42F240, 0x42AA70, 0x42B440, 0x42B340, 0x42B310, 0x42B5F0, 0x42B450, 0x42B630, 0x42B600, 0x42B2C0, 0x42B6F0, 0x42B6C0, 0x42B740, 0x42B720, 0x42B7A0, 0x42B770, 0x42B660, 0x42B650, 0x42B690, 0x42B670, 0x42B6B0, 0x42B6A0, 0xD6FD0 }),
            new VtableInfo("PL::CPlayerManager", 0x6487B0, new long[] { 0x26A730, 0x26BF60, 0xDBC70, 0x26B320, 0xDBC40, 0xDB6D0, 0xDBC30, 0xDB6B0, 0xDBC50, 0x111E30, 0x111F70, 0x111D30, 0x112010 }),
            new VtableInfo("CBdGame", 0x668898, new long[] { 0x372320 }),
            new VtableInfo("CBdCom", 0x667420, new long[] { 0x369B40 }),
            new VtableInfo("CBdPlayer", 0x66CD18, new long[] { 0x3A0E10, 0x3A2040, 0x3A20D0, 0x3A1F30, 0xDBC40, 0xDB6D0, 0xDBC30, 0xDB6B0, 0xDBC50, 0x111E30, 0x111F70, 0x111D30, 0x112010, 0x3985E0, 0x3981B0, 0x398080 }),
            new VtableInfo("CMgRrManager", 0x66FE50, new long[] { 0x3C9720, 0x3CCED0, 0xDBC70, 0x3CBAA0, 0xDBC40, 0x3CC930, 0xDBC30, 0xDB6B0, 0xDBC50, 0x111E30, 0x111F70, 0x111D30, 0x112010 }),
            new VtableInfo("CMgRrNetCar", 0x66FFF8, new long[] { 0x3D0FB0, 0x1D5EC0, 0x1D68C0, 0x3D11A0, 0xDBC40, 0x3BE530, 0x1D6620, 0x1D48F0, 0xDBC50, 0x111E30, 0x111F70, 0x111D30, 0x112010 }),
            new VtableInfo("CTermMemberBtn", 0x67A7F0, new long[] { 0x43AA70, 0x428B70, 0x428BB0, 0x428AF0, 0x428C70, 0x428C90, 0x428B30, 0x428CE0 }),
            // Player classes: only the lifecycle slots (0-3), hot accessors are skipped on purpose.
            new VtableInfo("PL::CPlayerVentus", 0x64A0D8, new long[] { 0x290290, 0x1D5EC0, 0x1D68C0, 0x2188E0 }),
            new VtableInfo("PL::CPlayerTerra", 0x649EC8, new long[] { 0x28DF50, 0x1D5EC0, 0x1D68C0, 0x2188E0 }),
            new VtableInfo("PL::CPlayerAqua", 0x646FF8, new long[] { 0x2219C0, 0x1D5EC0, 0x1D68C0, 0x2188E0 }),
        };
    }

    public sealed class CodeSignature
    {
        public readonly long Rva;
        public readonly byte[] Bytes;

        public CodeSignature(long rva, string hex)
        {
            Rva = rva;
            string[] parts = hex.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            Bytes = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++) Bytes[i] = System.Convert.ToByte(parts[i], 16);
        }
    }

    public sealed class VtableInfo
    {
        public readonly string Name;
        public readonly long Rva;
        public readonly long[] ExpectedSlots;

        public VtableInfo(string name, long rva, long[] expectedSlots)
        {
            Name = name;
            Rva = rva;
            ExpectedSlots = expectedSlots;
        }
    }
}
