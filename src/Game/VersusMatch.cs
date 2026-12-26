using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Core;
using MirageNet.Net;

namespace MirageNet.Game
{
    /// <summary>
    /// A versus match: players against each other (docs/RE-NOTES.md §26).
    ///
    /// The PC kept the PSP's versus mode as a whole: for match type 0 the lobby creates NetGame::CNetGameVSMode, which does the
    /// handshake, shows the preparation screen (team, stage, ready), changes to the stage, runs the clock and the points, shows the
    /// results and starts over from the preparation screen until someone goes back to the lobby. Only the terminal's list has no
    /// entry for it any more. The players themselves are kept in step as in the arena (<see cref="PlayerSync"/>). What the port
    /// cut out there and this class adds is the other side: an opponent can be hit, and their blows hurt. Every game decides the
    /// hits on its own player, from the others' blows as it shows them, and counts the points for the hits its player lands.
    /// </summary>
    public static unsafe class VersusMatch
    {
        private const long RvaVersus = 0x10FA0860;
        private const long RvaTargetGauge = 0x10F9EC70; // Gauge::CEnemyGauge*: name and health of what is locked on to, or null
        private const int GaugeFlags = 0x38, GaugeTarget = 0x3C;
        private const uint GaugeLooksAgain = 8;

        // ---- the versus object
        public const int Flags = 0x60;       // 2 host, 4 teams, 8 own decks, 0x100 all ready, 0x100000 the presence rules apply, 0x20000 back to the lobby
        public const int Patience = 0x68;    // float, frames: how much longer the current step waits for the others (3600 at first)
        public const int TimeLeft = 0x6C;    // float, frames: of the preparation screen or of the fight
        public const int Phase = 0x70;       // 1 handshake, 2 preparation, 3 on the stage, 4 fight, 5 results, 7 stopped
        public const int Steps = 0x72;       // a step for each phase from 1 on
        public const int SlotStates = 0x98;  // per net slot: 0 nobody, 1 there, 2 quiet for 300 frames, 3 gone (600), 4 gone for good (3600)
        public const int Expected = 0x9E, Present = 0x9F, Left = 0xA0;
        public const int HostSlot = 0xA1;    // the host's net slot, 0xFF while unknown
        public const int Kind = 0xA4;        // what it sends: LobbyKind or StageKind
        public const int Stage = 0xB2, Team = 0xB4;
        public const int Points = 0xBC, PointsBytes = 12; // per net slot: int points, then the rest of the results
        public const int PhaseHandshake = 1, PhasePrepare = 2, PhaseStage = 3, PhaseFight = 4, PhaseResults = 5, PhaseStopped = 7;

        // ---- a match buffer
        /// <summary>The payload kinds (+0x01): until the stage, with the sender's command deck, and on the stage, with their player's state.</summary>
        public const byte LobbyKind = 1, StageKind = 2;
        public const int HostPhase = 0x44, HostSettings = 0x48, HostStage = 0x4D;
        public const int Number = 0x9A, Class = 0x9B, BufTeam = 0x9D, WantedStage = 0x9F, BufPoints = 0xA0, LastHitBy = 0x142;
        private const int EnemyRecords = 0x20C;
        public const int MostPoints = 9999;

