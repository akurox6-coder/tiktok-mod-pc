using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace TikTokMod
{
    public sealed class AppPaths
    {
        public string Mode { get; private set; }
        public string ExeDir { get; private set; }
        public string DataRoot { get; private set; }
        public string SessionDir { get; private set; }
        public string LogsDir { get; private set; }
        public string ConfigFile { get; private set; }
        public string ProxyCacheFile { get; private set; }
        public string LogFile { get; private set; }

        public static bool IsDirWritable(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".wtest-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok", Encoding.UTF8);
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static AppPaths Resolve()
        {
            string exePath = Assembly.GetExecutingAssembly().Location;
            string exeDir = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory;
            string exeName = Path.GetFileName(exePath) ?? "";

            string mode = "installed";
            string dataRoot = null;

            bool wantsPortable =
                File.Exists(Path.Combine(exeDir, "portable.flag")) ||
                Directory.Exists(Path.Combine(exeDir, "TikTokModData")) ||
                exeName.IndexOf("portable", StringComparison.OrdinalIgnoreCase) >= 0;

            if (wantsPortable)
            {
                string candidate = Path.Combine(exeDir, "TikTokModData");
                if (IsDirWritable(candidate))
                {
                    mode = "portable";
                    dataRoot = candidate;
                }
            }

            if (string.IsNullOrEmpty(dataRoot))
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                dataRoot = Path.Combine(appData, "TikTokMod");
            }

            AppPaths p = new AppPaths();
            p.Mode = mode;
            p.ExeDir = exeDir;
            p.DataRoot = dataRoot;
            p.SessionDir = Path.Combine(dataRoot, "session");
            p.LogsDir = Path.Combine(dataRoot, "logs");
            p.ConfigFile = Path.Combine(dataRoot, "config.json");
            p.ProxyCacheFile = Path.Combine(dataRoot, "proxy-cache.json");
            p.LogFile = Path.Combine(p.LogsDir, "tiktok-mod.log");

            Directory.CreateDirectory(p.DataRoot);
            Directory.CreateDirectory(p.SessionDir);
            Directory.CreateDirectory(p.LogsDir);
            return p;
        }

        public static void WriteTextAtomic(string filePath, string content)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string tmp = filePath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            File.WriteAllText(tmp, content, Encoding.UTF8);
            try
            {
                if (File.Exists(filePath))
                {
                    File.Replace(tmp, filePath, null);
                }
                else
                {
                    File.Move(tmp, filePath);
                }
            }
            catch
            {
                File.Copy(tmp, filePath, true);
                try { File.Delete(tmp); } catch { }
            }
        }
    }
}
