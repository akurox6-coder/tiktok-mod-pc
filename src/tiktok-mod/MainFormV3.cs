using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using FarvaterPc;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace TikTokMod
{
    public sealed class MainFormV3 : Form
    {
        private const string TikTokUrl = "https://www.tiktok.com/foryou";
        private const string HudOrigin = "https://hud.local";
        private const int TopBarHeight = 44;
        private const int DrawerWidth = 412;

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;
        private const int WM_NCHITTEST = 0x84;
        private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        private const int VK_CONTROL = 0x11;
        private const int VK_SHIFT = 0x10;

        private static readonly string[] AllowedPopupHosts = new[]
        {
            "tiktok.com", "accounts.google.com", "appleid.apple.com", "www.facebook.com",
            "m.facebook.com", "oauth.vk.com", "id.vk.com", "twitter.com", "x.com", "api.twitter.com"
        };

        private readonly AppPaths _paths;
        private readonly AppLogger _logger;
        private readonly ConfigStore _configStore;
        private readonly ProxyManager _proxyManager;
        private readonly VpnManager _vpnManager;
        private readonly ExtensionManager _extManager;
        private readonly LocalGateway _gateway;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private readonly EventWaitHandle _activateEvent;

        private WebView2 _topbarView;
        private WebView2 _drawerView;
        private WebView2 _waitView;
        private WebView2 _tiktokView;
        private CoreWebView2 _topbarCore;
        private CoreWebView2 _drawerCore;
        private CoreWebView2 _waitCore;
        private CoreWebView2 _tiktokCore;
        private CoreWebView2Environment _hudEnv;
        private CoreWebView2Environment _ttEnv;
        private bool _drawerInitializing;
        private volatile bool _topbarReady;
        private volatile bool _drawerReady;
        private volatile bool _waitReady;
        private volatile bool _tiktokReady;
        private bool _waitVisible;
        private int _extVpnPort;
        private string _extVpnCountry = "";
        private int _extVpnLatencyMs;
        private bool _vpnConnectBusy;

        private NotifyIcon _trayIcon;
        private ToolStripMenuItem _trayStatusItem;
        private ToolStripMenuItem _trayMuteItem;

        private bool _drawerOpen;
        private bool _isFullscreen;
        private bool _isQuitting;
        private bool _mutedBeforeMinimize;
        private bool _pausedByMinimize;
        private bool _tiktokLoading;
        private bool _initialNavigationDone;
        private bool _firstTikTokSuccess;
        private bool _savingVideo;
        private int _skippedLiveCount;
        private int _skippedAdsCount;
        private int _autoReloadAttempts;
        private long _lastAutoReloadAt;
        private FormWindowState _prevWindowState = FormWindowState.Normal;
        private Rectangle _prevBounds;
        private System.Windows.Forms.Timer _boundsTimer;
        private Thread _activateThread;
        private volatile bool _stopActivateLoop;

        public MainFormV3(AppPaths paths, AppLogger logger, ConfigStore configStore, EventWaitHandle activateEvent)
        {
            _paths = paths;
            _logger = logger;
            _configStore = configStore;
            _activateEvent = activateEvent;

            _proxyManager = new ProxyManager(_configStore, _paths.ProxyCacheFile, _logger);
            _vpnManager = new VpnManager(
                Path.Combine(_paths.DataRoot, "vpn"),
                _paths.ExeDir,
                delegate (string level, string scope, string msg)
                {
                    if (level == "error") _logger.Error(scope, msg);
                    else if (level == "warn") _logger.Warn(scope, msg);
                    else _logger.Info(scope, msg);
                });
            _vpnManager.SetPorts(FindFreeLoopbackPort(), FindFreeLoopbackPort());
            _extManager = new ExtensionManager(_paths, _logger);
            _gateway = new LocalGateway(_proxyManager, _configStore, _logger);

            InitializeWindow();
            InitializeTray();
            InitializeControls();

            _boundsTimer = new System.Windows.Forms.Timer { Interval = 450 };
            _boundsTimer.Tick += delegate { _boundsTimer.Stop(); SaveWindowBounds(); };

            _proxyManager.StateChanged += delegate { BeginUi(BroadcastState); };
            _proxyManager.Switched += OnProxySwitched;
            _vpnManager.StateChanged += delegate { BeginUi(BroadcastState); };
            _vpnManager.NodeConnected += OnVpnNodeConnected;
            _logger.EntryAdded += delegate (LogEntry entry) { SendHudEvent("log:entry", entry); };

            StartActivateListener();
            Load += MainFormV3_Load;
            Activated += delegate { if (!_drawerOpen && !_waitVisible) FocusTikTokFeed(); };
            Resize += OnFormResize;
            Move += delegate { ScheduleSaveBounds(); };
            FormClosing += MainFormV3_FormClosing;
            FormClosed += MainFormV3_FormClosed;
        }

        private void InitializeWindow()
        {
            AppConfig cfg = _configStore.Get();
            WindowBoundsConfig wb = cfg.windowBounds ?? new WindowBoundsConfig();

            Text = "TikTok Mod v1.1";
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Color.FromArgb(7, 8, 15);
            MinimumSize = new Size(560, 520);
            Size = new Size(wb.width, wb.height);
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = cfg.alwaysOnTop;
            DoubleBuffered = true;
            KeyPreview = true;
            Padding = new Padding(1);

            if (wb.x.HasValue && wb.y.HasValue)
            {
                Rectangle desired = new Rectangle(wb.x.Value, wb.y.Value, wb.width, wb.height);
                foreach (Screen sc in Screen.AllScreens)
                {
                    if (sc.WorkingArea.IntersectsWith(desired))
                    {
                        StartPosition = FormStartPosition.Manual;
                        Location = new Point(wb.x.Value, wb.y.Value);
                        break;
                    }
                }
            }
            if (wb.maximized) WindowState = FormWindowState.Maximized;

            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.ico"))
                {
                    if (s != null) Icon = new Icon(s);
                }
            }
            catch { }
        }

        private void InitializeTray()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            _trayStatusItem = new ToolStripMenuItem("TikTok Mod v1.1") { Enabled = false };
            menu.Items.Add(_trayStatusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Показать окно", null, delegate { ShowFromTray(); });
            menu.Items.Add("Следующий узел / прокси", null, delegate { BeginUi(HandleNextProxy); });
            _trayMuteItem = new ToolStripMenuItem("Выключить звук", null, delegate { BeginUi(ToggleMute); });
            menu.Items.Add(_trayMuteItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выход", null, delegate { _isQuitting = true; BeginUi(Close); });

            _trayIcon = new NotifyIcon { Text = "TikTok Mod v1.1", ContextMenuStrip = menu, Visible = true };
            if (Icon != null) _trayIcon.Icon = Icon;
            _trayIcon.DoubleClick += delegate { ShowFromTray(); };
        }

        private void ShowFromTray()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        private void InitializeControls()
        {
            _topbarView = new WebView2 { DefaultBackgroundColor = Color.FromArgb(9, 11, 19) };
            _drawerView = new WebView2 { DefaultBackgroundColor = Color.FromArgb(10, 12, 22), Visible = false };
            _waitView = new WebView2 { DefaultBackgroundColor = Color.FromArgb(7, 8, 15), Visible = false };
            _tiktokView = new WebView2 { DefaultBackgroundColor = Color.FromArgb(7, 8, 15) };

            Controls.Add(_topbarView);
            Controls.Add(_drawerView);
            Controls.Add(_waitView);
            Controls.Add(_tiktokView);
            LayoutViews();
        }

        private void LayoutViews()
        {
            if (_topbarView == null || _tiktokView == null || _drawerView == null || _waitView == null) return;
            int w = ClientSize.Width - 2;
            int h = ClientSize.Height - 2;
            if (w <= 0 || h <= 0) return;

            int topH = _isFullscreen ? 0 : TopBarHeight;
            int dw = (_drawerOpen && _drawerReady && !_isFullscreen) ? Math.Min(DrawerWidth, Math.Max(340, w - 120)) : 0;
            Rectangle contentRect = new Rectangle(1, 1 + topH, Math.Max(1, w - dw), Math.Max(1, h - topH));

            _topbarView.Visible = !_isFullscreen;
            _topbarView.Bounds = new Rectangle(1, 1, w, topH);
            _tiktokView.Bounds = contentRect;
            _waitView.Bounds = contentRect;
            _waitView.Visible = _waitVisible;
            _tiktokView.Visible = !_waitVisible;
            if (_waitVisible) _waitView.BringToFront();
            _drawerView.Visible = (dw > 0);
            if (dw > 0) _drawerView.Bounds = new Rectangle(1 + w - dw, 1 + topH, dw, Math.Max(1, h - topH));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal && !_isFullscreen)
            {
                Point pt = PointToClient(new Point(m.LParam.ToInt32()));
                int g = 6;
                bool l = pt.X <= g, r = pt.X >= ClientSize.Width - g, t = pt.Y <= g, b = pt.Y >= ClientSize.Height - g;
                if (t && l) { m.Result = (IntPtr)HTTOPLEFT; return; }
                if (t && r) { m.Result = (IntPtr)HTTOPRIGHT; return; }
                if (b && l) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
                if (b && r) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
                if (l) { m.Result = (IntPtr)HTLEFT; return; }
                if (r) { m.Result = (IntPtr)HTRIGHT; return; }
                if (t) { m.Result = (IntPtr)HTTOP; return; }
                if (b) { m.Result = (IntPtr)HTBOTTOM; return; }
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            Keys mods = keyData & Keys.Modifiers;
            if (mods == (Keys.Control | Keys.Shift) && key == Keys.P) { HandleNextProxy(); return true; }
            if (mods == (Keys.Control | Keys.Shift) && key == Keys.M) { SetDrawerOpen(!_drawerOpen); return true; }
            if (mods == (Keys.Control | Keys.Shift) && key == Keys.D) { Task u = SaveCurrentVideoAsync(); return true; }
            if (key == Keys.F5 && _tiktokReady) { _autoReloadAttempts = 0; _tiktokCore.Reload(); return true; }
            if (key == Keys.F11) { ToggleFullscreen(); return true; }
            if (key == Keys.Escape && _drawerOpen) { SetDrawerOpen(false); return true; }
            if (!_drawerOpen && !_waitVisible && _tiktokReady && mods == Keys.None && (key == Keys.Down || key == Keys.Up) && !_tiktokView.ContainsFocus)
            {
                int dir = key == Keys.Down ? 1 : -1;
                FocusTikTokFeed();
                try { _tiktokCore.ExecuteScriptAsync("if(window.__ttModV3Step) window.__ttModV3Step(" + dir + ");"); } catch { }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private async void MainFormV3_Load(object sender, EventArgs e)
        {
            // v1.1: Remember user's last connection choice; real uBlock Origin Lite extension handles ads.
            AppConfig startCfg = _configStore.Get();
            _gateway.SetBlockAds(startCfg.adBlockEnabled);
            _logger.Info("app", string.Format("Запуск TikTok Mod v1.1.0 (lastMode={0}, adBlock={1}, liveSkipMode={2}, mode={3}, vpnPort={4})",
                startCfg.proxyMode, startCfg.adBlockEnabled, startCfg.liveSkipMode, _paths.Mode, _vpnManager.HttpPort));
            _gateway.Start(0);

            _waitVisible = true;
            LayoutViews();

            Task startProxy = _proxyManager.StartAsync();

            try
            {
                string hudSession = Path.Combine(_paths.DataRoot, "hud-session");
                Directory.CreateDirectory(hudSession);
                _hudEnv = await CoreWebView2Environment.CreateAsync(null, hudSession, null);

                StringBuilder args = new StringBuilder();
                args.Append("--proxy-server=http://127.0.0.1:").Append(_gateway.Port);
                args.Append(" --proxy-bypass-list=<-loopback>");
                args.Append(" --disable-quic");
                args.Append(" --lang=ru");
                args.Append(" --enable-features=HardwareAcceleratedVideoDecode,ParallelDownloading --ignore-gpu-blocklist");
                if (!startCfg.hardwareAcceleration) args.Append(" --disable-gpu");

                CoreWebView2EnvironmentOptions ttOpts = new CoreWebView2EnvironmentOptions(args.ToString(), "ru-RU", null, false);
                ttOpts.AreBrowserExtensionsEnabled = true;
                _ttEnv = await CoreWebView2Environment.CreateAsync(null, _paths.SessionDir, ttOpts);

                // Parallel topbar + wait splash + drawer + TikTok WebView2 (instant 0ms drawer open!)
                await Task.WhenAll(InitTopbarAsync(_hudEnv), InitWaitAsync(_hudEnv), InitTikTokAsync(_ttEnv), EnsureDrawerInitializedAsync());
                if (_configStore.Get().startMuted && _tiktokCore != null) _tiktokCore.IsMuted = true;

                if (startCfg.proxyMode == "vpn")
                {
                    SendToast("Запоминаю режим VPN — подключаю Farvater / Xray...", "info");
                    Task uv = EnsureVpnConnectedAsync();
                }
                else if (startCfg.proxyMode == "direct")
                {
                    _waitVisible = false;
                    _initialNavigationDone = true;
                    LayoutViews();
                    NavigateTikTok(TikTokUrl);
                }
                else
                {
                    SendToast(startCfg.proxyMode == "custom" ? "Проверяю твой прокси..." : "Сначала подключаю non-RU/US прокси...", "info");
                    await startProxy;
                    _proxyManager.ScheduleTimers();

                    bool canNavigateNow = _proxyManager.IsUsingDirectFastPath() || _proxyManager.GetActiveProxy() != null;
                    if (canNavigateNow && !_initialNavigationDone)
                    {
                        _waitVisible = false;
                        _initialNavigationDone = true;
                        LayoutViews();
                        _logger.Info("tiktok", "Старт навигации /foryou (" + (_proxyManager.IsUsingDirectFastPath() ? "прямой verified non-RU" : "через прокси") + ")");
                        NavigateTikTok(TikTokUrl);
                    }
                    else if (!_initialNavigationDone)
                    {
                        SendToast("Рабочий прокси ещё не найден — TikTok ждёт (без RU IP).", "warn");
                    }
                }
                BroadcastState();
            }
            catch (Exception ex)
            {
                _logger.Error("init", ex.Message);
                MessageBox.Show("Ошибка запуска WebView2: " + ex.Message, "TikTok Mod v1.1", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void AttachAccelerators(WebView2 view)
        {
            if (view == null || view.CoreWebView2 == null) return;
            view.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = true;
            FieldInfo fi = typeof(WebView2).GetField("_coreWebView2Controller", BindingFlags.Instance | BindingFlags.NonPublic);
            CoreWebView2Controller ctrl = fi != null ? fi.GetValue(view) as CoreWebView2Controller : null;
            if (ctrl != null) ctrl.AcceleratorKeyPressed += OnWebViewAcceleratorKeyPressed;
        }

        private void OnWebViewAcceleratorKeyPressed(object sender, CoreWebView2AcceleratorKeyPressedEventArgs e)
        {
            if (e.KeyEventKind != CoreWebView2KeyEventKind.KeyDown && e.KeyEventKind != CoreWebView2KeyEventKind.SystemKeyDown) return;
            Keys key = (Keys)e.VirtualKey;
            bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0 || (ModifierKeys & Keys.Control) == Keys.Control;
            bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0 || (ModifierKeys & Keys.Shift) == Keys.Shift;

            if (ctrl && shift && key == Keys.M) { e.Handled = true; BeginUi(delegate { SetDrawerOpen(!_drawerOpen); }); }
            else if (ctrl && shift && key == Keys.P) { e.Handled = true; BeginUi(HandleNextProxy); }
            else if (ctrl && shift && key == Keys.D) { e.Handled = true; BeginUi(delegate { Task u = SaveCurrentVideoAsync(); }); }
            else if (key == Keys.F5 && _tiktokReady) { e.Handled = true; BeginUi(delegate { _autoReloadAttempts = 0; _tiktokCore.Reload(); }); }
            else if (key == Keys.F11) { e.Handled = true; BeginUi(ToggleFullscreen); }
            else if (key == Keys.Escape && _drawerOpen) { e.Handled = true; BeginUi(delegate { SetDrawerOpen(false); }); }
        }

        private static int FindFreeLoopbackPort()
        {
            TcpListener ep = new TcpListener(IPAddress.Loopback, 0);
            ep.Start();
            int p = ((IPEndPoint)ep.LocalEndpoint).Port;
            ep.Stop();
            return p;
        }

        private static string GetFarvaterExePath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FarvaterPC", "FarvaterPC.exe");
        }

        private async Task InitWaitAsync(CoreWebView2Environment env)
        {
            await _waitView.EnsureCoreWebView2Async(env);
            CoreWebView2 core = _waitView.CoreWebView2;
            _waitCore = core;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            AttachAccelerators(_waitView);
            core.AddWebResourceRequestedFilter(HudOrigin + "/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += ServeHudResource;
            core.WebMessageReceived += HandleHudWebMessage;
            core.Navigate(HudOrigin + "/hud.html?mode=wait");
            _waitReady = true;
        }

        private async Task EnsureVpnConnectedAsync()
        {
            if (_vpnConnectBusy) return;
            _vpnConnectBusy = true;
            try
            {
                // Fast reuse: if standalone Farvater PC is already listening on 127.0.0.1:10909 with a non-RU/non-US exit, reuse it!
                try
                {
                    using (TcpClient probe = new TcpClient())
                    {
                        var ar = probe.BeginConnect("127.0.0.1", 10909, null, null);
                        if (ar.AsyncWaitHandle.WaitOne(250, false) && probe.Connected)
                        {
                            Stopwatch sw = Stopwatch.StartNew();
                            string trace = await VpnManager.HttpGetViaProxyAsync("127.0.0.1", 10909, "https://www.cloudflare.com/cdn-cgi/trace", 4000).ConfigureAwait(false);
                            sw.Stop();
                            string loc = ParseTraceLoc(trace);
                            AppConfig cfg = _configStore.Get();
                            if (loc.Length == 2 && loc != "RU" && !cfg.excludedCountries.Contains(loc))
                            {
                                _extVpnPort = 10909;
                                _extVpnCountry = loc;
                                _extVpnLatencyMs = (int)Math.Max(1, sw.ElapsedMilliseconds);
                                _gateway.SetVpnHttpPort(10909);
                                _logger.Info("vpn", "Переиспользован запущенный Farvater PC (:10909, " + loc + ", " + _extVpnLatencyMs + " мс)");
                                BeginUi(delegate
                                {
                                    if (_configStore.Get().proxyMode == "vpn")
                                    {
                                        _waitVisible = false;
                                        _initialNavigationDone = true;
                                        LayoutViews();
                                        SendToast("VPN (Farvater PC): " + loc + " · " + _extVpnLatencyMs + " мс", "success");
                                        NavigateTikTok(TikTokUrl);
                                    }
                                    BroadcastState();
                                });
                                return;
                            }
                        }
                    }
                }
                catch { }

                _extVpnPort = 0;
                bool ok = await _vpnManager.ConnectBestAsync().ConfigureAwait(false);
                if (!ok)
                {
                    BeginUi(delegate
                    {
                        SendToast("Не удалось найти живой VPN-узел — попробуй «Обновить» или «Top-5».", "warn");
                        BroadcastState();
                    });
                }
            }
            finally
            {
                _vpnConnectBusy = false;
            }
        }

        private static string ParseTraceLoc(string trace)
        {
            foreach (string line in (trace ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("loc=", StringComparison.OrdinalIgnoreCase)) return line.Substring(4).Trim().ToUpperInvariant();
            }
            return "";
        }

        private void OnVpnNodeConnected(VpnNode node)
        {
            if (node == null) return;
            _extVpnPort = 0;
            _gateway.SetVpnHttpPort(_vpnManager.HttpPort);
            BeginUi(delegate
            {
                if (_configStore.Get().proxyMode == "vpn")
                {
                    _waitVisible = false;
                    LayoutViews();
                    SendToast(string.Format("VPN: {0} ({1}) · {2} мс", node.Country, node.Protocol.ToUpperInvariant(), node.LatencyMs), "success");
                    _logger.Info("tiktok", string.Format("Старт навигации /foryou через VPN {0} ({1}, {2} мс, :{3})", node.Country, node.Protocol, node.LatencyMs, _vpnManager.HttpPort));
                    _initialNavigationDone = true;
                    NavigateTikTok(TikTokUrl);
                }
                BroadcastState();
            });
        }

        private async Task InitTopbarAsync(CoreWebView2Environment env)
        {
            await _topbarView.EnsureCoreWebView2Async(env);
            CoreWebView2 core = _topbarView.CoreWebView2;
            _topbarCore = core;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            AttachAccelerators(_topbarView);
            core.AddWebResourceRequestedFilter(HudOrigin + "/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += ServeHudResource;
            core.WebMessageReceived += HandleHudWebMessage;
            core.Navigate(HudOrigin + "/hud.html?mode=bar");
            _topbarReady = true;
        }

        private async Task EnsureDrawerInitializedAsync()
        {
            if (_drawerReady || _drawerInitializing || _hudEnv == null) return;
            _drawerInitializing = true;
            try
            {
                await _drawerView.EnsureCoreWebView2Async(_hudEnv);
                CoreWebView2 core = _drawerView.CoreWebView2;
                _drawerCore = core;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                AttachAccelerators(_drawerView);
                core.AddWebResourceRequestedFilter(HudOrigin + "/*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += ServeHudResource;
                core.WebMessageReceived += HandleHudWebMessage;
                core.Navigate(HudOrigin + "/hud.html?mode=drawer");
                _drawerReady = true;
                LayoutViews();
                BroadcastState();
            }
            catch (Exception ex) { _logger.Error("drawer", ex.Message); }
            finally { _drawerInitializing = false; }
        }

        private void ServeHudResource(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            try
            {
                string name = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/').ToLowerInvariant();
                string resName = null, ct = "application/octet-stream";
                switch (name)
                {
                    case "hud.html": resName = "ui.hud.html"; ct = "text/html; charset=utf-8"; break;
                    case "hud.css": resName = "ui.hud.css"; ct = "text/css; charset=utf-8"; break;
                    case "hud.js": resName = "ui.hud.js"; ct = "application/javascript; charset=utf-8"; break;
                    case "hud-bridge.js": resName = "ui.hud-bridge.js"; ct = "application/javascript; charset=utf-8"; break;
                    case "icons.js": resName = "ui.icons.js"; ct = "application/javascript; charset=utf-8"; break;
                    case "app-icon.png": resName = "icon.png"; ct = "image/png"; break;
                    case "favicon.ico": resName = "icon.ico"; ct = "image/x-icon"; break;
                }
                CoreWebView2EnvResponse(e, resName, ct);
            }
            catch { }
        }

        private void CoreWebView2EnvResponse(CoreWebView2WebResourceRequestedEventArgs e, string resName, string ct)
        {
            if (resName == null || _hudEnv == null)
            {
                e.Response = _hudEnv.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "Content-Type: text/plain");
                return;
            }
            Stream raw = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName);
            if (raw == null)
            {
                e.Response = _hudEnv.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "Content-Type: text/plain");
                return;
            }
            MemoryStream ms = new MemoryStream();
            raw.CopyTo(ms); raw.Dispose(); ms.Position = 0;
            e.Response = _hudEnv.CreateWebResourceResponse(ms, 200, "OK", "Content-Type: " + ct + "\r\nCache-Control: no-store");
        }

        private async Task InitTikTokAsync(CoreWebView2Environment env)
        {
            await _tiktokView.EnsureCoreWebView2Async(env);
            CoreWebView2 core = _tiktokView.CoreWebView2;
            _tiktokCore = core;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            AttachAccelerators(_tiktokView);
            core.NewWindowRequested += HandleTikTokPopup;
            core.NavigationStarting += delegate { _tiktokLoading = true; BroadcastState(); };
            core.NavigationCompleted += HandleTikTokNavigationCompleted;
            core.DownloadStarting += delegate (object s, CoreWebView2DownloadStartingEventArgs e)
            {
                string fn = Path.GetFileName(e.ResultFilePath ?? "file");
                SendToast("Скачивание: " + fn, "info");
            };

            core.WebMessageReceived += HandleTikTokTelemetryMessage;
            // Load real open-source uBlock Origin Lite (MV3, GPL-3.0) browser extension into WebView2 profile!
            await _extManager.EnsureLoadedAsync(core, _configStore.Get().adBlockEnabled);
            // Inject sleek mod script (immediate ArrowDown/ArrowUp feed scroll, configurable LIVE auto-skip, auto-scroll, theater mode, hotkeys)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildModScript());

            // Russian Accept-Language preference on TikTok pages ONLY (never intercept video CDN chunks!)
            core.AddWebResourceRequestedFilter("https://*.tiktok.com/*", CoreWebView2WebResourceContext.Document);
            core.AddWebResourceRequestedFilter("https://*.tiktok.com/*", CoreWebView2WebResourceContext.Fetch);
            core.AddWebResourceRequestedFilter("https://*.tiktok.com/*", CoreWebView2WebResourceContext.XmlHttpRequest);
            core.WebResourceRequested += delegate (object s, CoreWebView2WebResourceRequestedEventArgs e)
            {
                if (_configStore.Get().preferRussianLanguage && e.Request != null)
                {
                    try { e.Request.Headers.SetHeader("Accept-Language", "ru,ru-KZ;q=0.9,ru-BY;q=0.8,en;q=0.4"); } catch { }
                }
            };
            core.WebResourceResponseReceived += delegate (object s, CoreWebView2WebResourceResponseReceivedEventArgs e)
            {
                string m = _configStore.Get().proxyMode;
                if (m != "proxy" && !(m == "auto" && !_proxyManager.IsUsingDirectFastPath())) return;
                int code = e.Response != null ? e.Response.StatusCode : 0;
                if (code == 502 || code == 503 || code == 504)
                {
                    string u = e.Request != null ? (e.Request.Uri ?? "") : "";
                    if (u.IndexOf("www.tiktok.com", StringComparison.OrdinalIgnoreCase) >= 0 && u.IndexOf("/im/", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        ProxyEntry active = _proxyManager.GetActiveProxy();
                        if (active != null) _proxyManager.ReportFailure(active.Id, "http-" + code, false);
                    }
                }
            };
            _tiktokReady = true;
        }

        private void FocusTikTokFeed()
        {
            if (!_tiktokReady || _tiktokCore == null || _waitVisible || _drawerOpen || IsDisposed) return;
            BeginUi(delegate
            {
                try
                {
                    if (_tiktokView != null && _tiktokView.Visible) _tiktokView.Focus();
                    if (_tiktokCore != null) _tiktokCore.ExecuteScriptAsync("if(window.__ttModV3FocusFeed) window.__ttModV3FocusFeed();");
                }
                catch { }
            });
        }

        private void HandleTikTokTelemetryMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                // Strict origin guard: TikTok web origin may ONLY report skip counter, never invoke host commands!
                string src = (e.Source ?? "").ToLowerInvariant();
                if (!src.StartsWith("https://www.tiktok.com/") && src != "https://www.tiktok.com") return;
                var d = _json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson);
                if (d == null || !d.ContainsKey("type")) return;
                if (Convert.ToString(d["type"]) == "ttmod:skipped")
                {
                    string kind = d.ContainsKey("kind") ? Convert.ToString(d["kind"]) : "live";
                    if (kind == "live")
                    {
                        _skippedLiveCount++;
                        _logger.Info("filter", "Пропущен LIVE-стрим (всего стримов: " + _skippedLiveCount + ")");
                    }
                    else
                    {
                        _skippedAdsCount++;
                        _logger.Info("filter", "Пропущен рекламный ролик (всего рекламы: " + _skippedAdsCount + ")");
                    }
                    BeginUi(delegate
                    {
                        SendToast(kind == "live" ? "Стрим пропущен" : "Реклама пропущена", "info");
                        BroadcastState();
                    });
                }
            }
            catch { }
        }

        private string BuildModScript()
        {
            return @"(function(){
  if (window.__ttModV3) return;
  window.__ttModV3 = { autoScroll:false, adBlock:true, liveMode:'skip', clean:false };
  window.__ttModV3SkippedLive = 0;
  window.__ttModV3SkippedAds = 0;
  const skippedCards = new WeakSet();
  let lastSkipAt = 0;
  let lastArrowAt = 0;
  let scanTimer = null;
  let focusTries = 0;

  const style = document.createElement('style');
  style.id = 'tt-mod-v3-css';
  document.documentElement.appendChild(style);

  window.__ttModV3Apply = function(cfg){
    window.__ttModV3 = Object.assign({ autoScroll:false, adBlock:true, liveMode:'skip', clean:false }, cfg || {});
    let css = 'html, body { color-scheme: dark; overscroll-behavior: contain; scroll-behavior: smooth; }\n';
    css += '[data-e2e=""browse-video""], [data-e2e=""recommend-list-item-container""], [data-e2e=""feed-item""] { scroll-snap-align: start; }\n';
    if (window.__ttModV3.adBlock) {
      css += '[data-e2e=""download-app""], [data-e2e=""promotion-card""], [data-e2e=""ad-badge""], [data-e2e=""sponsored-label""], [data-e2e=""ad-label""], [class*=""DivDownloadApp""], [class*=""DivPromo""], [class*=""DivAdLabel""], [class*=""DivAdWrapper""] { display:none !important; }\n';
    }
    if (window.__ttModV3.liveMode === 'skip' || window.__ttModV3.liveMode === 'hide') {
      css += '[data-e2e=""nav-live""], [data-e2e=""live-card""], [data-e2e=""browse-live""], [data-e2e=""video-live-badge""], [data-e2e=""live-badge""], [data-e2e=""live-tag""], [class*=""DivLiveBanner""], [class*=""LiveBanner""] { display:none !important; }\n';
    }
    if (window.__ttModV3.clean) {
      css += '[data-e2e=""nav-explore""], [data-e2e=""nav-upload""], [class*=""DivFooter""], [class*=""DivDiscover""] { display:none !important; }\n';
    }
    style.textContent = css;
    if (window.__ttModV3.adBlock || window.__ttModV3.liveMode === 'skip') scheduleSkipCheck(80);
    window.__ttModV3FocusFeed();
  };

  window.__ttModV3Step = function(dir){ stepVideo(dir); };

  function isFeedPage(){
    const p = (location.pathname || '').toLowerCase();
    return p === '/' || p.startsWith('/foryou') || p.startsWith('/following') || p.startsWith('/explore');
  }
  function isTypingTarget(el){
    if (!el) return false;
    const tag = (el.tagName || '').toUpperCase();
    if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || el.isContentEditable) return true;
    return false;
  }
  function isInsideScrollableOverlay(el){
    if (!el || !el.closest) return false;
    return Boolean(el.closest('[data-e2e=""comment-list""], [class*=""DivCommentList""], [role=""dialog""]'));
  }
  function feedCards(){
    const found = Array.from(document.querySelectorAll('[data-e2e=""recommend-list-item-container""], [data-e2e=""feed-item""], article'));
    if (found.length > 0) return found;
    return Array.from(document.querySelectorAll('video')).map(v => v.parentElement).filter(Boolean);
  }
  function activeVideo(){
    const vids = Array.from(document.querySelectorAll('video'));
    let best = null, bestScore = 0;
    for (const v of vids) {
      const r = v.getBoundingClientRect();
      const vis = Math.max(0, Math.min(r.bottom, window.innerHeight) - Math.max(r.top, 0));
      if (vis > bestScore) { bestScore = vis; best = v; }
    }
    return best;
  }
  function activeCard(){
    const v = activeVideo();
    if (v && v.closest) {
      const c = v.closest('[data-e2e=""recommend-list-item-container""], [data-e2e=""feed-item""], article');
      if (c) return c;
    }
    const cards = feedCards();
    let best = null, bestVis = 0;
    for (const c of cards) {
      const r = c.getBoundingClientRect();
      const vis = Math.max(0, Math.min(r.bottom, window.innerHeight) - Math.max(r.top, 0));
      if (vis > bestVis && vis > window.innerHeight * 0.3) { bestVis = vis; best = c; }
    }
    return best;
  }

  // Ensures ArrowDown / ArrowUp work immediately on first launch without requiring a manual click/scroll first!
  window.__ttModV3FocusFeed = function(){
    if (!isFeedPage()) return false;
    if (isTypingTarget(document.activeElement)) return false;
    const target = activeCard() || document.querySelector('#main-content-homepage_hot, main, [data-e2e=""feed-container""]');
    if (!target) return false;
    try {
      if (typeof target.hasAttribute === 'function' && !target.hasAttribute('tabindex')) {
        target.setAttribute('tabindex', '-1');
      }
      if (typeof target.focus === 'function') {
        target.focus({ preventScroll: true });
      }
      return true;
    } catch (e) { return false; }
  };

  function bootFocusLoop(){
    if (focusTries >= 12) return;
    focusTries++;
    if (!window.__ttModV3FocusFeed()) {
      setTimeout(bootFocusLoop, 450);
    }
  }
  setTimeout(bootFocusLoop, 300);

  const LIVE_EXACT = /^(live|live now|эфир|прямой эфир|в эфире|смотреть эфир|присоединиться к эфиру|join live|tap to watch live|нажмите, чтобы посмотреть live)$/i;
  const AD_EXACT = /^(реклама|спонсор|спонсорский контент|промо|sponsored|promoted|ad|paid partnership|оплаченное партнерство|оплаченное партнёрство)$/i;

  function checkFiber(node){
    let curNode = node;
    for (let depth = 0; curNode && depth < 6; depth++, curNode = curNode.parentElement) {
      try {
        const keys = Object.keys(curNode);
        for (const k of keys) {
          if (!k.startsWith('__reactProps$') && !k.startsWith('__reactFiber$')) continue;
          const root = curNode[k];
          const stack = [root];
          let seen = 0;
          while (stack.length && seen < 24) {
            seen++;
            const cur = stack.pop();
            if (!cur || typeof cur !== 'object') continue;
            const props = cur.memoizedProps || cur.pendingProps || cur;
            const item = props.item || props.itemInfo || (props.data && props.data.item) || props.aweme || null;
            if (item && typeof item === 'object') {
              const roomId = item.roomId || item.room_id || (item.author && item.author.roomId);
              if (item.isLive === true || item.liveRoom || item.liveRoomInfo || (roomId && String(roomId) !== '0' && props.isLive)) return 'live';
              if (item.isAd === true || item.adAuthorization === true || item.adInfo || item.isECVideo === 1 || (item.commerceInfo && item.commerceInfo.adType)) return 'ad';
            }
            if (cur.return && seen < 12) stack.push(cur.return);
          }
        }
      } catch (e) {}
    }
    return '';
  }

  function detectKind(card){
    if (!card) return '';
    const liveHit = card.querySelector('[data-e2e=""live-card""], [data-e2e=""video-live-badge""], [data-e2e=""live-badge""], [data-e2e=""live-room""], [data-e2e=""live-tag""], [data-e2e=""live-player""], [class*=""LiveBadge""], [class*=""liveBadge""], [class*=""LiveTag""], [class*=""DivLiveRoom""], a[href*=""/live""] [class*=""Badge""], a[href*=""/live""] [class*=""Tag""]');
    if (liveHit) return 'live';
    const adHit = card.querySelector('[data-e2e=""ad-badge""], [data-e2e=""sponsored-label""], [data-e2e=""promotion-card""], [data-e2e=""ad-label""], [data-e2e=""ad-button""], [class*=""AdTag""], [class*=""SponsoredTag""], [class*=""DivAdWrapper""], [class*=""DivSponsored""]');
    if (adHit) return 'ad';
    const badges = card.querySelectorAll('span, div, a, button, p');
    for (let i = 0; i < badges.length && i < 180; i++) {
      const el = badges[i];
      if (el.children.length > 0) continue;
      const t = (el.textContent || '').trim();
      if (!t || t.length > 34) continue;
      if (LIVE_EXACT.test(t)) return 'live';
      if (AD_EXACT.test(t)) return 'ad';
    }
    return checkFiber(card);
  }

  window.__ttModV3CheckSkip = function(){
    if (!isFeedPage()) return '';
    const wantLive = window.__ttModV3.liveMode === 'skip';
    const wantAds = Boolean(window.__ttModV3.adBlock);
    if (!wantLive && !wantAds) return '';
    if (isTypingTarget(document.activeElement)) return '';
    const now = Date.now();
    if (now - lastSkipAt < 650) return '';
    const card = activeCard();
    if (!card || skippedCards.has(card)) return '';
    const kind = detectKind(card);
    if (!kind) return '';
    if (kind === 'live' && !wantLive) return '';
    if (kind === 'ad' && !wantAds) return '';
    skippedCards.add(card);
    lastSkipAt = now;
    try { card.querySelectorAll('video').forEach(v => { v.muted = true; v.pause(); }); } catch (e) {}
    try { card.style.opacity = '0.06'; } catch (e) {}
    if (kind === 'live') window.__ttModV3SkippedLive = (window.__ttModV3SkippedLive || 0) + 1;
    else window.__ttModV3SkippedAds = (window.__ttModV3SkippedAds || 0) + 1;
    try {
      if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage({ type: 'ttmod:skipped', kind: kind, count: kind === 'live' ? window.__ttModV3SkippedLive : window.__ttModV3SkippedAds });
      }
    } catch (e) {}
    stepVideo(1);
    return kind;
  };

  function scheduleSkipCheck(delayMs){
    if (scanTimer) return;
    scanTimer = setTimeout(function(){
      scanTimer = null;
      try { window.__ttModV3CheckSkip(); } catch (e) {}
    }, delayMs || 120);
  }

  try {
    const mo = new MutationObserver(function(){
      if (window.__ttModV3.adBlock || window.__ttModV3.liveMode === 'skip') scheduleSkipCheck(130);
    });
    if (document.documentElement) mo.observe(document.documentElement, { childList: true, subtree: true });
  } catch (e) {}
  setInterval(function(){
    if (window.__ttModV3.adBlock || window.__ttModV3.liveMode === 'skip') window.__ttModV3CheckSkip();
  }, 300);

  function stepVideo(dir){
    const btn = document.querySelector(dir > 0 ? '[data-e2e=""arrow-right""], [data-e2e=""feed-next""]' : '[data-e2e=""arrow-left""], [data-e2e=""feed-prev""]');
    if (btn && typeof btn.click === 'function') {
      btn.click();
      return;
    }
    const cards = feedCards();
    const cur = activeCard();
    if (cards.length > 0 && cur) {
      const idx = cards.indexOf(cur);
      const nextIdx = idx + (dir > 0 ? 1 : -1);
      if (idx >= 0 && nextIdx >= 0 && nextIdx < cards.length) {
        const nextCard = cards[nextIdx];
        if (nextCard && typeof nextCard.scrollIntoView === 'function') {
          nextCard.scrollIntoView({ behavior: 'smooth', block: 'center' });
          try { nextCard.focus({ preventScroll: true }); } catch (e) {}
          return;
        }
      }
    }
    if (typeof window.scrollBy === 'function') {
      window.scrollBy({ top: dir * window.innerHeight * 0.92, behavior: 'smooth' });
    }
  }

  document.addEventListener('ended', function(ev){
    if (!window.__ttModV3.autoScroll) return;
    if (ev.target && ev.target.tagName === 'VIDEO') {
      if (isTypingTarget(document.activeElement)) return;
      stepVideo(1);
    }
  }, true);

  // Capture-phase listener so ArrowDown / ArrowUp work immediately from the very first frame!
  window.addEventListener('keydown', function(ev){
    if (isTypingTarget(document.activeElement) || isInsideScrollableOverlay(ev.target)) return;
    if (ev.ctrlKey || ev.altKey || ev.metaKey) return;
    const k = ev.key;
    if ((k === 'ArrowDown' || k === 'ArrowUp') && isFeedPage()) {
      const now = Date.now();
      if (now - lastArrowAt < 180) { ev.preventDefault(); return; }
      lastArrowAt = now;
      ev.preventDefault();
      stepVideo(k === 'ArrowDown' ? 1 : -1);
      return;
    }
    const kl = (k || '').toLowerCase();
    if (kl === 'j') { ev.preventDefault(); stepVideo(1); }
    else if (kl === 'k') { ev.preventDefault(); stepVideo(-1); }
    else if (kl === ' ') {
      const v = activeVideo();
      if (v) { ev.preventDefault(); if (v.paused) v.play().catch(()=>{}); else v.pause(); }
    } else if (kl === 'm') {
      const v = activeVideo(); if (v) v.muted = !v.muted;
    } else if (kl === 'l') {
      const v = activeVideo();
      const art = v && v.closest ? v.closest('[data-e2e=""recommend-list-item-container""], article, section') : null;
      const likeBtn = art ? art.querySelector('[data-e2e=""like-icon""], [data-e2e=""browse-like-icon""]') : null;
      if (likeBtn) likeBtn.click();
    }
  }, true);
})();";
        }

        private void ApplyCosmeticsLive()
        {
            AppConfig cfg = _configStore.Get();
            _gateway.SetBlockAds(cfg.adBlockEnabled);
            if (!_tiktokReady || _tiktokCore == null) return;
            string payload = _json.Serialize(new { autoScroll = cfg.autoScroll, adBlock = cfg.adBlockEnabled, liveMode = cfg.liveSkipMode, clean = cfg.cleanLayout });
            BeginUi(delegate
            {
                try { _tiktokCore.ExecuteScriptAsync("if(window.__ttModV3Apply) window.__ttModV3Apply(" + payload + ");"); } catch { }
            });
        }

        private void HandleTikTokNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            _tiktokLoading = false;
            if (e.IsSuccess)
            {
                _firstTikTokSuccess = true;
                _waitVisible = false;
                LayoutViews();
                _autoReloadAttempts = 0;
                ApplyCosmeticsLive();
                FocusTikTokFeed();
                ProbeLoadedRegionAsync();
            }
            else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                string m = _configStore.Get().proxyMode;
                if (m == "auto" && _proxyManager.IsUsingDirectFastPath())
                {
                    _proxyManager.ActivateProxyFallback("nav:" + e.WebErrorStatus);
                    SendToast("Прямой доступ недоступен — включаю Top-5 прокси...", "warn");
                }
                else if (m == "proxy" || (m == "auto" && !_proxyManager.IsUsingDirectFastPath()))
                {
                    ProxyEntry active = _proxyManager.GetActiveProxy();
                    if (active != null) _proxyManager.ReportFailure(active.Id, "nav:" + e.WebErrorStatus, e.WebErrorStatus != CoreWebView2WebErrorStatus.Unknown);
                    if (_proxyManager.GetActiveProxy() != null) ScheduleAutoReload();
                    else if (!_firstTikTokSuccess)
                    {
                        _waitVisible = true;
                        LayoutViews();
                        SendToast("Переключаю на свежий non-RU/US прокси...", "warn");
                    }
                }
            }
            BroadcastState();
        }

        private async void ProbeLoadedRegionAsync()
        {
            if (!_tiktokReady || _tiktokCore == null) return;
            try
            {
                await Task.Delay(1200);
                string res = await _tiktokCore.ExecuteScriptAsync(
                    "(function(){try{const el=document.getElementById('__UNIVERSAL_DATA_FOR_REHYDRATION__');if(!el)return null;const d=JSON.parse(el.textContent||'{}');const ac=(d.__DEFAULT_SCOPE__||{})['webapp.app-context']||{};return JSON.stringify({region:ac.region||'',lang:ac.language||''});}catch(e){return null;}})()");
                if (string.IsNullOrEmpty(res) || res == "null") return;
                string inner = _json.Deserialize<string>(res);
                if (string.IsNullOrEmpty(inner)) return;
                var info = _json.Deserialize<Dictionary<string, object>>(inner);
                string reg = info != null && info.ContainsKey("region") ? Convert.ToString(info["region"]) : "";
                string lang = info != null && info.ContainsKey("lang") ? Convert.ToString(info["lang"]) : "";
                if (!string.IsNullOrEmpty(reg))
                {
                    AppConfig cfg = _configStore.Get();
                    bool badReg = reg.Equals("RU", StringComparison.OrdinalIgnoreCase) ||
                                  cfg.excludedCountries.Contains(reg.ToUpperInvariant());
                    _proxyManager.UpdateLiveTikTokRegion(reg, "", lang, "");
                    if (badReg)
                    {
                        if (cfg.proxyMode == "auto" && _proxyManager.IsUsingDirectFastPath())
                        {
                            SendToast("Регион " + reg + " исключён — переключаю на RU/СНГ/EU прокси...", "warn");
                        }
                        else
                        {
                            SendToast("Прокси дал " + reg + " — меняю и обновляю ленту...", "warn");
                            NavigateTikTok(TikTokUrl);
                        }
                    }
                    BroadcastState();
                }
            }
            catch { }
        }

        private async Task SaveCurrentVideoAsync()
        {
            if (_savingVideo || !_tiktokReady || _tiktokCore == null) return;
            _savingVideo = true;
            BroadcastState();
            SendToast("Определяю видео и лучшее качество...", "info");
            try
            {
                string raw = await _tiktokCore.ExecuteScriptAsync(@"(function(){
  try {
    function badUrl(u){
      if (!u || typeof u !== 'string' || !u.startsWith('https://')) return true;
      const l = u.toLowerCase();
      const p = l.split('?')[0];
      if (p.endsWith('.vtt') || p.endsWith('.srt') || p.endsWith('.jpg') || p.endsWith('.jpeg') || p.endsWith('.png') || p.endsWith('.webp') || p.endsWith('.json')) return true;
      if (l.includes('webvtt') || l.includes('subtitle') || l.includes('sub_type=') || l.includes('caption') || l.includes('mime_type=text') || l.includes('mime_type=image') || l.includes('mime_type=audio') || l.includes('audio_mp3') || l.includes('/cla/')) return true;
      return false;
    }
    const vids = Array.from(document.querySelectorAll('video'));
    let best = null, score = 0;
    for (const v of vids) {
      const r = v.getBoundingClientRect();
      const vis = Math.max(0, Math.min(r.bottom, window.innerHeight) - Math.max(r.top, 0)) * Math.max(0, Math.min(r.right, window.innerWidth) - Math.max(r.left, 0));
      if (vis > score) { score = vis; best = v; }
    }
    let videoId = '';
    let author = '';
    let pageUrl = '';
    const candidates = [];
    const seen = new Set();
    function addCand(url, w, h, br, sz, src){
      if (badUrl(url) || seen.has(url)) return;
      seen.add(url);
      candidates.push({ url: url, width: w|0, height: h|0, bitrate: Math.round(Number(br)||0), dataSize: Math.round(Number(sz)||0), source: src });
    }
    // 1. Page URL
    const pathMatch = location.pathname.match(/^\/@([^\/\?#]+)\/(video|photo)\/(\d{10,25})/);
    if (pathMatch) {
      author = pathMatch[1];
      videoId = pathMatch[3];
      pageUrl = 'https://www.tiktok.com/@' + author + '/' + pathMatch[2] + '/' + videoId;
    }
    // 2. Walk up DOM ancestors of active <video> to find card ID, author, links, and React fiber bitrateInfo
    let node = best;
    for (let depth = 0; node && depth < 14; depth++, node = node.parentElement) {
      if (!videoId && node.id) {
        const xm = node.id.match(/(\d{17,22})/);
        if (xm) videoId = xm[1];
      }
      if (!videoId && node.getAttribute) {
        const dv = node.getAttribute('data-video-id') || node.getAttribute('data-item-id') || '';
        if (/^\d{10,25}$/.test(dv)) videoId = dv;
      }
      if ((!videoId || !author) && node.querySelector) {
        const vLink = node.querySelector('a[href*=""/video/""], a[href*=""/photo/""]');
        if (vLink && vLink.href) {
          const m = vLink.href.match(/tiktok\.com\/@([^\/\?#]+)\/(video|photo)\/(\d{10,25})/);
          if (m) {
            if (!author) author = m[1];
            if (!videoId) videoId = m[3];
            if (!pageUrl) pageUrl = 'https://www.tiktok.com/@' + m[1] + '/' + m[2] + '/' + m[3];
          }
        }
        if (!author) {
          const aLink = node.querySelector('a[href^=""/@""]');
          if (aLink) {
            const hm = (aLink.getAttribute('href') || '').match(/^\/@([^\/\?#]+)/);
            if (hm) author = hm[1];
          }
        }
      }
      // React fiber extraction for exact item.video.bitrateInfo (highest quality, no watermark!)
      try {
        const keys = Object.keys(node);
        for (const k of keys) {
          if (!k.startsWith('__reactProps$') && !k.startsWith('__reactFiber$')) continue;
          let obj = node[k];
          const stack = [obj];
          let visited = 0;
          while (stack.length && visited < 40) {
            visited++;
            const cur = stack.pop();
            if (!cur || typeof cur !== 'object') continue;
            const props = cur.memoizedProps || cur.pendingProps || cur;
            const item = props.item || props.itemInfo || (props.data && props.data.item) || props.aweme || null;
            if (item && item.video) {
              if (!videoId && /^\d{10,25}$/.test(String(item.id || ''))) videoId = String(item.id);
              if (!author && item.author && item.author.uniqueId) author = String(item.author.uniqueId);
              const vObj = item.video;
              if (Array.isArray(vObj.bitrateInfo)) {
                for (const bi of vObj.bitrateInfo) {
                  const pa = bi && bi.PlayAddr;
                  if (pa && Array.isArray(pa.UrlList)) {
                    for (const u of pa.UrlList) addCand(u, pa.Width || vObj.width, pa.Height || vObj.height, bi.Bitrate, pa.DataSize, 'bitrateInfo:' + (bi.GearName || ''));
                  }
                }
              }
              if (vObj.playAddr) addCand(vObj.playAddr, vObj.width, vObj.height, vObj.bitrate, 0, 'playAddr');
              if (vObj.PlayAddrStruct && Array.isArray(vObj.PlayAddrStruct.UrlList)) {
                for (const u of vObj.PlayAddrStruct.UrlList) addCand(u, vObj.width, vObj.height, vObj.bitrate, vObj.PlayAddrStruct.DataSize, 'playAddrStruct');
              }
            }
            if (cur.return && visited < 20) stack.push(cur.return);
          }
        }
      } catch (fe) {}
      if (node.getAttribute && (node.getAttribute('data-e2e') === 'recommend-list-item-container' || node.tagName === 'ARTICLE')) break;
    }
    // 3. __UNIVERSAL_DATA_FOR_REHYDRATION__ on /video/<ID> pages
    try {
      const el = document.getElementById('__UNIVERSAL_DATA_FOR_REHYDRATION__');
      if (el) {
        const d = JSON.parse(el.textContent || '{}');
        const det = ((d.__DEFAULT_SCOPE__ || {})['webapp.video-detail'] || {}).itemInfo;
        const item = det && det.itemStruct;
        if (item && (!videoId || String(item.id) === videoId)) {
          if (!videoId && item.id) videoId = String(item.id);
          if (!author && item.author && item.author.uniqueId) author = String(item.author.uniqueId);
          const vObj = item.video || {};
          if (Array.isArray(vObj.bitrateInfo)) {
            for (const bi of vObj.bitrateInfo) {
              const pa = bi && bi.PlayAddr;
              if (pa && Array.isArray(pa.UrlList)) {
                for (const u of pa.UrlList) addCand(u, pa.Width || vObj.width, pa.Height || vObj.height, bi.Bitrate, pa.DataSize, 'rehydration:' + (bi.GearName || ''));
              }
            }
          }
          if (vObj.playAddr) addCand(vObj.playAddr, vObj.width, vObj.height, vObj.bitrate, 0, 'rehydrationPlay');
        }
      }
    } catch (re) {}
    // 4. <video> element direct src (non-blob, non-subtitle)
    if (best) {
      addCand(best.currentSrc, best.videoWidth, best.videoHeight, 0, 0, 'videoElement');
      addCand(best.src, best.videoWidth, best.videoHeight, 0, 0, 'videoSrc');
      const sEl = best.querySelector('source');
      if (sEl) addCand(sEl.src, best.videoWidth, best.videoHeight, 0, 0, 'sourceElement');
    }
    // 5. Strictly-filtered performance resource entries (ONLY video_mp4, NEVER /video/tos/ subtitles!)
    try {
      const entries = performance.getEntriesByType('resource') || [];
      for (let i = entries.length - 1; i >= 0; i--) {
        const n = entries[i].name || '';
        if (badUrl(n)) continue;
        if (n.includes('mime_type=video_mp4') || n.includes('video_mp4')) {
          addCand(n, best ? best.videoWidth : 0, best ? best.videoHeight : 0, 0, entries[i].transferSize || 0, 'perf');
          if (candidates.length >= 16) break;
        }
      }
    } catch (pe) {}
    if (!pageUrl && videoId) pageUrl = 'https://www.tiktok.com/@' + (author || '_') + '/video/' + videoId;
    return JSON.stringify({ videoId: videoId, author: author, pageUrl: pageUrl, ua: navigator.userAgent || '', candidates: candidates });
  } catch (e) { return JSON.stringify({ err: String(e) }); }
})()");
                string inner = string.IsNullOrEmpty(raw) || raw == "null" ? "" : _json.Deserialize<string>(raw);
                var data = string.IsNullOrEmpty(inner) ? null : _json.Deserialize<Dictionary<string, object>>(inner);
                if (data == null || data.ContainsKey("err"))
                {
                    SendToast("Не удалось определить текущее видео.", "warn");
                    return;
                }

                VideoDownloadRequest req = new VideoDownloadRequest
                {
                    VideoId = data.ContainsKey("videoId") ? Convert.ToString(data["videoId"]) : "",
                    Author = data.ContainsKey("author") ? Convert.ToString(data["author"]) : "",
                    PageUrl = data.ContainsKey("pageUrl") ? Convert.ToString(data["pageUrl"]) : "",
                    UserAgent = data.ContainsKey("ua") ? Convert.ToString(data["ua"]) : ""
                };
                if (data.ContainsKey("candidates") && data["candidates"] is object[])
                {
                    foreach (object co in (object[])data["candidates"])
                    {
                        var cd = co as Dictionary<string, object>;
                        if (cd == null) continue;
                        req.Candidates.Add(new VideoCandidate
                        {
                            Url = cd.ContainsKey("url") ? Convert.ToString(cd["url"]) : "",
                            Width = cd.ContainsKey("width") ? Convert.ToInt32(cd["width"]) : 0,
                            Height = cd.ContainsKey("height") ? Convert.ToInt32(cd["height"]) : 0,
                            Bitrate = cd.ContainsKey("bitrate") ? Convert.ToInt64(cd["bitrate"]) : 0,
                            DataSize = cd.ContainsKey("dataSize") ? Convert.ToInt64(cd["dataSize"]) : 0,
                            Source = cd.ContainsKey("source") ? Convert.ToString(cd["source"]) : ""
                        });
                    }
                }

                // Export live WebView2 session cookies for tiktok.com (needed for private/signed TikTok CDN URLs!)
                try
                {
                    var cookies = await _tiktokCore.CookieManager.GetCookiesAsync("https://www.tiktok.com");
                    foreach (var ck in cookies)
                    {
                        long exp = 2147483647L;
                        try
                        {
                            if (!ck.IsSession && ck.Expires != DateTime.MinValue)
                            {
                                exp = (long)(ck.Expires.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                            }
                        }
                        catch { }
                        req.Cookies.Add(new CookieItem
                        {
                            Domain = ck.Domain,
                            Path = ck.Path,
                            Secure = ck.IsSecure,
                            ExpiresUnix = exp,
                            Name = ck.Name,
                            Value = ck.Value
                        });
                    }
                }
                catch { }

                string m = _configStore.Get().proxyMode;
                bool useGw = (m == "vpn" || m == "proxy" || m == "custom" || (m == "auto" && !_proxyManager.IsUsingDirectFastPath()));
                _logger.Info("video", string.Format("Старт загрузки: id={0}, author={1}, candidates={2}, cookies={3}, useGw={4}",
                    req.VideoId, req.Author, req.Candidates.Count, req.Cookies.Count, useGw));

                VideoDownloadResult result = await VideoDownloader.DownloadBestVideoAsync(
                    req, _gateway.Port, useGw, _paths, _logger,
                    delegate (string statusText) { SendToast(statusText, "info"); });
                SendToast(result.BuildToast(), "success");
            }
            catch (Exception ex)
            {
                _logger.Warn("video", ex.Message);
                SendToast("Не удалось сохранить: " + ex.Message, "error");
            }
            finally
            {
                _savingVideo = false;
                BroadcastState();
            }
        }

        private void OnFormResize(object sender, EventArgs e)
        {
            LayoutViews();
            ScheduleSaveBounds();
            // Inspired by TikTok-Now: silence audio automatically when minimized!
            if (_configStore.Get().pauseOnMinimize && _tiktokReady && _tiktokCore != null)
            {
                if (WindowState == FormWindowState.Minimized && !_pausedByMinimize)
                {
                    _mutedBeforeMinimize = _tiktokCore.IsMuted;
                    _tiktokCore.IsMuted = true;
                    _pausedByMinimize = true;
                    try { _tiktokCore.ExecuteScriptAsync("document.querySelectorAll('video').forEach(v=>v.pause());"); } catch { }
                }
                else if (WindowState != FormWindowState.Minimized && _pausedByMinimize)
                {
                    _pausedByMinimize = false;
                    _tiktokCore.IsMuted = _mutedBeforeMinimize;
                }
            }
        }

        private void HandleTikTokPopup(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            Uri u;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out u) && u.Scheme == "https")
            {
                string h = u.Host.ToLowerInvariant();
                if (AllowedPopupHosts.Any(a => h == a || h.EndsWith("." + a)))
                {
                    e.Handled = true;
                    OpenPopup(e.Uri);
                    return;
                }
                e.Handled = true;
                try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
            }
            else e.Handled = true;
        }

        private async void OpenPopup(string url, string title = "Вход — TikTok Mod", int width = 520, int height = 680)
        {
            Form popup = new Form { Text = title, Size = new Size(width, height), StartPosition = FormStartPosition.CenterParent, BackColor = Color.FromArgb(14, 14, 20), Icon = Icon };
            WebView2 wv = new WebView2 { Dock = DockStyle.Fill };
            popup.Controls.Add(wv);
            popup.Show(this);
            try
            {
                await wv.EnsureCoreWebView2Async(_ttEnv);
                wv.CoreWebView2.WindowCloseRequested += delegate { popup.Close(); };
                wv.Source = new Uri(url);
            }
            catch { popup.Close(); }
        }

        private void OnProxySwitched(string fromId, ProxyEntry to, string reason)
        {
            BeginUi(delegate
            {
                if (to != null && _configStore.Get().proxyMode != "vpn")
                {
                    SendToast(string.Format("Прокси: {0} · {1} мс", to.Country, to.LatencyMs), "success");
                    if (!_initialNavigationDone || string.IsNullOrEmpty(fromId))
                    {
                        _waitVisible = false;
                        _initialNavigationDone = true;
                        LayoutViews();
                        _logger.Info("tiktok", string.Format("Старт навигации /foryou через прокси {0} ({1}, {2}мс) [{3}]", to.Id, to.Country, to.LatencyMs, reason ?? "-"));
                        NavigateTikTok(TikTokUrl);
                    }
                }
                BroadcastState();
            });
        }

        private void ScheduleAutoReload()
        {
            long now = ProxyUrlParser.NowMs();
            if (_autoReloadAttempts >= 2 || (now - _lastAutoReloadAt) < 3000) return;
            _autoReloadAttempts++;
            _lastAutoReloadAt = now;
            BeginUi(delegate { try { if (_tiktokCore != null) _tiktokCore.Reload(); } catch { } });
        }

        private void NavigateTikTok(string url)
        {
            if (!_tiktokReady || _tiktokCore == null) return;
            try { _tiktokCore.Navigate(url); } catch { }
        }

        private void HandleNextProxy()
        {
            if (_configStore.Get().proxyMode == "vpn")
            {
                _extVpnPort = 0;
                SendToast("Переключаю VPN на следующий узел...", "info");
                Task uv = Task.Run(delegate { return _vpnManager.SwitchToNextAsync(); });
                BroadcastState();
                return;
            }
            ProxyEntry next = _proxyManager.SwitchToNext("manual");
            if (next != null) { SendToast(string.Format("Прокси: {0} · {1} мс", next.Country, next.LatencyMs), "info"); BroadcastState(); }
            else SendToast("Нет запасных прокси — обновляю с GitHub...", "warn");
        }

        private void ToggleMute()
        {
            if (!_tiktokReady || _tiktokCore == null) return;
            _tiktokCore.IsMuted = !_tiktokCore.IsMuted;
            BroadcastState();
        }

        private void ToggleFullscreen()
        {
            _isFullscreen = !_isFullscreen;
            if (_isFullscreen) { _prevWindowState = WindowState; _prevBounds = Bounds; WindowState = FormWindowState.Maximized; }
            else { WindowState = _prevWindowState; if (WindowState == FormWindowState.Normal) Bounds = _prevBounds; }
            LayoutViews();
        }

        private void SetDrawerOpen(bool open)
        {
            _drawerOpen = open;
            if (open && !_drawerReady) { Task u = EnsureDrawerInitializedAsync(); }
            LayoutViews();
            if (!open) FocusTikTokFeed();
            BroadcastState();
        }

        private void BeginUi(Action act)
        {
            if (IsDisposed) return;
            try { if (InvokeRequired) BeginInvoke(act); else act(); } catch { }
        }

        private void SendHudEvent(string channel, object payload)
        {
            if (IsDisposed) return;
            string msg = _json.Serialize(new Dictionary<string, object> { { "type", "event" }, { "channel", channel }, { "payload", payload } });
            BeginUi(delegate
            {
                if (_topbarReady && _topbarCore != null) { try { _topbarCore.PostWebMessageAsJson(msg); } catch { } }
                if (_drawerReady && _drawerCore != null) { try { _drawerCore.PostWebMessageAsJson(msg); } catch { } }
                if (_waitReady && _waitCore != null && _waitVisible) { try { _waitCore.PostWebMessageAsJson(msg); } catch { } }
            });
        }

        private void SendToast(string text, string kind)
        {
            SendHudEvent("ui:toast", new { text = text, kind = kind ?? "info" });
        }

        private object BuildVpnStatusDto()
        {
            VpnStatusDto st = _vpnManager.GetStatus();
            if (_extVpnPort > 0 && _configStore.Get().proxyMode == "vpn" && !st.connected)
            {
                st.connected = true;
                st.httpPort = _extVpnPort;
                st.activeNode = new VpnNodePublicDto
                {
                    id = "ext-farvater",
                    protocol = "xray",
                    name = "Farvater PC (локальный :10909)",
                    address = "127.0.0.1",
                    port = _extVpnPort,
                    transport = "tcp",
                    security = "tls",
                    country = _extVpnCountry,
                    latencyMs = _extVpnLatencyMs,
                    isActive = true,
                    verified = true
                };
            }
            return st;
        }

        private Dictionary<string, object> BuildFullState()
        {
            ProxySnapshotDto snap = _proxyManager.GetSnapshot();
            return new Dictionary<string, object>
            {
                { "app", new { version = "1.1.0", mode = _paths.Mode, drawerOpen = _drawerOpen, muted = _tiktokReady && _tiktokCore != null && _tiktokCore.IsMuted, savingVideo = _savingVideo, skippedLiveCount = _skippedLiveCount, skippedAdsCount = _skippedAdsCount, farvaterInstalled = File.Exists(GetFarvaterExePath()) } },
                { "adblock", _extManager.GetStatus() },
                { "nav", new { canGoBack = _tiktokReady && _tiktokCore != null && _tiktokCore.CanGoBack, canGoForward = _tiktokReady && _tiktokCore != null && _tiktokCore.CanGoForward, loading = _tiktokLoading } },
                { "proxy", snap },
                { "vpn", BuildVpnStatusDto() },
                { "config", _configStore.Get() }
            };
        }

        private void BroadcastState()
        {
            if (IsDisposed) return;
            Dictionary<string, object> full = BuildFullState();
            SendHudEvent("state:update", full);
            ProxySnapshotDto snap = (ProxySnapshotDto)full["proxy"];
            if (_trayIcon != null && snap != null)
            {
                string st;
                if (snap.mode == "vpn")
                {
                    VpnStatusDto vs = full["vpn"] as VpnStatusDto;
                    st = (vs != null && vs.connected && vs.activeNode != null)
                        ? ("VPN · " + vs.activeNode.country + " · " + vs.activeNode.latencyMs + " мс")
                        : "VPN поиск...";
                }
                else
                {
                    st = snap.activeProxy != null ? (snap.activeProxy.country + " · " + snap.activeProxy.latencyMs + " мс") : (snap.mode == "direct" ? "Прямо" : "Поиск...");
                }
                _trayStatusItem.Text = st;
                string tt = "TikTok Mod v1.1 — " + st;
                _trayIcon.Text = tt.Length > 63 ? tt.Substring(0, 63) : tt;
            }
        }

        private async void HandleHudWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            CoreWebView2 core = sender as CoreWebView2;
            Dictionary<string, object> msg;
            try { msg = _json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson); } catch { return; }
            if (msg == null) return;
            string type = msg.ContainsKey("type") ? Convert.ToString(msg["type"]) : "";
            if (type == "window-drag")
            {
                try { ReleaseCapture(); SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0); } catch { }
                return;
            }
            if (type != "invoke") return;
            object id = msg.ContainsKey("id") ? msg["id"] : 0;
            string ch = msg.ContainsKey("channel") ? Convert.ToString(msg["channel"]) : "";
            object payload = msg.ContainsKey("payload") ? msg["payload"] : null;
            try
            {
                object res = await DispatchAsync(ch, payload);
                string reply = _json.Serialize(new { type = "reply", id = id, ok = true, result = res });
                BeginUi(delegate { if (core != null) { try { core.PostWebMessageAsJson(reply); } catch { } } });
            }
            catch (Exception ex)
            {
                string reply = _json.Serialize(new { type = "reply", id = id, ok = false, error = ex.Message });
                BeginUi(delegate { if (core != null) { try { core.PostWebMessageAsJson(reply); } catch { } } });
            }
        }

        private async Task<object> DispatchAsync(string ch, object payload)
        {
            switch (ch)
            {
                case "app:get-state": return BuildFullState();
                case "app:get-logs": return _logger.GetRecent(150);
                case "app:export-logs":
                    Clipboard.SetText(_logger.ExportText());
                    SendToast("Логи скопированы", "success");
                    return true;
                case "window:action":
                    string wa = Convert.ToString(payload);
                    if (wa == "minimize") WindowState = FormWindowState.Minimized;
                    else if (wa == "maximize") WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                    else if (wa == "close") Close();
                    else if (wa == "toggle-pin") { TopMost = !TopMost; _configStore.Update(c => { c.alwaysOnTop = TopMost; }); BroadcastState(); }
                    else if (wa == "toggle-mute") ToggleMute();
                    return true;
                case "nav:action":
                    if (!_tiktokReady || _tiktokCore == null) return false;
                    string na = Convert.ToString(payload);
                    if (na == "back" && _tiktokCore.CanGoBack) _tiktokCore.GoBack();
                    else if (na == "forward" && _tiktokCore.CanGoForward) _tiktokCore.GoForward();
                    else if (na == "reload") { _autoReloadAttempts = 0; _tiktokCore.Reload(); }
                    else if (na == "home") NavigateTikTok(TikTokUrl);
                    return true;
                case "drawer:toggle":
                    SetDrawerOpen(payload is bool ? (bool)payload : !_drawerOpen);
                    return _drawerOpen;
                case "video:save":
                    await SaveCurrentVideoAsync();
                    return true;
                case "video:step":
                    int dir = 1;
                    try { dir = Convert.ToInt32(payload) >= 0 ? 1 : -1; } catch { }
                    if (_tiktokReady && _tiktokCore != null)
                    {
                        try { await _tiktokCore.ExecuteScriptAsync("if(window.__ttModV3Step) window.__ttModV3Step(" + dir + ");"); } catch { }
                    }
                    return true;
                case "proxy:set-mode":
                    string mode = Convert.ToString(payload);
                    _proxyManager.SetMode(mode);
                    if (mode == "vpn")
                    {
                        if (_vpnManager.IsConnected)
                        {
                            _extVpnPort = 0;
                            _gateway.SetVpnHttpPort(_vpnManager.HttpPort);
                            _waitVisible = false;
                            _initialNavigationDone = true;
                            LayoutViews();
                            NavigateTikTok(TikTokUrl);
                        }
                        else
                        {
                            _waitVisible = true;
                            LayoutViews();
                            SendToast("Подключаю VPN (Farvater / Xray)...", "info");
                            Task uv = EnsureVpnConnectedAsync();
                        }
                    }
                    else if (mode == "direct")
                    {
                        _extVpnPort = 0;
                        if (_vpnManager.IsConnected) _vpnManager.Disconnect();
                        _waitVisible = false;
                        _initialNavigationDone = true;
                        LayoutViews();
                        NavigateTikTok(TikTokUrl);
                    }
                    else
                    {
                        _extVpnPort = 0;
                        if (_vpnManager.IsConnected) _vpnManager.Disconnect();
                        if (_proxyManager.GetActiveProxy() != null || _proxyManager.IsUsingDirectFastPath())
                        {
                            _waitVisible = false;
                            _initialNavigationDone = true;
                            LayoutViews();
                            NavigateTikTok(TikTokUrl);
                        }
                        else
                        {
                            _waitVisible = true;
                            LayoutViews();
                            Task us = _proxyManager.StartAsync();
                        }
                    }
                    BroadcastState();
                    return true;
                case "proxy:next": HandleNextProxy(); return true;
                case "proxy:select":
                    ProxyEntry sel = _proxyManager.SelectProxy(Convert.ToString(payload));
                    if (sel != null) SendToast("Выбран: " + sel.Country + " · " + sel.LatencyMs + " мс", "success");
                    return sel != null;
                case "proxy:ban": _proxyManager.BanAndSwitch(Convert.ToString(payload)); return true;
                case "proxy:refresh":
                    if (_configStore.Get().proxyMode == "vpn")
                    {
                        _extVpnPort = 0;
                        SendToast("Обновляю VPN-узлы (Farvater / GitHub)...", "info");
                        Task uvr = Task.Run(delegate { return _vpnManager.ScanAndVerifyAsync(true); });
                        return true;
                    }
                    Task ur = _proxyManager.RefreshFromGitHubAsync(true);
                    SendToast("Обновляю список прокси с GitHub...", "info");
                    return true;
                case "vpn:select":
                    string nid = Convert.ToString(payload);
                    _extVpnPort = 0;
                    SendToast("Подключаю выбранный VPN-узел...", "info");
                    bool vOk = await _vpnManager.ConnectNodeByIdAsync(nid);
                    return vOk;
                case "vpn:add-link":
                    string vlink = Convert.ToString(payload);
                    VpnNode parsed = VpnLinkParser.ParseLine(vlink, "manual");
                    if (parsed == null || !_vpnManager.AddManualLink(vlink))
                    {
                        SendToast("Неверный формат ссылки (нужен vless://, vmess://, trojan:// или ss://).", "warn");
                        return false;
                    }
                    SendToast("Узел добавлен, подключаюсь...", "info");
                    _extVpnPort = 0;
                    Task uc = Task.Run(delegate { return _vpnManager.ConnectNodeByIdAsync(parsed.Id); });
                    return true;
                case "vpn:open-app":
                    string fvExe = GetFarvaterExePath();
                    if (File.Exists(fvExe))
                    {
                        Process.Start(new ProcessStartInfo(fvExe) { WorkingDirectory = Path.GetDirectoryName(fvExe), UseShellExecute = true });
                        return true;
                    }
                    SendToast("Farvater PC не установлен.", "warn");
                    return false;
                case "proxy:save-custom":
                    ProxyPublicDto st = await _proxyManager.TestAndSaveCustomProxyAsync(Convert.ToString(payload));
                    SendToast("Свой прокси ОК: " + st.country + " · " + st.latencyMs + " мс", "success");
                    _waitVisible = false;
                    _initialNavigationDone = true;
                    LayoutViews();
                    NavigateTikTok(TikTokUrl);
                    return new { ok = true, status = st };
                case "config:update":
                    ApplyConfigPatch(payload as Dictionary<string, object>);
                    return _configStore.Get();
                case "util:open-tiktok-path":
                    string p = Convert.ToString(payload);
                    if (p.StartsWith("/")) NavigateTikTok("https://www.tiktok.com" + p);
                    return true;
                case "adblock:open-settings":
                    string dashUrl = _extManager.GetDashboardUrl();
                    if (!string.IsNullOrEmpty(dashUrl))
                    {
                        OpenPopup(dashUrl, "uBlock Origin Lite — Настройки", 760, 720);
                        return true;
                    }
                    SendToast("uBlock Origin Lite ещё не загружен.", "warn");
                    return false;
                case "util:open-data-folder": Process.Start("explorer.exe", _paths.DataRoot); return true;
                case "util:open-downloads-folder": Process.Start("explorer.exe", VideoDownloader.GetDownloadsDir()); return true;
                case "util:clear-session-data":
                case "util:reset-region":
                    if (_tiktokReady && _tiktokCore != null)
                    {
                        await _tiktokCore.Profile.ClearBrowsingDataAsync();
                        SendToast("Куки и регион сброшены", "success");
                        NavigateTikTok(TikTokUrl);
                    }
                    return true;
            }
            return null;
        }

        private void ApplyConfigPatch(Dictionary<string, object> patch)
        {
            if (patch == null) return;
            bool filterChanged = false;
            _configStore.Update(delegate (AppConfig c)
            {
                if (patch.ContainsKey("feedPreset")) { c.feedPreset = Convert.ToString(patch["feedPreset"]); filterChanged = true; }
                if (patch.ContainsKey("preferredCountry")) { c.preferredCountry = Convert.ToString(patch["preferredCountry"]); filterChanged = true; }
                if (patch.ContainsKey("excludeUS"))
                {
                    c.excludeUS = Convert.ToBoolean(patch["excludeUS"]);
                    if (c.excludeUS && !c.excludedCountries.Contains("US")) c.excludedCountries.Add("US");
                    if (!c.excludeUS) c.excludedCountries.Remove("US");
                    filterChanged = true;
                }
                if (patch.ContainsKey("excludedCountries") && patch["excludedCountries"] is object[])
                {
                    List<string> list = new List<string>();
                    foreach (object o in (object[])patch["excludedCountries"]) list.Add(Convert.ToString(o));
                    c.excludedCountries = list;
                    filterChanged = true;
                }
                if (patch.ContainsKey("preferRussianLanguage")) c.preferRussianLanguage = Convert.ToBoolean(patch["preferRussianLanguage"]);
                if (patch.ContainsKey("autoFailover")) c.autoFailover = Convert.ToBoolean(patch["autoFailover"]);
                if (patch.ContainsKey("stickyCountry")) c.stickyCountry = Convert.ToBoolean(patch["stickyCountry"]);
                if (patch.ContainsKey("alwaysOnTop")) { c.alwaysOnTop = Convert.ToBoolean(patch["alwaysOnTop"]); BeginUi(delegate { TopMost = c.alwaysOnTop; }); }
                if (patch.ContainsKey("minimizeToTray")) c.minimizeToTray = Convert.ToBoolean(patch["minimizeToTray"]);
                if (patch.ContainsKey("startMuted")) c.startMuted = Convert.ToBoolean(patch["startMuted"]);
                if (patch.ContainsKey("autoScroll")) c.autoScroll = Convert.ToBoolean(patch["autoScroll"]);
                if (patch.ContainsKey("adBlockEnabled"))
                {
                    bool en = Convert.ToBoolean(patch["adBlockEnabled"]);
                    c.adBlockEnabled = en;
                    Task uab = Task.Run(async delegate
                    {
                        await _extManager.SetEnabledAsync(en).ConfigureAwait(false);
                        BeginUi(BroadcastState);
                    });
                }
                if (patch.ContainsKey("liveSkipMode"))
                {
                    string lm = Convert.ToString(patch["liveSkipMode"]);
                    if (AppConfig.ValidLiveSkipModes.Contains(lm)) c.liveSkipMode = lm;
                }
                if (patch.ContainsKey("hidePromoAndLive")) c.hidePromoAndLive = Convert.ToBoolean(patch["hidePromoAndLive"]);
                c.hidePromoAndLive = c.adBlockEnabled || c.liveSkipMode != "off";
                if (patch.ContainsKey("cleanLayout")) c.cleanLayout = Convert.ToBoolean(patch["cleanLayout"]);
                if (patch.ContainsKey("pauseOnMinimize")) c.pauseOnMinimize = Convert.ToBoolean(patch["pauseOnMinimize"]);
                if (patch.ContainsKey("hardwareAcceleration")) c.hardwareAcceleration = Convert.ToBoolean(patch["hardwareAcceleration"]);
                if (patch.ContainsKey("theme")) c.theme = Convert.ToString(patch["theme"]);
            });
            ApplyCosmeticsLive();
            if (filterChanged) _proxyManager.ApplyFilterChanges();
            BroadcastState();
        }

        private void ScheduleSaveBounds()
        {
            if (_boundsTimer == null) return;
            _boundsTimer.Stop(); _boundsTimer.Start();
        }

        private void SaveWindowBounds()
        {
            bool max = WindowState == FormWindowState.Maximized;
            Rectangle b = (WindowState == FormWindowState.Normal) ? Bounds : RestoreBounds;
            _configStore.Update(delegate (AppConfig c)
            {
                c.windowBounds = new WindowBoundsConfig { width = b.Width, height = b.Height, x = b.X, y = b.Y, maximized = max };
            });
        }

        private void StartActivateListener()
        {
            _activateThread = new Thread(new ThreadStart(delegate
            {
                while (!_stopActivateLoop)
                {
                    if (_activateEvent.WaitOne(500) && !_stopActivateLoop) BeginUi(ShowFromTray);
                }
            })) { IsBackground = true };
            _activateThread.Start();
        }

        private void MainFormV3_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_isQuitting && _configStore.Get().minimizeToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true; Hide(); return;
            }
            SaveWindowBounds();
        }

        private void MainFormV3_FormClosed(object sender, FormClosedEventArgs e)
        {
            _stopActivateLoop = true;
            try { _activateEvent.Set(); } catch { }
            if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
            try { _vpnManager.Dispose(); } catch { }
            try { _gateway.Dispose(); } catch { }
            try { _proxyManager.Dispose(); } catch { }
        }
    }
}
