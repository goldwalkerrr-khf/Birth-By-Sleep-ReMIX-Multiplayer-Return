using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MirageNet.Core
{
    /// <summary>
    /// Minimal INI reader/writer. Keys are addressed as "Section.Key" (case-insensitive).
    /// Unknown keys are preserved when saving.
    /// </summary>
    public sealed class Settings
    {
        private readonly Dictionary<string, string> _values =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _order = new List<string>();
        private readonly string _path;

        public Settings(string path)
        {
            _path = path;
        }

        public string Path { get { return _path; } }

        public static Settings Load(string path, string defaults)
        {
            var settings = new Settings(path);
            settings.Parse(defaults);
            if (File.Exists(path))
            {
                try { settings.Parse(File.ReadAllText(path, Encoding.UTF8)); }
                catch (Exception ex) { Log.Error("Could not read settings file " + path, ex); }
            }
            else
            {
                try { File.WriteAllText(path, defaults, new UTF8Encoding(false)); }
                catch (Exception ex) { Log.Warn("Could not create default settings file: " + ex.Message); }
            }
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
                string value = line.Substring(eq + 1).Trim();
                if (!_values.ContainsKey(key)) _order.Add(key);
                _values[key] = value;
            }
        }

        public string GetString(string key, string fallback)
        {
            string v;
            return _values.TryGetValue(key, out v) ? v : fallback;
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

        public void Set(string key, string value)
        {
            if (!_values.ContainsKey(key)) _order.Add(key);
            _values[key] = value ?? "";
        }

        public void Save()
        {
            try
            {
                var bySection = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                var sections = new List<string>();
                foreach (string key in _order)
                {
                    int dot = key.IndexOf('.');
                    string section = key.Substring(0, dot);
                    if (!bySection.ContainsKey(section))
                    {
                        bySection[section] = new List<string>();
                        sections.Add(section);
                    }
                    bySection[section].Add(key.Substring(dot + 1) + "=" + _values[key]);
                }
                var sb = new StringBuilder();
                sb.AppendLine("; MirageNet settings. Edit while the game is closed, or use the Mirage Link window.");
                foreach (string section in sections)
                {
                    sb.AppendLine();
                    sb.AppendLine("[" + section + "]");
                    foreach (string line in bySection[section]) sb.AppendLine(line);
                }
                File.WriteAllText(_path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log.Warn("Could not save settings: " + ex.Message);
            }
        }
    }
}
