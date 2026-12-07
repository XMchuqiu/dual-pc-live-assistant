using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DoubaoLive
{
    class MainForm : Form
    {
        readonly RelayEngine _relay = new RelayEngine();
        Theme _th = Theme.Create();
        bool _wasLight = Theme.IsLight();
        float _sc = 1f;

        Panel _top, _content, _left, _right, _logPanel, _list, _leftCard, _rightCard;
        Label _lblTitle, _lblSub, _lblOverall, _lblHint, _lblFoot;
        Label _vHost, _vRelay, _vA, _vObs, _vDisk, _vLan, _vPlatform;
        TextBox _log;
        System.Windows.Forms.Timer _uiTimer, _cleanTimer;

        Panel[] _rows = new Panel[5];
        Label[] _rowTitle = new Label[5];
        Label[] _rowDesc = new Label[5];
        Label[] _rowBadge = new Label[5];
        Button[] _rowBtn = new Button[5];
        Button[] _small = new Button[7];
        Button _btnSender;   // 顶栏入口：推流端设置（改本机 OBS 的推流参数）
        CheckBox _chkVcam;   // 第 2 步里的开关：是否启用虚拟摄像头画面
        CheckBox _chkSrt;    // 第 1 步里的开关：A→B 传输走 SRT 还是 RTMP
        bool _srtSyncing;    // 程序自己改传输开关时的重入保护
        bool _obsPending;    // 已点「启动 OBS」但 A 还没推流，等画面到了自动拉起
        PeerInfo _peer;      // 本机当中继没开时，自动发现的接收端（A 端用）
        DateTime _peerCheckedAt = DateTime.MinValue;
        string _peerApplied = "";   // 上一次自动写进 OBS 的地址，避免每轮都重写文件
        bool _vcamSyncing;   // 程序自己改勾选状态时的重入保护
        Process _monitorProc;
        string _monitorPath;

        // 托盘：最小化后收进来，右键能叫回窗口或者彻底退出
        NotifyIcon _tray;
        bool _trayTipShown;
        bool _trayOk;   // 托盘真建起来了才允许「藏起来」，否则用户没入口把窗口叫回来
        // 恢复窗口期间要屏蔽 OnResize 里的「最小化就 Hide」逻辑，
        // 否则 Show() 那一瞬间若窗口还处于最小化态，会立刻被重新藏回去（表现为点了没反应）
        bool _restoring;
        DateTime _hiddenTickAt = DateTime.MinValue;   // 托盘/最小化状态下的轻量刷新节流

        public MainForm()
        {
            _sc = DpiScale.Factor();
            if (_sc < 0.7f || _sc > 5f) _sc = 1f;
            KillStaleFfmpeg();   // 上次异常退出残留的 ffmpeg 会一直占着 1935，启动时先清掉
            PeerBeacon.StartServer();   // 局域网上应答「谁是接收端」，A 机据此自动填写地址

            AutoScaleMode = AutoScaleMode.None;
            BuildUi();

            _relay.LogLine += OnLog;

            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 1000;
            _uiTimer.Tick += delegate
            {
                if (Theme.IsLight() != _wasLight) { _wasLight = Theme.IsLight(); ApplyTheme(); }
                // 收进托盘/最小化时界面根本没人看，每秒刷新全部文本没有意义；
                // 5 秒做一次轻量同步（只更新应答状态和中继标志），恢复窗口时再全量刷新
                if (!Visible || WindowState == FormWindowState.Minimized)
                {
                    if ((DateTime.Now - _hiddenTickAt).TotalSeconds < 5) return;
                    _hiddenTickAt = DateTime.Now;
                    PeerBeacon.RelayRunning = _relay.Running;
                    CheckPeer();
                    return;
                }
                RefreshState();
            };
            _uiTimer.Start();

            _cleanTimer = new System.Windows.Forms.Timer();
            _cleanTimer.Interval = 60000;
            _cleanTimer.Tick += delegate { _relay.CleanupRec(); };
            _cleanTimer.Start();

            AppendLog("（这里只显示本次运行；历史记录在 logs\\relay.log）");
            // 启动时先解析一遍外部程序路径，扫到的会写进 settings.ini，方便直接打开看
            AppendLog("OBS 路径：" + (P.ObsExe.Length > 0 ? P.ObsExe : "未找到（点「程序路径」指定）"));
            AppendLog("直播伴侣路径：" + (P.MateExe.Length > 0 ? P.MateExe : "未找到（点「程序路径」指定）"));
            AppendLog("ffmpeg：" + (File.Exists(P.Ffmpeg) ? P.Ffmpeg : "未找到（点「启动中继」会自动下载安装）"));
            _relay.Note("—— 双机直播助手已启动 ——");
            BuildTray();
            ApplyTheme();
            LayoutAll();
            RefreshState();
            Hint("按 ① → ④ 顺序操作，右侧状态会实时变化；出错时这里会说明原因", "sub");
        }

        int S(int v) { return (int)Math.Round(v * _sc); }

        void BuildUi()
        {
            Text = Program.WinTitle;
            // 标题栏和任务栏图标：直接从 exe 里取（编译时 /win32icon 嵌进去的）
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Font = new Font("Microsoft YaHei UI", 9F);
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = _th.Bg;

            int w = S(1100), h = S(800);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            if (w > wa.Width - S(20)) w = wa.Width - S(20);
            if (h > wa.Height - S(20)) h = wa.Height - S(20);
            ClientSize = new Size(w, h);
            MinimumSize = new Size(S(940), S(760));

            _top = new Panel();
            _top.Dock = DockStyle.Top;
            _top.Height = S(66);
            _top.Paint += delegate (object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(_th.Border)) e.Graphics.DrawLine(p, 0, _top.Height - 1, _top.Width, _top.Height - 1);
            };
            Controls.Add(_top);

            _lblTitle = new Label();
            _lblTitle.Text = "双机直播助手";
            _lblTitle.Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold);
            _lblTitle.BackColor = Color.Transparent;
            _lblTitle.SetBounds(S(20), S(12), S(340), S(30));
            _top.Controls.Add(_lblTitle);

            _lblSub = new Label();
            _lblSub.Text = "一台机器编码推流，一台零转码转发";
            _lblSub.Font = new Font("Microsoft YaHei UI", 8.5F);
            _lblSub.BackColor = Color.Transparent;
            _lblSub.SetBounds(S(20), S(40), S(560), S(18));
            _top.Controls.Add(_lblSub);

            _lblOverall = new Label();
            _lblOverall.Text = "初始化…";
            _lblOverall.TextAlign = ContentAlignment.MiddleCenter;
            _lblOverall.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            _lblOverall.SetBounds(S(0), S(20), S(230), S(30));
            _lblOverall.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _top.Controls.Add(_lblOverall);

            // 顶栏右侧放「推流端设置」：换机器/换网段时不用进 OBS 翻菜单，
            // 在这里一次把服务器、码率、分辨率、编码器写进本机 OBS 配置。
            _btnSender = new Button();
            _btnSender.Text = "推流端设置";
            _btnSender.FlatStyle = FlatStyle.Flat;
            _btnSender.FlatAppearance.BorderColor = _th.Border;
            _btnSender.BackColor = _th.Card;
            _btnSender.ForeColor = _th.Accent;
            _btnSender.Font = new Font("Microsoft YaHei UI", 8.5F);
            _btnSender.Cursor = Cursors.Hand;
            _btnSender.SetBounds(S(0), S(24), S(112), S(28));
            _btnSender.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnSender.Click += delegate
            {
                using (SenderForm d = new SenderForm()) d.ShowDialog(this);
                RefreshState();
            };
            _top.Controls.Add(_btnSender);

            _top.Resize += delegate { PlaceTopRight(); };

            _logPanel = new Panel();
            _logPanel.Dock = DockStyle.Bottom;
            _logPanel.Height = S(166);
            Controls.Add(_logPanel);

            Label logTitle = new Label();
            logTitle.Text = "运行日志";
            logTitle.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
            logTitle.BackColor = Color.Transparent;
            logTitle.SetBounds(S(20), S(8), S(200), S(18));
            _logPanel.Controls.Add(logTitle);

            _log = new TextBox();
            _log.Multiline = true;
            _log.ReadOnly = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.WordWrap = false;
            _log.BorderStyle = BorderStyle.None;
            _log.Font = new Font("Consolas", 8.5F);
            _log.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            _logPanel.Controls.Add(_log);

            _content = new Panel();
            _content.Dock = DockStyle.Fill;
            _content.Padding = new Padding(S(16), S(12), S(16), S(8));
            Controls.Add(_content);
            _content.BringToFront();

            _right = new Panel();
            _right.Dock = DockStyle.Fill;
            _content.Controls.Add(_right);

            Panel gap = new Panel();
            gap.Dock = DockStyle.Left;
            gap.Width = S(12);
            gap.BackColor = Color.Transparent;
            _content.Controls.Add(gap);

            _left = new Panel();
            _left.Dock = DockStyle.Left;
            _left.Width = S(600);
            _content.Controls.Add(_left);

            BuildLeft();
            BuildRight();

            _content.Resize += delegate { LayoutAll(); };
            _logPanel.Resize += delegate { PlaceLog(); };
        }

        void PlaceLog()
        {
            _log.SetBounds(S(20), S(28), Math.Max(S(100), _logPanel.ClientSize.Width - S(40)),
                Math.Max(S(60), _logPanel.ClientSize.Height - S(36)));
        }

        void LayoutAll()
        {
            PlaceTopRight();
            LayoutRows();
            LayoutRight();
            PlaceLog();
        }

        // 顶栏右侧两个控件（推流端设置按钮 + 总状态）靠右排。
        // 只在 _top.Resize 里算是不够的：窗口刚建时 ClientSize 还没定下来，
        // 会算出一个很靠左的位置，按钮就压到标题上了。所以布局完成时也调一次。
        void PlaceTopRight()
        {
            if (_top == null || _lblOverall == null) return;
            int w = _top.ClientSize.Width;
            _lblOverall.Left = w - _lblOverall.Width - S(20);
            if (_btnSender != null) _btnSender.Left = _lblOverall.Left - _btnSender.Width - S(10);
        }

        Panel Card(Control parent, string title)
        {
            Panel card = new Panel();
            card.BackColor = _th.Card;
            card.Paint += delegate (object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(_th.Border))
                    e.Graphics.DrawRectangle(p, 0, 0, card.ClientSize.Width - 1, card.ClientSize.Height - 1);
            };
            parent.Controls.Add(card);

            Label t = new Label();
            t.Text = title;
            t.Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold);
            t.BackColor = Color.Transparent;
            t.SetBounds(S(16), S(12), S(320), S(24));
            card.Controls.Add(t);
            card.Tag = t;
            return card;
        }

        void BuildLeft()
        {
            Panel card = Card(_left, "操作步骤");
            card.Dock = DockStyle.Fill;
            _leftCard = card;
            card.Resize += delegate { LayoutRows(); };

            _list = new Panel();
            _list.AutoScroll = false;
            _list.BackColor = _th.Card;
            card.Controls.Add(_list);

            string[] titles =
            {
                "启动中继服务",
                "启动 OBS 与虚拟摄像头",
                "游戏机 A 的推流地址",
                "直播伴侣开播",
                "结束直播"
            };
            string[] descs =
            {
                "监听 1935，输出两路：本地录像 + 本机 VLC 监看",
                "OBS 最小化到托盘，虚拟摄像头供给直播伴侣当「摄像头」素材",
                "用主机名而不是 IP，重启换 IP 也不用改，填到 A 的 OBS 直播设置里",
                "素材：摄像头 = OBS Virtual Camera，音频 = 扬声器，然后点开播",
                "顺序：伴侣结束直播 → 这里停止中继 → 关闭 OBS"
            };
            string[] btns = { "启动中继", "启动 OBS", "复制地址", "打开伴侣", "结束并停止" };

            for (int i = 0; i < 5; i++)
            {
                Panel row = new Panel();
                row.BackColor = _th.Card;
                _list.Controls.Add(row);
                _rows[i] = row;

                Label idx = new Label();
                idx.Text = (i + 1).ToString();
                idx.TextAlign = ContentAlignment.MiddleCenter;
                idx.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
                idx.Tag = "idx";
                row.Controls.Add(idx);

                Label ttl = new Label();
                ttl.Text = titles[i];
                ttl.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
                ttl.BackColor = Color.Transparent;
                ttl.AutoEllipsis = true;
                row.Controls.Add(ttl);
                _rowTitle[i] = ttl;

                Label badge = new Label();
                badge.Text = "未开始";
                badge.Font = new Font("Microsoft YaHei UI", 8.5F);
                badge.TextAlign = ContentAlignment.MiddleRight;
                badge.BackColor = Color.Transparent;
                row.Controls.Add(badge);
                _rowBadge[i] = badge;

                Label ds = new Label();
                ds.Text = descs[i];
                ds.Font = new Font("Microsoft YaHei UI", 8.5F);
                ds.BackColor = Color.Transparent;
                ds.UseMnemonic = false;   // 里面有 srt://...?mode=caller&latency=200，不清掉会把 & 当助记符吃掉
                row.Controls.Add(ds);
                _rowDesc[i] = ds;

                Button b = new Button();
                b.Text = btns[i];
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = _th.Border;
                b.Font = new Font("Microsoft YaHei UI", 9F);
                b.Cursor = Cursors.Hand;
                int captured = i;
                b.Click += delegate { OnRowButton(captured); };
                row.Controls.Add(b);
                _rowBtn[i] = b;

                if (i == 0)
                {
                    CheckBox cb = new CheckBox();
                    cb.Text = "SRT 传输";
                    cb.Checked = P.SrtMode;
                    cb.Font = new Font("Microsoft YaHei UI", 8.5F);
                    cb.BackColor = Color.Transparent;
                    cb.ForeColor = _th.Text;
                    cb.Cursor = Cursors.Hand;
                    cb.Tag = "srt";
                    cb.CheckedChanged += delegate { OnTransportToggle(cb.Checked); };
                    row.Controls.Add(cb);
                    _chkSrt = cb;
                }

                if (i == 1)
                {
                    CheckBox cb = new CheckBox();
                    cb.Text = "启用虚拟摄像头";
                    cb.Checked = P.VirtualCamEnabled;
                    cb.Font = new Font("Microsoft YaHei UI", 8.5F);
                    cb.BackColor = Color.Transparent;
                    cb.ForeColor = _th.Text;
                    cb.Cursor = Cursors.Hand;
                    cb.Tag = "vcam";
                    cb.CheckedChanged += delegate { OnVcamToggle(cb.Checked); };
                    row.Controls.Add(cb);
                    _chkVcam = cb;
                }

                Label sep = new Label();
                sep.Tag = "sep";
                sep.BackColor = _th.Border;
                row.Controls.Add(sep);
            }
        }

        void LayoutRows()
        {
            if (_leftCard == null || _list == null) return;
            _list.SetBounds(S(14), S(44), _leftCard.ClientSize.Width - S(28),
                Math.Max(S(120), _leftCard.ClientSize.Height - S(54)));

            int rowW = Math.Max(S(360), _list.ClientSize.Width);
            int avail = Math.Max(S(300), _list.ClientSize.Height - S(4));
            int pitch = Math.Max(S(70), avail / 5);
            int rowH = pitch - S(4);
            for (int i = 0; i < 5; i++)
            {
                Panel row = _rows[i];
                if (row == null) continue;
                row.SetBounds(0, i * pitch, rowW, rowH);

                foreach (Control c in row.Controls)
                {
                    string tag = c.Tag == null ? "" : c.Tag.ToString();
                    if (tag == "idx") c.SetBounds(S(4), S(8), S(28), S(28));
                    else if (tag == "sep") c.SetBounds(S(42), rowH - S(2), Math.Max(S(80), rowW - S(58)), 1);
                    else if (tag == "vcam") c.SetBounds(Math.Max(S(60), rowW - S(126)), S(58),
                        S(114), Math.Min(S(22), Math.Max(S(16), rowH - S(62))));
                    else if (tag == "srt") c.SetBounds(Math.Max(S(60), rowW - S(126)), S(58),
                        S(114), Math.Min(S(22), Math.Max(S(16), rowH - S(62))));
                }

                _rowTitle[i].SetBounds(S(42), S(4), Math.Max(S(80), rowW - S(310)), S(24));
                _rowBadge[i].SetBounds(Math.Max(S(120), rowW - S(264)), S(7), S(126), S(20));
                int descW = rowW - (i == 1 ? S(250) : S(172));
                _rowDesc[i].SetBounds(S(42), S(27), Math.Max(S(120), descW), rowH - S(30));
                _rowBtn[i].SetBounds(Math.Max(S(60), rowW - S(126)), S(20), S(108), S(34));
            }
        }

        void BuildRight()
        {
            Panel card = Card(_right, "运行状态");
            card.Dock = DockStyle.Fill;
            _rightCard = card;

            _vHost = AddStatusRow(card, "本机");
            _vRelay = AddStatusRow(card, "中继服务");
            _vA = AddStatusRow(card, "推流端 A");
            _vObs = AddStatusRow(card, "OBS");
            _vDisk = AddStatusRow(card, "录像占用");
            _vLan = AddStatusRow(card, "本机监看");
            _vPlatform = AddStatusRow(card, "平台推流");

            _small[0] = SmallButton(card, "复制推流地址");
            _small[0].Click += delegate
            {
                // 本机是中继（B）时复制自己的地址；本机是推流端（A）且已自动发现 B，就复制 B 的
                string url = (!_relay.Running && _peer != null) ? _peer.Server : P.PushServerUrl;
                bool srt = (!_relay.Running && _peer != null) ? _peer.Srt : P.SrtMode;
                if (srt)
                    Copy(url, "SRT 地址已复制：A 端 OBS 选「自定义」，服务器填这一整串，密钥留空");
                else
                    Copy(url, "服务器地址已复制；串流密钥是 " + ((!_relay.Running && _peer != null) ? _peer.Key : P.StreamKey));
            };
            _small[1] = SmallButton(card, "复制监看地址");
            _small[1].Click += delegate { Copy(P.LocalUrl, "本机监看地址已复制，用 VLC 打开就有画面有声音"); };
            _small[2] = SmallButton(card, "打开录像目录");
            _small[2].Click += delegate { OpenPath(P.RecDir); };
            _small[3] = SmallButton(card, "设置平台地址");
            _small[3].Click += delegate { EditPlatform(); };
            _small[4] = SmallButton(card, "打开操作卡");
            _small[4].Click += delegate { OpenPath(P.ManualFile); };
            _small[5] = SmallButton(card, "程序路径");
            _small[5].Click += delegate { EditToolPaths(); };
            _small[6] = SmallButton(card, "启动监看画面");
            _small[6].Click += delegate { ToggleMonitor(); };

            _lblHint = new Label();
            _lblHint.Font = new Font("Microsoft YaHei UI", 8.5F);
            _lblHint.BackColor = Color.Transparent;
            _lblHint.Text = "";
            card.Controls.Add(_lblHint);

            _lblFoot = new Label();
            _lblFoot.Text = "配色自动跟随系统浅色 / 深色";
            _lblFoot.Font = new Font("Microsoft YaHei UI", 8F);
            _lblFoot.BackColor = Color.Transparent;
            _lblFoot.Tag = "foot";
            card.Controls.Add(_lblFoot);

            card.Resize += delegate { LayoutRight(); };
        }

        Label[] _rowNames = new Label[7];

        Label AddStatusRow(Panel card, string name)
        {
            Label n = new Label();
            n.Text = name;
            n.Font = new Font("Microsoft YaHei UI", 8.5F);
            n.BackColor = Color.Transparent;
            n.Tag = "name";
            card.Controls.Add(n);
            for (int i = 0; i < 7; i++) if (_rowNames[i] == null) { _rowNames[i] = n; break; }

            Label v = new Label();
            v.Text = "—";
            v.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            v.BackColor = Color.Transparent;
            v.Tag = "val";
            card.Controls.Add(v);
            return v;
        }

        Button SmallButton(Panel parent, string text)
        {
            Button b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = _th.Border;
            b.Font = new Font("Microsoft YaHei UI", 8.5F);
            b.Cursor = Cursors.Hand;
            b.Tag = "small";
            parent.Controls.Add(b);
            return b;
        }

        void LayoutRight()
        {
            Panel card = _rightCard;
            if (card == null) return;
            int pad = S(16);
            int w = card.ClientSize.Width;

            Label[] vals = { _vHost, _vRelay, _vA, _vObs, _vDisk, _vLan, _vPlatform };
            for (int i = 0; i < 7; i++)
            {
                if (_rowNames[i] != null) _rowNames[i].SetBounds(pad, S(48) + i * S(38), S(82), S(22));
                if (vals[i] != null) vals[i].SetBounds(pad + S(86), S(48) + i * S(38), Math.Max(S(120), w - pad * 2 - S(86)), S(22));
            }

            int by = S(48) + 7 * S(38) + S(10);
            int bw = Math.Max(S(96), (w - pad * 2 - S(16)) / 3);
            for (int i = 0; i < 6; i++)
            {
                Button b = _small[i];
                if (b == null) continue;
                b.SetBounds(pad + (i % 3) * (bw + S(8)), by + (i / 3) * S(42), bw, S(34));
            }
            // 第 7 个按钮「启动监看画面」独占一行并铺满，常用功能放在最顺手的位置
            if (_small[6] != null) _small[6].SetBounds(pad, by + 2 * S(42), Math.Max(S(120), w - pad * 2), S(34));

            int hintTop = by + 3 * S(42) + S(8);
            _lblHint.SetBounds(pad, hintTop, Math.Max(S(120), w - pad * 2), S(58));
            _lblFoot.SetBounds(pad, Math.Max(hintTop + S(60), card.ClientSize.Height - S(30)),
                Math.Max(S(120), w - pad * 2), S(20));
        }

        void OnRowButton(int i)
        {
            if (i == 0)
            {
                if (_relay.Running) { _relay.Stop(); Hint("中继已停止", "warn"); }
                else StartRelayWithInstall();
            }
            else if (i == 1) StartObs();
            else if (i == 2)
            {
                if (P.SrtMode)
                    Copy(P.SrtServerUrl, "SRT 地址已复制：A 端 OBS 选「自定义」，服务器填这一整串，密钥留空");
                else
                    Copy(P.ServerUrl, "服务器地址已复制；串流密钥是 " + P.StreamKey);
            }
            else if (i == 3) OpenMate();
            else if (i == 4)
            {
                if (_relay.Running)
                {
                    DialogResult r = MessageBox.Show(
                        "请确认已在直播伴侣里点了「结束直播」。\r\n\r\n现在停止中继吗？",
                        "结束直播", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r == DialogResult.Yes) { _relay.Stop(); Hint("中继已停止，可以关闭 OBS 了", "ok"); }
                }
                else Hint("中继本来就没在运行", "warn");
            }
            RefreshState();
        }

        // 启动中继。缺 ffmpeg 时不甩一句错误就完事，而是问用户要不要自动装，
        // 装完当场接着启动，省得用户自己去官网翻下载页。
        void StartRelayWithInstall()
        {
            string err;
            if (_relay.Start(out err)) { Hint("中继已启动，正在监听 1935，等 A 推流", "ok"); return; }

            // 不是缺 ffmpeg（比如端口被占），照原样报错
            if (!FfmpegInstaller.Missing()) { Hint(err, "bad"); return; }

            DialogResult r = MessageBox.Show(this,
                "中继需要 ffmpeg（视频转发组件），但程序目录里没有：\r\n"
                + "    bin\\ffmpeg.exe\r\n\r\n"
                + "要现在自动下载安装吗？\r\n"
                + "约 21 MB。只装到本程序自己的 bin 目录，不动系统其它地方，\r\n"
                + "删掉程序文件夹就等于彻底卸载。",
                "缺少 ffmpeg", MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (r != DialogResult.Yes)
            {
                Hint("没有 ffmpeg，中继起不来。想装的话再点一次「启动中继」，"
                     + "或手动把 ffmpeg.exe 放进 bin 目录", "warn");
                return;
            }

            string installErr;
            if (!FfmpegInstaller.Install(this, out installErr))
            {
                Hint("ffmpeg 没装上，中继仍是停止状态", "bad");
                MessageBox.Show(this, installErr, "安装 ffmpeg 失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Hint("ffmpeg 装好了，接着启动中继…", "ok");
            if (_relay.Start(out err)) Hint("中继已启动，正在监听 1935，等 A 推流", "ok");
            else Hint(err, "bad");
        }

        void StartObs()
        {
            if (Obs.Running())
            {
                if (!P.VirtualCamEnabled)
                    Hint("OBS 已在运行（当前不启用虚拟摄像头）。要改回启用，先关掉 OBS 再点本按钮", "warn");
                else if (Obs.VirtualCamOn()) Hint("OBS 已在运行，虚拟摄像头已开启", "ok");
                else Hint("OBS 已在运行，但虚拟摄像头没开：到 OBS 窗口里点「启动虚拟摄像机」", "warn");
                return;
            }
            if (!File.Exists(P.ObsExe)) { Hint("找不到 OBS：路径没设置或文件不在了，先点「程序路径」指过去", "bad"); EditToolPaths(); if (!File.Exists(P.ObsExe)) return; }

            bool vcam = P.VirtualCamEnabled;
            // 媒体源是 UDP 监听：没数据时打开会探测超时后自己停掉，之后哪怕来了流也不会恢复。
            // 所以 A 还没推流时先不拉起 OBS，等画面到了自动启动；想强行现在就开，再点一次本按钮。
            if (vcam && _relay.Running && !_relay.Streaming && !_obsPending)
            {
                _obsPending = true;
                Hint("A 还没推流，等画面进来后自动启动 OBS（想现在强行启动就再点一次本按钮）", "warn");
                return;
            }
            LaunchObs(vcam);
        }

        void LaunchObs(bool vcam)
        {
            _obsPending = false;
            if (vcam)
            {
                string sceneErr;
                if (!Obs.PointSceneToVirtualCam(out sceneErr))
                    Hint("OBS 媒体源没能改到本机 12346（" + sceneErr + "），虚拟摄像头可能还是黑屏", "warn");
            }
            try
            {
                // --disable-shutdown-check 必带：上次被强杀过，OBS 下次启动会弹「异常退出」提示框
                // 卡在那儿不加载场景，虚拟摄像头就只出 OBS 占位图，看起来像"无画面"
                ProcessStartInfo si = new ProcessStartInfo(P.ObsExe,
                    (vcam ? "--startvirtualcam " : "") + "--minimize-to-tray --disable-shutdown-check");
                si.WorkingDirectory = P.ObsDir;
                si.UseShellExecute = false;
                Obs.BeginStartupWatch();   // 只在这 45 秒内轮询崩溃提示框，平时不碰 UIA
                using (Process p0 = Process.Start(si)) { }   // 立即释放启动句柄
                Hint(vcam
                    ? "OBS 正在启动（读本机 12346 这一路，自动开虚拟摄像头并最小化到托盘）"
                    : "OBS 正在启动（未开虚拟摄像头；直播伴侣请用「窗口采集」抓 VLC 窗口）", "ok");
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                int ticks = 0;
                t.Interval = 1000;
                t.Tick += delegate
                {
                    ticks++;
                    // OBS 启动时可能先弹「检测到 OBS Studio 崩溃」的框，程序替用户点「以正常模式运行」
                    if (Obs.DismissCrashDialog()) Hint("已自动跳过 OBS 的「未正确关闭」提示，按正常模式启动", "warn");
                    if (ticks < 15) return;
                    t.Stop();
                    t.Dispose();
                    if (!Obs.Running())
                        Hint("OBS 没起来：多半是上次异常退出留下的提示卡住了。手动双击一次 OBS 就能恢复。", "bad");
                    else RefreshState();
                };
                t.Start();
            }
            catch (Exception ex) { Hint("启动 OBS 失败：" + ex.Message, "bad"); }
        }

        // 勾/取消第 2 步的虚拟摄像头开关。开关本身只写配置，真正生效要重启中继和 OBS：
        // 传输方式开关：RTMP(1935) / SRT(9000)。换传输等于换监听端口，运行中必须重启中继
        void OnTransportToggle(bool srt)
        {
            if (_srtSyncing) return;
            string want = srt ? "srt" : "rtmp";
            if (P.Transport == want) { RefreshState(); return; }

            if (_relay.Running)
            {
                DialogResult r = MessageBox.Show(this,
                    "切换传输方式要重启中继："
                    + (srt ? "改听 SRT 9000，RTMP 的 1935 关闭；A 端 OBS 的服务器要换成 SRT 地址，否则接不上。"
                           : "改听 RTMP 1935，SRT 的 9000 关闭；A 端 OBS 要改回 RTMP 地址。")
                    + "\r\n\r\n录像按分文件保存，重启不会覆盖已有录像。继续吗？",
                    "切换传输方式", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes)
                {
                    _srtSyncing = true;
                    if (_chkSrt != null) _chkSrt.Checked = P.SrtMode;
                    _srtSyncing = false;
                    RefreshState();
                    return;
                }
            }

            P.Transport = want;
            P.PublishTarget();

            if (_relay.Running)
            {
                string err = "";
                if (RestartRelay(out err))
                    HintAfterSwitch(srt);
                else Hint("中继重启失败：" + err, "bad");
            }
            else HintAfterSwitch(srt);
            RefreshState();
        }

        // 切完把新地址直接塞进剪贴板：去 A 机 OBS 贴一下就能接上，不用再回 B 机点「复制地址」
        void HintAfterSwitch(bool srt)
        {
            string addr = srt ? P.SrtServerUrl : P.ServerUrl;
            string msg = srt
                ? ("已切到 SRT：中继监听 9000。服务器地址已复制：" + addr + "（串流密钥留空）")
                : ("已切回原方案 RTMP：中继监听 1935。服务器地址已复制：" + addr + "（串流密钥 " + P.StreamKey + "）");
            try { Clipboard.SetText(addr); msg += "；粘贴到 A 端 OBS 即可"; }
            catch { }
            Hint(msg, "ok");
        }

        // 中继的 12346 输出是启动参数决定的，OBS 的媒体源是启动时读场景文件决定的。
        // 所以切换开关要真的切链路：关掉就把中继重启成单路、把 OBS 收掉；打开就加回 12346。
        void OnVcamToggle(bool on)
        {
            if (_vcamSyncing) return;
            if (P.VirtualCamEnabled == on) { RefreshState(); return; }

            // 直播中切换会中断伴侣的取画面来源，先问清楚
            if (_relay.Streaming)
            {
                DialogResult r = MessageBox.Show(this,
                    (on
                        ? "启用虚拟摄像头要重启中继（加回 12346 那一路），A 机正在推的流会断一下，OBS 一般会自动重连。\r\n\r\n"
                          + "直播伴侣的素材也要改成「摄像头 = OBS Virtual Camera」。\r\n\r\n继续吗？"
                        : "关闭虚拟摄像头会立即：\r\n"
                          + "· 停掉中继的 12346 那一路（中继重启，A 的推流会断一下，OBS 通常自动重连）\r\n"
                          + "· 关闭 OBS，释放虚拟摄像机和 1080p60 解码的 CPU/GPU 占用\r\n"
                          + "· 直播伴侣需要改成「窗口采集」抓播放器窗口，否则画面会黑\r\n\r\n继续吗？"),
                    "切换取画面方式", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes)
                {
                    _vcamSyncing = true;
                    if (_chkVcam != null) _chkVcam.Checked = P.VirtualCamEnabled;
                    _vcamSyncing = false;
                    RefreshState();
                    return;
                }
            }

            P.VirtualCamEnabled = on;
            ApplyVcamMode(on);
        }

        void ApplyVcamMode(bool on)
        {
            string err = "";
            if (!on)
            {
                // 先收 OBS（虚拟摄像机停掉，12346 的解码/渲染一起释放），再把中继改回单路
                bool hadObs = Obs.Running();
                CloseObsNow();
                if (_relay.Running)
                {
                    if (RestartRelay(out err))
                        Hint("已切到窗口采集模式：中继改回单路（只发 12345）"
                             + (hadObs ? "，OBS 已关闭" : "") + "；伴侣请用「窗口采集」抓播放器", "ok");
                    else Hint("中继重启失败：" + err, "bad");
                }
                else Hint("已切到窗口采集模式：下次启动中继只发 12345 一路"
                         + (hadObs ? "，OBS 已关闭" : ""), "ok");
                RefreshState();
                return;
            }

            // 启用：先保证场景源对，再把中继加回 12346，最后按需拉 OBS
            if (!Obs.Running())
            {
                string sceneErr;
                if (!Obs.PointSceneToVirtualCam(out sceneErr))
                    Hint("OBS 场景文件改写失败：" + sceneErr, "warn");
            }
            else Hint("OBS 已在运行，要先关掉它再启动，虚拟摄像机才会按新链路工作", "warn");

            if (_relay.Running)
            {
                if (!RestartRelay(out err)) { Hint("中继重启失败：" + err, "bad"); RefreshState(); return; }
            }

            if (Obs.Running()) { RefreshState(); return; }
            if (_relay.Streaming) { LaunchObs(true); RefreshState(); return; }

            _obsPending = true;
            Hint("已启用虚拟摄像头：中继已加回 12346，等 A 画面到了会自动启动 OBS", "ok");
            RefreshState();
        }

        bool RestartRelay(out string error)
        {
            _relay.Stop();          // 内部会等到 1935 真正释放
            Thread.Sleep(300);
            return _relay.Start(out error);
        }

        // 查一下 OBS 是否还在（用完立即释放进程句柄，别让句柄数只增不减）
        bool AnyObs()
        {
            Process[] ps = Process.GetProcessesByName("obs64");
            try { return ps.Length > 0; }
            finally { foreach (Process x in ps) { try { x.Dispose(); } catch { } } }
        }

        // 关 OBS 的频率很高（切模式、退出程序都走这里），统一先正常关、再兜底
        void CloseObsNow()
        {
            Process[] obs = Process.GetProcessesByName("obs64");
            if (obs.Length == 0) return;
            foreach (Process p in obs) { try { p.CloseMainWindow(); } catch { } }
            foreach (Process p in obs) { try { p.Dispose(); } catch { } }
            for (int i = 0; i < 66; i++)
            {
                if (!AnyObs()) return;
                Thread.Sleep(150);
            }
            Process[] left = Process.GetProcessesByName("obs64");
            foreach (Process p in left) { try { p.Kill(); } catch { } }
            foreach (Process p in left) { try { p.Dispose(); } catch { } }
        }

        void OpenMate()
        {
            if (!File.Exists(P.MateExe)) { Hint("找不到直播伴侣：路径没设置或文件不在了，先点「程序路径」指过去", "bad"); EditToolPaths(); if (!File.Exists(P.MateExe)) return; }
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(P.MateExe);
                si.WorkingDirectory = Path.GetDirectoryName(P.MateExe);
                si.UseShellExecute = true;
                using (Process p0 = Process.Start(si)) { }
                Hint("已打开伴侣：加「摄像头 = OBS Virtual Camera」和「扬声器」两个素材", "ok");
            }
            catch (Exception ex) { Hint("打开伴侣失败：" + ex.Message, "bad"); }
        }

        void EditPlatform()
        {
            string cur = P.ReadPushUrl();
            string url = InputDialog.Prompt("设置平台推流地址",
                "抖音不用填（走直播伴侣）。虎牙、斗鱼、B 站等填完整地址（含串流密钥），留空就是只本地录像。", cur);
            if (url == null) return;
            P.WritePushUrl(url);
            if (_relay.Running)
            {
                _relay.Stop();
                Thread.Sleep(400);
                string err;
                if (_relay.Start(out err)) Hint("地址已保存，中继已按新模式重启", "ok");
                else Hint(err, "bad");
            }
            else Hint("地址已保存，下次启动中继生效", "ok");
            RefreshState();
        }

        // 程序路径：OBS 和直播伴侣装在哪
        void EditToolPaths()
        {
            using (SettingsDialog d = new SettingsDialog())
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                P.ResetToolCache();
                RefreshState();
                bool hasObs = P.ObsExe.Length > 0 && File.Exists(P.ObsExe);
                bool hasMate = P.MateExe.Length > 0 && File.Exists(P.MateExe);
                if (hasObs && hasMate) Hint("两个路径都可用，已记到 settings.ini，换机器不用再改源码", "ok");
                else if (!hasObs && !hasMate) Hint("两个路径都还是空的：要用 OBS / 伴侣的时候再点「程序路径」设置", "warn");
                else Hint((hasObs ? "OBS 路径可用" : "OBS 路径还不对") + "；" +
                          (hasMate ? "伴侣路径可用" : "伴侣路径还不对"), hasObs && hasMate ? "ok" : "warn");
            }
        }

        void Copy(string text, string msg)
        {
            try { Clipboard.SetText(text); Hint(msg, "ok"); }
            catch (Exception ex) { Hint("复制失败：" + ex.Message, "bad"); }
        }

        void OpenPath(string path)
        {
            try
            {
                if (Directory.Exists(path)) { using (Process p0 = Process.Start("explorer.exe", "\"" + path + "\"")) { } }
                else if (File.Exists(path)) { using (Process p0 = Process.Start("notepad.exe", "\"" + path + "\"")) { } }
                else Hint("路径不存在：" + path, "warn");
            }
            catch (Exception ex) { Hint("打开失败：" + ex.Message, "bad"); }
        }

        string _hintLevel = "sub";
        DateTime _hintAt = DateTime.MinValue;

        void Hint(string msg, string level)
        {
            if (IsDisposed || _lblHint == null) return;
            _hintLevel = level;
            _hintAt = DateTime.Now;
            _lblHint.ForeColor = HintColor();
            _lblHint.Text = msg;
        }

        // 状态类提示：不刷新操作时间戳，避免把刚弹出的操作反馈立刻盖掉
        void HintAuto(string msg, string level)
        {
            if (IsDisposed || _lblHint == null) return;
            // 报错提示优先，至少保留 12 秒不被状态文案盖掉
            if (_hintLevel == "bad" && (DateTime.Now - _hintAt).TotalSeconds < 12) return;
            if (_lblHint.Text == msg) return;
            _hintLevel = level;
            _lblHint.ForeColor = HintColor();
            _lblHint.Text = msg;
        }

        Color HintColor()
        {
            return _hintLevel == "ok" ? _th.Ok : _hintLevel == "warn" ? _th.Warn
                 : _hintLevel == "bad" ? _th.Bad : _th.Sub;
        }

        void OnLog(string line)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                if (InvokeRequired) { BeginInvoke(new Action<string>(AppendLog), line); return; }
                AppendLog(line);
            }
            catch { }
        }

        void AppendLog(string line)
        {
            // 超限时按「行」裁剪，保留最近 250 行。
            // 以前用 Text.Substring 截 12 万字符，等于每次都复制一份大字符串再丢掉，
            // 长时间运行会持续制造大对象，GC 堆被撑大后工作集就降不下来。
            if (_log.TextLength > 120000)
            {
                string[] all = _log.Lines;
                int keep = 250;
                if (all.Length > keep)
                {
                    string[] tail = new string[keep];
                    Array.Copy(all, all.Length - keep, tail, 0, keep);
                    _log.Lines = tail;
                }
                else _log.Clear();
            }
            _log.AppendText(line + "\r\n");
            try
            {
                _log.SelectionStart = _log.TextLength;
                _log.ScrollToCaret();
            }
            catch { }
        }

        void LoadLogTail()
        {
            try
            {
                if (!File.Exists(P.RelayLog)) return;
                // 日志文件可能正被中继的常开写入器占用，用共享方式读
                string[] lines;
                using (FileStream fs = new FileStream(P.RelayLog, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                {
                    List<string> tmp = new List<string>();
                    string l;
                    while ((l = sr.ReadLine()) != null)
                    {
                        tmp.Add(l);
                        if (tmp.Count > 50) tmp.RemoveAt(0);
                    }
                    lines = tmp.ToArray();
                }
                for (int i = 0; i < lines.Length; i++) AppendLog(lines[i]);
            }
            catch { }
        }

        // A 端自动填写：本机没在当中继时，定期问局域网「谁是接收端」，
        // 拿到地址就（OBS 没运行时）直接写进本机 OBS 的 service.json。
        // 4 秒问一次，报文几十字节，对推流没有影响。
        void CheckPeer()
        {
            if (_relay.Running) { _peer = null; return; }
            if ((DateTime.Now - _peerCheckedAt).TotalSeconds < 4) return;
            _peerCheckedAt = DateTime.Now;

            PeerInfo p = PeerBeacon.Query(800);
            if (p == null)
            {
                if (PeerBeacon.Cached(20) == null) _peer = null;
                return;
            }
            _peer = p;
            if (!p.RelayRunning) return;      // 接收端中继没开，地址先不写
            if (_peerApplied == p.Server) return;

            string msg;
            if (SenderForm.AutoWriteTarget(p, out msg))
            {
                _peerApplied = p.Server;
                Hint("已自动填写本机 OBS 地址：" + p.Server + "（" + msg + "）", "ok");
                AppendLog("[自动填写] " + p.Host + " " + p.ModeText + " → " + msg);
            }
            else if (Obs.Running() && msg.IndexOf("OBS 正在运行", StringComparison.Ordinal) >= 0)
            {
                Hint("已发现接收端 " + p.Host + "（" + p.ModeText + "）；" + msg, "sub");
            }
        }

        void RefreshState()
        {
            if (IsDisposed) return;
            bool relayRun = _relay.Running;
            bool streaming = _relay.Streaming;
            PeerBeacon.RelayRunning = relayRun;   // 应答里要带「中继是否在跑」
            CheckPeer();
            bool obsRun = Obs.Running();
            if (obsRun) Obs.AutoHeal();   // OBS 卡在「未正确关闭」提示框时替用户点掉
            bool vcam = obsRun && Obs.VirtualCamOn();
            // 之前点过「启动 OBS」但当时没流，现在流到了就把它拉起来
            if (_obsPending && !obsRun && streaming) LaunchObs(P.VirtualCamEnabled);
            long rec = P.RecBytes();

            _vHost.Text = P.HostName + " · " + P.LocalIp();
            _vRelay.Text = relayRun
                ? ("运行中 " + (_relay.StartedAt == DateTime.MinValue ? "" : (DateTime.Now - _relay.StartedAt).ToString(@"hh\:mm\:ss"))
                   + (streaming ? " · " + _relay.Fps.ToString("0.0") + " fps · " + (_relay.Kbps / 1000.0).ToString("0.00") + " Mbps" : " · 等待画面"))
                : "未启动";
            _vRelay.ForeColor = relayRun ? (streaming ? _th.Ok : _th.Warn) : _th.Sub;

            _vA.Text = streaming ? "已连接，正在收流" : (relayRun ? "等待 A 开始推流" : "—");
            _vA.ForeColor = streaming ? _th.Ok : (relayRun ? _th.Warn : _th.Sub);

            _vObs.Text = !P.VirtualCamEnabled
                ? "已关闭虚拟摄像头"
                : (obsRun
                    ? (vcam ? "运行中 · 虚拟摄像头已开启" : "运行中 · 虚拟摄像头未开启")
                    : (P.ObsExe.Length == 0 ? "未设置路径（点「程序路径」）" : "未启动"));
            _vObs.ForeColor = !P.VirtualCamEnabled ? _th.Sub : (obsRun ? (vcam ? _th.Ok : _th.Warn) : _th.Sub);

            _vDisk.Text = (rec / 1073741824.0).ToString("0.00") + " GB / 10 GB（自动清理最旧）";
            _vDisk.ForeColor = rec > P.CapBytes * 0.92 ? _th.Warn : _th.Text;

            _vLan.Text = "udp://@:12345（本机 VLC 打开）";
            _vPlatform.Text = string.IsNullOrEmpty(P.ReadPushUrl()) ? "未设置（抖音走直播伴侣）" : "已设置，转发到平台";
            _vPlatform.ForeColor = _th.Text;

            string listen = P.SrtMode ? ("监听 SRT " + P.SrtPort + "（延迟 " + P.SrtLatencyMs + " ms）")
                                      : "监听 1935（RTMP）";
            SetRow(0, relayRun ? (streaming ? "运行中" : "已启动") : "未开始",
                relayRun ? _th.Ok : _th.Sub, relayRun ? "停止中继" : "启动中继",
                listen + (P.VirtualCamEnabled
                    ? "，输出三路：本地录像 + VLC 监看 12345 + OBS 用 12346"
                    : "，输出两路：本地录像 + 本机 VLC 监看"));

            bool vcamOn = P.VirtualCamEnabled;
            SetRow(1,
                vcamOn ? (obsRun ? (vcam ? "已就绪" : "待开虚拟摄像头") : "未开始")
                       : (obsRun ? "已启动（未开虚拟摄像头）" : "未开始"),
                vcamOn ? (obsRun ? (vcam ? _th.Ok : _th.Warn) : _th.Sub) : _th.Sub,
                obsRun ? "检查状态" : "启动 OBS",
                vcamOn
                    ? "OBS 读本机 12346，虚拟摄像头供给直播伴侣当「摄像头」素材"
                    : "虚拟摄像头已关闭：伴侣改用「窗口采集」抓 VLC 窗口");

            if (relayRun)
            {
                SetRow(2, "已生成", _th.Sub, "复制地址",
                    (P.SrtMode
                        ? ("SRT 地址 " + P.SrtServerUrl + " ｜ 密钥留空（A 端 OBS 选「自定义」填这一整串）")
                        : ("服务器 " + P.ServerUrl + " ｜ 密钥 " + P.StreamKey + "（用主机名，重启换 IP 也不用改）"))
                    + "；已在局域网应答 A 机的自动发现");
            }
            else
            {
                PeerInfo peer = _peer != null ? _peer : PeerBeacon.Cached(20);
                if (peer != null)
                    SetRow(2, "已发现接收端", _th.Ok, "复制地址",
                        "B 机 " + peer.Host + " · " + peer.ModeText
                        + (peer.RelayRunning ? "" : "（中继还没启动）")
                        + (_peerApplied == peer.Server ? "；本机 OBS 地址已自动填写" : "；OBS 关闭后自动写入"));
                else
                    SetRow(2, "自动发现地址", _th.Sub, "复制地址",
                        "等待发现接收端…（B 机程序启动后会自动填好地址，不用手输或复制）");
            }

            SetRow(3, streaming ? "可以开播" : "等待上游画面",
                streaming ? _th.Warn : _th.Sub, "打开伴侣",
                vcamOn
                    ? "素材：摄像头 = OBS Virtual Camera，音频 = 扬声器，然后点开播"
                    : "素材：视频 = 窗口采集（选 VLC 窗口），音频 = 扬声器，然后点开播");

            SetRow(4, relayRun ? "进行中" : "已停止", _th.Sub, "结束并停止",
                "顺序：伴侣结束直播 → 这里停止中继 → 关闭 OBS");

            string overall;
            Color oc;
            if (!relayRun) { overall = "未就绪"; oc = _th.Sub; }
            else if (!streaming) { overall = "等待 A 推流"; oc = _th.Warn; }
            else if (!P.VirtualCamEnabled) { overall = "就绪（窗口采集模式）"; oc = _th.Ok; }
            else if (!obsRun) { overall = "缺少 OBS"; oc = _th.Warn; }
            else if (!vcam) { overall = "虚拟摄像头未开"; oc = _th.Warn; }
            else { overall = "就绪，可以开播"; oc = _th.Ok; }
            _lblOverall.Text = overall;
            _lblOverall.ForeColor = oc;

            // ffmpeg 报的错直接摆到提示区，不用去翻日志
            if (relayRun && !string.IsNullOrEmpty(_relay.LastError))
                Hint(_relay.LastError, "bad");
            else if ((DateTime.Now - _hintAt).TotalSeconds > 6)
            {
                // 状态类提示跟随实际情况刷新，操作类提示保留 6 秒不覆盖
                if (!relayRun) HintAuto("中继未启动：点第 1 步「启动中继」开始", "sub");
                else if (streaming) HintAuto("正在转发：本地录像 + 本机 VLC 监看，延迟约 1 秒", "ok");
                else HintAuto("中继已启动，正在监听 1935，等 A 推流", "sub");
            }

            if (_small[6] != null) _small[6].Text = MonitorRunning() ? "停止监看画面" : "启动监看画面";
        }

        void SetRow(int i, string badge, Color badgeColor, string btnText, string desc)
        {
            _rowBadge[i].Text = badge;
            _rowBadge[i].ForeColor = badgeColor;
            _rowBtn[i].Text = btnText;
            if (desc != null) _rowDesc[i].Text = desc;
            _rowTitle[i].ForeColor = _th.Text;
        }

        void ApplyTheme()
        {
            _th = Theme.Create();
            BackColor = _th.Bg;
            _top.BackColor = _th.Bg;
            _content.BackColor = _th.Bg;
            _left.BackColor = _th.Bg;
            _right.BackColor = _th.Bg;
            _logPanel.BackColor = _th.Bg;
            if (_list != null) _list.BackColor = _th.Card;

            _lblTitle.ForeColor = _th.Text;
            _lblSub.ForeColor = _th.Sub;
            _log.ForeColor = _th.LogText;
            _log.BackColor = _th.LogBg;
            _lblHint.ForeColor = HintColor();
            _lblOverall.ForeColor = _th.Sub;
            if (_chkVcam != null) { _chkVcam.ForeColor = _th.Text; _chkVcam.BackColor = Color.Transparent; }

            StyleTree(_top);
            StyleTree(_content);
            StyleTree(_logPanel);
            Invalidate(true);
        }

        void StyleTree(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                Label l = c as Label;
                if (l != null)
                {
                    string tag = l.Tag == null ? "" : l.Tag.ToString();
                    if (tag == "idx") { l.BackColor = _th.Bg; l.ForeColor = _th.Sub; }
                    else if (tag == "sep") { l.BackColor = _th.Border; }
                    else
                    {
                        l.BackColor = Color.Transparent;
                        if (tag == "name") l.ForeColor = _th.Sub;
                        else if (tag == "val") l.ForeColor = _th.Text;
                        else if (tag == "foot") l.ForeColor = _th.Sub;
                        else if (l.Font != null && l.Font.Bold) l.ForeColor = _th.Text;
                        else l.ForeColor = _th.Sub;
                    }
                }
                Button b = c as Button;
                if (b != null)
                {
                    b.BackColor = _th.Card;
                    b.ForeColor = _th.Accent;
                    b.FlatAppearance.BorderColor = _th.Border;
                    b.FlatAppearance.MouseOverBackColor = _th.Hover;
                }
                Panel p = c as Panel;
                if (p != null)
                {
                    bool isCard = p.Tag is Label;
                    bool isRow = false;
                    for (int i = 0; i < 5; i++) if (p == _rows[i]) isRow = true;
                    if (isCard || isRow) p.BackColor = _th.Card;
                    p.Invalidate();
                }
                if (c.HasChildren) StyleTree(c);
            }
        }

        // ================= 监看画面 =================

        bool MonitorRunning()
        {
            try { return _monitorProc != null && !_monitorProc.HasExited; }
            catch { return false; }
        }

        void ToggleMonitor()
        {
            if (MonitorRunning()) { StopMonitor(); return; }

            if (!_relay.Running)
            {
                Hint("中继还没启动，没有画面可看：先点第 1 步「启动中继」", "warn");
                return;
            }

            string exe = ReadMonitorPlayer();
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            {
                using (PlayerPicker d = new PlayerPicker())
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                }
                exe = ReadMonitorPlayer();
            }
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            {
                Hint("没选到可用的播放器，请重新点「启动监看画面」选择", "bad");
                return;
            }
            StartMonitor(exe);
        }

        void StartMonitor(string exe)
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(exe, MonitorArgs(exe));
                si.UseShellExecute = false;
                si.WorkingDirectory = Path.GetDirectoryName(exe);
                _monitorProc = Process.Start(si);
                _monitorPath = exe;
                Hint("监看已启动：" + Path.GetFileNameWithoutExtension(exe) + " 正在播放 " + P.LocalUrl, "ok");
            }
            catch (Exception ex) { Hint("启动监看失败：" + ex.Message, "bad"); }
            RefreshState();
        }

        string MonitorArgs(string exe)
        {
            string n = Path.GetFileName(exe).ToLowerInvariant();
            // VLC 加大缓存，避免 UDP 直播的时钟抖动造成一顿一顿
            if (n.StartsWith("vlc")) return "\"" + P.LocalUrl + "\" --network-caching=1200 --no-video-title-show";
            return "\"" + P.LocalUrl + "\"";
        }

        void StopMonitor()
        {
            Process p = _monitorProc;
            _monitorProc = null;
            if (p != null)
            {
                try
                {
                    if (!p.HasExited) { p.CloseMainWindow(); if (!p.WaitForExit(2500)) p.Kill(); }
                }
                catch { try { p.Kill(); } catch { } }
            }
            _monitorPath = null;
            Hint("监看已停止，播放器已关闭", "warn");
            RefreshState();
        }

        string ReadMonitorPlayer()
        {
            try
            {
                if (!File.Exists(P.MonitorIni)) return null;
                string s = File.ReadAllText(P.MonitorIni, Encoding.UTF8).Trim();
                return s.Length > 0 ? s : null;
            }
            catch { return null; }
        }

        void SaveMonitorPlayer(string exe)
        {
            try { File.WriteAllText(P.MonitorIni, exe, Encoding.UTF8); } catch { }
        }

        // ================= 退出清理 =================

        void ReleaseAll()
        {
            try { if (MonitorRunning()) StopMonitor(); } catch { }
            try { if (_relay.Running) _relay.Stop(); } catch { }

            // OBS 占内存最大，退出时一并收掉，避免 B 端越跑越卡
            try { CloseObsNow(); } catch { }

            KillStaleFfmpeg();

            // 托盘图标一起收掉，否则退出后任务栏右下角还留个点不动的幽灵图标
            try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } } catch { }
        }

        // 只清理本目录的 ffmpeg，不碰用户自己的其他 ffmpeg
        int KillStaleFfmpeg()
        {
            int n = 0;
            Process[] all = Process.GetProcessesByName("ffmpeg");
            try
            {
                foreach (Process p in all)
                {
                    try
                    {
                        string path = p.MainModule.FileName;
                        if (string.Equals(path, P.Ffmpeg, StringComparison.OrdinalIgnoreCase)) { p.Kill(); n++; }
                    }
                    catch { }
                }
            }
            catch { }
            finally { foreach (Process p in all) { try { p.Dispose(); } catch { } } }
            return n;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_closingConfirmed)
            {
                bool relayOn = _relay.Running;
                bool monOn = MonitorRunning();
                bool obsOn = Obs.Running();
                if (relayOn || monOn || obsOn)
                {
                    StringBuilder m = new StringBuilder();
                    m.AppendLine("退出前会释放这些资源：");
                    if (relayOn) m.AppendLine("· 停止中继（结束 ffmpeg、停止录像）");
                    if (monOn) m.AppendLine("· 关闭监看窗口");
                    if (obsOn) m.AppendLine("· 关闭 OBS（含虚拟摄像头）");
                    m.AppendLine();
                    m.Append("继续退出吗？");
                    DialogResult r = MessageBox.Show(m.ToString(),
                        "双机直播助手", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (r != DialogResult.Yes) { e.Cancel = true; return; }
                }
                _closingConfirmed = true;
                ReleaseAll();
            }
            base.OnFormClosing(e);
        }

        bool _closingConfirmed;

        // ================= 托盘 =================

        void BuildTray()
        {
            try
            {
                _tray = new NotifyIcon();
                _tray.Icon = this.Icon != null ? this.Icon : SystemIcons.Application;
                _tray.Text = "双机直播助手";
                _tray.Visible = true;

                ContextMenuStrip menu = new ContextMenuStrip();
                menu.Font = new Font("Microsoft YaHei UI", 9F);

                ToolStripMenuItem show = new ToolStripMenuItem("显示主界面");
                show.Click += delegate { RestoreFromTray(); };
                menu.Items.Add(show);

                menu.Items.Add(new ToolStripSeparator());

                ToolStripMenuItem exit = new ToolStripMenuItem("完全退出");
                exit.Click += delegate { ExitFromTray(); };
                menu.Items.Add(exit);

                _tray.ContextMenuStrip = menu;
                _tray.DoubleClick += delegate { RestoreFromTray(); };
                // Win11 的托盘对 DoubleClick 偶有丢事件，单击左键也直接恢复，反正只有一个窗口
                _tray.MouseClick += delegate (object s, MouseEventArgs me)
                {
                    if (me.Button == MouseButtons.Left) RestoreFromTray();
                };
                _trayOk = true;
                _relay.Note("托盘图标已就绪：点最小化会收到右下角，单击/双击图标恢复窗口，右键可完全退出");
            }
            catch
            {
                // 托盘没建成（极少见）：保持普通最小化，别把窗口藏进一个找不到的角落
                _trayOk = false;
                try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } } catch { }
                _relay.Note("托盘图标创建失败：最小化将保持普通最小化，不影响直播功能");
            }
        }

        void RestoreFromTray()
        {
            if (_restoring) return;   // 防止重入（单击/双击/菜单可能连发）
            _restoring = true;
            try
            {
                // 注意：这里绝对不要碰 ShowInTaskbar。
                // 切换它会触发 WinForms 重建窗口句柄，句柄一换，托盘那边的恢复就落空，
                // 表现就是"点了显示主界面，窗口出不来"。Hide/Show 只走 SW_HIDE/SW_SHOW，句柄不变。
                Show();
                // Show() 之后窗口常常还带着进来时的「最小化」状态（Hide 之前就是最小化的），
                // 必须在这之后再压一次，否则用户只能看到一个任务栏按钮，窗口本身不展开
                WindowState = FormWindowState.Normal;
                Activate();
                BringToFront();
            }
            catch (Exception ex) { _relay.Note("[恢复窗口失败] " + ex.GetType().Name + ": " + ex.Message); }
            finally { _restoring = false; }
        }

        void ExitFromTray()
        {
            // 先把窗口露出来：退出确认框需要一个看得见的父窗口，
            // 不然可能弹在被隐藏的窗口后面，看着像"点了没反应"。
            if (!Visible) RestoreFromTray();
            Close();   // 走正常关闭流程：该确认的确认，该释放的释放
            // 用户在确认框里点了「否」，那就停在这儿别退，窗口已经显示出来了
        }

        protected override void WndProc(ref Message m)
        {
            // 用户又双击了一次 exe：第二个实例会发这条消息过来，把窗口叫出来
            if (Program.ShowMsg != 0 && m.Msg == (int)Program.ShowMsg)
            {
                RestoreFromTray();
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_restoring) return;   // 正在从托盘恢复，别又把窗口收回去
            if (WindowState == FormWindowState.Minimized && _trayOk && _tray != null)
            {
                // 只 Hide，不碰 ShowInTaskbar：窗口一旦不可见，任务栏按钮自然就没了，
                // 而切换 ShowInTaskbar 会重建句柄，反而会破坏托盘恢复（旧 bug 的根源）
                Hide();
                if (!_trayTipShown)
                {
                    _trayTipShown = true;
                    try
                    {
                        _tray.ShowBalloonTip(2000, "双机直播助手",
                            "已缩到托盘，直播照常进行。双击图标叫回窗口，右键可以完全退出。", ToolTipIcon.Info);
                    }
                    catch { }
                }
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // 按真实尺寸居中，避免在 200% 缩放下窗口跑到屏幕外
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int x = wa.Left + (wa.Width - Width) / 2;
            int y = wa.Top + (wa.Height - Height) / 2;
            if (x < wa.Left) x = wa.Left;
            if (y < wa.Top) y = wa.Top;
            Location = new Point(x, y);
            LayoutAll();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                PeerBeacon.StopServer();
                ReleaseAll();
                if (_uiTimer != null) _uiTimer.Dispose();
                if (_cleanTimer != null) _cleanTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
