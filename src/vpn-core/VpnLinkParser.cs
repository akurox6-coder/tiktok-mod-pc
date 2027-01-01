using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace FarvaterPc
{
    public static class VpnLinkParser
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
        private static readonly HashSet<string> SupportedTransports = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "tcp", "ws", "grpc", "httpupgrade", "xhttp", "h2", "http"
        };
        private static readonly HashSet<string> SupportedSsMethods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "aes-128-gcm", "aes-256-gcm", "chacha20-ietf-poly1305", "xchacha20-ietf-poly1305",
            "2022-blake3-aes-128-gcm", "2022-blake3-aes-256-gcm", "2022-blake3-chacha20-poly1305",
            "none", "plain"
        };

        private static readonly Regex IsoTagRegex = new Regex(@"(?<![A-Za-z])(RU|KZ|BY|MD|LV|LT|EE|UA|PL|DE|NL|FR|GB|FI|SE|NO|CZ|SK|HU|RO|BG|AT|CH|IT|ES|PT|TR|AM|GE|AZ|UZ|KG|JP|KR|SG|US|CA|AU|CN|HK|TW|IR|BR|IN)(?![A-Za-z])", RegexOptions.Compiled);

        public static List<VpnNode> ParseSubscription(string text, string sourceId, int maxNodes)
        {
            List<VpnNode> results = new List<VpnNode>();
            if (string.IsNullOrWhiteSpace(text)) return results;
            string decoded = MaybeDecodeBase64Subscription(text);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string[] lines = decoded.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawLine in lines)
            {
                if (results.Count >= maxNodes) break;
                VpnNode node = ParseLine(rawLine, sourceId);
                if (node == null) continue;
                if (seen.Add(node.Id)) results.Add(node);
            }
            return results;
        }

        private static string MaybeDecodeBase64Subscription(string text)
        {
            string trimmed = text.Trim();
            if (trimmed.Contains("vless://") || trimmed.Contains("vmess://") || trimmed.Contains("trojan://") || trimmed.Contains("ss://"))
            {
                return trimmed;
            }
            string compact = trimmed.Replace("\r", "").Replace("\n", "").Replace(" ", "");
            if (compact.Length < 16) return trimmed;
            string dec = TryDecodeBase64(compact);
            if (!string.IsNullOrEmpty(dec) && (dec.Contains("://"))) return dec;
            return trimmed;
        }

        public static VpnNode ParseLine(string rawLine, string sourceId)
        {
            if (string.IsNullOrWhiteSpace(rawLine)) return null;
            string line = rawLine.Trim();
            if (line.StartsWith("#") || line.Length > 8192) return null;

            int idx = line.IndexOf("://", StringComparison.Ordinal);
            if (idx <= 0) return null;
            string scheme = line.Substring(0, idx).ToLowerInvariant();
            VpnNode node = null;
            try
            {
                if (scheme == "vless") node = ParseUriStyle(line, "vless", sourceId);
                else if (scheme == "trojan") node = ParseUriStyle(line, "trojan", sourceId);
                else if (scheme == "vmess") node = ParseVmess(line, sourceId);
                else if (scheme == "ss") node = ParseShadowsocks(line, sourceId);
            }
            catch { return null; }

            if (node == null || !IsSupported(node)) return null;
            node.CountryHint = GuessCountryHint(node.Name);
            return node;
        }

        private static VpnNode ParseUriStyle(string raw, string proto, string sourceId)
        {
            string body = raw.Substring(proto.Length + 3);
            string beforeFrag, frag;
            SplitOnce(body, '#', out beforeFrag, out frag);
            string beforeQuery, query;
            SplitOnce(beforeFrag, '?', out beforeQuery, out query);

            int at = beforeQuery.LastIndexOf('@');
            if (at <= 0) return null;
            string secret = UriDecodeSafe(beforeQuery.Substring(0, at));
            string hostPort = beforeQuery.Substring(at + 1).TrimEnd('/');
            string host;
            int port;
            if (!TryParseHostPort(hostPort, out host, out port)) return null;

            Dictionary<string, string> q = ParseQuery(query);
            if (string.IsNullOrEmpty(secret)) return null;

            return new VpnNode
            {
                Id = ComputeNodeId(proto + "|" + host + "|" + port + "|" + secret + "|" + GetStr(q, "type") + "|" + GetStr(q, "security") + "|" + GetStr(q, "sni") + "|" + GetStr(q, "path")),
                Protocol = proto,
                Name = CleanDisplayName(frag, host, port),
                Address = host,
                Port = port,
                Secret = secret,
                Params = q,
                Raw = raw,
                SourceId = sourceId ?? "manual"
            };
        }

        private static VpnNode ParseVmess(string raw, string sourceId)
        {
            string body = raw.Substring("vmess://".Length);
            string encoded, frag;
            SplitOnce(body, '#', out encoded, out frag);
            string payload = TryDecodeBase64(encoded.Trim());
            if (string.IsNullOrEmpty(payload) || !payload.TrimStart().StartsWith("{")) return null;

            Dictionary<string, object> obj = Json.Deserialize<Dictionary<string, object>>(payload);
            if (obj == null) return null;

            string host = GetObjStr(obj, "add").Trim();
            int port;
            if (!int.TryParse(GetObjStr(obj, "port"), out port) || port < 1 || port > 65535) return null;
            string uuid = GetObjStr(obj, "id").Trim();
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(uuid)) return null;

            Dictionary<string, string> p = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            p["aid"] = GetObjStr(obj, "aid");
            p["scy"] = GetObjStr(obj, "scy");
            p["type"] = GetObjStr(obj, "net");
            p["headerType"] = GetObjStr(obj, "type");
            p["host"] = GetObjStr(obj, "host");
            p["path"] = GetObjStr(obj, "path");
            p["sni"] = GetObjStr(obj, "sni");
            p["alpn"] = GetObjStr(obj, "alpn");
            p["fp"] = GetObjStr(obj, "fp");
            string tlsVal = GetObjStr(obj, "tls").ToLowerInvariant();
            p["security"] = (tlsVal == "tls" || tlsVal == "1" || tlsVal == "true") ? "tls" : "none";

            string ps = GetObjStr(obj, "ps");
            string name = !string.IsNullOrWhiteSpace(ps) ? ps.Trim() : CleanDisplayName(frag, host, port);

            return new VpnNode
            {
                Id = ComputeNodeId("vmess|" + host + "|" + port + "|" + uuid + "|" + p["type"] + "|" + p["path"]),
                Protocol = "vmess",
                Name = name,
                Address = host,
                Port = port,
                Secret = uuid,
                Params = p,
                Raw = raw,
                SourceId = sourceId ?? "manual"
            };
        }

        private static VpnNode ParseShadowsocks(string raw, string sourceId)
        {
            string body = raw.Substring("ss://".Length);
            string beforeFrag, frag;
            SplitOnce(body, '#', out beforeFrag, out frag);
            string beforeQuery, query;
            SplitOnce(beforeFrag, '?', out beforeQuery, out query);

            string method = "", pass = "", hostPort = "";
            int at = beforeQuery.LastIndexOf('@');
            if (at > 0)
            {
                string userInfo = UriDecodeSafe(beforeQuery.Substring(0, at));
                hostPort = beforeQuery.Substring(at + 1).TrimEnd('/');
                if (!userInfo.Contains(":"))
                {
                    string dec = TryDecodeBase64(userInfo);
                    if (!string.IsNullOrEmpty(dec)) userInfo = dec;
                }
                int col = userInfo.IndexOf(':');
                if (col <= 0) return null;
                method = userInfo.Substring(0, col).Trim();
                pass = userInfo.Substring(col + 1);
            }
            else
            {
                string dec = TryDecodeBase64(beforeQuery.TrimEnd('/'));
                if (string.IsNullOrEmpty(dec)) return null;
                int at2 = dec.LastIndexOf('@');
                if (at2 <= 0) return null;
                string cred = dec.Substring(0, at2);
                hostPort = dec.Substring(at2 + 1).TrimEnd('/');
                int col = cred.IndexOf(':');
                if (col <= 0) return null;
                method = cred.Substring(0, col).Trim();
                pass = cred.Substring(col + 1);
            }

            string host;
            int port;
            if (!TryParseHostPort(hostPort, out host, out port)) return null;
            if (string.IsNullOrEmpty(method) || string.IsNullOrEmpty(pass)) return null;

            Dictionary<string, string> p = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            p["method"] = method;
            p["type"] = "tcp";

            return new VpnNode
            {
                Id = ComputeNodeId("ss|" + host + "|" + port + "|" + method + "|" + pass),
                Protocol = "ss",
                Name = CleanDisplayName(frag, host, port),
                Address = host,
                Port = port,
                Secret = pass,
                Params = p,
                Raw = raw,
                SourceId = sourceId ?? "manual"
            };
        }

        private static bool IsSupported(VpnNode n)
        {
            if (string.IsNullOrWhiteSpace(n.Address) || n.Port < 1 || n.Port > 65535) return false;
            if (n.Address.Contains(" ") || n.Address.Contains("/")) return false;

            // Block private/loopback server addresses in public subscriptions (SSRF safety)
            IPAddress ip;
            if (IPAddress.TryParse(n.Address, out ip))
            {
                byte[] b = ip.GetAddressBytes();
                if (b.Length == 4)
                {
                    if (b[0] == 127 || b[0] == 10 || b[0] == 0) return false;
                    if (b[0] == 192 && b[1] == 168) return false;
                    if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
                    if (b[0] == 169 && b[1] == 254) return false;
                }
                else if (IPAddress.IsLoopback(ip)) return false;
            }
            string lowHost = n.Address.ToLowerInvariant();
            if (lowHost == "localhost" || lowHost.EndsWith(".local")) return false;

            if (n.Protocol == "vless" || n.Protocol == "vmess" || n.Protocol == "trojan")
            {
                if (!SupportedTransports.Contains(n.Transport)) return false;
                if (n.Security == "reality" && string.IsNullOrWhiteSpace(n.GetParam("pbk"))) return false;
                if (n.Protocol == "vless")
                {
                    Guid g;
                    if (!Guid.TryParse(n.Secret, out g)) return false;
                    string enc = n.GetParam("encryption");
                    if (!string.IsNullOrEmpty(enc) && !string.Equals(enc, "none", StringComparison.OrdinalIgnoreCase)) return false;
                }
                if (n.Protocol == "vmess")
                {
                    Guid g;
                    if (!Guid.TryParse(n.Secret, out g)) return false;
                }
                return true;
            }
            if (n.Protocol == "ss")
            {
                return SupportedSsMethods.Contains(n.GetParam("method"));
            }
            return false;
        }

        public static string GuessCountryHint(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            // Detect Unicode Regional Indicator flag emojis (e.g. 🇩🇪 -> DE)
            for (int i = 0; i + 3 < name.Length; i++)
            {
                if (char.IsHighSurrogate(name[i]) && char.IsLowSurrogate(name[i + 1]) &&
                    char.IsHighSurrogate(name[i + 2]) && char.IsLowSurrogate(name[i + 3]))
                {
                    int c1 = char.ConvertToUtf32(name[i], name[i + 1]);
                    int c2 = char.ConvertToUtf32(name[i + 2], name[i + 3]);
                    if (c1 >= 0x1F1E6 && c1 <= 0x1F1FF && c2 >= 0x1F1E6 && c2 <= 0x1F1FF)
                    {
                        return ((char)('A' + (c1 - 0x1F1E6))).ToString() + ((char)('A' + (c2 - 0x1F1E6))).ToString();
                    }
                }
            }
            Match m = IsoTagRegex.Match(name.ToUpperInvariant());
            if (m.Success) return m.Groups[1].Value;
            return "";
        }

        private static bool TryParseHostPort(string input, out string host, out int port)
        {
            host = null; port = 0;
            if (string.IsNullOrWhiteSpace(input)) return false;
            string s = input.Trim();
            if (s.StartsWith("["))
            {
                int close = s.IndexOf(']');
                if (close <= 1 || close + 2 >= s.Length || s[close + 1] != ':') return false;
                host = s.Substring(1, close - 1);
                return int.TryParse(s.Substring(close + 2), out port) && port >= 1 && port <= 65535;
            }
            int col = s.LastIndexOf(':');
            if (col <= 0 || col + 1 >= s.Length) return false;
            host = s.Substring(0, col).Trim();
            return host.Length > 0 && int.TryParse(s.Substring(col + 1), out port) && port >= 1 && port <= 65535;
        }

        private static Dictionary<string, string> ParseQuery(string q)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(q)) return d;
            foreach (string part in q.Split('&'))
            {
                if (string.IsNullOrEmpty(part)) continue;
                string k, v;
                SplitOnce(part, '=', out k, out v);
                k = UriDecodeSafe(k).Trim();
                if (k.Length == 0) continue;
                d[k] = UriDecodeSafe(v);
            }
            return d;
        }

        private static void SplitOnce(string s, char sep, out string left, out string right)
        {
            int idx = s.IndexOf(sep);
            if (idx < 0) { left = s; right = ""; }
            else { left = s.Substring(0, idx); right = s.Substring(idx + 1); }
        }

        private static string UriDecodeSafe(string s)
        {
            try { return Uri.UnescapeDataString((s ?? "").Replace("+", "%20")); }
            catch { return s ?? ""; }
        }

        private static string CleanDisplayName(string frag, string host, int port)
        {
            string n = UriDecodeSafe(frag).Trim();
            if (n.Length > 72) n = n.Substring(0, 72);
            return n.Length > 0 ? n : (host + ":" + port);
        }

        private static string TryDecodeBase64(string s)
        {
            try
            {
                string norm = (s ?? "").Trim().Replace('-', '+').Replace('_', '/');
                int mod = norm.Length % 4;
                if (mod == 2) norm += "==";
                else if (mod == 3) norm += "=";
                else if (mod == 1) return null;
                byte[] bytes = Convert.FromBase64String(norm);
                return Encoding.UTF8.GetString(bytes);
            }
            catch { return null; }
        }

        private static string GetStr(Dictionary<string, string> d, string k)
        {
            string v;
            return d != null && d.TryGetValue(k, out v) ? (v ?? "") : "";
        }

        private static string GetObjStr(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : "";
        }

        private static string ComputeNodeId(string raw)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(raw ?? ""));
                StringBuilder sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
