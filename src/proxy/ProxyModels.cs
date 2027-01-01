using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;

namespace TikTokMod
{
    public sealed class ProxyEntry
    {
        public string Id { get; set; }
        public string Protocol { get; set; } // "http", "https", "socks5", "socks4a"
        public string Host { get; set; }
        public int Port { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }
        public string Country { get; set; }
        public string RegisteredCountry { get; set; }
        public string CountryName { get; set; }
        public string City { get; set; }
        public string ExitIp { get; set; }
        public string Colo { get; set; }
        public string TikTokRegion { get; set; }
        public string TikTokCity { get; set; }
        public string TikTokLang { get; set; }
        public string LatestVideoDate { get; set; }
        public int ThroughputKbps { get; set; }
        public int RegionTier { get; set; } // 1 = CIS/Baltic RU-speaking, 2 = Europe/diaspora, 3 = other global
        public int CfLatencyMs { get; set; }
        public int TiktokLatencyMs { get; set; }
        public int LatencyMs { get; set; }
        public long LastCheckedAt { get; set; }
        public double Priority { get; set; }
        public List<string> Sources { get; set; }

        public ProxyEntry()
        {
            Sources = new List<string>();
        }

        public ProxyEntry Clone()
        {
            ProxyEntry c = new ProxyEntry
            {
                Id = Id,
                Protocol = Protocol,
                Host = Host,
                Port = Port,
                Username = Username,
                Password = Password,
                Country = Country,
                RegisteredCountry = RegisteredCountry,
                CountryName = CountryName,
                City = City,
                ExitIp = ExitIp,
                Colo = Colo,
                TikTokRegion = TikTokRegion,
                TikTokCity = TikTokCity,
                TikTokLang = TikTokLang,
                LatestVideoDate = LatestVideoDate,
                ThroughputKbps = ThroughputKbps,
                RegionTier = RegionTier,
                CfLatencyMs = CfLatencyMs,
                TiktokLatencyMs = TiktokLatencyMs,
                LatencyMs = LatencyMs,
                LastCheckedAt = LastCheckedAt,
                Priority = Priority,
                Sources = new List<string>(Sources)
            };
            return c;
        }

        public static string MakeId(string protocol, string host, int port)
        {
            string p = string.Equals(protocol, "socks4", StringComparison.OrdinalIgnoreCase) ? "socks4a" : (protocol ?? "http").ToLowerInvariant();
            return string.Format("{0}://{1}:{2}", p, host, port);
        }
    }

    public sealed class ProxyPublicDto
    {
        public string id { get; set; }
        public string protocol { get; set; }
        public string host { get; set; }
        public int port { get; set; }
        public string country { get; set; }
        public string countryName { get; set; }
        public string city { get; set; }
        public string exitIp { get; set; }
        public string tiktokRegion { get; set; }
        public string tiktokCity { get; set; }
        public string tiktokLang { get; set; }
        public string latestVideoDate { get; set; }
        public int? throughputKbps { get; set; }
        public int regionTier { get; set; }
        public int? latencyMs { get; set; }
        public bool isActive { get; set; }
        public bool isCustom { get; set; }
        public bool hasAuth { get; set; }
    }

    public sealed class SourceStatDto
    {
        public string id { get; set; }
        public string label { get; set; }
        public bool ok { get; set; }
        public string mirror { get; set; }
        public string error { get; set; }
        public int loaded { get; set; }
        public int nonExcluded { get; set; }
        public int ms { get; set; }
    }

    public sealed class ScanProgressDto
    {
        public string phase { get; set; }
        public int checkedCount { get; set; }
        public int total { get; set; }
        public int stage1Passed { get; set; }
        public int verified { get; set; }
        public int sourceLoaded { get; set; }

        public ScanProgressDto()
        {
            phase = "idle";
        }
    }

    public sealed class GatewayStatsDto
    {
        public int activeTunnels { get; set; }
        public long totalTunnels { get; set; }
        public long bytesUp { get; set; }
        public long bytesDown { get; set; }
    }

