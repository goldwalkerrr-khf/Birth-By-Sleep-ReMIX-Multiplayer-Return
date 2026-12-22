using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace MirageNet.Core
{
    /// <summary>A default that a settings version changed: a player still on From (never changed it) moves to To.</summary>
    public sealed class DefaultChange
    {
        public readonly string Version;
        public readonly string Key;
        public readonly string From;
        public readonly string To;

        public DefaultChange(string version, string key, string from, string to)
        {
            Version = version;
            Key = key;
            From = from;
            To = to;
        }
    }

    /// <summary>
    /// The one-shot timer behind Settings.SaveSoon: Change(dueMs) runs its callback once, dueMs from now, and a later
    /// Change moves that time.
    /// </summary>
    internal interface ISaveTimer
    {
        void Change(int dueMs);
    }

    /// <summary>
    /// Minimal INI reader/writer. Keys are addressed as "Section.Key" (case-insensitive).
    /// Saving edits the player's file in place: only changed values are rewritten, and comments, unknown keys and
    /// the order of lines are kept.
    /// </summary>
    public sealed class Settings
    {
        /// <summary>The settings version the file was last updated for, in [General].</summary>
        public const string VersionKey = "General.settings_version";

        /// <summary>How long SaveSoon waits for more changes before writing the file.</summary>
        public static int SaveDelayMs = 1500;

        /// <summary>
        /// How many times in a row a failed write is tried again, SaveDelayMs apart, before it waits for the next save.
        /// Each change made with Set starts the count again, so every change gets its own retries.
        /// </summary>
        internal const int MaxSaveRetries = 3;

        private readonly Dictionary<string, string> _values =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _dirty = new List<string>();
        private readonly object _saveSync = new object();
        private readonly object _timerSync = new object();
        private readonly string _path;
        private ISaveTimer _saveTimer;
        private int _saveWrites;
        private int _saveFailures; // failed writes in a row since the last change, under _values

        /// <summary>
        /// Makes the timer behind SaveSoon from the save it runs. Null (the default) means a thread-pool timer; tests
        /// set their own to run the save at a chosen moment.
        /// </summary>
        internal Func<Action, ISaveTimer> TimerFactory;

        /// <summary>How many times Save has written the file.</summary>
        internal int SaveWrites { get { return Volatile.Read(ref _saveWrites); } }

        public Settings(string path)
        {
            _path = path;
        }

        public string Path { get { return _path; } }

        /// <summary>
        /// Loads the player's settings. A missing file is made from the defaults. An existing one gets the keys this
        /// release added (with their comments), and defaults changed since the file's settings_version move on
        /// where the player kept the old value. Nothing the player chose is changed.
        /// </summary>
        public static Settings Load(string path, string defaults, string version, DefaultChange[] changes)
        {
            var settings = new Settings(path);
            settings.Parse(defaults);
            bool fresh = !File.Exists(path);
            string text = null;
            if (!fresh)
            {
                try { text = File.ReadAllText(path, Encoding.UTF8); }
                catch (Exception ex) { Log.Error("Could not read settings file " + path, ex); }
            }
            if (text != null || fresh)
            {
                string updated = Update(fresh ? defaults : text, defaults, version, fresh ? null : changes);
                if (updated != text)
                {
                    try { WriteFile(path, updated); }
                    catch (Exception ex) { Log.Warn("Could not " + (fresh ? "create" : "update") + " the settings file: " + ex.Message); }
                }
                text = updated;
            }
            if (text != null) settings.Parse(text);
            return settings;
        }

        private void Parse(string text)
        {
            string section = "General";
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = section + "." + line.Substring(0, eq).Trim();
                _values[key] = line.Substring(eq + 1).Trim();
            }
        }

        public string GetString(string key, string fallback)
        {
            string v;
            lock (_values) return _values.TryGetValue(key, out v) ? v : fallback;
        }

        public int GetInt(string key, int fallback)
        {
            int v;
            return int.TryParse(GetString(key, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public bool GetBool(string key, bool fallback)
        {
            string v = GetString(key, "").ToLowerInvariant();
            if (v == "1" || v == "true" || v == "yes" || v == "on") return true;
            if (v == "0" || v == "false" || v == "no" || v == "off") return false;
            return fallback;
        }

        /// <summary>Changes a value in memory; Save or SaveSoon writes it to the file.</summary>
        public void Set(string key, string value)
        {
            value = (value ?? "").Trim();
            lock (_values)
            {
                string old;
                if (_values.TryGetValue(key, out old) && old == value) return;
                _values[key] = value;
                if (!_dirty.Contains(key)) _dirty.Add(key);
                _saveFailures = 0; // a new change gets its own retries
            }
        }

        /// <summary>
        /// Saves after SaveDelayMs on a thread-pool thread, so callers on the game or UI thread never wait for the
        /// disk. Calls within the delay are combined into one write.
        /// </summary>
        public void SaveSoon()
        {
            lock (_timerSync)
            {
                if (_saveTimer == null)
                    _saveTimer = TimerFactory != null ? TimerFactory(Save) : new ThreadPoolSaveTimer(Save);
                _saveTimer.Change(SaveDelayMs);
            }
        }

        /// <summary>
        /// Writes the changed values into the file as it is on disk now, so edits made to other keys in the meantime
        /// are kept. Does nothing when nothing changed. When the write fails the changes stay pending, and SaveSoon
        /// tries again, up to MaxSaveRetries times in a row since the last change; after that they wait for the next
        /// save (the next change, or the one at exit).
        /// </summary>
        public void Save()
        {
            lock (_saveSync)
            {
                var changed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var order = new List<string>();
                lock (_values)
                {
                    foreach (string key in _dirty)
                    {
                        changed[key] = _values[key];
                        order.Add(key);
                    }
                    _dirty.Clear();
                }
                if (order.Count == 0) return;
                try
                {
                    string text = File.Exists(_path) ? File.ReadAllText(_path, Encoding.UTF8) : "";
                    string updated = SetValues(text, order, changed);
                    if (updated != text)
                    {
                        WriteFile(_path, updated);
                        Interlocked.Increment(ref _saveWrites);
                    }
                    lock (_values) _saveFailures = 0;
                }
                catch (Exception ex)
                {
                    // Marks the keys changed again, ahead of any changed since and in their order, unless they already are.
                    bool retry;
                    lock (_values)
                    {
                        int at = 0;
                        foreach (string key in order)
                        {
                            if (!_dirty.Contains(key)) _dirty.Insert(at++, key);
                        }
                        _saveFailures++;
                        retry = _saveFailures <= MaxSaveRetries;
                    }
                    Log.Warn("Could not save settings: " + ex.Message +
                             (retry ? "; trying again shortly" : "; trying again at the next change or at exit"));
                    if (retry) SaveSoon();
                }
            }
        }

        // ------------------------------------------------------------------ file updates (pure text in, text out)

        /// <summary>Compares dotted version numbers part by part; missing or unreadable parts count as 0.</summary>
        public static bool VersionLess(string a, string b)
        {
            int[] x = VersionParts(a), y = VersionParts(b);
            for (int i = 0; i < 3; i++) if (x[i] != y[i]) return x[i] < y[i];
            return false;
        }

        private static int[] VersionParts(string v)
        {
            var parts = new int[3];
            string[] s = (v ?? "").Trim().Split('.');
            for (int i = 0; i < 3 && i < s.Length; i++)
            {
                int n;
                if (!int.TryParse(s[i], NumberStyles.None, CultureInfo.InvariantCulture, out n)) break;
                parts[i] = n;
            }
            return parts;
        }

        // Adapted from insaniquarium-remastered (MIT), core/core.cpp UpdateSettings.
        /// <summary>
        /// Brings a player's settings text up to date: moves defaults changed since its settings_version where the
        /// value is still the old default, adds keys missing from the defaults (with their comments) at the end of
        /// their section, and stamps settings_version. Returns the text unchanged when there is nothing to do.
        /// </summary>
        public static string Update(string userText, string defaultsText, string version, DefaultChange[] changes)
        {
            string newline = userText.Contains("\r\n") ? "\r\n" : "\n";
            List<string> user = Lines(userText);
            bool changedAny = false;

            string fileVersion = "0";
            int versionLine = -1;
            string section = "general";
            for (int i = 0; i < user.Count; i++)
            {
                string s = SectionOf(user[i]);
                if (s != null) { section = s; continue; }
                if (section == "general" && KeyOf(user[i]) == "settings_version")
                {
                    fileVersion = ValueOf(user[i]);
                    versionLine = i;
                }
            }

            if (changes != null)
            {
                foreach (DefaultChange c in changes)
                {
                    if (!VersionLess(fileVersion, c.Version) || VersionLess(version, c.Version)) continue;
                    int dot = c.Key.IndexOf('.');
                    string wantSection = c.Key.Substring(0, dot).ToLowerInvariant();
                    string wantKey = c.Key.Substring(dot + 1).ToLowerInvariant();
                    section = "general";
                    for (int i = 0; i < user.Count; i++)
                    {
                        string s = SectionOf(user[i]);
                        if (s != null) { section = s; continue; }
                        if (section != wantSection || KeyOf(user[i]) != wantKey || ValueOf(user[i]) != c.From) continue;
                        user[i] = KeyText(user[i]) + "=" + c.To;
                        changedAny = true;
                        // Only the table's own values are logged, never the player's.
                        Log.Info("Settings: " + c.Key + " " + c.From + " -> " + c.To + " (the new default; it was the old one)");
                    }
                }
            }

            bool stamp = VersionLess(fileVersion, version);
            if (stamp && versionLine >= 0)
            {
                user[versionLine] = KeyText(user[versionLine]) + "=" + version;
                changedAny = true;
                stamp = false;
            }

            Dictionary<string, int> sectionEnd;
            Dictionary<string, HashSet<string>> have = KeysBySection(user, out sectionEnd);
            var edits = new Edits(sectionEnd, newline);
            if (stamp)
            {
                string lines = "; Settings version this file was last updated for (MirageNet keeps it current)." + newline +
                               "settings_version=" + version + newline;
                edits.Add("general", "[General]", lines);
                changedAny = true;
            }

            // The defaults: each key with the comment lines directly above it; each section header likewise.
            string pending = "";
            string defSection = null, defHeader = null;
            var missing = new StringBuilder();
            Action flush = () =>
            {
                if (defSection == null || missing.Length == 0) return;
                edits.Add(defSection, defHeader, missing.ToString());
                missing.Length = 0;
                changedAny = true;
            };
            foreach (string l in Lines(defaultsText))
            {
                string t = l.Trim();
                if (t.Length == 0) { pending = ""; continue; }
                if (t.StartsWith(";") || t.StartsWith("#")) { pending += t + newline; continue; }
                string s = SectionOf(l);
                if (s != null)
                {
                    flush();
                    defSection = s;
                    defHeader = pending + t;
                    pending = "";
                    continue;
                }
                string k = KeyOf(l);
                if (k.Length > 0 && defSection != null)
                {
                    HashSet<string> keys;
                    if (!have.TryGetValue(defSection, out keys) || !keys.Contains(k)) missing.Append(pending + t + newline);
                }
                pending = "";
            }
            flush();

            return changedAny ? edits.Render(user) : userText;
        }

        /// <summary>Sets the given keys in a settings text, keeping every other line; new keys go at the end of their section.</summary>
        public static string SetValues(string text, List<string> keys, Dictionary<string, string> values)
        {
            string newline = text.Contains("\r\n") || text.Length == 0 ? "\r\n" : "\n";
            List<string> user = Lines(text);
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string section = "general";
            for (int i = 0; i < user.Count; i++)
            {
                string s = SectionOf(user[i]);
                if (s != null) { section = s; continue; }
                string k = KeyOf(user[i]);
                if (k.Length == 0) continue;
                string full = section + "." + k;
                string v;
                if (!values.TryGetValue(full, out v)) continue;
                done.Add(full);
                if (ValueOf(user[i]) != v) user[i] = KeyText(user[i]) + "=" + v;
            }
            Dictionary<string, int> sectionEnd;
            KeysBySection(user, out sectionEnd);
            var edits = new Edits(sectionEnd, newline);
            foreach (string key in keys)
            {
                if (done.Contains(key)) continue;
                int dot = key.IndexOf('.');
                string name = key.Substring(0, dot);
                edits.Add(name.ToLowerInvariant(), "[" + name + "]", key.Substring(dot + 1) + "=" + values[key] + newline);
            }
            return edits.Render(user);
        }

        /// <summary>Lines to add to a settings text: after an existing section's last line, or in new sections at the end.</summary>
        private sealed class Edits
        {
            private readonly Dictionary<string, int> _sectionEnd;
            private readonly string _newline;
            private readonly Dictionary<int, StringBuilder> _inserts = new Dictionary<int, StringBuilder>();
            private readonly Dictionary<string, StringBuilder> _newSections = new Dictionary<string, StringBuilder>();
            private readonly List<string> _newOrder = new List<string>();

            public Edits(Dictionary<string, int> sectionEnd, string newline)
            {
                _sectionEnd = sectionEnd;
                _newline = newline;
            }

            /// <summary>Adds lines (each ending in a newline) to a section; header (with its comments) starts a new one.</summary>
            public void Add(string section, string header, string lines)
            {
                StringBuilder sb;
                int end;
                if (_sectionEnd.TryGetValue(section, out end))
                {
                    if (!_inserts.TryGetValue(end, out sb)) _inserts[end] = sb = new StringBuilder();
                }
                else if (!_newSections.TryGetValue(section, out sb))
                {
                    _newSections[section] = sb = new StringBuilder();
                    _newOrder.Add(section);
                    sb.Append(_newline).Append(header).Append(_newline);
                }
                sb.Append(lines);
            }

            public string Render(List<string> lines)
            {
                var sb = new StringBuilder();
                for (int i = 0; i <= lines.Count; i++)
                {
                    StringBuilder add;
                    if (_inserts.TryGetValue(i, out add)) sb.Append(add);
                    if (i < lines.Count) sb.Append(lines[i]).Append(_newline);
                }
                foreach (string section in _newOrder) sb.Append(_newSections[section]);
                return sb.ToString();
            }
        }

        // Keys present per section (lower case), and the index after each section's last non-empty line.
        private static Dictionary<string, HashSet<string>> KeysBySection(List<string> lines, out Dictionary<string, int> sectionEnd)
        {
            var have = new Dictionary<string, HashSet<string>>();
            sectionEnd = new Dictionary<string, int>();
            string section = "general";
            for (int i = 0; i < lines.Count; i++)
            {
                string s = SectionOf(lines[i]);
                if (s != null) section = s;
                else
                {
                    string k = KeyOf(lines[i]);
                    if (k.Length > 0)
                    {
                        HashSet<string> keys;
                        if (!have.TryGetValue(section, out keys)) have[section] = keys = new HashSet<string>();
                        keys.Add(k);
                    }
                }
                if (lines[i].Trim().Length > 0) sectionEnd[section] = i + 1;
            }
            return have;
        }

        private static List<string> Lines(string text)
        {
            var lines = new List<string>(text.Replace("\r\n", "\n").Split('\n'));
            if (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
            return lines;
        }

        // "[Name]" -> "name"; null for any other line.
        private static string SectionOf(string line)
        {
            string t = line.Trim();
            if (!t.StartsWith("[") || !t.EndsWith("]")) return null;
            return t.Substring(1, t.Length - 2).Trim().ToLowerInvariant();
        }

        // "Key=value" -> "key"; "" for comments, headers and anything else.
        private static string KeyOf(string line)
        {
            string t = line.Trim();
            if (t.Length == 0 || t.StartsWith(";") || t.StartsWith("#") || t.StartsWith("[")) return "";
            int eq = t.IndexOf('=');
            return eq <= 0 ? "" : t.Substring(0, eq).Trim().ToLowerInvariant();
        }

        // The key as the player wrote it, with any indentation.
        private static string KeyText(string line)
        {
            return line.Substring(0, line.IndexOf('=')).TrimEnd();
        }

        private static string ValueOf(string line)
        {
            return line.Substring(line.IndexOf('=') + 1).Trim();
        }

        private sealed class ThreadPoolSaveTimer : ISaveTimer
        {
            private readonly Timer _timer;

            public ThreadPoolSaveTimer(Action callback)
            {
                _timer = new Timer(s => callback(), null, Timeout.Infinite, Timeout.Infinite);
            }

            public void Change(int dueMs)
            {
                _timer.Change(dueMs, Timeout.Infinite);
            }
        }

        // Writes through a temporary file, so a crash mid-write never leaves a half-written settings file.
        private static void WriteFile(string path, string text)
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
    }
}
