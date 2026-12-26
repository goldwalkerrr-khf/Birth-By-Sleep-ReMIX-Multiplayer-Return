using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using MirageNet.Core;
using MirageNet.Game;
using MirageNet.Net;
using MirageNet.UI;

namespace MirageNet
{
    /// <summary>
    /// Entry point. The game executable is a mixed native/.NET program, so the CLR starts before the game and
    /// honours "KINGDOM HEARTS Birth by Sleep FINAL MIX.exe.config", which names this class as the
    /// AppDomainManager. That loads MirageNet before the game's own code runs, without patching any game file.
    /// </summary>
    public sealed class Loader : AppDomainManager
    {
        private static int _started;

        public override void InitializeNewDomain(AppDomainSetup appDomainInfo)
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;
            try
            {
                Dependencies.InstallResolver();
                Mod.Start();
            }
            catch (Exception ex)
            {
                try { Log.Error("MirageNet failed to start; the game will run without it", ex); } catch { }
            }
        }
    }

    public static class Mod
    {
        public const string Version = "0.1.0";

        /// <summary>Version plus the source hash build.ps1 stamps into the DLL; peers must match exactly.</summary>
        public static readonly string BuildId = Version + "+" + SourceHash();

        private static string SourceHash()
        {
            object[] a = typeof(Mod).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false);
            return a.Length > 0 ? ((System.Reflection.AssemblyInformationalVersionAttribute)a[0]).InformationalVersion : "unstamped";
        }

        public const string GameExeName = "KINGDOM HEARTS Birth by Sleep FINAL MIX.exe";

        public static bool InGame { get; private set; }
        public static string Folder { get; private set; }
        public static Settings Settings { get; private set; }

        /// <summary>
        /// The layout of MirageNet.ini, stamped into it as settings_version. Raise it when a default changes and add
        /// a row to DefaultChanges, so installs still on the old default move to the new one.
        /// </summary>
        public const string SettingsVersion = "5";

        /// <summary>Defaults changed by a settings version; only values the player never changed are moved.</summary>
        public static readonly DefaultChange[] DefaultChanges =
        {
            // Research mode writes memory dumps; it is for development runs only.
            new DefaultChange("2", "Research.Enabled", "true", "false"),
            // Everything the Mirage Link window offers is in the game now; the window opens with Ctrl+F12.
            new DefaultChange("4", "UI.ShowWindow", "true", "false"),
            // Races and versus with the game's preset decks take six players; the places nobody takes cost nothing.
            new DefaultChange("5", "Network.MaxPlayers", "3", "6"),
        };

        public const string DefaultSettings =
@"; MirageNet settings (Birth by Sleep online multiplayer). Edits here take effect at the next game start.
; The Mirage Link window saves your name and character here as you change them; your comments are kept.

[General]
; false = MirageNet stays off: no hooks, no networking, no window. Holding Shift while the game starts
; does the same for one run (safe mode).
Enabled=true
; Name shown to other players. Empty = your Steam name.
PlayerName=
; Terra, Ventus or Aqua (used for the player list until the game reports your character).
Character=Ventus
; Show other players' names, chat lines and lobby names as *** when they contain rude words or links.
; Your own text is never changed on your screen. false = show everything as sent.
FilterText=true

[Network]
; UDP port for LAN / direct-IP hosting (forward it on your router to host over the internet without Steam).
LanPort=47821
; Maximum players when hosting (2-6). Arena matches and Command Board take 3, Rumble Racing and Versus up to 6.
MaxPlayers=6
; Optional password for LAN / direct-IP sessions.
Password=
; How many times a second your player goes out to the others, 15 to 60. 60 is once per frame, as on PSP; lower it
; only if someone's connection can't keep up.
SendRate=60
; Use Steam lobbies and Steam networking for online play.
Steam=true
; Receive Steam invites while the game is running.
SteamCallbacks=true

