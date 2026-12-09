using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Windows.Forms;

namespace PetitPlanetTool
{
    public class MainForm : Form
    {
        // 配色（暗色现代）
        private static readonly Color Bg = Color.FromArgb(0x1E, 0x1F, 0x29);
        private static readonly Color Card = Color.FromArgb(0x2A, 0x2C, 0x3A);
        private static readonly Color CardHover = Color.FromArgb(0x32, 0x35, 0x46);
        private static readonly Color Border = Color.FromArgb(0x3A, 0x3D, 0x4E);
        private static readonly Color TextMain = Color.FromArgb(0xE4, 0xE6, 0xF0);
        private static readonly Color TextSub = Color.FromArgb(0xA0, 0xA3, 0xB4);
        private static readonly Color Accent = Color.FromArgb(0x7C, 0x5C, 0xFF);
        private static readonly Color Green = Color.FromArgb(0x00, 0xC8, 0x96);
        private static readonly Color Red = Color.FromArgb(0xFF, 0x5C, 0x5C);

        private const string GameProcess = "PetitPlanet";

        // 编译期由 csproj 的 <Version> 决定，可在命令行用 -p:Version=x.y.z 覆盖
        internal static readonly string AppVersion = ReadAppVersion();

        private static string ReadAppVersion()
        {
            var asm = typeof(MainForm).Assembly;
            var info = asm.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var plus = info.IndexOf('+');
                return plus > 0 ? info[..plus] : info;
            }
            return asm.GetName().Version?.ToString(3) ?? "0.0.0";
        }

        private readonly MemoryService _memory = new();
        private GamepadService _gamepad;
        private readonly System.Windows.Forms.Timer _pollTimer;

        private Label _titleLabel;
        private Label _statusDot;
        private Label _statusText;
        private Label _fpsValue;
        private ToggleSwitch _fpsToggle;
        private ToggleSwitch _gamepadToggle;
        private ToggleSwitch _touchToggle;
        private Label _touchStatus;
        private Button _cursorBtn;
        private Button _clickBtn;
        private bool _capturingCursor;
        private bool _capturingClick;
        private int _cursorButton = 0x20000;  // 触发光标按键，默认 RT
        private int _clickButton = 0x0080;    // 鼠标左键按键，默认 R3
        private int _wheelMode = 1;           // 滚轮方式：0=方向键 1=左摇杆（默认左摇杆）
        private int _cursorStick = 0;         // 控制光标摇杆：0=右摇杆 1=左摇杆（默认右摇杆）
        private bool _dsNoCursor;             // PS5 手柄上屏蔽触发键模拟光标（改用触摸板）
        private bool _cursorBlockView;        // 呼出光标时切键鼠屏蔽视角（默认关，因切键鼠会导致部分界面呼不出鼠标）
        private int _touchSensitivity = 100;  // PS 手柄触控板灵敏度（30~300）
        private int _touchDeadzone = 0;       // PS 手柄触控板防抖像素（0~12）
        private bool _dsEnhanced = false;     // 蓝牙增强模式（切 0x31 报告，触控板需要；个别情况下游戏读不到手柄）
        private bool _restoringConfig;        // 启动恢复开关状态时，抑制 CheckedChanged 副作用
        private bool _fpsEnabled;             // 帧率解锁开关持久化状态
        private bool _gamepadEnabled;         // 手柄模式开关持久化状态
        private bool _touchEnabled;           // 触屏模式开关持久化状态
        private Process? _gameProcess;        // 缓存的游戏进程对象（避免每 tick 全量枚举）
        private int _pollCount;               // 轮询计数（降频扫描用）
        private bool _forceScan;              // 强制下次扫描
        private bool _scanRan;                // 本轮是否真的扫描过
        private bool _gameSeen;               // 游戏是否出现过（自动退出用）
        private bool _autoExit;               // 游戏退出后自动退出工具箱
        private bool _autoStart;              // 启动工具箱时自动启动游戏
        private bool _inputDebug;             // 打印输入诊断日志（默认关）
        private bool _bgFpsEnabled;           // 后台降帧开关
        private int _bgFps = 30;              // 后台降帧目标帧率
        private FlowLayoutPanel _scroll;      // 主内容流式容器
        private ToggleSwitch _bgToggle;       // 后台降帧开关控件
        private NoWheelTrackBar _bgSlider;       // 后台降帧滑块
        private NoWheelTrackBar _sensSlider;     // 触控板灵敏度滑块
        private NoWheelTrackBar _deadSlider;     // 触控板防抖滑块
        private CheckBox _dsEnhancedBox;      // 蓝牙增强模式复选框
        private CheckBox _autoStartBox;       // 自动启动游戏复选框
        private CheckBox _autoExitBox;        // 自动退出复选框
        private CheckBox _inputDebugBox;      // 输入诊断日志复选框
        private Form _logForm;                // 独立日志窗口（默认不打开）
        private RichTextBox _logBox;          // 实时日志显示
        private System.Windows.Forms.Timer _logTimer;
        private Button _logPauseBtn;
        private long _logOffset;              // 已读取到的文件字节位置
        private bool _logInit;                // 是否已完成首次定位（跳过历史日志）
        private bool _logPaused;              // 暂停滚动
        private readonly System.Text.Decoder _logDecoder = System.Text.Encoding.UTF8.GetDecoder();
        private static readonly string LogPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PetitPlanetTool_gamepad.log");

        private readonly HideUIService _hideUI = new HideUIService(); // 隐藏界面（零注入）
        private ToggleSwitch _hideAllToggle;
        private ToggleSwitch[] _hidePartToggles;
        private Label _hideStatus;
        private bool _f10Down;            // F10 按下沿检测
        private NoWheelTrackBar _fpsSlider;
        private Label _gamepadStatus;
        private Label _injectStatus;
        private Label _gamepadDetect;
        private Button _btnLaunch;
        private Button _btnBrowse;
        private Label _pathLabel;

        private int _targetFps = 240;
        private bool _gamepadRequested;
        private bool _gamepadInjected;
        private bool _fpsAttached;
        private string _gamePath = "";

        private const string RegKey = @"Software\PetitPlanetTool";

        // ---- XInput 手柄检测（遍历 4 槽位） ----
        [StructLayout(LayoutKind.Sequential)]
        private struct XINPUT_GAMEPAD
        {
            public ushort wButtons;
            public byte bLeftTrigger;
            public byte bRightTrigger;
            public short sThumbLX;
            public short sThumbLY;
            public short sThumbRX;
            public short sThumbRY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XINPUT_STATE
        {
            public uint dwPacketNumber;
            public XINPUT_GAMEPAD Gamepad;
        }

        private delegate uint XInputGetStateDelegate(uint dwUserIndex, out XINPUT_STATE pState);

        private static XInputGetStateDelegate _xinputGetState;

        private static void InitXInput()
        {
            var lib = Native.LoadLibrary("XInput1_4.dll");
            if (lib == IntPtr.Zero) lib = Native.LoadLibrary("XInput1_3.dll");
            if (lib == IntPtr.Zero) lib = Native.LoadLibrary("XInput9_1_0.dll");
            if (lib != IntPtr.Zero)
            {
                var proc = Native.GetProcAddress(lib, "XInputGetState");
                if (proc != IntPtr.Zero)
                    _xinputGetState = Marshal.GetDelegateForFunctionPointer<XInputGetStateDelegate>(proc);
            }
        }

        /// 当前接着的手柄清单，给界面显示用
        private static string DescribeGamepads()
        {
            var parts = new List<string>();
            switch (DualSensePresence.Current)
            {
                case DualSensePresence.Link.Usb: parts.Add("DualSense（USB）"); break;
                case DualSensePresence.Link.Bluetooth: parts.Add("DualSense（蓝牙）"); break;
            }
            if (_xinputGetState != null)
            {
                for (uint slot = 0; slot < 4; slot++)
                {
                    if (_xinputGetState(slot, out _) == 0)
                        parts.Add($"Xbox 手柄（槽位 {slot + 1}）");
                }
            }
            return parts.Count == 0 ? "手柄：未检测到" : "手柄：" + string.Join(" + ", parts);
        }

        // 捕获手柄按下的按键（含扳机）或键盘键，返回按键值，没有按下返回 0
        private static int CaptureGamepadButton()
        {
            if (_xinputGetState != null)
            {
                for (uint slot = 0; slot < 4; slot++)
                {
                    XINPUT_STATE st;
                    if (_xinputGetState(slot, out st) == 0)
                    {
                        if (st.Gamepad.wButtons != 0)
                            return st.Gamepad.wButtons;
                        if (st.Gamepad.bLeftTrigger > 100)
                            return 0x10000;  // LT
                        if (st.Gamepad.bRightTrigger > 100)
                            return 0x20000;  // RT
                    }
                }
            }

            // 键盘键（飞智等手柄背键映射到键盘键时用），编码 0x30000 + 虚拟键码
            for (int vk = 8; vk <= 254; vk++)
            {
                if (vk >= 0x01 && vk <= 0x06) continue;  // 跳过鼠标键
                if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0)
                    return 0x30000 + vk;
            }
            return 0;
        }

