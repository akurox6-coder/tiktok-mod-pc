using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TikTokModUninstall
{
    internal static class Program
    {
        private const string RegSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TikTokModPC";
        private const string AppName = "TikTok Mod";

        [STAThread]
        private static void Main(string[] args)
        {
            bool silent = false;
            foreach (string a in args) if (string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase)) silent = true;
            string installDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? Environment.CurrentDirectory;
            if (silent) { RunUninstall(installDir, false); return; }

            Application.EnableVisualStyles();
            Form f = new Form { Text = "Удаление " + AppName, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(420, 170), BackColor = Color.FromArgb(9, 10, 15), ForeColor = Color.White, Font = new Font("Segoe UI", 9.5f) };
            f.Controls.Add(new Label { Text = "Удалить " + AppName + "?\n" + installDir, Location = new Point(22, 20), Size = new Size(376, 46) });
            CheckBox cb = new CheckBox { Text = "Удалить кэш прокси, настройки и данные", Location = new Point(22, 76), AutoSize = true };
            Button bYes = new Button { Text = "Удалить", Location = new Point(290, 118), Size = new Size(106, 32), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(254, 44, 85), ForeColor = Color.White };
            bYes.FlatAppearance.BorderSize = 0;
            bYes.Click += delegate { RunUninstall(installDir, cb.Checked); f.Close(); };
            Button bNo = new Button { Text = "Отмена", Location = new Point(192, 118), Size = new Size(88, 32), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(26, 27, 38), ForeColor = Color.White };
            bNo.Click += delegate { f.Close(); };
            f.Controls.Add(cb); f.Controls.Add(bYes); f.Controls.Add(bNo);
            Application.Run(f);
        }

        private static void RunUninstall(string installDir, bool removeData)
        {
            foreach (Process p in Process.GetProcessesByName("TikTokMod")) { try { p.CloseMainWindow(); p.WaitForExit(1500); } catch { } }
            try { string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); if (File.Exists(d)) File.Delete(d); } catch { }
            try { string s = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", AppName); if (Directory.Exists(s)) Directory.Delete(s, true); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(RegSubKey, false); } catch { }
            if (removeData) { try { string ad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TikTokMod"); if (Directory.Exists(ad)) Directory.Delete(ad, true); } catch { } }
            try { Process.Start(new ProcessStartInfo("cmd.exe", string.Format("/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{0}\"", installDir)) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }); } catch { }
        }
    }
}
