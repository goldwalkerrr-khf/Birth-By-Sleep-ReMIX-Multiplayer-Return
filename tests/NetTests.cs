using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Text;
using MirageNet;
using MirageNet.Core;
using MirageNet.Net;

/// <summary>
/// Standalone tests for the MirageNet network stack (no game needed). Runs everything over loopback UDP,
/// including simulated packet loss. Exit code 0 = all passed.
///   MirageNet.Tests.exe            run every test
///   MirageNet.Tests.exe Session    run only tests whose name contains "Session" (case ignored)
///   MirageNet.Tests.exe --list     print the test names (with a filter: the matching ones)
///   MirageNet.Tests.exe --part 2/6 every sixth test, starting with the second: six of these at once run them all
/// </summary>
internal static class NetTests
{
    private static int _failures;
    private static int _passed;
    private static readonly List<KeyValuePair<string, Action>> Tests = new List<KeyValuePair<string, Action>>();
    private static readonly List<KeyValuePair<string, long>> Timings = new List<KeyValuePair<string, long>>();

    private static void Add(string name, Action test)
    {
        Tests.Add(new KeyValuePair<string, Action>(name, test));
    }

    private static int Main(string[] args)
    {
        Add("Long frames: another player ends at their place in any frame, never beyond it", LongFrameTests.NeverBeyondTheTarget);
        Add("Long frames: a body's walk takes at most 100 steps", LongFrameTests.ShortWalks);
        Add("Long frames: the watcher finds where a thread is", LongFrameTests.Watcher);
        Add("Long frames: a hanging player's place is kept for a while", LongFrameTests.Hold);
        Add("Enemies: the same number in every game, by round and place in the layout", LongFrameTests.EnemiesByPlace);
        Add("Enemies: one that only this game has dies, no other does", LongFrameTests.OrphansDie);
        Add("Back into a match: the simulated arena plays normal matches", ReturnTests.NormalMatch);
        Add("Back into a match: a hang of 24 s does not cost the place", ReturnTests.HangIsHeld);
        Add("Back into a match: a longer hang catches up without the lobby", ReturnTests.LongHangCatchesUp);
        Add("Back into a match: rounds the others finished meanwhile are left out", ReturnTests.RoundsAheadAreSkipped);
        Add("Back into a match: from the lobby, in every round", ReturnTests.BackFromTheLobby);
        Add("Back into a match: three players", ReturnTests.ThreePlayers);
        Add("Back into a match: too late is said in words", ReturnTests.TooLate);
        Add("Back into a match: messages, and what is refused", ReturnTests.Messages);
        Add("Back into a match: who may take which seat", ReturnTests.Answers);
        Add("Leaving a match: nobody waits for a player who left", ReturnTests.LeaversAreGone);
        Add("Command Board: the start, also with a slow PC and lost packets", BoardTests.Start);
        Add("Command Board: the same board in every game", BoardTests.Lockstep);
        Add("Command Board: hanging, and quitting", BoardTests.Losses);
        Add("Command Board: boards that differ are noticed", BoardTests.DifferencesAreFound);
        Add("Command Board: settings, and which buffers reach the game", BoardTests.Accepted);
        Add("Rumble Racing: the start for two to six players, also late ones and with lost packets", RaceTests.Start);
        Add("Rumble Racing: hanging, and quitting at any time", RaceTests.Leaving);
        Add("Rumble Racing: settings, and which buffers reach the game", RaceTests.Accepted);
        Add("Versus: from the lobby into the fight, also with late players and lost packets", VersusTests.Start);
        Add("Versus: match after match on other stages, and home", VersusTests.Rematch);
        Add("Versus: quitting at any time", VersusTests.Leaving);
        Add("Versus: four to six players with preset decks, down to the last two", VersusTests.Six);
        Add("Versus: the player's own deck is back after preset decks", VersusTests.OwnDeck);
        Add("Command prizes: the messages, and what is refused", PrizeTests.Messages);
        Add("Command prizes: the rules one by one", PrizeTests.Rules);
        Add("Command prizes: up to six games have the same ones, and no command is lost or doubled", PrizeTests.Fights);
        Add("Command prizes: those of a player who left can still be taken", PrizeTests.Leaving);
        Add("Command prizes: the game's own objects", PrizeTests.Objects);
        Add("Versus: settings, sides, and which buffers reach the game", VersusTests.Accepted);
        Add("Versus: an opponent's health bar, and what the log says about hits", VersusTests.HealthBar);
        Add("Versus: its screens say who is ready, without stand-ins and with the right pictures", VersusTests.Screens);
        Add("Names: the players' own ones go where the game shows a name", VersusTests.Names);
        Add("Move effects: the message, and what is refused", EffectTests.Message);
        Add("Move effects: turns arrive as they were", EffectTests.TurnsRoundTrip);
        Add("Move effects: the hook catches the listed calls and no other", EffectTests.Hook);
        Add("Move effects: every call is listed once", EffectTests.CallsAreListedOnce);
        Add("Move effects: Rhythm Mixer's finisher, also with lost packets", EffectTests.RhythmMixer);
        Add("Move effects: attached, following, growing and fading ones", EffectTests.AttachedAndMoving);
        Add("Move effects: short ones, missing files, players who leave", EffectTests.OddCases);
        Add("Move effects: a body is hidden for a move, not for its own camera", EffectTests.OnlyWhatIsMeant);
        Add("Wire format round trip", WireRoundTrip);
        Add("UDP reliable ordered delivery with 20% packet loss (incl. fragmented 200 KB messages)", () => WithLossSeed(UdpReliability));
        Add("UDP: a segment lost 5 times while the retransmit timeout is at its maximum still arrives", UdpRetransmitAtMaxRto);
        Add("UDP: the sender never sends past the receiver's window while a gap is open", UdpSendStaysInWindow);
        Add("UDP: a 300 ms pause before the first poll does not inflate the retransmit timeout", UdpPauseKeepsRto);
        Add("UDP: ACKs cover the whole window, so scattered losses resend only what was lost", UdpWideAckLimitsResends);
        Add("UDP unreliable channel drops stale packets", UdpUnreliable);
        Add("Session: 3 players, roster, chat/state/event relay, leave", SessionFlow);
        Add("Session: wrong password and full session are rejected", SessionRejects);
        Add("Session: the game's buffers go out every frame and no revive press is lost on the way", GameBuffersEveryFrame);
        Add("Session: a different MirageNet build is rejected", SessionBuildMismatch);
        Add("UDP security: every connection datagram is encrypted; no payload, name or password on the wire", UdpEncryptedOnTheWire);
        Add("UDP security: a wrong password is refused at once, before the session sees the guest", UdpWrongPasswordAtOnce);
        Add("UDP security: replayed and changed records are dropped by the record layer", UdpReplayAndTamper);
        Add("UDP security: an old (unencrypted) build gets a clean different-build refusal", UdpOldBuildRefused);
        Add("UDP security: a no-password session is encrypted but shown as not verified", UdpNoPasswordNotVerified);
        Add("UDP security: a guest with a password refuses a host without one; a guest without one is told it is needed", UdpPasswordModeMismatch);
        Add("UDP security: a first datagram too short to rule out amplification gets no answer", UdpShortHelloIgnored);
        Add("Hardening: HELLOs and admission checks create no lockout entries", HardeningTests.LockoutTableNotGrownByHellos);
        Add("Hardening: the lockout table stays bounded, with linear work, under 20000 wrong passwords", HardeningTests.LockoutTableBounded);
        Add("Hardening: no System.Random behind connection ids, nonces or handshakes", HardeningTests.NoSystemRandomInHandshake);
        Add("Hardening: an off-path attacker can't predict a connection id and lock a player out", HardeningTests.OffPathLockout);
        Add("Hardening: a HELLO without a cookie gets a smaller COOKIE reply and leaves no state", HardeningTests.CookieReplySmallAndStateless);
        Add("Hardening: a cookie works only for its address, port and nonce, and expires", HardeningTests.CookieBinding);
        Add("Hardening: spoofed HELLOs and unfinished handshakes don't fill the connection cap", HardeningTests.SpoofedHellosDontFillCap);
        Add("Hardening: spoofed HELLOs from a player's own address don't keep it from joining", HardeningTests.SpoofedHellosDontBlockVictim);
        Add("Hardening: spoofed HELLOs start no handshake work on a live host", HardeningTests.SpoofedHellosDontStallHost);
        Add("Hardening: old-build refusals stay within the reply budget", HardeningTests.OldBuildRefusalsBudgeted);
        Add("Hardening: a transport that is not hosting sends no old-build refusal", HardeningTests.OldBuildRefusalOnlyWhileHosting);
        Add("Hardening: LAN discovery replies stay within the reply budget", HardeningTests.DiscoveryRepliesBudgeted);
        Add("Hardening: without a matching BouncyCastle, LAN and direct-IP play are refused", HardeningTests.BouncyCastleMismatchRefusesUdp);
        Add("Hardening: exactly five wrong passwords per window, even with handshakes held open", HardeningTests.LockoutExactlyFive);
        Add("Hardening: a REFUSE reason is capped and loses control characters", HardeningTests.RefuseReasonSanitised);
        Add("Hardening: the record limit per direction is conservative", HardeningTests.RecordLimitConservative);
        Add("Hardening 2: a cookie key rotation during a slow join still lets the right password in", Hardening2Tests.CookieRotationPassword);
        Add("Hardening 2: a cookie key rotation during a slow join still connects without a password", Hardening2Tests.CookieRotationNoPassword);
        Add("Hardening 2: a HELLO changed on the path (crand, padding, connection id) fails the handshake", Hardening2Tests.HelloFieldsStayInTranscript);
        Add("Hardening 2: a guest keeps its first cookie until it may have expired", Hardening2Tests.GuestKeepsFirstCookie);
        Add("Hardening 2: malformed proofs count toward the password lockout", Hardening2Tests.MalformedProofsCounted);
        Add("Hardening 2: one address gets at most its own handshake rate", Hardening2Tests.OneAddressHandshakeRate);
        Add("Hardening 2: unfinished handshakes from 8 addresses stay within their rates; a guest still joins", Hardening2Tests.PendingChurnBounded);
        Add("Hardening 2: SRP private values are 256 bits (prints the handshake cost)", Hardening2Tests.SrpExponentsAre256Bits);
        Add("Hardening 2: junk and one flooding source don't drain the LAN discovery replies", Hardening2Tests.JunkDoesNotDrainDiscovery);
        Add("Hardening 2: old-build refusals have their own budget, taken only by a valid CONNECT", Hardening2Tests.RefusalBudgetSeparate);
        Add("Hardening 2: the lockout table is swept on schedule and stays bounded (scripted clock)", Hardening2Tests.LockoutSweptOnSchedule);
        Add("Hardening 2: no System.Random in the sources except the test loss filter", Hardening2Tests.NoSystemRandomInSources);
        Add("Hardening 2: key epochs replace the record limit (50 and 100 records per key)", Hardening2Tests.KeyEpochsLowLimit);
        Add("Hardening 2: a connection runs through dozens of key epochs without a drop", Hardening2Tests.KeyEpochsEndToEnd);
        Add("Hardening 3: a guest joins within 1 s while 16 addresses flood cookie-valid HELLOs", Hardening3Tests.FairHandshakes16);
        Add("Hardening 3: a guest joins within 1 s while 32 addresses flood cookie-valid HELLOs", Hardening3Tests.FairHandshakes32);
        Add("Hardening 3: a guest joins within 9 s while 64 addresses, half of them not yet served, flood cookie-valid HELLOs", Hardening3Tests.FairHandshakes64);
        Add("Hardening 3: a guest keeps trying for 15 s and says the host may be busy", Hardening3Tests.GuestTimeoutText);
        Add("Hardening 3: the fair-turn table orders turns and stays bounded", Hardening3Tests.HandshakeQueueBounded);
        Add("Hardening 3: two back-to-back scans are answered while a 2/s spoofer uses the same address", Hardening3Tests.ScanSurvivesSpoofer);
        Add("Hardening 3: a closed connection's keys are zeroed and its channel refuses to seal", Hardening3Tests.ChannelWipedOnClose);
        Add("Hardening 3: only the 256-bit SRP classes are constructed", Hardening3Tests.OnlyShortExponentSrp);
        Add("UDP: a lost REFUSE of a wrong password is sent again, and the guest shows it within 1 s", LostRefuseTests.LostRefuseWrongPassword);
        Add("UDP: a lost REFUSE of a lockout at PROOF is sent again, and the guest shows it within 1 s", LostRefuseTests.LostRefuseLockout);
        Add("UDP: the recent-refusals table matches the exact attempt, expires and stays bounded", LostRefuseTests.RecentRefusalsBounded);
        Add("UDP: the recent-refusals table holds twice the most refusals the handshake limits allow within its 5 s", LostRefuseTests.RecentRefusalsHoldWorstCase);
        Add("UDP: the key sets a handshake derives are zeroed once the channel has its copies", KeyWipeTests.HandshakeKeysZeroed);
        Add("UDP: a guest's derived keys are zeroed when its attempt is refused, times out or gets a wrong host proof", KeyWipeTests.GuestKeysZeroedOnFailure);
        Add("UDP: a rejected guest that keeps answering is disconnected and forgotten", SessionRejectDisconnects);
        Add("UDP: repeated wrong passwords from one address lock it out", SessionPasswordLockout);
        Add("UDP: connections beyond the host's cap are refused", UdpConnectionCap);
        Add("UDP: connections that never send HELLO are dropped and free the cap", SessionHandshakeDeadline);
        Add("Session: a guest closes on a WELCOME with an invalid slot or player count", SessionWelcomeOutOfRange);
        Add("Session: a guest takes events and state only once joined, and only from session slots", SessionGuestEventsAfterWelcome);
        Add("Session: vanished guest is dropped by heartbeat timeout", SessionTimeout);
        Add("Session: an oversized guest state is dropped and the host keeps relaying", SessionOversizedState);
        Add("Session: other players' names and chat arrive filtered; your own text is never changed", SessionWordFilter);
        Add("Session survives 10% packet loss while 3 players exchange state", () => WithLossSeed(SessionUnderLoss));
        Add("LAN discovery datagrams over loopback", Discovery);
        Add("Join check: protocol, game version and MirageNet build each give a reason", JoinCheckReasons);
        Add("LAN discovery shows a different MirageNet build as not joinable", DiscoveryShowsBuild);
        Add("LAN scan: the list is capped, without duplicates, and keeps the first sessions found", ScanListTests.ScanListIsCapped);
        Add("Direct IP: a port outside 1-65535 is refused before anything changes, and a running session is kept", JoinPortTests.OutOfRangePortStartsNoSession);
        Add("Steam lobby: a member who left and came back is accepted and probed again", LobbyMemberTests.RejoinedMemberIsProbedAgain);
        Add("Native: research stubs count calls, record 'this' and forward to the original", NativeTests.VtableStub);
        Add("Native: import-slot hook routes through managed code and back", NativeTests.ImportSlotHook);
        Add("Native: safe reads of unmapped memory fail instead of crashing", NativeTests.SafeReads);
        Add("Native: verified code patch with a cave, refusal on wrong bytes, and restore", NativeTests.CodePatchRoundTrip);
        Add("Logs mask public IP addresses but keep LAN/loopback", LogRedaction);
        Add("Logs keep player names, chat and Steam IDs out (3-player loopback session)", LogPrivacy);
        Add("Restored PSP player sync: local pack -> buffer -> remote unpack", PlayerSyncTests.RoundTrip);
        Add("Remote buffers: nicknames are NUL-terminated in game memory", PlayerSyncTests.NicknameIsTerminated);
        Add("Remote buffers: out-of-range numbers and codes are not written", PlayerSyncTests.OutOfRangeBufferIsNotWritten);
        Add("Command Styles: a match player sends the confirmations of the others' style changes", PlayerSyncTests.MatchPackSendsStyleConfirmations);
        Add("Combat sync: health, attack data, spells and calls for help are sent", CombatSyncTests.CombatFieldsAreSent);
        Add("Combat sync: a target that is a player goes out as its number", CombatSyncTests.TargetsGoOutAsPlayerNumbers);
        Add("Combat sync: group commands are sent as their owner has them", CombatSyncTests.GroupCommandsAreSent);
        Add("Combat sync: health and the offer to be helped up arrive", CombatSyncTests.HealthAndHelpArrive);
        Add("Combat sync: commands, attacks and group commands outside the tables are cleaned", CombatSyncTests.BadCombatValuesAreCleaned);
        Add("Combat sync: every press to help an ally up counts once", CombatSyncTests.RevivePressesCountOnce);
        Add("Player sync: a moving player is followed evenly", CombatSyncTests.MovingPlayersAreFollowedEvenly);
        Add("Keyblades: a remote player waits for its keyblade to load", CombatSyncTests.KeybladesWaitForTheirModel);
        Add("Keyblades: changing yours in the lobby never waits for or displaces another player's", CombatSyncTests.KeybladesNeverGetInEachOthersWay);
        Add("Resource memory: room for the other players is set aside only in the Mirage Arena", CombatSyncTests.ResourcePoolsAreSetAside);
        Add("Command Styles: a style change leaves the files of the others' styles loaded", StyleTests.OthersStylesStayLoaded);
        Add("Command Styles: a style change waits for confirmation only so long", StyleTests.StyleChangeNeverWaitsForever);
        Add("In-game Mirage Link: offers what the window offers", LinkPanelTests.OffersWhatTheWindowOffers);
        Add("In-game Mirage Link: pages, lists, leaving and the character", LinkPanelTests.SteeringAndPages);
        Add("In-game Mirage Link: a session that can't be joined asks first, No selected", LinkPanelTests.IncompatibleSessionsAskFirst);
        Add("In-game Mirage Link: the window closes when a match starts", LinkPanelTests.WindowClosesWhenAMatchStarts);
        Add("In-game Mirage Link: a join saves its address only with a port from 1 to 65535", LinkPanelTests.OnlyReadableAddressesAreSaved);
        Add("In-game Mirage Link: a long list's position shows behind long chat and status lines", LinkPanelTests.ListPositionShowsBehindLongLines);
        Add("In-game Mirage Link: the address editor and keyboard typing", LinkPanelTests.AddressAndTyping);
        Add("In-game Mirage Link: every page fits the game's window", LinkPanelTests.FitsTheGameWindow);
        Add("In-game Mirage Link: lines and pages fit in game text bytes, whatever characters other players send", LinkPanelTests.FitsTheGameTextBuffers);
        Add("Arena match messages: round trips", MatchTests.WireRoundTrips);
        Add("Arena match messages: malformed and out-of-range input is rejected", MatchTests.WireRejectsBadInput);
        Add("Arena match roster: joiners in join order, recruiter is player 0", MatchTests.RosterNumbersReadyJoinersInOrder);
        Add("Arena match: members take net slots 1..n, nobody shares a slot", MatchTests.MembersTakeTheSlotsTheArenaReads);
        Add("Arena match: members keep their net slots while their packets pause", MatchTests.MembersKeepTheirSlotsThroughAGap);
        Add("Arena match buffers: deck data passes, bad numbers don't, leftover targets are cleared", MatchTests.MatchBuffersReachGameMemoryOnlyWhenSafe);
        Add("In-game windows: printable ASCII only, names short and never empty", MatchTests.GameWindowTextIsPlainAscii);
        Add("Arena match: the match goes on through the map change and ends back in the lobby", MatchTests.MatchSurvivesTheMapChange);
        Add("Arena match: the press that answers a question does not reach the terminal too", MatchTests.AnswersDoNotReachTheTerminal);
        Add("Player sync: a match player sends its body colour, and one that would hide the body is ignored", PlayerSyncTests.MatchPlayerKeepsAVisibleColour);
        Add("Arena match: the input lock is released only when nothing else would", MatchTests.InputLockIsReleasedOnlyWhenNothingElseWould);
        Add("Lobby: another character waits for its model", MatchTests.OtherCharactersWaitForTheirModel);
        Add("Arena match settings are checked against the values a recruiter can send", MatchChecksTests.SettingsAreThoseARecruiterSends);
        Add("Arena match buffers: enemy counts and the host block's phase are in range", MatchChecksTests.MatchBuffersHaveValidEnemyCountsAndHostBlock);
        Add("Arena match messages: nothing longer than the longest kind is readable or queued, and each player's share of the queue is capped", MatchChecksTests.MatchMessageQueueIsBounded);
        Add("Arena match messages: only readable ones are queued, and each player keeps room in the queue", MatchChecksTests.MatchMessageQueueKeepsRoomForEachPlayer);
        Add("Arena match: a joiner gives up when the recruiter goes quiet for over " + MirageNet.Game.MatchRules.RecruiterQuietMs / 1000 + " s", MatchChecksTests.JoinerGivesUpWhenTheRecruiterGoesQuiet);
        Add("Arena match banners: one of each kind per player every few seconds, counted once shown; a new recruitment waits 2 s after one ended", MatchChecksTests.BannersAndRecruitsArePaced);
        Add("In-game windows: no format characters reach the game", MatchChecksTests.GameWindowTextHasNoFormatCharacters);
        Add("Lobby rejoin after a transporter (frame-by-frame replay of the clip)", RejoinTests.Transporter);
        Add("Lobby rejoin waits for the menu to stay idle", RejoinTests.MenuActivityRestartsTheWait);
        Add("No rejoin when the user leaves", RejoinTests.NoRejoinWhenTheUserLeaves);
        Add("No rejoin after a failed first join", RejoinTests.ErrorsBeforeOnlineAreNotRejoined);
        Add("Despawn guard stops a spawn/kill loop and lets real leaves through", RejoinTests.DespawnGuardStopsLoops);
        Add("Despawn guard: spaced-out despawns always pass", RejoinTests.DespawnGuardAllowsNormalLeaves);
        Add("Packed buffers: exact round trips (dense, sparse, edges)", SlotCodecTests.RoundTrips);
        Add("Packed buffers: a lobby buffer is less than half size", SlotCodecTests.LobbyBufferIsSmall);
        Add("Packed buffers: malformed input is rejected", SlotCodecTests.RejectsBadInput);
        Add("Steam lobby: leaving cancels a pending create or join", SteamLobbyTests.LeaveCancelsPendingCalls);
        Add("Steam lobby: refreshing the list keeps a pending create or join", SteamLobbyTests.RefreshKeepsPendingCalls);
        Add("Word filter: links", WordFilterTests.Links);
        Add("Word filter: leetspeak and spaced letters", WordFilterTests.Disguised);
        Add("Word filter: innocent words that contain listed ones pass (Scunthorpe)", WordFilterTests.Scunthorpe);
        Add("Word filter: empty and very long input", WordFilterTests.EmptyAndLong);
        Add("Steam lobby: the list marks lobbies of other builds as not joinable", SteamLobbyTests.ListShowsWhichLobbiesCanBeJoined);
        Add("Settings: save and load round trip (name, character, LAN port, max players)", SettingsTests.RoundTrip);
        Add("Settings: saving keeps the player's comments and other lines", SettingsTests.SaveKeepsComments);
        Add("Settings: changes are saved once, after a short delay", SettingsTests.SaveSoonIsDebounced);
        Add("Settings: SaveSoon's thread-pool timer writes the file", SettingsTests.SaveSoonWritesOnItsTimer);
        Add("Settings: a failed write keeps the changes and is tried again", SettingsTests.FailedSaveIsTriedAgain);
        Add("Settings: a change after a failed write's last retry gets its own retries", SettingsTests.NewChangeAfterFailedRetriesIsTriedAgain);
        Add("Settings: keys new in this release are added with their comments", SettingsTests.NewKeysAreMerged);
        Add("Settings: changed defaults move only values the player never changed", SettingsTests.DefaultMigrationTouchesOnlyUntouchedValues);
        Add("Settings: version compare", SettingsTests.VersionCompare);
        Add("Test instance: an interrupted save copy is copied again, a complete one is kept", SandboxTests.InterruptedSeedIsCopiedAgain);
        Add("Test instance: newer settings of the normal game are taken over, saves are not", SandboxTests.NewerSettingsAreTakenOver);
        Add("Safe mode: Enabled=false or Shift held at start turns MirageNet off", SettingsTests.SafeModeDecision);
        Add("Research mode is off by default, and untouched old settings move to off", SettingsTests.ResearchDefaultIsOff);
        Add("Dependencies: BouncyCastle is the pinned file, next to MirageNet.dll", DependencyTests.BouncyCastleIsPinnedAndNextToMirageNet);
        Add("Dependencies: the resolver answers only BouncyCastle's exact name", DependencyTests.ResolverAnswersOnlyTheExactName);
        Add("Dependencies: the runtime hash check refuses other bytes", DependencyTests.HashCheckRefusesOtherBytes);
        Add("Fuzz: WireReader with random and truncated input", FuzzTests.WireReaderFuzz);
        Add("Fuzz: SlotCodec.TryDecode with random and corrupted input", FuzzTests.SlotCodecFuzz);
        Add("Fuzz: session host handlers through the transport", FuzzTests.SessionHostFuzz);
        Add("Fuzz: session guest handlers through the transport", FuzzTests.SessionGuestFuzz);
        Add("Fuzz: UDP ACK decoder (round trips, random and damaged input)", FuzzTests.AckFuzz);
        Add("Fuzz: UdpCrypto challenge decoder (both modes)", FuzzTests.ChallengeFuzz);
        Add("Fuzz: UdpCrypto proof decoder (both modes)", FuzzTests.ProofFuzz);
        Add("Fuzz: UdpCrypto host proof and record decoders", FuzzTests.RecordFuzz);
        Add("UdpCrypto: RFC 5054 SRP-6a vectors and the 2048-bit group", UdpCryptoTests.SrpRfc5054Vectors);
        Add("UdpCrypto: RFC 5869 HKDF-SHA256 vectors", UdpCryptoTests.HkdfRfc5869Vectors);
        Add("UdpCrypto: RFC 7748 X25519 vector", UdpCryptoTests.X25519Rfc7748Vector);
        Add("UdpCrypto: AES-256-GCM known answers", UdpCryptoTests.AesGcmKnownAnswers);
        Add("UdpCrypto: password handshake (right, wrong, missing, downgrade)", UdpCryptoTests.PasswordHandshake);
        Add("UdpCrypto: no-password handshake is encrypted, not verified", UdpCryptoTests.NoPasswordHandshake);
        Add("UdpCrypto: proofs and keys are bound to the transcript", UdpCryptoTests.TranscriptBinding);
        Add("UdpCrypto: replayed, reflected and changed records are dropped", UdpCryptoTests.RecordTamperAndReplay);
        Add("UdpCrypto: record nonces, packet numbers and the key epoch at the limit", UdpCryptoTests.RecordNonces);
        Add("UdpCrypto: replay window rules", UdpCryptoTests.ReplayWindowRules);
        Add("UdpCrypto: constant-time compare, OS random, transcript framing", UdpCryptoTests.Helpers);

        bool list = false;
        string filter = null;
        int part = 1, parts = 1;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--list") list = true;
            else if (args[i] == "--part" && i + 1 < args.Length && ParsePart(args[i + 1], out part, out parts)) i++;
            else if (args[i].StartsWith("--") || filter != null)
            {
                Console.WriteLine("usage: MirageNet.Tests.exe [--list] [--part 1/6] [name filter]");
                return 1;
            }
            else filter = args[i];
        }
        var selected = new List<KeyValuePair<string, Action>>();
        foreach (KeyValuePair<string, Action> t in Tests)
        {
            if (filter == null || t.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) selected.Add(t);
        }
        if (parts > 1)
        {
            int n = 0, mine = part;
            selected = selected.FindAll(t => n++ % parts == mine - 1);
        }
        if (list)
        {
            foreach (KeyValuePair<string, Action> t in selected) Console.WriteLine(t.Key);
            return 0;
        }
        if (selected.Count == 0)
        {
            Console.WriteLine("No test name contains \"" + filter + "\" (--list shows the names).");
            return 1;
        }