        // ---- a player object (PlayerSync has the rest)
        private const int AttackBodies = 0x88, HitBodies = 0x90, SideFlags = 0x190, PlayerFlags = 0x318;
        private const uint Opponent = 0x20000000;
        private const int BodyFlags = 0x0C, BodyList = 0x10, BodySize = 0x38, BodyAt = 0x08, GroupBits = 0x64;
        private const int OpponentGroup = 2;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void BodyFn(IntPtr bodies, int value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int StopFn(IntPtr versus, byte type, uint message, IntPtr text);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void StoreFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void LoadFn(byte keepMunny);
        private static BodyFn _hitGroup, _hitDefence, _attackGroup;
        private static StopFn _stop;
        internal static Action StoreStatus, LoadStatus; // the save status into the save data in memory, and back (the tests bring their own)

        public static bool Installed { get; private set; }

        public static void Install()
        {
            _hitGroup = MatchNet.Bind<BodyFn>(0x1F8190, "48 89 5C 24 10 56 48 83 EC 20 48 8B 01 0F B7 F2 48 8B 59 10 8B 50 08");              // PSP 0x0890A404
            _hitDefence = MatchNet.Bind<BodyFn>(0x1F8270, "48 8B 01 44 8B 40 08 48 8B 41 10 45 85 C0 7E 1D 48 83 C0 08 48 8B 08 48 85 C9 74 07 66 89 91 AC"); // PSP 0x0890A6AC
            _attackGroup = MatchNet.Bind<BodyFn>(0x1F5B90, "48 89 74 24 18 57 48 83 EC 20 48 63 79 20 48 8B F1 48 85 FF 7E 41");              // PSP 0x08907F1C
            _stop = MatchNet.Bind<StopFn>(0x35DD50, "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 30 80 79 77 00");
            var store = MatchNet.Bind<StoreFn>(0x422760, "40 53 48 83 EC 20 E8 85 D9 F3 FF 48 89 05 06 2B B9 10");
            var load = MatchNet.Bind<LoadFn>(0x41F010, "40 53 48 83 EC 20 0F B6 D9 E8 D2 10 F4 FF 48 89 05");
            StoreStatus = () => store();
            LoadStatus = () => load(1); // all but the munny, as the game does it on its way back
            Installed = true;
        }

        /// <summary>The running match's versus object, or null (there is none while the map changes).</summary>
        public static byte* Object { get { return *(byte**)Native.Rva(RvaVersus); } }

        /// <summary>The player can leave: on the stage. The preparation screen and the results have the game's own way back.</summary>
        public static bool CanLeave(byte* versus) { return versus != null && (versus[Phase] == PhaseStage || versus[Phase] == PhaseFight); }

        /// <summary>
        /// The preparation screen gives everyone a minute and then goes on by itself. But the match's patience was set when the
        /// screen opened and is at its end by then, too: the first step after it, which has to wait for the others' answers,
        /// stopped at once with "connection lost". While the screen is open nobody waits for anything.
        /// </summary>
        public static void KeepPatience(byte* versus, bool screenOpen)
        {
            byte step = versus[Steps + PhasePrepare - 1];
            if (screenOpen && versus[Phase] == PhasePrepare && (step == 5 || step == 6)) *(float*)(versus + Patience) = 3600f;
        }

        // ================================================================ preset decks

        /// <summary>In the save status: the keyblade, then the command deck with the other commands and moves in use.</summary>
        private const int StatusKeyblade = 0x35, StatusDeck = 0x44, StatusDeckEnd = 0xF0;
        private static byte[] _ownDeck;

        /// <summary>
        /// Before a match with the game's preset decks. The game puts each of them where the player's own deck is
        /// (sub_14035E400: keyblade, commands, moves; sub_14035E1C0: health and strength) and on the way back to the lobby takes the
        /// player's from the save data in memory (sub_14035EB10). That is as old as the last time it was written, which the
        /// main menu does when it opens, so whatever the player got since then (in arena matches before this one) would be
        /// lost. Written now, nothing is.
        /// </summary>
        public static void PutOwnDeckAway()
        {
            if (StoreStatus == null || PlayerSync.Status == null) return;
            StoreStatus();
            _ownDeck = DeckNow();
            Log.Info("VersusMatch: preset decks; this player's own deck is put away until the match is over");
        }

        /// <summary>The match is over: the player has their own deck again. The game has seen to it; if not, it is done here.</summary>
        public static void TakeOwnDeckBack()
        {
            if (_ownDeck == null) return;
            bool same = SameBytes(_ownDeck, DeckNow());
            if (!same) LoadStatus();
            Log.Info("VersusMatch: this player's own deck is back" + (same ? "" : SameBytes(_ownDeck, DeckNow()) ? " (now: the game had not put it back)" : " as the save data has it"));
            _ownDeck = null;
        }

        private static byte[] DeckNow()
        {
            var b = new byte[1 + StatusDeckEnd - StatusDeck];
            b[0] = PlayerSync.Status[StatusKeyblade];
            for (int i = 1; i < b.Length; i++) b[i] = PlayerSync.Status[StatusDeck + i - 1];
            return b;
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // ================================================================ buffers

        public static bool IsPayload(byte[] buffer)
        {
            return buffer != null && buffer.Length > 1 && (buffer[1] == LobbyKind || buffer[1] == StageKind);
        }

        /// <summary>
        /// True if a received match buffer is one a versus match writes and its numbers stay inside the game's lists: the host's
        /// settings and anyone's wish for a stage are looked up in tables, the points are drawn digit by digit. In the player's
        /// state the same is cleaned as in the arena (<see cref="PlayerSync.CleanCombat"/>), and there are no enemies.
        /// </summary>
        public static bool Accepts(byte[] buffer, bool fromHost)
        {
            if (!IsPayload(buffer) || buffer.Length < NetLib.SlotBytes) return false;
            if (buffer[Number] >= NetLib.MaxSlots && buffer[Number] != 0xFF) return false;
            if (buffer[Class] > 6 || buffer[BufTeam] > 2 || buffer[WantedStage] >= MatchWire.VersusStages) return false;
            if (fromHost && (buffer[HostPhase] > PhaseStopped || !SettingsFit(buffer))) return false;
            int points = BitConverter.ToInt32(buffer, BufPoints);
            if (points < 0 || points > MostPoints) return false;
            for (int i = 0; i < 4; i++) buffer[EnemyRecords + i] = 0;
            if (buffer[1] == LobbyKind) return true;
            if (buffer[0x13E] >= NetLib.MaxSlots) buffer[0x13E] = 0xFF; // the rest of a deck, until the first state is in
            PlayerSync.CleanCombat(buffer);
            return PlayerSync.IsValidRemote(buffer);
        }

        /// <summary>The settings in the host's buffer: as recruited, but the stage is the one chosen on the preparation screen. All 0: not written yet.</summary>
        private static bool SettingsFit(byte[] buffer)
        {
            var settings = new byte[MatchWire.SettingsBytes];
            Buffer.BlockCopy(buffer, HostSettings, settings, 0, HostStage - HostSettings + 1);
            return MatchWire.ValidSettings(settings) || Array.TrueForAll(settings, b => b == 0);
        }

        /// <summary>
        /// A guest's choice of a stage. A guest's buffer says which stage the host has, as far as they know, and which one they
        /// want; the host takes over any that differs. Two things don't fit MirageNet's way of sending. A choice is there for a
        /// single frame (sub_140441040, sub_14035D010), and with that packet lost nobody would ever see it: it goes out until the
        /// host has it. And buffers go out between receiving and the game's update, so with every new stage of the host a guest
        /// still "wanted" the one before, and the host went back to it.
        /// </summary>
        public sealed class StageWish
        {
            private const int MostFrames = 60;
            private int _stage = -1, _frames, _hostHad = -1, _written = -1;

            /// <summary>Before a buffer goes out, in the frame hook ahead of the game's update.</summary>
            public void Keep(byte[] mine, bool host)
            {
                if (host || mine[1] != LobbyKind) { _stage = _hostHad = _written = -1; return; }
                int wanted = mine[WantedStage], hosts = mine[HostStage];
                // what the game wrote in its last update: the stage the host had then, or the player's choice
                if (_hostHad >= 0 && wanted != _written && wanted != _hostHad)
                {
                    _stage = wanted;
                    _frames = 0;
                }
                _written = wanted;
                _hostHad = hosts;
                if (_stage == hosts || ++_frames > MostFrames) _stage = -1;
                mine[WantedStage] = (byte)(_stage < 0 ? hosts : _stage);
            }
        }

        public static readonly StageWish Wish = new StageWish();

        // ================================================================ sides

        /// <summary>Whether a player whose buffer says <paramref name="theirTeam"/> fights on this player's side. 0: everyone for themselves.</summary>
        public static bool IsAlly(byte myTeam, byte theirTeam) { return myTeam != 0 && myTeam == theirTeam; }

        /// <summary>
        /// Every frame for another player's character, as the PSP's reader (0x0898A580) did: whose side they are on, how well
        /// they are protected, and for an opponent that this player's blows reach them.
        /// </summary>
        public static void KeepSide(byte* player, byte myTeam, byte theirTeam, byte defence)
        {
            bool ally = IsAlly(myTeam, theirTeam);
            SetSide(player, ally);
            byte* bodies = *(byte**)(player + HitBodies);
            if (bodies == null || !Installed) return;
            _hitDefence(new IntPtr(bodies), defence);
            if (ally || InGroup(bodies, OpponentGroup)) return;
            _hitGroup(new IntPtr(bodies), OpponentGroup);
            if (myTeam == 0) *(uint*)(bodies + BodyFlags) |= 2; // PSP 0x08989878: in a free-for-all no healing reaches them
        }

        /// <summary>The flags of a player object that make it a friend or an opponent (PSP 0x08989878 and 0x0898A580).</summary>
        public static void SetSide(byte* player, bool ally)
        {
            uint* flags = (uint*)(player + PlayerFlags), side = (uint*)(player + SideFlags);
            if (ally)
            {
                *flags &= ~Opponent;
                *side = (*side & 0xFFFEFFFDu) | 0x20000u;
            }
            else
            {
                *flags |= Opponent;
                *side = (*side & 0xFFFDFFFFu) | 0x10002u;
            }
        }

        /// <summary>
        /// An opponent's health has changed. The bar at the top right does not look by itself: for an enemy the damage tells it,
        /// but an opponent's damage is worked out in their own game. The PSP's reader (0x0898A580) told it here (0x0891B184).
        /// Without that the bar stayed as it was when the opponent was locked on to: full, even while they were down.
        /// </summary>
        public static void ShowHealth(byte* player)
        {
            if ((*(uint*)(player + PlayerFlags) & Opponent) != 0) LookAgain(*(byte**)Native.Rva(RvaTargetGauge), PlayerSync.GetHandle(player));
        }

        /// <summary>The gauge reads name and health of its target anew in its next update, if that target is <paramref name="handle"/>.</summary>
        public static void LookAgain(byte* gauge, int handle)
        {
            if (gauge != null && handle != 0 && *(int*)(gauge + GaugeTarget) == handle) *(uint*)(gauge + GaugeFlags) |= GaugeLooksAgain;
        }

        /// <summary>A new character of an opponent: their blows count as an enemy's (the game itself sees to it from their first blow on).</summary>
        public static void ArmOpponent(byte* player)
        {
            byte* attack = *(byte**)(player + AttackBodies);
            if (attack != null && Installed) _attackGroup(new IntPtr(attack), OpponentGroup);
        }

        /// <summary>Whether the parts of a character that can be hit belong to <paramref name="group"/> already (the first one says it for all).</summary>
        private static bool InGroup(byte* bodies, int group)
        {
            byte* list = *(byte**)(bodies + BodyList);
            int count = *(int*)(*(byte**)bodies + 8);
            for (int i = 0; i < count; i++)
            {
                byte* body = *(byte**)(list + i * BodySize + BodyAt);
                if (body != null) return (*(uint*)(body + GroupBits) >> 3 & 3) == group;
            }
            return true; // nothing that can be hit
        }

        // ================================================================ leaving

        /// <summary>
        /// Whether the match can't go on for this player once the one in net slot <paramref name="net"/> has left: they were the
        /// host, nobody else is there, or (in a fight) no opponent is. The game finds out by itself after ten seconds without a
        /// packet and says that the connection was lost.
        /// </summary>
        public static bool EndsWithout(byte* versus, int net, Func<int, byte> teamOf)
        {
            if (versus[HostSlot] == net) return true;
            int others = 0, opponents = 0;
            for (int i = 1; i < NetLib.MaxSlots; i++)
            {
                if (i == net || versus[SlotStates + i] < 1 || versus[SlotStates + i] > 2) continue;
                others++;
                if (!IsAlly(versus[Team], teamOf(i))) opponents++;
            }
            return others == 0 || (opponents == 0 && versus[Phase] == PhaseFight);
        }

        /// <summary>Whether this match counts the player in net slot <paramref name="net"/> as gone. Nobody comes back into a versus match.</summary>
        public static bool IsGone(byte* versus, int net) { return versus != null && versus[SlotStates + net] >= 3; }

        /// <summary>Stops the match for this player with a message; the game then goes back to the lobby.</summary>
        public static void Stop(byte* versus, uint message, IntPtr text)
        {
            if (versus[Phase] != PhaseStopped) _stop(new IntPtr(versus), 1, message, text);
        }

        private static bool _over;

        /// <summary>
        /// Whether this player is still in the match for the others: not once it has stopped for them, or the game has switched the
        /// network off (<paramref name="networkOn"/>) on its way back to the lobby. Remembered: while the map changes there is no
        /// versus object, and the last buffer would go out again as if they were still there.
        /// </summary>
        public static bool Visible(byte* versus, bool networkOn)
        {
            if (versus != null && (versus[Phase] == PhaseStopped || !networkOn)) _over = true;
            return !_over;
        }

        // ================================================================ log

        private static string _logged = "";

        public static void Begin()
        {
            _logged = "";
            _over = false;
            Hurt.Clear();
            _health = 0;
        }

        // What this player's health went to: per action state and command of whoever hit them. Every kind of attack has to
        // arrive here (blows, spells, Shotlocks, finishers), and this shows which ones do.
        private static readonly SortedDictionary<int, int[]> Hurt = new SortedDictionary<int, int[]>();
        private static int _health;

        /// <summary>Every frame of a fight; anywhere else what was counted goes to the log.</summary>
        public static void CountHits(byte* versus, byte* player)
        {
            if (versus[Phase] != PhaseFight || player == null)
            {
                if (Hurt.Count > 0) Log.Info("VersusMatch: this player was hurt by " + HurtBy());
                Hurt.Clear();
                _health = 0;
                return;
            }
            int health = PlayerSync.HealthOf(player), lost = _health - health;
            _health = health;
            if (lost > 0) CountHit(lost, AttackerOf(NetLib.SlotA(0)));
        }

        /// <summary>The buffer of the player who hit this one last, as the game noted it (+0x142, their number), or null.</summary>
        private static byte* AttackerOf(byte* mine)
        {
            for (int i = 1; i < NetLib.MaxSlots; i++)
                if (NetLib.SlotA(i)[1] == StageKind && NetLib.SlotA(i)[Number] == mine[LastHitBy]) return NetLib.SlotA(i);
            return null;
        }

        public static void CountHit(int lost, byte* attacker)
        {
            int key = attacker == null ? -1 : attacker[0xC4] << 16 | *(ushort*)(attacker + 0xDC);
            int[] sum;
            if (!Hurt.TryGetValue(key, out sum)) Hurt[key] = sum = new int[2];
            sum[0]++;
            sum[1] += lost;
        }

        public static string HurtBy()
        {
            var parts = new List<string>();
            foreach (KeyValuePair<int, int[]> h in Hurt)
                parts.Add(string.Format("{0}: {1} hits, {2} health", h.Key < 0 ? "nobody known" : "state 0x" + (h.Key >> 16).ToString("X") + " command 0x" + (h.Key & 0xFFFF).ToString("X"),
                    h.Value[0], h.Value[1]));
            return string.Join("; ", parts);
        }

        /// <summary>What the match does now, for the log: a line for each change of its phase, its step or who is there.</summary>
        public static void LogState(byte* versus, int* numbers)
        {
            int phase = versus[Phase];
            byte* a0 = NetLib.SlotA(0);
            var others = new System.Text.StringBuilder();
            for (int i = 1; i < NetLib.MaxSlots; i++)
            {
                if (numbers[i] < 0) continue;
                byte* a = NetLib.SlotA(i);
                others.AppendFormat("; slot {0}: state {1}, player {2}, sends {3}, phase {4} step {5}, class {6}, team {7}, character {8}", i, versus[SlotStates + i],
                    numbers[i], a[1], a[0x98], a[0x99], a[Class], a[BufTeam], *(int*)(a + 0x94) > 0 ? "yes" : "no");
            }
            string s = string.Format("phase {0} ({1}) step {2}, flags 0x{3:X}, players {4} of {5}, {6} gone, host in slot {7} (phase {8}), stage {9}, team {10}{11}", phase, Name(phase),
                phase >= 1 && phase <= 7 ? versus[Steps + Math.Min(phase, 6) - 1] : 0, *(uint*)(versus + Flags) & 0x3FFFFFFF, versus[Present], versus[Expected], versus[Left],
                versus[HostSlot] == 0xFF ? "?" : versus[HostSlot].ToString(), a0[HostPhase], versus[Stage], versus[Team], others);
            if (s == _logged) return;
            _logged = s;
            Log.Info("VersusMatch: " + s + "; points " + PointsOf(versus) + ", " + (int)(*(float*)(versus + TimeLeft) / 60f) + " s left");
        }

        private static string PointsOf(byte* versus)
        {
            var points = new List<string>();
            for (int i = 0; i < NetLib.MaxSlots; i++)
                if (i == 0 || versus[SlotStates + i] != 0) points.Add((*(int*)(versus + Points + i * PointsBytes)).ToString());
            return string.Join("/", points);
        }

        private static string Name(int phase)
        {
            switch (phase)
            {
                case PhaseHandshake: return "handshake";
                case PhasePrepare: return "preparation";
                case PhaseStage: return "on the stage";
                case PhaseFight: return "fight";
                case PhaseResults: return "results";
                case PhaseStopped: return "stopped";
                default: return "?";
            }
        }
    }
}
