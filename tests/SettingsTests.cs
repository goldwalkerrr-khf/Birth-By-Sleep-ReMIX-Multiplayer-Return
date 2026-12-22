using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using MirageNet.Core;

/// <summary>MirageNet.ini: saving the player's changes, keeping their comments, and updating old files.</summary>
internal static class SettingsTests
{
    private const string Defaults =
        "; Test settings.\n" +
        "\n" +
        "[General]\n" +
        "; Name shown to other players.\n" +
        "PlayerName=\n" +
        "; Terra, Ventus or Aqua.\n" +
        "Character=Ventus\n" +
        "\n" +
        "[Network]\n" +
        "; UDP port.\n" +
        "LanPort=47821\n" +
        "; Maximum players.\n" +
        "MaxPlayers=3\n";

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    // Temp files are named settings-test-<name>.ini in the temp folder and removed by the test that made them.
    private static string TempFile(string name)
    {
        string path = Path.Combine(Path.GetTempPath(), "settings-test-" + name + ".ini");
        if (File.Exists(path)) File.Delete(path);
        return path;
    }

    private static void Remove(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
    }

    private static string Read(string path)
    {
        return File.ReadAllText(path, Encoding.UTF8);
    }

    public static void RoundTrip()
    {
        string path = TempFile("roundtrip");
        try
        {
            Settings s = Settings.Load(path, Defaults, "1", null);
            Check(File.Exists(path), "a missing file should be made from the defaults");
            s.Set("General.PlayerName", "Tester");
            s.Set("General.Character", "Aqua");
            s.Set("Network.LanPort", "50000");
            s.Set("Network.MaxPlayers", "6");
            s.Save();
            Settings again = Settings.Load(path, Defaults, "1", null);
            Check(again.GetString("General.PlayerName", "") == "Tester", "name not saved: " + again.GetString("General.PlayerName", ""));
            Check(again.GetString("General.Character", "") == "Aqua", "character not saved");
            Check(again.GetInt("Network.LanPort", 0) == 50000, "LAN port not saved");
            Check(again.GetInt("Network.MaxPlayers", 0) == 6, "max players not saved");
        }
        finally { Remove(path); }
    }

    public static void SaveKeepsComments()
    {
        string path = TempFile("comments");
        try
        {
            string player =
                "; my own note at the top\n" +
                "settings_version=1\n" +
                "\n" +
                "[General]\n" +
                "; Name shown to other players.\n" +
                "PlayerName=Old\n" +
                "; I prefer Terra\n" +
                "Character=Terra\n" +
                "Custom=kept\n" +
                "\n" +
                "[Network]\n" +
                "; UDP port.\n" +
                "LanPort=47821\n" +
                "; Maximum players.\n" +
                "MaxPlayers=3\n";
            File.WriteAllText(path, player, new UTF8Encoding(false));
            Settings s = Settings.Load(path, Defaults, "1", null);
            s.Set("General.PlayerName", "New");
            s.Set("General.Character", "Terra"); // unchanged value: no rewrite needed
            s.Save();
            string expected = player.Replace("PlayerName=Old", "PlayerName=New");
            string actual = Read(path);
            Check(actual == expected, "only the changed line should differ; got:\n" + actual);

            // A key that isn't in the file yet goes at the end of its section, not at the end of the file.
            s.Set("General.Extra", "1");
            s.Save();
            actual = Read(path);
            Check(actual.Contains("Custom=kept\nExtra=1\n\n[Network]"), "new key not placed in its section:\n" + actual);
        }
        finally { Remove(path); }
    }

    // Stands in for the thread-pool timers behind SaveSoon. Advance moves a shared clock, and every timer that comes
    // due runs its callback once, as a one-shot System.Threading.Timer does.
    private sealed class FakeClock
    {
        private readonly List<FakeTimer> _timers = new List<FakeTimer>();
        private int _now;

        public ISaveTimer Make(Action callback)
        {
            var timer = new FakeTimer(this, callback);
            _timers.Add(timer);
            return timer;
        }

