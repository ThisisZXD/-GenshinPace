using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace GenshinPaceShell
{
    static class CleanerProgram
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!IsAdmin())
            {
                try
                {
                    string exe = Application.ExecutablePath;
                    string arg = string.Join(" ", Environment.GetCommandLineArgs().Skip(1).Select(Quote).ToArray());
                    Process.Start(new ProcessStartInfo { FileName = exe, Arguments = arg, UseShellExecute = true, Verb = "runas" });
                }
                catch { }
                return;
            }
            string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            bool scanOnly = args.Any(a => string.Equals(a, "--scan-only", StringComparison.OrdinalIgnoreCase));
            bool cleanupOnly = args.Any(a => string.Equals(a, "--cleanup-only", StringComparison.OrdinalIgnoreCase));
            bool restoreOnly = args.Any(a => string.Equals(a, "--restore-only", StringComparison.OrdinalIgnoreCase));
            bool startupCleanOnly = args.Any(a => string.Equals(a, "--startup-clean-only", StringComparison.OrdinalIgnoreCase));
            bool startupRestoreOnly = args.Any(a => string.Equals(a, "--startup-restore-only", StringComparison.OrdinalIgnoreCase));
            bool winTuneOnly = args.Any(a => string.Equals(a, "--win-tune-only", StringComparison.OrdinalIgnoreCase));
            bool winRestoreOnly = args.Any(a => string.Equals(a, "--win-restore-only", StringComparison.OrdinalIgnoreCase));
            bool disableGameViewer = args.Any(a => string.Equals(a, "--disable-gameviewer", StringComparison.OrdinalIgnoreCase));
            bool noDialog = args.Any(a => string.Equals(a, "--no-dialog", StringComparison.OrdinalIgnoreCase));
            if (scanOnly || cleanupOnly || restoreOnly || startupCleanOnly || startupRestoreOnly || winTuneOnly || winRestoreOnly || disableGameViewer)
            {
                List<string> lines = new List<string>();
                ShellOps ops = new ShellOps(baseDir, delegate(string s) { lines.Add(s); CleanerLog.Write(s); });
                string title = "九重霜星 · 后台调度";
                if (scanOnly) ops.ScanMatched();
                if (cleanupOnly) ops.CleanupAll(true, true, true, true, true, true);
                if (restoreOnly) ops.RestoreAll(true, true);
                if (startupCleanOnly) ops.CleanStartup();
                if (startupRestoreOnly) ops.RestoreStartup();
                if (winTuneOnly) ops.ApplyWindowsTune();
                if (winRestoreOnly) ops.RestoreWindowsTune();
                if (disableGameViewer) ops.DisableGameViewerRemote();
                if (!noDialog)
                {
                    string body = string.Join("\r\n", lines.Take(28).ToArray());
                    if (lines.Count > 28) body += "\r\n...（完整记录见 cleaner.log）";
                    MessageBox.Show(body, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }
            Application.Run(new CleanerForm(baseDir));
        }

        static string Quote(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            return "\"" + s.Replace("\"", "\\\"") + "\"";
        }

        static bool IsAdmin()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal p = new WindowsPrincipal(id);
                return p.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }

    static class CleanerLog
    {
        public static void Write(string msg)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GenshinPace");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "cleaner.log"),
                    DateTime.Now.ToString("HH:mm:ss") + "  " + msg + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }

    class CleanerForm : Form
    {
        readonly string baseDir;
        ShellOps ops;
        CheckBox chkKill, chkLower, chkStartup, chkWinTune, chkGameViewer, chkLasso, chkPower;
        TextBox txtLog;

        public CleanerForm(string baseDir)
        {
            this.baseDir = baseDir;
            ops = new ShellOps(baseDir, delegate(string s) { UiLog(s); });
            Text = "九重霜星 · 后台清理与电源调度";
            ClientSize = new Size(680, 660);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Color.FromArgb(10, 22, 40);
            ForeColor = Color.FromArgb(225, 238, 250);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular);

            Label title = new Label();
            title.Text = "九重霜星 · 后台清理与电源调度";
            title.Location = new Point(20, 14);
            title.Size = new Size(640, 28);
            title.Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(120, 212, 255);
            Controls.Add(title);

            Label sub = new Label();
            sub.Text = "Fufu 插件版 / 独立版通用：只优化系统后台与电源，不注入游戏。\r\n建议在启动 Fufu / 原神前应用一次；设置保持生效，可用「恢复设置」撤销。";
            sub.Location = new Point(20, 46);
            sub.Size = new Size(640, 42);
            sub.ForeColor = Color.FromArgb(145, 176, 205);
            Controls.Add(sub);

            chkKill = MakeCheck("清理非必需后台应用（浏览器 / QQ / 微信 / Steam / 网盘 / 录屏等）", 94);
            chkLower = MakeCheck("后台常驻工具降为 Idle + 绑 E核/SMT兄弟 + EcoQoS（AI 工具 / node / WebView2 / GameViewer / NVIDIA Overlay 等）", 124);
            chkStartup = MakeCheck("禁用非必需开机启动项/服务/任务（可恢复：GameViewer / MuMu / 更新器 / 浏览器自启 / HWiNFO 等）", 154);
            chkWinTune = MakeCheck("Windows 系统优化（游戏模式 / 关录制捕获 / UWP后台 / 小组件 / 更新活动时间 / Defender+搜索）", 184);
            chkGameViewer = MakeCheck("停用 UU远程/GameViewer 服务 + 虚拟显示（调试用；仅不用远程时勾选，可恢复）", 214);
            chkLasso = MakeCheck("暂退 Process Lasso 界面（保留后台 ProcessGovernor 规则）", 244);
            chkPower = MakeCheck("电源：高性能方案 + 关闭核心停放 + EPP=0", 274);
            chkKill.Checked = true;
            chkLower.Checked = true;
            chkStartup.Checked = true;
            chkWinTune.Checked = true;
            chkGameViewer.Checked = false;
            chkLasso.Checked = true;
            chkPower.Checked = true;
            Controls.Add(chkKill);
            Controls.Add(chkLower);
            Controls.Add(chkStartup);
            Controls.Add(chkWinTune);
            Controls.Add(chkGameViewer);
            Controls.Add(chkLasso);
            Controls.Add(chkPower);

            Button btnApply = MakeButton("立即清理 / 应用", 20, 320, 170, 34);
            btnApply.BackColor = Color.FromArgb(30, 114, 164);
            btnApply.Click += delegate { ApplyNow(); };
            Controls.Add(btnApply);

            Button btnScan = MakeButton("扫描匹配后台", 200, 320, 150, 34);
            btnScan.Click += delegate { ops.ScanMatched(); };
            Controls.Add(btnScan);

            Button btnRestore = MakeButton("恢复设置", 360, 320, 130, 34);
            btnRestore.Click += delegate { RestoreNow(); };
            Controls.Add(btnRestore);

            Button btnClose = MakeButton("退出", 500, 320, 160, 34);
            btnClose.Click += delegate { Close(); };
            Controls.Add(btnClose);

            Label note = new Label();
            note.Text = "说明：应用后可直接关闭，设置保持生效；退出不会自动恢复。需要恢复请点「恢复设置」或运行「恢复设置.bat」。启动项/服务/Windows 优化项会备份到 %LOCALAPPDATA%\\GenshinPace 下并在恢复时还原。勾选停用 UU远程会断开远程并在恢复前不可用。";
            note.Location = new Point(20, 364);
            note.Size = new Size(640, 30);
            note.ForeColor = Color.FromArgb(125, 164, 197);
            Controls.Add(note);

            txtLog = new TextBox();
            txtLog.Location = new Point(20, 400);
            txtLog.Size = new Size(640, 230);
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.BackColor = Color.FromArgb(6, 14, 26);
            txtLog.ForeColor = Color.FromArgb(190, 220, 245);
            txtLog.Font = new Font("Consolas", 9F, FontStyle.Regular);
            Controls.Add(txtLog);

            UiLog("就绪：勾选需要应用的项目，然后点击「立即清理 / 应用」。");
            UiLog("注意：后台软件会被结束或降为 Idle，非必需开机启动项/服务/任务会被禁用；如有未保存内容请先保存。");
            UiLog("启动项/服务/计划任务会备份到 %LOCALAPPDATA%\\GenshinPace\\startup_backup，可用「恢复设置」还原。");
            UiLog("日志：" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GenshinPace", "cleaner.log"));
        }

        CheckBox MakeCheck(string text, int y)
        {
            CheckBox c = new CheckBox();
            c.Text = text;
            c.Location = new Point(20, y);
            c.Size = new Size(640, 24);
            c.ForeColor = Color.FromArgb(225, 238, 250);
            c.BackColor = Color.Transparent;
            c.UseVisualStyleBackColor = false;
            return c;
        }

        Button MakeButton(string text, int x, int y, int w, int h)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(70, 130, 170);
            b.BackColor = Color.FromArgb(18, 42, 68);
            b.ForeColor = Color.FromArgb(225, 238, 250);
            b.Cursor = Cursors.Hand;
            return b;
        }

        void UiLog(string s)
        {
            txtLog.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + Environment.NewLine);
            CleanerLog.Write(s);
        }

        void ApplyNow()
        {
            try
            {
                ops.CleanupAll(chkKill.Checked, chkLasso.Checked, chkLower.Checked, chkPower.Checked, chkStartup.Checked, chkWinTune.Checked);
                if (chkGameViewer.Checked) ops.DisableGameViewerRemote();
                UiLog("已应用：设置保持生效；需要撤销请点「恢复设置」。");
            }
            catch (Exception ex) { UiLog("应用失败：" + ex.Message); }
        }

        void RestoreNow()
        {
            try
            {
                ops.RestoreAll(true, true);
                UiLog("恢复完成。");
            }
            catch (Exception ex) { UiLog("恢复失败：" + ex.Message); }
        }
    }
}
