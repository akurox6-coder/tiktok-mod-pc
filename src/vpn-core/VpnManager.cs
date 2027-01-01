using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace FarvaterPc
{
    public sealed class VpnManager : IDisposable
    {
        [DllImport("wininet.dll", SetLastError = true)]
        private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);
        private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
        private const int INTERNET_OPTION_REFRESH = 37;

        private const int MaxTcpCandidates = 600;
        private const int BatchProbeSize = 40;
        private const int MaxProbeCandidates = 240;
        private const int MaxVerifiedPool = 15;
        private const int ProbeBasePort = 41500;

        private readonly object _lock = new object();
        private readonly string _dataDir;
        private readonly string _configPath;
        private readonly string _cachePath;
        private readonly Action<string, string, string> _log; // level, scope, msg
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };

        private VpnConfigData _config;
        private List<VpnSource> _sources = new List<VpnSource>();
        private List<VpnNode> _cachedNodes = new List<VpnNode>();
        private List<VpnNode> _verifiedNodes = new List<VpnNode>();
        private VpnNode _activeNode;
        private Process _xrayProc;
        private string _activeConfigFile;
        private bool _connecting;
        private bool _scanning;
        private bool _sysProxyApplied;
        private int _prevProxyEnable;
        private string _prevProxyServer;
        private string _phase = "idle";
        private int _scanTotal;
        private int _scanChecked;
        private int _failoverCount;
        private string _lastError;
        private string _xrayExe;
        private string _xrayVersion = "";
        private Timer _healthTimer;
        private int _healthBusy;
        private int _healthFails;
        private CancellationTokenSource _lifeCts = new CancellationTokenSource();
        private CancellationTokenSource _scanCts;
        private long _sessionSinceMs;
        private long _baseRxBytes;
        private long _baseTxBytes;
        private long _lastSampleRx;
        private long _lastSampleTx;
        private long _lastSampleMs;
        private long _rxBytes;
        private long _txBytes;
        private long _downBps;
        private long _upBps;
        private Timer _trafficTimer;
        private bool _disposed;

        public event Action<VpnStatusDto> StateChanged;
        public event Action<VpnNode> NodeConnected;

        public int SocksPort { get { lock (_lock) { return _config.socksPort; } } }
        public int HttpPort { get { lock (_lock) { return _config.httpPort; } } }
        public bool IsConnected { get { lock (_lock) { return _xrayProc != null && !_xrayProc.HasExited && _activeNode != null; } } }
        public string XrayExePath { get { return _xrayExe; } }

        public VpnManager(string dataDir, string preferredXrayDir, Action<string, string, string> logger)
        {
            _dataDir = dataDir;
            Directory.CreateDirectory(_dataDir);
            _configPath = Path.Combine(_dataDir, "vpn-config.json");
            _cachePath = Path.Combine(_dataDir, "vpn-cache.json");
            _log = logger ?? delegate { };

            _config = LoadConfig();
            _xrayExe = FindXrayExe(preferredXrayDir);
            if (!string.IsNullOrEmpty(_xrayExe))
            {
                _xrayVersion = ReadXrayVersion(_xrayExe);
            }
            RebuildSourcesLocked();
            LoadCache();
        }

        private void Log(string level, string msg)
        {
            try { _log(level, "vpn", msg); } catch { }
        }

        private void RaiseState()
        {
            if (_disposed) return;
            var h = StateChanged;
            if (h != null) { try { h(GetStatus()); } catch { } }
        }

        public static string FindXrayExe(string preferredDir)
        {
            List<string> cands = new List<string>();
            if (!string.IsNullOrEmpty(preferredDir))
            {
                cands.Add(Path.Combine(preferredDir, "xray.exe"));
                cands.Add(Path.Combine(preferredDir, "xray", "xray.exe"));
            }
            string baseDir = AppDomain.CurrentDomain.BaseDirectory ?? "";
            cands.Add(Path.Combine(baseDir, "xray.exe"));
            cands.Add(Path.Combine(baseDir, "xray", "xray.exe"));
            cands.Add(Path.Combine(baseDir, "vendor", "xray", "xray.exe"));
            cands.Add(Path.Combine(exeDir ?? "", "vendor", "xray", "xray.exe"));
            foreach (string c in cands)
            {
                try { if (!string.IsNullOrEmpty(c) && File.Exists(c) && new FileInfo(c).Length > 1024 * 1024) return c; } catch { }
            }
            return null;
        }

        private static string ReadXrayVersion(string exe)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, "version")
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (Process p = Process.Start(psi))
                {
                    string line = p.StandardOutput.ReadLine() ?? "";
                    p.WaitForExit(3000);
                    string[] parts = line.Split(' ');
                    return parts.Length >= 2 ? parts[1] : line.Trim();
                }
            }
            catch { return ""; }
        }

        private VpnConfigData LoadConfig()
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    VpnConfigData d = _json.Deserialize<VpnConfigData>(File.ReadAllText(_configPath));
                    if (d != null)
                    {
                        if (d.socksPort < 1024 || d.socksPort > 65000) d.socksPort = 10908;
                        if (d.httpPort < 1024 || d.httpPort > 65000) d.httpPort = 10909;
                        if (string.IsNullOrEmpty(d.palette)) d.palette = "amber";
                        if (d.excludedCountries == null) d.excludedCountries = new List<string> { "RU", "US", "CN", "IR", "KP", "BY" };
                        if (d.enabledCatalogIds == null) d.enabledCatalogIds = new List<string> { "zieng2-universal", "zieng2-lite", "igareck-black", "rjsxrd-bypass", "rkp-bl", "kfwl-bl", "barry-far-sub1" };
                        else
                        {
                            if (!d.enabledCatalogIds.Contains("zieng2-lite")) d.enabledCatalogIds.Add("zieng2-lite");
                            if (!d.enabledCatalogIds.Contains("igareck-black")) d.enabledCatalogIds.Add("igareck-black");
                        }
                        if (d.customSubUrls == null) d.customSubUrls = new List<string>();
                        if (d.manualLinks == null) d.manualLinks = new List<string>();
                        if (string.IsNullOrEmpty(d.preferredCountry)) d.preferredCountry = "AUTO";
                        return d;
                    }
                }
            }
            catch { }
            return new VpnConfigData();
        }

        public void SaveConfig()
        {
            try
            {
                string txt;
                lock (_lock) { txt = _json.Serialize(_config); }
                string tmp = _configPath + ".tmp";
                File.WriteAllText(tmp, txt, new UTF8Encoding(false));
                if (File.Exists(_configPath)) File.Delete(_configPath);
                File.Move(tmp, _configPath);
            }
            catch { }
        }

        public void UpdateConfig(Action<VpnConfigData> mutator)
        {
            lock (_lock)
            {
                mutator(_config);
                RebuildSourcesLocked();
            }
            SaveConfig();
            RaiseState();
        }

        public void SetPorts(int socksPort, int httpPort)
        {
            lock (_lock)
            {
                _config.socksPort = socksPort;
                _config.httpPort = httpPort;
            }
            SaveConfig();
        }

        private void RebuildSourcesLocked()
        {
            Dictionary<string, VpnSource> prev = _sources.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
            List<VpnSource> list = VpnCatalog.GetBuiltInSources();
            foreach (VpnSource s in list)
            {
                s.Enabled = _config.enabledCatalogIds.Contains(s.Id);
                VpnSource old;
                if (prev.TryGetValue(s.Id, out old)) { s.LastCount = old.LastCount; s.LastError = old.LastError; }
            }
            for (int i = 0; i < _config.customSubUrls.Count; i++)
            {
                string u = (_config.customSubUrls[i] ?? "").Trim();
                if (!u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
                string id = "custom-" + i;
                VpnSource s = new VpnSource
                {
                    Id = id, Title = "Подписка #" + (i + 1), Author = "User", Homepage = u, License = "Custom",
                    Enabled = true, IsCustom = true, Mirrors = new List<string> { u }
                };
                VpnSource old;
                if (prev.TryGetValue(id, out old)) { s.LastCount = old.LastCount; s.LastError = old.LastError; }
                list.Add(s);
            }
            _sources = list;
        }

        private void LoadCache()
        {
            try
            {
                if (!File.Exists(_cachePath)) return;
                var raw = _json.Deserialize<List<VpnNode>>(File.ReadAllText(_cachePath));
                if (raw != null)
                {
                    lock (_lock) { _verifiedNodes = raw.Where(n => n != null && !string.IsNullOrEmpty(n.Address)).Take(MaxVerifiedPool).ToList(); }
                }
            }
            catch { }
        }

        private void SaveCache()
        {
            try
            {
                string txt;
                lock (_lock) { txt = _json.Serialize(_verifiedNodes.Take(MaxVerifiedPool).ToList()); }
                string tmp = _cachePath + ".tmp";
                File.WriteAllText(tmp, txt, new UTF8Encoding(false));
                if (File.Exists(_cachePath)) File.Delete(_cachePath);
                File.Move(tmp, _cachePath);
            }
            catch { }
        }

        public VpnStatusDto GetStatus()
        {
            lock (_lock)
            {
                bool conn = _xrayProc != null && !_xrayProc.HasExited && _activeNode != null;
                var dto = new VpnStatusDto
                {
                    connected = conn,
                    connecting = _connecting,
                    scanning = _scanning,
                    xrayAvailable = !string.IsNullOrEmpty(_xrayExe),
                    xrayVersion = _xrayVersion,
                    socksPort = _config.socksPort,
                    httpPort = _config.httpPort,
                    systemProxyActive = _sysProxyApplied,
                    phase = _phase,
                    scanTotal = _scanTotal,
                    scanChecked = _scanChecked,
                    verifiedCount = _verifiedNodes.Count,
                    cachedCount = _cachedNodes.Count,
                    failoverCount = _failoverCount,
                    lastError = _lastError,
                    exitIp = conn && _activeNode != null ? _activeNode.ExitIp : "",
                    sessionSinceMs = conn ? _sessionSinceMs : 0,
                    rxBytes = conn ? _rxBytes : 0,
                    txBytes = conn ? _txBytes : 0,
                    downBps = conn ? _downBps : 0,
                    upBps = conn ? _upBps : 0,
                    activeNode = conn && _activeNode != null ? ToPublic(_activeNode, true, true) : null,
                    nodes = _verifiedNodes.Select(n => ToPublic(n, _activeNode != null && n.Id == _activeNode.Id && conn, true)).ToList(),
                    sources = _sources.Select(s => new VpnSourceDto
                    {
                        id = s.Id, title = s.Title, author = s.Author, homepage = s.Homepage, license = s.License,
                        enabled = s.Enabled, isCustom = s.IsCustom, url = s.Mirrors.Count > 0 ? s.Mirrors[0] : "",
                        lastCount = s.LastCount, lastError = s.LastError
                    }).ToList(),
                    config = _json.Deserialize<VpnConfigData>(_json.Serialize(_config))
                };
                return dto;
            }
        }

        private static VpnNodePublicDto ToPublic(VpnNode n, bool active, bool verified)
        {
            return new VpnNodePublicDto
            {
                id = n.Id, protocol = n.Protocol, name = n.Name, address = n.Address, port = n.Port,
                transport = n.Transport, security = n.Security,
                country = !string.IsNullOrEmpty(n.Country) ? n.Country : n.CountryHint,
                colo = n.Colo, latencyMs = n.LatencyMs, sourceId = n.SourceId,
                isActive = active, verified = verified
            };
        }

        public bool AddManualLink(string raw)
        {
            VpnNode parsed = VpnLinkParser.ParseLine(raw, "manual");
            if (parsed == null) return false;
            lock (_lock)
            {
                if (!_config.manualLinks.Contains(raw.Trim())) _config.manualLinks.Add(raw.Trim());
                _cachedNodes.RemoveAll(n => n.Id == parsed.Id);
                _cachedNodes.Insert(0, parsed);
            }
            SaveConfig();
            RaiseState();
            return true;
        }

        public void AddCustomSubscription(string url)
        {
            string u = (url ?? "").Trim();
            if (!u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Подписка должна начинаться с https://");
            lock (_lock)
            {
                if (!_config.customSubUrls.Contains(u)) _config.customSubUrls.Add(u);
                RebuildSourcesLocked();
            }
            SaveConfig();
            RaiseState();
        }

        public void RemoveCustomSubscription(string url)
        {
            lock (_lock)
            {
                _config.customSubUrls.RemoveAll(x => string.Equals(x, url, StringComparison.OrdinalIgnoreCase));
                RebuildSourcesLocked();
            }
            SaveConfig();
            RaiseState();
        }

        public void ToggleSource(string sourceId, bool enabled)
        {
            lock (_lock)
            {
                if (enabled) { if (!_config.enabledCatalogIds.Contains(sourceId)) _config.enabledCatalogIds.Add(sourceId); }
                else { _config.enabledCatalogIds.Remove(sourceId); }
                RebuildSourcesLocked();
            }
            SaveConfig();
            RaiseState();
        }

        public void CancelScan()
        {
            CancellationTokenSource cts;
            lock (_lock) { cts = _scanCts; }
            if (cts != null) { try { cts.Cancel(); } catch { } }
            Log("info", "Поиск узлов остановлен.");
            RaiseState();
        }

        private static void ReadInterfaceTotals(out long rx, out long tx)
        {
            rx = 0; tx = 0;
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    IPv4InterfaceStatistics st = ni.GetIPv4Statistics();
                    rx += st.BytesReceived;
                    tx += st.BytesSent;
                }
            }
            catch { }
        }

        private void StartTrafficTimer()
        {
            long rx, tx;
            ReadInterfaceTotals(out rx, out tx);
            lock (_lock)
            {
                _sessionSinceMs = NowMs();
                _baseRxBytes = rx; _baseTxBytes = tx;
                _lastSampleRx = rx; _lastSampleTx = tx;
                _lastSampleMs = _sessionSinceMs;
                _rxBytes = 0; _txBytes = 0; _downBps = 0; _upBps = 0;
            }
            if (_trafficTimer != null) _trafficTimer.Dispose();
            _trafficTimer = new Timer(delegate
            {
                if (_disposed || !IsConnected) return;
                long crx, ctx;
                ReadInterfaceTotals(out crx, out ctx);
                long now = NowMs();
                lock (_lock)
                {
                    double dt = Math.Max(0.2, (now - _lastSampleMs) / 1000.0);
                    _rxBytes = Math.Max(0, crx - _baseRxBytes);
                    _txBytes = Math.Max(0, ctx - _baseTxBytes);
                    _downBps = (long)Math.Max(0, (crx - _lastSampleRx) / dt);
                    _upBps = (long)Math.Max(0, (ctx - _lastSampleTx) / dt);
                    _lastSampleRx = crx; _lastSampleTx = ctx; _lastSampleMs = now;
                }
                RaiseState();
            }, null, 1000, 1500);
        }

        private void StopTrafficTimer()
        {
            try { if (_trafficTimer != null) { _trafficTimer.Dispose(); _trafficTimer = null; } } catch { }
            lock (_lock) { _sessionSinceMs = 0; _rxBytes = 0; _txBytes = 0; _downBps = 0; _upBps = 0; }
        }

        public async Task<int> ScanAndVerifyAsync(bool connectBestWhenReady)
        {
            if (string.IsNullOrEmpty(_xrayExe))
            {
                lock (_lock) { _lastError = "xray.exe не найден."; }
                RaiseState();
                return 0;
            }
            CancellationTokenSource scanCts;
            lock (_lock)
            {
                if (_scanning) return _verifiedNodes.Count;
                _scanning = true;
                _phase = "subscriptions";
                _scanTotal = 0;
                _scanChecked = 0;
                _lastError = null;
                _scanCts = CancellationTokenSource.CreateLinkedTokenSource(_lifeCts.Token);
                scanCts = _scanCts;
            }
            RaiseState();

            CancellationToken ct = scanCts.Token;
            try
            {
                // 1. Fetch all enabled Farvater GitHub subscriptions in parallel
                List<VpnSource> srcs;
                List<string> manual;
                HashSet<string> excluded;
                lock (_lock)
                {
                    srcs = _sources.Where(s => s.Enabled).ToList();
                    manual = new List<string>(_config.manualLinks);
                    excluded = BuildExcludedSetLocked();
                }

                List<VpnNode> all = new List<VpnNode>();
                foreach (string ml in manual)
                {
                    VpnNode mn = VpnLinkParser.ParseLine(ml, "manual");
                    if (mn != null) all.Add(mn);
                }

                Log("info", string.Format("Загрузка {0} подписок (Farvater/GitHub)...", srcs.Count));
                var fetchTasks = srcs.Select(src => Task.Run(async delegate
                {
                    string lastErr = null;
                    foreach (string mirror in src.Mirrors)
                    {
                        try
                        {
                            string txt = await VpnCatalog.FetchMirrorTextAsync(mirror, 10000, ct).ConfigureAwait(false);
                            List<VpnNode> parsed = VpnLinkParser.ParseSubscription(txt, src.Id, 1500);
                            lock (_lock) { src.LastCount = parsed.Count; src.LastError = null; }
                            Log("info", string.Format("Источник {0}: {1} узлов", src.Id, parsed.Count));
                            return parsed;
                        }
                        catch (Exception ex) { lastErr = ex.Message; }
                    }
                    lock (_lock) { src.LastCount = 0; src.LastError = lastErr; }
                    Log("warn", string.Format("Источник {0} недоступен: {1}", src.Id, lastErr));
                    return new List<VpnNode>();
                })).ToList();

                var fetchedLists = await Task.WhenAll(fetchTasks).ConfigureAwait(false);
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (VpnNode n in all) seen.Add(n.Id);
                foreach (var list in fetchedLists)
                {
                    foreach (VpnNode n in list)
                    {
                        if (!string.IsNullOrEmpty(n.CountryHint) && excluded.Contains(n.CountryHint)) continue;
                        if (seen.Add(n.Id)) all.Add(n);
                    }
                }

                // Validate configs, diversify round-robin across ALL sources, and deduplicate by /24 IPv4 subnet!
                var grouped = all
                    .Where(n => XrayConfigBuilder.IsSafeForBatch(n))
                    .GroupBy(n => n.SourceId ?? "")
                    .Select(g => g
                        .OrderByDescending(n => n.SourceId == "manual" ? 100 : 0)
                        .ThenByDescending(n => n.Protocol == "vless" && n.Security == "reality" && n.Transport == "tcp" ? 50 : (n.Protocol == "vless" && n.Security == "reality" ? 40 : (n.Protocol == "vless" ? 25 : (n.Protocol == "trojan" ? 22 : (n.Protocol == "vmess" ? 15 : 10)))))
                        .ThenBy(n => VpnCatalog.GetRegionTier(n.CountryHint))
                        .ToList())
                    .ToList();

                HashSet<string> seenHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                HashSet<string> seenSubnets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                List<VpnNode> stage1Pool = new List<VpnNode>();
                int maxLen = grouped.Count > 0 ? grouped.Max(g => g.Count) : 0;
                for (int round = 0; round < maxLen && stage1Pool.Count < MaxTcpCandidates; round++)
                {
                    foreach (var grp in grouped)
                    {
                        if (round >= grp.Count || stage1Pool.Count >= MaxTcpCandidates) continue;
                        VpnNode n = grp[round];
                        if (!seenHosts.Add(n.Address + ":" + n.Port)) continue;
                        string sn = GetSubnet24(n.Address);
                        if (!string.IsNullOrEmpty(sn) && !seenSubnets.Add(sn)) continue;
                        stage1Pool.Add(n);
                    }
                }
                // Fill remaining capacity with distinct host:port if subnet cap left headroom
                if (stage1Pool.Count < MaxTcpCandidates)
                {
                    for (int round = 0; round < maxLen && stage1Pool.Count < MaxTcpCandidates; round++)
                    {
                        foreach (var grp in grouped)
                        {
                            if (round >= grp.Count || stage1Pool.Count >= MaxTcpCandidates) continue;
                            VpnNode n = grp[round];
                            if (stage1Pool.Count < MaxTcpCandidates && !stage1Pool.Any(x => x.Id == n.Id))
                            {
                                stage1Pool.Add(n);
                            }
                        }
                    }
                }
                lock (_lock)
                {
                    _cachedNodes = all;
                    _phase = "tcp-probe";
                    _scanTotal = stage1Pool.Count;
                    _scanChecked = 0;
                }
                RaiseState();
                Log("info", string.Format("Собрано {0} узлов, TCP-проверка лучших {1} (разбивка по /24)...", all.Count, stage1Pool.Count));

                // 2. Fast parallel TCP pre-filter (48 concurrent, 1500ms)
                ConcurrentBag<VpnNode> tcpAlive = new ConcurrentBag<VpnNode>();
                using (SemaphoreSlim sem = new SemaphoreSlim(48))
                {
                    int done = 0;
                    var tcpTasks = stage1Pool.Select(node => Task.Run(async delegate
                    {
                        await sem.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            int tcpMs = await TcpPingAsync(node.Address, node.Port, 1500, ct).ConfigureAwait(false);
                            if (tcpMs > 0) { node.LatencyMs = tcpMs; tcpAlive.Add(node); }
                        }
                        catch { }
                        finally
                        {
                            int c = Interlocked.Increment(ref done);
                            if (c % 15 == 0 || c == stage1Pool.Count) { lock (_lock) { _scanChecked = c; } RaiseState(); }
                            sem.Release();
                        }
                    })).ToList();
                    await Task.WhenAll(tcpTasks).ConfigureAwait(false);
                }

                // Prefer diverse sources & mid-range EU/CIS latency (avoid packing all slots with <35ms local dead/RU nodes)
                List<VpnNode> candidates = tcpAlive
                    .OrderBy(n => n.SourceId == "manual" ? -1 : (n.SourceId == "zieng2-universal" || n.SourceId == "zieng2-lite" ? 0 : (n.Protocol == "vless" && n.Security == "reality" ? 1 : 2)))
                    .ThenBy(n => n.LatencyMs < 35 ? n.LatencyMs + 180 : n.LatencyMs)
                    .Take(MaxProbeCandidates)
                    .ToList();
                Log("info", string.Format("TCP-живых: {0}, запускаю сквозную Xray-проверку {1} узлов...", tcpAlive.Count, candidates.Count));
                lock (_lock) { _phase = "xray-probe"; _scanTotal = candidates.Count; _scanChecked = 0; }
                RaiseState();

                // 3. Real end-to-end Xray batch verification (SINGLE xray.exe per batch of 40!)
                List<VpnNode> verified = new List<VpnNode>();
                for (int offset = 0; offset < candidates.Count && verified.Count < MaxVerifiedPool; offset += BatchProbeSize)
                {
                    var batch = candidates.Skip(offset).Take(BatchProbeSize).ToList();
                    var okBatch = await ProbeBatchWithXrayAsync(batch, excluded, ct).ConfigureAwait(false);
                    verified.AddRange(okBatch);
                    lock (_lock) { _scanChecked = Math.Min(candidates.Count, offset + batch.Count); }

                    if (verified.Count > 0)
                    {
                        SortVerified(verified);
                        lock (_lock)
                        {
                            _verifiedNodes = verified.Take(MaxVerifiedPool).ToList();
                        }
                        SaveCache();
                        RaiseState();

                        // First-ready: connect IMMEDIATELY without waiting for remaining batches!
                        if (connectBestWhenReady && !IsConnected)
                        {
                            await ConnectNodeAsync(_verifiedNodes[0]).ConfigureAwait(false);
                        }
                    }
                    if (verified.Count >= 5) break; // Plenty of fast verified nodes!
                }

                lock (_lock)
                {
                    _scanning = false;
                    _phase = "idle";
                    if (verified.Count == 0 && _verifiedNodes.Count == 0)
                    {
                        _lastError = "Не найдено рабочих non-RU/US VPN-узлов. Попробуй обновить или добавить подписку.";
                    }
                }
                if (verified.Count > 0)
                {
                    Log("info", string.Format("Готово! Проверено рабочих VPN-узлов: {0}. Лучший: {1} ({2}, {3}мс)",
                        verified.Count, verified[0].Name, verified[0].Country, verified[0].LatencyMs));
                }
                else Log("warn", "Рабочие VPN-узлы в этом прогоне не найдены.");
                RaiseState();
                return verified.Count;
            }
            catch (OperationCanceledException)
            {
                lock (_lock) { _scanning = false; _phase = "idle"; _scanCts = null; }
                RaiseState();
                return _verifiedNodes.Count;
            }
            catch (Exception ex)
            {
                lock (_lock) { _scanning = false; _phase = "idle"; _lastError = ex.Message; _scanCts = null; }
                Log("error", "Ошибка сканирования VPN: " + ex.Message);
                RaiseState();
                return 0;
            }
            finally
            {
                lock (_lock) { _scanCts = null; }
                try { scanCts.Dispose(); } catch { }
            }
        }

        private async Task<List<VpnNode>> ProbeBatchWithXrayAsync(List<VpnNode> batch, HashSet<string> excluded, CancellationToken ct)
        {
            List<KeyValuePair<int, VpnNode>> pairs = new List<KeyValuePair<int, VpnNode>>();
            int portCursor = ProbeBasePort;
            foreach (VpnNode n in batch)
            {
                int p = FindFreeLoopbackPort(ref portCursor);
                pairs.Add(new KeyValuePair<int, VpnNode>(p, n));
            }

            string cfgJson = XrayConfigBuilder.BuildBatchProbeConfig(pairs);
            string cfgFile = Path.Combine(Path.GetTempPath(), "frv_probe_" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(cfgFile, cfgJson, new UTF8Encoding(false));

            Process proc = null;
            List<VpnNode> ok = new List<VpnNode>();
            object sync = new object();
            try
            {
                // Probe batch also sets WorkingDirectory = xrayDir
                proc = Process.Start(new ProcessStartInfo(_xrayExe, "run -config \"" + cfgFile + "\"")
                {
                    WorkingDirectory = Path.GetDirectoryName(_xrayExe) ?? "",
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
                });
                StringBuilder batchErr = new StringBuilder();
                proc.ErrorDataReceived += delegate (object s, DataReceivedEventArgs e) { if (e.Data != null && batchErr.Length < 600) batchErr.AppendLine(e.Data); };
                proc.OutputDataReceived += delegate (object s, DataReceivedEventArgs e) { };
                proc.BeginErrorReadLine();
                proc.BeginOutputReadLine();
                await Task.Delay(650, ct).ConfigureAwait(false);
                if (proc.HasExited)
                {
                    string err = batchErr.ToString().Trim();
                    if (err.Length > 260) err = err.Substring(err.Length - 260);
                    Log("warn", "Xray batch exit: " + err);
                    return ok;
                }

                int filteredGeo = 0;
                int traceOk = 0;
                var tasks = pairs.Select(pair => Task.Run(async delegate
                {
                    int p = pair.Key;
                    VpnNode node = pair.Value.Clone();
                    try
                    {
                        Stopwatch sw = Stopwatch.StartNew();
                        string trace = await HttpGetViaProxyAsync("127.0.0.1", p, "https://www.cloudflare.com/cdn-cgi/trace", 6800).ConfigureAwait(false);
                        sw.Stop();
                        if (string.IsNullOrEmpty(trace)) return;
                        Interlocked.Increment(ref traceOk);

                        string ip = ParseTraceField(trace, "ip");
                        string loc = ParseTraceField(trace, "loc").ToUpperInvariant();
                        string colo = ParseTraceField(trace, "colo");
                        if (loc.Length != 2 || loc == "RU" || excluded.Contains(loc))
                        {
                            Interlocked.Increment(ref filteredGeo);
                            return;
                        }

                        node.Country = loc;
                        node.ExitIp = ip;
                        node.Colo = colo;
                        node.LatencyMs = (int)sw.ElapsedMilliseconds;
                        node.LastCheckedAt = NowMs();
                        node.FailCount = 0;
                        lock (sync) { ok.Add(node); }
                    }
                    catch { }
                })).ToList();

                await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(9500, ct)).ConfigureAwait(false);
                Log("info", string.Format("Батч {0} узлов: ответ={1}, отсеяно RU/US={2}, принято={3}", pairs.Count, traceOk, filteredGeo, ok.Count));
            }
            catch { }
            finally
            {
                try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
                try { if (proc != null) proc.Dispose(); } catch { }
                try { if (File.Exists(cfgFile)) File.Delete(cfgFile); } catch { }
            }
            return ok;
        }

        public async Task<bool> ConnectBestAsync()
        {
            lock (_lock) { _connecting = true; _lastError = null; }
            RaiseState();
            try
            {
                // 1. Re-test cached verified nodes first (fast ~2s startup!)
                List<VpnNode> cached;
                HashSet<string> excluded;
                lock (_lock) { cached = _verifiedNodes.Take(10).ToList(); excluded = BuildExcludedSetLocked(); }
                if (cached.Count > 0)
                {
                    lock (_lock) { _phase = "recheck"; }
                    RaiseState();
                    var alive = await ProbeBatchWithXrayAsync(cached, excluded, _lifeCts.Token).ConfigureAwait(false);
                    if (alive.Count > 0)
                    {
                        SortVerified(alive);
                        lock (_lock) { _verifiedNodes = alive; }
                        SaveCache();
                        return await ConnectNodeAsync(alive[0]).ConfigureAwait(false);
                    }
                }
                // 2. Otherwise scan Farvater GitHub subscriptions fresh!
                int count = await ScanAndVerifyAsync(true).ConfigureAwait(false);
                return count > 0 && IsConnected;
            }
            finally
            {
                lock (_lock) { _connecting = false; if (!_scanning) _phase = "idle"; }
                RaiseState();
            }
        }

        public async Task<bool> ConnectNodeAsync(VpnNode node)
        {
            if (node == null || string.IsNullOrEmpty(_xrayExe)) return false;
            StopXrayOnly();

            int sPort, hPort;
            bool wantSysProxy;
            lock (_lock) { sPort = _config.socksPort; hPort = _config.httpPort; wantSysProxy = _config.systemProxy; }
            if (!IsPortFree(sPort)) { sPort = AllocateEphemeralLoopbackPort(); lock (_lock) { _config.socksPort = sPort; } }
            if (!IsPortFree(hPort) || hPort == sPort) { hPort = AllocateEphemeralLoopbackPort(); lock (_lock) { _config.httpPort = hPort; } }

            string cfgJson = XrayConfigBuilder.BuildSingleConfig(node, sPort, hPort);
            string cfgFile = Path.Combine(_dataDir, "xray-active.json");
            File.WriteAllText(cfgFile, cfgJson, new UTF8Encoding(false));

            try
            {
                string xrayDir = Path.GetDirectoryName(_xrayExe) ?? "";
                ProcessStartInfo psi = new ProcessStartInfo(_xrayExe, "run -config \"" + cfgFile + "\"")
                {
                    WorkingDirectory = xrayDir,
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
                };
                StringBuilder errBuf = new StringBuilder();
                Process p = Process.Start(psi);
                p.OutputDataReceived += delegate (object s, DataReceivedEventArgs e) { if (e.Data != null && errBuf.Length < 1000) errBuf.AppendLine(e.Data); };
                p.ErrorDataReceived += delegate (object s, DataReceivedEventArgs e) { if (e.Data != null && errBuf.Length < 1000) errBuf.AppendLine(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                await Task.Delay(550).ConfigureAwait(false);
                if (p.HasExited)
                {
                    string det = errBuf.ToString().Trim();
                    if (det.Length > 260) det = det.Substring(det.Length - 260);
                    throw new InvalidOperationException("xray.exe завершился: " + (det.Length > 0 ? det : ("exit " + p.ExitCode)));
                }

                // Verify local listener actually responds
                if (!await WaitTcpPortAsync("127.0.0.1", hPort, 2500).ConfigureAwait(false))
                {
                    try { p.Kill(); } catch { }
                    throw new TimeoutException("Локальный порт Xray :" + hPort + " не открылся.");
                }

                lock (_lock)
                {
                    _xrayProc = p;
                    _activeConfigFile = cfgFile;
                    _activeNode = node.Clone();
                    _healthFails = 0;
                    _lastError = null;
                }
                if (wantSysProxy) ApplySystemProxy(true, hPort);
                StartHealthMonitor();
                StartTrafficTimer();
                Log("info", string.Format("Подключено: {0} ({1}, {2}мс) → 127.0.0.1:{3} / :{4}",
                    node.Name, node.Country, node.LatencyMs, sPort, hPort));
                var evt = NodeConnected;
                if (evt != null) { try { evt(node.Clone()); } catch { } }
                RaiseState();
                return true;
            }
            catch (Exception ex)
            {
                lock (_lock) { _lastError = ex.Message; }
                Log("error", "Не удалось запустить Xray: " + ex.Message);
                RaiseState();
                return false;
            }
        }

        public async Task<bool> ConnectNodeByIdAsync(string id)
        {
            VpnNode found;
            lock (_lock) { found = _verifiedNodes.FirstOrDefault(n => n.Id == id) ?? _cachedNodes.FirstOrDefault(n => n.Id == id); }
            if (found == null) return false;
            return await ConnectNodeAsync(found).ConfigureAwait(false);
        }

        public async Task<bool> SwitchToNextAsync()
        {
            List<VpnNode> list;
            string curId;
            lock (_lock)
            {
                list = _verifiedNodes.ToList();
                curId = _activeNode != null ? _activeNode.Id : "";
            }
            VpnNode next = list.FirstOrDefault(n => n.Id != curId);
            if (next != null)
            {
                lock (_lock) { _failoverCount++; }
                return await ConnectNodeAsync(next).ConfigureAwait(false);
            }
            return await ScanAndVerifyAsync(true).ConfigureAwait(false) > 0;
        }

        public void Disconnect()
        {
            StopTrafficTimer();
            StopXrayOnly();
            ApplySystemProxy(false, 0);
            lock (_lock) { _activeNode = null; _phase = "idle"; }
            Log("info", "VPN отключён.");
            RaiseState();
        }

        private void StopXrayOnly()
        {
            Process old;
            lock (_lock) { old = _xrayProc; _xrayProc = null; }
            if (old != null)
            {
                try { if (!old.HasExited) old.Kill(); } catch { }
                try { old.Dispose(); } catch { }
            }
            try { if (!string.IsNullOrEmpty(_activeConfigFile) && File.Exists(_activeConfigFile)) File.Delete(_activeConfigFile); } catch { }
        }

        public void SetSystemProxyEnabled(bool enable)
        {
            int hPort;
            lock (_lock) { _config.systemProxy = enable; hPort = _config.httpPort; }
            SaveConfig();
            if (enable && IsConnected) ApplySystemProxy(true, hPort);
            else if (!enable) ApplySystemProxy(false, 0);
            RaiseState();
        }

        private void ApplySystemProxy(bool enable, int httpPort)
        {
            const string regPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(regPath, true))
                {
                    if (k == null) return;
                    if (enable && !_sysProxyApplied)
                    {
                        _prevProxyEnable = Convert.ToInt32(k.GetValue("ProxyEnable", 0));
                        _prevProxyServer = Convert.ToString(k.GetValue("ProxyServer", ""));
                        k.SetValue("ProxyServer", "127.0.0.1:" + httpPort, RegistryValueKind.String);
                        k.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
                        _sysProxyApplied = true;
                        Log("info", "Системный прокси Windows включён: 127.0.0.1:" + httpPort);
                    }
                    else if (!enable && _sysProxyApplied)
                    {
                        k.SetValue("ProxyEnable", _prevProxyEnable, RegistryValueKind.DWord);
                        if (string.IsNullOrEmpty(_prevProxyServer)) k.DeleteValue("ProxyServer", false);
                        else k.SetValue("ProxyServer", _prevProxyServer, RegistryValueKind.String);
                        _sysProxyApplied = false;
                        Log("info", "Системный прокси Windows восстановлен.");
                    }
                }
                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
            }
            catch (Exception ex) { Log("warn", "Не удалось изменить системный прокси: " + ex.Message); }
        }

        private void StartHealthMonitor()
        {
            if (_healthTimer != null) _healthTimer.Dispose();
            _healthTimer = new Timer(delegate { Task.Run(delegate { return CheckActiveHealthAsync(); }); }, null, 25000, 25000);
        }

        private async Task CheckActiveHealthAsync()
        {
            if (_disposed || !IsConnected) return;
            if (Interlocked.CompareExchange(ref _healthBusy, 1, 0) != 0) return;
            try
            {
                int hPort = HttpPort;
                Stopwatch sw = Stopwatch.StartNew();
                string trace = await HttpGetViaProxyAsync("127.0.0.1", hPort, "https://www.cloudflare.com/cdn-cgi/trace", 5500).ConfigureAwait(false);
                sw.Stop();
                if (!string.IsNullOrEmpty(trace))
                {
                    lock (_lock) { _healthFails = 0; if (_activeNode != null) _activeNode.LatencyMs = (int)sw.ElapsedMilliseconds; }
                    RaiseState();
                    return;
                }
                int fails = Interlocked.Increment(ref _healthFails);
                bool autoRec;
                lock (_lock) { autoRec = _config.autoReconnect; }
                if (fails >= 2 && autoRec)
                {
                    Log("warn", "Активный VPN-узел перестал отвечать — автопереключение...");
                    await SwitchToNextAsync().ConfigureAwait(false);
                }
            }
            catch { }
            finally { Interlocked.Exchange(ref _healthBusy, 0); }
        }

        private void SortVerified(List<VpnNode> list)
        {
            string pref;
            lock (_lock) { pref = _config.preferredCountry; }
            list.Sort(delegate (VpnNode a, VpnNode b)
            {
                double sa = a.LatencyMs + (pref != "AUTO" && a.Country == pref ? -1500 : VpnCatalog.GetRegionTier(a.Country) * 220);
                double sb = b.LatencyMs + (pref != "AUTO" && b.Country == pref ? -1500 : VpnCatalog.GetRegionTier(b.Country) * 220);
                return sa.CompareTo(sb);
            });
        }

        private HashSet<string> BuildExcludedSetLocked()
        {
            HashSet<string> set = new HashSet<string>(_config.excludedCountries ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            if (_config.excludeRU) set.Add("RU");
            if (_config.excludeUS) set.Add("US");
            return set;
        }

        private static async Task<int> TcpPingAsync(string host, int port, int timeoutMs, CancellationToken ct)
        {
            Stopwatch sw = Stopwatch.StartNew();
            using (TcpClient c = new TcpClient())
            {
                var task = c.ConnectAsync(host, port);
                var done = await Task.WhenAny(task, Task.Delay(timeoutMs, ct)).ConfigureAwait(false);
                if (done != task || !c.Connected) return -1;
                sw.Stop();
                return (int)Math.Max(1, sw.ElapsedMilliseconds);
            }
        }

        private static async Task<bool> WaitTcpPortAsync(string host, int port, int timeoutMs)
        {
            long deadline = NowMs() + timeoutMs;
            while (NowMs() < deadline)
            {
                try
                {
                    using (TcpClient c = new TcpClient())
                    {
                        var ar = c.BeginConnect(host, port, null, null);
                        if (ar.AsyncWaitHandle.WaitOne(150, false) && c.Connected) return true;
                    }
                }
                catch { }
                await Task.Delay(120).ConfigureAwait(false);
            }
            return false;
        }

        private static int FindFreeLoopbackPort(ref int startPort)
        {
            for (int i = 0; i < 200; i++)
            {
                int p = startPort++;
                if (startPort > 49000) startPort = ProbeBasePort;
                try
                {
                    TcpListener l = new TcpListener(IPAddress.Loopback, p);
                    l.Start();
                    l.Stop();
                    return p;
                }
                catch { }
            }
            TcpListener ep = new TcpListener(IPAddress.Loopback, 0);
            ep.Start();
            int free = ((IPEndPoint)ep.LocalEndpoint).Port;
            ep.Stop();
            return free;
        }

        public static async Task<string> HttpGetViaProxyAsync(string proxyHost, int proxyPort, string url, int timeoutMs)
        {
            return await Task.Run(delegate
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Proxy = new WebProxy(proxyHost, proxyPort);
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.UserAgent = "FarvaterPC/1.0";
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return sr.ReadToEnd();
                }
            }).ConfigureAwait(false);
        }

        private static string ParseTraceField(string trace, string key)
        {
            string prefix = key + "=";
            foreach (string line in (trace ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return line.Substring(prefix.Length).Trim();
            }
            return "";
        }

        private static bool IsPortFree(int port)
        {
            if (port < 1024 || port > 65000) return false;
            try
            {
                TcpListener l = new TcpListener(IPAddress.Loopback, port);
                l.Start();
                l.Stop();
                return true;
            }
            catch { return false; }
        }

        private static int AllocateEphemeralLoopbackPort()
        {
            TcpListener ep = new TcpListener(IPAddress.Loopback, 0);
            ep.Start();
            int free = ((IPEndPoint)ep.LocalEndpoint).Port;
            ep.Stop();
            return free;
        }

        private static string GetSubnet24(string host)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(host ?? "", out ip) || ip.AddressFamily != AddressFamily.InterNetwork) return "";
            byte[] b = ip.GetAddressBytes();
            return b[0] + "." + b[1] + "." + b[2];
        }

        private static long NowMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _lifeCts.Cancel(); } catch { }
            try { if (_healthTimer != null) _healthTimer.Dispose(); } catch { }
            StopTrafficTimer();
            Disconnect();
        }
    }
}
