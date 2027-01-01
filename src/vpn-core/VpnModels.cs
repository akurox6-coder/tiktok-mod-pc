using System;
using System.Collections.Generic;

namespace FarvaterPc
{
    public sealed class VpnNode
    {
        public string Id { get; set; }
        public string Protocol { get; set; } // vless | vmess | trojan | ss
        public string Name { get; set; }
        public string Address { get; set; }
        public int Port { get; set; }
        public string Secret { get; set; } // uuid or password
        public Dictionary<string, string> Params { get; set; }
        public string Raw { get; set; }
        public string SourceId { get; set; }
        public string CountryHint { get; set; }
        public string Country { get; set; } // Verified via Cloudflare trace
        public string ExitIp { get; set; }
        public string Colo { get; set; }
        public int LatencyMs { get; set; }
        public long LastCheckedAt { get; set; }
        public int FailCount { get; set; }

        public VpnNode()
        {
            Params = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Country = "";
            CountryHint = "";
        }

        public string GetParam(string key)
        {
            string v;
            if (Params != null && Params.TryGetValue(key, out v)) return v ?? "";
            return "";
        }

        public string Transport
        {
            get
            {
                string t = GetParam("type");
                if (string.IsNullOrEmpty(t)) t = GetParam("net");
                t = (t ?? "tcp").Trim().ToLowerInvariant();
                if (t == "websocket") return "ws";
                if (t == "raw") return "tcp";
                if (t == "splithttp") return "xhttp";
                return t;
            }
        }

        public string Security
        {
            get
            {
                string s = GetParam("security");
                if (string.IsNullOrEmpty(s)) s = GetParam("tls");
                s = (s ?? "").Trim().ToLowerInvariant();
                if (s == "tls" || s == "1" || s == "true") return "tls";
                if (s == "reality") return "reality";
                if (Protocol == "trojan") return "tls";
                return "none";
            }
        }

        public VpnNode Clone()
        {
            VpnNode c = new VpnNode
            {
                Id = Id,
                Protocol = Protocol,
                Name = Name,
                Address = Address,
                Port = Port,
                Secret = Secret,
                Raw = Raw,
                SourceId = SourceId,
                CountryHint = CountryHint,
                Country = Country,
                ExitIp = ExitIp,
                Colo = Colo,
                LatencyMs = LatencyMs,
                LastCheckedAt = LastCheckedAt,
                FailCount = FailCount
            };
            if (Params != null)
            {
                foreach (var kv in Params) c.Params[kv.Key] = kv.Value;
            }
            return c;
        }
    }

    public sealed class VpnNodePublicDto
    {
        public string id { get; set; }
        public string protocol { get; set; }
        public string name { get; set; }
        public string address { get; set; }
        public int port { get; set; }
        public string transport { get; set; }
        public string security { get; set; }
        public string country { get; set; }
        public string colo { get; set; }
        public int latencyMs { get; set; }
        public string sourceId { get; set; }
        public bool isActive { get; set; }
        public bool verified { get; set; }
    }

    public sealed class VpnSource
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Author { get; set; }
        public string Homepage { get; set; }
        public string License { get; set; }
        public bool Enabled { get; set; }
        public bool IsCustom { get; set; }
        public List<string> Mirrors { get; set; }
        public int LastCount { get; set; }
        public string LastError { get; set; }

        public VpnSource()
        {
            Mirrors = new List<string>();
        }
    }

    public sealed class VpnSourceDto
    {
        public string id { get; set; }
        public string title { get; set; }
        public string author { get; set; }
        public string homepage { get; set; }
        public string license { get; set; }
        public bool enabled { get; set; }
        public bool isCustom { get; set; }
        public string url { get; set; }
        public int lastCount { get; set; }
        public string lastError { get; set; }
    }

    public sealed class VpnConfigData
    {
        public int socksPort { get; set; }
        public int httpPort { get; set; }
        public bool systemProxy { get; set; }
        public bool autoReconnect { get; set; }
        public bool excludeRU { get; set; }
        public bool excludeUS { get; set; }
        public List<string> excludedCountries { get; set; }
        public string preferredCountry { get; set; }
        public List<string> enabledCatalogIds { get; set; }
        public List<string> customSubUrls { get; set; }
        public List<string> manualLinks { get; set; }
        public bool minimizeToTray { get; set; }
        public string palette { get; set; } // amber | ocean | midnight | forest | berry
        public bool reduceMotion { get; set; }

        public VpnConfigData()
        {
            socksPort = 10908;
            httpPort = 10909;
            systemProxy = false;
            autoReconnect = true;
            excludeRU = true;
            excludeUS = true;
            excludedCountries = new List<string> { "RU", "US", "CN", "IR", "KP", "BY" };
            preferredCountry = "AUTO";
            enabledCatalogIds = new List<string> { "zieng2-universal", "zieng2-lite", "igareck-black", "rjsxrd-bypass", "rkp-bl", "kfwl-bl", "barry-far-sub1" };
            customSubUrls = new List<string>();
            manualLinks = new List<string>();
            minimizeToTray = false;
            palette = "amber";
            reduceMotion = false;
        }
    }

    public sealed class VpnStatusDto
    {
        public bool connected { get; set; }
        public bool connecting { get; set; }
        public bool scanning { get; set; }
        public bool xrayAvailable { get; set; }
        public string xrayVersion { get; set; }
        public int socksPort { get; set; }
        public int httpPort { get; set; }
        public bool systemProxyActive { get; set; }
        public string phase { get; set; }
        public int scanTotal { get; set; }
        public int scanChecked { get; set; }
        public int verifiedCount { get; set; }
        public int cachedCount { get; set; }
        public int failoverCount { get; set; }
        public string lastError { get; set; }
        public string exitIp { get; set; }
        public long sessionSinceMs { get; set; }
        public long rxBytes { get; set; }
        public long txBytes { get; set; }
        public long downBps { get; set; }
        public long upBps { get; set; }
        public VpnNodePublicDto activeNode { get; set; }
        public List<VpnNodePublicDto> nodes { get; set; }
        public List<VpnSourceDto> sources { get; set; }
        public VpnConfigData config { get; set; }

        public VpnStatusDto()
        {
            nodes = new List<VpnNodePublicDto>();
            sources = new List<VpnSourceDto>();
            phase = "idle";
        }
    }
}
