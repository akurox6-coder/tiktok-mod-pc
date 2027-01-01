using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace TikTokMod
{
    public sealed class AdBlockStatusDto
    {
        public bool available { get; set; }
        public bool enabled { get; set; }
        public string name { get; set; }
        public string id { get; set; }
        public string version { get; set; }
        public string error { get; set; }
    }

    /// <summary>
    /// Manages the bundled official open-source uBlock Origin Lite (MV3, GPL-3.0) browser extension
    /// inside Microsoft Edge WebView2 so ads are blocked by a real ad-blocker extension.
    /// </summary>
    public sealed class ExtensionManager
    {
        public const string BundledVersion = "2027.101.1756";

        private readonly AppPaths _paths;
        private readonly AppLogger _logger;
        private CoreWebView2BrowserExtension _ubol;
        private string _lastError;
        private string _lastId = "";
        private string _lastName = "uBlock Origin Lite";
        private bool _loaded;
        private bool _enabled;

        public ExtensionManager(AppPaths paths, AppLogger logger)
        {
            _paths = paths;
            _logger = logger;
        }

        public string FindOrExtractExtensionDir()
        {
            string exeDir = _paths != null ? (_paths.ExeDir ?? "") : "";
            string baseDir = AppDomain.CurrentDomain.BaseDirectory ?? "";

            // 1. Pre-unpacked folder beside executable (dev / portable unpacked)
            string[] directDirs = new[]
            {
                Path.Combine(exeDir, "extensions", "uBOLite"),
                Path.Combine(baseDir, "extensions", "uBOLite"),
                Path.Combine(exeDir, "vendor", "ubol", "ext"),
                Path.Combine(baseDir, "vendor", "ubol", "ext")
            };
            foreach (string d in directDirs)
            {
                try
                {
                    if (!string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, "manifest.json"))) return d;
                }
                catch { }
            }

            // 2. Single-file zip shipped with Setup / Portable ZIP -> unpack once into DataRoot\extensions\uBOLite
            string[] zipCandidates = new[]
            {
                Path.Combine(exeDir, "extensions", "uBOLite.edge.zip"),
                Path.Combine(baseDir, "extensions", "uBOLite.edge.zip"),
                Path.Combine(exeDir, "uBOLite.edge.zip"),
                Path.Combine(baseDir, "uBOLite.edge.zip")
            };
            string zipPath = null;
            foreach (string z in zipCandidates)
            {
                try
                {
                    if (!string.IsNullOrEmpty(z) && File.Exists(z)) { zipPath = z; break; }
                }
                catch { }
            }
            if (string.IsNullOrEmpty(zipPath)) return null;

            string dataRoot = _paths != null ? _paths.DataRoot : Environment.CurrentDirectory;
            string targetDir = Path.Combine(dataRoot, "extensions", "uBOLite");
            string stampFile = Path.Combine(targetDir, ".ubol-version");
            try
            {
                if (File.Exists(Path.Combine(targetDir, "manifest.json")) &&
                    File.Exists(stampFile) &&
                    File.ReadAllText(stampFile).Trim() == BundledVersion)
                {
                    return targetDir;
                }

                _logger.Info("adblock", "Распаковка uBlock Origin Lite " + BundledVersion + "...");
                if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
                Directory.CreateDirectory(targetDir);
                ZipFile.ExtractToDirectory(zipPath, targetDir);
                if (!File.Exists(Path.Combine(targetDir, "manifest.json")))
                {
                    throw new IOException("manifest.json не найден после распаковки");
                }
                File.WriteAllText(stampFile, BundledVersion);
                return targetDir;
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                _logger.Warn("adblock", "Не удалось распаковать расширение: " + ex.Message);
                return null;
            }
        }

        public async Task<AdBlockStatusDto> EnsureLoadedAsync(CoreWebView2 core, bool wantEnabled)
        {
            _enabled = wantEnabled;
            if (core == null || core.Profile == null)
            {
                _lastError = "Профиль WebView2 недоступен";
                return GetStatus();
            }

            try
            {
                CoreWebView2BrowserExtension found = null;
                IReadOnlyList<CoreWebView2BrowserExtension> existing = await core.Profile.GetBrowserExtensionsAsync();
                if (existing != null)
                {
                    foreach (CoreWebView2BrowserExtension ext in existing)
                    {
                        if (ext != null && (ext.Name ?? "").IndexOf("uBlock", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            found = ext;
                            break;
                        }
                    }
                }

                if (found == null)
                {
                    string extDir = await Task.Run(delegate { return FindOrExtractExtensionDir(); });
                    if (string.IsNullOrEmpty(extDir))
                    {
                        _lastError = _lastError ?? "Файлы uBlock Origin Lite не найдены";
                        _loaded = false;
                        return GetStatus();
                    }
                    found = await core.Profile.AddBrowserExtensionAsync(extDir);
                    _logger.Info("adblock", "Установлено расширение: " + found.Name + " (id=" + found.Id + ")");
                }
                else
                {
                    _logger.Info("adblock", "Расширение уже загружено: " + found.Name + " (id=" + found.Id + ")");
                }

                _ubol = found;
                _lastId = found.Id ?? "";
                _lastName = !string.IsNullOrEmpty(found.Name) ? found.Name : "uBlock Origin Lite";
                _loaded = true;
                _lastError = null;
                await found.EnableAsync(wantEnabled);
                _enabled = found.IsEnabled;
                _logger.Info("adblock", "uBlock Origin Lite: " + (_enabled ? "ВКЛ" : "ВЫКЛ"));
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                _logger.Warn("adblock", "Ошибка загрузки uBlock Origin Lite: " + ex.Message);
            }
            return GetStatus();
        }

        public async Task<AdBlockStatusDto> SetEnabledAsync(bool enabled)
        {
            _enabled = enabled;
            if (_ubol != null)
            {
                try
                {
                    await _ubol.EnableAsync(enabled);
                    _enabled = _ubol.IsEnabled;
                    _lastError = null;
                    _logger.Info("adblock", "uBlock Origin Lite переключён: " + (_enabled ? "ВКЛ" : "ВЫКЛ"));
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    _logger.Warn("adblock", "Не удалось переключить расширение: " + ex.Message);
                }
            }
            return GetStatus();
        }

        public string GetDashboardUrl()
        {
            if (!_loaded || string.IsNullOrEmpty(_lastId)) return null;
            return "chrome-extension://" + _lastId + "/dashboard.html";
        }

        public AdBlockStatusDto GetStatus()
        {
            return new AdBlockStatusDto
            {
                available = _loaded,
                enabled = _loaded ? _enabled : false,
                name = _lastName,
                id = _lastId,
                version = BundledVersion,
                error = _lastError
            };
        }
    }
}
