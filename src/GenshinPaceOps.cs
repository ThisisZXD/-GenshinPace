using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace GenshinPaceShell
{
    class ShellOps
    {
        readonly string baseDir;
        readonly Action<string> log;
        bool lassoClosed;
        List<string> lowered = new List<string>();
        string powerBackupPath;
        string loweredPath;
        string lassoMarkerPath;

        static readonly string[] KillNames = new string[] {
            "msedge","chrome","firefox","brave","QQBrowser","qmbrowser","QQMusic",
            "QQ","WeChat","Weixin","WeChatAppEx","DingTalk","Feishu",
            "wallpaper64","wallpaper32","steam","steamwebhelper","EpicGamesLauncher","EpicWebHelper",
            "Discord","Telegram","WPS","wpscloudsvr","Spotify","CloudMusic",
            "BaiduNetdisk","Thunder","Quark","Notion","Slack","Teams","ms-teams",
            "obs64","MuMuRemoteBackend","MuMuNxService","PhoneExperienceHost"
        };
        static readonly string[] SoftNames = new string[] {
            "ChatGPT","codex-plus-plus","codex","codex-computer-use-swift","codex-windows-sandbox-service",
            "node","msedgewebview2","GameViewer","GameViewerServer","GameViewerHealthd",
            "WindowsTerminal","NVIDIA Overlay","HWiNFO64","crashpad_handler"
        };

        public ShellOps(string baseDir, Action<string> log)
        {
            this.baseDir = baseDir;
            this.log = log;
            powerBackupPath = Path.Combine(baseDir, "电源备份.json");
            loweredPath = Path.Combine(baseDir, "lowered_tools.txt");
            lassoMarkerPath = Path.Combine(baseDir, "lasso_closed.txt");
        }

        void Say(string s) { if (log != null) log(s); }

        public static float ReadFloat(string path, float def)
        {
            try
            {
                if (!File.Exists(path)) return def;
                string s = File.ReadAllText(path).Trim();
                float v;
                if (float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return v;
            }
            catch { }
            return def;
        }

        public static void WriteText(string path, string text)
        {
            File.WriteAllText(path, text, Encoding.ASCII);
        }

        public void KillBackground()
        {
            List<string> killed = new List<string>();
            foreach (string n in KillNames)
            {
                Process[] ps = Process.GetProcessesByName(n);
                foreach (Process p in ps)
                {
                    try
                    {
                        if (p.Id == Process.GetCurrentProcess().Id) continue;
                        p.Kill();
                        if (!killed.Contains(n)) killed.Add(n);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            Say(killed.Count == 0 ? "后台：没有匹配到可结束的进程。" : "后台已结束：" + string.Join(", ", killed.ToArray()));
        }

        void SaveLowered()
        {
            try
            {
                SortedSet<string> set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(loweredPath))
                {
                    foreach (string line in File.ReadAllLines(loweredPath, Encoding.UTF8))
                    {
                        string t = line.Trim();
                        if (t.Length > 0) set.Add(t);
                    }
                }
                foreach (string n in lowered) set.Add(n);
                File.WriteAllLines(loweredPath, set.ToArray(), new UTF8Encoding(false));
            }
            catch { }
        }

        void LoadLowered()
        {
            try
            {
                if (!File.Exists(loweredPath)) return;
                foreach (string line in File.ReadAllLines(loweredPath, Encoding.UTF8))
                {
                    string t = line.Trim();
                    if (t.Length > 0 && !lowered.Contains(t)) lowered.Add(t);
                }
            }
            catch { }
        }

        public void LowerSoftTools()
        {
            List<string> done = new List<string>();
            foreach (string n in SoftNames)
            {
                Process[] ps = Process.GetProcessesByName(n);
                foreach (Process p in ps)
                {
                    try
                    {
                        if (p.Id == Process.GetCurrentProcess().Id) continue;
                        if (p.PriorityClass != ProcessPriorityClass.Idle)
                        {
                            p.PriorityClass = ProcessPriorityClass.Idle;
                            if (!lowered.Contains(n)) lowered.Add(n);
                            if (!done.Contains(n)) done.Add(n);
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            if (lowered.Count > 0) SaveLowered();
            Say(done.Count == 0 ? "后台常驻工具：无需调整（或无权调整）。" : "后台降为 Idle：" + string.Join(", ", done.ToArray()));
        }

        public void RestoreSoftTools()
        {
            if (lowered.Count == 0) LoadLowered();
            List<string> done = new List<string>();
            foreach (string n in lowered)
            {
                Process[] ps = Process.GetProcessesByName(n);
                foreach (Process p in ps)
                {
                    try
                    {
                        p.PriorityClass = ProcessPriorityClass.Normal;
                        if (!done.Contains(n)) done.Add(n);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            lowered.Clear();
            try { if (File.Exists(loweredPath)) File.Delete(loweredPath); } catch { }
            if (done.Count > 0) Say("后台优先级恢复 Normal：" + string.Join(", ", done.ToArray()));
        }

        bool GovernorRunning()
        {
            Process[] ps = Process.GetProcessesByName("ProcessGovernor");
            bool any = ps.Length > 0;
            foreach (Process p in ps) p.Dispose();
            return any;
        }

        string LassoExe()
        {
            string[] roots = new string[] {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            foreach (string r in roots)
            {
                if (string.IsNullOrEmpty(r)) continue;
                string p = Path.Combine(r, "Process Lasso", "ProcessLasso.exe");
                if (File.Exists(p)) return p;
            }
            return null;
        }

        public void CloseProcessLassoUI()
        {
            Process[] ui = Process.GetProcessesByName("ProcessLasso");
            if (ui.Length == 0)
            {
                Say("Process Lasso：界面未运行，后台 ProcessGovernor 保留。");
                return;
            }
            if (!GovernorRunning())
            {
                foreach (Process p in ui) p.Dispose();
                Say("Process Lasso：未发现 ProcessGovernor 后台进程，跳过关闭界面。");
                return;
            }
            bool anyClosed = false;
            foreach (Process p in ui)
            {
                int pid = p.Id;
                try
                {
                    bool closed = false;
                    if (p.MainWindowHandle != IntPtr.Zero)
                    {
                        p.CloseMainWindow();
                        if (p.WaitForExit(1200)) closed = true;
                    }
                    if (!closed)
                    {
                        try { p.Kill(); closed = p.WaitForExit(1500); } catch { closed = false; }
                    }
                    if (closed)
                    {
                        anyClosed = true;
                        Say("Process Lasso：已暂退界面 PID " + pid + "，保留 ProcessGovernor 后台规则。");
                    }
                    else Say("Process Lasso：界面 PID " + pid + " 未能退出，已保留。");
                }
                catch (Exception ex) { Say("Process Lasso：关闭界面异常 " + ex.Message); }
                finally { p.Dispose(); }
            }
            if (anyClosed && !GovernorRunning())
                Say("Process Lasso：警告，ProcessGovernor 后台进程未在运行。");
            if (anyClosed)
            {
                lassoClosed = true;
                try { File.WriteAllText(lassoMarkerPath, "closed", Encoding.ASCII); } catch { }
            }
        }

        public void RestoreProcessLassoUI()
        {
            if (!lassoClosed && File.Exists(lassoMarkerPath)) lassoClosed = true;
            if (!lassoClosed) return;
            bool already = Process.GetProcessesByName("ProcessLasso").Length > 0;
            if (already)
            {
                lassoClosed = false;
                try { if (File.Exists(lassoMarkerPath)) File.Delete(lassoMarkerPath); } catch { }
                Say("Process Lasso：界面已存在，无需恢复。");
                return;
            }
            string exe = LassoExe();
            if (exe == null) { Say("Process Lasso：未找到 ProcessLasso.exe，无法恢复界面。"); return; }
            try
            {
                Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
                lassoClosed = false;
                try { if (File.Exists(lassoMarkerPath)) File.Delete(lassoMarkerPath); } catch { }
                Say("Process Lasso：已恢复界面。");
            }
            catch (Exception ex) { Say("Process Lasso：恢复界面失败 " + ex.Message); }
        }

        string RunPowercfg(string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("powercfg", args);
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit(5000);
                    return output + err;
                }
            }
            catch { return ""; }
        }

        string ActiveScheme()
        {
            string txt = RunPowercfg("/getactivescheme");
            Match m = Regex.Match(txt, "([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
        }

        public void ApplyPowerPlan()
        {
            string old = ActiveScheme();
            if (!string.IsNullOrEmpty(old) && !File.Exists(powerBackupPath))
            {
                try { File.WriteAllText(powerBackupPath, old, Encoding.UTF8); } catch { }
            }
            string high = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
            string sub = "54533251-82be-4824-96c1-47b60b740d00";
            RunPowercfg("/setactive " + high);
            RunPowercfg("/setacvalueindex " + high + " " + sub + " 0cc5b647-c1df-4637-891a-dec35c318583 100");
            RunPowercfg("/setacvalueindex " + high + " " + sub + " 0cc5b647-c1df-4637-891a-dec35c318584 100");
            RunPowercfg("/setacvalueindex " + high + " " + sub + " 36687f9e-e3a5-4dbf-b1dc-15eb381c6863 0");
            RunPowercfg("/setacvalueindex " + high + " " + sub + " 36687f9e-e3a5-4dbf-b1dc-15eb381c6864 0");
            RunPowercfg("/setactive " + high);
            Say("电源：高性能方案，已关闭核心停放并把 EPP 设为 0。");
        }

        public void RestorePowerPlan()
        {
            bool hadBackup = File.Exists(powerBackupPath);
            try
            {
                if (hadBackup)
                {
                    string old = File.ReadAllText(powerBackupPath).Trim();
                    if (old.Length > 0)
                    {
                        RunPowercfg("/setactive " + old);
                        try { File.Delete(powerBackupPath); } catch { }
                        Say("电源：已恢复原方案 " + old + "。");
                        return;
                    }
                }
            }
            catch { }
            Say("电源：没有备份方案，保持当前方案。");
        }

        public void ScanMatched()
        {
            Say("=== 后台扫描开始 ===");
            int listed = 0;
            foreach (string n in KillNames)
            {
                try
                {
                    Process[] ps = Process.GetProcessesByName(n);
                    int cnt = 0; long mb = 0;
                    foreach (Process p in ps)
                    {
                        try { if (p.Id != Process.GetCurrentProcess().Id) { cnt++; mb += p.WorkingSet64; } } catch { }
                        finally { p.Dispose(); }
                    }
                    if (cnt > 0) { Say(string.Format("将结束：{0} ×{1} 约 {2} MB", n, cnt, mb / 1048576)); listed++; }
                }
                catch { }
            }
            foreach (string n in SoftNames)
            {
                try
                {
                    Process[] ps = Process.GetProcessesByName(n);
                    int cnt = 0; long mb = 0;
                    foreach (Process p in ps)
                    {
                        try { if (p.Id != Process.GetCurrentProcess().Id) { cnt++; mb += p.WorkingSet64; } } catch { }
                        finally { p.Dispose(); }
                    }
                    if (cnt > 0) { Say(string.Format("将降为 Idle：{0} ×{1} 约 {2} MB", n, cnt, mb / 1048576)); listed++; }
                }
                catch { }
            }
            if (listed == 0) Say("当前没有匹配的清理/降权目标。");
            Say("=== 后台扫描结束 ===");
        }

        public void CleanupAll(bool killBackground, bool closeLasso, bool lowerSoft, bool applyPower)
        {
            Say("=== 清理/应用开始 ===");
            if (killBackground) KillBackground();
            if (lowerSoft) LowerSoftTools();
            if (closeLasso) CloseProcessLassoUI();
            if (applyPower) ApplyPowerPlan();
            Say("=== 清理/应用完成 ===");
        }

        public void RestoreAll(bool restoreLasso, bool restorePower)
        {
            Say("=== 恢复开始 ===");
            RestoreSoftTools();
            if (restoreLasso) RestoreProcessLassoUI();
            if (restorePower) RestorePowerPlan();
            Say("=== 恢复完成 ===");
        }

        public void WriteConfigs(string targetFps, bool doUnlock, bool logFrames)
        {
            WriteText(Path.Combine(baseDir, "target_fps.txt"), targetFps);
            WriteText(Path.Combine(baseDir, "do_unlock.txt"), doUnlock ? "1" : "0");
            WriteText(Path.Combine(baseDir, "log_frames.txt"), logFrames ? "1" : "0");
            Say("配置已写入：" + baseDir + " （FPS " + targetFps + " / 内置解帧 " + (doUnlock ? "开" : "关") + " / 逐帧日志 " + (logFrames ? "开" : "关") + "）");
        }

        public void DeleteOldLogsIfDisabled(bool logFrames)
        {
            if (logFrames) return;
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GenshinPace");
                string f1 = Path.Combine(dir, "frames.csv");
                string f2 = Path.Combine(dir, "stats.csv");
                if (File.Exists(f1)) File.Delete(f1);
                if (File.Exists(f2)) File.Delete(f2);
                Say("逐帧日志已关闭：已清理旧 frames.csv / stats.csv。");
            }
            catch { }
        }

        public bool AttachRunning()
        {
            string launcher = Path.Combine(baseDir, "GenshinPaceLauncher.exe");
            if (!File.Exists(launcher))
            {
                Say("找不到启动器：" + launcher);
                return false;
            }
            Process[] games = Process.GetProcessesByName("YuanShen");
            bool running = games.Length > 0;
            foreach (Process g in games) g.Dispose();
            if (!running)
            {
                Say("未检测到运行中的原神，无法附加。");
                return false;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(launcher, "--attach");
                psi.WorkingDirectory = baseDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process p = Process.Start(psi);
                bool exited = p.WaitForExit(20000);
                int code = exited ? p.ExitCode : -1;
                Say("窗口 Hook 附加：" + (exited ? ("启动器退出码 " + code.ToString()) : "超时"));
                p.Dispose();
                return exited && code == 0;
            }
            catch (Exception ex)
            {
                Say("附加失败：" + ex.Message);
                return false;
            }
        }

        public bool LaunchGame()
        {
            string launcher = Path.Combine(baseDir, "GenshinPaceLauncher.exe");
            if (!File.Exists(launcher))
            {
                Say("找不到启动器：" + launcher);
                return false;
            }
            Process[] games = Process.GetProcessesByName("YuanShen");
            if (games.Length > 0)
            {
                foreach (Process p in games)
                {
                    try { p.Kill(); } catch { }
                    finally { p.Dispose(); }
                }
                Say("已结束旧原神进程，等待退出...");
                Thread.Sleep(900);
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(launcher, "");
                psi.WorkingDirectory = baseDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process p = Process.Start(psi);
                bool exited = p.WaitForExit(15000);
                Say("启动器：" + (exited ? ("退出码 " + p.ExitCode.ToString()) : "仍在运行（等待超时）"));
                p.Dispose();
                Thread.Sleep(1500);
                Process[] now = Process.GetProcessesByName("YuanShen");
                bool ok = now.Length > 0;
                foreach (Process g in now) g.Dispose();
                if (ok) Say("原神已启动，插件与宏守护已注入/拉起。");
                else Say("未检测到原神进程，请查看 launcher.log。");
                return ok;
            }
            catch (Exception ex)
            {
                Say("启动失败：" + ex.Message);
                return false;
            }
        }
    }
}
