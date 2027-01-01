using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using System.Runtime.InteropServices;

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
        string startupBackupDir;
        string startupManifest;
        string startupFilesDir;
        string winTuneDir;
        string winTuneManifest;
        string winTuneFilesDir;

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformationEx(int RelationshipType, IntPtr Buffer, ref uint ReturnedLength);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetProcessInformation(IntPtr hProcess, int ProcessInformationClass, ref PROCESS_POWER_THROTTLING_STATE PowerThrottling, int ProcessInformationLength);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetProcessAffinityMask(IntPtr hProcess, UIntPtr dwProcessAffinityMask);

        static ulong TopoAllMask()
        {
            int n = Environment.ProcessorCount;
            if (n >= 64) return ulong.MaxValue;
            return (1UL << n) - 1UL;
        }

        static ulong TopoLowerMask(out bool smtFallback)
        {
            smtFallback = false;
            uint len = 0;
            GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref len);
            if (len == 0) return 0;
            IntPtr buf = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!GetLogicalProcessorInformationEx(0, buf, ref len)) return 0;
                ulong[] byClass = new ulong[256];
                bool[] seen = new bool[256];
                ulong coreAll = 0, corePrimary = 0;
                int off = 0;
                while (off + 8 <= (int)len)
                {
                    int rel = Marshal.ReadInt32(buf, off);
                    int sz = Marshal.ReadInt32(buf, off + 4);
                    if (sz <= 0 || off + sz > (int)len) break;
                    if (rel == 0 && sz >= 48)
                    {
                        byte eff = Marshal.ReadByte(buf, off + 9);
                        ulong mask = (ulong)Marshal.ReadIntPtr(buf, off + 32).ToInt64();
                        if (mask != 0)
                        {
                            byClass[eff] |= mask;
                            seen[eff] = true;
                            coreAll |= mask;
                            corePrimary |= (mask & (~mask + 1UL));
                        }
                    }
                    off += sz;
                }
                int maxClass = -1;
                for (int i = 0; i < 256; i++) if (seen[i] && byClass[i] != 0) maxClass = i;
                if (maxClass < 0) return 0;
                int lower = 0;
                for (int i = 0; i < maxClass; i++) if (seen[i] && byClass[i] != 0) lower++;
                if (lower > 0)
                {
                    ulong e = 0;
                    for (int i = 0; i < maxClass; i++) if (seen[i]) e |= byClass[i];
                    return e;
                }
                ulong secondary = coreAll & ~corePrimary;
                if (secondary != 0) { smtFallback = true; return secondary; }
                return 0;
            }
            catch { return 0; }
            finally { Marshal.FreeHGlobal(buf); }
        }

        static bool SetEcoQoS(IntPtr h, bool enable)
        {
            try
            {
                PROCESS_POWER_THROTTLING_STATE st = new PROCESS_POWER_THROTTLING_STATE();
                st.Version = 1;
                st.ControlMask = 1; // PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                st.StateMask = enable ? 1u : 0u;
                return SetProcessInformation(h, 4, ref st, Marshal.SizeOf(typeof(PROCESS_POWER_THROTTLING_STATE)));
            }
            catch { return false; }
        }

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
            "WindowsTerminal","NVIDIA Overlay","HWiNFO64","crashpad_handler",
            "MSPCManagerService","MSPCManagerCore","GameManagerService3",
            "RazerAppEngine","SogouCloud","OneDrive"
        };
        static readonly string[] StartupServices = new string[] {
            "MuMuRemoteService","PBCCRCPassGuardXInputService",
            "ToDesk_Service","Wallpaper Engine Service","PCManager Service Store"
        };

        static string ScQuoted(string svc) { return "\"" + svc + "\""; }

        public ShellOps(string baseDir, Action<string> log)
        {
            this.baseDir = baseDir;
            this.log = log;
            powerBackupPath = Path.Combine(baseDir, "电源备份.json");
            loweredPath = Path.Combine(baseDir, "lowered_tools.txt");
            lassoMarkerPath = Path.Combine(baseDir, "lasso_closed.txt");
            startupBackupDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GenshinPace", "startup_backup");
            startupManifest = Path.Combine(startupBackupDir, "manifest.tsv");
            startupFilesDir = Path.Combine(startupBackupDir, "files");
            winTuneDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GenshinPace", "windows_tune");
            winTuneManifest = Path.Combine(winTuneDir, "manifest.tsv");
            winTuneFilesDir = Path.Combine(winTuneDir, "files");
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
            bool smtFallback = false;
            ulong eMask = TopoLowerMask(out smtFallback);
            ulong allMask = TopoAllMask();
            List<string> done = new List<string>();
            List<string> bound = new List<string>();
            List<string> eco = new List<string>();
            foreach (string n in SoftNames)
            {
                Process[] ps = Process.GetProcessesByName(n);
                foreach (Process p in ps)
                {
                    bool touched = false;
                    try
                    {
                        if (p.Id == Process.GetCurrentProcess().Id) continue;
                        try
                        {
                            if (p.PriorityClass != ProcessPriorityClass.Idle)
                            {
                                p.PriorityClass = ProcessPriorityClass.Idle;
                                touched = true;
                            }
                        }
                        catch { }
                        if (eMask != 0)
                        {
                            try
                            {
                                if (SetProcessAffinityMask(p.Handle, new UIntPtr(eMask)))
                                {
                                    touched = true;
                                    if (!bound.Contains(n)) bound.Add(n);
                                }
                            }
                            catch { }
                        }
                        try
                        {
                            if (SetEcoQoS(p.Handle, true))
                            {
                                touched = true;
                                if (!eco.Contains(n)) eco.Add(n);
                            }
                        }
                        catch { }
                        if (touched)
                        {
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
            if (eMask != 0)
                Say((smtFallback ? "后台绑定 SMT 兄弟线程：0x" : "后台绑定 E 核：0x") + eMask.ToString("X") + "（" + (bound.Count == 0 ? "未成功" : string.Join(", ", bound.ToArray())) + "）");
            else
                Say("后台绑核：未检测到独立 E 核或 SMT 兄弟线程，仅 Idle + EcoQoS。");
            if (eco.Count > 0) Say("后台 EcoQoS 已开启：" + string.Join(", ", eco.ToArray()));
        }

        public void RestoreSoftTools()
        {
            if (lowered.Count == 0) LoadLowered();
            ulong allMask = TopoAllMask();
            List<string> done = new List<string>();
            foreach (string n in lowered)
            {
                Process[] ps = Process.GetProcessesByName(n);
                foreach (Process p in ps)
                {
                    try
                    {
                        p.PriorityClass = ProcessPriorityClass.Normal;
                        if (allMask != 0)
                        {
                            try { SetProcessAffinityMask(p.Handle, new UIntPtr(allMask)); } catch { }
                        }
                        try { SetEcoQoS(p.Handle, false); } catch { }
                        if (!done.Contains(n)) done.Add(n);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            lowered.Clear();
            try { if (File.Exists(loweredPath)) File.Delete(loweredPath); } catch { }
            if (done.Count > 0) Say("后台优先级恢复 Normal / 全核 / 关闭 EcoQoS：" + string.Join(", ", done.ToArray()));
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

        static string Esc(string s) { return Uri.EscapeDataString(s ?? ""); }
        static string Unesc(string s) { try { return Uri.UnescapeDataString(s); } catch { return s; } }

        static bool MatchStartupRunName(string name)
        {
            string l = name.ToLowerInvariant();
            string[] kws = new string[] {
                "gameviewer","mumuplayerservice","quarkclouddriveupdater","qqmusic","dingtalk",
                "mozilla-firefox","microsoftedgeautolaunch","codexpluspluswatcher","awesun","xmousebuttoncontrol"
            };
            foreach (string k in kws) if (l.StartsWith(k)) return true;
            return false;
        }

        static bool MatchStartupFile(string fileName)
        {
            string l = fileName.ToLowerInvariant();
            return l == "codexpluspluswatcher.lnk" || l == "no reload mod manager.lnk"
                || l == "codexpluspluswatcher.url" || l == "no reload mod manager.url";
        }

        static bool MatchStartupTask(string name)
        {
            string l = (name ?? "").ToLowerInvariant();
            return l.Contains("hwinfo")
                || l.Contains("firefox background update")
                || l.Contains("firefox default browser agent")
                || l.Contains("quarkclouddriveupdatertaskuser")
                || l.Contains("msiafterburner")
                || l.Contains("rtss")
                || l.Contains("process lasso management console")
                || l.Contains("trccappstartup")
                || l.Contains("征信");
        }

        List<string> ListStartupTasks()
        {
            List<string> res = new List<string>();
            try
            {
                string csv = RunTool("schtasks.exe", "/Query /FO CSV /NH");
                foreach (string raw in csv.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string line = raw.Trim();
                    if (!line.StartsWith("\"")) continue;
                    int end = line.IndexOf('"', 1);
                    if (end <= 1) continue;
                    string name = line.Substring(1, end - 1);
                    if (MatchStartupTask(name) && !res.Contains(name)) res.Add(name);
                }
            }
            catch { }
            return res;
        }

        void ManifestAppendUniqueTo(string manifest, string keyPrefix, string line)
        {
            try
            {
                string dir = Path.GetDirectoryName(manifest);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(manifest))
                {
                    foreach (string old in File.ReadAllLines(manifest, Encoding.UTF8))
                        if (old.StartsWith(keyPrefix, StringComparison.OrdinalIgnoreCase)) return;
                }
                File.AppendAllText(manifest, line + "\n", new UTF8Encoding(false));
            }
            catch { }
        }

        void ManifestAppendUnique(string keyPrefix, string line)
        {
            ManifestAppendUniqueTo(startupManifest, keyPrefix, line);
        }

        string RunTool(string file, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, args);
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit(8000);
                    return output + err;
                }
            }
            catch { return ""; }
        }

        int RunToolExitCode(string file, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, args);
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(8000))
                    {
                        try { p.Kill(); } catch { }
                        return -1;
                    }
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }

        static string RunTagPath(string tag)
        {
            if (tag == "HKLM32") return "Software\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Run";
            return "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        }

        RegistryKey OpenRunKey(string tag, bool writable)
        {
            try
            {
                RegistryKey root = tag == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                return root.OpenSubKey(RunTagPath(tag), writable);
            }
            catch { return null; }
        }

        public void ScanStartup()
        {
            Say("=== 启动项/服务扫描开始 ===");
            int found = 0;
            string[] tags = new string[] { "HKCU", "HKLM", "HKLM32" };
            foreach (string tag in tags)
            {
                using (RegistryKey k = OpenRunKey(tag, false))
                {
                    if (k == null) continue;
                    foreach (string name in k.GetValueNames())
                    {
                        if (!MatchStartupRunName(name)) continue;
                        Say("将禁用启动项：" + tag + " Run\\" + name);
                        found++;
                    }
                }
            }
            string[] folders = new string[] {
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
            };
            foreach (string folder in folders)
            {
                try
                {
                    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
                    foreach (string f in Directory.GetFiles(folder))
                    {
                        string fn = Path.GetFileName(f);
                        if (MatchStartupFile(fn)) { Say("将禁用启动文件夹项：" + fn); found++; }
                    }
                }
                catch { }
            }
            foreach (string svc in StartupServices)
            {
                try
                {
                    using (RegistryKey sk = Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Services\\" + svc, false))
                    {
                        if (sk == null) continue;
                        object v = sk.GetValue("Start");
                        int st = v == null ? 3 : Convert.ToInt32(v);
                        if (st == 2 || st == 3)
                        {
                            Say("将禁用自启服务：" + svc + "（当前 Start=" + st + "）");
                            found++;
                        }
                    }
                }
                catch { }
            }
            foreach (string task in ListStartupTasks())
            {
                Say("将禁用计划任务：" + task);
                found++;
            }
            string pbTask = "\\人行征信安全控件安全输入程序";
            if (RunToolExitCode("schtasks.exe", "/Query /TN \"" + pbTask + "\"") == 0)
            {
                Say("将禁用计划任务：" + pbTask);
                found++;
            }
            if (found == 0) Say("当前没有匹配的可禁用启动项/服务/任务。");
            Say("=== 启动项/服务扫描结束 ===");
        }

        public void CleanStartup()
        {
            Say("=== 启动项清理开始 ===");
            try { Directory.CreateDirectory(startupBackupDir); Directory.CreateDirectory(startupFilesDir); } catch { }
            string[] tags = new string[] { "HKCU", "HKLM", "HKLM32" };
            foreach (string tag in tags)
            {
                try
                {
                    using (RegistryKey k = OpenRunKey(tag, true))
                    {
                        if (k == null) continue;
                        string[] names = k.GetValueNames();
                        foreach (string name in names)
                        {
                            if (!MatchStartupRunName(name)) continue;
                            try
                            {
                                RegistryValueKind kind = k.GetValueKind(name);
                                object val = k.GetValue(name);
                                string data = val == null ? "" : Convert.ToString(val);
                                string keyPrefix = "REG\t" + tag + "\t" + Esc(RunTagPath(tag)) + "\t" + Esc(name) + "\t";
                                ManifestAppendUnique(keyPrefix, keyPrefix + ((int)kind).ToString() + "\t" + Esc(data));
                                k.DeleteValue(name, false);
                                Say("已禁用启动项：" + tag + " Run\\" + name);
                            }
                            catch (Exception ex) { Say("启动项处理失败：" + name + "：" + ex.Message); }
                        }
                    }
                }
                catch (Exception ex) { Say("启动项注册表访问失败（需要管理员）：" + tag + "：" + ex.Message); }
            }
            string[] folders = new string[] {
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
            };
            foreach (string folder in folders)
            {
                try
                {
                    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
                    foreach (string f in Directory.GetFiles(folder))
                    {
                        string fn = Path.GetFileName(f);
                        if (!MatchStartupFile(fn)) continue;
                        try
                        {
                            string dest = Path.Combine(startupFilesDir, DateTime.Now.ToString("yyyyMMdd_HHmmss_") + fn);
                            ManifestAppendUnique("FILE\t" + Esc(f) + "\t", "FILE\t" + Esc(f) + "\t" + Esc(dest));
                            File.Move(f, dest);
                            Say("已禁用启动文件夹项：" + fn);
                        }
                        catch (Exception ex) { Say("启动文件夹项处理失败：" + fn + "：" + ex.Message); }
                    }
                }
                catch { }
            }
            foreach (string svc in StartupServices)
            {
                try
                {
                    using (RegistryKey sk = Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Services\\" + svc, true))
                    {
                        if (sk == null) continue;
                        object v = sk.GetValue("Start");
                        int st = v == null ? 3 : Convert.ToInt32(v);
                        if (st == 2 || st == 3)
                        {
                            string wasRunning = RunTool("sc.exe", "query " + ScQuoted(svc)).IndexOf("RUNNING", StringComparison.OrdinalIgnoreCase) >= 0 ? "1" : "0";
                            ManifestAppendUnique("SVC\t" + Esc(svc) + "\t", "SVC\t" + Esc(svc) + "\t" + st.ToString() + "\t" + wasRunning);
                            sk.SetValue("Start", 4, RegistryValueKind.DWord);
                            RunTool("sc.exe", "stop " + ScQuoted(svc));
                            Say("已禁用自启服务：" + svc);
                        }
                    }
                }
                catch (Exception ex) { Say("服务处理失败：" + svc + "：" + ex.Message); }
            }
            foreach (string task in ListStartupTasks())
            {
                try
                {
                    ManifestAppendUnique("TASK\t" + Esc(task) + "\t", "TASK\t" + Esc(task) + "\t1");
                    RunTool("schtasks.exe", "/Change /TN \"" + task + "\" /DISABLE");
                    Say("已禁用计划任务：" + task);
                }
                catch (Exception ex) { Say("计划任务处理失败：" + task + "：" + ex.Message); }
            }
            try
            {
                string pbTask = "\\人行征信安全控件安全输入程序";
                if (RunToolExitCode("schtasks.exe", "/Query /TN \"" + pbTask + "\"") == 0)
                {
                    ManifestAppendUnique("TASK\t" + Esc(pbTask) + "\t", "TASK\t" + Esc(pbTask) + "\t1");
                    RunTool("schtasks.exe", "/Change /TN \"" + pbTask + "\" /DISABLE");
                    Say("已禁用计划任务：" + pbTask);
                }
            }
            catch (Exception ex) { Say("计划任务处理失败：" + ex.Message); }
            Say("=== 启动项清理完成 ===");
        }

        List<string> QueryGameViewerDisplayIds()
        {
            List<string> res = new List<string>();
            try
            {
                string ps = "-NoProfile -ExecutionPolicy Bypass -Command \"Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { ($_.FriendlyName -like '*GameViewer*') -or ($_.Name -like '*GameViewer*') } | ForEach-Object { $_.InstanceId }\"";
                string output = RunTool("powershell.exe", ps);
                foreach (string raw in output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string line = raw.Trim();
                    if (line.Length > 4 && line.IndexOf('\\') > 0 && line.IndexOf(' ') < 0 && !res.Contains(line)) res.Add(line);
                }
            }
            catch { }
            return res;
        }

        public void ScanGameViewerRemote()
        {
            try
            {
                string q = RunTool("sc.exe", "query " + ScQuoted("GameViewerService"));
                bool running = q.IndexOf("RUNNING", StringComparison.OrdinalIgnoreCase) >= 0;
                Say("UU远程/GameViewer 服务 GameViewerService：" + (running ? "Running" : "Stopped/未运行"));
            }
            catch { }
            List<string> ids = QueryGameViewerDisplayIds();
            Say("GameViewer 虚拟显示设备：" + ids.Count + (ids.Count > 0 ? "（" + string.Join(", ", ids.ToArray()) + "）" : ""));
        }

        public void DisableGameViewerRemote()
        {
            Say("=== 停用 UU远程/GameViewer 开始 ===");
            try
            {
                string svc = "GameViewerService";
                using (RegistryKey sk = Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Services\\" + svc, true))
                {
                    if (sk == null) Say("未找到服务：" + svc);
                    else
                    {
                        object v = sk.GetValue("Start");
                        int st = v == null ? 3 : Convert.ToInt32(v);
                        if (st == 4) Say("服务已经是禁用状态：" + svc);
                        else
                        {
                            string wasRunning = RunTool("sc.exe", "query " + ScQuoted(svc)).IndexOf("RUNNING", StringComparison.OrdinalIgnoreCase) >= 0 ? "1" : "0";
                            string keyPrefix = "SVC\t" + Esc(svc) + "\t";
                            ManifestAppendUnique(keyPrefix, keyPrefix + st.ToString() + "\t" + wasRunning);
                            sk.SetValue("Start", 4, RegistryValueKind.DWord);
                            RunTool("sc.exe", "stop " + ScQuoted(svc));
                            Say("已禁用并停止服务：" + svc);
                        }
                    }
                }
            }
            catch (Exception ex) { Say("GameViewer 服务处理失败：" + ex.Message); }
            foreach (string pn in new string[] { "GameViewer", "GameViewerServer", "GameViewerHealthd", "GameViewerService" })
            {
                try
                {
                    foreach (Process p in Process.GetProcessesByName(pn))
                    {
                        try { if (!p.HasExited) { p.Kill(); Say("已结束进程：" + pn); } } catch { }
                        finally { p.Dispose(); }
                    }
                }
                catch { }
            }
            List<string> ids = QueryGameViewerDisplayIds();
            if (ids.Count == 0) Say("未检测到 GameViewer 虚拟显示设备。");
            foreach (string id in ids)
            {
                try
                {
                    string safe = id.Replace("'", "''");
                    string keyPrefix = "PNP\t" + Esc(id) + "\t";
                    ManifestAppendUnique(keyPrefix, keyPrefix);
                    RunTool("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"Disable-PnpDevice -InstanceId '" + safe + "' -Confirm:$false -ErrorAction SilentlyContinue\"");
                    Say("已尝试禁用虚拟显示设备：" + id);
                }
                catch (Exception ex) { Say("虚拟显示设备禁用失败：" + id + "：" + ex.Message); }
            }
            Say("=== 停用完成（恢复设置/恢复启动项会重新启用服务与设备）===");
        }

        public void RestoreStartup()
        {
            try
            {
                if (!File.Exists(startupManifest)) return;
                Say("=== 启动项恢复开始 ===");
                string[] lines = File.ReadAllLines(startupManifest, Encoding.UTF8);
                for (int li = lines.Length - 1; li >= 0; li--)
                {
                    string line = lines[li];
                    if (string.IsNullOrEmpty(line)) continue;
                    string[] p = line.Split('\t');
                    try
                    {
                        if (p[0] == "REG" && p.Length >= 6)
                        {
                            string tag = p[1];
                            string path = Unesc(p[2]);
                            string name = Unesc(p[3]);
                            RegistryValueKind kind = (RegistryValueKind)int.Parse(p[4]);
                            string data = Unesc(p[5]);
                            RegistryKey root = tag == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                            using (RegistryKey k = root.CreateSubKey(path))
                            {
                                if (k != null)
                                {
                                    k.SetValue(name, data, kind);
                                    Say("已恢复启动项：" + tag + " Run\\" + name);
                                }
                            }
                        }
                        else if (p[0] == "FILE" && p.Length >= 3)
                        {
                            string orig = Unesc(p[1]);
                            string backup = Unesc(p[2]);
                            if (File.Exists(backup))
                            {
                                string dir = Path.GetDirectoryName(orig);
                                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                                if (!File.Exists(orig)) File.Move(backup, orig);
                                Say("已恢复启动文件夹项：" + Path.GetFileName(orig));
                            }
                        }
                        else if (p[0] == "SVC" && p.Length >= 4)
                        {
                            string svc = Unesc(p[1]);
                            int st = int.Parse(p[2]);
                            using (RegistryKey sk = Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Services\\" + svc, true))
                            {
                                if (sk != null) sk.SetValue("Start", st, RegistryValueKind.DWord);
                            }
                            if (p[3] == "1") RunTool("sc.exe", "start " + ScQuoted(svc));
                            Say("已恢复服务启动类型：" + svc);
                        }
                        else if (p[0] == "TASK" && p.Length >= 2)
                        {
                            string tn = Unesc(p[1]);
                            RunTool("schtasks.exe", "/Change /TN \"" + tn + "\" /ENABLE");
                            Say("已恢复计划任务：" + tn);
                        }
                        else if (p[0] == "PNP" && p.Length >= 2)
                        {
                            string id = Unesc(p[1]);
                            string safe = id.Replace("'", "''");
                            RunTool("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"Enable-PnpDevice -InstanceId '" + safe + "' -Confirm:$false -ErrorAction SilentlyContinue\"");
                            Say("已重新启用虚拟显示设备：" + id);
                        }
                    }
                    catch (Exception ex) { Say("启动项恢复条目失败：" + ex.Message); }
                }
                try { File.Delete(startupManifest); } catch { }
                try
                {
                    if (Directory.Exists(startupFilesDir) && Directory.GetFiles(startupFilesDir).Length == 0)
                        Directory.Delete(startupFilesDir, false);
                }
                catch { }
                Say("=== 启动项恢复完成 ===");
            }
            catch (Exception ex) { Say("启动项恢复失败：" + ex.Message); }
        }

        static RegistryKey RegRoot(string hive)
        {
            return hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
        }

        int GetRegDword(string hive, string path, string name, int def)
        {
            try
            {
                using (RegistryKey k = RegRoot(hive).OpenSubKey(path, false))
                {
                    if (k == null) return def;
                    object v = k.GetValue(name);
                    if (v == null) return def;
                    return Convert.ToInt32(v);
                }
            }
            catch { return def; }
        }

        bool TuneSetRegDword(string hive, string path, string name, int value)
        {
            try
            {
                using (RegistryKey k = RegRoot(hive).CreateSubKey(path))
                {
                    if (k == null) return false;
                    bool exists = false;
                    int oldKind = -1;
                    string oldData = "";
                    object old = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (old != null)
                    {
                        exists = true;
                        oldKind = (int)k.GetValueKind(name);
                        oldData = Convert.ToString(old);
                    }
                    string keyPrefix = "REG\t" + hive + "\t" + Esc(path) + "\t" + Esc(name) + "\t";
                    k.SetValue(name, value, RegistryValueKind.DWord);
                    ManifestAppendUniqueTo(winTuneManifest, keyPrefix, keyPrefix + (exists ? oldKind.ToString() : "-1") + "\t" + Esc(oldData));
                    return true;
                }
            }
            catch (Exception ex)
            {
                Say("Windows 优化设置失败：" + hive + "\\" + path + "\\" + name + "：" + ex.Message);
                return false;
            }
        }

        bool TuneDisableService(string svc, string label)
        {
            try
            {
                using (RegistryKey sk = Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Services\\" + svc, true))
                {
                    if (sk == null) { Say(label + "：服务不存在，跳过。"); return false; }
                    object v = sk.GetValue("Start");
                    int st = v == null ? 3 : Convert.ToInt32(v);
                    if (st == 4)
                    {
                        Say(label + "：服务已经是禁用状态。");
                        return true;
                    }
                    string wasRunning = RunTool("sc.exe", "query " + ScQuoted(svc)).IndexOf("RUNNING", StringComparison.OrdinalIgnoreCase) >= 0 ? "1" : "0";
                    string keyPrefix = "SVC\t" + Esc(svc) + "\t";
                    ManifestAppendUniqueTo(winTuneManifest, keyPrefix, keyPrefix + st.ToString() + "\t" + wasRunning);
                    sk.SetValue("Start", 4, RegistryValueKind.DWord);
                    RunTool("sc.exe", "stop " + ScQuoted(svc));
                    Say(label + "。");
                    return true;
                }
            }
            catch (Exception ex) { Say(label + "失败：" + ex.Message); return false; }
        }

        bool TuneAddDefenderExclusion(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return false;
                string normalized = path.TrimEnd('\\');
                string psCheck = RunTool("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"(Get-MpPreference).ExclusionPath\"");
                bool exists = false;
                foreach (string line in psCheck.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.Trim().TrimEnd('\\').Equals(normalized, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
                }
                if (exists) { Say("Defender 排除已存在：" + normalized); return true; }
                string safe = normalized.Replace("'", "''");
                string outAdd = RunTool("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"Add-MpPreference -ExclusionPath '" + safe + "'\"");
                if (outAdd.IndexOf("Add-MpPreference", StringComparison.OrdinalIgnoreCase) >= 0 && outAdd.IndexOf("not recognized", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Say("Defender 排除失败（Add-MpPreference 不可用）：" + normalized);
                    return false;
                }
                string keyPrefix = "DEF\t" + Esc(normalized) + "\t";
                ManifestAppendUniqueTo(winTuneManifest, keyPrefix, keyPrefix);
                Say("Defender 排除已添加：" + normalized);
                return true;
            }
            catch (Exception ex) { Say("Defender 排除处理失败：" + path + "：" + ex.Message); return false; }
        }

        bool IsGameDir(string d)
        {
            try
            {
                if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) return false;
                return File.Exists(Path.Combine(d, "YuanShen.exe")) || File.Exists(Path.Combine(d, "GenshinImpact.exe"));
            }
            catch { return false; }
        }

        string NormalizeGameDir(string p)
        {
            try
            {
                if (string.IsNullOrEmpty(p)) return null;
                string t = p.Trim().Trim('"');
                if (File.Exists(t)) t = Path.GetDirectoryName(t);
                if (string.IsNullOrEmpty(t) || !Directory.Exists(t)) return null;
                if (IsGameDir(t)) return t;
                string[] subs = new string[] {
                    Path.Combine(t, "games\\Genshin Impact Game"),
                    Path.Combine(t, "Genshin Impact Game"),
                    Path.Combine(t, "Genshin Impact\\Genshin Impact Game")
                };
                foreach (string sub in subs) if (IsGameDir(sub)) return sub;
            }
            catch { }
            return null;
        }

        string FindGameDir()
        {
            try
            {
                string gp = Path.Combine(baseDir, "game_path.txt");
                if (File.Exists(gp))
                {
                    string p = File.ReadAllText(gp).Trim().Trim('"');
                    string found = NormalizeGameDir(p);
                    if (found != null) return found;
                }
            }
            catch { }
            foreach (string pn in new string[] { "YuanShen", "GenshinImpact" })
            {
                try
                {
                    Process[] ps = Process.GetProcessesByName(pn);
                    foreach (Process p in ps)
                    {
                        try
                        {
                            if (p.MainModule != null && !string.IsNullOrEmpty(p.MainModule.FileName))
                            {
                                string d = NormalizeGameDir(p.MainModule.FileName);
                                if (d != null) { p.Dispose(); return d; }
                            }
                        }
                        catch { }
                        finally { p.Dispose(); }
                    }
                }
                catch { }
            }
            string[] runPaths = new string[] {
                "Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall",
                "Software\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall"
            };
            foreach (RegistryKey root in new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (string rp in runPaths)
                {
                    try
                    {
                        using (RegistryKey uk = root.OpenSubKey(rp, false))
                        {
                            if (uk == null) continue;
                            foreach (string sub in uk.GetSubKeyNames())
                            {
                                try
                                {
                                    using (RegistryKey sk = uk.OpenSubKey(sub, false))
                                    {
                                        if (sk == null) continue;
                                        string dn = Convert.ToString(sk.GetValue("DisplayName"));
                                        if (string.IsNullOrEmpty(dn)) continue;
                                        if (dn.IndexOf("原神", StringComparison.OrdinalIgnoreCase) < 0 && dn.IndexOf("Genshin Impact", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                        string found = NormalizeGameDir(Convert.ToString(sk.GetValue("InstallLocation")));
                                        if (found != null) return found;
                                        string icon = Convert.ToString(sk.GetValue("DisplayIcon"));
                                        if (!string.IsNullOrEmpty(icon))
                                        {
                                            found = NormalizeGameDir(icon.Split(',')[0]);
                                            if (found != null) return found;
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }
            string[] known = new string[] {
                "D:\\miHoYo Launcher\\games\\Genshin Impact Game",
                "C:\\Program Files\\Genshin Impact\\Genshin Impact Game",
                "C:\\Program Files\\Genshin Impact Game",
                "D:\\Program Files\\Genshin Impact\\Genshin Impact Game"
            };
            foreach (string k in known) if (IsGameDir(k)) return k;
            return null;
        }

        List<string> LoadExtraExcludePaths()
        {
            List<string> res = new List<string>();
            try
            {
                string p = Path.Combine(baseDir, "extra_exclude_paths.txt");
                if (!File.Exists(p)) return res;
                foreach (string raw in File.ReadAllLines(p, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    if (line.Length >= 2 && line[0] == '"' && line[line.Length - 1] == '"') line = line.Substring(1, line.Length - 2);
                    line = Environment.ExpandEnvironmentVariables(line.Trim());
                    if (line.Length == 0 || line == "/" || line == "\\") continue;
                    if (!res.Contains(line)) res.Add(line);
                }
            }
            catch { }
            return res;
        }

        public void ApplyWindowsTune()
        {
            Say("=== Windows 系统优化开始 ===");
            try { Directory.CreateDirectory(winTuneDir); Directory.CreateDirectory(winTuneFilesDir); } catch { }
            TuneSetRegDword("HKCU", "Software\\Microsoft\\GameBar", "AutoGameModeEnabled", 1);
            TuneSetRegDword("HKCU", "Software\\Microsoft\\GameBar", "AllowAutoGameMode", 1);
            TuneSetRegDword("HKCU", "System\\GameConfigStore", "GameDVR_Enabled", 0);
            TuneSetRegDword("HKCU", "Software\\Microsoft\\Windows\\CurrentVersion\\GameDVR", "AppCaptureEnabled", 0);
            TuneSetRegDword("HKCU", "Software\\Microsoft\\Windows\\CurrentVersion\\GameDVR", "HistoricalCaptureEnabled", 0);
            TuneSetRegDword("HKCU", "Software\\Microsoft\\Windows\\CurrentVersion\\GameDVR", "AudioCaptureEnabled", 0);
            Say("游戏模式：已开启；Game Bar 录制/后台捕获：已关闭。");

            TuneSetRegDword("HKCU", "Software\\Microsoft\\Windows\\CurrentVersion\\BackgroundAccessApplications", "GlobalUserDisabled", 1);
            TuneSetRegDword("HKLM", "Software\\Policies\\Microsoft\\Windows\\AppPrivacy", "LetAppsRunInBackground", 2);
            Say("UWP 后台应用：已全局关闭（可恢复）。");

            bool widgetPolicyOk = TuneSetRegDword("HKLM", "Software\\Policies\\Microsoft\\Dsh", "AllowNewsAndInterests", 0);
            bool widgetBtnOk = TuneSetRegDword("HKCU", "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced", "TaskbarDa", 0);
            if (widgetPolicyOk && widgetBtnOk)
                Say("小组件/资讯：策略已关闭（重启资源管理器或注销后完全生效）。");
            else if (widgetPolicyOk || widgetBtnOk)
                Say("小组件/资讯：部分设置被系统保护（UCPD），请在 设置 → 个性化 → 任务栏 中手动关闭小组件。");
            else
                Say("小组件/资讯：注册表项受 Windows UCPD 保护无法自动修改，请在 设置 → 个性化 → 任务栏 中手动关闭小组件，并在 设置 → 系统 → 通知 中关闭资讯/推荐。");

            int ahStart = GetRegDword("HKLM", "SOFTWARE\\Microsoft\\WindowsUpdate\\UX\\Settings", "ActiveHoursStart", 14);
            int ahEnd = GetRegDword("HKLM", "SOFTWARE\\Microsoft\\WindowsUpdate\\UX\\Settings", "ActiveHoursEnd", 8);
            if (ahStart < 0 || ahStart > 23 || ahEnd < 0 || ahEnd > 23 || ahStart == ahEnd) { ahStart = 14; ahEnd = 8; }
            TuneSetRegDword("HKLM", "SOFTWARE\\Microsoft\\WindowsUpdate\\UX\\Settings", "ActiveHoursStart", ahStart);
            TuneSetRegDword("HKLM", "SOFTWARE\\Microsoft\\WindowsUpdate\\UX\\Settings", "ActiveHoursEnd", ahEnd);
            TuneSetRegDword("HKLM", "SOFTWARE\\Microsoft\\WindowsUpdate\\UX\\Settings", "SmartActiveHoursState", 0);
            TuneSetRegDword("HKCU", "Software\\Microsoft\\WindowsUpdate\\UX\\Settings", "IsContinuousInnovationOptedIn", 0);
            TuneSetRegDword("HKLM", "SOFTWARE\\Microsoft\\WindowsUpdate\\UX\\Settings", "IsContinuousInnovationOptedIn", 0);
            Say("Windows 更新：活动时间 " + ahStart.ToString("00") + ":00–" + ahEnd.ToString("00") + ":00，已关闭智能活动时间与抢先更新；建议游戏前仍可在设置中暂停更新。");

            TuneDisableService("WSearch", "Windows 搜索索引服务 WSearch 已禁用并停止（可在 设置/服务 或 Cleaner 恢复）");

            string gameDir = FindGameDir();
            string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GenshinPace");
            if (!string.IsNullOrEmpty(gameDir)) TuneAddDefenderExclusion(gameDir);
            else Say("未能定位原神目录，跳过游戏目录 Defender 排除。");
            TuneAddDefenderExclusion(logDir);
            foreach (string extra in LoadExtraExcludePaths())
            {
                if (!Directory.Exists(extra) && !File.Exists(extra))
                {
                    Say("额外 Defender 排除路径不存在，跳过：" + extra);
                    continue;
                }
                TuneAddDefenderExclusion(extra);
            }
            Say("=== Windows 系统优化完成 ===");
        }

        public void RestoreWindowsTune()
        {
            try
            {
                if (!File.Exists(winTuneManifest)) return;
                Say("=== Windows 系统优化恢复开始 ===");
                string[] lines = File.ReadAllLines(winTuneManifest, Encoding.UTF8);
                for (int li = lines.Length - 1; li >= 0; li--)
                {
                    string line = lines[li];
                    if (string.IsNullOrEmpty(line)) continue;
                    string[] p = line.Split('\t');
                    try
                    {
                        if (p[0] == "REG" && p.Length >= 6)
                        {
                            string hive = p[1];
                            string path = Unesc(p[2]);
                            string name = Unesc(p[3]);
                            int kind = int.Parse(p[4]);
                            string data = Unesc(p[5]);
                            using (RegistryKey k = RegRoot(hive).OpenSubKey(path, true))
                            {
                                if (k == null) continue;
                                if (kind == -1) k.DeleteValue(name, false);
                                else if (kind == (int)RegistryValueKind.DWord) k.SetValue(name, int.Parse(data), RegistryValueKind.DWord);
                                else k.SetValue(name, data, (RegistryValueKind)kind);
                                Say("已恢复 Windows 设置：" + hive + "\\" + path + "\\" + name);
                            }
                        }
                        else if (p[0] == "SVC" && p.Length >= 4)
                        {
                            string svc = Unesc(p[1]);
                            int st = int.Parse(p[2]);
                            using (RegistryKey sk = Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Services\\" + svc, true))
                            {
                                if (sk != null) sk.SetValue("Start", st, RegistryValueKind.DWord);
                            }
                            if (p[3] == "1") RunTool("sc.exe", "start " + ScQuoted(svc));
                            Say("已恢复服务启动类型：" + svc);
                        }
                        else if (p[0] == "DEF" && p.Length >= 2)
                        {
                            string path = Unesc(p[1]);
                            string safe = path.Replace("'", "''");
                            RunTool("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"Remove-MpPreference -ExclusionPath '" + safe + "'\"");
                            Say("已移除 Defender 排除项：" + path);
                        }
                    }
                    catch (Exception ex) { Say("恢复 Windows 优化条目失败：" + ex.Message); }
                }
                try { File.Delete(winTuneManifest); } catch { }
                Say("=== Windows 系统优化恢复完成 ===");
            }
            catch (Exception ex) { Say("Windows 优化恢复失败：" + ex.Message); }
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
            bool smtFb = false;
            ulong em = TopoLowerMask(out smtFb);
            if (em != 0)
            {
                if (smtFb) Say("CPU 拓扑：同构 SMT（无独立 E 核），后台降权后绑定到 SMT 兄弟线程掩码 0x" + em.ToString("X") + " + EcoQoS。");
                else Say("CPU 拓扑：E 核掩码 0x" + em.ToString("X") + "，后台降权后会绑定到 E 核 + EcoQoS。");
            }
            else Say("CPU 拓扑：未检测到独立 E 核或 SMT 兄弟线程，仅做 Idle + EcoQoS。");
            Say("=== 后台扫描结束 ===");
            ScanStartup();
            Say("=== Windows 系统优化预览 ===");
            Say("将应用：游戏模式开 / 关 Game Bar 录制捕获 / 关 UWP 后台 / 关小组件资讯 / 更新活动时间与关闭抢先更新 / Defender 排除游戏与 GenshinPace 目录 / 禁用 WSearch 搜索索引服务。");
            Say("Defender 排除项需管理员权限查看；应用时会自动跳过已存在的路径。");
            ScanGameViewerRemote();
        }

        public void CleanupAll(bool killBackground, bool closeLasso, bool lowerSoft, bool applyPower, bool cleanStartup, bool winTune)
        {
            Say("=== 清理/应用开始 ===");
            if (killBackground) KillBackground();
            if (cleanStartup) CleanStartup();
            if (winTune) ApplyWindowsTune();
            if (lowerSoft) LowerSoftTools();
            if (closeLasso) CloseProcessLassoUI();
            if (applyPower) ApplyPowerPlan();
            Say("=== 清理/应用完成 ===");
        }

        public void RestoreAll(bool restoreLasso, bool restorePower)
        {
            Say("=== 恢复开始 ===");
            RestoreSoftTools();
            RestoreStartup();
            RestoreWindowsTune();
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
