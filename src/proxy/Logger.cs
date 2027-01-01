using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TikTokMod
{
    public sealed class LogEntry
    {
        public string ts { get; set; }
        public string level { get; set; }
        public string scope { get; set; }
        public string message { get; set; }
    }

    public sealed class AppLogger
    {
        private const int MaxBuffer = 300;
        private const long MaxLogBytes = 2 * 1024 * 1024;

        private static readonly Regex UrlCredsRegex = new Regex(
            @"(https?|socks4a?|socks5)://([^/\s:@]+):([^/\s@]+)@",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex HeaderSecretRegex = new Regex(
            @"(Proxy-Authorization|Authorization|Cookie|Set-Cookie)\s*:\s*[^\r\n]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly object _lock = new object();
        private readonly string _logFile;
        private readonly List<LogEntry> _entries = new List<LogEntry>();

        public event Action<LogEntry> EntryAdded;

        public AppLogger(string logFile)
        {
            _logFile = logFile;
            RotateIfNeeded();
        }

        public static string Sanitize(string text)
        {
            if (text == null) return "";
            string s = UrlCredsRegex.Replace(text, "$1://***:***@");
            s = HeaderSecretRegex.Replace(s, "$1: [redacted]");
            return s;
        }

        private void RotateIfNeeded()
        {
            if (string.IsNullOrEmpty(_logFile)) return;
            try
            {
                FileInfo fi = new FileInfo(_logFile);
                if (fi.Exists && fi.Length > MaxLogBytes)
                {
                    string prev = _logFile + ".prev";
                    if (File.Exists(prev)) File.Delete(prev);
                    File.Move(_logFile, prev);
                }
            }
            catch { }
        }

        public void Log(string level, string scope, string message)
        {
            LogEntry entry = new LogEntry
            {
                ts = DateTime.UtcNow.ToString("o"),
                level = level,
                scope = scope,
                message = Sanitize(message)
            };

            lock (_lock)
            {
                _entries.Add(entry);
                if (_entries.Count > MaxBuffer)
                {
                    _entries.RemoveAt(0);
                }
                if (!string.IsNullOrEmpty(_logFile))
                {
                    try
                    {
                        string dir = Path.GetDirectoryName(_logFile);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        string line = string.Format("[{0}] [{1}] [{2}] {3}\r\n",
                            entry.ts, entry.level.ToUpperInvariant(), entry.scope, entry.message);
                        File.AppendAllText(_logFile, line, Encoding.UTF8);
                    }
                    catch { }
                }
            }

            Action<LogEntry> handler = EntryAdded;
            if (handler != null)
            {
                try { handler(entry); } catch { }
            }
        }

        public void Info(string scope, string message) { Log("info", scope, message); }
        public void Warn(string scope, string message) { Log("warn", scope, message); }
        public void Error(string scope, string message) { Log("error", scope, message); }
        public void Debug(string scope, string message) { Log("debug", scope, message); }

        public List<LogEntry> GetRecent(int limit)
        {
            lock (_lock)
            {
                int skip = Math.Max(0, _entries.Count - limit);
                List<LogEntry> res = new List<LogEntry>(_entries.Count - skip);
                for (int i = skip; i < _entries.Count; i++) res.Add(_entries[i]);
                return res;
            }
        }

        public string ExportText()
        {
            StringBuilder sb = new StringBuilder();
            lock (_lock)
            {
                foreach (LogEntry e in _entries)
                {
                    sb.AppendFormat("[{0}] [{1}] [{2}] {3}\r\n",
                        e.ts, e.level.ToUpperInvariant(), e.scope, e.message);
                }
            }
            return sb.ToString();
        }
    }
}
