using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ShutdownTimerApp
{
    // 版本信息（开源发布用）
    internal static class VersionInfo
    {
        public const string Version = "1.3.1";
        public const string Name = "定时关机助手";
        public const string Description = "轻量级定时关机/重启/注销/睡眠工具（C# WinForms）";
        public const string RepoUrl = "https://github.com/";
    }

    // ==================== 数据目录 ====================

    // 计划/日志默认存 %LOCALAPPDATA%\ShutdownTimer。
    // 看门狗进程以 SYSTEM 身份运行——SYSTEM 的 LOCALAPPDATA 指向 systemprofile，
    // 找不到用户数据，所以注册看门狗时把用户数据目录写进任务命令行，
    // SYSTEM 侧启动后通过 SetBaseDir 覆盖到这里。
    internal static class Paths
    {
        private static string _overrideDir;

        public static string BaseDir
        {
            get
            {
                if (_overrideDir != null) return _overrideDir;
                return System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShutdownTimer");
            }
        }

        public static void SetBaseDir(string dir)
        {
            _overrideDir = dir;
        }

        public static string StateFile { get { return System.IO.Path.Combine(BaseDir, "state.txt"); } }
        public static string LogFile { get { return System.IO.Path.Combine(BaseDir, "log.txt"); } }
        public static string LastFiredFile { get { return System.IO.Path.Combine(BaseDir, "lastfired.txt"); } }
        public static string HeartbeatFile { get { return System.IO.Path.Combine(BaseDir, "heartbeat.txt"); } }
        public static string WatchdogExeFile { get { return System.IO.Path.Combine(BaseDir, "watchdog-exe.txt"); } }
        public static string PrefsFile { get { return System.IO.Path.Combine(BaseDir, "prefs.txt"); } }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "-selftest")
            {
                return Selftest.Run();
            }
            if (args.Length > 0 && (args[0] == "-version" || args[0] == "--version"))
            {
                MessageBox.Show(VersionInfo.Name + " v" + VersionInfo.Version + "\n" + VersionInfo.Description,
                    "版本信息", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            // SYSTEM 看门狗：由计划任务每分钟调用（无窗口）。args[1] = 用户数据目录
            if (args.Length > 0 && args[0] == "-watchdog")
            {
                if (args.Length > 1 && !string.IsNullOrEmpty(args[1])) Paths.SetBaseDir(args[1]);
                return Watchdog.Run();
            }
            // 提权重启入口：注册 SYSTEM 看门狗（用户点一次 UAC）
            if (args.Length > 0 && args[0] == "-register-watchdog")
            {
                return Watchdog.RegisterSelf();
            }
            // 环境诊断：写 %TEMP%\shutdown-timer-diag.txt 后退出（供排查锁屏问题）
            if (args.Length > 0 && args[0] == "-diag")
            {
                return Diag.Run();
            }

            bool createdNew;
            using (var mutex = new Mutex(true, "ShutdownTimerApp_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("定时关机助手已经在运行了。", "提示",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
            return 0;
        }
    }

    internal static class Selftest
    {
        public static int Run()
        {
            string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shutdown-timer-selftest.txt");
            string log = "SELFTEST " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "\r\n";
            int result = 0;
            try
            {
                string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
                string shutdownExe = System.IO.Path.Combine(sys32, "shutdown.exe");
                bool exists = File.Exists(shutdownExe);
                log += "shutdown.exe exists: " + exists + "\r\n";
                if (!exists) result = 1;

                string outText;
                int code = ShutdownUtil.Run("/?", out outText);
                log += "shutdown /? exit code: " + code + " (0=normal; nonzero may mean restricted environment)\r\n";

                log += "state file: " + State.StateFile + "\r\n";
                Log.Write("selftest", "日志写入测试");
                log += "log file writable: " + (File.Exists(Log.LogFile) ? "yes" : "no") + "\r\n";

                // 计划任务 COM 往返测试（无害：cmd /c exit 0，十分钟后触发，随即删除）
                log += "--- task scheduler COM (harmless round trip) ---\r\n";
                try
                {
                    string testName = "\\ShutdownTimerApp_Selftest";
                    DateTime in10 = DateTime.Now.AddMinutes(10);
                    string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" +
                        "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                        "<Triggers><TimeTrigger><StartBoundary>" +
                        in10.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) +
                        "</StartBoundary><Enabled>true</Enabled></TimeTrigger></Triggers>" +
                        "<Principals><Principal id=\"Author\"><LogonType>InteractiveToken</LogonType>" +
                        "<RunLevel>LeastPrivilege</RunLevel></Principal></Principals>" +
                        "<Settings><Enabled>true</Enabled><Hidden>true</Hidden>" +
                        "<ExecutionTimeLimit>PT1M</ExecutionTimeLimit></Settings>" +
                        "<Actions Context=\"Author\"><Exec>" +
                        "<Command>" + System.IO.Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe") +
                        "</Command><Arguments>/c exit 0</Arguments></Exec></Actions></Task>";
                    dynamic sched = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                    sched.Connect();
                    dynamic folder = sched.GetFolder("\\");
                    folder.RegisterTask(testName, xml, 6, null, null, 3, null);
                    log += "register task: OK\r\n";
                    try { dynamic t = folder.GetTask(testName); log += "read back task: OK\r\n"; }
                    catch (Exception exr) { log += "read back task FAIL: " + exr.Message + "\r\n"; }
                    try { folder.DeleteTask(testName, 0); log += "delete task: OK\r\n"; }
                    catch (Exception exd) { log += "delete task FAIL: " + exd.Message + "\r\n"; }
                }
                catch (Exception ex)
                {
                    log += "task scheduler unavailable/denied: " + ex.Message + "\r\n";
                }

                // SYSTEM 看门狗注册状态（schtasks 查询，退出码 0=存在）
                log += "watchdog heartbeat fresh: " + (Watchdog.HeartbeatFresh() ? "yes" : "no") + "\r\n";
                log += "watchdog path match: " + (Watchdog.PathMatches() ? "yes" : "no") + "\r\n";

                log += (result == 0 ? "SELFTEST OK" : "SELFTEST FAIL");
            }
            catch (Exception ex)
            {
                result = 2;
                log += "EXCEPTION: " + ex.Message + "\r\n";
                log += "SELFTEST FAIL";
            }
            try { File.WriteAllText(logPath, log); } catch { }
            return result;
        }
    }

    // 环境诊断：写 %TEMP%\shutdown-timer-diag.txt，供排查"锁屏不执行"问题时把内容发回
    internal static class Diag
    {
        public static int Run()
        {
            string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shutdown-timer-diag.txt");
            var sb = new StringBuilder();
            sb.AppendLine("ShutdownTimer diag " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

            // 系统版本
            sb.AppendLine("OS: " + Environment.OSVersion + " | 64bit=" + Environment.Is64BitOperatingSystem);
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                        sb.AppendLine("ProductName: " + (k.GetValue("ProductName") ?? "?")
                            + " | DisplayVersion: " + (k.GetValue("DisplayVersion") ?? "?")
                            + " | Build: " + (k.GetValue("CurrentBuildNumber") ?? "?"));
                }
            }
            catch (Exception ex) { sb.AppendLine("registry read failed: " + ex.Message); }

            // 是否管理员（当前令牌）
            bool isAdmin = false;
            try { isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch (Exception ex) { sb.AppendLine("admin check failed: " + ex.Message); }
            sb.AppendLine("isAdmin(elevated token): " + isAdmin);

            // 计划任务状态（原始输出，勿在意乱码）
            foreach (string tn in new[] { Watchdog.TaskName, Watchdog.TaskNameRepeat, Watchdog.TaskNameOnce })
            {
                string output;
                int code = ShutdownUtil.RunExe("schtasks.exe", "/query /tn " + tn + " /v /fo LIST", out output);
                sb.AppendLine("--- schtasks /query " + tn + " exit=" + code + " ---");
                sb.AppendLine(string.IsNullOrEmpty(output) ? "(empty)" : Truncate(output));
            }

            // 任务计划服务
            {
                string output;
                int code = ShutdownUtil.RunExe("sc.exe", "query schedule", out output);
                sb.AppendLine("--- sc query schedule exit=" + code + " ---");
                sb.AppendLine(string.IsNullOrEmpty(output) ? "(empty)" : Truncate(output));
            }

            // 数据目录相关
            sb.AppendLine("exe: " + Application.ExecutablePath);
            sb.AppendLine("data dir: " + Paths.BaseDir);
            sb.AppendLine("state exists: " + File.Exists(Paths.StateFile)
                + " | watchdog marker exists: " + File.Exists(Paths.WatchdogExeFile));
            try { if (File.Exists(Paths.WatchdogExeFile)) sb.AppendLine("marker: " + File.ReadAllText(Paths.WatchdogExeFile).Trim()); }
            catch (Exception ex) { sb.AppendLine("marker read failed: " + ex.Message); }

            try { File.WriteAllText(logPath, sb.ToString(), new UTF8Encoding(true)); }
            catch (Exception ex)
            {
                Log.Write("diag", "写入诊断文件失败 " + logPath + "：" + ex.Message);
                return 2;
            }
            return 0;
        }

        private static string Truncate(string s)
        {
            if (s.Length <= 1200) return s;
            return s.Substring(0, 1200) + "\r\n...(截断)";
        }
    }

    internal static class State
    {
        // 目录/文件路径统一由 Paths 提供（看门狗以 SYSTEM 运行时可通过命令行覆盖）
        public static string Dir { get { return Paths.BaseDir; } }
        public static string StateFile { get { return Paths.StateFile; } }
        private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

        // state 文件 v4 格式：
        //   第一行 目标时间 yyyy-MM-dd HH:mm:ss（一次性=具体时刻；重复=首次执行时刻）
        //   第二行 操作类型（shutdown/restart/logoff/sleep）
        //   第三行 重复（none/daily/weekly）
        //   第四行 星期几（MON/TUE/.../SUN，仅 weekly 有意义，其余为 "-"）
        // 旧版单行/两行/三行格式仍可读取（默认 shutdown + none）
        public static DateTime? ReadTarget()
        {
            try
            {
                if (!File.Exists(StateFile)) return null;
                string[] lines = File.ReadAllLines(StateFile);
                if (lines.Length == 0) return null;
                string text = lines[0].Trim();
                if (string.IsNullOrEmpty(text)) return null;
                DateTime t;
                if (DateTime.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out t))
                {
                    return t;
                }
                return null;
            }
            catch { return null; }
        }

        public static string ReadAction()
        {
            try
            {
                if (!File.Exists(StateFile)) return "shutdown";
                string[] lines = File.ReadAllLines(StateFile);
                if (lines.Length < 2) return "shutdown";
                string action = lines[1].Trim();
                if (action == "restart" || action == "logoff" || action == "sleep")
                    return action;
                return "shutdown";
            }
            catch { return "shutdown"; }
        }

        public static string ReadRepeat()
        {
            try
            {
                if (!File.Exists(StateFile)) return "none";
                string[] lines = File.ReadAllLines(StateFile);
                if (lines.Length < 3) return "none";
                string repeat = lines[2].Trim();
                if (repeat == "daily" || repeat == "weekly")
                    return repeat;
                return "none";
            }
            catch { return "none"; }
        }

        public static string ReadDayOfWeek()
        {
            try
            {
                if (!File.Exists(StateFile)) return "MON";
                string[] lines = File.ReadAllLines(StateFile);
                if (lines.Length < 4) return "MON";
                string d = lines[3].Trim();
                string[] valid = { "MON", "TUE", "WED", "THU", "FRI", "SAT", "SUN" };
                foreach (string v in valid)
                    if (d == v) return d;
                return "MON";
            }
            catch { return "MON"; }
        }

        public static void SaveTarget(DateTime target, string action, string repeat, string dayOfWeek)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(StateFile,
                    target.ToString(TimeFormat, CultureInfo.InvariantCulture) + "\r\n"
                    + action + "\r\n" + repeat + "\r\n" + dayOfWeek);
            }
            catch { }
        }

        public static void Clear()
        {
            try { if (File.Exists(StateFile)) File.Delete(StateFile); } catch { }
        }
    }

    // 操作日志：记录安排/取消/执行等关键事件，便于排查"为什么关机了"
    internal static class Log
    {
        public static string LogFile { get { return Paths.LogFile; } }
        private static readonly object _lock = new object();

        public static void Write(string evt, string detail)
        {
            try
            {
                lock (_lock)
                {
                    Directory.CreateDirectory(Paths.BaseDir);
                    File.AppendAllText(LogFile,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                        + " | " + evt + " | " + detail + "\r\n");
                }
            }
            catch { }
        }
    }

    internal static class ShutdownUtil
    {
        // 操作类型 → shutdown 命令参数（/l 注销、/h 休眠不支持 /t 延迟，
        // 由程序到点触发；/s /r 走系统级延迟）
        public static string GetActionArg(string action)
        {
            switch (action)
            {
                case "restart": return "/r";
                case "logoff": return "/l";
                case "sleep": return "/h";
                default: return "/s";
            }
        }

        public static string GetActionName(string action)
        {
            switch (action)
            {
                case "restart": return "重启";
                case "logoff": return "注销";
                case "sleep": return "睡眠";
                default: return "关机";
            }
        }

        // 该类型是否支持系统级延迟（/t）。注销/休眠立即执行，需要程序到点触发
        public static bool SupportsDelay(string action)
        {
            return action != "logoff" && action != "sleep";
        }

        // 生成计划任务动作参数（只含参数，不含 exe 名；由计划任务到点立即执行）
        public static string GetActionCommand(string action)
        {
            switch (action)
            {
                case "restart": return "/r /t 0";
                case "logoff": return "/l";
                case "sleep": return "/h";
                default: return "/s /t 0";
            }
        }

        // ---- Windows API 关机/重启（自定义弹窗文案，避免 shutdown.exe 的"注销"误导文案）----
        // shutdown.exe /s 的系统通知英文是 "You're about to be signed out"，微软中文本地化成
        // "即将注销你的登录"，但 /s 实际执行的是关闭计算机。改用 API + 自定义文案彻底规避。

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool InitiateSystemShutdownEx(
            string lpMachineName, string lpMessage, uint dwTimeout,
            bool bForceAppsClosed, bool bRebootAfterShutdown, uint dwReason);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool AbortSystemShutdown(string lpMachineName);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool LookupPrivilegeValue(string lpSystemName, string lpName, out LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr TokenHandle, bool DisableAllPrivileges,
            ref TOKEN_PRIVILEGES NewState, uint BufferLength, IntPtr PreviousState, IntPtr ReturnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint TOKEN_ADJUST_PRIVILEGES = 0x20;
        private const uint TOKEN_QUERY = 0x08;
        private const uint SE_PRIVILEGE_ENABLED = 0x02;

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint LowPart; public uint HighPart; }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES { public LUID Luid; public uint Attributes; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public LUID_AND_ATTRIBUTES Privileges; }

        // InitiateSystemShutdownEx 需要 SeShutdownPrivilege，显式启用（shutdown.exe 内部同样会启用）
        private static void EnableShutdownPrivilege()
        {
            IntPtr hToken;
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle,
                TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out hToken)) return;
            try
            {
                LUID luid;
                if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out luid)) return;
                TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                tp.PrivilegeCount = 1;
                tp.Privileges.Luid = luid;
                tp.Privileges.Attributes = SE_PRIVILEGE_ENABLED;
                AdjustTokenPrivileges(hToken, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally { CloseHandle(hToken); }
        }

        // 发起系统级延迟关机/重启（dwTimeout 单位：秒）。返回 0=成功，否则 Win32 错误码
        public static int InitiateShutdown(string action, int timeoutSeconds, out string errorText)
        {
            errorText = "";
            EnableShutdownPrivilege();
            bool reboot = action == "restart";
            string message = "即将" + (reboot ? "重启" : "关机") + "。\n请保存好你的工作。";
            if (InitiateSystemShutdownEx(null, message, (uint)timeoutSeconds, false, reboot, 0))
                return 0;
            int err = Marshal.GetLastWin32Error();
            errorText = "Win32 错误 " + err;
            return err;
        }

        // 取消挂起的系统关机/重启计划。返回 0=成功取消，否则 Win32 错误码
        public static int AbortShutdown(out string errorText)
        {
            errorText = "";
            if (AbortSystemShutdown(null)) return 0;
            int err = Marshal.GetLastWin32Error();
            errorText = "Win32 错误 " + err;
            return err;
        }

        public static int Run(string args, out string output)
        {
            return RunExe("shutdown.exe", args, out output);
        }

        // 通用进程调用：执行指定 exe + 参数，返回退出码
        public static int RunExe(string exePath, string args, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo(exePath, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    output = (o + e).Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
        }
    }

    // ==================== Windows 计划任务（COM + XML 注册） ====================

    // 全部计划都注册为 Windows 计划任务，由系统到点执行，不依赖本程序是否运行。
    // 与 schtasks 命令行相比，直接通过 Task Scheduler COM + XML 注册可以做到：
    //   1) StartBoundary 用【绝对时刻】（精确到秒、无日期/区域格式问题）；
    //   2) 开启 WakeToRun：电脑在设定时刻若处于睡眠，会被唤醒执行（schtasks 命令行做不到）；
    //   3) InteractiveToken 登录类型：锁屏 = 用户仍处于登录状态，任务照常触发，
    //      且无需存储密码、无需管理员权限（普通用户即可注册自己的任务）。
    // 注：任务按“仅当前登录用户运行”注册。若用户完全注销（到登录界面）则不会触发；
    //     锁屏（Win+L）不受影响。若需要“注销后也执行”，需管理员权限注册为 SYSTEM 任务。
    internal static class TaskScheduler
    {
        public const string TaskName = "ShutdownTimer";          // 重复计划（每天/每周）
        public const string TaskNameOnce = "ShutdownTimerOnce";  // 一次性计划（关机/重启）

        private const int TASK_CREATE_OR_UPDATE = 6;
        private const int TASK_LOGON_INTERACTIVE_TOKEN = 3;

        private static dynamic ConnectRootFolder()
        {
            dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            scheduler.Connect();
            return scheduler.GetFolder("\\");
        }

        // 共享设置：允许电池下运行、到点唤醒睡眠中的电脑、错过不补跑（避免用户回来后突然关机）
        private static string SettingsXml()
        {
            return
                "<Settings>" +
                "<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
                "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<AllowHardTerminate>true</AllowHardTerminate>" +
                "<StartWhenAvailable>false</StartWhenAvailable>" +
                "<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>" +
                "<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>" +
                "<AllowStartOnDemand>true</AllowStartOnDemand>" +
                "<Enabled>true</Enabled>" +
                "<Hidden>false</Hidden>" +
                "<ExecutionTimeLimit>PT1M</ExecutionTimeLimit>" +
                "<Priority>7</Priority>" +
                "<WakeToRun>true</WakeToRun>" +
                "</Settings>";
        }

        // 组装任务 XML：触发条件 + 动作（到点立即执行 shutdown /s /t 0 等）
        private static string TaskXml(string triggerXml, string action)
        {
            string shutdown = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
            return
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<RegistrationInfo><Description>ShutdownTimerApp</Description></RegistrationInfo>" +
                "<Triggers>" + triggerXml + "</Triggers>" +
                "<Principals><Principal id=\"Author\">" +
                "<LogonType>InteractiveToken</LogonType>" +
                "<RunLevel>LeastPrivilege</RunLevel>" +
                "</Principal></Principals>" +
                SettingsXml() +
                "<Actions Context=\"Author\"><Exec>" +
                "<Command>" + shutdown + "</Command>" +
                "<Arguments>" + ShutdownUtil.GetActionCommand(action) + "</Arguments>" +
                "</Exec></Actions>" +
                "</Task>";
        }

        // 注册任务（仅当前登录用户可运行，锁屏照常触发；创建/更新同名任务）
        private static int Register(string taskPath, string xml, out string output)
        {
            output = "";
            try
            {
                dynamic folder = ConnectRootFolder();
                folder.RegisterTask(taskPath, xml, TASK_CREATE_OR_UPDATE,
                    null, null, TASK_LOGON_INTERACTIVE_TOKEN, null);
                Log.Write("task", "已注册计划任务 " + taskPath);
                return 0;
            }
            catch (Exception ex)
            {
                output = "任务计划程序错误：" + ex.Message;
                Log.Write("task", "注册任务失败 " + taskPath + "：" + ex.Message);
                return -1;
            }
        }

        // 删除任务
        private static int Delete(string taskPath, out string output)
        {
            output = "";
            try
            {
                dynamic folder = ConnectRootFolder();
                folder.DeleteTask(taskPath, 0);
                Log.Write("task", "已删除计划任务 " + taskPath);
                return 0;
            }
            catch (Exception ex)
            {
                output = "任务计划程序错误：" + ex.Message;
                Log.Write("task", "删除任务失败 " + taskPath + "：" + ex.Message);
                return -1;
            }
        }

        // ---- 一次性：指定绝对时刻执行（精确到秒） ----
        public static int CreateOnce(DateTime target, string action, out string output)
        {
            string trigger = "<TimeTrigger><StartBoundary>" +
                target.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) +
                "</StartBoundary><Enabled>true</Enabled></TimeTrigger>";
            return Register("\\" + TaskNameOnce, TaskXml(trigger, action), out output);
        }

        // 解析 "HH:mm" → 今天/明天下一次到达该时刻的 DateTime
        private static DateTime NextTimeOfDay(string time)
        {
            string[] p = time.Split(':');
            int h = 0, m = 0;
            if (p.Length > 0) int.TryParse(p[0], out h);
            if (p.Length > 1) int.TryParse(p[1], out m);
            if (h < 0 || h > 23) h = 0;
            if (m < 0 || m > 59) m = 0;
            DateTime next = DateTime.Today.AddHours(h).AddMinutes(m);
            if (next <= DateTime.Now) next = next.AddDays(1);
            return next;
        }

        // ---- 每天 HH:mm 执行 ----
        public static int CreateDaily(string time, string action, out string output)
        {
            DateTime first = NextTimeOfDay(time);
            string trigger = "<DailyTrigger><StartBoundary>" +
                first.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) +
                "</StartBoundary><DaysInterval>1</DaysInterval>" +
                "<Enabled>true</Enabled></DailyTrigger>";
            return Register("\\" + TaskName, TaskXml(trigger, action), out output);
        }

        // ---- 每周指定星期几 HH:mm 执行 ----
        public static int CreateWeekly(string dayOfWeek, string time, string action, out string output)
        {
            DateTime first = NextTimeOfDay(time);
            int want = DayIndex(dayOfWeek);
            for (int i = 0; i < 8; i++)
            {
                if ((int)first.DayOfWeek == want) break;   // DayOfWeek: Sunday=0 ... Saturday=6
                first = first.AddDays(1);
            }
            string trigger = "<WeeklyTrigger><StartBoundary>" +
                first.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) +
                "</StartBoundary><DaysOfWeek><" + ToXmlDay(dayOfWeek) +
                "/></DaysOfWeek><WeeksInterval>1</WeeksInterval>" +
                "<Enabled>true</Enabled></WeeklyTrigger>";
            return Register("\\" + TaskName, TaskXml(trigger, action), out output);
        }

        // "MON".."SUN" → XML 元素名 Monday..Sunday
        private static string ToXmlDay(string dayOfWeek)
        {
            switch (dayOfWeek)
            {
                case "TUE": return "Tuesday";
                case "WED": return "Wednesday";
                case "THU": return "Thursday";
                case "FRI": return "Friday";
                case "SAT": return "Saturday";
                case "SUN": return "Sunday";
                default: return "Monday";
            }
        }

        // "MON".."SUN" → DayOfWeek 数值（Sunday=0 ... Saturday=6）
        public static int DayIndex(string dayOfWeek)
        {
            switch (dayOfWeek)
            {
                case "TUE": return 2;
                case "WED": return 3;
                case "THU": return 4;
                case "FRI": return 5;
                case "SAT": return 6;
                case "SUN": return 0;
                default: return 1; // MON
            }
        }

        // ---- 删除 ----
        public static int DeleteOnce(out string output)
        {
            return Delete("\\" + TaskNameOnce, out output);
        }

        public static int Delete(out string output)
        {
            return Delete("\\" + TaskName, out output);
        }

        // 重复计划任务是否存在
        public static bool Exists()
        {
            try
            {
                dynamic folder = ConnectRootFolder();
                dynamic task = folder.GetTask("\\" + TaskName);
                return task != null;
            }
            catch
            {
                return false;
            }
        }
    }

    // ==================== SYSTEM 看门狗（锁屏也能关机/重启） ====================

    // 根因：Windows 桌面被锁定（Win+L）后，从【用户会话】发起的关机会被系统拒绝——
    // shutdown.exe / ExitWindowsEx / InitiateSystemShutdownEx 在锁屏时都会失败，
    // 所以无论系统倒计时还是"以当前用户运行"的计划任务，锁定后统统失效（v1.0~v1.2 均栽于此）。
    // 解决办法：关机命令改由 SYSTEM（LocalSystem）身份执行——系统上下文与用户会话是否锁定无关。
    //
    // 方案（v1.3）：
    //   - 注册一个每分钟触发一次、以 SYSTEM 运行的计划任务 ShutdownTimerWatchdog，
    //     每次运行本程序 -watchdog 无窗口模式；
    //   - 看门狗读取计划文件 state.txt，到点即以 SYSTEM 身份执行 shutdown /s|/r /t 0；
    //   - 注册只需首次点「安排关机」时弹一次 UAC（schtasks /ru SYSTEM，需管理员），
    //     之后所有安排/取消都无需提权（取消 = 清空计划文件即可）。
    //   - 因此：锁屏、本程序退出、重启电脑、甚至用户完全注销后，都照常执行。
    // 精度：看门狗每分钟检查一次，实际执行比设定时刻晚不超过约 1 分钟；
    //       若电脑当时处于睡眠/关机而错过（超过 3 分钟宽限），不补执行，避免唤醒后突然关机。
    internal static class Watchdog
    {
        public const string TaskName = "ShutdownTimerWatchdog";
        public const string TaskNameRepeat = "ShutdownTimer";    // 旧版重复计划任务（清理用）
        public const string TaskNameOnce = "ShutdownTimerOnce";  // 旧版一次性任务（清理用）

        // 错过宽限：超过设定时刻 3 分钟仍未执行则视为错过（电脑可能在睡眠/关机）。
        // 主程序对重复注销/睡眠的触发同样沿用此窗口（见 MainForm.Timer_Tick）。
        internal static readonly TimeSpan Grace = TimeSpan.FromMinutes(3);

        // ---- 主入口：由 SYSTEM 计划任务每分钟调用一次（无窗口）----
        public static int Run()
        {
            try
            {
                // 心跳：每次运行都更新（无论有无计划）。
                // 主程序（普通权限）无法直接查询 SYSTEM 任务（UAC 下对 SYSTEM 任务
                // 查询会被拒/隐藏），用心跳新鲜度判断看门狗是否在跑。
                try
                {
                    Directory.CreateDirectory(Paths.BaseDir);
                    File.WriteAllText(Paths.HeartbeatFile,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                }
                catch { }

                DateTime? target = State.ReadTarget();
                if (!target.HasValue) return 0;

                string action = State.ReadAction();
                if (action == "logoff" || action == "sleep")
                    return 0; // 注销/睡眠需要交互会话，由主程序到点触发（见 MainForm.Timer_Tick）

                string repeat = State.ReadRepeat();
                DateTime now = DateTime.Now;

                if (repeat == "none")
                {
                    // ---- 一次性关机/重启 ----
                    if (now < target.Value) return 0;
                    if (now > target.Value + Grace)
                    {
                        // 电脑当时睡眠/关机而错过：不补执行，清空计划
                        State.Clear();
                        Log.Write("watchdog", "错过一次性" + ShutdownUtil.GetActionName(action)
                            + "（设定 " + target.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                            + "，超过宽限期未执行，已清空计划）");
                        return 0;
                    }
                    ExecuteSystemShutdown(action);
                    State.Clear();
                    Log.Write("watchdog", "已执行" + ShutdownUtil.GetActionName(action)
                        + "（一次性，SYSTEM 身份）");
                    return 0;
                }

                // ---- 重复计划（每天/每周） ----
                bool dayMatch = repeat == "daily"
                    || (int)now.DayOfWeek == TaskScheduler.DayIndex(State.ReadDayOfWeek());
                if (!dayMatch) return 0;
                DateTime todayTime = now.Date.AddHours(target.Value.Hour).AddMinutes(target.Value.Minute);
                if (now < todayTime) return 0;
                if (now > todayTime + Grace) return 0; // 错过当天窗口不补（明天照常）
                if (FiredToday()) return 0;
                ExecuteSystemShutdown(action);
                MarkFiredToday();
                Log.Write("watchdog", "已执行" + ShutdownUtil.GetActionName(action)
                    + "（" + (repeat == "daily" ? "每天" : "每周") + "，SYSTEM 身份）");
                return 0;
            }
            catch (Exception ex)
            {
                Log.Write("watchdog", "异常：" + ex.Message);
                return 1;
            }
        }

        private static void ExecuteSystemShutdown(string action)
        {
            string args = action == "restart" ? "/r /t 0" : "/s /t 0";
            string outText;
            int code = ShutdownUtil.Run(args, out outText); // SYSTEM 令牌自带 SeShutdownPrivilege
            Log.Write("watchdog", action + " 执行退出码=" + code);
        }

        // ---- 注册（需管理员，UAC 弹一次）----

        // 提权子进程入口：注册/更新看门狗任务，并把用户数据目录固化进任务命令行
        public static int RegisterSelf()
        {
            string outText;
            int code = RegisterViaCom(out outText);
            if (code != 0)
            {
                // COM 失败时退回 schtasks（尽力而为；schtasks /tr 引号解析会把
                // Execute 存成带引号路径，通常仍可执行，但不如 COM 干净）
                Log.Write("watchdog", "COM 注册失败，尝试 schtasks：code=" + code + " " + outText);
                code = RegisterViaSchtasks(out outText);
            }
            if (code != 0)
            {
                Log.Write("watchdog", "注册看门狗失败 code=" + code + " " + outText);
                return code;
            }
            try
            {
                Directory.CreateDirectory(Paths.BaseDir);
                File.WriteAllText(Paths.WatchdogExeFile, Application.ExecutablePath);
            }
            catch { }
            Log.Write("watchdog", "看门狗已注册（SYSTEM，每分钟）：" + Application.ExecutablePath);
            return 0;
        }

        // COM + XML 注册 SYSTEM 分钟任务。XML 中 Command/Arguments 是独立元素，
        // 不存在 schtasks /tr 的引号嵌套解析问题（实测 schtasks 会把 Execute 存成
        // 带引号的路径，对含空格路径不可靠）；以 LocalSystem (S-1-5-18) 运行，
        // 无需密码，要求管理员权限——本方法只在 UAC 提权子进程中调用。
        public static int RegisterViaCom(out string output)
        {
            output = "";
            try
            {
                string xml =
                    "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" +
                    "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                    "<RegistrationInfo><Description>ShutdownTimerApp SYSTEM watchdog</Description></RegistrationInfo>" +
                    "<Triggers><TimeTrigger><StartBoundary>2001-01-01T00:00:00</StartBoundary>" +
                    "<Repetition><Interval>PT1M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>" +
                    "<Enabled>true</Enabled></TimeTrigger></Triggers>" +
                    "<Principals><Principal id=\"Author\"><UserId>S-1-5-18</UserId>" +
                    "<LogonType>Password</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>" +
                    "<Settings>" +
                    "<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
                    "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                    "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                    "<StartWhenAvailable>false</StartWhenAvailable>" +
                    "<ExecutionTimeLimit>PT1M</ExecutionTimeLimit>" +
                    "<Enabled>true</Enabled><Hidden>false</Hidden>" +
                    "</Settings>" +
                    "<Actions Context=\"Author\"><Exec>" +
                    "<Command>" + Application.ExecutablePath + "</Command>" +
                    "<Arguments>-watchdog \"" + Paths.BaseDir + "\"</Arguments>" +
                    "</Exec></Actions></Task>";

                dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                scheduler.Connect();
                dynamic folder = scheduler.GetFolder("\\");
                // TASK_CREATE_OR_UPDATE=6；TASK_LOGON_SERVICE_ACCOUNT=5（SYSTEM，免密码）
                folder.RegisterTask("\\" + TaskName, xml, 6, null, null, 5, null);
                Log.Write("task", "已注册看门狗计划任务（COM/SYSTEM）");
                return 0;
            }
            catch (Exception ex)
            {
                output = "任务计划程序错误：" + ex.Message;
                Log.Write("task", "COM 注册看门狗失败：" + ex.Message);
                return -1;
            }
        }

        // schtasks 注册 SYSTEM 分钟任务（/ru SYSTEM 无需密码；要求管理员权限）
        public static int RegisterViaSchtasks(out string output)
        {
            // 任务命令行： <exe> -watchdog "<用户数据目录>"
            string cmd = "\"" + Application.ExecutablePath + "\" -watchdog \"" + Paths.BaseDir + "\"";
            string args = "/create /tn " + TaskName + " /tr \"" + cmd + "\""
                + " /sc minute /mo 1 /ru SYSTEM /f";
            return ShutdownUtil.RunExe("schtasks.exe", args, out output);
        }

        // ---- 状态查询（主程序用）----
        // 重要：普通（非提升）进程对「以 SYSTEM 运行且 RunLevel=HighestAvailable 的任务」
        // 查询会被拒绝访问 / 静默隐藏（实测：schtasks 拒绝访问、COM GetTask E_ACCESSDENIED、
        // CIM NOT FOUND），而系统内置 SYSTEM 任务（\Microsoft\Windows\...）对普通用户可见。
        // 因此主程序不能用任务查询判断看门狗状态，改用【心跳文件新鲜度】：
        // watchdog 每分钟运行都会写 heartbeat.txt，新鲜 = 任务存在且确实在跑。

        // 心跳是否新鲜（最近 5 分钟内 watchdog 运行过）
        public static bool HeartbeatFresh()
        {
            try
            {
                if (!File.Exists(Paths.HeartbeatFile)) return false;
                string s = File.ReadAllText(Paths.HeartbeatFile).Trim();
                DateTime t;
                if (!DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out t)) return false;
                return DateTime.Now - t < TimeSpan.FromMinutes(5);
            }
            catch { return false; }
        }

        // 任务真实存在性：只能在提权上下文可靠查询（RegisterSelf/诊断用）。
        // 主程序普通权限下对 SYSTEM 任务恒返回 false，勿用于就绪判断。
        public static bool IsRegistered()
        {
            try
            {
                dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                scheduler.Connect();
                dynamic folder = scheduler.GetFolder("\\");
                dynamic task = folder.GetTask("\\" + TaskName);
                return task != null;
            }
            catch { return false; }
        }

        public static bool PathMatches()
        {
            try
            {
                string s = File.ReadAllText(Paths.WatchdogExeFile).Trim();
                return string.Equals(s, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // 需要（重新）注册：注册路径不匹配，或心跳过期（任务被删/停/exe 移动）
        public static bool NeedsRegistration()
        {
            return !PathMatches() || !HeartbeatFresh();
        }

        // 看门狗就绪：注册路径一致且心跳新鲜（每分钟确实在跑）
        public static bool IsReady()
        {
            return PathMatches() && HeartbeatFresh();
        }

        // 弹 UAC 以管理员身份重跑 -register-watchdog；返回注册是否成功
        public static bool RequestRegistration()
        {
            int exitCode = -1;
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, "-register-watchdog")
                {
                    Verb = "runas",
                    UseShellExecute = true
                };
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit();
                    exitCode = p.ExitCode;
                }
            }
            catch
            {
                return false; // 用户拒绝 UAC 或启动失败
            }
            // 提权子进程 RegisterTask 成功即注册成功（返回 0，内部已 Log）。
            // 心跳首拍出现在下一个整分钟，IsReady() 会在 ≤1 分钟内自动转 true，
            // 不需要在这里等待任务查询（普通权限也查不到 SYSTEM 任务）。
            Log.Write("watchdog", "注册请求完成 exitCode=" + exitCode);
            return exitCode == 0;
        }

        // ---- 用户偏好 ----
        // 用户选择"跳过注册"后记住，不再每次询问；可从托盘菜单随时手动注册

        public static bool SkipPrompt
        {
            get
            {
                try
                {
                    if (!File.Exists(Paths.PrefsFile)) return false;
                    return File.ReadAllText(Paths.PrefsFile).Trim().Contains("skipWatchdogPrompt=1");
                }
                catch { return false; }
            }
            set
            {
                try
                {
                    Directory.CreateDirectory(Paths.BaseDir);
                    File.WriteAllText(Paths.PrefsFile, value ? "skipWatchdogPrompt=1" : "");
                }
                catch { }
            }
        }

        // ---- 今日已执行标记（重复计划防重复触发）----

        public static bool FiredToday()
        {
            try
            {
                string s = File.ReadAllText(Paths.LastFiredFile).Trim();
                return s == DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            }
            catch { return false; }
        }

        public static void MarkFiredToday()
        {
            try
            {
                Directory.CreateDirectory(Paths.BaseDir);
                File.WriteAllText(Paths.LastFiredFile, DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            }
            catch { }
        }

        // 新计划或取消时重置"今日已执行"标记
        public static void ResetFiredToday()
        {
            try { if (File.Exists(Paths.LastFiredFile)) File.Delete(Paths.LastFiredFile); } catch { }
        }
    }

    // ==================== 主题与通用绘制 ====================

    internal static class Theme
    {
        public static readonly Color WindowBg = Color.FromArgb(27, 29, 35);      // #1B1D23
        public static readonly Color CardBg = Color.FromArgb(37, 40, 50);        // #252832
        public static readonly Color CardBorder = Color.FromArgb(52, 58, 70);    // #343A46
        public static readonly Color TextMain = Color.FromArgb(232, 234, 237);   // #E8EAED
        public static readonly Color TextDim = Color.FromArgb(154, 160, 166);    // #9AA0A6
        public static readonly Color Accent = Color.FromArgb(79, 140, 255);      // #4F8CFF
        public static readonly Color AccentHover = Color.FromArgb(98, 156, 255);
        public static readonly Color AccentDown = Color.FromArgb(64, 122, 235);
        public static readonly Color Success = Color.FromArgb(63, 185, 80);      // #3FB950
        public static readonly Color Warning = Color.FromArgb(210, 153, 34);     // #D29922
        public static readonly Color FieldBg = Color.FromArgb(30, 32, 40);       // 输入框底色
        public static readonly Color FieldBorder = Color.FromArgb(60, 66, 80);
        public static readonly Color BtnSecondary = Color.FromArgb(42, 46, 58);
        public static readonly Color BtnSecondaryHover = Color.FromArgb(48, 52, 64);
        public static readonly Color BtnSecondaryDown = Color.FromArgb(58, 62, 74);

        // 基础字号（96 DPI 基准），MainForm 按 DPI 缩放后使用
        public static readonly float TitleSize = 20F;
        public static readonly float SubtitleSize = 9F;
        public static readonly float BodySize = 10F;
        public static readonly float SmallSize = 9F;
        public static readonly float ButtonSize = 10.5F;
        public static readonly float StatusSize = 18F;      // 状态大字（中文字体，勿用等宽字体渲染中文）

        public static Font ScaleFont(Font f, float factor)
        {
            return new Font(f.FontFamily, f.Size * factor, f.Style, f.Unit);
        }
    }

    internal static class GraphicsUtil
    {
        public static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // 圆角卡片面板（自绘背景，子控件覆盖其上）
    internal class RoundedPanel : Panel
    {
        public int CornerRadius { get; set; }
        public Color BorderColor { get; set; }

        public RoundedPanel()
        {
            CornerRadius = 10;
            BackColor = Theme.CardBg;
            BorderColor = Theme.CardBorder;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // 不绘制默认矩形背景，只画圆角
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = GraphicsUtil.RoundedRect(rect, CornerRadius))
            using (var b = new SolidBrush(BackColor))
            {
                g.FillPath(b, path);
                using (var pen = new Pen(BorderColor))
                    g.DrawPath(pen, path);
            }
        }
    }

    // 圆角按钮（主/次两种风格，悬停与按下变色）
    internal class ModernButton : Button
    {
        public bool IsPrimary { get; set; }

        private bool _hover;
        private bool _down;

        public ModernButton()
        {
            IsPrimary = true;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            ForeColor = Color.White;
            // Font 由 MainForm 按 DPI 缩放后设置
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color fill;
            if (IsPrimary)
                fill = _down ? Theme.AccentDown : (_hover ? Theme.AccentHover : Theme.Accent);
            else
                fill = _down ? Theme.BtnSecondaryDown : (_hover ? Theme.BtnSecondaryHover : Theme.BtnSecondary);

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = GraphicsUtil.RoundedRect(rect, 8))
            using (var b = new SolidBrush(fill))
            {
                g.FillPath(b, path);
                if (!IsPrimary)
                {
                    using (var pen = new Pen(Theme.FieldBorder))
                        g.DrawPath(pen, path);
                }
            }

            TextRenderer.DrawText(g, Text, Font, rect, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    // 自绘圆形单选钮（继承 Control 而非 RadioButton：
    // RadioButton 基类不完全支持 UserPaint，系统默认绘制会和自绘重叠导致文字重影）
    internal class ModernRadioButton : Control
    {
        private bool _checked;
        // 自定义"可选/不可选"状态：不用 Control.Enabled，因为禁用态会被系统叠加灰色滤镜
        // （约 35% 变暗），导致未选中的灰字几乎不可见
        private bool _available = true;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked != value)
                {
                    _checked = value;
                    Invalidate();
                    EventHandler h = CheckedChanged;
                    if (h != null) h(this, EventArgs.Empty);
                }
            }
        }

        public bool Available
        {
            get { return _available; }
            set { if (_available != value) { _available = value; Invalidate(); } }
        }

        public event EventHandler CheckedChanged;

        public ModernRadioButton()
        {
            ForeColor = Theme.TextMain;
            BackColor = Theme.CardBg;
            // Font 由 MainForm 按 DPI 缩放后设置
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnClick(EventArgs e)
        {
            if (!_available) return; // 不可选状态不响应点击
            base.OnClick(e);
            Checked = !Checked;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 圆圈大小按控件高度比例，自动适配 DPI 缩放
            int d = (int)(Height * 0.46f);
            if (d < 12) d = 12;
            int cy = Height / 2;
            var circle = new Rectangle(2, cy - d / 2, d, d);

            Color textColor;
            Color ringColor;
            if (Checked)
            {
                // 选中态优先：即使不可选也保留清晰的选中视觉（蓝圈 + 白字）
                textColor = Theme.TextMain;
                ringColor = Theme.Accent;
            }
            else if (!_available)
            {
                // 不可选且未选中：更暗但仍有区分度
                textColor = Color.FromArgb(92, 98, 110);
                ringColor = Color.FromArgb(72, 78, 90);
            }
            else
            {
                textColor = Theme.TextDim;
                ringColor = Theme.TextDim;
            }

            using (var pen = new Pen(ringColor, 2F))
                g.DrawEllipse(pen, circle);
            if (Checked)
            {
                using (var b = new SolidBrush(Theme.Accent))
                    g.FillEllipse(b, circle.X + d / 5, circle.Y + d / 5, d - d * 2 / 5, d - d * 2 / 5);
            }

            int gap = (int)(Height * 0.2f);
            var textRect = new Rectangle(circle.Right + gap, 0, Width - circle.Right - gap, Height);
            TextRenderer.DrawText(g, Text, Font, textRect, textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }
    }

    // 圆角可选中按钮（chip）：选中实心高亮、未选中描边，比 radio 更紧凑现代
    internal class ModernChip : Control
    {
        private bool _checked;
        // 自定义"可选/不可选"状态：不用 Control.Enabled（禁用态会被系统叠加灰色滤镜）
        private bool _available = true;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked != value)
                {
                    _checked = value;
                    Invalidate();
                    EventHandler h = CheckedChanged;
                    if (h != null) h(this, EventArgs.Empty);
                }
            }
        }

        public bool Available
        {
            get { return _available; }
            set { if (_available != value) { _available = value; Invalidate(); } }
        }

        public event EventHandler CheckedChanged;

        public ModernChip()
        {
            ForeColor = Theme.TextMain;
            BackColor = Theme.CardBg;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnClick(EventArgs e)
        {
            if (!_available) return;
            base.OnClick(e);
            Checked = true; // chip 单选语义：点击即选中（互斥由外部组管理）
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int radius = (int)(Height * 0.28f);
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);

            if (Checked)
            {
                // 选中态优先：实心高亮（即使不可选也保留清晰的选中视觉）
                using (var b = new SolidBrush(Theme.Accent))
                    g.FillPath(b, GraphicsUtil.RoundedRect(rect, radius));
                TextRenderer.DrawText(g, Text, Font, rect, Theme.WindowBg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            else if (!_available)
            {
                // 不可选且未选中：更暗，无描边
                using (var b = new SolidBrush(Color.FromArgb(38, 41, 51)))
                    g.FillPath(b, GraphicsUtil.RoundedRect(rect, radius));
                TextRenderer.DrawText(g, Text, Font, rect, Color.FromArgb(92, 98, 110),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            else
            {
                using (var b = new SolidBrush(Theme.FieldBg))
                    g.FillPath(b, GraphicsUtil.RoundedRect(rect, radius));
                using (var pen = new Pen(Theme.FieldBorder, 1F))
                    g.DrawPath(pen, GraphicsUtil.RoundedRect(rect, radius));
                TextRenderer.DrawText(g, Text, Font, rect, Theme.TextDim,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
    }

    // 完全自控的数字输入框：深色样式，无系统 UpDown 箭头，支持键盘上下键/滚轮/范围校验
    internal class ModernNumberBox : TextBox
    {
        public int Minimum { get; set; }
        public int Maximum { get; set; }

        public int Value
        {
            get
            {
                int v;
                return int.TryParse(Text, out v) ? v : Minimum;
            }
            set { Text = value.ToString(); }
        }

        public ModernNumberBox()
        {
            Maximum = 100;
            BorderStyle = BorderStyle.FixedSingle;
            BackColor = Theme.FieldBg;
            ForeColor = Theme.TextMain;
            TextAlign = HorizontalAlignment.Center;
            MaxLength = 5;
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar))
                e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up) { SetClamped(Value + 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { SetClamped(Value - 1); e.Handled = true; }
            else base.OnKeyDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            SetClamped(Value + (e.Delta > 0 ? 1 : -1));
            base.OnMouseWheel(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            SetClamped(Value);
        }

        private void SetClamped(int v)
        {
            if (v < Minimum) v = Minimum;
            if (v > Maximum) v = Maximum;
            Text = v.ToString();
        }
    }

    // 到点前 30 秒的提醒窗：置顶、带声音，可选择取消计划或关闭提醒
    internal class ReminderForm : Form
    {
        private readonly Action _onCancel;
        private readonly string _actionName;
        private readonly float _scale;

        public ReminderForm(string actionName, Action onCancel, float scale)
        {
            _onCancel = onCancel;
            _actionName = actionName;
            _scale = scale;

            Text = "定时关机助手提醒";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Theme.WindowBg;
            ForeColor = Theme.TextMain;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            // 直接用主窗口的 DPI 缩放（Show() 出来的窗口 OnLoad 时 GetDpiForWindow 会返回 96）
            float scale = _scale;

            // pt 单位字体自动按 DPI 渲染，不乘 scale（乘了双重放大导致文字底部裁切）
            var fontTitle = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
            var fontBody = new Font("Microsoft YaHei UI", 10F);
            var fontBtn = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);

            ClientSize = new Size((int)(360 * scale), (int)(150 * scale));

            var lblTitle = new Label();
            lblTitle.Text = "定时操作即将执行";
            lblTitle.Bounds = new Rectangle((int)(18 * scale), (int)(14 * scale),
                (int)(324 * scale), (int)(24 * scale));
            lblTitle.Font = fontTitle;
            lblTitle.ForeColor = Theme.TextMain;
            Controls.Add(lblTitle);

            var lblMsg = new Label();
            lblMsg.Text = "系统将在 30 秒后" + _actionName + "，是否取消？";
            lblMsg.Bounds = new Rectangle((int)(18 * scale), (int)(48 * scale),
                (int)(324 * scale), (int)(28 * scale));
            lblMsg.Font = fontBody;
            lblMsg.ForeColor = Theme.TextDim;
            Controls.Add(lblMsg);

            var btnCancelPlan = new ModernButton();
            btnCancelPlan.Text = "取消计划";
            btnCancelPlan.Bounds = new Rectangle((int)(30 * scale), (int)(96 * scale),
                (int)(140 * scale), (int)(36 * scale));
            btnCancelPlan.Font = fontBtn;
            btnCancelPlan.Click += (s, ev) => { _onCancel(); Close(); };
            Controls.Add(btnCancelPlan);

            var btnDismiss = new ModernButton();
            btnDismiss.Text = "知道了";
            btnDismiss.IsPrimary = false;
            btnDismiss.Bounds = new Rectangle((int)(190 * scale), (int)(96 * scale),
                (int)(140 * scale), (int)(36 * scale));
            btnDismiss.Font = fontBtn;
            btnDismiss.Click += (s, ev) => Close();
            Controls.Add(btnDismiss);

            SetDarkTitleBar();
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        private void SetDarkTitleBar()
        {
            try
            {
                int useDark = 1;
                int r20 = DwmSetWindowAttribute(Handle, 20, ref useDark, sizeof(int));
                if (r20 != 0)
                    DwmSetWindowAttribute(Handle, 19, ref useDark, sizeof(int));
            }
            catch { }
        }
    }

    internal class MainForm : Form
    {
        private readonly ModernChip rbCountdown = new ModernChip();
        private readonly ModernChip rbAtTime = new ModernChip();
        private readonly ModernChip rbShutdown = new ModernChip();
        private readonly ModernChip rbRestart = new ModernChip();
        private readonly ModernChip rbLogoff = new ModernChip();
        private readonly ModernChip rbSleep = new ModernChip();
        private readonly ModernChip rbRepeatNone = new ModernChip();
        private readonly ModernChip rbRepeatDaily = new ModernChip();
        private readonly ModernChip rbRepeatWeekly = new ModernChip();
        private readonly ModernChip rbDayMon = new ModernChip();
        private readonly ModernChip rbDayTue = new ModernChip();
        private readonly ModernChip rbDayWed = new ModernChip();
        private readonly ModernChip rbDayThu = new ModernChip();
        private readonly ModernChip rbDayFri = new ModernChip();
        private readonly ModernChip rbDaySat = new ModernChip();
        private readonly ModernChip rbDaySun = new ModernChip();
        private readonly ModernNumberBox numMinutes = new ModernNumberBox();
        private readonly ModernNumberBox numHour = new ModernNumberBox();
        private readonly ModernNumberBox numMinute = new ModernNumberBox();
        private readonly ModernButton btnApply = new ModernButton();
        private readonly ModernButton btnCancel = new ModernButton();
        private readonly Label lblStatusMain = new Label();
        private readonly Label lblStatusSub = new Label();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

        // 系统托盘（安排后最小化到托盘，托盘菜单可取消/退出）
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private bool _reallyExit;

        // 注销/睡眠由程序到点触发，防重复：记录最近一次触发的日期（yyyyMMdd）。
        // 同一天不重复触发；跨天（每天/每周重复计划）自动恢复可触发。
        private string _lastLocalFireDay;

        // 到点前 30 秒提醒已显示（安排新计划时重置）
        private bool _reminderShown;

        // 高 DPI 缩放（OnLoad 中初始化，窗口定位后才能拿到真实 DPI）
        private float _scale = 1F;
        private Font _fontTitle, _fontSubtitle, _fontBody, _fontSmall, _fontButton, _fontStatus;

        // 动态布局：设置卡 + 时间输入/星期标签引用（UpdateModeEnabled 切换可见性与卡片高度）
        private RoundedPanel _grpSettings;
        private readonly Label _lblMinutes = new Label();
        private readonly Label _lblColon = new Label();
        private readonly Label _lblAt = new Label();
        private readonly Label _lblWeekday = new Label();

        public MainForm()
        {
            Text = "定时关机助手";
            Font = new Font("Microsoft YaHei UI", 9F);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.WindowBg;
            ForeColor = Theme.TextMain;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        }

        private Rectangle Rect(int x, int y, int w, int h)
        {
            return new Rectangle((int)(x * _scale), (int)(y * _scale), (int)(w * _scale), (int)(h * _scale));
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            // 窗口已定位到显示器，此时才是真实 DPI。
            // 注意：.NET 4.0 目标下 WinForms DeviceDpi 在 PerMonitorV2 下恒返回 96，
            // 必须用 GetDpiForWindow P/Invoke 拿真实值（实测 144）。
            uint dpi = GetDpiForWindow(Handle);
            if (dpi == 0) dpi = (uint)DeviceDpi;
            _scale = dpi / 96F;
            if (_scale < 1F) _scale = 1F;

            // 注意：Font 用 pt 单位（默认 GraphicsUnit.Point），GDI 会按窗口真实 DPI 自动换算物理像素，
            // 所以这里【不能再乘 _scale】——否则 150% DPI 下字号变成 ×2.25 双重放大，
            // 文字比控件高导致底部裁切（2026-08-20 实测：9pt×1.5@144DPI=27px vs 控件24px → 裁3px）。
            Font = new Font("Microsoft YaHei UI", 9F);
            _fontTitle = new Font("Microsoft YaHei UI", Theme.TitleSize, FontStyle.Bold);
            _fontSubtitle = new Font("Microsoft YaHei UI", Theme.SubtitleSize);
            _fontBody = new Font("Microsoft YaHei UI", Theme.BodySize);
            _fontSmall = new Font("Microsoft YaHei UI", Theme.SmallSize);
            _fontButton = new Font("Microsoft YaHei UI", Theme.ButtonSize, FontStyle.Bold);
            // 状态大字：必须用中文字体。Consolas 等宽字体无中文形，渲染中文会 fallback 导致字形窄高、字距异常、垂直裁剪
            _fontStatus = new Font("Microsoft YaHei UI", Theme.StatusSize, FontStyle.Bold);

            ClientSize = new Size((int)(460 * _scale), (int)(502 * _scale));

            BuildUi();

            timer.Interval = 1000;
            timer.Tick += Timer_Tick;
            timer.Start();

            RefreshStatus();

            SetDarkTitleBar();
            InitTray();

            Log.Write("startup", "程序启动，日志文件：" + Log.LogFile);
        }

        // 初始化系统托盘：图标 + 右键菜单 + Tooltip 剩余时间
        private void InitTray()
        {
            _trayMenu = new ContextMenuStrip();
            _trayMenu.BackColor = Theme.CardBg;
            _trayMenu.ForeColor = Theme.TextMain;

            var itemShow = new ToolStripMenuItem("显示主窗口");
            itemShow.Click += (s, e) => ShowMainWindow();
            _trayMenu.Items.Add(itemShow);

            var itemCancel = new ToolStripMenuItem("取消定时操作");
            itemCancel.Click += (s, e) => CancelPlan();
            _trayMenu.Items.Add(itemCancel);

            var itemRegister = new ToolStripMenuItem("注册锁屏执行器（一次 UAC）");
            itemRegister.Click += (s, e) => RegisterWatchdogFromTray();
            _trayMenu.Items.Add(itemRegister);

            _trayMenu.Items.Add(new ToolStripSeparator());

            var itemAbout = new ToolStripMenuItem("关于");
            itemAbout.Click += (s, e) => MessageBox.Show(
                VersionInfo.Name + " v" + VersionInfo.Version + "\n" + VersionInfo.Description
                + "\n\n这是一个开源项目，代码见 README。",
                "关于", MessageBoxButtons.OK, MessageBoxIcon.Information);
            _trayMenu.Items.Add(itemAbout);

            var itemExit = new ToolStripMenuItem("退出");
            itemExit.Click += (s, e) => { _reallyExit = true; Close(); };
            _trayMenu.Items.Add(itemExit);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = Icon;
            _trayIcon.Text = "定时关机助手";
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += (s, e) => ShowMainWindow();
        }

        private void ShowMainWindow()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        // 托盘菜单：手动注册 SYSTEM 看门狗（锁屏执行器），并清除"跳过"偏好
        private void RegisterWatchdogFromTray()
        {
            if (!MessageBox.Show(
                    "注册后，关机/重启由系统后台（SYSTEM）在设定时刻执行，"
                    + "锁屏（Win+L）时也能准时生效。\n\n"
                    + "将弹出一次管理员授权（UAC），点「是」即可。",
                    "注册锁屏执行器", MessageBoxButtons.OKCancel, MessageBoxIcon.Information)
                    .Equals(DialogResult.OK)) return;
            if (Watchdog.RequestRegistration())
            {
                Watchdog.SkipPrompt = false;
                MessageBox.Show("锁屏执行器已就绪。今后安排的关机/重启在锁屏时也能执行。",
                    "定时关机助手", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show("注册失败：可能未授权（UAC 点了否），或被系统策略阻止。",
                    "定时关机助手", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 点 X 最小化到托盘，不退出（定时任务仍在后台运行）；托盘菜单「退出」才真正退出
            if (e.CloseReason == CloseReason.UserClosing && !_reallyExit)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            base.OnFormClosed(e);
        }

        // 让标题栏跟随深色主题（Win10 1809+）
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        private void SetDarkTitleBar()
        {
            try
            {
                int useDark = 1;
                // 注意：.NET Framework 程序无 manifest 时 Environment.OSVersion 会返回 6.2
                // 兼容版本号，所以不能依赖版本判断，直接尝试 attr=20（Win10 1903+）再退到 19
                int r20 = DwmSetWindowAttribute(Handle, 20, ref useDark, sizeof(int));
                if (r20 != 0)
                    DwmSetWindowAttribute(Handle, 19, ref useDark, sizeof(int));
            }
            catch { }
        }

        private void StyleNumberField(ModernNumberBox n, int max, int value)
        {
            n.Minimum = 0;
            n.Maximum = max;
            n.Value = value;
            n.Font = _fontBody;
        }

        private void UpdateModeEnabled()
        {
            bool countdown = rbCountdown.Checked;
            // 时间输入区按模式切换可见性（倒计时→分钟框；指定时间→时:分框）
            numMinutes.Visible = countdown;
            _lblMinutes.Visible = countdown;
            numHour.Visible = !countdown;
            _lblColon.Visible = !countdown;
            numMinute.Visible = !countdown;
            _lblAt.Visible = !countdown;

            // 重复计划只在指定时间模式下可用
            rbRepeatNone.Available = !countdown;
            rbRepeatDaily.Available = !countdown;
            rbRepeatWeekly.Available = !countdown;

            // 星期几仅在「指定时间 + 每周重复」时显示
            bool weekly = !countdown && rbRepeatWeekly.Checked;
            _lblWeekday.Visible = weekly;
            rbDayMon.Visible = weekly;
            rbDayTue.Visible = weekly;
            rbDayWed.Visible = weekly;
            rbDayThu.Visible = weekly;
            rbDayFri.Visible = weekly;
            rbDaySat.Visible = weekly;
            rbDaySun.Visible = weekly;

            // 设置卡高度 + 按钮位置随星期显隐调整（窗口高度固定，底部留白）
            int cardH = weekly ? 236 : 196;
            _grpSettings.Bounds = Rect(22, 192, 416, cardH);
            int btnY = 192 + cardH + 12;
            btnApply.Bounds = Rect(22, btnY, 270, 42);
            btnCancel.Bounds = Rect(308, btnY, 130, 42);
        }

        private string GetSelectedDayOfWeek()
        {
            if (rbDayTue.Checked) return "TUE";
            if (rbDayWed.Checked) return "WED";
            if (rbDayThu.Checked) return "THU";
            if (rbDayFri.Checked) return "FRI";
            if (rbDaySat.Checked) return "SAT";
            if (rbDaySun.Checked) return "SUN";
            return "MON";
        }

        private static string GetDayName(string dayOfWeek)
        {
            switch (dayOfWeek)
            {
                case "TUE": return "周二";
                case "WED": return "周三";
                case "THU": return "周四";
                case "FRI": return "周五";
                case "SAT": return "周六";
                case "SUN": return "周日";
                default: return "周一";
            }
        }

        private string GetSelectedAction()
        {
            if (rbRestart.Checked) return "restart";
            if (rbLogoff.Checked) return "logoff";
            if (rbSleep.Checked) return "sleep";
            return "shutdown";
        }

        private string GetSelectedRepeat()
        {
            if (rbRepeatDaily.Checked) return "daily";
            if (rbRepeatWeekly.Checked) return "weekly";
            return "none";
        }

        private static string GetRepeatName(string repeat)
        {
            if (repeat == "daily") return "每天";
            if (repeat == "weekly") return "每周";
            return "不重复";
        }

        private void BuildUi()
        {
            // ---- 标题区 ----
            var lblTitle = new Label();
            lblTitle.Text = "定时关机助手";
            lblTitle.Bounds = Rect(22, 16, 300, 40);
            lblTitle.Font = _fontTitle;
            lblTitle.ForeColor = Theme.TextMain;
            Controls.Add(lblTitle);

            var lblSubtitle = new Label();
            lblSubtitle.Text = "安排系统自动关机，到点执行，可随时取消";
            lblSubtitle.Bounds = Rect(24, 58, 400, 20);
            lblSubtitle.Font = _fontSubtitle;
            lblSubtitle.ForeColor = Theme.TextDim;
            Controls.Add(lblSubtitle);

            // ---- 卡片一：设置 ----
            _grpSettings = new RoundedPanel();
            _grpSettings.Bounds = Rect(22, 192, 416, 196);

            var lblMode = new Label();
            lblMode.Text = "设置";
            lblMode.Bounds = Rect(16, 10, 100, 16);
            lblMode.Font = _fontSmall;
            lblMode.ForeColor = Theme.TextDim;
            _grpSettings.Controls.Add(lblMode);

            // 时间模式（分段 chip：倒计时 / 指定时间）
            var lblTime = new Label();
            lblTime.Text = "时间";
            lblTime.Bounds = Rect(16, 40, 44, 20);
            lblTime.Font = _fontSmall;
            lblTime.ForeColor = Theme.TextDim;
            _grpSettings.Controls.Add(lblTime);

            rbCountdown.Text = "倒计时";
            rbCountdown.Bounds = Rect(76, 34, 84, 30);
            rbCountdown.Checked = true;
            rbCountdown.Font = _fontBody;
            _grpSettings.Controls.Add(rbCountdown);

            rbAtTime.Text = "指定时间";
            rbAtTime.Bounds = Rect(168, 34, 96, 30);
            rbAtTime.Font = _fontBody;
            _grpSettings.Controls.Add(rbAtTime);

            // 时间输入区（倒计时：分钟框；指定时间：时:分框；按模式切换可见性）
            StyleNumberField(numMinutes, 10080, 30);
            numMinutes.Bounds = Rect(76, 76, 84, 34);
            _grpSettings.Controls.Add(numMinutes);

            _lblMinutes.Text = "分钟后自动执行";
            _lblMinutes.Bounds = Rect(168, 82, 140, 20);
            _lblMinutes.Font = _fontSmall;
            _lblMinutes.ForeColor = Theme.TextDim;
            _grpSettings.Controls.Add(_lblMinutes);

            StyleNumberField(numHour, 23, 23);
            numHour.Bounds = Rect(76, 76, 56, 34);
            _grpSettings.Controls.Add(numHour);

            _lblColon.Text = ":";
            _lblColon.Bounds = Rect(136, 78, 12, 30);
            _lblColon.Font = _fontBody;
            _lblColon.ForeColor = Theme.TextMain;
            _lblColon.TextAlign = ContentAlignment.MiddleCenter;
            _grpSettings.Controls.Add(_lblColon);

            StyleNumberField(numMinute, 59, 0);
            numMinute.Bounds = Rect(152, 76, 56, 34);
            _grpSettings.Controls.Add(numMinute);

            _lblAt.Text = "到点执行（已过则次日）";
            _lblAt.Bounds = Rect(204, 82, 170, 20);
            _lblAt.Font = _fontSmall;
            _lblAt.ForeColor = Theme.TextDim;
            _grpSettings.Controls.Add(_lblAt);

            // ---- 操作类型（chip 组）----
            var lblAction = new Label();
            lblAction.Text = "操作";
            lblAction.Bounds = Rect(16, 128, 44, 20);
            lblAction.Font = _fontSmall;
            lblAction.ForeColor = Theme.TextDim;
            _grpSettings.Controls.Add(lblAction);

            rbShutdown.Text = "关机";
            rbShutdown.Bounds = Rect(76, 122, 62, 30);
            rbShutdown.Checked = true;
            rbShutdown.Font = _fontBody;
            _grpSettings.Controls.Add(rbShutdown);

            rbRestart.Text = "重启";
            rbRestart.Bounds = Rect(144, 122, 62, 30);
            rbRestart.Font = _fontBody;
            _grpSettings.Controls.Add(rbRestart);

            rbLogoff.Text = "注销";
            rbLogoff.Bounds = Rect(212, 122, 62, 30);
            rbLogoff.Font = _fontBody;
            _grpSettings.Controls.Add(rbLogoff);

            rbSleep.Text = "睡眠";
            rbSleep.Bounds = Rect(280, 122, 62, 30);
            rbSleep.Font = _fontBody;
            _grpSettings.Controls.Add(rbSleep);

            // ---- 重复（chip 组）----
            var lblRepeat = new Label();
            lblRepeat.Text = "重复";
            lblRepeat.Bounds = Rect(16, 168, 44, 20);
            lblRepeat.Font = _fontSmall;
            lblRepeat.ForeColor = Theme.TextDim;
            _grpSettings.Controls.Add(lblRepeat);

            rbRepeatNone.Text = "不重复";
            rbRepeatNone.Bounds = Rect(76, 162, 76, 30);
            rbRepeatNone.Checked = true;
            rbRepeatNone.Font = _fontBody;
            _grpSettings.Controls.Add(rbRepeatNone);

            rbRepeatDaily.Text = "每天";
            rbRepeatDaily.Bounds = Rect(160, 162, 62, 30);
            rbRepeatDaily.Font = _fontBody;
            _grpSettings.Controls.Add(rbRepeatDaily);

            rbRepeatWeekly.Text = "每周";
            rbRepeatWeekly.Bounds = Rect(228, 162, 62, 30);
            rbRepeatWeekly.Font = _fontBody;
            _grpSettings.Controls.Add(rbRepeatWeekly);

            // ---- 星期几（chip 组，仅「指定时间 + 每周重复」时显示）----
            _lblWeekday.Text = "星期";
            _lblWeekday.Bounds = Rect(16, 208, 44, 20);
            _lblWeekday.Font = _fontSmall;
            _lblWeekday.ForeColor = Theme.TextDim;
            _grpSettings.Controls.Add(_lblWeekday);

            var dayRadios = new[]
            {
                new { rb = rbDayMon, text = "一", x = 76 },
                new { rb = rbDayTue, text = "二", x = 124 },
                new { rb = rbDayWed, text = "三", x = 172 },
                new { rb = rbDayThu, text = "四", x = 220 },
                new { rb = rbDayFri, text = "五", x = 268 },
                new { rb = rbDaySat, text = "六", x = 316 },
                new { rb = rbDaySun, text = "日", x = 364 },
            };
            foreach (var d in dayRadios)
            {
                d.rb.Text = d.text;
                d.rb.Bounds = Rect(d.x, 202, 42, 30);
                d.rb.Font = _fontSmall;
                _grpSettings.Controls.Add(d.rb);
            }
            rbDayMon.Checked = true;

            // 关机方式互斥（单选组）
            rbCountdown.CheckedChanged += (s, e) =>
            {
                if (rbCountdown.Checked) rbAtTime.Checked = false;
                UpdateModeEnabled();
            };
            rbAtTime.CheckedChanged += (s, e) =>
            {
                if (rbAtTime.Checked) rbCountdown.Checked = false;
                UpdateModeEnabled();
            };
            UpdateModeEnabled();

            // 操作类型互斥（单选组）
            var actionGroup = new[] { rbShutdown, rbRestart, rbLogoff, rbSleep };
            foreach (var rb in actionGroup)
            {
                var self = rb;
                self.CheckedChanged += (s, e) =>
                {
                    if (self.Checked)
                        foreach (var other in actionGroup)
                            if (other != self) other.Checked = false;
                };
            }

            // 重复计划互斥（单选组），切换时更新星期几的可用状态
            var repeatGroup = new[] { rbRepeatNone, rbRepeatDaily, rbRepeatWeekly };
            foreach (var rb in repeatGroup)
            {
                var self = rb;
                self.CheckedChanged += (s, e) =>
                {
                    if (self.Checked)
                        foreach (var other in repeatGroup)
                            if (other != self) other.Checked = false;
                    UpdateModeEnabled();
                };
            }

            // 星期几互斥（单选组）
            var dayGroup = new[] { rbDayMon, rbDayTue, rbDayWed, rbDayThu, rbDayFri, rbDaySat, rbDaySun };
            foreach (var rb in dayGroup)
            {
                var self = rb;
                self.CheckedChanged += (s, e) =>
                {
                    if (self.Checked)
                        foreach (var other in dayGroup)
                            if (other != self) other.Checked = false;
                };
            }

            Controls.Add(_grpSettings);

            // ---- 按钮行 ----
            btnApply.Text = "安排关机";
            btnApply.Bounds = Rect(22, 440, 270, 42);
            btnApply.Font = _fontButton;
            btnApply.Click += BtnApply_Click;
            AcceptButton = btnApply;

            btnCancel.Text = "取消关机";
            btnCancel.IsPrimary = false;
            btnCancel.Bounds = Rect(308, 440, 130, 42);
            btnCancel.Font = _fontButton;
            btnCancel.Click += BtnCancel_Click;

            Controls.Add(btnApply);
            Controls.Add(btnCancel);

            // ---- 卡片二：当前计划（提前到设置上方：状态优先）----
            var grp2 = new RoundedPanel();
            grp2.Bounds = Rect(22, 84, 416, 96);

            var lblPlan = new Label();
            lblPlan.Text = "当前计划";
            lblPlan.Bounds = Rect(16, 10, 100, 16);
            lblPlan.Font = _fontSmall;
            lblPlan.ForeColor = Theme.TextDim;
            grp2.Controls.Add(lblPlan);

            lblStatusMain.AutoSize = false;
            lblStatusMain.UseMnemonic = false;
            lblStatusMain.Bounds = Rect(16, 28, 384, 44);
            lblStatusMain.TextAlign = ContentAlignment.MiddleCenter;
            lblStatusMain.Font = _fontStatus;
            lblStatusMain.ForeColor = Theme.TextDim;
            grp2.Controls.Add(lblStatusMain);

            lblStatusSub.AutoSize = false;
            lblStatusSub.UseMnemonic = false;
            lblStatusSub.Bounds = Rect(16, 72, 384, 20);
            lblStatusSub.TextAlign = ContentAlignment.MiddleCenter;
            lblStatusSub.Font = _fontSmall;
            lblStatusSub.ForeColor = Theme.TextDim;
            grp2.Controls.Add(lblStatusSub);

            Controls.Add(grp2);
        }

        private void Timer_Tick(object sender, EventArgs e)
        {
            RefreshStatus();
            UpdateTrayText();

            // 到点前 30 秒提醒（仅程序运行期间有效）
            DateTime? target = State.ReadTarget();
            if (target.HasValue && !_reminderShown)
            {
                TimeSpan remain = target.Value - DateTime.Now;
                if (remain > TimeSpan.Zero && remain.TotalSeconds <= 30)
                {
                    _reminderShown = true;
                    string actionName = ShutdownUtil.GetActionName(State.ReadAction());
                    try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
                    var reminder = new ReminderForm(actionName, () => CancelPlan(), _scale);
                    reminder.Show();
                }
            }

            // 到点处理：
            //  - 关机/重启：执行链 = 看门狗（SYSTEM）> 用户级计划任务 > 程序到点直发兜底。
            //    锁屏时只有看门狗（SYSTEM）能生效；程序兜底针对不锁屏场景（如任务创建失败）。
            //  - 注销/睡眠：需要交互会话，由本程序到点触发；重复计划另有用户级任务托管（双保险）。
            //    程序触发后【仅一次性计划】清空 state——重复计划保留，界面持续显示计划，
            //    避免出现"界面显示未安排、后台任务每天仍在注销"的幽灵计划。
            string today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            if (target.HasValue && _lastLocalFireDay != today)
            {
                string action = State.ReadAction();
                string repeat = State.ReadRepeat();
                DateTime now = DateTime.Now;

                // 到点判定分三类：
                //  一次性        → target 精确时刻已到；
                //  重复关机/重启 → 由看门狗或用户级计划任务触发，主程序不重复执行；
                //  重复注销/睡眠 → 按"当天目标时刻"窗口触发（state.target 只是首次时刻、可能在过去）。
                //                 同看门狗语义：错过当天窗口（>3 分钟）不补执行，避免开机/唤醒后突然注销。
                bool due;
                if (repeat == "none")
                {
                    due = target.Value <= now;
                }
                else if (ShutdownUtil.SupportsDelay(action))
                {
                    due = false;
                }
                else
                {
                    bool dayMatch = repeat == "daily"
                        || (int)now.DayOfWeek == TaskScheduler.DayIndex(State.ReadDayOfWeek());
                    DateTime todayTime = now.Date.AddHours(target.Value.Hour).AddMinutes(target.Value.Minute);
                    due = dayMatch && now >= todayTime && now <= todayTime + Watchdog.Grace;
                }

                if (due && !ShutdownUtil.SupportsDelay(action))
                {
                    // 注销/睡眠：程序触发（每天至多一次）；一次性执行后清空计划
                    _lastLocalFireDay = today;
                    string outText;
                    string actionName = ShutdownUtil.GetActionName(action);
                    ShutdownUtil.Run(ShutdownUtil.GetActionArg(action), out outText);
                    if (repeat == "none")
                    {
                        State.Clear();
                        _reminderShown = true;
                    }
                    Log.Write("executed", actionName + "（程序触发"
                        + (repeat == "none" ? "）" : "，" + GetRepeatName(repeat) + "）"));
                }
                else if (due && repeat == "none")
                {
                    // 关机/重启（一次性）程序兜底：直接用 Win32 API 发起（timeout=0，无倒计时通知）。
                    // 不清空 state——若锁屏场景下本兜底无效，SYSTEM 看门狗下一分钟仍会接管。
                    _lastLocalFireDay = today;
                    string errText;
                    int err = ShutdownUtil.InitiateShutdown(action, 0, out errText);
                    Log.Write("executed", ShutdownUtil.GetActionName(action)
                        + "（程序兜底，Win32 err=" + err + " " + errText + "）");
                }
            }
        }

        // 托盘 Tooltip 显示剩余时间（NotifyIcon.Text 上限 63 字符）
        private void UpdateTrayText()
        {
            if (_trayIcon == null) return;
            DateTime? target = State.ReadTarget();
            if (!target.HasValue)
            {
                _trayIcon.Text = "定时关机助手 - 未安排计划";
                return;
            }
            string actionName = ShutdownUtil.GetActionName(State.ReadAction());
            string repeat = State.ReadRepeat();
            if (repeat != "none")
            {
                string time = target.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
                _trayIcon.Text = "定时关机助手 - "
                    + (repeat == "weekly" ? GetDayName(State.ReadDayOfWeek()) : "每天") + " " + time + " " + actionName;
                return;
            }
            if (target.Value <= DateTime.Now)
            {
                _trayIcon.Text = "定时关机助手 - " + actionName + "即将执行";
                return;
            }
            TimeSpan remain = target.Value - DateTime.Now;
            _trayIcon.Text = string.Format("定时关机助手 - 剩余 {0:00}:{1:00}:{2:00} 后{3}",
                (int)remain.TotalHours, remain.Minutes, remain.Seconds, actionName);
        }

        private void RefreshStatus()
        {
            DateTime? target = State.ReadTarget();
            if (!target.HasValue)
            {
                lblStatusMain.Font = _fontStatus;
                lblStatusMain.Text = "未安排计划";
                lblStatusMain.ForeColor = Theme.TextDim;
                lblStatusSub.Text = "使用下方按钮安排一次定时操作";
                lblStatusSub.ForeColor = Theme.TextDim;
                return;
            }
            string action = State.ReadAction();
            string actionName = ShutdownUtil.GetActionName(action);
            string repeat = State.ReadRepeat();

            // 重复计划：由系统计划任务托管，显示静态描述（target 只是首次执行时刻）
            if (repeat != "none")
            {
                string time = target.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
                lblStatusMain.Font = _fontStatus;
                lblStatusMain.Text = (repeat == "weekly" ? GetDayName(State.ReadDayOfWeek()) : "每天") + " " + time;
                lblStatusMain.ForeColor = Theme.Success;
                lblStatusSub.Text = actionName + "（" + GetRepeatName(repeat) + "重复，系统后台执行）";
                lblStatusSub.ForeColor = Theme.TextDim;
                return;
            }

            if (target.Value <= DateTime.Now)
            {
                lblStatusMain.Text = "已到时间，" + actionName + "即将执行";
                lblStatusMain.Font = _fontBody;
                lblStatusMain.ForeColor = Theme.Warning;
                lblStatusSub.Text = "如想取消请点击「取消关机」";
                lblStatusSub.ForeColor = Theme.TextDim;
                return;
            }
            lblStatusMain.Font = _fontStatus;
            TimeSpan remain = target.Value - DateTime.Now;
            lblStatusMain.Text = string.Format(
                "剩余 {0:00}:{1:00}:{2:00}",
                (int)remain.TotalHours, remain.Minutes, remain.Seconds);
            lblStatusMain.ForeColor = Theme.Success;
            string repeatText = repeat != "none" ? "（" + GetRepeatName(repeat) + "重复）" : "";
            lblStatusSub.Text = "将于 " + target.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + " " + actionName + repeatText;
            lblStatusSub.ForeColor = Theme.TextDim;
        }

        private void BtnApply_Click(object sender, EventArgs e)
        {
            string action = GetSelectedAction();
            string actionName = ShutdownUtil.GetActionName(action);
            string repeat = GetSelectedRepeat();

            DateTime target;
            if (rbCountdown.Checked)
            {
                target = DateTime.Now.AddMinutes((double)numMinutes.Value);
                repeat = "none"; // 倒计时模式不支持重复
            }
            else
            {
                target = DateTime.Now.Date.AddHours((double)numHour.Value).AddMinutes((double)numMinute.Value);
                if (target <= DateTime.Now) target = target.AddDays(1);
            }

            double raw = (target - DateTime.Now).TotalSeconds;
            int seconds = (int)Math.Ceiling(raw);
            if (seconds <= 0)
            {
                MessageBox.Show("目标时间已过，请重新设置。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (seconds > 315360000)
            {
                MessageBox.Show("目标时间超过系统支持的 10 年上限。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            bool repeatPlan = repeat != "none";
            string dayOfWeek = repeatPlan ? GetSelectedDayOfWeek() : "MON";
            bool needSystem = ShutdownUtil.SupportsDelay(action); // 关机/重启

            // ---- 执行器选择（安排永不因注册失败而中断）----
            // 1) 首选：SYSTEM 看门狗（锁屏/注销都能执行）——注册为可选，可跳过；
            // 2) 否则：注册"以当前用户运行"的计划任务（不锁屏时正常生效，v1.2 机制）；
            // 3) 无论如何：程序运行期间另有到点直发兜底（见 Timer_Tick），不锁屏时保底。
            bool watchdogReady = false;
            if (needSystem && !Watchdog.IsReady() && !Watchdog.SkipPrompt)
            {
                DialogResult r = MessageBox.Show(
                    "推荐注册“锁屏执行器”：让关机/重启由系统后台（SYSTEM）执行，"
                    + "这样锁屏（Win+L）时也能准时关机。\n\n"
                    + "注册需要一次管理员授权（UAC），只需一次，之后无需再授权。\n\n"
                    + "点「否」跳过注册——本次仍会正常安排，但不锁屏时才能保证准时执行。",
                    "定时关机助手",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return;
                if (r == DialogResult.Yes)
                {
                    if (Watchdog.RequestRegistration())
                    {
                        watchdogReady = true;
                        Log.Write("schedule", "锁屏执行器（SYSTEM 看门狗）注册成功");
                    }
                    else
                    {
                        MessageBox.Show("注册失败（可能 UAC 点了否，或被系统策略阻止）。\n"
                            + "本次仍按普通方式安排。可从托盘菜单「注册锁屏执行器」稍后重试。",
                            "定时关机助手", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                else
                {
                    Watchdog.SkipPrompt = true; // 记住选择，不再每次询问
                }
            }
            else if (needSystem && Watchdog.IsReady())
            {
                watchdogReady = true;
            }

            if (needSystem && watchdogReady)
            {
                // 看门狗模式：只写计划文件由 SYSTEM 执行；清理旧版用户级任务
                string outText;
                TaskScheduler.Delete(out outText);
                TaskScheduler.DeleteOnce(out outText);
            }
            else
            {
                // 普通模式：注册"以当前用户运行"的计划任务（未锁屏时生效）
                if (repeatPlan || needSystem)
                {
                    string outText;
                    int code;
                    if (repeatPlan)
                    {
                        string time = target.ToString("HH:mm", CultureInfo.InvariantCulture);
                        code = repeat == "weekly"
                            ? TaskScheduler.CreateWeekly(dayOfWeek, time, action, out outText)
                            : TaskScheduler.CreateDaily(time, action, out outText);
                    }
                    else
                    {
                        code = TaskScheduler.CreateOnce(target, action, out outText);
                    }
                    if (code != 0)
                    {
                        // 任务创建失败不阻断安排——程序到点直发仍可兜底（不锁屏时）
                        Log.Write("schedule", "计划任务创建失败（依赖程序兜底）code=" + code + " " + outText);
                    }
                }
            }

            // 新计划重置程序内触发标记（重启程序后也能在到点时兜底）
            if (!repeatPlan) _lastLocalFireDay = null;

            // 新计划重置"今日已执行"标记（避免同一天重新安排后被旧标记挡住）
            Watchdog.ResetFiredToday();

            State.SaveTarget(target, action, repeat, dayOfWeek);
            _reminderShown = false;
            string repeatText = repeatPlan
                ? (repeat == "weekly"
                    ? "（每" + GetDayName(dayOfWeek) + " " + target.ToString("HH:mm", CultureInfo.InvariantCulture) + "）"
                    : "（每天 " + target.ToString("HH:mm", CultureInfo.InvariantCulture) + "）")
                : "";
            Log.Write("schedule",
                actionName + " @" + (repeatPlan
                    ? (repeat == "weekly" ? "每周" + dayOfWeek : "每天") + " " + target.ToString("HH:mm", CultureInfo.InvariantCulture)
                    : target.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
            MessageBox.Show("已安排" + actionName + "：" +
                (repeatPlan
                    ? (repeat == "weekly" ? "每" + GetDayName(dayOfWeek) : "每天") + " " + target.ToString("HH:mm", CultureInfo.InvariantCulture)
                    : target.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                + repeatText,
                "定时关机助手", MessageBoxButtons.OK, MessageBoxIcon.Information);
            RefreshStatus();
        }

        private void BtnCancel_Click(object sender, EventArgs e)
        {
            CancelPlan();
        }

        // 取消当前计划：清空计划文件即可（看门狗读到空计划即不再执行）。
        // 顺带清理旧版注册的一次性/重复计划任务。返回是否有计划被取消
        private bool CancelPlan()
        {
            DateTime? had = State.ReadTarget();
            State.Clear();
            Watchdog.ResetFiredToday();
            // 取消后同一天不再触发残留 state（防 Clear 失败/竞态时旧计划被立即执行）
            _lastLocalFireDay = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            _reminderShown = true;

            // 清理旧版任务（忽略失败：可能不存在）
            string outText;
            TaskScheduler.Delete(out outText);
            TaskScheduler.DeleteOnce(out outText);

            RefreshStatus();
            MessageBox.Show(had.HasValue
                ? "已取消定时操作。"
                : "当前没有待执行的定时操作。",
                "定时关机助手", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Log.Write("cancel", "取消计划：" + (had.HasValue
                ? had.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "无计划"));
            return had.HasValue;
        }
    }
}