        public bool AnyArmed
        {
            get
            {
                foreach (FakeTimer t in _timers) if (t.Due >= 0) return true;
                return false;
            }
        }

        public void Advance(int ms)
        {
            _now += ms;
            foreach (FakeTimer t in _timers.ToArray())
            {
                if (t.Due < 0 || t.Due > _now) continue;
                t.Due = -1;
                t.Callback();
            }
        }

        private sealed class FakeTimer : ISaveTimer
        {
            private readonly FakeClock _clock;
            public readonly Action Callback;
            public int Due = -1;

            public FakeTimer(FakeClock clock, Action callback)
            {
                _clock = clock;
                Callback = callback;
            }

            public void Change(int dueMs)
            {
                Due = _clock._now + dueMs;
            }
        }
    }

    public static void SaveSoonIsDebounced()
    {
        string path = TempFile("debounce");
        int oldDelay = Settings.SaveDelayMs;
        try
        {
            Settings s = Settings.Load(path, Defaults, "1", null);
            var clock = new FakeClock();
            s.TimerFactory = clock.Make;
            Settings.SaveDelayMs = 1000;
            string before = Read(path);
            s.Set("General.PlayerName", "A");
            s.SaveSoon();
            Check(clock.AnyArmed, "SaveSoon did not start its timer");
            clock.Advance(999);
            Check(s.SaveWrites == 0 && Read(path) == before, "SaveSoon wrote before its delay was up");
            s.Set("General.PlayerName", "B");
            s.SaveSoon();
            // The second call starts the delay again, so the time the first call set passes without a write.
            clock.Advance(999);
            Check(s.SaveWrites == 0 && Read(path) == before, "a second SaveSoon did not start the delay again");
            clock.Advance(1);
            Check(s.SaveWrites == 1, "the two changes were not saved in one write; writes: " + s.SaveWrites);
            string text = Read(path);
            Check(text.Contains("PlayerName=B") && !text.Contains("PlayerName=A"), "wrong value written:\n" + text);
            Check(!clock.AnyArmed, "a save is still pending after the write");
            clock.Advance(10000);
            Check(s.SaveWrites == 1, "the file was written again with nothing changed; writes: " + s.SaveWrites);
        }
        finally
        {
            Settings.SaveDelayMs = oldDelay;
            Remove(path);
        }
    }

    public static void SaveSoonWritesOnItsTimer()
    {
        string path = TempFile("timer");
        int oldDelay = Settings.SaveDelayMs;
        try
        {
            Settings s = Settings.Load(path, Defaults, "1", null);
            Settings.SaveDelayMs = 10;
            s.Set("General.PlayerName", "Timed");
            s.SaveSoon();
            // Waits on the write count, not on the file, so the test never has the file open while the save replaces it.
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (s.SaveWrites == 0 && DateTime.UtcNow < deadline) Thread.Sleep(10);
            Check(s.SaveWrites == 1, "the thread-pool timer did not write the file once; writes: " + s.SaveWrites);
            Check(Read(path).Contains("PlayerName=Timed"), "the timer's write is missing the change");
        }
        finally
        {
            Settings.SaveDelayMs = oldDelay;
            Remove(path);
        }
    }