        public MainForm()
        {
            _gamepad = new GamepadService();
            LoadConfig();
            InitXInput();
            DualSensePresence.StartMonitor();

            // 关闭软件时通知 DLL 恢复 hook 并卸载
            FormClosing += (s, e) =>
            {
                try
                {
                    _hideUI.Restore();   // 隐藏界面还原
                    using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                    key?.SetValue("Shutdown", 1);
                }
                catch { }
            };

            Text = "星布谷地工具箱";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(660, 960);
            BackColor = Bg;
            Font = new Font("Microsoft YaHei UI", 9F);

            BuildUi();

            if (!string.IsNullOrWhiteSpace(_gamePath))
                _pathLabel.Text = "游戏路径：" + _gamePath;

            // 恢复持久化的开关状态（不触发注入，等游戏进程出现后由轮询自动挂上）
            _restoringConfig = true;
            try
            {
                _fpsToggle.Checked = _fpsEnabled;
                _gamepadToggle.Checked = _gamepadEnabled;
                _touchToggle.Checked = _touchEnabled;
            }
            finally { _restoringConfig = false; }
            _fpsSlider.Value = Math.Clamp(_targetFps, _fpsSlider.Minimum, _fpsSlider.Maximum);
            _fpsValue.Text = _fpsSlider.Value + " 帧";
            if (_gamepadToggle.Checked) _gamepadRequested = true;
            if (_touchToggle.Checked) _gamepadRequested = true;

            // 启动工具箱时自动启动游戏（等窗口显示出来再启动，避免句柄未创建就调 BeginInvoke 闪退）
            Shown += (s, e) =>
            {
                // 延迟到布局/焦点处理完：清焦点 + 按内容实际高度调整窗口，保证所有卡片一页放下
                BeginInvoke(new Action(() =>
                {
                    ActiveControl = null;
                    AutoFitHeight();
                }));
                if (_autoStart) LaunchGame();
            };
            // Form 激活时 WinForms 会滚动 active control 到视野导致"滑动变回去"，这里恢复
            Activated += (s, e) => ActiveControl = null;

            _pollTimer = new System.Windows.Forms.Timer { Interval = 100 };
            _pollTimer.Tick += (_, _) => Poll();
            _pollTimer.Start();
            Poll();

            // 日志增量读取（与轮询分开，避免 100ms 频率下频繁开文件）
            _logTimer = new System.Windows.Forms.Timer { Interval = 400 };
            _logTimer.Tick += (_, _) => PumpLog();
            _logTimer.Start();
            PumpLog();
        }

        private void BuildUi()
        {
            // ---- 标题栏 ----
            var titleBar = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.FromArgb(0x24, 0x25, 0x31) };
            titleBar.MouseDown += TitleBar_MouseDown;

            _titleLabel = new Label
            {
                Text = "星布谷地工具箱",
                ForeColor = TextMain,
                Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(16, 12),
                BackColor = Color.FromArgb(0x24, 0x25, 0x31)
            };
            titleBar.Controls.Add(_titleLabel);

            var verLabel = new Label
            {
                Text = "v" + AppVersion,
                ForeColor = TextSub,
                Font = new Font("Microsoft YaHei UI", 8.5F),
                AutoSize = true,
                Location = new Point(_titleLabel.Right + 8, 18),
                BackColor = Color.FromArgb(0x24, 0x25, 0x31)
            };
            titleBar.Controls.Add(verLabel);

            var closeBtn = MakeTitleButton("✕", Red, (s, e) => Close());
            closeBtn.Tag = 44;
            closeBtn.Location = new Point(ClientSize.Width - 44, 0);
            titleBar.Controls.Add(closeBtn);

            var minBtn = MakeTitleButton("—", TextSub, (s, e) => WindowState = FormWindowState.Minimized);
            minBtn.Tag = 88;
            minBtn.Location = new Point(ClientSize.Width - 88, 0);
            titleBar.Controls.Add(minBtn);

            var aboutBtn = MakeTitleButton("关于", TextSub, (s, e) => ShowAbout());
            aboutBtn.Size = new Size(64, 44);
            aboutBtn.Font = new Font("Microsoft YaHei UI", 9F);
            aboutBtn.Tag = 152;
            aboutBtn.Location = new Point(ClientSize.Width - 152, 0);
            titleBar.Controls.Add(aboutBtn);

            var resetBtn = MakeTitleButton("恢复默认", TextSub, (s, e) => RestoreDefaults());
            resetBtn.Size = new Size(88, 44);
            resetBtn.Font = new Font("Microsoft YaHei UI", 8F);
            resetBtn.Tag = 248;
            resetBtn.Location = new Point(ClientSize.Width - 248, 0);
            titleBar.Controls.Add(resetBtn);

