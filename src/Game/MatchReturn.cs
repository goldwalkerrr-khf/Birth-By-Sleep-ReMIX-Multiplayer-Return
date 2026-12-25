using System;
using System.Collections.Generic;
using MirageNet.Core;
using MirageNet.Net;

namespace MirageNet.Game
{
    /// <summary>
    /// Back into a running arena match (docs/RE-NOTES.md §22).
    ///
    /// The PSP had no way back: a player whose packets stopped for 600 frames was gone for the others, told so by a bit in
    /// their buffers (+0xB2), and stopped with "Connection with other players lost". Every step of a match also waits for
    /// all players present (sub_1403507A0: each writes how many players it sees into a half-byte per step, and goes on once
    /// everyone's is the same), so a player who is behind can't simply go on either.
    ///
    /// What is here lets one game catch up on its own while the others play on, without them noticing until it is there:
    ///   * it is silent (its buffer goes out without the arena's payload kind), so nobody waits for it;
    ///   * the others' answers to the steps it still has to take are filled into its own copy of their buffers;
    ///   * coming from the lobby, it runs the game's normal start with the others' handshake data, which the host kept,
    ///     begins at the host's round, and the enemies of waves the host has finished die off (EnemySync.LetOrphansDie);
    ///   * once it fights in the same round as everyone else it sends again, and their games take it back
    ///     (<see cref="TakesBack"/>).
    /// A player whose game only hung for a while, and who is still in the arena, comes back the same way without the lobby.
    /// </summary>
    public static unsafe class MatchReturn
    {
        public enum Stage
        {
            None,
            /// <summary>The start in the lobby (arena phases 1 and 2): the others' handshakes come from the host's copy.</summary>
            Setup,
            /// <summary>The arena room (phase 3): the players are made and wait for each other.</summary>
            Room,
            /// <summary>The rounds (phase 4) until this game fights where the others do.</summary>
            Rounds
        }

        /// <summary>One other player of the match, as this game sees them.</summary>
        public sealed class Peer
        {
            public int Net;          // net slot (1..)
            public int Number;       // player number; 0 is the host
            public bool Host { get { return Number == 0; } }
            public byte* Slot;       // their channel-A slot in this game
            public byte[] Last;      // the last match buffer taken from them, untouched
        }

        public static Stage Current { get; private set; }

        /// <summary>This game is behind the others: it stays silent for them.</summary>
        public static bool CatchingUp { get { return Current != Stage.None; } }

        /// <summary>
        /// Whether the others may see this player in the match: not while catching up, nor once their own arena has stopped
        /// and only shows its message (phase 7; the PSP's went off the air there). They would wait for them at every step.
        /// </summary>
        internal static bool Visible(byte* arena)
        {
            if (arena != null && arena[MatchArena.Phase] == MatchArena.PhaseStopped) _stopped = true;
            return !CatchingUp && !_stopped;
        }

        // Remembered: on the way from the stopped arena to the lobby there is no arena object for a few seconds, and the
        // last buffer went out again as if the player were still there. Everyone else's wait for them began anew.
        private static bool _stopped;

        /// <summary>Longest time to catch up before giving up: loading the arena takes a few seconds, each missed wave a few more.</summary>
        public const long LimitMs = 120000;
        /// <summary>How long the others have to take the player back before it falls back to catching up.</summary>
        public const long GuardMs = 3000;
        /// <summary>How often one match may send a player back to catching up; then the game's own rule ends it for them.</summary>
        public const int MostFallbacks = 5;

        private const byte WaitingPose = 0x1C;

        private static MatchWire.PlayerData[] _others;
        private static byte[] _settings;
        private static int _players;   // players of the match as it is now, me included; 0: this game started it with everyone
        private static int _me, _fallbacks;
        private static long _sinceMs, _guardUntilMs = -1;

        /// <summary>Why catching up was given up, once: the caller stops the arena with this text. Null: nothing to say.</summary>
        public static string Failed { get; private set; }

        /// <summary>A match starts for this player, who has the number <paramref name="me"/>.</summary>
        public static void Begin(int me)
        {
            End();
            _me = me;
        }