    public static void FailedSaveIsTriedAgain()
    {
        string path = TempFile("failed");
        // A folder where Save puts its temporary file makes the write fail on every platform.
        string blocker = path + ".tmp";
        int oldDelay = Settings.SaveDelayMs;
        try
        {
            Settings s = Settings.Load(path, Defaults, "1", null);
            var clock = new FakeClock();
            s.TimerFactory = clock.Make;
            Settings.SaveDelayMs = 1000;
            string before = Read(path);

            Directory.CreateDirectory(blocker);
            s.Set("General.PlayerName", "Kept");
            s.Save();
            Check(s.SaveWrites == 0 && Read(path) == before, "the write should have failed");
            Check(clock.AnyArmed, "a failed write was not tried again");
            Directory.Delete(blocker);
            clock.Advance(1000);
            Check(s.SaveWrites == 1 && Read(path).Contains("PlayerName=Kept"), "the change was lost after a failed write");

            // A write that keeps failing is tried again MaxSaveRetries times, then left for the next save.
            Directory.CreateDirectory(blocker);
            s.Set("General.PlayerName", "Later");
            s.Save();
            for (int i = 1; i <= Settings.MaxSaveRetries; i++)
            {
                Check(clock.AnyArmed, "try " + i + " again was not scheduled");
                clock.Advance(1000);
            }
            Check(!clock.AnyArmed, "still trying again after " + Settings.MaxSaveRetries + " failures");
            Directory.Delete(blocker);
            s.Save(); // as at exit
            Check(s.SaveWrites == 2 && Read(path).Contains("PlayerName=Later"), "the save at exit lost the change");
        }
        finally
        {
            Settings.SaveDelayMs = oldDelay;
            if (Directory.Exists(blocker)) Directory.Delete(blocker);
            Remove(path);
        }
    }

    // After a run of failed writes has used up its retries, a later change gets its own: a change to another key,
    // and a change to a key whose earlier value is still waiting.
    public static void NewChangeAfterFailedRetriesIsTriedAgain()
    {
        string path = TempFile("failed-again");
        string blocker = path + ".tmp";
        int oldDelay = Settings.SaveDelayMs;
        try
        {
            Settings s = Settings.Load(path, Defaults, "1", null);
            var clock = new FakeClock();
            s.TimerFactory = clock.Make;
            Settings.SaveDelayMs = 1000;

            Directory.CreateDirectory(blocker);
            s.Set("General.PlayerName", "First");
            s.Save();
            for (int i = 0; i < Settings.MaxSaveRetries; i++) clock.Advance(1000);
            Check(!clock.AnyArmed, "the first change was still being tried again after its retries");

            string[] keys = { "General.Character", "General.Character" };
            string[] values = { "Aqua", "Terra" };
            for (int c = 0; c < keys.Length; c++)
            {
                s.Set(keys[c], values[c]);
                s.SaveSoon(); // as the Mirage Link window does after each change
                // The SaveSoon write, then MaxSaveRetries more.
                for (int i = 0; i <= Settings.MaxSaveRetries; i++)
                {
                    Check(clock.AnyArmed, "change " + (c + 1) + ": try " + (i + 1) + " was not scheduled");
                    clock.Advance(1000);
                }
                Check(!clock.AnyArmed, "change " + (c + 1) + ": still trying again after its retries");
            }
            Check(s.SaveWrites == 0, "a write went through while it was blocked");

            Directory.Delete(blocker);
            s.Save(); // as at exit
            string text = Read(path);
            Check(s.SaveWrites == 1 && text.Contains("PlayerName=First") && text.Contains("Character=Terra"),
                  "the save at exit lost a change:\n" + text);
        }
        finally
        {
            Settings.SaveDelayMs = oldDelay;
            if (Directory.Exists(blocker)) Directory.Delete(blocker);
            Remove(path);
        }
    }

    public static void NewKeysAreMerged()
    {
        string path = TempFile("merge");
        try
        {
            // An older file: no MaxPlayers and no [Debug] section, the player's own name and comment.
            string player =
                "[General]\n" +
                "; mine\n" +
                "PlayerName=Sora\n" +
                "Character=Aqua\n" +
                "\n" +
                "[Network]\n" +
                "; UDP port.\n" +
                "LanPort=50001\n";
            File.WriteAllText(path, player, new UTF8Encoding(false));
            string defaults = Defaults + "\n[Debug]\n; More log lines.\nVerboseLog=false\n";
            Settings s = Settings.Load(path, defaults, "1", null);
            string text = Read(path);
            Check(text.Contains("; mine\nPlayerName=Sora\nCharacter=Aqua\n"), "player's lines changed:\n" + text);
            Check(text.Contains("LanPort=50001\n; Maximum players.\nMaxPlayers=3\n"), "missing key not added with its comment after the section:\n" + text);
            Check(text.Contains("[Debug]\n; More log lines.\nVerboseLog=false\n"), "missing section not appended:\n" + text);
            Check(text.Contains("settings_version=1"), "settings_version not stamped:\n" + text);
            Check(s.GetString("General.PlayerName", "") == "Sora" && s.GetInt("Network.LanPort", 0) == 50001, "player's values lost");
            Check(s.GetInt("Network.MaxPlayers", 0) == 3, "new key's default not loaded");

            // A second load finds nothing to add and leaves the file alone.
            Settings.Load(path, defaults, "1", null);
            Check(Read(path) == text, "an up-to-date file was rewritten");
        }
        finally { Remove(path); }
    }

