using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ShutdownTimerApp
{
    // 版本信息（开源发布用）
    internal static class VersionInfo
    {
        public const string Version = "1.1.0";
        public const string Name = "定时关机助手";
        public const string Description = "轻量级定时关机/重启/注销/睡眠工具（C# WinForms）";
        public const string RepoUrl = "https://github.com/";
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

    internal static class State
    {
        private static readonly string Dir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShutdownTimer");
        public static readonly string StateFile = System.IO.Path.Combine(Dir, "state.txt");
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
        private static readonly string Dir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShutdownTimer");
        public static readonly string LogFile = System.IO.Path.Combine(Dir, "log.txt");
        private static readonly object _lock = new object();

        public static void Write(string evt, string detail)
        {
            try
            {
                lock (_lock)
                {
                    Directory.CreateDirectory(Dir);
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

        // 生成完整 shutdown 命令（计划任务到点触发用，立即执行）
        public static string GetActionCommand(string action)
        {
            switch (action)
            {
                case "restart": return "shutdown /r /t 0";
                case "logoff": return "shutdown /l";
                case "sleep": return "shutdown /h";
                default: return "shutdown /s /t 0";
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

    // ==================== Windows 计划任务（重复计划用） ====================

    // 重复计划通过 schtasks 创建系统级计划任务，关机重启后照常执行，不依赖程序运行
    internal static class TaskScheduler
    {
        public const string TaskName = "ShutdownTimer";
        private static readonly string Schtasks = "schtasks.exe";

        // 星期几 → schtasks /d 参数（周一到周日）
        public static string ToSchtasksDay(string dayOfWeek)
        {
            switch (dayOfWeek)
            {
                case "MON": return "MON";
                case "TUE": return "TUE";
                case "WED": return "WED";
                case "THU": return "THU";
                case "FRI": return "FRI";
                case "SAT": return "SAT";
                case "SUN": return "SUN";
                default: return "MON";
            }
        }

        // 创建每天 HH:mm 执行的任务
        public static int CreateDaily(string time, string action, out string output)
        {
            string tr = "\"" + ShutdownUtil.GetActionCommand(action) + "\"";
            string args = "/create /tn " + TaskName + " /tr " + tr
                + " /sc daily /st " + time + " /f";
            return ShutdownUtil.RunExe(Schtasks, args, out output);
        }

        // 创建每周指定星期几 HH:mm 执行的任务
        public static int CreateWeekly(string dayOfWeek, string time, string action, out string output)
        {
            string tr = "\"" + ShutdownUtil.GetActionCommand(action) + "\"";
            string args = "/create /tn " + TaskName + " /tr " + tr
                + " /sc weekly /d " + ToSchtasksDay(dayOfWeek) + " /st " + time + " /f";
            return ShutdownUtil.RunExe(Schtasks, args, out output);
        }

        // 一次性计划任务名（非重复关机/重启用，与重复计划任务 ShutdownTimer 区分）
        public const string TaskNameOnce = "ShutdownTimerOnce";

        // 创建一次性计划任务（非重复关机/重启：到点立即执行 shutdown /s /t 0）。
        // 不用 shutdown /t 系统倒计时——Win11 会弹"即将注销你的登录"固定误导文案，
        // 任何程序都改不了；计划任务到点立即执行则完全不弹系统倒计时通知
        public static int CreateOnce(string time, string action, out string output)
        {
            string tr = "\"" + ShutdownUtil.GetActionCommand(action) + "\"";
            string args = "/create /tn " + TaskNameOnce + " /tr " + tr
                + " /sc once /st " + time + " /f";
            return ShutdownUtil.RunExe(Schtasks, args, out output);
        }

        // 删除一次性计划任务
        public static int DeleteOnce(out string output)
        {
            return ShutdownUtil.RunExe(Schtasks, "/delete /tn " + TaskNameOnce + " /f", out output);
        }

        // 删除任务
        public static int Delete(out string output)
        {
            return ShutdownUtil.RunExe(Schtasks, "/delete /tn " + TaskName + " /f", out output);
        }

        // 任务是否存在（query 退出码 0 = 存在）
        public static bool Exists()
        {
            string output;
            int code = ShutdownUtil.RunExe(Schtasks, "/query /tn " + TaskName, out output);
            return code == 0;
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

        // 注销/睡眠由程序到点触发，防重复
        private bool _localActionFired;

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

            // 到点处理：非重复的注销/睡眠 → 程序触发一次后清空；
            // 非重复的关机/重启 → 由一次性计划任务执行（程序不干预，避免系统"注销"误导文案）；
            // 重复计划（daily/weekly）→ 由 Windows 计划任务托管，无需程序干预
            if (target.HasValue && target.Value <= DateTime.Now)
            {
                string action = State.ReadAction();

                if (!_localActionFired && !ShutdownUtil.SupportsDelay(action))
                {
                    // 注销/睡眠（非重复）：程序触发一次后清空。
                    // 重复计划（daily/weekly）已由 Windows 计划任务托管，无需程序干预。
                    _localActionFired = true;
                    string outText;
                    string actionName = ShutdownUtil.GetActionName(action);
                    ShutdownUtil.Run(ShutdownUtil.GetActionArg(action), out outText);
                    State.Clear();
                    Log.Write("executed", actionName + "（程序触发）");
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
                lblStatusSub.Text = actionName + "（" + GetRepeatName(repeat) + "重复，系统计划任务）";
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
            string dayOfWeek = "MON";

            if (repeatPlan)
            {
                // 重复计划：创建 Windows 计划任务，系统级托管，关机重启后照常执行
                dayOfWeek = GetSelectedDayOfWeek();
                string time = target.ToString("HH:mm", CultureInfo.InvariantCulture);
                string outText;
                int code = repeat == "weekly"
                    ? TaskScheduler.CreateWeekly(dayOfWeek, time, action, out outText)
                    : TaskScheduler.CreateDaily(time, action, out outText);
                if (code != 0)
                {
                    MessageBox.Show("创建计划任务失败（错误码 " + code + "）：\n" + outText,
                        "定时关机助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    Log.Write("schedule", "创建计划任务失败 code=" + code + " " + outText);
                    return;
                }
            }
            else if (ShutdownUtil.SupportsDelay(action))
            {
                // 关机/重启（非重复）：创建一次性计划任务，到点立即执行 shutdown /s /t 0，
                // 程序退出后仍生效。不用 shutdown /t 系统倒计时——Win11 会弹
                // "即将注销你的登录"固定误导文案（/s 实际是关机不是注销），
                // 只有计划任务立即执行才能彻底规避系统通知
                string outText;
                string time = target.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                int code = TaskScheduler.CreateOnce(time, action, out outText);
                if (code != 0)
                {
                    MessageBox.Show("创建计划任务失败（错误码 " + code + "）：\n" + outText,
                        "定时关机助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    Log.Write("schedule", "创建计划任务失败 code=" + code + " " + outText);
                    return;
                }
            }
            else
            {
                // 注销/睡眠（非重复）：shutdown 不支持延迟，记录计划由程序到点触发
                _localActionFired = false;
            }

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

        // 取消当前计划：重复计划删系统计划任务，非重复计划删一次性计划任务。返回是否有计划被取消
        private bool CancelPlan()
        {
            string repeat = State.ReadRepeat();
            string outText;

            if (repeat != "none")
            {
                // 重复计划：删除 Windows 计划任务
                int code = TaskScheduler.Delete(out outText);
                if (code == 0)
                {
                    MessageBox.Show("已取消重复计划（删除计划任务）。", "定时关机助手",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    Log.Write("cancel", "已删除计划任务 " + TaskScheduler.TaskName);
                }
                else
                {
                    MessageBox.Show("删除计划任务失败（错误码 " + code + "）：\n" + outText,
                        "定时关机助手", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    Log.Write("cancel", "删除计划任务失败 code=" + code + " " + outText);
                }
                State.Clear();
                _localActionFired = true;
                _reminderShown = true;
                RefreshStatus();
                return code == 0;
            }

            // 非重复计划：删除一次性计划任务（关机/重启）。注销/睡眠无系统计划，删除会失败 → 提示无计划
            int c2 = TaskScheduler.DeleteOnce(out outText);
            if (c2 == 0)
            {
                MessageBox.Show("已取消定时关机。", "定时关机助手",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                Log.Write("cancel", "已删除一次性计划任务 " + TaskScheduler.TaskNameOnce);
            }
            else
            {
                MessageBox.Show("没有检测到待执行的关机计划。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                Log.Write("cancel", "尝试取消但无计划任务");
            }
            State.Clear();
            _localActionFired = true;
            _reminderShown = true;
            RefreshStatus();
            return c2 == 0;
        }
    }
}