            // 主内容流式滚动容器：卡片自动垂直排列，超出自动滚动
            _scroll = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = false,
                BackColor = Bg,
                Padding = new Padding(14, 12, 14, 12)
            };

            // Dock 按反向 z-order 执行（后 Add 的先 Dock）：Fill 必须先 Add，Top 的标题栏最后 Add
            Controls.Add(_scroll);
            Controls.Add(titleBar);

            const int CardW = 622;

            // ---- 游戏状态区 ----
            var statusCard = MakeCard(CardW);
            statusCard.Margin = new Padding(0, 0, 0, 12);

            var statusHead = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, BackColor = Card, Margin = new Padding(0), Width = CardW - 28 };
            statusHead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            statusHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _statusDot = new Label { Text = "●", ForeColor = TextSub, Font = new Font("Microsoft YaHei UI", 12F), AutoSize = true, Margin = new Padding(0) };
            _statusText = new Label { Text = "未检测到游戏", ForeColor = TextSub, Font = new Font("Microsoft YaHei UI", 10F), AutoSize = true, Margin = new Padding(6, 2, 0, 0) };
            var statusLeft = MakeRow();
            statusLeft.Controls.Add(_statusDot);
            statusLeft.Controls.Add(_statusText);
            _btnBrowse = MakeButton("浏览", CardHover);
            _btnBrowse.Size = new Size(64, 30);
            _btnBrowse.ForeColor = TextMain;
            _btnBrowse.Margin = new Padding(0, 0, 8, 0);
            _btnBrowse.Click += (s, e) => BrowseGamePath();
            _btnLaunch = MakeButton("启动游戏", Accent);
            _btnLaunch.Size = new Size(96, 30);
            _btnLaunch.Margin = new Padding(0);
            _btnLaunch.Click += (s, e) => LaunchGame();
            var statusBtns = MakeRow();
            statusBtns.Controls.Add(_btnBrowse);
            statusBtns.Controls.Add(_btnLaunch);
            statusHead.Controls.Add(statusLeft, 0, 0);
            statusHead.Controls.Add(statusBtns, 1, 0);
            statusCard.Controls.Add(statusHead);

            _injectStatus = new Label { Text = "手柄：未注入", ForeColor = TextSub, Font = new Font("Microsoft YaHei UI", 9F), AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            statusCard.Controls.Add(_injectStatus);

            _scroll.Controls.Add(statusCard);

            // ---- FPS 卡片 ----
            var fpsCard = MakeCard(CardW);
            fpsCard.Margin = new Padding(0, 0, 0, 12);
            _fpsToggle = new ToggleSwitch { Margin = new Padding(0) };
            _fpsToggle.CheckedChanged += (s, on) =>
            {
                _fpsSlider.Enabled = on;
                _fpsValue.ForeColor = on ? Accent : TextSub;
                _fpsEnabled = on;
                SaveFps();
                if (_restoringConfig) return;
                if (on) AttachFps(); else DetachFps();
            };
            AddCardTitle(fpsCard, "帧率解锁", "解除 60 FPS 上限", _fpsToggle);

            var fpsLabelRow = MakeRow();
            fpsLabelRow.Controls.Add(new Label { Text = "目标帧率", ForeColor = TextSub, AutoSize = true, Margin = new Padding(0, 0, 8, 0) });
            _fpsValue = new Label { Text = "240 帧", ForeColor = Accent, Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold), AutoSize = true, Margin = new Padding(0) };
            fpsLabelRow.Controls.Add(_fpsValue);
            fpsCard.Controls.Add(fpsLabelRow);

            _fpsSlider = new NoWheelTrackBar
            {
                Minimum = 30, Maximum = 360, Value = 240,
                TickStyle = TickStyle.None,
                Size = new Size(CardW - 32, 40),
                BackColor = Card,
                Margin = new Padding(0)
            };
            _fpsSlider.ValueChanged += (s, e) => { _targetFps = _fpsSlider.Value; _fpsValue.Text = _fpsSlider.Value + " 帧"; SaveFps(); };
            fpsCard.Controls.Add(_fpsSlider);

            var bgRow = MakeRow();
            bgRow.Controls.Add(new Label { Text = "切到后台时降到", ForeColor = TextMain, AutoSize = true, Margin = new Padding(0, 0, 8, 0) });
            var bgValue = new Label { Text = _bgFps + " 帧", ForeColor = Accent, Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 0) };
            bgRow.Controls.Add(bgValue);
            _bgToggle = new ToggleSwitch { Margin = new Padding(24, 0, 0, 0) };
            _bgToggle.Checked = _bgFpsEnabled;
            _bgToggle.CheckedChanged += (s, on) => { _bgFpsEnabled = on; SaveBackgroundFps(); };
            bgRow.Controls.Add(_bgToggle);
            fpsCard.Controls.Add(bgRow);

            _bgSlider = new NoWheelTrackBar
            {
                Minimum = 10, Maximum = 240, Value = _bgFps,
                TickStyle = TickStyle.None,
                Size = new Size(CardW - 32, 40),
                BackColor = Card,
                Margin = new Padding(0, 2, 0, 0)
            };
            _bgSlider.ValueChanged += (s, e) => { _bgFps = _bgSlider.Value; bgValue.Text = _bgFps + " 帧"; SaveBackgroundFps(); };
            fpsCard.Controls.Add(_bgSlider);

            _scroll.Controls.Add(fpsCard);

            // ---- 手柄卡片 ----
            var padCard = MakeCard(CardW);
            padCard.Margin = new Padding(0, 0, 0, 12);
            _gamepadToggle = new ToggleSwitch { Margin = new Padding(0) };
            _gamepadToggle.CheckedChanged += (s, on) =>
            {
                if (_restoringConfig) { _gamepadEnabled = on; return; }
                if (on) { if (_touchToggle.Checked) _touchToggle.Checked = false; EnableGamepad(); }
                else DisableGamepad();
            };
            AddCardTitle(padCard, "手柄模式", "双向自动切换（按手柄→手柄，按键盘→键鼠）", _gamepadToggle);

            _gamepadStatus = new Label { Text = "已关闭，支持键盘手柄实时切换", ForeColor = TextSub, AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
            padCard.Controls.Add(_gamepadStatus);

            var detectRow = MakeRow();
            _gamepadDetect = new Label { Text = "手柄：未检测到", ForeColor = TextSub, AutoSize = true, Margin = new Padding(0) };
            var btnOpenLog = new Button
            {
                Text = "运行日志", FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Card, ForeColor = Accent,
                Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Underline),
                AutoSize = true, Margin = new Padding(20, 0, 0, 0), Cursor = Cursors.Hand
            };
            btnOpenLog.Click += (s, e) => OpenLog();
            detectRow.Controls.Add(_gamepadDetect);
            detectRow.Controls.Add(btnOpenLog);
            padCard.Controls.Add(detectRow);

            var mappingBtn = new Button
            {
                Text = "修改模拟光标映射", FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Card, ForeColor = Accent,
                Font = new Font("Microsoft YaHei UI", 9F),
                AutoSize = true, Margin = new Padding(0, 4, 0, 4), Cursor = Cursors.Hand
            };
            mappingBtn.Click += (s, e) => ShowMappingDialog();
            padCard.Controls.Add(mappingBtn);

            var sensRow = MakeRow();
            sensRow.Controls.Add(new Label { Text = "触控板灵敏度：", ForeColor = TextMain, AutoSize = true, Margin = new Padding(0, 0, 8, 0) });
            var sensValue = new Label { Text = _touchSensitivity + "%", ForeColor = Accent, AutoSize = true, Margin = new Padding(0) };
            sensRow.Controls.Add(sensValue);
            padCard.Controls.Add(sensRow);
            _sensSlider = new NoWheelTrackBar
            {
                Minimum = 30, Maximum = 300, Value = _touchSensitivity,
                TickStyle = TickStyle.None,
                Size = new Size(CardW - 32, 40),
                BackColor = Card,
                Margin = new Padding(0)
            };
            _sensSlider.ValueChanged += (s, e) => { _touchSensitivity = _sensSlider.Value; sensValue.Text = _sensSlider.Value + "%"; SaveTouchSensitivity(); };
            padCard.Controls.Add(_sensSlider);

            var deadRow = MakeRow();
            deadRow.Controls.Add(new Label { Text = "触控板防抖：", ForeColor = TextMain, AutoSize = true, Margin = new Padding(0, 0, 8, 0) });
            var deadValue = new Label { Text = _touchDeadzone + "px", ForeColor = Accent, AutoSize = true, Margin = new Padding(0) };
            deadRow.Controls.Add(deadValue);
            padCard.Controls.Add(deadRow);
            _deadSlider = new NoWheelTrackBar
            {
                Minimum = 0, Maximum = 12, Value = _touchDeadzone,
                TickStyle = TickStyle.None,
                Size = new Size(CardW - 32, 40),
                BackColor = Card,
                Margin = new Padding(0)
            };
            _deadSlider.ValueChanged += (s, e) => { _touchDeadzone = _deadSlider.Value; deadValue.Text = _deadSlider.Value + "px"; SaveTouchDeadzone(); };
            padCard.Controls.Add(_deadSlider);

            // 蓝牙增强模式：只有切到 0x31 报告触控板才有数据；万一游戏因此读不到手柄，可关掉退回普通模式
            _dsEnhancedBox = new CheckBox
            {
                Text = "蓝牙增强模式（触控板需要）",
                ForeColor = TextMain,
                BackColor = Card,
                Checked = _dsEnhanced,
                AutoSize = true,
                Margin = new Padding(0, 4, 0, 0)
            };
            _dsEnhancedBox.CheckedChanged += (s, e) => { _dsEnhanced = _dsEnhancedBox.Checked; SaveDsEnhanced(); };
            padCard.Controls.Add(_dsEnhancedBox);

            _scroll.Controls.Add(padCard);

            // ---- 触屏模式卡片 ----
            var touchCard = MakeCard(CardW);
            touchCard.Margin = new Padding(0, 0, 0, 12);
            _touchToggle = new ToggleSwitch { Margin = new Padding(0) };
            _touchToggle.CheckedChanged += (s, on) =>
            {
                SaveTouchMode(on ? 1 : 0);
                _touchStatus.Text = on ? "已开启，平板串流可用" : "已关闭";
                _touchStatus.ForeColor = on ? Green : TextSub;
                _touchEnabled = on;
                if (_restoringConfig) return;
                if (on && _gamepadToggle.Checked) _gamepadToggle.Checked = false;
                if (on)
                {
                    var proc = FindGame();
                    if (proc != null && !_gamepadInjected)
                    {
                        if (TryInjectGamepad(proc.Id)) { _injectStatus.Text = "手柄：已注入"; _injectStatus.ForeColor = Green; }
                        else MessageBox.Show(_gamepad.LastError, "星布谷地工具箱", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            };
            AddCardTitle(touchCard, "触屏模式", "平板/串流场景", _touchToggle);
            _touchStatus = new Label { Text = "已关闭", ForeColor = TextSub, AutoSize = true, Margin = new Padding(0) };
            touchCard.Controls.Add(_touchStatus);
            _scroll.Controls.Add(touchCard);

            // ---- 隐藏界面卡片 ----
            var hideCard = MakeCard(CardW);
            hideCard.Margin = new Padding(0, 0, 0, 12);
            var hideTitle = new Label { Text = "隐藏界面", ForeColor = TextMain, Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
            hideCard.Controls.Add(hideTitle);
            var hideSub = new Label { Text = "F10 全部隐藏，可单独隐藏部件", ForeColor = TextSub, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
            hideCard.Controls.Add(hideSub);

            var hideRow1 = MakeRow();
            var allLabel = new Label { Text = "全部隐藏", ForeColor = TextMain, AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
            _hideAllToggle = new ToggleSwitch { Margin = new Padding(0, 0, 20, 0) };
            _hideAllToggle.CheckedChanged += (s, on) => _hideUI.SetAllHidden(on);
            hideRow1.Controls.Add(allLabel);
            hideRow1.Controls.Add(_hideAllToggle);
            hideCard.Controls.Add(hideRow1);

            _hidePartToggles = new ToggleSwitch[HideUIService.Parts.Length];
            var partsRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,               // 内容超宽自动换行，避免最后一项被截断
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Card,
                Width = CardW - 28,               // 固定为卡片内容宽度，触发换行
                Margin = new Padding(0)
            };
            for (var i = 0; i < HideUIService.Parts.Length; i++)
            {
                var idx = i;
                var lbl = new Label { Text = HideUIService.Parts[i].label, ForeColor = TextMain, AutoSize = true, Margin = new Padding(0, 0, 6, 0) };
                var tg = new ToggleSwitch { Margin = new Padding(0, 0, 20, 0) };
                tg.CheckedChanged += (s, on) => _hideUI.SetPart(idx, on);
                partsRow.Controls.Add(lbl);
                partsRow.Controls.Add(tg);
                _hidePartToggles[i] = tg;
            }
            hideCard.Controls.Add(partsRow);

            _hideStatus = new Label { Text = "未启用", ForeColor = TextSub, AutoSize = true, Margin = new Padding(0, 2, 0, 0) };
            hideCard.Controls.Add(_hideStatus);
            _scroll.Controls.Add(hideCard);

            // ---- 底部：路径 + 提示 ----
            _pathLabel = new Label
            {
                Text = "游戏路径：未设置（点右上角「浏览」选择 PetitPlanet.exe）",
                ForeColor = TextSub,
                AutoSize = false,
                Size = new Size(CardW, 20),
                BackColor = Bg,
                AutoEllipsis = true
            };
            _pathLabel.Margin = new Padding(0, 4, 0, 6);
            _scroll.Controls.Add(_pathLabel);

            // 底部两个选项横向排
            var bottomRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                BackColor = Bg,
                Margin = new Padding(0, 0, 0, 12)
            };
            _scroll.Controls.Add(bottomRow);

            // 自动启动游戏
            _autoStartBox = new CheckBox
            {
                Text = "启动工具箱时自动启动游戏",
                ForeColor = TextMain,
                BackColor = Bg,
                Checked = _autoStart,
                AutoSize = true,
                Margin = new Padding(0, 3, 40, 3)
            };
            _autoStartBox.CheckedChanged += (s, e) => { _autoStart = _autoStartBox.Checked; SaveAutoStart(); };
            bottomRow.Controls.Add(_autoStartBox);

            // 游戏退出后自动退出工具箱
            _autoExitBox = new CheckBox
            {
                Text = "游戏退出后关闭工具箱",
                ForeColor = TextMain,
                BackColor = Bg,
                Checked = _autoExit,
                AutoSize = true,
                Margin = new Padding(0, 3, 0, 3)
            };
            _autoExitBox.CheckedChanged += (s, e) => { _autoExit = _autoExitBox.Checked; SaveAutoExit(); };
            bottomRow.Controls.Add(_autoExitBox);

            // 输入诊断日志（手柄/键盘活动状态变化时打日志，默认关）
            _inputDebugBox = new CheckBox
            {
                Text = "输入诊断日志",
                ForeColor = TextMain,
                BackColor = Bg,
                Checked = _inputDebug,
                AutoSize = true,
                Margin = new Padding(40, 3, 0, 3)
            };
            _inputDebugBox.CheckedChanged += (s, e) => { _inputDebug = _inputDebugBox.Checked; SaveInputDebug(); };
            bottomRow.Controls.Add(_inputDebugBox);

        }

        // 按内容实际高度调整窗口高度，保证所有卡片一页放下（不超过屏幕工作区高度）
        private void AutoFitHeight()
        {
            int contentH = 0;
            foreach (Control c in _scroll.Controls)
            {
                int b = c.Bottom + c.Margin.Bottom;
                if (b > contentH) contentH = b;
            }
            contentH += _scroll.Padding.Top + _scroll.Padding.Bottom;

            const int titleH = 44; // 标题栏高度
            int want = contentH + titleH + 4;
            int max = Screen.PrimaryScreen.WorkingArea.Height;
            if (want > max) want = max;

            ClientSize = new Size(ClientSize.Width, want);
        }

        // ---------- 轮询 ----------

        private void Poll()
        {
            // 触发光标按键捕获
            if (_capturingCursor)
            {
                int btn = CaptureGamepadButton();
                if (btn != 0)
                {
                    _cursorButton = btn;
                    SaveCursorButton();
                    _capturingCursor = false;
                    _cursorBtn.Text = ButtonName(btn) + "（点击修改）";
                    _cursorBtn.ForeColor = Accent;
                    _pollTimer.Interval = 100;
                }
            }

            // 鼠标按下按键捕获
            if (_capturingClick)
            {
                int btn = CaptureGamepadButton();
                if (btn != 0)
                {
                    _clickButton = btn;
                    SaveClickButton();
                    _capturingClick = false;
                    _clickBtn.Text = ButtonName(btn) + "（点击修改）";
                    _clickBtn.ForeColor = Accent;
                    _pollTimer.Interval = 100;
                }
            }

            // 手柄检测（与游戏是否运行无关）：显示当前连着的手柄型号与连接方式
            string gpText = DescribeGamepads();
            if (_gamepadDetect.Text != gpText)
            {
                _gamepadDetect.Text = gpText;
                _gamepadDetect.ForeColor = gpText.Contains("未检测到") ? TextSub : Green;
            }

            _scanRan = false;
            var proc = GetGame();
            if (proc == null)
            {
                // 降频跳过的那几个 tick 不算"游戏没了"，避免误触发自动退出/误清缓存
                if (!_scanRan) return;

                // 游戏真没了：释放内存写入句柄 + 地址，避免重开游戏残留旧状态
                if (_fpsAttached || _memory.Attached) { _memory.Detach(); _fpsAttached = false; }

                // 游戏退出后清掉临时目录里积压的旧 DLL（当前这份留着给下次注入用）
                GamepadService.CleanupOldDlls(_gamepad.DllPath);

                // 游戏退出后自动退出工具箱
                if (_autoExit && _gameSeen) { Close(); return; }
                _gameSeen = false;

                _statusDot.ForeColor = TextSub;
                _statusText.Text = "未检测到游戏";
                _statusText.ForeColor = TextSub;
                _gamepadInjected = false;
                _injectStatus.Text = "手柄：未注入";
                _injectStatus.ForeColor = TextSub;
                _btnLaunch.Text = "启动游戏";
                _btnLaunch.Enabled = true;
                _btnLaunch.BackColor = Accent;
                _hideUI.Tick(false, 0);
                // 游戏关闭后回弹隐藏界面开关
                if (_hideAllToggle.Checked) _hideAllToggle.Checked = false;
                if (_hidePartToggles != null)
                    foreach (var t in _hidePartToggles)
                        if (t.Checked) t.Checked = false;
                _hideStatus.Text = "未启用";
                _hideStatus.ForeColor = TextSub;
                return;
            }
            _gameSeen = true;

            _statusDot.ForeColor = Green;
            _statusText.Text = $"游戏运行中 (PID {proc.Id})";
            _statusText.ForeColor = TextMain;
            _btnLaunch.Text = "游戏运行中";
            _btnLaunch.Enabled = true;
            _btnLaunch.BackColor = Green;
            _btnLaunch.ForeColor = Color.White;

            // 注入状态
            if (_gamepadInjected)
            {
                _injectStatus.Text = "手柄：已注入";
                _injectStatus.ForeColor = Green;
            }
            else
            {
                _injectStatus.Text = "手柄：未注入";
                _injectStatus.ForeColor = TextSub;
            }

            // 隐藏界面
            _hideUI.Tick(true, proc.Id);

            // F10 热键（只在游戏前台时生效）
            bool f10 = (Native.GetAsyncKeyState(0x79) & 0x8000) != 0;
            if (f10 && !_f10Down)
            {
                var fg = Native.GetForegroundWindow();
                uint fgPid;
                Native.GetWindowThreadProcessId(fg, out fgPid);
                if (fgPid == proc.Id)
                    _hideAllToggle.Checked = !_hideAllToggle.Checked;
            }
            _f10Down = f10;

            // 隐藏界面状态文字
            bool anyHidePart = false;
            if (_hidePartToggles != null)
                foreach (var t in _hidePartToggles)
                    if (t.Checked) { anyHidePart = true; break; }
            if (_hideAllToggle.Checked || anyHidePart)
            {
                switch (_hideUI.St)
                {
                    case HideUIService.State.Searching: _hideStatus.Text = "正在查找界面..."; _hideStatus.ForeColor = Accent; break;
                    case HideUIService.State.Ready: _hideStatus.Text = "已就绪"; _hideStatus.ForeColor = Green; break;
                    case HideUIService.State.NotFound: _hideStatus.Text = _hideUI.LastError; _hideStatus.ForeColor = Red; break;
                    default: _hideStatus.Text = "等待游戏加载..."; _hideStatus.ForeColor = TextSub; break;
                }
            }

            // FPS 保持
            if (_fpsToggle.Checked)
            {
                if (!_fpsAttached && !_memory.Attached)
                {
                    if (_memory.Start(proc.Id))
                        _fpsAttached = true;
                    else
                        _fpsAttached = false;
                }
                if (_memory.Attached)
                    _memory.Update(CurrentTargetFps(proc.Id));
            }

            // 手柄自动注入（提前开启的情况下）
            if (_gamepadRequested && !_gamepadInjected)
            {
                if (TryInjectGamepad(proc.Id))
                {
                    _gamepadStatus.Text = "已开启，支持键盘手柄实时切换";
                    _gamepadStatus.ForeColor = Green;
                    _injectStatus.Text = "手柄：已注入";
                    _injectStatus.ForeColor = Green;
                }
            }
        }

        private Process? FindGame()
        {
            Process? found = null;
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    if (p.ProcessName.Equals(GameProcess, StringComparison.OrdinalIgnoreCase))
                    {
                        if (found == null) found = p;
                        else p.Dispose();
                    }
                    else p.Dispose();
                }
            }
            catch { }
            return found;
        }

        // 带缓存 + 降频的游戏进程查找：找到后缓存 Process 只查 HasExited，不再每次枚举进程列表
        private Process? GetGame()
        {
            _pollCount++;
            if (_gameProcess != null)
            {
                try
                {
                    if (!_gameProcess.HasExited) return _gameProcess;
                }
                catch { }
                _gameProcess.Dispose();
                _gameProcess = null;
                _forceScan = true;
            }
            if (!_forceScan && _pollCount != 1 && _pollCount % 10 != 0) return null;
            _scanRan = true;
            return _gameProcess = FindGame();
        }

        // 后台降帧：游戏窗口不在前台时降到 _bgFps（取 min 不会比前台还高）
        private int CurrentTargetFps(int gamePid)
        {
            if (!_bgFpsEnabled) return _targetFps;
            var fg = Native.GetForegroundWindow();
            uint fgPid;
            Native.GetWindowThreadProcessId(fg, out fgPid);
            if (fgPid == gamePid) return _targetFps;
            return Math.Min(_bgFps, _targetFps);
        }

        private void AttachFps()
        {
            var proc = FindGame();
            if (proc != null)
            {
                if (_memory.Start(proc.Id))
                    _fpsAttached = true;
            }
        }

        private void DetachFps()
        {
            _memory.Detach();
            _fpsAttached = false;
        }

        private void EnableGamepad()
        {
            _gamepadRequested = true;
            SaveGamepadMode(1);
            var proc = FindGame();
            if (proc == null)
            {
                _gamepadStatus.Text = "已开启，支持键盘手柄实时切换";
                _gamepadStatus.ForeColor = TextMain;
                return;
            }

            if (TryInjectGamepad(proc.Id))
            {
                _gamepadStatus.Text = "已开启，支持键盘手柄实时切换";
                _gamepadStatus.ForeColor = Green;
                _injectStatus.Text = "手柄：已注入";
                _injectStatus.ForeColor = Green;
            }
            else
            {
                _gamepadStatus.Text = "注入失败：" + _gamepad.LastError;
                _gamepadStatus.ForeColor = Red;
                _injectStatus.Text = "手柄：注入失败";
                _injectStatus.ForeColor = Red;
                _gamepadRequested = false;
                _gamepadToggle.Checked = false;
                MessageBox.Show(_gamepad.LastError, "星布谷地工具箱", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private bool TryInjectGamepad(int pid)
        {
            if (_gamepadInjected) return true;
            if (_gamepad.Inject(pid))
            {
                _gamepadInjected = true;
                return true;
            }
            return false;
        }

        private void DisableGamepad()
        {
            _gamepadRequested = false;
            SaveGamepadMode(0);
            _gamepadStatus.Text = "已关闭，支持键盘手柄实时切换";
            _gamepadStatus.ForeColor = TextSub;
            // 不重置 _gamepadInjected：DLL 常驻游戏进程，供触屏模式共用
        }

        // 日志窗口单独开一个，默认不打开
        private void OpenLog()
        {
            if (_logForm != null && !_logForm.IsDisposed)
            {
                if (_logForm.WindowState == FormWindowState.Minimized)
                    _logForm.WindowState = FormWindowState.Normal;
                _logForm.Show();
                _logForm.BringToFront();
                _logForm.Activate();
                return;
            }

            var form = new LogForm
            {
                Text = "运行日志",
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(680, 480),
                MinimumSize = new Size(320, 220),
                BackColor = Bg,
                Font = new Font("Microsoft YaHei UI", 9F),
                ShowInTaskbar = false
            };

            var bar = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.FromArgb(0x24, 0x25, 0x31) };
            bar.MouseDown += TitleBar_MouseDown;
            var title = new Label
            {
                Text = "运行日志",
                ForeColor = TextMain,
                Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(16, 12)
            };
            title.MouseDown += TitleBar_MouseDown;
            bar.Controls.Add(title);

            var closeBtn = MakeTitleButton("✕", Red, (s, e) => form.Close());
            closeBtn.Location = new Point(form.ClientSize.Width - 44, 0);
            closeBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            bar.Controls.Add(closeBtn);

            var tip = new Label
            {
                Text = "实时读取 %TEMP%\\PetitPlanetTool_gamepad.log，只显示工具箱启动之后的内容",
                ForeColor = TextSub,
                AutoSize = false,
                Dock = DockStyle.Top,
                Height = 28,
                Padding = new Padding(16, 8, 16, 0)
            };

            var box = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(0x1A, 0x1B, 0x24),
                ForeColor = TextMain,
                Font = new Font("Consolas", 8.5F),
                WordWrap = false,
                ScrollBars = RichTextBoxScrollBars.Both,
                DetectUrls = false,
                HideSelection = false
            };

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(16, 8, 16, 8) };
            var btns = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Bg
            };

            var openDirBtn = MakeButton("打开日志位置", (s, e) =>
            {
                string dir = System.IO.Path.GetDirectoryName(LogPath)!;
                string arg = System.IO.File.Exists(LogPath) ? $"/select,\"{LogPath}\"" : $"\"{dir}\"";
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = arg, UseShellExecute = true });
                }
                catch { }
            }, 112);

            Button pauseBtn = null!;
            pauseBtn = MakeButton("暂停滚动", (s, e) =>
            {
                _logPaused = !_logPaused;
                pauseBtn.Text = _logPaused ? "继续滚动" : "暂停滚动";
                pauseBtn.ForeColor = _logPaused ? TextSub : Accent;
                if (!_logPaused) ScrollLogToEnd();
            }, 88);
            pauseBtn.ForeColor = Accent;

            var clearBtn = MakeButton("清空", (s, e) =>
            {
                box.Clear();
                ScrollLogToEnd();
            }, 64);

            var closeLogBtn = MakeButton("关闭", (s, e) => form.Close(), 64);

            btns.Controls.Add(openDirBtn);
            btns.Controls.Add(pauseBtn);
            btns.Controls.Add(clearBtn);
            btns.Controls.Add(closeLogBtn);
            bottom.Controls.Add(btns);

            var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 0, 16, 0), BackColor = Bg };
            host.Controls.Add(box);

            form.Controls.Add(host);
            form.Controls.Add(bottom);
            form.Controls.Add(tip);
            form.Controls.Add(bar);

            // 重新打开时把之前累积的日志补上：offset 一直停在本次启动的位置
            _logForm = form;
            _logBox = box;
            _logPauseBtn = pauseBtn;
            _logPaused = false;
            _logDecoder.Reset();
            box.Clear();

            form.FormClosed += (s, e) =>
            {
                _logForm = null;
                _logBox = null;
                _logPauseBtn = null;
            };

            form.Show(this);
            PumpLog();
        }

        // 增量读取 DLL 写入的日志文件，追加到界面
        private void PumpLog()
        {
            try
            {
                if (!System.IO.File.Exists(LogPath))
                {
                    if (_logOffset != 0) { _logOffset = 0; _logDecoder.Reset(); _logBox?.Clear(); }
                    _logInit = false;   // 文件还没生成，等出现时再从末尾起读
                    return;
                }

                using var fs = new System.IO.FileStream(LogPath, System.IO.FileMode.Open,
                    System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
                long len = fs.Length;

                // 首次读取直接跳到文件末尾，只显示本次启动之后写入的内容
                if (!_logInit)
                {
                    _logInit = true;
                    _logOffset = len;
                    _logDecoder.Reset();
                    return;
                }

                // 日志窗口没开就不读，offset 停在原处，下次打开时一次性补齐
                if (_logBox == null) return;

                // 文件被截断或替换：从头重来
                if (len < _logOffset) { _logOffset = 0; _logDecoder.Reset(); _logBox.Clear(); }
                if (len == _logOffset) return;

                fs.Position = _logOffset;
                var buf = new byte[len - _logOffset];
                int read = fs.Read(buf, 0, buf.Length);
                _logOffset += read;

                var chars = new char[_logDecoder.GetCharCount(buf, 0, read)];
                int n = _logDecoder.GetChars(buf, 0, read, chars, 0);
                AppendLogText(new string(chars, 0, n));
            }
            catch { }
        }

        private void AppendLogText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;

            _logBox.AppendText(text);

            // 只保留最近 400 行；留 200 行余量再裁剪，避免每帧重设整块文本
            var lines = _logBox.Lines;
            if (lines.Length > 600)
                _logBox.Lines = lines[(lines.Length - 400)..];

            if (!_logPaused) ScrollLogToEnd();
        }

        private void ScrollLogToEnd()
        {
            _logBox.SelectionStart = _logBox.TextLength;
            _logBox.SelectionLength = 0;
            _logBox.ScrollToCaret();
        }

        private void ShowMappingDialog()
        {
            var dlg = new Form
            {
                Text = "模拟光标映射",
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(400, 350),
                BackColor = Bg,
                Font = new Font("Microsoft YaHei UI", 9F),
                ShowInTaskbar = false
            };

            var bar = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.FromArgb(0x24, 0x25, 0x31) };
            var title = new Label
            {
                Text = "模拟光标映射",
                ForeColor = TextMain,
                Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(16, 12)
            };
            bar.Controls.Add(title);
            var close = MakeTitleButton("✕", Red, (s, e) => dlg.Close());
            close.Location = new Point(dlg.ClientSize.Width - 44, 0);
            bar.Controls.Add(close);
            dlg.Controls.Add(bar);

            // 触发光标
            var cLabel = new Label { Text = "触发光标：", ForeColor = TextMain, AutoSize = true, Location = new Point(20, 62) };
            dlg.Controls.Add(cLabel);
            _cursorBtn = new Button
            {
                Text = ButtonName(_cursorButton) + "（点此修改）",
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Bg,
                ForeColor = Accent,
                Font = new Font("Microsoft YaHei UI", 9F),
                AutoSize = true,
                Location = new Point(110, 58),
                Cursor = Cursors.Hand
            };
            _cursorBtn.Click += (s, e) => { _capturingCursor = true; _cursorBtn.Text = "请按手柄按键..."; _cursorBtn.ForeColor = Red; _pollTimer.Interval = 30; };
            dlg.Controls.Add(_cursorBtn);

            // 控制光标（摇杆选择）
            var stLabel = new Label { Text = "控制光标：", ForeColor = TextMain, AutoSize = true, Location = new Point(20, 102) };
            dlg.Controls.Add(stLabel);
            var rightStickBtn = new Button
            {
                Text = "右摇杆",
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Bg,
                ForeColor = _cursorStick == 0 ? Accent : TextSub,
                Font = new Font("Microsoft YaHei UI", 9F),
                AutoSize = true,
                Location = new Point(110, 98),
                Cursor = Cursors.Hand
            };
            var leftStickBtn = new Button
            {
                Text = "左摇杆",
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Bg,
                ForeColor = _cursorStick == 1 ? Accent : TextSub,
                Font = new Font("Microsoft YaHei UI", 9F),
                AutoSize = true,
                Location = new Point(190, 98),
                Cursor = Cursors.Hand
            };
            rightStickBtn.Click += (s, e) => { _cursorStick = 0; SaveCursorStick(); rightStickBtn.ForeColor = Accent; leftStickBtn.ForeColor = TextSub; };
            leftStickBtn.Click += (s, e) => { _cursorStick = 1; SaveCursorStick(); leftStickBtn.ForeColor = Accent; rightStickBtn.ForeColor = TextSub; };
            dlg.Controls.Add(rightStickBtn);
            dlg.Controls.Add(leftStickBtn);

            // 鼠标按下
            var kLabel = new Label { Text = "鼠标按下：", ForeColor = TextMain, AutoSize = true, Location = new Point(20, 142) };
            dlg.Controls.Add(kLabel);
            _clickBtn = new Button
            {
                Text = ButtonName(_clickButton) + "（点此修改）",
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Bg,
                ForeColor = Accent,
                Font = new Font("Microsoft YaHei UI", 9F),
                AutoSize = true,
                Location = new Point(110, 138),
                Cursor = Cursors.Hand
            };
            _clickBtn.Click += (s, e) => { _capturingClick = true; _clickBtn.Text = "请按手柄按键..."; _clickBtn.ForeColor = Red; _pollTimer.Interval = 30; };
            dlg.Controls.Add(_clickBtn);

            // 滚轮方式
            var wLabel = new Label { Text = "滚轮方式：", ForeColor = TextMain, AutoSize = true, Location = new Point(20, 182) };
            dlg.Controls.Add(wLabel);
            var dpadBtn = new Button
            {
                Text = "方向键(上下)",
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Bg,
                ForeColor = _wheelMode == 0 ? Accent : TextSub,
                Font = new Font("Microsoft YaHei UI", 9F),
                AutoSize = true,
                Location = new Point(110, 178),
                Cursor = Cursors.Hand
            };
            var stickBtn = new Button
            {
                Text = "左摇杆",
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Bg,
                ForeColor = _wheelMode == 1 ? Accent : TextSub,
                Font = new Font("Microsoft YaHei UI", 9F),
                AutoSize = true,
                Location = new Point(220, 178),
                Cursor = Cursors.Hand
            };
            dpadBtn.Click += (s, e) => { _wheelMode = 0; SaveWheelMode(); dpadBtn.ForeColor = Accent; stickBtn.ForeColor = TextSub; };
            stickBtn.Click += (s, e) => { _wheelMode = 1; SaveWheelMode(); stickBtn.ForeColor = Accent; dpadBtn.ForeColor = TextSub; };
            dlg.Controls.Add(dpadBtn);
            dlg.Controls.Add(stickBtn);

            // 说明（固定宽度自动换行，避免高 DPI 下文字超出窗口）
            var hint = new Label
            {
                Text = "PS手柄请使用触摸板滑动光标，按下点击",
                ForeColor = TextSub,
                AutoSize = false,
                Size = new Size(360, 24),
                Location = new Point(20, 214)
            };
            dlg.Controls.Add(hint);

            // PS5 手柄上屏蔽触发键模拟光标，改由触摸板负责（可选）
            var dsBox = new CheckBox
            {
                Text = "PS5 手柄上屏蔽模拟光标（改用触摸板）",
                ForeColor = TextMain,
                BackColor = Bg,
                Checked = _dsNoCursor,
                AutoSize = false,
                Size = new Size(360, 22),
                Location = new Point(20, 246)
            };
            dsBox.CheckedChanged += (s, e) => { _dsNoCursor = dsBox.Checked; SaveDsNoCursor(); };
            dlg.Controls.Add(dsBox);

            // 确定
            var ok = new Button
            {
                Text = "确定",
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Accent,
                ForeColor = Color.White,
                Size = new Size(88, 32),
                Location = new Point(dlg.ClientSize.Width - 118, 290),
                Font = new Font("Microsoft YaHei UI", 9F),
                Cursor = Cursors.Hand
            };
            ok.Click += (s, e) => dlg.Close();
            dlg.Controls.Add(ok);

            // 重置本窗口里的全部映射项
            var reset = new Button
            {
                Text = "重置",
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Card,
                ForeColor = TextMain,
                Size = new Size(88, 32),
                Location = new Point(ok.Left - 96, 290),
                Font = new Font("Microsoft YaHei UI", 9F),
                Cursor = Cursors.Hand
            };
            reset.Click += (s, e) =>
            {
                _cursorButton = 0x20000;
                _clickButton = 0x0080;
                _wheelMode = 1;
                _cursorStick = 0;
                _dsNoCursor = false;
                SaveCursorButton();
                SaveClickButton();
                SaveWheelMode();
                SaveCursorStick();
                SaveDsNoCursor();

                _capturingCursor = false;
                _capturingClick = false;
                _pollTimer.Interval = 100;
                _cursorBtn.Text = ButtonName(_cursorButton) + "（点此修改）";
                _cursorBtn.ForeColor = Accent;
                _clickBtn.Text = ButtonName(_clickButton) + "（点此修改）";
                _clickBtn.ForeColor = Accent;
                rightStickBtn.ForeColor = Accent;
                leftStickBtn.ForeColor = TextSub;
                dpadBtn.ForeColor = TextSub;
                stickBtn.ForeColor = Accent;
                dsBox.Checked = false;
            };
            dlg.Controls.Add(reset);

            dlg.ShowDialog(this);
        }

        private void ShowAbout()
        {
            var about = new Form
            {
                Text = "关于",
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(380, 240),
                BackColor = Bg,
                Font = new Font("Microsoft YaHei UI", 9F),
                ShowInTaskbar = false
            };

            var bar = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.FromArgb(0x24, 0x25, 0x31) };
            var title = new Label
            {
                Text = "关于",
                ForeColor = TextMain,
                Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(16, 12)
            };
            bar.Controls.Add(title);
            var close = MakeTitleButton("✕", Red, (s, e) => about.Close());
            close.Location = new Point(about.ClientSize.Width - 44, 0);
            bar.Controls.Add(close);
            about.Controls.Add(bar);

            var name = new Label
            {
                Text = "星布谷地工具箱",
                ForeColor = TextMain,
                Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(30, 66)
            };
            about.Controls.Add(name);

            var ver = new Label
            {
                Text = "版本 " + AppVersion,
                ForeColor = Accent,
                Font = new Font("Microsoft YaHei UI", 10F),
                AutoSize = true,
                Location = new Point(30, 108)
            };
            about.Controls.Add(ver);

            var dev = new Label
            {
                Text = "开发者：B站Yamada",
                ForeColor = TextSub,
                AutoSize = true,
                Location = new Point(30, 138)
            };
            about.Controls.Add(dev);

            var desc = new Label
            {
                Text = "FPS 解锁 · 手柄模式 · 键鼠手柄实时切换",
                ForeColor = TextSub,
                AutoSize = true,
                Location = new Point(30, 166)
            };
            about.Controls.Add(desc);

            var ok = new Button
            {
                Text = "确定",
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Accent,
                ForeColor = Color.White,
                Size = new Size(88, 32),
                Location = new Point(about.ClientSize.Width - 118, 190),
                Font = new Font("Microsoft YaHei UI", 9F),
                Cursor = Cursors.Hand
            };
            ok.Click += (s, e) => about.Close();
            about.Controls.Add(ok);

            about.ShowDialog(this);
        }

        private void LaunchGame()
        {
            var proc = FindGame();
            if (proc != null)
            {
                MessageBox.Show("游戏已在运行中。", "星布谷地工具箱", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (string.IsNullOrWhiteSpace(_gamePath) || !System.IO.File.Exists(_gamePath))
            {
                var choose = ShowPathPrompt();
                if (choose)
                    BrowseGamePath();
                return;
            }


            // 启动游戏前清掉临时目录里积压的旧 DLL（当前这份留着，等会儿注入用）
            GamepadService.CleanupOldDlls(_gamepad.DllPath);

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _gamePath,
                    WorkingDirectory = System.IO.Path.GetDirectoryName(_gamePath),
                    UseShellExecute = true,
                    Verb = "runas"
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show("启动失败：" + ex.Message, "星布谷地工具箱", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>弹出「未设置路径」提示，返回 true=选择路径，false=返回</summary>
        private bool ShowPathPrompt()
        {
            using var dlg = new Form
            {
                Text = "提示",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(460, 190),
                BackColor = Card,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                Font = new Font("Microsoft YaHei UI", 9F)
            };

            var msg = new Label
            {
                Text = "还没有设置游戏路径。\n\n点「选择游戏路径」定位 PetitPlanet.exe；\n也可自行通过官方启动器启动游戏。",
                ForeColor = TextMain,
                AutoSize = true,
                Location = new Point(24, 22),
                Font = new Font("Microsoft YaHei UI", 10F)
            };
            dlg.Controls.Add(msg);

            var btnChoose = MakeButton("选择游戏路径", Accent);
            btnChoose.Size = new Size(140, 38);
            btnChoose.Location = new Point(dlg.ClientSize.Width - 160, 140);
            btnChoose.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
            dlg.Controls.Add(btnChoose);

            var btnBack = MakeButton("返回", CardHover);
            btnBack.ForeColor = TextMain;
            btnBack.Size = new Size(90, 38);
            btnBack.Location = new Point(btnChoose.Left - 98, 140);
            btnBack.Click += (s, e) => { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };
            dlg.Controls.Add(btnBack);

            dlg.AcceptButton = btnChoose;
            dlg.CancelButton = btnBack;

            return dlg.ShowDialog(this) == DialogResult.OK;
        }

        private void BrowseGamePath()
        {
            using var dlg = new OpenFileDialog
            {
                Title = "选择 PetitPlanet.exe",
                Filter = "PetitPlanet.exe|PetitPlanet.exe|所有文件|*.*",
                FileName = "PetitPlanet.exe"
            };
            if (!string.IsNullOrWhiteSpace(_gamePath) && System.IO.File.Exists(_gamePath))
                dlg.InitialDirectory = System.IO.Path.GetDirectoryName(_gamePath);

            if (dlg.ShowDialog() == DialogResult.OK)
            {
                _gamePath = dlg.FileName;
                _pathLabel.Text = "游戏路径：" + _gamePath;
                SaveConfig();
            }
        }

        private void LoadConfig()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegKey);
                _gamePath = key?.GetValue("GamePath") as string ?? "";
                if (key?.GetValue("CursorButton") is int c && c != 0) _cursorButton = c;
                if (key?.GetValue("MouseClickButton") is int k && k != 0) _clickButton = k;
                if (key?.GetValue("WheelMode") is int w) _wheelMode = w;
                else { _wheelMode = 1; SaveWheelMode(); }  // 默认左摇杆
                if (key?.GetValue("CursorStick") is int s) _cursorStick = s;
                if (key?.GetValue("DsNoCursor") is int dnc) _dsNoCursor = dnc != 0;
                if (key?.GetValue("CursorBlockView") is int bv) _cursorBlockView = bv != 0;
                if (key?.GetValue("TouchSensitivity") is int sens) _touchSensitivity = sens;
                if (key?.GetValue("TouchDeadzone") is int dz) _touchDeadzone = dz;
                // 每次启动都回到普通模式：增强模式会挡住游戏读手柄，不该被上次会话的勾选带进来
                _dsEnhanced = false;
                SaveDsEnhanced();
                if (key?.GetValue("FpsEnabled") is int fe) _fpsEnabled = fe != 0;
                if (key?.GetValue("TargetFps") is int tf && tf >= 30 && tf <= 360) _targetFps = tf;
                if (key?.GetValue("GamepadMode") is int gm) _gamepadEnabled = gm != 0;
                if (key?.GetValue("TouchMode") is int tm) _touchEnabled = tm != 0;
                if (key?.GetValue("BackgroundFpsEnabled") is int bfe) _bgFpsEnabled = bfe != 0;
                if (key?.GetValue("BackgroundFps") is int bf && bf >= 10 && bf <= 240) _bgFps = bf;
                if (key?.GetValue("AutoExitWithGame") is int ae) _autoExit = ae != 0;
                if (key?.GetValue("AutoStartGame") is int ast) _autoStart = ast != 0;
                if (key?.GetValue("InputDebug") is int idbg) _inputDebug = idbg != 0;
            }
            catch { }
            // 启动时清除 Shutdown 标志（避免上次关闭残留导致 DLL 一注入就卸载）
            try
            {
                using var k2 = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                k2?.SetValue("Shutdown", 0);
            }
            catch { }
        }

        private void SaveConfig()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("GamePath", _gamePath ?? "");
            }
            catch { }
        }

        private static void SaveTouchMode(int on)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("TouchMode", on);
            }
            catch { }
        }

        private static void SaveGamepadMode(int on)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("GamepadMode", on);
            }
            catch { }
        }

        private void SaveFps()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("FpsEnabled", _fpsEnabled ? 1 : 0);
                key?.SetValue("TargetFps", _targetFps);
            }
            catch { }
        }

        private void SaveBackgroundFps()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("BackgroundFpsEnabled", _bgFpsEnabled ? 1 : 0);
                key?.SetValue("BackgroundFps", _bgFps);
            }
            catch { }
        }

        private void SaveAutoStart()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("AutoStartGame", _autoStart ? 1 : 0);
            }
            catch { }
        }

        private void SaveAutoExit()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("AutoExitWithGame", _autoExit ? 1 : 0);
            }
            catch { }
        }

        private void SaveInputDebug()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("InputDebug", _inputDebug ? 1 : 0);
            }
            catch { }
        }

        private void SaveDsEnhanced()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("DsEnhanced", _dsEnhanced ? 1 : 0);
            }
            catch { }
        }

        // 恢复当前画面所有设置为默认值
        private void RestoreDefaults()
        {
            if (MessageBox.Show("确定要恢复所有设置为默认值吗？", "星布谷地工具箱",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            _restoringConfig = true;
            try
            {
                _fpsEnabled = false;
                _fpsToggle.Checked = false;
                _targetFps = 240;
                _fpsSlider.Value = 240;
                _fpsValue.Text = "240 帧";

                _bgFpsEnabled = false;
                _bgToggle.Checked = false;
                _bgFps = 30;
                _bgSlider.Value = 30;

                if (_gamepadToggle.Checked) _gamepadToggle.Checked = false;
                if (_touchToggle.Checked) _touchToggle.Checked = false;

                _touchSensitivity = 100;
                _sensSlider.Value = 100;
                _touchDeadzone = 0;
                _deadSlider.Value = 0;

                _autoStart = false;
                _autoStartBox.Checked = false;
                _autoExit = false;
                _autoExitBox.Checked = false;
                _inputDebug = false;
                _inputDebugBox.Checked = false;

                _cursorButton = 0x20000;
                _clickButton = 0x0080;
                _wheelMode = 1;
                _cursorStick = 0;
                _dsNoCursor = false;
            }
            finally { _restoringConfig = false; }

            SaveFps();
            SaveBackgroundFps();
            SaveGamepadMode(0);
            SaveTouchMode(0);
            SaveTouchSensitivity();
            SaveTouchDeadzone();
            SaveAutoStart();
            SaveAutoExit();
            SaveInputDebug();
            SaveDsEnhanced();
            SaveCursorButton();
            SaveClickButton();
            SaveWheelMode();
            SaveCursorStick();
            SaveDsNoCursor();
        }

        private void SaveCursorButton()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("CursorButton", _cursorButton);
            }
            catch { }
        }

        private void SaveClickButton()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("MouseClickButton", _clickButton);
            }
            catch { }
        }

        private void SaveWheelMode()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("WheelMode", _wheelMode);
            }
            catch { }
        }

        private void SaveCursorStick()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("CursorStick", _cursorStick);
            }
            catch { }
        }

        private void SaveDsNoCursor()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("DsNoCursor", _dsNoCursor ? 1 : 0);
            }
            catch { }
        }

        private void SaveCursorBlockView()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("CursorBlockView", _cursorBlockView ? 1 : 0);
            }
            catch { }
        }

        private void SaveTouchSensitivity()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("TouchSensitivity", _touchSensitivity);
            }
            catch { }
        }

        private void SaveTouchDeadzone()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegKey);
                key?.SetValue("TouchDeadzone", _touchDeadzone);
            }
            catch { }
        }

        private static string ButtonName(int btn)
        {
            if (btn >= 0x30000)
                return "键盘" + KeyName(btn - 0x30000);
            return btn switch
            {
                0x0001 => "十字键上",
                0x0002 => "十字键下",
                0x0004 => "十字键左",
                0x0008 => "十字键右",
                0x0010 => "START",
                0x0020 => "BACK",
                0x0040 => "左摇杆(L3)",
                0x0080 => "右摇杆(R3)",
                0x0100 => "LB",
                0x0200 => "RB",
                0x1000 => "A",
                0x2000 => "B",
                0x4000 => "X",
                0x8000 => "Y",
                0x10000 => "LT",
                0x20000 => "RT",
                _ => "0x" + btn.ToString("X"),
            };
        }

        private static string KeyName(int vk)
        {
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();       // A-Z
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();       // 0-9
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x70 + 1);       // F1-F24
            if (vk >= 0x60 && vk <= 0x69) return "小键盘" + (vk - 0x60);       // 小键盘 0-9
            return vk switch
            {
                0x08 => "退格", 0x09 => "Tab", 0x0D => "回车", 0x20 => "空格",
                0x21 => "PageUp", 0x22 => "PageDown", 0x23 => "End", 0x24 => "Home",
                0x25 => "左", 0x26 => "上", 0x27 => "右", 0x28 => "下",
                0x2D => "Insert", 0x2E => "Delete",
                0x6A => "小键盘*", 0x6B => "小键盘+", 0x6D => "小键盘-", 0x6E => "小键盘.",
                0x6F => "小键盘/",
                0xBA => ";", 0xBB => "=", 0xBC => ",", 0xBD => "-", 0xBE => ".", 0xBF => "/",
                0xDB => "[", 0xDC => "\\", 0xDD => "]", 0xDE => "'",
                _ => "VK" + vk,
            };
        }

        // ---------- UI 工具 ----------

        // 卡片：FlowLayoutPanel 纵向流式，高度随内容自适应，宽度跟随窗口，圆角边框
        private FlowLayoutPanel MakeCard(int w)
        {
            var card = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowOnly,
                BackColor = Card,
                Padding = new Padding(14, 12, 14, 12),
                Width = w,
                MinimumSize = new Size(w, 0),
                MaximumSize = new Size(w, 0)
            };
            card.Paint += (s, e) =>
            {
                using var pen = new Pen(Border);
                e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
            };
            return card;
        }

        // 横向行：label + 控件，自动排列不重叠
        private FlowLayoutPanel MakeRow()
        {
            return new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Card,
                Margin = new Padding(0),
            };
        }

        // 卡片标题行（标题 + 开关右对齐），副标题单独一行
        private void AddCardTitle(FlowLayoutPanel card, string title, string sub, ToggleSwitch toggle)
        {
            var head = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                BackColor = Card,
                Margin = new Padding(0),
                Width = card.Width - card.Padding.Horizontal
            };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var t = new Label
            {
                Text = title,
                ForeColor = TextMain,
                Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0)
            };
            head.Controls.Add(t, 0, 0);
            head.Controls.Add(toggle, 1, 0);
            card.Controls.Add(head);

            var s = new Label
            {
                Text = sub,
                ForeColor = TextSub,
                AutoSize = true,
                Margin = new Padding(0, 2, 0, 6)
            };
            card.Controls.Add(s);
        }

        private Button MakeTitleButton(string text, Color color, EventHandler onClick)
        {
            var b = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = CardHover },
                BackColor = Color.FromArgb(0x24, 0x25, 0x31),
                ForeColor = color,
                Size = new Size(44, 44),
                Font = new Font("Microsoft YaHei UI", 10F),
                Cursor = Cursors.Hand
            };
            b.Click += onClick;
            return b;
        }

        private Button MakeButton(string text, Color color)
        {
            var b = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0 },
                BackColor = color,
                ForeColor = IsLightColor(color) ? TextMain : Color.White,
                Size = new Size(104, 32),
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            return b;
        }

        private Button MakeButton(string text, EventHandler onClick, int width)
        {
            var b = MakeButton(text, Card);
            b.AutoSize = false;
            b.Size = new Size(width, 32);
            b.ForeColor = TextMain;
            b.Click += onClick;
            return b;
        }

        // 判断颜色是否偏亮（决定按钮文字用深色还是白色）
        private static bool IsLightColor(Color c) =>
            (c.R * 299 + c.G * 587 + c.B * 114) / 1000 > 150;

        private void TitleBar_MouseDown(object? sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            // 用鼠标所在那个窗体自己的句柄，否则日志窗口拖动会拖着主窗口跑
            var target = (sender as Control)?.FindForm() ?? this;
            Native.ReleaseCapture();
            Native.SendMessage(target.Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _pollTimer?.Dispose();
                _memory?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>自绘的现代开关控件</summary>
    public class ToggleSwitch : Control
    {
        private bool _checked;
        private readonly System.Windows.Forms.Timer _animTimer;
        private float _anim;

        public event Action<object, bool>? CheckedChanged;

        [System.ComponentModel.DefaultValue(false)]
        public bool Checked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                _checked = value;
                _animTimer.Start();
                CheckedChanged?.Invoke(this, _checked);
                Invalidate();
            }
        }

        public ToggleSwitch()
        {
            Size = new Size(56, 30);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            _animTimer = new System.Windows.Forms.Timer { Interval = 15 };
            _animTimer.Tick += (s, e) =>
            {
                _anim += _checked ? 0.15F : -0.15F;
                if (_anim <= 0) { _anim = 0; _animTimer.Stop(); }
                if (_anim >= 1) { _anim = 1; _animTimer.Stop(); }
                Invalidate();
            };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // pill 形状轨道
            var trackColor = Lerp(Color.FromArgb(0x3A, 0x3D, 0x4E), Color.FromArgb(0x7C, 0x5C, 0xFF), _anim);
            using (var trackBrush = new SolidBrush(trackColor))
            using (var trackPath = MakeRoundedRect(0, 1, Width - 1, Height - 3, (Height - 2) / 2))
                g.FillPath(trackBrush, trackPath);

            using (var borderPen = new Pen(Color.FromArgb(0x4A, 0x4D, 0x60)))
            using (var borderPath = MakeRoundedRect(0, 1, Width - 1, Height - 3, (Height - 2) / 2))
                g.DrawPath(borderPen, borderPath);

            // 圆点
            var knobX = (int)(3 + (Width - Height) * _anim);
            var knobSize = Height - 8;
            using (var knob = new SolidBrush(Color.White))
                g.FillEllipse(knob, knobX, 4, knobSize, knobSize);
        }

        private static GraphicsPath MakeRoundedRect(int x, int y, int w, int h, int r)
        {
            var path = new GraphicsPath();
            if (r <= 0) r = 1;
            int d = r * 2;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            Checked = !Checked;
        }

        private static Color Lerp(Color a, Color b, float t)
        {
            int r = (int)(a.R + (b.R - a.R) * t);
            int gg = (int)(a.G + (b.G - a.G) * t);
            int bl = (int)(a.B + (b.B - a.B) * t);
            return Color.FromArgb(r, gg, bl);
        }
    }

    // 无边框窗口没有系统缩放边框，留一圈自己的边距，用鼠标拖边缘改大小
    internal sealed class LogForm : Form
    {
        private const int Grip = 6;

        private int _dir;
        private Point _dragStartCursor;
        private Rectangle _dragStartBounds;

        public LogForm()
        {
            Padding = new Padding(Grip);
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(Color.FromArgb(0x3A, 0x3D, 0x4E));
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        // 1=左 2=右 4=上 8=下
        private int DirAt(Point p)
        {
            int dir = 0;
            if (p.X <= Grip) dir |= 1;
            else if (p.X >= ClientSize.Width - Grip) dir |= 2;
            if (p.Y <= Grip) dir |= 4;
            else if (p.Y >= ClientSize.Height - Grip) dir |= 8;
            return dir;
        }

        private static Cursor CursorFor(int dir) => dir switch
        {
            1 or 2 => Cursors.SizeWE,
            4 or 8 => Cursors.SizeNS,
            5 or 10 => Cursors.SizeNWSE,
            6 or 9 => Cursors.SizeNESW,
            _ => Cursors.Default
        };

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (_dir == 0)
            {
                Cursor = CursorFor(DirAt(e.Location));
                return;
            }

            var dx = Cursor.Position.X - _dragStartCursor.X;
            var dy = Cursor.Position.Y - _dragStartCursor.Y;
            var r = _dragStartBounds;

            if ((_dir & 1) != 0) { r.X = _dragStartBounds.Left + dx; r.Width = _dragStartBounds.Right - r.X; }
            if ((_dir & 2) != 0) r.Width = _dragStartBounds.Width + dx;
            if ((_dir & 4) != 0) { r.Y = _dragStartBounds.Top + dy; r.Height = _dragStartBounds.Bottom - r.Y; }
            if ((_dir & 8) != 0) r.Height = _dragStartBounds.Height + dy;

            if (r.Width < MinimumSize.Width)
            {
                if ((_dir & 1) != 0) r.X = _dragStartBounds.Right - MinimumSize.Width;
                r.Width = MinimumSize.Width;
            }
            if (r.Height < MinimumSize.Height)
            {
                if ((_dir & 4) != 0) r.Y = _dragStartBounds.Bottom - MinimumSize.Height;
                r.Height = MinimumSize.Height;
            }

            Bounds = r;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _dir = DirAt(e.Location);
            if (_dir == 0) return;
            _dragStartCursor = Cursor.Position;
            _dragStartBounds = Bounds;
            Capture = true;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dir == 0) return;
            _dir = 0;
            Capture = false;
            Cursor = CursorFor(DirAt(e.Location));
        }
    }
}
