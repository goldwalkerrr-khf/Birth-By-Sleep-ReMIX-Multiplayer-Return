using System;
using System.IO;
using MirageNet.Game;

/// <summary>The test instance's sandbox: its copy of the player's saves.</summary>
internal static class SandboxTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void InterruptedSeedIsCopiedAgain()
    {
        string root = Path.Combine(Path.GetTempPath(), "miragenet-sandboxtest-" + Guid.NewGuid().ToString("N"));
        string source = Path.Combine(root, "source");
        string target = Path.Combine(Path.Combine(root, "sandbox"), "saves");
        try
        {
            Directory.CreateDirectory(Path.Combine(source, "sub"));
            File.WriteAllText(Path.Combine(source, "a.bin"), "a");
            File.WriteAllText(Path.Combine(source, "b.bin"), "b");
            File.WriteAllText(Path.Combine(Path.Combine(source, "sub"), "c.bin"), "c");
            Directory.CreateDirectory(Path.Combine(root, "sandbox"));

            // A file the copy can't read (held open by another program) stops the first seed part-way.
            bool stopped = false;
            using (new FileStream(Path.Combine(source, "b.bin"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                try { Sandbox.SeedSaves(source, target); }
                catch (IOException) { stopped = true; }
            }
            Check(stopped, "the first seed stops at the locked file");
            Check(!Directory.Exists(target), "an interrupted copy is not where the game looks for its saves");

            int copied = Sandbox.SeedSaves(source, target);
            Check(copied == 3, "the next start copies every file again: " + copied);
            Check(File.ReadAllText(Path.Combine(target, "a.bin")) == "a" && File.ReadAllText(Path.Combine(target, "b.bin")) == "b"
                && File.ReadAllText(Path.Combine(Path.Combine(target, "sub"), "c.bin")) == "c", "the sandbox holds a full copy");
            Check(Sandbox.SeedSaves(source, target) < 0, "a complete sandbox is used as it is");
            Check(Directory.GetDirectories(Path.Combine(root, "sandbox")).Length == 1, "nothing else is left beside the sandbox saves");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    public static void NewerSettingsAreTakenOver()
    {
        string root = Path.Combine(Path.GetTempPath(), "miragenet-sandboxtest-" + Guid.NewGuid().ToString("N"));
        string normal = Path.Combine(root, "normal", "Steam", "1"), copy = Path.Combine(root, "copy", "Steam", "1");
        DateTime then = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Action<string, string, int> write = (path, text, hours) => { File.WriteAllText(path, text); File.SetLastWriteTimeUtc(path, then.AddHours(hours)); };
        Func<string, string> has = name => File.ReadAllText(Path.Combine(copy, name));
        Func<int> take = () => Sandbox.TakeSettings(Path.Combine(root, "normal"), Path.Combine(root, "copy"));
        try
        {
            Directory.CreateDirectory(normal);
            Directory.CreateDirectory(copy);
            foreach (string name in new[] { "config1525.dat", "config_kh2.dat", "save.png" }) { write(Path.Combine(normal, name), "old", 0); write(Path.Combine(copy, name), "old", 0); }
            Check(take() == 0, "nothing has changed");

            write(Path.Combine(normal, "config1525.dat"), "new", 2);
            write(Path.Combine(normal, "save.png"), "new", 2);
            Check(take() == 1 && has("config1525.dat") == "new", "the normal game's newer settings");
            Check(has("save.png") == "old" && has("config_kh2.dat") == "old", "and nothing else");
            Check(take() == 0, "once");

            write(Path.Combine(copy, "config1525.dat"), "own", 3);
            Check(take() == 0 && has("config1525.dat") == "own", "a setting changed in the copy since then stays");
            write(Path.Combine(normal, "config1525.dat"), "longer", 4);
            Check(take() == 0 && has("config1525.dat") == "own", "a file of another size is another version's");
            File.Delete(Path.Combine(copy, "config_kh2.dat"));
            write(Path.Combine(normal, "config_kh2.dat"), "new", 4);
            Check(take() == 0 && !File.Exists(Path.Combine(copy, "config_kh2.dat")), "no file the copy does not have");
            Check(Sandbox.TakeSettings(Path.Combine(root, "nowhere"), copy) == 0 && Sandbox.TakeSettings(normal, Path.Combine(root, "nowhere")) == 0, "no such folder");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
