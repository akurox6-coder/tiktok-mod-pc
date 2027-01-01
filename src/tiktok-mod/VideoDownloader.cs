using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace TikTokMod
{
    public sealed class VideoCandidate
    {
        public string Url { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public long Bitrate { get; set; }
        public long DataSize { get; set; }
        public string Source { get; set; }
    }

    public sealed class CookieItem
    {
        public string Domain { get; set; }
        public string Path { get; set; }
        public bool Secure { get; set; }
        public long ExpiresUnix { get; set; }
        public string Name { get; set; }
        public string Value { get; set; }
    }

    public sealed class VideoDownloadRequest
    {
        public string VideoId { get; set; }
        public string Author { get; set; }
        public string PageUrl { get; set; }
        public string UserAgent { get; set; }
        public List<VideoCandidate> Candidates { get; set; }
        public List<CookieItem> Cookies { get; set; }

        public VideoDownloadRequest()
        {
            Candidates = new List<VideoCandidate>();
            Cookies = new List<CookieItem>();
        }
    }

    public sealed class VideoDownloadResult
    {
        public string FilePath { get; set; }
        public string FileName { get; set; }
        public long Bytes { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public string Codec { get; set; }
        public string Method { get; set; }

        public string BuildToast()
        {
            double mb = Bytes / 1048576.0;
            string sizeStr = mb >= 1.0 ? (mb.ToString("F1") + " МБ") : (Math.Max(1, Bytes / 1024) + " КБ");
            string qual = (Width > 0 && Height > 0) ? (Width + "×" + Height + ", ") : "";
            return "Сохранено (" + qual + sizeStr + "): " + FileName;
        }
    }

    public static class VideoDownloader
    {
        private const long MinVideoBytes = 16L * 1024L;
        private const string PinnedYtDlpUrl = "https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe";
        private const string PinnedYtDlpSumsUrl = "https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/SHA2-256SUMS";
        private const string PinnedYtDlpSha256 = "4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6";

        private static readonly string[] AllowedSuffixes = new[]
        {
            "tiktok.com",
            "tiktokcdn.com",
            "tiktokcdn-eu.com",
            "tiktokcdn-us.com",
            "tiktokcdn-in.com",
            "tiktokv.com",
            "tiktokv.eu",
            "tiktokv.us",
            "byteoversea.com",
            "ibytedtos.com",
            "muscdn.com",
            "musical.ly",
            "ttwstatic.com",
            "bytecdn.cn",
            "akamaized.net"
        };

        private static readonly string[] NonVideoUrlHints = new[]
        {
            ".vtt", "webvtt", "subtitle", "sub_type=", "caption", "mime_type=text",
            "mime_type=image", "mime_type=audio", "audio_mp3", ".srt", ".json",
            ".xml", ".jpg", ".jpeg", ".png", ".webp", ".gif", "/cla/", "tos-alisg-p-", "tos-maliva-p-", "tos-useast2a-p-"
        };

        private static readonly Regex VideoIdRegex = new Regex(@"^\d{10,25}$", RegexOptions.Compiled);
        private static readonly Regex TikTokPageRegex = new Regex(@"^https://(www\.|m\.)?tiktok\.com/@[^/\s?#]+/(video|photo)/\d{10,25}", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static bool IsAllowedVideoUrl(string rawUrl)
        {
            if (IsSubtitleOrNonVideoUrl(rawUrl)) return false;
            return IsAllowedTikTokHost(rawUrl);
        }

        public static bool IsAllowedTikTokHost(string rawUrl)
        {
            Uri uri;
            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out uri)) return false;
            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
            string host = (uri.Host ?? "").Trim().ToLowerInvariant();
            if (host.Length == 0) return false;
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip)) return false;
            foreach (string s in AllowedSuffixes)
            {
                if (host == s || host.EndsWith("." + s, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        public static bool IsSubtitleOrNonVideoUrl(string rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return true;
            string lower = rawUrl.ToLowerInvariant();
            int q = lower.IndexOf('?');
            string pathOnly = q >= 0 ? lower.Substring(0, q) : lower;
            foreach (string hint in NonVideoUrlHints)
            {
                if (hint.StartsWith(".") && pathOnly.EndsWith(hint, StringComparison.Ordinal)) return true;
                if (!hint.StartsWith(".") && lower.Contains(hint)) return true;
            }
            return false;
        }

        public static bool IsRejectedContentType(string contentType)
        {
            if (string.IsNullOrWhiteSpace(contentType)) return false;
            string ct = contentType.ToLowerInvariant();
            if (ct.StartsWith("text/") || ct.StartsWith("image/") || ct.StartsWith("audio/")) return true;
            if (ct.Contains("vtt") || ct.Contains("json") || ct.Contains("xml") || ct.Contains("html") || ct.Contains("javascript")) return true;
            return false;
        }

        public static bool HasValidVideoSignature(byte[] head, int count)
        {
            if (head == null || count < 12) return false;
            // Reject obvious text / WebVTT / HTML / JSON responses immediately
            string ascii = Encoding.ASCII.GetString(head, 0, Math.Min(count, 12));
            if (ascii.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase) ||
                ascii.StartsWith("<!DOC", StringComparison.OrdinalIgnoreCase) ||
                ascii.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
                ascii.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) ||
                ascii.StartsWith("{") || ascii.StartsWith("["))
            {
                return false;
            }
            // MP4 / MOV / M4V ISO BMFF container (bytes 4..7 = ftyp / moov / mdat / free / wide)
            if (head[4] == 'f' && head[5] == 't' && head[6] == 'y' && head[7] == 'p') return true;
            if (head[4] == 'm' && head[5] == 'o' && head[6] == 'o' && head[7] == 'v') return true;
            if (head[4] == 'm' && head[5] == 'd' && head[6] == 'a' && head[7] == 't') return true;
            if (head[4] == 'f' && head[5] == 'r' && head[6] == 'e' && head[7] == 'e') return true;
            if (head[4] == 'w' && head[5] == 'i' && head[6] == 'd' && head[7] == 'e') return true;
            // WebM / Matroska EBML magic
            if (head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3) return true;
            // MPEG-TS sync byte at 0 (and 188 if available)
            if (head[0] == 0x47 && (count < 189 || head[188] == 0x47)) return true;
            return false;
        }

        public static bool ValidateVideoFile(string path)
        {
            try
            {
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists || fi.Length < MinVideoBytes) return false;
                byte[] buf = new byte[192];
                int read;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    read = fs.Read(buf, 0, buf.Length);
                }
                return HasValidVideoSignature(buf, read);
            }
            catch { return false; }
        }

        public static string GetDownloadsDir()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "TikTokMod");
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static string BuildCanonicalPageUrl(string videoId, string author, string pageUrl)
        {
            if (!string.IsNullOrWhiteSpace(pageUrl) && TikTokPageRegex.IsMatch(pageUrl.Trim()))
            {
                string clean = pageUrl.Trim();
                int q = clean.IndexOf('?');
                if (q > 0) clean = clean.Substring(0, q);
                return clean;
            }
            if (!string.IsNullOrWhiteSpace(videoId) && VideoIdRegex.IsMatch(videoId.Trim()))
            {
                string u = string.IsNullOrWhiteSpace(author) ? "_" : author.Trim().TrimStart('@');
                if (u.Length == 0 || u.Contains("/") || u.Contains("?")) u = "_";
                return "https://www.tiktok.com/@" + u + "/video/" + videoId.Trim();
            }
            return null;
        }

        public static string FindYtDlp(AppPaths paths)
        {
            List<string> cands = new List<string>();
            if (paths != null)
            {
                cands.Add(Path.Combine(paths.ExeDir ?? "", "yt-dlp.exe"));
                cands.Add(Path.Combine(paths.DataRoot ?? "", "tools", "yt-dlp", "yt-dlp.exe"));
                string p1 = SafeParent(paths.ExeDir);
                string p2 = SafeParent(p1);
                if (!string.IsNullOrEmpty(p1)) cands.Add(Path.Combine(p1, "vendor", "yt-dlp", "yt-dlp.exe"));
                if (!string.IsNullOrEmpty(p2)) cands.Add(Path.Combine(p2, "vendor", "yt-dlp", "yt-dlp.exe"));
            }
            if (paths != null && !string.IsNullOrEmpty(paths.ExeDir))
            {
                cands.Add(Path.Combine(paths.ExeDir, "vendor", "yt-dlp", "yt-dlp.exe"));
            }
            foreach (string c in cands)
            {
                try { if (!string.IsNullOrEmpty(c) && File.Exists(c) && new FileInfo(c).Length > 1024 * 1024) return c; } catch { }
            }
            string envPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string part in envPath.Split(';'))
            {
                try
                {
                    string p = Path.Combine((part ?? "").Trim(), "yt-dlp.exe");
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
            return null;
        }

        public static async Task<string> EnsureYtDlpAsync(AppPaths paths, AppLogger logger)
        {
            string existing = FindYtDlp(paths);
            if (!string.IsNullOrEmpty(existing)) return existing;

            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288;
            string dir = Path.Combine(paths.DataRoot, "tools", "yt-dlp");
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, "yt-dlp.exe");
            string tmp = exe + ".part";

            try
            {
                if (logger != null) logger.Info("video", "Скачиваю официальный yt-dlp с GitHub (для максимального качества)...");
                await Task.Run(delegate
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(PinnedYtDlpUrl);
                    req.UserAgent = "TikTokModV6/0.6";
                    req.AllowAutoRedirect = true;
                    req.Timeout = 30000;
                    req.ReadWriteTimeout = 60000;
                    using (WebResponse resp = req.GetResponse())
                    using (Stream rs = resp.GetResponseStream())
                    using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                    {
                        rs.CopyTo(fs);
                    }
                    string actual = ComputeSha256Hex(tmp);
                    if (!string.Equals(actual, PinnedYtDlpSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("SHA-256 yt-dlp.exe не совпал: " + actual);
                    }
                    if (File.Exists(exe)) File.Delete(exe);
                    File.Move(tmp, exe);
                }).ConfigureAwait(false);
                if (logger != null) logger.Info("video", "yt-dlp.exe проверен (SHA-256 OK): " + exe);
                return exe;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                if (logger != null) logger.Warn("video", "Не удалось скачать yt-dlp: " + ex.Message);
                return null;
            }
        }

        public static async Task<VideoDownloadResult> DownloadBestVideoAsync(VideoDownloadRequest req, int localGatewayPort, bool useGateway, AppPaths paths, AppLogger logger, Action<string> statusCb)
        {
            if (req == null) throw new ArgumentNullException("req");
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288;

            string dir = GetDownloadsDir();
            string baseName = BuildSafeBaseName(req.Author, req.VideoId);
            string canonicalUrl = BuildCanonicalPageUrl(req.VideoId, req.Author, req.PageUrl);
            List<string> errors = new List<string>();

            // TIER 1: yt-dlp (guaranteed best resolution, fps, bitrate, NO watermark, NO size limit!)
            if (!string.IsNullOrEmpty(canonicalUrl))
            {
                string ytExe = FindYtDlp(paths);
                if (string.IsNullOrEmpty(ytExe) && paths != null)
                {
                    if (statusCb != null) statusCb("Загружаю модуль yt-dlp с GitHub...");
                    ytExe = await EnsureYtDlpAsync(paths, logger).ConfigureAwait(false);
                }
                if (!string.IsNullOrEmpty(ytExe))
                {
                    if (statusCb != null) statusCb("Скачиваю в лучшем качестве (yt-dlp)...");
                    // Try fast direct connection FIRST (10x faster for large HD files, no proxy bottleneck!),
                    // then gateway proxy if direct fails (e.g. ISP block), then retry with WebView2 cookies.
                    var attempts = new List<Tuple<bool, bool>>();
                    attempts.Add(Tuple.Create(false, false));
                    if (useGateway && localGatewayPort > 0) attempts.Add(Tuple.Create(true, false));
                    attempts.Add(Tuple.Create(false, true));
                    if (useGateway && localGatewayPort > 0) attempts.Add(Tuple.Create(true, true));

                    foreach (var a in attempts)
                    {
                        if (a.Item2 && (req.Cookies == null || req.Cookies.Count == 0)) continue;
                        try
                        {
                            VideoDownloadResult res = await RunYtDlpAsync(
                                ytExe, canonicalUrl, dir, baseName,
                                a.Item1 ? localGatewayPort : 0,
                                a.Item2 ? req.Cookies : null,
                                req.UserAgent, logger).ConfigureAwait(false);
                            if (res != null) return res;
                        }
                        catch (Exception ex)
                        {
                            errors.Add("yt-dlp(" + (a.Item1 ? "proxy" : "direct") + (a.Item2 ? "+cookies" : "") + "): " + ex.Message);
                            if (logger != null) logger.Warn("video", "yt-dlp попытка не удалась: " + ex.Message);
                        }
                    }
                }
            }

            // TIER 2: Direct HTTPS stream with real WebView2 session cookies + ranked highest-bitrate candidates
            List<VideoCandidate> ranked = RankCandidates(req.Candidates);
            if (ranked.Count > 0)
            {
                if (statusCb != null) statusCb("Скачиваю напрямую в лучшем качестве...");
                string cookieHeader = BuildCookieHeader(req.Cookies);
                foreach (VideoCandidate cand in ranked)
                {
                    bool retryNoGw = false;
                    try
                    {
                        VideoDownloadResult res = await DownloadCandidateDirectAsync(
                            cand, dir, baseName, cookieHeader, req.UserAgent,
                            localGatewayPort, useGateway, logger).ConfigureAwait(false);
                        if (res != null) return res;
                    }
                    catch (Exception ex)
                    {
                        errors.Add("direct(" + cand.Source + "): " + ex.Message);
                        if (logger != null) logger.Warn("video", "Прямой поток пропущен: " + ex.Message);
                        if (useGateway && localGatewayPort > 0) retryNoGw = true;
                    }
                    if (retryNoGw)
                    {
                        try
                        {
                            VideoDownloadResult res2 = await DownloadCandidateDirectAsync(
                                cand, dir, baseName, cookieHeader, req.UserAgent,
                                0, false, logger).ConfigureAwait(false);
                            if (res2 != null) return res2;
                        }
                        catch (Exception ex2) { errors.Add("direct-nogw: " + ex2.Message); }
                    }
                }
            }

            if (errors.Count == 0)
            {
                throw new InvalidOperationException("Поток видео не найден — открой ролик напрямую и попробуй снова.");
            }
            string last = errors[errors.Count - 1];
            if (last.Length > 140) last = last.Substring(0, 140) + "...";
            throw new IOException(last);
        }

        private static async Task<VideoDownloadResult> RunYtDlpAsync(string ytExe, string pageUrl, string dir, string baseName, int proxyPort, List<CookieItem> cookies, string userAgent, AppLogger logger)
        {
            string outTemplate = Path.Combine(dir, baseName + ".%(ext)s");
            if (baseName.StartsWith("tiktok_") && System.Text.RegularExpressions.Regex.IsMatch(baseName, @"^tiktok_\d{10,25}$"))
            {
                outTemplate = Path.Combine(dir, "tiktok_%(uploader)s_%(id)s.%(ext)s");
            }
            string cookieFile = null;
            try
            {
                StringBuilder args = new StringBuilder();
                args.Append("--no-playlist --no-mtime --no-warnings --no-progress --restrict-filenames --force-ipv4 ");
                args.Append("--retries 3 --fragment-retries 3 --socket-timeout 15 --force-overwrites ");
                // Always pick highest resolution, fps, bitrate, largest file size — NO watermark, NO size cap!
                args.Append("--format \"best[ext=mp4][format_note!*=watermark]/best[ext=mp4]/best\" ");
                args.Append("--format-sort \"res,fps,tbr,size\" ");
                args.Append("--print \"after_move:%(filepath)s|%(width)s|%(height)s|%(vcodec)s\" ");
                args.Append("--output \"").Append(outTemplate).Append("\" ");
                if (proxyPort > 0)
                {
                    args.Append("--proxy \"http://127.0.0.1:").Append(proxyPort).Append("\" ");
                }
                if (!string.IsNullOrWhiteSpace(userAgent))
                {
                    args.Append("--user-agent \"").Append(userAgent.Replace("\"", "")).Append("\" ");
                }
                if (cookies != null && cookies.Count > 0)
                {
                    cookieFile = WriteTempNetscapeCookies(cookies);
                    if (!string.IsNullOrEmpty(cookieFile))
                    {
                        args.Append("--cookies \"").Append(cookieFile).Append("\" ");
                    }
                }
                args.Append("\"").Append(pageUrl).Append("\"");

                return await Task.Run(delegate
                {
                    ProcessStartInfo psi = new ProcessStartInfo(ytExe, args.ToString())
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8
                    };
                    StringBuilder stdout = new StringBuilder();
                    StringBuilder stderr = new StringBuilder();
                    using (Process p = Process.Start(psi))
                    {
                        p.OutputDataReceived += delegate (object s, DataReceivedEventArgs e) { if (e.Data != null) stdout.AppendLine(e.Data); };
                        p.ErrorDataReceived += delegate (object s, DataReceivedEventArgs e) { if (e.Data != null) stderr.AppendLine(e.Data); };
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        if (!p.WaitForExit(600000)) // 10 min timeout for huge high-bitrate videos
                        {
                            try { p.Kill(); } catch { }
                            throw new TimeoutException("Таймаут yt-dlp (10 мин).");
                        }
                        if (p.ExitCode != 0)
                        {
                            string err = stderr.ToString().Trim();
                            string[] lines = err.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                            throw new IOException(lines.Length > 0 ? lines[lines.Length - 1] : ("exit " + p.ExitCode));
                        }
                    }

                    string[] outLines = stdout.ToString().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    string savedPath = null;
                    int width = 0, height = 0;
                    string codec = "";
                    for (int i = outLines.Length - 1; i >= 0; i--)
                    {
                        string[] parts = outLines[i].Split('|');
                        if (parts.Length >= 1 && File.Exists(parts[0].Trim()))
                        {
                            savedPath = parts[0].Trim();
                            if (parts.Length >= 2) int.TryParse(parts[1].Trim(), out width);
                            if (parts.Length >= 3) int.TryParse(parts[2].Trim(), out height);
                            if (parts.Length >= 4) codec = parts[3].Trim();
                            break;
                        }
                    }
                    if (string.IsNullOrEmpty(savedPath) || !ValidateVideoFile(savedPath))
                    {
                        if (!string.IsNullOrEmpty(savedPath) && File.Exists(savedPath)) { try { File.Delete(savedPath); } catch { } }
                        throw new IOException("Файл не является корректным видео.");
                    }
                    FileInfo fi = new FileInfo(savedPath);
                    if (logger != null)
                    {
                        logger.Info("video", string.Format("Сохранено (yt-dlp, {0}x{1}, {2}): {3} ({4:F2} МБ)",
                            width, height, codec, fi.Name, fi.Length / 1048576.0));
                    }
                    return new VideoDownloadResult
                    {
                        FilePath = savedPath,
                        FileName = fi.Name,
                        Bytes = fi.Length,
                        Width = width,
                        Height = height,
                        Codec = codec,
                        Method = "yt-dlp"
                    };
                }).ConfigureAwait(false);
            }
            finally
            {
                if (!string.IsNullOrEmpty(cookieFile))
                {
                    try { if (File.Exists(cookieFile)) File.Delete(cookieFile); } catch { }
                }
            }
        }

        private static async Task<VideoDownloadResult> DownloadCandidateDirectAsync(VideoCandidate cand, string dir, string baseName, string cookieHeader, string userAgent, int localGatewayPort, bool useGateway, AppLogger logger)
        {
            if (cand == null || !IsAllowedVideoUrl(cand.Url))
            {
                throw new InvalidOperationException("URL отклонён фильтром (не видео CDN или субтитры).");
            }

            string dest = Path.Combine(dir, baseName + ".mp4");
            string tmp = dest + ".part";
            long written = 0;

            try
            {
                return await Task.Run(delegate
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(cand.Url);
                    req.Method = "GET";
                    req.AllowAutoRedirect = true;
                    req.MaximumAutomaticRedirections = 5;
                    req.Timeout = 25000;
                    req.ReadWriteTimeout = 120000; // Large videos stream without timing out
                    req.UserAgent = !string.IsNullOrWhiteSpace(userAgent)
                        ? userAgent
                        : "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
                    req.Referer = "https://www.tiktok.com/";
                    req.Accept = "video/mp4,video/webm,*/*";
                    if (!string.IsNullOrEmpty(cookieHeader)) req.Headers["Cookie"] = cookieHeader;
                    if (useGateway && localGatewayPort > 0) req.Proxy = new WebProxy("127.0.0.1", localGatewayPort);

                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        if (!IsAllowedVideoUrl(resp.ResponseUri.AbsoluteUri))
                        {
                            throw new InvalidOperationException("Редирект на недопустимый URL: " + resp.ResponseUri.Host);
                        }
                        if (IsRejectedContentType(resp.ContentType))
                        {
                            throw new InvalidOperationException("Сервер вернул не видео (" + resp.ContentType + ").");
                        }
                        using (Stream rs = resp.GetResponseStream())
                        using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                        {
                            byte[] buf = new byte[65536];
                            bool checkedHead = false;
                            int n;
                            while ((n = rs.Read(buf, 0, buf.Length)) > 0)
                            {
                                if (!checkedHead && n >= 12)
                                {
                                    if (!HasValidVideoSignature(buf, n))
                                    {
                                        throw new IOException("Получен не видеофайл (субтитры/HTML/ошибка вместо MP4).");
                                    }
                                    checkedHead = true;
                                }
                                fs.Write(buf, 0, n);
                                written += n;
                            }
                        }
                    }

                    if (!ValidateVideoFile(tmp))
                    {
                        throw new IOException("Получен некорректный или слишком маленький файл (" + written + " Б).");
                    }
                    if (File.Exists(dest)) File.Delete(dest);
                    File.Move(tmp, dest);
                    FileInfo fi = new FileInfo(dest);
                    if (logger != null)
                    {
                        logger.Info("video", string.Format("Сохранено напрямую ({0}, {1}x{2}): {3} ({4:F2} МБ)",
                            cand.Source, cand.Width, cand.Height, fi.Name, fi.Length / 1048576.0));
                    }
                    return new VideoDownloadResult
                    {
                        FilePath = dest,
                        FileName = fi.Name,
                        Bytes = fi.Length,
                        Width = cand.Width,
                        Height = cand.Height,
                        Codec = "",
                        Method = "direct"
                    };
                }).ConfigureAwait(false);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }

        private static List<VideoCandidate> RankCandidates(List<VideoCandidate> list)
        {
            List<VideoCandidate> result = new List<VideoCandidate>();
            if (list == null) return result;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (VideoCandidate c in list)
            {
                if (c == null || string.IsNullOrWhiteSpace(c.Url)) continue;
                if (!IsAllowedVideoUrl(c.Url)) continue;
                if (seen.Add(c.Url)) result.Add(c);
            }
            result.Sort(delegate (VideoCandidate a, VideoCandidate b)
            {
                long areaA = (long)a.Width * a.Height;
                long areaB = (long)b.Width * b.Height;
                int cmp = areaB.CompareTo(areaA);
                if (cmp != 0) return cmp;
                cmp = b.Bitrate.CompareTo(a.Bitrate);
                if (cmp != 0) return cmp;
                return b.DataSize.CompareTo(a.DataSize);
            });
            return result;
        }

        private static string BuildCookieHeader(List<CookieItem> cookies)
        {
            if (cookies == null || cookies.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (CookieItem c in cookies)
            {
                if (c == null || string.IsNullOrEmpty(c.Name) || c.Value == null) continue;
                if (c.Name.IndexOfAny(new[] { '\r', '\n', ';' }) >= 0) continue;
                if (seen.Add(c.Name))
                {
                    if (sb.Length > 0) sb.Append("; ");
                    sb.Append(c.Name).Append('=').Append(c.Value);
                }
            }
            return sb.ToString();
        }

        private static string WriteTempNetscapeCookies(List<CookieItem> cookies)
        {
            string path = Path.Combine(Path.GetTempPath(), "ttm_ck_" + Guid.NewGuid().ToString("N") + ".txt");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Netscape HTTP Cookie File");
            foreach (CookieItem c in cookies)
            {
                if (c == null || string.IsNullOrEmpty(c.Domain) || string.IsNullOrEmpty(c.Name)) continue;
                string dom = c.Domain.Replace("\r", "").Replace("\n", "").Replace("\t", "");
                string sub = dom.StartsWith(".") ? "TRUE" : "FALSE";
                string p = string.IsNullOrEmpty(c.Path) ? "/" : c.Path.Replace("\t", "");
                string sec = c.Secure ? "TRUE" : "FALSE";
                long exp = c.ExpiresUnix > 0 ? c.ExpiresUnix : 2147483647L;
                string nm = c.Name.Replace("\r", "").Replace("\n", "").Replace("\t", "");
                string val = (c.Value ?? "").Replace("\r", "").Replace("\n", "").Replace("\t", "");
                sb.Append(dom).Append('\t').Append(sub).Append('\t').Append(p).Append('\t')
                  .Append(sec).Append('\t').Append(exp).Append('\t').Append(nm).Append('\t').Append(val).Append('\n');
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return path;
        }

        private static string BuildSafeBaseName(string author, string videoId)
        {
            string cleanAuthor = SanitizeFileName((author ?? "").Trim().TrimStart('@'));
            string cleanId = SanitizeFileName(string.IsNullOrWhiteSpace(videoId) ? DateTime.Now.ToString("yyyyMMdd_HHmmss") : videoId.Trim());
            if (!string.IsNullOrEmpty(cleanAuthor)) return "tiktok_" + cleanAuthor + "_" + cleanId;
            return "tiktok_" + cleanId;
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Replace(" ", "_").Replace(".", "_");
            if (name.Length > 40) name = name.Substring(0, 40);
            return name;
        }

        private static string ComputeSha256Hex(string filePath)
        {
            using (FileStream fs = File.OpenRead(filePath))
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static string SafeParent(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return null;
                DirectoryInfo di = Directory.GetParent(path);
                return di != null ? di.FullName : null;
            }
            catch { return null; }
        }
    }
}
