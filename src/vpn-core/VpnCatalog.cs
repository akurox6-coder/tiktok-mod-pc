using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FarvaterPc
{
    public static class VpnCatalog
    {
        // Built directly from open-source farvater-app/farvater (GPL-3.0) catalog + public MIT GitHub mirror
        public static List<VpnSource> GetBuiltInSources()
        {
            return new List<VpnSource>
            {
                new VpnSource
                {
                    Id = "zieng2-universal",
                    Title = "zieng2 / VLESS Universal",
                    Author = "zieng2",
                    Homepage = "https://github.com/zieng2/wl",
                    License = "GitHub Open",
                    Enabled = true,
                    Mirrors = new List<string>
                    {
                        "https://raw.githubusercontent.com/zieng2/wl/main/vless_universal.txt",
                        "https://codeberg.org/zieng2/wl/raw/branch/main/vless_universal.txt",
                        "https://gitlab.com/zieng2/wl/raw/main/vless_universal.txt"
                    }
                },
                new VpnSource
                {
                    Id = "zieng2-lite",
                    Title = "zieng2 / VLESS Lite",
                    Author = "zieng2",
                    Homepage = "https://github.com/zieng2/wl",
                    License = "GitHub Open",
                    Enabled = true,
                    Mirrors = new List<string>
                    {
                        "https://raw.githubusercontent.com/zieng2/wl/main/vless_lite.txt",
                        "https://codeberg.org/zieng2/wl/raw/branch/main/vless_lite.txt"
                    }
                },
                new VpnSource
                {
                    Id = "igareck-black",
                    Title = "igareck / BLACK VLESS RUS",
                    Author = "igareck",
                    Homepage = "https://github.com/igareck/vpn-configs-for-russia",
                    License = "GitHub Open",
                    Enabled = true,
                    Mirrors = new List<string>
                    {
                        "https://raw.githubusercontent.com/igareck/vpn-configs-for-russia/main/BLACK_VLESS_RUS.txt",
                        "https://cdn.jsdelivr.net/gh/igareck/vpn-configs-for-russia@main/BLACK_VLESS_RUS.txt"
                    }
                },
                new VpnSource
                {
                    Id = "rjsxrd-bypass",
                    Title = "whoahaow / rjsxrd Bypass",
                    Author = "whoahaow",
                    Homepage = "https://github.com/whoahaow/rjsxrd",
                    License = "MIT",
                    Enabled = true,
                    Mirrors = new List<string>
                    {
                        "https://cdn.jsdelivr.net/gh/whoahaow/rjsxrd@main/githubmirror/bypass/bypass-all.txt",
                        "https://raw.githubusercontent.com/whoahaow/rjsxrd/refs/heads/main/githubmirror/bypass/bypass-all.txt"
                    }
                },
                new VpnSource
                {
                    Id = "rkp-bl",
                    Title = "RKP Blacklist Mirror",
                    Author = "@RKP_channel",
                    Homepage = "https://github.com/farvater-app/farvater",
                    License = "Farvater Catalog",
                    Enabled = true,
                    Mirrors = new List<string>
                    {
                        "https://hub.mos.ru/rkp/subs/-/raw/main/bl"
                    }
                },
                new VpnSource
                {
                    Id = "kfwl-bl",
                    Title = "KfWL Auto Mirror",
                    Author = "@qkfwl",
                    Homepage = "https://github.com/farvater-app/farvater",
                    License = "Farvater Catalog",
                    Enabled = true,
                    Mirrors = new List<string>
                    {
                        "https://hub.mos.ru/kfwl/auto/raw/main/bl"
                    }
                },
                new VpnSource
                {
                    Id = "barry-far-sub1",
                    Title = "barry-far / V2ray-Config",
                    Author = "barry-far",
                    Homepage = "https://github.com/barry-far/V2ray-Config",
                    License = "GitHub Open",
                    Enabled = true,
                    Mirrors = new List<string>
                    {
                        "https://raw.githubusercontent.com/barry-far/V2ray-Config/main/Sub1.txt"
                    }
                }
            };
        }

        public static int GetRegionTier(string cc)
        {
            if (string.IsNullOrEmpty(cc)) return 3;
            switch (cc.ToUpperInvariant())
            {
                case "KZ": case "MD": case "LV": case "LT": case "EE": case "AM": case "GE": case "AZ": case "UA":
                    return 1; // Best for fresh Russian TikTok feed!
                case "PL": case "DE": case "NL": case "FI": case "CZ": case "SK": case "HU": case "RO": case "BG": case "SE": case "NO": case "AT": case "CH": case "FR": case "GB": case "TR": case "IT": case "ES":
                    return 2; // Fast EU nodes
                default:
                    return 3;
            }
        }

        public static async Task<string> FetchMirrorTextAsync(string url, int timeoutMs, CancellationToken ct)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288;
            return await Task.Run(delegate
            {
                ct.ThrowIfCancellationRequested();
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = "FarvaterPC/1.0";
                req.AllowAutoRedirect = true;
                req.MaximumAutomaticRedirections = 4;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream rs = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buf = new byte[16384];
                    int total = 0, maxBytes = 4 * 1024 * 1024;
                    int n;
                    while ((n = rs.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        total += n;
                        if (total > maxBytes) break;
                        ms.Write(buf, 0, n);
                    }
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            }, ct).ConfigureAwait(false);
        }
    }
}