[Arena]
; While you are connected to other players, the Mirage Arena lobby goes online by itself when you enter it,
; so they see you there and can join your matches. false = only when ticked in Mirage Link.
AutoOnline=true
; Load another character's model in the lobby when a player using that character is there, so Ventus, Aqua and
; Terra can meet in the lobby (the arena loads every player's character by itself). false = such players stay hidden.
LoadOtherCharacters=true
; In matches, a player's Command Style change leaves the files of the others' styles loaded, so their effects and
; moves stay. false = every change unloads them, as the PC game does.
KeepStyleResources=true
; How long (milliseconds) a Command Style change waits for the other players to confirm it before going on.
StyleWaitMs=1500
; Show the effects of the others' finishers, D-Links and Shotlocks that the game itself only shows to whoever does
; them, such as the discs of Rhythm Mixer's finisher. false = as on PSP.
ShowMoveEffects=true

[UI]
; Open the Mirage Link window with the game. You don't need it: the same is in the game itself, at the Mirage Arena's
; terminal. Ctrl+F12 shows or hides the window at any time.
ShowWindow=false
; Mirage Link inside the game, in one of the game's own windows: press F9 or hold Select (Back) to open it.
InGameLink=true

[Research]
; Development only: records which multiplayer code paths run, with logs and memory dumps of game objects in
; MirageNet\research. Leave it off unless you are helping with reverse engineering.
Enabled=false

[Debug]
VerboseLog=false
";

        public static void Start()
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            if (!string.Equals(Path.GetFileName(exe), GameExeName, StringComparison.OrdinalIgnoreCase)) return;
            InGame = true;
            Folder = Path.Combine(Path.GetDirectoryName(exe), "MirageNet");
            Directory.CreateDirectory(Folder);
            Sandbox.Detect();
            Log.Init(Path.Combine(Folder, "logs"), Sandbox.IsTestInstance ? "MirageNet.instance" + Sandbox.Instance : "MirageNet");

            // Safe mode and the kill switch come before anything is hooked. With Shift held, not even the settings
            // file is touched, so a broken settings file can't stop the game either.
            bool shiftHeld = Native.ShiftHeld();
            if (!shiftHeld) Settings = Settings.Load(Path.Combine(Folder, "MirageNet.ini"), DefaultSettings, SettingsVersion, DefaultChanges);
            string off = SafeModeReason(Settings == null || Settings.GetBool("General.Enabled", true), shiftHeld);
            if (off != null)
            {
                Log.Info("MirageNet " + BuildId + ": " + off + "; nothing else runs (no hooks, network or window)");
                return;
            }

            Log.Info("MirageNet " + BuildId + " loading into " + Path.GetFileName(exe) + " (CLR " + Environment.Version + ", " +
                     (Environment.Is64BitProcess ? "x64" : "x86") + ")" +
                     (Sandbox.IsTestInstance ? " as TEST INSTANCE " + Sandbox.Instance : ""));

            ApplySettings();

            // LAN and direct-IP play need BouncyCastle (the encryption); Steam play does not.
            string depProblem = Dependencies.CheckBouncyCastle();
            if (depProblem == null) Log.Info("BouncyCastle.Cryptography " + Dependencies.BouncyCastlePackageVersion + " OK (pinned SHA-256)");
            else Log.Warn("BouncyCastle check failed, so LAN and direct-IP play are off (Steam play still works): " + depProblem);

            if (Sandbox.IsTestInstance)
            {
                // A test copy must never run against the real save folder. If redirection fails, stop the game here.
                try
                {
                    Sandbox.Install(Folder);
                }
                catch (Exception ex)
                {
                    Log.Error("Test instance sandbox failed; exiting to protect your saves", ex);
                    System.Windows.Forms.MessageBox.Show(
                        "MirageNet could not redirect this test copy's save folder, so it was closed to protect your saves.\n\n" + ex.Message,
                        "MirageNet test instance", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
                    Environment.Exit(1);
                }
                NetService.SteamEnabled = false; // both copies share one Steam account; test over LAN instead
                NetService.Local.Name = NetService.Local.Name + " (" + Sandbox.Instance + ")";
            }

            GameBuild.Check();
            if (GameBuild.IsSupported)
            {
                GameState.Init();
                FrameHook.Install();
                FrameHook.Frame += snapshot => NetService.LatestGame = snapshot;
                FrameHook.Frame += snapshot => { if (snapshot.HasLocalPlayer) NetService.PlaysAs((byte)snapshot.LocalPlayer.Character); };
                FrameHook.Frame += snapshot => BackgroundSpeed.Keep(NetService.View.InSession);
                try
                {
                    // Before research mode, so the lobby tracker owns the CMirageArena update slot.
                    LobbyNet.Install();
                    FrameHook.Frame += LobbyNet.Tick;
                }
                catch (Exception ex)
                {
                    CodePatch.RemoveAll();
                    Log.Error("Lobby networking unavailable (continuing without it)", ex);
                }
                if (Settings.GetBool("Research.Enabled", false))
                {
                    string researchRoot = Sandbox.IsTestInstance ? Path.Combine(Folder, "instance" + Sandbox.Instance) : Folder;
                    try { Research.Install(researchRoot); }
                    catch (Exception ex) { Log.Error("Research instrumentation failed (continuing without it)", ex); }
                }
            }
            else
            {
                Log.Warn("Game hooks disabled. Networking and chat still work, but no game state is shared.");
            }

            NetService.Start();
            LinkWindow.Launch(Settings.GetBool("UI.ShowWindow", false));

            AppDomain.CurrentDomain.ProcessExit += (s, e) => Shutdown();
            Log.Info("MirageNet started");
        }

        /// <summary>
        /// Why MirageNet should stay off this run, or null to start normally. Shift held at game start is a one-run
        /// safe mode; [General] Enabled=false turns it off until changed back.
        /// </summary>
        public static string SafeModeReason(bool enabled, bool shiftHeld)
        {
            if (shiftHeld) return "safe mode (Shift held)";
            if (!enabled) return "turned off ([General] Enabled=false in MirageNet.ini)";
            return null;
        }

        private static void ApplySettings()
        {
            Log.Verbose = Settings.GetBool("Debug.VerboseLog", false);
            string name = Settings.GetString("General.PlayerName", "");
            NetService.Local.Name = name.Length > 0 ? name : "Player"; // replaced by the Steam name once Steam is ready
            NetService.Local.Character = ParseCharacter(Settings.GetString("General.Character", "Ventus"));
            NetService.Local.Password = Settings.GetString("Network.Password", "");
            NetService.Local.FilterText = Settings.GetBool("General.FilterText", true);
            NetService.LanPort = Math.Max(1, Math.Min(65535, Settings.GetInt("Network.LanPort", UdpTransport.DefaultPort)));
            NetService.MaxPlayers = Math.Max(2, Math.Min(Session.MaxSlots, Settings.GetInt("Network.MaxPlayers", 6)));
            NetService.SlotRateHz = Math.Max(NetService.MinSlotRateHz, Math.Min(NetService.MaxSlotRateHz, Settings.GetInt("Network.SendRate", NetService.MaxSlotRateHz)));
            NetService.SteamEnabled = Settings.GetBool("Network.Steam", true);
            NetService.SteamCallbacksEnabled = Settings.GetBool("Network.SteamCallbacks", true);
            LobbyNet.AutoOnline = Settings.GetBool("Arena.AutoOnline", true);
            CharacterModels.LoadOthers = Settings.GetBool("Arena.LoadOtherCharacters", true);
            StyleSync.KeepResources = Settings.GetBool("Arena.KeepStyleResources", true);
            StyleSync.WaitLimitMs = Math.Max(250, Math.Min(10000, Settings.GetInt("Arena.StyleWaitMs", 1500)));
            EffectSync.ShowOthers = Settings.GetBool("Arena.ShowMoveEffects", true);
            InGameLink.Enabled = Settings.GetBool("UI.InGameLink", true);
        }

        /// <summary>
        /// Saves a change the player made in the Mirage Link window. The write happens later on a background thread,
        /// combined with any other changes made meanwhile. Test copies share the real MirageNet.ini, so they don't save.
        /// </summary>
        public static void SaveSetting(string key, string value)
        {
            if (Settings == null || Sandbox.IsTestInstance) return;
            Settings.Set(key, value);
            Settings.SaveSoon();
        }

        public static byte ParseCharacter(string s)
        {
            s = (s ?? "").Trim().ToLowerInvariant();
            if (s.StartsWith("t")) return (byte)Character.Terra;
            if (s.StartsWith("a")) return (byte)Character.Aqua;
            return (byte)Character.Ventus;
        }

        private static void Shutdown()
        {
            try
            {
                Log.Info("Game is exiting; shutting MirageNet down");
                if (Settings != null) Settings.Save(); // anything SaveSoon hasn't written yet
                NetService.Stop();
            }
            catch
            {
            }
        }
    }
}
