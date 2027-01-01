using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TikTokMod
{
    public sealed class TraceInfo
    {
        public string Ip { get; set; }
        public string Loc { get; set; }
        public string Colo { get; set; }
    }

    public sealed class DirectTikTokInfo
    {
        public string Region { get; set; }
        public string City { get; set; }
        public string Language { get; set; }
        public string LatestVideoDate { get; set; }
        public int Kbps { get; set; }
        public bool Healthy { get; set; }
    }

    public static class ProxyChecker
    {
        public const string CfTraceUrl = "https://www.cloudflare.com/cdn-cgi/trace";
        public const string TikTokHomeUrl = "https://www.tiktok.com/";
        public const string TikTokCheckUrl = "https://www.tiktok.com/robots.txt";
        private static readonly Regex IsoRegex = new Regex(@"^[A-Z]{2}$", RegexOptions.Compiled);
        private static readonly Regex TtRegionRegex = new Regex("\"region\":\"([A-Z]{2})\"", RegexOptions.Compiled);
        private static readonly Regex TtCityRegex = new Regex("\"City\":\"([^\"]{1,32})\"", RegexOptions.Compiled);
        private static readonly Regex TtLangRegex = new Regex("\"language\":\"([^\"]{2,12})\"", RegexOptions.Compiled);
        private static readonly Regex TtTimeRegex = new Regex("\"createTime\":\"?(\\d{10})\"?", RegexOptions.Compiled);

        public static DirectTikTokInfo ParseTikTokHtml(string body, int latencyMs, HashSet<string> excludedSet)
        {
            DirectTikTokInfo info = new DirectTikTokInfo();
            if (string.IsNullOrEmpty(body) || body.Contains("_wafchallengeid"))
            {
                return info;
            }

            Match mReg = TtRegionRegex.Match(body);
            if (!mReg.Success) return info;
            info.Region = mReg.Groups[1].Value.ToUpperInvariant();
            Match mCity = TtCityRegex.Match(body);
            if (mCity.Success) info.City = mCity.Groups[1].Value;
            Match mLang = TtLangRegex.Match(body);
            if (mLang.Success) info.Language = mLang.Groups[1].Value;

            long maxTs = 0;
            foreach (Match mt in TtTimeRegex.Matches(body))
            {
                long v;
                if (long.TryParse(mt.Groups[1].Value, out v) && v > maxTs && v < 2100000000L)
                {
                    maxTs = v;
                }
            }
            if (maxTs > 0)
            {
                info.LatestVideoDate = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(maxTs).ToString("yyyy-MM-dd");
            }

            double sec = Math.Max(0.12, latencyMs / 1000.0);
            info.Kbps = (int)Math.Round((body.Length / 1024.0) / sec);

            bool blocked = excludedSet != null && excludedSet.Contains(info.Region);
            info.Healthy = !blocked && info.Region != "RU";
            return info;
        }

        public static async Task<DirectTikTokInfo> ProbeDirectTikTokAsync(HashSet<string> excludedSet, int timeoutMs, CancellationToken ct)
        {
            try
            {
                HttpsProbeResponse res = await ProxyTunnel.HttpsGetAsync(null, TikTokHomeUrl, timeoutMs, 650000, ct).ConfigureAwait(false);
                if (res.StatusCode == 200)
                {
                    return ParseTikTokHtml(res.Body, res.LatencyMs, excludedSet);
                }
            }
            catch { }
            return new DirectTikTokInfo();
        }

        public static TraceInfo ParseCfTrace(string body)
        {
            TraceInfo info = new TraceInfo();
            string[] lines = (body ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                string v = line.Substring(eq + 1).Trim();
                if (k == "ip") info.Ip = v;
                else if (k == "loc") info.Loc = v.ToUpperInvariant();
                else if (k == "colo") info.Colo = v;
            }
            return info;
        }

        public static async Task<TraceInfo> ProbeDirectIdentityAsync(int timeoutMs, CancellationToken ct)
        {
            try
            {
                HttpsProbeResponse res = await ProxyTunnel.HttpsGetAsync(null, CfTraceUrl, timeoutMs, 4096, ct).ConfigureAwait(false);
                if (res.StatusCode >= 200 && res.StatusCode < 300)
                {
                    return ParseCfTrace(res.Body);
                }
            }
            catch { }
            return new TraceInfo();
        }

        /// <summary>
        /// Stage 0: Fast raw TCP connect pre-filter (~1.3s) to discard dead IP:port entries before TLS handshakes.
        /// </summary>
        public static async Task<bool> PreCheckTcpAsync(ProxyEntry candidate, int timeoutMs, CancellationToken ct)
        {
            if (candidate == null || string.IsNullOrEmpty(candidate.Host) || candidate.Port < 1 || candidate.Port > 65535) return false;
            using (System.Net.Sockets.TcpClient tcp = new System.Net.Sockets.TcpClient())
            using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                linked.CancelAfter(timeoutMs);
                using (linked.Token.Register(delegate { try { tcp.Close(); } catch { } }))
                {
                    try
                    {
                        await tcp.ConnectAsync(candidate.Host, candidate.Port).ConfigureAwait(false);
                        return tcp.Connected;
                    }
                    catch
                    {
                        return false;
                    }
                }
            }
        }

        /// <summary>
        /// Stage 1: Strict TLS Cloudflare trace -> verifies tunnel, catches MITM certs,
        /// measures real RTT, extracts real exit IP & ISO country, rejects RU & direct-IP leaks.
        /// </summary>
        public static async Task<ProxyEntry> CheckStage1Async(ProxyEntry candidate, HashSet<string> excludedSet, string directIp, int timeoutMs, CancellationToken ct)
        {
            HttpsProbeResponse res = await ProxyTunnel.HttpsGetAsync(candidate, CfTraceUrl, timeoutMs, 4096, ct).ConfigureAwait(false);
            if (res.StatusCode < 200 || res.StatusCode >= 300)
            {
                throw new Exception("Trace HTTP " + res.StatusCode);
            }

            TraceInfo trace = ParseCfTrace(res.Body);
            if (string.IsNullOrEmpty(trace.Loc) || trace.Loc == "XX" || !IsoRegex.IsMatch(trace.Loc))
            {
                throw new Exception("Missing country code");
            }
            if (excludedSet != null && excludedSet.Contains(trace.Loc))
            {
                throw new Exception("EXCLUDED:" + trace.Loc);
            }
            if (!string.IsNullOrEmpty(directIp) && !string.IsNullOrEmpty(trace.Ip) && trace.Ip == directIp)
            {
                throw new Exception("IP_LEAK");
            }

            ProxyEntry info = candidate.Clone();
            info.Id = ProxyEntry.MakeId(info.Protocol, info.Host, info.Port);
            info.Country = trace.Loc;
            if (string.IsNullOrEmpty(info.CountryName)) info.CountryName = trace.Loc;
            info.ExitIp = trace.Ip;
            info.Colo = trace.Colo;
            info.CfLatencyMs = res.LatencyMs;
            return info;
        }

        /// <summary>
        /// Fast Stage 2: reads first 24 KB of real https://www.tiktok.com/ (region is at byte ~373).
        /// Rejects SlardarWAF JS challenges, RU &amp; banned regions, and choked relays ~5x faster than 140 KB.
        /// </summary>
        public static async Task<ProxyEntry> CheckStage2TikTokAsync(ProxyEntry info, HashSet<string> excludedSet, int timeoutMs, CancellationToken ct)
        {
            HttpsProbeResponse res = await ProxyTunnel.HttpsGetAsync(info, TikTokHomeUrl, timeoutMs, 24576, ct).ConfigureAwait(false);
            if (res.StatusCode == 403 || res.StatusCode == 429 || res.StatusCode == 451 || res.StatusCode >= 500)
            {
                throw new Exception("TIKTOK_BLOCKED:" + res.StatusCode);
            }
            if (res.StatusCode != 200)
            {
                throw new Exception("TikTok HTTP " + res.StatusCode);
            }

            string body = res.Body ?? "";
            DirectTikTokInfo tt = ParseTikTokHtml(body, res.LatencyMs, excludedSet);

            // If TikTok returned its real SSR HTML, strictly validate its own GeoIP region!
            if (!string.IsNullOrEmpty(tt.Region))
            {
                if (!tt.Healthy)
                {
                    throw new Exception("TIKTOK_REGION_EXCLUDED:" + tt.Region);
                }
                ProxyEntry verified = info.Clone();
                verified.TikTokRegion = tt.Region;
                verified.TikTokCity = tt.City;
                verified.TikTokLang = tt.Language;
                verified.LatestVideoDate = tt.LatestVideoDate;
                verified.ThroughputKbps = tt.Kbps;
                verified.RegionTier = ProxySources.GetRegionTier(tt.Region);
                verified.TiktokLatencyMs = res.LatencyMs;
                verified.LatencyMs = (int)Math.Round(info.CfLatencyMs * 0.35 + res.LatencyMs * 0.65);
                verified.LastCheckedAt = ProxyUrlParser.NowMs();
                return verified;
            }

            // TikTok sometimes returns a SlardarWAF JS shell to non-browser HTTP/1.1 probes (even on valid non-RU IPs),
            // whereas real Edge WebView2 renders it cleanly and verifies region via ProbeLoadedBrowserRegionAsync().
            if (body.Contains("_wafchallengeid") || body.Contains("SlardarWAF"))
            {
                ProxyEntry wafVerified = info.Clone();
                wafVerified.TikTokRegion = info.Country;
                wafVerified.ThroughputKbps = Math.Max(1, tt.Kbps);
                wafVerified.RegionTier = ProxySources.GetRegionTier(info.Country);
                wafVerified.TiktokLatencyMs = res.LatencyMs;
                // Gentle penalty so SSR-confirmed proxies always rank first
                wafVerified.LatencyMs = (int)Math.Round(info.CfLatencyMs * 0.35 + res.LatencyMs * 0.65) + 400;
                wafVerified.LastCheckedAt = ProxyUrlParser.NowMs();
                return wafVerified;
            }

            throw new Exception("TikTok incomplete/captive HTML");
        }

        public static async Task<ProxyEntry> CheckFullAsync(ProxyEntry candidate, HashSet<string> excludedSet, string directIp, int s1TimeoutMs, int s2TimeoutMs, CancellationToken ct)
        {
            ProxyEntry s1 = await CheckStage1Async(candidate, excludedSet, directIp, s1TimeoutMs, ct).ConfigureAwait(false);
            return await CheckStage2TikTokAsync(s1, excludedSet, s2TimeoutMs, ct).ConfigureAwait(false);
        }

        public static async Task<int> PingActiveAsync(ProxyEntry proxy, int timeoutMs, CancellationToken ct)
        {
            HttpsProbeResponse res = await ProxyTunnel.HttpsGetAsync(proxy, TikTokCheckUrl, timeoutMs, 8192, ct).ConfigureAwait(false);
            if (res.StatusCode == 403 || res.StatusCode == 429 || res.StatusCode == 451 || res.StatusCode >= 500)
            {
                throw new Exception("TikTok HTTP " + res.StatusCode);
            }
            if (res.StatusCode < 200 || res.StatusCode >= 400)
            {
                throw new Exception("Unexpected HTTP " + res.StatusCode);
            }
            return res.LatencyMs;
        }

        public static async Task<ProxyPublicDto> CheckCustomProxyAsync(ProxyEntry proxy, CancellationToken ct)
        {
            HttpsProbeResponse cf = await ProxyTunnel.HttpsGetAsync(proxy, CfTraceUrl, 7000, 4096, ct).ConfigureAwait(false);
            if (cf.StatusCode < 200 || cf.StatusCode >= 300)
            {
                throw new Exception("HTTP " + cf.StatusCode + " при проверке прокси");
            }
            TraceInfo trace = ParseCfTrace(cf.Body);
            HttpsProbeResponse tt = await ProxyTunnel.HttpsGetAsync(proxy, TikTokHomeUrl, 12000, 650000, ct).ConfigureAwait(false);
            if (tt.StatusCode == 403 || tt.StatusCode == 429 || tt.StatusCode == 451 || tt.StatusCode >= 500)
            {
                throw new Exception("TikTok отклонил прокси (HTTP " + tt.StatusCode + ")");
            }
            DirectTikTokInfo info = ParseTikTokHtml(tt.Body, tt.LatencyMs, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            return new ProxyPublicDto
            {
                id = proxy.Id,
                protocol = proxy.Protocol,
                host = proxy.Host,
                port = proxy.Port,
                country = trace.Loc ?? "??",
                tiktokRegion = info.Region,
                tiktokCity = info.City,
                tiktokLang = info.Language,
                latestVideoDate = info.LatestVideoDate,
                throughputKbps = info.Kbps > 0 ? (int?)info.Kbps : null,
                regionTier = ProxySources.GetRegionTier(info.Region ?? trace.Loc),
                exitIp = trace.Ip,
                latencyMs = (int)Math.Round(cf.LatencyMs * 0.35 + tt.LatencyMs * 0.65),
                isActive = true,
                isCustom = true,
                hasAuth = !string.IsNullOrEmpty(proxy.Username) || !string.IsNullOrEmpty(proxy.Password)
            };
        }
    }
}
