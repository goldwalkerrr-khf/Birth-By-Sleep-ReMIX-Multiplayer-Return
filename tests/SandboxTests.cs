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
}