        /// <summary>That match is already running: with the host's <see cref="MatchWire.ReturnGo"/>, after <see cref="Begin"/>.</summary>
        public static void FromLobby(MatchWire.Message go, int me, long nowMs)
        {
            Begin(me);
            _others = go.Players;
            _settings = go.Settings;
            _players = go.MemberSlots.Length;
            _sinceMs = nowMs;
            Current = Stage.Setup;
            Log.Info("MatchReturn: going back into the running match as player " + me + " of " + _players);
        }

        /// <summary>The match is over for this player.</summary>
        public static void End()
        {
            Current = Stage.None;
            Failed = null;
            _stopped = false;
            _others = null;
            _settings = null;
            _players = _fallbacks = _me = 0;
            _guardUntilMs = -1;
        }

        /// <summary>
        /// Every match frame before the game's update: <paramref name="arena"/> is the arena object or null (between the
        /// lobby's and the arena room's), <paramref name="mine"/> this player's own buffer A[0].
        /// </summary>
        public static void BeforeUpdate(byte* arena, byte* mine, IList<Peer> peers, long nowMs)
        {
            Failed = null;
            // The arena takes the number of players from the host's buffer, which still holds the number at the start.
            if (_players > 0) foreach (Peer p in peers) p.Slot[MatchArena.BufHostPlayers] = (byte)_players;
            if (Current == Stage.None)
            {
                // (Without its host the match ends for everyone, so a host does not catch up with anyone.)
                if (_me == 0 || arena == null || arena[MatchArena.Phase] != MatchArena.PhaseRounds) return;
                bool gone = false;
                foreach (Peer p in peers) gone |= CountsAsGone(p.Last, _me);
                if (!gone) return;
                if (nowMs >= _guardUntilMs)
                {
                    // Its game hung for too long, or the others did not take it back: behind them (again), without the lobby.
                    if (_fallbacks >= MostFallbacks) return; // the game's own rule ends the match for this player
                    _fallbacks++;
                    _sinceMs = nowMs;
                    Current = Stage.Rounds;
                    Log.Info("MatchReturn: the others count this player as gone; catching up with them (" + _fallbacks + ", " + Where(arena) + ")");
                }
                else
                {
                    foreach (Peer p in peers) ForgiveGone(p.Slot, _me); // not taken back yet: the game must not read it
                    return;
                }
            }

            if (nowMs - _sinceMs > LimitMs)
            {
                Fail("Could not get back into the match in time.", "no way back within " + LimitMs / 1000 + " s, at " + Where(arena));
                return;
            }
            foreach (Peer p in peers)
            {
                if (!p.Host || !IsOver(p.Last)) continue;
                Fail("The match ended before you were back in it.", "the host is not in the rounds any more, at " + Where(arena));
                return;
            }
            int present = arena == null ? _players : arena[MatchArena.Present];
            switch (Current)
            {
                case Stage.Setup:
                    if (arena != null && arena[MatchArena.Kind] == 5)
                    {
                        Step(Stage.Room, nowMs, arena);
                        goto case Stage.Room;
                    }
                    foreach (Peer p in peers)
                    {
                        MatchWire.PlayerData data = DataOf(p);
                        if (data == null) continue;
                        WriteHandshake(p.Slot, data, _settings, _players);
                        FillSyncs(p.Slot, present);
                        if (p.Host) CopyHostBlock(mine, p.Slot);
                    }
                    break;

                case Stage.Room:
                    if (arena == null) break;
                    if (arena[MatchArena.Phase] == MatchArena.PhaseRounds)
                    {
                        int round = 0;
                        foreach (Peer p in peers) if (p.Host) round = RoundToEnter(p.Last, arena[MatchArena.Rounds]);
                        if (round == 0) { Fail("The match ended before you were back in it.", "the host has no round to go back to"); break; }
                        // The game just set the rounds up from 1 and has not loaded any. All three count: with fewer rounds
                        // done than the others, the game would end this one at once and run ahead of them.
                        arena[MatchArena.NextRound] = (byte)round;
                        arena[MatchArena.Round] = arena[MatchArena.RoundsDone] = (byte)(round - 1);
                        Step(Stage.Rounds, nowMs, arena);
                        goto case Stage.Rounds;
                    }
                    foreach (Peer p in peers)
                    {
                        FillSyncs(p.Slot, present);
                        if (p.Slot[MatchArena.BufKind] != 5) continue; // still the handshake: the first real buffer replaces it
                        ForgiveGone(p.Slot, _me);
                        p.Slot[MatchArena.BufState] = WaitingPose; // the room waits until every player stands in it
                        p.Slot[MatchArena.BufStep] = 1;
                    }
                    break;

                case Stage.Rounds:
                    if (arena == null || arena[MatchArena.Phase] != MatchArena.PhaseRounds) break;
                    bool together = peers.Count > 0, over = false;
                    foreach (Peer p in peers)
                    {
                        together &= AtSameSpot(arena, p.Last);
                        over |= p.Host && p.Last != null && RoundToEnter(p.Last, arena[MatchArena.Rounds]) == 0;
                    }
                    if (over) { Fail("The match ended before you were back in it.", "the host finished the last round"); break; }
                    if (together)
                    {
                        Current = Stage.None;
                        _guardUntilMs = nowMs + GuardMs;
                        foreach (Peer p in peers) ForgiveGone(p.Slot, _me);
                        Log.Info("MatchReturn: back in the match (round " + arena[MatchArena.Round] + ") after " + ((nowMs - _sinceMs) / 1000.0).ToString("0.0") + " s");
                        break;
                    }
                    foreach (Peer p in peers)
                    {
                        FillSyncs(p.Slot, present);
                        ForgiveGone(p.Slot, _me);
                        p.Slot[MatchArena.BufStep] = MatchArena.StepFight;            // "everyone is ready" before a round
                        if (!p.Host) continue;
                        mine[MatchArena.BufHostStep] = MatchArena.StepFight;             // and the host's go
                        // After a round the game waits until everyone has finished equally many, and goes on with the one
                        // after those. More than one behind, that never comes true: go on with the host's round instead.
                        if (arena[MatchArena.RoundStep] == MatchArena.StepOver && RoundToEnter(p.Last, arena[MatchArena.Rounds]) - 1 > arena[MatchArena.RoundsDone])
                            arena[MatchArena.RoundsDone] = p.Last[MatchArena.BufRoundsDone];
                    }
                    break;
            }
        }

