using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace BiliNetEaseIntegratedApp
{
    /// <summary>
    /// LLM connection settings kept for the future TTS/radio phase.
    /// Not exposed by the 1.1.3 interactions API or UI.
    /// </summary>
    internal sealed class AiChatConfig
    {
        public string provider { get; set; } = "deepseek";
        public string baseUrl { get; set; } = "https://api.deepseek.com";
        public string model { get; set; } = "deepseek-flash";
        public string apiKeyProtected { get; set; } = "";
        public string headersJson { get; set; } = "";
        public int timeoutSeconds { get; set; } = 15;
        public double temperature { get; set; } = 0.65;
        public double priceInputPerMillion { get; set; } = 0.30;
        public double priceOutputPerMillion { get; set; } = 1.20;
        public string priceCurrency { get; set; } = "USD";
        public double usdToCny { get; set; } = 7.2;
    }

    internal sealed class WelcomeConfig
    {
        public bool enabled { get; set; } = false;
        public string welcomeTemplate { get; set; } = "欢迎 {user} 进入直播间~ {welc}";
        public string welcomeDefault { get; set; } = "你好呀~";
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> welcomeCustom { get; set; } = new List<string>();
        public int welcomeAggregationSeconds { get; set; } = 5;
        public int welcomeCooldownMinutes { get; set; } = 30;
        public int maxNames { get; set; } = 3;
    }

    internal sealed class AnnouncementConfig
    {
        public bool enabled { get; set; } = false;
        public int intervalMinutes { get; set; } = 5;
        public int randomRangeMinutes { get; set; } = 1;
        public bool randomMode { get; set; } = false;
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> contents { get; set; } = new List<string>
        {
            "点歌请发：“点歌 歌名”；撤回点歌请发：“撤回”"
        };
    }

    internal sealed class InteractionConfig
    {
        public const int CurrentSchemaVersion = 2;
        public const int DefaultMaxDanmakuChars = 40;

        public int schemaVersion { get; set; } = CurrentSchemaVersion;
        public int maxDanmakuChars { get; set; } = DefaultMaxDanmakuChars;
        public bool logDetailed { get; set; } = false;
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> displayNameSuffixes { get; set; } = new List<string> { "official" };
        public WelcomeConfig thanks { get; set; } = new WelcomeConfig();
        public AnnouncementConfig announcements { get; set; } = new AnnouncementConfig();

        public static InteractionConfig CreateDefault() => new InteractionConfig().Normalize();

        public InteractionConfig Normalize()
        {
            return new InteractionConfig
            {
                schemaVersion = CurrentSchemaVersion,
                maxDanmakuChars = Clamp(maxDanmakuChars, 20, 80),
                logDetailed = logDetailed,
                displayNameSuffixes = NormalizeSuffixes(displayNameSuffixes),
                thanks = NormalizeWelcome(thanks ?? new WelcomeConfig()),
                announcements = NormalizeAnnouncements(announcements ?? new AnnouncementConfig())
            };
        }

        private static WelcomeConfig NormalizeWelcome(WelcomeConfig cfg)
        {
            return new WelcomeConfig
            {
                enabled = cfg.enabled,
                welcomeTemplate = NormalizeTemplate(cfg.welcomeTemplate, "欢迎 {user} 进入直播间~ {welc}"),
                welcomeDefault = NormalizePhrase(cfg.welcomeDefault, "你好呀~"),
                welcomeCustom = NormalizeList(cfg.welcomeCustom, "你好呀~"),
                welcomeAggregationSeconds = Clamp(cfg.welcomeAggregationSeconds, 1, 30),
                welcomeCooldownMinutes = Clamp(cfg.welcomeCooldownMinutes, 0, 1440),
                maxNames = Clamp(cfg.maxNames, 1, 3)
            };
        }

        private static AnnouncementConfig NormalizeAnnouncements(AnnouncementConfig cfg)
        {
            var contents = (cfg.contents ?? new List<string>())
                .Select(x => (x ?? "").Trim())
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (contents.Count == 0)
            {
                contents = new List<string>
                {
                    "点歌请发：“点歌 歌名”；撤回点歌请发：“撤回”"
                };
            }

            return new AnnouncementConfig
            {
                enabled = cfg.enabled,
                intervalMinutes = Clamp(cfg.intervalMinutes, 1, 20),
                randomRangeMinutes = Clamp(cfg.randomRangeMinutes, 0, 20),
                randomMode = cfg.randomMode,
                contents = contents
            };
        }

        private static string NormalizeTemplate(string value, string fallback)
        {
            string text = (value ?? "").Trim();
            return text.Length == 0 ? fallback : text;
        }

        private static string NormalizePhrase(string value, string fallback)
        {
            string text = (value ?? "").Trim();
            return text.Length == 0 ? fallback : text;
        }

        private static List<string> NormalizeList(IEnumerable<string> values, string excludedDefault)
        {
            return (values ?? Enumerable.Empty<string>())
                .Select(x => (x ?? "").Trim())
                .Where(x => x.Length > 0)
                .Where(x => !string.Equals(x, excludedDefault, StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        private static List<string> NormalizeSuffixes(IEnumerable<string> values)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string value in values ?? Enumerable.Empty<string>())
            {
                string text = new string((value ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).Trim();
                if (text.Length == 0 || !seen.Add(text)) continue;
                result.Add(text);
            }
            return result.Count == 0 ? new List<string> { "official" } : result;
        }

        private static int Clamp(int value, int min, int max) => Math.Min(max, Math.Max(min, value));
    }
}
