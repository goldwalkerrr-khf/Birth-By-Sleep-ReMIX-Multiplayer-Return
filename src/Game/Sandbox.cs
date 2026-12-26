using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// Test-instance support: lets a second copy of the game run on the same PC (for two-player testing) without
    /// touching the real save folder. Enabled only when the process is started with MIRAGENET_INSTANCE=2 (see
    /// launch-instance2.ps1); normal Steam launches are never affected.
    ///
    /// The game finds its save folder with SHGetFolderPathA(CSIDL_PERSONAL) + "\My Games\..." (sub_1404CA790).
    /// In a test instance that import is redirected to MirageNet\instanceN\Documents, which is seeded once with a copy
    /// of the player's current save so the copy can load straight into the Mirage Arena. Settings that the normal game saves
    /// later are taken over at the next start.
    /// </summary>
    public static unsafe class Sandbox
    {
        private const int CsidlPersonal = 0x05;
        private const string SaveFolderName = "KINGDOM HEARTS HD 1.5+2.5 ReMIX";

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int SHGetFolderPathAFn(IntPtr hwnd, int csidl, IntPtr token, uint flags, IntPtr path);

        private static IatHook _hook;
        private static SHGetFolderPathAFn _original;
        private static byte[] _documentsAnsi;
        private static int _redirects;

        /// <summary>1 = the normal game, 2+ = a sandboxed test copy.</summary>
        public static int Instance { get; private set; }
        public static bool IsTestInstance { get { return Instance > 1; } }
        public static string DocumentsRoot { get; private set; }

        public static void Detect()
        {
            int n;
            string v = Environment.GetEnvironmentVariable("MIRAGENET_INSTANCE");
            Instance = int.TryParse(v, out n) && n >= 2 && n <= 6 ? n : 1;
        }

        /// <summary>Redirects the save folder. Throws if that is not possible; callers must then stop the game.</summary>
        public static void Install(string modFolder)
        {
            if (!IsTestInstance) return;
            DocumentsRoot = Path.Combine(modFolder, "instance" + Instance, "Documents");
            Directory.CreateDirectory(DocumentsRoot);
            Seed();

            _documentsAnsi = Encoding.Default.GetBytes(DocumentsRoot + "\0");
            if (_documentsAnsi.Length > 260) throw new InvalidOperationException("sandbox path is longer than MAX_PATH");
            if (Encoding.Default.GetString(_documentsAnsi, 0, _documentsAnsi.Length - 1) != DocumentsRoot)
                throw new InvalidOperationException("sandbox path cannot be represented in the ANSI code page");

            _hook = new IatHook(Addresses.Iat_SHGetFolderPathA, (SHGetFolderPathAFn)OnGetFolderPath, "shell32.dll,windows.storage.dll");
            _original = _hook.OriginalAs<SHGetFolderPathAFn>();
            _hook.Install();
            Log.Info("Test instance " + Instance + ": save folder redirected to <game>\\MirageNet\\instance" + Instance + "\\Documents");
        }

        private static int OnGetFolderPath(IntPtr hwnd, int csidl, IntPtr token, uint flags, IntPtr path)
        {
            int hr = _original(hwnd, csidl, token, flags, path);
            if ((csidl & 0xFF) == CsidlPersonal && path != IntPtr.Zero)
            {
                Marshal.Copy(_documentsAnsi, 0, path, _documentsAnsi.Length);
                hr = 0;
                if (_redirects++ < 3) Log.Info("Test instance: Documents -> sandbox");
            }
            return hr;
        }

        private static void Seed()
        {
            string real = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string source = Path.Combine(Path.Combine(real, "My Games"), SaveFolderName);
            string target = Path.Combine(Path.Combine(DocumentsRoot, "My Games"), SaveFolderName);
            if (Directory.Exists(target))
            {
                int settings = 0;
                try { settings = TakeSettings(source, target); }
                catch (IOException ex) { Log.Warn("Test instance: the normal game's settings were not taken over (" + ex.GetType().Name + ")"); }
                catch (UnauthorizedAccessException) { Log.Warn("Test instance: the normal game's settings could not be read"); }
                Log.Info("Test instance: using the existing sandbox saves" + (settings > 0 ? ", with the normal game's newer settings" : ""));
                return;
            }
            if (!Directory.Exists(source))
            {
                Log.Warn("Test instance: no save folder found; the copy starts without saves");
                Directory.CreateDirectory(target);
                return;
            }
            int copied = SeedSaves(source, target);
            Log.Info("Test instance: copied " + copied + " save/config files into the sandbox (originals untouched)");
        }

        /// <summary>
        /// Copies the save folder <paramref name="source"/> to <paramref name="target"/> and returns the number of
        /// files, or -1 if the target is already there. The files go into the sibling folder "&lt;target&gt;.partial"
        /// first, which becomes the target only once every file is copied, so a copy that stops part-way (a file held
        /// open, a full disk) is never used as the sandbox. The next start copies over a partial folder left that way,
        /// replacing the files it copies; any other file the partial folder already holds stays in it.
        /// </summary>
        public static int SeedSaves(string source, string target)
        {
            if (Directory.Exists(target)) return -1;
            string partial = target + ".partial";
            int copied = CopyTree(source, partial);
            Directory.Move(partial, target);
            return copied;
        }

        /// <summary>
        /// Takes over the settings files (config*.dat: display, sound, controls) that the normal game has saved since this copy
        /// saved its own, and returns how many: with other display settings than the first copy the second one ran slower for no
        /// reason a test would want. Saves are never touched. A setting changed here later stays.
        /// </summary>
        public static int TakeSettings(string source, string target)
        {
            if (!Directory.Exists(source) || !Directory.Exists(target)) return 0;
            int taken = 0;
            foreach (string file in Directory.GetFiles(source, "config*.dat"))
            {
                string mine = Path.Combine(target, Path.GetFileName(file));
                if (!File.Exists(mine) || File.GetLastWriteTimeUtc(file) <= File.GetLastWriteTimeUtc(mine)) continue;
                byte[] theirs = File.ReadAllBytes(file), old = File.ReadAllBytes(mine);
                if (theirs.Length != old.Length || Same(theirs, old)) continue; // another version's file, or nothing new
                File.WriteAllBytes(mine, theirs);
                taken++;
            }
            foreach (string dir in Directory.GetDirectories(source)) taken += TakeSettings(dir, Path.Combine(target, Path.GetFileName(dir)));
            return taken;
        }

        private static bool Same(byte[] a, byte[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static int CopyTree(string source, string target)
        {
            Directory.CreateDirectory(target);
            int n = 0;
            foreach (string file in Directory.GetFiles(source))
            {
                string name = Path.GetFileName(file);
                if (name.Equals("steam_autocloud.vdf", StringComparison.OrdinalIgnoreCase)) continue; // Steam Cloud marker
                File.Copy(file, Path.Combine(target, name), true); // a stopped earlier copy may have left it
                n++;
            }
            foreach (string dir in Directory.GetDirectories(source))
                n += CopyTree(dir, Path.Combine(target, Path.GetFileName(dir)));
            return n;
        }
    }
}