        private static void Fail(string text, string why)
        {
            Log.Info("MatchReturn: gave up (" + why + ")");
            End();
            Failed = text;
        }

        private static void Step(Stage next, long nowMs, byte* arena)
        {
            Log.Info("MatchReturn: " + Current + " -> " + next + " after " + ((nowMs - _sinceMs) / 1000.0).ToString("0.0") + " s (" + Where(arena) + ")");
            Current = next;
        }

        private static string Where(byte* arena)
        {
            return arena == null ? "no arena object" : "arena phase " + arena[MatchArena.Phase] + ", round " + arena[MatchArena.NextRound] +
                " step " + arena[MatchArena.RoundStep];
        }

        private static MatchWire.PlayerData DataOf(Peer p)
        {
            if (_others != null) foreach (MatchWire.PlayerData d in _others) if (d.Number == p.Number) return d;
            return null;
        }

        // ---------------------------------------------------------------- what the others' buffers say (tests/ReturnTests.cs)

        /// <summary>
        /// A player's handshake buffer (payload kind 4) as their game sent it at the start (sub_140355090): what the
        /// arena's set-up reads of them. For the host (number 0) with the match's settings and number of players.
        /// </summary>
        internal static void WriteHandshake(byte* slot, MatchWire.PlayerData p, byte[] settings, int players)
        {
            NetLib.Clear(slot, NetLib.SlotBytes);
            slot[0x00] = p.Number;
            slot[MatchArena.BufKind] = 4;
            slot[0x05] = 1;                                 // the name in the buffer may be shown
            slot[MatchArena.BufHostPhase] = 2;              // everyone carries the host's block
            slot[MatchArena.BufHostPlayers] = (byte)players;
            for (int i = 0; i < MatchWire.SettingsBytes; i++) slot[MatchArena.BufHostSettings + i] = settings[i];
            *(float*)(slot + MatchArena.BufHostTimer) = 60f;
            slot[MatchArena.BufPhase] = 2;                  // the set-up takes a buffer whose own phase is the host's
            slot[MatchArena.BufStep] = 1;
            slot[MatchArena.BufNumber] = p.Number;
            slot[MatchArena.BufClass] = p.Class;
            slot[MatchArena.BufKeyblade] = p.Keyblade;
            for (int i = 0; i < MatchArena.DeckBytes; i++) slot[MatchArena.BufDeck + i] = p.Deck[i];
        }

