using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TikTokMod
{
    public sealed class HttpsProbeResponse
    {
        public int StatusCode { get; set; }
        public Dictionary<string, string> Headers { get; set; }
        public string Body { get; set; }
        public int ConnectMs { get; set; }
        public int LatencyMs { get; set; }
    }

    public static class ProxyTunnel
    {
        private const SslProtocols SafeTlsProtocols = SslProtocols.Tls12 | (SslProtocols)12288; // TLS 1.2 + 1.3 where supported
        private const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/145.0.0.0 Safari/537.36";

        private static async Task ReadExactAsync(Stream stream, byte[] buffer, int count, CancellationToken ct)
        {
            int offset = 0;
            while (offset < count)
            {
                ct.ThrowIfCancellationRequested();
                int read = await stream.ReadAsync(buffer, offset, count - offset, ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    throw new IOException("Proxy closed connection unexpectedly");
                }
                offset += read;
            }
        }

        private static async Task<Tuple<string, byte[]>> ReadHttpHeaderWithPrefixAsync(Stream stream, int maxBytes, CancellationToken ct)
        {
            List<byte> bytes = new List<byte>(4096);
            byte[] buf = new byte[4096];
            while (bytes.Count < maxBytes)
            {
                ct.ThrowIfCancellationRequested();
                int n = await stream.ReadAsync(buf, 0, Math.Min(buf.Length, maxBytes - bytes.Count), ct).ConfigureAwait(false);
                if (n <= 0) throw new IOException("Proxy closed during HTTP header read");
                int searchFrom = Math.Max(0, bytes.Count - 3);
                for (int i = 0; i < n; i++) bytes.Add(buf[i]);
                int endLimit = bytes.Count - 4;
                for (int i = searchFrom; i <= endLimit; i++)
                {
                    if (bytes[i] == (byte)'\r' && bytes[i + 1] == (byte)'\n' &&
                        bytes[i + 2] == (byte)'\r' && bytes[i + 3] == (byte)'\n')
                    {
                        byte[] all = bytes.ToArray();
                        string header = Encoding.ASCII.GetString(all, 0, i);
                        int remLen = all.Length - (i + 4);
                        byte[] prefix = new byte[remLen];
                        if (remLen > 0) Buffer.BlockCopy(all, i + 4, prefix, 0, remLen);
                        return Tuple.Create(header, prefix);
                    }
                }
            }
            throw new IOException("HTTP header too large");
        }

        private static async Task<string> ReadHttpHeaderAsync(Stream stream, int maxBytes, CancellationToken ct)
        {
            List<byte> bytes = new List<byte>(256);
            byte[] one = new byte[1];
            int match = 0; // tracks \r\n\r\n (used for CONNECT where zero body bytes follow)
            while (bytes.Count < maxBytes)
            {
                ct.ThrowIfCancellationRequested();
                int n = await stream.ReadAsync(one, 0, 1, ct).ConfigureAwait(false);
                if (n <= 0) throw new IOException("Proxy closed during CONNECT handshake");
                byte b = one[0];
                bytes.Add(b);
                if ((match == 0 && b == (byte)'\r') ||
                    (match == 1 && b == (byte)'\n') ||
                    (match == 2 && b == (byte)'\r') ||
                    (match == 3 && b == (byte)'\n'))
                {
                    match++;
                    if (match == 4)
                    {
                        return Encoding.ASCII.GetString(bytes.ToArray(), 0, bytes.Count - 4);
                    }
                }
                else
                {
                    match = b == (byte)'\r' ? 1 : 0;
                }
            }
            throw new IOException("Proxy CONNECT header too large");
        }

        public static async Task<TcpClient> ConnectTcpAsync(string host, int port, CancellationToken ct)
        {
            TcpClient client = new TcpClient();
            client.NoDelay = true;
            try
            {
                using (ct.Register(delegate { try { client.Close(); } catch { } }))
                {
                    await client.ConnectAsync(host, port).ConfigureAwait(false);
                }
                ct.ThrowIfCancellationRequested();
                return client;
            }
            catch
            {
                try { client.Close(); } catch { }
                if (ct.IsCancellationRequested) throw new TimeoutException("TCP connect timeout");
                throw;
            }
        }

        /// <summary>
        /// Opens a raw stream through the specified proxy (HTTP, HTTPS, SOCKS5, SOCKS4a)
        /// to targetHost:targetPort. Caller owns both ReturnedStream and OutTcpClient disposal.
        /// Strict TLS verification is ALWAYS enforced for HTTPS proxies.
        /// </summary>
        public static async Task<Tuple<TcpClient, Stream>> OpenTunnelAsync(ProxyEntry proxy, string targetHost, int targetPort, int timeoutMs, CancellationToken externalCt)
        {
            using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(externalCt))
            {
                linked.CancelAfter(timeoutMs);
                CancellationToken ct = linked.Token;

                TcpClient client = await ConnectTcpAsync(proxy.Host, proxy.Port, ct).ConfigureAwait(false);
                Stream stream = client.GetStream();

                // Critical for .NET Framework 4.8: NetworkStream.ReadAsync ignores CancellationToken
                // once a read starts, so closing the socket on cancel guarantees hard timeout aborts.
                using (ct.Register(delegate
                {
                    try { stream.Dispose(); } catch { }
                    try { client.Close(); } catch { }
                }))
                {
                    try
                    {
                        if (proxy.Protocol == "https")
                        {
                            SslStream sslProxy = new SslStream(stream, false); // Default strict cert validation
                            await sslProxy.AuthenticateAsClientAsync(proxy.Host, null, SafeTlsProtocols, true).ConfigureAwait(false);
                            stream = sslProxy;
                        }

                        if (proxy.Protocol == "http" || proxy.Protocol == "https")
                        {
                            await HandshakeHttpConnectAsync(stream, proxy, targetHost, targetPort, ct).ConfigureAwait(false);
                        }
                        else if (proxy.Protocol == "socks5")
                        {
                            await HandshakeSocks5Async(stream, proxy, targetHost, targetPort, ct).ConfigureAwait(false);
                        }
                        else if (proxy.Protocol == "socks4a" || proxy.Protocol == "socks4")
                        {
                            await HandshakeSocks4aAsync(stream, proxy, targetHost, targetPort, ct).ConfigureAwait(false);
                        }
                        else
                        {
                            throw new NotSupportedException("Unsupported proxy protocol: " + proxy.Protocol);
                        }

                        return Tuple.Create(client, stream);
                    }
                    catch
                    {
                        try { stream.Dispose(); } catch { }
                        try { client.Close(); } catch { }
                        if (ct.IsCancellationRequested && !externalCt.IsCancellationRequested)
                        {
                            throw new TimeoutException("Proxy handshake timeout");
                        }
                        throw;
                    }
                }
            }
        }

        private static async Task HandshakeHttpConnectAsync(Stream stream, ProxyEntry proxy, string targetHost, int targetPort, CancellationToken ct)
        {
            string authority = targetHost.Contains(":") ? string.Format("[{0}]:{1}", targetHost, targetPort) : string.Format("{0}:{1}", targetHost, targetPort);
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat("CONNECT {0} HTTP/1.1\r\nHost: {0}\r\nProxy-Connection: keep-alive\r\n", authority);
            if (!string.IsNullOrEmpty(proxy.Username) || !string.IsNullOrEmpty(proxy.Password))
            {
                string raw = (proxy.Username ?? "") + ":" + (proxy.Password ?? "");
                string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
                sb.AppendFormat("Proxy-Authorization: Basic {0}\r\n", b64);
            }
            sb.Append("\r\n");

            byte[] reqBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(reqBytes, 0, reqBytes.Length, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            string header = await ReadHttpHeaderAsync(stream, 16384, ct).ConfigureAwait(false);
            int lineEnd = header.IndexOf("\r\n", StringComparison.Ordinal);
            string statusLine = lineEnd >= 0 ? header.Substring(0, lineEnd) : header;
            string[] parts = statusLine.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int code;
            if (parts.Length < 2 || !parts[0].StartsWith("HTTP/1.", StringComparison.OrdinalIgnoreCase) || !int.TryParse(parts[1], out code))
            {
                throw new IOException("Invalid HTTP proxy response: " + (statusLine.Length > 60 ? statusLine.Substring(0, 60) : statusLine));
            }
            if (code < 200 || code >= 300)
            {
                throw new IOException("HTTP proxy CONNECT status " + code);
            }
        }

        private static async Task HandshakeSocks5Async(Stream stream, ProxyEntry proxy, string targetHost, int targetPort, CancellationToken ct)
        {
            bool hasAuth = !string.IsNullOrEmpty(proxy.Username) || !string.IsNullOrEmpty(proxy.Password);
            byte[] greeting = hasAuth ? new byte[] { 0x05, 0x02, 0x00, 0x02 } : new byte[] { 0x05, 0x01, 0x00 };
            await stream.WriteAsync(greeting, 0, greeting.Length, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            byte[] choice = new byte[2];
            await ReadExactAsync(stream, choice, 2, ct).ConfigureAwait(false);
            if (choice[0] != 0x05) throw new IOException("SOCKS5 invalid version: " + choice[0]);
            if (choice[1] == 0xFF) throw new IOException("SOCKS5 no acceptable auth method");

            if (choice[1] == 0x02)
            {
                byte[] uBytes = Encoding.UTF8.GetBytes(proxy.Username ?? "");
                byte[] pBytes = Encoding.UTF8.GetBytes(proxy.Password ?? "");
                if (uBytes.Length > 255 || pBytes.Length > 255) throw new IOException("SOCKS5 credentials too long");
                byte[] auth = new byte[3 + uBytes.Length + pBytes.Length];
                auth[0] = 0x01;
                auth[1] = (byte)uBytes.Length;
                Buffer.BlockCopy(uBytes, 0, auth, 2, uBytes.Length);
                auth[2 + uBytes.Length] = (byte)pBytes.Length;
                Buffer.BlockCopy(pBytes, 0, auth, 3 + uBytes.Length, pBytes.Length);
                await stream.WriteAsync(auth, 0, auth.Length, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);

                byte[] authResp = new byte[2];
                await ReadExactAsync(stream, authResp, 2, ct).ConfigureAwait(false);
                if (authResp[1] != 0x00) throw new IOException("SOCKS5 authentication failed");
            }
            else if (choice[1] != 0x00)
            {
                throw new IOException("SOCKS5 unsupported auth method: " + choice[1]);
            }

            List<byte> req = new List<byte>(32);
            req.Add(0x05); req.Add(0x01); req.Add(0x00);

            IPAddress ip;
            if (IPAddress.TryParse(targetHost, out ip))
            {
                byte[] ipBytes = ip.GetAddressBytes();
                req.Add(ipBytes.Length == 4 ? (byte)0x01 : (byte)0x04);
                req.AddRange(ipBytes);
            }
            else
            {
                byte[] hBytes = Encoding.UTF8.GetBytes(targetHost);
                if (hBytes.Length > 255) throw new IOException("SOCKS5 hostname too long");
                req.Add(0x03);
                req.Add((byte)hBytes.Length);
                req.AddRange(hBytes);
            }
            req.Add((byte)((targetPort >> 8) & 0xFF));
            req.Add((byte)(targetPort & 0xFF));

            byte[] reqArr = req.ToArray();
            await stream.WriteAsync(reqArr, 0, reqArr.Length, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            byte[] head = new byte[4];
            await ReadExactAsync(stream, head, 4, ct).ConfigureAwait(false);
            if (head[0] != 0x05) throw new IOException("SOCKS5 bad reply version");
            if (head[1] != 0x00) throw new IOException("SOCKS5 connect rejected code " + head[1]);

            if (head[3] == 0x01)
            {
                await ReadExactAsync(stream, new byte[6], 6, ct).ConfigureAwait(false);
            }
            else if (head[3] == 0x04)
            {
                await ReadExactAsync(stream, new byte[18], 18, ct).ConfigureAwait(false);
            }
            else if (head[3] == 0x03)
            {
                byte[] lenBuf = new byte[1];
                await ReadExactAsync(stream, lenBuf, 1, ct).ConfigureAwait(false);
                int skip = lenBuf[0] + 2;
                await ReadExactAsync(stream, new byte[skip], skip, ct).ConfigureAwait(false);
            }
            else
            {
                throw new IOException("SOCKS5 unknown ATYP " + head[3]);
            }
        }

        private static async Task HandshakeSocks4aAsync(Stream stream, ProxyEntry proxy, string targetHost, int targetPort, CancellationToken ct)
        {
            byte[] uBytes = Encoding.UTF8.GetBytes(proxy.Username ?? "");
            List<byte> pkt = new List<byte>(64);
            pkt.Add(0x04);
            pkt.Add(0x01);
            pkt.Add((byte)((targetPort >> 8) & 0xFF));
            pkt.Add((byte)(targetPort & 0xFF));

            IPAddress ip;
            if (IPAddress.TryParse(targetHost, out ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                pkt.AddRange(ip.GetAddressBytes());
                pkt.AddRange(uBytes);
                pkt.Add(0x00);
            }
            else
            {
                pkt.Add(0x00); pkt.Add(0x00); pkt.Add(0x00); pkt.Add(0x01);
                pkt.AddRange(uBytes);
                pkt.Add(0x00);
                pkt.AddRange(Encoding.UTF8.GetBytes(targetHost));
                pkt.Add(0x00);
            }

            byte[] arr = pkt.ToArray();
            await stream.WriteAsync(arr, 0, arr.Length, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            byte[] resp = new byte[8];
            await ReadExactAsync(stream, resp, 8, ct).ConfigureAwait(false);
            if (resp[1] != 0x5A) throw new IOException("SOCKS4a rejected code " + resp[1]);
        }

        /// <summary>
        /// Performs an HTTPS GET request through `proxy` (or directly if null) with STRICT TLS cert validation.
        /// Rejects any MITM/self-signed/mismatched certificates automatically.
        /// </summary>
        public static async Task<HttpsProbeResponse> HttpsGetAsync(ProxyEntry proxy, string urlStr, int timeoutMs, int maxBodyBytes, CancellationToken externalCt)
        {
            Uri uri = new Uri(urlStr);
            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Only https:// URLs supported");
            }
            string targetHost = uri.Host.Trim('[', ']');
            int targetPort = uri.IsDefaultPort ? 443 : uri.Port;
            Stopwatch sw = Stopwatch.StartNew();

            using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(externalCt))
            {
                linked.CancelAfter(timeoutMs);
                CancellationToken ct = linked.Token;

                TcpClient client = null;
                Stream inner = null;
                SslStream tls = null;

                try
                {
                    if (proxy != null)
                    {
                        Tuple<TcpClient, Stream> tun = await OpenTunnelAsync(proxy, targetHost, targetPort, timeoutMs, ct).ConfigureAwait(false);
                        client = tun.Item1;
                        inner = tun.Item2;
                    }
                    else
                    {
                        client = await ConnectTcpAsync(targetHost, targetPort, ct).ConfigureAwait(false);
                        inner = client.GetStream();
                    }

                    int connectMs = (int)sw.ElapsedMilliseconds;
                    // Default SslStream validation => STRICT certificate verification (zero MITM bypass)
                    tls = new SslStream(inner, false);
                    using (ct.Register(delegate { try { client.Close(); } catch { } }))
                    {
                        await tls.AuthenticateAsClientAsync(targetHost, null, SafeTlsProtocols, false).ConfigureAwait(false);

                        StringBuilder req = new StringBuilder();
                        req.AppendFormat("GET {0} HTTP/1.1\r\n", uri.PathAndQuery);
                        req.AppendFormat("Host: {0}\r\n", uri.IsDefaultPort ? uri.Host : (uri.Host + ":" + uri.Port));
                        req.AppendFormat("User-Agent: {0}\r\n", DefaultUserAgent);
                        req.Append("Accept: text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8\r\n");
                        req.Append("Accept-Language: ru,ru-KZ;q=0.9,ru-BY;q=0.8,en;q=0.4\r\n");
                        req.Append("Accept-Encoding: identity\r\nConnection: close\r\n\r\n");

                        byte[] reqBytes = Encoding.ASCII.GetBytes(req.ToString());
                        await tls.WriteAsync(reqBytes, 0, reqBytes.Length, ct).ConfigureAwait(false);
                        await tls.FlushAsync(ct).ConfigureAwait(false);

                        Tuple<string, byte[]> headerRes = await ReadHttpHeaderWithPrefixAsync(tls, 32768, ct).ConfigureAwait(false);
                        string rawHeader = headerRes.Item1;
                        byte[] bodyPrefix = headerRes.Item2;
                        Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        string[] lines = rawHeader.Split(new[] { "\r\n" }, StringSplitOptions.None);
                        if (lines.Length == 0) throw new IOException("Empty HTTP status line");
                        string[] sp = lines[0].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        int statusCode;
                        if (sp.Length < 2 || !sp[0].StartsWith("HTTP/1.", StringComparison.OrdinalIgnoreCase) || !int.TryParse(sp[1], out statusCode))
                        {
                            throw new IOException("Malformed HTTP status line");
                        }
                        for (int i = 1; i < lines.Length; i++)
                        {
                            int colon = lines[i].IndexOf(':');
                            if (colon > 0)
                            {
                                headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                            }
                        }

                        MemoryStream bodyBuf = new MemoryStream();
                        if (bodyPrefix != null && bodyPrefix.Length > 0)
                        {
                            int take = Math.Min(bodyPrefix.Length, maxBodyBytes);
                            bodyBuf.Write(bodyPrefix, 0, take);
                        }
                        byte[] tmp = new byte[8192];
                        while (bodyBuf.Length < maxBodyBytes)
                        {
                            // Stop early once we have enough HTML to inspect TikTok's region or WAF marker
                            if (maxBodyBytes <= 32768 && bodyBuf.Length >= 1500)
                            {
                                string soFar = Encoding.UTF8.GetString(bodyBuf.ToArray());
                                if (soFar.Contains("\"region\":\"") || soFar.Contains("_wafchallengeid"))
                                {
                                    break;
                                }
                            }
                            int n = await tls.ReadAsync(tmp, 0, Math.Min(tmp.Length, maxBodyBytes - (int)bodyBuf.Length), ct).ConfigureAwait(false);
                            if (n <= 0) break;
                            bodyBuf.Write(tmp, 0, n);
                        }

                        string te;
                        byte[] bodyBytes = bodyBuf.ToArray();
                        if (headers.TryGetValue("Transfer-Encoding", out te) && te.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            bodyBytes = DecodeChunkedPartial(bodyBytes);
                        }

                        return new HttpsProbeResponse
                        {
                            StatusCode = statusCode,
                            Headers = headers,
                            Body = Encoding.UTF8.GetString(bodyBytes),
                            ConnectMs = connectMs,
                            LatencyMs = (int)sw.ElapsedMilliseconds
                        };
                    }
                }
                catch
                {
                    if (ct.IsCancellationRequested && !externalCt.IsCancellationRequested)
                    {
                        throw new TimeoutException("HTTPS probe timeout");
                    }
                    throw;
                }
                finally
                {
                    try { if (tls != null) tls.Dispose(); } catch { }
                    try { if (inner != null && inner != tls) inner.Dispose(); } catch { }
                    try { if (client != null) client.Close(); } catch { }
                }
            }
        }

        private static byte[] DecodeChunkedPartial(byte[] input)
        {
            using (MemoryStream outStream = new MemoryStream())
            {
                int pos = 0;
                while (pos < input.Length)
                {
                    int lineEnd = -1;
                    for (int i = pos; i < input.Length - 1; i++)
                    {
                        if (input[i] == (byte)'\r' && input[i + 1] == (byte)'\n')
                        {
                            lineEnd = i;
                            break;
                        }
                    }
                    if (lineEnd < 0) break;
                    string sizeLine = Encoding.ASCII.GetString(input, pos, lineEnd - pos).Split(';')[0].Trim();
                    int size;
                    if (!int.TryParse(sizeLine, System.Globalization.NumberStyles.HexNumber, null, out size) || size <= 0) break;
                    int start = lineEnd + 2;
                    int copy = Math.Min(size, input.Length - start);
                    if (copy <= 0) break;
                    outStream.Write(input, start, copy);
                    pos = start + size + 2;
                }
                return outStream.ToArray();
            }
        }
    }
}
