using System;
using System.Collections.Generic;
using System.Text;

namespace MirageNet.Net
{
    /// <summary>
    /// Masks text other players see (names, chat lines, session and lobby names): the whole text becomes "***" when it
    /// contains a listed word (also as leetspeak or with spaced or dotted letters) or a link (x.com, www., http://,
    /// "x dot com"). Short words only count on their own, so "class" or "Scunthorpe" pass. The words are in WordList.
    /// </summary>
    // Adapted from insaniquarium-remastered (MIT): mods/coop/wordfilter.h and wordfilter.cpp.
    public static class WordFilter
    {
        public const string Mask = "***";

        /// <summary><paramref name="text"/>, or <see cref="Mask"/> when it should not be shown.</summary>
        public static string Clean(string text)
        {
            return IsBad(text) ? Mask : text;
        }

        public static bool IsBad(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            var lower = new StringBuilder(text.Length);
            foreach (char c in text) lower.Append(Lower(c));
            string low = lower.ToString();
            if (IsLink(low)) return true;

            // Words of letters after undoing leetspeak ("sh1t" -> "shit"); runs of single letters joined ("f u c k", "a.s.s").
            var words = new List<string>();
            var cur = new StringBuilder();
            foreach (char c in low)
            {
                char u = Unleet(c);
                if (IsAlpha(u)) cur.Append(u);
                else if (cur.Length > 0) { words.Add(cur.ToString()); cur.Length = 0; }
            }
            if (cur.Length > 0) words.Add(cur.ToString());
            var run = new StringBuilder();
            int n = words.Count;
            for (int i = 0; i < n; i++)
            {
                if (words[i].Length == 1) run.Append(words[i]);
                if (words[i].Length != 1 || i + 1 == n)
                {
                    if (run.Length > 1) words.Add(run.ToString());
                    run.Length = 0;
                }
            }

            foreach (string w in words)
            {
                string sq = Squeeze(w);
                foreach (string b in WordList.Anywhere)
                {
                    if (w.IndexOf(b, StringComparison.Ordinal) >= 0 || sq.IndexOf(b, StringComparison.Ordinal) >= 0) return true;
                }
                foreach (string b in WordList.Whole)
                {
                    if (w == b || sq == b) return true;
                }
            }
            return false;
        }

        private static bool IsLink(string low)
        {
            if (low.IndexOf("http", StringComparison.Ordinal) >= 0 || low.IndexOf("www.", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("://", StringComparison.Ordinal) >= 0) return true;
            // word.tld and "word dot tld" (also with spaces around the dot)
            var t = new StringBuilder(low.Length);
            for (int i = 0; i < low.Length; i++)
            {
                if (i + 5 <= low.Length && string.CompareOrdinal(low, i, " dot ", 0, 5) == 0) { t.Append('.'); i += 4; continue; }
                if (low[i] == ' ' && i + 1 < low.Length && low[i + 1] == '.') continue;
                if (low[i] == ' ' && i > 0 && low[i - 1] == '.') continue;
                t.Append(low[i]);
            }
            string s = t.ToString();
            for (int dot = s.IndexOf('.'); dot >= 0; dot = s.IndexOf('.', dot + 1))
            {
                if (dot == 0 || !IsAlnum(s[dot - 1])) continue;
                int e = dot + 1;
                while (e < s.Length && IsAlpha(s[e])) e++;
                if (Array.IndexOf(WordList.Tlds, s.Substring(dot + 1, e - dot - 1)) >= 0) return true;
            }
            return false;
        }

        /// <summary>Repeated letters squeezed ("fuuuck" -> "fuck", "asss" -> "as").</summary>
        private static string Squeeze(string w)
        {
            var sb = new StringBuilder(w.Length);
            char last = '\0';
            foreach (char c in w)
            {
                if (c != last) sb.Append(c);
                last = c;
            }
            return sb.ToString();
        }

        private static char Unleet(char c)
        {
            switch (c)
            {
                case '0': return 'o';
                case '1': return 'i';
                case '3': return 'e';
                case '4': return 'a';
                case '5': return 's';
                case '7': return 't';
                case '8': return 'b';
                case '@': return 'a';
                case '$': return 's';
                case '!': return 'i';
                default: return c;
            }
        }

        // ASCII only, like the original: other characters separate words.
        private static char Lower(char c) { return c >= 'A' && c <= 'Z' ? (char)(c + 32) : c; }
        private static bool IsAlpha(char c) { return c >= 'a' && c <= 'z'; }
        private static bool IsAlnum(char c) { return IsAlpha(c) || c >= '0' && c <= '9'; }
    }
}