        /// <summary>What the arena's set-up needs of a player, from their handshake buffer; null if it is not one.</summary>
        internal static MatchWire.PlayerData ReadHandshake(byte* slot)
        {
            if (slot[MatchArena.BufKind] != 4 || !MatchWire.IsClass(slot[MatchArena.BufClass]) || slot[MatchArena.BufNumber] >= MatchWire.MaxMembers) return null;
            var p = new MatchWire.PlayerData
            {
                Number = slot[MatchArena.BufNumber],
                Class = slot[MatchArena.BufClass],
                Keyblade = slot[MatchArena.BufKeyblade],
                Deck = NetLib.Copy(slot + MatchArena.BufDeck, MatchArena.DeckBytes),
            };
            return p;
        }

        /// <summary>The sender agrees to every step: each half-byte is the number of players this game sees.</summary>
        internal static void FillSyncs(byte* slot, int present)
        {
            byte both = (byte)((present & 0xF) << 4 | (present & 0xF));
            for (int i = 0; i < 5; i++) slot[MatchArena.BufSyncs + i] = both;
        }

        internal static void CopyHostBlock(byte* mine, byte* host)
        {
            for (int i = 0x44; i < 0x94; i++) mine[i] = host[i];
        }

        internal static bool CountsAsGone(byte[] buffer, int player)
        {
            return buffer != null && buffer[MatchArena.BufKind] == 5 && (buffer[MatchArena.BufGoneMask] >> player & 1) != 0;
        }

        internal static void ForgiveGone(byte* slot, int player) { slot[MatchArena.BufGoneMask] &= (byte)~(1 << player); }

        /// <summary>
        /// The round to go back into: the one after those the host has finished, or 0 when the host is not in the rounds or
        /// has finished the last one. Between two rounds that is the next one.
        /// </summary>
        internal static int RoundToEnter(byte[] host, int rounds)
        {
            if (host == null || host[MatchArena.BufKind] != 5 || host[MatchArena.BufPhase] != MatchArena.PhaseRounds) return 0;
            int next = host[MatchArena.BufRoundsDone] + 1;
            return next <= rounds ? next : 0;
        }

        /// <summary>The host's arena shows its results, or stopped: there is nothing to go back into.</summary>
        internal static bool IsOver(byte[] host)
        {
            return host != null && host[MatchArena.BufKind] == 5 && host[MatchArena.BufPhase] > MatchArena.PhaseRounds;
        }

        /// <summary>This game and the sender of <paramref name="other"/> both fight in the same round.</summary>
        internal static bool AtSameSpot(byte* arena, byte[] other)
        {
            return arena[MatchArena.Phase] == MatchArena.PhaseRounds && arena[MatchArena.RoundStep] == MatchArena.StepFight &&
                   other != null && other[MatchArena.BufKind] == 5 && other[MatchArena.BufPhase] == MatchArena.PhaseRounds &&
                   other[MatchArena.BufStep] == MatchArena.StepFight && other[MatchArena.BufRoundsDone] == arena[MatchArena.RoundsDone];
        }

