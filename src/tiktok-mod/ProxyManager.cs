using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TikTokMod
{
    public sealed class ProxyManager : IDisposable
    {
        private sealed class CooldownEntry
        {
            public long UntilMs;
            public int Strikes;
            public string Reason;
        }

        private const int MaxReserve = 30;
        private const int MaxTcpCandidates = 1200;
        private const int TcpConcurrency = 96;
        private const int TcpTimeoutMs = 1300;
        private const int Stage1Concurrency = 36; // Only TCP-alive proxies enter TLS, keeping ISP uplink crisp
        private const int Stage2Concurrency = 12;
        private const int FailureThreshold = 4; // Gentler threshold so video bursts don't drop healthy proxies
        private const long FailureWindowMs = 25000;
        private const int SlowLatencyMs = 5500;
        private const long CooldownBaseMs = 3 * 60 * 1000;
        private const long CooldownMaxMs = 60 * 60 * 1000;

        private readonly object _lock = new object();
        private readonly ConfigStore _configStore;
        private readonly string _cacheFile;
        private readonly AppLogger _logger;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        private List<ProxyEntry> _top = new List<ProxyEntry>();
        private List<ProxyEntry> _reserve = new List<ProxyEntry>();
        private string _activeId;
        private ProxyPublicDto _customStatus;
        private List<SourceStatDto> _sources = new List<SourceStatDto>();
        private TraceInfo _directIdentity = new TraceInfo();
        private DirectTikTokInfo _directTikTok = new DirectTikTokInfo();
        private bool _smartUsingDirect = false; // Strict proxy-first: NEVER touch TikTok on real RU IP before verifying!

        private readonly Dictionary<string, CooldownEntry> _cooldowns = new Dictionary<string, CooldownEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<long>> _failureTs = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);

        private int _failoverCount;
        private long? _lastSwitchAt;
        private string _lastSwitchReason;
        private long? _lastRefreshAt;
        private string _lastError;

        private bool _scanning;
        private ScanProgressDto _scanProgress = new ScanProgressDto();
        private CancellationTokenSource _scanCts;
        private CancellationTokenSource _lifeCts = new CancellationTokenSource();
        private System.Threading.Timer _healthTimer;
        private System.Threading.Timer _refreshTimer;
        private int _healthBusy;
        private int _activeHealthFails;
        private bool _disposed;

        private int _activeTunnels;
        private long _totalTunnels;
        private long _bytesUp;
        private long _bytesDown;
        private int _gatewayPort;

        public event Action<ProxySnapshotDto> StateChanged;
        public event Action<string, ProxyEntry, string> Switched;

        public ProxyManager(ConfigStore configStore, string cacheFile, AppLogger logger)
        {
            _configStore = configStore;
            _cacheFile = cacheFile;
            _logger = logger;
        }

        private void RaiseState()
        {
            if (_disposed) return;
            Action<ProxySnapshotDto> h = StateChanged;
            if (h != null)
            {
                try { h(GetSnapshot()); } catch { }
            }
        }

        private void RaiseSwitched(string fromId, ProxyEntry to, string reason)
        {
            if (_disposed || to == null) return;
            Action<string, ProxyEntry, string> h = Switched;
            if (h != null)
            {
                try { h(fromId, to.Clone(), reason); } catch { }
            }
        }

        private void LoadCache()
        {
            if (string.IsNullOrEmpty(_cacheFile) || !File.Exists(_cacheFile)) return;
            try
            {
                ProxyCacheData raw = _json.Deserialize<ProxyCacheData>(File.ReadAllText(_cacheFile));
                if (raw == null) return;
                HashSet<string> excluded = new HashSet<string>(_configStore.Get().excludedCountries, StringComparer.OrdinalIgnoreCase);

                lock (_lock)
                {
                    _top = FilterValidCache(raw.top, excluded);
                    _reserve = FilterValidCache(raw.reserve, excluded);
                    _lastRefreshAt = raw.lastRefreshAt;
                    if (!string.IsNullOrEmpty(raw.activeId) && _top.Any(p => p.Id == raw.activeId))
                    {
                        _activeId = raw.activeId;
                    }
                    else if (_top.Count > 0)
                    {
                        _activeId = _top[0].Id;
                    }
                }
                _logger.Info("proxy-pool", string.Format("Загружен кэш: Top={0}, Reserve={1}", _top.Count, _reserve.Count));
            }
            catch { }
        }

        private static List<ProxyEntry> FilterValidCache(List<ProxyEntry> list, HashSet<string> excluded)
        {
            List<ProxyEntry> res = new List<ProxyEntry>();
            if (list == null) return res;
            foreach (ProxyEntry p in list)
            {
                if (p == null || string.IsNullOrEmpty(p.Host) || p.Port < 1 || string.IsNullOrEmpty(p.Protocol)) continue;
                if (string.IsNullOrEmpty(p.Country)) continue;
                string cc = p.Country.ToUpperInvariant();
                if (excluded.Contains(cc)) continue;
                p.Country = cc;
                p.Id = ProxyEntry.MakeId(p.Protocol, p.Host, p.Port);
                if (p.Sources == null) p.Sources = new List<string>();
                res.Add(p);
            }
            return res;
        }

        private void SaveCache()
        {
            if (string.IsNullOrEmpty(_cacheFile)) return;
            try
            {
                ProxyCacheData data;
                bool emptyPool;
                lock (_lock)
                {
                    emptyPool = _top.Count == 0 && _reserve.Count == 0;
                    data = new ProxyCacheData
                    {
                        updatedAt = ProxyUrlParser.NowMs(),
                        lastRefreshAt = _lastRefreshAt,
                        activeId = _activeId,
                        top = _top.Select(p => SanitizeForCache(p)).ToList(),
                        reserve = _reserve.Select(p => SanitizeForCache(p)).ToList()
                    };
                }
                // Never clobber an existing verified proxy cache with an empty snapshot (e.g. cancelled scan / VPN switch).
                if (emptyPool && File.Exists(_cacheFile)) return;
                AppPaths.WriteTextAtomic(_cacheFile, _json.Serialize(data));
            }
            catch (Exception ex)
            {
                _logger.Warn("proxy-pool", "Не удалось сохранить кэш: " + ex.Message);
            }
        }

        private static ProxyEntry SanitizeForCache(ProxyEntry p)
        {
            ProxyEntry c = p.Clone();
            c.Username = null;
            c.Password = null;
            return c;
        }

        public bool IsUsingDirectFastPath()
        {
            AppConfig cfg = _configStore.Get();
            if (cfg.proxyMode == "direct") return true;
            if (cfg.proxyMode != "auto") return false;
            lock (_lock) { return _smartUsingDirect; }
        }

        public void ActivateProxyFallback(string reason)
        {
            AppConfig cfg = _configStore.Get();
            if (cfg.proxyMode != "auto") return;
            bool flipped = false;
            bool hasActive;
            lock (_lock)
            {
                if (_smartUsingDirect)
                {
                    _smartUsingDirect = false;
                    flipped = true;
                }
                hasActive = !string.IsNullOrEmpty(_activeId) && _top.Any(p => p.Id == _activeId);
            }
            if (flipped)
            {
                _logger.Warn("proxy-pool", "Прямой маршрут не подходит (" + reason + ") — включаю фоновый пул Top-5 с GitHub");
                RaiseState();
                if (!hasActive && !IsScanning())
                {
                    Task.Run(delegate { return RefreshFromGitHubAsync(true); });
                }
            }
        }

        public ProxyEntry GetActiveProxy()
        {
            AppConfig cfg = _configStore.Get();
            if (cfg.proxyMode == "direct" || cfg.proxyMode == "vpn") return null;
            if (cfg.proxyMode == "auto" && IsUsingDirectFastPath()) return null;
            if (cfg.proxyMode == "custom") return ProxyUrlParser.Parse(cfg.customProxy, "socks5");

            lock (_lock)
            {
                if (string.IsNullOrEmpty(_activeId)) return null;
                ProxyEntry found = _top.FirstOrDefault(p => p.Id == _activeId);
                if (found == null) found = _reserve.FirstOrDefault(p => p.Id == _activeId);
                return found != null ? found.Clone() : null;
            }
        }

        public List<ProxyEntry> GetCandidatesForTunnel(HashSet<string> skipIds)
        {
            AppConfig cfg = _configStore.Get();
            List<ProxyEntry> list = new List<ProxyEntry>();
            if (cfg.proxyMode == "direct" || (cfg.proxyMode == "auto" && IsUsingDirectFastPath())) return list;
            if (cfg.proxyMode == "custom")
            {
                ProxyEntry cp = ProxyUrlParser.Parse(cfg.customProxy, "socks5");
                if (cp != null) list.Add(cp);
                return list;
            }

            long now = ProxyUrlParser.NowMs();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
            {
                Action<ProxyEntry> add = delegate (ProxyEntry p)
                {
                    if (p == null || seen.Contains(p.Id) || (skipIds != null && skipIds.Contains(p.Id))) return;
                    CooldownEntry cd;
                    if (_cooldowns.TryGetValue(p.Id, out cd) && cd.UntilMs > now) return;
                    seen.Add(p.Id);
                    list.Add(p.Clone());
                };

                ProxyEntry active = !string.IsNullOrEmpty(_activeId)
                    ? (_top.FirstOrDefault(p => p.Id == _activeId) ?? _reserve.FirstOrDefault(p => p.Id == _activeId))
                    : null;
                add(active);

                string prefCountry = cfg.preferredCountry != "AUTO"
                    ? cfg.preferredCountry
                    : (cfg.stickyCountry && active != null ? active.Country : null);

                if (!string.IsNullOrEmpty(prefCountry))
                {
                    foreach (ProxyEntry p in _top) if (p.Country == prefCountry) add(p);
                }
                foreach (ProxyEntry p in _top) add(p);
                foreach (ProxyEntry p in _reserve) add(p);

                if (list.Count == 0)
                {
                    foreach (ProxyEntry p in _top.Concat(_reserve))
                    {
                        if (!seen.Contains(p.Id) && (skipIds == null || !skipIds.Contains(p.Id)))
                        {
                            seen.Add(p.Id);
                            list.Add(p.Clone());
                        }
                    }
                }
            }
            return list;
        }

        public ProxySnapshotDto GetSnapshot()
        {
            AppConfig cfg = _configStore.Get();
            long now = ProxyUrlParser.NowMs();
            lock (_lock)
            {
                ProxyPublicDto activeDto = null;
                if (cfg.proxyMode == "custom")
                {
                    ProxyEntry cp = ProxyUrlParser.Parse(cfg.customProxy, "socks5");
                    if (cp != null)
                    {
                        activeDto = new ProxyPublicDto
                        {
                            id = cp.Id, protocol = cp.Protocol, host = cp.Host, port = cp.Port,
                            country = _customStatus != null ? _customStatus.country : "??",
                            exitIp = _customStatus != null ? _customStatus.exitIp : null,
                            latencyMs = _customStatus != null ? _customStatus.latencyMs : null,
                            isActive = true, isCustom = true,
                            hasAuth = !string.IsNullOrEmpty(cp.Username) || !string.IsNullOrEmpty(cp.Password)
                        };
                    }
                }
                else if ((cfg.proxyMode == "proxy" || (cfg.proxyMode == "auto" && !_smartUsingDirect)) && !string.IsNullOrEmpty(_activeId))
                {
                    ProxyEntry ap = _top.FirstOrDefault(p => p.Id == _activeId) ?? _reserve.FirstOrDefault(p => p.Id == _activeId);
                    if (ap != null) activeDto = ToPublic(ap, true);
                }

                int cdCount = _cooldowns.Values.Count(c => c.UntilMs > now);
                Dictionary<string, object> sp = new Dictionary<string, object>
                {
                    { "phase", _scanProgress.phase },
                    { "checked", _scanProgress.checkedCount },
                    { "total", _scanProgress.total },
                    { "stage1Passed", _scanProgress.stage1Passed },
                    { "verified", _scanProgress.verified },
                    { "sourceLoaded", _scanProgress.sourceLoaded }
                };

                bool usingFastDirect = cfg.proxyMode == "direct" || (cfg.proxyMode == "auto" && _smartUsingDirect);
                return new ProxySnapshotDto
                {
                    mode = cfg.proxyMode,
                    usingDirectFastPath = usingFastDirect,
                    gatewayPort = _gatewayPort,
                    ready = usingFastDirect || activeDto != null,
                    activeProxy = activeDto,
                    top = _top.Select(p => ToPublic(p, p.Id == _activeId)).ToList(),
                    reserveCount = _reserve.Count,
                    cooldownCount = cdCount,
                    failoverCount = _failoverCount,
                    lastSwitchAt = _lastSwitchAt,
                    lastSwitchReason = _lastSwitchReason,
                    lastRefreshAt = _lastRefreshAt,
                    lastError = _lastError,
                    scanning = _scanning,
                    scanProgress = sp,
                    sources = new List<SourceStatDto>(_sources),
                    stats = new GatewayStatsDto
                    {
                        activeTunnels = Interlocked.CompareExchange(ref _activeTunnels, 0, 0),
                        totalTunnels = Interlocked.Read(ref _totalTunnels),
                        bytesUp = Interlocked.Read(ref _bytesUp),
                        bytesDown = Interlocked.Read(ref _bytesDown)
                    },
                    directCountry = _directIdentity.Loc,
                    directTikTokRegion = _directTikTok.Region,
                    directTikTokCity = _directTikTok.City,
                    directTikTokKbps = _directTikTok.Kbps > 0 ? (int?)_directTikTok.Kbps : null,
                    directTikTokHealthy = _directTikTok.Healthy,
                    directLatestVideoDate = _directTikTok.LatestVideoDate
                };
            }
        }

        private static ProxyPublicDto ToPublic(ProxyEntry p, bool isActive)
        {
            return new ProxyPublicDto
            {
                id = p.Id,
                protocol = p.Protocol,
                host = p.Host,
                port = p.Port,
                country = p.Country ?? "??",
                countryName = p.CountryName ?? p.Country ?? "Unknown",
                city = p.City,
                exitIp = p.ExitIp,
                tiktokRegion = p.TikTokRegion,
                tiktokCity = p.TikTokCity,
                tiktokLang = p.TikTokLang,
                latestVideoDate = p.LatestVideoDate,
                throughputKbps = p.ThroughputKbps > 0 ? (int?)p.ThroughputKbps : null,
                regionTier = p.RegionTier > 0 ? p.RegionTier : ProxySources.GetRegionTier(p.TikTokRegion ?? p.Country),
                latencyMs = p.LatencyMs > 0 ? (int?)p.LatencyMs : null,
                isActive = isActive
            };
        }

        private List<ProxyEntry> SortPoolLocked(IEnumerable<ProxyEntry> entries, AppConfig cfg)
        {
            string pref = cfg.preferredCountry != "AUTO" ? cfg.preferredCountry : null;
            string preset = string.IsNullOrEmpty(cfg.feedPreset) ? "ru-global" : cfg.feedPreset;
            List<ProxyEntry> sorted = entries.OrderBy(p =>
            {
                string reg = !string.IsNullOrEmpty(p.TikTokRegion) ? p.TikTokRegion : p.Country;
                int tier = ProxySources.GetRegionTier(reg);
                double score = p.LatencyMs;
                if (pref != null && reg == pref) score -= 2600;
                else if (preset == "cis-baltic") score += (tier == 1 ? -2100 : tier == 2 ? -400 : 1800);
                else if (preset == "ru-global") score += (tier == 1 ? -1700 : tier == 2 ? -1050 : 1300);
                else if (preset == "eu-fast") score += (tier == 2 ? -1250 : tier == 1 ? -750 : 1200);
                if (p.LatencyMs > 3200) score += 1500;
                else if (p.LatencyMs > 2200) score += 600;
                if (p.ThroughputKbps >= 150) score -= 350;
                else if (p.ThroughputKbps >= 60) score -= 140;
                return score;
            }).ToList();
            HashSet<string> seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> seenIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> seenSubnets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<ProxyEntry> result = new List<ProxyEntry>();

            foreach (ProxyEntry p in sorted)
            {
                if (p == null || string.IsNullOrEmpty(p.Id) || !seenIds.Add(p.Id)) continue;
                if (!string.IsNullOrEmpty(p.ExitIp))
                {
                    if (seenIps.Contains(p.ExitIp) && result.Count < cfg.topPoolSize) continue;
                    string subnet = GetSubnet24(p.ExitIp);
                    if (!string.IsNullOrEmpty(subnet) && seenSubnets.Contains(subnet) && result.Count < cfg.topPoolSize) continue;
                    seenIps.Add(p.ExitIp);
                    if (!string.IsNullOrEmpty(subnet)) seenSubnets.Add(subnet);
                }
                result.Add(p);
            }
            return result;
        }

        private static string GetSubnet24(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return "";
            string[] parts = ip.Split('.');
            if (parts.Length == 4) return parts[0] + "." + parts[1] + "." + parts[2];
            return "";
        }

        private void RebalanceLocked(AppConfig cfg)
        {
            HashSet<string> excluded = new HashSet<string>(cfg.excludedCountries, StringComparer.OrdinalIgnoreCase);
            long now = ProxyUrlParser.NowMs();
            List<ProxyEntry> healthy = new List<ProxyEntry>();
            foreach (ProxyEntry p in _top.Concat(_reserve))
            {
                if (p == null || excluded.Contains(p.Country ?? "")) continue;
                CooldownEntry cd;
                if (_cooldowns.TryGetValue(p.Id, out cd) && cd.UntilMs > now) continue;
                healthy.Add(p);
            }
            List<ProxyEntry> ranked = SortPoolLocked(healthy, cfg);
            _top = ranked.Take(cfg.topPoolSize).ToList();
            _reserve = ranked.Skip(cfg.topPoolSize).Take(MaxReserve).ToList();
        }

        private void BanLocked(string proxyId, string reason, bool permanent)
        {
            CooldownEntry prev;
            int strikes = _cooldowns.TryGetValue(proxyId, out prev) ? prev.Strikes + 1 : 1;
            long dur = permanent
                ? CooldownMaxMs
                : Math.Min(CooldownMaxMs, (long)(CooldownBaseMs * Math.Pow(2, Math.Min(strikes - 1, 4))));
            _cooldowns[proxyId] = new CooldownEntry { UntilMs = ProxyUrlParser.NowMs() + dur, Strikes = strikes, Reason = reason };
            _top.RemoveAll(p => p.Id == proxyId);
            _reserve.RemoveAll(p => p.Id == proxyId);
            _logger.Warn("proxy-pool", string.Format("Прокси {0} в охлаждение ({1}м): {2}", proxyId, Math.Max(1, dur / 60000), reason));
        }

        private ProxyEntry PromoteNext(string reason, string excludeId, string prevCountry)
        {
            AppConfig cfg = _configStore.Get();
            ProxyEntry chosen = null;
            string prevId;
            bool needRefresh = false;

            lock (_lock)
            {
                prevId = _activeId;
                ProxyEntry prevEntry = _top.FirstOrDefault(p => p.Id == prevId);
                string stickyCountry = prevCountry ?? (prevEntry != null ? prevEntry.Country : null);

                RebalanceLocked(cfg);

                string targetCountry = cfg.preferredCountry != "AUTO"
                    ? cfg.preferredCountry
                    : (cfg.stickyCountry ? stickyCountry : null);

                if (!string.IsNullOrEmpty(targetCountry))
                {
                    chosen = _top.FirstOrDefault(p => p.Id != excludeId && p.Id != prevId && p.Country == targetCountry);
                }
                if (chosen == null) chosen = _top.FirstOrDefault(p => p.Id != excludeId && p.Id != prevId);
                if (chosen == null) chosen = _reserve.FirstOrDefault(p => p.Id != excludeId && p.Id != prevId);
                if (chosen == null && _top.Count > 0 && _top[0].Id != excludeId) chosen = _top[0];

                if (chosen != null)
                {
                    _activeId = chosen.Id;
                    if (!_top.Any(p => p.Id == chosen.Id))
                    {
                        _top.Insert(0, chosen);
                        _reserve.RemoveAll(p => p.Id == chosen.Id);
                    }
                    if (!string.IsNullOrEmpty(prevId) && prevId != chosen.Id)
                    {
                        _failoverCount++;
                        _lastSwitchAt = ProxyUrlParser.NowMs();
                        _lastSwitchReason = reason;
                    }
                    else if (string.IsNullOrEmpty(prevId))
                    {
                        _lastSwitchAt = ProxyUrlParser.NowMs();
                        _lastSwitchReason = reason;
                    }
                    chosen = chosen.Clone();
                }
                else
                {
                    _activeId = null;
                    needRefresh = !_scanning;
                }
            }

            if (chosen != null)
            {
                _logger.Info("failover", string.Format("Переключено: {0} -> {1} ({2}, {3}мс) [{4}]", prevId ?? "none", chosen.Id, chosen.Country, chosen.LatencyMs, reason));
                SaveCache();
                RaiseSwitched(prevId, chosen, reason);
                RaiseState();
                return chosen;
            }

            RaiseState();
            if (needRefresh)
            {
                Task.Run(delegate { return RefreshFromGitHubAsync(true); });
            }
            return null;
        }

        private bool IsProxyPoolActive(AppConfig cfg)
        {
            if (cfg.proxyMode == "proxy") return true;
            if (cfg.proxyMode == "auto") { lock (_lock) { return !_smartUsingDirect; } }
            return false;
        }

        public void ReportFailure(string proxyId, string reason, bool immediate)
        {
            AppConfig cfg = _configStore.Get();
            if (!IsProxyPoolActive(cfg) || string.IsNullOrEmpty(proxyId) || _disposed) return;

            bool triggerBan = false;
            bool wasActive = false;
            string prevCountry = null;
            bool needRefill = false;

            lock (_lock)
            {
                long now = ProxyUrlParser.NowMs();
                List<long> list;
                if (!_failureTs.TryGetValue(proxyId, out list))
                {
                    list = new List<long>();
                    _failureTs[proxyId] = list;
                }
                list.RemoveAll(ts => now - ts > FailureWindowMs);
                list.Add(now);

                if (!immediate && list.Count < FailureThreshold) return;
                _failureTs.Remove(proxyId);

                wasActive = string.Equals(_activeId, proxyId, StringComparison.OrdinalIgnoreCase);
                ProxyEntry e = _top.FirstOrDefault(p => p.Id == proxyId) ?? _reserve.FirstOrDefault(p => p.Id == proxyId);
                prevCountry = e != null ? e.Country : null;
                BanLocked(proxyId, reason, false);
                triggerBan = true;
                needRefill = _top.Count < 3 && !_scanning;
            }

            if (triggerBan)
            {
                if (wasActive && cfg.autoFailover)
                {
                    Interlocked.Exchange(ref _activeHealthFails, 0);
                    PromoteNext(reason, proxyId, prevCountry);
                }
                else
                {
                    lock (_lock) { RebalanceLocked(cfg); }
                    SaveCache();
                    RaiseState();
                }

                if (needRefill)
                {
                    Task.Run(delegate { return RefreshFromGitHubAsync(false); });
                }
            }
        }

        public void ReportSuccess(string proxyId, int latencyMs)
        {
            if (string.IsNullOrEmpty(proxyId)) return;
            lock (_lock)
            {
                _failureTs.Remove(proxyId);
                if (proxyId == _activeId) Interlocked.Exchange(ref _activeHealthFails, 0);
                ProxyEntry e = _top.FirstOrDefault(p => p.Id == proxyId) ?? _reserve.FirstOrDefault(p => p.Id == proxyId);
                if (e != null && latencyMs > 0)
                {
                    e.LatencyMs = e.LatencyMs > 0 ? (int)Math.Round(e.LatencyMs * 0.7 + latencyMs * 0.3) : latencyMs;
                    e.LastCheckedAt = ProxyUrlParser.NowMs();
                }
            }
        }

        public void AddBytes(long up, long down)
        {
            if (up > 0) Interlocked.Add(ref _bytesUp, up);
            if (down > 0) Interlocked.Add(ref _bytesDown, down);
        }

        public void TunnelOpened()
        {
            Interlocked.Increment(ref _activeTunnels);
            Interlocked.Increment(ref _totalTunnels);
        }

        public void TunnelClosed()
        {
            if (Interlocked.Decrement(ref _activeTunnels) < 0) Interlocked.Exchange(ref _activeTunnels, 0);
        }

        public void UpdateLiveTikTokRegion(string region, string city, string language, string latestDate)
        {
            if (string.IsNullOrEmpty(region)) return;
            string up = region.Trim().ToUpperInvariant();
            AppConfig cfg = _configStore.Get();
            HashSet<string> excluded = new HashSet<string>(cfg.excludedCountries, StringComparer.OrdinalIgnoreCase);
            bool badRegion = (up == "RU" || excluded.Contains(up));
            bool usingDirect = IsUsingDirectFastPath();

            lock (_lock)
            {
                if (usingDirect)
                {
                    _directTikTok.Region = up;
                    if (!string.IsNullOrEmpty(city)) _directTikTok.City = city;
                    if (!string.IsNullOrEmpty(language)) _directTikTok.Language = language;
                    if (!string.IsNullOrEmpty(latestDate)) _directTikTok.LatestVideoDate = latestDate;
                    _directTikTok.Healthy = !badRegion;
                }
                else if (IsProxyPoolActive(cfg) && !string.IsNullOrEmpty(_activeId))
                {
                    ProxyEntry ap = _top.FirstOrDefault(p => p.Id == _activeId);
                    if (ap != null)
                    {
                        ap.TikTokRegion = up;
                        if (!string.IsNullOrEmpty(city)) ap.TikTokCity = city;
                        if (!string.IsNullOrEmpty(language)) ap.TikTokLang = language;
                        if (!string.IsNullOrEmpty(latestDate)) ap.LatestVideoDate = latestDate;
                        ap.RegionTier = ProxySources.GetRegionTier(up);
                    }
                }
            }
            _logger.Info("tiktok", string.Format("Регион в браузере ({0}): {1} ({2}), язык={3}, видео={4}",
                usingDirect ? "прямой" : "прокси", up, city ?? "-", language ?? "-", latestDate ?? "-"));

            if (cfg.proxyMode == "auto" && usingDirect && badRegion)
            {
                ActivateProxyFallback("tiktok-region:" + up);
                return;
            }
            if (IsProxyPoolActive(cfg) && !usingDirect && badRegion)
            {
                ProxyEntry ap = GetActiveProxy();
                if (ap != null)
                {
                    ReportFailure(ap.Id, "tiktok-region-bad:" + up, true);
                    return;
                }
            }
            RaiseState();
        }

        public void SetGatewayPort(int port)
        {
            lock (_lock) { _gatewayPort = port; }
            RaiseState();
        }

        public ProxyEntry SwitchToNext(string reason)
        {
            AppConfig cfg = _configStore.Get();
            if (!IsProxyPoolActive(cfg)) return null;

            string prevId;
            ProxyEntry next = null;
            lock (_lock)
            {
                prevId = _activeId;
                if (!string.IsNullOrEmpty(prevId))
                {
                    int idx = _top.FindIndex(p => p.Id == prevId);
                    if (idx >= 0)
                    {
                        ProxyEntry moved = _top[idx];
                        _top.RemoveAt(idx);
                        _top.Add(moved);
                    }
                }
                next = _top.FirstOrDefault(p => p.Id != prevId) ?? _reserve.FirstOrDefault() ?? _top.FirstOrDefault();
                if (next != null)
                {
                    _activeId = next.Id;
                    if (!_top.Any(p => p.Id == next.Id))
                    {
                        _top.Insert(0, next);
                        _reserve.RemoveAll(p => p.Id == next.Id);
                    }
                    _lastSwitchAt = ProxyUrlParser.NowMs();
                    _lastSwitchReason = reason;
                    Interlocked.Exchange(ref _activeHealthFails, 0);
                    next = next.Clone();
                }
            }
            if (next != null)
            {
                _logger.Info("proxy-pool", string.Format("Ручное переключение -> {0} ({1}, {2}мс)", next.Id, next.Country, next.LatencyMs));
                SaveCache();
                RaiseSwitched(prevId, next, reason);
                RaiseState();
            }
            return next;
        }

        public ProxyEntry SelectProxy(string proxyId)
        {
            string prevId;
            ProxyEntry found = null;
            lock (_lock)
            {
                found = _top.FirstOrDefault(p => p.Id == proxyId) ?? _reserve.FirstOrDefault(p => p.Id == proxyId);
                if (found == null) return null;
                prevId = _activeId;
                _activeId = found.Id;
                if (!_top.Any(p => p.Id == found.Id))
                {
                    _top.Insert(0, found);
                    _reserve.RemoveAll(p => p.Id == found.Id);
                }
                _lastSwitchAt = ProxyUrlParser.NowMs();
                _lastSwitchReason = "manual-select";
                Interlocked.Exchange(ref _activeHealthFails, 0);
                found = found.Clone();
            }
            SaveCache();
            RaiseSwitched(prevId, found, "manual-select");
            RaiseState();
            return found;
        }

        public void BanAndSwitch(string proxyId)
        {
            bool wasActive;
            string prevCountry = null;
            bool needRefill;
            AppConfig cfg = _configStore.Get();

            lock (_lock)
            {
                ProxyEntry e = _top.FirstOrDefault(p => p.Id == proxyId) ?? _reserve.FirstOrDefault(p => p.Id == proxyId);
                prevCountry = e != null ? e.Country : null;
                wasActive = string.Equals(_activeId, proxyId, StringComparison.OrdinalIgnoreCase);
                BanLocked(proxyId, "manual-ban", true);
                if (!wasActive) RebalanceLocked(cfg);
                needRefill = _top.Count < 3 && !_scanning;
            }

            if (wasActive)
            {
                PromoteNext("manual-ban", proxyId, prevCountry);
            }
            else
            {
                SaveCache();
                RaiseState();
            }
            if (needRefill) Task.Run(delegate { return RefreshFromGitHubAsync(false); });
        }

        public async Task<ProxyPublicDto> TestAndSaveCustomProxyAsync(string raw)
        {
            ProxyEntry parsed = ProxyUrlParser.Parse(raw, "socks5");
            if (parsed == null)
            {
                throw new Exception("Неверный формат. Пример: socks5://1.2.3.4:1080 или http://user:pass@1.2.3.4:8080");
            }
            _logger.Info("custom-proxy", string.Format("Проверка {0}://{1}:{2}...", parsed.Protocol, parsed.Host, parsed.Port));
            ProxyPublicDto status = await ProxyChecker.CheckCustomProxyAsync(parsed, _lifeCts.Token).ConfigureAwait(false);
            lock (_lock) { _customStatus = status; }
            _configStore.Update(c => { c.proxyMode = "custom"; c.customProxy = raw.Trim(); });
            _logger.Info("custom-proxy", string.Format("ОК: {0} · {1}мс", status.country, status.latencyMs));
            RaiseState();
            return status;
        }

        public void SetMode(string mode)
        {
            _configStore.Update(c => { c.proxyMode = mode; });
            if (mode == "direct" || mode == "vpn")
            {
                lock (_lock)
                {
                    _smartUsingDirect = (mode == "direct");
                    if (_scanCts != null) { try { _scanCts.Cancel(); } catch { } }
                }
            }
            else { lock (_lock) { _smartUsingDirect = false; } }
            _logger.Info("proxy-pool", "Режим изменён на: " + mode);
            RaiseState();
            if (mode == "auto")
            {
                Task.Run(async delegate
                {
                    TraceInfo tr = await ProxyChecker.ProbeDirectIdentityAsync(2800, _lifeCts.Token).ConfigureAwait(false);
                    HashSet<string> excl = new HashSet<string>(_configStore.Get().excludedCountries, StringComparer.OrdinalIgnoreCase);
                    string cc = (tr.Loc ?? "").Trim().ToUpperInvariant();
                    bool okDirect = cc.Length == 2 && cc != "RU" && !excl.Contains(cc);
                    lock (_lock)
                    {
                        _directIdentity = tr;
                        if (_configStore.Get().proxyMode == "auto") _smartUsingDirect = okDirect;
                    }
                    _logger.Info("proxy-pool", "Умный режим: прямой IP=" + (cc.Length > 0 ? cc : "??") + (okDirect ? " (OK, напрямую)" : " (исключён -> прокси)"));
                    RaiseState();
                    if (!okDirect && GetActiveProxy() == null && !IsScanning())
                    {
                        await RefreshFromGitHubAsync(true).ConfigureAwait(false);
                    }
                });
            }
            else if (mode == "proxy" && GetActiveProxy() == null)
            {
                Task.Run(delegate { return RefreshFromGitHubAsync(true); });
            }
        }

        public void ApplyFilterChanges()
        {
            AppConfig cfg = _configStore.Get();
            bool needPromote = false;
            lock (_lock)
            {
                RebalanceLocked(cfg);
                if (!string.IsNullOrEmpty(_activeId) && !_top.Any(p => p.Id == _activeId))
                {
                    needPromote = true;
                }
            }
            if (needPromote) PromoteNext("filter-change", null, null);
            SaveCache();
            RaiseState();
            Task.Run(delegate { return RefreshFromGitHubAsync(GetActiveProxy() == null); });
        }

        public void ScheduleTimers()
        {
            AppConfig cfg = _configStore.Get();
            if (_healthTimer != null) _healthTimer.Dispose();
            if (_refreshTimer != null) _refreshTimer.Dispose();

            _healthTimer = new System.Threading.Timer(delegate
            {
                Task.Run(delegate { return RunHealthMonitorAsync(); });
            }, null, cfg.healthCheckIntervalSec * 1000, cfg.healthCheckIntervalSec * 1000);

            _refreshTimer = new System.Threading.Timer(delegate
            {
                if (IsProxyPoolActive(_configStore.Get()) && !IsScanning())
                {
                    Task.Run(delegate { return RefreshFromGitHubAsync(false); });
                }
            }, null, cfg.refreshIntervalMin * 60 * 1000, cfg.refreshIntervalMin * 60 * 1000);
        }

        private bool IsScanning()
        {
            lock (_lock) { return _scanning; }
        }

        public async Task StartAsync()
        {
            LoadCache();
            AppConfig cfg = _configStore.Get();

            if (cfg.proxyMode == "vpn")
            {
                lock (_lock) { _smartUsingDirect = false; }
                RaiseState();
                return;
            }

            if (cfg.proxyMode == "direct")
            {
                lock (_lock) { _smartUsingDirect = true; }
                Task directOnly = Task.Run(async delegate
                {
                    TraceInfo tr = await ProxyChecker.ProbeDirectIdentityAsync(3500, _lifeCts.Token).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(tr.Ip) || !string.IsNullOrEmpty(tr.Loc))
                    {
                        lock (_lock) { _directIdentity = tr; }
                        _logger.Info("proxy-pool", "Прямой Cloudflare IP: страна=" + (tr.Loc ?? "??"));
                        RaiseState();
                    }
                });
                voidUnusedTask(directOnly);
                ScheduleTimers();
                RaiseState();
                return;
            }

            if (cfg.proxyMode == "custom" && !string.IsNullOrEmpty(cfg.customProxy))
            {
                lock (_lock) { _smartUsingDirect = false; }
                try
                {
                    await TestAndSaveCustomProxyAsync(cfg.customProxy).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    lock (_lock) { _lastError = ex.Message; }
                    RaiseState();
                }
                ScheduleTimers();
                RaiseState();
                return;
            }

            // Strict proxy-first for BOTH "proxy" and "auto" (NEVER leak initial request on real RU IP!)
            lock (_lock) { _smartUsingDirect = false; }
            TraceInfo directTr = await ProxyChecker.ProbeDirectIdentityAsync(2800, _lifeCts.Token).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(directTr.Ip) || !string.IsNullOrEmpty(directTr.Loc))
            {
                lock (_lock) { _directIdentity = directTr; }
                _logger.Info("proxy-pool", "Прямой Cloudflare IP: страна=" + (directTr.Loc ?? "??"));
            }

            if (cfg.proxyMode == "auto")
            {
                HashSet<string> excl = new HashSet<string>(cfg.excludedCountries, StringComparer.OrdinalIgnoreCase);
                string cc = (directTr.Loc ?? "").Trim().ToUpperInvariant();
                bool okDirect = cc.Length == 2 && cc != "RU" && !excl.Contains(cc);
                if (okDirect)
                {
                    lock (_lock) { _smartUsingDirect = true; }
                    _logger.Info("proxy-pool", "Умный режим: подтверждён non-RU/US прямой IP (" + cc + ") — запуск напрямую.");
                    ScheduleTimers();
                    RaiseState();
                    return;
                }
                _logger.Info("proxy-pool", "Умный режим: прямой IP (" + (cc.Length > 0 ? cc : "??") + ") не подходит — сначала включаю прокси, потом TikTok.");
            }

            bool hasCache;
            lock (_lock)
            {
                hasCache = _top.Count > 0 || _reserve.Count > 0;
                // Do NOT mark unverified cached proxy active before probing it!
                _activeId = null;
            }
            RaiseState();

            if (hasCache)
            {
                // Verify cached proxies FIRST (in parallel), emit first live one via RaiseSwitched("cache-ready")!
                await RevalidateCacheAsync().ConfigureAwait(false);
                int cnt;
                lock (_lock) { cnt = _top.Count; }
                if (cnt == 0)
                {
                    await RefreshFromGitHubAsync(true).ConfigureAwait(false);
                }
                else if (cnt < cfg.topPoolSize)
                {
                    Task unusedRefill = Task.Run(delegate { return RefreshFromGitHubAsync(false); });
                    voidUnusedTask(unusedRefill);
                }
            }
            else
            {
                await RefreshFromGitHubAsync(true).ConfigureAwait(false);
            }

            ScheduleTimers();
            RaiseState();
        }

        private async Task RevalidateCacheAsync()
        {
            AppConfig cfg = _configStore.Get();
            HashSet<string> excluded = new HashSet<string>(cfg.excludedCountries, StringComparer.OrdinalIgnoreCase);
            List<ProxyEntry> toCheck;
            string directIp;
            lock (_lock)
            {
                toCheck = _top.Concat(_reserve).Take(12).Select(p => p.Clone()).ToList();
                directIp = _directIdentity.Ip;
                _scanning = true;
                _scanProgress = new ScanProgressDto { phase = "revalidating", total = toCheck.Count };
            }
            RaiseState();
            _logger.Info("proxy-pool", string.Format("Перепроверка кэша ({0} прокси)...", toCheck.Count));

            List<ProxyEntry> alive = new List<ProxyEntry>();
            object sync = new object();
            SemaphoreSlim sem = new SemaphoreSlim(8);
            List<Task> tasks = new List<Task>();

            foreach (ProxyEntry cand in toCheck)
            {
                ProxyEntry p = cand;
                tasks.Add(Task.Run(async delegate
                {
                    await sem.WaitAsync(_lifeCts.Token).ConfigureAwait(false);
                    try
                    {
                        ProxyEntry ok = await ProxyChecker.CheckFullAsync(p, excluded, directIp, 4800, 10000, _lifeCts.Token).ConfigureAwait(false);
                        bool announceFirst = false;
                        lock (sync)
                        {
                            alive.Add(ok);
                            lock (_lock)
                            {
                                _scanProgress.verified = alive.Count;
                                if (string.IsNullOrEmpty(_activeId))
                                {
                                    _activeId = ok.Id;
                                    _top = new List<ProxyEntry> { ok };
                                    announceFirst = true;
                                }
                            }
                        }
                        if (announceFirst) RaiseSwitched(null, ok, "cache-ready");
                    }
                    catch (Exception ex)
                    {
                        lock (_lock) { BanLocked(p.Id, "cache-stale: " + ex.Message, false); }
                    }
                    finally
                    {
                        lock (_lock) { _scanProgress.checkedCount++; }
                        RaiseState();
                        sem.Release();
                    }
                }));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
            sem.Dispose();

            // If user switched to VPN or closed app mid-revalidation, don't overwrite cache!
            if (_lifeCts.IsCancellationRequested || !IsProxyPoolActive(_configStore.Get()))
            {
                lock (_lock)
                {
                    _scanning = false;
                    _scanProgress.phase = "idle";
                }
                RaiseState();
                return;
            }

            lock (_lock)
            {
                _scanning = false;
                _scanProgress.phase = "idle";
                if (alive.Count > 0)
                {
                    List<ProxyEntry> ranked = SortPoolLocked(alive, cfg);
                    _top = ranked.Take(cfg.topPoolSize).ToList();
                    _reserve = ranked.Skip(cfg.topPoolSize).Take(MaxReserve).ToList();
                    if (!_top.Any(p => p.Id == _activeId)) _activeId = _top[0].Id;
                }
                else
                {
                    _activeId = null;
                }
            }

            if (alive.Count > 0)
            {
                SaveCache();
                _logger.Info("proxy-pool", string.Format("Кэш подтверждён: живых={0}", alive.Count));
            }
            else
            {
                _logger.Warn("proxy-pool", "Все прокси из кэша устарели — ищу свежие с GitHub");
            }
            RaiseState();
        }

        private async Task RunHealthMonitorAsync()
        {
            if (_disposed) return;
            AppConfig cfg = _configStore.Get();
            if (!IsProxyPoolActive(cfg)) return;
            if (Interlocked.CompareExchange(ref _healthBusy, 1, 0) != 0) return;

            try
            {
                ProxyEntry active = GetActiveProxy();
                if (active == null)
                {
                    if (!IsScanning()) await RefreshFromGitHubAsync(true).ConfigureAwait(false);
                    return;
                }

                try
                {
                    int ms = await ProxyChecker.PingActiveAsync(active, 6500, _lifeCts.Token).ConfigureAwait(false);
                    Interlocked.Exchange(ref _activeHealthFails, 0);
                    ReportSuccess(active.Id, ms);

                    ProxyEntry faster;
                    lock (_lock)
                    {
                        faster = _top.FirstOrDefault(p => p.Id != active.Id);
                    }
                    if (cfg.autoFailover && ms > SlowLatencyMs && faster != null && faster.LatencyMs < ms * 0.45)
                    {
                        _logger.Info("health", string.Format("Активный прокси замедлился ({0}мс), переключаюсь", ms));
                        PromoteNext("slow-latency", null, null);
                    }
                    else
                    {
                        RaiseState();
                    }
                }
                catch (Exception ex)
                {
                    int fails = Interlocked.Increment(ref _activeHealthFails);
                    _logger.Warn("health", string.Format("Сбой проверки {0} (#{1}): {2}", active.Id, fails, ex.Message));
                    if (fails >= 2)
                    {
                        Interlocked.Exchange(ref _activeHealthFails, 0);
                        ReportFailure(active.Id, "health-failed: " + ex.Message, true);
                    }
                }

                // Periodically probe one standby proxy from Top 5
                ProxyEntry standby = null;
                long now = ProxyUrlParser.NowMs();
                lock (_lock)
                {
                    if (!_scanning)
                    {
                        standby = _top.FirstOrDefault(p => p.Id != _activeId && (now - p.LastCheckedAt > 90000));
                    }
                }
                if (standby != null)
                {
                    try
                    {
                        int bms = await ProxyChecker.PingActiveAsync(standby, 5500, _lifeCts.Token).ConfigureAwait(false);
                        ReportSuccess(standby.Id, bms);
                    }
                    catch (Exception ex)
                    {
                        lock (_lock)
                        {
                            BanLocked(standby.Id, "standby-dead: " + ex.Message, false);
                            RebalanceLocked(cfg);
                        }
                        SaveCache();
                        RaiseState();
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _healthBusy, 0);
            }
        }

        public async Task RefreshFromGitHubAsync(bool urgent)
        {
            if (_disposed) return;
            lock (_lock)
            {
                if (_scanning) return;
                _scanning = true;
                _lastError = null;
                _scanProgress = new ScanProgressDto { phase = "fetching" };
                _scanCts = CancellationTokenSource.CreateLinkedTokenSource(_lifeCts.Token);
            }
            RaiseState();

            CancellationToken ct = _scanCts.Token;
            AppConfig cfg = _configStore.Get();
            HashSet<string> excluded = new HashSet<string>(cfg.excludedCountries, StringComparer.OrdinalIgnoreCase);

            try
            {
                string directIp;
                lock (_lock) { directIp = _directIdentity.Ip; }

                _logger.Info("proxy-pool", string.Format("Загрузка свежих списков прокси ({0} быстрых GitHub источников)...", ProxySources.SourceCount));
                SourceFetchResult fetch = await ProxySources.FetchAllAsync(excluded, cfg.preferredCountry, cfg.feedPreset, _logger, ct).ConfigureAwait(false);

                List<ProxyEntry> pool;
                long now = ProxyUrlParser.NowMs();
                lock (_lock)
                {
                    _sources = fetch.SourceStats;
                    _scanProgress.sourceLoaded = fetch.Candidates.Count;

                    pool = new List<ProxyEntry>();
                    foreach (ProxyEntry c in fetch.Candidates)
                    {
                        CooldownEntry cd;
                        if (_cooldowns.TryGetValue(c.Id, out cd) && cd.UntilMs > now) continue;
                        pool.Add(c);
                        if (pool.Count >= MaxTcpCandidates) break;
                    }
                    _scanProgress.phase = "stage1";
                    _scanProgress.total = pool.Count;
                }
                RaiseState();
                _logger.Info("proxy-pool", string.Format("Загружено {0} кандидатов, TCP-отсев до {1} (исключены: {2})",
                    fetch.Candidates.Count, pool.Count, excluded.Count > 0 ? string.Join(", ", excluded) : "нет"));

                Dictionary<string, ProxyEntry> verified = new Dictionary<string, ProxyEntry>(StringComparer.OrdinalIgnoreCase);
                lock (_lock)
                {
                    foreach (ProxyEntry ex in _top.Concat(_reserve))
                    {
                        if (excluded.Contains(ex.Country ?? "")) continue;
                        CooldownEntry cd;
                        if (_cooldowns.TryGetValue(ex.Id, out cd) && cd.UntilMs > now) continue;
                        verified[ex.Id] = ex;
                    }
                }

                int wantVerified = cfg.topPoolSize + 5;
                int newVerified = 0;
                SemaphoreSlim s1Sem = new SemaphoreSlim(Stage1Concurrency);
                SemaphoreSlim s2Sem = new SemaphoreSlim(Stage2Concurrency);
                object vLock = new object();
                ConcurrentQueue<ProxyEntry> queue = new ConcurrentQueue<ProxyEntry>(pool);
                List<Task> s12Tasks = new List<Task>();

                // Hard wall-clock cap (first-ready opens /foryou immediately without waiting for scan end)
                CancellationTokenSource scanBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                scanBudget.CancelAfter(52000);
                CancellationToken workCt = scanBudget.Token;

                int checkedSoFar = 0;
                int tcpAlive = 0;
                int s1Passed = 0;
                int workerCount = Math.Min(TcpConcurrency, Math.Max(1, pool.Count));
                List<Task> workers = new List<Task>(workerCount);

                for (int w = 0; w < workerCount; w++)
                {
                    workers.Add(Task.Run(async delegate
                    {
                        ProxyEntry item;
                        while (!workCt.IsCancellationRequested && queue.TryDequeue(out item))
                        {
                            try
                            {
                                bool aliveTcp = await ProxyChecker.PreCheckTcpAsync(item, TcpTimeoutMs, workCt).ConfigureAwait(false);
                                if (!aliveTcp) continue;
                                Interlocked.Increment(ref tcpAlive);
                                ProxyEntry stageItem = item;

                                Task pipe = Task.Run(async delegate
                                {
                                    bool s1Acq = false;
                                    ProxyEntry s1 = null;
                                    try
                                    {
                                        await s1Sem.WaitAsync(workCt).ConfigureAwait(false);
                                        s1Acq = true;
                                        s1 = await ProxyChecker.CheckStage1Async(stageItem, excluded, directIp, 4200, workCt).ConfigureAwait(false);
                                        int passed = Interlocked.Increment(ref s1Passed);
                                        lock (_lock) { _scanProgress.stage1Passed = passed; }
                                    }
                                    catch { return; }
                                    finally { if (s1Acq) s1Sem.Release(); }

                                    bool s2Acq = false;
                                    try
                                    {
                                        await s2Sem.WaitAsync(workCt).ConfigureAwait(false);
                                        s2Acq = true;
                                        ProxyEntry ok = await ProxyChecker.CheckStage2TikTokAsync(s1, excluded, 8000, workCt).ConfigureAwait(false);
                                        bool firstReady = false;
                                        int vc;
                                        lock (vLock)
                                        {
                                            verified[ok.Id] = ok;
                                            vc = ++newVerified;
                                        }
                                        lock (_lock)
                                        {
                                            List<ProxyEntry> ranked = SortPoolLocked(verified.Values, cfg);
                                            _top = ranked.Take(cfg.topPoolSize).ToList();
                                            _reserve = ranked.Skip(cfg.topPoolSize).Take(MaxReserve).ToList();
                                            _scanProgress.verified = vc;
                                            if (string.IsNullOrEmpty(_activeId) && _top.Count > 0 && IsProxyPoolActive(_configStore.Get()))
                                            {
                                                _activeId = _top[0].Id;
                                                _lastSwitchAt = ProxyUrlParser.NowMs();
                                                _lastSwitchReason = "first-ready";
                                                firstReady = true;
                                            }
                                        }
                                        if (firstReady)
                                        {
                                            _logger.Info("proxy-pool", string.Format("Первый рабочий прокси найден: {0} (TikTok={1}, {2} КБ/с, {3}мс, видео={4})",
                                                ok.Id, ok.TikTokRegion ?? ok.Country, ok.ThroughputKbps, ok.LatencyMs, ok.LatestVideoDate ?? "-"));
                                            SaveCache();
                                            RaiseSwitched(null, ok, "first-ready");
                                        }
                                        RaiseState();

                                        if (vc >= wantVerified)
                                        {
                                            try { _scanCts.Cancel(); } catch { }
                                        }
                                    }
                                    catch { }
                                    finally { if (s2Acq) s2Sem.Release(); }
                                });
                                lock (vLock) { s12Tasks.Add(pipe); }
                            }
                            catch { }
                            finally
                            {
                                int chk = Interlocked.Increment(ref checkedSoFar);
                                lock (_lock) { _scanProgress.checkedCount = chk; }
                                if (chk % 18 == 0 || chk == pool.Count) RaiseState();
                            }
                        }
                    }));
                }

                try { await Task.WhenAll(workers).ConfigureAwait(false); } catch { }
                Task[] pendingPipes;
                lock (vLock) { pendingPipes = s12Tasks.ToArray(); }
                if (pendingPipes.Length > 0)
                {
                    await Task.WhenAny(Task.WhenAll(pendingPipes), Task.Delay(7500)).ConfigureAwait(false);
                }
                scanBudget.Dispose();
                s1Sem.Dispose();
                s2Sem.Dispose();

                bool userCancelled = ct.IsCancellationRequested && !_lifeCts.IsCancellationRequested && !IsProxyPoolActive(_configStore.Get());
                int finalTopCount;
                ProxyEntry best;
                lock (_lock)
                {
                    List<ProxyEntry> finalRanked = SortPoolLocked(verified.Values, cfg);
                    _top = finalRanked.Take(cfg.topPoolSize).ToList();
                    _reserve = finalRanked.Skip(cfg.topPoolSize).Take(MaxReserve).ToList();
                    _lastRefreshAt = ProxyUrlParser.NowMs();
                    finalTopCount = _top.Count;
                    best = _top.FirstOrDefault();

                    if (best != null && (string.IsNullOrEmpty(_activeId) || !verified.ContainsKey(_activeId)))
                    {
                        _activeId = best.Id;
                    }
                    if (finalTopCount == 0 && !userCancelled)
                    {
                        _lastError = "Не найдено рабочих non-RU прокси. Проверьте интернет или повторите поиск.";
                    }
                    else
                    {
                        _lastError = null;
                    }
                }

                if (best != null)
                {
                    _logger.Info("proxy-pool", string.Format("Готово! TCP={0}, Top-{1} (резерв: {2}). Лучший: {3} ({4}, {5}мс)",
                        tcpAlive, finalTopCount, _reserve.Count, best.Id, best.Country, best.LatencyMs));
                    SaveCache();
                }
                else if (userCancelled)
                {
                    _logger.Info("proxy-pool", "Поиск прокси отменён (переключён режим) — кэш сохранён.");
                }
                else
                {
                    _logger.Warn("proxy-pool", string.Format("{0} (TCP={1}, S1={2})", _lastError, tcpAlive, s1Passed));
                }

                // If source fetch returned 0 (transient network blip), retry quickly in 1.5s; if partial (< Top-5), top up in 20s
                if (!_disposed && finalTopCount < cfg.topPoolSize && IsProxyPoolActive(_configStore.Get()))
                {
                    int loadedCount;
                    lock (_lock) { loadedCount = _scanProgress.sourceLoaded; }
                    int delayMs = loadedCount == 0 ? 1500 : 20000;
                    Task unusedRefill = Task.Run(async delegate
                    {
                        try
                        {
                            await Task.Delay(delayMs, _lifeCts.Token).ConfigureAwait(false);
                            if (!_disposed && !IsScanning() && IsProxyPoolActive(_configStore.Get()))
                            {
                                int cnt;
                                lock (_lock) { cnt = _top.Count; }
                                if (cnt < _configStore.Get().topPoolSize)
                                {
                                    await RefreshFromGitHubAsync(cnt == 0).ConfigureAwait(false);
                                }
                            }
                        }
                        catch { }
                    });
                }
            }
            catch (Exception ex)
            {
                lock (_lock) { _lastError = "Ошибка обновления прокси: " + ex.Message; }
                _logger.Error("proxy-pool", _lastError);
            }
            finally
            {
                lock (_lock)
                {
                    _scanning = false;
                    _scanProgress.phase = "idle";
                    if (_scanCts != null) { _scanCts.Dispose(); _scanCts = null; }
                }
                RaiseState();
            }
            voidUnused(urgent);
        }

        private static void voidUnused(bool b) { }
        private static void voidUnusedTask(Task t) { }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _lifeCts.Cancel(); } catch { }
            try { if (_healthTimer != null) _healthTimer.Dispose(); } catch { }
            try { if (_refreshTimer != null) _refreshTimer.Dispose(); } catch { }
            SaveCache();
        }
    }
}
