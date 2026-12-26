using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Core;
using MirageNet.Net;

namespace MirageNet.Game
{
    /// <summary>
    /// Phase 3, milestone 2 (EXPERIMENTAL): Mirage Arena matches between players of the online lobby
    /// (docs/RE-NOTES.md §12).
    ///
    /// The PC lobby still runs the PSP's match start once the network library reports the right states: match state
    /// (lobby +0x74) 4 waits in the centre circle, 5 switches the library to "network on", 6 waits for match mode and
    /// creates the NetGame::CNetGameArena, which handshakes over channel A, moves everyone into the arena and spawns
    /// the other players from their buffers. What the port cut is the middle of it: recruiting (state 2) and joining
    /// (state 3) are empty, the terminal has no "join" entry, and nothing produces library states 0x15/0x18/0x1B.
    /// This class restores that middle:
    ///   * recruiter: the game sets state 2 when a match is created at the terminal while online; MirageNet announces
    ///     it, accepts joiners, and when the recruiter confirms in the circle sends the member list and starts;
    ///   * joiner: Mirage Link's "Join" calls the game's own join routine (sub_14034DD90) and, once accepted, does
    ///     what the PSP's state 3 did (state 4, the match settings, the lit circle);
    ///   * both: library 0x18 -> (game) 0x13 -> player numbers, player count, match mode -> 0x1B;
    ///   * in the arena: the player setup the PC gutted (local kind 3, remote kind 4 with the remote/ally flags).
    /// Game thread only, except <see cref="OnEvent"/> (network thread) and the UI members.
    /// </summary>
    public static unsafe class MatchNet
    {
        public enum Phase { Idle, Recruiting, Joining, Joined, Starting, Launched }

        // ---- lobby (NetGame::CMirageArena; PSP offsets in docs/RE-NOTES.md §12)
        private const int LobbyFlags = 0x58;        // bit 0 online, 0x40 recruiter, 0x80 in the centre circle, 0x200 start confirmed
        private const int LobbyTimer = 0x5C;
        private const int LobbyMenu = 0x6E;
        private const int LobbyMatch = 0x74;        // 0 idle, 1 chosen (solo), 2 recruiting, 3 joining, 4 joined, 5..7 starting
        private const int LobbyCentre = 0x7C;       // centre circle gimmick id
        private const int LobbyExpected = 0x96;     // players the recruiter waits for (launcher, netinfo +9)
        private const int LobbyExpectedPrev = 0x97;
        private const long RvaBonusIndex = 0x80E088;  // dword: the battle whose bonus challenge applies (16 at start-up)
        private const int LobbySettings = 0xB8;     // 8 bytes: type, options, max players (+4), match index (+5)...

        // ---- globals
        private const long RvaArena = 0x10FA0758;   // NetGame::CNetGameArena singleton (0 when there is no match)
        private const long RvaNetInfo = 0x10FA0550; // sub_14034DC00: settings, +8 my number, +9 players, +0xA team, +0xB
        private const long RvaLightingText = 0x665F80; // "NotifyLobbyLightingOfCenter"

        // ---- library (see NetLib)
        private const int ConnLobby = 0x0C, ConnJoining = 0x0E, ConnNetGame = 0x13, ConnJoined = 0x15,
            ConnMembersSet = 0x18, ConnRecruiting = 0x1A, ConnMatch = 0x1B;
        private const uint FlagRecruiter = 0x08, FlagInGroup = 0x10, FlagInCircle = 0x20, FlagMembersSet = 0x40;

        private const int ArenaType = MatchWire.ArenaType; // settings[0] of an arena match (terminal state 0xB)
        private const int ArenaPlayers = 3;         // settings[4] online (the terminal writes 1 while the lobby's online bit is clear)

        private const int JoinTimeoutMs = 10000;
        private static long _recruiterHeardMs;     // a joiner: when the recruiter's last match message arrived
        private const int RecruitRepeatMs = 3000;
        private const int LaunchTimeoutMs = 120000;
        private const int WorldMirageArena = 15;
        private const int ArenaGoneTimeoutMs = 90000;  // no arena object and no lobby for this long: the match is over
        private const int LeftWorldMs = 15000;         // outside world 15 this long without an arena (quit to the title...)
        private const int SameLobbyMs = 10000;         // the start's own lobby without an arena this long: the start failed
        private const int StallReportMs = 10000;       // no arena this long after a map change: log the game's state once
        private static bool _stallLogged;
        private const int StuckLockMs = 2000;

        // ---- the arena object across the match (it is rebuilt in the arena room, see ArenaGone)
        private static IntPtr _arenaSeen;          // the arena object last seen (zero while there is none)
        private static byte _arenaKind;            // its payload kind: 4 = set up in the lobby, 5 = in the arena room
        private static long _arenaGoneSinceMs = -1;
        private static bool _reachedArenaRoom;
        private static IntPtr _startLobby;         // the lobby object the match started from
        private static long _lockSinceMs = -1;     // the input lock with nothing that would release it (WatchInputLock)
        private static bool _masterLogged;