        /// <summary>
        /// The other side: whether this arena takes a match buffer of the player in net slot <paramref name="net"/>. One it
        /// counts as gone is taken back only while both fight in the same round, where no step waits for anyone; then their
        /// slot is "there" again (<paramref name="back"/>), and the game goes on with them as before.
        /// </summary>
        internal static bool TakesBack(byte* arena, int net, byte[] buffer, out bool back)
        {
            back = false;
            if (arena == null) return true;
            byte* state = arena + MatchArena.SlotStates + net;
            if (*state != 3 && *state != 4) return true;
            if (!AtSameSpot(arena, buffer)) return false;
            *state = 1;
            back = true;
            return true;
        }

        /// <summary>Frames a player's game must have been saying that it is not in the match before nobody waits for it.</summary>
        public const int LeaveFrames = 60;

        /// <summary>
        /// Whether a member of a board or race, whose own netcode runs the match, is out of it: they left the session, or their
        /// game sends something else. Only once it <paramref name="hasBeenThere"/>: at the start every game comes at its own
        /// time, and one that is a second late has not left.
        /// </summary>
        public static bool IsAway(bool hasBeenThere, bool sendsSomethingElse, bool inSession)
        {
            return hasBeenThere && (sendsSomethingElse || !inSession);
        }

        /// <summary>
        /// Whether the player in net slot <paramref name="net"/>, whose game has said for <paramref name="awayFrames"/> frames
        /// that it is not in the match (they left, or it stopped), is to be gone for this arena now. The rule for a lost
        /// connection, 600 frames without a packet, had everyone wait for them at the end of the round (12 s in the tenth
        /// test). Not during a group command: they may be part of it, and it ends by itself. Not at the end of a match
        /// either, where whoever is a little faster is through with it first.
        /// </summary>
        internal static bool CountsAsLeft(byte* arena, int net, int awayFrames, bool groupCommand)
        {
            if (arena == null || awayFrames < LeaveFrames || groupCommand) return false;
            if (arena[MatchArena.Phase] != MatchArena.PhaseRounds || arena[MatchArena.RoundStep] > MatchArena.StepOver) return false;
            byte state = arena[MatchArena.SlotStates + net];
            return state == 1 || state == 2;
        }

        internal enum Figure { Keep, Remove, Create }

        /// <summary>
        /// What happens to the character of the player in net slot <paramref name="net"/> in this game, every match frame;
        /// <paramref name="figure"/> is its network handle, 0 without one.
        ///
        /// The PSP's reader (0x0898A580) removed the character once nothing had come from its player for 600 frames, which is
        /// when the arena counts them as gone. The PC lost that, and a frozen figure stayed. One who comes back
        /// (<paramref name="missing"/>) gets a new one. So does one whose game was out of the match (<paramref name="away"/>)
        /// too briefly to be gone: a network handle holds the number the player's own game gave their character, and after the
        /// lobby that is another one. With the old handle the others could not aim at them or do a group command with them.
        /// Only during a fight, when the game itself makes and moves nobody.
        /// </summary>
        internal static Figure FigureOf(byte* arena, int net, byte* slot, uint figure, bool missing, bool away)
        {
            if (arena == null || arena[MatchArena.Phase] != MatchArena.PhaseRounds) return Figure.Keep; // the arena room makes them
            byte state = arena[MatchArena.SlotStates + net];
            if (state == 3 || state == 4) return figure != 0 ? Figure.Remove : Figure.Keep;
            uint handle = *(uint*)(slot + MatchArena.BufHandle);
            if (state == 0 || arena[MatchArena.RoundStep] != MatchArena.StepFight || slot[MatchArena.BufKind] != 5 ||
                !MatchWire.IsClass(slot[MatchArena.BufClass]) || handle == 0) return Figure.Keep;
            return missing || (away && figure != 0 && figure != handle) ? Figure.Create : Figure.Keep;
        }
    }

    /// <summary>
    /// A player whose game stopped sending for a moment (a long frame, loading, a window being moved) is not gone: while
    /// their MirageNet still answers in the session, their arena slot keeps its place. The PSP's rule for a lost ad-hoc
    /// connection, 600 frames without a packet, starts after that.
    /// </summary>
    public static class PlayerHold
    {
        public const long GraceMs = 30000;

        public static bool Holds(bool inSession, bool leftArena, long quietMs)
        {
            return inSession && !leftArena && quietMs < GraceMs;
        }
    }
}