        HangWatch.Start(System.Threading.Thread.CurrentThread);
        foreach (KeyValuePair<string, Action> t in selected) Run(t.Key, t.Value);
        Console.WriteLine();
        Timings.Sort((a, b) => b.Value.CompareTo(a.Value));
        Console.WriteLine("Slowest tests:");
        for (int i = 0; i < Timings.Count && i < 5; i++)
            Console.WriteLine(string.Format("  {0,7} ms  {1}", Timings[i].Value, Timings[i].Key));
        Console.WriteLine();
        Console.WriteLine(_failures == 0
            ? "ALL " + _passed + " TESTS PASSED"
            : _failures + " TEST(S) FAILED, " + _passed + " passed");
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>"2/6": the second of six parts.</summary>
    private static bool ParsePart(string text, out int part, out int parts)
    {
        string[] two = text.Split('/');
        part = parts = 1;
        return two.Length == 2 && int.TryParse(two[0], out part) && int.TryParse(two[1], out parts) && parts >= 1 && part >= 1 && part <= parts;
    }

    private static void Run(string name, Action test)
    {
        var sw = Stopwatch.StartNew();
        Console.Write("- " + name + " ... ");
        HangWatch.Begin();
        try
        {
            test();
            _passed++;
            Console.WriteLine("ok (" + sw.ElapsedMilliseconds + " ms)");
        }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine("FAILED");
            Console.WriteLine("    " + ex.Message);
        }
        finally
        {
            HangWatch.End();
            Timings.Add(new KeyValuePair<string, long>(name, sw.ElapsedMilliseconds));
            UdpTransport.TestDropRate = 0;
            UdpTransport.TestDropSeed = null;
            UdpTransport.TestClock = null;
            UdpTransport.TestDropFilter = null;
            UdpTransport.TestWireTap = null;
            UdpCrypto.TestDerived = null;
            Session.SilenceTimeoutMs = 12000;
            Session.HeartbeatIntervalMs = 1000;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    /// <summary>Seed for the simulated packet loss: fixed, or MIRAGENET_TEST_SEED to replay a failed run.</summary>
    private static int LossSeed()
    {
        string env = Environment.GetEnvironmentVariable("MIRAGENET_TEST_SEED");
        if (string.IsNullOrEmpty(env)) return 4242;
        int seed;
        if (!int.TryParse(env, out seed)) throw new Exception("MIRAGENET_TEST_SEED must be an integer, not '" + env + "'");
        return seed;
    }

    /// <summary>Runs a loss test with a seeded loss pattern; a failure names the seed.</summary>
    private static void WithLossSeed(Action test)
    {
        int seed = LossSeed();
        UdpTransport.TestDropSeed = seed;
        try
        {
            test();
        }
        catch (Exception ex)
        {
            throw new Exception(ex.Message + " [loss seed " + seed + "; replay with MIRAGENET_TEST_SEED=" + seed + "]", ex);
        }
    }

    private static void PumpUntil(Func<bool> done, int timeoutMs, params Action[] pumps)
    {
        var sw = Stopwatch.StartNew();
        while (!done())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new Exception("timed out after " + timeoutMs + " ms");
            foreach (Action p in pumps) p();
            System.Threading.Thread.Sleep(1);
        }
    }

