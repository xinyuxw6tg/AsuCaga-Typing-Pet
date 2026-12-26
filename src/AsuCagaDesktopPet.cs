using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AsuCagaDesktopPet
{
    static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static Mutex _mutex;

        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); } catch { }

            bool createdNew = false;
            _mutex = new Mutex(true, "Local\\AsuCagaDesktopPet_Standalone_SingleInstance", out createdNew);
            if (!createdNew)
            {
                MessageBox.Show(
                    "阿斯兰 & 卡嘉莉 桌面桌宠已经在运行啦！\n请看看屏幕角落或电脑右下角任务栏托盘的小图标哦~",
                    "阿斯兰 & 卡嘉莉 桌面桌宠",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information
                );
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new PetForm());

            GC.KeepAlive(_mutex);
        }
    }

    public class PetForm : Form
    {
        private const int W = SpritesData.W; // 96
        private const int H = SpritesData.H; // 96
        private const int SEAM_Y = 78;

        // --- Win32 Layered Window + Global Keyboard & Mouse Hooks ---
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;
        private const int ULW_ALPHA = 0x02;

        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_MOUSEWHEEL = 0x020A;

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx; public int cy; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        // --- Pre-decoded Sprites ---
        private uint[][] _pals;
        private int[][] _bases;       // [charIdx 0..1][W*H] clean no_hands master base
        private byte[][][] _overlays; // [charIdx 0..1][ov 0..5] triples

        // --- Render Buffers ---
        private readonly uint[] _fb = new uint[W * H];
        private int _scale = 3;
        private int[] _scaledBuf;
        private Bitmap _surface;

        // --- Pet State & Smooth Articulated Hand Physics ---
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Random _rng = new Random();
        private int _charIdx = 0; // 0=阿斯兰, 1=卡嘉莉
        private int _prevCharIdx = 0;
        private int _lockedExpr = -1;
        private int _autoOv = -1;
        private long _autoUntilMs = 0;
        private long _lastActionMs = 0;
        private long _nextBlinkMs = 2800;
        private long _blinkUntilMs = 0;
        private long _lastZzzMs = 0;
        private float _switchAnim = 0f;
        private int _switchDir = 1;
        private readonly long[] _recentKeyMs = new long[16];
        private int _recentKeyHead = 0;

        // Attached fixed-length chibi arms + smooth body glide (character-facing perspective!)
        // _lh = Character's LEFT hand (viewer's RIGHT, shoulder 58 + bodyX)
        // _rh = Character's RIGHT hand (viewer's LEFT, shoulder 37 + bodyX, also operates Mouse!)
        private float _lhX = 59f, _lhY = 79f, _lhTx = 59f, _lhTy = 79f;
        private long _lhActiveUntil = 0, _lhPressUntil = 0, _lhLiftUntil = 0;
        private float _rhX = 39f, _rhY = 79f, _rhTx = 39f, _rhTy = 79f;
        private long _rhActiveUntil = 0, _rhPressUntil = 0, _rhLiftUntil = 0;
        private float _bodyX = 0f;
        private int _bodyTx = 0;
        private long _leanUntil = 0;
        private long _hitNodUntil = 0;

        // Global mouse tracking & click state
        private long _mouseActiveUntil = 0;
        private int _mouseDownBtn = 0; // 0=none, 1=left, 2=right
        private int _mouseLastBtn = 1;
        private long _mouseClickFlashUntil = 0;
        private long _mouseWheelUntil = 0;
        private float _mouseOffX = 0f;
        private float _mouseOffY = 0f;
        private long _lastMouseMoveTicks = 0;

        // Display options
        private bool _showFloatingKeys = true;
        private bool _showSideProps = true;
        private bool _alwaysOnTop = true;

        // --- Visual FX Structs ---
        private struct KeyPos
        {
            public int Kx, Ky, Kw;
            public char Hand; // 'L', 'R', 'E'
            public KeyPos(int kx, int ky, char hand, int kw) { Kx = kx; Ky = ky; Hand = hand; Kw = kw; }
        }

        private struct LitKey
        {
            public bool Active;
            public int X, Y, W;
            public int R, G, B;
            public long BornMs, LifeMs;
        }

        private struct Spark
        {
            public bool Active;
            public float X, Y, Vx, Vy;
            public int R, G, B;
            public long BornMs, LifeMs;
        }

        private struct Particle
        {
            public bool Active;
            public int Type; // 0=heart, 1=star, 2=zzz, 3=bang, 4=anger
            public float X, Y, Vx, Vy;
            public long BornMs, LifeMs;
        }

        private struct FloatingKey
        {
            public bool Active;
            public string Label;
            public char Zone; // L, R, E, B, M
            public int Width;
            public float X, Y, Vx, Vy;
            public long BornMs, LifeMs;
        }

        private readonly LitKey[] _litKeys = new LitKey[16];
        private readonly Spark[] _sparks = new Spark[32];
        private readonly Particle[] _particles = new Particle[18];
        private readonly FloatingKey[] _keys = new FloatingKey[16];

        // --- Hooks ---
        private HookProc _kbHookProc;
        private HookProc _msHookProc;
        private IntPtr _kbHookId = IntPtr.Zero;
        private IntPtr _msHookId = IntPtr.Zero;
        private uint _lastVk = 0;
        private long _lastVkTicks = 0;

        // Full QWERTY exact VK -> (kx, ky, hand, kw) map FACING THE CHARACTER (x=37..70, y=80..84)!
        // y=80 (closest to character) = Spacebar row; y=84 (closest to viewer) = Number row.
        // Character's RIGHT hand (P/Enter/BS + Mouse) is on VIEWER'S LEFT (x=37..53).
        // Character's LEFT hand (Q/A/Z/Tab/Shift) is on VIEWER'S RIGHT (x=54..70).
        private static readonly Dictionary<uint, KeyPos> VK_KEYPOS = new Dictionary<uint, KeyPos>() {
            // Row 4 (y=84, Number row, closest to viewer)
            { 0x08, new KeyPos(37, 84, 'R', 4) }, { 0x2E, new KeyPos(37, 84, 'R', 4) },
            { 0xBB, new KeyPos(40, 84, 'R', 2) }, { 0xBD, new KeyPos(42, 84, 'R', 2) },
            { 0x30, new KeyPos(42, 84, 'R', 2) }, { 0x39, new KeyPos(45, 84, 'R', 2) }, { 0x38, new KeyPos(48, 84, 'R', 2) },
            { 0x37, new KeyPos(51, 84, 'R', 2) }, { 0x36, new KeyPos(54, 84, 'R', 2) },
            { 0x35, new KeyPos(57, 84, 'L', 2) }, { 0x34, new KeyPos(60, 84, 'L', 2) }, { 0x33, new KeyPos(63, 84, 'L', 2) },
            { 0x32, new KeyPos(66, 84, 'L', 2) }, { 0x31, new KeyPos(69, 84, 'L', 2) },
            { 0xC0, new KeyPos(69, 84, 'L', 2) }, { 0x1B, new KeyPos(69, 84, 'L', 2) },
            // Row 3 (y=83, Q..P row, mirrored L<->R facing character)
            { 0xDC, new KeyPos(37, 83, 'R', 2) }, { 0xDD, new KeyPos(37, 83, 'R', 2) }, { 0xDB, new KeyPos(39, 83, 'R', 2) },
            { (uint)'P', new KeyPos(39, 83, 'R', 2) }, { (uint)'O', new KeyPos(42, 83, 'R', 2) }, { (uint)'I', new KeyPos(45, 83, 'R', 2) },
            { (uint)'U', new KeyPos(48, 83, 'R', 2) }, { (uint)'Y', new KeyPos(51, 83, 'R', 2) },
            { (uint)'T', new KeyPos(54, 83, 'L', 2) }, { (uint)'R', new KeyPos(57, 83, 'L', 2) }, { (uint)'E', new KeyPos(60, 83, 'L', 2) },
            { (uint)'W', new KeyPos(63, 83, 'L', 2) }, { (uint)'Q', new KeyPos(66, 83, 'L', 2) }, { 0x09, new KeyPos(69, 83, 'L', 2) },
            // Row 2 (y=82, A..L home row)
            { 0x0D, new KeyPos(37, 82, 'R', 4) }, { 0xDE, new KeyPos(40, 82, 'R', 2) }, { 0xBA, new KeyPos(42, 82, 'R', 2) },
            { (uint)'L', new KeyPos(42, 82, 'R', 2) }, { (uint)'K', new KeyPos(45, 82, 'R', 2) }, { (uint)'J', new KeyPos(48, 82, 'R', 2) },
            { (uint)'H', new KeyPos(51, 82, 'R', 2) },
            { (uint)'G', new KeyPos(54, 82, 'L', 2) }, { (uint)'F', new KeyPos(57, 82, 'L', 2) }, { (uint)'D', new KeyPos(60, 82, 'L', 2) },
            { (uint)'S', new KeyPos(63, 82, 'L', 2) }, { (uint)'A', new KeyPos(66, 82, 'L', 2) }, { 0x14, new KeyPos(69, 82, 'L', 2) },
            // Row 1 (y=81, Z..M row)
            { 0xA1, new KeyPos(37, 81, 'R', 3) },
            { 0xBF, new KeyPos(41, 81, 'R', 2) }, { 0xBE, new KeyPos(44, 81, 'R', 2) }, { 0xBC, new KeyPos(47, 81, 'R', 2) },
            { (uint)'M', new KeyPos(50, 81, 'R', 2) }, { (uint)'N', new KeyPos(53, 81, 'R', 2) },
            { (uint)'B', new KeyPos(56, 81, 'L', 2) }, { (uint)'V', new KeyPos(59, 81, 'L', 2) }, { (uint)'C', new KeyPos(62, 81, 'L', 2) },
            { (uint)'X', new KeyPos(65, 81, 'L', 2) }, { (uint)'Z', new KeyPos(68, 81, 'L', 2) },
            { 0x10, new KeyPos(68, 81, 'L', 3) }, { 0xA0, new KeyPos(68, 81, 'L', 3) },
            { 0x26, new KeyPos(38, 81, 'R', 2) }, { 0x28, new KeyPos(38, 80, 'R', 2) },
            { 0x27, new KeyPos(37, 80, 'R', 2) }, { 0x25, new KeyPos(40, 80, 'R', 2) },
            // Row 0 (y=80, Spacebar row, closest to character!)
            { 0xA3, new KeyPos(37, 80, 'R', 2) }, { 0xA5, new KeyPos(43, 80, 'R', 2) },
            { 0x20, new KeyPos(53, 80, 'E', 16) },
            { 0x12, new KeyPos(63, 80, 'L', 2) }, { 0xA4, new KeyPos(63, 80, 'L', 2) },
            { 0x5B, new KeyPos(66, 80, 'L', 2) },
            { 0x11, new KeyPos(69, 80, 'L', 2) }, { 0xA2, new KeyPos(69, 80, 'L', 2) },
        };

        private static readonly Dictionary<uint, string> VK_LABELS = new Dictionary<uint, string>() {
            { 0x08, "BS" }, { 0x09, "TAB" }, { 0x0D, "ENT" },
            { 0x10, "SHF" }, { 0xA0, "SHF" }, { 0xA1, "SHF" },
            { 0x11, "CTL" }, { 0xA2, "CTL" }, { 0xA3, "CTL" },
            { 0x12, "ALT" }, { 0xA4, "ALT" }, { 0xA5, "ALT" },
            { 0x14, "CAP" }, { 0x1B, "ESC" }, { 0x20, "SPC" },
            { 0x25, "LT" }, { 0x26, "UP" }, { 0x27, "RT" }, { 0x28, "DN" },
            { 0x2E, "DEL" }, { 0x5B, "WIN" }, { 0x5C, "WIN" },
            { 0xBA, ";" }, { 0xBB, "=" }, { 0xBC, "," }, { 0xBD, "-" }, { 0xBE, "." }, { 0xBF, "/" },
            { 0xC0, "`" }, { 0xDB, "[" }, { 0xDC, "\\" }, { 0xDD, "]" }, { 0xDE, "'" },
            { 0x6A, "X" }, { 0x6B, "+" }, { 0x6D, "-" }, { 0x6E, "." }, { 0x6F, "/" }
        };

        private static readonly string[][] EXPR_NAMES = new string[][] {
            new string[] { "原版淡漠", "温柔浅笑", "纯情爆红害羞", "认真皱眉微怒", "无奈闭眼叹气", "震惊呆住" },
            new string[] { "原版元气", "元气灿烂大笑", "炸毛生气鼓脸", "傲娇爆红害羞", "委屈泪汪汪", "得意俏皮眨眼" }
        };

        // --- Drag & Click ---
        private bool _dragging = false;
        private bool _didDrag = false;
        private Point _dragStartScreen;
        private Point _dragStartForm;
        private long _lastClickMs = 0;

        // --- UI & Tray ---
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _menu;
        private System.Windows.Forms.Timer _frameTimer;
        private bool _exiting = false;

        private const string SETTINGS_REG_PATH = @"Software\AsuCagaDesktopPet";
        private const string AUTOSTART_REG_PATH = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AUTOSTART_VALUE_NAME = "AsuCagaDesktopPet";

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        public PetForm()
        {
            this.FormBorderStyle = FormBorderStyle.None;
            this.ShowInTaskbar = false;
            this.StartPosition = FormStartPosition.Manual;
            this.Text = "阿斯兰 & 卡嘉莉 桌面桌宠";

            DecodeAllSprites();
            LoadSettings();

            this.TopMost = _alwaysOnTop;
            RebuildSurface(_scale);
            BuildContextMenu();
            InitTray();
            InstallHooks();

            _frameTimer = new System.Windows.Forms.Timer();
            _frameTimer.Interval = 30; // ~33 FPS
            _frameTimer.Tick += delegate { OnTickFrame(); };
            _frameTimer.Start();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            OnTickFrame();
        }

        private void DecodeAllSprites()
        {
            _pals = new uint[][] { SpritesData.ATHRUN_PAL, SpritesData.CAGALLI_PAL };
            _overlays = new byte[][][] { SpritesData.ATHRUN_OVERLAYS, SpritesData.CAGALLI_OVERLAYS };
            byte[][] rawBases = new byte[][] { SpritesData.ATHRUN_BASE, SpritesData.CAGALLI_BASE };

            _bases = new int[2][];
            for (int c = 0; c < 2; c++)
            {
                int[] arr = new int[W * H];
                for (int i = 0; i < arr.Length; i++) arr[i] = -1;
                byte[] rle = rawBases[c];
                int pix = 0;
                for (int i = 0; i + 1 < rle.Length; i += 2)
                {
                    int cnt = rle[i];
                    int val = rle[i + 1];
                    if (val == 255) pix += cnt;
                    else
                    {
                        for (int k = 0; k < cnt && pix < arr.Length; k++) arr[pix++] = val;
                    }
                }
                _bases[c] = arr;
            }
        }

        private void LoadSettings()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            _scale = (wa.Height >= 1300) ? 4 : 3;
            int pxSize = W * _scale;
            int posX = wa.Right - pxSize - 24;
            int posY = wa.Bottom - pxSize + (_scale * 2);

            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(SETTINGS_REG_PATH, false))
                {
                    if (rk != null)
                    {
                        object v;
                        v = rk.GetValue("CharIdx");
                        if (v != null) _charIdx = Convert.ToInt32(v) & 1;
                        v = rk.GetValue("Scale");
                        if (v != null) { int s = Convert.ToInt32(v); if (s >= 2 && s <= 5) _scale = s; }
                        v = rk.GetValue("ShowKeys");
                        if (v != null) _showFloatingKeys = Convert.ToInt32(v) != 0;
                        v = rk.GetValue("ShowProps");
                        if (v != null) _showSideProps = Convert.ToInt32(v) != 0;
                        v = rk.GetValue("TopMost");
                        if (v != null) _alwaysOnTop = Convert.ToInt32(v) != 0;
                        v = rk.GetValue("PosX");
                        object vy = rk.GetValue("PosY");
                        if (v != null && vy != null)
                        {
                            int rx = Convert.ToInt32(v), ry = Convert.ToInt32(vy);
                            Rectangle vs = SystemInformation.VirtualScreen;
                            if (rx >= vs.Left - 100 && rx <= vs.Right - 60 && ry >= vs.Top - 100 && ry <= vs.Bottom - 60)
                            {
                                posX = rx; posY = ry;
                            }
                        }
                    }
                }
            }
            catch { }

            this.Location = new Point(posX, posY);
        }

        private void SaveSettings()
        {
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.CreateSubKey(SETTINGS_REG_PATH))
                {
                    if (rk == null) return;
                    rk.SetValue("CharIdx", _charIdx, RegistryValueKind.DWord);
                    rk.SetValue("Scale", _scale, RegistryValueKind.DWord);
                    rk.SetValue("ShowKeys", _showFloatingKeys ? 1 : 0, RegistryValueKind.DWord);
                    rk.SetValue("ShowProps", _showSideProps ? 1 : 0, RegistryValueKind.DWord);
                    rk.SetValue("TopMost", _alwaysOnTop ? 1 : 0, RegistryValueKind.DWord);
                    rk.SetValue("PosX", this.Left, RegistryValueKind.DWord);
                    rk.SetValue("PosY", this.Top, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        private void ResetToBottomRight()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int pxSize = W * _scale;
            this.Location = new Point(wa.Right - pxSize - 24, wa.Bottom - pxSize + (_scale * 2));
            SaveSettings();
        }

        private void RebuildSurface(int newScale)
        {
            int oldPx = W * _scale;
            int newPx = W * newScale;
            if (_surface != null && newScale != _scale)
            {
                this.Location = new Point(this.Left + (oldPx - newPx), this.Top + (oldPx - newPx));
            }
            _scale = newScale;
            this.Size = new Size(newPx, newPx);
            if (_surface != null) { _surface.Dispose(); _surface = null; }
            _surface = new Bitmap(newPx, newPx, PixelFormat.Format32bppPArgb);
            _scaledBuf = new int[newPx * newPx];
        }

        private void BuildContextMenu()
        {
            if (_menu != null) { _menu.Dispose(); }
            _menu = new ContextMenuStrip();

            string cname = (_charIdx == 0) ? "阿斯兰" : "卡嘉莉";
            ToolStripMenuItem header = new ToolStripMenuItem("当前角色：" + cname);
            header.Enabled = false;
            _menu.Items.Add(header);

            ToolStripMenuItem itemSwitch = new ToolStripMenuItem("切换角色（阿斯兰 ↔ 卡嘉莉）   Ctrl+Alt+F");
            itemSwitch.Click += delegate { SwitchCharacter(1); };
            _menu.Items.Add(itemSwitch);

            ToolStripMenuItem itemPat = new ToolStripMenuItem("摸摸头 ♥   Ctrl+Alt+P");
            itemPat.Click += delegate { TriggerPat(); };
            _menu.Items.Add(itemPat);

            ToolStripMenuItem exprMenu = new ToolStripMenuItem("表情切换");
            ToolStripMenuItem itemAuto = new ToolStripMenuItem("自动联动表情（推荐）");
            itemAuto.Checked = (_lockedExpr < 0);
            itemAuto.Click += delegate { SetLockedExpr(-1); };
            exprMenu.DropDownItems.Add(itemAuto);
            exprMenu.DropDownItems.Add(new ToolStripSeparator());

            string[] names = EXPR_NAMES[_charIdx];
            for (int i = 0; i < 6; i++)
            {
                int idx = i;
                ToolStripMenuItem it = new ToolStripMenuItem(names[i]);
                it.Checked = (_lockedExpr == idx);
                it.Click += delegate { SetLockedExpr(idx); };
                exprMenu.DropDownItems.Add(it);
            }
            _menu.Items.Add(exprMenu);

            _menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem sizeMenu = new ToolStripMenuItem("桌宠大小（整数正方形像素）");
            int[] scales = new int[] { 2, 3, 4, 5 };
            string[] scaleLabels = new string[] {
                "2× 小巧 (192×192)", "3× 适中 (288×288)", "4× 大号高清 (384×384)", "5× 超大 (480×480)"
            };
            for (int i = 0; i < scales.Length; i++)
            {
                int sc = scales[i];
                ToolStripMenuItem it = new ToolStripMenuItem(scaleLabels[i]);
                it.Checked = (_scale == sc);
                it.Click += delegate {
                    RebuildSurface(sc); SaveSettings(); BuildContextMenu();
                    if (_trayIcon != null) _trayIcon.ContextMenuStrip = _menu;
                };
                sizeMenu.DropDownItems.Add(it);
            }
            _menu.Items.Add(sizeMenu);

            ToolStripMenuItem itemKeys = new ToolStripMenuItem("显示飘出键帽与鼠标提示");
            itemKeys.Checked = _showFloatingKeys;
            itemKeys.Click += delegate {
                _showFloatingKeys = !_showFloatingKeys; SaveSettings(); BuildContextMenu();
                if (_trayIcon != null) _trayIcon.ContextMenuStrip = _menu;
            };
            _menu.Items.Add(itemKeys);

            ToolStripMenuItem itemProps = new ToolStripMenuItem("显示左侧饮品（咖啡杯/红茶杯）");
            itemProps.Checked = _showSideProps;
            itemProps.Click += delegate {
                _showSideProps = !_showSideProps; SaveSettings(); BuildContextMenu();
                if (_trayIcon != null) _trayIcon.ContextMenuStrip = _menu;
            };
            _menu.Items.Add(itemProps);

            ToolStripMenuItem itemTop = new ToolStripMenuItem("窗口置顶显示");
            itemTop.Checked = _alwaysOnTop;
            itemTop.Click += delegate {
                _alwaysOnTop = !_alwaysOnTop; this.TopMost = _alwaysOnTop; SaveSettings(); BuildContextMenu();
                if (_trayIcon != null) _trayIcon.ContextMenuStrip = _menu;
            };
            _menu.Items.Add(itemTop);

            ToolStripMenuItem itemAutoStart = new ToolStripMenuItem("开机自动启动");
            itemAutoStart.Checked = IsAutoStartEnabled();
            itemAutoStart.Click += delegate {
                SetAutoStart(!IsAutoStartEnabled()); BuildContextMenu();
                if (_trayIcon != null) _trayIcon.ContextMenuStrip = _menu;
            };
            _menu.Items.Add(itemAutoStart);

            ToolStripMenuItem itemReset = new ToolStripMenuItem("重置位置到屏幕右下角");
            itemReset.Click += delegate { ResetToBottomRight(); };
            _menu.Items.Add(itemReset);

            _menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem itemExit = new ToolStripMenuItem("退出桌宠");
            itemExit.Click += delegate { _exiting = true; this.Close(); };
            _menu.Items.Add(itemExit);
        }

        private void InitTray()
        {
            _trayIcon = new NotifyIcon();
            _trayIcon.Text = "阿斯兰 & 卡嘉莉 桌面打字桌宠（支持精准键位+鼠标点击）";
            _trayIcon.ContextMenuStrip = _menu;
            try { _trayIcon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { _trayIcon.Icon = SystemIcons.Application; }
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate {
                this.TopMost = true;
                this.TopMost = _alwaysOnTop;
                this.Activate();
            };
        }

        private static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(AUTOSTART_REG_PATH, false))
                {
                    if (rk == null) return false;
                    object v = rk.GetValue(AUTOSTART_VALUE_NAME);
                    return v != null && !string.IsNullOrEmpty(v.ToString());
                }
            }
            catch { return false; }
        }

        private static void SetAutoStart(bool enable)
        {
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(AUTOSTART_REG_PATH, true))
                {
                    if (rk == null) return;
                    if (enable) rk.SetValue(AUTOSTART_VALUE_NAME, "\"" + Application.ExecutablePath + "\"");
                    else rk.DeleteValue(AUTOSTART_VALUE_NAME, false);
                }
            }
            catch { }
        }

        // --- Mouse Interaction Directly On Pet ---
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _didDrag = false;
                _dragStartScreen = Cursor.Position;
                _dragStartForm = this.Location;
                this.Capture = true;
            }
            else if (e.Button == MouseButtons.Right)
            {
                BuildContextMenu();
                if (_trayIcon != null) _trayIcon.ContextMenuStrip = _menu;
                _menu.Show(Cursor.Position);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                Point cur = Cursor.Position;
                int dx = cur.X - _dragStartScreen.X;
                int dy = cur.Y - _dragStartScreen.Y;
                if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4) _didDrag = true;
                if (_didDrag) this.Location = new Point(_dragStartForm.X + dx, _dragStartForm.Y + dy);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && _dragging)
            {
                _dragging = false;
                this.Capture = false;
                if (_didDrag) SaveSettings();
                else
                {
                    long now = _clock.ElapsedMilliseconds;
                    if (now - _lastClickMs < 360) { _lastClickMs = 0; SwitchCharacter(1); }
                    else { _lastClickMs = now; TriggerPat(); }
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
            SaveSettings();
            if (_frameTimer != null) _frameTimer.Stop();
            if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
            if (_kbHookId != IntPtr.Zero) { UnhookWindowsHookEx(_kbHookId); _kbHookId = IntPtr.Zero; }
            if (_msHookId != IntPtr.Zero) { UnhookWindowsHookEx(_msHookId); _msHookId = IntPtr.Zero; }
            if (_surface != null) { _surface.Dispose(); _surface = null; }
            base.OnFormClosing(e);
        }

        // --- Install Global Keyboard & Mouse Hooks ---
        private void InstallHooks()
        {
            _kbHookProc = new HookProc(KeyboardHookCallback);
            _msHookProc = new HookProc(MouseHookCallback);
            using (Process curProc = Process.GetCurrentProcess())
            using (ProcessModule curMod = curProc.MainModule)
            {
                IntPtr hMod = GetModuleHandle(curMod.ModuleName);
                _kbHookId = SetWindowsHookEx(WH_KEYBOARD_LL, _kbHookProc, hMod, 0);
                _msHookId = SetWindowsHookEx(WH_MOUSE_LL, _msHookProc, hMod, 0);
            }
        }

        private static bool IsKeyDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        private static string VkToLabel(uint vk)
        {
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x60 && vk <= 0x69) return ((char)(vk - 0x60 + '0')).ToString();
            if (vk >= 0x70 && vk <= 0x7B) return "F" + (vk - 0x70 + 1).ToString();
            string lbl;
            if (VK_LABELS.TryGetValue(vk, out lbl)) return lbl;
            return "KEY";
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
            {
                KBDLLHOOKSTRUCT kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                uint vk = kb.vkCode;
                long nowTicks = DateTime.UtcNow.Ticks;
                if (!(vk == _lastVk && (nowTicks - _lastVkTicks) < 550000))
                {
                    _lastVk = vk;
                    _lastVkTicks = nowTicks;

                    bool ctrl = IsKeyDown(0x11);
                    bool alt = IsKeyDown(0x12);
                    bool handledHotkey = false;
                    if (ctrl && alt)
                    {
                        if (vk == (uint)'F') { handledHotkey = true; this.BeginInvoke((Action)delegate { SwitchCharacter(1); }); }
                        else if (vk == (uint)'P') { handledHotkey = true; this.BeginInvoke((Action)delegate { TriggerPat(); }); }
                        else if (vk == (uint)'A') { handledHotkey = true; this.BeginInvoke((Action)delegate { SetLockedExpr(-1); }); }
                        else if (vk >= 0x30 && vk <= 0x35)
                        {
                            handledHotkey = true;
                            int m = (int)(vk - 0x30);
                            this.BeginInvoke((Action)delegate { SetLockedExpr(m); });
                        }
                    }
                    if (!handledHotkey)
                    {
                        uint capturedVk = vk;
                        this.BeginInvoke((Action)delegate { OnPhysicalKey(capturedVk); });
                    }
                }
            }
            return CallNextHookEx(_kbHookId, nCode, wParam, lParam);
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                MSLLHOOKSTRUCT ms = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));

                if (msg == WM_MOUSEMOVE)
                {
                    long ticks = DateTime.UtcNow.Ticks;
                    if (ticks - _lastMouseMoveTicks > 350000) // throttle ~28 Hz
                    {
                        _lastMouseMoveTicks = ticks;
                        Rectangle b = Screen.PrimaryScreen.Bounds;
                        float nx = ((float)ms.pt.x / Math.Max(1, b.Width) - 0.5f) * 4f;
                        float ny = ((float)ms.pt.y / Math.Max(1, b.Height) - 0.5f) * 2f;
                        if (nx < -2f) nx = -2f; if (nx > 2f) nx = 2f;
                        if (ny < -1f) ny = -1f; if (ny > 1f) ny = 1f;
                        _mouseOffX = nx;
                        _mouseOffY = ny;
                    }
                }
                else if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN)
                {
                    // Skip clicks directly on the pet window itself (let dragging/patting/context menu handle those!)
                    bool onSelf = (ms.pt.x >= this.Left && ms.pt.x <= this.Right && ms.pt.y >= this.Top && ms.pt.y <= this.Bottom);
                    if (!onSelf)
                    {
                        int btn = (msg == WM_RBUTTONDOWN) ? 2 : 1;
                        this.BeginInvoke((Action)delegate { OnGlobalMouseClick(btn, true); });
                    }
                }
                else if (msg == WM_LBUTTONUP || msg == WM_RBUTTONUP || msg == WM_MBUTTONUP)
                {
                    if (_mouseDownBtn > 0)
                    {
                        int btn = (msg == WM_RBUTTONUP) ? 2 : 1;
                        this.BeginInvoke((Action)delegate { OnGlobalMouseClick(btn, false); });
                    }
                }
                else if (msg == WM_MOUSEWHEEL)
                {
                    this.BeginInvoke((Action)delegate { OnGlobalMouseWheel(); });
                }
            }
            return CallNextHookEx(_msHookId, nCode, wParam, lParam);
        }

        // --- Dynamic Key & Mouse Reaction Engine ---
        private void OnPhysicalKey(uint vk)
        {
            long now = _clock.ElapsedMilliseconds;
            _lastActionMs = now;
            _recentKeyMs[_recentKeyHead] = now;
            _recentKeyHead = (_recentKeyHead + 1) & 15;

            int burst = 0;
            for (int i = 0; i < 16; i++)
            {
                if (_recentKeyMs[i] > 0 && (now - _recentKeyMs[i]) < 3000) burst++;
            }

            string label = VkToLabel(vk);
            KeyPos kp;
            if (!VK_KEYPOS.TryGetValue(vk, out kp))
            {
                if (vk >= 0x70 && vk <= 0x7B)
                {
                    int idx = (int)(vk - 0x70);
                    kp = new KeyPos(69 - idx * 3, 84, idx < 5 ? 'L' : 'R', 2);
                }
                else if (vk >= 0x60 && vk <= 0x6F)
                {
                    kp = new KeyPos(38, 81 + (int)(vk % 3), 'R', 2);
                }
                else
                {
                    kp = new KeyPos(45, 82, 'R', 2);
                }
            }

            bool isSpace = (vk == 0x20);
            bool isEnter = (vk == 0x0D);
            bool isBs = (vk == 0x08 || vk == 0x2E);

            int gr, gg, gb;
            if (isEnter || isSpace)
            {
                if (_charIdx == 0) { gr = 236; gg = 98; gb = 108; }
                else { gr = 252; gg = 212; gb = 92; }
            }
            else if (isBs)
            {
                gr = 236; gg = 98; gb = 108;
            }
            else
            {
                if (_charIdx == 0) { gr = 92; gg = 236; gb = 198; }
                else { gr = 112; gg = 178; gb = 248; }
            }

            if (isSpace)
            {
                _mouseActiveUntil = 0;
                AddLitKey(46, 80, 16, gr, gg, gb, now, 320);
                SpawnSparkAt(48, 79, gr, gg, gb, now);
                SpawnSparkAt(58, 79, gr, gg, gb, now);
                _rhTx = 46f; _rhTy = 78f; _rhActiveUntil = now + 520; _rhPressUntil = now + 150;
                _lhTx = 57f; _lhTy = 78f; _lhActiveUntil = now + 520; _lhPressUntil = now + 150;
                _bodyTx = 2; _leanUntil = now + 420; _hitNodUntil = now + 140;
                if (_charIdx == 1)
                {
                    _autoOv = 0; _autoUntilMs = now + 1400;
                    SpawnParticle(1, now);
                }
                if (_showFloatingKeys) SpawnFloatingKey(label, 'E', now);
            }
            else if (kp.Hand == 'L')
            {
                // Character's LEFT hand is on VIEWER'S RIGHT (x=54..70)
                int lx = Math.Max(37, Math.Min(70 - kp.Kw + 1, kp.Kx));
                AddLitKey(lx, kp.Ky, Math.Max(3, kp.Kw), gr, gg, gb, now, 300);
                SpawnSparkAt(kp.Kx + 1, kp.Ky - 1, gr, gg, gb, now);
                _lhTx = Math.Max(54, Math.Min(67, kp.Kx + 1));
                _lhTy = kp.Ky - 2;
                _lhActiveUntil = now + 560;
                _lhPressUntil = now + 135;
                if (now > _mouseActiveUntil && now > _rhPressUntil) _rhLiftUntil = now + 110;
                _bodyTx = (kp.Kx >= 65) ? 4 : ((kp.Kx >= 60) ? 2 : 0); _leanUntil = now + 450;
                _hitNodUntil = now + 95;
                if (_showFloatingKeys) SpawnFloatingKey(label, 'L', now);
                if (burst >= 8 && now > _autoUntilMs)
                {
                    // Athrun focuses seriously (expr_angry = ov 2); Cagalli winks playfully (ov 4)!
                    _autoOv = (_charIdx == 0) ? 2 : 4;
                    _autoUntilMs = now + 1300;
                }
            }
            else
            {
                // Character's RIGHT hand is on VIEWER'S LEFT (x=37..53)
                _mouseActiveUntil = 0; // smoothly return right hand from mouse to keyboard!
                int rx = Math.Max(37, Math.Min(70 - kp.Kw + 1, kp.Kx));
                AddLitKey(rx, kp.Ky, Math.Max(3, kp.Kw), gr, gg, gb, now, 300);
                SpawnSparkAt(kp.Kx + 1, kp.Ky - 1, gr, gg, gb, now);
                _rhTx = Math.Max(39, Math.Min(49, kp.Kx + 1));
                _rhTy = kp.Ky - 2;
                _rhActiveUntil = now + 560;
                _rhPressUntil = now + 145;
                if (now > _lhPressUntil) _lhLiftUntil = now + 110;
                _bodyTx = (kp.Kx >= 49) ? 4 : ((kp.Kx >= 44) ? 2 : 0); _leanUntil = now + 450;
                _hitNodUntil = now + 105;
                if (isEnter)
                {
                    if (_charIdx == 1)
                    {
                        _autoOv = 0; _autoUntilMs = now + 1450;
                        SpawnParticle(1, now);
                    }
                    else
                    {
                        // Athrun gives a brief, restrained gentle smile on Enter (calmer than Cagalli!)
                        _autoOv = 0; _autoUntilMs = now + 1150;
                    }
                    if (_showFloatingKeys) SpawnFloatingKey(label, 'E', now);
                }
                else if (isBs)
                {
                    _autoOv = (_charIdx == 0) ? 2 : 1;
                    _autoUntilMs = now + 1500;
                    SpawnParticle(4, now);
                    if (_showFloatingKeys) SpawnFloatingKey(label, 'B', now);
                }
                else
                {
                    if (_showFloatingKeys) SpawnFloatingKey(label, 'R', now);
                    if (burst >= 8 && now > _autoUntilMs)
                    {
                        _autoOv = (_charIdx == 0) ? 2 : 4;
                        _autoUntilMs = now + 1300;
                    }
                }
            }
        }

        private void OnGlobalMouseClick(int btn, bool isDown)
        {
            long now = _clock.ElapsedMilliseconds;
            _lastActionMs = now;
            _mouseActiveUntil = now + 1400;
            if (isDown)
            {
                _mouseDownBtn = btn;
                _mouseLastBtn = btn;
                _mouseClickFlashUntil = now + 220;
                _bodyTx = -4; _leanUntil = now + 600;
                _hitNodUntil = now + 95;
                int gr, gg, gb;
                if (btn == 2)
                {
                    if (_charIdx == 0) { gr = 236; gg = 98; gb = 108; } else { gr = 252; gg = 212; gb = 92; }
                }
                else
                {
                    if (_charIdx == 0) { gr = 92; gg = 236; gb = 198; } else { gr = 112; gg = 178; gb = 248; }
                }
                SpawnSparkAt(28f - _mouseOffX + (btn == 2 ? -3f : 0f), 83f + _mouseOffY, gr, gg, gb, now);
                if (_showFloatingKeys) SpawnFloatingKey(btn == 2 ? "RMB" : "LMB", 'M', now);
            }
            else
            {
                _mouseDownBtn = 0;
            }
        }

        private void OnGlobalMouseWheel()
        {
            long now = _clock.ElapsedMilliseconds;
            _lastActionMs = now;
            _mouseActiveUntil = now + 1200;
            _mouseWheelUntil = now + 220;
            _bodyTx = -4; _leanUntil = now + 500;
        }

        private void TriggerPat()
        {
            long now = _clock.ElapsedMilliseconds;
            _lastActionMs = now;
            _autoOv = (_charIdx == 0) ? 1 : 2;
            _autoUntilMs = now + 2200;
            SpawnParticle(0, now);
        }

        private void SwitchCharacter(int dir)
        {
            _prevCharIdx = _charIdx;
            _charIdx = (_charIdx == 0) ? 1 : 0;
            _lockedExpr = -1;
            _autoOv = -1;
            _autoUntilMs = 0;
            _lastActionMs = _clock.ElapsedMilliseconds;
            _switchAnim = 1.0f;
            _switchDir = (dir >= 0) ? 1 : -1;
            SaveSettings();
            BuildContextMenu();
            if (_trayIcon != null) _trayIcon.ContextMenuStrip = _menu;
        }

        private void SetLockedExpr(int exprMode)
        {
            long now = _clock.ElapsedMilliseconds;
            _lastActionMs = now;
            _lockedExpr = exprMode;
            if (exprMode > 0)
            {
                if (_charIdx == 0)
                {
                    if (exprMode == 2) SpawnParticle(0, now);
                    else if (exprMode == 3) SpawnParticle(4, now);
                    else if (exprMode == 4) SpawnParticle(2, now);
                    else if (exprMode == 5) SpawnParticle(3, now);
                }
                else
                {
                    if (exprMode == 1 || exprMode == 5) SpawnParticle(1, now);
                    else if (exprMode == 2) SpawnParticle(4, now);
                    else if (exprMode == 3) SpawnParticle(0, now);
                }
            }
            BuildContextMenu();
            if (_trayIcon != null) _trayIcon.ContextMenuStrip = _menu;
        }

        private int GetActiveOverlay(long now)
        {
            if (_lockedExpr >= 0)
            {
                if (_lockedExpr == 0) return (now < _blinkUntilMs) ? 5 : -1;
                return _lockedExpr - 1;
            }
            if (now < _autoUntilMs && _autoOv >= 0) return _autoOv;
            if (now - _lastActionMs > 10000) return 3;
            if (now < _blinkUntilMs) return 5;
            return -1;
        }

        private void AddLitKey(int x, int y, int w, int r, int g, int b, long now, long life)
        {
            int slot = -1;
            long oldest = long.MaxValue;
            int oldestIdx = 0;
            for (int i = 0; i < _litKeys.Length; i++)
            {
                if (!_litKeys[i].Active) { slot = i; break; }
                if (_litKeys[i].BornMs < oldest) { oldest = _litKeys[i].BornMs; oldestIdx = i; }
            }
            if (slot < 0) slot = oldestIdx;
            _litKeys[slot].Active = true;
            _litKeys[slot].X = x; _litKeys[slot].Y = y; _litKeys[slot].W = w;
            _litKeys[slot].R = r; _litKeys[slot].G = g; _litKeys[slot].B = b;
            _litKeys[slot].BornMs = now; _litKeys[slot].LifeMs = life;
        }

        private void SpawnSparkAt(float x, float y, int r, int g, int b, long now)
        {
            for (int n = 0; n < 4; n++)
            {
                int slot = -1;
                for (int i = 0; i < _sparks.Length; i++) { if (!_sparks[i].Active) { slot = i; break; } }
                if (slot < 0) slot = _rng.Next(0, _sparks.Length);
                double ang = -Math.PI * (0.15 + _rng.NextDouble() * 0.7);
                double spd = 0.25 + _rng.NextDouble() * 0.35;
                _sparks[slot].Active = true;
                _sparks[slot].X = x; _sparks[slot].Y = y;
                _sparks[slot].Vx = (float)(Math.Cos(ang) * spd);
                _sparks[slot].Vy = (float)(Math.Sin(ang) * spd - 0.15);
                _sparks[slot].R = r; _sparks[slot].G = g; _sparks[slot].B = b;
                _sparks[slot].BornMs = now; _sparks[slot].LifeMs = 280 + _rng.Next(0, 140);
            }
        }

        private void SpawnFloatingKey(string label, char zone, long now)
        {
            string txt = label.Length > 3 ? label.Substring(0, 3) : label;
            int w = txt.Length * 4 + 3;
            int slot = -1;
            long oldest = long.MaxValue;
            int oldestIdx = 0;
            for (int i = 0; i < _keys.Length; i++)
            {
                if (!_keys[i].Active) { slot = i; break; }
                if (_keys[i].BornMs < oldest) { oldest = _keys[i].BornMs; oldestIdx = i; }
            }
            if (slot < 0) slot = oldestIdx;

            float r0 = (float)_rng.NextDouble();
            float r1 = (float)_rng.NextDouble();
            float x, y, vx, vy;
            if (zone == 'M')
            {
                x = 3f + r0 * 6f;
                y = 56f + r1 * 6f;
                vx = (r0 - 0.5f) * 0.06f;
                vy = -0.28f;
            }
            else if (zone == 'L')
            {
                // Character's LEFT hand is on VIEWER'S RIGHT!
                x = (W - w - 2) - r0 * 7f; y = 26f + r1 * 14f; vx = -0.06f + r0 * 0.10f; vy = -0.32f - r1 * 0.08f;
            }
            else if (zone == 'R' || zone == 'B')
            {
                // Character's RIGHT hand is on VIEWER'S LEFT!
                x = 2f + r0 * 7f; y = 26f + r1 * 14f; vx = -0.04f + r0 * 0.10f; vy = -0.32f - r1 * 0.08f;
            }
            else
            {
                x = (W - w) * 0.5f + (r0 - 0.5f) * 16f; y = 6f + r1 * 4f; vx = (r0 - 0.5f) * 0.10f; vy = -0.22f - r1 * 0.05f;
            }
            if (x < 1f) x = 1f;
            if (x > W - w - 1) x = W - w - 1;

            _keys[slot].Active = true; _keys[slot].Label = txt; _keys[slot].Zone = zone; _keys[slot].Width = w;
            _keys[slot].X = x; _keys[slot].Y = y; _keys[slot].Vx = vx; _keys[slot].Vy = vy;
            _keys[slot].BornMs = now; _keys[slot].LifeMs = 1100;
        }

        private void SpawnParticle(int type, long now)
        {
            int count = (type == 0) ? 3 : ((type == 1) ? 4 : 1);
            for (int n = 0; n < count; n++)
            {
                int slot = -1;
                for (int i = 0; i < _particles.Length; i++) { if (!_particles[i].Active) { slot = i; break; } }
                if (slot < 0) slot = _rng.Next(0, _particles.Length);
                float r0 = (float)_rng.NextDouble();
                float r1 = (float)_rng.NextDouble();
                _particles[slot].Active = true; _particles[slot].Type = type; _particles[slot].BornMs = now;
                if (type == 0) { _particles[slot].X = 26f + r0 * 44f; _particles[slot].Y = 10f + r1 * 10f; _particles[slot].Vx = (r0 - 0.5f) * 0.16f; _particles[slot].Vy = -0.22f - r1 * 0.14f; _particles[slot].LifeMs = 1150; }
                else if (type == 1) { _particles[slot].X = 12f + r0 * 72f; _particles[slot].Y = 8f + r1 * 24f; _particles[slot].Vx = (r0 - 0.5f) * 0.30f; _particles[slot].Vy = -0.20f - r1 * 0.16f; _particles[slot].LifeMs = 820; }
                else if (type == 2) { _particles[slot].X = 76f + r0 * 8f; _particles[slot].Y = 16f; _particles[slot].Vx = 0.08f; _particles[slot].Vy = -0.15f; _particles[slot].LifeMs = 1400; }
                else if (type == 3) { _particles[slot].X = 80f; _particles[slot].Y = 12f; _particles[slot].Vx = 0.03f; _particles[slot].Vy = -0.12f; _particles[slot].LifeMs = 1100; }
                else { _particles[slot].X = 78f; _particles[slot].Y = 18f; _particles[slot].Vx = 0f; _particles[slot].Vy = -0.04f; _particles[slot].LifeMs = 900; }
            }
        }

        // --- Pixel Drawing Helpers ---
        private static uint Premul(int r, int g, int b, int a)
        {
            if (a <= 0) return 0u;
            if (a >= 255) return (0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b);
            return (((uint)a << 24) | ((uint)((r * a) / 255) << 16) | ((uint)((g * a) / 255) << 8) | (uint)((b * a) / 255));
        }

        private void Px(int x, int y, uint col) { if (x >= 0 && x < W && y >= 0 && y < H) _fb[y * W + x] = col; }

        private void FillRect(int x, int y, int w, int h, uint col)
        {
            for (int dy = 0; dy < h; dy++)
            {
                int yy = y + dy;
                if (yy < 0 || yy >= H) continue;
                for (int dx = 0; dx < w; dx++)
                {
                    int xx = x + dx;
                    if (xx >= 0 && xx < W) _fb[yy * W + xx] = col;
                }
            }
        }

        private static readonly byte[][] FONT_DIGITS = new byte[][] {
            new byte[]{7,5,5,5,7}, new byte[]{2,6,2,2,7}, new byte[]{7,1,7,4,7}, new byte[]{7,1,7,1,7}, new byte[]{5,5,7,1,1},
            new byte[]{7,4,7,1,7}, new byte[]{7,4,7,5,7}, new byte[]{7,1,2,2,2}, new byte[]{7,5,7,5,7}, new byte[]{7,5,7,1,7}
        };

        private static readonly byte[][] FONT_LETTERS = new byte[][] {
            new byte[]{2,5,7,5,5}, new byte[]{6,5,6,5,6}, new byte[]{7,4,4,4,7}, new byte[]{6,5,5,5,6}, new byte[]{7,4,6,4,7},
            new byte[]{7,4,6,4,4}, new byte[]{7,4,5,5,7}, new byte[]{5,5,7,5,5}, new byte[]{7,2,2,2,7}, new byte[]{1,1,1,5,7},
            new byte[]{5,5,6,5,5}, new byte[]{4,4,4,4,7}, new byte[]{5,7,5,5,5}, new byte[]{5,7,7,5,5}, new byte[]{7,5,5,5,7},
            new byte[]{7,5,7,4,4}, new byte[]{7,5,5,7,3}, new byte[]{6,5,6,5,5}, new byte[]{7,4,7,1,7}, new byte[]{7,2,2,2,2},
            new byte[]{5,5,5,5,7}, new byte[]{5,5,5,5,2}, new byte[]{5,5,5,7,5}, new byte[]{5,5,2,5,5}, new byte[]{5,5,2,2,2},
            new byte[]{7,1,2,4,7}
        };

        private static byte[] GetGlyph(char c)
        {
            if (c >= 'a' && c <= 'z') c = (char)(c - 'a' + 'A');
            if (c >= '0' && c <= '9') return FONT_DIGITS[c - '0'];
            if (c >= 'A' && c <= 'Z') return FONT_LETTERS[c - 'A'];
            switch (c)
            {
                case '-': return new byte[] { 0, 0, 7, 0, 0 };
                case '=': return new byte[] { 0, 7, 0, 7, 0 };
                case '+': return new byte[] { 0, 2, 7, 2, 0 };
                case '[': return new byte[] { 6, 4, 4, 4, 6 };
                case ']': return new byte[] { 3, 1, 1, 1, 3 };
                case ';': return new byte[] { 0, 2, 0, 2, 4 };
                case '\'': return new byte[] { 2, 2, 0, 0, 0 };
                case ',': return new byte[] { 0, 0, 0, 2, 4 };
                case '.': return new byte[] { 0, 0, 0, 0, 2 };
                case '/': return new byte[] { 1, 1, 2, 4, 4 };
                case '\\': return new byte[] { 4, 4, 2, 1, 1 };
                case '`': return new byte[] { 4, 2, 0, 0, 0 };
                case '!': return new byte[] { 2, 2, 2, 0, 2 };
                case '?': return new byte[] { 7, 1, 3, 0, 2 };
                default: return new byte[] { 0, 0, 0, 0, 0 };
            }
        }

        private void DrawText3x5(string s, int x, int y, uint col)
        {
            int cx = x;
            for (int i = 0; i < s.Length; i++)
            {
                byte[] g = GetGlyph(s[i]);
                for (int r = 0; r < 5; r++)
                    for (int c = 0; c < 3; c++)
                        if ((g[r] & (4 >> c)) != 0) Px(cx + c, y + r, col);
                cx += 4;
            }
        }

        private void DrawBaseLayered(int cid, int ovIdx, int ox, int leanX, int bodyBob)
        {
            int[] baseArr = _bases[cid];
            uint[] pal = _pals[cid];

            for (int y = 0; y < SEAM_Y; y++)
            {
                int dy = y + bodyBob;
                if (dy < 0 || dy >= H) continue;
                int rowOff = y * W;
                for (int x = 0; x < W; x++)
                {
                    int ci = baseArr[rowOff + x];
                    if (ci < 0) continue;
                    int dx = ox + x + leanX;
                    if (dx >= 0 && dx < W) _fb[dy * W + dx] = pal[ci];
                }
            }

            if (ovIdx >= 0 && ovIdx < 6)
            {
                byte[] ov = _overlays[cid][ovIdx];
                for (int i = 0; i + 2 < ov.Length; i += 3)
                {
                    int dx = ox + ov[i] + leanX;
                    int dy = ov[i + 1] + bodyBob;
                    int ci = ov[i + 2];
                    if (ci != 255 && dx >= 0 && dx < W && dy >= 0 && dy < H) _fb[dy * W + dx] = pal[ci];
                }
            }

            for (int y = SEAM_Y; y < H; y++)
            {
                int rowOff = y * W;
                for (int x = 0; x < W; x++)
                {
                    int ci = baseArr[rowOff + x];
                    if (ci < 0) continue;
                    int dx = ox + x;
                    if (dx >= 0 && dx < W) _fb[y * W + dx] = pal[ci];
                }
            }
        }

        private static readonly string[] PAW_NORMAL = new string[] {
            "..OOOO..",
            ".OSSSSO.",
            "OSSSSSSO",
            "OSSSSSSO",
            ".OSddSO.",
            "..OOOO.."
        };

        private static readonly string[] PAW_PRESSED = new string[] {
            "..OOOO..",
            ".OSSSSO.",
            "OSSSSSSO",
            "OOSddSOO",
            "..OOOO.."
        };

        private void DrawPill7x3(int cx, int cy, uint col)
        {
            for (int dx = -2; dx <= 2; dx++) { Px(cx + dx, cy - 1, col); Px(cx + dx, cy + 1, col); }
            for (int dx = -3; dx <= 3; dx++) Px(cx + dx, cy, col);
        }

        private void DrawPill5x3(int cx, int cy, uint col, uint sh)
        {
            for (int dx = -2; dx <= 2; dx++) Px(cx + dx, cy, col);
            for (int dx = -1; dx <= 1; dx++) { Px(cx + dx, cy - 1, col); Px(cx + dx, cy + 1, sh); }
        }

        // ALWAYS-ATTACHED, FIXED-LENGTH plump chibi arm (shoulder -> sleeve -> cuff -> rounded paw!)
        // Hard reach invariant |hx - sx| <= 7.5px guarantees ZERO detachment and ZERO rubber-hose stretch!
        private void DrawAttachedChibiArm(int cid, float sx, float sy, float hx, float hy, bool isViewerLeft, bool isPressed)
        {
            uint outC = Premul(24, 28, 48, 255);
            uint sl, slS, cf, cfT, sk, skS;
            if (cid == 0)
            {
                sl = Premul(152, 54, 66, 255); slS = Premul(102, 34, 46, 255);
                cf = Premul(46, 50, 66, 255); cfT = Premul(72, 78, 102, 255);
                sk = Premul(255, 243, 238, 255); skS = Premul(246, 222, 214, 255);
            }
            else
            {
                sl = Premul(255, 252, 240, 255); slS = Premul(222, 218, 216, 255);
                cf = Premul(52, 54, 68, 255); cfT = Premul(232, 178, 72, 255);
                sk = Premul(255, 245, 236, 255); skS = Premul(248, 224, 210, 255);
            }

            float dx = hx - sx;
            if (dx < -7.5f) dx = -7.5f;
            if (dx > 7.5f) dx = 7.5f;
            float clampedHx = sx + dx;
            float wx = clampedHx;
            float wy = hy - 2.0f;

            const int steps = 10;
            int[] pxArr = new int[steps + 1];
            int[] pyArr = new int[steps + 1];
            float[] tArr = new float[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                float t = (float)i / (float)steps;
                double curve = (isViewerLeft ? -0.8 : 0.8) * Math.Sin(t * Math.PI);
                pxArr[i] = (int)Math.Round(sx + (wx - sx) * t + curve);
                pyArr[i] = (int)Math.Round(sy + (wy - sy) * t);
                tArr[i] = t;
            }

            for (int i = 0; i <= steps; i++)
            {
                if (tArr[i] < 0.12f) continue;
                DrawPill7x3(pxArr[i], pyArr[i], outC);
            }
            for (int i = 0; i <= steps; i++)
            {
                if (tArr[i] < 0.56f) DrawPill5x3(pxArr[i], pyArr[i], sl, slS);
                else if (tArr[i] < 0.78f) DrawPill5x3(pxArr[i], pyArr[i], cfT, cf);
                else DrawPill5x3(pxArr[i], pyArr[i], cf, outC);
            }

            int rx = (int)Math.Round(clampedHx) - 4;
            int ry = (int)Math.Round(hy) - 2;
            string[] paw = isPressed ? PAW_PRESSED : PAW_NORMAL;
            for (int py = 0; py < paw.Length; py++)
            {
                string row = paw[py];
                for (int px0 = 0; px0 < 8; px0++)
                {
                    char ch = row[px0];
                    if (ch == '.') continue;
                    Px(rx + px0, ry + py, (ch == 'O') ? outC : ((ch == 'S') ? sk : skS));
                }
            }
        }

        private void DrawDeskPropsAndMouse(int cid, long now, int ox)
        {
            uint darkOut = Premul(20, 24, 40, 255);
            int deskY = 83;
            int steam = (int)((now / 420) & 1);

            if (_showSideProps)
            {
                // Drink prop on VIEWER'S RIGHT (balances the desk opposite the mouse on viewer's left!)
                if (cid == 0)
                {
                    Px(ox + 87 + steam, deskY - 6, Premul(165, 215, 195, 220));
                    Px(ox + 90 - steam, deskY - 5, Premul(120, 175, 155, 190));
                    FillRect(ox + 86, deskY - 3, 7, 9, darkOut);
                    FillRect(ox + 87, deskY - 2, 5, 7, Premul(44, 52, 68, 255));
                    FillRect(ox + 87, deskY + 1, 5, 1, Premul(185, 58, 66, 255));
                    Px(ox + 85, deskY - 1, darkOut); Px(ox + 85, deskY + 2, darkOut);
                    Px(ox + 84, deskY, darkOut); Px(ox + 84, deskY + 1, darkOut);
                }
                else
                {
                    Px(ox + 87 + steam, deskY - 6, Premul(245, 225, 175, 220));
                    Px(ox + 90 - steam, deskY - 5, Premul(225, 195, 145, 190));
                    FillRect(ox + 86, deskY - 3, 7, 8, darkOut);
                    FillRect(ox + 87, deskY - 2, 5, 6, Premul(248, 242, 234, 255));
                    FillRect(ox + 87, deskY - 2, 5, 1, Premul(212, 130, 58, 255));
                    FillRect(ox + 87, deskY + 1, 5, 1, Premul(232, 188, 72, 255));
                    FillRect(ox + 85, deskY + 5, 9, 1, Premul(230, 220, 210, 255));
                    Px(ox + 85, deskY - 1, darkOut); Px(ox + 85, deskY + 1, darkOut); Px(ox + 84, deskY, darkOut);
                }
            }

            // Interactive 7x7 pixel mouse INSIDE built-in mousepad on VIEWER'S LEFT (character's RIGHT hand! x=20..33, y=79..87)
            // Character faces us: LMB (index finger) = INNER button (viewer's right half mx+4..5); RMB = OUTER button (viewer's left half mx+1..2)!
            int mx = ox + 24 - (int)Math.Round(_mouseOffX);
            int my = 80 + (int)Math.Round(_mouseOffY);
            bool pressL = (_mouseDownBtn == 1 || (now < _mouseClickFlashUntil && _mouseLastBtn == 1));
            bool pressR = (_mouseDownBtn == 2 || (now < _mouseClickFlashUntil && _mouseLastBtn == 2));
            bool wheelGlow = (now < _mouseWheelUntil);

            uint mBody = (cid == 0) ? Premul(62, 74, 102, 255) : Premul(244, 238, 232, 255);
            uint mSh = (cid == 0) ? Premul(44, 54, 76, 255) : Premul(210, 204, 202, 255);
            uint glowL = (cid == 0) ? Premul(92, 236, 198, 255) : Premul(112, 178, 248, 255);
            uint glowR = (cid == 0) ? Premul(236, 98, 108, 255) : Premul(252, 212, 92, 255);
            uint bOut = pressR ? glowR : mBody;
            uint bIn = pressL ? glowL : mBody;
            uint mWheel = wheelGlow ? Premul(255, 245, 150, 255) : glowL;

            FillRect(mx + 1, my, 5, 1, darkOut);
            FillRect(mx, my + 1, 7, 5, darkOut);
            FillRect(mx + 1, my + 6, 5, 1, darkOut);
            FillRect(mx + 1, my + 1, 5, 2, mBody);
            FillRect(mx + 1, my + 3, 2, 2, bOut);
            FillRect(mx + 4, my + 3, 2, 2, bIn);
            FillRect(mx + 1, my + 5, 2, 1, pressR ? bOut : mSh);
            FillRect(mx + 4, my + 5, 2, 1, pressL ? bIn : mSh);
            FillRect(mx + 3, my + 3, 1, 3, darkOut);
            int wy = my + 3 + (wheelGlow ? (int)((now / 60) & 1) : 1);
            Px(mx + 3, wy, mWheel);
        }

        private void DrawLitKeysAndSparks(long now)
        {
            for (int i = 0; i < _litKeys.Length; i++)
            {
                if (!_litKeys[i].Active) continue;
                long age = now - _litKeys[i].BornMs;
                if (age >= _litKeys[i].LifeMs) { _litKeys[i].Active = false; continue; }
                float fade = 1f - (float)age / (float)_litKeys[i].LifeMs;
                int a = Math.Min(255, (int)(255f * fade * 1.4f));
                FillRect(_litKeys[i].X, _litKeys[i].Y, _litKeys[i].W, 1, Premul(_litKeys[i].R, _litKeys[i].G, _litKeys[i].B, a));
                Px(_litKeys[i].X + _litKeys[i].W / 2, _litKeys[i].Y, Premul(255, 255, 255, (a * 8) / 10));
            }
            for (int i = 0; i < _sparks.Length; i++)
            {
                if (!_sparks[i].Active) continue;
                long age = now - _sparks[i].BornMs;
                if (age >= _sparks[i].LifeMs) { _sparks[i].Active = false; continue; }
                _sparks[i].X += _sparks[i].Vx;
                _sparks[i].Y += _sparks[i].Vy;
                _sparks[i].Vy += 0.025f;
                int a = (int)(255f * (1f - (float)age / (float)_sparks[i].LifeMs));
                Px((int)Math.Round(_sparks[i].X), (int)Math.Round(_sparks[i].Y), Premul(_sparks[i].R, _sparks[i].G, _sparks[i].B, a));
            }
        }

        private void DrawParticles(long now)
        {
            for (int i = 0; i < _particles.Length; i++)
            {
                if (!_particles[i].Active) continue;
                long age = now - _particles[i].BornMs;
                if (age >= _particles[i].LifeMs) { _particles[i].Active = false; continue; }
                _particles[i].X += _particles[i].Vx; _particles[i].Y += _particles[i].Vy;
                float t = (float)age / (float)_particles[i].LifeMs;
                int a = (t > 0.7f) ? Math.Max(30, (int)(255f * (1f - (t - 0.7f) / 0.3f))) : 255;
                int x = (int)_particles[i].X, y = (int)_particles[i].Y, tp = _particles[i].Type;
                if (tp == 0)
                {
                    uint c = Premul(250, 120, 155, a);
                    Px(x - 1, y, c); Px(x + 1, y, c); FillRect(x - 2, y + 1, 5, 1, c); FillRect(x - 1, y + 2, 3, 1, c); Px(x, y + 3, c);
                }
                else if (tp == 1)
                {
                    uint c = Premul(255, 232, 130, a);
                    Px(x, y - 1, c); Px(x - 1, y, c); Px(x, y, Premul(255, 255, 255, a)); Px(x + 1, y, c); Px(x, y + 1, c);
                }
                else if (tp == 2) DrawText3x5("Z", x, y, Premul(155, 200, 245, a));
                else if (tp == 3) DrawText3x5("!", x, y, Premul(255, 210, 110, a));
                else
                {
                    uint c = Premul(232, 82, 82, a);
                    Px(x - 1, y - 2, c); Px(x + 1, y - 2, c); Px(x - 2, y - 1, c); Px(x + 2, y - 1, c);
                    Px(x - 2, y + 1, c); Px(x + 2, y + 1, c); Px(x - 1, y + 2, c); Px(x + 1, y + 2, c);
                }
            }
        }

        private void DrawFloatingKeys(long now)
        {
            bool isAthrun = (_charIdx == 0);
            for (int i = 0; i < _keys.Length; i++)
            {
                if (!_keys[i].Active) continue;
                long age = now - _keys[i].BornMs;
                if (age >= _keys[i].LifeMs) { _keys[i].Active = false; continue; }
                _keys[i].X += _keys[i].Vx; _keys[i].Y += _keys[i].Vy; _keys[i].Vy *= 0.985f;
                float t = (float)age / (float)_keys[i].LifeMs;
                int a = (t > 0.72f) ? Math.Max(40, (int)(255f * (1f - (t - 0.72f) / 0.28f))) : 255;
                int x = (int)Math.Round(_keys[i].X), y = (int)Math.Round(_keys[i].Y), w = _keys[i].Width;
                const int h = 9;
                int br, bg, bb, fr, fg, fbC, tr, tg, tb;
                if (_keys[i].Zone == 'E' || _keys[i].Zone == 'M')
                {
                    if (isAthrun) { br = 220; bg = 88; bb = 96; fr = 54; fg = 26; fbC = 34; tr = 255; tg = 236; tb = 175; }
                    else          { br = 248; bg = 198; bb = 82; fr = 46; fg = 36; fbC = 24; tr = 255; tg = 252; tb = 228; }
                }
                else if (_keys[i].Zone == 'B')
                {
                    br = 230; bg = 105; bb = 115; fr = 52; fg = 26; fbC = 34; tr = 255; tg = 225; tb = 228;
                }
                else
                {
                    if (isAthrun) { br = 108; bg = 205; bb = 165; fr = 22; fg = 38; fbC = 48; tr = 238; tg = 255; tb = 246; }
                    else          { br = 112; bg = 174; bb = 245; fr = 24; fg = 36; fbC = 56; tr = 240; tg = 248; tb = 255; }
                }
                uint border = Premul(br, bg, bb, a);
                uint fill = Premul(fr, fg, fbC, a);
                uint bottom = Premul((br * 55) / 100, (bg * 55) / 100, (bb * 55) / 100, a);
                uint textC = Premul(tr, tg, tb, a);
                FillRect(x + 1, y, w - 2, 1, border);
                FillRect(x + 1, y + h - 1, w - 2, 1, bottom);
                FillRect(x, y + 1, 1, h - 2, border);
                FillRect(x + w - 1, y + 1, 1, h - 2, border);
                FillRect(x + 1, y + 1, w - 2, h - 2, fill);
                DrawText3x5(_keys[i].Label, x + 2, y + 2, textC);
            }
        }

        private void OnTickFrame()
        {
            long now = _clock.ElapsedMilliseconds;
            Array.Clear(_fb, 0, _fb.Length);

            if (now >= _nextBlinkMs)
            {
                _blinkUntilMs = now + 135;
                _nextBlinkMs = now + 2600 + _rng.Next(0, 2400);
            }
            if (_switchAnim > 0.01f)
            {
                _switchAnim -= 0.10f;
                if (_switchAnim < 0f) _switchAnim = 0f;
            }

            int ov = GetActiveOverlay(now);
            if (_charIdx == 0 && ov == 3 && now - _lastZzzMs > 1500)
            {
                _lastZzzMs = now;
                SpawnParticle(2, now);
            }

            // Smooth attached chibi arms & gentle body glide (character-facing perspective!)
            bool usingMouse = (_mouseDownBtn > 0 || now < _mouseActiveUntil);
            float bodyGoalX = usingMouse ? -4f : ((now < _leanUntil) ? (float)_bodyTx : 0f);
            _bodyX += (bodyGoalX - _bodyX) * 0.36f;
            int leanX = (int)Math.Round(_bodyX);

            float rRestX = 39f + leanX, rRestY = 79f;
            float lRestX = 59f + leanX, lRestY = 79f;
            bool lPressed = (now < _lhPressUntil);
            bool rPressed = usingMouse ? (_mouseDownBtn > 0 || now < _mouseClickFlashUntil) : (now < _rhPressUntil);

            float ltx = (now < _lhActiveUntil) ? _lhTx : lRestX;
            float lty = (now < _lhActiveUntil) ? _lhTy : lRestY;
            if (lPressed) lty += 1.0f;
            else if (now < _lhLiftUntil) lty -= 2.0f;

            float rtx, rty;
            if (usingMouse)
            {
                float btnOff = (_mouseDownBtn == 2 || (now < _mouseClickFlashUntil && _mouseLastBtn == 2)) ? -2f : 0f;
                rtx = 28f - _mouseOffX + btnOff;
                rty = 79f + _mouseOffY + (rPressed ? 1.0f : 0f);
            }
            else
            {
                rtx = (now < _rhActiveUntil) ? _rhTx : rRestX;
                rty = (now < _rhActiveUntil) ? _rhTy : rRestY;
                if (rPressed) rty += 1.0f;
                else if (now < _rhLiftUntil) rty -= 2.0f;
            }

            _lhX += (ltx - _lhX) * 0.48f;
            _lhY += (lty - _lhY) * 0.48f;
            _rhX += (rtx - _rhX) * 0.46f;
            _rhY += (rty - _rhY) * 0.46f;

            bool isActive = (lPressed || rPressed || usingMouse);
            int breathY = (!isActive && Math.Sin(now / 440.0) > 0.15) ? 1 : 0;
            int nodY = (now < _hitNodUntil) ? 1 : 0;
            int bodyBob = Math.Min(1, breathY + nodY);

            if (_switchAnim > 0.01f)
            {
                float t = 1f - _switchAnim;
                float ease = 1f - (1f - t) * (1f - t) * (1f - t);
                int prevOff = (int)Math.Round(-_switchDir * ease * W);
                int nextOff = (int)Math.Round(_switchDir * (1f - ease) * W);
                DrawBaseLayered(_prevCharIdx, -1, prevOff, 0, 0);
                DrawBaseLayered(_charIdx, ov, nextOff, leanX, bodyBob);
                DrawDeskPropsAndMouse(_charIdx, now, nextOff);
                DrawAttachedChibiArm(_charIdx, nextOff + 37 + leanX, 72 + bodyBob, nextOff + _rhX, _rhY, true, rPressed);
                DrawAttachedChibiArm(_charIdx, nextOff + 58 + leanX, 72 + bodyBob, nextOff + _lhX, _lhY, false, lPressed);
            }
            else
            {
                DrawBaseLayered(_charIdx, ov, 0, leanX, bodyBob);
                DrawDeskPropsAndMouse(_charIdx, now, 0);
                DrawLitKeysAndSparks(now);
                DrawAttachedChibiArm(_charIdx, 37 + leanX, 72 + bodyBob, _rhX, _rhY, true, rPressed);
                DrawAttachedChibiArm(_charIdx, 58 + leanX, 72 + bodyBob, _lhX, _lhY, false, lPressed);
            }

            DrawParticles(now);
            DrawFloatingKeys(now);
            PresentLayered();
        }

        private void PresentLayered()
        {
            if (_surface == null || this.IsDisposed || !this.IsHandleCreated) return;
            int sc = _scale;
            int dstW = W * sc;
            int dstH = H * sc;

            for (int y = 0; y < H; y++)
            {
                int srcRow = y * W;
                int dstRowBase = (y * sc) * dstW;
                for (int x = 0; x < W; x++)
                {
                    int col = unchecked((int)_fb[srcRow + x]);
                    int dx = x * sc;
                    for (int sx = 0; sx < sc; sx++) _scaledBuf[dstRowBase + dx + sx] = col;
                }
                for (int sy = 1; sy < sc; sy++)
                {
                    Buffer.BlockCopy(_scaledBuf, dstRowBase * 4, _scaledBuf, (dstRowBase + sy * dstW) * 4, dstW * 4);
                }
            }

            BitmapData bd = _surface.LockBits(new Rectangle(0, 0, dstW, dstH), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try { Marshal.Copy(_scaledBuf, 0, bd.Scan0, _scaledBuf.Length); }
            finally { _surface.UnlockBits(bd); }

            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = _surface.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);

                SIZE size = new SIZE { cx = dstW, cy = dstH };
                POINT srcPt = new POINT { x = 0, y = 0 };
                POINT topPos = new POINT { x = this.Left, y = this.Top };
                BLENDFUNCTION blend = new BLENDFUNCTION
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = AC_SRC_ALPHA
                };
                UpdateLayeredWindow(this.Handle, screenDc, ref topPos, ref size, memDc, ref srcPt, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                if (hBitmap != IntPtr.Zero) { SelectObject(memDc, oldBitmap); DeleteObject(hBitmap); }
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }
}
