using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;

namespace MirageNet.Core
{
    /// <summary>
    /// MirageNet's one third-party assembly, BouncyCastle.Cryptography (MIT), used for the LAN and direct-IP
    /// encryption. It is never committed: scripts\build.ps1 fetches the NuGet package below, checks both SHA-256
    /// values, and copies the DLL next to MirageNet.dll; the installers and the release ZIP carry it from there.
    /// These constants are the only place the pins live (build.ps1 reads them from this file), and because this file is
    /// part of the sources, the pins are part of the build id: two builds with different BouncyCastle files never
    /// connect to each other.
    /// </summary>
    public static class Dependencies
    {
        public const string BouncyCastlePackageVersion = "2.7.0";
        /// <summary>SHA-256 of bouncycastle.cryptography.2.7.0.nupkg as nuget.org serves it.</summary>
        public const string BouncyCastlePackageSha256 = "f091ffccab4d03993e660bace277659a79dee0972f54d7f1f4bd46d680966241";
        /// <summary>SHA-256 of lib/net461/BouncyCastle.Cryptography.dll inside that package.</summary>
        public const string BouncyCastleDllSha256 = "4f96977e9c67334742c683410b3a361258219f0d3084a5e0bc10fba96cf23a0d";
        public const string BouncyCastleFile = "BouncyCastle.Cryptography.dll";
        public const string BouncyCastleAssembly = "BouncyCastle.Cryptography, Version=2.0.0.0, Culture=neutral, PublicKeyToken=072edcf4a5328938";

        private static readonly byte[] BouncyCastleToken = { 0x07, 0x2e, 0xdc, 0xf4, 0xa5, 0x32, 0x89, 0x38 };
        private static int _resolverInstalled;
        private static string _checked;   // cached result of CheckBouncyCastle; "" = fine

        /// <summary>
        /// Lets the runtime find BouncyCastle next to MirageNet.dll even when that folder is not the application base
        /// (the game folder normally is, so this is only a fallback). Safe to call more than once.
        /// </summary>
        public static void InstallResolver()
        {
            if (Interlocked.Exchange(ref _resolverInstalled, 1) != 0) return;
            AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
        }

        private static Assembly OnResolve(object sender, ResolveEventArgs e)
        {
            try { return Resolve(e.Name); }
            catch { return null; }
        }

        /// <summary>
        /// The resolver's decision: BouncyCastle's exact name (version and public key token) is loaded from
        /// MirageNet.dll's own folder, if the file there has that same identity; any other name gets null.
        /// </summary>
        public static Assembly Resolve(string requested)
        {
            AssemblyName want;
            try { want = new AssemblyName(requested); }
            catch { return null; }
            if (!IsBouncyCastle(want)) return null;
            string path = Path.Combine(OwnFolder(), BouncyCastleFile);
            if (!File.Exists(path)) return null;
            AssemblyName have;
            try { have = AssemblyName.GetAssemblyName(path); }
            catch { return null; }
            if (!IsBouncyCastle(have)) return null;
            return Assembly.LoadFrom(path);
        }

        private static bool IsBouncyCastle(AssemblyName n)
        {
            AssemblyName pinned = new AssemblyName(BouncyCastleAssembly);
            if (!string.Equals(n.Name, pinned.Name, StringComparison.Ordinal)) return false;
            if (n.Version == null || !n.Version.Equals(pinned.Version)) return false;
            byte[] token = n.GetPublicKeyToken();
            if (token == null || token.Length != BouncyCastleToken.Length) return false;
            for (int i = 0; i < token.Length; i++) if (token[i] != BouncyCastleToken[i]) return false;
            return true;
        }

        /// <summary>The folder MirageNet.dll was loaded from.</summary>
        public static string OwnFolder()
        {
            return Path.GetDirectoryName(typeof(Dependencies).Assembly.Location);
        }

        /// <summary>
        /// Null when BouncyCastle loads and its file is the pinned one; otherwise a sentence for the log and the UI.
        /// LAN and direct-IP play need it; Steam play does not.
        /// </summary>
        public static string CheckBouncyCastle()
        {
            string done = _checked;
            if (done != null) return done.Length == 0 ? null : done;
            string problem;
            try
            {
                Assembly a = Assembly.Load(BouncyCastleAssembly);
                problem = CheckFile(a.Location);
            }
            catch (Exception ex)
            {
                problem = BouncyCastleFile + " could not be loaded (" + ex.GetType().Name + "). It must be next to MirageNet.dll; " +
                          "reinstall MirageNet.";
            }
            _checked = problem ?? "";
            return problem;
        }

        /// <summary>Null when the file exists and has the pinned SHA-256; otherwise why not.</summary>
        public static string CheckFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return BouncyCastleFile + " is missing. It must be next to MirageNet.dll; reinstall MirageNet.";
            string have = Sha256OfFile(path);
            if (have != BouncyCastleDllSha256)
                return BouncyCastleFile + " is not the file this MirageNet build was made with (SHA-256 " + have + ", expected " +
                       BouncyCastleDllSha256 + "); reinstall MirageNet.";
            return null;
        }

        /// <summary>Lower-case hex SHA-256 of a file.</summary>
        public static string Sha256OfFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(path))
            {
                byte[] h = sha.ComputeHash(f);
                var sb = new System.Text.StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
