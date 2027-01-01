using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TikTokMod
{
    /// <summary>
    /// Local loopback HTTP/CONNECT proxy server (127.0.0.1:&lt;ephemeral&gt;).
    /// Seamlessly routes WebView2 traffic through the active upstream proxy (HTTP/HTTPS/SOCKS5/SOCKS4a)
    /// and transparently retries alternate Top-5 / reserve proxies inside a single CONNECT call before
    /// ever returning an error to the browser.
    /// </summary>
    public sealed class LocalGateway : IDisposable
    {
        private const int MaxConnectRetries = 3;
        private const int ConnectTimeoutMs = 5000;
        private const int RelayBufferSize = 65536;

        private readonly ProxyManager _proxyManager;
        private readonly ConfigStore _configStore;
        private readonly AppLogger _logger;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private TcpListener _listener;
        private bool _disposed;

        private int _vpnHttpPort;
        private volatile bool _blockAds = true;

        public void SetVpnHttpPort(int port) { _vpnHttpPort = port; }
        public void SetBlockAds(bool enabled) { _blockAds = enabled; }

        public int Port { get; private set; }

        public LocalGateway(ProxyManager proxyManager, ConfigStore configStore, AppLogger logger)
        {
            _proxyManager = proxyManager;
            _configStore = configStore;
            _logger = logger;
        }

        public void Start(int preferredPort)
        {
            if (_listener != null) return;
            _listener = new TcpListener(IPAddress.Loopback, preferredPort);
            _listener.Start(128);
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _proxyManager.SetGatewayPort(Port);
            _logger.Info("gateway", "Локальный шлюз запущен на 127.0.0.1:" + Port);
            Task.Run(delegate { return AcceptLoopAsync(); });
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                client.NoDelay = true;
                client.ReceiveBufferSize = 131072;
                client.SendBufferSize = 131072;
                Task unused = Task.Run(delegate { return HandleClientAsync(client); });
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                NetworkStream clientStream = client.GetStream();
                clientStream.ReadTimeout = 15000;
                clientStream.WriteTimeout = 15000;

                try
                {
                    Tuple<string, byte[]> reqInfo = await ReadRequestHeaderAsync(clientStream, 32768).ConfigureAwait(false);
                    if (reqInfo == null) return;

                    string headerText = reqInfo.Item1;
                    byte[] bodyPrefix = reqInfo.Item2;
                    string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    if (lines.Length == 0) return;
                    string[] parts = lines[0].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 3) return;

                    string method = parts[0].ToUpperInvariant();
                    string target = parts[1];

                    if (method == "CONNECT")
                    {
                        await HandleConnectAsync(clientStream, target, bodyPrefix).ConfigureAwait(false);
                    }
                    else
                    {
                        await HandlePlainHttpAsync(clientStream, method, target, lines, bodyPrefix).ConfigureAwait(false);
                    }
                }
                catch
                {
                    // Never allow socket errors to bubble out
                }
            }
        }

        private static async Task<Tuple<string, byte[]>> ReadRequestHeaderAsync(Stream stream, int maxBytes)
        {
            List<byte> buf = new List<byte>(512);
            byte[] chunk = new byte[1024];
            while (buf.Count < maxBytes)
            {
                int n = await stream.ReadAsync(chunk, 0, Math.Min(chunk.Length, maxBytes - buf.Count)).ConfigureAwait(false);
                if (n <= 0) return null;
                int startSearch = Math.Max(0, buf.Count - 3);
                for (int i = 0; i < n; i++) buf.Add(chunk[i]);

                byte[] arr = buf.ToArray();
                for (int i = startSearch; i <= arr.Length - 4; i++)
                {
                    if (arr[i] == 13 && arr[i + 1] == 10 && arr[i + 2] == 13 && arr[i + 3] == 10)
                    {
                        string header = Encoding.ASCII.GetString(arr, 0, i);
                        int remLen = arr.Length - (i + 4);
                        byte[] rem = new byte[remLen];
                        if (remLen > 0) Buffer.BlockCopy(arr, i + 4, rem, 0, remLen);
                        return Tuple.Create(header, rem);
                    }
                }
            }
            return null;
        }

        private static bool TryParseAuthority(string target, out string host, out int port)
        {
            host = null;
            port = 0;
            string s = (target ?? "").Trim();
            if (s.Length == 0) return false;
            if (s.StartsWith("["))
            {
                int close = s.IndexOf(']');
                if (close < 0 || close + 2 >= s.Length || s[close + 1] != ':') return false;
                host = s.Substring(1, close - 1);
                return int.TryParse(s.Substring(close + 2), out port) && port >= 1 && port <= 65535;
            }
            int idx = s.LastIndexOf(':');
            if (idx <= 0) return false;
            host = s.Substring(0, idx);
            if (host.IndexOfAny(new[] { ' ', '\t', '\r', '\n', '\0' }) >= 0) return false;
            return int.TryParse(s.Substring(idx + 1), out port) && port >= 1 && port <= 65535;
        }

        private static async Task SendRawAsync(Stream stream, string text)
        {
            byte[] b = Encoding.ASCII.GetBytes(text);
            await stream.WriteAsync(b, 0, b.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static readonly string[] BlockedAdHosts = new[]
        {
            "doubleclick.net",
            "googlesyndication.com",
            "google-analytics.com",
            "googletagmanager.com",
            "googleadservices.com",
            "adservice.google.com",
            "connect.facebook.net",
            "analytics.tiktok.com",
            "business-api.tiktok.com",
            "ads.tiktok.com",
            "ads-sg.tiktok.com",
            "ads-va.tiktok.com",
            "ads-ie.tiktok.com",
            "ads-api.tiktok.com",
            "ads-useast.tiktok.com",
            "ads-ttp.tiktokv.us",
            "ad.tiktokv.com",
            "pangleglobal.com",
            "pangle.io",
            "bytedance-ad.com"
        };

        private static readonly string[] BlockedTelemetryHosts = new[]
        {
            "mon.tiktokv.com",
            "mon-sg.tiktokv.com",
            "mon-va.tiktokv.com",
            "log-boot.tiktokv.com",
            "mcs-sg.tiktokv.com",
            "mcs-va.tiktokv.com"
        };

        private bool IsBlockedAdHost(string host)
        {
            string h = (host ?? "").ToLowerInvariant();
            if (h.StartsWith("mon16-") || h.StartsWith("mon-useast") || h.StartsWith("rtlog")) return true;
            for (int i = 0; i < BlockedTelemetryHosts.Length; i++)
            {
                string t = BlockedTelemetryHosts[i];
                if (h == t || h.EndsWith("." + t)) return true;
            }
            if (!_blockAds) return false;
            if (h.StartsWith("ads-") || h.StartsWith("ads.")) return true;
            for (int i = 0; i < BlockedAdHosts.Length; i++)
            {
                string b = BlockedAdHosts[i];
                if (h == b || h.EndsWith("." + b)) return true;
            }
            return false;
        }

        // Background telemetry / chat-WS / single-thumbnail hosts must NEVER kill a healthy feed proxy!
        private static bool IsNonCriticalHost(string host)
        {
            string h = (host ?? "").ToLowerInvariant();
            if (h.StartsWith("mon") || h.StartsWith("im-ws") || h.StartsWith("im-api") ||
                h.StartsWith("log") || h.StartsWith("rtlog") || h.StartsWith("mcs") ||
                h.StartsWith("p16-") || h.StartsWith("p19-") || h.StartsWith("sf16-") ||
                h.StartsWith("sf19-") || h.StartsWith("lf16-") || h.StartsWith("tos-"))
            {
                return true;
            }
            return false;
        }

        private async Task HandleConnectAsync(Stream clientStream, string target, byte[] prefix)
        {
            string host;
            int port;
            if (!TryParseAuthority(target, out host, out port) || ProxyUrlParser.IsDisallowedTargetHost(host))
            {
                await SendRawAsync(clientStream, "HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                return;
            }
            if (IsBlockedAdHost(host))
            {
                await SendRawAsync(clientStream, "HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                return;
            }

            AppConfig cfg = _configStore.Get();
            bool useDirect = cfg.proxyMode == "direct" || (cfg.proxyMode == "auto" && _proxyManager.IsUsingDirectFastPath());
            TcpClient upstreamClient = null;
            Stream upstreamStream = null;
            string usedProxyId = null;

            if (cfg.proxyMode == "vpn")
            {
                if (_vpnHttpPort > 0)
                {
                    try
                    {
                        ProxyEntry vpnEntry = new ProxyEntry { Id = "vpn-local", Protocol = "http", Host = "127.0.0.1", Port = _vpnHttpPort };
                        Tuple<TcpClient, Stream> tun = await ProxyTunnel.OpenTunnelAsync(vpnEntry, host, port, 8500, _cts.Token).ConfigureAwait(false);
                        upstreamClient = tun.Item1;
                        upstreamStream = tun.Item2;
                        usedProxyId = "vpn-local";
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn("vpn", "CONNECT via Xray failed (" + host + "): " + ex.Message);
                    }
                }
                if (upstreamClient == null)
                {
                    await SendRawAsync(clientStream, "HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                    return;
                }
            }
            else if (useDirect)
            {
                using (CancellationTokenSource directCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                {
                    directCts.CancelAfter(ConnectTimeoutMs);
                    upstreamClient = await ProxyTunnel.ConnectTcpAsync(host, port, directCts.Token).ConfigureAwait(false);
                    upstreamClient.ReceiveBufferSize = 131072;
                    upstreamClient.SendBufferSize = 131072;
                    upstreamStream = upstreamClient.GetStream();
                }
            }
            else
            {
                HashSet<string> attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int maxAttempts = cfg.proxyMode == "custom" ? 1 : MaxConnectRetries;

                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    List<ProxyEntry> cands = _proxyManager.GetCandidatesForTunnel(attempted);
                    if (cands.Count == 0) break;
                    ProxyEntry proxy = cands[0];
                    attempted.Add(proxy.Id);

                    Stopwatch sw = Stopwatch.StartNew();
                    try
                    {
                        Tuple<TcpClient, Stream> tun = await ProxyTunnel.OpenTunnelAsync(proxy, host, port, ConnectTimeoutMs, _cts.Token).ConfigureAwait(false);
                        upstreamClient = tun.Item1;
                        upstreamClient.NoDelay = true;
                        upstreamStream = tun.Item2;
                        usedProxyId = proxy.Id;
                        _proxyManager.ReportSuccess(proxy.Id, (int)sw.ElapsedMilliseconds);
                        break;
                    }
                    catch (Exception ex)
                    {
                        // Never put a healthy feed proxy into cooldown because of background WS/telemetry/thumbnail timeouts!
                        if (!IsNonCriticalHost(host))
                        {
                            _proxyManager.ReportFailure(proxy.Id, string.Format("connect({0}): {1}", host, ex.Message), false);
                        }
                    }
                }

                if (upstreamClient == null && cfg.allowDirectFallback && (cfg.proxyMode == "auto" || cfg.proxyMode == "proxy"))
                {
                    using (CancellationTokenSource fbCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                    {
                        fbCts.CancelAfter(ConnectTimeoutMs);
                        upstreamClient = await ProxyTunnel.ConnectTcpAsync(host, port, fbCts.Token).ConfigureAwait(false);
                        upstreamStream = upstreamClient.GetStream();
                    }
                }
            }

            if (upstreamClient == null)
            {
                await SendRawAsync(clientStream, "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                return;
            }

            using (upstreamClient)
            using (upstreamStream)
            {
                _proxyManager.TunnelOpened();
                try
                {
                    await SendRawAsync(clientStream, "HTTP/1.1 200 Connection Established\r\n\r\n").ConfigureAwait(false);
                    if (prefix != null && prefix.Length > 0)
                    {
                        await upstreamStream.WriteAsync(prefix, 0, prefix.Length).ConfigureAwait(false);
                        _proxyManager.AddBytes(prefix.Length, 0);
                    }

                    using (CancellationTokenSource relayCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                    {
                        Task up = RelayAsync(clientStream, upstreamStream, true, relayCts.Token);
                        Task down = RelayAsync(upstreamStream, clientStream, false, relayCts.Token);
                        await Task.WhenAny(up, down).ConfigureAwait(false);
                        relayCts.Cancel();
                        try { upstreamClient.Close(); } catch { }
                        try { await Task.WhenAll(up, down).ConfigureAwait(false); } catch { }
                    }
                }
                finally
                {
                    _proxyManager.TunnelClosed();
                    voidUnused(usedProxyId);
                }
            }
        }

        private async Task HandlePlainHttpAsync(Stream clientStream, string method, string target, string[] lines, byte[] bodyPrefix)
        {
            Uri uri;
            if (!Uri.TryCreate(target, UriKind.Absolute, out uri) || uri.Scheme != "http" || ProxyUrlParser.IsDisallowedTargetHost(uri.Host))
            {
                await SendRawAsync(clientStream, "HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                return;
            }

            AppConfig cfg = _configStore.Get();
            bool useDirect = cfg.proxyMode == "direct" || (cfg.proxyMode == "auto" && _proxyManager.IsUsingDirectFastPath());
            StringBuilder outReq = new StringBuilder();
            bool viaHttpProxy = false;
            ProxyEntry proxy = null;

            if (cfg.proxyMode == "vpn")
            {
                if (_vpnHttpPort <= 0)
                {
                    await SendRawAsync(clientStream, "HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                    return;
                }
                proxy = new ProxyEntry { Id = "vpn-local", Protocol = "http", Host = "127.0.0.1", Port = _vpnHttpPort };
                viaHttpProxy = true;
            }
            else if (!useDirect)
            {
                List<ProxyEntry> cands = _proxyManager.GetCandidatesForTunnel(null);
                if (cands.Count == 0)
                {
                    await SendRawAsync(clientStream, "HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                    return;
                }
                proxy = cands[0];
                viaHttpProxy = proxy.Protocol == "http";
            }

            outReq.AppendFormat("{0} {1} HTTP/1.1\r\n", method, viaHttpProxy ? uri.AbsoluteUri : uri.PathAndQuery);
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;
                if (line.StartsWith("Proxy-Connection:", StringComparison.OrdinalIgnoreCase)) continue;
                if (line.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase)) continue;
                if (line.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase)) continue;
                outReq.Append(line).Append("\r\n");
            }
            if (viaHttpProxy && (!string.IsNullOrEmpty(proxy.Username) || !string.IsNullOrEmpty(proxy.Password)))
            {
                string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes((proxy.Username ?? "") + ":" + (proxy.Password ?? "")));
                outReq.AppendFormat("Proxy-Authorization: Basic {0}\r\n", b64);
            }
            outReq.Append("Connection: close\r\n\r\n");

            TcpClient upClient = null;
            Stream upStream = null;
            bool failed = false;
            try
            {
                if (proxy == null)
                {
                    using (CancellationTokenSource c = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                    {
                        c.CancelAfter(ConnectTimeoutMs);
                        upClient = await ProxyTunnel.ConnectTcpAsync(uri.Host, uri.Port, c.Token).ConfigureAwait(false);
                        upStream = upClient.GetStream();
                    }
                }
                else if (viaHttpProxy)
                {
                    using (CancellationTokenSource c = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                    {
                        c.CancelAfter(ConnectTimeoutMs);
                        upClient = await ProxyTunnel.ConnectTcpAsync(proxy.Host, proxy.Port, c.Token).ConfigureAwait(false);
                        upStream = upClient.GetStream();
                    }
                }
                else
                {
                    Tuple<TcpClient, Stream> tun = await ProxyTunnel.OpenTunnelAsync(proxy, uri.Host, uri.Port, ConnectTimeoutMs, _cts.Token).ConfigureAwait(false);
                    upClient = tun.Item1;
                    upStream = tun.Item2;
                }

                byte[] headerBytes = Encoding.ASCII.GetBytes(outReq.ToString());
                await upStream.WriteAsync(headerBytes, 0, headerBytes.Length).ConfigureAwait(false);
                if (bodyPrefix != null && bodyPrefix.Length > 0)
                {
                    await upStream.WriteAsync(bodyPrefix, 0, bodyPrefix.Length).ConfigureAwait(false);
                }
                await upStream.FlushAsync().ConfigureAwait(false);

                using (CancellationTokenSource relayCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                {
                    Task up = RelayAsync(clientStream, upStream, true, relayCts.Token);
                    Task down = RelayAsync(upStream, clientStream, false, relayCts.Token);
                    await Task.WhenAny(up, down).ConfigureAwait(false);
                    relayCts.Cancel();
                    try { await Task.WhenAll(up, down).ConfigureAwait(false); } catch { }
                }
            }
            catch (Exception ex)
            {
                failed = true;
                if (proxy != null) _proxyManager.ReportFailure(proxy.Id, "http: " + ex.Message, false);
            }
            finally
            {
                try { if (upStream != null) upStream.Dispose(); } catch { }
                try { if (upClient != null) upClient.Close(); } catch { }
            }

            if (failed)
            {
                try { await SendRawAsync(clientStream, "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n").ConfigureAwait(false); } catch { }
            }
        }

        private async Task RelayAsync(Stream src, Stream dst, bool isUpload, CancellationToken ct)
        {
            byte[] buf = new byte[RelayBufferSize];
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    int n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                    if (n <= 0) break;
                    await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                    if (isUpload) _proxyManager.AddBytes(n, 0);
                    else _proxyManager.AddBytes(0, n);
                }
            }
            catch { }
        }

        private static void voidUnused(string s) { }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); } catch { }
            try { if (_listener != null) _listener.Stop(); } catch { }
        }
    }
}