    public static void DefaultMigrationTouchesOnlyUntouchedValues()
    {
        string path = TempFile("migrate");
        var lines = new List<string>();
        Action<string> capture = line => { lock (lines) lines.Add(line); };
        Log.LineWritten += capture;
        try
        {
            var changes = new[]
            {
                new DefaultChange("2", "Network.MaxPlayers", "3", "4"),
                new DefaultChange("2", "Network.LanPort", "47821", "47822"),
                new DefaultChange("3", "General.Character", "Ventus", "Terra"),
            };
            // Written before settings_version existed: MaxPlayers is still the old default, LanPort was changed.
            string player =
                "[General]\n" +
                "PlayerName=Private Name\n" +
                "Character=Aqua\n" +
                "\n" +
                "[Network]\n" +
                "LanPort=50002\n" +
                "MaxPlayers=3\n";
            File.WriteAllText(path, player, new UTF8Encoding(false));
            Settings s = Settings.Load(path, Defaults, "3", changes);
            Check(s.GetInt("Network.MaxPlayers", 0) == 4, "untouched default not moved");
            Check(s.GetInt("Network.LanPort", 0) == 50002, "the player's own value was moved");
            Check(s.GetString("General.Character", "") == "Aqua", "the player's character was moved");
            string text = Read(path);
            Check(text.Contains("settings_version=3"), "version not stamped:\n" + text);
            bool logged = false;
            lock (lines)
            {
                foreach (string l in lines)
                {
                    if (l.Contains("Network.MaxPlayers") && l.Contains("3") && l.Contains("4")) logged = true;
                    Check(!l.Contains("Private Name") && !l.Contains("50002"), "a personal value reached the log: " + l);
                }
            }
            Check(logged, "the move was not logged");

            // A file already at version 2 only gets the version-3 change.
            player =
                "settings_version=2\n" +
                "[General]\n" +
                "Character=Ventus\n" +
                "[Network]\n" +
                "MaxPlayers=3\n";
            File.WriteAllText(path, player, new UTF8Encoding(false));
            s = Settings.Load(path, Defaults, "3", changes);
            Check(s.GetInt("Network.MaxPlayers", 0) == 3, "a change older than the file's version was applied");
            Check(s.GetString("General.Character", "") == "Terra", "the newer change was not applied");

            // A file from a newer release is neither migrated nor stamped down.
            player = "settings_version=9\n[Network]\nMaxPlayers=3\n";
            File.WriteAllText(path, player, new UTF8Encoding(false));
            s = Settings.Load(path, Defaults, "3", changes);
            Check(s.GetInt("Network.MaxPlayers", 0) == 3, "a newer file was migrated");
            Check(Read(path).Contains("settings_version=9"), "a newer file's version was stamped down");
        }
        finally
        {
            Log.LineWritten -= capture;
            Remove(path);
        }
    }

