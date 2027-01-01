using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GenshinPaceShell
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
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
            bool lassoOnly = args.Any(a => string.Equals(a, "--lasso-close-only", StringComparison.OrdinalIgnoreCase));
            bool cleanupOnly = args.Any(a => string.Equals(a, "--cleanup-only", StringComparison.OrdinalIgnoreCase));
            bool restoreOnly = args.Any(a => string.Equals(a, "--restore-only", StringComparison.OrdinalIgnoreCase));
            if (lassoOnly || cleanupOnly || restoreOnly)
            {
                ShellOps ops = new ShellOps(baseDir, delegate(string s) { ShellLog.Write(s); });
                if (lassoOnly) ops.CloseProcessLassoUI();
                if (cleanupOnly) ops.CleanupAll(true, true, true, true, true, true);
                if (restoreOnly) ops.RestoreAll(true, true);
                return;
            }
            Application.Run(new ShellForm(baseDir));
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

    static class ShellLog
    {
        public static void Write(string msg)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GenshinPace");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "shell.log"),
                    DateTime.Now.ToString("HH:mm:ss") + "  " + msg + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }

    class FrostButton : Button
    {
        public Color BaseColor = Color.FromArgb(20, 45, 74);
        public Color HoverColor = Color.FromArgb(28, 66, 104);
        public Color BorderColor = Color.FromArgb(50, 96, 140);
        public Color TextColor = Color.FromArgb(232, 245, 255);
        bool hover;
        public FrostButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Regular);
            BackColor = BaseColor;
            ForeColor = TextColor;
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath gp = RoundRect(r, 7))
            using (SolidBrush b = new SolidBrush(Enabled ? (hover ? HoverColor : BaseColor) : Color.FromArgb(22, 35, 50)))
            using (Pen p = new Pen(Enabled ? BorderColor : Color.FromArgb(40, 60, 80), 1F))
            {
                e.Graphics.FillPath(b, gp);
                e.Graphics.DrawPath(p, gp);
            }
            Color tc = Enabled ? TextColor : Color.FromArgb(110, 130, 150);
            TextRenderer.DrawText(e.Graphics, Text, Font, r, tc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            GraphicsPath gp = new GraphicsPath();
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }
    }

    class FrostCheck : CheckBox
    {
        public FrostCheck()
        {
            FlatStyle = FlatStyle.Standard;
            AutoSize = false;
            Height = 28;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular);
            ForeColor = Color.FromArgb(230, 243, 255);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
        }
    }

    class SectionPanel : Panel
    {
        public SectionPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(11, 29, 50);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath gp = FrostButton.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), 9))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(12, 32, 55)))
            using (Pen p = new Pen(Color.FromArgb(37, 74, 112), 1F))
            {
                e.Graphics.FillPath(b, gp);
                e.Graphics.DrawPath(p, gp);
            }
            base.OnPaint(e);
        }
    }

    class ShellForm : Form
    {
        readonly string baseDir;
        readonly ShellOps ops;
        NumericUpDown numFps;
        FrostCheck chkLog, chkDoUnlock, chkCleanBg, chkLasso, chkLower, chkPower, chkStartup, chkTune;
        FrostButton btnSave, btnLaunch, btnExit, btnClean, btnRestore, btnMin, btnClose;
        Label lblFooter, lblPowerNote;
        TextBox txtLog;
        Point dragPoint;
        bool dragging;
        bool closingByUser = true;

        public ShellForm(string baseDir)
        {
            this.baseDir = baseDir;
            ops = new ShellOps(baseDir, delegate(string s) { UiLog(s); });
            BuildUi();
            LoadConfigs();
            UiLog("壳已启动。配置目录：" + baseDir);
            try
            {
                string gp = Path.Combine(baseDir, "game_path.txt");
                if (File.Exists(gp)) UiLog("自定义游戏路径：" + File.ReadAllText(gp).Trim());
                else UiLog("游戏路径：自动检测（可用“选择游戏路径”指定）");
            }
            catch { }
        }

        void BuildUi()
        {
            Text = "九重霜星 · 帧率锁定";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(920, 738);
            MinimumSize = new Size(920, 738);
            BackColor = Color.FromArgb(7, 20, 38);
            DoubleBuffered = true;
            Font = new Font("Microsoft YaHei UI", 9.5F);
            AutoScaleMode = AutoScaleMode.None;

            Panel title = new Panel();
            title.Location = new Point(0, 0);
            title.Size = new Size(920, 44);
            title.BackColor = Color.FromArgb(5, 15, 29);
            title.MouseDown += delegate(object s, MouseEventArgs e) { dragging = true; dragPoint = e.Location; };
            title.MouseMove += delegate(object s, MouseEventArgs e) { if (dragging) Location = new Point(Location.X + e.X - dragPoint.X, Location.Y + e.Y - dragPoint.Y); };
            title.MouseUp += delegate { dragging = false; };
            Controls.Add(title);

            Label star = new Label();
            star.Text = "✦";
            star.ForeColor = Color.FromArgb(232, 201, 143);
            star.Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold);
            star.AutoSize = true;
            star.Location = new Point(22, 8);
            star.BackColor = Color.Transparent;
            title.Controls.Add(star);

            Label titleText = new Label();
            titleText.Text = "九重霜星  |  帧率锁定";
            titleText.ForeColor = Color.FromArgb(239, 248, 255);
            titleText.Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold);
            titleText.AutoSize = true;
            titleText.Location = new Point(54, 11);
            titleText.BackColor = Color.Transparent;
            title.Controls.Add(titleText);

            Label titleSub = new Label();
            titleSub.Text = "至冬女皇 · 千星帧率锁定  /  Present 精确节拍器";
            titleSub.ForeColor = Color.FromArgb(126, 166, 201);
            titleSub.Font = new Font("Microsoft YaHei UI", 8.5F);
            titleSub.AutoSize = true;
            titleSub.Location = new Point(270, 15);
            titleSub.BackColor = Color.Transparent;
            title.Controls.Add(titleSub);

            btnMin = new FrostButton();
            btnMin.Text = "—";
            btnMin.Location = new Point(824, 7);
            btnMin.Size = new Size(36, 30);
            btnMin.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            btnMin.BaseColor = Color.FromArgb(8, 24, 43);
            btnMin.HoverColor = Color.FromArgb(26, 70, 108);
            btnMin.Click += delegate { WindowState = FormWindowState.Minimized; };
            title.Controls.Add(btnMin);

            btnClose = new FrostButton();
            btnClose.Text = "✕";
            btnClose.Location = new Point(866, 7);
            btnClose.Size = new Size(36, 30);
            btnClose.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            btnClose.BaseColor = Color.FromArgb(8, 24, 43);
            btnClose.HoverColor = Color.FromArgb(150, 48, 72);
            btnClose.Click += delegate { Close(); };
            title.Controls.Add(btnClose);

            Panel header = new Panel();
            header.Location = new Point(0, 44);
            header.Size = new Size(920, 88);
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (LinearGradientBrush b = new LinearGradientBrush(header.ClientRectangle,
                    Color.FromArgb(10, 31, 56), Color.FromArgb(12, 57, 93), 0F))
                {
                    b.WrapMode = WrapMode.TileFlipXY;
                    e.Graphics.FillRectangle(b, header.ClientRectangle);
                }
                using (Pen p = new Pen(Color.FromArgb(58, 110, 155), 1F)) e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
            };
            Controls.Add(header);

            Label h1 = new Label();
            h1.Text = "帧 率 锁 定";
            h1.ForeColor = Color.FromArgb(244, 250, 255);
            h1.Font = new Font("Microsoft YaHei UI", 20F, FontStyle.Bold);
            h1.BackColor = Color.Transparent;
            h1.AutoSize = true;
            h1.Location = new Point(24, 6);
            header.Controls.Add(h1);

            Label h2 = new Label();
            h2.Text = "自由目标帧率 · 帧率字段解锁 · Present 精确节拍 · 后台清理与 P 核调度";
            h2.ForeColor = Color.FromArgb(166, 205, 235);
            h2.Font = new Font("Microsoft YaHei UI", 9F);
            h2.BackColor = Color.Transparent;
            h2.AutoSize = true;
            h2.Location = new Point(26, 50);
            header.Controls.Add(h2);

            Label deco = new Label();
            deco.Text = "❄";
            deco.ForeColor = Color.FromArgb(198, 231, 255);
            deco.Font = new Font("Microsoft YaHei UI", 24F);
            deco.BackColor = Color.Transparent;
            deco.AutoSize = true;
            deco.Location = new Point(848, 18);
            header.Controls.Add(deco);

            Panel sec1 = MakeSection("◆ 帧率目标", 142, 140);
            Controls.Add(sec1);
            Label lf = MakeLabel("目标帧率", 18, 52, 72, 22, Color.FromArgb(198, 222, 242), 9F, false);
            sec1.Controls.Add(lf);
            numFps = new NumericUpDown();
            numFps.Location = new Point(94, 46);
            numFps.Size = new Size(96, 30);
            numFps.Minimum = 30; numFps.Maximum = 1000; numFps.Increment = 1; numFps.DecimalPlaces = 0;
            StyleInput(numFps);
            sec1.Controls.Add(numFps);
            Label lf2 = MakeLabel("FPS", 196, 53, 40, 20, Color.FromArgb(140, 183, 215), 8.5F, false);
            sec1.Controls.Add(lf2);
            int[] presets = new int[] { 120, 240, 360, 384, 480, 626 };
            int px = 246;
            foreach (int v in presets)
            {
                int vv = v;
                FrostButton b = SmallButton(v.ToString(), px, 45, 62, 30);
                b.Click += delegate { numFps.Value = vv; };
                sec1.Controls.Add(b);
                px += 68;
            }
            FrostButton btnPath = SmallButton("选择游戏路径", 674, 45, 172, 30);
            btnPath.Click += delegate { PickGamePath(); };
            sec1.Controls.Add(btnPath);
            sec1.Controls.Add(MakeLabel("连续精确网格：384 档 2604/2605 µs 交替，无 0.5s 窗口配额；其他档按 1s 内 T 帧分数步进。", 18, 86, 830, 20, Color.FromArgb(125, 164, 197), 8.0F, false));
            sec1.Controls.Add(MakeLabel("干净口径：只写游戏帧率字段 + Present 精确节拍，不 Hook 渲染/UI；请保持游戏内垂直同步关闭。", 18, 110, 830, 20, Color.FromArgb(125, 164, 197), 8.0F, false));

            Panel sec2 = MakeSection("◆ 后台清理与核心调度", 292, 172);
            Controls.Add(sec2);
            chkCleanBg = MakeCheck("启动前清理非必需后台应用", 18, 42, 350);
            sec2.Controls.Add(chkCleanBg);
            chkLower = MakeCheck("后台常驻工具降为 Idle + 绑 E核/SMT + EcoQoS", 18, 72, 390);
            sec2.Controls.Add(chkLower);
            chkPower = MakeCheck("电源：关闭核心停放 / EPP=0", 18, 102, 350);
            sec2.Controls.Add(chkPower);
            chkLasso = MakeCheck("暂退 Process Lasso 界面（保留后台规则）", 420, 42, 440);
            sec2.Controls.Add(chkLasso);
            chkStartup = MakeCheck("禁用非必需开机启动项/服务/任务（可恢复）", 420, 72, 440);
            sec2.Controls.Add(chkStartup);
            chkTune = MakeCheck("Windows 游戏优化/更新活动时间/Defender 排除", 420, 102, 440);
            sec2.Controls.Add(chkTune);
            btnClean = SmallButton("立即清理 / 应用", 18, 134, 160, 30);
            btnClean.HoverColor = Color.FromArgb(28, 72, 110);
            btnClean.Click += delegate { RunCleanupNow(); };
            sec2.Controls.Add(btnClean);
            btnRestore = SmallButton("恢复后台与界面", 190, 134, 160, 30);
            btnRestore.Click += delegate { ops.RestoreAll(true, true); };
            sec2.Controls.Add(btnRestore);
            lblPowerNote = MakeLabel("固定调度：原神 P 核 0xFF · Present 0xBE · 宏 High + E 核", 368, 140, 490, 20, Color.FromArgb(125, 164, 197), 8.2F, false);
            sec2.Controls.Add(lblPowerNote);

            Panel sec3 = MakeSection("◆ 逐帧日志、解帧与附加", 474, 106);
            Controls.Add(sec3);
            chkLog = MakeCheck("逐帧写盘（frames.csv / stats.csv）", 18, 42, 400);
            sec3.Controls.Add(chkLog);
            chkDoUnlock = MakeCheck("启用内置解帧", 430, 42, 180);
            sec3.Controls.Add(chkDoUnlock);
            FrostButton btnAttach = SmallButton("附加到运行中原神", 640, 38, 204, 32);
            btnAttach.Click += delegate { SaveOnly(); ops.AttachRunning(); };
            sec3.Controls.Add(btnAttach);
            sec3.Controls.Add(MakeLabel("关闭内置解帧时由 Fufu 解帧（目标999+禁VSync）。保存后约1秒热生效，无需重启原神。", 18, 76, 830, 20, Color.FromArgb(125, 164, 197), 8.2F, false));

            Panel logPanel = new Panel();
            logPanel.Location = new Point(24, 590);
            logPanel.Size = new Size(872, 84);
            logPanel.BackColor = Color.FromArgb(5, 15, 28);
            logPanel.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Color.FromArgb(32, 64, 96))) e.Graphics.DrawRectangle(p, 0, 0, logPanel.Width - 1, logPanel.Height - 1);
            };
            Controls.Add(logPanel);
            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.BackColor = Color.FromArgb(5, 15, 28);
            txtLog.ForeColor = Color.FromArgb(155, 205, 238);
            txtLog.Font = new Font("Consolas", 9F);
            txtLog.Location = new Point(8, 6);
            txtLog.Size = new Size(856, 72);
            logPanel.Controls.Add(txtLog);

            lblFooter = MakeLabel("目标 384 FPS", 24, 692, 430, 24, Color.FromArgb(160, 199, 229), 9F, false);
            Controls.Add(lblFooter);

            btnSave = SmallButton("保存配置", 474, 684, 120, 36);
            btnSave.Click += delegate { SaveOnly(); };
            Controls.Add(btnSave);

            btnLaunch = new FrostButton();
            btnLaunch.Text = "保存并重启原神";
            btnLaunch.Location = new Point(604, 684);
            btnLaunch.Size = new Size(174, 36);
            btnLaunch.BaseColor = Color.FromArgb(30, 114, 164);
            btnLaunch.HoverColor = Color.FromArgb(42, 148, 204);
            btnLaunch.BorderColor = Color.FromArgb(108, 205, 245);
            btnLaunch.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            btnLaunch.Click += delegate { SaveAndLaunch(); };
            Controls.Add(btnLaunch);

            btnExit = SmallButton("恢复并退出", 788, 684, 108, 36);
            btnExit.Click += delegate { closingByUser = true; Close(); };
            Controls.Add(btnExit);

            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (closingByUser) ops.RestoreAll(true, true);
            };
            MouseDown += delegate(object s, MouseEventArgs e) { dragging = true; dragPoint = e.Location; };
            MouseMove += delegate(object s, MouseEventArgs e) { if (dragging) Location = new Point(Location.X + e.X - dragPoint.X, Location.Y + e.Y - dragPoint.Y); };
            MouseUp += delegate { dragging = false; };
            Shown += delegate { Activate(); BringToFront(); };

            // Layout is authored at 96 DPI. Scale positions/sizes (not font points:
            // GDI already renders point fonts at the process DPI) so 150% scaling
            // keeps text inside its controls instead of overlapping.
            float dpiScale = 1F;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpiScale = g.DpiX / 96F;
            if (dpiScale > 1.01F || dpiScale < 0.99F)
            {
                ClientSize = new Size((int)Math.Round(ClientSize.Width * dpiScale), (int)Math.Round(ClientSize.Height * dpiScale));
                MinimumSize = new Size((int)Math.Round(MinimumSize.Width * dpiScale), (int)Math.Round(MinimumSize.Height * dpiScale));
                foreach (Control c in Controls) ScaleChild(c, dpiScale);
            }
        }

        void ScaleChild(Control c, float s)
        {
            c.Location = new Point((int)Math.Round(c.Location.X * s), (int)Math.Round(c.Location.Y * s));
            if (!c.AutoSize) c.Size = new Size((int)Math.Round(c.Width * s), (int)Math.Round(c.Height * s));
            foreach (Control ch in c.Controls) ScaleChild(ch, s);
        }

        Panel MakeSection(string title, int y, int h)
        {
            SectionPanel p = new SectionPanel();
            p.Location = new Point(24, y);
            p.Size = new Size(872, h);
            Label l = new Label();
            l.Text = title;
            l.ForeColor = Color.FromArgb(232, 201, 143);
            l.Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold);
            l.BackColor = Color.Transparent;
            l.AutoSize = true;
            l.Location = new Point(16, 10);
            p.Controls.Add(l);
            return p;
        }

        Label MakeLabel(string text, int x, int y, int w, int h, Color color, float size, bool bold)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = color;
            l.Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
            l.BackColor = Color.Transparent;
            l.AutoSize = false;
            l.Location = new Point(x, y);
            l.Size = new Size(w, h);
            return l;
        }

        FrostCheck MakeCheck(string text, int x, int y, int w)
        {
            FrostCheck c = new FrostCheck();
            c.Text = text;
            c.Location = new Point(x, y);
            c.Size = new Size(w, 28);
            c.Checked = true;
            return c;
        }

        FrostButton SmallButton(string text, int x, int y, int w, int h)
        {
            FrostButton b = new FrostButton();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.BaseColor = Color.FromArgb(16, 42, 69);
            b.HoverColor = Color.FromArgb(25, 64, 100);
            b.BorderColor = Color.FromArgb(47, 89, 129);
            b.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular);
            return b;
        }

        void StyleInput(Control c)
        {
            c.BackColor = Color.FromArgb(7, 21, 38);
            c.ForeColor = Color.FromArgb(235, 247, 255);
            c.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
        }

        void PickGamePath()
        {
            try
            {
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "选择原神程序（YuanShen.exe 或 GenshinImpact.exe）";
                    dlg.Filter = "原神程序|YuanShen.exe;GenshinImpact.exe|所有可执行文件|*.exe";
                    dlg.CheckFileExists = true;
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        ShellOps.WriteText(Path.Combine(baseDir, "game_path.txt"), dlg.FileName);
                        UiLog("游戏路径已保存：" + dlg.FileName);
                    }
                }
            }
            catch (Exception ex) { UiLog("选择游戏路径失败：" + ex.Message); }
        }

        void LoadConfigs()
        {
            float fps = ShellOps.ReadFloat(Path.Combine(baseDir, "target_fps.txt"), 384);
            try { numFps.Value = Math.Max(numFps.Minimum, Math.Min(numFps.Maximum, (decimal)Math.Round(fps))); } catch { numFps.Value = 384; }
            float lg = ShellOps.ReadFloat(Path.Combine(baseDir, "log_frames.txt"), 0F);
            chkLog.Checked = lg > 0.5F;
            float du = ShellOps.ReadFloat(Path.Combine(baseDir, "do_unlock.txt"), 1F);
            chkDoUnlock.Checked = du > 0.5F;
            chkCleanBg.Checked = true;
            chkLower.Checked = true;
            chkPower.Checked = true;
            chkLasso.Checked = true;
            chkStartup.Checked = true;
            chkTune.Checked = true;
            UpdateFooter();
            numFps.ValueChanged += delegate { UpdateFooter(); };
            chkLog.CheckedChanged += delegate { UpdateFooter(); };
            chkDoUnlock.CheckedChanged += delegate { UpdateFooter(); };
        }

        void UpdateFooter()
        {
            lblFooter.Text = string.Format("{0} FPS  ·  {1}  ·  日志 {2}",
                (int)numFps.Value, chkDoUnlock.Checked ? "内置解帧+节拍" : "仅节拍(外部解帧)", chkLog.Checked ? "开" : "关");
        }

        void UiLog(string msg)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + msg + Environment.NewLine;
            ShellLog.Write(msg);
            try
            {
                if (InvokeRequired) { BeginInvoke(new Action(delegate { AppendLog(line); })); }
                else AppendLog(line);
            }
            catch { }
        }

        void AppendLog(string line)
        {
            if (txtLog == null) return;
            txtLog.AppendText(line);
            txtLog.SelectionStart = txtLog.TextLength;
            txtLog.ScrollToCaret();
        }

        void SaveOnly()
        {
            try
            {
                string fps = ((int)numFps.Value).ToString();
                ops.WriteConfigs(fps, chkDoUnlock.Checked, chkLog.Checked);
                ops.DeleteOldLogsIfDisabled(chkLog.Checked);
                UpdateFooter();
            }
            catch (Exception ex) { UiLog("保存失败：" + ex.Message); }
        }

        void RunCleanupNow()
        {
            try
            {
                ops.CleanupAll(chkCleanBg.Checked, chkLasso.Checked, chkLower.Checked, chkPower.Checked, chkStartup.Checked, chkTune.Checked);
            }
            catch (Exception ex) { UiLog("清理失败：" + ex.Message); }
        }

        void SaveAndLaunch()
        {
            SaveOnly();
            try
            {
                Process[] games = Process.GetProcessesByName("YuanShen");
                bool running = games.Length > 0;
                foreach (Process g in games) g.Dispose();
                if (running)
                {
                    DialogResult r = MessageBox.Show(this, "配置保存后会自动热重载（无需重启即可生效）。\r\n是否还要结束当前原神并重新启动，以同时应用启动前清理/电源设置？", "九重霜星 · 帧率锁定",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r != DialogResult.Yes) { UiLog("已保存配置，未重启游戏。"); return; }
                }
                ops.CleanupAll(chkCleanBg.Checked, chkLasso.Checked, chkLower.Checked, chkPower.Checked, chkStartup.Checked, chkTune.Checked);
                if (ops.LaunchGame())
                {
                    UiLog("壳将最小化并继续保管 Process Lasso/宏守护/电源设置；关闭壳会恢复。");
                    WindowState = FormWindowState.Minimized;
                }
            }
            catch (Exception ex) { UiLog("启动失败：" + ex.Message); }
        }
    }
}

