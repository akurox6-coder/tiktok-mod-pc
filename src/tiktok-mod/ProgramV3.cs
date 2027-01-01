using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace TikTokMod
{
    internal static class ProgramV3
    {
        private const string RuntimeCacheVersion = "1.0.2903.40";
        private const string MutexName = "Local\\TikTokMod_SingleInstance";
        private const string ActivateEventName = "Local\\TikTokMod_Activate";

        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool SetDllDirectory(string lpPathName);

        [STAThread]
        private static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288;
            ServicePointManager.DefaultConnectionLimit = 128;
            ServicePointManager.Expect100Continue = false;
            int minW, minIO;
            ThreadPool.GetMinThreads(out minW, out minIO);
            if (minW < 64) ThreadPool.SetMinThreads(64, Math.Max(minIO, 64));

            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool selfTest = false;
            string outFile = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--self-test", StringComparison.OrdinalIgnoreCase)) selfTest = true;
                else if (string.Equals(args[i], "--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { outFile = args[++i]; }
            }

            EnsureEmbeddedWebView2();
            AppDomain.CurrentDomain.AssemblyResolve += OnResolve;

            return RunAfterResolve(selfTest, outFile);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunAfterResolve(bool selfTest, string outFile)
        {
            if (selfTest)
            {
                return RunSelfTest(outFile);
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                EventWaitHandle activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
                if (!createdNew) { activateEvent.Set(); return 0; }

                bool hasWv2 = !string.IsNullOrEmpty(GetWebView2Version());
                if (!hasWv2)
                {
                    DialogResult dr = MessageBox.Show(
                        "Для работы TikTok Mod v1.1 требуется Microsoft Edge WebView2 Runtime.\n\nОткрыть официальную страницу Microsoft?",
                        "TikTok Mod v1.1", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                    if (dr == DialogResult.Yes)
                    {
                        try { System.Diagnostics.Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/"); } catch { }
                    }
                    return 1;
                }

                AppPaths paths = AppPaths.Resolve();
                AppLogger logger = new AppLogger(paths.LogFile);
                ConfigStore cfg = new ConfigStore(paths.ConfigFile);
                using (MainFormV3 form = new MainFormV3(paths, logger, cfg, activateEvent))
                {
                    Application.Run(form);
                }
                return 0;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string GetWebView2Version()
        {
            try { return CoreWebView2Environment.GetAvailableBrowserVersionString(); }
            catch { return ""; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunSelfTest(string outFile)
        {
            AppPaths paths = AppPaths.Resolve();
            AppConfig defCfg = new AppConfig();
            bool usBlockedByDefault = defCfg.excludedCountries.Contains("US") && defCfg.excludedCountries.Contains("RU");
            bool allowOk = VideoDownloader.IsAllowedVideoUrl("https://v16-webapp-prime.tiktok.com/video/tos/test.mp4") &&
                           !VideoDownloader.IsAllowedVideoUrl("http://127.0.0.1/evil.mp4") &&
                           !VideoDownloader.IsAllowedVideoUrl("https://evil.example.com/x.mp4") &&
                           !VideoDownloader.IsAllowedVideoUrl("https://v16-webapp-prime.tiktok.com/video/tos/alisg/caption.vtt?subtitle=1") &&
                           !VideoDownloader.IsAllowedVideoUrl("https://v16-webapp-prime.tiktok.com/video/tos/sub_lang?mime_type=text_vtt");
            byte[] fakeVtt = System.Text.Encoding.ASCII.GetBytes("WEBVTT\n\n00:00:00.000 --> 00:00:02.000\nhello");
            byte[] fakeMp4 = new byte[] { 0x00, 0x00, 0x00, 0x20, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m', 0x00, 0x00, 0x02, 0x00 };
            bool sigOk = !VideoDownloader.HasValidVideoSignature(fakeVtt, fakeVtt.Length) &&
                         VideoDownloader.HasValidVideoSignature(fakeMp4, fakeMp4.Length);
            bool ytReady = !string.IsNullOrEmpty(VideoDownloader.FindYtDlp(paths));
            string xrayPath = FarvaterPc.VpnManager.FindXrayExe(paths.ExeDir);
            bool xrayReady = !string.IsNullOrEmpty(xrayPath);
            string wvVer = GetWebView2Version();

            string ubolDir = new ExtensionManager(paths, new AppLogger(paths.LogFile)).FindOrExtractExtensionDir();
            bool ubolReady = !string.IsNullOrEmpty(ubolDir);
            string json = new JavaScriptSerializer().Serialize(new
            {
                ok = usBlockedByDefault && defCfg.adBlockEnabled && defCfg.liveSkipMode == "skip" && allowOk && sigOk && xrayReady && !string.IsNullOrEmpty(wvVer),
                version = "1.1.0",
                webview2 = wvVer,
                usExcludedByDefault = usBlockedByDefault,
                adsAndLiveBlockedByDefault = defCfg.adBlockEnabled && defCfg.liveSkipMode == "skip",
                adBlockExtensionAvailable = ubolReady,
                adBlockExtensionDir = ubolDir ?? "",
                liveSkipModeDefault = defCfg.liveSkipMode,
                proxySourcesCount = ProxySources.SourceCount,
                videoUrlAllowlistOk = allowOk,
                videoSignatureGuardOk = sigOk,
                ytDlpAvailable = ytReady,
                xrayAvailable = xrayReady,
                xrayPath = xrayPath ?? "",
                vpnSourcesCount = FarvaterPc.VpnCatalog.GetBuiltInSources().Count
            });
            if (!string.IsNullOrEmpty(outFile)) File.WriteAllText(outFile, json, System.Text.Encoding.UTF8);
            else Console.WriteLine(json);
            return (usBlockedByDefault && defCfg.adBlockEnabled && defCfg.liveSkipMode == "skip" && allowOk && sigOk && xrayReady && !string.IsNullOrEmpty(wvVer)) ? 0 : 1;
        }

        private static void EnsureEmbeddedWebView2()
        {
            string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? Environment.CurrentDirectory;
            if (File.Exists(Path.Combine(exeDir, "WebView2Loader.dll"))) { SetDllDirectory(exeDir); return; }

            string cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TikTokMod", "wv2-" + RuntimeCacheVersion);
            Directory.CreateDirectory(cacheDir);
            Assembly asm = Assembly.GetExecutingAssembly();
            foreach (string name in new[] { "WebView2Loader.dll", "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll" })
            {
                string dest = Path.Combine(cacheDir, name);
                if (!File.Exists(dest))
                {
                    using (Stream s = asm.GetManifestResourceStream(name))
                    {
                        if (s == null) continue;
                        using (FileStream fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None)) s.CopyTo(fs);
                    }
                }
            }
            SetDllDirectory(cacheDir);
        }

        private static Assembly OnResolve(object sender, ResolveEventArgs args)
        {
            string shortName = new AssemblyName(args.Name).Name;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(shortName + ".dll"))
            {
                if (s == null) return null;
                byte[] buf = new byte[s.Length];
                int read = 0;
                while (read < buf.Length)
                {
                    int n = s.Read(buf, read, buf.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                return Assembly.Load(buf);
            }
        }
    }
}
