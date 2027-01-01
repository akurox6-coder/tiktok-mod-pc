using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AnimatedSetupHost
{
    internal sealed class SetupMeta
    {
        public string appName { get; set; }
        public string appVersion { get; set; }
        public string exeName { get; set; }
        public string uninstExe { get; set; }
        public string regSubKey { get; set; }
        public string folderName { get; set; }
        public string payloadZip { get; set; }
        public string tagline { get; set; }
        public string desktopDesc { get; set; }
        public string step2Label { get; set; }
        public string accentA { get; set; }
        public string accentB { get; set; }
        public string publisher { get; set; }
        public string badge { get; set; }
        public string[] features { get; set; }
    }

    internal static class ShortcutHelper
    {
        public static void CreateShortcut(string shortcutPath, string targetPath, string workingDir, string iconPath, string description)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            object shell = Activator.CreateInstance(shellType);
            object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
            Type scType = sc.GetType();
            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { targetPath });
            scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workingDir });
            scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { iconPath + ",0" });
            scType.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { description });
            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }
    }

    internal static class InstallerCore
    {
        public static SetupMeta LoadMeta()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("setup-meta.json"))
            using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
            {
                return new JavaScriptSerializer().Deserialize<SetupMeta>(sr.ReadToEnd());
            }
        }

        public static string DefaultDir(SetupMeta m)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", m.folderName);
        }

        public static void Install(SetupMeta m, string targetDir, bool desktopShortcut, bool startMenuShortcut, Action<int, int, string> progress)
        {
            if (progress != null) progress(1, 8, "Подготовка папки установки...");
            Directory.CreateDirectory(targetDir);

            // Close any running instance cleanly
            string procName = Path.GetFileNameWithoutExtension(m.exeName);
            foreach (Process p in Process.GetProcessesByName(procName))
            {
                try { p.CloseMainWindow(); if (!p.WaitForExit(1500)) p.Kill(); } catch { }
            }

            if (progress != null) progress(2, 18, m.step2Label ?? "Распаковка файлов...");
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(m.payloadZip))
            {
                if (s == null) throw new Exception(m.payloadZip + " не найден.");
                using (ZipArchive zip = new ZipArchive(s, ZipArchiveMode.Read))
                {
                    string fullBase = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    int i = 0, total = Math.Max(1, zip.Entries.Count);
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        i++;
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string dest = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
                        if (!dest.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase)) throw new Exception("Недопустимый путь: " + entry.FullName);
                        string parent = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        entry.ExtractToFile(dest, true);
                        int pct = 18 + (int)(i * 64.0 / total);
                        if (progress != null) progress(2, pct, "Распаковка: " + entry.Name);
                    }
                }
            }

            if (progress != null) progress(3, 88, "Создание ярлыков и запись в Windows...");
            string exe = Path.Combine(targetDir, m.exeName);
            string uninst = Path.Combine(targetDir, m.uninstExe);
            string icon = Path.Combine(targetDir, "icon.ico");
            if (!File.Exists(icon)) icon = exe;

            if (desktopShortcut)
            {
                ShortcutHelper.CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), m.appName + ".lnk"), exe, targetDir, icon, m.desktopDesc ?? m.appName);
            }
            if (startMenuShortcut)
            {
                string sm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", m.appName);
                Directory.CreateDirectory(sm);
                ShortcutHelper.CreateShortcut(Path.Combine(sm, m.appName + ".lnk"), exe, targetDir, icon, m.desktopDesc ?? m.appName);
                ShortcutHelper.CreateShortcut(Path.Combine(sm, "Удалить " + m.appName + ".lnk"), uninst, targetDir, icon, "Удалить " + m.appName);
            }

            long totalBytes = 0;
            foreach (FileInfo fi in new DirectoryInfo(targetDir).GetFiles("*", SearchOption.AllDirectories)) totalBytes += fi.Length;
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(m.regSubKey))
            {
                key.SetValue("DisplayName", m.appName);
                key.SetValue("DisplayVersion", m.appVersion);
                key.SetValue("Publisher", m.publisher ?? m.appName);
                key.SetValue("InstallLocation", targetDir);
                key.SetValue("DisplayIcon", icon + ",0");
                key.SetValue("UninstallString", "\"" + uninst + "\"");
                key.SetValue("QuietUninstallString", "\"" + uninst + "\" /S");
                key.SetValue("EstimatedSize", (int)Math.Max(1, totalBytes / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }

            if (progress != null) progress(4, 100, "Установка завершена!");
        }
    }

    internal sealed class WebSetupForm : Form
    {
        private const string Origin = "https://setup.local";
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        private readonly SetupMeta _meta;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private WebView2 _wv;
        private CoreWebView2 _core;
        private CoreWebView2Environment _env;
        private string _tempSess;
        private string _targetDir;
        private bool _installing;

        public WebSetupForm(SetupMeta meta)
        {
            _meta = meta;
            _targetDir = InstallerCore.DefaultDir(meta);
            Text = "Установка " + meta.appName;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(960, 620);
            BackColor = Color.FromArgb(7, 9, 17);
            Padding = new Padding(1);
            try { using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.ico")) if (s != null) Icon = new Icon(s); } catch { }

            _wv = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(7, 9, 17) };
            Controls.Add(_wv);
            Load += OnLoad;
            FormClosed += delegate { try { if (!string.IsNullOrEmpty(_tempSess) && Directory.Exists(_tempSess)) Directory.Delete(_tempSess, true); } catch { } };
        }

        private async void OnLoad(object sender, EventArgs e)
        {
            _tempSess = Path.Combine(Path.GetTempPath(), "setup_wv2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempSess);
            _env = await CoreWebView2Environment.CreateAsync(null, _tempSess, null);
            await _wv.EnsureCoreWebView2Async(_env);
            _core = _wv.CoreWebView2;
            _core.Settings.AreDefaultContextMenusEnabled = false;
            _core.Settings.IsStatusBarEnabled = false;
            _core.Settings.IsZoomControlEnabled = false;
            _core.Settings.AreDevToolsEnabled = false;
            _core.AddWebResourceRequestedFilter(Origin + "/*", CoreWebView2WebResourceContext.All);
            _core.WebResourceRequested += Serve;
            _core.WebMessageReceived += OnMsg;
            _core.Navigate(Origin + "/setup.html");
        }

        private void Serve(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            string p = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/').ToLowerInvariant();
            string res = null, ct = "application/octet-stream";
            switch (p)
            {
                case "setup.html": res = "setup.html"; ct = "text/html; charset=utf-8"; break;
                case "setup.css": res = "setup.css"; ct = "text/css; charset=utf-8"; break;
                case "setup.js": res = "setup.js"; ct = "application/javascript; charset=utf-8"; break;
                case "app-icon.png": res = "icon.png"; ct = "image/png"; break;
            }
            Stream s = res != null ? Assembly.GetExecutingAssembly().GetManifestResourceStream(res) : null;
            if (s == null) { e.Response = _env.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "Content-Type: text/plain"); return; }
            MemoryStream ms = new MemoryStream(); s.CopyTo(ms); s.Dispose(); ms.Position = 0;
            e.Response = _env.CreateWebResourceResponse(ms, 200, "OK", "Content-Type: " + ct + "\r\nCache-Control: no-store");
        }

        private async void OnMsg(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            var msg = _json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson);
            if (msg == null) return;
            string type = msg.ContainsKey("type") ? Convert.ToString(msg["type"]) : "";
            if (type == "drag") { try { ReleaseCapture(); SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0); } catch { } return; }
            if (type != "invoke") return;
            object id = msg.ContainsKey("id") ? msg["id"] : 0;
            string ch = msg.ContainsKey("channel") ? Convert.ToString(msg["channel"]) : "";
            object payload = msg.ContainsKey("payload") ? msg["payload"] : null;
            try
            {
                object res = await Dispatch(ch, payload);
                Post(new { type = "reply", id = id, ok = true, result = res });
            }
            catch (Exception ex) { Post(new { type = "reply", id = id, ok = false, error = ex.Message }); }
        }

        private async Task<object> Dispatch(string ch, object payload)
        {
            if (ch == "init")
            {
                return new
                {
                    appName = _meta.appName, appVersion = _meta.appVersion, tagline = _meta.tagline,
                    targetDir = _targetDir, accentA = _meta.accentA ?? "#25f4ee", accentB = _meta.accentB ?? "#fe2c55",
                    badge = _meta.badge ?? ("v" + _meta.appVersion),
                    features = _meta.features ?? new string[0]
                };
            }
            if (ch == "browse")
            {
                using (FolderBrowserDialog f = new FolderBrowserDialog { SelectedPath = _targetDir })
                {
                    if (f.ShowDialog(this) == DialogResult.OK) _targetDir = Path.Combine(f.SelectedPath, _meta.folderName);
                }
                return _targetDir;
            }
            if (ch == "close") { Close(); return true; }
            if (ch == "min") { WindowState = FormWindowState.Minimized; return true; }
            if (ch == "install" && !_installing)
            {
                _installing = true;
                var d = payload as Dictionary<string, object>;
                string dir = d != null && d.ContainsKey("dir") ? Convert.ToString(d["dir"]).Trim() : _targetDir;
                bool desk = d == null || !d.ContainsKey("desktop") || Convert.ToBoolean(d["desktop"]);
                bool sm = d == null || !d.ContainsKey("startMenu") || Convert.ToBoolean(d["startMenu"]);
                _targetDir = dir;
                await Task.Run(delegate
                {
                    InstallerCore.Install(_meta, dir, desk, sm, delegate (int step, int pct, string text)
                    {
                        Post(new { type = "progress", step = step, pct = pct, text = text });
                    });
                });
                _installing = false;
                return true;
            }
            if (ch == "launch")
            {
                string exe = Path.Combine(_targetDir, _meta.exeName);
                if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = _targetDir, UseShellExecute = true });
                Close();
                return true;
            }
            return null;
        }

        private void Post(object obj)
        {
            if (IsDisposed || _core == null) return;
            string s = _json.Serialize(obj);
            try { BeginInvoke(new Action(delegate { if (_core != null) { try { _core.PostWebMessageAsJson(s); } catch { } } })); } catch { }
        }
    }

    internal static class Program
    {
        private const string RuntimeCacheVersion = "1.0.2903.40";
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool SetDllDirectory(string lpPathName);

        [STAThread]
        private static void Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            SetupMeta meta = InstallerCore.LoadMeta();
            foreach (string a in args)
            {
                if (string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase))
                {
                    InstallerCore.Install(meta, InstallerCore.DefaultDir(meta), true, true, null);
                    return;
                }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            EnsureEmbeddedWebView2(meta.folderName);
            AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
            RunUi(meta);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunUi(SetupMeta meta)
        {
            string ver = "";
            try { ver = CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { }
            if (string.IsNullOrEmpty(ver))
            {
                // Graceful zero-dependency fallback if WebView2 isn't installed
                InstallerCore.Install(meta, InstallerCore.DefaultDir(meta), true, true, null);
                MessageBox.Show(meta.appName + " успешно установлен!", meta.appName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Application.Run(new WebSetupForm(meta));
        }

        private static void EnsureEmbeddedWebView2(string folderName)
        {
            string cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folderName + "_Setup", "wv2-" + RuntimeCacheVersion);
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
                int r = 0;
                while (r < buf.Length) { int n = s.Read(buf, r, buf.Length - r); if (n <= 0) break; r += n; }
                return Assembly.Load(buf);
            }
        }
    }
}
