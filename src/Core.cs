using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Automation;
using Microsoft.Win32;

namespace DoubaoLive
{
    static class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint RegisterWindowMessage(string name);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr FindWindow(string cls, string title);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

        // 第二次双击 exe 时用这条消息把已经跑着的那个窗口叫回来（它可能正缩在托盘里）
        internal static uint ShowMsg = 0;
        internal const string WinTitle = "双机直播助手";

        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); } catch { }

            try { ShowMsg = RegisterWindowMessage("DoubaoLiveAssistant_ShowWindow_v1"); } catch { }

            bool createdNew;
            using (Mutex m = new Mutex(true, "DoubaoLiveAssistant_SingleInstance_v1", out createdNew))
            {
                if (!createdNew)
                {
                    // 已经在跑了：把它的窗口从托盘/最小化里叫回来，再退出自己。
                    // 这样用户重复双击 exe 不会起第二个实例抢 1935 端口。
                    try
                    {
                        IntPtr hw = FindWindow(null, WinTitle);
                        if (hw != IntPtr.Zero && ShowMsg != 0)
                            PostMessage(hw, ShowMsg, IntPtr.Zero, IntPtr.Zero);
                    }
                    catch { }
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }
    }

    static class DpiScale
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetDpiForSystem();

        static float _cached = 0f;

        public static float Factor()
        {
            if (_cached > 0f) return _cached;
            float dpi = 0f;
            try { dpi = GetDpiForSystem(); }
            catch { dpi = 0f; }
            if (dpi < 96f)
            {
                try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX; }
                catch { dpi = 96f; }
            }
            if (dpi < 96f || dpi > 480f) dpi = 96f;
            _cached = dpi / 96f;
            return _cached;
        }
    }

    static class P
    {
        public static readonly string Root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        public static string Ffmpeg { get { return Path.Combine(Root, @"bin\ffmpeg.exe"); } }
        public static string RecDir { get { return Path.Combine(Root, "rec"); } }
        public static string LogDir { get { return Path.Combine(Root, "logs"); } }
        public static string RelayLog { get { return Path.Combine(LogDir, "relay.log"); } }
        public static string PushUrlFile { get { return Path.Combine(Root, "push_url.txt"); } }
        public static string PushTargetFile { get { return Path.Combine(Root, "push_target.txt"); } }
        public static string ManualFile { get { return Path.Combine(Root, "说明.txt"); } }
        public static string VlcExe { get { return Path.Combine(Root, @"player\vlc\vlc.exe"); } }
        public static string MonitorIni { get { return Path.Combine(Root, "monitor.ini"); } }

        // ===== 外部程序路径：不再写死，改为 settings.ini + 自动扫描 =====
        // 这样整个文件夹拷到别的机器，只要点一下「程序路径」指过去就能用。
        public static string SettingsIni { get { return Path.Combine(Root, "settings.ini"); } }

        static string _obs, _mate;
        static bool _obsDone, _mateDone;

        public static string ObsExe
        {
            get
            {
                if (!_obsDone) { _obsDone = true; _obs = ResolveTool("OBS", "obs64.exe", ObsGuesses()); }
                return _obs ?? "";
            }
        }

        public static string ObsDir
        {
            get { string p = ObsExe; return p.Length == 0 ? "" : Path.GetDirectoryName(p); }
        }

        public static string MateExe
        {
            get
            {
                if (!_mateDone) { _mateDone = true; _mate = ResolveTool("Mate", "直播伴侣 Launcher.exe", MateGuesses()); }
                return _mate ?? "";
            }
        }

        // 改完路径要清缓存，否则还是旧的
        public static void ResetToolCache() { _obsDone = false; _mateDone = false; _obs = null; _mate = null; }

        static string ResolveTool(string key, string exeName, IEnumerable<string> guesses)
        {
            string saved = IniRead(key);
            if (saved.Length > 0 && File.Exists(saved)) return saved;
            foreach (string g in guesses)
            {
                try
                {
                    if (File.Exists(g))
                    {
                        IniWrite(key, g);   // 扫到了就记下来，下次不用再扫，也方便手看
                        return g;
                    }
                }
                catch { }
            }
            return "";
        }

        // 常见安装位置：Program Files、各盘 Steam 库、绿色版目录
        static IEnumerable<string> ObsGuesses()
        {
            List<string> list = new List<string>();
            foreach (string d in Drives())
            {
                list.Add(Path.Combine(d, @"Program Files\obs-studio\bin\64bit\obs64.exe"));
                list.Add(Path.Combine(d, @"Program Files (x86)\obs-studio\bin\64bit\obs64.exe"));
                list.Add(Path.Combine(d, @"steam\steamapps\common\OBS Studio\bin\64bit\obs64.exe"));
                list.Add(Path.Combine(d, @"Steam\steamapps\common\OBS Studio\bin\64bit\obs64.exe"));
                list.Add(Path.Combine(d, @"SteamLibrary\steamapps\common\OBS Studio\bin\64bit\obs64.exe"));
                list.Add(Path.Combine(d, @"obs-studio\bin\64bit\obs64.exe"));
            }
            list.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"obs-studio\bin\64bit\obs64.exe"));
            list.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"obs-studio\bin\64bit\obs64.exe"));
            return list;
        }

        static IEnumerable<string> MateGuesses()
        {
            List<string> list = new List<string>();
            foreach (string d in Drives())
            {
                list.Add(Path.Combine(d, @"webcast_mate\直播伴侣 Launcher.exe"));
                list.Add(Path.Combine(d, @"Program Files\webcast_mate\直播伴侣 Launcher.exe"));
                list.Add(Path.Combine(d, @"Program Files (x86)\webcast_mate\直播伴侣 Launcher.exe"));
                list.Add(Path.Combine(d, @"直播伴侣\直播伴侣 Launcher.exe"));
            }
            return list;
        }

        static IEnumerable<string> Drives()
        {
            List<string> list = new List<string>();
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                        // 必须保留结尾的反斜杠，否则 Path.Combine 拼出来是 "D:steam\..."（盘符相对路径）而不是 "D:\steam\..."
                        list.Add(d.RootDirectory.FullName);
                    }
                    catch { }
                }
            }
            catch { }
            return list;
        }

        // 界面「自动检测」按钮用：只扫描、不写配置
        public static string AutoFindObs()
        {
            foreach (string g in ObsGuesses()) { try { if (File.Exists(g)) return g; } catch { } }
            return "";
        }

        public static string AutoFindMate()
        {
            foreach (string g in MateGuesses()) { try { if (File.Exists(g)) return g; } catch { } }
            return "";
        }

        // 配置缓存：界面每秒要读好几个键，以前每秒把 settings.ini 整读 5~6 遍，
        // 持续产生垃圾对象和文件句柄抖动。文件没变就直接用上次解析好的表。
        static Dictionary<string, string> _cfgMap;
        static DateTime _cfgStamp;
        static long _cfgLen;

        static Dictionary<string, string> CfgMap()
        {
            try
            {
                FileInfo fi = new FileInfo(SettingsIni);
                if (!fi.Exists) { _cfgMap = null; return null; }
                if (_cfgMap != null && fi.LastWriteTimeUtc == _cfgStamp && fi.Length == _cfgLen) return _cfgMap;
                Dictionary<string, string> m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in File.ReadAllLines(SettingsIni, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    m[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
                _cfgMap = m; _cfgStamp = fi.LastWriteTimeUtc; _cfgLen = fi.Length;
                return _cfgMap;
            }
            catch { return _cfgMap; }
        }

        public static void InvalidateConfig() { _cfgMap = null; }

        public static string IniRead(string key)
        {
            Dictionary<string, string> m = CfgMap();
            if (m == null) return "";
            string v;
            return m.TryGetValue(key, out v) ? v : "";
        }

        public static void IniWrite(string key, string val)
        {
            try
            {
                List<string> lines = new List<string>();
                bool done = false;
                if (File.Exists(SettingsIni))
                {
                    foreach (string raw in File.ReadAllLines(SettingsIni, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        int i = line.IndexOf('=');
                        if (i > 0 && !line.StartsWith("#") && !line.StartsWith(";")
                            && line.Substring(0, i).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                        {
                            lines.Add(key + " = " + val);
                            done = true;
                        }
                        else lines.Add(raw);
                    }
                }
                else
                {
                    lines.Add("# 双机直播助手 · 外部程序路径");
                    lines.Add("# 换机器后可以在界面点「程序路径」自动改这里，一般不用手改");
                }
                if (!done) lines.Add(key + " = " + val);
                File.WriteAllLines(SettingsIni, lines.ToArray(), Encoding.UTF8);
                _cfgMap = null;   // 写完让下一次读取重新解析
            }
            catch { }
        }

        public const int RelayPort = 1935;
        public const long CapBytes = 10L * 1024L * 1024L * 1024L;
        public const long TinyBytes = 1024L * 1024L;
        public const string StreamKey = "game";
        public const string LanUrl = "udp://@:9000";  // 已停用：9000 广播会拖慢中继
        // 本机监看走 127.0.0.1 单播回环：零丢包，VLC 能稳定建音轨，画面和声音都正常
        // 9000 是局域网广播，本机用它容易被无线丢包打掉音轨（画面有、声音没有）
        public const string LocalUrl = "udp://@:12345";
        // OBS 媒体源专用这一口：VLC 独占 12345，本机再让 OBS 读 12345 会抢不到包；
        // 回头读 rtmp://自机:1935 更糟——1935 是 ffmpeg -listen 1 的单次接受端，
        // 本机 OBS 一插进去就把 A 机的推流挡在门外（表现为虚拟摄像头黑屏）
        // 必须写 0.0.0.0，不能写 @：本机的是 IPv4 单播回环，@ 在这套 ffmpeg 构建里会绑到
        // IPv6 通配口（netstat 显示 :::12346），一个 IPv4 包都收不到，表现就是虚拟摄像头全黑
        public const string VirtualCamUrl = "udp://0.0.0.0:12346";

        // 是否启用虚拟摄像头：1=启用（中继多发一路 12346，OBS 读这一路并输出虚拟摄像机）
        // 0=不启用（直播伴侣改用「窗口采集」抓 VLC 窗口）。默认启用。
        public static bool VirtualCamEnabled
        {
            get
            {
                string v = IniRead("VirtualCam");
                if (v.Length == 0) return true;
                return v == "1";
            }
            set { IniWrite("VirtualCam", value ? "1" : "0"); }
        }

        public static string HostName { get { return Environment.MachineName; } }
        public static string ServerUrl { get { return "rtmp://" + HostName + ":1935/live"; } }

        // SRT 监听口：和 RTMP 的 1935 并列，两种传输方式同一时间只用一种
        public const int SrtPort = 9000;
        // A 端 OBS 的「服务器」就是这一整串，串流密钥留空
        public static string SrtServerUrl { get { return "srt://" + HostName + ":" + SrtPort + "?mode=caller&latency=" + SrtLatencyMs; } }
        public static string SrtServerUrlIp() { return "srt://" + LocalIp() + ":" + SrtPort + "?mode=caller&latency=" + SrtLatencyMs; }
        // 界面「复制地址」按当前传输方式给对应的一串
        public static string PushServerUrl { get { return SrtMode ? SrtServerUrl : ServerUrl; } }

        // 网卡枚举每次都会新建一堆对象，界面每秒要显示一次本机 IP，
        // 30 秒缓存一次就够（换网/重连时最多晚 30 秒显示新地址）
        static DateTime _ipAt = DateTime.MinValue;
        static string _ipVal;

        public static string LocalIp()
        {
            if (_ipVal != null && (DateTime.Now - _ipAt).TotalSeconds < 30) return _ipVal;
            string found = "0.0.0.0";
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        {
                            string s = ua.Address.ToString();
                            if (!s.StartsWith("127.") && !s.StartsWith("169.254.")) { found = s; break; }
                        }
                    }
                    if (found != "0.0.0.0") break;
                }
            }
            catch { }
            _ipVal = found;
            _ipAt = DateTime.Now;
            return _ipVal;
        }

        public static bool PortListening(int port)
        {
            try
            {
                foreach (IPEndPoint ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                    if (ep.Port == port) return true;
            }
            catch { }
            return false;
        }

        // 传输方式：rtmp = A 机推 RTMP 到 1935（默认）；srt = A 机推 SRT 到 9000（抗丢包、可调延迟）
        public static string Transport
        {
            get
            {
                string v = IniRead("Transport");
                if (string.IsNullOrEmpty(v)) return "rtmp";
                v = v.Trim().ToLowerInvariant();
                return v == "srt" ? "srt" : "rtmp";
            }
            set { IniWrite("Transport", value == "srt" ? "srt" : "rtmp"); }
        }

        public static bool SrtMode { get { return Transport == "srt"; } }

        // SRT 缓冲延迟（毫秒）。太小遇到抖动就花屏，太大直播延迟高。200 ms 是直播常见折中
        public static int SrtLatencyMs
        {
            get
            {
                int v = 0;
                if (int.TryParse(IniRead("SrtLatency"), out v) && v >= 20 && v <= 4000) return v;
                return 200;
            }
            set { IniWrite("SrtLatency", value.ToString()); }
        }

        // 平台直推的本地喂流口：中继只负责把流丢到这个回环口，真正的平台推流由独立进程去做，
        // 这样平台侧上传慢、断线重连都不会反压中继（否则录像、监看一起掉帧）
        public const int PushFeedPort = 12347;

        // 端口空闲检测（TCP/UDP 都适用）：能绑上就是空闲
        public static bool PortFree(int port, bool udp)
        {
            try
            {
                if (udp)
                {
                    using (System.Net.Sockets.UdpClient u = new System.Net.Sockets.UdpClient())
                    {
                        u.Client.SetSocketOption(System.Net.Sockets.SocketOptionLevel.Socket, System.Net.Sockets.SocketOptionName.ReuseAddress, false);
                        u.Client.Bind(new IPEndPoint(IPAddress.Any, port));
                    }
                }
                else
                {
                    System.Net.Sockets.TcpListener t = new System.Net.Sockets.TcpListener(IPAddress.Any, port);
                    t.Start();
                    t.Stop();
                }
                return true;
            }
            catch { return false; }
        }

        // 界面每秒要判断一次「有没有平台推流地址」，push_url.txt 基本不变，按修改时间缓存
        static DateTime _pushAt = DateTime.MinValue;
        static long _pushLen = -1;
        static string _pushVal = "";

        public static string ReadPushUrl()
        {
            try
            {
                FileInfo fi = new FileInfo(PushUrlFile);
                if (!fi.Exists) { _pushVal = ""; _pushAt = DateTime.MinValue; _pushLen = -1; return ""; }
                if (_pushAt != DateTime.MinValue && fi.LastWriteTimeUtc == _pushAt && fi.Length == _pushLen)
                    return _pushVal;
                string url = "";
                foreach (string raw in File.ReadAllLines(PushUrlFile))
                {
                    string line = raw.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("#")) continue;
                    url = line;
                    break;
                }
                _pushVal = url;
                _pushAt = fi.LastWriteTimeUtc;
                _pushLen = fi.Length;
                return url;
            }
            catch { }
            return _pushVal;
        }

        public static void WritePushUrl(string url)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# 平台推流地址（含串流密钥）。抖音不用填，走直播伴侣。");
                sb.AppendLine("# 以 # 开头是注释；粘贴时不要带引号、不要留空格。");
                if (!string.IsNullOrEmpty(url)) sb.AppendLine(url.Trim());
                File.WriteAllText(PushUrlFile, sb.ToString(), new UTF8Encoding(true));
                _pushAt = DateTime.MinValue; _pushLen = -1; _pushVal = "";   // 下次读取重新解析
            }
            catch { }
        }

        public static void PublishTarget()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                if (SrtMode)
                {
                    sb.AppendLine("MODE   : SRT (listener " + SrtPort + ", latency " + SrtLatencyMs + "ms)");
                    sb.AppendLine("SERVER : " + SrtServerUrl);
                    sb.AppendLine("IPALT  : " + SrtServerUrlIp());
                    sb.AppendLine("KEY    : (SRT 不用填，留空)");
                }
                else
                {
                    sb.AppendLine("MODE   : RTMP");
                    sb.AppendLine("SERVER : " + ServerUrl);
                    sb.AppendLine("IPALT  : rtmp://" + LocalIp() + ":1935/live");
                    sb.AppendLine("KEY    : " + StreamKey);
                }
                sb.AppendLine("UPDATED: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                File.WriteAllText(PushTargetFile, sb.ToString(), Encoding.ASCII);
            }
            catch { }
        }

        public static long RecBytes()
        {
            if ((DateTime.Now - _recAt).TotalSeconds < 2) return _recVal;
            _recAt = DateTime.Now;
            long total = 0;
            try
            {
                if (!Directory.Exists(RecDir)) return _recVal;
                foreach (FileInfo f in new DirectoryInfo(RecDir).GetFiles("*.flv")) total += f.Length;
                _recVal = total;
            }
            catch { }
            return _recVal;
        }

        static DateTime _recAt = DateTime.MinValue;
        static long _recVal;

        // 由本机 IP 推断 /24 广播地址，换网段也不用改程序
        public static string BroadcastIp()
        {
            string ip = LocalIp();
            string[] parts = ip.Split('.');
            if (parts.Length == 4) return parts[0] + "." + parts[1] + "." + parts[2] + ".255";
            return "255.255.255.255";
        }
    }

    class Theme
    {
        public Color Bg, Card, Border, Text, Sub, Accent, OnAccent, Ok, Warn, Bad, LogBg, LogText, Hover;

        public static bool IsLight()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AppsUseLightTheme");
                        if (v is int) return ((int)v) != 0;
                    }
                }
            }
            catch { }
            return true;
        }

        public static Theme Create()
        {
            if (IsLight())
            {
                return new Theme
                {
                    Bg = Color.FromArgb(244, 245, 247),
                    Card = Color.FromArgb(255, 255, 255),
                    Border = Color.FromArgb(223, 226, 231),
                    Text = Color.FromArgb(24, 26, 30),
                    Sub = Color.FromArgb(106, 111, 120),
                    Accent = Color.FromArgb(43, 106, 233),
                    OnAccent = Color.White,
                    Ok = Color.FromArgb(22, 145, 82),
                    Warn = Color.FromArgb(190, 118, 8),
                    Bad = Color.FromArgb(198, 56, 56),
                    LogBg = Color.FromArgb(250, 250, 252),
                    LogText = Color.FromArgb(58, 61, 67),
                    Hover = Color.FromArgb(236, 239, 244)
                };
            }
            return new Theme
            {
                Bg = Color.FromArgb(29, 30, 33),
                Card = Color.FromArgb(42, 44, 48),
                Border = Color.FromArgb(60, 63, 69),
                Text = Color.FromArgb(236, 237, 239),
                Sub = Color.FromArgb(158, 163, 170),
                Accent = Color.FromArgb(92, 156, 255),
                OnAccent = Color.FromArgb(14, 16, 20),
                Ok = Color.FromArgb(84, 201, 133),
                Warn = Color.FromArgb(232, 172, 74),
                Bad = Color.FromArgb(240, 110, 110),
                LogBg = Color.FromArgb(23, 24, 27),
                LogText = Color.FromArgb(198, 202, 208),
                Hover = Color.FromArgb(54, 57, 62)
            };
        }
    }

    static class Obs
    {
        static DateTime _vcAt = DateTime.MinValue;
        static bool _vcVal;
        static DateTime _procAt = DateTime.MinValue;
        static bool _procVal;

        // 上次 OBS 没正常退出时，它启动会先弹「检测到 OBS Studio 崩溃，是否以安全模式运行」，
        // 卡这个框期间场景不加载、虚拟摄像头只出 OBS 占位图。这里替用户点「以正常模式运行」。
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

        static DateTime _healAt = DateTime.MinValue;
        static DateTime _watchUntil = DateTime.MinValue;

        // 崩溃提示框只在 OBS 刚启动那几十秒可能出现。
        // 以前是「只要 OBS 在跑就每 2 秒用 UI Automation 把全桌面窗口扫一遍」，
        // 这种轮询会不断创建 UIA/COM 对象，长时间挂着就是内存缓慢上涨的来源之一。
        // 现在改成：点「启动 OBS」后开一个 45 秒的观察窗，窗口外完全不碰 UIA。
        public static void BeginStartupWatch() { _watchUntil = DateTime.Now.AddSeconds(45); }

        public static void AutoHeal()
        {
            if (DateTime.Now > _watchUntil) return;
            if ((DateTime.Now - _healAt).TotalSeconds < 2) return;
            _healAt = DateTime.Now;
            DismissCrashDialog();
        }

        // 先用 EnumWindows 看标题（几十微秒），确实有「崩溃 / Crashed」窗口才走 UIA 找按钮
        static bool CrashDialogPresent()
        {
            bool found = false;
            try
            {
                EnumWindows(delegate (IntPtr h, IntPtr l)
                {
                    StringBuilder sb = new StringBuilder(256);
                    if (GetWindowText(h, sb, sb.Capacity) > 0)
                    {
                        string t = sb.ToString();
                        if (t.IndexOf("崩溃", StringComparison.Ordinal) >= 0
                            || t.IndexOf("Crashed", StringComparison.OrdinalIgnoreCase) >= 0)
                        { found = true; return false; }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        public static bool DismissCrashDialog()
        {
            if (!CrashDialogPresent()) return false;
            bool clicked = false;
            try
            {
                // OBS 是 Qt 界面，按钮不是原生 HWND，BM_CLICK 点不动；只能走 UI Automation
                AutomationElement root = AutomationElement.RootElement;
                if (root == null) return false;
                AutomationElementCollection wins = root.FindAll(TreeScope.Children,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window));
                foreach (AutomationElement w in wins)
                {
                    string title = "";
                    try { title = w.Current.Name; } catch { continue; }
                    if (title.IndexOf("崩溃", StringComparison.Ordinal) < 0
                        && title.IndexOf("Crashed", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    AutomationElementCollection btns = w.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                    foreach (AutomationElement b in btns)
                    {
                        string name = "";
                        try { name = b.Current.Name; } catch { continue; }
                        if (name.IndexOf("正常模式", StringComparison.Ordinal) < 0) continue;
                        try
                        {
                            object pat;
                            if (b.TryGetCurrentPattern(InvokePattern.Pattern, out pat))
                            {
                                ((InvokePattern)pat).Invoke();
                                clicked = true;
                                break;
                            }
                        }
                        catch { }
                    }
                    if (clicked) break;
                }
            }
            catch { }
            return clicked;
        }

        public static bool Running()
        {
            if ((DateTime.Now - _procAt).TotalMilliseconds < 2000) return _procVal;
            _procAt = DateTime.Now;
            Process[] ps = null;
            try
            {
                ps = Process.GetProcessesByName("obs64");
                _procVal = ps.Length > 0;
            }
            catch { _procVal = false; }
            finally
            {
                // GetProcessesByName 返回的 Process 对象各自带一个进程句柄，
                // 不释放就每秒漏一个，句柄数会一直往上爬（以前就是 570 多个只增不减）
                if (ps != null)
                    foreach (Process x in ps) { try { x.Dispose(); } catch { } }
            }
            return _procVal;
        }

        static string _vcFile;
        static long _vcLen = -1;
        static DateTime _vcScanAt = DateTime.MinValue;

        public static bool VirtualCamOn()
        {
            // 界面一秒刷一次；1.2 秒内直接复用，减少日志文件反复打开
            if ((DateTime.Now - _vcAt).TotalMilliseconds < 1200) return _vcVal;
            _vcAt = DateTime.Now;
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"obs-studio\logs");
                if (!Directory.Exists(dir)) { _vcVal = false; return false; }
                FileInfo latest = null;
                foreach (FileInfo f in new DirectoryInfo(dir).GetFiles("*.txt"))
                    if (latest == null || f.LastWriteTimeUtc > latest.LastWriteTimeUtc) latest = f;
                if (latest == null) { _vcVal = false; return false; }

                // 日志没写新内容就沿用上次判断（OBS 一场直播的日志可能几百 KB，
                // 以前每 1.5 秒整读一遍，是纯粹的重复分配）
                if (_vcFile == latest.FullName && _vcLen == latest.Length) return _vcVal;
                // 日志随时在长（OBS 每隔几秒写一行），别一变化就重读；最多 3 秒读一次尾部
                if ((DateTime.Now - _vcScanAt).TotalSeconds < 3) return _vcVal;
                _vcScanAt = DateTime.Now;
                _vcFile = latest.FullName;
                _vcLen = latest.Length;

                // 只从最后 128 KB 开始按行扫：Virtual Camera Start / End 都是追加在末尾的事件。
                // 注意必须逐行读，不能 ReadToEnd 拼成一个大字符串——128 KB 的字符串会直接进
                // 大对象堆（LOH），几秒一次就是持续的堆膨胀，之前正是这么又涨起来的。
                const int tailBytes = 128 * 1024;
                int lastStart = -1, lastEnd = -1, n = 0;
                using (FileStream fs = new FileStream(latest.FullName, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length > tailBytes) fs.Seek(fs.Length - tailBytes, SeekOrigin.Begin);
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (line.IndexOf("Virtual Camera Start", StringComparison.OrdinalIgnoreCase) >= 0) lastStart = n;
                            if (line.IndexOf("Virtual Camera End", StringComparison.OrdinalIgnoreCase) >= 0) lastEnd = n;
                            n++;
                        }
                    }
                }
                _vcVal = lastStart >= 0 && lastStart > lastEnd;
                return _vcVal;
            }
            catch { return _vcVal; }
        }

        // 当前 OBS 场景集合的文件路径（读 user.ini 的 SceneCollectionFile，换过名字也能找对）
        public static string SceneFilePath()
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obs-studio");
                string name = "";
                string ini = Path.Combine(dir, "user.ini");
                if (File.Exists(ini))
                    foreach (string raw in File.ReadAllLines(ini, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        int i = line.IndexOf('=');
                        if (i > 0 && line.Substring(0, i).Trim().Equals(
                                "SceneCollectionFile", StringComparison.OrdinalIgnoreCase))
                            name = line.Substring(i + 1).Trim();
                    }
                if (name.Length == 0) name = "双机直播B.json";
                string p = Path.Combine(dir, @"basic\scenes\", name);
                return File.Exists(p) ? p : "";
            }
            catch { return ""; }
        }

        // 把场景里的媒体源「中继画面」改成本机的 12346 这一路，并打开激活即重连。
        // 必须在 OBS 关闭时改，OBS 退出时会把内存里的场景重新写盘，覆盖掉手改的内容。
        public static bool PointSceneToVirtualCam(out string error)
        {
            error = "";
            string p = SceneFilePath();
            if (p.Length == 0) { error = "找不到 OBS 场景文件（%APPDATA%\\obs-studio\\basic\\scenes）"; return false; }
            try
            {
                string text = File.ReadAllText(p, Encoding.UTF8);
                string bak = p + ".bak";
                if (!File.Exists(bak)) File.Copy(p, bak, false);

                bool changed = false;
                string[] olds =
                {
                    "\"input\": \"rtmp://" + P.HostName + ":1935/live\"",
                    "\"input\": \"udp://@:12345\"",
                    "\"input\": \"udp://127.0.0.1:12345\"",
                    "\"input\": \"udp://@:12346\"",
                    "\"input\": \"udp://127.0.0.1:12346\""
                };
                foreach (string old in olds)
                {
                    if (text.IndexOf(old, StringComparison.Ordinal) >= 0)
                    {
                        text = text.Replace(old, "\"input\": \"" + P.VirtualCamUrl + "\"");
                        changed = true;
                    }
                }
                if (text.IndexOf("\"input\": \"" + P.VirtualCamUrl + "\"", StringComparison.Ordinal) < 0)
                {
                    error = "场景里没有找到可改的媒体源（「中继画面」可能被删了或改了名）";
                    return false;
                }
                if (text.IndexOf("\"restart_on_activate\": false", StringComparison.Ordinal) >= 0)
                {
                    text = text.Replace("\"restart_on_activate\": false", "\"restart_on_activate\": true");
                    changed = true;
                }
                // 媒体源必须关掉硬件解码：B 机（Ultra5 + Arc 核显）开着硬解时，
                // OBS 私有内存会以约 3.6 MB/分钟一直涨（1 小时 200 MB 以上，全程不断流也会涨）；
                // 改成软件解码后内存稳定在 400 MB 左右不再上涨，CPU 只占单核 38%（整机约 2%），
                // 1080p60 这一档完全够用。
                if (text.IndexOf("\"hw_decode\": true", StringComparison.Ordinal) >= 0)
                {
                    text = text.Replace("\"hw_decode\": true", "\"hw_decode\": false");
                    changed = true;
                }
                if (changed) File.WriteAllText(p, text, new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
    }

    class RelayEngine
    {
        Process _proc;
        bool _want;
        readonly object _lock = new object();

        public DateTime StartedAt = DateTime.MinValue;
        public double Fps;
        public double Kbps;
        public DateTime LastFrame = DateTime.MinValue;
        public bool InputConnected;
        public string LastError = "";

        public event Action<string> LogLine;

        public bool Running
        {
            get
            {
                Process p = _proc;
                try { return p != null && !p.HasExited; }
                catch { return false; }
            }
        }

        public bool Streaming
        {
            get { return Running && (DateTime.Now - LastFrame).TotalSeconds < 3.0; }
        }

        public string ModeText
        {
            get
            {
                string t = P.SrtMode ? "SRT" : "RTMP";
                return string.IsNullOrEmpty(P.ReadPushUrl()) ? ("本地录像 · " + t) : ("录像 + 平台直推 · " + t);
            }
        }

        // 日志常开一个写入器：以前每来一行（ffmpeg 每秒一行统计）就打开/关闭一次文件，
        // 句柄和缓冲区每秒抖动一次。轮转到 16 MB 时关掉重开。
        FileStream _logFs;
        StreamWriter _logSw;
        readonly object _logLock = new object();

        void OpenLog()
        {
            Directory.CreateDirectory(P.LogDir);
            _logFs = new FileStream(P.RelayLog, FileMode.Append, FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete);
            _logSw = new StreamWriter(_logFs, new UTF8Encoding(false));
            _logSw.AutoFlush = true;
        }

        void CloseLog()
        {
            try { if (_logSw != null) _logSw.Flush(); } catch { }
            try { if (_logSw != null) _logSw.Dispose(); } catch { }
            _logSw = null;
            _logFs = null;
        }

        void Emit(string text, bool stamp)
        {
            string line = stamp ? ("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text) : text;
            lock (_logLock)
            {
                try
                {
                    if (_logSw == null) OpenLog();
                    else if (_logFs.Length > 16L * 1024L * 1024L)
                    {
                        CloseLog();
                        RollLogIfBig();
                        OpenLog();
                    }
                    _logSw.WriteLine(line);
                }
                catch { try { CloseLog(); } catch { } }
            }
            Action<string> h = LogLine;
            if (h != null) { try { h(line); } catch { } }
        }

        public void Note(string text) { Emit(text, true); }

        void RollLogIfBig()
        {
            try
            {
                FileInfo fi = new FileInfo(P.RelayLog);
                if (fi.Exists && fi.Length > 16L * 1024L * 1024L)
                {
                    string bak = P.RelayLog + ".1";
                    if (File.Exists(bak)) File.Delete(bak);
                    File.Move(P.RelayLog, bak);
                }
            }
            catch { }
        }

        void CleanupTiny()
        {
            try
            {
                if (!Directory.Exists(P.RecDir)) return;
                foreach (FileInfo f in new DirectoryInfo(P.RecDir).GetFiles("relay_*.flv"))
                {
                    try { if (f.Length < P.TinyBytes) f.Delete(); }
                    catch { }
                }
            }
            catch { }
        }

        public bool Start(out string error)
        {
            error = null;
            lock (_lock)
            {
                if (Running) return true;
                if (!File.Exists(P.Ffmpeg))
                {
                    error = "程序目录不完整：找不到 bin\\ffmpeg.exe。请把整个「双机直播」文件夹一起拷贝。";
                    return false;
                }
                if (P.SrtMode)
                {
                    if (!P.PortFree(P.SrtPort, true) || P.PortListening(P.SrtPort))
                    {
                        error = "9000 端口已被占用（多半是上次残留的 ffmpeg.exe），结束它或重启电脑后再试。";
                        return false;
                    }
                }
                else if (P.PortListening(P.RelayPort))
                {
                    error = "1935 端口已被别的程序占用（多半是上次残留的 ffmpeg.exe）。"
                          + "请在任务管理器里结束 ffmpeg.exe 后再试，或重启电脑。";
                    return false;
                }

                Directory.CreateDirectory(P.RecDir);
                Directory.CreateDirectory(P.LogDir);
                RollLogIfBig();
                CleanupTiny();
                P.PublishTarget();

                _want = true;
                try
                {
                    StartProcess();
                    return true;
                }
                catch (Exception ex)
                {
                    _want = false;
                    error = "启动 ffmpeg 失败：" + ex.Message;
                    return false;
                }
            }
        }

        void StartProcess()
        {
            string url = P.ReadPushUrl();
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");

            // 平台推流先起：它绑 12347 等流，中继起来后往这里丢包。
            // 拆成独立进程的原因：平台推流是 TCP，上传带宽不够时会阻塞写 socket，
            // 以前放在中继同一个进程里，会把共享的 muxer 一起卡住 —— 表现就是
            // 「一加平台直推，录像和监看一起掉帧」。走本机 UDP 中转后，
            // 平台侧再慢也只是它自己丢包，不会反压到中继。
            if (url.Length > 0) StartPusher(url);

            StringBuilder a = new StringBuilder();
            a.Append("-hide_banner -nostdin -loglevel info ");
            if (P.SrtMode)
                a.Append("-i \"srt://0.0.0.0:" + P.SrtPort
                       + "?mode=listener&latency=" + P.SrtLatencyMs + "\" ");
            else
                a.Append("-listen 1 -i \"rtmp://0.0.0.0:1935/live/game\" ");

            // 录像始终保留：以前一旦填了平台地址就只推不录，平台侧断了什么都没有
            a.Append("-c copy -f flv \"" + Path.Combine(P.RecDir, "relay_" + stamp + ".flv") + "\" ");
            // 本机回环只发 12345（VLC 监看）。虚拟摄像头启用时再加一路 12346 给 OBS 媒体源，
            // 两路都在本机回环上，不往外发广播/多播——向外发才会反压接收、逼 A 端丢帧。
            a.Append("-c copy -f mpegts \"udp://127.0.0.1:12345?pkt_size=1316\"");
            if (P.VirtualCamEnabled)
                a.Append(" -c copy -f mpegts \"udp://127.0.0.1:12346?pkt_size=1316\"");
            if (url.Length > 0)
                a.Append(" -c copy -f mpegts \"udp://127.0.0.1:" + P.PushFeedPort + "?pkt_size=1316\"");

            ProcessStartInfo si = new ProcessStartInfo(P.Ffmpeg, a.ToString());
            si.UseShellExecute = false;
            si.CreateNoWindow = true;
            si.RedirectStandardInput = true;
            si.RedirectStandardError = true;
            si.RedirectStandardOutput = true;
            si.WorkingDirectory = P.Root;
            si.StandardErrorEncoding = Encoding.UTF8;
            si.StandardOutputEncoding = Encoding.UTF8;

            Process p = new Process();
            p.StartInfo = si;
            p.EnableRaisingEvents = true;
            p.Exited += OnExited;
            p.ErrorDataReceived += OnData;
            p.OutputDataReceived += OnData;
            p.Start();
            p.BeginErrorReadLine();
            p.BeginOutputReadLine();

            _proc = p;
            StartedAt = DateTime.Now;
            Fps = 0; Kbps = 0;
            LastFrame = DateTime.MinValue;
            InputConnected = false;
            LastError = "";

            Emit("中继已启动（" + ModeText + "模式，PID " + p.Id + "），"
               + (P.SrtMode ? ("SRT 监听 " + P.SrtPort + "，延迟 " + P.SrtLatencyMs + " ms")
                            : "监听 1935")
               + "，本机监看就绪", true);
        }

        // ---- 平台直推：独立进程，读本机 12347，转成 FLV 推平台，断了自动重连 ----
        Process _push;
        bool _pushWant;
        bool _pushWatch;   // 守护线程只允许有一个，否则每次启动中继都会多开一个

        void StartPusher(string url)
        {
            lock (_lock)
            {
                _pushWant = true;
                StartPushProc(url);
                if (_pushWatch) return;
                _pushWatch = true;
            }
            Thread t = new Thread(delegate ()
            {
                while (true)
                {
                    Thread.Sleep(2000);
                    bool want, alive;
                    lock (_lock)
                    {
                        want = _pushWant;
                        alive = _push != null && !SafeHasExited(_push);
                    }
                    if (!want)
                    {
                        lock (_lock) { _pushWatch = false; }
                        return;
                    }
                    if (!alive)
                    {
                        try { StartPushProc(P.ReadPushUrl()); } catch { }
                    }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        static bool SafeHasExited(Process p)
        {
            try { return p.HasExited; }
            catch { return true; }
        }

        void StartPushProc(string url)
        {
            lock (_lock)
            {
                if (_push != null) { try { if (!_push.HasExited) _push.Kill(); } catch { } _push = null; }

                string args = "-hide_banner -nostdin -loglevel warning "
                    + "-fflags +genpts+nobuffer "
                    + "-i \"udp://127.0.0.1:" + P.PushFeedPort
                    + "?fifo_size=1000000&overrun_nonfatal=1&buffer_size=65536\" "
                    + "-c copy -f flv -flvflags no_duration_filesize \"" + url + "\"";

                ProcessStartInfo si = new ProcessStartInfo(P.Ffmpeg, args);
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardInput = true;
                si.RedirectStandardError = true;
                si.RedirectStandardOutput = true;
                si.WorkingDirectory = P.Root;
                si.StandardErrorEncoding = Encoding.UTF8;

                Process p = new Process();
                p.StartInfo = si;
                p.EnableRaisingEvents = true;
                p.ErrorDataReceived += delegate (object s, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    Emit("[平台推流] " + e.Data, false);
                };
                p.Start();
                p.BeginErrorReadLine();
                p.BeginOutputReadLine();
                _push = p;
            }
            Emit("平台推流进程已启动（读本机 " + P.PushFeedPort + "，推 " + MaskUrl(url) + "）", true);
        }

        static string MaskUrl(string url)
        {
            try
            {
                int q = url.IndexOf('?');
                if (q > 0) url = url.Substring(0, q);
                int slash = url.LastIndexOf('/');
                if (slash > 8) return url.Substring(0, slash + 1) + "***";
            }
            catch { }
            return url;
        }

        void StopPusher()
        {
            lock (_lock)
            {
                _pushWant = false;
                Process p = _push;
                _push = null;
                if (p != null) { try { if (!p.HasExited) p.Kill(); } catch { } }
            }
        }

        void OnData(object sender, DataReceivedEventArgs e)
        {
            if (e.Data == null) return;
            string line = e.Data;

            if (line.IndexOf("Input #0", StringComparison.Ordinal) >= 0) InputConnected = true;
            if (line.IndexOf("Error opening input", StringComparison.Ordinal) >= 0 ||
                line.IndexOf("Cannot open connection", StringComparison.Ordinal) >= 0)
                LastError = "推流端连接异常：" + line.Trim();

            Match m = Regex.Match(line,
                @"frame=\s*(\d+)\s+fps=\s*([0-9.]+).*?bitrate=\s*([0-9.]+)kbits/s");
            if (m.Success)
            {
                double f, k;
                if (double.TryParse(m.Groups[2].Value, out f)) Fps = f;
                if (double.TryParse(m.Groups[3].Value, out k)) Kbps = k;
                LastFrame = DateTime.Now;
                InputConnected = true;
                LastError = "";
            }
            Emit(line, false);
        }

        void OnExited(object sender, EventArgs e)
        {
            _proc = null;
            Fps = 0; Kbps = 0; LastFrame = DateTime.MinValue; InputConnected = false;
            bool want;
            lock (_lock) { want = _want; }
            if (!want) return;
            Emit("ffmpeg 退出（或无输入被关闭），3 秒后自动重启", true);
            Thread t = new Thread(delegate ()
            {
                for (int i = 0; i < 6; i++) { Thread.Sleep(500); }
                bool stillWant;
                lock (_lock) { stillWant = _want; }
                if (stillWant)
                {
                    try { lock (_lock) { if (!Running) StartProcess(); } }
                    catch (Exception ex) { LastError = "自动重启失败：" + ex.Message; }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        public void Stop()
        {
            StopPusher();
            lock (_lock)
            {
                _want = false;
                Process p = _proc;
                _proc = null;
                if (p != null)
                {
                    try { if (!p.HasExited) p.Kill(); } catch { }
                }
                Fps = 0; Kbps = 0; LastFrame = DateTime.MinValue; InputConnected = false;
            }
            // 等端口真正释放，避免刚停就点启动被"端口占用"挡住
            for (int i = 0; i < 20; i++)
            {
                if (!P.PortListening(P.RelayPort) && (P.SrtMode ? P.PortFree(P.SrtPort, true) : true)) break;
                Thread.Sleep(200);
            }
            Emit("已手动停止中继", true);
            // 停掉后把日志写入器关掉：下次启动要做 16 MB 轮转，文件被自己占着会挪不动
            lock (_logLock) { CloseLog(); }
        }

        public string CleanupRec()
        {
            try
            {
                if (!Directory.Exists(P.RecDir)) return null;
                List<FileInfo> files = new DirectoryInfo(P.RecDir).GetFiles("relay_*.flv")
                    .OrderBy(delegate (FileInfo f) { return f.LastWriteTimeUtc; }).ToList();
                if (files.Count <= 1) return null;
                long total = 0;
                foreach (FileInfo f in files) total += f.Length;
                string removed = null;
                while (total > P.CapBytes && files.Count > 1)
                {
                    FileInfo old = files[0];
                    long len = old.Length;
                    try { old.Delete(); }
                    catch { break; }
                    files.RemoveAt(0);
                    total -= len;
                    removed = old.Name;
                    Emit("录像超过 10GB，已删除最旧文件 " + old.Name, true);
                }
                return removed;
            }
            catch { return null; }
        }
    }

    class InputDialog : Form
    {
        TextBox _box;

        public static string Prompt(string title, string label, string initial)
        {
            using (InputDialog d = new InputDialog())
            {
                float sc = DpiScale.Factor();
                if (sc < 0.7f || sc > 5f) sc = 1f;
                Func<int, int> S = delegate (int v) { return (int)Math.Round(v * sc); };

                d.Text = title;
                d.ClientSize = new Size(S(600), S(200));
                d.FormBorderStyle = FormBorderStyle.FixedDialog;
                d.StartPosition = FormStartPosition.CenterScreen;
                d.MaximizeBox = false;
                d.MinimizeBox = false;
                d.Font = new Font("Microsoft YaHei UI", 9F);

                Theme th = Theme.Create();
                d.BackColor = th.Bg;

                Label lb = new Label();
                lb.Text = label;
                lb.SetBounds(S(18), S(16), S(564), S(48));
                lb.ForeColor = th.Text;
                d.Controls.Add(lb);

                d._box = new TextBox();
                d._box.SetBounds(S(18), S(72), S(564), S(28));
                d._box.Text = initial ?? "";
                d._box.BackColor = th.Card;
                d._box.ForeColor = th.Text;
                d._box.BorderStyle = BorderStyle.FixedSingle;
                d.Controls.Add(d._box);

                Button ok = new Button();
                ok.Text = "保存";
                ok.SetBounds(S(384), S(120), S(96), S(34));
                ok.FlatStyle = FlatStyle.Flat;
                ok.FlatAppearance.BorderColor = th.Border;
                ok.BackColor = th.Accent;
                ok.ForeColor = th.OnAccent;
                ok.DialogResult = DialogResult.OK;
                d.Controls.Add(ok);

                Button cancel = new Button();
                cancel.Text = "取消";
                cancel.SetBounds(S(488), S(120), S(96), S(34));
                cancel.FlatStyle = FlatStyle.Flat;
                cancel.FlatAppearance.BorderColor = th.Border;
                cancel.BackColor = th.Card;
                cancel.ForeColor = th.Text;
                cancel.DialogResult = DialogResult.Cancel;
                d.Controls.Add(cancel);

                d.AcceptButton = ok;
                d.CancelButton = cancel;

                return d.ShowDialog() == DialogResult.OK ? d._box.Text.Trim() : null;
            }
        }
    }

    // ================================================================
    // 局域网自动发现（地址自动填写）
    //
    // 角色分工：B（接收端）开一个 UDP 12350 应答器；A（发送端）启动后定时往
    // 广播地址问一句「谁是接收端」，B 收到就把自己当前的地址回给来源端口。
    //
    // 为什么是 A 问、B 答，而不是 B 一直广播：
    //   1) 只有 B 需要「接受入站」，A 只发不收（回包是它自己出站的反向），
    //      Windows 防火墙对已出站映射的回包是放行的，A 那边不用再放规则；
    //   2) 每次问都拿最新状态，B 切了 RTMP/SRT 之后 A 下一次问就是新地址。
    // 报文几十字节、5 秒一次，不碰视频流，对带宽没影响。
    // ================================================================
    class PeerInfo
    {
        public string Host = "";
        public bool Srt;
        public int Latency = 200;
        public string SrtUrl = "";
        public string RtmpUrl = "";
        public string Key = "game";
        public bool RelayRunning;
        public DateTime Seen = DateTime.MinValue;

        public string Server { get { return Srt ? SrtUrl : RtmpUrl; } }
        public string ModeText
        {
            get { return Srt ? ("SRT " + P.SrtPort + "（延迟 " + Latency + " ms）") : ("RTMP " + P.RelayPort); }
        }
    }

    static class PeerBeacon
    {
        public const int Port = 12350;
        // 由主界面每秒同步一次，应答里带上「中继是否在跑」，A 端据此提示
        public static volatile bool RelayRunning;

        static UdpClient _srv;
        static Thread _th;
        static volatile bool _run;
        static PeerInfo _cache;
        static DateTime _cacheAt = DateTime.MinValue;

        // ---------- B 端：应答 ----------
        public static void StartServer()
        {
            if (_srv != null) return;
            try
            {
                UdpClient u = new UdpClient();
                u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                u.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
                u.EnableBroadcast = true;
                u.Client.ReceiveTimeout = 1000;
                _srv = u;
                _run = true;
                _th = new Thread(ServeLoop);
                _th.IsBackground = true;
                _th.Name = "peer-beacon";
                _th.Start();
            }
            catch
            {
                try { if (_srv != null) _srv.Close(); } catch { }
                _srv = null;   // 端口被占/被防火墙拦，静默降级，不弹窗
            }
        }

        public static void StopServer()
        {
            _run = false;
            try { if (_srv != null) _srv.Close(); } catch { }
            _srv = null;
        }

        static void ServeLoop()
        {
            while (_run)
            {
                UdpClient u = _srv;
                if (u == null) break;
                try
                {
                    IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                    byte[] b = u.Receive(ref ep);
                    string req = Encoding.UTF8.GetString(b);
                    if (!req.StartsWith("DPLQ|", StringComparison.Ordinal)) continue;
                    // 自己问自己（同一台机器同时开两份）不回
                    if (req.IndexOf("|" + P.HostName + "|", StringComparison.Ordinal) >= 0) continue;
                    string rep = string.Join("|", new string[] {
                        "DPLA", P.HostName, P.SrtMode ? "srt" : "rtmp", P.SrtLatencyMs.ToString(),
                        P.SrtServerUrl, P.ServerUrl, P.StreamKey, RelayRunning ? "1" : "0"
                    }) + "|";
                    byte[] outb = Encoding.UTF8.GetBytes(rep);
                    u.Send(outb, outb.Length, ep);
                }
                catch { }
            }
        }

        // ---------- A 端：查询 ----------
        public static PeerInfo Query(int waitMs)
        {
            UdpClient q = null;
            try
            {
                q = new UdpClient();
                q.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
                q.EnableBroadcast = true;
                byte[] msg = Encoding.UTF8.GetBytes("DPLQ|" + P.HostName + "|");
                IPEndPoint dst = new IPEndPoint(IPAddress.Broadcast, Port);
                try { q.Send(msg, msg.Length, dst); } catch { }
                // 有些路由/AP 不透 255.255.255.255，再往本网段广播地址补发一次
                try
                {
                    string[] ip = P.LocalIp().Split('.');
                    if (ip.Length == 4)
                        q.Send(msg, msg.Length, new IPEndPoint(
                            IPAddress.Parse(ip[0] + "." + ip[1] + "." + ip[2] + ".255"), Port));
                }
                catch { }

                q.Client.ReceiveTimeout = 250;
                DateTime end = DateTime.Now.AddMilliseconds(Math.Max(300, waitMs));
                while (DateTime.Now < end)
                {
                    try
                    {
                        IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                        byte[] b = q.Receive(ref ep);
                        string rep = Encoding.UTF8.GetString(b);
                        if (!rep.StartsWith("DPLA|", StringComparison.Ordinal)) continue;
                        string[] f = rep.Split('|');
                        if (f.Length < 8) continue;
                        if (f[1] == P.HostName) continue;
                        PeerInfo p = new PeerInfo();
                        p.Host = f[1];
                        p.Srt = f[2] == "srt";
                        int.TryParse(f[3], out p.Latency);
                        p.SrtUrl = f[4];
                        p.RtmpUrl = f[5];
                        p.Key = f[6];
                        p.RelayRunning = f[7] == "1";
                        p.Seen = DateTime.Now;
                        _cache = p; _cacheAt = DateTime.Now;
                        return p;
                    }
                    catch { }
                }
            }
            catch { }
            finally { try { if (q != null) q.Close(); } catch { } }
            return null;
        }

        public static PeerInfo Cached(int maxAgeSec)
        {
            PeerInfo p = _cache;
            if (p == null) return null;
            if ((DateTime.Now - _cacheAt).TotalSeconds > maxAgeSec) return null;
            return p;
        }

        public static void ClearCache() { _cache = null; _cacheAt = DateTime.MinValue; }
    }

    // 选监看用的播放器：内置 VLC 优先，也列出本机已装的其它播放器，或手动指定 exe
    class PlayerPicker : Form
    {
        ComboBox _box;
        float _sc = 1f;

        int S(int v) { return (int)Math.Round(v * _sc); }

        static readonly string[] Known =
        {
            @"player\vlc\vlc.exe",
            @"C:\Program Files\VideoLAN\VLC\vlc.exe",
            @"C:\Program Files (x86)\VideoLAN\VLC\vlc.exe",
            @"C:\Program Files\DAUM\PotPlayer\PotPlayerMini64.exe",
            @"C:\Program Files\PotPlayer\PotPlayerMini64.exe",
            @"C:\Program Files (x86)\PotPlayer\PotPlayerMini64.exe",
            @"C:\Program Files\MPC-HC\mpc-hc64.exe",
            @"C:\Program Files\K-Lite Codec Pack\MPC-HC64\mpc-hc64.exe",
            @"C:\Program Files\KMPlayer 64X\KMPlayer64.exe"
        };

        public PlayerPicker()
        {
            _sc = DpiScale.Factor();
            if (_sc < 0.7f || _sc > 5f) _sc = 1f;

            AutoScaleMode = AutoScaleMode.None;
            Text = "选择监看播放器";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(S(560), S(206));
            Font = new Font("Microsoft YaHei UI", 9F);

            Label t = new Label();
            t.AutoSize = false;
            t.Text = "监看地址 " + P.LocalUrl + "，用哪个播放器打开？";
            t.SetBounds(S(18), S(16), S(520), S(22));
            Controls.Add(t);

            _box = new ComboBox();
            _box.DropDownStyle = ComboBoxStyle.DropDownList;
            _box.SetBounds(S(18), S(48), S(416), S(26));
            Controls.Add(_box);
            Fill();

            Button browse = new Button();
            browse.Text = "浏览…";
            browse.SetBounds(S(444), S(48), S(96), S(28));
            browse.Click += delegate
            {
                using (OpenFileDialog o = new OpenFileDialog())
                {
                    o.Filter = "可执行文件 (*.exe)|*.exe";
                    o.Title = "选择监看用的播放器";
                    if (o.ShowDialog(this) == DialogResult.OK)
                    {
                        if (!_box.Items.Contains(o.FileName)) _box.Items.Add(o.FileName);
                        _box.SelectedItem = o.FileName;
                    }
                }
            };
            Controls.Add(browse);

            Label tip = new Label();
            tip.AutoSize = false;
            tip.Text = "内置 VLC 随程序附带，兼容性最好，不确定就选第一项。选择会记住，下次直接启动。";
            tip.ForeColor = SystemColors.GrayText;
            tip.SetBounds(S(18), S(88), S(520), S(22));
            Controls.Add(tip);

            Button ok = new Button();
            ok.Text = "确定";
            ok.SetBounds(S(340), S(146), S(96), S(32));
            ok.DialogResult = DialogResult.OK;
            ok.Click += delegate { Commit(); };
            Controls.Add(ok);

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.SetBounds(S(444), S(146), S(96), S(32));
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        void Fill()
        {
            string cur = null;
            try { if (File.Exists(P.MonitorIni)) cur = File.ReadAllText(P.MonitorIni, Encoding.UTF8).Trim(); }
            catch { }

            foreach (string rel in Known)
            {
                string full = rel.StartsWith("player") ? Path.Combine(P.Root, rel) : rel;
                if (File.Exists(full) && !_box.Items.Contains(full)) _box.Items.Add(full);
            }
            if (!string.IsNullOrEmpty(cur) && File.Exists(cur) && !_box.Items.Contains(cur)) _box.Items.Add(cur);
            if (_box.Items.Count == 0 && File.Exists(P.VlcExe)) _box.Items.Add(P.VlcExe);

            if (_box.Items.Count > 0)
            {
                int i = 0;
                if (!string.IsNullOrEmpty(cur))
                {
                    int k = _box.Items.IndexOf(cur);
                    if (k >= 0) i = k;
                }
                _box.SelectedIndex = i;
            }
        }

        void Commit()
        {
            string picked = _box.SelectedItem as string;
            if (string.IsNullOrEmpty(picked)) return;
            try { File.WriteAllText(P.MonitorIni, picked, Encoding.UTF8); } catch { }
        }
    }

    // 程序路径设置：OBS / 直播伴侣。换机器就靠这个指过去，不用改源码重编译
    class SettingsDialog : Form
    {
        TextBox _obs, _mate;
        float _sc = 1f;

        int S(int v) { return (int)Math.Round(v * _sc); }

        public SettingsDialog()
        {
            _sc = DpiScale.Factor();
            if (_sc < 0.7f || _sc > 5f) _sc = 1f;

            AutoScaleMode = AutoScaleMode.None;
            Text = "程序路径设置";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(S(660), S(240));
            Font = new Font("Microsoft YaHei UI", 9F);

            Label tip = new Label();
            tip.AutoSize = false;
            tip.Text = "换机器或装在别处时，在这里指过去就行，会记住。\r\n这台机器没装就留空，程序不会崩，只是对应功能用不了。";
            tip.ForeColor = SystemColors.GrayText;
            tip.SetBounds(S(18), S(12), S(624), S(40));
            Controls.Add(tip);

            Label lo = new Label();
            lo.AutoSize = false;
            lo.Text = "OBS";
            lo.SetBounds(S(18), S(62), S(68), S(24));
            Controls.Add(lo);

            _obs = new TextBox();
            _obs.SetBounds(S(90), S(60), S(470), S(26));
            _obs.Text = P.IniRead("OBS");
            Controls.Add(_obs);

            Button bo = new Button();
            bo.Text = "浏览…";
            bo.SetBounds(S(568), S(58), S(74), S(30));
            bo.Click += delegate { BrowseInto(_obs, "选择 obs64.exe"); };
            Controls.Add(bo);

            Label lm = new Label();
            lm.AutoSize = false;
            lm.Text = "直播伴侣";
            lm.SetBounds(S(18), S(102), S(68), S(24));
            Controls.Add(lm);

            _mate = new TextBox();
            _mate.SetBounds(S(90), S(100), S(470), S(26));
            _mate.Text = P.IniRead("Mate");
            Controls.Add(_mate);

            Button bm = new Button();
            bm.Text = "浏览…";
            bm.SetBounds(S(568), S(98), S(74), S(30));
            bm.Click += delegate { BrowseInto(_mate, "选择 直播伴侣 Launcher.exe"); };
            Controls.Add(bm);

            Button auto = new Button();
            auto.Text = "自动检测";
            auto.SetBounds(S(18), S(146), S(110), S(32));
            auto.Click += delegate { AutoDetect(); };
            Controls.Add(auto);

            Button ok = new Button();
            ok.Text = "确定";
            ok.SetBounds(S(444), S(190), S(96), S(32));
            ok.DialogResult = DialogResult.OK;
            ok.Click += delegate { Commit(); };
            Controls.Add(ok);

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.SetBounds(S(548), S(190), S(96), S(32));
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        void BrowseInto(TextBox box, string title)
        {
            using (OpenFileDialog o = new OpenFileDialog())
            {
                o.Filter = "可执行文件 (*.exe)|*.exe";
                o.Title = title;
                try
                {
                    if (!string.IsNullOrEmpty(box.Text) && File.Exists(box.Text))
                        o.InitialDirectory = Path.GetDirectoryName(box.Text);
                }
                catch { }
                if (o.ShowDialog(this) == DialogResult.OK) box.Text = o.FileName;
            }
        }

        void AutoDetect()
        {
            string o = P.AutoFindObs();
            string m = P.AutoFindMate();
            if (o.Length > 0) _obs.Text = o;
            if (m.Length > 0) _mate.Text = m;

            if (o.Length == 0 && m.Length == 0)
                MessageBox.Show(this, "常见位置都没找到，请点「浏览…」手动指定 exe。", "自动检测",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            else
                MessageBox.Show(this,
                    (o.Length > 0 ? "OBS：" + o : "OBS：没找到") + "\r\n" +
                    (m.Length > 0 ? "直播伴侣：" + m : "直播伴侣：没找到"),
                    "自动检测", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void Commit()
        {
            P.IniWrite("OBS", _obs.Text.Trim());
            P.IniWrite("Mate", _mate.Text.Trim());
            P.ResetToolCache();
        }
    }

    // ================================================================
    // ffmpeg 自动安装
    //
    // 换一台电脑、只拷了 exe 的时候，bin 目录里不会有 ffmpeg，中继起不来。
    // 这里让程序自己下载并装好，用户不用去官网找、不用配环境变量。
    // 装的位置就是本程序自己的 bin\ffmpeg.exe，不碰系统任何地方，
    // 删程序目录就等于完全卸载。
    //
    // 下载源怎么选的（本机实测，不是抄来的列表）：
    //   gyan.dev（ffmpeg 官方 Windows 构建站） 113 MB，实测 0.01 MB/s → 要 170 分钟，废弃
    //   GitHub BtbN 构建                       196 MB，连接直接超时，国内基本不可用
    //   淘宝镜像 npm 包（@ffmpeg-installer）    21 MB，实测 16 MB/s → 1.3 秒下完
    // 所以首选淘宝镜像，npm 官方源第二，gyan.dev 只做最后兜底。
    // 这个包里的 ffmpeg 是 2018 年的构建，但本程序只做 -c copy 转封装，
    // 实测 720p/2.8 Mbps 转发正常，够用。
    // ================================================================
    static class FfmpegInstaller
    {
        class Source
        {
            public string Name;
            public string Url;
            public bool Zip;        // true = zip 包，false = tar.gz（npm 包）
            public string SizeText;
            public string Entry;    // 包内要找的成员名
        }

        static readonly Source[] Sources = new Source[]
        {
            new Source {
                Name  = "淘宝镜像（国内最快）",
                Url   = "https://registry.npmmirror.com/@ffmpeg-installer/win32-x64/-/win32-x64-4.1.0.tgz",
                Zip   = false, SizeText = "21 MB", Entry = "ffmpeg.exe" },
            new Source {
                Name  = "npm 官方源",
                Url   = "https://registry.npmjs.org/@ffmpeg-installer/win32-x64/-/win32-x64-4.1.0.tgz",
                Zip   = false, SizeText = "21 MB", Entry = "ffmpeg.exe" },
            new Source {
                Name  = "gyan.dev 官方构建（国内很慢，兜底）",
                Url   = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
                Zip   = true,  SizeText = "114 MB", Entry = "/bin/ffmpeg.exe" }
        };

        public static bool Missing()
        {
            try { return !File.Exists(P.Ffmpeg); }
            catch { return true; }
        }

        // 界面调用这个：弹下载窗口，装好返回 true，失败时 error 里有原因和手动办法
        public static bool Install(IWin32Window owner, out string error)
        {
            bool ok;
            using (DownloadForm d = new DownloadForm())
            {
                d.ShowDialog(owner);
                ok = d.Success;
                error = ok ? "" : d.Error;
            }
            return ok;
        }

        // 干活的部分：下载 → 解出 ffmpeg.exe → 试跑校验 → 换成正式文件名
        internal static bool InstallCore(DownloadForm ui, out string error)
        {
            error = "";
            string binDir = Path.GetDirectoryName(P.Ffmpeg);
            string dlFile = Path.Combine(binDir, "ffmpeg.download");
            string tmpExe = Path.Combine(binDir, "ffmpeg.new.exe");
            StringBuilder fails = new StringBuilder();

            try { Directory.CreateDirectory(binDir); }
            catch (Exception ex) { error = "建不了 bin 目录：" + ex.Message; return false; }

            // 老系统默认可能只开 TLS 1.0，https 会直接握手失败，这里强制 1.2
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; }
            catch { }

            // 取消或出错时统一清场：bin 目录里不能留半个下载包、半个 exe
            Action wipe = delegate
            {
                try { if (File.Exists(tmpExe)) File.Delete(tmpExe); } catch { }
                try { if (File.Exists(dlFile)) File.Delete(dlFile); } catch { }
            };

            foreach (Source s in Sources)
            {
                if (ui.Cancelled) { wipe(); error = "已取消安装。"; return false; }

                try
                {
                    ui.Status = "正在连接 " + s.Name + " …";
                    ui.Percent = 0;
                    ui.Detail = "";
                    Download(s, dlFile, ui);

                    // 下载完到落盘之间用户可能已经点了取消，每跨一步都再确认一次。
                    // 之前只在下载后查一次，结果"解压时才点取消"会被忽略，而且会误报失败。
                    if (ui.Cancelled) { wipe(); error = "已取消安装。"; return false; }

                    ui.Status = "正在从压缩包里解出 ffmpeg.exe …";
                    ui.Percent = 1000;
                    ui.Detail = "";

                    bool got = s.Zip
                        ? ExtractZip(dlFile, s.Entry, tmpExe)
                        : ExtractTarGz(dlFile, s.Entry, tmpExe);
                    if (!got) throw new Exception("包里没找到 ffmpeg.exe，包结构可能变了");
                    if (ui.Cancelled) { wipe(); error = "已取消安装。"; return false; }

                    ui.Status = "正在校验解出来的 ffmpeg 能不能跑 …";
                    if (!Verify(tmpExe)) throw new Exception("解出来的 ffmpeg 无法运行（文件损坏或不是 64 位）");
                    if (ui.Cancelled) { wipe(); error = "已取消安装。"; return false; }

                    if (File.Exists(P.Ffmpeg))
                    {
                        try { File.Delete(P.Ffmpeg); }
                        catch { throw new Exception("旧的 ffmpeg.exe 删不掉，可能正被占用，先把中继停掉再试"); }
                    }
                    File.Move(tmpExe, P.Ffmpeg);   // 落到这一步就算装好了，之后不再响应取消

                    try { File.Delete(dlFile); } catch { }
                    long mb = new FileInfo(P.Ffmpeg).Length / (1024 * 1024);
                    ui.Status = "安装完成";
                    ui.Detail = "bin\\ffmpeg.exe  " + mb + " MB";
                    error = "";
                    return true;
                }
                catch (OperationCanceledException)
                {
                    wipe();
                    error = "已取消安装。";
                    return false;
                }
                catch (Exception ex)
                {
                    // 取消时 Abort 会抛 WebException，别当成"这个源坏了"记一笔
                    if (ui.Cancelled) { wipe(); error = "已取消安装。"; return false; }
                    fails.Append("· " + s.Name + "：" + Short(ex.Message) + "\r\n");
                    wipe();
                }
            }

            error = "自动安装没成功，三个源都试过了：\r\n" + fails.ToString()
                  + "\r\n手动解决（任选一种，都不难）：\r\n"
                  + "1）从另一台装好的电脑，把整个「双机直播」文件夹拷过来（里面有 bin\\ffmpeg.exe）；\r\n"
                  + "2）浏览器打开下面这个地址下载，用 7-Zip 或 WinRAR 解开，\r\n"
                  + "   把里面的 ffmpeg.exe 放到本程序的 bin 目录下，文件名保持 ffmpeg.exe：\r\n"
                  + "   https://registry.npmmirror.com/@ffmpeg-installer/win32-x64/-/win32-x64-4.1.0.tgz";
            return false;
        }

        static void Download(Source s, string dest, DownloadForm ui)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(s.Url);
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) DualPcLiveAssistant";
            req.Timeout = 20000;            // 连上要多久
            req.ReadWriteTimeout = 30000;   // 中途卡住多久算断
            req.AllowAutoRedirect = true;
            ui.Current = req;               // 让"取消"能直接 Abort，不用等超时

            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    long total = resp.ContentLength;
                    using (Stream rs = resp.GetResponseStream())
                    using (FileStream fs = new FileStream(dest, FileMode.Create, FileAccess.Write,
                                                          FileShare.None, 131072))
                    {
                        byte[] buf = new byte[131072];
                        long got = 0;
                        Stopwatch sw = Stopwatch.StartNew();
                        while (true)
                        {
                            if (ui.Cancelled) throw new OperationCanceledException();
                            int n = rs.Read(buf, 0, buf.Length);
                            if (n <= 0) break;
                            fs.Write(buf, 0, n);
                            got += n;
                            ui.UpdateProgress(got, total, sw.Elapsed.TotalSeconds);
                        }
                        if (ui.Cancelled) throw new OperationCanceledException();
                        if (total > 0 && got < total)
                            throw new Exception("下载不完整（只收到 " + (got / 1048576) + " MB）");
                        if (got < 1024 * 1024)
                            throw new Exception("下到的文件太小（" + got + " 字节），不像安装包");
                    }
                }
            }
            finally
            {
                ui.Current = null;
            }
        }

        // 试跑一次 ffmpeg -version，能打印版本号才算真的可用
        static bool Verify(string exe)
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(exe, "-version");
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                using (Process p = Process.Start(si))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return false; }
                    return p.ExitCode == 0 &&
                           (o + e).IndexOf("ffmpeg version", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { return false; }
        }

        // ---- tar.gz 解压：只认 ustar 头，够读 npm 的包 ----
        static string CStr(byte[] b, int off, int len)
        {
            int end = off;
            while (end < off + len && b[end] != 0) end++;
            return Encoding.UTF8.GetString(b, off, end - off);
        }

        static long Octal(byte[] b, int off, int len)
        {
            string s = Encoding.ASCII.GetString(b, off, len).Trim('\0', ' ');
            if (s.Length == 0) return 0;
            try { return Convert.ToInt64(s, 8); }
            catch { return 0; }
        }

        static bool ReadExact(Stream s, byte[] buf, int len)
        {
            int got = 0;
            while (got < len)
            {
                int n = s.Read(buf, got, len - got);
                if (n <= 0) return false;
                got += n;
            }
            return true;
        }

        static void SkipExact(Stream s, long len)
        {
            byte[] buf = new byte[8192];
            long left = len;
            while (left > 0)
            {
                int n = s.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0) return;
                left -= n;
            }
        }

        static bool ExtractTarGz(string tgz, string wantSuffix, string dest)
        {
            using (FileStream fs = new FileStream(tgz, FileMode.Open, FileAccess.Read))
            using (GZipStream gz = new GZipStream(fs, CompressionMode.Decompress))
            {
                byte[] hdr = new byte[512];
                while (true)
                {
                    if (!ReadExact(gz, hdr, 512)) return false;

                    bool allZero = true;
                    for (int i = 0; i < 512; i++) if (hdr[i] != 0) { allZero = false; break; }
                    if (allZero) return false;      // 两个全零块表示结束

                    string name = CStr(hdr, 0, 100).Replace('\\', '/');
                    long size = Octal(hdr, 124, 12);
                    char type = (char)hdr[156];
                    bool isFile = type == '0' || type == '\0' || type == '7';

                    if (isFile && name.EndsWith(wantSuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        using (FileStream o = new FileStream(dest, FileMode.Create, FileAccess.Write))
                        {
                            byte[] buf = new byte[65536];
                            long left = size;
                            while (left > 0)
                            {
                                int n = (int)Math.Min(buf.Length, left);
                                if (!ReadExact(gz, buf, n)) return false;
                                o.Write(buf, 0, n);
                                left -= n;
                            }
                        }
                        return true;
                    }

                    SkipExact(gz, (size + 511) / 512 * 512);
                }
            }
        }

        // ---- zip 解压：官方包是 zip ----
        static bool ExtractZip(string zip, string wantSuffix, string dest)
        {
            using (ZipArchive za = ZipFile.OpenRead(zip))
            {
                foreach (ZipArchiveEntry en in za.Entries)
                {
                    string n = en.FullName.Replace('\\', '/');
                    if (!n.EndsWith(wantSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                    using (Stream i = en.Open())
                    using (FileStream o = new FileStream(dest, FileMode.Create, FileAccess.Write))
                    {
                        byte[] buf = new byte[65536];
                        int r;
                        while ((r = i.Read(buf, 0, buf.Length)) > 0) o.Write(buf, 0, r);
                    }
                    return true;
                }
            }
            return false;
        }

        static string Short(string s)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ");
            return s.Length > 110 ? s.Substring(0, 110) + "…" : s;
        }
    }

    // 下载进度窗口。真正的下载在后台线程，界面靠定时器读状态刷新，
    // 这样 100 MB 下载也不会把界面卡死（Windows 会标"未响应"）。
    class DownloadForm : Form
    {
        readonly Label _title = new Label();
        readonly Label _status = new Label();
        readonly ProgressBar _bar = new ProgressBar();
        readonly Label _detail = new Label();
        readonly Button _cancel = new Button();
        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();

        float _sc = 1f;
        int S(int v) { return (int)Math.Round(v * _sc); }

        public volatile bool Cancelled = false;
        public volatile int Percent = 0;
        public volatile string Status = "准备中…";
        public volatile string Detail = "";
        public volatile bool Indeterminate = false;
        public volatile HttpWebRequest Current = null;   // 正在进行的请求，取消时直接 Abort
        public bool Success = false;
        public string Error = "";

        public DownloadForm()
        {
            _sc = DpiScale.Factor();
            if (_sc < 0.7f || _sc > 5f) _sc = 1f;

            AutoScaleMode = AutoScaleMode.None;
            Theme th = Theme.Create();

            Text = "安装 ffmpeg";
            ClientSize = new Size(S(580), S(250));
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;   // 只在构造时设一次，不来回改（改会触发句柄重建）
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { }
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = th.Bg;
            ForeColor = th.Text;

            _title.Text = "正在安装 ffmpeg";
            _title.Font = new Font("Microsoft YaHei UI", 11.5F, FontStyle.Bold);
            _title.ForeColor = th.Text;
            _title.SetBounds(S(20), S(18), S(540), S(28));
            Controls.Add(_title);

            Label sub = new Label();
            sub.Text = "中继要靠它转发视频。只装到本程序自己的 bin 目录，不碰系统其它地方。";
            sub.ForeColor = th.Sub;
            sub.SetBounds(S(20), S(50), S(540), S(22));
            Controls.Add(sub);

            _bar.SetBounds(S(20), S(84), S(540), S(18));
            _bar.Minimum = 0;
            _bar.Maximum = 1000;
            _bar.Style = ProgressBarStyle.Continuous;
            Controls.Add(_bar);

            _status.ForeColor = th.Text;
            _status.Text = Status;          // 先填上，避免刚弹出时那 150ms 是空白
            _status.SetBounds(S(20), S(112), S(540), S(22));
            Controls.Add(_status);

            _detail.ForeColor = th.Sub;
            _detail.SetBounds(S(20), S(136), S(540), S(22));
            Controls.Add(_detail);

            _cancel.Text = "取消";
            _cancel.SetBounds(S(444), S(190), S(116), S(34));
            _cancel.FlatStyle = FlatStyle.Flat;
            _cancel.FlatAppearance.BorderColor = th.Border;
            _cancel.BackColor = th.Card;
            _cancel.ForeColor = th.Text;
            _cancel.Click += delegate
            {
                Cancelled = true;
                _cancel.Enabled = false;
                _status.Text = "正在取消…";
                try { HttpWebRequest r = Current; if (r != null) r.Abort(); } catch { }
            };
            Controls.Add(_cancel);
            CancelButton = _cancel;

            _timer.Interval = 150;
            _timer.Tick += delegate { RefreshUi(); };
            _timer.Start();
        }

        public void UpdateProgress(long got, long total, double seconds)
        {
            long mb = 1048576;
            if (total > 0) Percent = (int)(got * 1000 / total);
            else { Percent = 0; Indeterminate = true; }

            string d = (got / (double)mb).ToString("0.0") + " MB";
            if (total > 0) d += " / " + (total / (double)mb).ToString("0.0") + " MB";

            if (seconds > 0.3)
            {
                double spd = got / (double)mb / seconds;
                d += "  ·  " + spd.ToString("0.0") + " MB/s";
                if (total > got && spd > 0.05)
                {
                    double left = (total - got) / (double)mb / spd;
                    d += "  ·  还剩 " + TimeText(left);
                }
            }
            Detail = d;
        }

        static string TimeText(double sec)
        {
            if (sec < 1) return "不到 1 秒";
            if (sec < 60) return ((int)sec) + " 秒";
            return ((int)(sec / 60)) + " 分 " + ((int)(sec % 60)) + " 秒";
        }

        void RefreshUi()
        {
            try
            {
                if (_status.Text != Status) _status.Text = Status;
                if (_detail.Text != Detail) _detail.Text = Detail;

                ProgressBarStyle want = Indeterminate
                    ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
                if (_bar.Style != want) _bar.Style = want;

                if (!Indeterminate)
                {
                    int p = Percent;
                    if (p < 0) p = 0;
                    if (p > 1000) p = 1000;
                    if (_bar.Value != p) _bar.Value = p;
                }
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Thread t = new Thread(Run);
            t.IsBackground = true;
            t.Start();
        }

        void Run()
        {
            string err;
            bool ok = false;
            try { ok = FfmpegInstaller.InstallCore(this, out err); }
            catch (Exception ex) { err = "安装过程出错：" + ex.Message; ok = false; }

            Status = ok ? "安装完成" : "安装失败";
            Success = ok;
            Error = ok ? "" : (err ?? "");

            try { _timer.Stop(); } catch { }
            if (ok)
            {
                // 成功时停一下让用户看到"安装完成"，再自动关
                Thread.Sleep(700);
            }
            try { BeginInvoke((MethodInvoker)delegate { Close(); }); }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            Cancelled = true;
            try { HttpWebRequest r = Current; if (r != null) r.Abort(); } catch { }
            try { _timer.Stop(); _timer.Dispose(); } catch { }
            base.OnFormClosing(e);
        }
    }

}