        // The patched script command IsNowGameMaster reads this native int: 1 outside network matches (what the PC
        // hard-wired), and in a network match 1 only for the host, as the PSP's library answered.
        private static IntPtr _scriptMaster;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void LobbyFn(IntPtr lobby);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int JoinFn(IntPtr lobby, int index);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PlayerFn(IntPtr player);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr GimmickFn(int id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ScriptMessageFn(long id, IntPtr text, byte value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ShowMessageFn(IntPtr lobby, byte one, uint message, int zero, float delay);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CircleFn(IntPtr lobby);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SpawnFn(IntPtr name, int param);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ClassFn(int cls);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int StopFn(IntPtr arena, byte type, uint message, IntPtr text);
        private static ClassFn _classLoaded;       // sub_140279850: is this class's model loaded (the arena aborts if not)
        private static readonly bool[] ClassReported = new bool[NetLib.MaxSlots];

        private static CircleFn _terminal;         // sub_14034F790: the terminal's reaction (opens its menu)
        private static CircleFn _terminalCallback; // kept alive for the patched reaction call
        private static SpawnFn _spawnGimmick;      // sub_1401DE840: id of an active map gimmick by name (n-th match)
        private static IntPtr _hubNames;           // "g10vs00", "g11vs00", "g12vs00", "n13ex00" (never freed)

        private static CircleFn _enterCircle;      // sub_14034F8F0: the centre circle's "enter" reaction (match states 1, 2, 4)
        private static CircleFn _circleCallback;   // kept alive for the patched reaction call
        private static LobbyFn _startMatch;        // sub_14034EF90 (PSP 0x08A3ACA0): start from the lobby (state 5 online)
        private static LobbyFn _createMatch;       // sub_14034B9A0: what the terminal does with the settings chosen in its menu
        private static LobbyFn _callOffMatch;      // sub_14034BB50: and when it calls a match off or leaves one
        private static JoinFn _joinMatch;          // sub_14034DD90 (PSP 0x08A3ABD0): join a recruiter (state 3)
        private static PlayerFn _unfreeze;         // sub_1402527A0: release the player from the waiting pose (state 0x1C)
        private static StopFn _stopArena;          // sub_1403540F0: stop the match with a message box (phase 7)
        private static GimmickFn _gimmick;         // sub_1401D45C0: gimmick object by id
        private static ScriptMessageFn _scriptMessage; // sub_1402C4300: send a script message to a gimmick
        private static ShowMessageFn _showMessage; // sub_14034EAF0: lobby system message

        public static bool Installed { get; private set; }

        // ---- network thread -> game thread
        private static readonly ConcurrentQueue<KeyValuePair<byte, byte[]>> Inbox = new ConcurrentQueue<KeyValuePair<byte, byte[]>>();

        // ---- UI
        public sealed class Recruitment
        {
            public byte Slot;
            public byte[] Settings;
            /// <summary>Not recruiting any more: the match runs, and this player has a seat in it to go back to.</summary>
            public bool Running;
        }

        /// <summary>Matches other players are recruiting for (session slot and settings). Replaced, never mutated.</summary>
        public static volatile Recruitment[] Recruitments = new Recruitment[0];
        /// <summary>The match Mirage Link offers to the player in <paramref name="localSlot"/>: one to go back into first, or null.</summary>
        public static Recruitment Offer(byte localSlot)
        {
            Recruitment pick = null;
            foreach (Recruitment r in Recruitments)
            {
                if (r.Slot == localSlot) continue;
                if (r.Running) return r;
                if (pick == null || r.Slot < pick.Slot) pick = r;
            }
            return pick;
        }

        /// <summary>True while this player could join one (online lobby, nothing else going on).</summary>
        public static volatile bool CanJoin;
        public static volatile string Status = "";
        private static int _joinRequest = -1; // session slot chosen in Mirage Link or in-game (-1 none)
        private static bool _joinFromCircle;   // the request came from the circle: enter it once accepted
        private static int _offered = -1;      // recruiter whose match the lit circle offers (-1 none)
        private static bool _litForOffer;      // MatchNet lit the circle for that offer
        private static bool _enterOnAccept;    // the current join came from the circle
        private static bool _offerBack;        // the offer is to go back into a running match
        private static bool _returning;        // the current join is
        private static long _noReturnUntilMs;  // it failed: not offered again until then (a deck can be changed, a seat become free)
        private const int AskAgainMs = 8000;

        // ---- state (game thread)
        private static Phase _phase = Phase.Idle;
        private static byte[] _settings;
        private static readonly Dictionary<byte, byte[]> Recruiting = new Dictionary<byte, byte[]>();
        private static readonly List<MatchRoster.Member> Members = new List<MatchRoster.Member>(); // recruiter: joiners in join order
        private static byte _recruiter;               // joiner: session slot of the recruiter
        private static long _phaseSinceMs, _nextRecruitMs, _noticeUntilMs;
        private const int NoticeMs = 8000;
        private static bool _reportedCircle;
        private static bool _rosterApplied;
        private static byte[] _rosterSlots, _rosterNumbers; // session slots and player numbers, recruiter first
        private static int _myNumber;
        private static string _lastArenaState = "";
        private static readonly bool[] Repaired = new bool[NetLib.MaxSlots];
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        // ---- a running match some of whose players are missing (MatchReturn, docs/RE-NOTES.md §22)
        private const int RunningRepeatMs = 3000, RunningHeardMs = 10000, AskBackMs = 60000;
        private const long RvaClass = 0x10F9EE4C;      // sub_14026B7D0: the class code of this player's character
        private const int StatusDeck = 0x48;           // in the save status (sub_140285550): the command deck
        private const uint StopMessage = 0x1C008001;   // "Connection with other players lost."

        /// <summary>What every player sent at the match's start, by player number: a returning game needs it for its set-up.</summary>
        private static readonly Dictionary<byte, MatchWire.PlayerData> AtStart = new Dictionary<byte, MatchWire.PlayerData>();

        private sealed class RunningMatch
        {
            public MatchWire.Message Info;
            public long HeardMs;
        }

        /// <summary>The matches other players run, by the host's session slot, as they last said.</summary>
        private static readonly Dictionary<byte, RunningMatch> RunningMatches = new Dictionary<byte, RunningMatch>();
        private static long _nextRunningMs;
        private static bool _arenaStopped;             // the match ended with the arena's message (phase 7), not by itself
        private static int _askBackTo = -1;            // the host of the match this player was thrown out of
        private static long _askBackUntilMs;
        private static string _stopText;               // stop the arena with this text as soon as there is one
        private static volatile bool _leaveRequested;  // the player wants to leave the match (from the game or the window)
        private static bool _left;                     // and did

        public static Phase CurrentPhase { get { return _phase; } }

        /// <summary>From the match start until the arena is gone: LobbyNet keeps the library and channel A running.</summary>
        public static bool Active { get { return _phase == Phase.Starting || _phase == Phase.Launched; } }

        public static void Install()
        {
            _startMatch = Bind<LobbyFn>(0x34EF90, "40 53 48 83 EC 50 B8 08 00 00 00 48 8B D9 66 89");
            _joinMatch = Bind<JoinFn>(0x34DD90, "48 89 5C 24 08 57 48 83 EC 30 8B FA 48 8B D9 E8");
            _createMatch = Bind<LobbyFn>(0x34B9A0, "48 89 5C 24 08 57 48 83 EC 20 48 8B D9 E8 9E 1B");
            _callOffMatch = Bind<LobbyFn>(0x34BB50, "40 53 48 83 EC 20 8B 41 58 48 8B D9 A8 01 75 06");
            _unfreeze = Bind<PlayerFn>(0x2527A0, "40 53 48 83 EC 20 81 A1 1C 03 00 00 FF DF FF FF");
            _gimmick = Bind<GimmickFn>(0x1D45C0, "40 53 48 83 EC 20 8B D9 E8 E3 42 18 00 85 C0 74");
            _scriptMessage = Bind<ScriptMessageFn>(0x2C4300, "4C 8B C9 48 8B 0D 06 AE CD 10 C7 41 08 01 00 00");
            _showMessage = Bind<ShowMessageFn>(0x34EAF0, "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48");
            byte[] text = System.Text.Encoding.ASCII.GetBytes("NotifyLobbyLightingOfCenter\0");
            byte* t = (byte*)Native.Rva(RvaLightingText);
            for (int i = 0; i < text.Length; i++)
                if (t[i] != text[i]) throw new InvalidOperationException("lobby lighting message not found at RVA 0x665F80");

            // The prize manager's update (Prize::CCommandPrizeManager vfunc 1, 0x1401D0810) runs a network prize sync
            // whenever the library's "network on" flag is set. The port folded that sync's buffer to address 0 and
            // uses a player number as a pointer (0x1401CEF10, 0x1401CF720, 0x1401CFFC0 read [number + 0xCC]), so the
            // first match frame would crash. Skip it: each player keeps their own prizes. In single player the flag
            // is never set, so nothing changes there.
            CodePatch.Replace("prize network sync (arena matches)", 0x1D0819, Hex("E8 A2 CE FD FF"), Hex("31 C0 90 90 90"));
            // With the network on, a prize an enemy drops (sub_1401CF250, sub_1401D0290) is not created but queued for
            // that sync, which alone empties the queue: online no HP orb, munny or command prize would ever appear, and
            // the queue would only grow. Create prizes locally there too, as in single player (each player their own).
            CodePatch.Replace("prize creation (arena matches, 1 of 2)", 0x1CF27F, Hex("E8 3C E4 FD FF"), Hex("31 C0 90 90 90"));
            CodePatch.Replace("prize creation (arena matches, 2 of 2)", 0x1D02BD, Hex("E8 FE D3 FD FF"), Hex("31 C0 90 90 90"));

            // The arena room's player manager (sub_14026A260) builds the match object (mode 8, sub_140350E60 and the
            // in-arena setup sub_140354D90, which has a full online branch) only when the library's "network on" flag
            // is CLEAR (0x14026A40B: sub_1401AD710, then "jne skip"); the PC port kept only the solo arena. The PSP
            // (0x08987C40) built it when the network was on, or else when a solo match was pending. With the flag on
            // through a network match the arena room never got its match object, and in match mode nobody spawns the
            // players but that object's phase 3 (sub_14026AD90 returns early): the 2026-12-22 13:13 test loaded the
            // arena's sky and nothing else. Send "network on" to the match branch, as the PSP did; with the network off
            // the solo check that follows is unchanged.
            Verify(0x26A40B, "E8 00 33 F4 FF 85 C0 0F 85 D1 00 00 00 F7 05 26 4A D3 10 00 00 00 20 0F 84 C1 00 00 00");
            CodePatch.Replace("arena room: build the network match object (PSP)", 0x26A412, Hex("0F 85 D1 00 00 00"), Hex("0F 85 10 00 00 00"));

            // The centre circle's reaction (player reaction dispatch, 0x140251E0F) calls sub_14034F8F0, which refuses
            // anyone not in a match. Route it through CircleReaction: unchanged in a match, and an offer to join when
            // another player is recruiting (the PSP did this from the terminal's "join" list, which the PC dropped).
            _enterCircle = Bind<CircleFn>(0x34F8F0, "40 53 48 83 EC 20 48 8B D9 BA FC FF 00 00 0F B7");
            _circleCallback = CircleReaction;
            _terminal = Bind<CircleFn>(0x34F790, "F6 41 58 80 75 2C 66 83 79 74 00 74 0F B8 1C 00");
            _spawnGimmick = Bind<SpawnFn>(0x1DE840, "40 57 48 83 EC 30 48 C7 44 24 20 FE FF FF FF 48");
            _classLoaded = Bind<ClassFn>(0x279850, "40 53 48 83 EC 40 8B C1 BA 01 00 00 00 48 8D 0D");
            _stopArena = Bind<StopFn>(0x3540F0, "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 30");
            _hubNames = Marshal.AllocHGlobal(32);
            byte[] names = System.Text.Encoding.ASCII.GetBytes("g10vs00\0g11vs00\0g12vs00\0n13ex00\0");
            Marshal.Copy(names, 0, _hubNames, names.Length);
            long callback = Marshal.GetFunctionPointerForDelegate(_circleCallback).ToInt64();
            CodePatch.Install("lobby circle reaction (join a match)", 0x251E0F, Hex("E8 DC DA 0F 00"), cave =>
            {
                var b = new List<byte>();
                b.AddRange(Hex("48 B8")); b.AddRange(BitConverter.GetBytes(callback)); // mov rax, CircleReaction (rcx = lobby)
                b.AddRange(Hex("FF D0"));                                              // call rax (rsp aligned, home space in the frame)
                return b.ToArray();                                                    // -> back to "jmp; test eax, eax"
            });

            // The terminal's reaction (0x140251DF6 -> sub_14034F790): while another player recruits, the PSP terminal
            // offered "join" next to "create"; ask first, and open the terminal as usual on "No".
            _terminalCallback = TerminalReaction;
            long terminalCallback = Marshal.GetFunctionPointerForDelegate(_terminalCallback).ToInt64();
            CodePatch.Install("lobby terminal reaction (join a match)", 0x251DF6, Hex("E8 95 D9 0F 00"), cave =>
            {
                var b = new List<byte>();
                b.AddRange(Hex("48 B8")); b.AddRange(BitConverter.GetBytes(terminalCallback)); // mov rax, TerminalReaction
                b.AddRange(Hex("FF D0"));                                                      // call rax
                return b.ToArray();                                                            // -> back to "test eax, eax"
            });

            // sub_14034CD40, the recruiter's start, stores the battle's index for the bonus challenge (BeginMatch does it
            // for joiners): mov [0x80E088], eax.
            Verify(0x34CE96, "89 05 EC 11 4C 00");

            // The script command IsNowGameMaster (0x1402CB000) was hard-wired to answer 1 on PC; the PSP (0x089EAE30)
            // answered the library's IsGameMaster, which only the match's host had. The arena's scripts use it to
            // decide who runs the enemies, and the enemies of everyone else follow the host's records in channel A
            // (CEnemy vfuncs 0x198/0x1A0, docs/RE-NOTES.md §12). With 1 everywhere each player ran their own
            // enemies. Outside a network match the answer stays 1, so single player is unchanged.
            Verify(0x2CB000, "48 83 EC 28 BA 01 00 00 00 E8 52 ED 2E 00 B8 01 00 00 00 48 83 C4 28 C3");
            _scriptMaster = Marshal.AllocHGlobal(4);
            *(int*)_scriptMaster = 1;
            long master = _scriptMaster.ToInt64();
            CodePatch.Install("script IsNowGameMaster (match host only)", 0x2CB004, Hex("BA 01 00 00 00"), cave =>
            {
                var b = new List<byte>();
                b.AddRange(Hex("48 BA")); b.AddRange(BitConverter.GetBytes(master)); // mov rdx, &answer
                b.AddRange(Hex("8B 12"));                                            // mov edx, [rdx]
                return b.ToArray();                                                  // -> back to the call that returns it
            });
            Installed = true;
        }

        /// <summary>What the script command IsNowGameMaster answers.</summary>
        private static void SetScriptMaster(bool master)
        {
            if (_scriptMaster != IntPtr.Zero) *(int*)_scriptMaster = master ? 1 : 0;
        }

        /// <summary>
        /// The game's own centre-circle entry (sub_14034F8F0) for a joiner, without the input lock it also sets (bit 4
        /// of the pad mask). On PC only the start question's close releases that lock, and only the recruiter gets
        /// the question, so a joiner stepped in this way could never use a button again: through the match and back
        /// in the lobby (2026-12-22 test). Returns what the entry returned (non-zero: in the circle).
        /// </summary>
        private static int EnterCircleAsJoiner(IntPtr lobby)
        {
            int entered = _enterCircle(lobby);
            if (entered != 0 && !GameUi.MenuOpen) GameUi.ReleaseMenuInputLock("a joiner in the centre circle keeps control");
            return entered;
        }

        /// <summary>
        /// The patched terminal reaction (game thread). With an offer standing and no match of this player's own, the
        /// game's message box asks whether to join; "No" opens the terminal as usual. Otherwise, outside a match of
        /// the player's own, it asks "Terminal" (selected first) or "Mirage Link": the in-game Mirage Link's way in
        /// for any controller. A match of the player's own goes straight to the terminal.
        /// </summary>
        private static int TerminalReaction(IntPtr lobby)
        {
            try
            {
                if (lobby == IntPtr.Zero || ReactionTaken) return 0;
                int match = Match(lobby);
                Log.Info("MatchNet: terminal used (match state " + match + ", phase " + _phase + ", offer " + _offered + ")");
                if (match == 0 && _phase == Phase.Idle && _offered >= 0 && (Flags(lobby) & 0x80) == 0 && !GameUi.Asking)
                {
                    byte recruiter = (byte)_offered;
                    string name = NameOf(NetService.View, recruiter);
                    if (GameUi.Ask(_offerBack ? name + "'s arena match is still running.\nRejoin it? (No opens the terminal.)" :
                        name + " is recruiting for " + Article(WhatFrom(recruiter)) + "." + DecksFrom(recruiter) + "\nJoin it? (No opens the terminal.)", yes =>
                    {
                        if (yes)
                        {
                            RequestJoin(recruiter);
                            return;
                        }
                        OpenTerminalSoon(); // after the box has closed, as if the player had used the terminal
                    })) return 0;
                }
                if ((match == 2 || match == 4) && AsksItself && !GameUi.Asking)
                {
                    // The terminal's own page about the current match only knows arena matches on PC.
                    string what = MatchWire.What(_settings);
                    if (GameUi.Ask(match == 2 ? "Call off your " + what + "?" : "Leave the " + what + "?", yes => { if (yes) CallOff(); })) return 0;
                }
                if (match == 0 && _phase == Phase.Idle && InGameLink.Available && InGameLink.Enabled && !GameUi.Asking &&
                    GameUi.Ask("Open the arena terminal, or Mirage Link?", yes =>
                    {
                        if (yes) OpenTerminalSoon();
                        else InGameLink.RequestOpen("the arena terminal");
                    }, "Terminal", "Mirage Link")) return 0;
                return _terminal(lobby);
            }
            catch (Exception ex)
            {
                Log.Error("MatchNet: terminal reaction failed", ex);
                return 0;
            }
        }

        private static long _openTerminalSinceMs = -1;   // the player chose the terminal; it opens once the question is gone
        private const long OpenTerminalMs = 3000;

        private static void OpenTerminalSoon() { _openTerminalSinceMs = Clock.ElapsedMilliseconds; }

        /// <summary>
        /// The player's button already belongs to a message box, a question or Mirage Link's window. The player still
        /// stands at the terminal or circle, so the press that answers a question reaches the reaction as well: it
        /// opened the arena terminal on top of Mirage Link (2026-12-22, seventh test).
        /// </summary>
        private static bool ReactionTaken
        {
            get { return MatchRules.ReactionTaken(GameUi.Asking, GameUi.BoxOpen, InGameLink.Busy, _openTerminalSinceMs >= 0); }
        }

        private static long _nextHubLookupMs;
        private static IntPtr _hubMissLogged;

        /// <summary>
        /// The hub's gimmicks (terminal g10vs00, centre circle g11vs00, transporter g12vs00, n13ex00) are placed in
        /// the map; the lobby's menu machine looks up their ids (sub_1401DE840: an active gimmick by name) after the
        /// arrival pad (step 5) or when coming back from a match (step 11), and only then drives them. A player who
        /// went online without using the pad has no ids, so the lobby can neither light the circle nor offer its
        /// command (2026-12-22 test: menu step 0 all along). Do what step 5 does; going online already moved the
        /// player to the hub's spawn point. Only from the idle steps 0 and 6, never during a warp.
        /// </summary>
        private static void EnsureHub(IntPtr lobby)
        {
            byte* lob = (byte*)lobby;
            int menu = Menu(lobby);
            if (*(int*)(lob + LobbyCentre) >= 1 || (menu != 0 && menu != 6)) return;
            long now = Clock.ElapsedMilliseconds;
            if (now < _nextHubLookupMs) return;
            _nextHubLookupMs = now + 500; // a lookup is cheap, but twice a second is plenty
            if (*(int*)(lob + 0x80) < 1) *(int*)(lob + 0x80) = _spawnGimmick(_hubNames, 0);
            int centre = _spawnGimmick(_hubNames + 8, 0);
            if (centre < 1)
            {
                if (lobby != _hubMissLogged)
                {
                    _hubMissLogged = lobby;
                    Log.Info("MatchNet: the lobby's centre circle is not active yet (menu step " + menu + "); looking again");
                }
                return;
            }
            *(int*)(lob + LobbyCentre) = centre;
            IntPtr g = _gimmick(centre);
            if (g != IntPtr.Zero)
            {
                *(uint*)((byte*)g + 0x190) &= ~0x20000u;
                IntPtr local = NetPlayers.ManagerLocalPlayer;
                if (local != IntPtr.Zero) *(uint*)((byte*)local + 0x31C) &= 0x7FFFFFFFu;
                *(uint*)(lob + LobbyFlags) &= ~0x800u;
                _scriptMessage(centre, Native.Rva(RvaLightingText), 0);
            }
            if (*(int*)(lob + 0x88) < 1) *(int*)(lob + 0x88) = _spawnGimmick(_hubNames + 16, 1);
            if (*(int*)(lob + 0x8C) < 1) *(int*)(lob + 0x8C) = _spawnGimmick(_hubNames + 24, 0);
            if (menu == 0) *(short*)(lob + LobbyMenu) = 6; // inside the hub now: its pad leaves (step 6 -> 7)
            Log.Info(string.Format("MatchNet: looked up the lobby hub (terminal {0}, circle {1}, transporter {2}, {3}) at menu step {4}",
                *(int*)(lob + 0x80), centre, *(int*)(lob + 0x88), *(int*)(lob + 0x8C), menu));
        }

        /// <summary>The session slot of the match's host (player 0) while this player is a joiner in a match; -1 otherwise.</summary>
        public static int HostSessionSlot
        {
            get
            {
                byte[] slots = _rosterSlots, numbers = _rosterNumbers;
                if (!Active || slots == null || _myNumber == 0) return -1;
                int i = Array.IndexOf(numbers, (byte)0);
                return i < 0 ? -1 : slots[i];
            }
        }

        /// <summary>
        /// The patched centre-circle reaction (game thread, inside the player's update). In a match (states 1, 2, 4) it
        /// is the game's own; otherwise, while another player recruits, it asks in the game's message box whether to
        /// join. Returns what the game's reaction code expects: non-zero when the player entered the circle.
        /// </summary>
        private static int CircleReaction(IntPtr lobby)
        {
            try
            {
                if (lobby == IntPtr.Zero || ReactionTaken) return 0;
                int match = Match(lobby);
                Log.Info("MatchNet: centre circle used (match state " + match + ", phase " + _phase + ", offer " + _offered + ")");
                if (match == 2 && AsksItself) return AskToStart();
                if (match == 1 || match == 2) return _enterCircle(lobby); // the start question follows and releases the lock
                if (match == 4) return EnterCircleAsJoiner(lobby);
                if (match == 0 && _phase == Phase.Idle && _offered >= 0) OfferJoin((byte)_offered);
            }
            catch (Exception ex)
            {
                Log.Error("MatchNet: circle reaction failed", ex);
            }
            return 0;
        }

        // =============================================================== network thread

        /// <summary>Match messages from one player waiting for the game thread; newer ones beyond this are dropped.</summary>
        internal const int MaxQueuedPerPlayer = 16;

        private static readonly int[] QueuedBySlot = new int[MatchWire.MaxSessionSlots];

        /// <summary>
        /// Session event (network thread). Only readable match messages (<see cref="MatchWire.TryRead"/>) from session
        /// slots are queued, at most <see cref="MaxQueuedPerPlayer"/> per player at a time, so each player keeps room.
        /// </summary>
        public static void OnEvent(byte fromSlot, byte[] payload)
        {
            MatchWire.Message m;
            if (fromSlot >= MatchWire.MaxSessionSlots || payload == null || payload.Length > MatchWire.MaxMessageBytes ||
                !MatchWire.TryRead(payload, out m)) return;
            if (System.Threading.Interlocked.Increment(ref QueuedBySlot[fromSlot]) > MaxQueuedPerPlayer)
            {
                System.Threading.Interlocked.Decrement(ref QueuedBySlot[fromSlot]);
                return;
            }
            Inbox.Enqueue(new KeyValuePair<byte, byte[]>(fromSlot, payload));
        }

        /// <summary>The next queued match message (game thread), giving its sender's place in the queue back.</summary>
        private static bool TakeQueued(out KeyValuePair<byte, byte[]> e)
        {
            if (!Inbox.TryDequeue(out e)) return false;
            System.Threading.Interlocked.Decrement(ref QueuedBySlot[e.Key]);
            return true;
        }

        // =============================================================== UI thread

        /// <summary>Mirage Link: join the match the player in <paramref name="sessionSlot"/> recruits for.</summary>
        public static void RequestJoin(int sessionSlot)
        {
            System.Threading.Interlocked.Exchange(ref _joinRequest, sessionSlot);
        }

        // =============================================================== game thread

        /// <summary>
        /// Every frame (LobbyNet). <paramref name="lobby"/> is the lobby object or zero; <paramref name="onlineState"/>
        /// its online state (+0x70, -1 without a lobby).
        /// </summary>
        public static void Tick(GameSnapshot g, IntPtr lobby, int onlineState)
        {
            if (!Installed) return;
            NetView view = NetService.View;
            GameUi.Tick();
            DropGoneRecruiters(view);
            DropOldRunning(view);
            ProcessInbox(view, lobby);

            switch (_phase)
            {
                case Phase.Idle: TickIdle(lobby, onlineState, view); break;
                case Phase.Recruiting: TickRecruiting(lobby, onlineState, view); break;
                case Phase.Joining: TickJoining(lobby, onlineState, view); break;
                case Phase.Joined: TickJoined(lobby, onlineState, view); break;
                case Phase.Starting:
                case Phase.Launched: TickMatch(g, lobby, view); break;
            }
            if (g.World == WorldMirageArena) WatchInputLock(lobby);
            if (lobby != IntPtr.Zero && onlineState == 7) EnsureHub(lobby);
            if (_openTerminalSinceMs >= 0)
            {
                // The question's box is still closing when its answer arrives; wait until it is gone.
                bool possible = lobby != IntPtr.Zero && Match(lobby) == 0;
                if (possible && GameUi.Idle)
                {
                    _openTerminalSinceMs = -1;
                    Log.Info("MatchNet: opening the terminal -> " + _terminal(lobby));
                }
                else if (!possible || Clock.ElapsedMilliseconds - _openTerminalSinceMs > OpenTerminalMs) _openTerminalSinceMs = -1;
            }
            CanJoin = _phase == Phase.Idle && lobby != IntPtr.Zero && onlineState == 7 && Match(lobby) == 0 && MenuIdle(lobby) &&
                      NetLib.ConnState == ConnLobby && view.InSession && *(int*)((byte*)lobby + LobbyCentre) >= 1;
            int join = System.Threading.Interlocked.Exchange(ref _joinRequest, -1);
            if (join >= 0) TryJoin(lobby, onlineState, view, (byte)join);
            byte[] wanted = System.Threading.Interlocked.Exchange(ref _matchRequest, null);
            if (wanted != null) CreateMatch(lobby, wanted);
            UpdateOffer(lobby, view);
            AskToGoBack(view);
            PublishRecruitments(view);
        }

        /// <summary>
        /// In the Mirage Arena: the game's input lock (pad mask bit 4) with no menu, no message box and no start
        /// question on its way would never be released, and the player could not use a button again. The only case
        /// where the lock waits legitimately without a menu is a recruiter or solo player in the centre circle (match
        /// state 1 or 2): their start question opens shortly and its close releases it. Anything else is released
        /// after a moment, and logged so a test shows it happened.
        /// </summary>
        private static void WatchInputLock(IntPtr lobby)
        {
            if (!GameUi.Available) return;
            bool inLobby = lobby != IntPtr.Zero;
            bool stuck = MatchRules.InputLockStuck(GameUi.InputMask, GameUi.MenuOpen, GameUi.BoxOpen, inLobby,
                inLobby ? Match(lobby) : -1, inLobby && (Flags(lobby) & 0x80) != 0);
            if (!stuck)
            {
                _lockSinceMs = -1;
                return;
            }
            long now = Clock.ElapsedMilliseconds;
            if (_lockSinceMs < 0) { _lockSinceMs = now; return; }
            if (now - _lockSinceMs < StuckLockMs) return;
            _lockSinceMs = -1;
            GameUi.ReleaseMenuInputLock("nothing else would release it; " + (lobby == IntPtr.Zero ? "no lobby" :
                "lobby match state " + Match(lobby) + ", menu step " + Menu(lobby)) + ", phase " + _phase);
        }

        /// <summary>
        /// The lobby's menu machine (+0x6E) idles at 6 once the lobby has settled in, and at 0 after a transporter
        /// (sub_14034D030: 0 -> 2 -> 4 -> 5 -> 6 on arrival, 6 -> 7..10 -> 0 for a transporter).
        /// </summary>
        private static bool MenuIdle(IntPtr lobby)
        {
            int m = Menu(lobby);
            return m == 0 || m == 6;
        }

        // ---------------------------------------------------------------- the in-game offer to join

        /// <summary>
        /// While another player recruits and this one stands idle in the online lobby: light this player's centre
        /// circle (the same lighting the recruiter's game uses) and say who is recruiting in the game's info banner.
        /// Stepping into the circle then asks whether to join (<see cref="CircleReaction"/>). When the offer goes away
        /// the circle goes dark again, unless the game lit it for a match of this player's own.
        /// </summary>
        private static void UpdateOffer(IntPtr lobby, NetView view)
        {
            if (_announced >= 0 && !((_announced & BackOffer) != 0 ? RunningMatches.ContainsKey((byte)_announced) : Recruiting.ContainsKey((byte)_announced))) _announced = -1;
            if (_refusedBy >= 0 && !Recruiting.ContainsKey((byte)_refusedBy)) _refusedBy = -1;
            int pick = CanJoin ? MatchToGoBackTo(view) : -1;
            bool back = pick >= 0; // a seat in a running match comes before new ones
            if (CanJoin && !back)
            {
                foreach (byte slot in Recruiting.Keys)
                {
                    if (slot == view.LocalSlot || slot == _refusedBy || FindMember(view, slot) == null) continue;
                    if (pick < 0 || slot < pick) pick = slot;
                }
            }
            if (pick != _offered || (pick >= 0 && back != _offerBack))
            {
                if (_offered >= 0 && _litForOffer && lobby != IntPtr.Zero && Match(lobby) == 0) DarkenCentre(lobby);
                _litForOffer = false;
                _offered = pick;
                _offerBack = back;
                if (pick >= 0)
                {
                    LightCentre(lobby);
                    _litForOffer = true;
                    Log.Info("MatchNet: offering " + (back ? "the way back into " : "") + "session slot " + pick + "'s match at the centre circle");
                }
            }
            // said once per recruitment, not again after a "No" or a failed join; tried again until it is shown
            MatchRules.Announce(pick < 0 ? -1 : back ? pick | BackOffer : pick, ref _announced, () => InfoFrom((byte)pick, MatchRules.BannerKind.Recruiting,
                NameOf(view, (byte)pick) + (back ? "'s match is still running: rejoin at the centre circle or the terminal."
                    : " is recruiting for " + Article(WhatFrom((byte)pick)) + ": join at the centre circle or the terminal.")));
        }

        private const int BackOffer = 0x100; // in _announced: the banner was about going back
        private static int _announced = -1;  // recruiter whose match the banner announced
        private static int _refusedBy = -1;  // recruiter that turned this player down (full): not offered again

        /// <summary>The circle's reaction while an offer stands: the game's Yes/No box, then the join.</summary>
        private static void OfferJoin(byte recruiter)
        {
            if (GameUi.Asking) return;
            string name = NameOf(NetService.View, recruiter);
            GameUi.Ask(_offerBack ? "Rejoin " + name + "'s arena match?" : "Join " + name + "'s " + WhatFrom(recruiter) + "?" + DecksFrom(recruiter), yes =>
            {
                if (!yes) return;
                _joinFromCircle = true;
                RequestJoin(recruiter);
            });
        }

        private static string NameOf(NetView view, byte slot)
        {
            Member m = FindMember(view, slot);
            return GameUi.Name(m == null ? null : m.Name);
        }

        // ---------------------------------------------------------------- Command Board (BoardMatch), Rumble Racing (RaceMatch), versus (VersusMatch)

        private static byte[] _matchRequest;        // the settings of a match chosen in the in-game Mirage Link
        private static long _gameGoneSinceMs = -1;  // the board or the race is over; the lobby comes back
        private static bool _leftLobby;             // the lobby the game started from is gone, so one that is there is a new one
        private const int GameGoneTimeoutMs = 90000;

        /// <summary>The match being set up or running is a game of Command Board.</summary>
        public static bool IsBoard { get { return IsType(MatchWire.BoardType); } }

        /// <summary>The match being set up or running is a race.</summary>
        public static bool IsRace { get { return IsType(MatchWire.RaceType); } }

        /// <summary>
        /// The game's own network code runs the match from the start in the lobby to the way back, and fills and reads the
        /// buffers itself: nothing of the arena's applies.
        /// </summary>
        public static bool HasOwnNetcode { get { return IsBoard || IsRace; } }

        /// <summary>The match being set up or running is a versus match: the arena's player sync, but another object that runs it.</summary>
        public static bool IsVersus { get { return IsType(MatchWire.VersusType); } }

        /// <summary>
        /// The terminal's page about a match and the question at the centre circle only know arena matches on PC (the circle asks
        /// for a board and a race too, but not who is there; for versus it asks nothing): for the others MirageNet asks.
        /// </summary>
        private static bool AsksItself { get { return IsBoard || IsRace || IsVersus; } }

        private static bool IsType(byte type)
        {
            byte[] s = _settings;
            return _phase != Phase.Idle && s != null && s[0] == type;
        }

        /// <summary>Mirage Link: recruit for a match with these settings (<see cref="MatchWire.BoardSettings"/>, <see cref="MatchWire.RaceSettings"/>, <see cref="MatchWire.VersusSettings"/>). Any thread.</summary>
        public static void RequestMatch(byte[] settings)
        {
            System.Threading.Interlocked.Exchange(ref _matchRequest, settings);
        }

        private static string WhatFrom(byte recruiter)
        {
            byte[] settings;
            return MatchWire.What(Recruiting.TryGetValue(recruiter, out settings) ? settings : null);
        }

        /// <summary>Said before anyone joins: their own deck stays out of such a match.</summary>
        private static string DecksFrom(byte recruiter)
        {
            byte[] settings;
            return Recruiting.TryGetValue(recruiter, out settings) && MatchWire.HasPresetDecks(settings) ? "\nEveryone plays with a preset deck." : "";
        }

        private static string Article(string what) { return (what[0] == 'a' ? "an " : "a ") + what; }

        /// <summary>
        /// Creates the match as the arena terminal does with the settings chosen there: its pages for the arena, Command Board and
        /// Rumble Racing all end in sub_14034B9A0, and TickIdle takes it from there.
        /// </summary>
        private static void CreateMatch(IntPtr lobby, byte[] settings)
        {
            string what = MatchWire.What(settings);
            if (!CanJoin || !MatchWire.ValidSettings(settings))
            {
                Log.Info("MatchNet: " + Article(what) + " can't be created now (phase " + _phase + ")");
                GameUi.Info("That needs the online lobby, with nothing else going on.");
                return;
            }
            WriteSettings(lobby, settings);
            _createMatch(lobby);
            Log.Info("MatchNet: created " + Article(what) + " (" + Hexes(settings) + ") -> match state " + Match(lobby));
        }

        /// <summary>
        /// The recruiter at the centre circle, for anything but an arena match. MirageNet's own question, because it says who is
        /// there and that the computer fills in; Yes does what the game's does (lobby flag 0x200).
        /// </summary>
        private static int AskToStart()
        {
            bool alone = IsVersus && Members.Count == 0;
            GameUi.Ask(MatchRules.StartQuestion(_settings, Members.Count), yes =>
            {
                if (alone)
                {
                    if (yes) CallOff();
                    return;
                }
                IntPtr lobby = LobbyNet.Lobby;
                if (yes && _phase == Phase.Recruiting && lobby != IntPtr.Zero && Match(lobby) == 2) *(uint*)((byte*)lobby + LobbyFlags) |= 0x200u;
            });
            return 0;
        }

        private static void CallOff()
        {
            IntPtr lobby = LobbyNet.Lobby;
            if (lobby == IntPtr.Zero || !AsksItself || (Match(lobby) != 2 && Match(lobby) != 4)) return;
            _callOffMatch(lobby); // match state 0: the recruiter's or joiner's tick sees it and tells the others
        }

        /// <summary>A board or a race from the start in the lobby until the lobby is back.</summary>
        private static void TickOwnNetcode(IntPtr lobby)
        {
            long now = Clock.ElapsedMilliseconds;
            bool board = IsBoard;
            string what = board ? "board" : "race";
            bool there = board ? BoardMatch.Game != null : RaceMatch.Running;
            _leftLobby |= lobby == IntPtr.Zero;
            if (_phase == Phase.Starting)
            {
                // A board asks for the flag when it has loaded (sub_140370540): the lobby it comes from, which held it, is
                // gone by then. A race asks for it all the time (sub_14034DD50).
                *(int*)Native.Rva(NetPlayers.RvaNetGameFlag) = 1;
                if (there)
                {
                    SetPhase(Phase.Launched);
                    Status = board ? "At the Command Board." : "In a race.";
                    _gameGoneSinceMs = -1;
                    if (board) BoardMatch.Begin(); else RaceMatch.Begin();
                    Log.Info("MatchNet: the " + what + " is there -> " + NetLib.Describe());
                }
                else if (now - _phaseSinceMs > LaunchTimeoutMs) EndMatch("the " + what + " did not start");
                return;
            }
            KeepHost();
            // The next lobby would take the flag for its own (ArenaGone says why). A race switches the network off
            // (sub_1401AD9D0) on its way out and when the connection is lost.
            if (!there || (board ? BoardMatch.NetworkOver : NetLib.ConnState != ConnMatch)) *(int*)Native.Rva(NetPlayers.RvaNetGameFlag) = 0;
            if (there) return;
            if (_gameGoneSinceMs < 0)
            {
                _gameGoneSinceMs = now;
                Log.Info("MatchNet: " + (board ? BoardMatch.Summary() : RaceMatch.Summary()) + " -> " + NetLib.Describe());
            }
            if (lobby != IntPtr.Zero && _leftLobby) EndMatch("back in the lobby");
            else if (now - _gameGoneSinceMs > GameGoneTimeoutMs) EndMatch("no lobby for " + GameGoneTimeoutMs / 1000 + " s after the " + what);
        }

        // ---------------------------------------------------------------- idle / recruiter

        private static void TickIdle(IntPtr lobby, int onlineState, NetView view)
        {
            if (Clock.ElapsedMilliseconds >= _noticeUntilMs) Status = "";
            if (lobby == IntPtr.Zero || onlineState != 7) return;
            // sub_14034B9A0 (terminal "create a match") sets state 2 only while the library is in the lobby (0x0C).
            if (Match(lobby) == 2 && (Flags(lobby) & 0x40) != 0) BeginRecruiting(lobby, view);
        }

        private static void BeginRecruiting(IntPtr lobby, NetView view)
        {
            byte[] settings = ReadSettings(lobby);
            Members.Clear();
            _reportedCircle = false;
            SetPhase(Phase.Recruiting);
            if (!MatchWire.IsShared(settings[0]) || !view.InSession)
            {
                _settings = settings;
                Status = !MatchWire.IsShared(settings[0])
                    ? "This kind of match can't be played together; it starts solo."
                    : "Not in a session: this match starts solo.";
                Log.Info("MatchNet: match type " + settings[0] + " created at the terminal; it will start solo");
                return;
            }
            // The terminal wrote 1 player because the lobby's online bit is clear in MirageNet's flow (PSP: 3).
            if (settings[0] == ArenaType && settings[4] < 2) settings[4] = ArenaPlayers;
            WriteSettings(lobby, settings);
            _settings = settings;
            NetLib.ConnState = ConnRecruiting;  // PSP 0x19 -> 0x1A: recruiting as host
            NetLib.Flags = (NetLib.Flags & ~FlagInCircle) | FlagRecruiter | FlagInGroup;
            Broadcast(MatchWire.RecruitMessage(settings));
            _nextRecruitMs = Clock.ElapsedMilliseconds + RecruitRepeatMs;
            Status = "Recruiting: others join at their centre circle. Step into the circle and confirm to start.";
            Log.Info("MatchNet: recruiting for " + Article(MatchWire.What(settings)) + ", index " + settings[5] + " (" + Hexes(settings) + ") -> " + NetLib.Describe());
            GameUi.Info("Your match is open: others join at the centre circle. Step in and confirm when everyone is there.");
        }

        private static void TickRecruiting(IntPtr lobby, int onlineState, NetView view)
        {
            if (lobby == IntPtr.Zero || onlineState != 7 || Match(lobby) != 2)
            {
                // cancelled at the terminal (sub_14034BB50 -> 0), a transporter, or the lobby went away
                StopRecruiting(lobby, "the recruiter cancelled or left the lobby");
                return;
            }
            bool online = MatchWire.IsShared(_settings[0]) && view.InSession;
            if (online)
            {
                for (int i = Members.Count - 1; i >= 0; i--)
                {
                    if (FindMember(view, Members[i].Slot) != null) continue;
                    Log.Info("MatchNet: joiner in session slot " + Members[i].Slot + " left the session");
                    Members.RemoveAt(i);
                }
                if (Clock.ElapsedMilliseconds >= _nextRecruitMs)
                {
                    Broadcast(MatchWire.RecruitMessage(_settings)); // for players who connected since
                    _nextRecruitMs = Clock.ElapsedMilliseconds + RecruitRepeatMs;
                }
                int ready = 0;
                foreach (MatchRoster.Member m in Members) if (m.Ready) ready++;
                Status = string.Format("Recruiting: {0} joined, {1} in the circle. Step into the circle and confirm to start.", Members.Count, ready);
            }
            // The recruiter confirmed in the circle (sub_14034CD40 sets 0x200); PSP state 2 then sent the member list.
            if ((Flags(lobby) & 0x200) == 0) return;
            if (IsVersus && (!online || Members.Count == 0))
            {
                *(uint*)((byte*)lobby + LobbyFlags) &= ~0x200u; // whoever had joined is gone again
                GameUi.Info("There is nobody to play against.");
                return;
            }
            if (online) StartAsRecruiter(lobby, view);
            else StartSolo(lobby, "not a match for several players, or no session");
        }

        private static void StartAsRecruiter(IntPtr lobby, NetView view)
        {
            // Everyone who joined plays (their game steps them into the circle at the start). The PSP took only those
            // standing in the circle, but a joiner whose circle could not be used was then left out (2026-12-22 test).
            List<MatchRoster.Member> playing = MatchRoster.Joined(Members, MatchWire.Places(_settings) - 1);
            foreach (MatchRoster.Member m in Members)
            {
                if (!playing.Contains(m)) Send(m.Slot, MatchWire.Simple(MatchWire.Cancel)); // over the limit
            }
            Broadcast(MatchWire.Simple(MatchWire.RecruitEnd));
            if (playing.Count == 0)
            {
                StartSolo(lobby, "nobody joined");
                return;
            }
            int ready = 0;
            foreach (MatchRoster.Member m in playing) if (m.Ready) ready++;
            Log.Info("MatchNet: " + ready + " of " + playing.Count + " joiners were in their circle at the start");
            byte[] slots, numbers;
            MatchRoster.Number(view.LocalSlot, playing, out slots, out numbers);
            byte[] start = MatchWire.StartMessage(_settings, slots, numbers);
            foreach (MatchRoster.Member m in playing) Send(m.Slot, start);
            Log.Info("MatchNet: starting with " + slots.Length + " players (session slots " + Join(slots) + ")");
            BeginMatch(lobby, view, slots, numbers);
            _startMatch(lobby); // PSP state 2 -> sub_08A3ACA0: online state 8, match state 5
            Log.Info("MatchNet: lobby start -> match state " + Match(lobby) + ", " + NetLib.Describe());
        }

        /// <summary>Nobody to play with: run the single-player start the terminal would have run offline.</summary>
        private static void StartSolo(IntPtr lobby, string why)
        {
            Log.Info("MatchNet: starting solo (" + why + ")");
            byte[] settings = _settings ?? ReadSettings(lobby);
            if (settings[0] == ArenaType && settings[4] == ArenaPlayers) settings[4] = 1; // back to what the terminal wrote
            WriteSettings(lobby, settings);
            // sub_14034B9A0's offline branch: the match info, then state 1 (whose 0x200 handling starts the match)
            byte* info = (byte*)Native.Rva(RvaNetInfo);
            for (int i = 0; i < MatchWire.SettingsBytes; i++) info[i] = settings[i];
            info[8] = 0;
            info[0xA] = (byte)(settings[1] != 0 ? 1 : 0);
            info[0xB] = (byte)(settings[2] == 0 ? 4 : 0);
            *(short*)((byte*)lobby + LobbyMatch) = 1;
            RestoreLibraryLobby();
            Members.Clear();
            SetPhase(Phase.Idle);
            Status = "";
        }

        private static void StopRecruiting(IntPtr lobby, string why)
        {
            if (_settings != null && MatchWire.IsShared(_settings[0]))
            {
                foreach (MatchRoster.Member m in Members) Send(m.Slot, MatchWire.Simple(MatchWire.Cancel));
                Broadcast(MatchWire.Simple(MatchWire.RecruitEnd));
            }
            Log.Info("MatchNet: stopped recruiting (" + why + ")");
            RestoreLibraryLobby();
            Members.Clear();
            SetPhase(Phase.Idle);
        }

        // ---------------------------------------------------------------- joiner

        private static void TryJoin(IntPtr lobby, int onlineState, NetView view, byte recruiter)
        {
            bool back = !Recruiting.ContainsKey(recruiter) && SeatIn(recruiter, view) >= 0;
            if (!CanJoin || (!back && !Recruiting.ContainsKey(recruiter)) || recruiter == view.LocalSlot)
            {
                Log.Info("MatchNet: join request ignored (phase " + _phase + ", online state " + onlineState + ")");
                Notice("Can't join right now: stand in the online lobby with nothing else open.");
                _joinFromCircle = false;
                return;
            }
            int net = LobbyNet.NetSlotOf(recruiter);
            if (_joinMatch(lobby, net < 0 ? 0 : net) == 0) // needs library state 0x0C; sets match state 3 and the waiting pose
            {
                Log.Info("MatchNet: the lobby refused to join (" + NetLib.Describe() + ")");
                _joinFromCircle = false;
                return;
            }
            _recruiter = recruiter;
            _reportedCircle = false;
            _enterOnAccept = _joinFromCircle;
            _joinFromCircle = false;
            NetLib.ConnState = ConnJoining; // PSP: target selected, waiting to be accepted
            _returning = back;
            Send(recruiter, back ? MatchWire.ReturnMessage(OwnClass(), OwnDeck()) : MatchWire.Simple(MatchWire.Join));
            SetPhase(Phase.Joining);
            Status = back ? "Rejoining the match..." : "Joining...";
            Log.Info("MatchNet: asked session slot " + recruiter + (back ? " for the seat in its running match" : " to join its match"));
        }

        private static void TickJoining(IntPtr lobby, int onlineState, NetView view)
        {
            if (lobby == IntPtr.Zero || onlineState != 7 || Match(lobby) != 3 || FindMember(view, _recruiter) == null)
            {
                FailJoin(lobby, "the lobby or the recruiter went away", false);
                return;
            }
            if (Clock.ElapsedMilliseconds - _phaseSinceMs > JoinTimeoutMs) FailJoin(lobby, "no answer from the recruiter", true);
        }

        /// <summary>PSP state 3 on 0x15 (0x08A3A670): joined; take the recruiter's settings, light the circle, state 4.</summary>
        private static void TakeSettings(IntPtr lobby, byte[] settings)
        {
            NetLib.ConnState = ConnJoined;
            NetLib.Flags = (NetLib.Flags & ~FlagInCircle) | FlagInGroup;
            _settings = settings;
            WriteSettings(lobby, settings);
            byte* lob = (byte*)lobby;
            *(short*)(lob + LobbyMatch) = 4;
            *(float*)(lob + LobbyTimer) = 0f;
            LightCentre(lobby);
            IntPtr local = NetPlayers.ManagerLocalPlayer;
            if (local != IntPtr.Zero) *(uint*)((byte*)local + 0x31C) &= 0x7FFFFFFFu;
            SetPhase(Phase.Joined);
            _recruiterHeardMs = Clock.ElapsedMilliseconds;
        }

        private static void Accepted(IntPtr lobby, byte[] settings)
        {
            TakeSettings(lobby, settings);
            Status = "Joined: wait for the recruiter to start the match.";
            Log.Info("MatchNet: accepted for " + Article(MatchWire.What(settings)) + ", index " + settings[5] + " -> " + NetLib.Describe());
            string name = NameOf(NetService.View, _recruiter);
            if (_enterOnAccept && EnterCircleAsJoiner(lobby) != 0)
            {
                // the player answered Yes standing in the circle: they are in it now, as after the circle's reaction
                Log.Info("MatchNet: entered the centre circle after joining");
                GameUi.Info("You joined " + name + "'s match. Wait in the circle for " + name + " to start it.");
            }
            else GameUi.Info("You joined " + name + "'s match. Wait for " + name + " to start it.");
            _enterOnAccept = false;
        }

        private static void FailJoin(IntPtr lobby, string why, bool tellRecruiter)
        {
            Log.Info("MatchNet: join failed (" + why + ")");
            _enterOnAccept = false;
            if (tellRecruiter) Send(_recruiter, MatchWire.Simple(MatchWire.Leave));
            RestoreLibraryLobby();
            if (lobby != IntPtr.Zero && Match(lobby) == 3)
            {
                *(short*)((byte*)lobby + LobbyMatch) = 0;
                Release();
                _showMessage(lobby, 1, 0x1C008002, 0, 0f); // as sub_14034DD90 does when joining fails
            }
            SetPhase(Phase.Idle);
            string text = (_returning ? "Could not rejoin: " : "Could not join: ") + why + ".";
            Notice(text);
            if (!_returning) return;
            _noReturnUntilMs = Clock.ElapsedMilliseconds + AskAgainMs;
            GameUi.Info(text);
        }

        private static void TickJoined(IntPtr lobby, int onlineState, NetView view)
        {
            if (lobby == IntPtr.Zero || onlineState != 7 || Match(lobby) != 4)
            {
                // left the circle's match at the terminal, a transporter, or the game cancelled state 4
                Send(_recruiter, MatchWire.Simple(MatchWire.Leave));
                Log.Info("MatchNet: left the joined match (match state " + (lobby == IntPtr.Zero ? -1 : Match(lobby)) + ")");
                RestoreLibraryLobby();
                SetPhase(Phase.Idle);
                return;
            }
            if (FindMember(view, _recruiter) == null)
            {
                Log.Info("MatchNet: the recruiter left the session");
                RestoreLibraryLobby(); // state 4 then cancels by itself (0x1C008003)
                SetPhase(Phase.Idle);
                return;
            }
            if (MatchRules.RecruiterQuiet(_recruiterHeardMs, Clock.ElapsedMilliseconds))
            {
                // the recruiter repeats its Recruit every 3 s until it starts: without them the start is not coming
                Send(_recruiter, MatchWire.Simple(MatchWire.Leave));
                Log.Info("MatchNet: no Recruit or start from the recruiter for " + MatchRules.RecruiterQuietMs / 1000 + " s, left the joined match");
                RestoreLibraryLobby();
                SetPhase(Phase.Idle);
                Notice("The recruiter stopped answering: left the match.");
                return;
            }
            bool inCircle = (Flags(lobby) & 0x80) != 0;
            if (inCircle != _reportedCircle)
            {
                _reportedCircle = inCircle;
                Send(_recruiter, MatchWire.ReadyMessage(inCircle));
            }
        }

        private static void StartAsJoiner(IntPtr lobby, NetView view, MatchWire.Message m)
        {
            if (lobby == IntPtr.Zero || Match(lobby) != 4)
            {
                Log.Info("MatchNet: the match started while this player was no longer in it (match state " +
                         (lobby == IntPtr.Zero ? -1 : Match(lobby)) + ")");
                Send(_recruiter, MatchWire.Simple(MatchWire.Leave));
                RestoreLibraryLobby();
                SetPhase(Phase.Idle);
                return;
            }
            if ((Flags(lobby) & 0x80) == 0)
            {
                // the game starts only players in the circle (state 4 checks library flag 0x20): step in now
                int entered = EnterCircleAsJoiner(lobby);
                Log.Info("MatchNet: stepped into the centre circle for the start (" + (entered != 0 ? "ok" : "refused") + ")");
                if (entered == 0)
                {
                    Send(_recruiter, MatchWire.Simple(MatchWire.Leave));
                    RestoreLibraryLobby();
                    SetPhase(Phase.Idle);
                    return;
                }
            }
            int me = Array.IndexOf(m.MemberSlots, view.LocalSlot);
            if (me < 0)
            {
                Log.Info("MatchNet: the start did not list this player");
                RestoreLibraryLobby();
                SetPhase(Phase.Idle);
                return;
            }
            _settings = m.Settings;
            WriteSettings(lobby, m.Settings);
            BeginMatch(lobby, view, m.MemberSlots, m.MemberNumbers);
            // State 4 (sub_14034CB20) now sees 0x18 with flags 0x20 and 0x40 and starts the match itself.
            Log.Info("MatchNet: start received as player " + _myNumber + " of " + m.MemberSlots.Length);
        }

        // ---------------------------------------------------------------- both: start and the match itself

        private static void BeginMatch(IntPtr lobby, NetView view, byte[] slots, byte[] numbers)
        {
            _rosterSlots = slots;
            _rosterNumbers = numbers;
            _myNumber = numbers[Array.IndexOf(slots, view.LocalSlot)];
            _rosterApplied = false;
            for (int i = 0; i < Repaired.Length; i++) { Repaired[i] = false; ClassReported[i] = false; }
            _lastArenaState = "";
            _arenaSeen = IntPtr.Zero;
            _arenaKind = 0;
            _arenaGoneSinceMs = -1;
            _reachedArenaRoom = false;
            _masterLogged = false;
            _startLobby = lobby;
            _arenaStopped = _left = _leaveRequested = _canLeave = _leftLobby = false;
            _gameGoneSinceMs = -1;
            _stopText = null;
            _askBackTo = -1;
            _nextRunningMs = 0;
            AtStart.Clear();
            Returned.Clear();
            MatchReturn.Begin(_myNumber);
            FrameWatch.BeginMatch();
            // Match members other than me take net slots 1..n-1 in number order: the arena reads slots 1 and 2.
            var others = new List<int>();
            for (int n = 0; n < MatchWire.MostMembers; n++)
            {
                int i = Array.IndexOf(numbers, (byte)n);
                if (i >= 0 && slots[i] != view.LocalSlot) others.Add(slots[i]);
            }
            LobbyNet.PlaceMatchMembers(others);
            if (MatchWire.HasPresetDecks(_settings)) VersusMatch.PutOwnDeckAway();
            byte* lob = (byte*)lobby;
            *(uint*)(lob + LobbyFlags) |= 1u;               // the lobby's online bit: start state 5, the launcher's online branch
            *(int*)Native.Rva(NetPlayers.RvaNetGameFlag) = 1; // read by the arena (sub_14034DD50) and the name lookups
            // Which battle's bonus challenge counts and pays (CBonusMgr, docs/RE-NOTES.md §18). Only the recruiter's
            // start question stores it; a joiner kept the initial 16, one past the table, and its results screen read
            // memory behind it ("Bonus x19123176.00", 9999 medals; 2026-12-22, seventh test).
            if (_settings != null && _settings[0] == ArenaType && _settings[5] < MatchWire.ArenaBattles) *(int*)Native.Rva(RvaBonusIndex) = _settings[5];
            lob[LobbyExpected] = (byte)slots.Length;
            lob[LobbyExpectedPrev] = 0;
            NetLib.ConnState = ConnMembersSet;              // PSP 0x18: every member has the list
            NetLib.Flags = NetLib.Flags | FlagMembersSet;
            SetPhase(Phase.Starting);
            Status = "Starting the match...";
        }

        private static void TickMatch(GameSnapshot g, IntPtr lobby, NetView view)
        {
            // Lobby state 5 turns the library "network on" (0x18 -> 0x13, flag 0x80). On PSP the library then moved
            // to the match's own ad-hoc group and numbered the players; here the session already connects everyone.
            if (!_rosterApplied && NetLib.ConnState == ConnNetGame) ApplyRoster(view);
            if (HasOwnNetcode)
            {
                TickOwnNetcode(lobby);
                return;
            }

            bool versus = IsVersus;
            IntPtr arena = versus ? new IntPtr(VersusMatch.Object) : *(IntPtr*)Native.Rva(RvaArena);
            if (_phase == Phase.Starting)
            {
                if (arena != IntPtr.Zero)
                {
                    SetPhase(Phase.Launched);
                    Status = "In the match.";
                    ArenaChanged(arena);
                }
                else if (Clock.ElapsedMilliseconds - _phaseSinceMs > LaunchTimeoutMs)
                {
                    Log.Warn("MatchNet: the match did not launch within " + LaunchTimeoutMs / 1000 + " s (" + NetLib.Describe() + ")");
                    EndMatch("launch timed out");
                }
                return;
            }
            if (arena == IntPtr.Zero)
            {
                ArenaGone(g, lobby);
                return;
            }
            if (arena != _arenaSeen) ArenaChanged(arena);
            _arenaGoneSinceMs = -1;
            KeepHost();
            if (versus)
            {
                VersusMatch.LogState((byte*)arena, (int*)Native.Rva(NetLib.RvaPlayerWords));
                VersusMatch.KeepPatience((byte*)arena, GameUi.MenuOpen);
                RepairMatchPlayers();
                return;
            }
            LogArena(arena);
            RepairMatchPlayers();
            if (EnemySync.Installed) EnemySync.Tick();
            byte* a = (byte*)arena;
            if (a[MatchArena.Phase] == MatchArena.PhaseStopped) _arenaStopped = true;
            if (a[MatchArena.Kind] == 4) KeepStartData();
            AnnounceRunning(a, view);
        }

        /// <summary>A new arena object: the one the lobby's launcher made, or the arena room's own.</summary>
        private static void ArenaChanged(IntPtr arena)
        {
            byte* a = (byte*)arena;
            _arenaSeen = arena;
            _arenaKind = a[0xA9]; // set by its setup: 4 = sub_140354E60 (lobby), 5 = sub_140354D90 (arena room), 0 = offline
            if (IsVersus)
            {
                // The same two set-ups under other numbers: 1 = sub_14035F880 (lobby), 2 = sub_14035ED40 (stage).
                byte kind = a[VersusMatch.Kind];
                _arenaKind = (byte)(kind == VersusMatch.StageKind ? 5 : kind == VersusMatch.LobbyKind ? 4 : 0);
                if (!_reachedArenaRoom) VersusMatch.Begin();
            }
            if (_arenaKind == 5)
            {
                _reachedArenaRoom = true;
                for (int i = 0; i < ClassReported.Length; i++) ClassReported[i] = false;
            }
            if (_reachedArenaRoom && _arenaKind != 5)
            {
                // Leaving the arena room cleared the network-game flag (ArenaGone); an arena built after that set itself
                // up offline. Not seen in any test: put the flag back for what follows and say so.
                *(int*)Native.Rva(NetPlayers.RvaNetGameFlag) = 1;
                Log.Warn("MatchNet: an arena object was built after the arena room (another room?); it runs offline");
            }
            Log.Info("MatchNet: " + (IsVersus ? "versus" : "arena") + " object " + Native.Hex(arena) + (_arenaKind == 4 ? " (set up in the lobby)" :
                _arenaKind == 5 ? " (in the arena room)" : " (OFFLINE, payload kind " + _arenaKind + ": the network-game flag was clear)") +
                ", host flag " + NetLib.GameMaster + ", scripts' host answer " + (_scriptMaster == IntPtr.Zero ? -1 : *(int*)_scriptMaster) +
                ", input mask 0x" + GameUi.InputMask.ToString("X") + " -> " + NetLib.Describe());
        }

        /// <summary>
        /// The arena object is gone. That happens twice in a match: phase 2 changes the map, the launcher's arena
        /// object goes with the lobby and the arena room's player manager builds a new one (0x14026A493, set up by
        /// sub_140354D90); and at the end, when the player leaves the arena room for the lobby. Ending the match at
        /// the first gap stopped the network during the map change, and each player then ran their own match
        /// (2026-12-22 test). The match ends when the lobby is back, when the player left the Mirage Arena, or when no
        /// arena came back at all. A versus match also goes from one stage to the next; its way home is where the game has
        /// switched the network off (sub_14035EB10: sub_1401AD9D0).
        /// </summary>
        private static void ArenaGone(GameSnapshot g, IntPtr lobby)
        {
            long now = Clock.ElapsedMilliseconds;
            if (_arenaGoneSinceMs < 0)
            {
                _arenaGoneSinceMs = now;
                bool leaving = IsVersus ? !NetworkOn : _arenaKind == 5;
                Log.Info("MatchNet: the arena object is gone (" + (leaving ? "leaving the arena room" : "the map change into the arena") +
                         "); the match keeps running -> " + NetLib.Describe());
                if (leaving)
                {
                    // The next lobby copies the network-game flag into its online bit when it is built (0x14034ADD9)
                    // and would then try to go online by itself; MirageNet's own lobby flow takes it online instead.
                    *(int*)Native.Rva(NetPlayers.RvaNetGameFlag) = 0;
                }
                _arenaSeen = IntPtr.Zero;
                _stallLogged = false;
            }
            if (!_stallLogged && lobby == IntPtr.Zero && now - _arenaGoneSinceMs > StallReportMs)
            {
                // A map change takes a second or two. Say what the game decides the arena room's set-up from, once.
                _stallLogged = true;
                byte* manager = NetPlayers.Manager;
                Log.Warn(string.Format("MatchNet: still no arena object {0} s after the map change: world {1} room {2}, player manager {3}, " +
                    "manager flags 0x{4:X8} (match load 0x20000000), network-game flag {5}, local player {6}, input mask 0x{7:X} -> {8}",
                    StallReportMs / 1000, g.World, g.Room, manager == null ? "none" : "mode " + *(int*)(manager + 0x154),
                    NetPlayers.ManagerFlags, *(int*)Native.Rva(NetPlayers.RvaNetGameFlag), NetPlayers.ManagerLocalPlayer != IntPtr.Zero ? "yes" : "no",
                    GameUi.InputMask, NetLib.Describe()));
            }
            var limits = new MatchRules.GapLimits { ArenaWorld = WorldMirageArena, SameLobbyMs = SameLobbyMs, LeftWorldMs = LeftWorldMs, TimeoutMs = ArenaGoneTimeoutMs };
            switch (MatchRules.Gap(lobby != IntPtr.Zero, lobby == _startLobby, _reachedArenaRoom, g.World, now - _arenaGoneSinceMs, limits))
            {
                case MatchRules.ArenaGap.BackInLobby:
                    EndMatch(_reachedArenaRoom ? "back in the lobby" : "back in the lobby before the arena room");
                    break;
                case MatchRules.ArenaGap.LeftWorld:
                    EndMatch("left the Mirage Arena (world " + g.World + ")");
                    break;
                case MatchRules.ArenaGap.TimedOut:
                    EndMatch("no arena for " + ArenaGoneTimeoutMs / 1000 + " s");
                    break;
            }
        }

        /// <summary>The host flag the PSP's NetPdpA_Create set; re-asserted in case anything cleared it.</summary>
        private static void KeepHost()
        {
            int want = _myNumber == 0 ? 1 : 0;
            if (NetLib.GameMaster == want) return;
            NetLib.GameMaster = want;
            if (_masterLogged) return;
            _masterLogged = true;
            Log.Info("MatchNet: the host flag had been reset; set it back to " + want);
        }

        private static void ApplyRoster(NetView view)
        {
            // Every game counts the match's enemies from here, before the arena spawns any (EnemySync).
            EnemySync.Reset("match start");
            GimmickSync.Reset("match start");
            SharedPrizes.Reset();
            // PSP match-mode entry (0x088C48AC -> NetPdpA_Create): every channel-A buffer starts empty and every
            // slot's packet stamps at 0, so nothing from the lobby is mistaken for match data. The arena object does
            // not exist yet (the launcher waits for 0x1B), and the next packets refill the members' slots.
            for (int i = 0; i < NetLib.MaxSlots; i++) NetLib.Clear(NetLib.SlotA(i), NetLib.SlotStride);
            float* last = (float*)Native.Rva(NetLib.RvaLastTime), interval = (float*)Native.Rva(NetLib.RvaInterval);
            for (int i = 0; i < NetLib.MaxSlots; i++) { last[i] = 0f; interval[i] = 0f; }
            int* words = (int*)Native.Rva(NetLib.RvaPlayerWords);
            for (int i = 0; i < NetLib.MaxSlots; i++) words[i] = -1;
            words[0] = _myNumber;
            for (int i = 0; i < _rosterSlots.Length; i++)
            {
                if (_rosterSlots[i] == view.LocalSlot) continue;
                int net = LobbyNet.NetSlotOf(_rosterSlots[i]);
                if (net > 0) words[net] = _rosterNumbers[i];
                else Log.Warn("MatchNet: no net slot for session slot " + _rosterSlots[i] + " (no lobby data from it yet)");
            }
            *(int*)Native.Rva(NetLib.RvaPlayerCount) = _rosterSlots.Length;
            // Profile 0 (sub_1401AD420(0) -> the name the arena sends) holds my nickname.
            byte* p0 = NetLib.Profile(0);
            if (p0[0] == 0)
            {
                byte* nick = (byte*)Native.Rva(NetLib.RvaNickname);
                for (int i = 0; i < 16 && nick[i] != 0; i++) p0[i] = nick[i];
            }
            NetLib.RequestedMode = 3; // sub_1401ACC10: mode 3, conn 0x1B (0x1401AC7C0 also clears the host flag)
            NetLib.GameUpdate();
            // PSP NetPdpA_Create: the recruiter (player 0) hosts the match. The enemies' takeover check reads the flag
            // (0x1401AD6D0) and the arena's scripts ask IsNowGameMaster, so only the host runs the enemies and the
            // others' enemies follow the host's records.
            NetLib.GameMaster = _myNumber == 0 ? 1 : 0;
            SetScriptMaster(_myNumber == 0);
            _rosterApplied = true;
            var byNet = new string[NetLib.MaxSlots];
            for (int i = 0; i < byNet.Length; i++) byNet[i] = words[i].ToString();
            Log.Info(string.Format("MatchNet: players numbered (me {0}, by net slot {1}, count {2}, {3}) -> {4}", _myNumber,
                string.Join(" ", byNet), _rosterSlots.Length, _myNumber == 0 ? "host: runs the enemies" : "follows the host's enemies",
                NetLib.Describe()));
        }

        /// <summary>
        /// The PSP's match branch of the player network setup (0x08989878, modes 7/8), which the PC reduced to the
        /// number/colour call: local player kind 3; remote players kind 4, the remote flag, the sender's name, and whose
        /// side they are on. Runs for players the arena created since the last frame.
        /// </summary>
        internal static void RepairMatchPlayers()
        {
            byte* info = (byte*)Native.Rva(RvaNetInfo);
            GameState.ForEachPlayer(p =>
            {
                if (p.Dying) return;
                byte* pl = (byte*)p.Address;
                if ((*(uint*)(pl + 0x318) & 0x80000000u) == 0) return; // not set up for the network yet
                byte* manager = *(byte**)(pl + 0x360);
                if (manager == null) return;
                int mode = *(int*)(manager + 0x154);
                if (mode != 7 && mode != 8) return;
                int net = pl[PlayerSync.NetId];
                if (net >= NetLib.MaxSlots) return;
                byte kind = pl[PlayerSync.Kind];
                if (net == 0)
                {
                    if (kind == 3) return;
                    pl[PlayerSync.Kind] = 3;
                    byte* a0 = NetLib.SlotA(0);
                    byte* p0 = NetLib.Profile(0);
                    for (int i = 0; i < NetLib.ProfileBytes; i++) { pl[0x710 + i] = p0[i]; a0[0x10 + i] = p0[i]; }
                    PlayerSync.TerminateNickname(pl + 0x710);
                    a0[0x9A] = info[8];
                    a0[0x9D] = info[0xA];
                    a0[0x9E] = info[0xB];
                    if (!Repaired[0])
                    {
                        Repaired[0] = true;
                        Log.Info("MatchNet: local match player set up (kind 3, number " + pl[PlayerSync.Number] + ", team " + info[0xA] + ")");
                    }
                    return;
                }
                if (kind == 4) return;
                byte* a = NetLib.SlotA(net);
                pl[PlayerSync.Kind] = 4;
                *(uint*)(pl + 0x318) |= 0x40000000u;  // remote
                for (int i = 0; i < NetLib.ProfileBytes; i++) pl[0x710 + i] = a[0x10 + i];
                PlayerSync.TerminateNickname(pl + 0x710);
                // The body colour (A[net] +0x0C) follows with the first unpacked packet (PlayerSync.TakeColour).
                bool ally = a[0x01] == 5 || VersusMatch.IsAlly(info[0xA], a[0x9D]);
                VersusMatch.SetSide(pl, ally); // and every frame with their state
                if (!ally) VersusMatch.ArmOpponent(pl);
                if (!Repaired[net])
                {
                    Repaired[net] = true;
                    Log.Info(string.Format("MatchNet: remote match player in net slot {0} set up (kind 4, number {1}, {2})", net,
                        pl[PlayerSync.Number], ally ? "ally" : "opponent"));
                }
            });
        }

        /// <summary>
        /// The arena object's phase and sub-steps, the slot states it sees and the local player's setup, whenever any
        /// of them changes (what the first match tests need to show).
        /// </summary>
        private static void LogArena(IntPtr arena)
        {
            byte* a = (byte*)arena;
            string local = "no local player";
            IntPtr lp = NetPlayers.ManagerLocalPlayer;
            if (lp != IntPtr.Zero)
            {
                byte* pl = (byte*)lp;
                byte* manager = *(byte**)(pl + 0x360);
                local = string.Format("local kind {0} number {1} mode {2}", pl[PlayerSync.Kind], pl[PlayerSync.Number],
                    manager == null ? -1 : *(int*)(manager + 0x154));
            }
            byte* a0 = NetLib.SlotA(0), a1 = NetLib.SlotA(1), a2 = NetLib.SlotA(2);
            int* words = (int*)Native.Rva(NetLib.RvaPlayerWords);
            string s = string.Format("phase {0} steps {1}/{2}/{3}{23} flags 0x{4:X} host slot {5} slots {6}/{7} present {8}/{9} gone {10}; " +
                "host block phase mine {11} A1 {12}; A1 payload {13} number {14} (word {15}) class {16} handle {17}; A2 payload {18}; " +
                "count {19}, {20}; {21}; host flag {22}", a[0x80], a[0x82], a[0x83], a[0x84], *(uint*)(a + 0x60),
                a[0xA6] == 0xFF ? "?" : a[0xA6].ToString(), a[0xA1], a[0xA2], a[0xA4], a[0xA3], a[0xA5],
                a0[0x44], a1[0x44], a1[1], a1[0x9A], words[1], a1[0x9B], *(int*)(a1 + 0x94) > 0 ? "yes" : "no", a2[1],
                *(int*)Native.Rva(NetLib.RvaPlayerCount), NetLib.Describe(), local, NetLib.GameMaster,
                a[MatchArena.Phase] != MatchArena.PhaseRounds ? "" :
                string.Format(" round {0} of {1} step {2}, {3} done (A1: step {4}, {5} done)", a[MatchArena.NextRound], a[MatchArena.Rounds],
                    a[MatchArena.RoundStep], a[MatchArena.RoundsDone], a1[MatchArena.BufStep], a1[MatchArena.BufRoundsDone]));
            // In the arena room the match preload (sub_14034F270) has loaded every class in the match's class mask;
            // phase 3 creates a remote player only if its model is there (else error 0x1C008001). Checking earlier,
            // in the lobby, would only show the lobby's own character.
            for (int i = 1; i < 3 && _arenaKind == 5; i++)
            {
                byte cls = NetLib.SlotA(i)[0x9B];
                if (cls == 0 || ClassReported[i]) continue;
                ClassReported[i] = true;
                int loaded = _classLoaded(cls);
                Log.Info("MatchNet: net slot " + i + " plays " + CharacterModels.Describe(cls) + "; its model is " + (loaded != 0 ? "loaded" :
                    "NOT loaded in the arena room (match class mask 0x" + ((byte*)Native.Rva(RvaNetInfo))[0x1D1].ToString("X") +
                    "), so the arena will stop the match"));
            }
            // (The numbers of enemies change several times a second in a fight: told, but no reason for a line.)
            if (s == _lastArenaState) return;
            _lastArenaState = s;
            Log.Info("MatchNet: arena " + s + ", enemy records mine " + EnemyRecords(a0) + " A1 " + EnemyRecords(a1));
        }

        /// <summary>
        /// Enemy records in a channel-A buffer (+0x20C, at most 12 of 0x24 bytes from +0x210): the host's enemies
        /// write them (CEnemy vfunc 0x198, sub_1402DA350), everyone else's enemies follow them (vfunc 0x1A0).
        /// </summary>
        private static int EnemyRecords(byte* buffer)
        {
            int n = *(int*)(buffer + 0x20C);
            return n < 0 || n > PlayerSync.MaxEnemyRecords ? -1 : n;
        }

        private static void EndMatch(string why)
        {
            Log.Info("MatchNet: match over (" + why + ") -> " + NetLib.Describe());
            *(int*)Native.Rva(NetPlayers.RvaNetGameFlag) = 0; // MirageNet's lobby flow runs with the flag clear
            VersusMatch.TakeOwnDeckBack();
            EnemySync.Reset("match over");
            GimmickSync.Reset("match over");
            SharedPrizes.Reset();
            Log.Info("MatchNet: " + FrameWatch.EndMatch());
            _canLeave = false;
            if (_arenaStopped && !_left && HostSessionSlot >= 0)
            {
                _askBackTo = HostSessionSlot; // thrown out, not finished: offer the way back once the lobby is there
                _askBackUntilMs = Clock.ElapsedMilliseconds + AskBackMs;
            }
            MatchReturn.End();
            // Undo what the match start filled in, so nothing of this match is read later: the scripts' host answer,
            // the host flag, the player numbers and count, and my number in the match info (a solo start reads it).
            SetScriptMaster(true);
            NetLib.GameMaster = 0;
            int* words = (int*)Native.Rva(NetLib.RvaPlayerWords);
            for (int i = 0; i < NetLib.MaxSlots; i++) words[i] = -1;
            *(int*)Native.Rva(NetLib.RvaPlayerCount) = 0;
            ((byte*)Native.Rva(RvaNetInfo))[8] = 0;
            // The others must stop seeing this player's match state: an empty buffer is not a match payload, so their
            // arenas stop stamping this player's packets and notice the departure as on PSP.
            NetLib.Clear(NetLib.SlotA(0), NetLib.SlotStride);
            _rosterSlots = null;
            _rosterNumbers = null;
            _arenaSeen = IntPtr.Zero;
            _arenaGoneSinceMs = -1;
            Members.Clear();
            SetPhase(Phase.Idle);
            Status = "";
            LobbyNet.MatchEnded(why);
            if (!GameUi.MenuOpen) GameUi.ReleaseMenuInputLock("match over");
        }

        // ---------------------------------------------------------------- back into a running match (MatchReturn)

        /// <summary>
        /// Every match frame before the game's update (LobbyNet): catching up after a return, and enemies that only this
        /// game still has.
        /// </summary>
        internal static void BeforeUpdate(List<MatchReturn.Peer> peers)
        {
            byte* arena = MatchArena.Object;
            long now = Clock.ElapsedMilliseconds;
            MatchReturn.BeforeUpdate(arena, NetLib.SlotA(0), peers, now);
            if (MatchReturn.Failed != null) _stopText = MatchReturn.Failed;
            _canLeave = _phase == Phase.Launched && arena != null && (arena[MatchArena.Phase] == MatchArena.PhaseRoom || arena[MatchArena.Phase] == MatchArena.PhaseRounds);
            if (_leaveRequested)
            {
                _leaveRequested = false;
                if (CanLeave) { _left = true; _stopText = "You left the match."; }
            }
            if (arena == null) return;
            if (_stopText != null)
            {
                Log.Info("MatchNet: stopping the match for this player");
                _stopArena(new IntPtr(arena), 1, StopMessage, GameUi.KeepText(_stopText));
                _stopText = null;
                return;
            }
            if (_myNumber == 0 || !EnemySync.Installed) return;
            foreach (MatchReturn.Peer p in peers)
            {
                if (!p.Host || !MatchReturn.AtSameSpot(arena, p.Last)) continue;
                int added = EnemySync.LetOrphansDie(NetLib.SlotA(0), p.Slot, BitConverter.ToInt32(p.Last, EnemySync.RecordCount), LobbyNet.WorldPassed(p.Net));
                if (added > _orphans) Log.Info("MatchNet: " + added + " enem" + (added == 1 ? "y" : "ies") + " only this game still had: gone now, as for the host");
                _orphans = added;
            }
        }

        private static int _orphans;

        /// <summary>The same for a versus match, which has less to do: nobody comes back, and there are no enemies.</summary>
        internal static void BeforeVersusUpdate()
        {
            byte* versus = VersusMatch.Object;
            _canLeave = _phase == Phase.Launched && VersusMatch.CanLeave(versus);
            if (versus != null)
            {
                VersusMatch.CountHits(versus, NetPlayers.Available ? (byte*)NetPlayers.ManagerLocalPlayer : null);
                VersusMenu.Tick(versus);
                SharedPrizes.Tick(versus, (int*)Native.Rva(NetLib.RvaPlayerWords), NumberOfSlot);
            }
            if (_leaveRequested)
            {
                _leaveRequested = false;
                if (CanLeave) { _left = true; _stopText = "You left the match."; }
            }
            if (versus == null || _stopText == null) return;
            Log.Info("MatchNet: stopping the match for this player");
            VersusMatch.Stop(versus, StopMessage, GameUi.KeepText(_stopText));
            _stopText = null;
        }

        /// <summary>The player number of a match member by session slot, or -1.</summary>
        private static readonly Func<byte, int> NumberOfSlot = NumberOf;

        private static int NumberOf(byte sessionSlot)
        {
            int i = _rosterSlots == null ? -1 : Array.IndexOf(_rosterSlots, sessionSlot);
            return i < 0 ? -1 : _rosterNumbers[i];
        }

        /// <summary>The game's network library is in a match: what it switches off when a versus match or a race goes back to the lobby.</summary>
        internal static bool NetworkOn { get { return NetLib.ConnState == ConnMatch; } }

        /// <summary>Stops the running match for this player with <paramref name="why"/> in the game's message box.</summary>
        internal static void StopWith(string why) { if (_stopText == null) _stopText = why; }

        /// <summary>This player created the running match.</summary>
        public static bool IsHost { get { return Active && _myNumber == 0; } }

        /// <summary>A match runs, in the arena room or the rounds, that this player can leave. Any thread.</summary>
        public static bool CanLeave { get { return _canLeave; } }
        private static volatile bool _canLeave;

        /// <summary>
        /// Leaves the running match: the arena stops for this player as it does after a lost connection, in other words. The
        /// others go on without them (LobbyNet.DropLeavers), and they can come back. Any thread.
        /// </summary>
        public static void LeaveMatch() { _leaveRequested = true; }

        /// <summary>
        /// LobbyNet asks before a match buffer of net slot <paramref name="net"/> reaches the game: a player this arena
        /// counts as gone is taken back once their game has caught up (<see cref="MatchReturn.TakesBack"/>).
        /// </summary>
        internal static bool TakesPacket(int net, int session, byte[] buffer)
        {
            bool back;
            bool take = MatchReturn.TakesBack(MatchArena.Object, net, buffer, out back);
            if (!back) return take;
            LobbyNet.NeedsFigure(net);
            Log.Info("MatchNet: session slot " + session + " is back in the match (net slot " + net + ")");
            GameUi.Info(NameOf(NetService.View, (byte)session) + " is back in the match.");
            return take;
        }

        /// <summary>The arena's handshake (payload kind 4) is only in the buffers for a moment: keep what everyone sent.</summary>
        private static void KeepStartData()
        {
            for (int i = 0; i < MatchWire.MaxMembers; i++)
            {
                MatchWire.PlayerData d = MatchReturn.ReadHandshake(NetLib.SlotA(i));
                if (d != null) AtStart[d.Number] = d;
            }
        }

        /// <summary>Whether this arena sees the member with <paramref name="number"/> playing.</summary>
        private static bool Playing(byte* arena, byte number)
        {
            if (number == _myNumber) return true;
            int* words = (int*)Native.Rva(NetLib.RvaPlayerWords);
            for (int net = 1; net < NetLib.MaxSlots; net++)
                if (words[net] == number) return net < 3 && arena[MatchArena.SlotStates + net] < 3 && !LobbyNet.HasLeftArena(net);
            return false;
        }

        /// <summary>Host: the players who came back, by number, and when (<see cref="MatchRules.SeatsTaken"/>).</summary>
        private static readonly Dictionary<byte, MatchRules.CameBack> Returned = new Dictionary<byte, MatchRules.CameBack>();

        /// <summary>Which seats of the match nobody can take now.</summary>
        private static bool[] SeatsTaken(byte* arena)
        {
            var playing = new bool[_rosterNumbers.Length];
            for (int i = 0; i < playing.Length; i++) playing[i] = Playing(arena, _rosterNumbers[i]);
            return MatchRules.SeatsTaken(_rosterNumbers, playing, Returned, Clock.ElapsedMilliseconds);
        }

        /// <summary>The rounds are running and not over: a player can still come back into them.</summary>
        private static bool RoundsRunning(byte* arena)
        {
            return arena != null && _phase == Phase.Launched && arena[MatchArena.Phase] == MatchArena.PhaseRounds &&
                   arena[MatchArena.RoundStep] < 12 && arena[MatchArena.RoundsDone] < arena[MatchArena.Rounds];
        }

        /// <summary>Host: everyone in the session hears that the match runs, and whose seats are free.</summary>
        private static void AnnounceRunning(byte* arena, NetView view)
        {
            long now = Clock.ElapsedMilliseconds;
            if (_myNumber != 0 || _rosterSlots == null || !RoundsRunning(arena) || now < _nextRunningMs) return;
            _nextRunningMs = now + RunningRepeatMs;
            var classes = new byte[_rosterNumbers.Length];
            for (int i = 0; i < classes.Length; i++)
            {
                MatchWire.PlayerData d;
                if (!AtStart.TryGetValue(_rosterNumbers[i], out d)) return; // never saw their start data: nobody could come back
                classes[i] = d.Class;
            }
            Broadcast(MatchWire.RunningMessage(_settings, arena[MatchArena.NextRound], _rosterSlots, _rosterNumbers, classes, SeatsTaken(arena)));
        }

        /// <summary>Host: a player in the lobby wants their seat in the running match again.</summary>
        private static void OnReturn(byte from, MatchWire.PlayerData who, NetView view)
        {
            byte* arena = MatchArena.Object;
            bool running = _myNumber == 0 && _rosterSlots != null && RoundsRunning(arena);
            byte number;
            byte deny = MatchRules.AnswerReturn(running, running && MatchArena.ChangesRooms(_settings[5]), _rosterSlots, _rosterNumbers,
                running ? SeatsTaken(arena) : null, slot => FindMember(view, slot) != null, AtStart, from, who, out number);
            if (deny != 0)
            {
                Log.Info("MatchNet: session slot " + from + " can't come back: " + MatchRules.DenyText(deny));
                Send(from, MatchWire.DenyMessage(deny));
                return;
            }
            int seat = Array.IndexOf(_rosterNumbers, number);
            if (_rosterSlots[seat] != from)
            {
                LobbyNet.MoveMember(_rosterSlots[seat], from);
                _rosterSlots[seat] = from;
                Broadcast(MatchWire.SeatMessage(number, from));
            }
            // everyone who plays now, and the one coming back, in the order of their numbers (mine is 0)
            var slots = new List<byte>(); var numbers = new List<byte>(); var others = new List<MatchWire.PlayerData>();
            int without = 0;
            for (byte n = 0; n < MatchWire.MaxMembers; n++)
            {
                int i = Array.IndexOf(_rosterNumbers, n);
                if (i < 0) continue;
                if (n != number && !Playing(arena, n)) { without |= 1 << n; continue; }
                slots.Add(_rosterSlots[i]);
                numbers.Add(n);
                if (n != number) others.Add(AtStart[n]);
            }
            Returned[number] = new MatchRules.CameBack { Without = without, AtMs = Clock.ElapsedMilliseconds };
            Send(from, MatchWire.ReturnGoMessage(_settings, slots, numbers, others));
            Log.Info("MatchNet: session slot " + from + " comes back as player " + number + " (round " + arena[MatchArena.NextRound] + ", " + slots.Count + " players)");
        }

        /// <summary>A member's seat moved to another session slot (they left the session and came back).</summary>
        private static void OnSeat(byte from, byte number, byte slot)
        {
            if (!Active || _rosterSlots == null || from != HostSessionSlot || number == _myNumber) return;
            int seat = Array.IndexOf(_rosterNumbers, number);
            if (seat < 0 || _rosterSlots[seat] == slot || Array.IndexOf(_rosterSlots, slot) >= 0) return;
            LobbyNet.MoveMember(_rosterSlots[seat], slot);
            _rosterSlots[seat] = slot;
        }

        /// <summary>The host gave this player's seat back: the game's normal start, then catching up (MatchReturn).</summary>
        private static void GoBack(IntPtr lobby, NetView view, MatchWire.Message m)
        {
            int me = Array.IndexOf(m.MemberSlots, view.LocalSlot);
            if (me < 1)
            {
                FailJoin(lobby, "the match did not list this player", false);
                return;
            }
            TakeSettings(lobby, m.Settings);
            if ((Flags(lobby) & 0x80) == 0 && EnterCircleAsJoiner(lobby) == 0)
            {
                Log.Info("MatchNet: the centre circle refused the way back");
                RestoreLibraryLobby();
                SetPhase(Phase.Idle);
                _noReturnUntilMs = Clock.ElapsedMilliseconds + AskAgainMs;
                Notice("Could not rejoin: the centre circle was not ready. Try again.");
                GameUi.Info("Could not rejoin: the centre circle was not ready. Try again.");
                return;
            }
            _enterOnAccept = false;
            BeginMatch(lobby, view, m.MemberSlots, m.MemberNumbers);
            MatchReturn.FromLobby(m, _myNumber, Clock.ElapsedMilliseconds);
            foreach (MatchWire.PlayerData d in m.Players) AtStart[d.Number] = d;
            Status = "Rejoining the match...";
        }

        private static byte OwnClass() { return *(byte*)Native.Rva(RvaClass); }

        private static byte[] OwnDeck() { return NetLib.Copy((byte*)Native.Rva(NetLib.RvaStatus) + StatusDeck, MatchWire.DeckBytes); }

        /// <summary>This player's free seat in the match the player in <paramref name="host"/> runs (its index), or -1.</summary>
        private static int SeatIn(byte host, NetView view)
        {
            RunningMatch r;
            if (!RunningMatches.TryGetValue(host, out r)) return -1;
            return MatchRules.FreeSeat(r.Info.MemberSlots, r.Info.MemberNumbers, r.Info.MemberPlaying, view.LocalSlot, slot => FindMember(view, slot) != null);
        }

        /// <summary>The host of a running match with a seat for this player's character, or -1.</summary>
        private static int MatchToGoBackTo(NetView view)
        {
            if (Clock.ElapsedMilliseconds < _noReturnUntilMs) return -1;
            foreach (KeyValuePair<byte, RunningMatch> kv in RunningMatches)
            {
                int seat = kv.Key == view.LocalSlot ? -1 : SeatIn(kv.Key, view);
                if (seat >= 0 && kv.Value.Info.MemberClasses[seat] == OwnClass()) return kv.Key;
            }
            return -1;
        }

        /// <summary>Thrown out of a match that goes on: once the lobby is there, the game asks right away, wherever you stand.</summary>
        private static void AskToGoBack(NetView view)
        {
            if (_askBackTo < 0) return;
            if (Clock.ElapsedMilliseconds > _askBackUntilMs) { _askBackTo = -1; return; }
            if (!_offerBack || _offered != _askBackTo || !GameUi.Idle || GameUi.Asking || InGameLink.Busy) return;
            byte host = (byte)_askBackTo;
            if (GameUi.Ask("You dropped out of " + NameOf(view, host) + "'s arena match.\nRejoin it?", yes => { if (yes) { _joinFromCircle = true; RequestJoin(host); } }))
                _askBackTo = -1;
        }

        private static void DropOldRunning(NetView view)
        {
            if (RunningMatches.Count == 0) return;
            long now = Clock.ElapsedMilliseconds;
            foreach (byte host in new List<byte>(RunningMatches.Keys))
                if (now - RunningMatches[host].HeardMs > RunningHeardMs || FindMember(view, host) == null) RunningMatches.Remove(host);
        }

        // ---------------------------------------------------------------- messages

        private static void ProcessInbox(NetView view, IntPtr lobby)
        {
            KeyValuePair<byte, byte[]> e;
            while (TakeQueued(out e))
            {
                MatchWire.Message m;
                if (!MatchWire.TryRead(e.Value, out m))
                {
                    Log.Info("MatchNet: dropped a malformed match message from session slot " + e.Key);
                    continue;
                }
                byte from = e.Key;
                if (from == view.LocalSlot) continue;
                if (from == _recruiter) _recruiterHeardMs = Clock.ElapsedMilliseconds;
                if (m.Settings != null && m.Kind != MatchWire.Start && (!MatchWire.ValidSettings(m.Settings) ||
                    ((m.Kind == MatchWire.Running || m.Kind == MatchWire.ReturnGo) && m.Settings[0] != ArenaType)))
                {
                    Log.Info("MatchNet: dropped a " + MatchWire.KindName(m.Kind) + " from session slot " + from + " with settings a recruiter does not send");
                    continue;
                }
                switch (m.Kind)
                {
                    case MatchWire.Recruit:
                        if (Recruiting.ContainsKey(from) || MatchRules.RecruitAllowed(RecruitEndedMs, from, Clock.ElapsedMilliseconds))
                            Recruiting[from] = m.Settings;
                        break;
                    case MatchWire.RecruitEnd:
                        if (Recruiting.Remove(from)) RecruitEndedMs[from] = Clock.ElapsedMilliseconds;
                        break;
                    case MatchWire.Join: OnJoin(from); break;
                    case MatchWire.Ready: OnMemberReady(from, m.Value != 0); break;
                    case MatchWire.Leave: OnMemberLeave(from); break;
                    case MatchWire.Accept:
                        if (_phase == Phase.Joining && from == _recruiter && lobby != IntPtr.Zero) Accepted(lobby, m.Settings);
                        break;
                    case MatchWire.Deny:
                        if (_phase == Phase.Joining && from == _recruiter)
                        {
                            if (!_returning) _refusedBy = from;
                            FailJoin(lobby, MatchRules.DenyText(m.Value), false);
                        }
                        break;
                    case MatchWire.Running:
                        RunningMatches[from] = new RunningMatch { Info = m, HeardMs = Clock.ElapsedMilliseconds };
                        break;
                    case MatchWire.Return: OnReturn(from, m.Players[0], view); break;
                    case MatchWire.ReturnGo:
                        if (_phase == Phase.Joining && _returning && from == _recruiter && lobby != IntPtr.Zero) GoBack(lobby, view, m);
                        break;
                    case MatchWire.Seat: OnSeat(from, m.MemberNumbers[0], m.MemberSlots[0]); break;
                    case MatchWire.Cancel:
                        if ((_phase == Phase.Joined || _phase == Phase.Joining) && from == _recruiter)
                        {
                            Log.Info("MatchNet: the recruiter called the match off");
                            if (_phase == Phase.Joining) FailJoin(lobby, "the recruiter called the match off", false);
                            else { RestoreLibraryLobby(); SetPhase(Phase.Idle); Notice("The recruiter called the match off."); }
                        }
                        break;
                    case MatchWire.Start:
                        if (_phase != Phase.Joined || from != _recruiter) break;
                        if (!MatchWire.ValidStart(m, _settings))
                        {
                            Log.Info("MatchNet: dropped a start whose settings differ from the accepted ones or allow fewer members");
                            break;
                        }
                        StartAsJoiner(lobby, view, m);
                        break;
                }
            }
        }

        private static void OnJoin(byte from)
        {
            if (_phase != Phase.Recruiting || _settings == null || !MatchWire.IsShared(_settings[0]))
            {
                Send(from, MatchWire.DenyMessage(MatchWire.DenyNotRecruiting));
                return;
            }
            if (Members.Exists(x => x.Slot == from))
            {
                Send(from, MatchWire.AcceptMessage(_settings)); // a retry
                return;
            }
            if (Members.Count >= MatchWire.Places(_settings) - 1)
            {
                Send(from, MatchWire.DenyMessage(MatchWire.DenyFull));
                Log.Info("MatchNet: session slot " + from + " asked to join a full match");
                return;
            }
            Members.Add(new MatchRoster.Member { Slot = from });
            Send(from, MatchWire.AcceptMessage(_settings));
            Log.Info("MatchNet: session slot " + from + " joined (" + Members.Count + " joined)");
            InfoFrom(from, MatchRules.BannerKind.Joined, NameOf(NetService.View, from) + " joined your match.");
        }

        private static void OnMemberReady(byte from, bool ready)
        {
            if (_phase != Phase.Recruiting) return;
            MatchRoster.Member m = Members.Find(x => x.Slot == from);
            if (m == null) return;
            if (m.Ready == ready) return;
            m.Ready = ready;
            Log.Info("MatchNet: session slot " + from + (ready ? " stepped into" : " left") + " the circle");
            InfoFrom(from, ready ? MatchRules.BannerKind.InCircle : MatchRules.BannerKind.OutOfCircle,
                     NameOf(NetService.View, from) + (ready ? " is in the circle, ready to start." : " stepped out of the circle."));
        }

        private static void OnMemberLeave(byte from)
        {
            if (_phase != Phase.Recruiting) return;
            if (Members.RemoveAll(x => x.Slot == from) == 0) return;
            Log.Info("MatchNet: session slot " + from + " left the match");
            InfoFrom(from, MatchRules.BannerKind.Left, NameOf(NetService.View, from) + " left your match.");
        }

        private static readonly Dictionary<int, long> BannerShownMs = new Dictionary<int, long>();   // player and kind: its last banner
        private static readonly Dictionary<byte, long> RecruitEndedMs = new Dictionary<byte, long>(); // session slot: its last RecruitEnd

        /// <summary>
        /// An info banner about another player, at most one of each kind per player every
        /// <see cref="MatchRules.BannerGapMs"/>. True if the game showed it.
        /// </summary>
        private static bool InfoFrom(byte from, MatchRules.BannerKind kind, string text)
        {
            return MatchRules.ShowPaced(BannerShownMs, from, kind, Clock.ElapsedMilliseconds, () => GameUi.Info(text));
        }

        // ---------------------------------------------------------------- helpers

        private static void DropGoneRecruiters(NetView view)
        {
            if (Recruiting.Count == 0) return;
            if (!view.InSession)
            {
                Recruiting.Clear();
                return;
            }
            foreach (byte slot in new List<byte>(Recruiting.Keys))
                if (FindMember(view, slot) == null) Recruiting.Remove(slot);
        }

        private static void PublishRecruitments(NetView view)
        {
            Recruitment[] shown = Recruitments;
            var list = new List<Recruitment>();
            int back = Active ? -1 : MatchToGoBackTo(view);
            if (back >= 0) list.Add(new Recruitment { Slot = (byte)back, Settings = RunningMatches[(byte)back].Info.Settings, Running = true });
            foreach (KeyValuePair<byte, byte[]> kv in Recruiting) if (kv.Key != back) list.Add(new Recruitment { Slot = kv.Key, Settings = kv.Value });
            bool same = shown.Length == list.Count;
            for (int i = 0; same && i < shown.Length; i++) same = shown[i].Slot == list[i].Slot && shown[i].Running == list[i].Running;
            if (!same) Recruitments = list.ToArray();
        }

        private static Member FindMember(NetView view, byte slot)
        {
            foreach (Member m in view.Members) if (m.Slot == slot) return m;
            return null;
        }

        /// <summary>Back to the plain online lobby: library state 0x0C without the match flags.</summary>
        private static void RestoreLibraryLobby()
        {
            if (NetLib.Mode == 2) NetLib.ConnState = ConnLobby;
            NetLib.Flags = NetLib.Flags & ~(FlagRecruiter | FlagInGroup | FlagMembersSet);
        }

        private static void Release()
        {
            IntPtr local = NetPlayers.ManagerLocalPlayer;
            if (local != IntPtr.Zero && *(int*)((byte*)local + 0x304) == 0x1C) _unfreeze(local);
        }

        private static void LightCentre(IntPtr lobby)
        {
            int id = *(int*)((byte*)lobby + LobbyCentre);
            IntPtr gimmick = _gimmick(id);
            if (gimmick == IntPtr.Zero) return;
            // The gimmick manager's reaction pick (sub_1401DEAB0) takes the nearest gimmick with +0x190 bit 0x20000
            // whose squared range (+0x1C0) holds the player; +0x1C4 is the command it offers (0x14C: the circle).
            *(uint*)((byte*)gimmick + 0x190) |= 0x20000u;
            *(float*)((byte*)gimmick + 0x1C0) = 9f; // what the lobby resets it to (sub_14034F7D0, sub_14034CB20)
            *(short*)((byte*)gimmick + 0x1C4) = 0x14C;
            _scriptMessage(id, Native.Rva(RvaLightingText), 1);
        }

        /// <summary>The circle's lights off and its reaction disabled, as sub_14034BB50 does when a match is cancelled.</summary>
        private static void DarkenCentre(IntPtr lobby)
        {
            int id = *(int*)((byte*)lobby + LobbyCentre);
            IntPtr gimmick = _gimmick(id);
            if (gimmick == IntPtr.Zero) return;
            *(uint*)((byte*)gimmick + 0x190) &= ~0x20000u;
            _scriptMessage(id, Native.Rva(RvaLightingText), 0);
        }

        /// <summary>A message for Mirage Link that stays up for a few seconds after the phase went back to idle.</summary>
        private static void Notice(string text)
        {
            Status = text;
            _noticeUntilMs = Clock.ElapsedMilliseconds + NoticeMs;
        }

        private static void SetPhase(Phase p)
        {
            if (p != _phase) Log.Info("MatchNet: " + _phase + " -> " + p);
            _phase = p;
            _phaseSinceMs = Clock.ElapsedMilliseconds;
        }

        private static int Match(IntPtr lobby) { return *(short*)((byte*)lobby + LobbyMatch); }
        private static int Menu(IntPtr lobby) { return *(short*)((byte*)lobby + LobbyMenu); }
        private static uint Flags(IntPtr lobby) { return *(uint*)((byte*)lobby + LobbyFlags); }

        private static byte[] ReadSettings(IntPtr lobby)
        {
            var s = new byte[MatchWire.SettingsBytes];
            for (int i = 0; i < s.Length; i++) s[i] = ((byte*)lobby)[LobbySettings + i];
            return s;
        }

        private static void WriteSettings(IntPtr lobby, byte[] s)
        {
            for (int i = 0; i < s.Length; i++) ((byte*)lobby)[LobbySettings + i] = s[i];
        }

        private static void Send(byte toSlot, byte[] payload) { NetService.SendEvent(toSlot, payload); }
        private static void Broadcast(byte[] payload) { NetService.SendEvent(Session.ToAll, payload); }

        private static string Hexes(byte[] b) { return BitConverter.ToString(b).Replace('-', ' '); }
        private static string Join(byte[] b) { return string.Join(",", Array.ConvertAll(b, x => x.ToString())); }

        /// <summary>The game function at <paramref name="rva"/>, if its code starts with <paramref name="expected"/>; throws otherwise.</summary>
        internal static T Bind<T>(long rva, string expected) where T : class
        {
            Verify(rva, expected);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Native.Rva(rva), typeof(T));
        }

        /// <summary>Throws unless the code at <paramref name="rva"/> starts with <paramref name="expected"/>.</summary>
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

    /// <summary>Decisions of the match flow that need no game memory: unit-tested (tests/MatchTests.cs).</summary>
    public static class MatchRules
    {
        /// <summary>
        /// The question at the centre circle for the recruiter of anything but an arena match, in lines that fit the game's box. A
        /// versus match needs someone to play against, so alone it is whether to call it off.
        /// </summary>
        public static string StartQuestion(byte[] settings, int joined)
        {
            if (settings[0] == MatchWire.VersusType)
            {
                if (joined == 0) return "Nobody has joined your versus match yet.\nCall it off?";
                return (joined == 1 ? "1 player has joined." : joined + " players have joined.") + (MatchWire.HasPresetDecks(settings) ? "\nEveryone plays with a preset deck." : "") +
                       (settings[1] != 0 ? "\nStart the match, in teams?" : "\nStart the match, everyone for themselves?");
            }
            bool race = settings[0] == MatchWire.RaceType;
            string where = race ? MatchWire.CourseNames[settings[5]] : "the " + MatchWire.BoardNames[settings[5]];
            if (joined == 0) return "Nobody has joined yet.\n" + (race ? "Race on " : "Play ") + where + " against the computer?";
            return (joined == 1 ? "1 player has joined" : joined + " players have joined") + (joined + 1 < settings[4] ? ", the computer fills in." : ".") +
                   (race ? "\nStart the race on " : "\nStart on ") + where + "?";
        }

        public enum ArenaGap { Wait, BackInLobby, LeftWorld, TimedOut }

        public struct GapLimits
        {
            public int ArenaWorld;     // the Mirage Arena's world (15)
            public long SameLobbyMs;   // the start's own lobby, no arena: the start failed after this long
            public long LeftWorldMs;   // outside the arena's world without an arena: left after this long
            public long TimeoutMs;     // no arena at all: over after this long
        }

        /// <summary>
        /// What a gap without an arena object means. A lobby is back after the arena room, or a new lobby object: the
        /// match is over. The lobby the match started from can outlast the launcher's arena object by a moment while
        /// the map changes into the arena, so only a long gap there means the start failed. Otherwise the map is
        /// changing, unless the player has been outside the Mirage Arena's world, or without any arena, too long.
        /// </summary>
        public static ArenaGap Gap(bool lobbyPresent, bool startLobby, bool reachedArenaRoom, int world, long goneMs, GapLimits limits)
        {
            if (lobbyPresent && (reachedArenaRoom || !startLobby || goneMs > limits.SameLobbyMs)) return ArenaGap.BackInLobby;
            if (!lobbyPresent && world != limits.ArenaWorld && goneMs > limits.LeftWorldMs) return ArenaGap.LeftWorld;
            if (goneMs > limits.TimeoutMs) return ArenaGap.TimedOut;
            return ArenaGap.Wait;
        }

        /// <summary>
        /// Whether the game's input lock (pad mask bit 4) is held with nothing that would release it: no menu, no
        /// message box, and not a recruiter or solo player in the lobby's centre circle (match state 1 or 2), whose
        /// start question opens shortly and releases it when it closes.
        /// </summary>
        public static bool InputLockStuck(ushort mask, bool menuOpen, bool boxOpen, bool inLobby, int matchState, bool inCircle)
        {
            if ((mask & 4) == 0 || menuOpen || boxOpen) return false;
            return !(inLobby && inCircle && (matchState == 1 || matchState == 2));
        }

        /// <summary>
        /// Whether a press at the terminal or centre circle already went to something else: a question of ours, any
        /// message box (also while it closes), Mirage Link's window, or the terminal about to open.
        /// </summary>
        public static bool ReactionTaken(bool asking, bool boxOpen, bool linkBusy, bool terminalComing)
        {
            return asking || boxOpen || linkBusy || terminalComing;
        }

        /// <summary>The shortest time between two info banners of the same kind about the same player.</summary>
        public const long BannerGapMs = 3000;

        /// <summary>What an info banner about another player says.</summary>
        public enum BannerKind { Recruiting, Joined, InCircle, OutOfCircle, Left }

        /// <summary>How long a joiner waits without any message from its recruiter (which repeats every 3 s). The repeat
        /// comes from the recruiter's game thread, so the wait is long enough to outlast a long hitch there.</summary>
        public const long RecruiterQuietMs = 30000;

        /// <summary>Whether a joiner has heard nothing from its recruiter since <paramref name="heardMs"/> for too long.</summary>
        public static bool RecruiterQuiet(long heardMs, long nowMs)
        {
            return nowMs - heardMs > RecruiterQuietMs;
        }

        /// <summary>How long after a player's recruitment ended a new one from them is not taken.</summary>
        public const long RecruitHoldMs = 2000;

        /// <summary>
        /// Shows a banner of <paramref name="kind"/> about <paramref name="slot"/> through <paramref name="show"/> unless
        /// one of the same kind about them was shown in the last <see cref="BannerGapMs"/>. Only a banner the game
        /// showed (<paramref name="show"/> returned true) is recorded in <paramref name="shownMs"/>. True if shown.
        /// </summary>
        public static bool ShowPaced(IDictionary<int, long> shownMs, byte slot, BannerKind kind, long nowMs, Func<bool> show)
        {
            int key = slot * 8 + (int)kind;
            long last;
            if (shownMs.TryGetValue(key, out last) && nowMs - last < BannerGapMs) return false;
            if (!show()) return false;
            shownMs[key] = nowMs;
            return true;
        }

        /// <summary>
        /// The recruiting banner for <paramref name="pick"/> (-1 nobody), once per recruitment: <paramref name="say"/>
        /// is called until it shows the banner, and only then is <paramref name="announced"/> set.
        /// </summary>
        public static void Announce(int pick, ref int announced, Func<bool> say)
        {
            if (pick < 0 || announced == pick) return;
            if (say()) announced = pick;
        }

        /// <summary>
        /// The seat (its index) a player in session slot <paramref name="me"/> can take in a running match, or -1: their own if
        /// they are not playing, else one whose player has left the session. Never the host's (number 0).
        /// </summary>
        public static int FreeSeat(byte[] slots, byte[] numbers, bool[] playing, byte me, Func<byte, bool> inSession)
        {
            int other = -1;
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] == me) return numbers[i] != 0 && !playing[i] ? i : -1; // still playing: no other seat either
                if (other < 0 && numbers[i] != 0 && !playing[i] && !inSession(slots[i])) other = i;
            }
            return other;
        }

