using System;
using System.IO;
using System.Reflection;
using MirageNet.Core;

/// <summary>The one third-party assembly (BouncyCastle.Cryptography): where it loads from and that it is the pinned file.</summary>
internal static class DependencyTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static string OwnFolder()
    {
        return Path.GetFullPath(Path.GetDirectoryName(typeof(Dependencies).Assembly.Location));
    }

    /// <summary>The build copies the pinned DLL next to MirageNet.dll, and the runtime check accepts it.</summary>
    public static void BouncyCastleIsPinnedAndNextToMirageNet()
    {
        string file = Path.Combine(OwnFolder(), Dependencies.BouncyCastleFile);
        Check(File.Exists(file), Dependencies.BouncyCastleFile + " is not next to MirageNet.dll");
        Check(Dependencies.Sha256OfFile(file) == Dependencies.BouncyCastleDllSha256, "the DLL next to MirageNet.dll is not the pinned file");
        string problem = Dependencies.CheckBouncyCastle();
        Check(problem == null, "the runtime check refused it: " + problem);
        Assembly a = Assembly.Load(Dependencies.BouncyCastleAssembly);
        Check(string.Equals(Path.GetFullPath(Path.GetDirectoryName(a.Location)), OwnFolder(), StringComparison.OrdinalIgnoreCase),
              "BouncyCastle loaded from " + a.Location + ", not from MirageNet.dll's folder");
    }

    /// <summary>The fallback resolver answers BouncyCastle's exact name only, and only from MirageNet.dll's folder.</summary>
    public static void ResolverAnswersOnlyTheExactName()
    {
        Assembly a = Dependencies.Resolve(Dependencies.BouncyCastleAssembly);
        Check(a != null, "the exact name was not resolved");
        Check(string.Equals(Path.GetFullPath(Path.GetDirectoryName(a.Location)), OwnFolder(), StringComparison.OrdinalIgnoreCase),
              "resolved from " + a.Location);
        string[] refused =
        {
            "BouncyCastle.Cryptography, Version=2.0.0.0, Culture=neutral, PublicKeyToken=0000000000000000",
            "BouncyCastle.Cryptography, Version=1.9.0.0, Culture=neutral, PublicKeyToken=072edcf4a5328938",
            "BouncyCastle.Cryptography",
            "Other.Library, Version=2.0.0.0, Culture=neutral, PublicKeyToken=072edcf4a5328938",
            "..\\BouncyCastle.Cryptography, Version=2.0.0.0, Culture=neutral, PublicKeyToken=072edcf4a5328938",
            "",
            "not an assembly name ,,, ===",
        };
        foreach (string name in refused)
            Check(Dependencies.Resolve(name) == null, "resolved a name it should refuse: '" + name + "'");
    }

    /// <summary>A file with the right name but other bytes is refused by the runtime hash check.</summary>
    public static void HashCheckRefusesOtherBytes()
    {
        string dir = Path.Combine(Path.GetTempPath(), "miragenet-deptest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string fake = Path.Combine(dir, Dependencies.BouncyCastleFile);
        try
        {
            File.WriteAllBytes(fake, new byte[] { 0x4D, 0x5A, 0, 0 });
            string problem = Dependencies.CheckFile(fake);
            Check(problem != null && problem.IndexOf("SHA-256", StringComparison.Ordinal) >= 0, "a wrong file was accepted: " + problem);
            Check(Dependencies.CheckFile(Path.Combine(dir, "missing.dll")) != null, "a missing file was accepted");
        }
        finally
        {
            File.Delete(fake);
            Directory.Delete(dir);
        }
    }
}
