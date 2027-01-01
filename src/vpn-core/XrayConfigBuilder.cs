using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace FarvaterPc
{
    // Ports farvater-app/farvater's XrayConfigBuilder (GPL-3.0) to C# .NET 4.8.
    // Strictly binds inbounds to 127.0.0.1 ONLY (never 0.0.0.0).
    public static class XrayConfigBuilder
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };

        public static string BuildSingleConfig(VpnNode node, int socksPort, int httpPort)
        {
            var inbounds = new List<object>
            {
                new Dictionary<string, object>
                {
                    { "tag", "socks" },
                    { "listen", "127.0.0.1" },
                    { "port", socksPort },
                    { "protocol", "socks" },
                    { "settings", new Dictionary<string, object> { { "auth", "noauth" }, { "udp", true } } },
                    { "sniffing", new Dictionary<string, object> { { "enabled", true }, { "destOverride", new[] { "http", "tls", "quic" } }, { "routeOnly", true } } }
                },
                new Dictionary<string, object>
                {
                    { "tag", "http" },
                    { "listen", "127.0.0.1" },
                    { "port", httpPort },
                    { "protocol", "http" },
                    { "settings", new Dictionary<string, object> { { "allowTransparent", false } } },
                    { "sniffing", new Dictionary<string, object> { { "enabled", true }, { "destOverride", new[] { "http", "tls", "quic" } }, { "routeOnly", true } } }
                }
            };

            var outbounds = new List<object>
            {
                BuildOutbound(node, "proxy"),
                new Dictionary<string, object> { { "tag", "direct" }, { "protocol", "freedom" } },
                new Dictionary<string, object> { { "tag", "block" }, { "protocol", "blackhole" } }
            };

            var rules = new List<object>
            {
                new Dictionary<string, object>
                {
                    { "type", "field" },
                    { "ip", new[] { "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "::1/128" } },
                    { "outboundTag", "direct" }
                }
            };

            var root = new Dictionary<string, object>
            {
                { "log", new Dictionary<string, object> { { "loglevel", "warning" } } },
                { "inbounds", inbounds },
                { "outbounds", outbounds },
                { "routing", new Dictionary<string, object> { { "domainStrategy", "AsIs" }, { "rules", rules } } }
            };
            return Json.Serialize(root);
        }

        public static bool IsSafeForBatch(VpnNode n)
        {
            if (n == null || string.IsNullOrWhiteSpace(n.Address) || n.Port < 1 || n.Port > 65535) return false;
            string p = (n.Protocol ?? "").ToLowerInvariant();
            if (p != "vless" && p != "vmess" && p != "trojan" && p != "ss") return false;
            if (string.IsNullOrWhiteSpace(n.Secret)) return false;
            string net = n.Transport;
            if (net != "tcp" && net != "ws" && net != "grpc" && net != "httpupgrade" && net != "xhttp" && net != "h2" && net != "http") return false;
            if (n.Security == "reality")
            {
                string pbk = n.GetParam("pbk");
                if (string.IsNullOrWhiteSpace(pbk) || pbk.Length < 32) return false;
            }
            if (p == "ss" && string.IsNullOrWhiteSpace(n.GetParam("method"))) return false;
            return true;
        }

        // Single xray.exe instance routing N ephemeral localhost HTTP ports 1-to-1 to N candidate nodes!
        // Probes 30-40 real encrypted Xray/VLESS Reality tunnels in parallel in ~7 seconds.
        public static string BuildBatchProbeConfig(List<KeyValuePair<int, VpnNode>> portNodePairs)
        {
            var inbounds = new List<object>();
            var outbounds = new List<object>();
            var rules = new List<object>();

            for (int i = 0; i < portNodePairs.Count; i++)
            {
                int port = portNodePairs[i].Key;
                VpnNode n = portNodePairs[i].Value;
                string inTag = "in-" + i;
                string outTag = "out-" + i;

                inbounds.Add(new Dictionary<string, object>
                {
                    { "tag", inTag },
                    { "listen", "127.0.0.1" },
                    { "port", port },
                    { "protocol", "http" },
                    { "settings", new Dictionary<string, object> { { "allowTransparent", false } } }
                });
                outbounds.Add(BuildOutbound(n, outTag));
                rules.Add(new Dictionary<string, object>
                {
                    { "type", "field" },
                    { "inboundTag", new[] { inTag } },
                    { "outboundTag", outTag }
                });
            }
            outbounds.Add(new Dictionary<string, object> { { "tag", "block" }, { "protocol", "blackhole" } });

            var root = new Dictionary<string, object>
            {
                { "log", new Dictionary<string, object> { { "loglevel", "error" } } },
                { "inbounds", inbounds },
                { "outbounds", outbounds },
                { "routing", new Dictionary<string, object> { { "domainStrategy", "AsIs" }, { "rules", rules } } }
            };
            return Json.Serialize(root);
        }

        public static Dictionary<string, object> BuildOutbound(VpnNode n, string tag)
        {
            var d = new Dictionary<string, object>();
            d["tag"] = tag;

            // Xray 26.x flat outbound settings (matches farvater-app/farvater XrayConfigBuilder.kt!)
            if (n.Protocol == "vless")
            {
                d["protocol"] = "vless";
                var st = new Dictionary<string, object>
                {
                    { "address", n.Address },
                    { "port", n.Port },
                    { "id", n.Secret },
                    { "encryption", string.IsNullOrEmpty(n.GetParam("encryption")) ? "none" : n.GetParam("encryption") }
                };
                string flow = n.GetParam("flow");
                if (!string.IsNullOrEmpty(flow) && n.Transport == "tcp" && (n.Security == "tls" || n.Security == "reality")) st["flow"] = flow;
                d["settings"] = st;
                d["streamSettings"] = BuildStream(n);
            }
            else if (n.Protocol == "vmess")
            {
                d["protocol"] = "vmess";
                int aid = 0;
                int.TryParse(n.GetParam("aid"), out aid);
                string scy = n.GetParam("scy");
                if (string.IsNullOrEmpty(scy)) scy = "auto";
                d["settings"] = new Dictionary<string, object>
                {
                    { "address", n.Address },
                    { "port", n.Port },
                    { "id", n.Secret },
                    { "alterId", aid },
                    { "security", scy }
                };
                d["streamSettings"] = BuildStream(n);
            }
            else if (n.Protocol == "trojan")
            {
                d["protocol"] = "trojan";
                d["settings"] = new Dictionary<string, object>
                {
                    { "address", n.Address },
                    { "port", n.Port },
                    { "password", n.Secret }
                };
                d["streamSettings"] = BuildStream(n);
            }
            else // ss
            {
                d["protocol"] = "shadowsocks";
                d["settings"] = new Dictionary<string, object>
                {
                    { "address", n.Address },
                    { "port", n.Port },
                    { "method", n.GetParam("method") },
                    { "password", n.Secret }
                };
                d["streamSettings"] = new Dictionary<string, object> { { "network", "tcp" } };
            }
            return d;
        }

        private static Dictionary<string, object> BuildStream(VpnNode n)
        {
            string network = n.Transport;
            string security = n.Security;
            string sni = FirstNonEmpty(n.GetParam("sni"), n.GetParam("peer"), n.GetParam("host"));
            string fp = FirstNonEmpty(n.GetParam("fp"), "chrome");
            string host = n.GetParam("host");
            string path = n.GetParam("path");

            var st = new Dictionary<string, object>
            {
                { "network", network },
                { "security", security }
            };

            if (security == "tls")
            {
                var tls = new Dictionary<string, object>
                {
                    { "fingerprint", fp }
                };
                if (!string.IsNullOrEmpty(sni)) tls["serverName"] = sni;
                string alpn = n.GetParam("alpn");
                if (!string.IsNullOrEmpty(alpn))
                {
                    var arr = new List<string>();
                    foreach (string part in alpn.Split(',')) { string t = part.Trim(); if (t.Length > 0) arr.Add(t); }
                    if (arr.Count > 0) tls["alpn"] = arr.ToArray();
                }
                st["tlsSettings"] = tls;
            }
            else if (security == "reality")
            {
                var real = new Dictionary<string, object>
                {
                    { "serverName", sni ?? "" },
                    { "fingerprint", fp },
                    { "publicKey", n.GetParam("pbk") },
                    { "shortId", n.GetParam("sid") }
                };
                string spx = n.GetParam("spx");
                if (!string.IsNullOrEmpty(spx)) real["spiderX"] = spx;
                st["realitySettings"] = real;
            }

            if (network == "ws")
            {
                var ws = new Dictionary<string, object>();
                ws["path"] = string.IsNullOrEmpty(path) ? "/" : path;
                if (!string.IsNullOrEmpty(host)) ws["headers"] = new Dictionary<string, object> { { "Host", host } };
                st["wsSettings"] = ws;
            }
            else if (network == "grpc")
            {
                string sn = FirstNonEmpty(n.GetParam("serviceName"), path);
                st["grpcSettings"] = new Dictionary<string, object> { { "serviceName", sn }, { "multiMode", n.GetParam("mode") == "multi" } };
            }
            else if (network == "httpupgrade")
            {
                var hu = new Dictionary<string, object> { { "path", string.IsNullOrEmpty(path) ? "/" : path } };
                if (!string.IsNullOrEmpty(host)) hu["host"] = host;
                st["httpupgradeSettings"] = hu;
            }
            else if (network == "xhttp")
            {
                var xh = new Dictionary<string, object> { { "path", string.IsNullOrEmpty(path) ? "/" : path } };
                if (!string.IsNullOrEmpty(host)) xh["host"] = host;
                string mode = n.GetParam("mode");
                if (!string.IsNullOrEmpty(mode)) xh["mode"] = mode;
                st["xhttpSettings"] = xh;
            }
            else if (network == "h2" || network == "http")
            {
                var h2 = new Dictionary<string, object> { { "path", string.IsNullOrEmpty(path) ? "/" : path } };
                if (!string.IsNullOrEmpty(host)) h2["host"] = new[] { host };
                st["httpSettings"] = h2;
            }

            return st;
        }

        private static string FirstNonEmpty(params string[] vals)
        {
            foreach (string v in vals) if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            return "";
        }
    }
}
