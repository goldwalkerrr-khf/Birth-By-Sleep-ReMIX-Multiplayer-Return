using System;
using System.IO;
using System.Text;
using System.Threading;

namespace MirageNet.Core
{
    /// <summary>Thread-safe, size-capped file logger. Never throws.</summary>
    public static class Log
    {
        private static readonly object Sync = new object();
        private static StreamWriter _writer;
        private static long _bytesWritten;
        private const long MaxBytes = 64L * 1024 * 1024;

        public static string Folder { get; private set; }
        public static bool Verbose { get; set; }

        /// <summary>Raised for every line written (UI mirrors recent lines).</summary>
        public static event Action<string> LineWritten;

        public static void Init(string folder, string baseName = "MirageNet")
        {
            lock (Sync)
            {
                if (_writer != null) return;
                try
                {
                    Directory.CreateDirectory(folder);
                    Folder = folder;
                    string path = Path.Combine(folder, baseName + ".log");
                    string previous = Path.Combine(folder, baseName + ".prev.log");
                    if (File.Exists(path))
                    {
                        if (File.Exists(previous)) File.Delete(previous);
                        File.Move(path, previous);
                    }
                    var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                    _writer = new StreamWriter(stream, new UTF8Encoding(false));
                    _writer.AutoFlush = true;
                }
                catch
                {
                    _writer = null;
                }
            }
        }

        public static void Info(string message) { Write("INFO ", message); }
        public static void Warn(string message) { Write("WARN ", message); }
        public static void Debug(string message) { if (Verbose) Write("DEBUG", message); }

        public static void Error(string message, Exception ex = null)
        {
            Write("ERROR", ex == null ? message : message + " :: " + ex);
        }

        private static readonly System.Text.RegularExpressions.Regex Ipv4 =
            new System.Text.RegularExpressions.Regex(@"\b(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})\b");

        /// <summary>
        /// Logs are meant to be shareable in bug reports, so public IPv4 addresses are masked. Loopback and private LAN
        /// ranges are kept because they are useful for debugging and identify nobody.
        /// </summary>
        public static string Redact(string message)
        {
            if (message == null || message.IndexOf('.') < 0) return message;
            return Ipv4.Replace(message, m =>
            {
                int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value);
                bool keep = a == 127 || a == 10 || a == 0 || (a == 192 && b == 168) || (a == 172 && b >= 16 && b <= 31) || (a == 169 && b == 254);
                return keep ? m.Value : "x.x.x.x";
            });
        }

        private static void Write(string level, string message)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + " [" + level + "] [T" +
                          Thread.CurrentThread.ManagedThreadId + "] " + Redact(message);
            lock (Sync)
            {
                if (_writer != null && _bytesWritten < MaxBytes)
                {
                    try
                    {
                        _writer.WriteLine(line);
                        _bytesWritten += line.Length + 2;
                        if (_bytesWritten >= MaxBytes) _writer.WriteLine("[log size cap reached; further lines dropped]");
                    }
                    catch
                    {
                    }
                }
            }
            var handler = LineWritten;
            if (handler != null)
            {
                try { handler(line); } catch { }
            }
        }
    }
}
