using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace TikTokMod
{
    public sealed class WindowBoundsConfig
    {
        public int width { get; set; }
        public int height { get; set; }
        public int? x { get; set; }
        public int? y { get; set; }
        public bool maximized { get; set; }

        public WindowBoundsConfig()
        {
            width = 1280;
            height = 820;
            maximized = false;
        }
    }

    public sealed class AppConfig
    {
        public string proxyMode { get; set; } // 'vpn' | 'proxy' | 'auto' | 'custom' | 'direct'
        public string customProxy { get; set; }
        public string feedPreset { get; set; } // 'ru-global' | 'cis-baltic' | 'eu-fast' | 'any'
        public List<string> excludedCountries { get; set; }
        public string preferredCountry { get; set; }
        public bool stickyCountry { get; set; }
        public bool preferRussianLanguage { get; set; }
        public bool excludeUS { get; set; }
        public int topPoolSize { get; set; }
        public int healthCheckIntervalSec { get; set; }
        public int refreshIntervalMin { get; set; }
        public bool autoFailover { get; set; }
        public bool allowDirectFallback { get; set; }
        public bool alwaysOnTop { get; set; }
        public bool minimizeToTray { get; set; }
        public bool startMuted { get; set; }
        public bool autoScroll { get; set; }
        public bool hidePromoAndLive { get; set; }
        public bool adBlockEnabled { get; set; } // Real uBlock Origin Lite MV3 extension + LocalGateway ad rules
        public string liveSkipMode { get; set; } // 'skip' | 'hide' | 'off'
        public bool cleanLayout { get; set; }
        public bool pauseOnMinimize { get; set; }
        public bool hardwareAcceleration { get; set; }
        public string theme { get; set; } // 'aurora' | 'ocean' | 'midnight' | 'rose'
        public WindowBoundsConfig windowBounds { get; set; }

        // v0.3: US is excluded by default so the FYP stays Russian/CIS/EU instead of American!
        public static readonly string[] DefaultExcludedCountries = new[]
        {
            "RU", "US", "IN", "UZ", "KG", "CN", "HK", "MO", "IR", "KP", "AF", "SO"
        };

        public static readonly HashSet<string> ValidFeedPresets = new HashSet<string>(StringComparer.Ordinal)
        {
            "ru-global", "cis-baltic", "eu-fast", "any"
        };

        public static readonly HashSet<string> ValidLiveSkipModes = new HashSet<string>(StringComparer.Ordinal)
        {
            "skip", "hide", "off"
        };

        public AppConfig()
        {
            proxyMode = "proxy";
            customProxy = "";
            feedPreset = "ru-global";
            excludedCountries = new List<string>(DefaultExcludedCountries);
            preferredCountry = "AUTO";
            stickyCountry = true;
            preferRussianLanguage = true;
            excludeUS = true;
            topPoolSize = 5;
            healthCheckIntervalSec = 15;
            refreshIntervalMin = 15;
            autoFailover = true;
            allowDirectFallback = false;
            alwaysOnTop = false;
            minimizeToTray = false;
            startMuted = false;
            autoScroll = false;
            hidePromoAndLive = true; // Kept synced for backward compatibility
            adBlockEnabled = true;   // Default ON: real uBlock Origin Lite MV3 browser extension
            liveSkipMode = "skip";   // Default: hide & auto-skip LIVE streams in feed
            cleanLayout = false;
            pauseOnMinimize = true;  // Inspired by TikTok-Now: silence/pause when minimized
            hardwareAcceleration = true;
            theme = "aurora";
            windowBounds = new WindowBoundsConfig();
        }
    }

    public sealed class ConfigStore
    {
        private static readonly Regex IsoRegex = new Regex(@"^[A-Z]{2}$", RegexOptions.Compiled);
        private static readonly HashSet<string> ValidModes = new HashSet<string>(StringComparer.Ordinal) { "vpn", "auto", "proxy", "custom", "direct" };

        private readonly object _lock = new object();
        private readonly string _filePath;
        private readonly JavaScriptSerializer _json;
        private AppConfig _data;

        public ConfigStore(string filePath)
        {
            _filePath = filePath;
            _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            _data = Load();
        }

        private AppConfig Load()
        {
            try
            {
                if (!string.IsNullOrEmpty(_filePath) && File.Exists(_filePath))
                {
                    string raw = File.ReadAllText(_filePath);
                    AppConfig parsed = _json.Deserialize<AppConfig>(raw);
                    if (parsed != null) return Sanitize(parsed);
                }
            }
            catch { }
            return new AppConfig();
        }

        public static List<string> NormalizeCountryList(IEnumerable<string> list)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List<string> result = new List<string>();
            if (list != null)
            {
                foreach (string item in list)
                {
                    string up = (item ?? "").Trim().ToUpperInvariant();
                    if (IsoRegex.IsMatch(up) && seen.Add(up)) result.Add(up);
                }
            }
            return result;
        }

        public static string NormalizeCountryCode(string code)
        {
            string up = (code ?? "AUTO").Trim().ToUpperInvariant();
            if (up == "AUTO" || IsoRegex.IsMatch(up)) return up;
            return "AUTO";
        }

        public static AppConfig Sanitize(AppConfig src)
        {
            AppConfig cfg = new AppConfig();
            if (src == null) return cfg;

            cfg.proxyMode = ValidModes.Contains(src.proxyMode ?? "") ? src.proxyMode : "proxy";
            cfg.customProxy = (src.customProxy ?? "").Trim();
            if (cfg.customProxy.Length > 512) cfg.customProxy = cfg.customProxy.Substring(0, 512);
            cfg.feedPreset = AppConfig.ValidFeedPresets.Contains(src.feedPreset ?? "") ? src.feedPreset : "ru-global";
            cfg.excludedCountries = src.excludedCountries != null ? NormalizeCountryList(src.excludedCountries) : new List<string>(AppConfig.DefaultExcludedCountries);
            cfg.excludeUS = src.excludeUS;
            if (cfg.excludeUS && cfg.feedPreset != "any" && !cfg.excludedCountries.Contains("US"))
            {
                cfg.excludedCountries.Add("US");
            }
            cfg.preferredCountry = NormalizeCountryCode(src.preferredCountry);
            cfg.stickyCountry = src.stickyCountry;
            cfg.preferRussianLanguage = src.preferRussianLanguage;
            cfg.topPoolSize = Math.Min(10, Math.Max(3, src.topPoolSize > 0 ? src.topPoolSize : 5));
            cfg.healthCheckIntervalSec = Math.Min(120, Math.Max(10, src.healthCheckIntervalSec > 0 ? src.healthCheckIntervalSec : 15));
            cfg.refreshIntervalMin = Math.Min(120, Math.Max(5, src.refreshIntervalMin > 0 ? src.refreshIntervalMin : 15));
            cfg.autoFailover = src.autoFailover;
            cfg.allowDirectFallback = src.allowDirectFallback;
            cfg.alwaysOnTop = src.alwaysOnTop;
            cfg.minimizeToTray = src.minimizeToTray;
            cfg.startMuted = src.startMuted;
            cfg.autoScroll = src.autoScroll;
            cfg.hidePromoAndLive = src.hidePromoAndLive;
            cfg.adBlockEnabled = src.adBlockEnabled;
            string lsm = (src.liveSkipMode ?? "skip").Trim().ToLowerInvariant();
            cfg.liveSkipMode = AppConfig.ValidLiveSkipModes.Contains(lsm) ? lsm : "skip";
            cfg.hidePromoAndLive = cfg.adBlockEnabled || cfg.liveSkipMode != "off";
            cfg.cleanLayout = src.cleanLayout;
            cfg.pauseOnMinimize = src.pauseOnMinimize;
            cfg.hardwareAcceleration = src.hardwareAcceleration;
            string th = (src.theme ?? "aurora").Trim().ToLowerInvariant();
            cfg.theme = (th == "ocean" || th == "midnight" || th == "rose") ? th : "aurora";

            WindowBoundsConfig wb = src.windowBounds ?? new WindowBoundsConfig();
            cfg.windowBounds = new WindowBoundsConfig
            {
                width = Math.Min(3840, Math.Max(520, wb.width > 0 ? wb.width : 1280)),
                height = Math.Min(2160, Math.Max(500, wb.height > 0 ? wb.height : 820)),
                x = wb.x,
                y = wb.y,
                maximized = wb.maximized
            };
            return cfg;
        }

        public AppConfig Get()
        {
            lock (_lock)
            {
                return _json.Deserialize<AppConfig>(_json.Serialize(_data));
            }
        }

        public AppConfig Update(Action<AppConfig> mutator)
        {
            lock (_lock)
            {
                mutator(_data);
                _data = Sanitize(_data);
                if (!string.IsNullOrEmpty(_filePath))
                {
                    try { AppPaths.WriteTextAtomic(_filePath, _json.Serialize(_data)); } catch { }
                }
                return _json.Deserialize<AppConfig>(_json.Serialize(_data));
            }
        }
    }
}
