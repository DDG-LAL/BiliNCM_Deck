using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace BiliNetEaseIntegratedApp
{
    internal sealed class InteractionLogEntry
    {
        public string time { get; set; } = "";
        public string module { get; set; } = "";
        public string @event { get; set; } = "";
        public string uid { get; set; } = "";
        public string user { get; set; } = "";
        public string rule { get; set; } = "";
        public string action { get; set; } = "";
        public bool ok { get; set; }
        public string error { get; set; } = "";
        public string detail { get; set; } = "";
        public long latencyMs { get; set; }
        public long inputTokens { get; set; }
        public long outputTokens { get; set; }
        public double costCny { get; set; }
        public string content { get; set; } = "";
        public string answer { get; set; } = "";
        public bool filtered { get; set; }
        public string reason { get; set; } = "";
    }

    internal static class InteractionLog
    {
        private const long MaxBytes = 10L * 1024 * 1024;
        private static readonly object Gate = new object();
        private static string _baseDir = "";
        private static string _logPath = "";

        public static void Init(string baseDir)
        {
            lock (Gate)
            {
                _baseDir = baseDir;
                _logPath = Path.Combine(baseDir, "interaction.log");
            }
        }

        public static void Append(InteractionLogEntry entry, bool detailed)
        {
            if (entry == null) return;
            lock (Gate)
            {
                EnsureInit();
                var copy = new InteractionLogEntry
                {
                    time = string.IsNullOrWhiteSpace(entry.time) ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") : entry.time,
                    module = entry.module,
                    @event = entry.@event,
                    uid = entry.uid,
                    user = entry.user,
                    rule = entry.rule,
                    action = entry.action,
                    ok = entry.ok,
                    error = entry.error,
                    detail = entry.detail,
                    latencyMs = entry.latencyMs,
                    inputTokens = entry.inputTokens,
                    outputTokens = entry.outputTokens,
                    costCny = entry.costCny,
                    filtered = entry.filtered,
                    reason = entry.reason,
                    content = detailed ? entry.content : Shorten(entry.content),
                    answer = detailed ? entry.answer : Shorten(entry.answer)
                };
                Rotate(_logPath);
                File.AppendAllText(_logPath, JsonConvert.SerializeObject(copy) + Environment.NewLine, new UTF8Encoding(false));
            }
        }

        public static List<InteractionLogEntry> ReadRecent(int limit, bool detailed)
        {
            lock (Gate)
            {
                EnsureInit();
                var result = new List<InteractionLogEntry>();
                if (!File.Exists(_logPath)) return result;
                string[] lines;
                try { lines = File.ReadAllLines(_logPath); }
                catch { return result; }
                foreach (string line in lines.Skip(Math.Max(0, lines.Length - Math.Max(1, limit))))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var entry = JsonConvert.DeserializeObject<InteractionLogEntry>(line);
                        if (entry == null) continue;
                        if (!detailed)
                        {
                            entry.content = Shorten(entry.content);
                            entry.answer = Shorten(entry.answer);
                            entry.detail = "";
                        }
                        result.Add(entry);
                    }
                    catch { }
                }
                return result;
            }
        }

        private static string Shorten(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return InteractionText.TruncateToLength(value, 40);
        }

        private static void EnsureInit()
        {
            if (_logPath.Length > 0) return;
            Init(AppContext.BaseDirectory);
        }

        private static void Rotate(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                var info = new FileInfo(path);
                if (info.Length < MaxBytes) return;
                for (int i = 2; i >= 1; i--)
                {
                    string from = path + "." + i;
                    string to = path + "." + (i + 1);
                    if (File.Exists(from))
                    {
                        if (File.Exists(to)) File.Delete(to);
                        File.Move(from, to);
                    }
                }
                if (File.Exists(path + ".1")) File.Delete(path + ".1");
                File.Move(path, path + ".1");
            }
            catch { }
        }
    }
}