    public sealed class ProxySnapshotDto
    {
        public string mode { get; set; }
        public bool usingDirectFastPath { get; set; }
        public int gatewayPort { get; set; }
        public bool ready { get; set; }
        public ProxyPublicDto activeProxy { get; set; }
        public List<ProxyPublicDto> top { get; set; }
        public int reserveCount { get; set; }
        public int cooldownCount { get; set; }
        public int failoverCount { get; set; }
        public long? lastSwitchAt { get; set; }
        public string lastSwitchReason { get; set; }
        public long? lastRefreshAt { get; set; }
        public string lastError { get; set; }
        public bool scanning { get; set; }
        public Dictionary<string, object> scanProgress { get; set; }
        public List<SourceStatDto> sources { get; set; }
        public GatewayStatsDto stats { get; set; }
        public string directCountry { get; set; }
        public string directTikTokRegion { get; set; }
        public string directTikTokCity { get; set; }
        public int? directTikTokKbps { get; set; }
        public bool directTikTokHealthy { get; set; }
        public string directLatestVideoDate { get; set; }
    }

    public sealed class ProxyCacheData
    {
        public long updatedAt { get; set; }
        public long? lastRefreshAt { get; set; }
        public string activeId { get; set; }
        public List<ProxyEntry> top { get; set; }
        public List<ProxyEntry> reserve { get; set; }
    }

    public static class ProxyUrlParser
    {
        private static readonly HashSet<string> Supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "http", "https", "socks4", "socks4a", "socks5", "socks5h"
        };

        private static readonly Regex SchemeRegex = new Regex(@"^[a-z0-9]+://", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static long NowMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        public static ProxyEntry Parse(string input, string fallbackProtocol)
        {
            string raw = (input ?? "").Trim();
            if (raw.Length == 0 || raw.Length > 512) return null;

            string normalized = SchemeRegex.IsMatch(raw) ? raw : (fallbackProtocol + "://" + raw);
            Uri uri;
            if (!Uri.TryCreate(normalized, UriKind.Absolute, out uri)) return null;

            string proto = uri.Scheme.ToLowerInvariant();
            if (!Supported.Contains(proto)) return null;
            if (proto == "socks4") proto = "socks4a";
            if (proto == "socks5h") proto = "socks5";

            string host = (uri.Host ?? "").Trim('[', ']');
            if (string.IsNullOrEmpty(host) || host.IndexOfAny(new[] { '\r', '\n', '\0', ' ', '\t' }) >= 0) return null;

            int port = uri.IsDefaultPort
                ? (proto == "https" ? 443 : proto.StartsWith("socks") ? 1080 : 8080)
                : uri.Port;
            if (port < 1 || port > 65535) return null;

            string user = null;
            string pass = null;
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                int colon = uri.UserInfo.IndexOf(':');
                if (colon >= 0)
                {
                    user = Uri.UnescapeDataString(uri.UserInfo.Substring(0, colon));
                    pass = Uri.UnescapeDataString(uri.UserInfo.Substring(colon + 1));
                }
                else
                {
                    user = Uri.UnescapeDataString(uri.UserInfo);
                }
            }

            return new ProxyEntry
            {
                Id = ProxyEntry.MakeId(proto, host, port),
                Protocol = proto,
                Host = host,
                Port = port,
                Username = string.IsNullOrEmpty(user) ? null : user,
                Password = string.IsNullOrEmpty(pass) ? null : pass
            };
        }

        public static bool IsPrivateOrInvalidHost(string host)
        {
            string h = (host ?? "").Trim().ToLowerInvariant().Trim('[', ']');
            if (h.Length == 0 || h.Length > 253) return true;
            if (h.IndexOfAny(new[] { ' ', '\t', '\r', '\n', '\0', '/', '@' }) >= 0) return true;
            if (h == "localhost" || h.EndsWith(".localhost") || h == "0.0.0.0" || h == "::1") return true;

            IPAddress ip;
            if (IPAddress.TryParse(h, out ip))
            {
                byte[] b = ip.GetAddressBytes();
                if (b.Length == 4)
                {
                    if (b[0] == 0 || b[0] == 10 || b[0] == 127) return true;
                    if (b[0] == 169 && b[1] == 254) return true;
                    if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
                    if (b[0] == 192 && b[1] == 168) return true;
                }
                else if (IPAddress.IsLoopback(ip))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool IsDisallowedTargetHost(string host)
        {
            string h = (host ?? "").Trim().ToLowerInvariant().Trim('[', ']');
            if (h.Length == 0) return true;
            if (h == "localhost" || h.EndsWith(".localhost") || h == "::1" || h == "0.0.0.0") return true;
            if (h.StartsWith("127.") || h.StartsWith("169.254.")) return true;
            return false;
        }
    }
}