    public static void VersionCompare()
    {
        Check(Settings.VersionLess("0.2.2", "0.3.0") && !Settings.VersionLess("0.3.0", "0.2.2"), "0.2.2 < 0.3.0");
        Check(!Settings.VersionLess("0.3.0", "0.3.0"), "equal versions are not less");
        Check(Settings.VersionLess("0.9.9", "1.0.0"), "0.9.9 < 1.0.0");
        Check(Settings.VersionLess("0.9.0", "0.10.0") && !Settings.VersionLess("0.10.0", "0.9.0"), "numbers, not text");
        Check(Settings.VersionLess("0.3", "0.3.1") && !Settings.VersionLess("0.3", "0.3.0"), "a missing part counts as 0");
        Check(Settings.VersionLess("1", "2") && !Settings.VersionLess("2", "1"), "single numbers");
        Check(Settings.VersionLess("", "0.0.1") && !Settings.VersionLess("", ""), "empty is 0");
        Check(!Settings.VersionLess("garbage", "0.0.0"), "garbage is 0");
    }

    public static void SafeModeDecision()
    {
        Check(MirageNet.Mod.SafeModeReason(true, false) == null, "enabled without Shift should run");
        string shift = MirageNet.Mod.SafeModeReason(true, true);
        Check(shift != null && shift.Contains("safe mode (Shift held)"), "Shift held should stop MirageNet: " + shift);
        string off = MirageNet.Mod.SafeModeReason(false, false);
        Check(off != null && off.Contains("Enabled=false"), "Enabled=false should stop MirageNet: " + off);
        Check(MirageNet.Mod.SafeModeReason(false, true) != null, "disabled and Shift held should stop MirageNet");
    }

    public static void ResearchDefaultIsOff()
    {
        string path = TempFile("research");
        try
        {
            // A fresh install: research mode off, MirageNet enabled.
            Settings s = Settings.Load(path, MirageNet.Mod.DefaultSettings, MirageNet.Mod.SettingsVersion, MirageNet.Mod.DefaultChanges);
            Check(!s.GetBool("Research.Enabled", true), "research mode is on in a fresh install");
            Check(s.GetBool("General.Enabled", false), "General.Enabled missing from the defaults");
            Remove(path);

            // An install from before settings_version that never touched the key moves to off and gains Enabled.
            string old =
                "[General]\n" +
                "PlayerName=Someone\n" +
                "\n" +
                "[Research]\n" +
                "; Records which multiplayer code paths run.\n" +
                "Enabled=true\n";
            File.WriteAllText(path, old, new UTF8Encoding(false));
            s = Settings.Load(path, MirageNet.Mod.DefaultSettings, MirageNet.Mod.SettingsVersion, MirageNet.Mod.DefaultChanges);
            Check(!s.GetBool("Research.Enabled", true), "an untouched research setting was not moved to off");
            Check(s.GetBool("General.Enabled", false), "General.Enabled not added to an old file");
            Check(s.GetBool("General.FilterText", false), "General.FilterText not added to an old file");
            string merged = File.ReadAllText(path, Encoding.UTF8);
            Check(merged.Contains("PlayerName=Someone\n") && merged.Contains("\nEnabled=true\n") && merged.Contains("\nFilterText=true\n") &&
                  merged.IndexOf("FilterText=true", StringComparison.Ordinal) < merged.IndexOf("[Research]", StringComparison.Ordinal) &&
                  merged.IndexOf("\nEnabled=true", StringComparison.Ordinal) < merged.IndexOf("[Research]", StringComparison.Ordinal),
                  "new [General] keys not added to [General]:\n" + merged);
            Check(s.GetString("General.PlayerName", "") == "Someone", "the player's name changed");

            // Turned on again after the move: stays on.
            string text = File.ReadAllText(path, Encoding.UTF8);
            File.WriteAllText(path, text.Replace("[Research]\n; Records which multiplayer code paths run.\nEnabled=false",
                                                 "[Research]\n; Records which multiplayer code paths run.\nEnabled=true"), new UTF8Encoding(false));
            s = Settings.Load(path, MirageNet.Mod.DefaultSettings, MirageNet.Mod.SettingsVersion, MirageNet.Mod.DefaultChanges);
            Check(s.GetBool("Research.Enabled", false), "research mode turned on by the player was moved again");
        }
        finally { Remove(path); }
    }
}