    private static void PumpFor(int ms, params Action[] pumps)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            foreach (Action p in pumps) p();
            System.Threading.Thread.Sleep(1);
        }
    }


    /// <summary>Parts of the suite that run at the same time (--part) use ports 2500 apart, below the usual ranges.</summary>
    internal static readonly int PortShift = Part(Environment.GetCommandLineArgs()) * -2500;
    private static int _nextPort = 47930 + PortShift; // (after PortShift: fields are set in this order)
    private static int FreshPort() { return _nextPort++; }

    private static int Part(string[] args)
    {
        int at = Array.IndexOf(args, "--part"), part, parts;
        return at >= 0 && at + 1 < args.Length && ParsePart(args[at + 1], out part, out parts) ? part - 1 : 0;
    }

    // ------------------------------------------------------------------ tests

    private static void WireRoundTrip()
    {
        var w = new WireWriter(4);
        w.U8(7).U16(65000).U32(0xDEADBEEF).I32(-5).U64(0x0123456789ABCDEFUL).F32(3.25f).Str("Mirage ünïcødé").Bool(true);
        w.Blob(new byte[] { 1, 2, 3 }, 0, 3);
        var r = new WireReader(w.Buffer, 0, w.Length);
        Check(r.U8() == 7, "u8");
        Check(r.U16() == 65000, "u16");
        Check(r.U32() == 0xDEADBEEF, "u32");
        Check(r.I32() == -5, "i32");
        Check(r.U64() == 0x0123456789ABCDEFUL, "u64");
        Check(r.F32() == 3.25f, "f32");
        Check(r.Str() == "Mirage ünïcødé", "str");
        Check(r.Bool(), "bool");
        byte[] blob = r.Blob();
        Check(blob.Length == 3 && blob[2] == 3, "blob");
        Check(r.Remaining == 0, "remaining");
        bool threw = false;
        try { r.U8(); } catch (WireException) { threw = true; }
        Check(threw, "reading past the end must throw");
    }

    private static byte[] Pattern(int index, int length)
    {
        var b = new byte[length];
        b[0] = (byte)index; b[1] = (byte)(index >> 8); b[2] = (byte)(index >> 16); b[3] = (byte)(index >> 24);
        for (int i = 4; i < length; i++) b[i] = (byte)(index * 31 + i * 7);
        return b;
    }

    private static void UdpReliability()
    {
        int port = FreshPort();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        int hostSideConn = -1, guestSideConn = -1;
        host.Connected += c => hostSideConn = c;
        guest.Connected += c => guestSideConn = c;
        guest.Connect(new IPEndPoint(IPAddress.Loopback, port));
        PumpUntil(() => hostSideConn > 0 && guestSideConn > 0, 5000, host.Poll, guest.Poll);

        UdpTransport.TestDropRate = 0.20;
        var rng = new Random(1234);
        const int count = 400;
        var sizes = new int[count];
        for (int i = 0; i < count; i++) sizes[i] = i % 97 == 0 ? 200000 : 4 + rng.Next(3000);

        var gotAtHost = new List<int>();
        var gotAtGuest = new List<int>();
        string error = null;
        host.Received += (c, ch, data, off, len) => Verify(gotAtHost, sizes, data, off, len, ref error);
        guest.Received += (c, ch, data, off, len) => Verify(gotAtGuest, sizes, data, off, len, ref error);
        // A dropped connection can never finish the transfer: fail with its reason instead of waiting out the timeout.
        host.Disconnected += (c, why) => { if (error == null) error = "host side disconnected: " + why; };
        guest.Disconnected += (c, why) => { if (error == null) error = "guest side disconnected: " + why; };

        for (int i = 0; i < count; i++)
        {
            byte[] m = Pattern(i, sizes[i]);
            guest.Send(guestSideConn, Channels.Events, Delivery.Reliable, m, 0, m.Length);
            host.Send(hostSideConn, Channels.Events, Delivery.Reliable, m, 0, m.Length);
        }
        PumpUntil(() => error != null || gotAtHost.Count == count && gotAtGuest.Count == count, 90000, host.Poll, guest.Poll);
        Check(error == null, error);
        host.Dispose();
        guest.Dispose();
    }

    /// <summary>
    /// A busy or slow peer pushes the retransmit timeout to its 1 s ceiling; then one segment is lost five times in a
    /// row. The link works otherwise, so the message must arrive instead of the connection hitting the 15 s give-up.
    /// Clock and losses are scripted, so the run is deterministic.
    /// </summary>
    private static void UdpRetransmitAtMaxRto()
    {
        const byte typeData = 3, typePong = 6; // datagram types (byte 3 of UdpTransport's header)
        const int dataHeader = 12;             // 8-byte header + channel, flags, seq
        byte[] lost = Encoding.ASCII.GetBytes("the segment that keeps getting lost");
        int drops = 0;
        bool dropPongs = false;
        long now = 0;
        UdpTransport.TestClock = () => now;
        UdpTransport.TestDropFilter = (buf, len) =>
        {
            if (buf[3] == typePong) return dropPongs; // once set up: no new samples, the timeout stays at the ceiling
            if (buf[3] != typeData || len != dataHeader + lost.Length || drops >= 5) return false;
            for (int i = 0; i < lost.Length; i++) if (buf[dataHeader + i] != lost[i]) return false;
            drops++;
            return true;
        };

        int port = FreshPort();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        try
        {
            int hostConn = -1, guestConn = -1;
            string closed = null;
            var got = new List<string>();
            host.Connected += c => hostConn = c;
            guest.Connected += c => guestConn = c;
            host.Disconnected += (c, why) => closed = "host side: " + why;
            guest.Disconnected += (c, why) => closed = "guest side: " + why;
            host.Received += (c, ch, data, off, len) => got.Add(Encoding.ASCII.GetString(data, off, len));
            Action step = () =>
            {
                now += 10;
                host.Poll();
                System.Threading.Thread.Sleep(1);
                guest.Poll();
                System.Threading.Thread.Sleep(1);
            };

            guest.Connect(new IPEndPoint(IPAddress.Loopback, port));
            for (int i = 0; i < 200 && (hostConn < 0 || guestConn < 0); i++) step();
            Check(hostConn > 0 && guestConn > 0, "setup: no connection");

            // The host stalls for 1.5 s (a long frame) while the guest keeps polling: the late answers to its pings
            // put the guest's timeout at the ceiling.
            for (int i = 0; i < 150; i++)
            {
                now += 10;
                guest.Poll();
                System.Threading.Thread.Sleep(1);
            }
            host.Poll();
            System.Threading.Thread.Sleep(5);
            guest.Poll();
            dropPongs = true;
            Check(guest.GetRtoMs(guestConn) == 1000, "setup: timeout " + guest.GetRtoMs(guestConn) + " ms, expected the 1000 ms ceiling");

            guest.Send(guestConn, Channels.Events, Delivery.Reliable, lost, 0, lost.Length);
            long sentAt = now;
            while (got.Count < 1 && closed == null && now - sentAt < 30000) step();
            Check(closed == null, "connection dropped after " + drops + " losses, " + (now - sentAt) + " ms after the send (" + closed + ")");
            Check(drops == 5 && got.Count == 1 && got[0] == Encoding.ASCII.GetString(lost),
                "segment not delivered (" + drops + " losses, " + got.Count + " received)");
        }
        finally
        {
            host.Dispose();
            guest.Dispose();
        }
    }

    /// <summary>
    /// The first segment of a long burst is lost three times, so the receiver's window stays at 0..511 while the later
    /// segments are acknowledged one by one. The sender must not fill the freed slots with sequence numbers past the
    /// window (the receiver would only drop them), and the whole burst must still arrive in order.
    /// </summary>
    private static void UdpSendStaysInWindow()
    {
        const byte typeData = 3; // datagram type (byte 3 of UdpTransport's header)
        const int count = 700, window = 512;
        var got = new List<int>();
        int firstLosses = 0, pastWindow = 0, maxSeq = -1;
        long now = 0;
        UdpTransport.TestClock = () => now;
        UdpTransport.TestDropFilter = (buf, len) =>
        {
            if (buf[3] != typeData || (buf[9] & 1) == 0) return false; // reliable data only: channel, flags, seq
            int seq = buf[10] | buf[11] << 8;
            if (seq > maxSeq) maxSeq = seq;
            if (got.Count == 0 && seq >= window) pastWindow++; // receiver still expects seq 0
            if (seq == 0 && firstLosses < 3) { firstLosses++; return true; }
            return false;
        };

        int port = FreshPort();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        try
        {
            int hostConn = -1, guestConn = -1;
            string error = null;
            host.Connected += c => hostConn = c;
            guest.Connected += c => guestConn = c;
            host.Disconnected += (c, why) => error = "host side disconnected: " + why;
            guest.Disconnected += (c, why) => error = "guest side disconnected: " + why;
            host.Received += (c, ch, data, off, len) =>
            {
                int index = BitConverter.ToInt32(data, off);
                if (index != got.Count && error == null) error = "out of order: expected #" + got.Count + " got #" + index;
                got.Add(index);
            };
            Action step = () =>
            {
                now += 10;
                host.Poll();
                System.Threading.Thread.Sleep(1);
                guest.Poll();
                System.Threading.Thread.Sleep(1);
            };
            guest.Connect(new IPEndPoint(IPAddress.Loopback, port));
            for (int i = 0; i < 200 && (hostConn < 0 || guestConn < 0); i++) step();
            Check(hostConn > 0 && guestConn > 0, "setup: no connection");

            for (int i = 0; i < count; i++)
            {
                byte[] m = BitConverter.GetBytes(i);
                guest.Send(guestConn, Channels.Events, Delivery.Reliable, m, 0, m.Length);
            }
            long start = now;
            while (got.Count < count && error == null && now - start < 30000) step();
            Check(error == null, error);
            Check(firstLosses == 3 && maxSeq == count - 1, "setup: " + firstLosses + " losses of seq 0, highest seq sent " + maxSeq);
            Check(pastWindow == 0, pastWindow + " data datagrams were sent past the receiver's window while seq 0 was missing");
            Check(got.Count == count, "only " + got.Count + " of " + count + " messages arrived");
        }
        finally
        {
            host.Dispose();
            guest.Dispose();
        }
    }

    /// <summary>
    /// The program queues a burst and then does other work for 300 ms before polling again (like the loss test's send
    /// loop, or a long frame). The ACKs that waited in the socket meanwhile measure the pause, not the network: the
    /// retransmit timeout must never rise above its 300 ms starting value, and the burst must still arrive.
    /// </summary>
    private static void UdpPauseKeepsRto()
    {
        const int count = 200, startRto = 300;
        long now = 0;
        UdpTransport.TestClock = () => now;
        int port = FreshPort();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        try
        {
            int hostConn = -1, guestConn = -1, got = 0, maxRto = 0;
            string error = null;
            host.Connected += c => hostConn = c;
            guest.Connected += c => guestConn = c;
            host.Disconnected += (c, why) => error = "host side disconnected: " + why;
            guest.Disconnected += (c, why) => error = "guest side disconnected: " + why;
            host.Received += (c, ch, data, off, len) => got++;
            Action step = () =>
            {
                now += 10;
                host.Poll();
                System.Threading.Thread.Sleep(1);
                guest.Poll();
                System.Threading.Thread.Sleep(1);
                if (guestConn > 0) maxRto = Math.Max(maxRto, guest.GetRtoMs(guestConn));
            };
            guest.Connect(new IPEndPoint(IPAddress.Loopback, port));
            for (int i = 0; i < 200 && (hostConn < 0 || guestConn < 0); i++) step();
            Check(hostConn > 0 && guestConn > 0, "setup: no connection");
            Check(guest.GetRtoMs(guestConn) == startRto, "setup: timeout " + guest.GetRtoMs(guestConn) + " ms before any data");

            for (int i = 0; i < count; i++)
            {
                byte[] m = BitConverter.GetBytes(i);
                guest.Send(guestConn, Channels.Events, Delivery.Reliable, m, 0, m.Length);
            }
            now += 300; // busy elsewhere: neither side polls
            long start = now;
            while (got < count && error == null && now - start < 10000) step();
            for (int i = 0; i < 100 && error == null; i++) step(); // a second of normal traffic and pings
            Check(error == null, error);
            Check(got == count, "only " + got + " of " + count + " messages arrived");
            Check(maxRto <= startRto, "retransmit timeout rose to " + maxRto + " ms after the pause (limit " + startRto + " ms)");
        }
        finally
        {
            host.Dispose();
            guest.Dispose();
        }
    }

    /// <summary>
    /// 400 reliable messages in one burst, and the first send of every tenth one is lost: 40 scattered gaps across
    /// the window. When the ACKs report everything the receiver holds, only the 40 lost segments need resending; an
    /// ACK that covers just the 32 after the first gap makes the sender resend most of the burst.
    /// </summary>
    private static void UdpWideAckLimitsResends()
    {
        const byte typeData = 3; // datagram type (byte 3 of UdpTransport's header)
        const int count = 400, lost = 40, maxResends = 60;
        var firstSent = new HashSet<int>();
        int resends = 0, got = 0;
        long now = 0;
        UdpTransport.TestClock = () => now;
        UdpTransport.TestDropFilter = (buf, len) =>
        {
            if (buf[3] != typeData || (buf[9] & 1) == 0) return false; // reliable data only: channel, flags, seq
            int seq = buf[10] | buf[11] << 8;
            if (!firstSent.Add(seq)) { resends++; return false; }
            return seq % 10 == 0;
        };

        int port = FreshPort();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        try
        {
            int hostConn = -1, guestConn = -1;
            string error = null;
            host.Connected += c => hostConn = c;
            guest.Connected += c => guestConn = c;
            host.Disconnected += (c, why) => error = "host side disconnected: " + why;
            guest.Disconnected += (c, why) => error = "guest side disconnected: " + why;
            host.Received += (c, ch, data, off, len) =>
            {
                if (BitConverter.ToInt32(data, off) != got && error == null) error = "out of order at #" + got;
                got++;
            };
            Action step = () =>
            {
                now += 10;
                host.Poll();
                System.Threading.Thread.Sleep(1);
                guest.Poll();
                System.Threading.Thread.Sleep(1);
            };
            guest.Connect(new IPEndPoint(IPAddress.Loopback, port));
            for (int i = 0; i < 200 && (hostConn < 0 || guestConn < 0); i++) step();
            Check(hostConn > 0 && guestConn > 0, "setup: no connection");

            for (int i = 0; i < count; i++)
            {
                byte[] m = BitConverter.GetBytes(i);
                guest.Send(guestConn, Channels.Events, Delivery.Reliable, m, 0, m.Length);
            }
            long start = now;
            while (got < count && error == null && now - start < 30000) step();
            Check(error == null, error);
            Check(got == count, "only " + got + " of " + count + " messages arrived");
            Check(resends >= lost && resends <= maxResends,
                resends + " resends for " + lost + " lost segments (allowed " + lost + " to " + maxResends + ")");
        }
        finally
        {
            host.Dispose();
            guest.Dispose();
        }
    }

    private static void Verify(List<int> got, int[] sizes, byte[] data, int off, int len, ref string error)
    {
        int index = data[off] | data[off + 1] << 8 | data[off + 2] << 16 | data[off + 3] << 24;
        if (index != got.Count) { error = "out of order: expected #" + got.Count + " got #" + index; return; }
        if (len != sizes[index]) { error = "message #" + index + " has length " + len + ", expected " + sizes[index]; return; }
        byte[] expect = Pattern(index, len);
        for (int i = 0; i < len; i++)
        {
            if (data[off + i] != expect[i]) { error = "message #" + index + " corrupted at byte " + i; return; }
        }
        got.Add(index);
    }

    private static void UdpUnreliable()
    {
        int port = FreshPort();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        int hostConn = -1, guestConn = -1;
        host.Connected += c => hostConn = c;
        guest.Connected += c => guestConn = c;
        guest.Connect(new IPEndPoint(IPAddress.Loopback, port));
        PumpUntil(() => hostConn > 0 && guestConn > 0, 5000, host.Poll, guest.Poll);

        var received = new List<int>();
        host.Received += (c, ch, data, off, len) => received.Add(BitConverter.ToInt32(data, off));
        for (int i = 0; i < 200; i++)
        {
            byte[] m = BitConverter.GetBytes(i);
            guest.Send(guestConn, Channels.State, Delivery.Unreliable, m, 0, m.Length);
        }
        PumpFor(300, host.Poll, guest.Poll);
        Check(received.Count > 0, "nothing received on the unreliable channel");
        for (int i = 1; i < received.Count; i++) Check(received[i] > received[i - 1], "unreliable delivery went backwards");

        // The sequence numbers below are counted from the guest's last one, so the host must have got that packet.
        Check(received[received.Count - 1] == 199,
            "the host's last unreliable packet is #" + received[received.Count - 1] + ", not the last one sent (#199)");

        // Older sequence numbers, sent straight from the socket: the last one again and one 10 behind, then the next
        // newer one. The newer one reaches the game and the older ones don't. It is sent after them, so once it has
        // arrived they have been read too (and had they come after it, they would be older still).
        ushort[] seqs = UnreliableSendSeqs(guest, guestConn);
        ushort last = seqs[Channels.State];
        int before = received.Count;
        seqs[Channels.State] = (ushort)(last - 1);
        SendRawUnreliable(guest, guestConn, Channels.State, BitConverter.GetBytes(-1));
        seqs[Channels.State] = (ushort)(last - 11);
        SendRawUnreliable(guest, guestConn, Channels.State, BitConverter.GetBytes(-2));
        seqs[Channels.State] = last;
        SendRawUnreliable(guest, guestConn, Channels.State, BitConverter.GetBytes(1000));
        PumpUntil(() => received.Contains(1000), 2000, host.Poll, guest.Poll);
        Check(!received.Contains(-1), "a packet with the last sequence number again was delivered");
        Check(!received.Contains(-2), "a stale packet (10 sequence numbers behind) was delivered");
        Check(received.Count == before + 1,
            (received.Count - before) + " packets delivered after the stale ones and the newer one, not 1");
        host.Dispose();
        guest.Dispose();
    }

    private sealed class Peer
    {
        public Session Session;
        public readonly List<string> Chat = new List<string>();
        public readonly List<string> States = new List<string>();
        public readonly List<string> Events = new List<string>();
        public string ClosedReason;

        public void Attach()
        {
            Session.ChatReceived += (slot, name, text) => Chat.Add(name + ":" + text);
            Session.StateReceived += (slot, payload) => States.Add(slot + ":" + Encoding.UTF8.GetString(payload));
            Session.EventReceived += (slot, payload) => Events.Add(slot + ":" + Encoding.UTF8.GetString(payload));
            Session.Closed += reason => ClosedReason = reason;
        }

        public void Poll() { Session.Poll(); }
    }

    private static Peer MakeHost(int port, string name, int maxPlayers, string password)
    {
        var transport = new UdpTransport(port) { AcceptIncoming = true };
        var p = new Peer
        {
            Session = Session.CreateHost(transport, new LocalPlayerInfo { Name = name, Character = 2, Password = password }, "Test Arena", maxPlayers),
        };
        p.Attach();
        return p;
    }

    private static Peer MakeGuest(int port, string name, string password)
    {
        return MakeGuest(port, name, password, true);
    }

    private static Peer MakeGuest(int port, string name, string password, bool filterText)
    {
        var transport = new UdpTransport(0);
        var p = new Peer
        {
            Session = Session.CreateGuest(transport, new LocalPlayerInfo { Name = name, Character = 3, Password = password, FilterText = filterText }, -1),
        };
        p.Attach();
        p.Session.SetHostConnection(transport.Connect(new IPEndPoint(IPAddress.Loopback, port)));
        return p;
    }

    private static int CountMembers(Session s)
    {
        int n = 0;
        foreach (Member m in s.Members) if (m != null) n++;
        return n;
    }

    private static void SessionFlow()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Aqua", 3, "");
        Peer g1 = MakeGuest(port, "Ven", "");
        Peer g2 = MakeGuest(port, "Terra", "");
        Action[] all = { host.Poll, g1.Poll, g2.Poll };

        PumpUntil(() => g1.Session.State == SessionState.Joined && g2.Session.State == SessionState.Joined &&
                        CountMembers(host.Session) == 3 && CountMembers(g1.Session) == 3 && CountMembers(g2.Session) == 3, 5000, all);
        Check(g1.Session.LocalSlot != g2.Session.LocalSlot, "guests got the same slot");
        Check(g2.Session.Members[g1.Session.LocalSlot].Name == "Ven", "roster name not propagated");

        g1.Session.SendChat("hello from ven");
        PumpUntil(() => g2.Chat.Contains("Ven:hello from ven") && host.Chat.Contains("Ven:hello from ven"), 3000, all);

        g2.Session.BroadcastState(Encoding.UTF8.GetBytes("pos-1"));
        PumpUntil(() => g1.States.Contains(g2.Session.LocalSlot + ":pos-1") && host.States.Contains(g2.Session.LocalSlot + ":pos-1"), 3000, all);

        host.Session.BroadcastState(Encoding.UTF8.GetBytes("host-pos"));
        PumpUntil(() => g1.States.Contains("0:host-pos") && g2.States.Contains("0:host-pos"), 3000, all);

        g1.Session.SendEvent(Session.ToAll, Encoding.UTF8.GetBytes("trinity-limit"));
        PumpUntil(() => host.Events.Contains(g1.Session.LocalSlot + ":trinity-limit") &&
                        g2.Events.Contains(g1.Session.LocalSlot + ":trinity-limit"), 3000, all);

        g1.Session.SendEvent(g2.Session.LocalSlot, Encoding.UTF8.GetBytes("direct"));
        PumpUntil(() => g2.Events.Contains(g1.Session.LocalSlot + ":direct"), 3000, all);
        Check(!host.Events.Contains(g1.Session.LocalSlot + ":direct"), "direct event leaked to the host");

        g1.Session.UpdateSelf(1, true);
        PumpUntil(() => g2.Session.Members[g1.Session.LocalSlot] != null && g2.Session.Members[g1.Session.LocalSlot].Ready, 4000, all);

        // the game says which character they play: everyone sees that one, and they stay ready
        g1.Session.UpdateCharacter(3);
        host.Session.UpdateCharacter(1);
        PumpUntil(() => g2.Session.Members[g1.Session.LocalSlot].Character == 3 && g2.Session.Members[0].Character == 1, 4000, all);
        Check(g2.Session.Members[g1.Session.LocalSlot].Ready && !g2.Session.Members[0].Ready, "a player's character changes nothing else");

        g2.Session.Leave("bye");
        PumpUntil(() => CountMembers(host.Session) == 2 && CountMembers(g1.Session) == 2, 4000, host.Poll, g1.Poll);

        host.Session.Leave("host quit");
        PumpUntil(() => g1.ClosedReason != null, 4000, g1.Poll);
        Check(g1.ClosedReason.Contains("host"), "guest close reason was: " + g1.ClosedReason);
    }

    /// <summary>
    /// The service itself with both its threads, as in the game: a player's frames at 60 a second reach a guest at that
    /// pace, and the presses in them add up exactly in both directions, also when frames or packets fall together.
    /// </summary>
    private static void GameBuffersEveryFrame()
    {
        int port = FreshPort(), savedPort = NetService.LanPort;
        bool savedSteam = NetService.SteamEnabled;
        NetService.SteamEnabled = false;
        NetService.LanPort = port;
        try
        {
            NetService.Start();
            NetService.Enqueue(() => NetService.HostLan("Test"));
            PumpUntil(() => NetService.View.InSession, 5000);
            Peer guest = MakeGuest(port, "Ven", "");
            int arrived = 0, presses = 0, lastSeen = 0;
            bool inOrder = true;
            guest.Session.StateReceived += (slot, payload) =>
            {
                byte[] a;
                if (payload[0] != NetService.PayloadSlotAPacked || !NetService.TryDecodeSlot(payload, out a)) return;
                int frame = BitConverter.ToInt32(a, 8);
                inOrder &= frame > lastSeen;
                lastSeen = frame;
                arrived++;
                presses += MirageNet.Game.PlayerSync.Presses(a);
            };
            PumpUntil(() => guest.Session.State == SessionState.Joined, 5000, guest.Poll);

            const int frames = 120;
            int pressed = 0;
            Stopwatch clock = Stopwatch.StartNew();
            for (int f = 1; f <= frames; f++)
            {
                var a = new byte[0x400];
                a[0x01] = 5; a[0xC4] = 0x13;
                BitConverter.GetBytes(f).CopyTo(a, 8);
                if (f % 3 == 0) { a[0xE2] = 1; pressed++; }
                NetService.PublishLocalSlots(a, null);
                while (clock.Elapsed.TotalMilliseconds < f * 1000.0 / 60) { guest.Poll(); System.Threading.Thread.Sleep(1); }
            }
            PumpUntil(() => lastSeen == frames, 3000, guest.Poll);
            Check(inOrder, "frames arrived out of order");
            Check(presses == pressed, "pressed " + pressed + " times, the other game counted " + presses);
            Check(arrived >= frames * 3 / 4, "only " + arrived + " of " + frames + " frames went out");
            Console.Write("\n    " + arrived + " of " + frames + " frames arrived in " + clock.ElapsedMilliseconds + " ms ");

            // the other way: a burst of packets between two of our frames still counts every press
            byte from = guest.Session.LocalSlot;
            var packet = new byte[0x400];
            packet[0x01] = 5; packet[0xC4] = 0x13; packet[0xE2] = 1;
            var tagged = new byte[1 + 0x400];
            tagged[0] = NetService.PayloadSlotA;
            Buffer.BlockCopy(packet, 0, tagged, 1, 0x400);
            for (int i = 0; i < 7; i++) guest.Session.BroadcastState(tagged);
            int counted = 0;
            RemoteSlots remote;
            PumpUntil(() => NetService.SnapshotRemoteSlots().TryGetValue(from, out remote) && remote.ACount >= 7, 3000, guest.Poll);
            counted += NetService.TakePresses(from);
            Check(counted == 7, "7 presses sent in a burst, " + counted + " counted");
            Check(NetService.TakePresses(from) == 0, "and only once");
            Check(NetService.TakePresses(5) == 0, "nobody there");

            // the effects of a player's moves travel next to the buffers, both ways
            EffectWire.Message shown = null;
            guest.Session.StateReceived += (slot, payload) => { if (payload[0] == NetService.PayloadEffects) EffectWire.TryRead(payload, 1, out shown); };
            var fx = new EffectWire.Message { Sequence = 7, Opacity = 12 };
            EffectWire.Effect disc = EffectWire.Effect.Plain();
            disc.Number = 7; disc.X = 3.5f;
            fx.Effects.Add(disc);
            NetService.PublishLocalSlots(new byte[0x400], null, fx);
            PumpUntil(() => shown != null, 3000, guest.Poll);
            Check(shown.Sequence == 7 && shown.Opacity == 12 && shown.Effects.Count == 1 && shown.Effects[0].X == 3.5f, "the guest gets this player's effects");
            Check(NetService.EffectsOf(from) == null, "nothing from the guest yet");
            Action<ushort, byte> say = (sequence, opacity) =>
            {
                byte[] m = EffectWire.Write(new EffectWire.Message { Sequence = sequence, Opacity = opacity });
                var p = new byte[m.Length + 1];
                p[0] = NetService.PayloadEffects;
                Buffer.BlockCopy(m, 0, p, 1, m.Length);
                guest.Session.BroadcastState(p);
            };
            say(65535, 1);
            PumpUntil(() => NetService.EffectsOf(from) != null, 3000, guest.Poll);
            say(65534, 2); // came late: older than the last one
            guest.Session.BroadcastState(tagged);
            PumpUntil(() => NetService.SnapshotRemoteSlots().TryGetValue(from, out remote) && remote.ACount >= 8, 3000, guest.Poll);
            Check(NetService.EffectsOf(from).Opacity == 1, "one that comes late is not used");
            say(3, 3);
            PumpUntil(() => NetService.EffectsOf(from) != null && NetService.EffectsOf(from).Sequence == 3, 3000, guest.Poll);
            Check(NetService.EffectsOf(from).Opacity == 3, "the newest counts");
            guest.Session.BroadcastState(new byte[] { NetService.PayloadEffects, 1, 2, 3 }); // malformed: ignored
            PumpUntil(() => NetService.EffectsOf(from) == null, 3000, guest.Poll);
            Check(NetService.EffectsOf(5) == null, "half a second later it does not hold any more, and nobody else has any");
            guest.Session.Leave("done");
        }
        finally
        {
            NetService.Stop();
            NetService.LanPort = savedPort;
            NetService.SteamEnabled = savedSteam;
        }
    }

    private static void SessionRejects()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 2, "secret");
        Peer wrong = MakeGuest(port, "Intruder", "nope");
        PumpUntil(() => wrong.ClosedReason != null, 5000, host.Poll, wrong.Poll);
        Check(wrong.ClosedReason.Contains("password"), "reason was: " + wrong.ClosedReason);

        Peer ok = MakeGuest(port, "Friend", "secret");
        PumpUntil(() => ok.Session.State == SessionState.Joined, 5000, host.Poll, ok.Poll);

        Peer third = MakeGuest(port, "Late", "secret");
        PumpUntil(() => third.ClosedReason != null, 5000, host.Poll, ok.Poll, third.Poll);
        Check(third.ClosedReason.Contains("full"), "reason was: " + third.ClosedReason);
        host.Session.Leave("done");
        PumpFor(100, ok.Poll);
    }

    private static void SessionBuildMismatch()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 3, "");
        var transport = new UdpTransport(0);
        var local = new LocalPlayerInfo { Name = "Old", BuildId = "0.1.0+other" };
        Session old = Session.CreateGuest(transport, local, -1);
        string closed = null;
        old.Closed += reason => closed = reason;
        old.SetHostConnection(transport.Connect(new IPEndPoint(IPAddress.Loopback, port)));
        PumpUntil(() => closed != null, 5000, host.Poll, old.Poll);
        Check(closed.Contains("different MirageNet build"), "reason was: " + closed);
        Check(CountMembers(host.Session) == 1, "the mismatched guest got a slot");
        host.Session.Leave("done");
    }

    /// <summary>A modified client: a raw transport that sends HELLO frames itself and never closes on a reject.</summary>
    private sealed class RawClient
    {
        public readonly UdpTransport Transport = new UdpTransport(0);
        public int Conn = -1;
        public bool Connected, Rejected;
        public string DisconnectReason;

        public RawClient(int port)
        {
            Transport.Connected += c => Connected = true;
            Transport.Disconnected += (c, reason) => DisconnectReason = reason;
            Transport.Received += (c, ch, data, off, len) =>
            {
                if (len > 0 && data[off] == 3) Rejected = true;
                if (len >= 5 && data[off] == 7) // answer the host's heartbeat PING with a PONG, as a live peer would
                {
                    var w = new WireWriter(8);
                    w.U8(8).Raw(data, off + 1, 4);
                    Transport.Send(c, Channels.Control, Delivery.Reliable, w.Buffer, 0, w.Length);
                }
            };
            Conn = Transport.Connect(new IPEndPoint(IPAddress.Loopback, port));
        }

        public void Hello(string buildId)
        {
            var w = new WireWriter(256);
            w.U8(1).U16(Session.ProtocolVersion).U32(MirageNet.Core.GameBuild.Fingerprint).Str(buildId)
             .Str("Raw").U8(0);
            Transport.Send(Conn, Channels.Control, Delivery.Reliable, w.Buffer, 0, w.Length);
        }

        public void Poll() { Transport.Poll(); }
    }

    private static int HeartbeatEntries(Session s)
    {
        var f = typeof(Session).GetField("_lastHeard", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        return ((System.Collections.ICollection)f.GetValue(s)).Count;
    }

    private static void SessionRejectDisconnects()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 3, "");
        var raw = new RawClient(port);
        PumpUntil(() => raw.Connected, 5000, host.Poll, raw.Poll);
        raw.Hello("0.0.0+other");
        PumpUntil(() => raw.Rejected, 5000, host.Poll, raw.Poll);
        // A modified client ignores the reject and retries on the same connection with the right build.
        raw.Hello(MirageNet.Mod.BuildId);
        PumpUntil(() => raw.DisconnectReason != null, 5000, host.Poll, raw.Poll);
        PumpFor(200, host.Poll, raw.Poll);
        Check(CountMembers(host.Session) == 1, "the rejected connection joined with a retried HELLO");
        Check(HeartbeatEntries(host.Session) == 0, "the host still tracks the rejected connection");
        host.Session.Leave("done");
        raw.Transport.Dispose();
    }

    private static void SessionPasswordLockout()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 3, "secret");
        for (int i = 0; i < 5; i++)
        {
            Peer wrong = MakeGuest(port, "Guess" + i, "guess" + i);
            PumpUntil(() => wrong.ClosedReason != null, 5000, host.Poll, wrong.Poll);
            Check(wrong.ClosedReason.Contains("password"), "reason was: " + wrong.ClosedReason);
        }
        // The right password from the same address is refused while the lockout lasts.
        Peer right = MakeGuest(port, "Right", "secret");
        PumpUntil(() => right.ClosedReason != null || right.Session.State == SessionState.Joined, 5000, host.Poll, right.Poll);
        Check(right.Session.State != SessionState.Joined, "joined during the lockout");
        Check(right.ClosedReason.Contains("too many"), "reason was: " + right.ClosedReason);
        Check(CountMembers(host.Session) == 1, "the locked-out guest got a slot");
        host.Session.Leave("done");
    }

    private static void UdpConnectionCap()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 2, "");
        // Cap for 2 players: 1 guest + a margin of 4 = 5 connections.
        var clients = new List<RawClient>();
        for (int i = 0; i < 8; i++) clients.Add(new RawClient(port));
        Func<bool> settled = () =>
        {
            foreach (RawClient c in clients) if (!c.Connected && c.DisconnectReason == null) return false;
            return true;
        };
        var pumps = new List<Action> { host.Poll };
        foreach (RawClient c in clients) pumps.Add(c.Poll);
        PumpUntil(settled, 5000, pumps.ToArray());
        int connected = 0, refused = 0;
        foreach (RawClient c in clients)
        {
            if (c.Connected) connected++;
            else if (c.DisconnectReason.Contains("refused")) refused++;
        }
        Check(connected == 5 && refused == 3, connected + " connected and " + refused + " refused, expected 5 and 3");
        host.Session.Leave("done");
        foreach (RawClient c in clients) c.Transport.Dispose();
    }

    private static void SessionHandshakeDeadline()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 2, "");
        // Fill the cap (5 for 2 players) with clients that answer heartbeats but never send HELLO.
        var squatters = new List<RawClient>();
        var pumps = new List<Action> { host.Poll };
        for (int i = 0; i < 5; i++)
        {
            var c = new RawClient(port);
            squatters.Add(c);
            pumps.Add(c.Poll);
        }
        PumpUntil(() => squatters.TrueForAll(c => c.Connected), 5000, pumps.ToArray());
        var probe = new RawClient(port);
        PumpUntil(() => probe.Connected || probe.DisconnectReason != null, 5000, host.Poll, probe.Poll);
        Check(!probe.Connected, "the cap was not full");
        probe.Transport.Dispose();
        // They answer heartbeats, so only the host's handshake deadline (10 s by default) can drop them.
        PumpUntil(() => squatters.TrueForAll(c => c.DisconnectReason != null), 14000, pumps.ToArray());
        Peer real = MakeGuest(port, "Real", "");
        pumps.Add(real.Poll);
        PumpUntil(() => real.Session.State == SessionState.Joined || real.ClosedReason != null, 5000, pumps.ToArray());
        Check(real.Session.State == SessionState.Joined, "a real guest could not join: " + real.ClosedReason);
        host.Session.Leave("done");
        foreach (RawClient c in squatters) c.Transport.Dispose();
    }

    private static void SessionWordFilter()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Aqua", 4, "");
        Peer ven = MakeGuest(port, "Ven", "");
        Peer rude = MakeGuest(port, "PornKing", "");
        Peer off = MakeGuest(port, "Terra", "", false);   // [General] FilterText=false
        Action[] all = { host.Poll, ven.Poll, rude.Poll, off.Poll };
        PumpUntil(() => CountMembers(host.Session) == 4 && CountMembers(ven.Session) == 4 &&
                        CountMembers(rude.Session) == 4 && CountMembers(off.Session) == 4, 5000, all);

        // A listed name is masked by the host for everyone, but its owner still sees it as typed.
        byte rudeSlot = rude.Session.LocalSlot;
        Check(host.Session.Members[rudeSlot].Name == "***", "host shows the name as " + host.Session.Members[rudeSlot].Name);
        Check(ven.Session.Members[rudeSlot].Name == "***", "another guest shows the name as " + ven.Session.Members[rudeSlot].Name);
        Check(rude.Session.Members[rudeSlot].Name == "PornKing", "its owner shows the name as " + rude.Session.Members[rudeSlot].Name);

        // A guest's chat line: filtered where others see it, unchanged on the sender's screen and for a player who
        // turned the filter off.
        ven.Session.SendChat("this is p0rn");
        PumpUntil(() => rude.Chat.Count > 0 && host.Chat.Count > 0 && ven.Chat.Count > 0 && off.Chat.Count > 0, 3000, all);
        Check(rude.Chat[0] == "Ven:***", "another guest got " + rude.Chat[0]);
        Check(host.Chat[0] == "Ven:***", "the host got " + host.Chat[0]);
        Check(ven.Chat[0] == "Ven:this is p0rn", "the sender saw " + ven.Chat[0]);
        Check(off.Chat[0] == "Ven:this is p0rn", "the player with the filter off got " + off.Chat[0]);

        // The host's own line, and a clean line from the masked player.
        host.Session.SendChat("see example.com");
        rude.Session.SendChat("good game");
        PumpUntil(() => ven.Chat.Count >= 3 && host.Chat.Count >= 3 && rude.Chat.Count >= 3, 3000, all);
        Check(ven.Chat.Contains("Aqua:***") && host.Chat.Contains("Aqua:see example.com"), "host line: " + string.Join(" | ", ven.Chat) + " / " + string.Join(" | ", host.Chat));
        Check(ven.Chat.Contains("***:good game") && rude.Chat.Contains("PornKing:good game"), "masked player's line: " + string.Join(" | ", ven.Chat) + " / " + string.Join(" | ", rude.Chat));
        host.Session.Leave("done");
        PumpFor(100, ven.Poll, rude.Poll, off.Poll);
    }

    /// <summary>An in-memory transport: the test plays the host by raising Connected and Received itself.</summary>
    private sealed class FakeTransport : ITransport
    {
        public int Sent;
        public bool Disposed;
        public string Name { get { return "fake"; } }
        public void Poll() { }
        public void Send(int connection, byte channel, Delivery delivery, byte[] data, int offset, int count) { Sent++; }
        public void Disconnect(int connection, string reason) { }
        public int GetRtt(int connection) { return -1; }
        public string Describe(int connection) { return "fake " + connection; }
        public void Dispose() { Disposed = true; }
        public event Action<int> Connected;
        public event Action<int, string> Disconnected;
        public event Action<int, byte, byte[], int, int> Received;

        public void RaiseConnected(int conn) { var h = Connected; if (h != null) h(conn); }
        public void RaiseDisconnected(int conn, string reason) { var h = Disconnected; if (h != null) h(conn, reason); }
        public void Deliver(int conn, WireWriter w) { var h = Received; if (h != null) h(conn, Channels.Control, w.Buffer, 0, w.Length); }
    }

    private static void SessionWelcomeOutOfRange()
    {
        // A broken or modified host: WELCOME carries a slot or player count the guest cannot index with.
        // Each case: slot, max players, whether the guest must accept it.
        int[][] cases =
        {
            new[] { 1, 3, 1 },                                   // a normal join (positive control)
            new[] { Session.MaxSlots - 1, Session.MaxSlots, 1 }, // the highest real slot
            new[] { Session.MaxSlots, Session.MaxSlots, 0 },
            new[] { 255, 3, 0 },
            new[] { 0, 3, 0 },                                   // slot 0 is always the host's
            new[] { 3, 3, 0 },                                   // beyond the host's own player count
            new[] { 1, Session.MaxSlots + 1, 0 },
            new[] { 1, 255, 0 },
            new[] { 1, 0, 0 },
        };
        var logged = new List<string>();
        Action<string> sink = line => { lock (logged) logged.Add(line); };
        MirageNet.Core.Log.LineWritten += sink;
        try
        {
            foreach (int[] c in cases)
            {
                string label = "slot " + c[0] + ", max " + c[1];
                var t = new FakeTransport();
                Session guest = Session.CreateGuest(t, new LocalPlayerInfo { Name = "Ventus", Character = 3 }, 1);
                string closed = null;
                guest.Closed += reason => closed = reason;
                try
                {
                    t.RaiseConnected(1);
                    var w = new WireWriter(64);
                    w.U8(2).U8((byte)c[0]).U8((byte)c[1]).Str("Hidden Arena").Str("1.0.0").U8(0).Str("");
                    t.Deliver(1, w);
                    w = new WireWriter(8);
                    w.U8(8).U32(0); // PONG
                    t.Deliver(1, w);
                    guest.BroadcastState(new byte[] { Session.PresencePayloadType, 1, 2, 3 });
                    guest.Poll();
                }
                catch (Exception ex)
                {
                    throw new Exception(label + ": guest threw " + ex.GetType().Name + ": " + ex.Message);
                }
                if (c[2] == 1)
                {
                    Check(guest.State == SessionState.Joined && closed == null, label + ": a valid WELCOME was refused: " + closed);
                    Check(guest.LocalSlot == c[0] && guest.MaxPlayers == c[1], label + ": slot or player count not taken");
                    guest.Leave("done");
                    continue;
                }
                Check(guest.State == SessionState.Closed, label + ": the guest kept the session open (" + guest.State + ")");
                Check(closed != null && closed.Contains("the host sent an invalid"), label + ": close reason was: " + closed);
                Check(t.Disposed, label + ": the transport was not closed");
            }
        }
        finally
        {
            MirageNet.Core.Log.LineWritten -= sink;
        }
        lock (logged)
        {
            foreach (string line in logged)
                Check(!line.Contains("Ventus") && !line.Contains("Hidden Arena"), "a name reached the log: " + line);
        }
    }

    private static void SessionGuestEventsAfterWelcome()
    {
        var t = new FakeTransport();
        Session guest = Session.CreateGuest(t, new LocalPlayerInfo { Name = "Ventus", Character = 3 }, 1);
        var events = new List<string>();
        var states = new List<string>();
        guest.EventReceived += (from, payload) => events.Add(from + ":" + payload.Length);
        guest.StateReceived += (from, payload) => states.Add(from + ":" + payload.Length);
        try
        {
            t.RaiseConnected(1);
            Action<byte> sendEvent = from =>
            {
                var w = new WireWriter(16);
                w.U8(30).U8(from).U8(Session.ToAll).U8(0x4D).U8(3);
                t.Deliver(1, w);
            };
            Action<byte> sendState = from =>
            {
                var w = new WireWriter(16);
                w.U8(20).U8(from).U8(Session.PresencePayloadType).U8(1).U8(2);
                t.Deliver(1, w);
            };
            sendEvent(0);
            sendState(0);
            Check(events.Count == 0 && states.Count == 0, "taken before WELCOME: events " + string.Join(",", events.ToArray()) +
                  ", states " + string.Join(",", states.ToArray()));

            var welcome = new WireWriter(64);
            welcome.U8(2).U8(1).U8(3).Str("Arena").Str("1.0.0").U8(0).Str("");
            t.Deliver(1, welcome);
            Check(guest.State == SessionState.Joined, "the WELCOME was not taken");
            foreach (byte from in new byte[] { (byte)Session.MaxSlots, 200, 255 })
            {
                sendEvent(from);
                sendState(from);
            }
            Check(events.Count == 0 && states.Count == 0, "taken from a slot outside the session: events " +
                  string.Join(",", events.ToArray()) + ", states " + string.Join(",", states.ToArray()));
            sendEvent(0);
            sendState(2);
            Check(events.Count == 1 && events[0] == "0:2", "the host's event after WELCOME was not delivered: " + string.Join(",", events.ToArray()));
            Check(states.Count == 1 && states[0] == "2:3", "a member's state after WELCOME was not delivered: " + string.Join(",", states.ToArray()));
            guest.Leave("done");
        }
        finally
        {
            t.Dispose();
        }
    }

    private static void SessionTimeout()
    {
        Session.SilenceTimeoutMs = 1500;
        Session.HeartbeatIntervalMs = 200;
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 3, "");
        Peer g = MakeGuest(port, "Ghost", "");
        PumpUntil(() => g.Session.State == SessionState.Joined && CountMembers(host.Session) == 2, 5000, host.Poll, g.Poll);
        // The guest stops polling (crash / frozen game): the host must notice on its own.
        PumpUntil(() => CountMembers(host.Session) == 1, 6000, host.Poll);
        host.Session.Leave("done");
    }

    private static ushort[] UnreliableSendSeqs(UdpTransport t, int connection)
    {
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var byHandle = (System.Collections.IDictionary)typeof(UdpTransport).GetField("_byHandle", flags).GetValue(t);
        object conn = byHandle[connection];
        var pub = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
        return (ushort[])conn.GetType().GetField("UnreliableSendSeq", pub).GetValue(conn);
    }

    /// <summary>
    /// Sends one unreliable datagram straight from a transport's socket, bypassing its size check, the way a
    /// modified client could. Uses reflection to reach the connection id and the unreliable sequence counter
    /// (<see cref="UnreliableSendSeqs"/> lets a test set that counter first).
    /// </summary>
    private static void SendRawUnreliable(UdpTransport t, int connection, byte channel, byte[] msg)
    {
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var socket = (System.Net.Sockets.Socket)typeof(UdpTransport).GetField("_socket", flags).GetValue(t);
        var byHandle = (System.Collections.IDictionary)typeof(UdpTransport).GetField("_byHandle", flags).GetValue(t);
        object conn = byHandle[connection];
        var pub = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
        uint connId = (uint)conn.GetType().GetField("ConnId", pub).GetValue(conn);
        var remote = (IPEndPoint)conn.GetType().GetField("Remote", pub).GetValue(conn);
        var seqs = (ushort[])conn.GetType().GetField("UnreliableSendSeq", pub).GetValue(conn);
        var secure = (SecureChannel)conn.GetType().GetField("Channel", pub).GetValue(conn);
        ushort seq = ++seqs[channel];
        var h = new WireWriter(8);
        h.U8((byte)'M').U8((byte)'N').U8(UdpTransport.ProtocolVersion).U8(3).U32(connId);
        var w = new WireWriter(msg.Length + 16);
        w.U8(channel).U8(0).U16(seq).Raw(msg, 0, msg.Length);
        byte[] rec = secure.Seal(h.ToArray(), w.Buffer, 0, w.Length);
        socket.SendTo(rec, 0, rec.Length, System.Net.Sockets.SocketFlags.None, remote);
    }

    private static void SessionOversizedState()
    {
        Session.SilenceTimeoutMs = 1500;
        Session.HeartbeatIntervalMs = 200;
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 3, "");
        Peer g1 = MakeGuest(port, "Big", "");
        Peer g2 = MakeGuest(port, "Small", "");
        // Like the network thread: a throwing poll is logged and the loop goes on. Count those throws.
        int hostErrors = 0;
        string firstError = null;
        Action hostPoll = () =>
        {
            try { host.Poll(); }
            catch (Exception ex) { hostErrors++; if (firstError == null) firstError = ex.GetType().Name + ": " + ex.Message; }
        };
        Action[] all = { hostPoll, g1.Poll, g2.Poll };
        PumpUntil(() => g1.Session.State == SessionState.Joined && g2.Session.State == SessionState.Joined &&
                        CountMembers(host.Session) == 3, 5000, all);
        byte slot1 = g1.Session.LocalSlot;
        var g1t = (UdpTransport)g1.Session.Transport;
        int g1HostConn = -1;
        for (int c = 1; c < 8 && g1HostConn < 0; c++) if (g1t.Describe(c) != "udp ?") g1HostConn = c;
        Check(g1HostConn > 0, "guest connection to the host not found");

        // A state message the host cannot relay unreliably: once as a raw large datagram, once on the reliable path.
        foreach (int size in new[] { 1600, 2000 })
        {
            var big = new byte[size];
            big[0] = 20; big[1] = slot1; big[2] = Session.PresencePayloadType;
            for (int i = 3; i < size; i++) big[i] = (byte)'x';
            SendRawUnreliable(g1t, g1HostConn, Channels.State, big);
            g1t.Send(g1HostConn, Channels.State, Delivery.Reliable, big, 0, big.Length);
            PumpFor(300, all);
        }

        // The host must keep working: chat and state still flow both ways, heartbeats keep everyone in.
        g1.Session.SendChat("still here");
        g1.Session.BroadcastState(Encoding.UTF8.GetBytes("pos-after"));
        host.Session.BroadcastState(Encoding.UTF8.GetBytes("host-after"));
        PumpUntil(() => g2.Chat.Contains("Big:still here") && g2.States.Contains(slot1 + ":pos-after") &&
                        g1.States.Contains("0:host-after") && g2.States.Contains("0:host-after"), 3000, all);
        PumpFor(2500, all);
        Check(hostErrors == 0, "host poll threw " + hostErrors + " time(s), first: " + firstError);
        Check(host.Session.State == SessionState.Joined && g1.Session.State == SessionState.Joined &&
              g2.Session.State == SessionState.Joined && CountMembers(host.Session) == 3, "a player was dropped");
        foreach (string s in g2.States) Check(s.Length < 1000, "the oversized state was relayed");
        foreach (string s in host.States) Check(s.Length < 1000, "the host accepted the oversized state");
        host.Session.Leave("done");
        PumpFor(100, g1.Poll, g2.Poll);
    }

    private static void SessionUnderLoss()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 3, "");
        Peer g1 = MakeGuest(port, "A", "");
        Peer g2 = MakeGuest(port, "B", "");
        Action[] all = { host.Poll, g1.Poll, g2.Poll };
        PumpUntil(() => g1.Session.State == SessionState.Joined && g2.Session.State == SessionState.Joined, 5000, all);
        UdpTransport.TestDropRate = 0.10;
        var sw = Stopwatch.StartNew();
        int i = 0, statesSent = 0;
        while (sw.ElapsedMilliseconds < 3000)
        {
            if (i % 2 == 0)
            {
                g1.Session.BroadcastState(Encoding.UTF8.GetBytes("a" + i));
                g2.Session.BroadcastState(Encoding.UTF8.GetBytes("b" + i));
                g1.Session.SendChat("msg" + i);
                statesSent++;
            }
            i++;
            foreach (Action p in all) p();
            System.Threading.Thread.Sleep(1);
        }
        UdpTransport.TestDropRate = 0;
        // Let reliable chat catch up: until every chat reached the host and g2, at most 6 s (a fixed 2.5 s before,
        // which was tight when the machine was busy).
        Func<Peer, int> chatsAt = p => { int n = 0; foreach (string c in p.Chat) if (c.StartsWith("A:msg")) n++; return n; };
        var drain = Stopwatch.StartNew();
        while (drain.ElapsedMilliseconds < 6000 && !(chatsAt(host) == statesSent && chatsAt(g2) == statesSent))
        {
            foreach (Action p in all) p();
            System.Threading.Thread.Sleep(1);
        }
        Check(host.Session.State == SessionState.Joined && g1.Session.State == SessionState.Joined &&
              g2.Session.State == SessionState.Joined, "a session closed under packet loss");
        // g1 -> host -> g2 is two lossy hops (~81% expected). Unreliable state may drop; it must not collapse.
        int relayed = 0;
        foreach (string s in g2.States) if (s.StartsWith(g1.Session.LocalSlot + ":a")) relayed++;
        Check(relayed >= statesSent * 0.6, "too few relayed state packets: " + relayed + " of " + statesSent);
        // Reliable chat: every chat g1 sent reaches the host and, relayed, g2, each once and in the order sent.
        int atHost = chatsAt(host), atG2 = chatsAt(g2);
        Check(statesSent > 0 && atHost == statesSent, "reliable chat lost on the way to the host (" + atHost + " of " + statesSent + ")");
        Check(atG2 == statesSent, "reliable chat lost on the way to g2 (" + atG2 + " of " + statesSent + ")");
        CheckChatsInOrder(host, "the host");
        CheckChatsInOrder(g2, "g2");
        host.Session.Leave("done");
        PumpFor(100, g1.Poll, g2.Poll);
    }

    /// <summary>The "A:msg&lt;n&gt;" chats a peer got carry n = 0, 2, 4, ... in order, with none missing or repeated.</summary>
    private static void CheckChatsInOrder(Peer p, string who)
    {
        int expect = 0;
        foreach (string c in p.Chat)
        {
            if (!c.StartsWith("A:msg")) continue;
            int n = int.Parse(c.Substring(5));
            Check(n == expect, who + " got chat #" + n + " where #" + expect + " was next");
            expect += 2;
        }
    }

    private static void LogRedaction()
    {
        string s = MirageNet.Core.Log.Redact("peer 203.0.113.45:47821 lan 192.168.1.20 loop 127.0.0.1 nat 10.0.0.7 v1.0.0.1");
        Check(!s.Contains("203.0.113.45"), "public IP not masked: " + s);
        Check(s.Contains("x.x.x.x:47821"), "masked form missing: " + s);
        Check(s.Contains("192.168.1.20") && s.Contains("127.0.0.1") && s.Contains("10.0.0.7"), "private addresses should stay: " + s);
    }

    private static void LogPrivacy()
    {
        // Distinctive values that must never reach a log line.
        const string hostName = "Zephyrine", guestName1 = "Quillonbe", guestName2 = "Marrowind", intruderName = "Oxtavarne";
        const string sessionName = "Velvetcairn Arena", chatWord = "xylofrondic", guestChatWord = "brambleqvist";
        const ulong steamId = 76561198099887766UL, steamLobby = 109775241234567890UL;
        const string password = "Quorvasphinx7", wrongPassword = "Trellismoor4";
        var lines = new List<string>();
        Action<string> capture = line => { lock (lines) lines.Add(line); };
        bool verbose = MirageNet.Core.Log.Verbose;
        MirageNet.Core.Log.Verbose = true;
        MirageNet.Core.Log.LineWritten += capture;
        try
        {
            int port = FreshPort();
            var hostTransport = new UdpTransport(port) { AcceptIncoming = true };
            var host = new Peer
            {
                Session = Session.CreateHost(hostTransport, new LocalPlayerInfo { Name = hostName, Character = 2, Password = password }, sessionName, 3),
            };
            host.Attach();
            Peer g1 = MakeGuest(port, guestName1, password);
            Peer g2 = MakeGuest(port, guestName2, password);
            Action[] all = { host.Poll, g1.Poll, g2.Poll };
            PumpUntil(() => g1.Session.State == SessionState.Joined && g2.Session.State == SessionState.Joined &&
                            CountMembers(g1.Session) == 3 && CountMembers(g2.Session) == 3, 5000, all);

            // A refused join with its own name (wrong password) goes through the transport's refusal path.
            Peer intruder = MakeGuest(port, intruderName, wrongPassword);
            PumpUntil(() => intruder.ClosedReason != null, 5000, host.Poll, intruder.Poll);

            host.Session.SendChat("host says " + chatWord);
            g1.Session.SendChat("guest says " + guestChatWord);
            PumpUntil(() => g2.Chat.Contains(guestName1 + ":guest says " + guestChatWord) &&
                            g2.Chat.Contains(hostName + ":host says " + chatWord), 3000, all);
            g1.Session.UpdateSelf(1, true);
            g1.Session.SendEvent(Session.ToAll, Encoding.UTF8.GetBytes(chatWord));
            // A truncated chat message: the host logs it as malformed, naming the sender's connection.
            g1.Session.Transport.Send(1, Channels.Control, Delivery.Reliable, new byte[] { 5 }, 0, 1);
            PumpFor(150, all);

            g2.Session.Leave("bye");
            PumpUntil(() => CountMembers(host.Session) == 2, 4000, host.Poll, g1.Poll);
            host.Session.Leave("host quit");
            PumpUntil(() => g1.ClosedReason != null, 4000, g1.Poll);

            // Steam paths that run without Steam: a lobby join while Steam is off, and how a Steam peer is described.
            MirageNet.Net.NetService.JoinSteam(steamLobby);
            var steam = new SteamTransport();
            int peer = -1;
            if (!System.IO.File.Exists(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "steam_api64.dll")))
            {
                // Without the Steam DLL the native accept call throws after the peer is recorded.
                try { peer = steam.AddPeer(steamId); }
                catch (DllNotFoundException) { peer = 1; }
                catch (EntryPointNotFoundException) { peer = 1; }
            }
            string described = steam.Describe(peer);
            MirageNet.Core.Log.Info("test: steam connection is " + described);
            Check(peer < 0 || described != "steam ?", "the Steam peer was not recorded");
            Check(!described.Contains(steamId.ToString()), "SteamTransport.Describe shows the SteamID: " + described);
        }
        finally
        {
            MirageNet.Core.Log.LineWritten -= capture;
            MirageNet.Core.Log.Verbose = verbose;
        }

        string[] secrets =
        {
            hostName, guestName1, guestName2, intruderName, "Velvetcairn", chatWord, guestChatWord,
            steamId.ToString(), steamId.ToString("x"), steamLobby.ToString(), steamLobby.ToString("x"),
            password, wrongPassword,
        };
        string allText = string.Join("\n", lines.ToArray());
        Check(allText.Contains("joined") && allText.Contains("left") && allText.Contains("wrong session password") && allText.Contains("malformed"),
              "the log capture missed the session's lines (" + lines.Count + " captured)");
        // No key, proof, salt or public value either: nothing logged looks like 16 or more bytes of hex.
        var longHex = new System.Text.RegularExpressions.Regex("[0-9A-Fa-f]{32,}");
        foreach (string line in lines)
        {
            if (longHex.IsMatch(line)) throw new Exception("log line contains a long hex value: " + line);
            foreach (string secret in secrets)
            {
                if (line.IndexOf(secret, StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new Exception("log line contains \"" + secret + "\": " + line);
            }
        }
    }

    // ------------------------------------------------------------------ UDP security (docs/PROTOCOL-SECURITY.md)

    private static bool Contains(byte[] hay, int len, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= len; i++)
        {
            int k = 0;
            while (k < needle.Length && hay[i + k] == needle[k]) k++;
            if (k == needle.Length) return true;
        }
        return false;
    }

    private static void UdpEncryptedOnTheWire()
    {
        const string password = "Sk\u00e4ldgrimor 42", marker = "plainmarker-velkorn", name = "Zelbarqua";
        var sent = new List<byte[]>();
        UdpTransport.TestWireTap = (buf, len) => { var c = new byte[len]; Buffer.BlockCopy(buf, 0, c, 0, len); lock (sent) sent.Add(c); };
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 3, password);
        Peer g = MakeGuest(port, name, password);
        Action[] all = { host.Poll, g.Poll };
        PumpUntil(() => g.Session.State == SessionState.Joined && CountMembers(host.Session) == 2, 5000, all);
        g.Session.SendChat("chat " + marker);
        g.Session.BroadcastState(Encoding.UTF8.GetBytes("state " + marker));
        g.Session.SendEvent(Session.ToAll, Encoding.UTF8.GetBytes("event " + marker));
        PumpUntil(() => host.Chat.Contains(name + ":chat " + marker) && host.Events.Contains(g.Session.LocalSlot + ":event " + marker), 3000, all);
        Check(g.Session.SecurityText.Contains("password-verified") && host.Session.SecurityText.Contains("password-verified"),
              "security text: " + g.Session.SecurityText + " / " + host.Session.SecurityText);
        host.Session.Leave("done");
        PumpFor(100, g.Poll);
        byte[][] needles =
        {
            Encoding.UTF8.GetBytes(marker), Encoding.UTF8.GetBytes(name), Encoding.UTF8.GetBytes(password),
            Encoding.Unicode.GetBytes(password), Encoding.UTF8.GetBytes(MirageNet.Mod.BuildId),
        };
        int records = 0;
        lock (sent)
        {
            Check(sent.Count > 10, "only " + sent.Count + " datagrams seen");
            foreach (byte[] d in sent)
            {
                Check(d.Length >= 8 && d[0] == 'M' && d[1] == 'N' && d[2] == UdpTransport.ProtocolVersion, "a datagram without the v2 header");
                foreach (byte[] n in needles) Check(!Contains(d, d.Length, n), "plaintext on the wire: \"" + Encoding.UTF8.GetString(n) + "\" in type " + d[3]);
                if (d[3] >= 3 && d[3] <= 7) { records++; Check(d.Length >= 8 + UdpCrypto.RecordOverhead, "a record without packet number and tag"); }
            }
        }
        Check(records > 5, "only " + records + " records");
    }

    private static void UdpWrongPasswordAtOnce()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 3, "secret");
        var sw = Stopwatch.StartNew();
        Peer wrong = MakeGuest(port, "Guess", "nope");
        PumpUntil(() => wrong.ClosedReason != null, 5000, host.Poll, wrong.Poll);
        Check(sw.ElapsedMilliseconds < 2500, "the refusal took " + sw.ElapsedMilliseconds + " ms");
        Check(wrong.ClosedReason.Contains("wrong session password"), "reason was: " + wrong.ClosedReason);
        Check(HeartbeatEntries(host.Session) == 0, "the session saw the refused connection");
        Check(CountMembers(host.Session) == 1, "the guest got a slot");
        host.Session.Leave("done");
    }

    private static void UdpReplayAndTamper()
    {
        byte[] victim = Encoding.ASCII.GetBytes("victim-datagram");
        bool dropVictim = true, captureNext = false;
        byte[] captured = null;
        UdpTransport.TestDropFilter = (buf, len) =>
        {
            if (!dropVictim || !Contains(buf, len, victim)) return false;
            dropVictim = false;
            captureNext = true;
            return true;
        };
        UdpTransport.TestWireTap = (buf, len) =>
        {
            if (!captureNext) return;
            captureNext = false;
            captured = new byte[len];
            Buffer.BlockCopy(buf, 0, captured, 0, len);
        };
        int port = FreshPort();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var guest = new UdpTransport(0);
        try
        {
            int hostConn = -1, guestConn = -1, delivered = 0;
            host.Connected += c => hostConn = c;
            guest.Connected += c => guestConn = c;
            host.Received += (c, ch, data, off, len) => { if (Contains(Sub(data, off, len), len, victim)) delivered++; };
            guest.Connect(new IPEndPoint(IPAddress.Loopback, port));
            PumpUntil(() => hostConn >= 0 && guestConn >= 0, 5000, host.Poll, guest.Poll);
            guest.Send(guestConn, Channels.State, Delivery.Unreliable, victim, 0, victim.Length);
            PumpFor(50, host.Poll, guest.Poll);
            Check(captured != null && delivered == 0, "the victim datagram was not intercepted");
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var socket = (System.Net.Sockets.Socket)typeof(UdpTransport).GetField("_socket", flags).GetValue(guest);
            var to = new IPEndPoint(IPAddress.Loopback, port);
            int rejected0 = host.RejectedRecords;
            for (int i = 8; i < captured.Length; i += 7)
            {
                byte[] t = (byte[])captured.Clone();
                t[i] ^= 0x20;
                socket.SendTo(t, to);
            }
            PumpFor(100, host.Poll, guest.Poll);
            Check(delivered == 0, "a changed record was delivered");
            Check(host.RejectedRecords > rejected0, "the record layer did not count the changed records");
            socket.SendTo(captured, to);
            PumpUntil(() => delivered == 1, 2000, host.Poll, guest.Poll);
            int rejected1 = host.RejectedRecords;
            socket.SendTo(captured, to);
            socket.SendTo(captured, to);
            PumpFor(100, host.Poll, guest.Poll);
            Check(delivered == 1, "a replayed record was delivered again");
            Check(host.RejectedRecords == rejected1 + 2, "the replays were not dropped by the record layer (" + (host.RejectedRecords - rejected1) + ")");
            byte[] after = Encoding.ASCII.GetBytes("still alive");
            int alive = 0;
            host.Received += (c, ch, data, off, len) => { if (len == after.Length) alive++; };
            guest.Send(guestConn, Channels.Control, Delivery.Reliable, after, 0, after.Length);
            PumpUntil(() => alive == 1, 2000, host.Poll, guest.Poll);
        }
        finally
        {
            host.Dispose();
            guest.Dispose();
        }
    }

    private static byte[] Sub(byte[] b, int off, int len)
    {
        var r = new byte[len];
        Buffer.BlockCopy(b, off, r, 0, len);
        return r;
    }

    private static void UdpOldBuildRefused()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 3, "");
        using (var old = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp))
        {
            old.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            old.Blocking = false;
            // An unencrypted build's CONNECT: header with version 1, type 1, connection id 0, then its nonce.
            var w = new WireWriter(16);
            w.U8((byte)'M').U8((byte)'N').U8(1).U8(1).U32(0).U32(0x1234abcd);
            old.SendTo(w.Buffer, 0, w.Length, System.Net.Sockets.SocketFlags.None, new IPEndPoint(IPAddress.Loopback, port));
            var buf = new byte[2048];
            int n = 0;
            PumpUntil(() =>
            {
                if (old.Available <= 0) return false;
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                n = old.ReceiveFrom(buf, ref from);
                return true;
            }, 3000, host.Poll);
            var r = new WireReader(buf, 0, n);
            Check(r.U8() == 'M' && r.U8() == 'N' && r.U8() == 1 && r.U8() == 9, "not a version-1 REFUSE");
            r.U32();
            Check(r.U32() == 0x1234abcd, "the refusal does not answer the old build's nonce");
            string reason = r.Str();
            Check(reason.Contains("different MirageNet build"), "reason was: " + reason);
            Check(CountMembers(host.Session) == 1 && HeartbeatEntries(host.Session) == 0, "the old build got further");
        }
        host.Session.Leave("done");
    }

    private static void UdpNoPasswordNotVerified()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 3, "");
        Peer g = MakeGuest(port, "Open", "");
        PumpUntil(() => g.Session.State == SessionState.Joined && CountMembers(host.Session) == 2, 5000, host.Poll, g.Poll);
        Check(g.Session.SecurityText.Contains("not verified"), "guest: " + g.Session.SecurityText);
        Check(host.Session.SecurityText.Contains("not verified"), "host: " + host.Session.SecurityText);
        string line = NetService.FormatStatus(true, false, "UDP", "Test Arena", 2, 3, g.Session.SecurityText);
        Check(line.Contains("not verified") && line.Contains("Connected"), "status line: " + line);
        string pwLine = NetService.FormatStatus(true, true, "UDP", "Test Arena", 2, 3, "encrypted, password-verified");
        Check(pwLine.Contains("password-verified") && !pwLine.Contains("not verified"), "status line: " + pwLine);
        host.Session.Leave("done");
        PumpFor(100, g.Poll);
    }

    private static void UdpPasswordModeMismatch()
    {
        int port = FreshPort();
        Peer open = MakeHost(port, "Host", 3, "");
        Peer withPw = MakeGuest(port, "Careful", "secret");
        PumpUntil(() => withPw.ClosedReason != null, 5000, open.Poll, withPw.Poll);
        Check(withPw.ClosedReason.Contains("no password"), "reason was: " + withPw.ClosedReason);
        Check(CountMembers(open.Session) == 1, "joined a host without a password");
        open.Session.Leave("done");

        int port2 = FreshPort();
        Peer locked = MakeHost(port2, "Host", 3, "secret");
        Peer none = MakeGuest(port2, "Forgot", "");
        PumpUntil(() => none.ClosedReason != null, 5000, locked.Poll, none.Poll);
        Check(none.ClosedReason.Contains("needs a password"), "reason was: " + none.ClosedReason);
        locked.Session.Leave("done");
    }

    private static void UdpShortHelloIgnored()
    {
        int port = FreshPort();
        Peer host = MakeHost(port, "Host", 3, "secret");
        using (var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp))
        {
            s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            var w = new WireWriter(64);
            w.U8((byte)'M').U8((byte)'N').U8(UdpTransport.ProtocolVersion).U8(1).U32(0).U32(77).Raw(new byte[UdpCrypto.RandLen], 0, UdpCrypto.RandLen);
            s.SendTo(w.Buffer, 0, w.Length, System.Net.Sockets.SocketFlags.None, new IPEndPoint(IPAddress.Loopback, port));
            PumpFor(300, host.Poll);
            Check(s.Available == 0, "a short first datagram got an answer");
            // The same with the padding gets a challenge.
            var p = new WireWriter(UdpTransport.MinHelloLength);
            p.U8((byte)'M').U8((byte)'N').U8(UdpTransport.ProtocolVersion).U8(1).U32(0).U32(78).Raw(new byte[UdpTransport.MinHelloLength - 12], 0, UdpTransport.MinHelloLength - 12);
            s.SendTo(p.Buffer, 0, p.Length, System.Net.Sockets.SocketFlags.None, new IPEndPoint(IPAddress.Loopback, port));
            PumpUntil(() => s.Available > 0, 3000, host.Poll);
            var buf = new byte[2048];
            int n = s.Receive(buf);
            Check(n <= UdpTransport.MinHelloLength, "the challenge (" + n + " bytes) is larger than the first datagram");
        }
        host.Session.Leave("done");
    }

    private static void Discovery()
    {
        int port = FreshPort();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var scanner = new UdpTransport(0);
        string answer = null;
        host.UnconnectedReceived += (from, data, off, len) =>
        {
            byte[] reply = Encoding.UTF8.GetBytes("R:" + Encoding.UTF8.GetString(data, off, len));
            host.SendUnconnected(from, reply, 0, reply.Length);
        };
        scanner.UnconnectedReceived += (from, data, off, len) => answer = Encoding.UTF8.GetString(data, off, len);
        byte[] q = Encoding.UTF8.GetBytes("Q42");
        scanner.SendUnconnected(new IPEndPoint(IPAddress.Loopback, port), q, 0, q.Length);
        PumpUntil(() => answer != null, 3000, host.Poll, scanner.Poll);
        Check(answer == "R:Q42", "unexpected discovery answer " + answer);
        host.Dispose();
        scanner.Dispose();
    }

    private static void JoinCheckReasons()
    {
        const string mine = "0.1.0+aaaaaaaaaaaa";
        Check(SessionCompat.WhyNotJoinable(3, 0x1234, mine, 3, 0x1234, mine) == "", "the same session was not joinable");
        string r = SessionCompat.WhyNotJoinable(3, 0x1234, mine, 3, 0x1234, "0.1.0+bbbbbbbbbbbb");
        Check(r == "different MirageNet build (host 0.1.0+bbbbbbbbbbbb)", "other build: '" + r + "'");
        r = SessionCompat.WhyNotJoinable(3, 0x1234, mine, 3, 0x1234, "0.2.0+unstamped");
        Check(r == "different MirageNet build (host 0.2.0+unstamped)", "unstamped local build: '" + r + "'");
        // A received build id is shown only in the format builds have; anything else is never shown raw.
        foreach (string bad in new[] { "visit evil.example now", "0.1.0+BBBBBBBBBBBB", "0.1.0+bbbbbbbbbbbbb", "0.1.0+bbbbbbbbbbbb ", "0.1.0+bbbbbbbbbbbb\n", "+bbbbbbbbbbbb" })
        {
            r = SessionCompat.WhyNotJoinable(3, 0x1234, mine, 3, 0x1234, bad);
            Check(r == "different MirageNet build (host build unknown)", "malformed build id '" + bad + "' gave: '" + r + "'");
        }
        r = SessionCompat.WhyNotJoinable(3, 0x1234, mine, 3, 0x1234, "");
        Check(r.StartsWith("different MirageNet build"), "missing build id (older host): '" + r + "'");
        r = SessionCompat.WhyNotJoinable(3, 0x1234, mine, 3, 0x9999, mine);
        Check(r == "different game version", "other game: '" + r + "'");
        r = SessionCompat.WhyNotJoinable(3, 0x1234, mine, 2, 0x1234, mine);
        Check(r.StartsWith("older MirageNet protocol"), "older host: '" + r + "'");
        r = SessionCompat.WhyNotJoinable(3, 0x1234, mine, 4, 0x9999, "x");
        Check(r.StartsWith("newer MirageNet protocol"), "newer host (protocol is checked first): '" + r + "'");
    }

    private static void DiscoveryShowsBuild()
    {
        int port = FreshPort();
        var host = new UdpTransport(port) { AcceptIncoming = true };
        var scanner = new UdpTransport(0);
        string hostBuild = Mod.BuildId;
        bool oldHost = false;
        host.UnconnectedReceived += (from, data, off, len) =>
        {
            uint n;
            if (!LanDiscovery.TryReadQuery(data, off, len, out n)) return;
            byte[] reply;
            if (oldHost)
            {
                // What hosts before the build id field sent.
                var w = new WireWriter(128);
                w.U8((byte)'R').U32(n).U16(Session.ProtocolVersion).U32(GameBuild.Fingerprint)
                 .Str("Arena", 64).Str("Aqua", 32).U8(1).U8(3).Str("Lobby", 32).U16((ushort)port);
                reply = w.ToArray();
            }
            else reply = LanDiscovery.Reply(n, "Arena", "Aqua", 1, 3, "Lobby", port, hostBuild);
            host.SendUnconnected(from, reply, 0, reply.Length);
        };
        LanHostInfo found = null;
        scanner.UnconnectedReceived += (from, data, off, len) => found = LanDiscovery.ReadReply(from, data, off, len, 42);
        Func<LanHostInfo> scan = () =>
        {
            found = null;
            byte[] q = LanDiscovery.Query(42);
            scanner.SendUnconnected(new IPEndPoint(IPAddress.Loopback, port), q, 0, q.Length);
            PumpUntil(() => found != null, 3000, host.Poll, scanner.Poll);
            return found;
        };

        LanHostInfo same = scan();
        Check(same.Name == "Arena" && same.EndPoint.Port == port, "reply fields lost: " + same);
        Check(same.Compatible && same.Reason == "", "a same-build host is not joinable: " + same.Reason);

        hostBuild = "0.0.9+0123456789ab";
        LanHostInfo other = scan();
        Check(!other.Compatible && other.Reason == "different MirageNet build (host 0.0.9+0123456789ab)",
            "a different-build host was not greyed with the reason: '" + other.Reason + "'");

        hostBuild = "0.0.9+" + new string('f', 100); // over-long: cut at 64 bytes on the wire, still not a build id
        LanHostInfo junk = scan();
        Check(!junk.Compatible && junk.Reason == "different MirageNet build (host build unknown)",
            "an over-long build id was shown: '" + junk.Reason + "'");

        oldHost = true;
        LanHostInfo old = scan();
        Check(!old.Compatible && old.Reason.StartsWith("different MirageNet build"),
            "an older host's reply (no build id) was not greyed: '" + old.Reason + "'");
        host.Dispose();
        scanner.Dispose();
    }
}
