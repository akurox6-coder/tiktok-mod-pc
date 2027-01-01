using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TikTokMod
{
    public sealed class SourceFetchResult
    {
        public List<ProxyEntry> Candidates { get; set; }
        public List<SourceStatDto> SourceStats { get; set; }
    }

    public static class ProxySources
    {
        private sealed class SourceDef
        {
            public string Id;
            public string Label;
            public string Kind;
            public string DefaultProtocol;
            public int TimeoutMs;
            public string[] Urls;
        }

        public static readonly HashSet<string> Tier1CisBaltic = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "KZ", "BY", "MD", "AM", "GE", "AZ", "LV", "LT", "EE", "UA", "TJ"
        };

        public static readonly HashSet<string> Tier2EuropeDiaspora = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PL", "DE", "FI", "CZ", "BG", "RO", "RS", "NL", "TR", "CY", "IL", "AT",
            "SE", "SK", "HU", "ME", "HR", "GR", "FR", "GB", "IT", "ES", "CH", "NO", "DK", "BE", "IE"
        };

        private static readonly HashSet<string> DistantPenalty = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ID", "BR", "PH", "VN", "TH", "BD", "PK", "NG", "EG", "MX", "AR", "CO", "PE", "CL", "JP", "KR", "TW", "MY",
            "AU", "NZ", "ZA", "KE", "DZ", "MA", "TN", "EC", "BO", "UY", "PY", "GT", "CR", "PA", "DO", "SA", "AE", "QA", "LK", "NP", "KH", "MM", "MN"
        };

        public static int SourceCount { get { return Sources.Length; } }

        public static int GetRegionTier(string countryCode)
        {
            string cc = (countryCode ?? "").Trim().ToUpperInvariant();
            if (Tier1CisBaltic.Contains(cc)) return 1;
            if (Tier2EuropeDiaspora.Contains(cc)) return 2;
            return 3;
        }

        private static readonly HashSet<string> LowHitRegions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "IR", "CN", "KP", "SY", "CU", "IN", "UZ", "KG", "AF", "SO", "HK", "MO"
        };

        private static readonly SourceDef[] Sources = new[]
        {
            new SourceDef
            {
                Id = "monosans-json", Label = "monosans/proxies.json", Kind = "monosans-json", TimeoutMs = 8000,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/monosans/proxy-list@main/proxies.json",
                    "https://raw.githubusercontent.com/monosans/proxy-list/main/proxies.json"
                }
            },
            new SourceDef
            {
                Id = "monosans-http", Label = "monosans/http", Kind = "hostport-txt", DefaultProtocol = "http", TimeoutMs = 6500,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/monosans/proxy-list@main/proxies/http.txt",
                    "https://raw.githubusercontent.com/monosans/proxy-list/main/proxies/http.txt"
                }
            },
            new SourceDef
            {
                Id = "monosans-socks5", Label = "monosans/socks5", Kind = "hostport-txt", DefaultProtocol = "socks5", TimeoutMs = 6500,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/monosans/proxy-list@main/proxies/socks5.txt",
                    "https://raw.githubusercontent.com/monosans/proxy-list/main/proxies/socks5.txt"
                }
            },
            new SourceDef
            {
                Id = "roosterkid", Label = "roosterkid/https", Kind = "hostport-txt", DefaultProtocol = "http", TimeoutMs = 6500,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/roosterkid/openproxylist@main/HTTPS_RAW.txt",
                    "https://raw.githubusercontent.com/roosterkid/openproxylist/main/HTTPS_RAW.txt"
                }
            },
            new SourceDef
            {
                Id = "proxifly-https", Label = "proxifly/https", Kind = "uri-txt", TimeoutMs = 6500,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/proxifly/free-proxy-list@main/proxies/protocols/https/data.txt",
                    "https://raw.githubusercontent.com/proxifly/free-proxy-list/main/proxies/protocols/https/data.txt"
                }
            },
            new SourceDef
            {
                Id = "vakhov", Label = "vakhov/fresh-proxy-list", Kind = "vakhov-json", TimeoutMs = 7000,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/vakhov/fresh-proxy-list@master/proxylist.json",
                    "https://raw.githubusercontent.com/vakhov/fresh-proxy-list/master/proxylist.json"
                }
            },
            new SourceDef
            {
                Id = "ercin-https", Label = "ErcinDedeoglu/https", Kind = "hostport-txt", DefaultProtocol = "http", TimeoutMs = 6500,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/ErcinDedeoglu/proxies@main/proxies/https.txt",
                    "https://raw.githubusercontent.com/ErcinDedeoglu/proxies/main/proxies/https.txt"
                }
            },
            new SourceDef
            {
                Id = "prxchk-http", Label = "prxchk/http", Kind = "hostport-txt", DefaultProtocol = "http", TimeoutMs = 6000,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/prxchk/proxy-list@main/http.txt",
                    "https://raw.githubusercontent.com/prxchk/proxy-list/main/http.txt"
                }
            },
            new SourceDef
            {
                Id = "jetkai", Label = "jetkai/proxy-list", Kind = "jetkai-json", TimeoutMs = 7000,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/jetkai/proxy-list@main/online-proxies/json/proxies.json",
                    "https://raw.githubusercontent.com/jetkai/proxy-list/main/online-proxies/json/proxies.json"
                }
            },
            new SourceDef
            {
                Id = "iplocate", Label = "iplocate/free-proxy-list", Kind = "uri-txt", TimeoutMs = 7000,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/iplocate/free-proxy-list@main/all-proxies.txt",
                    "https://raw.githubusercontent.com/iplocate/free-proxy-list/main/all-proxies.txt"
                }
            },
            new SourceDef
            {
                Id = "zaeem-https", Label = "Zaeem20/https", Kind = "hostport-txt", DefaultProtocol = "http", TimeoutMs = 6000,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/Zaeem20/FREE_PROXIES_LIST@master/https.txt",
                    "https://raw.githubusercontent.com/Zaeem20/FREE_PROXIES_LIST/master/https.txt"
                }
            },
            new SourceDef
            {
                Id = "zaeem-socks5", Label = "Zaeem20/socks5", Kind = "hostport-txt", DefaultProtocol = "socks5", TimeoutMs = 6000,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/Zaeem20/FREE_PROXIES_LIST@master/socks5.txt",
                    "https://raw.githubusercontent.com/Zaeem20/FREE_PROXIES_LIST/master/socks5.txt"
                }
            },
            new SourceDef
            {
                Id = "clarketm", Label = "clarketm/proxy-list", Kind = "hostport-txt", DefaultProtocol = "http", TimeoutMs = 6000,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/clarketm/proxy-list@master/proxy-list-raw.txt",
                    "https://raw.githubusercontent.com/clarketm/proxy-list/master/proxy-list-raw.txt"
                }
            },
            new SourceDef
            {
                Id = "speedx-http", Label = "TheSpeedX/http", Kind = "hostport-txt", DefaultProtocol = "http", TimeoutMs = 6500,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/TheSpeedX/PROXY-List@master/http.txt",
                    "https://raw.githubusercontent.com/TheSpeedX/PROXY-List/master/http.txt"
                }
            },
            new SourceDef
            {
                Id = "speedx-socks5", Label = "TheSpeedX/socks5", Kind = "hostport-txt", DefaultProtocol = "socks5", TimeoutMs = 6500,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/TheSpeedX/PROXY-List@master/socks5.txt",
                    "https://raw.githubusercontent.com/TheSpeedX/PROXY-List/master/socks5.txt"
                }
            },
            new SourceDef
            {
                Id = "hookzof-socks5", Label = "hookzof/socks5", Kind = "hostport-txt", DefaultProtocol = "socks5", TimeoutMs = 6000,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/hookzof/socks5_list@master/proxy.txt",
                    "https://raw.githubusercontent.com/hookzof/socks5_list/master/proxy.txt"
                }
            },
            new SourceDef
            {
                Id = "murong-http", Label = "MuRongPIG/http", Kind = "hostport-txt", DefaultProtocol = "http", TimeoutMs = 6500,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/MuRongPIG/Proxy-Master@main/http.txt",
                    "https://raw.githubusercontent.com/MuRongPIG/Proxy-Master/main/http.txt"
                }
            },
            new SourceDef
            {
                Id = "murong-socks5", Label = "MuRongPIG/socks5", Kind = "hostport-txt", DefaultProtocol = "socks5", TimeoutMs = 6500,
                Urls = new[] {
                    "https://cdn.jsdelivr.net/gh/MuRongPIG/Proxy-Master@main/socks5.txt",
                    "https://raw.githubusercontent.com/MuRongPIG/Proxy-Master/main/socks5.txt"
                }
            }
        };

        private static async Task<string> FetchUrlAsync(string url, int timeoutMs, CancellationToken externalCt)
        {
            using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(externalCt))
            {
                linked.CancelAfter(timeoutMs);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = "TikTokModPC/1.0";
                req.Accept = "application/json,text/plain,*/*";
                req.AllowAutoRedirect = true;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                using (linked.Token.Register(delegate { try { req.Abort(); } catch { } }))
                using (HttpWebResponse resp = (HttpWebResponse)await req.GetResponseAsync().ConfigureAwait(false))
                {
                    if ((int)resp.StatusCode != 200) throw new WebException("HTTP " + (int)resp.StatusCode);
                    using (Stream s = resp.GetResponseStream())
                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[8192];
                        int maxBytes = 6 * 1024 * 1024;
                        int n;
                        while ((n = await s.ReadAsync(buf, 0, buf.Length, linked.Token).ConfigureAwait(false)) > 0)
                        {
                            ms.Write(buf, 0, n);
                            if (ms.Length > maxBytes) throw new IOException("Response too large");
                        }
                        return Encoding.UTF8.GetString(ms.ToArray());
                    }
                }
            }
        }

        private static async Task<Tuple<string, string>> FetchRaceAsync(SourceDef src, CancellationToken externalCt)
        {
            if (src.Urls.Length == 1)
            {
                string txt = await FetchUrlAsync(src.Urls[0], src.TimeoutMs, externalCt).ConfigureAwait(false);
                return Tuple.Create(txt, src.Urls[0]);
            }

            List<CancellationTokenSource> ctsList = new List<CancellationTokenSource>();
            List<Task<Tuple<string, string>>> tasks = new List<Task<Tuple<string, string>>>();
            for (int i = 0; i < src.Urls.Length; i++)
            {
                string u = src.Urls[i];
                CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
                ctsList.Add(cts);
                tasks.Add(Task.Run(async delegate
                {
                    string body = await FetchUrlAsync(u, src.TimeoutMs, cts.Token).ConfigureAwait(false);
                    return Tuple.Create(body, u);
                }));
            }

            Exception lastErr = null;
            while (tasks.Count > 0)
            {
                Task<Tuple<string, string>> done = await Task.WhenAny(tasks).ConfigureAwait(false);
                tasks.Remove(done);
                if (done.Status == TaskStatus.RanToCompletion)
                {
                    foreach (CancellationTokenSource c in ctsList) { try { c.Cancel(); c.Dispose(); } catch { } }
                    return done.Result;
                }
                if (done.Exception != null) lastErr = done.Exception.GetBaseException();
            }
            foreach (CancellationTokenSource c in ctsList) { try { c.Dispose(); } catch { } }
            throw lastErr ?? new IOException("All mirrors failed");
        }

        private static string GetStr(IDictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null) return v.ToString();
            return null;
        }

        private static double GetNum(IDictionary<string, object> d, string key, double def)
        {
            object v;
            double num;
            if (d != null && d.TryGetValue(key, out v) && v != null && double.TryParse(v.ToString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out num))
            {
                return num;
            }
            return def;
        }

        private static ProxyEntry MakeCandidate(string protocol, string host, int port, string country, string countryName, string city, double priority, string sourceId)
        {
            string p = (protocol ?? "http").Trim().ToLowerInvariant();
            if (p == "socks4" || p == "socks4a") p = "socks4a";
            else if (p == "socks5" || p == "socks5h") p = "socks5";
            else if (p == "https" || p == "http") p = "http";
            else return null;

            string h = (host ?? "").Trim();
            if (port < 1 || port > 65535 || ProxyUrlParser.IsPrivateOrInvalidHost(h)) return null;

            string iso = !string.IsNullOrEmpty(country) && country.Length == 2 ? country.ToUpperInvariant() : null;
            return new ProxyEntry
            {
                Id = ProxyEntry.MakeId(p, h, port),
                Protocol = p,
                Host = h,
                Port = port,
                Country = iso,
                CountryName = string.IsNullOrEmpty(countryName) ? iso : countryName,
                City = string.IsNullOrEmpty(city) ? null : city,
                Priority = priority,
                Sources = new List<string> { sourceId }
            };
        }

        private static List<ProxyEntry> ParseProxyScrape(string text, string sourceId)
        {
            List<ProxyEntry> outList = new List<ProxyEntry>();
            JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            Dictionary<string, object> root = js.Deserialize<Dictionary<string, object>>(text);
            object arrObj;
            if (root == null || !root.TryGetValue("proxies", out arrObj)) return outList;
            ArrayList arr = arrObj as ArrayList;
            if (arr == null) return outList;

            foreach (object itemObj in arr)
            {
                Dictionary<string, object> d = itemObj as Dictionary<string, object>;
                if (d == null) continue;
                object aliveObj;
                if (d.TryGetValue("alive", out aliveObj) && aliveObj is bool && !((bool)aliveObj)) continue;
                string anon = (GetStr(d, "anonymity") ?? "").ToLowerInvariant();
                if (anon == "transparent") continue;

                string proto = GetStr(d, "protocol") ?? "http";
                string ip = GetStr(d, "ip");
                int port = (int)GetNum(d, "port", 0);
                double timeoutMs = GetNum(d, "timeout", 2500);
                double uptime = GetNum(d, "uptime", 30);
                bool ssl = false;
                object sslObj;
                if (d.TryGetValue("ssl", out sslObj) && sslObj is bool) ssl = (bool)sslObj;

                string cc = null, cname = null, city = null;
                object ipdObj;
                if (d.TryGetValue("ip_data", out ipdObj))
                {
                    Dictionary<string, object> ipd = ipdObj as Dictionary<string, object>;
                    if (ipd != null)
                    {
                        cc = GetStr(ipd, "countryCode");
                        cname = GetStr(ipd, "country");
                        city = GetStr(ipd, "city");
                    }
                }

                double prio = 148 + (ssl ? 24 : 0) + (proto == "http" ? 10 : 8) + Math.Min(uptime * 0.25, 20) - Math.Min(timeoutMs / 100.0, 35);
                ProxyEntry c = MakeCandidate(proto, ip, port, cc, cname, city, prio, sourceId);
                if (c != null) outList.Add(c);
            }
            return outList;
        }

        private static List<ProxyEntry> ParseGeoNode(string text, string sourceId)
        {
            List<ProxyEntry> outList = new List<ProxyEntry>();
            JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            Dictionary<string, object> root = js.Deserialize<Dictionary<string, object>>(text);
            object arrObj;
            if (root == null || !root.TryGetValue("data", out arrObj)) return outList;
            ArrayList arr = arrObj as ArrayList;
            if (arr == null) return outList;

            foreach (object itemObj in arr)
            {
                Dictionary<string, object> d = itemObj as Dictionary<string, object>;
                if (d == null) continue;
                string anon = (GetStr(d, "anonymityLevel") ?? "").ToLowerInvariant();
                if (anon == "transparent") continue;
                string ip = GetStr(d, "ip");
                int port = (int)GetNum(d, "port", 0);
                string cc = GetStr(d, "country");
                string city = GetStr(d, "city");
                double speed = GetNum(d, "speed", 2000);

                string proto = "http";
                object protosObj;
                if (d.TryGetValue("protocols", out protosObj))
                {
                    ArrayList pl = protosObj as ArrayList;
                    if (pl != null)
                    {
                        foreach (object po in pl)
                        {
                            string ps = (po ?? "").ToString().ToLowerInvariant();
                            if (ps == "https") { proto = "http"; break; }
                            if (ps == "socks5") proto = "socks5";
                        }
                    }
                }
                double prio = 138 - Math.Min(speed / 120.0, 35) + (anon == "elite" ? 12 : 5);
                ProxyEntry c = MakeCandidate(proto, ip, port, cc, cc, city, prio, sourceId);
                if (c != null) outList.Add(c);
            }
            return outList;
        }

        private static List<ProxyEntry> ParseVakhov(string text, string sourceId)
        {
            List<ProxyEntry> outList = new List<ProxyEntry>();
            JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            ArrayList arr = js.Deserialize<ArrayList>(text);
            if (arr == null) return outList;

            foreach (object itemObj in arr)
            {
                Dictionary<string, object> d = itemObj as Dictionary<string, object>;
                if (d == null) continue;
                string ip = GetStr(d, "ip") ?? GetStr(d, "host");
                int port = (int)GetNum(d, "port", 0);
                string proto = null;
                if (GetStr(d, "ssl") == "1") proto = "http";
                else if (GetStr(d, "socks5") == "1") proto = "socks5";
                else if (GetStr(d, "http") == "1") proto = "http";
                else if (GetStr(d, "socks4") == "1") proto = "socks4a";
                if (proto == null) continue;

                double up = GetNum(d, "checks_up", 0);
                double down = GetNum(d, "checks_down", 0);
                double ratio = (up + down) > 0 ? up / (up + down) : 0.5;
                double delay = GetNum(d, "delay", 2000);
                double bonus = GetStr(d, "ssl") == "1" ? 36 : proto == "socks5" ? 20 : -30;
                double prio = 86 + bonus + ratio * 28 - Math.Min(delay / 80.0, 36);

                ProxyEntry c = MakeCandidate(proto, ip, port, GetStr(d, "country_code"), GetStr(d, "country_name"), GetStr(d, "city"), prio, sourceId);
                if (c != null) outList.Add(c);
            }
            return outList;
        }

        private static List<ProxyEntry> ParseJetkai(string text, string sourceId)
        {
            List<ProxyEntry> outList = new List<ProxyEntry>();
            JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            Dictionary<string, object> root = js.Deserialize<Dictionary<string, object>>(text);
            if (root == null) return outList;

            Tuple<string, string, double>[] order = new[]
            {
                Tuple.Create("https", "http", 96.0),
                Tuple.Create("socks5", "socks5", 82.0),
                Tuple.Create("http", "http", 48.0),
            };
            foreach (Tuple<string, string, double> row in order)
            {
                object listObj;
                if (!root.TryGetValue(row.Item1, out listObj)) continue;
                ArrayList list = listObj as ArrayList;
                if (list == null) continue;
                int limit = Math.Min(list.Count, 350);
                for (int i = 0; i < limit; i++)
                {
                    string hp = (list[i] ?? "").ToString().Trim();
                    int colon = hp.LastIndexOf(':');
                    if (colon <= 0) continue;
                    int port;
                    if (!int.TryParse(hp.Substring(colon + 1), out port)) continue;
                    ProxyEntry c = MakeCandidate(row.Item2, hp.Substring(0, colon), port, null, null, null, row.Item3, sourceId);
                    if (c != null) outList.Add(c);
                }
            }
            return outList;
        }

        private static List<ProxyEntry> ParseUriTxt(string text, string sourceId)
        {
            List<ProxyEntry> outList = new List<ProxyEntry>();
            string[] lines = (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                ProxyEntry p = ProxyUrlParser.Parse(line, "http");
                if (p == null) continue;
                if (p.Protocol == "socks4a") continue;
                double prio = line.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 102
                    : p.Protocol == "socks5" ? 84 : 46;
                ProxyEntry c = MakeCandidate(p.Protocol, p.Host, p.Port, null, null, null, prio, sourceId);
                if (c != null) outList.Add(c);
            }
            return outList;
        }

        private static List<ProxyEntry> ParseHostPortTxt(string text, string defaultProtocol, string sourceId)
        {
            List<ProxyEntry> outList = new List<ProxyEntry>();
            string[] lines = (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            double basePrio = sourceId == "roosterkid" ? 114
                : sourceId == "monosans-http" ? 136
                : sourceId == "monosans-socks5" ? 122
                : sourceId == "hookzof-socks5" ? 112
                : sourceId == "speedx-socks5" ? 104
                : sourceId == "speedx-http" ? 92
                : sourceId == "murong-socks5" ? 98
                : sourceId == "murong-http" ? 88
                : sourceId == "ercin-https" ? 94
                : sourceId == "zaeem-https" ? 96
                : sourceId == "zaeem-socks5" ? 90
                : defaultProtocol == "socks5" ? 76 : 68;

            int cap = Math.Min(lines.Length, 1200);
            for (int i = 0; i < cap; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int colon = line.LastIndexOf(':');
                if (colon <= 0) continue;
                int port;
                if (!int.TryParse(line.Substring(colon + 1).Trim(), out port)) continue;
                // Earlier lines in monosans are faster
                double orderBonus = (sourceId.StartsWith("monosans")) ? Math.Max(0, 20 - i * 0.05) : 0;
                ProxyEntry c = MakeCandidate(defaultProtocol, line.Substring(0, colon).Trim(), port, null, null, null, basePrio + orderBonus, sourceId);
                if (c != null) outList.Add(c);
            }
            return outList;
        }

        private static List<ProxyEntry> ParseMonosansJson(string text, string sourceId)
        {
            List<ProxyEntry> outList = new List<ProxyEntry>();
            JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            ArrayList arr = js.Deserialize<ArrayList>(text);
            if (arr == null) return outList;

            foreach (object itemObj in arr)
            {
                Dictionary<string, object> d = itemObj as Dictionary<string, object>;
                if (d == null) continue;
                if (!string.IsNullOrEmpty(GetStr(d, "username")) || !string.IsNullOrEmpty(GetStr(d, "password"))) continue;
                string proto = GetStr(d, "protocol") ?? "http";
                if (string.Equals(proto, "socks4", StringComparison.OrdinalIgnoreCase)) continue;
                string host = GetStr(d, "host");
                int port = (int)GetNum(d, "port", 0);
                double timeoutSec = GetNum(d, "timeout", 4.0);

                string cc = null, regCc = null, cname = null, city = null;
                object geoObj;
                if (d.TryGetValue("geolocation", out geoObj))
                {
                    Dictionary<string, object> geo = geoObj as Dictionary<string, object>;
                    if (geo != null)
                    {
                        object cObj;
                        if (geo.TryGetValue("country", out cObj))
                        {
                            Dictionary<string, object> cd = cObj as Dictionary<string, object>;
                            if (cd != null)
                            {
                                cc = GetStr(cd, "iso_code");
                                object nmObj;
                                if (cd.TryGetValue("names", out nmObj))
                                {
                                    Dictionary<string, object> nm = nmObj as Dictionary<string, object>;
                                    if (nm != null) cname = GetStr(nm, "en");
                                }
                            }
                        }
                        object rcObj;
                        if (geo.TryGetValue("registered_country", out rcObj))
                        {
                            Dictionary<string, object> rcd = rcObj as Dictionary<string, object>;
                            if (rcd != null) regCc = GetStr(rcd, "iso_code");
                        }
                        object ciObj;
                        if (geo.TryGetValue("city", out ciObj))
                        {
                            Dictionary<string, object> cid = ciObj as Dictionary<string, object>;
                            if (cid != null)
                            {
                                object nmObj;
                                if (cid.TryGetValue("names", out nmObj))
                                {
                                    Dictionary<string, object> nm = nmObj as Dictionary<string, object>;
                                    if (nm != null) city = GetStr(nm, "en");
                                }
                            }
                        }
                    }
                }

                double protoBoost = proto == "http" ? 32 : 24;
                double prio = 152 + protoBoost - Math.Min(timeoutSec * 12.0, 48.0);
                ProxyEntry c = MakeCandidate(proto, host, port, cc ?? regCc, cname, city, prio, sourceId);
                if (c != null)
                {
                    c.RegisteredCountry = !string.IsNullOrEmpty(regCc) ? regCc.ToUpperInvariant() : null;
                    c.ExitIp = GetStr(d, "exit_ip");
                    outList.Add(c);
                }
            }
            return outList;
        }

        private static List<ProxyEntry> ParseByKind(SourceDef src, string text)
        {
            switch (src.Kind)
            {
                case "monosans-json": return ParseMonosansJson(text, src.Id);
                case "proxyscrape-json": return ParseProxyScrape(text, src.Id);
                case "geonode-json": return ParseGeoNode(text, src.Id);
                case "vakhov-json": return ParseVakhov(text, src.Id);
                case "jetkai-json": return ParseJetkai(text, src.Id);
                case "uri-txt": return ParseUriTxt(text, src.Id);
                case "hostport-txt": return ParseHostPortTxt(text, src.DefaultProtocol ?? "http", src.Id);
                default: return new List<ProxyEntry>();
            }
        }

        public static async Task<SourceFetchResult> FetchAllAsync(HashSet<string> excludedSet, string preferredCountry, string feedPreset, AppLogger logger, CancellationToken ct)
        {
            Dictionary<string, ProxyEntry> dedup = new Dictionary<string, ProxyEntry>(StringComparer.OrdinalIgnoreCase);
            List<SourceStatDto> stats = new List<SourceStatDto>();
            object sync = new object();

            List<Task> tasks = new List<Task>();
            foreach (SourceDef srcDef in Sources)
            {
                SourceDef src = srcDef;
                tasks.Add(Task.Run(async delegate
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    try
                    {
                        Tuple<string, string> res = await FetchRaceAsync(src, ct).ConfigureAwait(false);
                        List<ProxyEntry> parsed = ParseByKind(src, res.Item1);
                        int kept = 0;

                        lock (sync)
                        {
                            foreach (ProxyEntry c in parsed)
                            {
                                if (!string.IsNullOrEmpty(c.Country) && excludedSet.Contains(c.Country)) continue;
                                if (!string.IsNullOrEmpty(c.RegisteredCountry) && excludedSet.Contains(c.RegisteredCountry)) continue;
                                kept++;

                                ProxyEntry existing;
                                if (dedup.TryGetValue(c.Id, out existing))
                                {
                                    existing.Priority = Math.Max(existing.Priority, c.Priority) + 14;
                                    if (string.IsNullOrEmpty(existing.Country) && !string.IsNullOrEmpty(c.Country)) existing.Country = c.Country;
                                    if (string.IsNullOrEmpty(existing.CountryName) && !string.IsNullOrEmpty(c.CountryName)) existing.CountryName = c.CountryName;
                                    if (string.IsNullOrEmpty(existing.City) && !string.IsNullOrEmpty(c.City)) existing.City = c.City;
                                    if (!existing.Sources.Contains(src.Id)) existing.Sources.Add(src.Id);
                                }
                                else
                                {
                                    dedup[c.Id] = c;
                                }
                            }

                            string mirror = res.Item2.Contains("jsdelivr") ? "jsDelivr"
                                : res.Item2.Contains("proxyscrape") ? "API"
                                : res.Item2.Contains("geonode") ? "API"
                                : "GitHub";
                            stats.Add(new SourceStatDto
                            {
                                id = src.Id, label = src.Label, ok = true, mirror = mirror,
                                loaded = parsed.Count, nonExcluded = kept, ms = (int)sw.ElapsedMilliseconds
                            });
                        }
                        if (logger != null)
                        {
                            logger.Debug("sources", string.Format("{0}: {1}/{2} за {3}мс", src.Label, kept, parsed.Count, sw.ElapsedMilliseconds));
                        }
                    }
                    catch (Exception ex)
                    {
                        lock (sync)
                        {
                            stats.Add(new SourceStatDto
                            {
                                id = src.Id, label = src.Label, ok = false,
                                error = ex.Message, loaded = 0, nonExcluded = 0, ms = (int)sw.ElapsedMilliseconds
                            });
                        }
                        if (logger != null)
                        {
                            logger.Warn("sources", string.Format("{0} недоступен: {1}", src.Label, ex.Message));
                        }
                    }
                }));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);

            string pref = !string.IsNullOrEmpty(preferredCountry) && preferredCountry != "AUTO"
                ? preferredCountry.ToUpperInvariant()
                : null;
            string preset = string.IsNullOrEmpty(feedPreset) ? "ru-global" : feedPreset;
            Random rng = new Random();
            List<ProxyEntry> ranked = new List<ProxyEntry>(dedup.Values);
            foreach (ProxyEntry c in ranked)
            {
                double score = c.Priority;
                int tier = GetRegionTier(c.Country);
                c.RegionTier = tier;

                if (pref != null && c.Country == pref)
                {
                    score += 180;
                }
                else if (!string.IsNullOrEmpty(c.Country) && LowHitRegions.Contains(c.Country))
                {
                    score -= 120;
                }
                else if (preset == "cis-baltic")
                {
                    if (tier == 1) score += 200;
                    else if (tier == 2) score += 30;
                    else if (!string.IsNullOrEmpty(c.Country)) score -= 60;
                }
                else if (preset == "eu-fast")
                {
                    if (tier == 2) score += 140;
                    else if (tier == 1) score += 90;
                    else if (!string.IsNullOrEmpty(c.Country) && DistantPenalty.Contains(c.Country)) score -= 40;
                }
                else if (preset == "ru-global")
                {
                    if (tier == 1) score += 165;
                    else if (tier == 2) score += 95;
                    else if (!string.IsNullOrEmpty(c.Country) && DistantPenalty.Contains(c.Country)) score -= 45;
                }
                else
                {
                    if (!string.IsNullOrEmpty(c.Country)) score += 12;
                }

                if (c.Protocol == "socks4a") score -= 50;
                score += rng.NextDouble() * 14.0;
                c.Priority = score;
            }
            ranked.Sort(delegate (ProxyEntry a, ProxyEntry b) { return b.Priority.CompareTo(a.Priority); });

            // Interleave buckets so one stale GeoIP-labeled source cannot starve fast unlabeled sources (like monosans/http)
            List<ProxyEntry> tier12 = new List<ProxyEntry>();
            List<ProxyEntry> monosansFast = new List<ProxyEntry>();
            List<ProxyEntry> others = new List<ProxyEntry>();
            foreach (ProxyEntry c in ranked)
            {
                if (c.Sources.Contains("monosans-json") || c.Sources.Contains("monosans-http") || c.Sources.Contains("monosans-socks5") ||
                    c.Sources.Contains("hookzof-socks5") || c.Sources.Contains("speedx-socks5") || c.Sources.Contains("murong-socks5"))
                {
                    if (c.RegionTier == 1 || c.RegionTier == 2) tier12.Add(c);
                    else monosansFast.Add(c);
                }
                else if (c.RegionTier == 1 || c.RegionTier == 2)
                {
                    tier12.Add(c);
                }
                else
                {
                    others.Add(c);
                }
            }

            List<ProxyEntry> mixed = new List<ProxyEntry>(ranked.Count);
            int i1 = 0, i2 = 0, i3 = 0;
            while (i1 < tier12.Count || i2 < monosansFast.Count || i3 < others.Count)
            {
                for (int k = 0; k < 2 && i1 < tier12.Count; k++) mixed.Add(tier12[i1++]);
                for (int k = 0; k < 2 && i2 < monosansFast.Count; k++) mixed.Add(monosansFast[i2++]);
                if (i3 < others.Count) mixed.Add(others[i3++]);
            }

            stats.Sort(delegate (SourceStatDto a, SourceStatDto b) { return string.Compare(a.label, b.label, StringComparison.OrdinalIgnoreCase); });

            return new SourceFetchResult { Candidates = mixed, SourceStats = stats };
        }
    }
}