        /// <summary>A player who came back into the running match.</summary>
        public sealed class CameBack
        {
            /// <summary>A bit for each player number who was missing then: their arena was made without them.</summary>
            public int Without;
            public long AtMs;
        }

        /// <summary>
        /// Which seats nobody can take: those of the players in the match, and those a player who came back (or is still on
        /// the way) knows nothing of. Two such players in one match would wait for each other's step counters for good.
        /// </summary>
        public static bool[] SeatsTaken(byte[] numbers, bool[] playing, IDictionary<byte, CameBack> cameBack, long nowMs)
        {
            var taken = (bool[])playing.Clone();
            for (int i = 0; i < taken.Length; i++)
                foreach (KeyValuePair<byte, CameBack> c in cameBack)
                {
                    int other = Array.IndexOf(numbers, c.Key);
                    if (c.Key == numbers[i] || other < 0 || (c.Value.Without >> numbers[i] & 1) == 0) continue;
                    taken[i] |= playing[other] || nowMs - c.Value.AtMs < MatchReturn.LimitMs + MatchReturn.GuardMs;
                }
            return taken;
        }

        /// <summary>
        /// The host's answer to a player who wants to come back: 0 and their <paramref name="number"/>, or why not. The other
        /// games loaded the character and the commands of that seat at the start (<paramref name="atStart"/>) and can't show
        /// others.
        /// </summary>
        public static byte AnswerReturn(bool running, bool changesRooms, byte[] slots, byte[] numbers, bool[] playing, Func<byte, bool> inSession,
            IDictionary<byte, MatchWire.PlayerData> atStart, byte from, MatchWire.PlayerData who, out byte number)
        {
            number = 0xFF;
            if (!running) return MatchWire.DenyOver;
            if (changesRooms) return MatchWire.DenyRooms;
            int seat = FreeSeat(slots, numbers, playing, from, inSession);
            MatchWire.PlayerData before;
            if (seat < 0 || !atStart.TryGetValue(numbers[seat], out before)) return MatchWire.DenySeat;
            if (who.Class != before.Class) return MatchWire.DenyCharacter;
            if (!who.Commands().IsSubsetOf(before.Commands())) return MatchWire.DenyDeck;
            number = numbers[seat];
            return 0;
        }

        /// <summary>A refusal in words, to follow "Could not join: ".</summary>
        public static string DenyText(byte reason)
        {
            switch (reason)
            {
                case MatchWire.DenyFull: return "the match is full";
                case MatchWire.DenyOver: return "the match is over or about to end";
                case MatchWire.DenySeat: return "your place in the match is not free";
                case MatchWire.DenyCharacter: return "you started the match with another character";
                case MatchWire.DenyDeck: return "your command deck has commands it did not have when the match started";
                case MatchWire.DenyRooms: return "this battle changes rooms, and there is no way back into it";
                default: return "the recruiter is not recruiting";
            }
        }

        /// <summary>
        /// Whether a recruitment from <paramref name="slot"/> is taken at <paramref name="nowMs"/>: its last one (in
        /// <paramref name="endedMs"/>) ended at least <see cref="RecruitHoldMs"/> before. A recruiter repeats its
        /// Recruit every 3 s, so a real new recruitment is still seen.
        /// </summary>
        public static bool RecruitAllowed(IDictionary<byte, long> endedMs, byte slot, long nowMs)
        {
            long ended;
            return !endedMs.TryGetValue(slot, out ended) || nowMs - ended >= RecruitHoldMs;
        }
    }

    /// <summary>Who plays and with which number: pure logic, unit-tested (tests/MatchTests.cs).</summary>
    public static class MatchRoster
    {
        public sealed class Member
        {
            public byte Slot;   // session slot
            public bool Ready;  // in the centre circle
        }

        /// <summary>Everyone who joined, in the order they joined, at most <paramref name="limit"/>.</summary>
        public static List<Member> Joined(IList<Member> joined, int limit)
        {
            var r = new List<Member>();
            foreach (Member m in joined)
            {
                if (r.Count >= limit) break;
                r.Add(m);
            }
            return r;
        }

        /// <summary>Joiners standing in the circle, in the order they joined, at most <paramref name="limit"/>.</summary>
        public static List<Member> Playing(IList<Member> joined, int limit)
        {
            var r = new List<Member>();
            foreach (Member m in joined)
            {
                if (r.Count >= limit) break;
                if (m.Ready) r.Add(m);
            }
            return r;
        }

        /// <summary>
        /// Player numbers as the PSP gave them (the order of the match group): the recruiter 0, then the joiners in
        /// order. Returns parallel arrays, recruiter first.
        /// </summary>
        public static void Number(byte recruiterSlot, IList<Member> playing, out byte[] slots, out byte[] numbers)
        {
            slots = new byte[playing.Count + 1];
            numbers = new byte[playing.Count + 1];
            slots[0] = recruiterSlot;
            numbers[0] = 0;
            for (int i = 0; i < playing.Count; i++)
            {
                slots[i + 1] = playing[i].Slot;
                numbers[i + 1] = (byte)(i + 1);
            }
        }

        /// <summary>
        /// The sessions whose net slots are released: those in <paramref name="mapped"/> that are no longer in
        /// <paramref name="sending"/>. The match's <paramref name="members"/> (null in the lobby) keep their slots
        /// through a pause in their packets until the match ends: the arena's own packet clocks decide when a player
        /// is gone, and a member's slot is placed only at the start.
        /// </summary>
        public static List<int> Released(ICollection<int> mapped, ICollection<int> sending, ICollection<int> members)
        {
            var r = new List<int>();
            foreach (int session in mapped)
            {
                if (sending.Contains(session)) continue;
                if (members != null && members.Contains(session)) continue;
                r.Add(session);
            }
            return r;
        }

        /// <summary>
        /// Net slots for a match: the other members take 1..n in the order given; everyone else keeps their slot if it
        /// is free, else the next free one (presence ends with the lobby, so nothing still points at the old slots).
        /// <paramref name="current"/> maps session slot -> net slot; the result is a new map.
        /// </summary>
        public static Dictionary<int, int> PlaceMembers(IDictionary<int, int> current, IList<int> membersInOrder, int maxSlots)
        {
            var result = new Dictionary<int, int>();
            var taken = new bool[maxSlots];
            taken[0] = true;
            for (int i = 0; i < membersInOrder.Count && i + 1 < maxSlots; i++)
            {
                result[membersInOrder[i]] = i + 1;
                taken[i + 1] = true;
            }
            var rest = new List<KeyValuePair<int, int>>(current);
            rest.Sort((a, b) => a.Value.CompareTo(b.Value));
            var displaced = new List<int>();
            foreach (KeyValuePair<int, int> kv in rest) // first everyone whose slot is still free keeps it
            {
                if (result.ContainsKey(kv.Key)) continue;
                int net = kv.Value;
                if (net <= 0 || net >= maxSlots || taken[net]) { displaced.Add(kv.Key); continue; }
                result[kv.Key] = net;
                taken[net] = true;
            }
            foreach (int session in displaced) // then the ones a member moved into take what is left
            {
                for (int i = 1; i < maxSlots; i++)
                {
                    if (taken[i]) continue;
                    result[session] = i;
                    taken[i] = true;
                    break;
                } // no room: it gets a slot again when one frees up
            }
            return result;
        }
    }
}
