using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

[assembly: System.Reflection.AssemblyTitle("鼠标模拟器")]
[assembly: System.Reflection.AssemblyProduct("鼠标模拟器")]
[assembly: System.Reflection.AssemblyDescription("自动连点鼠标的小工具")]
[assembly: System.Reflection.AssemblyVersion("1.1.14.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.1.14.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("V1.1.14")]

namespace MouseSimulator
{
    // ======================= 版本信息 =======================

    internal static class AppInfo
    {
        public const string Version = "1.1.14";
        public const string Display = "V1.1.14";
    }
    // ======================= 原生调用 =======================

    internal static class Native
    {
        public const uint INPUT_MOUSE = 0;
        public const uint MOUSEEVENTF_MOVE = 0x0001;
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        public const uint MOUSEEVENTF_LEFTUP = 0x0004;
        public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
        public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
        public const int VK_F10 = 0x79;
        public const int VK_F11 = 0x7A;
        public const int SM_XVIRTUALSCREEN = 76;
        public const int SM_YVIRTUALSCREEN = 77;
        public const int SM_CXVIRTUALSCREEN = 78;
        public const int SM_CYVIRTUALSCREEN = 79;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetCursorPos(out POINT p);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        /// <summary>自检开关：MOUSE_DRYRUN=1 时只跑计时逻辑，不真的点鼠标。</summary>
        public static bool DryRun = Environment.GetEnvironmentVariable("MOUSE_DRYRUN") == "1";

        private static INPUT MakeMouse(uint flags, uint data)
        {
            INPUT inp = new INPUT();
            inp.type = INPUT_MOUSE;
            inp.U.mi = new MOUSEINPUT();
            inp.U.mi.dx = 0;
            inp.U.mi.dy = 0;
            inp.U.mi.mouseData = data;
            inp.U.mi.dwFlags = flags;
            inp.U.mi.time = 0;
            inp.U.mi.dwExtraInfo = IntPtr.Zero;
            return inp;
        }

        /// <summary>绝对坐标移动：整块虚拟桌面归一化到 0–65535。</summary>
        private static INPUT MakeMove(int x, int y)
        {
            int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
            int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
            INPUT inp = MakeMouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, 0);
            inp.U.mi.dx = (int)Math.Round((x - vx) * 65535.0 / Math.Max(1, vw - 1));
            inp.U.mi.dy = (int)Math.Round((y - vy) * 65535.0 / Math.Max(1, vh - 1));
            return inp;
        }

        private static void BtnFlags(int btn, out uint down, out uint up)
        {
            if (btn == 1) { down = MOUSEEVENTF_RIGHTDOWN; up = MOUSEEVENTF_RIGHTUP; }
            else if (btn == 2) { down = MOUSEEVENTF_MIDDLEDOWN; up = MOUSEEVENTF_MIDDLEUP; }
            else { down = MOUSEEVENTF_LEFTDOWN; up = MOUSEEVENTF_LEFTUP; }
        }

        /// <summary>点一下：可选先移到 (x,y)，按下 -> 保持 holdMs -> 抬起。</summary>
        public static bool SendClick(int btn, int holdMs, bool atPoint, int x, int y)
        {
            if (DryRun) return true;   // 离屏自检用：只跑计时逻辑，不真点鼠标
            uint down, up;
            BtnFlags(btn, out down, out up);
            int size = Marshal.SizeOf(typeof(INPUT));
            INPUT[] seq = atPoint ? new INPUT[] { MakeMove(x, y), MakeMouse(down, 0) }
                                  : new INPUT[] { MakeMouse(down, 0) };
            uint a = SendInput((uint)seq.Length, seq, size);
            if (holdMs > 0) Thread.Sleep(holdMs);
            uint b = SendInput(1, new INPUT[] { MakeMouse(up, 0) }, size);
            return a == (uint)seq.Length && b == 1;
        }

        /// <summary>中途被打断时补一个抬起，免得按键卡在按下状态。</summary>
        public static void ReleaseButton(int btn)
        {
            if (DryRun) return;
            uint down, up;
            BtnFlags(btn, out down, out up);
            SendInput(1, new INPUT[] { MakeMouse(up, 0) }, Marshal.SizeOf(typeof(INPUT)));
        }

        public static Point CursorPos()
        {
            POINT p;
            if (GetCursorPos(out p)) return new Point(p.X, p.Y);
            return Cursor.Position;
        }

        public static bool IsDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        /// <summary>自上次调用后是否被按过（低位标记，读一次就清），用来抓快速轻点。</summary>
        public static bool WasPressed(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x0001) != 0;
        }

        public static void DragWindow(IntPtr handle)
        {
            ReleaseCapture();
            SendMessage(handle, 0xA1 /*WM_NCLBUTTONDOWN*/, 0x2 /*HTCAPTION*/, 0);
        }
    }

    // ======================= 毛玻璃（系统亚克力） =======================

    internal static class Glass
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public int GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinCompAttrData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WinCompAttrData data);

        private const int WCA_ACCENT_POLICY = 19;
        private const int ACCENT_DISABLED = 0;
        private const int ACCENT_BLURBEHIND = 3;
        private const int ACCENT_ACRYLICBLURBEHIND = 4;

        /// <summary>给窗口加上亚克力/模糊背景。tint 的 Alpha 决定染色浓度。</summary>
        public static bool Apply(IntPtr hwnd, Color tint, bool acrylic)
        {
            try
            {
                AccentPolicy p = new AccentPolicy();
                p.AccentState = acrylic ? ACCENT_ACRYLICBLURBEHIND : ACCENT_BLURBEHIND;
                p.AccentFlags = 2;
                // GradientColor 是 ABGR 顺序
                p.GradientColor = (tint.A << 24) | (tint.B << 16) | (tint.G << 8) | tint.R;
                return Push(hwnd, p);
            }
            catch { return false; }
        }

        public static void Clear(IntPtr hwnd)
        {
            try
            {
                AccentPolicy p = new AccentPolicy();
                p.AccentState = ACCENT_DISABLED;
                Push(hwnd, p);
            }
            catch { }
        }

        private static bool Push(IntPtr hwnd, AccentPolicy policy)
        {
            int size = Marshal.SizeOf(typeof(AccentPolicy));
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, buf, false);
                WinCompAttrData d = new WinCompAttrData();
                d.Attribute = WCA_ACCENT_POLICY;
                d.Data = buf;
                d.SizeOfData = size;
                return SetWindowCompositionAttribute(hwnd, ref d) != 0;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }

    // ======================= 画图与主题 =======================

    internal static class Gfx
    {
        public static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(rad * 2f, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>只有上面两个角是圆的（用于顶部标题条）。</summary>
        public static GraphicsPath TopRound(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2f;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
            p.CloseFigure();
            return p;
        }

        /// <summary>很轻的投影，模拟浮起的卡片。</summary>
        public static void Shadow(Graphics g, RectangleF r, float rad, int strength)
        {
            for (int i = 4; i >= 1; i--)
            {
                using (GraphicsPath p = Round(new RectangleF(r.X - i, r.Y + i * 1.2f, r.Width + i * 2, r.Height + i * 2), rad + i))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(Math.Max(3, strength / (i * 2)), 60, 80, 120)))
                    g.FillPath(b, p);
            }
        }

        public static void FillRound(Graphics g, Brush b, RectangleF r, float rad)
        {
            using (GraphicsPath p = Round(r, rad)) g.FillPath(b, p);
        }

        /// <summary>带一圈白边的文字：真透明主题底下是桌面，字自己带亮边才在什么壁纸上都看得清。</summary>
        public static void HaloText(Graphics g, string text, Font font, Rectangle box, Color color, TextFormatFlags flags)
        {
            if (Theme.ClearGlass && text.Length > 0)
            {
                // 只压一道往右下错开半像素的柔白影子，不做八方向描边，否则小字会糊成一团重影
                TextRenderer.DrawText(g, text, font,
                    new Rectangle(box.X + 1, box.Y + 1, box.Width, box.Height),
                    Color.FromArgb(210, 255, 255, 255), flags);
            }
            TextRenderer.DrawText(g, text, font, box, color, flags);
        }

        public static void HaloText(Graphics g, string text, Font font, Point pt, Color color, TextFormatFlags flags)
        {
            HaloText(g, text, font, new Rectangle(pt.X, pt.Y, 640, 40), color, flags);
        }

        /// <summary>色相旋转 + 明度微调，用来从主色派生出渐变第二色。</summary>
        public static Color Shift(Color c, float hueDeg, float lightAdd)
        {
            float h, s, l;
            ToHsl(c, out h, out s, out l);
            h = (h + hueDeg) % 360f;
            if (h < 0f) h += 360f;
            l = Math.Max(0.08f, Math.Min(0.94f, l + lightAdd));
            return FromHsl(h, s, l);
        }

        /// <summary>色相 / 饱和度 / 明度一起调，动态主题逐帧用它算出当前主色。</summary>
        public static Color Tune(Color c, float hueDeg, float satMul, float lightAdd)
        {
            float h, s, l;
            ToHsl(c, out h, out s, out l);
            h = (h + hueDeg) % 360f;
            if (h < 0f) h += 360f;
            s = Math.Max(0f, Math.Min(1f, s * satMul));
            l = Math.Max(0.10f, Math.Min(0.90f, l + lightAdd));
            return FromHsl(h, s, l);
        }

        public static void ToHsl(Color c, out float h, out float s, out float l)
        {
            float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
            float max = Math.Max(r, Math.Max(g, b));
            float min = Math.Min(r, Math.Min(g, b));
            l = (max + min) / 2f;
            if (Math.Abs(max - min) < 0.0001f) { h = 0f; s = 0f; return; }
            float d = max - min;
            s = l > 0.5f ? d / (2f - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6f : 0f);
            else if (max == g) h = (b - r) / d + 2f;
            else h = (r - g) / d + 4f;
            h *= 60f;
        }

        public static Color FromHsl(float h, float s, float l)
        {
            if (s <= 0f) { int v = (int)Math.Round(l * 255f); return Color.FromArgb(v, v, v); }
            float q = l < 0.5f ? l * (1f + s) : l + s - l * s;
            float p = 2f * l - q;
            return Color.FromArgb(Hue2Rgb(p, q, h / 360f + 1f / 3f),
                                  Hue2Rgb(p, q, h / 360f),
                                  Hue2Rgb(p, q, h / 360f - 1f / 3f));
        }

        private static int Hue2Rgb(float p, float q, float t)
        {
            if (t < 0f) t += 1f;
            if (t > 1f) t -= 1f;
            float v;
            if (t < 1f / 6f) v = p + (q - p) * 6f * t;
            else if (t < 0.5f) v = q;
            else if (t < 2f / 3f) v = p + (q - p) * (2f / 3f - t) * 6f;
            else v = p;
            return (int)Math.Round(Math.Max(0f, Math.Min(1f, v)) * 255f);
        }

        // 保色相提亮：保证颜色在深色玻璃底上足够可读（换任何主题都不会“看不见”）
        public static Color Lift(Color c, float minLum)
        {
            float l = (0.299f * c.R + 0.587f * c.G + 0.114f * c.B) / 255f;
            if (l >= minLum) return c;
            float t = (minLum - l) / Math.Max(0.02f, 1f - l);
            return Mix(c, Color.White, t);
        }

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t),
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }
    }

    internal static class Theme
    {
        /// <summary>用户选定的原始主色；动态主题会在它上面做时间漂移。</summary>
        public static Color Accent1Raw = Color.FromArgb(23, 191, 160);
        public static Color Accent2Raw = Color.FromArgb(128, 88, 246);
        public static Color MiniAccent = Color.FromArgb(23, 191, 160);

        /// <summary>透明玻璃主题：主色按半透明画，底色/柔光从玻璃里透出来。</summary>
        public static bool Glass;
        /// <summary>色板里那枚「透明玻璃」的颜色，选中它就自动进玻璃模式。</summary>
        public static readonly Color GlassColor = Color.FromArgb(170, 202, 232);
        public const int GlassAlpha = 176;

        /// <summary>真透明：底色和卡片内里整块抠掉，直接看见后面的桌面，只留字和控件。</summary>
        public static bool ClearGlass;
        /// <summary>「真透明」那一套的标色（主题馆 / 色板认识它）。</summary>
        public static readonly Color ClearSwatch = Color.FromArgb(247, 249, 252);
        /// <summary>抠图键色：画成这个色的像素会变成透明，所以必须挑一个界面里绝不用的怪色。</summary>
        public static readonly Color ClearKey = Color.FromArgb(236, 240, 246);

        static Color Glassify(Color c)
        {
            return Glass ? Color.FromArgb(GlassAlpha, c.R, c.G, c.B) : c;
        }

        /// <summary>画界面时用这个：动态主题开着就返回当前帧颜色，关着就是原始色；玻璃模式再压一层透明度。</summary>
        public static Color Accent1
        {
            get { return Glassify(Motion.Mask == 0 ? Accent1Raw : Motion.C1); }
            set { Accent1Raw = value; }
        }

        public static Color Accent2
        {
            get { return Glassify(Motion.Mask == 0 ? Accent2Raw : Motion.C2); }
            set { Accent2Raw = value; }
        }

        /// <summary>主题颜色馆上次被拖到的位置（Point.Empty = 没拖过，居中显示）。</summary>
        public static Point GalleryPos = Point.Empty;

        /// <summary>动效面板上次的位置。</summary>
        public static Point FxPos = Point.Empty;

        /// <summary>没改过颜色时也要保证渐变第二色跟主色同族，不然首启动会青配紫。</summary>
        static Theme()
        {
            Accent2Raw = Gfx.Shift(Accent1Raw, 26f, 0.05f);
        }

        // 可选主色调（“自己调节颜色”用）：按色相从深蓝一路排到紫，末尾追加秋、夏、冬三季色与深海蓝，共 41 个
        // 可选主色调（“自己调节颜色”用）：按色系分组排列，共 41 个
        // 蓝 8 / 青绿 10 / 黄橙 6 / 红粉 6 / 紫 5 / 棕灰 6
        public static readonly Color[] Swatches = new Color[]
        {
            // —— 蓝 ——
            Color.FromArgb(36, 59, 143),    // 深空蓝
            Color.FromArgb(74, 90, 214),    // 藏青
            Color.FromArgb(91, 98, 224),    // 靛蓝
            Color.FromArgb(74, 126, 255),   // 电光蓝（默认）
            Color.FromArgb(46, 143, 245),   // 亮蓝
            Color.FromArgb(169, 214, 255),  // 冰蓝
            Color.FromArgb(127, 196, 240),  // 夏日晴空
            Color.FromArgb(22, 41, 79),     // 深海蓝
            // —— 青绿 ——
            Color.FromArgb(24, 176, 204),   // 天青
            Color.FromArgb(14, 116, 144),   // 深海青
            Color.FromArgb(23, 191, 160),   // 青碧
            Color.FromArgb(127, 224, 176),  // 薄荷绿
            Color.FromArgb(46, 178, 118),   // 翡翠
            Color.FromArgb(95, 194, 74),    // 草绿
            Color.FromArgb(107, 142, 35),   // 苔藓绿
            Color.FromArgb(168, 198, 60),   // 黄绿
            Color.FromArgb(134, 215, 200),  // 湖水薄荷
            Color.FromArgb(47, 93, 80),     // 松针墨绿
            // —— 黄橙 ——
            Color.FromArgb(245, 213, 71),   // 柠檬黄
            Color.FromArgb(226, 179, 60),   // 金黄
            Color.FromArgb(231, 176, 46),   // 银杏金
            Color.FromArgb(250, 138, 61),   // 琥珀橙
            Color.FromArgb(232, 98, 12),    // 南瓜橙
            Color.FromArgb(200, 161, 90),   // 麦穗金褐
            Color.FromArgb(234, 152, 100),  // 杏橘
            // —— 红粉 ——
            Color.FromArgb(242, 96, 78),    // 珊瑚红
            Color.FromArgb(188, 48, 40),    // 枫叶红
            Color.FromArgb(217, 161, 154),  // 玫瑰金
            Color.FromArgb(226, 58, 107),   // 玫红
            Color.FromArgb(240, 84, 152),   // 玫瑰粉
            Color.FromArgb(255, 179, 199),  // 桃粉
            Color.FromArgb(232, 131, 122),  // 珊瑚粉
            // —— 紫 ——
            Color.FromArgb(194, 77, 232),   // 品紫
            Color.FromArgb(138, 92, 246),   // 紫罗兰
            Color.FromArgb(195, 165, 240),  // 紫丁香
            Color.FromArgb(123, 63, 160),   // 葡萄紫
            Color.FromArgb(110, 78, 122),   // 暮紫
            // —— 棕灰 ——
            Color.FromArgb(201, 123, 74),   // 焦糖
            Color.FromArgb(96, 108, 138),   // 石墨灰
            Color.FromArgb(124, 122, 48),   // 橄榄褐
            Color.FromArgb(150, 82, 46),    // 赭石
            Color.FromArgb(100, 62, 46),    // 栗壳棕
            Color.FromArgb(184, 203, 224),  // 霜雪蓝灰
            // —— 霓虹（彩虹渐变）——
            Color.FromArgb(162, 235, 120),  // 荧光绿
            Color.FromArgb(255, 179, 0),    // 金橙
            Color.FromArgb(255, 122, 6),    // 荧光橙
            Color.FromArgb(255, 71, 17),    // 朱红
            Color.FromArgb(255, 14, 67),    // 猩红
            Color.FromArgb(250, 16, 149),   // 洋红
            Color.FromArgb(242, 34, 216),   // 品红
            Color.FromArgb(226, 24, 250)    // 霓虹紫
        };

        /// <summary>透明玻璃：单独一格，选中后整窗进玻璃模式（半透明主色）。</summary>
        public static readonly Color GlassSwatch = GlassColor;

        // 与 Swatches 一一对应的中文色名
        public static readonly string[] SwatchNames = new string[]
        {
            "深空蓝", "藏青", "靛蓝", "电光蓝", "亮蓝", "冰蓝", "夏日晴空", "深海蓝",
            "天青", "深海青", "青碧", "薄荷绿", "翡翠", "草绿", "苔藓绿", "黄绿", "湖水薄荷", "松针墨绿",
            "柠檬黄", "金黄", "银杏金", "琥珀橙", "南瓜橙", "麦穗金褐", "杏橘",
            "珊瑚红", "枫叶红", "玫瑰金", "玫红", "玫瑰粉", "桃粉", "珊瑚粉",
            "品紫", "紫罗兰", "紫丁香", "葡萄紫", "暮紫",
            "焦糖", "石墨灰", "橄榄褐", "赭石", "栗壳棕", "霜雪蓝灰",
            "荧光绿", "金橙", "荧光橙", "朱红", "猩红", "洋红", "品红", "霓虹紫"
        };
        /// <summary>一套主题 = 主窗主色 + 小窗色，成套换才好看。</summary>
        public struct ThemePreset
        {
            public string Name;
            public Color Main;
            public Color Mini;
            public int Group;                  // 所属分类，见 Groups
            public bool Glass;                 // 透明玻璃：主色按半透明画
            public bool Clear;                 // 真透明：底色整块抠掉
            public ThemePreset(string name, Color main, Color mini, int group)
            {
                Name = name; Main = main; Mini = mini; Group = group; Glass = false; Clear = false;
            }
            public ThemePreset(string name, Color main, Color mini, int group, bool glass)
            {
                Name = name; Main = main; Mini = mini; Group = group; Glass = glass; Clear = false;
            }
            public ThemePreset(string name, Color main, Color mini, int group, bool glass, bool clear)
            {
                Name = name; Main = main; Mini = mini; Group = group; Glass = glass; Clear = clear;
            }
        }

        /// <summary>主题色馆的分类：冷调蓝青 / 自然绿意 / 暖调橙黄 / 甜粉紫 / 沉稳深色 / 古风清雅 / 古风浓韵 /
        /// 撞色霓虹 / 莫兰迪 / 金属质感 / 宝石色 / 透明玻璃 / 晨光浅调 / 夜行微光 / 纸墨书香 / 赛博幻彩。</summary>
        public static readonly string[] Groups = new string[]
        {
            "冷调蓝青", "自然绿意", "暖调橙黄", "甜粉紫", "沉稳深色", "古风清雅", "古风浓韵",
            "撞色霓虹", "莫兰迪", "金属质感", "宝石色", "透明玻璃",
            "晨光浅调", "夜行微光", "纸墨书香", "赛博幻彩"
        };

        // 主题色馆的 1050 套配色：前 11 类各 66 套、透明玻璃 20 套，后 4 类各 76 套，
        // 顺序即界面顺序（3 列，一屏 6 套，超出一屏可滚动）
        public static readonly ThemePreset[] Presets = new ThemePreset[]
        {
            // ---------------- 冷调蓝青 ----------------
            new ThemePreset("青碧",    Color.FromArgb(23, 191, 160),  Color.FromArgb(23, 191, 160),  0),
            new ThemePreset("海蓝",    Color.FromArgb(37, 99, 235),   Color.FromArgb(56, 189, 248),  0),
            new ThemePreset("靛夜",    Color.FromArgb(79, 70, 229),   Color.FromArgb(99, 102, 241),  0),
            new ThemePreset("天青",    Color.FromArgb(14, 165, 233),  Color.FromArgb(125, 211, 252), 0),
            new ThemePreset("湖蓝",    Color.FromArgb(3, 105, 161),   Color.FromArgb(56, 189, 248),  0),
            new ThemePreset("深海",    Color.FromArgb(30, 58, 138),   Color.FromArgb(59, 130, 246),  0),
            new ThemePreset("宝蓝",    Color.FromArgb(29, 78, 216),   Color.FromArgb(96, 165, 250),  0),
            new ThemePreset("群青",    Color.FromArgb(67, 86, 214),   Color.FromArgb(124, 143, 245), 0),
            new ThemePreset("冰蓝",    Color.FromArgb(165, 200, 228), Color.FromArgb(212, 231, 245), 0),
            new ThemePreset("雾青",    Color.FromArgb(107, 154, 168), Color.FromArgb(169, 200, 210), 0),
            new ThemePreset("松石",    Color.FromArgb(42, 157, 143),  Color.FromArgb(111, 211, 199), 0),
            new ThemePreset("孔雀蓝",  Color.FromArgb(11, 110, 153),  Color.FromArgb(56, 163, 196),  0),
            new ThemePreset("夜航",    Color.FromArgb(16, 31, 60),    Color.FromArgb(43, 74, 120),   0),
            new ThemePreset("星蓝",    Color.FromArgb(76, 110, 245),  Color.FromArgb(141, 162, 247), 0),
            new ThemePreset("苍青",    Color.FromArgb(92, 126, 158),  Color.FromArgb(147, 175, 199), 0),
            new ThemePreset("燕蓝",    Color.FromArgb(44, 62, 107),   Color.FromArgb(91, 119, 168),  0),
            new ThemePreset("霜蓝",    Color.FromArgb(143, 182, 206), Color.FromArgb(196, 219, 232), 0),
            new ThemePreset("霁蓝",    Color.FromArgb(28, 111, 168),  Color.FromArgb(78, 155, 203),  0),
            new ThemePreset("电泳蓝",  Color.FromArgb(0, 180, 216),   Color.FromArgb(99, 216, 237),  0),
            new ThemePreset("墨蓝",    Color.FromArgb(27, 42, 68),    Color.FromArgb(61, 88, 120),   0),
            // ---------------- 自然绿意 ----------------
            new ThemePreset("森绿",    Color.FromArgb(22, 163, 74),   Color.FromArgb(74, 222, 128),  1),
            new ThemePreset("墨绿",    Color.FromArgb(15, 118, 110),  Color.FromArgb(45, 212, 191),  1),
            new ThemePreset("薄荷",    Color.FromArgb(16, 185, 129),  Color.FromArgb(110, 231, 183), 1),
            new ThemePreset("松针",    Color.FromArgb(20, 83, 45),    Color.FromArgb(22, 163, 74),   1),
            new ThemePreset("橄榄",    Color.FromArgb(77, 124, 15),   Color.FromArgb(163, 230, 53),  1),
            new ThemePreset("青柠",    Color.FromArgb(101, 163, 13),  Color.FromArgb(190, 242, 100), 1),
            new ThemePreset("苔绿",    Color.FromArgb(79, 121, 66),   Color.FromArgb(143, 174, 126), 1),
            new ThemePreset("竹叶",    Color.FromArgb(107, 142, 78),  Color.FromArgb(157, 187, 122), 1),
            new ThemePreset("抹茶",    Color.FromArgb(136, 176, 75),  Color.FromArgb(183, 210, 132), 1),
            new ThemePreset("森林",    Color.FromArgb(11, 93, 59),    Color.FromArgb(46, 139, 98),   1),
            new ThemePreset("翡翠",    Color.FromArgb(15, 163, 107),  Color.FromArgb(95, 209, 160),  1),
            new ThemePreset("草甸",    Color.FromArgb(111, 174, 62),  Color.FromArgb(163, 206, 124), 1),
            new ThemePreset("青苔",    Color.FromArgb(124, 143, 90),  Color.FromArgb(174, 190, 143), 1),
            new ThemePreset("湖绿",    Color.FromArgb(46, 139, 122),  Color.FromArgb(107, 192, 176), 1),
            new ThemePreset("孔雀绿",  Color.FromArgb(14, 122, 107),  Color.FromArgb(63, 175, 158),  1),
            new ThemePreset("苔原",    Color.FromArgb(138, 158, 123), Color.FromArgb(185, 200, 174), 1),
            new ThemePreset("柳绿",    Color.FromArgb(143, 191, 106), Color.FromArgb(188, 220, 158), 1),
            new ThemePreset("青竹",    Color.FromArgb(78, 140, 106),  Color.FromArgb(134, 185, 156), 1),
            new ThemePreset("松露",    Color.FromArgb(59, 90, 69),    Color.FromArgb(110, 143, 118), 1),
            new ThemePreset("油绿",    Color.FromArgb(31, 122, 76),   Color.FromArgb(79, 169, 122),  1),
            // ---------------- 暖调橙黄 ----------------
            new ThemePreset("焦糖",    Color.FromArgb(217, 119, 6),   Color.FromArgb(251, 191, 36),  2),
            new ThemePreset("南瓜",    Color.FromArgb(234, 88, 12),   Color.FromArgb(253, 186, 116), 2),
            new ThemePreset("柠檬",    Color.FromArgb(202, 138, 4),   Color.FromArgb(250, 204, 21),  2),
            new ThemePreset("琥珀",    Color.FromArgb(180, 83, 9),    Color.FromArgb(245, 158, 11),  2),
            new ThemePreset("落日",    Color.FromArgb(249, 115, 22),  Color.FromArgb(253, 186, 116), 2),
            new ThemePreset("蜜桃",    Color.FromArgb(251, 146, 60),  Color.FromArgb(254, 215, 170), 2),
            new ThemePreset("蜂蜜",    Color.FromArgb(232, 162, 28),  Color.FromArgb(246, 200, 103), 2),
            new ThemePreset("姜黄",    Color.FromArgb(201, 143, 31),  Color.FromArgb(231, 183, 92),  2),
            new ThemePreset("奶茶",    Color.FromArgb(176, 137, 104), Color.FromArgb(211, 180, 155), 2),
            new ThemePreset("砖橙",    Color.FromArgb(193, 80, 46),   Color.FromArgb(226, 138, 107), 2),
            new ThemePreset("柿橙",    Color.FromArgb(226, 113, 29),  Color.FromArgb(242, 164, 95),  2),
            new ThemePreset("杏黄",    Color.FromArgb(242, 181, 68),  Color.FromArgb(248, 210, 139), 2),
            new ThemePreset("麦芽",    Color.FromArgb(169, 116, 58),  Color.FromArgb(203, 160, 122), 2),
            new ThemePreset("赤陶",    Color.FromArgb(180, 85, 60),   Color.FromArgb(214, 140, 116), 2),
            new ThemePreset("橙焰",    Color.FromArgb(255, 122, 0),   Color.FromArgb(255, 176, 92),  2),
            new ThemePreset("珊瑚橙",  Color.FromArgb(242, 107, 78),  Color.FromArgb(247, 160, 139), 2),
            new ThemePreset("象牙",    Color.FromArgb(206, 186, 142), Color.FromArgb(232, 220, 186), 2),
            new ThemePreset("栗金",    Color.FromArgb(140, 90, 43),   Color.FromArgb(185, 138, 94),  2),
            new ThemePreset("芥末",    Color.FromArgb(201, 162, 39),  Color.FromArgb(227, 199, 102), 2),
            new ThemePreset("焙茶",    Color.FromArgb(138, 98, 66),   Color.FromArgb(178, 142, 111), 2),
            // ---------------- 甜粉紫 ----------------
            new ThemePreset("樱粉",    Color.FromArgb(236, 72, 153),  Color.FromArgb(249, 168, 212), 3),
            new ThemePreset("薰衣草",  Color.FromArgb(139, 92, 246),  Color.FromArgb(192, 132, 252), 3),
            new ThemePreset("酒红",    Color.FromArgb(190, 18, 60),   Color.FromArgb(251, 113, 133), 3),
            new ThemePreset("玫瑰",    Color.FromArgb(225, 29, 72),   Color.FromArgb(253, 164, 175), 3),
            new ThemePreset("葡萄",    Color.FromArgb(124, 58, 237),  Color.FromArgb(167, 139, 250), 3),
            new ThemePreset("珊瑚",    Color.FromArgb(255, 107, 107), Color.FromArgb(255, 179, 179), 3),
            new ThemePreset("桃粉",    Color.FromArgb(247, 166, 196), Color.FromArgb(253, 211, 225), 3),
            new ThemePreset("紫藤",    Color.FromArgb(155, 126, 222), Color.FromArgb(195, 176, 236), 3),
            new ThemePreset("藕粉",    Color.FromArgb(230, 184, 200), Color.FromArgb(242, 214, 223), 3),
            new ThemePreset("莓果",    Color.FromArgb(176, 41, 90),   Color.FromArgb(212, 105, 142), 3),
            new ThemePreset("兰花紫",  Color.FromArgb(123, 75, 196),  Color.FromArgb(169, 139, 224), 3),
            new ThemePreset("樱落",    Color.FromArgb(232, 160, 184), Color.FromArgb(243, 203, 218), 3),
            new ThemePreset("胭紫",    Color.FromArgb(107, 63, 160),  Color.FromArgb(154, 120, 199), 3),
            new ThemePreset("蜜桃粉",  Color.FromArgb(255, 180, 162), Color.FromArgb(255, 217, 207), 3),
            new ThemePreset("星紫",    Color.FromArgb(91, 75, 138),   Color.FromArgb(138, 123, 184), 3),
            new ThemePreset("玫瑰红",  Color.FromArgb(194, 24, 91),   Color.FromArgb(226, 108, 151), 3),
            new ThemePreset("淡紫灰",  Color.FromArgb(185, 167, 201), Color.FromArgb(216, 203, 227), 3),
            new ThemePreset("梅子",    Color.FromArgb(142, 58, 89),   Color.FromArgb(184, 108, 136), 3),
            new ThemePreset("樱花白",  Color.FromArgb(226, 190, 200), Color.FromArgb(245, 226, 232), 3),
            new ThemePreset("锦葵",    Color.FromArgb(166, 92, 134),  Color.FromArgb(201, 139, 173), 3),
            // ---------------- 沉稳深色 ----------------
            new ThemePreset("石墨",    Color.FromArgb(51, 65, 85),    Color.FromArgb(100, 116, 139), 4),
            new ThemePreset("雾蓝",    Color.FromArgb(71, 85, 105),   Color.FromArgb(148, 163, 184), 4),
            new ThemePreset("午夜",    Color.FromArgb(30, 41, 59),    Color.FromArgb(71, 85, 105),   4),
            new ThemePreset("栗棕",    Color.FromArgb(120, 53, 15),   Color.FromArgb(180, 83, 9),    4),
            new ThemePreset("苔灰",    Color.FromArgb(63, 63, 70),    Color.FromArgb(113, 113, 122), 4),
            new ThemePreset("森夜",    Color.FromArgb(6, 78, 59),     Color.FromArgb(16, 185, 129),  4),
            new ThemePreset("炭黑",    Color.FromArgb(34, 38, 43),    Color.FromArgb(74, 80, 88),    4),
            new ThemePreset("铁灰",    Color.FromArgb(75, 85, 99),    Color.FromArgb(123, 135, 148), 4),
            new ThemePreset("深褐",    Color.FromArgb(78, 52, 46),    Color.FromArgb(125, 91, 82),   4),
            new ThemePreset("靛黑",    Color.FromArgb(26, 34, 51),    Color.FromArgb(53, 67, 92),    4),
            new ThemePreset("岩灰",    Color.FromArgb(90, 96, 104),   Color.FromArgb(138, 144, 152), 4),
            new ThemePreset("咖啡",    Color.FromArgb(78, 59, 49),    Color.FromArgb(123, 97, 82),   4),
            new ThemePreset("橄榄褐",  Color.FromArgb(91, 83, 64),    Color.FromArgb(135, 124, 99),  4),
            new ThemePreset("深松",    Color.FromArgb(27, 59, 51),    Color.FromArgb(58, 107, 93),   4),
            new ThemePreset("雾灰",    Color.FromArgb(107, 114, 128), Color.FromArgb(156, 163, 175), 4),
            new ThemePreset("旧金",    Color.FromArgb(122, 100, 40),  Color.FromArgb(169, 143, 78),  4),
            new ThemePreset("暗红棕",  Color.FromArgb(90, 46, 42),    Color.FromArgb(139, 87, 81),   4),
            new ThemePreset("深蓝灰",  Color.FromArgb(44, 58, 78),    Color.FromArgb(79, 99, 128),   4),
            new ThemePreset("墨印",    Color.FromArgb(43, 43, 43),    Color.FromArgb(85, 85, 85),    4),
            new ThemePreset("深瓦",    Color.FromArgb(67, 48, 44),    Color.FromArgb(111, 83, 77),   4),
            // ---------------- 古风清雅 ----------------
            new ThemePreset("月白",    Color.FromArgb(143, 173, 185), Color.FromArgb(206, 224, 230), 5),
            new ThemePreset("竹青",    Color.FromArgb(120, 146, 98),  Color.FromArgb(166, 190, 142), 5),
            new ThemePreset("青瓷",    Color.FromArgb(122, 168, 163), Color.FromArgb(183, 211, 206), 5),
            new ThemePreset("秋香",    Color.FromArgb(217, 182, 17),  Color.FromArgb(235, 212, 91),  5),
            new ThemePreset("藕荷",    Color.FromArgb(196, 158, 178), Color.FromArgb(229, 205, 219), 5),
            new ThemePreset("檀色",    Color.FromArgb(179, 109, 97),  Color.FromArgb(214, 160, 148), 5),
            new ThemePreset("缥色",    Color.FromArgb(168, 200, 216), Color.FromArgb(206, 224, 234), 5),
            new ThemePreset("空青",    Color.FromArgb(127, 169, 160), Color.FromArgb(172, 199, 192), 5),
            new ThemePreset("石绿",    Color.FromArgb(143, 176, 154), Color.FromArgb(185, 207, 192), 5),
            new ThemePreset("藤黄",    Color.FromArgb(217, 167, 48),  Color.FromArgb(235, 201, 111), 5),
            new ThemePreset("胭脂淡",  Color.FromArgb(201, 127, 134), Color.FromArgb(227, 178, 183), 5),
            new ThemePreset("藕丝",    Color.FromArgb(203, 179, 168), Color.FromArgb(226, 208, 199), 5),
            new ThemePreset("蛋青",    Color.FromArgb(183, 199, 192), Color.FromArgb(213, 224, 218), 5),
            new ThemePreset("玉色",    Color.FromArgb(169, 195, 160), Color.FromArgb(203, 220, 195), 5),
            new ThemePreset("沉香",    Color.FromArgb(156, 122, 91),  Color.FromArgb(191, 161, 132), 5),
            new ThemePreset("素白",    Color.FromArgb(207, 213, 207), Color.FromArgb(230, 235, 230), 5),
            new ThemePreset("竹月",    Color.FromArgb(143, 163, 168), Color.FromArgb(185, 200, 203), 5),
            new ThemePreset("茶白",    Color.FromArgb(193, 184, 160), Color.FromArgb(220, 213, 196), 5),
            new ThemePreset("黛青",    Color.FromArgb(92, 107, 115),  Color.FromArgb(139, 153, 160), 5),
            new ThemePreset("藕节",    Color.FromArgb(181, 154, 143), Color.FromArgb(210, 189, 180), 5),
            // ---------------- 古风浓韵 ----------------
            new ThemePreset("胭脂",    Color.FromArgb(157, 41, 51),   Color.FromArgb(201, 107, 114), 6),
            new ThemePreset("朱砂",    Color.FromArgb(195, 39, 43),   Color.FromArgb(224, 108, 99),  6),
            new ThemePreset("绛紫",    Color.FromArgb(140, 67, 86),   Color.FromArgb(182, 115, 127), 6),
            new ThemePreset("石青",    Color.FromArgb(22, 133, 169),  Color.FromArgb(79, 179, 208),  6),
            new ThemePreset("鸦青",    Color.FromArgb(66, 76, 80),    Color.FromArgb(110, 123, 128), 6),
            new ThemePreset("藏蓝",    Color.FromArgb(31, 58, 99),    Color.FromArgb(60, 110, 165),  6),
            new ThemePreset("朱红",    Color.FromArgb(178, 42, 36),   Color.FromArgb(219, 106, 94),  6),
            new ThemePreset("丹红",    Color.FromArgb(142, 27, 27),   Color.FromArgb(190, 80, 80),   6),
            new ThemePreset("紫檀",    Color.FromArgb(94, 43, 50),    Color.FromArgb(143, 90, 97),   6),
            new ThemePreset("鸦紫",    Color.FromArgb(62, 42, 71),    Color.FromArgb(110, 85, 120),  6),
            new ThemePreset("蔺红",    Color.FromArgb(124, 31, 53),   Color.FromArgb(172, 87, 112),  6),
            new ThemePreset("黛蓝",    Color.FromArgb(36, 67, 110),   Color.FromArgb(79, 115, 159),  6),
            new ThemePreset("黛绿",    Color.FromArgb(36, 72, 63),    Color.FromArgb(78, 122, 110),  6),
            new ThemePreset("黛紫",    Color.FromArgb(61, 43, 74),    Color.FromArgb(107, 84, 123),  6),
            new ThemePreset("石绿浓",  Color.FromArgb(47, 93, 80),    Color.FromArgb(90, 140, 124),  6),
            new ThemePreset("赭石",    Color.FromArgb(140, 74, 47),   Color.FromArgb(183, 122, 94),  6),
            new ThemePreset("玄青",    Color.FromArgb(28, 28, 40),    Color.FromArgb(62, 62, 84),    6),
            new ThemePreset("绛红",    Color.FromArgb(122, 30, 30),   Color.FromArgb(169, 75, 75),   6),
            new ThemePreset("酱色",    Color.FromArgb(78, 42, 30),    Color.FromArgb(122, 78, 60),   6),
            new ThemePreset("苍绿",    Color.FromArgb(63, 90, 60),    Color.FromArgb(108, 135, 104), 6),
            // ---------------- 撞色霓虹 ----------------
            new ThemePreset("电光绿",  Color.FromArgb(34, 224, 107),  Color.FromArgb(124, 255, 178), 7),
            new ThemePreset("电光蓝",  Color.FromArgb(0, 194, 255),   Color.FromArgb(123, 227, 255), 7),
            new ThemePreset("霓虹紫",  Color.FromArgb(176, 38, 255),  Color.FromArgb(212, 139, 255), 7),
            new ThemePreset("激光粉",  Color.FromArgb(255, 47, 185),  Color.FromArgb(255, 143, 216), 7),
            new ThemePreset("熔岩橙",  Color.FromArgb(255, 90, 31),   Color.FromArgb(255, 160, 122), 7),
            new ThemePreset("荧光黄",  Color.FromArgb(212, 230, 0),   Color.FromArgb(238, 247, 155), 7),
            new ThemePreset("赛博青",  Color.FromArgb(0, 240, 255),   Color.FromArgb(127, 248, 255), 7),
            new ThemePreset("极光绿",  Color.FromArgb(124, 255, 79),  Color.FromArgb(182, 255, 155), 7),
            new ThemePreset("紫外光",  Color.FromArgb(106, 0, 255),   Color.FromArgb(164, 107, 255), 7),
            new ThemePreset("荧光橙",  Color.FromArgb(255, 145, 0),   Color.FromArgb(255, 196, 107), 7),
            new ThemePreset("荧光绿",  Color.FromArgb(180, 255, 0),   Color.FromArgb(220, 255, 138), 7),
            new ThemePreset("荧光粉",  Color.FromArgb(255, 0, 168),   Color.FromArgb(255, 122, 204), 7),
            new ThemePreset("电紫",    Color.FromArgb(196, 0, 255),   Color.FromArgb(224, 123, 255), 7),
            new ThemePreset("青柠光",  Color.FromArgb(212, 255, 0),   Color.FromArgb(233, 255, 143), 7),
            new ThemePreset("薄荷光",  Color.FromArgb(0, 255, 194),   Color.FromArgb(127, 255, 224), 7),
            new ThemePreset("深海光",  Color.FromArgb(0, 168, 255),   Color.FromArgb(111, 203, 255), 7),
            new ThemePreset("火焰红",  Color.FromArgb(255, 59, 0),    Color.FromArgb(255, 139, 102), 7),
            new ThemePreset("电橙黄",  Color.FromArgb(255, 212, 0),   Color.FromArgb(255, 230, 128), 7),
            new ThemePreset("冰紫光",  Color.FromArgb(185, 160, 255), Color.FromArgb(217, 204, 255), 7),
            new ThemePreset("电光青",  Color.FromArgb(0, 224, 208),   Color.FromArgb(127, 240, 232), 7),
            // ---------------- 莫兰迪 ----------------
            new ThemePreset("雾霾蓝",  Color.FromArgb(110, 140, 160), Color.FromArgb(168, 188, 201), 8),
            new ThemePreset("豆沙粉",  Color.FromArgb(185, 138, 143), Color.FromArgb(217, 181, 184), 8),
            new ThemePreset("灰豆绿",  Color.FromArgb(138, 154, 139), Color.FromArgb(183, 196, 180), 8),
            new ThemePreset("陶土",    Color.FromArgb(169, 113, 92),  Color.FromArgb(199, 154, 135), 8),
            new ThemePreset("米杏",    Color.FromArgb(201, 180, 143), Color.FromArgb(228, 211, 181), 8),
            new ThemePreset("暮紫",    Color.FromArgb(125, 107, 143), Color.FromArgb(168, 155, 184), 8),
            new ThemePreset("灰蓝",    Color.FromArgb(140, 155, 174), Color.FromArgb(182, 193, 207), 8),
            new ThemePreset("灰粉",    Color.FromArgb(201, 169, 166), Color.FromArgb(220, 198, 195), 8),
            new ThemePreset("灰绿",    Color.FromArgb(150, 166, 140), Color.FromArgb(188, 200, 180), 8),
            new ThemePreset("灰紫",    Color.FromArgb(157, 147, 168), Color.FromArgb(191, 183, 199), 8),
            new ThemePreset("灰黄",    Color.FromArgb(196, 182, 138), Color.FromArgb(220, 210, 178), 8),
            new ThemePreset("灰橙",    Color.FromArgb(192, 149, 128), Color.FromArgb(216, 188, 172), 8),
            new ThemePreset("灰青",    Color.FromArgb(141, 163, 166), Color.FromArgb(182, 199, 201), 8),
            new ThemePreset("灰杏",    Color.FromArgb(205, 185, 159), Color.FromArgb(226, 212, 193), 8),
            new ThemePreset("灰砖",    Color.FromArgb(168, 128, 116), Color.FromArgb(198, 167, 156), 8),
            new ThemePreset("灰蓝绿",  Color.FromArgb(127, 153, 149), Color.FromArgb(170, 193, 189), 8),
            new ThemePreset("灰玫",    Color.FromArgb(183, 143, 153), Color.FromArgb(208, 179, 186), 8),
            new ThemePreset("灰橄榄",  Color.FromArgb(154, 152, 120), Color.FromArgb(188, 186, 160), 8),
            new ThemePreset("灰米",    Color.FromArgb(200, 191, 168), Color.FromArgb(223, 216, 200), 8),
            new ThemePreset("灰蓝紫",  Color.FromArgb(130, 136, 160), Color.FromArgb(174, 179, 198), 8),
            // ---------------- 金属质感 ----------------
            new ThemePreset("香槟金",  Color.FromArgb(200, 169, 106), Color.FromArgb(226, 200, 150), 9),
            new ThemePreset("玫瑰金",  Color.FromArgb(183, 110, 121), Color.FromArgb(217, 163, 172), 9),
            new ThemePreset("黄铜",    Color.FromArgb(181, 137, 0),   Color.FromArgb(221, 180, 74),  9),
            new ThemePreset("青铜",    Color.FromArgb(140, 120, 83),  Color.FromArgb(179, 161, 131), 9),
            new ThemePreset("紫铜",    Color.FromArgb(156, 91, 60),   Color.FromArgb(192, 138, 112), 9),
            new ThemePreset("枪铁",    Color.FromArgb(62, 74, 82),    Color.FromArgb(108, 122, 132), 9),
            new ThemePreset("铂金",    Color.FromArgb(167, 176, 184), Color.FromArgb(203, 211, 217), 9),
            new ThemePreset("银灰",    Color.FromArgb(192, 198, 204), Color.FromArgb(221, 226, 230), 9),
            new ThemePreset("赤金",    Color.FromArgb(184, 134, 11),  Color.FromArgb(217, 172, 72),  9),
            new ThemePreset("铜绿",    Color.FromArgb(78, 138, 128),  Color.FromArgb(127, 181, 172), 9),
            new ThemePreset("钛黑",    Color.FromArgb(47, 52, 55),    Color.FromArgb(86, 94, 99),    9),
            new ThemePreset("铝白",    Color.FromArgb(200, 205, 210), Color.FromArgb(233, 236, 239), 9),
            new ThemePreset("乌金",    Color.FromArgb(58, 46, 42),    Color.FromArgb(107, 87, 80),   9),
            new ThemePreset("白铜",    Color.FromArgb(168, 174, 180), Color.FromArgb(201, 206, 211), 9),
            new ThemePreset("鎏金",    Color.FromArgb(166, 117, 30),  Color.FromArgb(201, 160, 82),  9),
            new ThemePreset("玄铁",    Color.FromArgb(36, 40, 43),    Color.FromArgb(74, 80, 84),    9),
            new ThemePreset("朱金",    Color.FromArgb(168, 85, 43),   Color.FromArgb(200, 130, 92),  9),
            new ThemePreset("钴蓝金",  Color.FromArgb(46, 90, 172),   Color.FromArgb(92, 135, 210),  9),
            new ThemePreset("孔雀铜",  Color.FromArgb(47, 107, 95),   Color.FromArgb(94, 154, 142),  9),
            new ThemePreset("蜜蜡",    Color.FromArgb(194, 138, 46),  Color.FromArgb(224, 178, 102), 9),
            // ---------------- 宝石色 ----------------
            new ThemePreset("祖母绿",  Color.FromArgb(14, 122, 95),   Color.FromArgb(64, 168, 141),  10),
            new ThemePreset("红宝",    Color.FromArgb(155, 27, 48),   Color.FromArgb(198, 82, 100),  10),
            new ThemePreset("蓝宝",    Color.FromArgb(31, 78, 156),   Color.FromArgb(84, 129, 201),  10),
            new ThemePreset("坦桑石",  Color.FromArgb(91, 75, 158),   Color.FromArgb(139, 126, 198), 10),
            new ThemePreset("紫水晶",  Color.FromArgb(122, 78, 156),  Color.FromArgb(166, 126, 196), 10),
            new ThemePreset("海蓝宝",  Color.FromArgb(111, 187, 209), Color.FromArgb(163, 217, 232), 10),
            new ThemePreset("橄榄石",  Color.FromArgb(147, 176, 60),  Color.FromArgb(184, 207, 108), 10),
            new ThemePreset("碧玺",    Color.FromArgb(194, 56, 90),   Color.FromArgb(222, 106, 135), 10),
            new ThemePreset("黄玉",    Color.FromArgb(223, 165, 34),  Color.FromArgb(240, 198, 100), 10),
            new ThemePreset("绿松石",  Color.FromArgb(47, 168, 160),  Color.FromArgb(105, 199, 192), 10),
            new ThemePreset("青金石",  Color.FromArgb(43, 63, 140),   Color.FromArgb(96, 115, 186),  10),
            new ThemePreset("石榴石",  Color.FromArgb(122, 33, 48),   Color.FromArgb(169, 78, 92),   10),
            new ThemePreset("摩根石",  Color.FromArgb(225, 160, 166), Color.FromArgb(242, 197, 201), 10),
            new ThemePreset("月光石",  Color.FromArgb(191, 202, 212), Color.FromArgb(226, 232, 238), 10),
            new ThemePreset("火欧泊",  Color.FromArgb(222, 106, 56),  Color.FromArgb(240, 155, 116), 10),
            new ThemePreset("黑曜石",  Color.FromArgb(33, 37, 40),    Color.FromArgb(78, 84, 89),    10),
            new ThemePreset("玛瑙",    Color.FromArgb(163, 74, 42),   Color.FromArgb(200, 122, 92),  10),
            new ThemePreset("玉髓",    Color.FromArgb(127, 175, 147), Color.FromArgb(172, 208, 186), 10),
            new ThemePreset("翡翠绿",  Color.FromArgb(46, 139, 87),   Color.FromArgb(98, 178, 132),  10),
            new ThemePreset("帕托石",  Color.FromArgb(111, 174, 189), Color.FromArgb(160, 206, 217), 10),
            // ---------------- 扩充到 450 套：以下 11 类各追加 10 套 ----------------
            new ThemePreset("靛青",    Color.FromArgb(62, 95, 138),   Color.FromArgb(110, 143, 186), 0),
            new ThemePreset("琉璃蓝",  Color.FromArgb(56, 132, 214),  Color.FromArgb(120, 178, 236), 0),
            new ThemePreset("鲸蓝",    Color.FromArgb(18, 52, 96),    Color.FromArgb(64, 106, 156),  0),
            new ThemePreset("雨蓝",    Color.FromArgb(108, 150, 192), Color.FromArgb(158, 192, 224), 0),
            new ThemePreset("钢蓝",    Color.FromArgb(76, 110, 140),  Color.FromArgb(124, 158, 186), 0),
            new ThemePreset("碧蓝",    Color.FromArgb(0, 160, 208),   Color.FromArgb(92, 204, 232),  0),
            new ThemePreset("影青",    Color.FromArgb(150, 186, 196), Color.FromArgb(196, 220, 226), 0),
            new ThemePreset("苍穹",    Color.FromArgb(46, 86, 168),   Color.FromArgb(102, 144, 214), 0),
            new ThemePreset("镜湖",    Color.FromArgb(72, 150, 180),  Color.FromArgb(128, 192, 214), 0),
            new ThemePreset("汐蓝",    Color.FromArgb(96, 164, 210),  Color.FromArgb(152, 200, 232), 0),
            new ThemePreset("芦芽",    Color.FromArgb(154, 190, 120), Color.FromArgb(196, 222, 166), 1),
            new ThemePreset("青苹果",  Color.FromArgb(110, 180, 74),  Color.FromArgb(160, 212, 126), 1),
            new ThemePreset("翡翠湖",  Color.FromArgb(32, 150, 132),  Color.FromArgb(92, 196, 180),  1),
            new ThemePreset("杉林",    Color.FromArgb(28, 84, 64),    Color.FromArgb(78, 138, 112),  1),
            new ThemePreset("兰绿",    Color.FromArgb(74, 150, 110),  Color.FromArgb(128, 190, 158), 1),
            new ThemePreset("嫩竹",    Color.FromArgb(160, 196, 110), Color.FromArgb(200, 224, 160), 1),
            new ThemePreset("芦苇",    Color.FromArgb(166, 168, 120), Color.FromArgb(204, 206, 166), 1),
            new ThemePreset("雨林",    Color.FromArgb(18, 96, 82),    Color.FromArgb(64, 152, 136),  1),
            new ThemePreset("青瓷绿",  Color.FromArgb(108, 168, 150), Color.FromArgb(158, 204, 190), 1),
            new ThemePreset("碧螺",    Color.FromArgb(94, 158, 96),   Color.FromArgb(148, 200, 150), 1),
            new ThemePreset("蜜橘",    Color.FromArgb(243, 146, 54),  Color.FromArgb(250, 190, 124), 2),
            new ThemePreset("秋分",    Color.FromArgb(204, 126, 62),  Color.FromArgb(234, 172, 116), 2),
            new ThemePreset("芒果",    Color.FromArgb(245, 180, 42),  Color.FromArgb(250, 214, 120), 2),
            new ThemePreset("赤霞",    Color.FromArgb(226, 122, 84),  Color.FromArgb(246, 168, 140), 2),
            new ThemePreset("麦黄",    Color.FromArgb(216, 182, 96),  Color.FromArgb(238, 214, 152), 2),
            new ThemePreset("金桂",    Color.FromArgb(212, 158, 52),  Color.FromArgb(240, 196, 110), 2),
            new ThemePreset("杏子",    Color.FromArgb(247, 186, 132), Color.FromArgb(252, 216, 186), 2),
            new ThemePreset("流沙",    Color.FromArgb(206, 178, 140), Color.FromArgb(232, 212, 186), 2),
            new ThemePreset("晚霞",    Color.FromArgb(242, 128, 90),  Color.FromArgb(250, 176, 148), 2),
            new ThemePreset("橘络",    Color.FromArgb(232, 158, 96),  Color.FromArgb(248, 196, 150), 2),
            new ThemePreset("粉蔷薇",  Color.FromArgb(238, 132, 166), Color.FromArgb(250, 190, 210), 3),
            new ThemePreset("桃夭",    Color.FromArgb(244, 168, 178), Color.FromArgb(252, 208, 214), 3),
            new ThemePreset("暮云紫",  Color.FromArgb(140, 112, 180), Color.FromArgb(184, 164, 214), 3),
            new ThemePreset("烟紫",    Color.FromArgb(168, 142, 186), Color.FromArgb(206, 188, 218), 3),
            new ThemePreset("梅子紫",  Color.FromArgb(150, 52, 96),   Color.FromArgb(196, 110, 146), 3),
            new ThemePreset("樱贝",    Color.FromArgb(232, 186, 180), Color.FromArgb(246, 220, 214), 3),
            new ThemePreset("紫罗",    Color.FromArgb(120, 96, 200),  Color.FromArgb(168, 150, 228), 3),
            new ThemePreset("糖果粉",  Color.FromArgb(250, 158, 196), Color.FromArgb(252, 206, 226), 3),
            new ThemePreset("葡萄汽水",Color.FromArgb(166, 112, 196), Color.FromArgb(204, 164, 226), 3),
            new ThemePreset("雪青",    Color.FromArgb(186, 168, 214), Color.FromArgb(216, 204, 234), 3),
            new ThemePreset("深巷",    Color.FromArgb(42, 46, 58),    Color.FromArgb(84, 90, 106),   4),
            new ThemePreset("午夜蓝",  Color.FromArgb(18, 26, 54),    Color.FromArgb(56, 70, 112),   4),
            new ThemePreset("玄青灰",  Color.FromArgb(30, 44, 48),    Color.FromArgb(70, 90, 96),    4),
            new ThemePreset("墨玉",    Color.FromArgb(32, 38, 36),    Color.FromArgb(74, 84, 80),    4),
            new ThemePreset("炭烟黑",  Color.FromArgb(38, 38, 42),    Color.FromArgb(80, 80, 88),    4),
            new ThemePreset("暗夜绿",  Color.FromArgb(22, 42, 36),    Color.FromArgb(60, 84, 76),    4),
            new ThemePreset("铅灰",    Color.FromArgb(78, 82, 90),    Color.FromArgb(122, 126, 134), 4),
            new ThemePreset("玄武",    Color.FromArgb(44, 40, 52),    Color.FromArgb(88, 84, 100),   4),
            new ThemePreset("暮蓝",    Color.FromArgb(36, 54, 86),    Color.FromArgb(80, 102, 140),  4),
            new ThemePreset("曜石",    Color.FromArgb(26, 28, 36),    Color.FromArgb(66, 70, 84),    4),
            new ThemePreset("月白瓷",  Color.FromArgb(226, 236, 240), Color.FromArgb(198, 216, 228), 5),
            new ThemePreset("玉脂",    Color.FromArgb(216, 226, 208), Color.FromArgb(188, 204, 180), 5),
            new ThemePreset("松花色",  Color.FromArgb(216, 208, 140), Color.FromArgb(190, 182, 116), 5),
            new ThemePreset("藕荷色",  Color.FromArgb(210, 186, 202), Color.FromArgb(184, 158, 178), 5),
            new ThemePreset("秋香色",  Color.FromArgb(190, 172, 98),  Color.FromArgb(164, 146, 78),  5),
            new ThemePreset("素缟",    Color.FromArgb(234, 230, 222), Color.FromArgb(206, 200, 190), 5),
            new ThemePreset("青莲",    Color.FromArgb(150, 140, 196), Color.FromArgb(120, 110, 170), 5),
            new ThemePreset("湘妃",    Color.FromArgb(228, 192, 186), Color.FromArgb(204, 166, 162), 5),
            new ThemePreset("天水碧",  Color.FromArgb(176, 206, 196), Color.FromArgb(148, 184, 174), 5),
            new ThemePreset("冷金",    Color.FromArgb(212, 192, 144), Color.FromArgb(186, 164, 120), 5),
            new ThemePreset("朱砂墨",  Color.FromArgb(168, 52, 48),   Color.FromArgb(198, 84, 78),   6),
            new ThemePreset("胭脂红",  Color.FromArgb(186, 74, 92),   Color.FromArgb(212, 110, 124), 6),
            new ThemePreset("远黛",    Color.FromArgb(44, 62, 96),    Color.FromArgb(82, 104, 142),  6),
            new ThemePreset("沉绿",    Color.FromArgb(26, 74, 62),    Color.FromArgb(64, 110, 96),   6),
            new ThemePreset("紫檀木",  Color.FromArgb(86, 48, 58),    Color.FromArgb(126, 80, 90),   6),
            new ThemePreset("玄色",    Color.FromArgb(34, 34, 40),    Color.FromArgb(72, 72, 80),    6),
            new ThemePreset("绛纱",    Color.FromArgb(140, 32, 46),   Color.FromArgb(178, 66, 78),   6),
            new ThemePreset("石青岩",  Color.FromArgb(48, 98, 128),   Color.FromArgb(88, 138, 166),  6),
            new ThemePreset("沉香褐",  Color.FromArgb(120, 92, 74),   Color.FromArgb(156, 128, 108), 6),
            new ThemePreset("青铜绿",  Color.FromArgb(108, 110, 74),  Color.FromArgb(146, 148, 110), 6),
            new ThemePreset("电光紫",  Color.FromArgb(150, 60, 255),  Color.FromArgb(196, 130, 255), 7),
            new ThemePreset("荧光玫",  Color.FromArgb(255, 60, 160),  Color.FromArgb(255, 130, 196), 7),
            new ThemePreset("酸柠檬",  Color.FromArgb(200, 255, 60),  Color.FromArgb(224, 255, 140), 7),
            new ThemePreset("电流青",  Color.FromArgb(0, 230, 220),   Color.FromArgb(80, 250, 240),  7),
            new ThemePreset("霓虹橙",  Color.FromArgb(255, 110, 40),  Color.FromArgb(255, 164, 110), 7),
            new ThemePreset("赛博绿",  Color.FromArgb(60, 255, 140),  Color.FromArgb(140, 255, 190), 7),
            new ThemePreset("电光湖蓝",Color.FromArgb(40, 120, 255),  Color.FromArgb(110, 170, 255), 7),
            new ThemePreset("荧光黄绿",Color.FromArgb(160, 240, 40),  Color.FromArgb(196, 250, 120), 7),
            new ThemePreset("洋红电波",Color.FromArgb(255, 40, 120),  Color.FromArgb(255, 110, 170), 7),
            new ThemePreset("极光青紫",Color.FromArgb(90, 180, 240),  Color.FromArgb(150, 210, 250), 7),
            new ThemePreset("雾蓝灰",  Color.FromArgb(146, 164, 178), Color.FromArgb(180, 194, 204), 8),
            new ThemePreset("石苔灰",  Color.FromArgb(150, 166, 152), Color.FromArgb(184, 196, 182), 8),
            new ThemePreset("灰豆沙",  Color.FromArgb(170, 146, 142), Color.FromArgb(198, 180, 176), 8),
            new ThemePreset("灰藤",    Color.FromArgb(160, 150, 172), Color.FromArgb(190, 182, 200), 8),
            new ThemePreset("灰陶",    Color.FromArgb(188, 172, 150), Color.FromArgb(212, 200, 182), 8),
            new ThemePreset("灰湖",    Color.FromArgb(140, 158, 158), Color.FromArgb(176, 190, 190), 8),
            new ThemePreset("藕灰",    Color.FromArgb(176, 150, 156), Color.FromArgb(202, 182, 186), 8),
            new ThemePreset("灰驼",    Color.FromArgb(170, 158, 142), Color.FromArgb(198, 188, 174), 8),
            new ThemePreset("灰松",    Color.FromArgb(132, 146, 136), Color.FromArgb(168, 180, 170), 8),
            new ThemePreset("灰雾白",  Color.FromArgb(198, 200, 202), Color.FromArgb(222, 224, 226), 8),
            new ThemePreset("香槟铜",  Color.FromArgb(198, 170, 120), Color.FromArgb(224, 202, 158), 9),
            new ThemePreset("玫瑰赤金",Color.FromArgb(198, 148, 140), Color.FromArgb(224, 182, 176), 9),
            new ThemePreset("青铜锈",  Color.FromArgb(108, 124, 102), Color.FromArgb(150, 164, 142), 9),
            new ThemePreset("拉丝银",  Color.FromArgb(170, 176, 184), Color.FromArgb(202, 206, 212), 9),
            new ThemePreset("玫瑰铜",  Color.FromArgb(176, 112, 88),  Color.FromArgb(208, 150, 128), 9),
            new ThemePreset("钛金",    Color.FromArgb(150, 142, 126), Color.FromArgb(184, 176, 160), 9),
            new ThemePreset("黑钢",    Color.FromArgb(56, 60, 66),    Color.FromArgb(96, 100, 106),  9),
            new ThemePreset("古铜",    Color.FromArgb(134, 96, 64),   Color.FromArgb(172, 134, 102), 9),
            new ThemePreset("白金",    Color.FromArgb(206, 206, 200), Color.FromArgb(230, 230, 226), 9),
            new ThemePreset("墨银",    Color.FromArgb(90, 94, 102),   Color.FromArgb(130, 134, 142), 9),
            new ThemePreset("尖晶石",  Color.FromArgb(168, 36, 72),   Color.FromArgb(202, 84, 112),  10),
            new ThemePreset("沙弗莱",  Color.FromArgb(60, 150, 90),   Color.FromArgb(110, 190, 138), 10),
            new ThemePreset("帕拉伊巴",Color.FromArgb(40, 190, 190),  Color.FromArgb(96, 220, 220),  10),
            new ThemePreset("芬达石",  Color.FromArgb(226, 124, 48),  Color.FromArgb(244, 166, 102), 10),
            new ThemePreset("蓝锥石",  Color.FromArgb(60, 110, 190),  Color.FromArgb(110, 156, 220), 10),
            new ThemePreset("紫锂辉",  Color.FromArgb(176, 144, 196), Color.FromArgb(206, 182, 220), 10),
            new ThemePreset("金绿宝",  Color.FromArgb(166, 168, 72),  Color.FromArgb(202, 204, 116), 10),
            new ThemePreset("铁铝榴",  Color.FromArgb(126, 48, 58),   Color.FromArgb(168, 86, 96),   10),
            new ThemePreset("天河石",  Color.FromArgb(72, 166, 158),  Color.FromArgb(120, 200, 192), 10),
            new ThemePreset("火玛瑙",  Color.FromArgb(196, 82, 52),   Color.FromArgb(226, 130, 104), 10),
            // ---------------- 透明玻璃（主色半透，底色从玻璃里透出来） ----------------
            new ThemePreset("玻璃白",  Color.FromArgb(196, 212, 230), Color.FromArgb(178, 198, 220), 11, true),
            new ThemePreset("磨砂青",  Color.FromArgb(170, 204, 196), Color.FromArgb(154, 192, 184), 11, true),
            new ThemePreset("磨砂蓝",  Color.FromArgb(164, 196, 230), Color.FromArgb(150, 184, 220), 11, true),
            new ThemePreset("磨砂粉",  Color.FromArgb(232, 188, 206), Color.FromArgb(222, 172, 194), 11, true),
            new ThemePreset("磨砂紫",  Color.FromArgb(200, 186, 230), Color.FromArgb(188, 172, 222), 11, true),
            new ThemePreset("磨砂绿",  Color.FromArgb(190, 214, 172), Color.FromArgb(176, 202, 158), 11, true),
            new ThemePreset("烟灰玻璃",Color.FromArgb(186, 194, 206), Color.FromArgb(172, 180, 194), 11, true),
            new ThemePreset("香槟玻璃",Color.FromArgb(230, 214, 186), Color.FromArgb(220, 202, 172), 11, true),
            new ThemePreset("冰晶",    Color.FromArgb(182, 208, 232), Color.FromArgb(166, 194, 222), 11, true),
            new ThemePreset("月光玻璃",Color.FromArgb(198, 206, 226), Color.FromArgb(184, 192, 214), 11, true),
            new ThemePreset("磨砂棕",  Color.FromArgb(198, 178, 158), Color.FromArgb(184, 164, 144), 11, true),
            new ThemePreset("磨砂灰",  Color.FromArgb(188, 190, 194), Color.FromArgb(174, 176, 180), 11, true),
            new ThemePreset("磨砂绿松",Color.FromArgb(176, 206, 202), Color.FromArgb(162, 192, 188), 11, true),
            new ThemePreset("磨砂金",  Color.FromArgb(216, 200, 166), Color.FromArgb(202, 186, 152), 11, true),
            new ThemePreset("磨砂红",  Color.FromArgb(218, 182, 180), Color.FromArgb(204, 168, 166), 11, true),
            new ThemePreset("磨砂蓝紫",Color.FromArgb(188, 184, 216), Color.FromArgb(174, 170, 202), 11, true),
            new ThemePreset("冰蓝玻璃",Color.FromArgb(186, 214, 232), Color.FromArgb(172, 200, 218), 11, true),
            new ThemePreset("磨砂墨",  Color.FromArgb(150, 152, 158), Color.FromArgb(136, 138, 144), 11, true),
            new ThemePreset("水光玻璃",Color.FromArgb(192, 212, 214), Color.FromArgb(178, 198, 200), 11, true),
            // ---------------- 扩编到 1050 套：前 11 类各 66 套 / 透明玻璃 20 套 / 后 4 类各 76 套 ----------------
            new ThemePreset("澄溪",    Color.FromArgb(77, 163, 207),  Color.FromArgb(136, 155, 219), 0),
            new ThemePreset("雨湖",    Color.FromArgb(68, 169, 217),  Color.FromArgb(130, 166, 226), 0),
            new ThemePreset("淼湾",    Color.FromArgb(82, 181, 204),  Color.FromArgb(141, 180, 217), 0),
            new ThemePreset("淼蓝",    Color.FromArgb(24, 70, 150),   Color.FromArgb(39, 52, 207),   0),
            new ThemePreset("雾海",    Color.FromArgb(54, 108, 155),  Color.FromArgb(90, 112, 191),  0),
            new ThemePreset("沁海",    Color.FromArgb(47, 144, 176),  Color.FromArgb(90, 153, 205),  0),
            new ThemePreset("雨汐",    Color.FromArgb(43, 134, 172),  Color.FromArgb(81, 129, 206),  0),
            new ThemePreset("霜海",    Color.FromArgb(72, 174, 207),  Color.FromArgb(132, 167, 219), 0),
            new ThemePreset("雾湖",    Color.FromArgb(76, 124, 192),  Color.FromArgb(132, 140, 207), 0),
            new ThemePreset("冽湖",    Color.FromArgb(51, 148, 193),  Color.FromArgb(105, 134, 210), 0),
            new ThemePreset("幽潭",    Color.FromArgb(38, 140, 154),  Color.FromArgb(62, 132, 201),  0),
            new ThemePreset("淼青",    Color.FromArgb(51, 167, 193),  Color.FromArgb(104, 169, 211), 0),
            new ThemePreset("冻蓝",    Color.FromArgb(39, 104, 214),  Color.FromArgb(102, 116, 223), 0),
            new ThemePreset("幽海",    Color.FromArgb(35, 103, 157),  Color.FromArgb(58, 101, 205),  0),
            new ThemePreset("霜湾",    Color.FromArgb(29, 118, 196),  Color.FromArgb(72, 117, 223),  0),
            new ThemePreset("潮潭",    Color.FromArgb(37, 118, 136),  Color.FromArgb(57, 110, 188),  0),
            new ThemePreset("冻湾",    Color.FromArgb(56, 156, 188),  Color.FromArgb(109, 150, 207), 0),
            new ThemePreset("苍蓝",    Color.FromArgb(56, 128, 207),  Color.FromArgb(117, 129, 217), 0),
            new ThemePreset("冽潭",    Color.FromArgb(47, 126, 170),  Color.FromArgb(86, 111, 203),  0),
            new ThemePreset("冻溪",    Color.FromArgb(38, 154, 188),  Color.FromArgb(82, 154, 215),  0),
            new ThemePreset("澄蓝",    Color.FromArgb(75, 117, 200),  Color.FromArgb(135, 133, 214), 0),
            new ThemePreset("雨溪",    Color.FromArgb(46, 149, 211),  Color.FromArgb(109, 150, 220), 0),
            new ThemePreset("淼溪",    Color.FromArgb(47, 131, 190),  Color.FromArgb(97, 123, 211),  0),
            new ThemePreset("霜溪",    Color.FromArgb(52, 186, 195),  Color.FromArgb(108, 166, 211), 0),
            new ThemePreset("苍汐",    Color.FromArgb(54, 123, 157),  Color.FromArgb(91, 132, 192),  0),
            new ThemePreset("幽汐",    Color.FromArgb(21, 110, 170),  Color.FromArgb(41, 105, 223),  0),
            new ThemePreset("潮海",    Color.FromArgb(26, 197, 210),  Color.FromArgb(79, 169, 228),  0),
            new ThemePreset("幽湾",    Color.FromArgb(43, 133, 149),  Color.FromArgb(68, 141, 195),  0),
            new ThemePreset("霜潭",    Color.FromArgb(48, 129, 157),  Color.FromArgb(81, 143, 195),  0),
            new ThemePreset("静湖",    Color.FromArgb(43, 114, 143),  Color.FromArgb(66, 106, 191),  0),
            new ThemePreset("冽青",    Color.FromArgb(62, 174, 200),  Color.FromArgb(121, 165, 212), 0),
            new ThemePreset("澜汐",    Color.FromArgb(70, 132, 184),  Color.FromArgb(125, 145, 200), 0),
            new ThemePreset("冽汐",    Color.FromArgb(41, 137, 194),  Color.FromArgb(91, 137, 215),  0),
            new ThemePreset("雾溪",    Color.FromArgb(55, 105, 156),  Color.FromArgb(91, 99, 191),   0),
            new ThemePreset("冻汐",    Color.FromArgb(48, 184, 212),  Color.FromArgb(110, 160, 221), 0),
            new ThemePreset("澄湖",    Color.FromArgb(46, 122, 131),  Color.FromArgb(69, 131, 179),  0),
            new ThemePreset("春芽",    Color.FromArgb(56, 127, 56),   Color.FromArgb(82, 171, 116),  1),
            new ThemePreset("藤叶",    Color.FromArgb(116, 40, 134),  Color.FromArgb(184, 62, 178),  1),
            new ThemePreset("藤草",    Color.FromArgb(153, 58, 178),  Color.FromArgb(201, 106, 191), 1),
            new ThemePreset("浅林",    Color.FromArgb(56, 134, 45),   Color.FromArgb(68, 182, 103),  1),
            new ThemePreset("野叶",    Color.FromArgb(85, 174, 75),   Color.FromArgb(127, 194, 143), 1),
            new ThemePreset("润青",    Color.FromArgb(70, 174, 203),  Color.FromArgb(129, 172, 216), 1),
            new ThemePreset("松茵",    Color.FromArgb(68, 181, 84),   Color.FromArgb(120, 199, 165), 1),
            new ThemePreset("野芽",    Color.FromArgb(67, 172, 67),   Color.FromArgb(115, 195, 140), 1),
            new ThemePreset("翠绿",    Color.FromArgb(89, 182, 89),   Color.FromArgb(142, 201, 165), 1),
            new ThemePreset("苔茵",    Color.FromArgb(55, 119, 60),   Color.FromArgb(83, 162, 109),  1),
            new ThemePreset("春青",    Color.FromArgb(50, 117, 130),  Color.FromArgb(75, 120, 176),  1),
            new ThemePreset("翠林",    Color.FromArgb(43, 187, 110),  Color.FromArgb(90, 212, 193),  1),
            new ThemePreset("桑绿",    Color.FromArgb(42, 166, 45),   Color.FromArgb(76, 204, 132),  1),
            new ThemePreset("春茵",    Color.FromArgb(73, 178, 62),   Color.FromArgb(111, 200, 140), 1),
            new ThemePreset("翠竹",    Color.FromArgb(42, 208, 111),  Color.FromArgb(101, 219, 196), 1),
            new ThemePreset("浅草",    Color.FromArgb(66, 161, 74),   Color.FromArgb(110, 189, 146), 1),
            new ThemePreset("蒲林",    Color.FromArgb(54, 124, 60),   Color.FromArgb(80, 169, 107),  1),
            new ThemePreset("春叶",    Color.FromArgb(49, 132, 46),   Color.FromArgb(70, 180, 99),   1),
            new ThemePreset("春竹",    Color.FromArgb(60, 133, 39),   Color.FromArgb(61, 183, 72),   1),
            new ThemePreset("新草",    Color.FromArgb(89, 176, 83),   Color.FromArgb(136, 195, 146), 1),
            new ThemePreset("润绿",    Color.FromArgb(33, 181, 43),   Color.FromArgb(69, 216, 138),  1),
            new ThemePreset("春草",    Color.FromArgb(33, 137, 44),   Color.FromArgb(51, 190, 123),  1),
            new ThemePreset("翠芽",    Color.FromArgb(76, 149, 110),  Color.FromArgb(118, 179, 171), 1),
            new ThemePreset("桑青",    Color.FromArgb(54, 139, 149),  Color.FromArgb(87, 152, 187),  1),
            new ThemePreset("翠茵",    Color.FromArgb(39, 121, 80),   Color.FromArgb(61, 170, 144),  1),
            new ThemePreset("野青",    Color.FromArgb(45, 127, 145),  Color.FromArgb(70, 144, 191),  1),
            new ThemePreset("竹绿",    Color.FromArgb(89, 173, 92),   Color.FromArgb(141, 193, 162), 1),
            new ThemePreset("翠青",    Color.FromArgb(66, 141, 153),  Color.FromArgb(105, 157, 184), 1),
            new ThemePreset("松林",    Color.FromArgb(55, 126, 35),   Color.FromArgb(56, 177, 76),   1),
            new ThemePreset("荇草",    Color.FromArgb(53, 205, 63),   Color.FromArgb(113, 216, 141), 1),
            new ThemePreset("苔青",    Color.FromArgb(72, 147, 155),  Color.FromArgb(115, 156, 184), 1),
            new ThemePreset("荇青",    Color.FromArgb(52, 117, 135),  Color.FromArgb(78, 122, 180),  1),
            new ThemePreset("荇林",    Color.FromArgb(67, 211, 39),   Color.FromArgb(100, 222, 130), 1),
            new ThemePreset("林茵",    Color.FromArgb(74, 170, 50),   Color.FromArgb(90, 201, 94),   1),
            new ThemePreset("蒲芽",    Color.FromArgb(48, 147, 52),   Color.FromArgb(77, 190, 126),  1),
            new ThemePreset("润茵",    Color.FromArgb(60, 165, 73),   Color.FromArgb(103, 194, 138), 1),
            new ThemePreset("沙阳",    Color.FromArgb(223, 154, 66),  Color.FromArgb(230, 218, 130), 2),
            new ThemePreset("麦金",    Color.FromArgb(216, 161, 33),  Color.FromArgb(209, 226, 93),  2),
            new ThemePreset("橘蜜",    Color.FromArgb(176, 137, 50),  Color.FromArgb(204, 199, 93),  2),
            new ThemePreset("霞沙",    Color.FromArgb(201, 136, 22),  Color.FromArgb(230, 210, 64),  2),
            new ThemePreset("沙黄",    Color.FromArgb(209, 185, 55),  Color.FromArgb(207, 219, 116), 2),
            new ThemePreset("焦橙",    Color.FromArgb(178, 90, 26),   Color.FromArgb(220, 175, 56),  2),
            new ThemePreset("柿蜜",    Color.FromArgb(198, 126, 19),  Color.FromArgb(231, 207, 56),  2),
            new ThemePreset("柿黄",    Color.FromArgb(170, 143, 48),  Color.FromArgb(186, 202, 87),  2),
            new ThemePreset("焦金",    Color.FromArgb(220, 189, 86),  Color.FromArgb(225, 229, 148), 2),
            new ThemePreset("甜金",    Color.FromArgb(214, 163, 25),  Color.FromArgb(220, 230, 80),  2),
            new ThemePreset("铜蜜",    Color.FromArgb(209, 148, 22),  Color.FromArgb(231, 212, 71),  2),
            new ThemePreset("甜阳",    Color.FromArgb(186, 126, 42),  Color.FromArgb(212, 211, 86),  2),
            new ThemePreset("阳沙",    Color.FromArgb(168, 109, 42),  Color.FromArgb(205, 190, 76),  2),
            new ThemePreset("栗杏",    Color.FromArgb(215, 157, 76),  Color.FromArgb(225, 224, 137), 2),
            new ThemePreset("栗晖",    Color.FromArgb(205, 145, 40),  Color.FromArgb(219, 211, 97),  2),
            new ThemePreset("甜橙",    Color.FromArgb(206, 120, 56),  Color.FromArgb(216, 194, 117), 2),
            new ThemePreset("菊蜜",    Color.FromArgb(219, 171, 39),  Color.FromArgb(217, 226, 104), 2),
            new ThemePreset("蜜晖",    Color.FromArgb(233, 179, 40),  Color.FromArgb(217, 237, 108), 2),
            new ThemePreset("铜阳",    Color.FromArgb(204, 146, 78),  Color.FromArgb(217, 207, 137), 2),
            new ThemePreset("甜沙",    Color.FromArgb(194, 113, 16),  Color.FromArgb(233, 221, 48),  2),
            new ThemePreset("焦晖",    Color.FromArgb(216, 177, 85),  Color.FromArgb(227, 223, 146), 2),
            new ThemePreset("柿杏",    Color.FromArgb(223, 164, 71),  Color.FromArgb(231, 223, 134), 2),
            new ThemePreset("霞阳",    Color.FromArgb(209, 78, 96),   Color.FromArgb(221, 145, 137), 2),
            new ThemePreset("橘橙",    Color.FromArgb(196, 91, 17),   Color.FromArgb(232, 178, 52),  2),
            new ThemePreset("暖阳",    Color.FromArgb(192, 116, 27),  Color.FromArgb(223, 214, 67),  2),
            new ThemePreset("焦杏",    Color.FromArgb(181, 115, 27),  Color.FromArgb(221, 201, 59),  2),
            new ThemePreset("秋橙",    Color.FromArgb(205, 130, 74),  Color.FromArgb(218, 202, 133), 2),
            new ThemePreset("暖蜜",    Color.FromArgb(209, 155, 47),  Color.FromArgb(218, 217, 109), 2),
            new ThemePreset("金蜜",    Color.FromArgb(224, 163, 56),  Color.FromArgb(230, 218, 121), 2),
            new ThemePreset("栗黄",    Color.FromArgb(213, 174, 56),  Color.FromArgb(217, 222, 118), 2),
            new ThemePreset("栗蜜",    Color.FromArgb(171, 133, 46),  Color.FromArgb(197, 204, 85),  2),
            new ThemePreset("霞晖",    Color.FromArgb(222, 45, 82),   Color.FromArgb(228, 136, 110), 2),
            new ThemePreset("橘黄",    Color.FromArgb(198, 177, 38),  Color.FromArgb(188, 218, 90),  2),
            new ThemePreset("麦沙",    Color.FromArgb(172, 122, 41),  Color.FromArgb(207, 185, 77),  2),
            new ThemePreset("蜜杏",    Color.FromArgb(221, 138, 59),  Color.FromArgb(228, 218, 123), 2),
            new ThemePreset("蜜阳",    Color.FromArgb(211, 175, 89),  Color.FromArgb(223, 220, 148), 2),
            new ThemePreset("烟霞",    Color.FromArgb(205, 107, 118), Color.FromArgb(221, 178, 163), 3),
            new ThemePreset("云雾",    Color.FromArgb(67, 123, 174),  Color.FromArgb(117, 125, 196), 3),
            new ThemePreset("蔷桃",    Color.FromArgb(205, 41, 82),   Color.FromArgb(219, 110, 98),  3),
            new ThemePreset("茜桃",    Color.FromArgb(198, 72, 93),   Color.FromArgb(211, 150, 130), 3),
            new ThemePreset("绒紫",    Color.FromArgb(185, 97, 224),  Color.FromArgb(227, 159, 233), 3),
            new ThemePreset("云粉",    Color.FromArgb(223, 83, 142),  Color.FromArgb(232, 146, 163), 3),
            new ThemePreset("蔷紫",    Color.FromArgb(190, 112, 224), Color.FromArgb(235, 173, 231), 3),
            new ThemePreset("蔷烟",    Color.FromArgb(219, 78, 163),  Color.FromArgb(228, 140, 164), 3),
            new ThemePreset("玫樱",    Color.FromArgb(201, 31, 109),  Color.FromArgb(223, 80, 91),   3),
            new ThemePreset("蜜霞",    Color.FromArgb(225, 89, 101),  Color.FromArgb(233, 163, 152), 3),
            new ThemePreset("云霞",    Color.FromArgb(207, 96, 116),  Color.FromArgb(221, 157, 154), 3),
            new ThemePreset("烟樱",    Color.FromArgb(206, 82, 141),  Color.FromArgb(219, 140, 146), 3),
            new ThemePreset("玫霞",    Color.FromArgb(220, 56, 89),   Color.FromArgb(227, 120, 120), 3),
            new ThemePreset("烟粉",    Color.FromArgb(214, 38, 134),  Color.FromArgb(223, 101, 119), 3),
            new ThemePreset("烟玫",    Color.FromArgb(210, 49, 96),   Color.FromArgb(219, 114, 111), 3),
            new ThemePreset("蜜雾",    Color.FromArgb(78, 122, 187),  Color.FromArgb(133, 142, 203), 3),
            new ThemePreset("茜烟",    Color.FromArgb(212, 69, 183),  Color.FromArgb(222, 130, 173), 3),
            new ThemePreset("玫烟",    Color.FromArgb(194, 44, 95),   Color.FromArgb(214, 97, 96),   3),
            new ThemePreset("云紫",    Color.FromArgb(197, 96, 226),  Color.FromArgb(235, 159, 226), 3),
            new ThemePreset("茜紫",    Color.FromArgb(137, 43, 192),  Color.FromArgb(195, 92, 214),  3),
            new ThemePreset("樱桃",    Color.FromArgb(195, 99, 121),  Color.FromArgb(212, 162, 153), 3),
            new ThemePreset("烟雾",    Color.FromArgb(76, 131, 186),  Color.FromArgb(131, 147, 202), 3),
            new ThemePreset("蔷樱",    Color.FromArgb(186, 64, 110),  Color.FromArgb(203, 119, 131), 3),
            new ThemePreset("绒雾",    Color.FromArgb(68, 119, 177),  Color.FromArgb(119, 125, 197), 3),
            new ThemePreset("蝶紫",    Color.FromArgb(179, 119, 215), Color.FromArgb(225, 176, 229), 3),
            new ThemePreset("兰樱",    Color.FromArgb(229, 63, 118),  Color.FromArgb(234, 129, 131), 3),
            new ThemePreset("藤樱",    Color.FromArgb(195, 35, 94),   Color.FromArgb(219, 83, 91),   3),
            new ThemePreset("藤粉",    Color.FromArgb(219, 88, 143),  Color.FromArgb(229, 149, 150), 3),
            new ThemePreset("云樱",    Color.FromArgb(193, 72, 119),  Color.FromArgb(208, 129, 130), 3),
            new ThemePreset("藕樱",    Color.FromArgb(183, 43, 92),   Color.FromArgb(210, 88, 93),   3),
            new ThemePreset("樱雾",    Color.FromArgb(122, 163, 204), Color.FromArgb(175, 189, 221), 3),
            new ThemePreset("玫桃",    Color.FromArgb(210, 29, 62),   Color.FromArgb(227, 107, 84),  3),
            new ThemePreset("蝶霞",    Color.FromArgb(191, 96, 107),  Color.FromArgb(208, 164, 150), 3),
            new ThemePreset("兰霞",    Color.FromArgb(195, 42, 58),   Color.FromArgb(215, 108, 93),  3),
            new ThemePreset("蜜紫",    Color.FromArgb(136, 62, 167),  Color.FromArgb(194, 107, 193), 3),
            new ThemePreset("云桃",    Color.FromArgb(221, 45, 71),   Color.FromArgb(228, 143, 110), 3),
            new ThemePreset("深蓝",    Color.FromArgb(27, 32, 41),    Color.FromArgb(58, 61, 81),    4),
            new ThemePreset("幽石",    Color.FromArgb(26, 27, 41),    Color.FromArgb(63, 57, 82),    4),
            new ThemePreset("暮灰",    Color.FromArgb(28, 33, 39),    Color.FromArgb(61, 62, 78),    4),
            new ThemePreset("暗石",    Color.FromArgb(25, 32, 42),    Color.FromArgb(55, 55, 84),    4),
            new ThemePreset("铅影",    Color.FromArgb(26, 29, 41),    Color.FromArgb(63, 57, 82),    4),
            new ThemePreset("玄灰",    Color.FromArgb(18, 20, 21),    Color.FromArgb(54, 54, 57),    4),
            new ThemePreset("岩夜",    Color.FromArgb(27, 32, 40),    Color.FromArgb(59, 60, 80),    4),
            new ThemePreset("石蓝",    Color.FromArgb(45, 58, 77),    Color.FromArgb(76, 80, 118),   4),
            new ThemePreset("岩褐",    Color.FromArgb(63, 47, 33),    Color.FromArgb(107, 91, 60),   4),
            new ThemePreset("铅蓝",    Color.FromArgb(23, 32, 44),    Color.FromArgb(50, 57, 89),    4),
            new ThemePreset("炭石",    Color.FromArgb(18, 19, 21),    Color.FromArgb(54, 54, 57),    4),
            new ThemePreset("铁夜",    Color.FromArgb(27, 30, 41),    Color.FromArgb(63, 58, 81),    4),
            new ThemePreset("深影",    Color.FromArgb(27, 32, 41),    Color.FromArgb(58, 62, 81),    4),
            new ThemePreset("铁石",    Color.FromArgb(26, 32, 42),    Color.FromArgb(56, 58, 83),    4),
            new ThemePreset("沉石",    Color.FromArgb(24, 32, 43),    Color.FromArgb(53, 54, 86),    4),
            new ThemePreset("静青",    Color.FromArgb(49, 70, 73),    Color.FromArgb(81, 96, 112),   4),
            new ThemePreset("沉青",    Color.FromArgb(24, 40, 43),    Color.FromArgb(53, 72, 86),    4),
            new ThemePreset("深灰",    Color.FromArgb(28, 34, 39),    Color.FromArgb(61, 63, 78),    4),
            new ThemePreset("铁青",    Color.FromArgb(25, 39, 43),    Color.FromArgb(54, 65, 85),    4),
            new ThemePreset("墨青",    Color.FromArgb(18, 20, 21),    Color.FromArgb(54, 55, 57),    4),
            new ThemePreset("墨夜",    Color.FromArgb(18, 19, 21),    Color.FromArgb(54, 54, 57),    4),
            new ThemePreset("暮影",    Color.FromArgb(24, 26, 43),    Color.FromArgb(59, 53, 86),    4),
            new ThemePreset("炭灰",    Color.FromArgb(18, 20, 21),    Color.FromArgb(54, 54, 57),    4),
            new ThemePreset("墨灰",    Color.FromArgb(18, 19, 21),    Color.FromArgb(54, 54, 57),    4),
            new ThemePreset("石夜",    Color.FromArgb(26, 31, 42),    Color.FromArgb(58, 56, 83),    4),
            new ThemePreset("铅黑",    Color.FromArgb(18, 19, 21),    Color.FromArgb(54, 54, 57),    4),
            new ThemePreset("静灰",    Color.FromArgb(38, 46, 53),    Color.FromArgb(71, 75, 91),    4),
            new ThemePreset("暮黑",    Color.FromArgb(18, 19, 21),    Color.FromArgb(54, 54, 57),    4),
            new ThemePreset("夜褐",    Color.FromArgb(41, 32, 27),    Color.FromArgb(81, 76, 58),    4),
            new ThemePreset("深夜",    Color.FromArgb(25, 27, 43),    Color.FromArgb(63, 54, 85),    4),
            new ThemePreset("岩影",    Color.FromArgb(25, 30, 43),    Color.FromArgb(59, 54, 85),    4),
            new ThemePreset("玄褐",    Color.FromArgb(21, 19, 18),    Color.FromArgb(57, 56, 54),    4),
            new ThemePreset("暮青",    Color.FromArgb(29, 37, 39),    Color.FromArgb(62, 70, 77),    4),
            new ThemePreset("暗影",    Color.FromArgb(26, 29, 42),    Color.FromArgb(59, 56, 83),    4),
            new ThemePreset("暗灰",    Color.FromArgb(28, 33, 39),    Color.FromArgb(61, 61, 78),    4),
            new ThemePreset("静夜",    Color.FromArgb(24, 31, 44),    Color.FromArgb(51, 55, 88),    4),
            new ThemePreset("茶瓷",    Color.FromArgb(204, 184, 157), Color.FromArgb(227, 225, 206), 5),
            new ThemePreset("玉彩",    Color.FromArgb(201, 190, 207), Color.FromArgb(236, 232, 237), 5),
            new ThemePreset("藕彩",    Color.FromArgb(218, 196, 203), Color.FromArgb(245, 240, 240), 5),
            new ThemePreset("玉笺",    Color.FromArgb(222, 207, 203), Color.FromArgb(250, 249, 247), 5),
            new ThemePreset("石笺",    Color.FromArgb(195, 173, 168), Color.FromArgb(223, 217, 212), 5),
            new ThemePreset("秋彩",    Color.FromArgb(198, 180, 175), Color.FromArgb(227, 222, 218), 5),
            new ThemePreset("月彩",    Color.FromArgb(178, 212, 190), Color.FromArgb(225, 237, 234), 5),
            new ThemePreset("黛香",    Color.FromArgb(147, 157, 192), Color.FromArgb(195, 194, 216), 5),
            new ThemePreset("卵白",    Color.FromArgb(212, 224, 205), Color.FromArgb(249, 251, 249), 5),
            new ThemePreset("素色",    Color.FromArgb(221, 219, 208), Color.FromArgb(250, 251, 249), 5),
            new ThemePreset("石彩",    Color.FromArgb(223, 208, 229), Color.FromArgb(251, 249, 251), 5),
            new ThemePreset("黛荷",    Color.FromArgb(208, 209, 220), Color.FromArgb(249, 249, 250), 5),
            new ThemePreset("秋瓷",    Color.FromArgb(159, 196, 174), Color.FromArgb(205, 222, 218), 5),
            new ThemePreset("檀瓷",    Color.FromArgb(215, 212, 193), Color.FromArgb(241, 242, 237), 5),
            new ThemePreset("石瓷",    Color.FromArgb(217, 216, 198), Color.FromArgb(244, 245, 241), 5),
            new ThemePreset("云色",    Color.FromArgb(169, 189, 201), Color.FromArgb(215, 218, 227), 5),
            new ThemePreset("秋笺",    Color.FromArgb(204, 219, 222), Color.FromArgb(248, 249, 250), 5),
            new ThemePreset("蛋彩",    Color.FromArgb(181, 213, 197), Color.FromArgb(227, 238, 235), 5),
            new ThemePreset("檀青",    Color.FromArgb(202, 222, 225), Color.FromArgb(247, 249, 250), 5),
            new ThemePreset("月青",    Color.FromArgb(188, 213, 218), Color.FromArgb(235, 240, 243), 5),
            new ThemePreset("素荷",    Color.FromArgb(221, 210, 208), Color.FromArgb(251, 250, 249), 5),
            new ThemePreset("缥彩",    Color.FromArgb(207, 219, 222), Color.FromArgb(249, 250, 251), 5),
            new ThemePreset("秋青",    Color.FromArgb(168, 202, 207), Color.FromArgb(216, 224, 231), 5),
            new ThemePreset("云彩",    Color.FromArgb(167, 189, 201), Color.FromArgb(213, 217, 227), 5),
            new ThemePreset("竹彩",    Color.FromArgb(145, 189, 160), Color.FromArgb(192, 214, 208), 5),
            new ThemePreset("藕色",    Color.FromArgb(207, 188, 193), Color.FromArgb(236, 230, 230), 5),
            new ThemePreset("空彩",    Color.FromArgb(191, 163, 208), Color.FromArgb(230, 212, 231), 5),
            new ThemePreset("素香",    Color.FromArgb(208, 219, 221), Color.FromArgb(249, 250, 251), 5),
            new ThemePreset("黛笺",    Color.FromArgb(142, 148, 183), Color.FromArgb(194, 188, 209), 5),
            new ThemePreset("蛋笺",    Color.FromArgb(216, 196, 208), Color.FromArgb(244, 240, 240), 5),
            new ThemePreset("竹荷",    Color.FromArgb(155, 181, 185), Color.FromArgb(199, 206, 213), 5),
            new ThemePreset("缥笺",    Color.FromArgb(207, 219, 222), Color.FromArgb(249, 250, 251), 5),
            new ThemePreset("竹笺",    Color.FromArgb(174, 145, 144), Color.FromArgb(202, 191, 187), 5),
            new ThemePreset("檀彩",    Color.FromArgb(199, 200, 214), Color.FromArgb(242, 241, 244), 5),
            new ThemePreset("藕笺",    Color.FromArgb(226, 205, 212), Color.FromArgb(251, 249, 249), 5),
            new ThemePreset("云荷",    Color.FromArgb(205, 218, 228), Color.FromArgb(249, 249, 251), 5),
            new ThemePreset("檀绿",    Color.FromArgb(66, 143, 67),   Color.FromArgb(103, 178, 128), 6),
            new ThemePreset("绛色",    Color.FromArgb(112, 29, 45),   Color.FromArgb(165, 62, 47),   6),
            new ThemePreset("赭青",    Color.FromArgb(63, 136, 157),  Color.FromArgb(103, 143, 188), 6),
            new ThemePreset("黛色",    Color.FromArgb(42, 59, 121),   Color.FromArgb(73, 66, 169),   6),
            new ThemePreset("丹绿",    Color.FromArgb(50, 132, 49),   Color.FromArgb(73, 179, 104),  6),
            new ThemePreset("赭褐",    Color.FromArgb(108, 58, 29),   Color.FromArgb(160, 128, 49),  6),
            new ThemePreset("朱绿",    Color.FromArgb(36, 115, 43),   Color.FromArgb(57, 165, 96),   6),
            new ThemePreset("酱砂",    Color.FromArgb(146, 38, 65),   Color.FromArgb(197, 64, 59),   6),
            new ThemePreset("酱绿",    Color.FromArgb(66, 140, 69),   Color.FromArgb(102, 176, 129), 6),
            new ThemePreset("酱褐",    Color.FromArgb(127, 77, 47),   Color.FromArgb(175, 135, 71),  6),
            new ThemePreset("苍色",    Color.FromArgb(40, 91, 124),   Color.FromArgb(62, 94, 174),   6),
            new ThemePreset("檀褐",    Color.FromArgb(133, 79, 53),   Color.FromArgb(178, 132, 79),  6),
            new ThemePreset("玄蓝",    Color.FromArgb(40, 42, 46),    Color.FromArgb(76, 77, 81),    6),
            new ThemePreset("鸦绿",    Color.FromArgb(34, 95, 33),    Color.FromArgb(56, 144, 83),   6),
            new ThemePreset("檀紫",    Color.FromArgb(118, 59, 136),  Color.FromArgb(176, 90, 160),  6),
            new ThemePreset("胭色",    Color.FromArgb(120, 31, 44),   Color.FromArgb(172, 84, 51),   6),
            new ThemePreset("檀砂",    Color.FromArgb(164, 55, 60),   Color.FromArgb(196, 133, 95),  6),
            new ThemePreset("鸦褐",    Color.FromArgb(98, 57, 26),    Color.FromArgb(150, 131, 45),  6),
            new ThemePreset("蔺砂",    Color.FromArgb(135, 54, 51),   Color.FromArgb(180, 117, 77),  6),
            new ThemePreset("朱蓝",    Color.FromArgb(44, 82, 136),   Color.FromArgb(66, 78, 185),   6),
            new ThemePreset("丹砂",    Color.FromArgb(90, 37, 54),    Color.FromArgb(137, 64, 62),   6),
            new ThemePreset("绛褐",    Color.FromArgb(100, 62, 36),   Color.FromArgb(149, 114, 59),  6),
            new ThemePreset("赭砂",    Color.FromArgb(130, 70, 53),   Color.FromArgb(176, 123, 79),  6),
            new ThemePreset("赭紫",    Color.FromArgb(112, 44, 136),  Color.FromArgb(185, 66, 166),  6),
            new ThemePreset("胭蓝",    Color.FromArgb(55, 96, 151),   Color.FromArgb(89, 99, 188),   6),
            new ThemePreset("胭青",    Color.FromArgb(37, 106, 118),  Color.FromArgb(59, 120, 168),  6),
            new ThemePreset("朱褐",    Color.FromArgb(108, 66, 37),   Color.FromArgb(157, 139, 60),  6),
            new ThemePreset("鸦蓝",    Color.FromArgb(36, 56, 96),    Color.FromArgb(60, 65, 144),   6),
            new ThemePreset("丹褐",    Color.FromArgb(146, 98, 63),   Color.FromArgb(181, 157, 99),  6),
            new ThemePreset("朱色",    Color.FromArgb(124, 52, 39),   Color.FromArgb(174, 107, 60),  6),
            new ThemePreset("玄紫",    Color.FromArgb(44, 40, 46),    Color.FromArgb(81, 76, 81),    6),
            new ThemePreset("胭褐",    Color.FromArgb(102, 54, 27),   Color.FromArgb(155, 114, 46),  6),
            new ThemePreset("绛绿",    Color.FromArgb(36, 117, 43),   Color.FromArgb(57, 168, 114),  6),
            new ThemePreset("酱紫",    Color.FromArgb(80, 44, 92),    Color.FromArgb(136, 71, 133),  6),
            new ThemePreset("藏绿",    Color.FromArgb(31, 97, 38),    Color.FromArgb(52, 147, 82),   6),
            new ThemePreset("蔺绿",    Color.FromArgb(40, 96, 40),    Color.FromArgb(64, 143, 91),   6),
            new ThemePreset("火绿",    Color.FromArgb(42, 243, 38),   Color.FromArgb(109, 244, 150), 7),
            new ThemePreset("极橙",    Color.FromArgb(239, 122, 14),  Color.FromArgb(241, 216, 83),  7),
            new ThemePreset("荧紫",    Color.FromArgb(169, 26, 255),  Color.FromArgb(241, 100, 252), 7),
            new ThemePreset("光粉",    Color.FromArgb(254, 3, 121),   Color.FromArgb(251, 77, 96),   7),
            new ThemePreset("赛橙",    Color.FromArgb(255, 124, 26),  Color.FromArgb(252, 203, 100), 7),
            new ThemePreset("熔粉",    Color.FromArgb(241, 43, 156),  Color.FromArgb(242, 114, 143), 7),
            new ThemePreset("爆蓝",    Color.FromArgb(26, 134, 255),  Color.FromArgb(100, 134, 252), 7),
            new ThemePreset("冰绿",    Color.FromArgb(11, 234, 22),   Color.FromArgb(74, 242, 122),  7),
            new ThemePreset("闪橙",    Color.FromArgb(255, 137, 26),  Color.FromArgb(252, 239, 100), 7),
            new ThemePreset("闪绿",    Color.FromArgb(26, 255, 28),   Color.FromArgb(100, 252, 154), 7),
            new ThemePreset("赛蓝",    Color.FromArgb(26, 115, 255),  Color.FromArgb(100, 121, 252), 7),
            new ThemePreset("涌粉",    Color.FromArgb(250, 47, 134),  Color.FromArgb(249, 120, 148), 7),
            new ThemePreset("火青",    Color.FromArgb(40, 212, 245),  Color.FromArgb(112, 187, 245), 7),
            new ThemePreset("霓橙",    Color.FromArgb(255, 116, 26),  Color.FromArgb(252, 193, 100), 7),
            new ThemePreset("光绿",    Color.FromArgb(23, 254, 38),   Color.FromArgb(97, 251, 150),  7),
            new ThemePreset("冰紫",    Color.FromArgb(188, 1, 249),   Color.FromArgb(250, 72, 230),  7),
            new ThemePreset("火粉",    Color.FromArgb(254, 36, 142),  Color.FromArgb(251, 110, 140), 7),
            new ThemePreset("激蓝",    Color.FromArgb(26, 108, 255),  Color.FromArgb(108, 100, 252), 7),
            new ThemePreset("赛红",    Color.FromArgb(255, 26, 44),   Color.FromArgb(252, 135, 100), 7),
            new ThemePreset("深粉",    Color.FromArgb(243, 12, 139),  Color.FromArgb(243, 84, 126),  7),
            new ThemePreset("荧粉",    Color.FromArgb(255, 26, 133),  Color.FromArgb(252, 100, 132), 7),
            new ThemePreset("闪光",    Color.FromArgb(26, 255, 174),  Color.FromArgb(100, 245, 252), 7),
            new ThemePreset("熔紫",    Color.FromArgb(167, 33, 244),  Color.FromArgb(224, 104, 244), 7),
            new ThemePreset("极蓝",    Color.FromArgb(39, 135, 252),  Color.FromArgb(112, 130, 250), 7),
            new ThemePreset("电蓝",    Color.FromArgb(26, 128, 255),  Color.FromArgb(100, 135, 252), 7),
            new ThemePreset("闪粉",    Color.FromArgb(255, 26, 143),  Color.FromArgb(252, 100, 146), 7),
            new ThemePreset("爆紫",    Color.FromArgb(192, 26, 255),  Color.FromArgb(250, 100, 252), 7),
            new ThemePreset("霓粉",    Color.FromArgb(255, 26, 158),  Color.FromArgb(252, 100, 148), 7),
            new ThemePreset("赛粉",    Color.FromArgb(255, 26, 157),  Color.FromArgb(252, 100, 150), 7),
            new ThemePreset("激绿",    Color.FromArgb(26, 255, 46),   Color.FromArgb(100, 252, 146), 7),
            new ThemePreset("霓绿",    Color.FromArgb(26, 255, 43),   Color.FromArgb(100, 252, 173), 7),
            new ThemePreset("赛紫",    Color.FromArgb(201, 26, 255),  Color.FromArgb(252, 100, 235), 7),
            new ThemePreset("极紫",    Color.FromArgb(180, 60, 254),  Color.FromArgb(250, 133, 252), 7),
            new ThemePreset("冰红",    Color.FromArgb(243, 21, 31),   Color.FromArgb(243, 119, 92),  7),
            new ThemePreset("荧红",    Color.FromArgb(255, 26, 44),   Color.FromArgb(252, 146, 100), 7),
            new ThemePreset("幻光",    Color.FromArgb(228, 26, 255),  Color.FromArgb(252, 100, 206), 7),
            new ThemePreset("烟黄",    Color.FromArgb(170, 166, 154), Color.FromArgb(200, 200, 195), 8),
            new ThemePreset("素粉",    Color.FromArgb(187, 173, 180), Color.FromArgb(218, 213, 214), 8),
            new ThemePreset("素绿",    Color.FromArgb(173, 187, 174), Color.FromArgb(213, 218, 215), 8),
            new ThemePreset("绢青",    Color.FromArgb(168, 182, 184), Color.FromArgb(209, 212, 214), 8),
            new ThemePreset("陶杏",    Color.FromArgb(155, 141, 129), Color.FromArgb(183, 182, 172), 8),
            new ThemePreset("雾绿",    Color.FromArgb(164, 180, 165), Color.FromArgb(205, 211, 207), 8),
            new ThemePreset("淡绿",    Color.FromArgb(152, 182, 152), Color.FromArgb(196, 210, 201), 8),
            new ThemePreset("豆橙",    Color.FromArgb(167, 140, 124), Color.FromArgb(193, 186, 169), 8),
            new ThemePreset("素青",    Color.FromArgb(173, 185, 187), Color.FromArgb(213, 216, 218), 8),
            new ThemePreset("云杏",    Color.FromArgb(173, 164, 152), Color.FromArgb(203, 201, 194), 8),
            new ThemePreset("绢橙",    Color.FromArgb(185, 167, 151), Color.FromArgb(212, 206, 196), 8),
            new ThemePreset("苔黄",    Color.FromArgb(189, 186, 176), Color.FromArgb(220, 220, 216), 8),
            new ThemePreset("尘紫",    Color.FromArgb(179, 170, 184), Color.FromArgb(215, 210, 215), 8),
            new ThemePreset("沙青",    Color.FromArgb(139, 159, 164), Color.FromArgb(182, 187, 193), 8),
            new ThemePreset("尘黄",    Color.FromArgb(189, 186, 176), Color.FromArgb(220, 220, 216), 8),
            new ThemePreset("尘青",    Color.FromArgb(159, 174, 176), Color.FromArgb(200, 203, 206), 8),
            new ThemePreset("素橙",    Color.FromArgb(187, 178, 173), Color.FromArgb(218, 216, 213), 8),
            new ThemePreset("沙绿",    Color.FromArgb(177, 190, 178), Color.FromArgb(218, 221, 219), 8),
            new ThemePreset("素杏",    Color.FromArgb(187, 181, 173), Color.FromArgb(218, 217, 213), 8),
            new ThemePreset("雾黄",    Color.FromArgb(151, 149, 130), Color.FromArgb(178, 181, 172), 8),
            new ThemePreset("陶橙",    Color.FromArgb(173, 158, 144), Color.FromArgb(201, 197, 188), 8),
            new ThemePreset("沙蓝",    Color.FromArgb(168, 180, 194), Color.FromArgb(211, 214, 222), 8),
            new ThemePreset("绢杏",    Color.FromArgb(170, 162, 151), Color.FromArgb(200, 199, 193), 8),
            new ThemePreset("淡蓝",    Color.FromArgb(127, 144, 167), Color.FromArgb(173, 177, 193), 8),
            new ThemePreset("尘蓝",    Color.FromArgb(170, 177, 185), Color.FromArgb(211, 212, 216), 8),
            new ThemePreset("烟杏",    Color.FromArgb(176, 164, 152), Color.FromArgb(205, 202, 195), 8),
            new ThemePreset("豆黄",    Color.FromArgb(182, 172, 147), Color.FromArgb(206, 208, 191), 8),
            new ThemePreset("米黄",    Color.FromArgb(177, 169, 149), Color.FromArgb(204, 205, 192), 8),
            new ThemePreset("豆杏",    Color.FromArgb(185, 178, 172), Color.FromArgb(216, 215, 213), 8),
            new ThemePreset("豆蓝",    Color.FromArgb(165, 177, 189), Color.FromArgb(208, 210, 218), 8),
            new ThemePreset("豆绿",    Color.FromArgb(172, 189, 172), Color.FromArgb(213, 219, 215), 8),
            new ThemePreset("素紫",    Color.FromArgb(183, 173, 187), Color.FromArgb(218, 213, 217), 8),
            new ThemePreset("绢黄",    Color.FromArgb(165, 162, 145), Color.FromArgb(194, 195, 187), 8),
            new ThemePreset("苔橙",    Color.FromArgb(183, 176, 168), Color.FromArgb(214, 213, 209), 8),
            new ThemePreset("苔粉",    Color.FromArgb(188, 173, 182), Color.FromArgb(218, 214, 216), 8),
            new ThemePreset("浅青",    Color.FromArgb(174, 185, 187), Color.FromArgb(214, 216, 218), 8),
            new ThemePreset("铬砂",    Color.FromArgb(133, 119, 89),  Color.FromArgb(160, 164, 130), 9),
            new ThemePreset("乌丝",    Color.FromArgb(187, 175, 141), Color.FromArgb(210, 211, 188), 9),
            new ThemePreset("鎏丝",    Color.FromArgb(136, 122, 88),  Color.FromArgb(164, 166, 129), 9),
            new ThemePreset("赤银",    Color.FromArgb(135, 118, 81),  Color.FromArgb(163, 168, 120), 9),
            new ThemePreset("锌铝",    Color.FromArgb(108, 88, 65),   Color.FromArgb(147, 136, 97),  9),
            new ThemePreset("鎏钢",    Color.FromArgb(183, 161, 121), Color.FromArgb(205, 205, 171), 9),
            new ThemePreset("白铝",    Color.FromArgb(190, 174, 161), Color.FromArgb(217, 215, 205), 9),
            new ThemePreset("枪银",    Color.FromArgb(188, 179, 161), Color.FromArgb(215, 216, 204), 9),
            new ThemePreset("铜丝",    Color.FromArgb(134, 107, 87),  Color.FromArgb(165, 154, 128), 9),
            new ThemePreset("赤铝",    Color.FromArgb(165, 155, 103), Color.FromArgb(184, 188, 151), 9),
            new ThemePreset("赤砂",    Color.FromArgb(107, 96, 61),   Color.FromArgb(140, 148, 91),  9),
            new ThemePreset("枪砂",    Color.FromArgb(107, 93, 73),   Color.FromArgb(144, 140, 107), 9),
            new ThemePreset("铝丝",    Color.FromArgb(124, 98, 64),   Color.FromArgb(165, 158, 95),  9),
            new ThemePreset("枪丝",    Color.FromArgb(172, 152, 123), Color.FromArgb(197, 191, 170), 9),
            new ThemePreset("钛铝",    Color.FromArgb(155, 133, 88),  Color.FromArgb(178, 180, 134), 9),
            new ThemePreset("铬铁",    Color.FromArgb(115, 102, 79),  Color.FromArgb(150, 147, 115), 9),
            new ThemePreset("镍铜",    Color.FromArgb(143, 121, 98),  Color.FromArgb(171, 168, 142), 9),
            new ThemePreset("赤钢",    Color.FromArgb(118, 104, 83),  Color.FromArgb(152, 148, 120), 9),
            new ThemePreset("铬金",    Color.FromArgb(150, 139, 113), Color.FromArgb(176, 177, 158), 9),
            new ThemePreset("镍铝",    Color.FromArgb(173, 154, 136), Color.FromArgb(199, 198, 181), 9),
            new ThemePreset("镍丝",    Color.FromArgb(137, 127, 109), Color.FromArgb(166, 166, 151), 9),
            new ThemePreset("钨银",    Color.FromArgb(137, 126, 93),  Color.FromArgb(166, 166, 135), 9),
            new ThemePreset("银铜",    Color.FromArgb(192, 170, 149), Color.FromArgb(217, 214, 196), 9),
            new ThemePreset("铬银",    Color.FromArgb(135, 118, 83),  Color.FromArgb(166, 162, 123), 9),
            new ThemePreset("黄丝",    Color.FromArgb(143, 137, 98),  Color.FromArgb(163, 171, 141), 9),
            new ThemePreset("黄砂",    Color.FromArgb(183, 180, 154), Color.FromArgb(208, 211, 198), 9),
            new ThemePreset("铂银",    Color.FromArgb(177, 165, 125), Color.FromArgb(197, 201, 172), 9),
            new ThemePreset("玫钢",    Color.FromArgb(183, 117, 137), Color.FromArgb(205, 167, 170), 9),
            new ThemePreset("锡砂",    Color.FromArgb(189, 184, 174), Color.FromArgb(219, 219, 214), 9),
            new ThemePreset("青铁",    Color.FromArgb(80, 109, 114),  Color.FromArgb(116, 131, 149), 9),
            new ThemePreset("鎏砂",    Color.FromArgb(155, 144, 127), Color.FromArgb(183, 181, 170), 9),
            new ThemePreset("玫铜",    Color.FromArgb(170, 138, 113), Color.FromArgb(194, 188, 161), 9),
            new ThemePreset("鎏银",    Color.FromArgb(181, 174, 139), Color.FromArgb(205, 207, 185), 9),
            new ThemePreset("铝铁",    Color.FromArgb(108, 98, 86),   Color.FromArgb(141, 138, 124), 9),
            new ThemePreset("铜铁",    Color.FromArgb(127, 100, 67),  Color.FromArgb(165, 156, 100), 9),
            new ThemePreset("乌铁",    Color.FromArgb(116, 106, 78),  Color.FromArgb(149, 151, 114), 9),
            new ThemePreset("玉光",    Color.FromArgb(41, 177, 143),  Color.FromArgb(80, 209, 205),  10),
            new ThemePreset("翠辉",    Color.FromArgb(28, 94, 62),    Color.FromArgb(48, 145, 130),  10),
            new ThemePreset("翠影",    Color.FromArgb(22, 107, 59),   Color.FromArgb(38, 162, 128),  10),
            new ThemePreset("玉宝",    Color.FromArgb(130, 41, 72),   Color.FromArgb(179, 64, 74),   10),
            new ThemePreset("碧玉",    Color.FromArgb(28, 100, 84),   Color.FromArgb(47, 132, 151),  10),
            new ThemePreset("黑辉",    Color.FromArgb(37, 42, 41),    Color.FromArgb(73, 77, 77),    10),
            new ThemePreset("紫宝",    Color.FromArgb(93, 37, 109),   Color.FromArgb(158, 59, 156),  10),
            new ThemePreset("月晶",    Color.FromArgb(46, 141, 53),   Color.FromArgb(71, 188, 115),  10),
            new ThemePreset("橄晶",    Color.FromArgb(152, 30, 62),   Color.FromArgb(207, 46, 55),   10),
            new ThemePreset("火玉",    Color.FromArgb(24, 156, 123),  Color.FromArgb(38, 213, 206),  10),
            new ThemePreset("翡珠",    Color.FromArgb(38, 78, 108),   Color.FromArgb(61, 91, 156),   10),
            new ThemePreset("玉珠",    Color.FromArgb(117, 29, 50),   Color.FromArgb(170, 50, 48),   10),
            new ThemePreset("黑晶",    Color.FromArgb(37, 39, 42),    Color.FromArgb(73, 73, 77),    10),
            new ThemePreset("红珠",    Color.FromArgb(126, 16, 26),   Color.FromArgb(185, 48, 28),   10),
            new ThemePreset("翠石",    Color.FromArgb(15, 124, 61),   Color.FromArgb(28, 184, 133),  10),
            new ThemePreset("晶影",    Color.FromArgb(94, 113, 16),   Color.FromArgb(82, 172, 29),   10),
            new ThemePreset("石影",    Color.FromArgb(27, 58, 102),   Color.FromArgb(46, 46, 155),   10),
            new ThemePreset("绿玉",    Color.FromArgb(26, 102, 33),   Color.FromArgb(44, 155, 98),   10),
            new ThemePreset("石玉",    Color.FromArgb(142, 82, 39),   Color.FromArgb(193, 158, 59),  10),
            new ThemePreset("红影",    Color.FromArgb(104, 25, 26),   Color.FromArgb(157, 65, 43),   10),
            new ThemePreset("蓝珠",    Color.FromArgb(25, 50, 89),    Color.FromArgb(44, 46, 141),   10),
            new ThemePreset("橄玉",    Color.FromArgb(23, 136, 102),  Color.FromArgb(37, 192, 179),  10),
            new ThemePreset("陨珠",    Color.FromArgb(25, 97, 82),    Color.FromArgb(44, 142, 150),  10),
            new ThemePreset("碧光",    Color.FromArgb(18, 112, 88),   Color.FromArgb(31, 168, 170),  10),
            new ThemePreset("绿影",    Color.FromArgb(34, 95, 39),    Color.FromArgb(57, 143, 85),   10),
            new ThemePreset("蓝影",    Color.FromArgb(25, 51, 104),   Color.FromArgb(43, 54, 157),   10),
            new ThemePreset("翡晶",    Color.FromArgb(30, 80, 139),   Color.FromArgb(47, 71, 193),   10),
            new ThemePreset("紫辉",    Color.FromArgb(88, 25, 109),   Color.FromArgb(163, 42, 160),  10),
            new ThemePreset("翠宝",    Color.FromArgb(20, 156, 78),   Color.FromArgb(34, 214, 180),  10),
            new ThemePreset("月石",    Color.FromArgb(37, 164, 132),  Color.FromArgb(65, 201, 207),  10),
            new ThemePreset("黑宝",    Color.FromArgb(37, 42, 37),    Color.FromArgb(73, 77, 75),    10),
            new ThemePreset("绿宝",    Color.FromArgb(37, 133, 44),   Color.FromArgb(57, 184, 112),  10),
            new ThemePreset("火晶",    Color.FromArgb(32, 127, 95),   Color.FromArgb(51, 179, 179),  10),
            new ThemePreset("青玉",    Color.FromArgb(60, 149, 161),  Color.FromArgb(100, 161, 192), 10),
            new ThemePreset("青宝",    Color.FromArgb(33, 126, 153),  Color.FromArgb(53, 108, 205),  10),
            new ThemePreset("火影",    Color.FromArgb(95, 69, 34),    Color.FromArgb(144, 141, 57),  10),
            new ThemePreset("初光",    Color.FromArgb(207, 221, 229), Color.FromArgb(249, 250, 251), 12),
            new ThemePreset("早蓝",    Color.FromArgb(186, 199, 216), Color.FromArgb(233, 235, 241), 12),
            new ThemePreset("轻雾",    Color.FromArgb(220, 225, 231), Color.FromArgb(249, 249, 251), 12),
            new ThemePreset("淡沙",    Color.FromArgb(223, 205, 187), Color.FromArgb(245, 243, 236), 12),
            new ThemePreset("露蓝",    Color.FromArgb(219, 227, 238), Color.FromArgb(248, 249, 252), 12),
            new ThemePreset("晨白",    Color.FromArgb(237, 231, 227), Color.FromArgb(251, 250, 249), 12),
            new ThemePreset("淡紫",    Color.FromArgb(219, 203, 228), Color.FromArgb(251, 248, 251), 12),
            new ThemePreset("轻蓝",    Color.FromArgb(223, 229, 238), Color.FromArgb(249, 249, 251), 12),
            new ThemePreset("晴沙",    Color.FromArgb(208, 201, 190), Color.FromArgb(237, 237, 232), 12),
            new ThemePreset("晓雾",    Color.FromArgb(226, 230, 235), Color.FromArgb(249, 249, 251), 12),
            new ThemePreset("早紫",    Color.FromArgb(217, 201, 225), Color.FromArgb(250, 247, 250), 12),
            new ThemePreset("朝蓝",    Color.FromArgb(219, 226, 234), Color.FromArgb(249, 249, 251), 12),
            new ThemePreset("清紫",    Color.FromArgb(210, 188, 220), Color.FromArgb(244, 235, 244), 12),
            new ThemePreset("清蓝",    Color.FromArgb(218, 223, 231), Color.FromArgb(249, 249, 251), 12),
            new ThemePreset("晓光",    Color.FromArgb(234, 230, 223), Color.FromArgb(251, 251, 249), 12),
            new ThemePreset("纱光",    Color.FromArgb(234, 232, 224), Color.FromArgb(250, 251, 249), 12),
            new ThemePreset("初雾",    Color.FromArgb(195, 204, 214), Color.FromArgb(238, 238, 242), 12),
            new ThemePreset("纱蓝",    Color.FromArgb(228, 232, 237), Color.FromArgb(249, 249, 251), 12),
            new ThemePreset("云沙",    Color.FromArgb(234, 228, 222), Color.FromArgb(251, 250, 249), 12),
            new ThemePreset("曙粉",    Color.FromArgb(240, 225, 232), Color.FromArgb(251, 248, 249), 12),
            new ThemePreset("早青",    Color.FromArgb(209, 222, 223), Color.FromArgb(249, 250, 251), 12),
            new ThemePreset("晴紫",    Color.FromArgb(214, 197, 222), Color.FromArgb(247, 243, 247), 12),
            new ThemePreset("云白",    Color.FromArgb(224, 233, 240), Color.FromArgb(248, 249, 251), 12),
            new ThemePreset("朝沙",    Color.FromArgb(239, 234, 225), Color.FromArgb(251, 251, 248), 12),
            new ThemePreset("初黄",    Color.FromArgb(238, 236, 230), Color.FromArgb(250, 251, 249), 12),
            new ThemePreset("曦蓝",    Color.FromArgb(189, 200, 219), Color.FromArgb(236, 237, 244), 12),
            new ThemePreset("晨青",    Color.FromArgb(188, 213, 217), Color.FromArgb(235, 239, 242), 12),
            new ThemePreset("晓黄",    Color.FromArgb(220, 213, 179), Color.FromArgb(241, 242, 229), 12),
            new ThemePreset("朝青",    Color.FromArgb(196, 221, 228), Color.FromArgb(245, 248, 250), 12),
            new ThemePreset("纱黄",    Color.FromArgb(223, 220, 208), Color.FromArgb(250, 251, 249), 12),
            new ThemePreset("清粉",    Color.FromArgb(223, 198, 210), Color.FromArgb(249, 244, 245), 12),
            new ThemePreset("晴粉",    Color.FromArgb(220, 182, 198), Color.FromArgb(242, 231, 232), 12),
            new ThemePreset("清青",    Color.FromArgb(214, 228, 230), Color.FromArgb(249, 250, 251), 12),
            new ThemePreset("曦白",    Color.FromArgb(236, 228, 232), Color.FromArgb(251, 249, 249), 12),
            new ThemePreset("晓白",    Color.FromArgb(240, 231, 223), Color.FromArgb(252, 251, 248), 12),
            new ThemePreset("微青",    Color.FromArgb(221, 232, 236), Color.FromArgb(249, 250, 251), 12),
            new ThemePreset("微紫",    Color.FromArgb(216, 195, 227), Color.FromArgb(249, 244, 250), 12),
            new ThemePreset("晨沙",    Color.FromArgb(228, 223, 214), Color.FromArgb(251, 251, 249), 12),
            new ThemePreset("纱粉",    Color.FromArgb(218, 201, 210), Color.FromArgb(247, 244, 244), 12),
            new ThemePreset("微光",    Color.FromArgb(232, 221, 215), Color.FromArgb(251, 250, 249), 12),
            new ThemePreset("曙青",    Color.FromArgb(204, 221, 223), Color.FromArgb(248, 249, 250), 12),
            new ThemePreset("朝粉",    Color.FromArgb(239, 223, 230), Color.FromArgb(251, 248, 249), 12),
            new ThemePreset("曦粉",    Color.FromArgb(233, 206, 220), Color.FromArgb(252, 248, 249), 12),
            new ThemePreset("晴雾",    Color.FromArgb(222, 227, 233), Color.FromArgb(249, 249, 251), 12),
            new ThemePreset("晴青",    Color.FromArgb(187, 214, 220), Color.FromArgb(234, 240, 243), 12),
            new ThemePreset("轻沙",    Color.FromArgb(224, 216, 203), Color.FromArgb(250, 250, 248), 12),
            new ThemePreset("微白",    Color.FromArgb(236, 228, 231), Color.FromArgb(251, 249, 249), 12),
            new ThemePreset("淡粉",    Color.FromArgb(228, 200, 212), Color.FromArgb(251, 248, 248), 12),
            new ThemePreset("云光",    Color.FromArgb(191, 208, 222), Color.FromArgb(239, 241, 246), 12),
            new ThemePreset("轻光",    Color.FromArgb(222, 216, 208), Color.FromArgb(251, 251, 249), 12),
            new ThemePreset("淡白",    Color.FromArgb(228, 233, 236), Color.FromArgb(249, 250, 251), 12),
            new ThemePreset("深港",    Color.FromArgb(18, 23, 38),    Color.FromArgb(50, 44, 83),    13),
            new ThemePreset("幽紫",    Color.FromArgb(32, 19, 37),    Color.FromArgb(80, 46, 81),    13),
            new ThemePreset("冷光",    Color.FromArgb(20, 23, 54),    Color.FromArgb(59, 43, 103),   13),
            new ThemePreset("幽绿",    Color.FromArgb(17, 40, 16),    Color.FromArgb(38, 89, 47),    13),
            new ThemePreset("长光",    Color.FromArgb(20, 25, 35),    Color.FromArgb(53, 49, 78),    13),
            new ThemePreset("冷青",    Color.FromArgb(24, 57, 60),    Color.FromArgb(47, 84, 109),   13),
            new ThemePreset("灯灰",    Color.FromArgb(18, 24, 31),    Color.FromArgb(47, 50, 73),    13),
            new ThemePreset("暗紫",    Color.FromArgb(31, 17, 39),    Color.FromArgb(86, 41, 83),    13),
            new ThemePreset("暗光",    Color.FromArgb(20, 25, 36),    Color.FromArgb(50, 48, 79),    13),
            new ThemePreset("星青",    Color.FromArgb(20, 31, 32),    Color.FromArgb(50, 66, 73),    13),
            new ThemePreset("幽光",    Color.FromArgb(18, 26, 38),    Color.FromArgb(43, 48, 84),    13),
            new ThemePreset("静蓝",    Color.FromArgb(22, 29, 42),    Color.FromArgb(50, 52, 86),    13),
            new ThemePreset("长影",    Color.FromArgb(17, 20, 39),    Color.FromArgb(44, 40, 87),    13),
            new ThemePreset("沉影",    Color.FromArgb(17, 18, 39),    Color.FromArgb(54, 41, 86),    13),
            new ThemePreset("夜光",    Color.FromArgb(15, 16, 41),    Color.FromArgb(48, 36, 91),    13),
            new ThemePreset("暗绿",    Color.FromArgb(15, 41, 15),    Color.FromArgb(36, 91, 50),    13),
            new ThemePreset("星绿",    Color.FromArgb(24, 50, 26),    Color.FromArgb(50, 95, 71),    13),
            new ThemePreset("霓青",    Color.FromArgb(21, 53, 58),    Color.FromArgb(42, 81, 108),   13),
            new ThemePreset("灯光",    Color.FromArgb(36, 46, 59),    Color.FromArgb(67, 70, 100),   13),
            new ThemePreset("冷蓝",    Color.FromArgb(29, 36, 52),    Color.FromArgb(57, 61, 95),    13),
            new ThemePreset("灯青",    Color.FromArgb(30, 71, 76),    Color.FromArgb(53, 95, 123),   13),
            new ThemePreset("沉蓝",    Color.FromArgb(21, 27, 34),    Color.FromArgb(51, 53, 76),    13),
            new ThemePreset("月蓝",    Color.FromArgb(26, 42, 70),    Color.FromArgb(49, 59, 118),   13),
            new ThemePreset("月紫",    Color.FromArgb(56, 28, 68),    Color.FromArgb(111, 53, 115),  13),
            new ThemePreset("沉灰",    Color.FromArgb(21, 27, 35),    Color.FromArgb(50, 53, 77),    13),
            new ThemePreset("幽青",    Color.FromArgb(18, 33, 37),    Color.FromArgb(45, 60, 83),    13),
            new ThemePreset("静影",    Color.FromArgb(22, 23, 34),    Color.FromArgb(58, 52, 75),    13),
            new ThemePreset("微影",    Color.FromArgb(15, 16, 41),    Color.FromArgb(52, 36, 91),    13),
            new ThemePreset("暮港",    Color.FromArgb(19, 24, 37),    Color.FromArgb(48, 46, 81),    13),
            new ThemePreset("长紫",    Color.FromArgb(57, 33, 71),    Color.FromArgb(116, 59, 116),  13),
            new ThemePreset("暮光",    Color.FromArgb(16, 22, 40),    Color.FromArgb(42, 39, 88),    13),
            new ThemePreset("灯绿",    Color.FromArgb(26, 68, 26),    Color.FromArgb(48, 117, 68),   13),
            new ThemePreset("星影",    Color.FromArgb(17, 24, 39),    Color.FromArgb(42, 44, 86),    13),
            new ThemePreset("静港",    Color.FromArgb(21, 23, 34),    Color.FromArgb(56, 51, 76),    13),
            new ThemePreset("子蓝",    Color.FromArgb(20, 25, 36),    Color.FromArgb(49, 50, 79),    13),
            new ThemePreset("霓港",    Color.FromArgb(21, 37, 58),    Color.FromArgb(42, 45, 108),   13),
            new ThemePreset("灯港",    Color.FromArgb(21, 26, 35),    Color.FromArgb(50, 53, 77),    13),
            new ThemePreset("月灰",    Color.FromArgb(18, 23, 30),    Color.FromArgb(47, 47, 72),    13),
            new ThemePreset("夜青",    Color.FromArgb(16, 35, 40),    Color.FromArgb(38, 66, 89),    13),
            new ThemePreset("子青",    Color.FromArgb(18, 35, 38),    Color.FromArgb(44, 62, 83),    13),
            new ThemePreset("子绿",    Color.FromArgb(17, 39, 17),    Color.FromArgb(41, 86, 53),    13),
            new ThemePreset("幽影",    Color.FromArgb(18, 26, 38),    Color.FromArgb(43, 49, 84),    13),
            new ThemePreset("微蓝",    Color.FromArgb(26, 40, 57),    Color.FromArgb(51, 54, 103),   13),
            new ThemePreset("霓光",    Color.FromArgb(21, 25, 58),    Color.FromArgb(53, 42, 108),   13),
            new ThemePreset("夜影",    Color.FromArgb(19, 26, 37),    Color.FromArgb(46, 52, 81),    13),
            new ThemePreset("深虹",    Color.FromArgb(18, 25, 37),    Color.FromArgb(45, 49, 83),    13),
            new ThemePreset("冷灰",    Color.FromArgb(26, 33, 43),    Color.FromArgb(56, 55, 85),    13),
            new ThemePreset("月光",    Color.FromArgb(25, 31, 40),    Color.FromArgb(55, 58, 82),    13),
            new ThemePreset("深青",    Color.FromArgb(15, 35, 41),    Color.FromArgb(37, 63, 90),    13),
            new ThemePreset("微灰",    Color.FromArgb(35, 44, 59),    Color.FromArgb(65, 67, 100),   13),
            new ThemePreset("夜港",    Color.FromArgb(20, 26, 36),    Color.FromArgb(49, 48, 79),    13),
            new ThemePreset("砚印",    Color.FromArgb(108, 137, 133), Color.FromArgb(151, 164, 166), 14),
            new ThemePreset("焦褐",    Color.FromArgb(95, 86, 80),    Color.FromArgb(129, 125, 118), 14),
            new ThemePreset("灯白",    Color.FromArgb(220, 213, 197), Color.FromArgb(247, 247, 242), 14),
            new ThemePreset("焦纸",    Color.FromArgb(203, 214, 212), Color.FromArgb(244, 245, 245), 14),
            new ThemePreset("胭黄",    Color.FromArgb(121, 113, 91),  Color.FromArgb(154, 152, 130), 14),
            new ThemePreset("砚黄",    Color.FromArgb(156, 150, 108), Color.FromArgb(175, 181, 154), 14),
            new ThemePreset("松笺",    Color.FromArgb(106, 71, 100),  Color.FromArgb(144, 105, 129), 14),
            new ThemePreset("竹香",    Color.FromArgb(161, 128, 134), Color.FromArgb(189, 176, 172), 14),
            new ThemePreset("檀墨",    Color.FromArgb(65, 62, 56),    Color.FromArgb(99, 99, 93),    14),
            new ThemePreset("藤印",    Color.FromArgb(150, 109, 159), Color.FromArgb(184, 155, 183), 14),
            new ThemePreset("朱白",    Color.FromArgb(214, 204, 203), Color.FromArgb(245, 244, 244), 14),
            new ThemePreset("青笺",    Color.FromArgb(202, 210, 212), Color.FromArgb(242, 242, 243), 14),
            new ThemePreset("茶黄",    Color.FromArgb(125, 117, 84),  Color.FromArgb(155, 158, 123), 14),
            new ThemePreset("石黄",    Color.FromArgb(226, 223, 208), Color.FromArgb(251, 251, 249), 14),
            new ThemePreset("淡纸",    Color.FromArgb(214, 203, 204), Color.FromArgb(245, 244, 244), 14),
            new ThemePreset("花白",    Color.FromArgb(207, 203, 215), Color.FromArgb(245, 243, 245), 14),
            new ThemePreset("墨笺",    Color.FromArgb(61, 65, 56),    Color.FromArgb(95, 99, 93),    14),
            new ThemePreset("焦白",    Color.FromArgb(216, 201, 202), Color.FromArgb(246, 244, 243), 14),
            new ThemePreset("淡青",    Color.FromArgb(77, 120, 133),  Color.FromArgb(114, 134, 167), 14),
            new ThemePreset("花黄",    Color.FromArgb(166, 157, 132), Color.FromArgb(191, 193, 176), 14),
            new ThemePreset("青印",    Color.FromArgb(118, 154, 159), Color.FromArgb(163, 173, 185), 14),
            new ThemePreset("墨白",    Color.FromArgb(205, 212, 207), Color.FromArgb(244, 245, 244), 14),
            new ThemePreset("赭白",    Color.FromArgb(219, 206, 199), Color.FromArgb(246, 245, 242), 14),
            new ThemePreset("胭白",    Color.FromArgb(216, 201, 204), Color.FromArgb(246, 244, 243), 14),
            new ThemePreset("焦笺",    Color.FromArgb(178, 169, 144), Color.FromArgb(203, 205, 188), 14),
            new ThemePreset("石印",    Color.FromArgb(157, 151, 166), Color.FromArgb(195, 192, 197), 14),
            new ThemePreset("松香",    Color.FromArgb(159, 128, 130), Color.FromArgb(187, 173, 171), 14),
            new ThemePreset("青纸",    Color.FromArgb(202, 213, 215), Color.FromArgb(243, 244, 245), 14),
            new ThemePreset("砚墨",    Color.FromArgb(56, 65, 64),    Color.FromArgb(93, 99, 99),    14),
            new ThemePreset("米笺",    Color.FromArgb(200, 190, 161), Color.FromArgb(223, 225, 208), 14),
            new ThemePreset("花笺",    Color.FromArgb(170, 159, 140), Color.FromArgb(198, 198, 184), 14),
            new ThemePreset("藤墨",    Color.FromArgb(63, 56, 65),    Color.FromArgb(99, 93, 98),    14),
            new ThemePreset("灯墨",    Color.FromArgb(61, 65, 56),    Color.FromArgb(94, 99, 93),    14),
            new ThemePreset("朱黄",    Color.FromArgb(160, 157, 137), Color.FromArgb(186, 189, 180), 14),
            new ThemePreset("雪绛",    Color.FromArgb(216, 201, 205), Color.FromArgb(246, 243, 243), 14),
            new ThemePreset("胭纸",    Color.FromArgb(218, 200, 202), Color.FromArgb(246, 243, 243), 14),
            new ThemePreset("雪黄",    Color.FromArgb(218, 214, 200), Color.FromArgb(246, 246, 243), 14),
            new ThemePreset("藤纸",    Color.FromArgb(215, 197, 220), Color.FromArgb(247, 242, 246), 14),
            new ThemePreset("宣青",    Color.FromArgb(95, 115, 121),  Color.FromArgb(134, 141, 153), 14),
            new ThemePreset("灯纸",    Color.FromArgb(202, 215, 214), Color.FromArgb(243, 245, 245), 14),
            new ThemePreset("云黄",    Color.FromArgb(112, 104, 82),  Color.FromArgb(145, 147, 118), 14),
            new ThemePreset("雪墨",    Color.FromArgb(212, 205, 206), Color.FromArgb(245, 244, 244), 14),
            new ThemePreset("茶纸",    Color.FromArgb(215, 211, 202), Color.FromArgb(245, 245, 243), 14),
            new ThemePreset("茶墨",    Color.FromArgb(65, 62, 56),    Color.FromArgb(99, 98, 93),    14),
            new ThemePreset("砚灰",    Color.FromArgb(210, 213, 218), Color.FromArgb(249, 249, 250), 14),
            new ThemePreset("云印",    Color.FromArgb(149, 174, 188), Color.FromArgb(195, 200, 214), 14),
            new ThemePreset("雪印",    Color.FromArgb(196, 205, 221), Color.FromArgb(242, 242, 247), 14),
            new ThemePreset("米纸",    Color.FromArgb(213, 211, 204), Color.FromArgb(245, 245, 244), 14),
            new ThemePreset("赭印",    Color.FromArgb(175, 160, 153), Color.FromArgb(204, 200, 195), 14),
            new ThemePreset("灯印",    Color.FromArgb(186, 178, 167), Color.FromArgb(216, 215, 209), 14),
            new ThemePreset("赭黄",    Color.FromArgb(170, 156, 119), Color.FromArgb(194, 194, 166), 14),
            new ThemePreset("霓红",    Color.FromArgb(255, 31, 38),   Color.FromArgb(252, 150, 105), 15),
            new ThemePreset("赛橘",    Color.FromArgb(255, 121, 31),  Color.FromArgb(252, 219, 105), 15),
            new ThemePreset("全紫",    Color.FromArgb(198, 32, 250),  Color.FromArgb(248, 105, 221), 15),
            new ThemePreset("霓橘",    Color.FromArgb(255, 111, 31),  Color.FromArgb(252, 191, 105), 15),
            new ThemePreset("脉红",    Color.FromArgb(253, 12, 29),   Color.FromArgb(250, 110, 86),  15),
            new ThemePreset("幻蓝",    Color.FromArgb(31, 117, 255),  Color.FromArgb(105, 123, 252), 15),
            new ThemePreset("星光",    Color.FromArgb(224, 56, 249),  Color.FromArgb(249, 128, 214), 15),
            new ThemePreset("酸红",    Color.FromArgb(255, 31, 34),   Color.FromArgb(252, 138, 105), 15),
            new ThemePreset("电红",    Color.FromArgb(255, 31, 39),   Color.FromArgb(252, 146, 105), 15),
            new ThemePreset("数青",    Color.FromArgb(27, 205, 243),  Color.FromArgb(98, 176, 243),  15),
            new ThemePreset("暗橘",    Color.FromArgb(253, 88, 4),    Color.FromArgb(250, 176, 79),  15),
            new ThemePreset("酸光",    Color.FromArgb(229, 31, 255),  Color.FromArgb(252, 105, 221), 15),
            new ThemePreset("霓彩",    Color.FromArgb(79, 255, 31),   Color.FromArgb(105, 252, 127), 15),
            new ThemePreset("荧彩",    Color.FromArgb(55, 255, 31),   Color.FromArgb(105, 252, 126), 15),
            new ThemePreset("熔橘",    Color.FromArgb(254, 119, 55),  Color.FromArgb(252, 194, 129), 15),
            new ThemePreset("激青",    Color.FromArgb(31, 201, 255),  Color.FromArgb(105, 161, 252), 15),
            new ThemePreset("酸彩",    Color.FromArgb(31, 255, 178),  Color.FromArgb(105, 250, 252), 15),
            new ThemePreset("全光",    Color.FromArgb(97, 246, 75),   Color.FromArgb(145, 247, 175), 15),
            new ThemePreset("暗青",    Color.FromArgb(16, 216, 241),  Color.FromArgb(87, 180, 241),  15),
            new ThemePreset("脉橘",    Color.FromArgb(248, 145, 70),  Color.FromArgb(248, 220, 141), 15),
            new ThemePreset("激橘",    Color.FromArgb(255, 107, 31),  Color.FromArgb(252, 187, 105), 15),
            new ThemePreset("暗彩",    Color.FromArgb(208, 241, 16),  Color.FromArgb(185, 242, 87),  15),
            new ThemePreset("激光",    Color.FromArgb(255, 114, 31),  Color.FromArgb(252, 207, 105), 15),
            new ThemePreset("脉粉",    Color.FromArgb(252, 14, 145),  Color.FromArgb(250, 89, 138),  15),
            new ThemePreset("酸紫",    Color.FromArgb(203, 31, 255),  Color.FromArgb(252, 105, 237), 15),
            new ThemePreset("全青",    Color.FromArgb(76, 216, 249),  Color.FromArgb(147, 188, 249), 15),
            new ThemePreset("激彩",    Color.FromArgb(31, 177, 255),  Color.FromArgb(105, 169, 252), 15),
            new ThemePreset("电青",    Color.FromArgb(31, 221, 255),  Color.FromArgb(105, 192, 252), 15),
            new ThemePreset("幻青",    Color.FromArgb(31, 235, 255),  Color.FromArgb(105, 209, 252), 15),
            new ThemePreset("熔红",    Color.FromArgb(252, 50, 49),   Color.FromArgb(250, 174, 122), 15),
            new ThemePreset("电粉",    Color.FromArgb(255, 31, 153),  Color.FromArgb(252, 105, 144), 15),
            new ThemePreset("酸橘",    Color.FromArgb(255, 118, 31),  Color.FromArgb(252, 195, 105), 15),
            new ThemePreset("数蓝",    Color.FromArgb(66, 134, 249),  Color.FromArgb(144, 138, 249), 15),
            new ThemePreset("电光",    Color.FromArgb(242, 255, 31),  Color.FromArgb(186, 252, 105), 15),
            new ThemePreset("音紫",    Color.FromArgb(176, 50, 251),  Color.FromArgb(235, 123, 250), 15),
            new ThemePreset("音红",    Color.FromArgb(244, 54, 70),   Color.FromArgb(245, 143, 124), 15),
            new ThemePreset("数光",    Color.FromArgb(241, 40, 128),  Color.FromArgb(242, 110, 137), 15),
            new ThemePreset("音光",    Color.FromArgb(92, 253, 50),   Color.FromArgb(123, 251, 135), 15),
            new ThemePreset("数粉",    Color.FromArgb(253, 38, 136),  Color.FromArgb(251, 112, 147), 15),
            new ThemePreset("赛光",    Color.FromArgb(255, 102, 31),  Color.FromArgb(252, 212, 105), 15),
            new ThemePreset("脉彩",    Color.FromArgb(249, 67, 137),  Color.FromArgb(249, 138, 150), 15),
            new ThemePreset("幻彩",    Color.FromArgb(239, 255, 31),  Color.FromArgb(178, 252, 105), 15),
            new ThemePreset("熔绿",    Color.FromArgb(38, 253, 49),   Color.FromArgb(111, 251, 162), 15),
            new ThemePreset("全粉",    Color.FromArgb(247, 53, 161),  Color.FromArgb(247, 124, 166), 15),
            new ThemePreset("脉紫",    Color.FromArgb(192, 39, 249),  Color.FromArgb(248, 112, 238), 15),
            new ThemePreset("熔彩",    Color.FromArgb(210, 50, 252),  Color.FromArgb(250, 123, 245), 15),
            new ThemePreset("音蓝",    Color.FromArgb(19, 117, 241),  Color.FromArgb(90, 110, 241),  15),
            new ThemePreset("幻粉",    Color.FromArgb(255, 31, 142),  Color.FromArgb(252, 105, 137), 15),
            new ThemePreset("冰粉",    Color.FromArgb(252, 19, 128),  Color.FromArgb(250, 93, 111),  15),
            new ThemePreset("赛彩",    Color.FromArgb(213, 255, 31),  Color.FromArgb(167, 252, 105), 15),
            new ThemePreset("赛绿",    Color.FromArgb(38, 255, 31),   Color.FromArgb(105, 252, 142), 15),
            // 真透明：底和卡片内里整块抠掉，桌面直接透过来，只剩字、输入框和按钮
            new ThemePreset("真透明",  Color.FromArgb(247, 249, 252), Color.FromArgb(240, 244, 250), 11, true, true),
            // ---------------- 晨光浅调（清晨的淡彩，浅底配深字） ----------------
            new ThemePreset("晨曦",    Color.FromArgb(250, 214, 190), Color.FromArgb(252, 232, 214), 12),
            new ThemePreset("朝雾",    Color.FromArgb(222, 232, 238), Color.FromArgb(238, 244, 248), 12),
            new ThemePreset("破晓",    Color.FromArgb(246, 206, 170), Color.FromArgb(250, 224, 200), 12),
            new ThemePreset("薄雾粉",  Color.FromArgb(244, 222, 226), Color.FromArgb(250, 238, 240), 12),
            new ThemePreset("露白",    Color.FromArgb(240, 244, 240), Color.FromArgb(250, 252, 250), 12),
            new ThemePreset("晨蓝",    Color.FromArgb(208, 226, 240), Color.FromArgb(230, 240, 248), 12),
            new ThemePreset("日光黄",  Color.FromArgb(248, 236, 196), Color.FromArgb(252, 246, 224), 12),
            new ThemePreset("清晓青",  Color.FromArgb(212, 232, 228), Color.FromArgb(234, 244, 242), 12),
            new ThemePreset("晓山紫",  Color.FromArgb(226, 220, 236), Color.FromArgb(242, 238, 248), 12),
            new ThemePreset("淡橘",    Color.FromArgb(250, 226, 204), Color.FromArgb(252, 240, 228), 12),
            new ThemePreset("云棉",    Color.FromArgb(236, 238, 242), Color.FromArgb(248, 250, 252), 12),
            new ThemePreset("晨雾绿",  Color.FromArgb(222, 234, 222), Color.FromArgb(240, 246, 240), 12),
            new ThemePreset("暖沙",    Color.FromArgb(238, 226, 210), Color.FromArgb(248, 240, 230), 12),
            new ThemePreset("玫瑰晨",  Color.FromArgb(246, 224, 224), Color.FromArgb(252, 240, 240), 12),
            new ThemePreset("晴光",    Color.FromArgb(252, 240, 206), Color.FromArgb(254, 248, 232), 12),
            new ThemePreset("薄荷晨",  Color.FromArgb(216, 236, 228), Color.FromArgb(236, 246, 242), 12),
            new ThemePreset("淡堇",    Color.FromArgb(232, 226, 240), Color.FromArgb(246, 242, 252), 12),
            new ThemePreset("象牙晨",  Color.FromArgb(242, 236, 222), Color.FromArgb(250, 246, 238), 12),
            new ThemePreset("海盐",    Color.FromArgb(226, 238, 242), Color.FromArgb(244, 250, 252), 12),
            new ThemePreset("沙丘",    Color.FromArgb(234, 222, 204), Color.FromArgb(246, 238, 226), 12),
            new ThemePreset("淡珊瑚",  Color.FromArgb(250, 226, 216), Color.FromArgb(254, 242, 236), 12),
            new ThemePreset("晨雪",    Color.FromArgb(244, 246, 250), Color.FromArgb(252, 254, 255), 12),
            new ThemePreset("浅杏",    Color.FromArgb(248, 232, 212), Color.FromArgb(252, 244, 232), 12),
            new ThemePreset("云雾蓝",  Color.FromArgb(220, 230, 238), Color.FromArgb(240, 246, 250), 12),
            new ThemePreset("米白",    Color.FromArgb(244, 240, 232), Color.FromArgb(252, 250, 246), 12),
            // ---------------- 夜行微光（深色夜里的灯与星） ----------------
            new ThemePreset("夜航灯",  Color.FromArgb(24, 34, 56),    Color.FromArgb(56, 74, 104),   13),
            new ThemePreset("星屑",    Color.FromArgb(36, 40, 64),    Color.FromArgb(74, 80, 112),   13),
            new ThemePreset("月港",    Color.FromArgb(30, 42, 66),    Color.FromArgb(66, 80, 110),   13),
            new ThemePreset("深潜",    Color.FromArgb(18, 30, 44),    Color.FromArgb(52, 68, 86),    13),
            new ThemePreset("夜樱",    Color.FromArgb(58, 38, 58),    Color.FromArgb(96, 74, 96),    13),
            new ThemePreset("暗巷",    Color.FromArgb(38, 36, 44),    Color.FromArgb(78, 76, 88),    13),
            new ThemePreset("星夜蓝",  Color.FromArgb(26, 32, 72),    Color.FromArgb(62, 72, 120),   13),
            new ThemePreset("夜潮",    Color.FromArgb(22, 46, 60),    Color.FromArgb(58, 84, 100),   13),
            new ThemePreset("子夜紫",  Color.FromArgb(42, 32, 66),    Color.FromArgb(82, 72, 110),   13),
            new ThemePreset("微光青",  Color.FromArgb(28, 52, 56),    Color.FromArgb(64, 92, 96),    13),
            new ThemePreset("夜幕灰",  Color.FromArgb(40, 42, 48),    Color.FromArgb(82, 84, 92),    13),
            new ThemePreset("灯火",    Color.FromArgb(72, 50, 36),    Color.FromArgb(112, 86, 68),   13),
            new ThemePreset("夜澜",    Color.FromArgb(26, 40, 58),    Color.FromArgb(62, 78, 98),    13),
            new ThemePreset("幽蓝",    Color.FromArgb(20, 36, 72),    Color.FromArgb(56, 74, 116),   13),
            new ThemePreset("暗金",    Color.FromArgb(74, 62, 38),    Color.FromArgb(112, 98, 68),   13),
            new ThemePreset("夜雾",    Color.FromArgb(46, 50, 58),    Color.FromArgb(88, 92, 100),   13),
            new ThemePreset("星轨",    Color.FromArgb(34, 34, 58),    Color.FromArgb(72, 72, 102),   13),
            new ThemePreset("夜松",    Color.FromArgb(24, 44, 40),    Color.FromArgb(60, 82, 76),    13),
            new ThemePreset("深海灯",  Color.FromArgb(16, 40, 56),    Color.FromArgb(50, 76, 94),    13),
            new ThemePreset("夜昙",    Color.FromArgb(52, 40, 60),    Color.FromArgb(90, 78, 100),   13),
            new ThemePreset("暮夜",    Color.FromArgb(34, 38, 52),    Color.FromArgb(74, 78, 94),    13),
            new ThemePreset("冷夜",    Color.FromArgb(28, 38, 58),    Color.FromArgb(66, 78, 100),   13),
            new ThemePreset("夜光绿",  Color.FromArgb(30, 50, 44),    Color.FromArgb(68, 90, 82),    13),
            new ThemePreset("霓夜",    Color.FromArgb(48, 34, 68),    Color.FromArgb(88, 74, 112),   13),
            new ThemePreset("长夜",    Color.FromArgb(22, 24, 32),    Color.FromArgb(60, 64, 74),    13),
            // ---------------- 纸墨书香（宣纸、松烟、朱印） ----------------
            new ThemePreset("宣纸",    Color.FromArgb(240, 236, 226), Color.FromArgb(248, 246, 240), 14),
            new ThemePreset("松烟墨",  Color.FromArgb(44, 46, 50),    Color.FromArgb(78, 80, 86),    14),
            new ThemePreset("朱印",    Color.FromArgb(176, 56, 48),   Color.FromArgb(206, 92, 84),   14),
            new ThemePreset("淡墨",    Color.FromArgb(120, 124, 130), Color.FromArgb(160, 164, 170), 14),
            new ThemePreset("竹纸",    Color.FromArgb(230, 226, 208), Color.FromArgb(242, 240, 228), 14),
            new ThemePreset("砚青",    Color.FromArgb(58, 72, 84),    Color.FromArgb(96, 112, 124),  14),
            new ThemePreset("藤黄笺",  Color.FromArgb(222, 182, 64),  Color.FromArgb(240, 206, 110), 14),
            new ThemePreset("花青",    Color.FromArgb(46, 88, 140),   Color.FromArgb(88, 134, 186),  14),
            new ThemePreset("胭脂印",  Color.FromArgb(198, 96, 96),   Color.FromArgb(224, 140, 140), 14),
            new ThemePreset("茶烟",    Color.FromArgb(146, 124, 96),  Color.FromArgb(180, 162, 138), 14),
            new ThemePreset("墨绿笺",  Color.FromArgb(56, 74, 62),    Color.FromArgb(96, 116, 102),  14),
            new ThemePreset("雪笺",    Color.FromArgb(246, 244, 238), Color.FromArgb(252, 250, 246), 14),
            new ThemePreset("赭墨",    Color.FromArgb(140, 96, 72),   Color.FromArgb(176, 136, 112), 14),
            new ThemePreset("青黛",    Color.FromArgb(66, 88, 110),   Color.FromArgb(104, 128, 150), 14),
            new ThemePreset("檀笺",    Color.FromArgb(176, 140, 108), Color.FromArgb(204, 176, 150), 14),
            new ThemePreset("玄墨",    Color.FromArgb(38, 40, 44),    Color.FromArgb(74, 76, 82),    14),
            new ThemePreset("灯下黄",  Color.FromArgb(232, 206, 150), Color.FromArgb(246, 226, 186), 14),
            new ThemePreset("石绿釉",  Color.FromArgb(96, 142, 116),  Color.FromArgb(140, 180, 156), 14),
            new ThemePreset("朱丝",    Color.FromArgb(200, 72, 64),   Color.FromArgb(226, 116, 108), 14),
            new ThemePreset("云母白",  Color.FromArgb(238, 238, 234), Color.FromArgb(250, 250, 248), 14),
            new ThemePreset("墨紫",    Color.FromArgb(74, 58, 80),    Color.FromArgb(112, 96, 118),  14),
            new ThemePreset("松花笺",  Color.FromArgb(216, 214, 168), Color.FromArgb(236, 234, 200), 14),
            new ThemePreset("焦墨",    Color.FromArgb(30, 30, 34),    Color.FromArgb(68, 68, 74),    14),
            new ThemePreset("米黄纸",  Color.FromArgb(236, 226, 200), Color.FromArgb(246, 240, 222), 14),
            new ThemePreset("青金",    Color.FromArgb(44, 66, 120),   Color.FromArgb(86, 110, 166),  14),
            // ---------------- 赛博幻彩（电光、全息、荧光） ----------------
            new ThemePreset("霓虹紫电",Color.FromArgb(128, 52, 220),  Color.FromArgb(180, 110, 250), 15),
            new ThemePreset("电子蓝",  Color.FromArgb(28, 140, 255),  Color.FromArgb(96, 186, 255),  15),
            new ThemePreset("激光玫",  Color.FromArgb(255, 52, 140),  Color.FromArgb(255, 124, 186), 15),
            new ThemePreset("酸性绿",  Color.FromArgb(120, 255, 80),  Color.FromArgb(176, 255, 140), 15),
            new ThemePreset("幻彩紫",  Color.FromArgb(168, 88, 240),  Color.FromArgb(206, 146, 250), 15),
            new ThemePreset("数据青",  Color.FromArgb(0, 210, 200),   Color.FromArgb(78, 240, 232),  15),
            new ThemePreset("电压橙",  Color.FromArgb(255, 120, 20),  Color.FromArgb(255, 170, 90),  15),
            new ThemePreset("全息蓝",  Color.FromArgb(72, 96, 255),   Color.FromArgb(130, 150, 255), 15),
            new ThemePreset("荧光洋红",Color.FromArgb(255, 0, 200),   Color.FromArgb(255, 96, 226),  15),
            new ThemePreset("银翼",    Color.FromArgb(188, 196, 210), Color.FromArgb(216, 222, 232), 15),
            new ThemePreset("暗网紫",  Color.FromArgb(72, 32, 120),   Color.FromArgb(120, 74, 168),  15),
            new ThemePreset("电紫青",  Color.FromArgb(60, 110, 230),  Color.FromArgb(112, 158, 246), 15),
            new ThemePreset("脉冲黄",  Color.FromArgb(255, 214, 40),  Color.FromArgb(255, 232, 130), 15),
            new ThemePreset("深海电光",Color.FromArgb(20, 90, 160),   Color.FromArgb(70, 140, 200),  15),
            new ThemePreset("霓虹青绿",Color.FromArgb(0, 255, 190),   Color.FromArgb(110, 255, 224), 15),
            new ThemePreset("熔岩橙红",Color.FromArgb(255, 70, 40),   Color.FromArgb(255, 130, 110), 15),
            new ThemePreset("星舰蓝",  Color.FromArgb(44, 74, 150),   Color.FromArgb(96, 126, 200),  15),
            new ThemePreset("幻紫粉",  Color.FromArgb(200, 80, 220),  Color.FromArgb(230, 140, 240), 15),
            new ThemePreset("极光薄荷",Color.FromArgb(40, 220, 150),  Color.FromArgb(120, 240, 196), 15),
            new ThemePreset("电子紫",  Color.FromArgb(110, 60, 200),  Color.FromArgb(162, 116, 240), 15),
            new ThemePreset("冰蓝电",  Color.FromArgb(150, 220, 255), Color.FromArgb(196, 238, 255), 15),
            new ThemePreset("黑曜霓虹",Color.FromArgb(38, 34, 52),    Color.FromArgb(84, 76, 104),   15),
            new ThemePreset("酸橙电",  Color.FromArgb(190, 255, 60),  Color.FromArgb(220, 255, 140), 15),
            new ThemePreset("音波蓝紫",Color.FromArgb(90, 80, 240),   Color.FromArgb(148, 140, 250), 15),
            new ThemePreset("赛博红",    Color.FromArgb(235, 40, 80),   Color.FromArgb(255, 110, 140), 15)
        };

        public static void SetAccent(Color c)
        {
            Accent1Raw = c;
            Accent2Raw = Gfx.Shift(c, 26f, 0.05f);
            Motion.Reset();
        }
        /// <summary>相对亮度（WCAG，已做 sRGB 线性化）。</summary>
        public static double Lum(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            r = r <= 0.03928 ? r / 12.92 : Math.Pow((r + 0.055) / 1.055, 2.4);
            g = g <= 0.03928 ? g / 12.92 : Math.Pow((g + 0.055) / 1.055, 2.4);
            b = b <= 0.03928 ? b / 12.92 : Math.Pow((b + 0.055) / 1.055, 2.4);
            return 0.2126 * r + 0.7152 * g + 0.0722 * b;
        }

        /// <summary>白/深两种文字里挑对比度更高的那个（深金、亮黄这类中间色不再硬压白字）。</summary>
        public static Color InkOn(Color bg)
        {
            double L = Lum(bg);
            double white = 1.05 / (L + 0.05);
            Color dark = Color.FromArgb(46, 38, 54);
            double darkC = (L + 0.05) / (Lum(dark) + 0.05);
            return white >= darkC ? Color.White : dark;
        }

        /// <summary>主色当底时的文字色：浅底配深字，深底配白字。用原始色判断，动效摆动时字色不闪。</summary>
        public static Color OnAccent()
        {
            return InkOn(Gfx.Mix(Accent1Raw, Accent2Raw, 0.5f));
        }
        public static readonly Color Text = Color.FromArgb(30, 34, 44);
        public static readonly Color SubText = Color.FromArgb(126, 137, 156);
        public static readonly Color Line = Color.FromArgb(233, 237, 245);
        public static readonly Color FieldBg = Color.FromArgb(243, 246, 252);
        public static readonly Color FieldLine = Color.FromArgb(228, 234, 245);
        public static readonly Color Green = Color.FromArgb(36, 178, 112);
        public static readonly Color Orange = Color.FromArgb(240, 150, 40);
        public static readonly Color Blue = Color.FromArgb(70, 120, 220);
        public static readonly Color Red = Color.FromArgb(228, 84, 84);
        public static readonly Color Gray = Color.FromArgb(140, 150, 168);

        public static readonly Font Title = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold);
        public static readonly Font Subtle = new Font("Microsoft YaHei UI", 8.25f);
        public static readonly Font Body = new Font("Microsoft YaHei UI", 9.25f);
        public static readonly Font BodyBold = new Font("Microsoft YaHei UI", 9.25f, FontStyle.Bold);
        public static readonly Font Btn = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        public static readonly Font CardTitle = new Font("Microsoft YaHei UI", 8.75f, FontStyle.Bold);
        public static readonly Font Log = new Font("Consolas", 8.25f);

        public static readonly Font MiniCount = new Font("Microsoft YaHei UI", 15.5f, FontStyle.Bold);
        public static readonly Font MiniUnit = new Font("Microsoft YaHei UI", 8.25f);
        public static readonly Font MiniState = new Font("Microsoft YaHei UI", 8.5f);
        public static readonly Font MiniTime = new Font("Consolas", 8.5f);
        public static readonly Font Hex = new Font("Consolas", 10.5f, FontStyle.Bold);

        // ---- 主窗放大版字体（主窗整体 1.15 倍，主题馆和小窗保持原尺寸）----
        public static readonly Font TitleZ = Big(Title, Zoom.K);
        public static readonly Font SubtleZ = Big(Subtle, Zoom.K);
        public static readonly Font BodyZ = Big(Body, Zoom.K);
        public static readonly Font BodyBoldZ = Big(BodyBold, Zoom.K);
        public static readonly Font BtnZ = Big(Btn, Zoom.K);
        public static readonly Font CardTitleZ = Big(CardTitle, Zoom.K);
        public static readonly Font LogZ = Big(Log, Zoom.K);

        private static Font Big(Font f, float k)
        {
            return new Font(f.FontFamily, f.Size * k, f.Style);
        }
    }

    /// <summary>主窗统一缩放：所有布局常量都过一遍，改一个数就能整体放大缩小。</summary>
    internal static class Zoom
    {
        public const float K = 1.15f;
        public static int S(int v) { return (int)Math.Round(v * K); }
        public static float S(float v) { return v * K; }
    }

    // ======================= 动态主题 =======================

    /// <summary>
    /// 动态主题：在用户选定的主色上叠一层随时间缓慢变化的色相 / 明度漂移。
    /// 只动色相和很小的明度幅度（±0.05），保证按钮与标题的文字对比不会突然翻转。
    /// </summary>
    internal static class Motion
    {
        public const int Count = 8;
        public static readonly string[] Names = { "流光", "呼吸", "极光", "脉动", "交替", "雨雾", "太阳", "雨" };
        /// <summary>雨量档位：0 毛毛雨 / 1 小雨 / 2 中雨 / 3 大雨。</summary>
        public static int RainLevel = 2;
        public static readonly string[] RainNames = { "毛毛雨", "小雨", "中雨", "大雨" };
        /// <summary>各档雨滴数、长度、速度、浓度、粗细、风斜系数。</summary>
        public static readonly int[] RainDrops = { 72, 150, 240, 384 };
        public static readonly float[] RainLen = { 0.44f, 0.7f, 1f, 1.42f };
        public static readonly float[] RainSpeed = { 0.6f, 0.82f, 1f, 1.32f };
        public static readonly float[] RainAlpha = { 0.5f, 0.8f, 1.05f, 1.32f };
        public static readonly float[] RainWidth = { 0.9f, 1.08f, 1.35f, 1.75f };
        public static readonly float[] RainSlant = { 0.14f, 0.18f, 0.23f, 0.3f };
        public static readonly string[] Tips =
        {
            "两色沿色相环慢慢来回",
            "明度与饱和度轻轻起伏",
            "两色反向摆动，交出新色",
            "收得紧、放得开的心跳节拍",
            "在三个邻近色位间换气",
            "压灰压暗，潮气慢慢漫上来",
            "暖调提亮，云影忽明忽暗",
            "落到凸起就停"
        };
        static readonly float[] Period = { 20f, 4.6f, 11f, 2.8f, 14f, 37f, 13f, 9f };

        /// <summary>位掩码：bit i 对应 Names[i]，几种可以任意叠加。</summary>
        public static int Mask;

        public static bool On(int i) { return (Mask & (1 << i)) != 0; }

        public static void Set(int i, bool on)
        {
            int bit = 1 << i;
            if (on) Mask |= bit; else Mask &= ~bit;
        }

        public static int ActiveCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < Count; i++) if ((Mask & (1 << i)) != 0) c++;
                return c;
            }
        }

        /// <summary>状态条上的短说明：关 / 单个名字 / 「N 种」。</summary>
        public static string Describe()
        {
            int n = ActiveCount;
            if (n == 0) return "关";
            if (n == 1)
            {
                for (int i = 0; i < Count; i++)
                    if (On(i)) return i == 7 ? Names[i] + " · " + RainNames[RainLevel] : Names[i];
            }
            return n + " 种";
        }

        /// <summary>日志里用：把选中的几种按「A + B」列出来。</summary>
        public static string DescribeLong()
        {
            if (Mask == 0) return "已关闭";
            string s = "";
            for (int i = 0; i < Count; i++)
            {
                if (!On(i)) continue;
                string nm = i == 7 ? Names[i] + "（" + RainNames[RainLevel] + "）" : Names[i];
                s += (s.Length > 0 ? " + " : "") + nm;
            }
            return s;
        }

        /// <summary>太阳强度 0..1（没开太阳就是 0），背景光斑按它偏暖、变亮。</summary>
        public static float Warm { get; private set; }
        /// <summary>雾浓度 0..1（没开雨雾就是 0），背景光斑按它变灰、变淡。</summary>
        public static float Mist { get; private set; }
        /// <summary>光斑慢速游走的相位 0..1，让阳光/雾团不是原地呼吸。</summary>
        public static float SunPhase { get; private set; }
        /// <summary>雨势 0..1（没开雨就是 0），雨丝的密度和透明度都按它走。</summary>
        public static float Rain { get; private set; }
        /// <summary>风：-1 全向左、0 无风、1 全向右，用户在面板里调。</summary>
        public static float Wind;
        /// <summary>这一帧真正吹的风：基础风 + 随机阵风，雨、雾、水汽都按它偏。</summary>
        public static float WindNow { get; private set; }
        /// <summary>这一帧风的竖直分量：正=往下压（下沉风），负=往上抽（上升风）；无风时恒为 0。</summary>
        public static float WindYNow { get; private set; }
        /// <summary>动效已经跑了多久（秒），雨丝位置靠它算，不需要自己存状态。</summary>
        public static float Time { get { return _t; } }

        static float _t;
        static Color _c1, _c2;
        static bool _seeded;

        // ── 阵风：横 / 竖两个独立通道，各自一段一段地抽，互不同步 ──
        static float _wxVal, _wxTgt, _wxT;
        static float _wyVal, _wyTgt, _wyT;
        static readonly Random _windRnd = new Random(20261214);

        /// <summary>
        /// 抽一段风：时长 1.7~6.8 秒，三成的概率是“几乎停了”的静风，其余从轻吹到大风随机；
        /// 用平滑跟随（约 0.9 秒响应）推上去再松下来，所以听着是“吹一阵、停一停”，不是匀速摆。
        /// </summary>
        static void Gust(float dt, ref float val, ref float tgt, ref float t, float maxAmp, float minDur, float maxDur)
        {
            float step = Math.Max(0f, Math.Min(0.6f, dt));
            t -= step;
            if (t <= 0f)
            {
                t = minDur + (float)_windRnd.NextDouble() * (maxDur - minDur);
                double r = _windRnd.NextDouble();
                float amp = r < 0.30
                    ? (float)(0.02 + _windRnd.NextDouble() * 0.10)      // 静风：几乎不吹
                    : (float)(0.22 + _windRnd.NextDouble() * 0.78);     // 一阵真正的风
                amp *= maxAmp;

                int prev = tgt < -0.02f ? -1 : 1;
                bool flip = _windRnd.NextDouble() < 0.32;               // 偶尔掉头
                int dir = flip ? -prev : prev;
                // 大风同时掉头会很假：先把这阵压小，等风弱下去再翻向另一边
                if (flip && amp > maxAmp * 0.45f) amp *= 0.35f;
                tgt = dir * amp;
            }
            float k = Math.Min(1f, step / 0.9f);                        // 推起来 / 松下去都慢慢来
            val += (tgt - val) * k;
        }

        public static Color C1 { get { Seed(); return _c1; } }
        public static Color C2 { get { Seed(); return _c2; } }

        static void Seed()
        {
            if (_seeded) return;
            _seeded = true;
            _c1 = Theme.Accent1Raw;
            _c2 = Theme.Accent2Raw;
        }

        /// <summary>换色后立刻把当前帧对齐到新色，避免残留上一套颜色的帧。</summary>
        public static void Reset()
        {
            _seeded = true;
            _c1 = Theme.Accent1Raw;
            _c2 = Theme.Accent2Raw;
            Warm = 0f;
            Mist = 0f;
            Rain = 0f;
            WindNow = Wind;
            WindYNow = 0f;
            _wxVal = 0f; _wxTgt = 0f; _wxT = 0f;
            _wyVal = 0f; _wyTgt = 0f; _wyT = 0f;
        }

        static float Ph(int i) { return (float)(_t / Period[i] * Math.PI * 2.0); }

        static float Clamp(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }

        public static void Tick(float dt)
        {
            Seed();
            if (Mask == 0) { Reset(); return; }

            _t += Math.Max(0f, Math.Min(0.5f, dt));
            SunPhase = (float)((_t / 26.0) % 1.0);

            // 风量由杠杆给（0..1），真正这一下有多猛、往哪边、吹多久，全是随机抽的：
            // 一段一段地吹——推起来、维持、松下去，中间常夹着“停一停”的静风，不是匀速来回摆
            float mag = Math.Abs(Wind);
            Gust(dt, ref _wxVal, ref _wxTgt, ref _wxT, 1.00f, 1.7f, 6.8f);
            Gust(dt, ref _wyVal, ref _wyTgt, ref _wyT, 0.85f, 1.2f, 5.2f);
            float tremor = 1f + 0.09f * (float)Math.Sin(_t * 3.7f) + 0.05f * (float)Math.Sin(_t * 8.3f + 1.1f);
            WindNow = Clamp(mag * _wxVal * tremor, -1f, 1f);
            WindYNow = Clamp(mag * _wyVal * tremor, -0.9f, 0.9f);

            Color b1 = Theme.Accent1Raw, b2 = Theme.Accent2Raw;

            float h1 = 0f, h2 = 0f, s1 = 1f, s2 = 1f, l1 = 0f, l2 = 0f;
            float warm = 0f, mist = 0f, rain = 0f;

            // 1 流光：两色一起沿色相环来回，双频叠加，不像机械正弦
            if (On(0))
            {
                float p = Ph(0);
                float a = 17f * (float)Math.Sin(p) + 4.5f * (float)Math.Sin(p * 2.7 + 1.3);
                h1 += a; h2 += a;
                float sb = 1f + 0.045f * (float)Math.Sin(p * 1.9 + 0.7);
                s1 *= sb; s2 *= sb;
            }

            // 2 呼吸：色相不动，明度与饱和度轻轻起伏
            if (On(1))
            {
                float p = Ph(1);
                float b = 0.78f * (float)Math.Sin(p) + 0.22f * (float)Math.Sin(p * 2.3 + 0.9);
                s1 *= 1f + 0.10f * b; s2 *= 1f + 0.10f * b;
                l1 += 0.042f * b; l2 += 0.042f * b;
            }

            // 3 极光：两色朝相反方向摆动，交叠时浮出第三种中间色
            if (On(2))
            {
                float p = Ph(2);
                h1 += 19f * (float)Math.Sin(p);
                h2 -= 19f * (float)Math.Sin(p + 0.7f);
                s1 *= 1f + 0.12f * (float)Math.Sin(p * 1.6f);
                s2 *= 1f - 0.10f * (float)Math.Sin(p * 1.2f);
                l1 += 0.02f * (float)Math.Sin(p * 1.1f);
                l2 -= 0.02f * (float)Math.Sin(p * 0.9f);
            }

            // 4 脉动：收得很紧再放开的节拍
            if (On(3))
            {
                float p = Ph(3);
                float raw = 0.5f + 0.5f * (float)Math.Sin(p);
                float v = raw * raw * raw;
                l1 += 0.055f * v - 0.018f; l2 += 0.055f * v - 0.018f;
                s1 *= 1f + 0.20f * v; s2 *= 1f + 0.20f * v;
            }

            // 5 交替：三段缓动，在邻近色位之间换气
            if (On(4))
            {
                float seg = _t / Period[4] * 3f;
                int k = (int)Math.Floor(seg) % 3;
                float f = seg - (float)Math.Floor(seg);
                f = f * f * (3f - 2f * f);
                float from = k == 0 ? -19f : (k == 1 ? 0f : 19f);
                float to = k == 0 ? 0f : (k == 1 ? 19f : -19f);
                float sw = from + (to - from) * f;
                h1 += sw; h2 += sw;
                l1 += 0.03f * (float)Math.Sin(seg * Math.PI);
                l2 += 0.03f * (float)Math.Sin(seg * Math.PI);
            }

            // 6 雨雾：饱和压低、整体压暗、色相微微偏冷，再加一段很轻的湿气抖动
            if (On(5))
            {
                float p = Ph(5);
                float m = 0.55f + 0.45f * (float)Math.Sin(p);          // 0.10 ~ 1.00，缓慢起伏
                mist = m;
                float sm = 1f - 0.30f * m;
                s1 *= sm; s2 *= sm;
                l1 -= 0.030f * m; l2 -= 0.030f * m;
                h1 -= 7f * m; h2 -= 7f * m;
                l1 += 0.012f * (float)Math.Sin(p * 3.1 + 0.6);
                l2 += 0.012f * (float)Math.Sin(p * 2.3 + 1.7);
            }

            // 7 太阳：暖色偏移 + 提亮，云影是两个周期拍出来的，忽明忽暗更自然
            if (On(6))
            {
                float p = Ph(6);
                float cloud = 0.5f + 0.5f * (float)Math.Sin(p);
                float cloud2 = 0.5f + 0.5f * (float)Math.Sin(p * 0.62f + 2.1f);
                float w = 0.62f * cloud + 0.38f * cloud2;
                warm = w;
                h1 += 9f * w; h2 += 9f * w;
                s1 *= 1f + 0.10f * w; s2 *= 1f + 0.10f * w;
                l1 += 0.030f + 0.030f * w - 0.018f * (1f - w);
                l2 += 0.030f + 0.030f * w - 0.018f * (1f - w);
            }

            // 8 雨：真正下起来，除了压冷压暗，还会让窗里落下雨丝（见 DrawRain）
            if (On(7))
            {
                float p = Ph(7);
                float g = 0.86f + 0.14f * (float)Math.Sin(p * 1.7);     // 一阵大一阵小
                float st = (0.34f + 0.22f * RainLevel) * g;             // 毛/小/中/大 的雨势
                rain = st;
                h1 -= 6f * st; h2 -= 6f * st;
                s1 *= 1f - 0.18f * st; s2 *= 1f - 0.18f * st;
                l1 -= 0.026f * st; l2 -= 0.026f * st;
            }

            // 叠加完统一收一收，别把按钮/标题的文字对比拉崩
            h1 = Clamp(h1, -38f, 38f); h2 = Clamp(h2, -38f, 38f);
            s1 = Clamp(s1, 0.55f, 1.45f); s2 = Clamp(s2, 0.55f, 1.45f);
            l1 = Clamp(l1, -0.10f, 0.065f); l2 = Clamp(l2, -0.10f, 0.065f);

            _c1 = Gfx.Tune(b1, h1, s1, l1);
            _c2 = Gfx.Tune(b2, h2, s2, l2);
            Warm = warm;
            Mist = mist;
            Rain = rain;
        }
    }

    // ======================= 自定义控件 =======================

    /// <summary>圆角扁平按钮，支持悬停/按下/禁用三种状态。</summary>
    internal sealed class FlatButton : Control
    {
        private bool _hot, _down;

        public int Radius = 10;
        public Color Fill1 = Color.White;
        public Color Fill2 = Color.White;
        public Color BorderColor = Color.Empty;
        public Color TextColor = Theme.Text;
        public bool Bold = true;
        /// <summary>主色按钮：填充和字色每帧都跟着动态主题走。</summary>
        public bool Accent;

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Font = Theme.Btn;
        }

        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);

            Color c1 = Accent ? Theme.Accent1 : Fill1;
            Color c2 = Accent ? Theme.Accent2 : Fill2;
            Color tc = Accent ? Theme.OnAccent() : TextColor;
            if (!Enabled)
            {
                c1 = Gfx.Mix(c1, Color.FromArgb(248, 249, 252), 0.75f);
                c2 = Gfx.Mix(c2, Color.FromArgb(240, 242, 247), 0.75f);
                tc = Color.FromArgb(170, 178, 192);
            }
            else if (_down)
            {
                c1 = Gfx.Mix(c1, Color.Black, 0.10f);
                c2 = Gfx.Mix(c2, Color.Black, 0.10f);
            }
            else if (_hot)
            {
                c1 = Gfx.Mix(c1, Color.White, 0.10f);
                c2 = Gfx.Mix(c2, Color.White, 0.06f);
            }

            using (GraphicsPath p = Gfx.Round(r, Radius))
            using (LinearGradientBrush b = new LinearGradientBrush(
                new RectangleF(0, 0, Math.Max(2, Width), Math.Max(2, Height)), c1, c2, 90f))
                g.FillPath(b, p);

            // 玻璃主题：主色按钮自己发一层光，不然半透明在浅底上会糊成一片
            if (Accent && Theme.Glass)
            {
                Color lit = Gfx.Mix(Color.White, Theme.Accent1Raw, 0.45f);
                for (int k = 0; k < 3; k++)
                {
                    float grow = 2f + k * 2.6f;
                    using (GraphicsPath gp = Gfx.Round(new RectangleF(r.X - grow, r.Y - grow,
                               r.Width + grow * 2, r.Height + grow * 2), Radius + grow))
                    using (Pen pen = new Pen(Color.FromArgb(20 - k * 5, lit), 2.4f))
                        g.DrawPath(pen, gp);
                }
                using (GraphicsPath p = Gfx.Round(r, Radius))
                {
                    GraphicsState gs = g.Save();
                    g.SetClip(p);
                    using (LinearGradientBrush sh = new LinearGradientBrush(
                        new RectangleF(0, 0, Math.Max(2, Width), Math.Max(3, Height * 0.62f)),
                        Color.FromArgb(64, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                        g.FillRectangle(sh, 0, 0, Width, Height * 0.62f);
                    g.Restore(gs);
                }
                using (GraphicsPath p = Gfx.Round(r, Radius))
                    Fog.Draw(g, r, Radius, 2.6f, 0.7f);
                using (GraphicsPath p = Gfx.Round(r, Radius))
                using (Pen pen = new Pen(Color.FromArgb(150, 255, 255, 255), 1f))
                    g.DrawPath(pen, p);
            }

            if (BorderColor != Color.Empty)
            {
                using (GraphicsPath p = Gfx.Round(r, Radius))
                using (Pen pen = new Pen(BorderColor, 1f))
                    g.DrawPath(pen, p);
            }

            TextRenderer.DrawText(g, Text, Bold ? Theme.Btn : Theme.Body, ClientRectangle, tc,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>数字输入框：自己画底，没有系统那对丑陋的上下箭头。</summary>
    internal sealed class NumBox : TextBox
    {
        public decimal Min = 0m, Max = 100m;
        private decimal _step = 1m;
        private int _decimals;
        private decimal _value;

        public int Decimals
        {
            get { return _decimals; }
            set
            {
                _decimals = value;
                _step = value > 0 ? 0.1m : 1m;
                SyncText();
            }
        }

        public decimal Value
        {
            get { return _value; }
            set
            {
                decimal v = value;
                if (v < Min) v = Min;
                if (v > Max) v = Max;
                _value = v;
                SyncText();
            }
        }

        public NumBox()
        {
            BorderStyle = BorderStyle.None;
            BackColor = Theme.FieldBg;
            ForeColor = Theme.Text;
            Font = Theme.BodyBold;
            TextAlign = HorizontalAlignment.Center;
        }

        private void SyncText()
        {
            string s = _value.ToString("F" + _decimals);
            if (Text != s) Text = s;
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            char c = e.KeyChar;
            if (char.IsControl(c)) return;
            bool ok = char.IsDigit(c) || (_decimals > 0 && (c == '.' || c == ','));
            if (!ok) e.Handled = true;
            base.OnKeyPress(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up) { Value = _value + _step; e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { Value = _value - _step; e.Handled = true; }
            else if (e.KeyCode == Keys.Enter) { Commit(); SelectAll(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!Focused) { base.OnMouseWheel(e); return; }
            Value = _value + (e.Delta > 0 ? _step : -_step);
        }

        protected override void OnLeave(EventArgs e)
        {
            Commit();
            base.OnLeave(e);
        }

        internal void Commit()
        {
            decimal v;
            if (decimal.TryParse(Text.Replace(",", "."), out v)) Value = v;
            else SyncText();
        }
    }

    // ======================= 真的雾 =======================
    // 玻璃主题下才起雾：几团不同大小、不同漂移速度的水汽叠在一起，
    // 边缘用径向渐变化开、底边沉一层、四边再挂一圈凝露，
    // 所以看上去是厚薄不均、在慢慢流动的雾，不是一层均匀的白纱。

    internal static class Fog
    {
        static readonly DateTime T0 = DateTime.Now;

        /// <summary>雾自己的时间轴：不动效主题时雾也照样慢慢飘。</summary>
        public static float Time { get { return (float)(DateTime.Now - T0).TotalSeconds; } }

        /// <summary>起雾强度：玻璃本身有雾，再开「雨雾」就更浓；真透明里不铺常驻雾，只画你亲手开的「雨雾」。</summary>
        public static float Strength
        {
            get
            {
                if (Theme.ClearGlass) return Motion.Mist;     // 真透明：只认「雨雾」这一档，不常驻
                return Theme.Glass ? 0.74f + 0.26f * Motion.Mist : 0f;
            }
        }

        /// <summary>8×8 有序抖动阈值：真透明里靠它把半透的雾化成细点，看着是雾又不糊住桌面。</summary>
        static readonly int[] Bayer = {
             0, 32,  8, 40,  2, 34, 10, 42,
            48, 16, 56, 24, 50, 18, 58, 26,
            12, 44,  4, 36, 14, 46,  6, 38,
            60, 28, 52, 20, 62, 30, 54, 22,
             3, 35, 11, 43,  1, 33,  9, 41,
            51, 19, 59, 27, 49, 17, 57, 25,
            15, 47,  7, 39, 13, 45,  5, 37,
            63, 31, 55, 23, 61, 29, 53, 21
        };

        /// <summary>
        /// 真透明专用的雾：先把雾画到半尺寸的透明位图上，再按有序抖动把 alpha 阈值化成
        /// 「留白点 / 打回抠图键色」，最后原样放大贴回去。
        /// 这样每一处都只留了一部分像素，看上去是飘着的薄雾，桌面照样从缝里透出来。
        /// </summary>
        public static void DrawClear(Graphics g, int w, int h)
        {
            if (Strength <= 0.01f || w < 16 || h < 16) return;
            int dw = Math.Max(8, w / 2), dh = Math.Max(8, h / 2);
            int keyArgb = Theme.ClearKey.ToArgb();
            int mistArgb = Color.FromArgb(255, 250, 252, 255).ToArgb();

            using (Bitmap bmp = new Bitmap(dw, dh, PixelFormat.Format32bppArgb))
            {
                using (Graphics bg = Graphics.FromImage(bmp))
                {
                    bg.SmoothingMode = SmoothingMode.AntiAlias;
                    // 底用纯黑并成不透明图：雾是白的，画上去的亮度就等于“雾有多浓”，
                    // 比读 alpha 可靠（GDI+ 往全透明图上叠，alpha 会被抹成 255）
                    bg.Clear(Color.Black);
                    using (GraphicsPath p = new GraphicsPath())
                    {
                        p.AddRectangle(new RectangleF(0, 0, dw, dh));
                        Draw(bg, new RectangleF(0, 0, dw, dh), p, 0.43f, 1f);
                    }
                }

                Rectangle rc = new Rectangle(0, 0, dw, dh);
                BitmapData bd = bmp.LockBits(rc, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                try
                {
                    int[] buf = new int[dw * dh];
                    System.Runtime.InteropServices.Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
                    for (int y = 0; y < dh; y++)
                    {
                        int row = y * dw;
                        int by8 = (y & 7) << 3;
                        for (int x = 0; x < dw; x++)
                        {
                            int px32 = buf[row + x];
                            int r = (px32 >> 16) & 0xFF, gg = (px32 >> 8) & 0xFF, bb = px32 & 0xFF;
                            int a = (r * 30 + gg * 59 + bb * 11) / 100;   // 亮度当浓度
                            if (a <= 2) { buf[row + x] = keyArgb; continue; }
                            if (a > 205) a = 205;                   // 最浓也留缝，桌面别被糊死
                            if (a > Bayer[by8 + (x & 7)]) buf[row + x] = mistArgb;
                            else buf[row + x] = keyArgb;
                        }
                    }
                    System.Runtime.InteropServices.Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
                }
                finally { bmp.UnlockBits(bd); }

                InterpolationMode om = g.InterpolationMode;
                PixelOffsetMode op = g.PixelOffsetMode;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(bmp, new Rectangle(0, 0, w, h));
                g.InterpolationMode = om;
                g.PixelOffsetMode = op;
            }
        }

        public static void Draw(Graphics g, RectangleF area, float round, float seed, float mul)
        {
            using (GraphicsPath p = Gfx.Round(area, round)) Draw(g, area, p, seed, mul);
        }

        public static void Draw(Graphics g, RectangleF area, GraphicsPath clip, float seed, float mul)
        {
            float st = Strength * mul;
            if (st <= 0.01f || area.Width < 6 || area.Height < 6) return;

            float t = Time, w = area.Width, h = area.Height;
            float aw = Math.Abs(Motion.WindNow);          // 0 = 无风：雾只在原地呼吸，不被吹着走
            float ay = Math.Abs(Motion.WindYNow);         // 竖直那半：上升风把雾往上提，下沉风往下压
            GraphicsState gs = g.Save();
            g.SetClip(clip, CombineMode.Intersect);

            // 1) 整片薄霾：空气是湿的，白里带一点冷灰
            using (LinearGradientBrush haze = new LinearGradientBrush(
                new RectangleF(area.X, area.Y, w, Math.Max(2f, h)),
                Color.FromArgb(Math.Min(255, (int)(48 * st)), 226, 235, 247),
                Color.FromArgb(Math.Min(255, (int)(58 * st)), 214, 225, 241), 90f))
                g.FillRectangle(haze, area);

            // 2) 三条雾带横着走：看得见厚的地方、也看得见透的地方，才像真雾
            for (int b = 0; b < 3; b++)
            {
                float sp = (0.115f + 0.045f * b) * (1f + 0.9f * Motion.WindNow)
                           * (1f + 0.22f * (float)Math.Sin(t * 0.7f + b * 2.1f));   // 每条雾带的快慢也各不一样
                float ph = seed * (1.35f + b * 0.9f);
                // 横向走多远只看风：无风就只剩一点点原地晃，绝不横着飘
                float shift = (0.05f + 0.35f * aw) * (float)Math.Sin(t * sp + ph) + 0.30f * Motion.WindNow;
                // 竖直方向也吃风：雾带被往上抽/往下压，纵向还有自己的慢起伏
                float vshift = (0.03f + 0.22f * ay) * (float)Math.Sin(t * sp * 0.71f + ph * 1.3f)
                               + 0.18f * Motion.WindYNow;
                float cy = area.Y + h * (0.28f + 0.23f * b + 0.06f * (float)Math.Sin(t * sp * 0.83f + ph) + vshift * 0.42f);
                Bank(g, area, cy, shift, w * (0.30f - 0.025f * b), h * (0.20f + 0.025f * b),
                     (int)((175 + 11 * b) * st), b + 1);
            }

            // 3) 几缕零散的水汽：让雾带边缘不那么规整
            for (int k = 0; k < 5; k++)
            {
                float sp = (0.080f + 0.030f * k) * (1f + 0.9f * Motion.WindNow);
                float ph = seed * (2.0f + k * 1.27f);
                float px = area.X + w * (0.5f + (0.06f + 0.34f * aw) * (float)Math.Sin(t * sp + ph)
                                         + 0.16f * Motion.WindNow);
                float py = area.Y + h * (0.5f + 0.34f * (float)Math.Sin(t * sp * 0.81f + ph * 1.5f)
                                         + (0.04f + 0.20f * ay) * (float)Math.Sin(t * sp * 0.57f + ph * 2.1f)
                                         + 0.15f * Motion.WindYNow);
                Wisp(g, px, py, w * (0.20f + 0.05f * (k % 3)), h * (0.26f + 0.06f * (k % 2)),
                     (int)((118 + (k % 3) * 14) * st));
            }
            // 4) 贴底沉一层：雾总是贴着下沿更实
            float lowY = area.Y + h * 0.40f;
            using (LinearGradientBrush low = new LinearGradientBrush(
                new RectangleF(area.X, lowY, w, Math.Max(2f, area.Bottom - lowY)),
                Color.FromArgb(0, 252, 253, 255), Color.FromArgb(Math.Min(255, (int)(40 * st)), 250, 252, 255), 90f))
                g.FillRectangle(low, area.X, lowY, w, area.Bottom - lowY);

            // 5) 四边凝露：玻璃上雾最重的地方永远靠边
            for (int k = 0; k < 2; k++)
            {
                float inset = 1.5f + k * 3.2f;
                using (GraphicsPath ep = Gfx.Round(new RectangleF(area.X + inset, area.Y + inset,
                           Math.Max(2f, w - inset * 2), Math.Max(2f, h - inset * 2)), Math.Max(2f, 11f - k * 2f)))
                using (Pen pen = new Pen(Color.FromArgb(Math.Min(255, (int)((62 - k * 26) * st)), 255, 255, 255), 6.5f - k * 2.5f))
                    g.DrawPath(pen, ep);
            }

            g.Restore(gs);
        }

        /// <summary>一条雾带：沿水平方向排开几坨，高低错开，像雾在玻璃上横着流。</summary>
        static void Bank(Graphics g, RectangleF area, float cy, float shift, float lw, float lh, int alpha, int seed)
        {
            for (int k = 0; k < 6; k++)
            {
                float cx = area.X + area.Width * (0.5f + shift) + (k - 2.5f) * lw * 0.88f;
                float dy = (float)Math.Sin(k * 1.7f + seed * 1.3f) * lh * 0.5f;
                int a = (int)(alpha * (1f - 0.06f * Math.Abs(k - 2.5f)));
                Wisp(g, cx, cy + dy, lw * (0.95f + 0.15f * (k % 3)), lh * (1f + 0.12f * (k % 2)), a);
            }
        }

        /// <summary>一团雾用三个椭圆拼：中间一坨厚，两侧各一小坨，边缘就有了凹凸。</summary>
        static void Puff(Graphics g, float cx, float cy, float rw, float rh, int alpha, int seed)
        {
            float[] ox = { 0f, -0.34f, 0.31f };
            float[] oy = { 0f, 0.16f, -0.13f };
            float[] sc = { 1f, 0.70f, 0.60f };
            for (int k = 0; k < 3; k++)
            {
                int a = (int)(alpha * (k == 0 ? 1f : 0.82f));
                if (a <= 2) continue;
                Wisp(g, cx + ox[k] * rw, cy + oy[k] * rh, rw * sc[k], rh * sc[k], a);
            }
        }

        /// <summary>一坨水汽：中心略浓、边界完全化开。</summary>
        static void Wisp(Graphics g, float cx, float cy, float rw, float rh, int alpha)
        {
            RectangleF e = new RectangleF(cx - rw / 2f, cy - rh / 2f, Math.Max(2f, rw), Math.Max(2f, rh));
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(e);
                using (PathGradientBrush b = new PathGradientBrush(p))
                {
                    b.CenterColor = Color.FromArgb(Math.Min(255, alpha), 255, 255, 255);
                    b.SurroundColors = new Color[] { Color.FromArgb(0, 255, 255, 255) };
                    b.FocusScales = new PointF(0.22f, 0.22f);
                    g.FillPath(b, p);
                }
            }
        }
    }

    /// <summary>状态胶囊：小圆点 + 文字，颜色跟着运行状态走。</summary>
    internal sealed class StatusPill : Control
    {
        private string _text = "";
        private Color _tone = Theme.Blue;
        private bool _fxHot, _rainHot;

        /// <summary>右侧那颗「动效」胶囊上的字，空字符串就不画。</summary>
        public string FxText = "";
        public event Action FxClick;
        public event Action RainClick;

        /// <summary>雨量胶囊：独立控制雨，点一下 关 → 毛 → 小 → 中 → 大 → 关。</summary>
        public string RainText = "雨 · 关";
        public bool RainOn;

        public bool FxVisible { get { return !string.IsNullOrEmpty(FxText); } }
        private Rectangle FxRect { get { return new Rectangle(Width - 106, (Height - 24) / 2, 92, 24); } }
        private Rectangle RainRect { get { return new Rectangle(FxRect.X - 8 - 86, (Height - 24) / 2, 86, 24); } }

        public StatusPill()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public Color Tone
        {
            get { return _tone; }
            set { _tone = value; Invalidate(); }
        }

        public override string Text
        {
            get { return _text; }
            set { _text = value == null ? "" : value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            using (GraphicsPath p = Gfx.Round(r, Height / 2f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(24, _tone)))
                g.FillPath(b, p);
            using (GraphicsPath p = Gfx.Round(r, Height / 2f))
            using (Pen pen = new Pen(Color.FromArgb(60, _tone), 1f))
                g.DrawPath(pen, p);

            using (SolidBrush dot = new SolidBrush(_tone))
                g.FillEllipse(dot, 14, Height / 2f - 4, 8, 8);

            Rectangle textRect = new Rectangle(30, 0, Width - 42 - (FxVisible ? 116 : 0) - 96, Height);
            TextRenderer.DrawText(g, _text, Theme.Body, textRect, Gfx.Mix(_tone, Color.Black, 0.42f),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

            // 雨量胶囊：单独一颗按钮，不开面板也能选雨
            {
                Rectangle rr = RainRect;
                RectangleF rf = new RectangleF(rr.X, rr.Y, rr.Width, rr.Height);
                Color rt = RainOn ? Theme.Accent1 : Color.FromArgb(148, 158, 174);
                using (GraphicsPath p = Gfx.Round(rf, rr.Height / 2f))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(_rainHot ? 52 : 26, rt)))
                    g.FillPath(b, p);
                using (GraphicsPath p = Gfx.Round(rf, rr.Height / 2f))
                using (Pen pen = new Pen(Color.FromArgb(_rainHot ? 160 : 92, rt), 1f))
                    g.DrawPath(pen, p);
                Color ri = RainOn ? Gfx.Shift(rt, 0f, -0.22f) : Color.FromArgb(104, 116, 134);
                TextRenderer.DrawText(g, RainText, Theme.Body, rr, ri,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            // 右侧「动效 · 流光」小胶囊：点一下打开动效面板
            if (FxVisible)
            {
                bool on = Motion.ActiveCount > 0;
                Color tone = on ? Theme.Accent1 : Color.FromArgb(148, 158, 174);
                Rectangle fr = FxRect;
                RectangleF ff = new RectangleF(fr.X, fr.Y, fr.Width, fr.Height);
                using (GraphicsPath p = Gfx.Round(ff, fr.Height / 2f))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(_fxHot ? 52 : 28, tone)))
                    g.FillPath(b, p);
                using (GraphicsPath p = Gfx.Round(ff, fr.Height / 2f))
                using (Pen pen = new Pen(Color.FromArgb(_fxHot ? 160 : 96, tone), 1f))
                    g.DrawPath(pen, p);
                Color ink = on ? Gfx.Shift(tone, 0f, -0.22f) : Color.FromArgb(104, 116, 134);
                TextRenderer.DrawText(g, FxText, Theme.Body, fr, ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool hot = FxVisible && FxRect.Contains(e.Location);
            bool rh = RainRect.Contains(e.Location);
            if (hot != _fxHot || rh != _rainHot)
            {
                _fxHot = hot; _rainHot = rh;
                Cursor = (hot || rh) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_fxHot || _rainHot) { _fxHot = false; _rainHot = false; Cursor = Cursors.Default; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (RainRect.Contains(e.Location) && RainClick != null) { RainClick(); base.OnMouseClick(e); return; }
                if (FxVisible && FxRect.Contains(e.Location) && FxClick != null) FxClick();
            }
            base.OnMouseClick(e);
        }
    }

    // ======================= 发送引擎 =======================

    internal sealed class Engine
    {
        private Thread _thread;
        private volatile bool _running;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);

        public double IntervalMs = 1000;
        public int HoldMs = 20;
        public int Count = 0;
        public double DurationSec = 0;      // >0 时到点自动停
        public int Button = 0;              // 0 左键 / 1 右键 / 2 中键
        public bool DoubleClick = false;
        public bool FixedPos = false;
        public int Px = 0, Py = 0;
        public DateTime StartedAt = DateTime.Now;

        public event Action<int> Ticked;
        public event Action<string> Stopped;

        public bool Running { get { return _running; } }

        public void Start(double intervalMs, int holdMs, int count, int button, bool dbl,
                          bool fixedPos, int px, int py, double durationSec)
        {
            if (_running) return;
            IntervalMs = Math.Max(10, intervalMs);
            HoldMs = holdMs;
            Count = count;
            Button = button;
            DoubleClick = dbl;
            FixedPos = fixedPos;
            Px = px;
            Py = py;
            DurationSec = durationSec;
            StartedAt = DateTime.Now;
            _stop.Reset();
            _running = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Start();
        }

        public void Stop(string reason)
        {
            if (!_running) return;
            _stop.Set();
            _running = false;
            if (Stopped != null) Stopped(reason);
        }

        private void Loop()
        {
            int sent = 0;
            try
            {
                while (!_stop.WaitOne(0))
                {
                    Native.SendClick(Button, HoldMs, FixedPos, Px, Py);
                    if (DoubleClick)
                    {
                        Thread.Sleep(24);
                        Native.SendClick(Button, HoldMs, FixedPos, Px, Py);
                    }
                    sent++;
                    if (Ticked != null) Ticked(sent);
                    if (Count > 0 && sent >= Count)
                    {
                        Stop("已完成 " + sent + " 次");
                        return;
                    }
                    // 限时模式：跑满设定时长就收工
                    if (DurationSec > 0 && (DateTime.Now - StartedAt).TotalSeconds >= DurationSec)
                    {
                        Stop("已跑满 " + FmtSpan(DurationSec));
                        return;
                    }
                    if (_stop.WaitOne(TimeSpan.FromMilliseconds(IntervalMs))) return;
                }
            }
            finally
            {
                Native.ReleaseButton(Button);
            }
        }

        /// <summary>把秒数说成人话：60 → 1 分钟，90 → 1 分 30 秒。</summary>
        public static string FmtSpan(double sec)
        {
            int total = (int)Math.Round(sec);
            if (total < 60) return total + " 秒";
            int m = total / 60, s = total % 60;
            if (s == 0) return m + " 分钟";
            return m + " 分 " + s + " 秒";
        }

        /// <summary>这条停止原因属于"任务跑完"，而不是"被人为暂停/停止"。</summary>
        public static bool IsDone(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return false;
            return reason.StartsWith("已完成") || reason.StartsWith("已跑满");
        }
    }

    // ======================= 迷你悬浮小窗 =======================

internal sealed class MiniForm : Form
    {
        private readonly MainForm _owner;
        private WinTimer _timer;      // 常规刷新（时长 / 透明度）
        private WinTimer _anim;       // 动画帧

        public double IdleOpacity = 0.88;
        private const double OpacityHover = 1.0;

        private const int ZoneNone = -1, ZonePause = 0, ZoneStop = 1, ZoneMain = 2, ZoneColor = 3;

        private Rectangle _rPause, _rStop, _rMain, _rColorDot;
        private int _hotZone = ZoneNone;

        private bool _dragging, _moved;
        private Point _dragStart, _formStart;

        private string _stateText = "待机";
        private Color _stateColor = Color.FromArgb(150, 155, 165);
        private int _count;
        private bool _ticking;
        private int _cdSec = -1;          // >= 0 表示正在倒计时，左侧大数字显示剩余秒
        private int _rem = -1;            // >= 0 表示限次运行，状态行显示还剩多少次

        // ---- 动画状态 ----
        private double _enter = 1;        // 入场进度 0→1
        private double _exit;             // 退场进度 0→1
        private bool _exiting;
        private Action _exitDone;
        private Point _home;              // 入场结束后停稳的位置
        private double _flash;            // 计数跳动 1→0
        private DateTime _flashAt = DateTime.MinValue;
        private double _pulse;            // 呼吸相位（毫秒）
        private DateTime _frameAt = DateTime.Now;

        private static Point _lastLocation = Point.Empty;

        public MiniForm(MainForm owner)
        {
            _owner = owner;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(380, 64);
            BackColor = Color.FromArgb(20, 22, 28);
            DoubleBuffered = true;
            Cursor = Cursors.SizeAll;

            int d = 30, gap = 10, rightPad = 12;
            int by = (ClientSize.Height - d) / 2;
            _rMain = new Rectangle(ClientSize.Width - rightPad - d, by, d, d);
            _rStop = new Rectangle(_rMain.X - gap - d, by, d, d);
            _rPause = new Rectangle(_rStop.X - gap - d, by, d, d);
            // 左侧一个显示当前小窗色的圆点，点它就调小窗颜色
            _rColorDot = new Rectangle(_rPause.X - 14 - 20, by + (d - 20) / 2, 20, 20);

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("回到大窗口", null, delegate { _owner.RestoreFromMini(); });
            menu.Items.Add("暂停 / 继续", null, delegate { _owner.Toggle(); });
            menu.Items.Add("停止", null, delegate { _owner.StopNow(); });
            menu.Items.Add("小窗颜色…", null, delegate { _owner.PickMiniColor(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出程序", null, delegate { Application.Exit(); });
            ContextMenuStrip = menu;

            _timer = new WinTimer { Interval = 200 };
            _timer.Tick += delegate
            {
                RefreshElapsed();
                if (_enter >= 1 && !_exiting) UpdateOpacity();
            };

            _anim = new WinTimer { Interval = 16 };
            _anim.Tick += AnimFrame;

            Opacity = IdleOpacity;
            Location = _lastLocation == Point.Empty ? DefaultLocation() : _lastLocation;
            _home = Location;
        }

        private Point DefaultLocation()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            return new Point(wa.Right - Width - 24, wa.Bottom - Height - 24);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // 说明：Win10 的系统模糊会铺满整个矩形窗口、不吃圆角，四角会留下方块色斑，
            // 所以默认用自绘的磨砂玻璃（半透明 + 渐层 + 高光 + 内描边）；设 SPACE_GLASS=1 可开系统模糊。
            if (Environment.GetEnvironmentVariable("SPACE_GLASS") == "1")
                Glass.Apply(Handle, Color.FromArgb(150, 16, 18, 24), true);
            ApplyRoundRegion();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyRoundRegion();
            _timer.Start();
            BeginEnter();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _lastLocation = Location;
            _timer.Stop();
            _anim.Stop();
            base.OnFormClosing(e);
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (Visible && _enter >= 1 && !_exiting) { _lastLocation = Location; _home = Location; }
        }

        private void ApplyRoundRegion()
        {
            using (GraphicsPath p = Gfx.Round(new RectangleF(0, 0, Width, Height), 18f))
                Region = new Region(p);
        }

        // ---------------- 动画 ----------------

        private static double EaseOut(double t)
        {
            double u = 1.0 - t;
            return 1.0 - u * u * u;
        }

        /// <summary>淡入 + 自下而上滑入。</summary>
        public void BeginEnter()
        {
            if (!Visible) return;
            _home = Location;
            _enter = 0;
            _exiting = false;
            Opacity = 0.0;
            Location = new Point(_home.X, _home.Y + 12);
            _frameAt = DateTime.Now;
            _anim.Start();
        }

        /// <summary>淡出后再执行回调（切回大窗时用）。</summary>
        public void BeginExit(Action done)
        {
            if (!Visible)
            {
                if (done != null) done();
                return;
            }
            _exitDone = done;
            _exit = 0;
            _exiting = true;
            _frameAt = DateTime.Now;
            _anim.Start();
        }

        private void AnimFrame(object sender, EventArgs e)
        {
            DateTime now = DateTime.Now;
            double dt = Math.Min(80.0, (now - _frameAt).TotalMilliseconds);
            _frameAt = now;
            bool more = false;

            if (_exiting)
            {
                _exit = Math.Min(1.0, _exit + dt / 150.0);
                Opacity = Math.Max(0.0, IdleOpacity * (1.0 - _exit));
                if (_exit >= 1.0)
                {
                    _anim.Stop();
                    Hide();
                    Location = _home;
                    Opacity = IdleOpacity;
                    _exiting = false;
                    Action done = _exitDone;
                    _exitDone = null;
                    if (done != null) done();
                    return;
                }
                more = true;
            }
            else if (_enter < 1.0)
            {
                _enter = Math.Min(1.0, _enter + dt / 210.0);
                double k = EaseOut(_enter);
                double baseOp = Bounds.Contains(Cursor.Position) ? OpacityHover : IdleOpacity;
                Opacity = baseOp * k;
                Location = new Point(_home.X, _home.Y + (int)Math.Round(12 * (1.0 - k)));
                more = _enter < 1.0;
            }

            if (_flash > 0.0)
            {
                _flash = Math.Max(0.0, _flash - dt / 280.0);
                more = true;
            }
            if (_ticking)
            {
                _pulse = (_pulse + dt) % 1500.0;
                more = true;
            }

            if (Visible) Invalidate();
            if (!more && !_exiting) _anim.Stop();
        }

        public void RefreshOpacity()
        {
            if (_enter >= 1 && !_exiting)
                Opacity = Bounds.Contains(Cursor.Position) ? OpacityHover : IdleOpacity;
        }

        // ---------------- 绘制 ----------------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF shell = new RectangleF(0, 0, Width, Height);

            // 玻璃底：底色随主色调染色，换色时整块小窗一起变
            Color tintTop = Gfx.Mix(Color.FromArgb(34, 37, 47), Theme.MiniAccent, 0.27f);
            Color tintBottom = Gfx.Mix(Color.FromArgb(15, 16, 21), Theme.MiniAccent, 0.14f);
            using (GraphicsPath p = Gfx.Round(shell, 18f))
            using (LinearGradientBrush b = new LinearGradientBrush(shell, tintTop, tintBottom, 90f))
                g.FillPath(b, p);

            // 内描边 + 顶部反光，玻璃质感（反光带一点主色）
            using (GraphicsPath p = Gfx.Round(new RectangleF(0.7f, 0.7f, Width - 1.4f, Height - 1.4f), 17.3f))
            using (Pen pen = new Pen(Color.FromArgb(30, 255, 255, 255), 1.4f))
                g.DrawPath(pen, p);
            using (Pen pen = new Pen(Color.FromArgb(78, Theme.MiniAccent), 1.6f))
                g.DrawLine(pen, 26f, 1.7f, Width - 26f, 1.7f);

            // ---- 次数 / 倒计时秒数 ----
            bool counting = _cdSec >= 0;
            string num = counting ? _cdSec.ToString() : _count.ToString("N0");
            int nw = TextRenderer.MeasureText(g, num, Theme.MiniCount, Size.Empty, TextFormatFlags.NoPadding).Width;
            int bump = (int)Math.Round(2.4 * _flash);

            // 计数跳动时，数字后面泛起一圈主色光晕
            if (_flash > 0.01)
            {
                RectangleF gr = new RectangleF(16f + nw / 2f - 26f, 18f - 24f, 52f, 48f);
                using (GraphicsPath gp = new GraphicsPath())
                {
                    gp.AddEllipse(gr);
                    using (PathGradientBrush pb = new PathGradientBrush(gp))
                    {
                        pb.CenterColor = Color.FromArgb((int)(120 * _flash), Theme.MiniAccent);
                        pb.SurroundColors = new Color[] { Color.FromArgb(0, Theme.MiniAccent) };
                        g.FillEllipse(pb, gr);
                    }
                }
            }

            Rectangle band1 = new Rectangle(16, 2 - bump, 150, 32);
            TextRenderer.DrawText(g, num, Theme.MiniCount, band1, Color.FromArgb(250, 251, 254),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // 单位「次 / 秒」跟数字基线对齐，别悬在半空
            Rectangle bandUnit = new Rectangle(16 + nw + 5, 4 - bump, 34, 28);
            TextRenderer.DrawText(g, counting ? "秒" : "次", Theme.MiniUnit, bandUnit, Color.FromArgb(170, 180, 197),
                TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPadding);

            // 倒计时时，秒数后面再跟一个“几点开始”的时间
            if (counting)
            {
                string at = DateTime.Now.AddSeconds(_cdSec).ToString("HH:mm:ss");
                Rectangle bandAt = new Rectangle(16 + nw + 34, 2 - bump, 90, 30);
                TextRenderer.DrawText(g, at, Theme.MiniTime, bandAt, Color.FromArgb(186, 195, 212),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            // 限时模式：右上角挂一个“限 mm:ss”，就是离自动收工还有多久
            int limLeft = _owner.LimitLeftSec;
            if (limLeft >= 0)
            {
                string lt = "限 " + FmtClock(limLeft);
                Font lf = Theme.MiniTime;
                int lw = TextRenderer.MeasureText(g, lt, lf, Size.Empty, TextFormatFlags.NoPadding).Width;
                int limRight = _rPause.X - 12;
                // 跟左边的大数字贴太近就降一档字号
                if (limRight - lw < 16 + nw + 44)
                {
                    lf = Theme.MiniUnit;
                    lw = TextRenderer.MeasureText(g, lt, lf, Size.Empty, TextFormatFlags.NoPadding).Width;
                }
                Color lc = limLeft <= 10
                    ? Color.FromArgb(251, 146, 60)
                    : Gfx.Lift(Gfx.Mix(Theme.MiniAccent, Color.White, 0.60f), 0.76f);
                Rectangle lb = new Rectangle(limRight - lw - 10, 2 - bump, lw + 10, 30);
                TextRenderer.DrawText(g, lt, lf, lb, lc,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            // ---- 状态 ----
            int cy = 47;
            float rr = 4f;
            if (_ticking)
            {
                // 运行中：状态点呼吸，外圈用主色，换色时一起变
                rr = 4f + 0.9f * (float)(0.5 + 0.5 * Math.Sin(_pulse / 1500.0 * Math.PI * 2.0));
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(58, Theme.MiniAccent)))
                    g.FillEllipse(halo, 20f - rr - 3.2f, cy - rr - 3.2f, (rr + 3.2f) * 2f, (rr + 3.2f) * 2f);
            }
            Color stateCol = _ticking ? Gfx.Lift(Gfx.Mix(Theme.MiniAccent, Color.White, 0.72f), 0.72f)
                                      : Gfx.Lift(_stateColor, 0.70f);
            using (SolidBrush dot = new SolidBrush(stateCol))
                g.FillEllipse(dot, 20f - rr, cy - rr, rr * 2f, rr * 2f);

            Rectangle bandState = new Rectangle(30, cy - 10, 100, 20);
            TextRenderer.DrawText(g, _stateText, Theme.MiniState, bandState, stateCol,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int sw = TextRenderer.MeasureText(g, _stateText, Theme.MiniState, Size.Empty, TextFormatFlags.NoPadding).Width;
            {
                int x = 30 + sw + 6;
                int sec2 = (int)Math.Max(0, _owner.ElapsedSeconds);
                int rightLimit = _rPause.X - 8;

                // 剩余次数：倒计时阶段也显示，这样能同时看到“还剩几秒”和“还要发几次”
                if (_rem >= 0)
                {
                    string remTxt = "剩 " + Kfmt(_rem);
                    int timeW = TextRenderer.MeasureText(g, "00:00", Theme.MiniTime, Size.Empty,
                        TextFormatFlags.NoPadding).Width;
                    // 数字很长时自动降一档字号，保证“剩余 + 时长”都能塞进按钮左边
                    Font remFont = Theme.MiniTime;
                    int rw = TextRenderer.MeasureText(g, remTxt, remFont, Size.Empty,
                        TextFormatFlags.NoPadding).Width;
                    if (x + rw + 8 + timeW > rightLimit)
                    {
                        remFont = Theme.MiniUnit;
                        rw = TextRenderer.MeasureText(g, remTxt, remFont, Size.Empty,
                            TextFormatFlags.NoPadding).Width;
                    }
                    if (x + rw <= rightLimit)
                    {
                        Rectangle rb = new Rectangle(x, cy - 10, rw + 6, 20);
                        TextRenderer.DrawText(g, remTxt, remFont, rb,
                            Gfx.Lift(Gfx.Mix(Theme.MiniAccent, Color.White, 0.40f), 0.66f),
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                        x += rw + 8;
                    }
                }

                // 运行时长：倒计时阶段也占位显示（00:00），开始后走表
                string runTxt = string.Format("{0:00}:{1:00}", sec2 / 60, sec2 % 60);
                if (x + 34 <= rightLimit)
                {
                    Rectangle tb = new Rectangle(x, cy - 10, 90, 20);
                    TextRenderer.DrawText(g, runTxt, Theme.MiniTime, tb, Color.FromArgb(186, 195, 212),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }

            // ---- 三个按钮 ----
            // 当前小窗色圆点
            bool dotHot = _hotZone == ZoneColor;
            if (dotHot)
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(60, Theme.MiniAccent)))
                    g.FillEllipse(halo, _rColorDot.X - 3, _rColorDot.Y - 3, _rColorDot.Width + 6, _rColorDot.Height + 6);
            using (SolidBrush b = new SolidBrush(Theme.MiniAccent))
                g.FillEllipse(b, _rColorDot);
            using (Pen p = new Pen(Color.FromArgb(dotHot ? 240 : 150, 255, 255, 255), dotHot ? 2.0f : 1.4f))
                g.DrawEllipse(p, _rColorDot.X + 0.5f, _rColorDot.Y + 0.5f, _rColorDot.Width - 1f, _rColorDot.Height - 1f);
            using (SolidBrush sp = new SolidBrush(Color.FromArgb(dotHot ? 150 : 90, 255, 255, 255)))
                g.FillEllipse(sp, _rColorDot.X + 5, _rColorDot.Y + 4, 4, 3);

            DrawHot(g, _rPause, ZonePause);
            DrawHot(g, _rStop, ZoneStop);
            DrawHot(g, _rMain, ZoneMain);

            Color fgColor = Color.FromArgb(233, 237, 246);
            int px = _rPause.X + _rPause.Width / 2;
            int py = _rPause.Y + _rPause.Height / 2;

            using (SolidBrush fg = new SolidBrush(fgColor))
            {
                if (_ticking)
                {
                    Gfx.FillRound(g, fg, new RectangleF(px - 4.8f, py - 6.5f, 3.4f, 13), 1.7f);
                    Gfx.FillRound(g, fg, new RectangleF(px + 1.4f, py - 6.5f, 3.4f, 13), 1.7f);
                }
                else
                {
                    PointF[] tri = {
                        new PointF(px - 4f, py - 6.6f),
                        new PointF(px + 6.2f, py),
                        new PointF(px - 4f, py + 6.6f)
                    };
                    g.FillPolygon(fg, tri);
                    using (Pen pen = new Pen(fgColor, 1.8f))
                    {
                        pen.LineJoin = LineJoin.Round;
                        g.DrawPolygon(pen, tri);
                    }
                }

                // 停止：圆角方块
                Gfx.FillRound(g, fg, new RectangleF(_rStop.X + 10.5f, _rStop.Y + 10.5f, 9f, 9f), 2.6f);
            }

            // 回到大窗口：右上箭头
            using (Pen pen = new Pen(fgColor, 2f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                int cx = _rMain.X + _rMain.Width / 2;
                int cyy = _rMain.Y + _rMain.Height / 2;
                PointF a = new PointF(cx - 5.2f, cyy + 5.2f);
                PointF b = new PointF(cx + 5.4f, cyy - 5.4f);
                g.DrawLine(pen, a, b);
                g.DrawLines(pen, new PointF[] {
                    new PointF(cx + 0.4f, cyy - 5.4f),
                    b,
                    new PointF(cx + 5.4f, cyy - 0.4f)
                });
                g.DrawLines(pen, new PointF[] {
                    new PointF(cx - 5.2f, cyy + 0.4f),
                    a,
                    new PointF(cx - 0.4f, cyy + 5.2f)
                });
            }
        }

        /// <summary>剩余次数：填多少显示多少（带千分位），不做 k 缩写。</summary>
        private static string Kfmt(int n)
        {
            return n.ToString("N0");
        }

        /// <summary>秒数转时钟：90 → 01:30，3700 → 1:01:40。</summary>
        private static string FmtClock(int sec)
        {
            if (sec < 0) sec = 0;
            if (sec >= 3600) return string.Format("{0}:{1:00}:{2:00}", sec / 3600, (sec % 3600) / 60, sec % 60);
            return string.Format("{0:00}:{1:00}", sec / 60, sec % 60);
        }

        private void DrawHot(Graphics g, Rectangle r, int zone)
        {
            if (_hotZone != zone) return;
            // 悬停光圈用主色，换色时同步
            using (SolidBrush b = new SolidBrush(Color.FromArgb(56, Theme.MiniAccent)))
                g.FillEllipse(b, r);
            using (Pen pen = new Pen(Color.FromArgb(120, Theme.MiniAccent), 1.2f))
                g.DrawEllipse(pen, r);
        }

        // ---------------- 鼠标：拖动 / 单击 ----------------

        private int ZoneAt(Point p)
        {
            if (_rColorDot.Contains(p)) return ZoneColor;
            if (_rPause.Contains(p)) return ZonePause;
            if (_rStop.Contains(p)) return ZoneStop;
            if (_rMain.Contains(p)) return ZoneMain;
            return ZoneNone;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            _moved = false;
            _dragStart = Cursor.Position;
            _formStart = Location;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (_dragging)
            {
                Point p = Cursor.Position;
                int dx = p.X - _dragStart.X;
                int dy = p.Y - _dragStart.Y;
                if (Math.Abs(dx) > 5 || Math.Abs(dy) > 5) _moved = true;
                if (_moved) MoveClamped(_formStart.X + dx, _formStart.Y + dy);
                return;
            }

            int zone = ZoneAt(e.Location);
            if (zone != _hotZone)
            {
                _hotZone = zone;
                Cursor = zone == ZoneNone ? Cursors.SizeAll : Cursors.Hand;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hotZone != ZoneNone)
            {
                _hotZone = ZoneNone;
                Cursor = Cursors.SizeAll;
                Invalidate();
            }
        }

        // 拖动时把窗口夹在当前屏幕工作区内，永远拖不出屏幕
        private void MoveClamped(int nx, int ny)
        {
            Rectangle wa = Screen.FromPoint(new Point(nx + Width / 2, ny + Height / 2)).WorkingArea;
            int maxX = wa.Right - Width;
            int maxY = wa.Bottom - Height;
            if (maxX < wa.Left) maxX = wa.Left;
            if (maxY < wa.Top) maxY = wa.Top;
            nx = Math.Max(wa.Left, Math.Min(maxX, nx));
            ny = Math.Max(wa.Top, Math.Min(maxY, ny));
            if (Location.X != nx || Location.Y != ny) Location = new Point(nx, ny);
        }

        // 启动/唤出时校正一次，防止上次位置把窗口落在屏幕外
        public void ClampToScreen()
        {
            MoveClamped(Location.X, Location.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;
            _dragging = false;
            Capture = false;
            if (_moved) { _owner.RememberMiniPos(Location); return; }

            switch (ZoneAt(e.Location))
            {
                case ZoneColor:
                    _owner.PickMiniColor();
                    break;
                case ZonePause:
                    _owner.Toggle();
                    break;
                case ZoneStop:
                    _owner.StopNow();
                    break;
                default:
                    _owner.RestoreFromMini();
                    break;
            }
        }

        // ---------------- 半透明 ----------------

        private void UpdateOpacity()
        {
            double target = Bounds.Contains(Cursor.Position) ? OpacityHover : IdleOpacity;
            if (Math.Abs(Opacity - target) > 0.01) Opacity = target;
        }

        // ---------------- 数据更新 ----------------

        public void SetCount(int n)
        {
            if (_count == n) return;
            // 连点很快时（每 100ms 一次）不再闪，否则光晕会一直亮着糊住数字
            DateTime now = DateTime.Now;
            if ((now - _flashAt).TotalMilliseconds > 260)
            {
                _flash = 1.0;
                _flashAt = now;
                _frameAt = now;
                if (Visible) _anim.Start();
            }
            _count = n;
            Invalidate();
        }

        public void ResetCount()
        {
            SetCount(0);
        }

        public void SetState(string state, Color color, bool ticking)
        {
            _stateText = state;
            _stateColor = color;
            _ticking = ticking;
            if (ticking) _anim.Start();
            Invalidate();
        }

        /// <summary>倒计时剩余秒（传 -1 表示不在倒计时）。</summary>
        public void SetCountdown(int sec)
        {
            if (_cdSec == sec) return;
            _cdSec = sec;
            Invalidate();
        }

        /// <summary>还剩多少次（传 -1 表示不限次数）。</summary>
        public void SetRemain(int n)
        {
            if (_rem == n) return;
            _rem = n;
            Invalidate();
        }

        private void RefreshElapsed()
        {
            if (Visible) Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0010 /*WM_CLOSE*/)
            {
                Hide();
                return;
            }
            if (m.Msg == 0x0021 /*WM_MOUSEACTIVATE*/)
            {
                m.Result = (IntPtr)1;   // MA_ACTIVATE
                return;
            }
            base.WndProc(ref m);
        }
    }

    // ======================= 主窗口 =======================

    /// <summary>自绘调色盘：饱和度/明度方块 + 色相条 + HEX 输入，和主窗同一套视觉。</summary>
    internal sealed class ColorPickerForm : Form
    {
        private readonly Rectangle _rSV = new Rectangle(20, 58, 270, 168);
        private readonly Rectangle _rHue = new Rectangle(304, 58, 24, 168);
        private readonly Rectangle _rHex = new Rectangle(20, 242, 150, 36);
        private readonly Rectangle _rPrev = new Rectangle(182, 242, 36, 36);
        private readonly Rectangle _rClose;

        private float _h, _s, _v;
        private bool _dragSV, _dragHue, _hotClose, _syncing;
        private TextBox _hex;
        private FlatButton _ok, _cancel;

        public Color SelectedColor { get; private set; }

        public ColorPickerForm(Color start)
        {
            SelectedColor = start;
            FromRgb(start);

            Text = "自定义主色调";
            Font = Theme.Body;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(348, 352);
            BackColor = Color.FromArgb(246, 248, 252);
            ShowInTaskbar = false;
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
            _rClose = new Rectangle(ClientSize.Width - 46, 16, 30, 28);

            _hex = new TextBox();
            _hex.BorderStyle = BorderStyle.None;
            _hex.BackColor = Theme.FieldBg;
            _hex.ForeColor = Theme.Text;
            _hex.Font = Theme.Hex;
            _hex.Location = new Point(_rHex.X + 14, _rHex.Y + 9);
            _hex.Size = new Size(_rHex.Width - 28, 20);
            _syncing = true;
            _hex.Text = HexOf(Current);
            _syncing = false;
            _hex.TextChanged += OnHexChanged;
            _hex.KeyDown += OnHexKey;
            Controls.Add(_hex);

            _ok = MakeBtn("确定", new Rectangle(268, 306, 60, 34), true);
            _ok.Click += delegate { CommitColor(); };
            Controls.Add(_ok);

            _cancel = MakeBtn("取消", new Rectangle(200, 306, 60, 34), false);
            _cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(_cancel);

            UpdateOkTint();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;    // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (GraphicsPath p = Gfx.Round(new RectangleF(0, 0, Width, Height), 14f))
                Region = new Region(p);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _hex.Select(0, 0);
        }

        // ---------------- 颜色换算 ----------------

        private Color Current { get { return HsvToRgb(_h, _s, _v); } }

        private void FromRgb(Color c)
        {
            float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
            float max = Math.Max(r, Math.Max(g, b));
            float min = Math.Min(r, Math.Min(g, b));
            float d = max - min;
            _v = max;
            _s = max <= 0.0001f ? 0f : d / max;
            if (d > 0.0001f)
            {
                if (max == r) _h = 60f * (((g - b) / d) % 6f);
                else if (max == g) _h = 60f * (((b - r) / d) + 2f);
                else _h = 60f * (((r - g) / d) + 4f);
            }
            if (_h < 0f) _h += 360f;
            if (_h >= 360f) _h -= 360f;
        }

        private static Color HsvToRgb(float h, float s, float v)
        {
            h = ((h % 360f) + 360f) % 360f;
            float c = v * s;
            float x = c * (1f - Math.Abs((h / 60f) % 2f - 1f));
            float m = v - c;
            float r = 0f, g = 0f, b = 0f;
            if (h < 60f) { r = c; g = x; }
            else if (h < 120f) { r = x; g = c; }
            else if (h < 180f) { g = c; b = x; }
            else if (h < 240f) { g = x; b = c; }
            else if (h < 300f) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromArgb(
                (int)Math.Round((r + m) * 255f),
                (int)Math.Round((g + m) * 255f),
                (int)Math.Round((b + m) * 255f));
        }

        private static string HexOf(Color c)
        {
            return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
        }

        private static bool ParseHex(string text, out Color c)
        {
            c = Color.Empty;
            if (text == null) return false;
            string s = text.Trim().TrimStart('#').Trim();
            if (s.Length == 3)
                s = new string(new char[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            if (s.Length != 6) return false;
            int v;
            if (!int.TryParse(s, System.Globalization.NumberStyles.HexNumber,
                              System.Globalization.CultureInfo.InvariantCulture, out v)) return false;
            c = Color.FromArgb((v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
            return true;
        }

        private static float Luma(Color c)
        {
            return (0.299f * c.R + 0.587f * c.G + 0.114f * c.B) / 255f;
        }

        // ---------------- 交互 ----------------

        private void SetFromSV(Point pt)
        {
            float s = (pt.X - _rSV.X) / (float)_rSV.Width;
            float v = 1f - (pt.Y - _rSV.Y) / (float)_rSV.Height;
            _s = Math.Max(0f, Math.Min(1f, s));
            _v = Math.Max(0f, Math.Min(1f, v));
            SyncHex();
            UpdateOkTint();
            Invalidate();
        }

        private void SetFromHue(Point pt)
        {
            float t = (pt.Y - _rHue.Y) / (float)_rHue.Height;
            _h = Math.Max(0f, Math.Min(0.9986f, t)) * 360f;
            SyncHex();
            UpdateOkTint();
            Invalidate();
        }

        private void SyncHex()
        {
            string s = HexOf(Current);
            if (_hex.Text == s) return;
            _syncing = true;
            _hex.Text = s;
            _syncing = false;
        }

        private void UpdateOkTint()
        {
            if (_ok == null) return;
            Color c = Current;
            _ok.Fill1 = c;
            _ok.Fill2 = Gfx.Shift(c, 26f, 0.05f);
            _ok.TextColor = Luma(c) > 0.74f ? Color.FromArgb(40, 44, 54) : Color.White;
            _ok.Invalidate();
        }

        private void OnHexChanged(object sender, EventArgs e)
        {
            if (_syncing) return;
            Color c;
            if (!ParseHex(_hex.Text, out c)) { Invalidate(); return; }
            FromRgb(c);
            UpdateOkTint();
            Invalidate();
        }

        private void OnHexKey(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                CommitColor();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
        }

        private void CommitColor()
        {
            Color c;
            if (ParseHex(_hex.Text, out c)) FromRgb(c);
            SelectedColor = Current;
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }
            if (e.KeyCode == Keys.Enter && !_hex.Focused)
            {
                CommitColor();
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_rSV.Contains(e.Location)) { _dragSV = true; SetFromSV(e.Location); }
            else if (_rHue.Contains(e.Location)) { _dragHue = true; SetFromHue(e.Location); }
            else if (e.Button == MouseButtons.Left && _rClose.Contains(e.Location))
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragSV) SetFromSV(e.Location);
            else if (_dragHue) SetFromHue(e.Location);

            bool hot = _rClose.Contains(e.Location);
            if (hot != _hotClose) { _hotClose = hot; Invalidate(_rClose); }
            Cursor = (_rSV.Contains(e.Location) || _rHue.Contains(e.Location) || hot)
                     ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragSV = false;
            _dragHue = false;
        }

        // ---------------- 绘制 ----------------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color now = Current;
            Color alt = Gfx.Shift(now, 26f, 0.05f);

            // 顶部渐变条随所选颜色实时变化
            using (GraphicsPath p = Gfx.TopRound(new RectangleF(0, 0, ClientSize.Width, 20), 8f))
            using (LinearGradientBrush b = new LinearGradientBrush(
                new RectangleF(0, 0, ClientSize.Width, 20), now, alt, 0f))
                g.FillPath(b, p);

            TextRenderer.DrawText(g, "自定义主色调", Theme.Title, new Rectangle(20, 20, 140, 28),
                Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "拖动或输入 HEX", Theme.Subtle,
                new Rectangle(150, 22, 132, 24), Theme.SubText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // 关闭按钮
            using (Pen pen = new Pen(_hotClose ? Theme.Red : Color.FromArgb(126, 137, 156), 1.8f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                int cx = _rClose.X + _rClose.Width / 2;
                int cy = _rClose.Y + _rClose.Height / 2;
                g.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5);
                g.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5);
            }

            // 饱和度 / 明度方块
            Rectangle sr = _rSV;
            using (GraphicsPath p = Gfx.Round(sr, 8f))
            using (LinearGradientBrush b = new LinearGradientBrush(sr, Color.White, HsvToRgb(_h, 1f, 1f), 0f))
                g.FillPath(b, p);
            using (GraphicsPath p = Gfx.Round(sr, 8f))
            using (LinearGradientBrush b = new LinearGradientBrush(sr, Color.FromArgb(0, 0, 0, 0), Color.FromArgb(255, 0, 0, 0), 90f))
                g.FillPath(b, p);
            using (GraphicsPath p = Gfx.Round(sr, 8f))
            using (Pen pen = new Pen(Color.FromArgb(46, 120, 134, 160), 1f))
                g.DrawPath(pen, p);

            float px = sr.X + _s * sr.Width;
            float py = sr.Y + (1f - _v) * sr.Height;
            using (SolidBrush b = new SolidBrush(Color.FromArgb(60, 10, 14, 22)))
                g.FillEllipse(b, px - 7.5f, py - 7.5f, 15f, 15f);
            using (Pen pen = new Pen(Color.White, 2f))
                g.DrawEllipse(pen, px - 6, py - 6, 12f, 12f);
            using (Pen pen = new Pen(Color.FromArgb(110, 20, 26, 36), 1f))
                g.DrawEllipse(pen, px - 7.5f, py - 7.5f, 15f, 15f);

            // 色相条
            Rectangle hr = _rHue;
            using (GraphicsPath p = Gfx.Round(hr, 8f))
            {
                ColorBlend blend = new ColorBlend();
                blend.Positions = new float[] { 0f, 1f / 6f, 2f / 6f, 0.5f, 4f / 6f, 5f / 6f, 1f };
                blend.Colors = new Color[]
                {
                    Color.FromArgb(255, 0, 0), Color.FromArgb(255, 255, 0), Color.FromArgb(0, 255, 0),
                    Color.FromArgb(0, 255, 255), Color.FromArgb(0, 0, 255), Color.FromArgb(255, 0, 255),
                    Color.FromArgb(255, 0, 0)
                };
                using (LinearGradientBrush b = new LinearGradientBrush(
                    new Rectangle(hr.X - 1, hr.Y - 1, hr.Width + 2, hr.Height + 2), Color.White, Color.Black, 90f))
                {
                    b.InterpolationColors = blend;
                    g.FillPath(b, p);
                }
            }
            using (GraphicsPath p = Gfx.Round(hr, 8f))
            using (Pen pen = new Pen(Color.FromArgb(46, 120, 134, 160), 1f))
                g.DrawPath(pen, p);

            float hy = hr.Y + (_h / 360f) * hr.Height;
            using (GraphicsPath p = Gfx.Round(new RectangleF(hr.X - 4, hy - 3.5f, hr.Width + 8, 7f), 3.5f))
            {
                using (Pen pen = new Pen(Color.FromArgb(150, 10, 14, 22), 3.4f)) g.DrawPath(pen, p);
                using (Pen pen = new Pen(Color.White, 1.9f)) g.DrawPath(pen, p);
            }

            // HEX 输入框与预览块
            using (GraphicsPath p = Gfx.Round(_rHex, 9f))
            using (SolidBrush b = new SolidBrush(Theme.FieldBg))
                g.FillPath(b, p);
            using (GraphicsPath p = Gfx.Round(_rHex, 9f))
            using (Pen pen = new Pen(_hex.Focused ? Theme.Accent1 : Theme.FieldLine, 1.2f))
                g.DrawPath(pen, p);

            using (GraphicsPath p = Gfx.Round(_rPrev, 9f))
            using (LinearGradientBrush b = new LinearGradientBrush(_rPrev, now, alt, 90f))
                g.FillPath(b, p);
            using (GraphicsPath p = Gfx.Round(_rPrev, 9f))
            using (Pen pen = new Pen(Color.FromArgb(56, 20, 26, 36), 1f))
                g.DrawPath(pen, p);

            TextRenderer.DrawText(g, "R " + now.R + "  G " + now.G + "  B " + now.B, Theme.Subtle,
                new Rectangle(_rPrev.Right + 12, _rPrev.Y - 1, 108, 20), Theme.SubText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "整窗与按钮同步", Theme.Subtle,
                new Rectangle(_rPrev.Right + 12, _rPrev.Y + 18, 108, 20), Theme.SubText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            using (Pen pen = new Pen(Theme.Line, 1f))
                g.DrawLine(pen, 20, 292, ClientSize.Width - 20, 292);
        }

        private static FlatButton MakeBtn(string text, Rectangle r, bool primary)
        {
            FlatButton b = new FlatButton();
            b.Text = text;
            b.Location = r.Location;
            b.Size = r.Size;
            b.Radius = 9;
            if (primary)
            {
                b.Fill1 = Theme.Accent1;
                b.Fill2 = Theme.Accent2;
                b.TextColor = Color.White;
            }
            else
            {
                b.Fill1 = Color.White;
                b.Fill2 = Color.FromArgb(247, 249, 253);
                b.TextColor = Color.FromArgb(60, 72, 92);
                b.BorderColor = Color.FromArgb(226, 232, 243);
            }
            return b;
        }
    }

    /// <summary>小窗取色：直接列出主页色板里已经加过的颜色，点一下就换上。</summary>
    internal sealed class SwatchPickerForm : Form
    {
        public Color SelectedColor = Color.Empty;

        private readonly Color _current;
        private readonly Rectangle[] _cells;
        private readonly Rectangle _rClose;
        private readonly Rectangle _rMore;
        private int _hot = -1;

        private const int Cols = 8, Gap = 34, Dot = 24, LeftPad = 18, TopY = 68;

        public SwatchPickerForm(Color current)
        {
            _current = current;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            TopMost = true;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            KeyPreview = true;
            SetStyle(ControlStyles.ResizeRedraw, true);

            int rows = (Theme.Swatches.Length + Cols - 1) / Cols;
            ClientSize = new Size(LeftPad * 2 + Cols * Gap, TopY + rows * Gap + 52);

            _cells = new Rectangle[Theme.Swatches.Length];
            for (int i = 0; i < _cells.Length; i++)
                _cells[i] = new Rectangle(LeftPad + (i % Cols) * Gap, TopY + (i / Cols) * Gap, Dot, Dot);

            _rClose = new Rectangle(ClientSize.Width - 46, 14, 30, 28);
            _rMore = new Rectangle(LeftPad, ClientSize.Height - 40, 104, 28);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;   // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (GraphicsPath p = Gfx.Round(new RectangleF(0, 0, Width, Height), 14f))
                Region = new Region(p);
        }

        private static string HexOf(Color c)
        {
            return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(247, 248, 251)))
                g.FillRectangle(bg, ClientRectangle);
            using (SolidBrush head = new SolidBrush(Color.FromArgb(255, 255, 255)))
                g.FillRectangle(head, 0, 0, ClientSize.Width, 54);

            const TextFormatFlags headFlag = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter
                | TextFormatFlags.EndEllipsis | TextFormatFlags.Left;
            Rectangle rTitle = new Rectangle(LeftPad, 6, 58, 40);
            TextRenderer.DrawText(g, "小窗颜色", Theme.Body, rTitle, Color.FromArgb(58, 70, 92), headFlag);

            string cap;
            Color capColor;
            if (_hot >= 0)
            {
                cap = Theme.SwatchNames[_hot] + "  " + HexOf(Theme.Swatches[_hot]);
                capColor = Color.FromArgb(58, 70, 92);
            }
            else
            {
                cap = "点一个颜色，立刻用上";
                capColor = Color.FromArgb(150, 156, 168);
            }
            Rectangle rCap = new Rectangle(LeftPad + 62, 6, ClientSize.Width - LeftPad - 62 - 42, 40);
            TextRenderer.DrawText(g, cap, Theme.Body, rCap, capColor, headFlag);

            // 关闭
            TextRenderer.DrawText(g, "×", Theme.Body, _rClose, Color.FromArgb(140, 148, 162),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            for (int i = 0; i < _cells.Length; i++)
            {
                Rectangle r = _cells[i];
                Color col = Theme.Swatches[i];
                bool sel = col.ToArgb() == _current.ToArgb();
                bool hot = _hot == i;

                if (hot)
                    using (SolidBrush halo = new SolidBrush(Color.FromArgb(46, col)))
                        g.FillEllipse(halo, r.X - 4, r.Y - 4, r.Width + 8, r.Height + 8);

                using (SolidBrush b = new SolidBrush(col))
                    g.FillEllipse(b, r);

                if (sel)
                {
                    using (Pen pen = new Pen(Color.FromArgb(70, 80, 100), 2f))
                        g.DrawEllipse(pen, r.X - 2.5f, r.Y - 2.5f, r.Width + 5f, r.Height + 5f);
                }
                else if (hot)
                {
                    using (Pen pen = new Pen(Color.White, 1.6f))
                        g.DrawEllipse(pen, r.X + 0.8f, r.Y + 0.8f, r.Width - 1.6f, r.Height - 1.6f);
                }
            }

            // 更多颜色
            bool moreHot = _hot == -2;
            using (SolidBrush mb = new SolidBrush(moreHot ? Color.FromArgb(236, 240, 248) : Color.White))
                using (GraphicsPath mp = Gfx.Round(new RectangleF(_rMore.X, _rMore.Y, _rMore.Width, _rMore.Height), 8f))
                    g.FillPath(mb, mp);
            using (Pen mp2 = new Pen(Color.FromArgb(226, 232, 243), 1f))
                using (GraphicsPath mp = Gfx.Round(new RectangleF(_rMore.X, _rMore.Y, _rMore.Width, _rMore.Height), 8f))
                    g.DrawPath(mp2, mp);
            TextRenderer.DrawText(g, "更多颜色…", Theme.Body, _rMore, Color.FromArgb(70, 84, 106),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hot = -1;
            if (_rMore.Contains(e.Location)) hot = -2;
            else
                for (int i = 0; i < _cells.Length; i++)
                {
                    Rectangle r = _cells[i];
                    float dx = e.X - (r.X + r.Width / 2f);
                    float dy = e.Y - (r.Y + r.Height / 2f);
                    if (dx * dx + dy * dy <= 13 * 13) { hot = i; break; }
                }
            if (hot != _hot) { _hot = hot; Invalidate(); }
            Cursor = (_rClose.Contains(e.Location) || hot != -1) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hot != -1) { _hot = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (e.Y < 54) { if (_rClose.Contains(e.Location)) { DialogResult = DialogResult.Cancel; Close(); } return; }
            if (_rMore.Contains(e.Location))
            {
                DialogResult = DialogResult.Retry;
                Close();
                return;
            }
            for (int i = 0; i < _cells.Length; i++)
            {
                Rectangle r = _cells[i];
                float dx = e.X - (r.X + r.Width / 2f);
                float dy = e.Y - (r.Y + r.Height / 2f);
                if (dx * dx + dy * dy <= 15 * 15)
                {
                    SelectedColor = Theme.Swatches[i];
                    DialogResult = DialogResult.OK;
                    Close();
                    return;
                }
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            base.OnKeyDown(e);
        }
    }
    /// <summary>主题颜色馆：成套的「主窗主色 + 小窗色」，点一下两窗同时换。</summary>
    internal sealed class ThemeGalleryForm : Form
    {
        public Action<int> OnPick;
        public Action<Point> OnMoved;

        private int _current;                  // 当前生效的预设序号，-1 = 自定义色
        private int _tab;                      // 当前分类
        private int[] _idx = new int[0];       // 本分类内的预设序号
        private Rectangle[] _cells = new Rectangle[0];
        private Rectangle[] _tabs = new Rectangle[0];
        private readonly Rectangle _rClose;
        private readonly Rectangle _rFoot;
        private Rectangle _rRandom;            // 页脚右侧「随机一套」
        private Rectangle _view;               // 卡片可视区，超出就滚动
        private int _scroll, _contentH;
        private int _hot = -1, _hotTab = -1;
        private bool _hotRandom;
        private bool _drag;                          // 正在拖着窗口走
        private Point _dragScreen, _dragWin;
        private static readonly Random Rnd = new Random();

        private const int Cols = 3, CardW = 120, CardH = 92;
        private const int GapX = 12, GapY = 12, LeftPad = 18;
        private const int HeadH = 54, TabY = 60, TabH = 26;
        private const int ViewRows = 2, Peek = 16;     // 露两行多一点点，暗示还能往下滚

        private int _topY = 100;               // 卡片起始 y，标签换行后会下移

        public ThemeGalleryForm(int current)
        {
            _current = current;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            TopMost = true;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            KeyPreview = true;
            SetStyle(ControlStyles.ResizeRedraw, true);

            // 分类标签：宽度按文字量，超宽自动换行（行数多了就平均分，别剩一个孤零零挂在末行）
            int cnt = Theme.Groups.Length;
            _tabs = new Rectangle[cnt];
            int maxX = LeftPad * 2 + Cols * CardW + (Cols - 1) * GapX;
            int[] tw = new int[cnt];
            for (int i = 0; i < cnt; i++)
                tw[i] = Math.Max(56, TextRenderer.MeasureText(Theme.Groups[i], Theme.Body).Width + 10);

            // 先按自然宽度试排，算出一共几行
            int rows = 1, tx = LeftPad;
            for (int i = 0; i < cnt; i++)
            {
                if (tx + tw[i] > maxX - LeftPad && tx > LeftPad) { tx = LeftPad; rows++; }
                tx += tw[i] + 6;
            }
            int perRow = (int)Math.Ceiling(cnt / (double)rows);   // 平均每行几枚

            int x = LeftPad, y = TabY;
            for (int i = 0; i < cnt; i++)
            {
                if (i > 0 && i % perRow == 0) { x = LeftPad; y += TabH + 6; }
                _tabs[i] = new Rectangle(x, y, tw[i], TabH);
                x += tw[i] + 6;
            }
            _topY = y + TabH + 12;

            ClientSize = new Size(maxX,
                                  _topY + ViewRows * CardH + (ViewRows - 1) * GapY + Peek + 44);

            _view = new Rectangle(0, _topY - 6, ClientSize.Width,
                                  ViewRows * CardH + (ViewRows - 1) * GapY + Peek);
            _rClose = new Rectangle(ClientSize.Width - 46, 14, 30, 28);
            _rFoot = new Rectangle(LeftPad, ClientSize.Height - 36, ClientSize.Width - LeftPad * 2, 22);
            _rRandom = new Rectangle(ClientSize.Width - LeftPad - 78, _rFoot.Y + 1, 78, 20);

            _tab = (current >= 0 && current < Theme.Presets.Length) ? Theme.Presets[current].Group : 0;
            BuildTab();

            // 上次拖到哪儿就还开在哪儿（拖到屏幕外就退回居中）
            if (!Theme.GalleryPos.IsEmpty)
            {
                Rectangle wa = Screen.FromPoint(Theme.GalleryPos).WorkingArea;
                if (wa.IntersectsWith(new Rectangle(Theme.GalleryPos, ClientSize)))
                {
                    StartPosition = FormStartPosition.Manual;
                    Location = Theme.GalleryPos;
                }
            }
        }

        private int MaxScroll { get { return Math.Max(0, _contentH - _view.Height + 6); } }

        /// <summary>按当前分类算出卡片格子与本类预设序号。</summary>
        private void BuildTab()
        {
            int n = 0;
            for (int i = 0; i < Theme.Presets.Length; i++) if (Theme.Presets[i].Group == _tab) n++;
            _idx = new int[n];
            _cells = new Rectangle[n];
            int k = 0;
            for (int i = 0; i < Theme.Presets.Length; i++)
            {
                if (Theme.Presets[i].Group != _tab) continue;
                _idx[k] = i;
                _cells[k] = new Rectangle(LeftPad + (k % Cols) * (CardW + GapX),
                                          _topY + (k / Cols) * (CardH + GapY), CardW, CardH);
                k++;
            }
            int rows = (n + Cols - 1) / Cols;
            _contentH = rows <= 0 ? 0 : rows * CardH + (rows - 1) * GapY;
            _hot = -1;
            _scroll = 0;
            // 当前在用的那套若在本类里，滚到它露出来
            int cur = Array.IndexOf(_idx, _current);
            if (cur >= 0)
            {
                int want = _cells[cur].Y - _topY - (ViewRows * (CardH + GapY)) / 3;
                _scroll = Math.Min(Math.Max(0, want), MaxScroll);
            }
        }

        public void SetCurrent(int idx)
        {
            _current = idx;
            Invalidate();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;   // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (GraphicsPath p = Gfx.Round(new RectangleF(0, 0, Width, Height), 14f))
                Region = new Region(p);
        }

        private static string Hex(Color c)
        {
            return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
        }

        private static bool IsLight(Color a, Color b)
        {
            Color m = Gfx.Mix(a, b, 0.5f);
            double lum = (0.299 * m.R + 0.587 * m.G + 0.114 * m.B) / 255.0;
            return lum > 0.60;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(247, 248, 251)))
                g.FillRectangle(bg, ClientRectangle);

            // 先铺卡片（含滚动裁剪），超出可视区的部分靠后面的头部/标签/页脚盖掉
            PaintCards(g);
            PaintScrollbar(g);

            using (SolidBrush head = new SolidBrush(Color.White))
                g.FillRectangle(head, 0, 0, ClientSize.Width, HeadH);
            using (SolidBrush bg2 = new SolidBrush(Color.FromArgb(247, 248, 251)))
                g.FillRectangle(bg2, 0, HeadH, ClientSize.Width, _topY - 6 - HeadH);

            const TextFormatFlags headFlag = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter
                | TextFormatFlags.EndEllipsis | TextFormatFlags.Left;
            TextRenderer.DrawText(g, "主题颜色", Theme.BodyBold,
                new Rectangle(LeftPad, 6, 76, 40), Color.FromArgb(52, 62, 82), headFlag);

            string cap;
            Color capColor;
            if (_hot >= 0)
            {
                Theme.ThemePreset hp = Theme.Presets[_idx[_hot]];
                cap = hp.Name + "  主色 " + Hex(hp.Main) + "  小窗 " + Hex(hp.Mini);
                capColor = Color.FromArgb(58, 70, 92);
            }
            else
            {
                cap = "这类 " + _cells.Length + " 套 · 点一下两窗一起换";
                capColor = Color.FromArgb(150, 156, 168);
            }
            TextRenderer.DrawText(g, cap, Theme.Body,
                new Rectangle(LeftPad + 80, 6, ClientSize.Width - LeftPad - 80 - 44, 40), capColor, headFlag);

            TextRenderer.DrawText(g, "×", Theme.Body, _rClose, Color.FromArgb(140, 148, 162),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            // 分类标签行
            for (int t = 0; t < _tabs.Length; t++)
            {
                Rectangle tr = _tabs[t];
                RectangleF trf = new RectangleF(tr.X, tr.Y, tr.Width, tr.Height);
                bool on = t == _tab;
                if (on)
                {
                    using (LinearGradientBrush tb = new LinearGradientBrush(trf, Theme.Accent1, Theme.Accent2, 20f))
                        using (GraphicsPath tp = Gfx.Round(trf, 13f))
                            g.FillPath(tb, tp);
                    TextRenderer.DrawText(g, Theme.Groups[t], Theme.Body, tr, Theme.OnAccent(),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                else
                {
                    using (SolidBrush tb = new SolidBrush(Color.FromArgb(_hotTab == t ? 236 : 240, _hotTab == t ? 241 : 245, _hotTab == t ? 248 : 251)))
                        using (GraphicsPath tp = Gfx.Round(trf, 13f))
                            g.FillPath(tb, tp);
                    TextRenderer.DrawText(g, Theme.Groups[t], Theme.Body, tr, Color.FromArgb(96, 106, 124),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }

            // 底部遮罩：卡片滚到边缘时不让名字压到页脚
            using (SolidBrush fb = new SolidBrush(Color.FromArgb(247, 248, 251)))
                g.FillRectangle(fb, 0, _view.Bottom - 2, ClientSize.Width, ClientSize.Height - (_view.Bottom - 2));

            // 上下滚动渐隐：卡片滚出边缘时淡出，而不是被齐刷刷切断
            using (LinearGradientBrush ft = new LinearGradientBrush(
                new Rectangle(0, _view.Top, ClientSize.Width, 14),
                Color.FromArgb(247, 248, 251), Color.FromArgb(0, 247, 248, 251), 90f))
                g.FillRectangle(ft, 0, _view.Top, ClientSize.Width, 14);
            using (LinearGradientBrush fbm = new LinearGradientBrush(
                new Rectangle(0, _view.Bottom - 16, ClientSize.Width, 14),
                Color.FromArgb(0, 247, 248, 251), Color.FromArgb(247, 248, 251), 90f))
                g.FillRectangle(fbm, 0, _view.Bottom - 16, ClientSize.Width, 14);

            TextRenderer.DrawText(g, "共 " + Theme.Presets.Length + " 套 · " + Theme.Groups.Length + " 个分类",
                Theme.Subtle, new Rectangle(LeftPad, _rFoot.Y, _rFoot.Width - 90, 22), Color.FromArgb(150, 156, 168),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            // 页脚右侧：随机一套
            Color rndInk = Gfx.Shift(Theme.Accent1, 0f, -0.30f);
            RectangleF rrf = new RectangleF(_rRandom.X, _rRandom.Y, _rRandom.Width, _rRandom.Height);
            using (SolidBrush rb = new SolidBrush(Color.FromArgb(_hotRandom ? 40 : 24, Theme.Accent1)))
                using (GraphicsPath rp = Gfx.Round(rrf, 10f))
                    g.FillPath(rb, rp);
            using (Pen rp2 = new Pen(Color.FromArgb(_hotRandom ? 150 : 90, Theme.Accent1), 1f))
                using (GraphicsPath rp3 = Gfx.Round(rrf, 10f))
                    g.DrawPath(rp2, rp3);
            TextRenderer.DrawText(g, "随机一套", Theme.Subtle, _rRandom, rndInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        /// <summary>画当前分类的所有卡片（超出可视区的由 Graphics 裁剪）。</summary>
        private void PaintCards(Graphics g)
        {
            GraphicsState vs = g.Save();
            g.SetClip(_view);
            for (int i = 0; i < _cells.Length; i++)
            {
                Rectangle r = _cells[i];
                if (r.Bottom - _scroll < _view.Top - 10 || r.Top - _scroll > _view.Bottom + 10) continue;
                r = new Rectangle(r.X, r.Y - _scroll, r.Width, r.Height);
                int pi = _idx[i];
                Theme.ThemePreset p = Theme.Presets[pi];
                RectangleF rf = new RectangleF(r.X, r.Y, r.Width, r.Height);
                bool hot = _hot == i;
                bool light = IsLight(p.Main, p.Mini);
                Color fg = light ? Color.FromArgb(44, 36, 56) : Color.White;
                Color edge = light ? Color.FromArgb(120, 30, 24, 38) : Color.FromArgb(200, 255, 255, 255);

                if (hot)
                {
                    using (SolidBrush halo = new SolidBrush(Color.FromArgb(52, p.Main)))
                        using (GraphicsPath hp2 = Gfx.Round(new RectangleF(r.X - 3, r.Y - 3, r.Width + 6, r.Height + 6), 17f))
                            g.FillPath(halo, hp2);
                }

                using (GraphicsPath path = Gfx.Round(rf, 14f))
                {
                    using (LinearGradientBrush b = new LinearGradientBrush(rf, p.Main, p.Mini, 45f))
                        g.FillPath(b, path);

                    // 玻璃高光：上半段压一层白（浅色卡减半，不然整张卡被洗白）
                    GraphicsState st = g.Save();
                    g.SetClip(path);
                    RectangleF top = new RectangleF(r.X, r.Y, r.Width, r.Height * 0.58f);
                    using (LinearGradientBrush gl = new LinearGradientBrush(top,
                        Color.FromArgb(light ? 44 : 96, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                        g.FillRectangle(gl, top);
                    g.Restore(st);

                    using (Pen pen = new Pen(light ? Color.FromArgb(hot ? 200 : 90, 30, 24, 38)
                                                   : Color.FromArgb(hot ? 245 : 105, 255, 255, 255), hot ? 2f : 1f))
                        g.DrawPath(pen, path);

                    // 当前在用的那套：内圈描边（浅色卡用深色，不然白圈看不见）
                    if (pi == _current)
                        using (GraphicsPath ring = Gfx.Round(new RectangleF(r.X + 4, r.Y + 4, r.Width - 8, r.Height - 8), 10f))
                            using (Pen pen = new Pen(light ? Color.FromArgb(220, 36, 30, 46) : Color.White, 2.4f))
                                g.DrawPath(pen, ring);
                }

                // 名字压在卡片左下
                TextRenderer.DrawText(g, p.Name, Theme.BodyBold,
                    new Rectangle(r.X + 12, r.Bottom - 34, r.Width - 24, 22), fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

                // 两枚小色块：左主色、右小窗色（描边按卡片亮度选，浅卡上白描边等于没有）
                using (SolidBrush b1 = new SolidBrush(p.Main))
                    g.FillEllipse(b1, r.X + 12, r.Y + 12, 13, 13);
                using (SolidBrush b2 = new SolidBrush(p.Mini))
                    g.FillEllipse(b2, r.X + 29, r.Y + 12, 13, 13);
                using (Pen pw = new Pen(edge, 1.4f))
                {
                    g.DrawEllipse(pw, r.X + 12, r.Y + 12, 13, 13);
                    g.DrawEllipse(pw, r.X + 29, r.Y + 12, 13, 13);
                }

                if (pi == _current)
                {
                    using (SolidBrush chk = new SolidBrush(light ? Color.FromArgb(235, 40, 34, 52) : Color.FromArgb(236, 255, 255, 255)))
                        g.FillEllipse(chk, r.Right - 30, r.Y + 10, 20, 20);
                    TextRenderer.DrawText(g, "✓", Theme.Body,
                        new Rectangle(r.Right - 30, r.Y + 9, 20, 22),
                        light ? Color.White : p.Main,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }

            g.Restore(vs);
        }

        /// <summary>右侧细滚动条：内容超过可视区才出现。</summary>
        private void PaintScrollbar(Graphics g)
        {
            if (MaxScroll <= 0) return;
            int trackX = ClientSize.Width - 11;
            int trackH = _view.Height - 8;
            using (SolidBrush tb = new SolidBrush(Color.FromArgb(216, 223, 234)))
                using (GraphicsPath tp = Gfx.Round(new RectangleF(trackX, _view.Top + 2, 5f, trackH), 2.5f))
                    g.FillPath(tb, tp);
            float ratio = _view.Height / (float)_contentH;
            int thumbH = Math.Max(30, (int)(trackH * ratio));
            int maxS = MaxScroll;
            int thumbY = _view.Top + 2 + (int)((trackH - thumbH) * (_scroll / (float)maxS));
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(128, 144, 168)))
                using (GraphicsPath sp = Gfx.Round(new RectangleF(trackX, thumbY, 5f, thumbH), 2.5f))
                    g.FillPath(sb, sp);
        }

        /// <summary>命中哪张卡（返回本分类内的格子序号）。</summary>
        private int Hit(Point p)
        {
            if (p.Y < _view.Top || p.Y > _view.Bottom) return -1;
            Point q = new Point(p.X, p.Y + _scroll);
            for (int i = 0; i < _cells.Length; i++)
                if (_cells[i].Contains(q)) return i;
            return -1;
        }

        private int HitTab(Point p)
        {
            for (int i = 0; i < _tabs.Length; i++)
                if (_tabs[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_drag)
            {
                Point cur = Cursor.Position;
                Location = new Point(_dragWin.X + (cur.X - _dragScreen.X), _dragWin.Y + (cur.Y - _dragScreen.Y));
                return;                                     // 拖动时不做悬停高亮
            }
            int hot = Hit(e.Location);
            int ht = HitTab(e.Location);
            bool hr = _rRandom.Contains(e.Location);
            if (hot != _hot || ht != _hotTab || hr != _hotRandom) { _hot = hot; _hotTab = ht; _hotRandom = hr; Invalidate(); }
            bool canDrag = e.Y < HeadH && !_rClose.Contains(e.Location);
            Cursor = canDrag ? Cursors.SizeAll
                   : (_rClose.Contains(e.Location) || hot >= 0 || ht >= 0 || hr) ? Cursors.Hand
                   : Cursors.Default;
        }

        private void BeginDrag(MouseEventArgs e)
        {
            _drag = true;
            _dragScreen = Cursor.Position;
            _dragWin = Location;
            Capture = true;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_drag) return;
            _drag = false;
            Capture = false;
            Theme.GalleryPos = Location;
            if (OnMoved != null) OnMoved(Location);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hot != -1 || _hotTab != -1 || _hotRandom) { _hot = -1; _hotTab = -1; _hotRandom = false; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            if (e.Y < HeadH)
            {
                if (_rClose.Contains(e.Location)) { DialogResult = DialogResult.Cancel; Close(); }
                else BeginDrag(e);                          // 抓标题条就能把窗口拖走
                return;
            }
            int ht = HitTab(e.Location);
            if (ht >= 0)
            {
                if (ht != _tab) { _tab = ht; BuildTab(); Invalidate(); }
                return;
            }
            if (_rRandom.Contains(e.Location)) { PickRandom(); return; }
            int hit = Hit(e.Location);
            if (hit < 0) { BeginDrag(e); return; }          // 空白处（含页脚）一样能拖
            int pi = _idx[hit];
            _current = pi;
            if (OnPick != null) OnPick(pi);
            Invalidate();
        }

        /// <summary>随便挑一套（不重复当前这套），并跳到它所在的分类。</summary>
        private void PickRandom()
        {
            int n = Theme.Presets.Length;
            if (n <= 1) return;
            int pick;
            do { pick = Rnd.Next(n); } while (pick == _current);
            _current = pick;
            if (Theme.Presets[pick].Group != _tab)
            {
                _tab = Theme.Presets[pick].Group;
                BuildTab();
            }
            if (OnPick != null) OnPick(pick);
            ScrollToCurrent();
            Invalidate();
        }

        /// <summary>把当前这套滚进可视区。</summary>
        private void ScrollToCurrent()
        {
            int cur = Array.IndexOf(_idx, _current);
            if (cur < 0) return;
            int top = _cells[cur].Y - _topY;
            if (top < _scroll) _scroll = Math.Max(0, top - 4);
            else if (top + CardH > _scroll + _view.Height) _scroll = Math.Min(MaxScroll, top + CardH - _view.Height + 4);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (MaxScroll <= 0) return;                   // 本类一屏放得下就不滚
            int ns = _scroll - Math.Sign(e.Delta) * 60;
            ns = Math.Min(Math.Max(0, ns), MaxScroll);
            if (ns != _scroll) { _scroll = ns; Invalidate(); }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                int d = e.KeyCode == Keys.Left ? -1 : 1;
                _tab = (_tab + d + Theme.Groups.Length) % Theme.Groups.Length;
                BuildTab(); Invalidate();
            }
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
            {
                int ns = _scroll + (e.KeyCode == Keys.Up ? -60 : 60);
                ns = Math.Min(Math.Max(0, ns), MaxScroll);
                if (ns != _scroll) { _scroll = ns; Invalidate(); }
            }
            base.OnKeyDown(e);
        }
    }

    /// <summary>动效面板：七种动态主题可以任意叠加，勾哪个算哪个。</summary>
    internal sealed class FxPanelForm : Form
    {
        public Action OnChanged;

        private const int LeftPad = 16, RowH = 40, RowGap = 6, HeadH = 56;
        private readonly Rectangle[] _rows;
        private readonly Rectangle _rClose, _rRec, _rNone;
        private readonly Rectangle[] _rainChips = new Rectangle[4];   // 雨的四个档位
        private readonly Rectangle _rWind, _rWindTrack;               // 风：可拖的滑杆
        private int _hot = -1, _hotBtn = -1, _hotRain = -1;
        private bool _dragWind;
        private bool _drag;
        private Point _dragScreen, _dragWin;

        public FxPanelForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            TopMost = true;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            KeyPreview = true;
            SetStyle(ControlStyles.ResizeRedraw, true);

            int w = 392;
            int y = HeadH + 4;
            _rows = new Rectangle[Motion.Count];
            for (int i = 0; i < Motion.Count; i++)
            {
                _rows[i] = new Rectangle(LeftPad, y, w - LeftPad * 2, RowH);
                y += RowH + RowGap;
            }
            // 「雨」这一行右侧不是开关，而是四个雨量档位
            int chipW = 40, chipGap = 4, chipH = 22;
            int chipsTotal = 4 * chipW + 3 * chipGap;
            Rectangle rr = _rows[Motion.Count - 1];
            int cx = rr.Right - 10 - chipsTotal;
            int cy = rr.Y + (RowH - chipH) / 2;
            for (int k = 0; k < 4; k++)
                _rainChips[k] = new Rectangle(cx + k * (chipW + chipGap), cy, chipW, chipH);

            // 「风」单独一行：左边名字，中间滑杆，右边写现在的风力和方向
            _rWind = new Rectangle(LeftPad, y, w - LeftPad * 2, RowH);
            _rWindTrack = new Rectangle(_rWind.X + 74, _rWind.Y + RowH / 2 - 3, _rWind.Width - 74 - 108, 6);
            y += RowH + RowGap;

            int footY = y + 2;
            ClientSize = new Size(w, footY + 34);
            _rClose = new Rectangle(w - 42, 14, 28, 26);
            _rRec = new Rectangle(LeftPad, footY, 92, 26);
            _rNone = new Rectangle(w - LeftPad - 96, footY, 96, 26);
        }

        public void Refresh2() { Invalidate(); }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;   // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (GraphicsPath p = Gfx.Round(new RectangleF(0, 0, Width, Height), 14f))
                Region = new Region(p);
        }

        private static Rectangle SwitchRect(Rectangle row)
        {
            return new Rectangle(row.Right - 58, row.Y + (RowH - 22) / 2, 44, 22);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            using (SolidBrush bg = new SolidBrush(Color.FromArgb(247, 248, 251)))
                g.FillRectangle(bg, ClientRectangle);
            using (SolidBrush head = new SolidBrush(Color.White))
                g.FillRectangle(head, 0, 0, ClientSize.Width, HeadH);

            const TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                      TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, "动态主题", Theme.BodyBold,
                new Rectangle(LeftPad, 4, 110, 40), Color.FromArgb(46, 56, 76), L);
            TextRenderer.DrawText(g, "可多选 · 效果叠加 · 约 9 帧/秒", Theme.Subtle,
                new Rectangle(LeftPad + 86, 4, ClientSize.Width - LeftPad - 86 - 44, 40),
                Color.FromArgb(150, 156, 168), L);
            TextRenderer.DrawText(g, "×", Theme.Body, _rClose, Color.FromArgb(140, 148, 162),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            for (int i = 0; i < Motion.Count; i++)
            {
                Rectangle r = _rows[i];
                RectangleF rf = new RectangleF(r.X, r.Y, r.Width, r.Height);
                bool on = Motion.On(i);
                bool hot = _hot == i;

                Color plate = on ? Gfx.Mix(Color.White, Theme.Accent1, 0.09f)
                                 : Color.FromArgb(hot ? 241 : 245, hot ? 244 : 248, hot ? 251 : 253);
                using (GraphicsPath p = Gfx.Round(rf, 11f))
                using (SolidBrush b = new SolidBrush(plate))
                    g.FillPath(b, p);
                using (GraphicsPath p = Gfx.Round(rf, 11f))
                using (Pen pen = new Pen(on ? Color.FromArgb(120, Theme.Accent1) : Color.FromArgb(232, 237, 245), 1f))
                    g.DrawPath(pen, p);

                Color nm = on ? Gfx.Shift(Theme.Accent1, 0f, -0.24f) : Color.FromArgb(56, 66, 86);
                TextRenderer.DrawText(g, Motion.Names[i], Theme.BodyBold,
                    new Rectangle(r.X + 14, r.Y, 62, r.Height), nm, L);
                bool isRain = (i == Motion.Count - 1);
                // 真透明主题里只用雨跟雾，太阳这行说清楚为什么点了没反应
                string tip = (i == 6 && Theme.ClearGlass) ? "真透明下不启用，只用雨跟雾" : Motion.Tips[i];
                TextRenderer.DrawText(g, tip, Theme.Subtle,
                    new Rectangle(r.X + 78, r.Y, r.Width - 78 - (isRain ? 204 : 66), r.Height),
                    Color.FromArgb(146, 154, 170), L);

                if (isRain)
                {
                    // 雨量四档：点哪档就是哪档，再点一次同一档就关掉
                    for (int k = 0; k < 4; k++)
                    {
                        Rectangle cr = _rainChips[k];
                        bool act = on && Motion.RainLevel == k;
                        RectangleF crf = new RectangleF(cr.X, cr.Y, cr.Width, cr.Height);
                        Color fill = act ? Gfx.Mix(Color.White, Theme.Accent1, 0.86f)
                                         : (Color.FromArgb(_hotRain == k ? 238 : 242, _hotRain == k ? 242 : 246,
                                                           _hotRain == k ? 250 : 252));
                        using (GraphicsPath p = Gfx.Round(crf, 9f))
                        using (SolidBrush b = new SolidBrush(fill))
                            g.FillPath(b, p);
                        using (GraphicsPath p = Gfx.Round(crf, 9f))
                        using (Pen pen = new Pen(act ? Gfx.Shift(Theme.Accent1, 0f, -0.10f)
                                                     : Color.FromArgb(226, 232, 242), 1f))
                            g.DrawPath(pen, p);
                        TextRenderer.DrawText(g, Motion.RainNames[k].Substring(0, 1), Theme.Subtle, cr,
                            act ? Theme.OnAccent() : Color.FromArgb(96, 106, 124),
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                    continue;
                }

                // 开关
                Rectangle sw = SwitchRect(r);
                using (GraphicsPath p = Gfx.Round(new RectangleF(sw.X, sw.Y, sw.Width, sw.Height), 11f))
                using (SolidBrush b = new SolidBrush(on ? Theme.Accent1 : Color.FromArgb(214, 222, 234)))
                    g.FillPath(b, p);
                float kx = on ? sw.Right - 12 : sw.X + 12;
                using (SolidBrush kb = new SolidBrush(Color.White))
                    g.FillEllipse(kb, kx - 9, sw.Y + 2, 18, 18);
            }

            // 风：名字 + 滑杆 + 现在的风力，风本身看不见，只看得见雨和雾被它带偏
            {
                Rectangle r = _rWind;
                RectangleF rf = new RectangleF(r.X, r.Y, r.Width, r.Height);
                using (GraphicsPath p = Gfx.Round(rf, 11f))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(245, 248, 253)))
                    g.FillPath(b, p);
                using (GraphicsPath p = Gfx.Round(rf, 11f))
                using (Pen pen = new Pen(Color.FromArgb(232, 237, 245), 1f))
                    g.DrawPath(pen, p);
                TextRenderer.DrawText(g, "风", Theme.BodyBold,
                    new Rectangle(r.X + 14, r.Y, 56, r.Height), Color.FromArgb(56, 66, 86), L);

                float wv = Math.Abs(Motion.Wind);
                Rectangle tr = _rWindTrack;
                RectangleF bar = new RectangleF(tr.X, tr.Y - 2f, tr.Width, 10f);
                using (GraphicsPath p = Gfx.Round(bar, 5f))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(228, 233, 242)))
                    g.FillPath(b, p);
                if (wv > 0.004f)                                    // 一条杠：填多少就是多少风量
                {
                    float fw = Math.Max(6f, bar.Width * wv);
                    using (GraphicsPath p = Gfx.Round(new RectangleF(bar.X, bar.Y, fw, bar.Height), 5f))
                    using (LinearGradientBrush b = new LinearGradientBrush(
                        new RectangleF(bar.X, bar.Y, fw, bar.Height),
                        Gfx.Shift(Theme.Accent1, 0f, -0.06f), Theme.Accent1, 0f))
                        g.FillPath(b, p);
                    using (SolidBrush tip = new SolidBrush(Color.FromArgb(120, 255, 255, 255)))
                        g.FillRectangle(tip, bar.X + fw - 1.5f, bar.Y + 1f, 1.5f, bar.Height - 2f);
                }
                if (_dragWind)
                    using (Pen hp = new Pen(Color.FromArgb(60, Theme.Accent1), 3f))
                        using (GraphicsPath p = Gfx.Round(new RectangleF(bar.X, bar.Y - 2f, bar.Width, bar.Height + 4f), 7f))
                            g.DrawPath(hp, p);

                string wtxt;
                float aw = wv;
                wtxt = aw < 0.005f ? "无风" : ((int)Math.Round(aw * 100) + "%");
                TextRenderer.DrawText(g, wtxt, Theme.Subtle,
                    new Rectangle(tr.Right + 8, r.Y, r.Right - tr.Right - 18, r.Height),
                    aw < 0.02f ? Color.FromArgb(150, 156, 168) : Gfx.Shift(Theme.Accent1, 0f, -0.22f), L);
            }

            // 页脚：推荐组合 / 已选数量 / 全部关闭
            Color recInk = Gfx.Shift(Theme.Accent1, 0f, -0.26f);
            RectangleF rrf = new RectangleF(_rRec.X, _rRec.Y, _rRec.Width, _rRec.Height);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(_hotBtn == 1 ? 44 : 26, Theme.Accent1)))
                using (GraphicsPath p = Gfx.Round(rrf, 10f)) g.FillPath(b, p);
            using (Pen pen = new Pen(Color.FromArgb(_hotBtn == 1 ? 160 : 100, Theme.Accent1), 1f))
                using (GraphicsPath p = Gfx.Round(rrf, 10f)) g.DrawPath(pen, p);
            TextRenderer.DrawText(g, "推荐组合", Theme.Subtle, _rRec, recInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            RectangleF nrf = new RectangleF(_rNone.X, _rNone.Y, _rNone.Width, _rNone.Height);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(_hotBtn == 2 ? 246 : 240, _hotBtn == 2 ? 241 : 245, _hotBtn == 2 ? 248 : 251)))
                using (GraphicsPath p = Gfx.Round(nrf, 10f)) g.FillPath(b, p);
            using (Pen pen = new Pen(Color.FromArgb(230, 236, 245), 1f))
                using (GraphicsPath p = Gfx.Round(nrf, 10f)) g.DrawPath(pen, p);
            TextRenderer.DrawText(g, "全部关闭", Theme.Subtle, _rNone, Color.FromArgb(110, 122, 140),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            string cnt = Motion.ActiveCount == 0 ? "已关闭" : "已选 " + Motion.ActiveCount + " 种";
            TextRenderer.DrawText(g, cnt, Theme.Subtle,
                new Rectangle(_rRec.Right + 8, _rRec.Y, _rNone.X - _rRec.Right - 16, _rRec.Height),
                Color.FromArgb(150, 156, 168),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_drag)
            {
                Point d = Control.MousePosition;
                Location = new Point(_dragWin.X + d.X - _dragScreen.X, _dragWin.Y + d.Y - _dragScreen.Y);
                return;
            }
            int hot = -1;
            for (int i = 0; i < _rows.Length; i++) if (_rows[i].Contains(e.Location)) { hot = i; break; }
            int hr = -1;
            for (int k = 0; k < 4; k++) if (_rainChips[k].Contains(e.Location)) { hr = k; break; }
            int hb = _rRec.Contains(e.Location) ? 1 : (_rNone.Contains(e.Location) ? 2 : 0);
            if (hot != _hot || hb != _hotBtn || hr != _hotRain) { _hot = hot; _hotBtn = hb; _hotRain = hr; Invalidate(); }
            if (_dragWind) { SetWindFromX(e.X); return; }
            Cursor = (hot >= 0 || hb > 0 || _rClose.Contains(e.Location) || _rWind.Contains(e.Location))
                     ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hot != -1 || _hotBtn != 0 || _hotRain != -1) { _hot = -1; _hotBtn = 0; _hotRain = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            if (_rWind.Contains(e.Location))
            {
                _dragWind = true;                              // 抓滑杆就改风：点一下定风，按住可以拖
                Capture = true;                                // 拖到面板外面也接着算，不中断
                SetWindFromX(e.X);
                return;
            }
            if (e.Y < HeadH)
            {
                if (_rClose.Contains(e.Location)) { Close(); return; }
                _drag = true;
                _dragScreen = Control.MousePosition;
                _dragWin = Location;
                return;
            }
            for (int i = 0; i < _rows.Length; i++)
            {
                if (!_rows[i].Contains(e.Location)) continue;
                if (i == Motion.Count - 1)
                {
                    // 雨：点档位就是选档并打开；再点当前档位就关掉下雨
                    for (int k = 0; k < 4; k++)
                    {
                        if (!_rainChips[k].Contains(e.Location)) continue;
                        if (Motion.On(i) && Motion.RainLevel == k) Motion.Set(i, false);
                        else { Motion.RainLevel = k; Motion.Set(i, true); }
                        if (OnChanged != null) OnChanged();
                        Invalidate();
                        return;
                    }
                }
                // 真透明主题里不让开太阳：那个效果在抠图窗上根本画不出来
                if (i == 6 && Theme.ClearGlass) return;
                Motion.Set(i, !Motion.On(i));
                if (OnChanged != null) OnChanged();
                Invalidate();
                return;
            }
            if (_rRec.Contains(e.Location))
            {
                Motion.Mask = (1 << 0) | (1 << 1) | (1 << 2);      // 流光 + 呼吸 + 极光
                if (OnChanged != null) OnChanged();
                Invalidate();
            }
            else if (_rNone.Contains(e.Location))
            {
                Motion.Mask = 0;
                if (OnChanged != null) OnChanged();
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _drag = false;
            if (_dragWind) { _dragWind = false; Capture = false; }
            Invalidate();
        }

        /// <summary>滚轮微调：每一格 1%，无极地一点点拧；双击回到无风。</summary>
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_rWind.Contains(e.Location))
            {
                float v = Math.Abs(Motion.Wind) + (e.Delta > 0 ? 0.01f : -0.01f);
                if (v > 1f) v = 1f; else if (v < 0f) v = 0f;
                if (v < 0.005f) v = 0f;
                Motion.Wind = v;
                if (OnChanged != null) OnChanged();
                Invalidate();
                return;
            }
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (_rWind.Contains(e.Location))                  // 双击「风」这一行 = 直接归零
            {
                Motion.Wind = 0f;
                if (OnChanged != null) OnChanged();
                Invalidate();
                return;
            }
            base.OnMouseDoubleClick(e);
        }

        /// <summary>滑杆上的位置换成风力：中间是 0，两端是 ±1，靠得太近就吸回正中。</summary>
        private void SetWindFromX(int x)
        {
            Rectangle tr = _rWindTrack;
            float v = (x - tr.X) / (float)tr.Width;               // 一条杠：最左 0，最右满风
            if (v > 1f) v = 1f; else if (v < 0f) v = 0f;
            if (v < 0.012f) v = 0f;                               // 只留一像素的死区，其余连续
            Motion.Wind = v;
            if (OnChanged != null) OnChanged();
            Invalidate();
        }

        /// <summary>拖动时不许把风“吸”回去：只在点下去那一刻判断一次。</summary>
        private static float NearestSeat(float v) { return Math.Abs(v) < 0.06f ? 0f : v; }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Close();
            base.OnKeyDown(e);
        }
    }

    internal sealed class MainForm : Form
    {
        private readonly Engine _engine = new Engine();
        private MiniForm _mini;

        private NumBox _numInterval, _numHold, _numCount, _numDelay, _numDuration, _numX, _numY;
        private bool _alwaysTop;
        private int _mouseBtn;                 // 0 左键 / 1 右键 / 2 中键
        private bool _dblClick, _fixedPos;
        private int _hotSeg = -1;              // 悬停分段：0-2 鼠标键，3-4 点击方式
        private int _hotChip = -1;             // 悬停小胶囊：0 拾取坐标，1 置顶
        private Rectangle[] _segBtn;           // 单击 / 双击 两段
        private Rectangle _rPickChip, _rDblChip, _rTopChip, _rTrChip;        private WinTimer _pickTimer;
        private int _pickLeft;
        private int _savedX, _savedY;          // 启动时先从配置读出坐标，等 BuildUi 后再填进输入框
        private FlatButton _btnOnce, _btnToggle, _btnMini, _btnExit, _btnTheme;
        private int _themeIdx = -1;            // 当前用的主题序号，-1 表示自定义颜色
        private StatusPill _pill;
        private TextBox _txtLog;
        private WinTimer _hotkeyTimer, _countdownTimer;

        private int HeaderH = Zoom.S(76);
        private int Pad = Zoom.S(20);

        private Rectangle _rWinClose, _rWinMin;
        private int _hotWinBtn;

        private bool _pendingStart;
        private int _remainSeconds;
        private WinTimer _fadeOutTimer;
        private Point _fadeOutHome;
        private double _fadeOutK, _fadeDx, _fadeDy;
        private double _pendingIntervalMs;
        private int _pendingHold, _pendingCount;
        private double _pendingDuration;
        private int _pendingBtn;
        private bool _pendingDbl, _pendingFixed;
        private int _pendingPx, _pendingPy;

        private int _lastCount;
        private int _totalCount;
        private int _baseCount;
        private double _accumSeconds;
        private DateTime _segStart = DateTime.Now;
        private bool _resuming;

        private Rectangle _cardParams, _cardLook, _cardLog;
        private Rectangle _rTrack;
        private NumBox _numOpacity;
        private bool _syncingOpacity;
        // 色系分组：起始索引 / 个数 / 名称 / 组内首行相对 Y
        private static readonly int[] GroupStart = { 0, 8, 18, 25, 32, 37, 43 };
        private static readonly int[] GroupCount = { 8, 10, 7, 7, 5, 6, 8 };
        private static readonly string[] GroupName = { "蓝", "青绿", "黄橙", "红粉", "紫", "棕灰", "霓虹" };
        private static readonly int[] GroupY = { 40, 66, 108, 134, 160, 186, 212 };
        private Rectangle[] _swatches;
        private int _hotSwatch = -1;
        private Color _customColor = Color.Empty;
        private bool _hasCustom;
        private Color _miniAccent = Color.FromArgb(23, 191, 160);   // 小窗单独的主色
        private Color _miniCustom = Color.Empty;                    // 小窗的自定义色
        private bool _hasMiniCustom;
        private bool _editMini;                                     // 色板当前编辑的是不是小窗颜色
        private bool _miniAccentSet;                                // 配置里有没有存过小窗色
        private WinTimer _colorTimer;
        private double _colorT = 1.0;
        private Color _colorFrom, _colorTo;
        /// <summary>开真透明之前的颜色，关掉时还原用。</summary>
        private Color _accentPreClear = Color.FromArgb(170, 202, 232);
        private bool _hotSlider, _dragSlider;
        private double _miniOpacity = 0.88;
        private Point _miniPos = Point.Empty;
        private bool _headLight;              // 当前主色偏亮 → 标题条改用深色文字
        private Color _headFg, _headSub, _headIcon;
        private WinTimer _fxTimer;            // 动态主题帧
        private DateTime _fxLast = DateTime.Now;
        private FxPanelForm _fxPanel;
        private bool _exitFading, _exitReady;
        private double _exitK;
        private int _exitTop0;
        private WinTimer _exitTimer;
        private Form _exitTarget;
        private FlatButton _btnCustom;
        private FlatButton _btnInvert;
        private WinTimer _fadeTimer;
        private bool _wasMin;                 // 刚从任务栏最小化状态回来
        private WinTimer _restoreTimer;       // 还原时的淡入动画
        private WinTimer _backFromMiniGuard;  // 从小窗回来卡住时的兜底
        private Rectangle[] _segPos;           // 跟随鼠标 / 固定坐标 两段
        private int[] _rowY;

        public double ElapsedSeconds
        {
            get
            {
                double extra = _engine.Running ? (DateTime.Now - _segStart).TotalSeconds : 0;
                return _accumSeconds + extra;
            }
        }

        public MainForm()
        {
            Text = "鼠标模拟器 " + AppInfo.Version;
            Font = Theme.BodyZ;
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            // 横版：参数卡在左，色彩卡 + 运行日志在右，下面一排按钮 + 状态条
            ClientSize = new Size(Zoom.S(1040), Zoom.S(540));
            BackColor = Color.FromArgb(246, 248, 252);
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);

            LoadSettings();
            if (!_miniAccentSet) _miniAccent = Theme.Accent1;

            Theme.MiniAccent = _miniAccent;
            BuildUi();

            _numX.Value = _savedX;
            _numY.Value = _savedY;

            _engine.Ticked += OnTicked;
            _engine.Stopped += OnStopped;

            _hotkeyTimer = new WinTimer { Interval = 60 };
            _hotkeyTimer.Tick += HotkeyTick;
            _hotkeyTimer.Start();

            _countdownTimer = new WinTimer { Interval = 1000 };
            _countdownTimer.Tick += CountdownTick;

            _pickTimer = new WinTimer { Interval = 1000 };
            _pickTimer.Tick += PickTick;

            // 动态主题：慢速帧，够顺滑又几乎不占 CPU（约 9 帧/秒）
            _fxTimer = new WinTimer { Interval = 110 };
            _fxTimer.Tick += FxTick;
            if (Motion.ActiveCount > 0 || Theme.Glass) { _fxLast = DateTime.Now; _fxTimer.Start(); }
            ApplyPosUi();

            // 从任务栏（状态栏）点图标还原时也走一段淡入，避免硬弹出
            Resize += delegate(object s, EventArgs re)
            {
                if (WindowState == FormWindowState.Minimized)
                {
                    _wasMin = true;
                    if (_restoreTimer != null) _restoreTimer.Stop();
                    Opacity = 1.0;
                }
                else if (_wasMin)
                {
                    _wasMin = false;
                    PlayRestoreFade();
                }
            };

            FormClosing += delegate(object s, FormClosingEventArgs ce)
            {
                // 先播一段淡出动画，播完再真正关
                if (!_exitReady)
                {
                    ce.Cancel = true;
                    if (!_exitFading) StartExitFade();
                    return;
                }

                if (_backFromMiniGuard != null) _backFromMiniGuard.Stop();
                _engine.Stop("关闭窗口");
                _hotkeyTimer.Stop();
                if (_fadeOutTimer != null) _fadeOutTimer.Stop();
                if (_exitTimer != null) _exitTimer.Stop();
                if (_mini != null) { _mini.Close(); _mini.Dispose(); }
            };

            Log(AppInfo.Display + " 已启动。");
            Log("F10 开始/暂停，F11 急停，点「小窗」切成悬浮窗。");
            // 关键：在窗口第一次出现之前就设成全透明，否则会先完整闪一帧再淡入
            Opacity = 0.0;
        }

        // 退出：当前显示的那个窗口淡出并微微下沉，播完再真正关闭
        private void StartExitFade()
        {
            _exitFading = true;
            _exitTarget = (_mini != null && !_mini.IsDisposed && _mini.Visible) ? (Form)_mini : (Form)this;
            _exitK = 0.0;
            _exitTop0 = _exitTarget.Top;
            _exitTimer = new WinTimer { Interval = 16 };
            _exitTimer.Tick += delegate
            {
                _exitK += 0.022;              // 16ms 一帧，约 45 帧 ≈ 720ms，慢一点更从容
                if (_exitK >= 1.0)
                {
                    _exitTimer.Stop();
                    _exitTimer = null;
                    _exitReady = true;
                    try { _exitTarget.Opacity = 1.0; } catch { }
                    Close();
                    return;
                }
                try
                {
                    double e = _exitK * _exitK;                 // 先慢后快，末尾干脆地消失
                    _exitTarget.Opacity = 1.0 - e;
                    _exitTarget.Top = _exitTop0 + (int)(18 * e); // 一共下沉 18px
                }
                catch { }
            };
            _exitTimer.Start();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                if (!Theme.ClearGlass)
                    cp.ClassStyle |= 0x00020000;    // CS_DROPSHADOW（真透明时不要，否则影子会罩出一圈灰）
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (GraphicsPath p = Gfx.Round(new RectangleF(0, 0, Width, Height), 14f))
                Region = new Region(p);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _btnToggle.Focus();          // 避免启动时数字框被整段选中
            FadeIn();
            // 真透明：淡入结束后再算一次透明形状，免得启动时卡片被裁掉
            if (Theme.ClearGlass)
            {
                WinTimer tk = new WinTimer { Interval = 360 };
                tk.Tick += delegate { tk.Stop(); tk.Dispose(); ReapplyClearKey(); };
                tk.Start();
            }
            // 自检用：MOUSE_OPEN=gallery 启动后直接弹主题馆
            string open = Environment.GetEnvironmentVariable("MOUSE_OPEN");
            if (open == "gallery")
                BeginInvoke((MethodInvoker)delegate { OpenThemeGallery(); });
            else if (open == "mini")
                BeginInvoke((MethodInvoker)delegate { ShowMini(); });
        }

        // ---------------- 布局 ----------------

        private void BuildUi()
        {
            _rWinClose = new Rectangle(ClientSize.Width - Zoom.S(46), Zoom.S(20), Zoom.S(34), Zoom.S(30));
            _rWinMin = new Rectangle(_rWinClose.X - Zoom.S(38), Zoom.S(20), Zoom.S(34), Zoom.S(30));

            // 横版三块：左边参数卡竖到底，右边上半是色彩卡、下半是运行日志
            int cardW = Zoom.S(464);
            int lookX = Pad + cardW + Zoom.S(16);
            int lookW = ClientSize.Width - Pad - lookX;

            _cardParams = new Rectangle(Pad, Zoom.S(86), cardW, Zoom.S(366));
            _cardLook = new Rectangle(lookX, Zoom.S(86), lookW, Zoom.S(276));
            _cardLog = new Rectangle(lookX, Zoom.S(372), lookW, Zoom.S(90));

            // 色板按色系分 6 组，每组左侧带组名；倒数第二格是「透明玻璃」，末尾是自定义取色格
            _swatches = new Rectangle[Theme.Swatches.Length + 2];
            int sx = _cardLook.X + Zoom.S(100);
            for (int gi = 0; gi < GroupStart.Length; gi++)
            {
                int y0 = _cardLook.Y + Zoom.S(GroupY[gi]);
                for (int j = 0; j < GroupCount[gi]; j++)
                {
                    int i = GroupStart[gi] + j;
                    _swatches[i] = new Rectangle(sx + (j % 8) * Zoom.S(30), y0 + (j / 8) * Zoom.S(26), Zoom.S(18), Zoom.S(18));
                }
            }
            // 透明玻璃占紫组那行剩下来的空位（第 6 格），一眼能看到又不用改整块版面
            _swatches[Theme.Swatches.Length] = new Rectangle(sx + 5 * Zoom.S(30),
                _cardLook.Y + Zoom.S(GroupY[4]), Zoom.S(18), Zoom.S(18));
            _swatches[Theme.Swatches.Length + 1] = new Rectangle(sx + 6 * Zoom.S(30), _cardLook.Y + Zoom.S(GroupY[5]), Zoom.S(18), Zoom.S(18));

            // 小窗透明度滑杆
            _rTrack = new Rectangle(_cardLook.X + Zoom.S(112), _cardLook.Y + Zoom.S(248), Zoom.S(176), Zoom.S(8));

            // 滑杆右侧：可直接填数字（0.55 – 1.00，最大 1）
            _numOpacity = new NumBox
            {
                Location = new Point(_cardLook.X + Zoom.S(302), _cardLook.Y + Zoom.S(244)),
                Width = Zoom.S(98),
                Min = 0.55m,
                Max = 1m,
                Decimals = 2
            };
            _numOpacity.BackColor = Theme.FieldBg;
            _numOpacity.Value = (decimal)_miniOpacity;
            _numOpacity.TextChanged += delegate { ApplyOpacityFromBox(); };
            _numOpacity.GotFocus += delegate { Invalidate(_cardLook); };
            _numOpacity.LostFocus += delegate { Invalidate(_cardLook); };
            Controls.Add(_numOpacity);

            _rowY = new int[8];
            for (int i = 0; i < 8; i++) _rowY[i] = _cardParams.Y + Zoom.S(40) + i * Zoom.S(40);

            int labelX = _cardParams.X + Zoom.S(20);
            int fieldX = _cardParams.X + Zoom.S(246);

            AddLabel("间隔（秒）", labelX, _rowY[0]);
            _numInterval = AddNum(fieldX, _rowY[0], 0.01m, 3600m, 2, 0.1m);

            AddLabel("按住时长（毫秒）", labelX, _rowY[1]);
            _numHold = AddNum(fieldX, _rowY[1], 1m, 2000m, 0, 20m);

            AddLabel("次数（0 = 无限）", labelX, _rowY[2]);
            _numCount = AddNum(fieldX, _rowY[2], 0m, 100000000m, 0, 0m);

            AddLabel("开始前延迟（秒）", labelX, _rowY[3]);
            _numDelay = AddNum(fieldX, _rowY[3], 0m, 600m, 0, 3m);

            AddLabel("跑多久（分钟，0 = 不限）", labelX, _rowY[4]);
            _numDuration = AddNum(fieldX, _rowY[4], 0m, 1440m, 0, 1m);

            AddLabel("鼠标键", labelX, _rowY[5]);
            _segBtn = new Rectangle[3];
            for (int i = 0; i < 3; i++)
                _segBtn[i] = new Rectangle(fieldX + i * Zoom.S(60), _rowY[5] + Zoom.S(5), Zoom.S(54), Zoom.S(30));

            AddLabel("点击位置", labelX, _rowY[6]);
            _segPos = new Rectangle[2];
            _segPos[0] = new Rectangle(fieldX, _rowY[6] + Zoom.S(5), Zoom.S(84), Zoom.S(30));
            _segPos[1] = new Rectangle(fieldX + Zoom.S(90), _rowY[6] + Zoom.S(5), Zoom.S(84), Zoom.S(30));

            AddLabel("固定坐标", labelX, _rowY[7]);
            _numX = new NumBox
            {
                Location = new Point(fieldX + Zoom.S(23), _rowY[7] + Zoom.S(12)),
                Width = Zoom.S(52),
                Min = 0m,
                Max = 9999m,
                Decimals = 0
            };
            _numX.Value = 0m;
            Controls.Add(_numX);

            _numY = new NumBox
            {
                Location = new Point(fieldX + Zoom.S(113), _rowY[7] + Zoom.S(12)),
                Width = Zoom.S(52),
                Min = 0m,
                Max = 9999m,
                Decimals = 0
            };
            _numY.Value = 0m;
            Controls.Add(_numY);

            // 标题行右侧三枚小胶囊：拾取坐标 / 双击 / 置顶
            _rTopChip = new Rectangle(_cardParams.Right - Zoom.S(20) - Zoom.S(58), _cardParams.Y + Zoom.S(8), Zoom.S(58), Zoom.S(26));
            _rDblChip = new Rectangle(_rTopChip.Left - Zoom.S(8) - Zoom.S(58), _cardParams.Y + Zoom.S(8), Zoom.S(58), Zoom.S(26));
            _rPickChip = new Rectangle(_rDblChip.Left - Zoom.S(8) - Zoom.S(88), _cardParams.Y + Zoom.S(8), Zoom.S(88), Zoom.S(26));
            // 真透明：单独一颗胶囊，随时一键开关，不用跑主题馆
            _rTrChip = new Rectangle(_rPickChip.Left - Zoom.S(8) - Zoom.S(64), _cardParams.Y + Zoom.S(8), Zoom.S(64), Zoom.S(26));

            int by = Zoom.S(470);
            _btnOnce = MakeButton("点一次", Pad, by, Zoom.S(96), false);
            _btnOnce.Click += delegate { DoOnce(); };

            _btnToggle = MakeButton("开始（F10）", Pad + Zoom.S(104), by, Zoom.S(168), true);
            _btnToggle.Click += delegate { Toggle(); };

            _btnMini = MakeButton("小窗", Pad + Zoom.S(280), by, Zoom.S(96), false);
            _btnMini.Click += delegate { ShowMini(); };

            _btnExit = MakeButton("退出", Pad + Zoom.S(384), by, Zoom.S(56), false);
            _btnExit.Fill1 = Color.FromArgb(255, 240, 240);
            _btnExit.Fill2 = Color.FromArgb(255, 232, 232);
            _btnExit.TextColor = Color.FromArgb(200, 64, 64);
            _btnExit.BorderColor = Color.FromArgb(250, 214, 214);
            _btnExit.Click += delegate { Close(); };

            _btnCustom = new FlatButton();
            _btnCustom.Text = "自定义…";
            _btnCustom.Location = new Point(_cardLook.Right - Zoom.S(20) - Zoom.S(96), _cardLook.Y + Zoom.S(8));
            _btnCustom.Size = new Size(Zoom.S(96), Zoom.S(26));
            _btnCustom.Fill1 = Color.White;
            _btnCustom.Fill2 = Color.FromArgb(247, 249, 253);
            _btnCustom.TextColor = Color.FromArgb(60, 72, 92);
            _btnCustom.BorderColor = Color.FromArgb(226, 232, 243);
            _btnCustom.Radius = 9;
            _btnCustom.Font = Theme.BtnZ;
            _btnCustom.Click += delegate { PickCustomAccent(); };
            Controls.Add(_btnCustom);

            _btnInvert = new FlatButton();
            _btnInvert.Text = "反转";
            _btnInvert.Location = new Point(_btnCustom.Left - Zoom.S(8) - Zoom.S(68), _cardLook.Y + Zoom.S(8));
            _btnInvert.Size = new Size(Zoom.S(68), Zoom.S(26));
            _btnInvert.Fill1 = Color.White;
            _btnInvert.Fill2 = Color.FromArgb(247, 249, 253);
            _btnInvert.TextColor = Color.FromArgb(60, 72, 92);
            _btnInvert.BorderColor = Color.FromArgb(226, 232, 243);
            _btnInvert.Radius = 9;
            _btnInvert.Font = Theme.BtnZ;
            _btnInvert.Click += delegate { InvertAccent(); };
            Controls.Add(_btnInvert);

            // 主题颜色入口：自成一套配色，单独放一个馆里挑
            _btnTheme = new FlatButton();
            _btnTheme.Text = "主题";
            _btnTheme.Location = new Point(_btnInvert.Left - Zoom.S(8) - Zoom.S(62), _cardLook.Y + Zoom.S(8));
            _btnTheme.Size = new Size(Zoom.S(62), Zoom.S(26));
            _btnTheme.Fill1 = Color.White;
            _btnTheme.Fill2 = Color.FromArgb(247, 249, 253);
            _btnTheme.TextColor = Color.FromArgb(60, 72, 92);
            _btnTheme.BorderColor = Color.FromArgb(226, 232, 243);
            _btnTheme.Radius = 9;
            _btnTheme.Font = Theme.BtnZ;
            _btnTheme.Click += delegate { OpenThemeGallery(); };
            Controls.Add(_btnTheme);

            _pill = new StatusPill
            {
                Text = "待机中 · F10 开始/暂停，F11 急停",
                Location = new Point(_cardLook.X, Zoom.S(475)),
                Size = new Size(_cardLook.Width, Zoom.S(30)),
                Font = Theme.BodyZ,
                FxText = "动效 · " + Motion.Describe()
            };
            _pill.FxClick += OpenFxPanel;
            _pill.RainClick += CycleRain;
            SyncRainPill();
            Controls.Add(_pill);

            _txtLog = new TextBox
            {
                Location = new Point(_cardLog.X + Zoom.S(16), _cardLog.Y + Zoom.S(34)),
                Size = new Size(_cardLog.Width - Zoom.S(32), _cardLog.Height - Zoom.S(44)),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.None,
                BackColor = Color.FromArgb(26, 30, 38),
                ForeColor = Color.FromArgb(174, 188, 208),
                BorderStyle = BorderStyle.None,
                Font = Theme.LogZ
            };
            Controls.Add(_txtLog);
        }

        private void AddLabel(string text, int x, int y)
        {
            Size sz = TextRenderer.MeasureText(text, Theme.BodyZ);
            TxtLabel lb = new TxtLabel
            {
                Text = text,
                Location = new Point(x, y + Zoom.S(6)),
                Size = new Size(sz.Width + Zoom.S(2), Zoom.S(22)),
                ForeColor = Theme.SubText,
                Font = Theme.BodyZ
            };
            Controls.Add(lb);
        }

        /// <summary>
        /// 行标签：普通主题就是一行灰字；真透明主题下自己带白边，压在照片壁纸上也认得出。
        /// </summary>
        private sealed class TxtLabel : Control
        {
            public TxtLabel()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor
                    | ControlStyles.OptimizedDoubleBuffer, true);
                BackColor = Color.Transparent;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                if (Theme.ClearGlass)
                {
                    // 真透明：用灰度抗锯齿画，免得 ClearType 的彩色边压在照片上像重影
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    using (SolidBrush sh = new SolidBrush(Color.FromArgb(215, 255, 255, 255)))
                        g.DrawString(Text, Font, sh, 1f, 1f);
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(58, 72, 94)))
                        g.DrawString(Text, Font, sb, 0f, 0f);
                }
                else
                {
                    TextRenderer.DrawText(g, Text, Font, new Point(0, 0), ForeColor, TextFormatFlags.NoPadding);
                }
            }
        }

        private NumBox AddNum(int x, int y, decimal min, decimal max, int decimals, decimal value)
        {
            NumBox n = new NumBox
            {
                Location = new Point(x + Zoom.S(10), y + Zoom.S(13)),
                Width = Zoom.S(178),
                Min = min,
                Max = max,
                Decimals = decimals
            };
            n.Value = value;
            Controls.Add(n);
            return n;
        }

        private FlatButton MakeButton(string text, int x, int y, int w, bool primary)
        {
            FlatButton b = new FlatButton();
            b.Text = text;
            b.Font = Theme.BtnZ;
            b.Location = new Point(x, y);
            b.Size = new Size(w, Zoom.S(44));
            b.Accent = primary;
            if (primary)
            {
                b.Fill1 = Theme.Accent1;
                b.Fill2 = Theme.Accent2;
                b.TextColor = Theme.OnAccent();
                b.Radius = 12;
            }
            else
            {
                b.Fill1 = Color.White;
                b.Fill2 = Color.FromArgb(247, 249, 253);
                b.TextColor = Color.FromArgb(60, 72, 92);
                b.BorderColor = Color.FromArgb(226, 232, 243);
                b.Radius = 12;
            }
            Controls.Add(b);
            return b;
        }

        // ---------------- 绘制 ----------------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // 真透明：整块底先刷成抠图键色，刷成这个色的像素会变成“洞”，桌面直接从洞里透出来
            if (Theme.ClearGlass)
            {
                using (SolidBrush kb = new SolidBrush(Theme.ClearKey))
                    g.FillRectangle(kb, ClientRectangle);
                // 真透明里也能起雾：抖成细点画，桌面从缝里还是看得见（太阳不参与，只雨跟雾）
                Fog.DrawClear(g, Width, Height);
            }
            else
            {
            // 底色：雨雾压灰压暗，太阳偏暖提亮，两样同开就是雨后放晴的冷暖中和
            Color bgTop = Color.FromArgb(250, 251, 254);
            Color bgBot = Color.FromArgb(236, 241, 250);
            if (Motion.Mist > 0.001f)
            {
                bgTop = Gfx.Mix(bgTop, Color.FromArgb(228, 234, 242), 0.55f * Motion.Mist);
                bgBot = Gfx.Mix(bgBot, Color.FromArgb(214, 223, 235), 0.60f * Motion.Mist);
            }
            if (Motion.Warm > 0.001f)
            {
                bgTop = Gfx.Mix(bgTop, Color.FromArgb(255, 250, 239), 0.50f * Motion.Warm);
                bgBot = Gfx.Mix(bgBot, Color.FromArgb(255, 237, 213), 0.45f * Motion.Warm);
            }
            using (LinearGradientBrush bg = new LinearGradientBrush(
                new Rectangle(0, 0, Width, Height), bgTop, bgBot, 90f))
                g.FillRectangle(bg, ClientRectangle);

            // 两团柔光，营造磨砂感（冷暖随天气变）
            Color glowA = Color.FromArgb(64, 96, 152, 255);
            Color glowB = Color.FromArgb(46, 150, 110, 250);
            if (Motion.Mist > 0.001f)
            {
                glowA = Gfx.Mix(glowA, Color.FromArgb(64, 150, 162, 180), 0.75f * Motion.Mist);
                glowB = Gfx.Mix(glowB, Color.FromArgb(46, 136, 148, 164), 0.80f * Motion.Mist);
            }
            if (Motion.Warm > 0.001f)
            {
                glowA = Gfx.Mix(glowA, Color.FromArgb(72, 255, 206, 146), 0.65f * Motion.Warm);
                glowB = Gfx.Mix(glowB, Color.FromArgb(60, 255, 174, 94), 0.70f * Motion.Warm);
            }
            DrawGlow(g, new RectangleF(-150, -170, 460, 460), glowA);
            DrawGlow(g, new RectangleF(Width - 260, Height - 300, 460, 460), glowB);

            // 雾团：一大团灰白在水汽里慢慢平移，只在背景露出来的地方看得见
            if (Motion.Mist > 0.01f)
            {
                double mp = Motion.SunPhase * Math.PI * 2;
                float mx = (float)(Width * (0.34 + 0.16 * Math.Sin(mp + 0.8)));
                float my = (float)(Height * (0.40 + 0.05 * Math.Sin(mp * 0.7)));
                DrawGlow(g, new RectangleF(mx - 230, my - 150, 460, 300),
                    Color.FromArgb((int)(24 * Motion.Mist), 205, 216, 228));
            }

            // 玻璃主题：整窗也有一层流动的雾，只在卡片之间的空隙里露出来
            if (Theme.Glass)
            {
                using (GraphicsPath wp = Gfx.Round(new RectangleF(0, 0, Width, Height), 14f))
                    Fog.Draw(g, ClientRectangle, wp, 0.7f, 0.85f);
            }

            // 阳光：一片暖光在窗里缓慢游走，云影过时自然变淡
            if (Motion.Warm > 0.01f)
            {
                double sp = Motion.SunPhase * Math.PI * 2;
                float sx = (float)(Width * (0.66 + 0.09 * Math.Sin(sp)));
                float sy = (float)(HeaderH + 60 + 22 * Math.Sin(sp + 1.2));
                DrawGlow(g, new RectangleF(sx - 190, sy - 190, 380, 380),
                    Color.FromArgb((int)(38 * Motion.Warm), 255, 212, 148));
            }
            }

            // 顶部渐变条
            RectangleF hr = new RectangleF(0, 0, Width, HeaderH);

            // 玻璃主题：标题条先在自己身后发一层光，像隔着毛玻璃透出来的光
            if (Theme.Glass && !Theme.ClearGlass)
            {
                Color lit = Gfx.Mix(Color.White, Theme.Accent1Raw, 0.55f);
                for (int k = 0; k < 3; k++)
                {
                    float grow = 3f + k * 4f;
                    using (GraphicsPath gp = Gfx.TopRound(new RectangleF(-grow, -grow, Width + grow * 2, HeaderH + grow), 14f + grow))
                    using (Pen pen = new Pen(Color.FromArgb(20 - k * 5, lit), 3.2f))
                        g.DrawPath(pen, gp);
                }
            }

            // 真透明：标题条不留底色，只在图标和标题底下垫一块磨砂小牌子，
            // 字才在任意桌面上都看得清，也还能按着牌子拖窗
            if (Theme.ClearGlass)
            {
                RectangleF plate = new RectangleF(Zoom.S(12), Zoom.S(9),
                    Math.Min(Zoom.S(438), Width - Zoom.S(146)), Zoom.S(58));
                using (GraphicsPath pp = Gfx.Round(plate, 15f))
                using (SolidBrush pb = new SolidBrush(Color.FromArgb(214, 252, 253, 255)))
                    g.FillPath(pb, pp);
                using (GraphicsPath pp = Gfx.Round(plate, 15f))
                using (Pen pen = new Pen(Color.FromArgb(150, 255, 255, 255), 1.1f))
                    g.DrawPath(pen, pp);
                using (GraphicsPath pp = Gfx.Round(plate, 15f))
                using (Pen pen = new Pen(Color.FromArgb(46, 120, 140, 170), 1f))
                    g.DrawPath(pen, pp);
            }
            else
            using (GraphicsPath hp = Gfx.TopRound(hr, 14f))
            using (LinearGradientBrush hb = new LinearGradientBrush(
                new PointF(0, 0), new PointF(Width, HeaderH), Theme.Accent1, Theme.Accent2))
                g.FillPath(hb, hp);

            // 玻璃主题：斜着一道反光 + 顶边一条亮线，玻璃才有厚度
            if (Theme.Glass && !Theme.ClearGlass)
            {
                using (GraphicsPath hp = Gfx.TopRound(hr, 14f))
                {
                    GraphicsState gsx = g.Save();
                    g.SetClip(hp);
                    using (LinearGradientBrush sh = new LinearGradientBrush(
                        new RectangleF(0, 0, Math.Max(2, Width), Math.Max(4, HeaderH * 0.85f)),
                        Color.FromArgb(66, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                        g.FillRectangle(sh, 0, 0, Width, HeaderH * 0.85f);
                    using (LinearGradientBrush diag = new LinearGradientBrush(
                        new RectangleF(0, 0, Width, HeaderH), Color.FromArgb(36, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255), 20f))
                    {
                        PointF[] band = new PointF[]
                        {
                            new PointF(Width * 0.02f, 0), new PointF(Width * 0.34f, 0),
                            new PointF(Width * 0.18f, HeaderH), new PointF(-Width * 0.14f, HeaderH)
                        };
                        g.FillPolygon(diag, band);
                    }
                    g.Restore(gsx);
                }
                using (GraphicsPath hp = Gfx.TopRound(hr, 14f))
                using (Pen pen = new Pen(Color.FromArgb(176, 255, 255, 255), 1.2f))
                    g.DrawPath(pen, hp);

                // 玻璃上的雾：贴着标题条慢慢走，字画在雾上面，还是清楚的
                using (GraphicsPath fp = Gfx.TopRound(hr, 14f))
                    Fog.Draw(g, hr, fp, 1.9f, 1.05f);
            }

            // 天气感：雾天在标题条上罩一层薄雾，晴天从左上打一块暖光，光斑随云影变淡
            if (!Theme.ClearGlass && (Motion.Mist > 0.01f || Motion.Warm > 0.01f))
            {
                using (GraphicsPath hp2 = Gfx.TopRound(hr, 14f))
                {
                    GraphicsState ws = g.Save();
                    g.SetClip(hp2);
                    if (Motion.Mist > 0.01f)
                        using (SolidBrush vb = new SolidBrush(Color.FromArgb((int)(58 * Motion.Mist), 224, 232, 241)))
                            g.FillRectangle(vb, hr);
                    if (Motion.Warm > 0.01f)
                    {
                        double sp = Motion.SunPhase * Math.PI * 2;
                        float hx = (float)(Width * (0.30 + 0.12 * Math.Sin(sp)));
                        DrawGlow(g, new RectangleF(hx - 190, -110, 380, 380),
                            Color.FromArgb((int)(92 * Motion.Warm), 255, 226, 172));
                    }
                    g.Restore(ws);
                }
            }

            // 标题条文字色按“白/深谁更清楚”来选（金色、黄绿色这类中间调不再硬压白字）；
            // 用原始色判断，动态主题摆动时字色不跳
            Color headMid = Gfx.Mix(Theme.Accent1Raw, Theme.Accent2Raw, 0.5f);
            _headFg = Theme.InkOn(headMid);
            _headLight = (_headFg.R < 128);
            if (_headLight)
            {
                _headFg = Color.FromArgb(24, 28, 38);
                _headSub = Gfx.Mix(Color.FromArgb(48, 54, 66), headMid, 0.14f);   // 副标题跟着主色微调，别发灰
                _headIcon = Color.FromArgb(40, 46, 60);
            }
            else
            {
                _headSub = Gfx.Mix(Color.White, headMid, 0.16f);                  // 深底上副标题只压一点点主色，保持清楚
                _headIcon = Color.FromArgb(232, 240, 255);
            }

            // 标题条里的柔光
            if (!Theme.ClearGlass)
            using (GraphicsPath hp = Gfx.TopRound(hr, 14f))
            {
                Region old = g.Clip;
                g.SetClip(hp);
                if (_headLight)
                    DrawGlow(g, new RectangleF(Width - 210, -120, 340, 340), Color.FromArgb(26, 40, 46, 60));
                else
                    DrawGlow(g, new RectangleF(Width - 210, -120, 340, 340), Color.FromArgb(70, 255, 255, 255));
                g.Clip = old;
            }

            DrawMouseMark(g, new RectangleF(Zoom.S(24), Zoom.S(18), Zoom.S(40), Zoom.S(40)));

            TextRenderer.DrawText(g, "鼠标模拟器", Theme.TitleZ, new Point(Zoom.S(78), Zoom.S(20)), _headFg, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "自动连点鼠标 · F10 开始/暂停 · F11 应急停止", Theme.SubtleZ,
                new Point(Zoom.S(79), Zoom.S(46)), _headSub, TextFormatFlags.NoPadding);

            DrawVersionBadge(g);
            DrawWindowButtons(g);

            // 卡片
            DrawCard(g, _cardParams, "点击参数");
            DrawCard(g, _cardLook, "");
            DrawCard(g, _cardLog, "运行日志");

            // 输入框底衬：前 5 行数字 + 坐标两格
            for (int i = 0; i < 5; i++)
                DrawField(g, new RectangleF(_cardParams.X + Zoom.S(246), _rowY[i] + Zoom.S(3), Zoom.S(196), Zoom.S(34)));
            DrawField(g, new RectangleF(_cardParams.X + Zoom.S(260), _rowY[7] + Zoom.S(3), Zoom.S(70), Zoom.S(34)));
            DrawField(g, new RectangleF(_cardParams.X + Zoom.S(350), _rowY[7] + Zoom.S(3), Zoom.S(70), Zoom.S(34)));

            TextRenderer.DrawText(g, "X", Theme.BodyBoldZ, new Rectangle(_cardParams.X + Zoom.S(242), _rowY[7], Zoom.S(18), Zoom.S(40)),
                _fixedPos ? Theme.SubText : Color.FromArgb(186, 194, 208),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "Y", Theme.BodyBoldZ, new Rectangle(_cardParams.X + Zoom.S(332), _rowY[7], Zoom.S(18), Zoom.S(40)),
                _fixedPos ? Theme.SubText : Color.FromArgb(186, 194, 208),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // 鼠标键 / 点击位置：自绘分段按钮
            string[] btnNames = { "左键", "右键", "中键" };
            for (int i = 0; i < 3; i++)
                DrawSeg(g, _segBtn[i], btnNames[i], _mouseBtn == i, _hotSeg == i);

            string[] posNames = { "跟随光标", "固定坐标" };
            for (int i = 0; i < 2; i++)
                DrawSeg(g, _segPos[i], posNames[i], _fixedPos == (i == 1), _hotSeg == 3 + i);

            // 标题行小胶囊
            DrawChip(g, _rPickChip, "拾取坐标", false, _hotChip == 0);
            DrawChip(g, _rDblChip, "双击", _dblClick, _hotChip == 1);
            DrawChip(g, _rTopChip, "置顶", _alwaysTop, _hotChip == 2);
            DrawChip(g, _rTrChip, "真透明", Theme.ClearGlass, _hotChip == 3);

            DrawLookCard(g);

            // 雨：最后画，落在卡片/按钮/状态条的顶面上，不穿过去也不压字
            DrawRain(g);
            DrawSteam(g);          // 雨 + 太阳：被晒化的雨升成水汽

            // 日志卡片做成深色控制台（底色在 DrawCard 里画）
        }

        // ---------------- 雨：真下一场，落到凸起上就停 ----------------

        static readonly int RainCount = 384;
        static readonly float[] _rainFrac = new float[RainCount];    // 横向位置 0..1
        static readonly float[] _rainPhase = new float[RainCount];   // 起始相位
        static readonly float[] _rainSpeed = new float[RainCount];   // 下落速度 px/s
        static readonly float[] _rainLens = new float[RainCount];    // 雨丝长度
        static readonly float[] _vapCut = new float[RainCount];      // 在哪儿化成水汽（0..1 屏高）
        static bool _rainInit;

        static readonly int[] _rainBand = new int[RainCount];        // 0 远、1 中、2 近
        static readonly float[] _rainWind = new float[RainCount];    // 每滴雨吃风的轻重 0.7..1.3
        static readonly float[] _rainWPh = new float[RainCount];     // 每滴雨自己抖的相位
        static readonly float[] _rainWFq = new float[RainCount];     // 每滴雨自己抖的快慢

        static void RainInit()
        {
            if (_rainInit) return;
            _rainInit = true;
            Random rnd = new Random(20261214);

            // 位置、速度、长短都随机撒，但按远中近三层配不同的基准，
            // 这样既不会被看出规律，也不会满屏一样粗一样的点
            for (int i = 0; i < RainCount; i++)
            {
                int band = i % 3;                                   // 0 远 1 中 2 近
                _rainBand[i] = band;
                _rainFrac[i] = 0.004f + (float)rnd.NextDouble() * 0.992f;
                _rainPhase[i] = (float)rnd.NextDouble() * 900f;
                float bandSpeed = band == 2 ? 1.35f : (band == 1 ? 1f : 0.72f);
                float bandLen = band == 2 ? 1.5f : (band == 1 ? 1f : 0.62f);
                _rainSpeed[i] = (270f + (float)rnd.NextDouble() * 330f) * bandSpeed;
                _rainLens[i] = (7f + (float)rnd.NextDouble() * 12f) * bandLen;
                _vapCut[i] = 0.30f + (float)rnd.NextDouble() * 0.55f;
                _rainWind[i] = 0.60f + (float)rnd.NextDouble() * 0.90f;
                _rainWPh[i] = (float)rnd.NextDouble() * 6.28f;
                _rainWFq[i] = 0.9f + (float)rnd.NextDouble() * 2.8f;
            }
        }

        /// <summary>凸起的东西：卡片、按钮、状态条。雨落到它们的顶面就停住。</summary>
        private Rectangle[] RainSurfaces()
        {
            // 真透明：卡片本身是空的，雨不该被“看不见的板子”挡住，直接落到窗底
            if (Theme.ClearGlass) return new Rectangle[0];
            List<Rectangle> l = new List<Rectangle>(9);
            RainAddSurface(l, _cardParams);
            RainAddSurface(l, _cardLook);
            RainAddSurface(l, _btnOnce);
            RainAddSurface(l, _btnToggle);
            RainAddSurface(l, _btnMini);
            RainAddSurface(l, _btnExit);
            RainAddSurface(l, _pill);
            RainAddSurface(l, _cardLog);
            l.Sort(delegate(Rectangle a, Rectangle b) { return a.Top.CompareTo(b.Top); });
            return l.ToArray();
        }

        private static void RainAddSurface(List<Rectangle> l, Control c)
        {
            if (c == null || c.IsDisposed) return;
            RainAddSurface(l, c.Bounds);
        }

        private static void RainAddSurface(List<Rectangle> l, Rectangle r)
        {
            if (r.Width < 44 || r.Height < 12) return;
            l.Add(r);
        }

        /// <summary>落雨：空中斜着下，碰到面板顶面就停；停住的水顺着面板面往下淌，从底边再落下来。</summary>
        private void DrawRain(Graphics g)
        {
            float r = Motion.Rain;
            if (r < 0.02f) return;
            RainInit();
            float wind = Motion.WindNow;
            float windY = Motion.WindYNow;            // 正=往下压（落得更快），负=往上抽（被托住）
            float fallK = 1f + 0.55f * windY;
            if (fallK < 0.35f) fallK = 0.35f; else if (fallK > 1.8f) fallK = 1.8f;
            float lenK = 1f + 0.45f * windY;
            if (lenK < 0.35f) lenK = 0.35f; else if (lenK > 1.7f) lenK = 1.7f;

            int lv = Motion.RainLevel;
            if (lv < 0) lv = 0; if (lv > 3) lv = 3;
            int cnt = Motion.RainDrops[lv];
            float lm = Motion.RainLen[lv], sm = Motion.RainSpeed[lv];
            float am = Motion.RainAlpha[lv], wm = Motion.RainWidth[lv], slant = Motion.RainSlant[lv];
            float t = Motion.Time;
            int top = HeaderH + 2, bottom = ClientSize.Height;
            Rectangle[] surf = RainSurfaces();

            // 出太阳的时候，有一部分雨落不到底：半空中被晒化，交给水汽去画
            float warm = Motion.Warm;
            int vapStep = lv <= 1 ? 5 : 9;

            // 停在顶面上的水：一道湿边 + 几颗水珠，让“雨被挡住”看得见
            for (int s = 0; s < surf.Length; s++)
            {
                Rectangle rc = surf[s];
                int wet = (int)Math.Min(230, 120 * r * am);
                if (wet < 5) continue;
                using (Pen pen = new Pen(Color.FromArgb(wet, 176, 208, 238), 1.7f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, rc.Left + 5f, rc.Top + 0.8f, rc.Right - 5f, rc.Top + 0.8f);
                }
                int beads = 3 + lv * 2 + s % 3;
                for (int b = 0; b < beads; b++)
                {
                    // 水珠沿顶面大致等距排开，只留一点自然的误差，不至于像随机噪点
                    float frac = (b + 0.5f) / beads
                                 + 0.10f * (float)Math.Sin(b * 2.3 + s * 1.7);
                    float bx = rc.Left + 9f + frac * (rc.Width - 18f);
                    float wob = (float)(0.72 + 0.28 * Math.Sin(t * 1.9 + b * 1.7 + s));
                    int a = (int)Math.Min(240, 170 * r * am * wob);
                    if (a < 6) continue;
                    using (SolidBrush bb = new SolidBrush(Color.FromArgb(a, 234, 243, 252)))
                        g.FillEllipse(bb, bx - 1.7f, rc.Top - 1.6f, 3.4f, 3.0f);
                    using (SolidBrush hl = new SolidBrush(Color.FromArgb(Math.Min(255, a + 40), 255, 255, 255)))
                        g.FillEllipse(hl, bx - 0.7f, rc.Top - 1.2f, 1.3f, 1.1f);
                }
            }

            // 雨丝本体
            float[] segLen = new float[12];
            int[] segKind = new int[12];        // 0 空中，1 贴着面板面往下淌
            float[] segTop = new float[12];

            for (int i = 0; i < cnt; i++)
            {
                float x = 8f + _rainFrac[i] * (Width - 16f);

                // 风：每滴雨吃风的轻重不同（0.7~1.3），还各自有一点自己的抖动，
                // 所以同一瞬间满屏雨丝的角度不会齐刷刷一样
                float wI = (wind + 0.32f * Math.Abs(wind)
                            * (float)Math.Sin(t * _rainWFq[i] + _rainWPh[i])) * _rainWind[i];
                float span = Width - 16f;
                if (Math.Abs(wI) > 0.01f)
                {
                    x += wI * 150f * t;
                    x = 4f + ((x - 4f) % span + span) % span;
                }

                // 先按这条雨滴的横坐标，把它这一路的落点算出来
                int n = 0;
                bool stopped = false;
                float cur = top, total = 0f;
                for (int s = 0; s < surf.Length && n < 11; s++)
                {
                    Rectangle rc = surf[s];
                    if (x < rc.Left + 4 || x > rc.Right - 4) continue;
                    if (rc.Top <= cur + 5f) continue;                 // 已经越过了这块的顶面
                    segLen[n] = rc.Top - cur; segKind[n] = 0; segTop[n] = cur;
                    total += segLen[n]; n++;
                    cur = rc.Top;
                    // 撞到顶面先停一下、溅起水花，然后顺着面板面继续往下淌，从底边再落下去
                    if (rc.Bottom - rc.Top > 10 && rc.Bottom < bottom - 2 && n < 11)
                    {
                        segLen[n] = rc.Bottom - rc.Top; segKind[n] = 1; segTop[n] = rc.Top;
                        total += segLen[n]; n++;
                        cur = rc.Bottom;
                    }
                    else { stopped = true; break; }
                }
                if (!stopped && bottom - cur > 3f && n < 11)
                {
                    segLen[n] = bottom - cur; segKind[n] = 0; segTop[n] = cur;
                    total += segLen[n]; n++;
                }
                if (n == 0 || total < 6f) continue;

                float pos = (_rainPhase[i] + _rainSpeed[i] * sm * fallK * t) % total;
                int k = 0;
                while (k < n - 1 && pos > segLen[k]) { pos -= segLen[k]; k++; }
                float off = pos;
                bool face = segKind[k] == 1;
                float y = segTop[k] + off;
                float full = _rainLens[i] * lm * (0.7f + 0.6f * r);
                float len = Math.Min(full, off);

                // 晒太阳的雨滴：到位置就淡掉、消失，上面接着升起白汽
                bool evap = warm > 0.06f && (i % vapStep == 0);
                float vf = 1f;
                if (evap)
                {
                    float cutY = top + _vapCut[i] * (bottom - top);
                    if (y > cutY) continue;                           // 已经化掉
                    vf = Math.Min(1f, (cutY - y) / 34f);              // 最后 34 像素渐隐
                }
                if (len < 1.6f) continue;                             // 刚落到边上，先只留水珠

                if (face)
                {
                    // 停在面板上的水：一颗带尾巴的水珠顺着面往下挂，边下边微微偏
                    float fl = Math.Min(full * 0.85f, 15f);
                    float len2 = Math.Min(fl, off);
                    float w1 = (float)Math.Sin(y * 0.09 + _rainPhase[i] * 0.05) * 0.7f;
                    int tail = (int)(56 * r * am * vf);
                    if (tail >= 6)
                    {
                        using (Pen pen = new Pen(Color.FromArgb(tail, 120, 168, 214), 1.35f))
                        {
                            pen.StartCap = LineCap.Round;
                            pen.EndCap = LineCap.Round;
                            g.DrawLine(pen, x + w1, y - len2, x + w1 * 0.4f, y - len2 * 0.45f);
                            g.DrawLine(pen, x + w1 * 0.4f, y - len2 * 0.45f, x, y - 1f);
                        }
                    }
                    int head = (int)Math.Min(240, 104 * r * am * vf);
                    using (SolidBrush bd = new SolidBrush(Color.FromArgb(head, 228, 241, 252)))
                        g.FillEllipse(bd, x - 1.3f, y - 2.2f, 2.6f, 3.0f);
                    using (SolidBrush hl = new SolidBrush(Color.FromArgb(Math.Min(255, head + 60), 255, 255, 255)))
                        g.FillEllipse(hl, x - 0.55f, y - 1.6f, 1.1f, 1.1f);

                    // 刚撞上顶面：溅起几颗水花，然后才顺着面往下淌
                    if (off < 20f)
                    {
                        float fade = 1f - off / 20f;
                        int sp = (int)(150 * r * fade);
                        if (sp >= 8)
                        {
                            float spread = 2.2f + off * 0.22f;
                            using (SolidBrush sb2 = new SolidBrush(Color.FromArgb(sp, 214, 234, 250)))
                            {
                                g.FillEllipse(sb2, x - spread - 0.8f, y - 4.4f - off * 0.10f, 1.6f, 1.6f);
                                g.FillEllipse(sb2, x + spread - 0.8f, y - 4.8f - off * 0.12f, 1.6f, 1.6f);
                                g.FillEllipse(sb2, x - 0.7f, y - 6.0f - off * 0.06f, 1.4f, 1.4f);
                            }
                        }
                    }
                }
                else
                {
                    // 空中：统一风向斜着下，三层按远近各给一套粗细和浓淡
                    int band = _rainBand[i];
                    float baseA = band == 2 ? 168f : (band == 1 ? 120f : 88f);
                    int a2 = (int)(baseA * (0.55f + 0.45f * r) * vf);
                    if (a2 < 6) continue;
                    float pw = (band == 2 ? 1.7f : (band == 1 ? 1.25f : 0.95f)) * wm;
                    float sl = slant * 0.35f + wI * 0.80f;            // 没风时几乎直落，风越大越斜
                    if (sl > 1.7f) sl = 1.7f; else if (sl < -1.7f) sl = -1.7f;
                    float vlen = len * lenK;                          // 竖着吃风：被往下压就拉长，被往上抽就缩短
                    using (Pen pen = new Pen(Color.FromArgb(a2, 128, 172, 216), pw))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        g.DrawLine(pen, x - vlen * sl, y - vlen, x, y);
                    }
                }
            }
        }

        /// <summary>雨 + 太阳：被晒化的雨变成水汽，一缕缕往上飘，另外整屏浮一层薄暖雾。</summary>
        private void DrawSteam(Graphics g)
        {
            float warm = Motion.Warm;
            if (warm < 0.05f || Motion.Rain < 0.02f) return;      // 只有又下雨又出太阳才起汽
            if (Theme.ClearGlass) return;                         // 真透明里不画，免得跟抠图色混成脏影
            RainInit();

            int lv = Motion.RainLevel;
            if (lv < 0) lv = 0; if (lv > 3) lv = 3;
            int cnt = Motion.RainDrops[lv];
            int step = lv <= 1 ? 4 : 8;                            // 小雨化得最多
            float heat = 0.55f + 0.45f * warm;                     // 云影再厚，汽也不会一下没了
            float wind = Motion.WindNow;                           // 水汽跟着风倒向一侧
            float windY = Motion.WindYNow;                         // 竖直那半：下沉风把汽往下按，上升风托得更高
            float t = Motion.Time;
            int top = HeaderH + 2, bottom = ClientSize.Height;

            // 一、沿着每滴雨消失的地方，升起一缕白汽：一边升一边散、一边摆动
            for (int i = 0; i < cnt; i += step)
            {
                float x = 8f + _rainFrac[i] * (Width - 16f);
                float y0 = top + _vapCut[i] * (bottom - top);
                float ph = _rainPhase[i];
                float prog = (t * 0.20f + ph * 0.035f) % 1f;       // 0 → 1 循环
                float rise = (26f + 96f * _vapCut[i]) * prog * (1f - 0.45f * windY);
                float sway = (float)Math.Sin(t * 0.9f + ph) * (5f + 13f * prog)
                             + wind * _rainWind[i] * (14f + 48f * prog);
                float vsway = (float)Math.Sin(t * 0.63f + ph * 1.7f) * (3f + 8f * prog) * (0.35f + Math.Abs(windY))
                              + windY * (6f + 18f * prog);
                float fadeIn = (float)Math.Sin(prog * Math.PI);     // 一头一尾都淡
                int a = (int)(96 * heat * fadeIn);
                if (a < 4) continue;
                float rw = 16f + 30f * prog, rh = 26f + 52f * prog;
                SteamBlob(g, x + sway, y0 - rise + vsway, rw, rh, a);
                SteamBlob(g, x + sway * 0.55f, y0 - rise + vsway - rh * 0.55f, rw * 0.68f, rh * 0.6f, (int)(a * 0.72f));
            }

            // 二、整屏的薄暖雾：四团慢慢往上飘，铺满整个窗口，越到上面越淡
            for (int k = 0; k < 4; k++)
            {
                float sp = 0.052f + 0.018f * k;
                float ph = 1.7f + k * 1.9f;
                float cyc = (t * sp * (1f - 0.35f * windY) + ph) % 1f;
                if (cyc < 0f) cyc += 1f;
                float yy = bottom - cyc * (bottom - top) * 0.88f;
                float xx = Width * (0.5f + (0.08f + 0.32f * Math.Abs(wind))
                                    * (float)Math.Sin(t * sp * 1.6f + ph)) + wind * 58f;
                float yb = (float)Math.Sin(t * sp * 0.9f + ph * 1.4f) * (10f + 26f * Math.Abs(windY))
                           + windY * 34f;
                int a = (int)(38 * heat * Math.Sin(cyc * Math.PI));
                if (a < 3) continue;
                SteamBlob(g, xx, yy + yb, 250f - 42f * k, 130f - 20f * k, a);
            }
        }

        /// <summary>一团水汽：先压一层极淡的冷影（白底上才看得出是“汽”），芯子是暖白。</summary>
        private void SteamBlob(Graphics g, float cx, float cy, float rw, float rh, int a)
        {
            if (a < 3 || rw < 2 || rh < 2) return;
            SteamLobe(g, cx + rw * 0.06f, cy + rh * 0.10f, rw * 1.04f, rh * 1.04f, (int)(a * 0.52f), 158, 176, 206, 0.46f);
            SteamLobe(g, cx, cy, rw, rh, Math.Min(255, (int)(a * 1.25f)), 255, 253, 248, 0.26f);
        }

        private void SteamLobe(Graphics g, float cx, float cy, float rw, float rh, int a, int r, int gg, int b, float focus)
        {
            if (a < 2) return;
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(cx - rw / 2f, cy - rh / 2f, rw, rh);
                using (PathGradientBrush br = new PathGradientBrush(p))
                {
                    br.CenterColor = Color.FromArgb(a, r, gg, b);
                    br.SurroundColors = new Color[] { Color.FromArgb(0, r, gg, b) };
                    br.FocusScales = new PointF(focus, focus);
                    g.FillPath(br, p);
                }
            }
        }

        private void DrawGlow(Graphics g, RectangleF r, Color c)
        {
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(r);
                using (PathGradientBrush pb = new PathGradientBrush(p))
                {
                    pb.CenterColor = c;
                    pb.SurroundColors = new Color[] { Color.FromArgb(0, c) };
                    g.FillPath(pb, p);
                }
            }
        }

        /// <summary>数字输入框的浅色底衬。</summary>
        private void DrawField(Graphics g, RectangleF fr)
        {
            using (GraphicsPath p = Gfx.Round(fr, 9f))
            using (SolidBrush b = new SolidBrush(Theme.FieldBg))
                g.FillPath(b, p);
            using (GraphicsPath p = Gfx.Round(fr, 9f))
            using (Pen pen = new Pen(Theme.FieldLine, 1f))
                g.DrawPath(pen, p);
        }

        /// <summary>分段按钮：选中填主色渐变，未选中白底浅描边。</summary>
        private void DrawSeg(Graphics g, Rectangle r, string text, bool on, bool hot)
        {
            RectangleF rr = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
            if (on)
            {
                using (GraphicsPath p = Gfx.Round(rr, 9f))
                using (LinearGradientBrush b = new LinearGradientBrush(rr, Theme.Accent1, Theme.Accent2, 90f))
                    g.FillPath(b, p);
            }
            else
            {
                using (GraphicsPath p = Gfx.Round(rr, 9f))
                using (SolidBrush b = new SolidBrush(hot ? Gfx.Mix(Theme.Accent1, Color.White, 0.90f) : Color.White))
                    g.FillPath(b, p);
                using (GraphicsPath p = Gfx.Round(rr, 9f))
                using (Pen pen = new Pen(hot ? Theme.Accent1 : Color.FromArgb(226, 232, 243), 1f))
                    g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, text, Theme.BodyBoldZ, r,
                on ? Theme.OnAccent() : (hot ? Theme.Accent1 : Color.FromArgb(58, 70, 92)),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        /// <summary>标题行的小胶囊（拾取坐标 / 双击 / 置顶）。</summary>
        private void DrawChip(Graphics g, Rectangle r, string text, bool on, bool hot)
        {
            RectangleF rr = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
            Color fill = on ? Gfx.Mix(Theme.Accent1, Color.White, 0.18f)
                            : (hot ? Gfx.Mix(Theme.Accent1, Color.White, 0.88f) : Color.White);
            using (GraphicsPath p = Gfx.Round(rr, r.Height / 2f))
            using (SolidBrush b = new SolidBrush(fill))
                g.FillPath(b, p);
            using (GraphicsPath p = Gfx.Round(rr, r.Height / 2f))
            using (Pen pen = new Pen(on ? Gfx.Mix(Theme.Accent1, Color.Black, 0.10f)
                                        : (hot ? Theme.Accent1 : Color.FromArgb(226, 232, 243)), 1f))
                g.DrawPath(pen, p);
            TextRenderer.DrawText(g, text, Theme.SubtleZ, r,
                on ? Theme.OnAccent() : (hot ? Theme.Accent1 : Color.FromArgb(92, 104, 126)),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        private void DrawCard(Graphics g, Rectangle card, string title)
        {
            RectangleF r = new RectangleF(card.X, card.Y, card.Width, card.Height);
            bool dark = title == "运行日志";
            if (!dark && !Theme.ClearGlass) Gfx.Shadow(g, r, 12f, 30);

            // 真透明：卡片内里也全抠掉，只留一道很淡的线把内容圈住（字照常画）
            if (Theme.ClearGlass && !dark)
            {
                using (GraphicsPath p = Gfx.Round(r, 12f))
                using (Pen pen = new Pen(Color.FromArgb(64, 118, 138, 166), 1f))
                    g.DrawPath(pen, p);
                if (title.Length > 0)
                {
                    Gfx.HaloText(g, title, Theme.CardTitleZ,
                        new Point(card.X + Zoom.S(20), card.Y + Zoom.S(14)),
                        Color.FromArgb(92, 106, 128), TextFormatFlags.NoPadding);
                }
                return;
            }

            if (dark)
            {
                using (GraphicsPath p = Gfx.Round(r, 12f))
                using (LinearGradientBrush b = new LinearGradientBrush(card,
                    Color.FromArgb(34, 38, 48), Color.FromArgb(21, 24, 31), 90f))
                    g.FillPath(b, p);
                using (GraphicsPath p = Gfx.Round(r, 12f))
                using (Pen pen = new Pen(Color.FromArgb(86, 116, 168), 1f))
                    g.DrawPath(pen, p);
            }
            else
            {
                // 卡片底色也跟着天气走：雾天泛青灰，晴天透一点暖
                Color c1 = Color.White, c2 = Color.White;
                if (Motion.Mist > 0.001f)
                {
                    c1 = Gfx.Mix(c1, Color.FromArgb(238, 244, 249), 0.80f * Motion.Mist);
                    c2 = Gfx.Mix(c2, Color.FromArgb(232, 239, 246), 0.85f * Motion.Mist);
                }
                if (Motion.Warm > 0.001f)
                {
                    c1 = Gfx.Mix(c1, Color.FromArgb(255, 251, 243), 0.75f * Motion.Warm);
                    c2 = Gfx.Mix(c2, Color.FromArgb(255, 246, 232), 0.75f * Motion.Warm);
                }
                // 玻璃主题：卡片做成半透明的彩色玻璃，雾才有东西可以衬出来
                if (Theme.Glass)
                {
                    Color g1 = Gfx.Mix(Color.FromArgb(246, 250, 254), Theme.Accent1Raw, 0.22f);
                    Color g2 = Gfx.Mix(Color.FromArgb(234, 239, 247), Theme.Accent2Raw, 0.18f);
                    c1 = Color.FromArgb(158, g1);
                    c2 = Color.FromArgb(138, g2);
                }
                using (GraphicsPath p = Gfx.Round(r, 12f))
                using (LinearGradientBrush b = new LinearGradientBrush(card, c1, c2, 90f))
                    g.FillPath(b, p);

                if (Theme.Glass)
                {
                    // 卡内的雾：一团团在玻璃里面走，加上靠边的凝露
                    Fog.Draw(g, r, 12f, card.Y * 0.013f, 1.12f);
                    using (GraphicsPath p = Gfx.Round(r, 12f))
                    {
                        GraphicsState gs = g.Save();
                        g.SetClip(p);
                        using (LinearGradientBrush sh = new LinearGradientBrush(
                            new RectangleF(card.X, card.Y, Math.Max(2, card.Width), Math.Max(3, card.Height * 0.5f)),
                            Color.FromArgb(46, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                            g.FillRectangle(sh, card.X, card.Y, card.Width, card.Height * 0.5f);
                        g.Restore(gs);
                    }
                    using (GraphicsPath p = Gfx.Round(r, 12f))
                    using (Pen pen = new Pen(Color.FromArgb(150, 255, 255, 255), 1f))
                        g.DrawPath(pen, p);
                }
                else
                {
                    using (GraphicsPath p = Gfx.Round(r, 12f))
                    using (Pen pen = new Pen(Theme.Line, 1f))
                        g.DrawPath(pen, p);
                }
            }

            if (title.Length > 0)
            {
                Color tc = dark ? Color.FromArgb(138, 172, 205) : Color.FromArgb(150, 160, 178);
                TextRenderer.DrawText(g, title, Theme.CardTitleZ, new Point(card.X + Zoom.S(20), card.Y + Zoom.S(14)), tc,
                    TextFormatFlags.NoPadding);
            }
        }

        private void DrawMouseMark(Graphics g, RectangleF r)
        {
            using (GraphicsPath p = Gfx.Round(r, 12f))
            using (LinearGradientBrush b = new LinearGradientBrush(r,
                _headLight ? Color.FromArgb(226, 255, 255, 255) : Color.FromArgb(255, 255, 255),
                _headLight ? Color.FromArgb(190, 255, 255, 255) : Color.FromArgb(226, 235, 255), 90f))
                g.FillPath(b, p);

            float x = r.X, y = r.Y;
            Color col = _headLight ? Color.FromArgb(64, 96, 110) : Color.FromArgb(30, 156, 136);
            RectangleF body = new RectangleF(x + 12.5f, y + 8.5f, 15f, 23f);
            using (SolidBrush b = new SolidBrush(col))
            using (GraphicsPath bp = Gfx.Round(body, 7.5f))
                g.FillPath(b, bp);
            // 左/右键分界（竖线）
            using (Pen pen = new Pen(Color.FromArgb(_headLight ? 130 : 120, 255, 255, 255), 1.2f))
                g.DrawLine(pen, body.X + body.Width / 2f, body.Y + 1.5f, body.X + body.Width / 2f, body.Y + 8.5f);
            // 滚轮
            using (SolidBrush wb = new SolidBrush(Color.FromArgb(_headLight ? 170 : 210, 255, 255, 255)))
                Gfx.FillRound(g, wb, new RectangleF(body.X + body.Width / 2f - 1.4f, body.Y + 10.8f, 2.8f, 5.4f), 1.4f);
        }

        private string SwatchName(int slot)
        {
            if (slot == Theme.Swatches.Length) return "透明玻璃";
            if (slot >= 0 && slot < Theme.SwatchNames.Length) return Theme.SwatchNames[slot];
            return "自定义";
        }

        private int AccentSlot()
        {
            return SlotOf(AccentTarget);
        }

        /// <summary>某个颜色在色板里的格位；不在色板里返回 -1。</summary>
        private int SlotOf(Color c)
        {
            for (int i = 0; i < Theme.Swatches.Length; i++)
                if (Theme.Swatches[i].ToArgb() == c.ToArgb()) return i;
            return -1;
        }
        // 外观卡片：主色调色板 + 小窗透明度滑杆
        private Color SwatchColor(int i)
        {
            if (i == Theme.Swatches.Length) return Theme.GlassSwatch;
            if (i < Theme.Swatches.Length) return Theme.Swatches[i];
            return _editMini ? (_hasMiniCustom ? _miniCustom : Color.Empty) : (_hasCustom ? _customColor : Color.Empty);
        }

        private void DrawLookCard(Graphics g)
        {
            // 左侧「主色调 / 小窗色」可点，切换色板到底改哪个窗
            Gfx.HaloText(g, _editMini ? "小窗色" : "主色调", Theme.BodyZ,
                new Point(_cardLook.X + Zoom.S(20), _cardLook.Y + Zoom.S(13)),
                Theme.ClearGlass ? Color.FromArgb(62, 76, 98)
                    : (_editMini ? Theme.Accent1 : Theme.SubText), TextFormatFlags.NoPadding);
            using (Pen ul = new Pen(Color.FromArgb(_editMini ? 150 : 70, _editMini ? Theme.Accent1 : Theme.SubText), 1.2f))
                g.DrawLine(ul, _cardLook.X + Zoom.S(20), _cardLook.Y + Zoom.S(31),
                    _cardLook.X + Zoom.S(20) + Zoom.S(40), _cardLook.Y + Zoom.S(31));

            // 顶部：正在查看的颜色名 + 色值（鼠标悬停优先，否则显示当前编辑目标的颜色）
            int showSlot = _hotSwatch >= 0 ? _hotSwatch : SlotOf(EditTarget);
            Color showColor = showSlot >= 0 ? SwatchColor(showSlot) : EditTarget;
            if (!showColor.IsEmpty)
            {
                string nm = SwatchName(showSlot);
                if (showSlot < 0)
                {
                    int pi = IndexOfAccent(showColor);          // 是主题预设色就报主题名
                    if (pi >= 0) nm = Theme.Presets[pi].Name;
                }
                string cap = nm + "  #" + showColor.R.ToString("X2") + showColor.G.ToString("X2") + showColor.B.ToString("X2");
                Gfx.HaloText(g, cap, Theme.BodyZ, new Point(_cardLook.X + Zoom.S(64), _cardLook.Y + Zoom.S(13)),
                    Theme.ClearGlass ? Color.FromArgb(62, 76, 98) : (_hotSwatch >= 0 ? Theme.Accent1 : Theme.SubText),
                    TextFormatFlags.NoPadding);
            }

            for (int i = 0; i < _swatches.Length; i++)
            {
                Rectangle r = _swatches[i];
                bool customSlot = (i > Theme.Swatches.Length);
                Color c = SwatchColor(i);

                // 透明玻璃：画半透的片子，一眼看出是“通透”不是某个纯色
                if (i == Theme.Swatches.Length)
                {
                    bool selG = EditTarget.ToArgb() == Theme.GlassSwatch.ToArgb();
                    if (selG || _hotSwatch == i)
                        using (SolidBrush halo = new SolidBrush(Color.FromArgb(selG ? 40 : 22, 150, 186, 214)))
                            g.FillEllipse(halo, r.X - 4, r.Y - 4, r.Width + 8, r.Height + 8);
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(150, 226, 237, 248)))
                        g.FillEllipse(b, r);
                    using (Pen pen = new Pen(Color.FromArgb(_hotSwatch == i ? 220 : 170, 150, 180, 206), 1.3f))
                        g.DrawEllipse(pen, r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
                    using (Pen sh = new Pen(Color.FromArgb(210, 255, 255, 255), 1.2f))
                    {
                        sh.StartCap = LineCap.Round;
                        sh.EndCap = LineCap.Round;
                        g.DrawLine(sh, r.X + r.Width * 0.28f, r.Y + r.Height * 0.68f,
                                      r.X + r.Width * 0.68f, r.Y + r.Height * 0.28f);
                    }
                    if (selG)
                    {
                        using (Pen pen = new Pen(Color.FromArgb(180, 96, 140, 176), 1.8f))
                        {
                            pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(r.X + 5.0f, r.Y + 9.5f),
                                new PointF(r.X + 8.2f, r.Y + 12.6f),
                                new PointF(r.X + 13.0f, r.Y + 5.9f)
                            });
                        }
                    }
                    continue;
                }

                if (customSlot && !_hasCustom)
                {
                    using (Pen pen = new Pen(Color.FromArgb(_hotSwatch == i ? 116 : 172, 180, 194), 1.4f))
                    {
                        pen.DashStyle = DashStyle.Dash;
                        g.DrawEllipse(pen, r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
                    }
                    using (Pen pen = new Pen(Color.FromArgb(118, 128, 148), 1.8f))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        float mx = r.X + r.Width / 2f, my = r.Y + r.Height / 2f;
                        g.DrawLine(pen, mx - 4.5f, my, mx + 4.5f, my);
                        g.DrawLine(pen, mx, my - 4.5f, mx, my + 4.5f);
                    }
                    // 光有个十字没人知道是干嘛的，右边补一行小字
                    TextRenderer.DrawText(g, "取色", Theme.SubtleZ,
                        new Rectangle(r.Right + Zoom.S(4), r.Y - Zoom.S(1), Zoom.S(40), r.Height + Zoom.S(2)),
                        Color.FromArgb(_hotSwatch == i ? 90 : 140, 148, 166),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    continue;
                }

                bool sel = c.ToArgb() == EditTarget.ToArgb();
                if (sel || _hotSwatch == i)
                {
                    using (SolidBrush halo = new SolidBrush(Color.FromArgb(sel ? 48 : 26, c)))
                        g.FillEllipse(halo, r.X - 4, r.Y - 4, r.Width + 8, r.Height + 8);
                }
                using (SolidBrush b = new SolidBrush(c))
                    g.FillEllipse(b, r);
                if (sel)
                {
                    using (Pen pen = new Pen(Color.White, 2f))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        pen.LineJoin = LineJoin.Round;
                        g.DrawLines(pen, new PointF[]
                        {
                            new PointF(r.X + 5.0f * (r.Width / 18f), r.Y + 9.5f * (r.Width / 18f)),
                            new PointF(r.X + 8.2f * (r.Width / 18f), r.Y + 12.6f * (r.Width / 18f)),
                            new PointF(r.X + 13.0f * (r.Width / 18f), r.Y + 5.9f * (r.Width / 18f))
                        });
                    }
                }
            }

            // 组名
            for (int gi = 0; gi < GroupStart.Length; gi++)
            {
                Rectangle tag = new Rectangle(_cardLook.X + Zoom.S(20), _cardLook.Y + Zoom.S(GroupY[gi]), Zoom.S(76), Zoom.S(18));
                Gfx.HaloText(g, GroupName[gi], Theme.BodyZ, tag,
                    Theme.ClearGlass ? Color.FromArgb(62, 76, 98) : Theme.SubText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            Gfx.HaloText(g, "小窗透明度", Theme.BodyZ, new Point(_cardLook.X + Zoom.S(20), _cardLook.Y + Zoom.S(238)),
                Theme.ClearGlass ? Color.FromArgb(62, 76, 98) : Theme.SubText, TextFormatFlags.NoPadding);

            using (GraphicsPath p = Gfx.Round(new RectangleF(_rTrack.X, _rTrack.Y, _rTrack.Width, _rTrack.Height), 4f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(227, 233, 243)))
                g.FillPath(b, p);

            double k = (_miniOpacity - 0.55) / 0.45;
            k = Math.Max(0, Math.Min(1, k));
            int fillW = (int)Math.Round(_rTrack.Width * k);
            if (fillW > 2)
            {
                using (GraphicsPath p = Gfx.Round(new RectangleF(_rTrack.X, _rTrack.Y, fillW, _rTrack.Height), 4f))
                using (LinearGradientBrush b = new LinearGradientBrush(
                    new Rectangle(_rTrack.X, _rTrack.Y, Math.Max(2, _rTrack.Width), _rTrack.Height),
                    Theme.Accent1, Theme.Accent2, 0f))
                    g.FillPath(b, p);
            }

            float kx = _rTrack.X + fillW;
            float ky = _rTrack.Y + _rTrack.Height / 2f;
            float kr = Zoom.S(7f);
            using (SolidBrush b = new SolidBrush(Color.White))
                g.FillEllipse(b, kx - kr, ky - kr, kr * 2f, kr * 2f);
            using (Pen pen = new Pen(_hotSlider || _dragSlider ? Theme.Accent1 : Color.FromArgb(212, 220, 236), 1.4f))
                g.DrawEllipse(pen, kx - kr, ky - kr, kr * 2f, kr * 2f);
            if (_hotSlider || _dragSlider)
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(40, Theme.Accent1)))
                    g.FillEllipse(b, kx - kr - 3f, ky - kr - 3f, kr * 2f + 6f, kr * 2f + 6f);
            }

            // 滑杆右侧数字框的外框（输入框本体是子控件，这里只画框）
            if (_numOpacity != null)
            {
                Rectangle fr = new Rectangle(_numOpacity.Left - Zoom.S(6), _numOpacity.Top - Zoom.S(6),
                                             _numOpacity.Width + Zoom.S(12), _numOpacity.Height + Zoom.S(12));
                using (GraphicsPath p = Gfx.Round(new RectangleF(fr.X, fr.Y, fr.Width, fr.Height), 9f))
                using (SolidBrush b = new SolidBrush(Theme.FieldBg))
                    g.FillPath(b, p);
                using (GraphicsPath p = Gfx.Round(new RectangleF(fr.X + 0.5f, fr.Y + 0.5f, fr.Width - 1f, fr.Height - 1f), 8.6f))
                using (Pen pen = new Pen(_numOpacity.Focused ? Theme.Accent1 : Theme.FieldLine, 1f))
                    g.DrawPath(pen, p);
            }
            // 数值由滑杆右侧的输入框显示（_numOpacity），这里不再自绘
        }

        // 标题条右侧的版本徽标
        private void DrawVersionBadge(Graphics g)
        {
            int w = Zoom.S(58), h = Zoom.S(20);
            int x = _rWinMin.X - Zoom.S(14) - w, y = Zoom.S(25);
            RectangleF r = new RectangleF(x, y, w, h);
            using (GraphicsPath p = Gfx.Round(r, 10f))
            using (SolidBrush b = new SolidBrush(Theme.ClearGlass ? Color.FromArgb(226, 255, 255, 255)
                : (_headLight ? Color.FromArgb(46, 30, 34, 44) : Color.FromArgb(38, 255, 255, 255))))
                g.FillPath(b, p);
            using (GraphicsPath p = Gfx.Round(r, 10f))
            using (Pen pen = new Pen(Theme.ClearGlass ? Color.FromArgb(96, 130, 152, 178)
                : (_headLight ? Color.FromArgb(70, 26, 30, 40) : Color.FromArgb(72, 255, 255, 255)), 1f))
                g.DrawPath(pen, p);
            TextRenderer.DrawText(g, AppInfo.Display, Theme.CardTitleZ, new Rectangle(x, y - Zoom.S(1), w, h),
                Theme.ClearGlass ? Color.FromArgb(78, 94, 118)
                : (_headLight ? Color.FromArgb(30, 34, 44) : Color.FromArgb(236, 244, 255)),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        private void DrawWindowButtons(Graphics g)
        {
            // 关闭
            if (_hotWinBtn == 2)
                using (SolidBrush b = new SolidBrush(Color.FromArgb(60, 255, 90, 90)))
                    g.FillRectangle(b, _rWinClose);
            using (Pen pen = new Pen(_headIcon, 1.6f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                int cx = _rWinClose.X + _rWinClose.Width / 2, cy = _rWinClose.Y + _rWinClose.Height / 2;
                g.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5);
                g.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5);
            }

            // 最小化
            if (_hotWinBtn == 1)
                using (SolidBrush b = new SolidBrush(_headLight ? Color.FromArgb(26, 20, 24, 32) : Color.FromArgb(46, 255, 255, 255)))
                    g.FillRectangle(b, _rWinMin);
            using (Pen pen = new Pen(_headIcon, 1.6f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                int cx = _rWinMin.X + _rWinMin.Width / 2, cy = _rWinMin.Y + _rWinMin.Height / 2 + 1;
                g.DrawLine(pen, cx - 5, cy, cx + 5, cy);
            }
        }

        // ---------------- 标题条交互 ----------------

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hot = 0;
            if (_rWinClose.Contains(e.Location)) hot = 2;
            else if (_rWinMin.Contains(e.Location)) hot = 1;
            if (hot != _hotWinBtn)
            {
                _hotWinBtn = hot;
                Invalidate(new Rectangle(0, 0, Width, HeaderH));
            }

            int seg = -1;
            for (int i = 0; i < _segBtn.Length; i++)
                if (_segBtn[i].Contains(e.Location)) { seg = i; break; }
            if (seg < 0)
                for (int i = 0; i < _segPos.Length; i++)
                    if (_segPos[i].Contains(e.Location)) { seg = 3 + i; break; }
            if (seg != _hotSeg)
            {
                _hotSeg = seg;
                Invalidate(_cardParams);
            }

            int chip = -1;
            if (_rPickChip.Contains(e.Location)) chip = 0;
            else if (_rDblChip.Contains(e.Location)) chip = 1;
            else if (_rTopChip.Contains(e.Location)) chip = 2;
            else if (_rTrChip.Contains(e.Location)) chip = 3;
            if (chip != _hotChip)
            {
                _hotChip = chip;
                Invalidate(new Rectangle(_rTrChip.X - 2, _rTrChip.Y - 2, _rTopChip.Right - _rTrChip.X + 4, 30));
            }

            if (_dragSlider)
            {
                SetMiniOpacityFromX(e.X);
                Cursor = Cursors.Hand;
                return;
            }

            // 色板 / 滑杆的悬停反馈
            int sw = -1;
            float hoverDist = 100f;   // 10px 内高亮
            for (int i = 0; i < _swatches.Length; i++)
            {
                Rectangle r = _swatches[i];
                float dx = e.X - (r.X + r.Width / 2f);
                float dy = e.Y - (r.Y + r.Height / 2f);
                float d = dx * dx + dy * dy;
                if (d < hoverDist) { hoverDist = d; sw = i; }
            }
            bool sl = new Rectangle(_rTrack.X - 10, _rTrack.Y - 14, _rTrack.Width + 20, 36).Contains(e.Location);
            if (sw != _hotSwatch || sl != _hotSlider)
            {
                _hotSwatch = sw;
                _hotSlider = sl;
                Invalidate(_cardLook);
            }

            Cursor = (e.Y < HeaderH && hot == 0) ? Cursors.SizeAll : (sw >= 0 || sl ? Cursors.Hand : Cursors.Default);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hotWinBtn != 0)
            {
                _hotWinBtn = 0;
                Invalidate(new Rectangle(0, 0, Width, HeaderH));
            }
            if (_hotSwatch >= 0 || _hotSlider)
            {
                _hotSwatch = -1;
                _hotSlider = false;
                Invalidate(_cardLook);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (_rWinClose.Contains(e.Location)) { Close(); return; }
            if (_rWinMin.Contains(e.Location)) { WindowState = FormWindowState.Minimized; return; }

            if (_rPickChip.Contains(e.Location)) { PickPoint(); return; }
            if (_rTrChip.Contains(e.Location)) { ToggleClear(); return; }
            if (_rDblChip.Contains(e.Location))
            {
                _dblClick = !_dblClick;
                Log(_dblClick ? "点击方式：双击" : "点击方式：单击");
                SaveSettings();
                Invalidate(_cardParams);
                return;
            }
            if (_rTopChip.Contains(e.Location))
            {
                _alwaysTop = !_alwaysTop;
                TopMost = _alwaysTop;
                Invalidate(_cardParams);
                SaveSettings();
                return;
            }
            for (int i = 0; i < _segBtn.Length; i++)
            {
                if (!_segBtn[i].Contains(e.Location)) continue;
                if (_mouseBtn != i)
                {
                    _mouseBtn = i;
                    Log("鼠标键已切到" + BtnName(i));
                    SaveSettings();
                    Invalidate(_cardParams);
                }
                return;
            }
            for (int i = 0; i < _segPos.Length; i++)
            {
                if (!_segPos[i].Contains(e.Location)) continue;
                if (_fixedPos != (i == 1)) SetFixedPos(i == 1);
                return;
            }

            // 点「主色调 / 小窗色」切换色板编辑目标
            if (new Rectangle(_cardLook.X + 14, _cardLook.Y + 6, 88, 28).Contains(e.Location))
            {
                _editMini = !_editMini;
                SaveSettings();
                Invalidate(_cardLook);
                return;
            }

            // 色板：取最近的色块中心，避免小色块热区重叠时点错颜色
            int hitSw = -1;
            float bestDist = 169f;   // 13px 内才算点中
            for (int i = 0; i < _swatches.Length; i++)
            {
                Rectangle r = _swatches[i];
                float dx = e.X - (r.X + r.Width / 2f);
                float dy = e.Y - (r.Y + r.Height / 2f);
                float d = dx * dx + dy * dy;
                if (d < bestDist) { bestDist = d; hitSw = i; }
            }
            if (hitSw >= 0)
            {
                if (hitSw == Theme.Swatches.Length)
                {
                    // 透明玻璃：主窗进半透明模式，小窗仍按自己的色板走
                    if (_editMini) SetMiniAccent(Theme.GlassSwatch);
                    else
                    {
                        SetAccent(Theme.GlassSwatch);
                        SetStatus("主色调已切到「透明玻璃」—— 顶栏和按钮半透，底色透出来");
                    }
                }
                else if (hitSw > Theme.Swatches.Length)
                {
                    // 自定义格：已经存过自定义色、且当前不是它，就直接切回去（和色板色互不覆盖）；
                    // 已经停在自定义色上时再点一次，才打开调色盘换色
                    Color mine = _editMini ? _miniCustom : _customColor;
                    bool has = _editMini ? _hasMiniCustom : _hasCustom;
                    Color cur = _editMini ? _miniAccent : Theme.Accent1;
                    if (has && cur.ToArgb() != mine.ToArgb())
                    {
                        if (_editMini) SetMiniAccent(mine); else SetAccent(mine);
                    }
                    else PickCustomAccent();
                }
                else
                {
                    if (_editMini) SetMiniAccent(Theme.Swatches[hitSw]);
                    else SetAccent(Theme.Swatches[hitSw]);
                }
                return;
            }
            // 滑杆
            if (new Rectangle(_rTrack.X - 10, _rTrack.Y - 14, _rTrack.Width + 20, 36).Contains(e.Location))
            {
                _dragSlider = true;
                Capture = true;
                SetMiniOpacityFromX(e.X);
                return;
            }

            if (e.Y < HeaderH) Native.DragWindow(Handle);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragSlider)
            {
                _dragSlider = false;
                Capture = false;
                SaveSettings();
            }
        }

        // ---------------- 日志与状态 ----------------

        private void Log(string text)
        {
            if (_txtLog.Lines.Length > 200) _txtLog.Clear();
            _txtLog.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + text + Environment.NewLine);
        }

        private void SetStatus(string text)
        {
            _pill.Text = text;
            if (text.Contains("运行中")) _pill.Tone = Theme.Green;
            else if (text.Contains("暂停") || text.Contains("倒计时") || text.Contains("秒后")) _pill.Tone = Theme.Orange;
            else if (text.Contains("停止") || text.Contains("完成")) _pill.Tone = Theme.Gray;
            else if (text.Contains("失败") || text.Contains("出错") || text.Contains("必须")) _pill.Tone = Theme.Red;
            else _pill.Tone = Theme.Blue;
        }

        // ---------------- 动态主题 ----------------

        /// <summary>点状态条右侧的「动效」胶囊：打开动效面板，多选叠加。</summary>
        private void OpenFxPanel()
        {
            if (_fxPanel != null && !_fxPanel.IsDisposed)
            {
                _fxPanel.Activate();
                return;
            }
            FxPanelForm dlg = new FxPanelForm();
            _fxPanel = dlg;
            dlg.OnChanged = delegate { RefreshFx(); };
            dlg.FormClosed += delegate
            {
                Theme.FxPos = dlg.Location;
                if (ReferenceEquals(_fxPanel, dlg)) _fxPanel = null;
                SaveSettings();
            };
            if (TopMost) dlg.TopMost = true;
            Rectangle anchor = (_mini != null && !_mini.IsDisposed && _mini.Visible) ? _mini.Bounds : Bounds;
            bool placed = false;
            if (!Theme.FxPos.IsEmpty)
            {
                Rectangle wa = Screen.FromPoint(Theme.FxPos).WorkingArea;
                if (wa.IntersectsWith(new Rectangle(Theme.FxPos, dlg.Size)))
                {
                    dlg.StartPosition = FormStartPosition.Manual;
                    dlg.Location = Theme.FxPos;
                    placed = true;
                }
            }
            if (!placed)
            {
                // 优先贴在主窗左侧（主窗几乎顶到屏幕上下边，上下放会互相压住）
                Rectangle wa = Screen.FromRectangle(anchor).WorkingArea;
                int x = anchor.Left - dlg.Width - 12;
                int y = anchor.Top + 64;
                if (x >= wa.Left + 8 && y + dlg.Height <= wa.Bottom - 8)
                {
                    dlg.StartPosition = FormStartPosition.Manual;
                    dlg.Location = new Point(x, y);
                }
                else PlaceNear(dlg, anchor);
            }
            dlg.Show(DialogOwner);
        }

        /// <summary>状态条上的雨量胶囊：关 → 毛毛雨 → 小雨 → 中雨 → 大雨 → 关。</summary>
        private void SyncRainPill()
        {
            if (_pill == null) return;
            bool on = Motion.On(7);
            _pill.RainOn = on;
            _pill.RainText = "雨·" + (on ? Motion.RainNames[Motion.RainLevel] : "关");
            _pill.Invalidate();
        }

        /// <summary>单独一颗雨量按钮：不用开动效面板也能自己挑雨。</summary>
        private void CycleRain()
        {
            if (!Motion.On(7))
            {
                Motion.RainLevel = 0;                 // 从毛毛雨开始往上加
                Motion.Set(7, true);
            }
            else if (Motion.RainLevel < 3) Motion.RainLevel++;
            else Motion.Set(7, false);                // 大雨再点一下 → 关
            RefreshFx();
        }

        /// <summary>动效组合变了：重启帧计时、刷新胶囊文字、落盘。</summary>
        /// <summary>帧计时器：有动效，或者玻璃主题要飘雾，都得让它转。</summary>
        private void SyncFxTimer()
        {
            // 真透明下没有常驻的玻璃雾，只有你自己开了「雨雾」或「雨」才需要动帧
            bool need = Theme.ClearGlass
                ? (Motion.Mist > 0.01f || Motion.Rain > 0.02f)
                : (Motion.ActiveCount > 0 || Theme.Glass);
            if (need)
            {
                _fxLast = DateTime.Now;
                _fxTimer.Start();
            }
            else _fxTimer.Stop();
        }

        private void RefreshFx()
        {
            Motion.Reset();
            _fxLast = DateTime.Now;
            SyncFxTimer();

            if (_pill != null)
            {
                _pill.FxText = "动效 · " + Motion.Describe();
                SyncRainPill();
                _pill.Invalidate();
            }
            Invalidate();
            if (_btnToggle != null) _btnToggle.Invalidate();
            if (_fxPanel != null && !_fxPanel.IsDisposed) _fxPanel.Refresh2();
            Log("动态主题 —— " + Motion.DescribeLong());
            SaveSettings();
        }

        private void FxTick(object sender, EventArgs e)
        {
            DateTime now = DateTime.Now;
            float dt = (float)(now - _fxLast).TotalSeconds;
            _fxLast = now;
            Motion.Tick(dt);

            // 窗口藏起来了就只走时间轴，不画，省 CPU
            if (!Visible || WindowState == FormWindowState.Minimized) return;

            Invalidate();
            if (_pill != null && _pill.Visible) _pill.Invalidate();
            if (_btnToggle != null && _btnToggle.Visible) _btnToggle.Invalidate();
            if (Theme.Glass)
            {
                if (_btnOnce != null) _btnOnce.Invalidate();
                if (_btnMini != null) _btnMini.Invalidate();
                if (_btnExit != null) _btnExit.Invalidate();
                if (_btnTheme != null) _btnTheme.Invalidate();
            }
        }

        // ---------------- 迷你小窗 ----------------

        /// <summary>还差多少次发完；0 次表示不限，返回 -1。</summary>
        private int RemainCount()
        {
            if (_pendingCount <= 0) return -1;
            int left = _pendingCount - _totalCount;
            return left < 0 ? 0 : left;
        }

        // 拖动结束：记住位置，下次唤出小窗还在这儿
        public void RememberMiniPos(Point p)
        {
            if (_miniPos == p) return;
            _miniPos = p;
            SaveSettings();
        }

        // 倒计时阶段还没开始发，剩余 = 本次总次数（续跑时减去已发过的）
        private int PendingRemain()
        {
            if (_pendingCount <= 0) return -1;
            int used = _resuming ? _baseCount : 0;
            int left = _pendingCount - used;
            return left < 0 ? 0 : left;
        }

        private void EnsureMini()
        {
            if (_mini == null || _mini.IsDisposed)
            {
                _mini = new MiniForm(this);
                if (!_miniPos.IsEmpty) _mini.Location = _miniPos;
                _mini.IdleOpacity = _miniOpacity;
                _mini.SetCount(_lastCount);
                _mini.SetState(StateForUi(), StateColor(), _engine.Running);
                _mini.SetCountdown(_pendingStart ? _remainSeconds : -1);
                _mini.SetRemain(RemainCount());
            }
        }

        public void ShowMini()
        {
            EnsureMini();
            if (_pendingStart)          // 倒计时中途切到小窗也要看到剩余秒数
            {
                _mini.SetState("即将开始", StateColor(), false);
                _mini.SetRemain(PendingRemain());
                _mini.SetCountdown(_remainSeconds);
            }
            if (!Visible)               // 大窗已经收起了，直接进小窗
            {
                ShowMiniNow();
                return;
            }
            if (_fadeOutTimer != null && _fadeOutTimer.Enabled) return;   // 正在收起，别叠加
            AnimateToMini();
        }

        private void ShowMiniNow()
        {
            _mini.ClampToScreen();
            _mini.Opacity = 0.0;        // 先透明再显示，避免弹出瞬间闪一帧实心
            _mini.Show();
            _mini.BringToFront();
            _mini.BeginEnter();
            Hide();
        }

        /// <summary>大窗淡出 + 微微上收，再把小窗弹出来。</summary>
        private void AnimateToMini()
        {
            if (_fadeOutTimer == null)
            {
                _fadeOutTimer = new WinTimer { Interval = 16 };
                _fadeOutTimer.Tick += FadeOutTick;
            }
            _fadeOutHome = Location;

            // 朝小窗的方向轻微漂移，让“收进小窗”有方向感
            Rectangle mb = _mini.Bounds;
            double dx = (mb.X + mb.Width / 2.0) - (Location.X + Width / 2.0);
            double dy = (mb.Y + mb.Height / 2.0) - (Location.Y + Height / 2.0);
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1) { dx = 0; dy = 1; len = 1; }
            _fadeDx = dx / len * 26.0;
            _fadeDy = dy / len * 26.0;

            _fadeOutK = 0;
            _fadeOutTimer.Start();
        }

        private void FadeOutTick(object sender, EventArgs e)
        {
            _fadeOutK = Math.Min(1.0, _fadeOutK + 0.095);
            double k = _fadeOutK;
            Opacity = Math.Max(0.0, 1.0 - k);
            Location = new Point(_fadeOutHome.X + (int)Math.Round(_fadeDx * k),
                                 _fadeOutHome.Y + (int)Math.Round(_fadeDy * k));
            if (k >= 1.0)
            {
                _fadeOutTimer.Stop();
                Opacity = 1.0;
                Location = _fadeOutHome;
                ShowMiniNow();
            }
        }

        public void RestoreFromMini()
        {
            if (_mini != null && !_mini.IsDisposed && _mini.Visible)
            {
                // 小窗先淡出，再让大窗淡入
                _mini.BeginExit(delegate { DoRestoreFromMini(); });

                // 兜底：小窗退场动画万一没回调，450ms 后强制把大窗拉回来
                if (_backFromMiniGuard == null)
                {
                    _backFromMiniGuard = new WinTimer { Interval = 450 };
                    _backFromMiniGuard.Tick += delegate
                    {
                        _backFromMiniGuard.Stop();
                        if (!Visible) DoRestoreFromMini();
                    };
                }
                _backFromMiniGuard.Start();
                return;
            }
            DoRestoreFromMini();
        }

        /// <summary>把大窗拉回屏幕内并显示；小窗若还留着就一并收起。</summary>
        private void DoRestoreFromMini()
        {
            if (_backFromMiniGuard != null) _backFromMiniGuard.Stop();
            if (_mini != null && !_mini.IsDisposed && _mini.Visible)
            {
                try { _mini.Hide(); } catch { }
            }
            Show();
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            ClampToWorkingArea();
            Activate();
            BringToFront();
            FadeIn();
        }

        /// <summary>窗口跑到屏幕外就拽回来，免得“点回来却看不到”。</summary>
        private void ClampToWorkingArea()
        {
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int x = Location.X, y = Location.Y;
            if (x > wa.Right - 80) x = wa.Right - Width;
            if (y > wa.Bottom - 80) y = wa.Bottom - Height;
            if (x < wa.Left - Width + 80) x = wa.Left;
            if (y < wa.Top - 40) y = wa.Top;
            if (x != Location.X || y != Location.Y) Location = new Point(x, y);
        }

        // ---------------- 外观：颜色与透明度 ----------------

        /// <summary>换色时正在动画过渡，这里给出目标色，勾选/落盘都用它。</summary>
        private Color AccentTarget
        {
            get { return _colorT < 1.0 ? _colorTo : Theme.Accent1Raw; }
        }

        /// <summary>色板当前在改哪一个窗的颜色。</summary>
        private Color EditTarget
        {
            get { return _editMini ? _miniAccent : AccentTarget; }
        }

        /// <summary>改小窗颜色：只动小窗，不碰主窗。</summary>
        private void SetMiniAccent(Color c)
        {
            _miniAccent = c;
            Theme.MiniAccent = c;
            if (_mini != null) { _mini.Invalidate(); }
            Log("小窗颜色已改为 #" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"));
            SaveSettings();
            Invalidate(_cardLook);
            if (_pill != null) Invalidate();
        }

        private void SetAccent(Color c, bool quiet = false)
        {
            // 选到透明玻璃那一格就进玻璃模式，选别的颜色就退出来
            Theme.Glass = (c.ToArgb() == Theme.GlassSwatch.ToArgb());
            Theme.ClearGlass = (c.ToArgb() == Theme.ClearSwatch.ToArgb());
            ApplyClearKey();                            // 真透明要改窗口的抠图色
            SyncFxTimer();                              // 玻璃要飘雾；退出玻璃就停帧
            if (c.ToArgb() == Theme.Accent1Raw.ToArgb() && _colorT >= 1.0)
            {
                Invalidate();                       // 颜色没变但玻璃开关变了，也要重画
                return;
            }

            if (_colorTimer == null)
            {
                _colorTimer = new WinTimer { Interval = 10 };   // 30 帧 × 10ms ≈ 300ms 过渡
                _colorTimer.Tick += ColorTick;
            }
            _colorFrom = (Color)Theme.Accent1Raw;
            _colorTo = c;
            _colorT = 0.0;
            _colorTimer.Start();
            _themeIdx = -1;                    // 手调过颜色就不再算某一套主题

            if (!quiet) Log("主色调已改为 #" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"));
            SaveSettings();
        }

        /// <summary>「真透明」胶囊：开就是把底色整块抠掉，关就回到开之前那个颜色。</summary>
        private void ToggleClear()
        {
            if (Theme.ClearGlass)
            {
                SetAccent(_accentPreClear, true);
                Theme.Glass = false;
                Theme.ClearGlass = false;
                ApplyClearKey();
                Log("真透明关闭，回到 " + ColorTranslator.ToHtml(_accentPreClear));
                SetStatus("真透明：关 · 底色已恢复");
            }
            else
            {
                _accentPreClear = Color.FromArgb(Theme.Accent1Raw.R, Theme.Accent1Raw.G, Theme.Accent1Raw.B);
                SetAccent(Theme.ClearSwatch, true);
                Log("真透明开启：底色和卡片内里都抠掉，直接看见桌面");
                SetStatus("真透明：开 · 只留字和控件，桌面直接透过来");
            }
            SaveSettings();
            Invalidate(true);
            if (_pill != null) _pill.Invalidate();
        }

        /// <summary>
        /// 真透明开关：把窗体的抠图键色设成 ClearKey，凡是画成这个色的像素都会变成“洞”，
        /// 桌面、别的窗口直接透出来；字和控件照常画，所以看着还是完整的界面。
        /// </summary>
        private void ApplyClearKey()
        {
            if (Theme.ClearGlass)
            {
                BackColor = Theme.ClearKey;
                TransparencyKey = Theme.ClearKey;
                // 注意：这里绝对不能设 Opacity<1。一旦窗体变成“分层窗口”，子控件（按钮、输入框、标签）
                // 就画不进分层表面，整排控件会凭空消失。保持不透明才能让子控件正常显示。
                if (Opacity < 1.0) Opacity = 1.0;
                if (IsHandleCreated)
                    BeginInvoke((MethodInvoker)ReapplyClearKey);
            }
            else if (TransparencyKey != Color.Empty)
            {
                TransparencyKey = Color.Empty;
                BackColor = Color.FromArgb(250, 251, 254);
            }
            Invalidate(true);
        }

        /// <summary>重设一次抠图键色，逼系统按当前画面重新算透明形状。</summary>
        private void ReapplyClearKey()
        {
            if (!Theme.ClearGlass || !IsHandleCreated) return;
            TransparencyKey = Color.Empty;
            BackColor = Theme.ClearKey;
            TransparencyKey = Theme.ClearKey;
            Invalidate(true);
        }

        /// <summary>换色过渡，固定 30 帧：1/30 … 30/30。</summary>
        private void ColorTick(object sender, EventArgs e)
        {
            _colorT += 1.0 / 30.0;                  // 固定 30 帧走完
            bool last = _colorT >= 0.999;
            Theme.SetAccent(last ? _colorTo : Gfx.Mix(_colorFrom, _colorTo, (float)_colorT));

            _btnToggle.Fill1 = Theme.Accent1;
            _btnToggle.Fill2 = Theme.Accent2;
            _btnToggle.TextColor = Theme.OnAccent();
            _btnToggle.Invalidate();
            Invalidate();
            if (_mini != null && !_mini.IsDisposed) _mini.Invalidate();

            if (last) _colorTimer.Stop();
        }

        /// <summary>颜色反转：把当前主色的 RGB 取反，点一次翻一次。</summary>
        private void InvertAccent()
        {
            Color c = Theme.Accent1Raw;
            Color inv = Color.FromArgb(255 - c.R, 255 - c.G, 255 - c.B);
            // 个别极深色反相后会黑得发闷，往亮里提一档保证能用
            double lum = (0.299 * inv.R + 0.587 * inv.G + 0.114 * inv.B) / 255.0;
            if (lum < 0.14) inv = Gfx.Lift(inv, 0.34f);

            SetAccent(inv);
            SetStatus("主色调已反转 —— #" + inv.R.ToString("X2") + inv.G.ToString("X2") + inv.B.ToString("X2"));
        }

        /// <summary>模态框的 owner：小窗开着就以小窗为准，免得主窗隐藏时对话框飘到屏幕角落。</summary>
        private IWin32Window DialogOwner
        {
            get
            {
                if (_mini != null && !_mini.IsDisposed && _mini.Visible) return _mini;
                return this;
            }
        }

        /// <summary>把弹出的取色面板放到小窗（或主窗）旁边，并保证整个落在屏幕内。</summary>
        private void PlaceNear(Form dlg, Rectangle anchor)
        {
            Rectangle wa = Screen.FromRectangle(anchor).WorkingArea;
            int x = anchor.X + anchor.Width / 2 - dlg.Width / 2;
            int y = anchor.Y - dlg.Height - 10;
            if (y < wa.Top + 8) y = anchor.Bottom + 10;
            if (y + dlg.Height > wa.Bottom - 8) y = Math.Max(wa.Top + 8, wa.Bottom - dlg.Height - 8);
            if (x < wa.Left + 8) x = wa.Left + 8;
            if (x + dlg.Width > wa.Right - 8) x = wa.Right - dlg.Width - 8;
            dlg.StartPosition = FormStartPosition.Manual;
            dlg.Location = new Point(x, y);
        }

        /// <summary>从小窗上直接调小窗颜色。</summary>
        internal void PickMiniColor()
        {
            Rectangle anchor = (_mini != null && !_mini.IsDisposed && _mini.Visible) ? _mini.Bounds : Bounds;
            using (SwatchPickerForm dlg = new SwatchPickerForm(_miniAccent))
            {
                if (TopMost) dlg.TopMost = true;
                PlaceNear(dlg, anchor);
                DialogResult r = dlg.ShowDialog(DialogOwner);
                if (r == DialogResult.OK)
                {
                    _miniCustom = dlg.SelectedColor;
                    _hasMiniCustom = true;
                    SetMiniAccent(dlg.SelectedColor);
                }
                else if (r == DialogResult.Retry)
                {
                    bool old = _editMini;
                    _editMini = true;
                    try { PickCustomAccent(); }
                    finally { _editMini = old; }
                }
            }
        }

        /// <summary>打开主题颜色馆：挑一套就同时换掉主窗主色和小窗色。</summary>
        private void OpenThemeGallery()
        {
            Rectangle anchor = (_mini != null && !_mini.IsDisposed && _mini.Visible) ? _mini.Bounds : Bounds;
            using (ThemeGalleryForm dlg = new ThemeGalleryForm(IndexOfAccent(Theme.Accent1Raw)))
            {
                if (TopMost) dlg.TopMost = true;
                dlg.OnPick = delegate(int i)
                {
                    ApplyThemePreset(i);
                    dlg.SetCurrent(i);
                };
                dlg.OnMoved = delegate(Point pt)
                {
                    Theme.GalleryPos = pt;
                    SaveSettings();          // 下次打开还停在这儿
                };
                // 没拖过就贴在主窗旁边；拖过就回到原地（超出屏幕才重新贴）
                Rectangle wa = Screen.FromRectangle(anchor).WorkingArea;
                if (!Theme.GalleryPos.IsEmpty && wa.IntersectsWith(new Rectangle(Theme.GalleryPos, dlg.ClientSize)))
                {
                    dlg.StartPosition = FormStartPosition.Manual;
                    dlg.Location = Theme.GalleryPos;
                }
                else PlaceNear(dlg, anchor);
                dlg.ShowDialog(DialogOwner);
            }
        }

        /// <summary>按当前主色反查是第几套主题，非预设色返回 -1。</summary>
        private static int IndexOfAccent(Color c)
        {
            for (int i = 0; i < Theme.Presets.Length; i++)
                if (Theme.Presets[i].Main.ToArgb() == c.ToArgb()) return i;
            return -1;
        }

        /// <summary>套用第 idx 套主题色。</summary>
        private void ApplyThemePreset(int idx)
        {
            if (idx < 0 || idx >= Theme.Presets.Length) return;
            Theme.ThemePreset p = Theme.Presets[idx];

            _miniCustom = p.Mini;
            _hasMiniCustom = true;
            _miniAccent = p.Mini;
            Theme.MiniAccent = p.Mini;
            _miniAccentSet = true;
            if (_mini != null && !_mini.IsDisposed) _mini.Invalidate();

            SetAccent(p.Main, true);
            Theme.Glass = p.Glass;                      // 透明玻璃分类里的套子整窗走半透
            Theme.ClearGlass = p.Clear;                 // 真透明：整块底抠掉
            if (!p.Clear) Theme.ClearGlass = (p.Main.ToArgb() == Theme.ClearSwatch.ToArgb());
            ApplyClearKey();
            _themeIdx = idx;
            SyncFxTimer();                              // 进了玻璃就起雾，帧计时器得转

            string m = "#" + p.Main.R.ToString("X2") + p.Main.G.ToString("X2") + p.Main.B.ToString("X2");
            string mi = "#" + p.Mini.R.ToString("X2") + p.Mini.G.ToString("X2") + p.Mini.B.ToString("X2");
            SetStatus("主题已切换 —— " + p.Name + "（主色 " + m + "，小窗 " + mi + "）");
            Log("主题：" + p.Name + "，主色 " + m + "，小窗 " + mi);
            SaveSettings();
            Invalidate(_cardLook);
        }

        private void PickCustomAccent()
        {
            Color start = _editMini ? _miniAccent : Theme.Accent1;
            Rectangle anchor = (_mini != null && !_mini.IsDisposed && _mini.Visible) ? _mini.Bounds : Bounds;
            using (ColorPickerForm dlg = new ColorPickerForm(start))
            {
                if (TopMost) dlg.TopMost = true;
                PlaceNear(dlg, anchor);
                if (dlg.ShowDialog(DialogOwner) == DialogResult.OK)
                {
                    if (_editMini)
                    {
                        _miniCustom = dlg.SelectedColor;
                        _hasMiniCustom = true;
                        SetMiniAccent(dlg.SelectedColor);
                    }
                    else
                    {
                        _customColor = dlg.SelectedColor;
                        _hasCustom = true;
                        SetAccent(dlg.SelectedColor);
                    }
                }
            }
        }

        private void SetMiniOpacityFromX(int x)
        {
            double k = (x - _rTrack.X) / (double)_rTrack.Width;
            if (k < 0) k = 0;
            if (k > 1) k = 1;
            double v = Math.Round(0.55 + 0.45 * k, 2);
            if (Math.Abs(v - _miniOpacity) < 0.005) return;
            ApplyMiniOpacity(v, false);
        }

        /// <summary>拖滑杆或直接填数字都走这里；fromBox 为 true 表示来自输入框。</summary>
        private void ApplyMiniOpacity(double v, bool fromBox)
        {
            if (v > 1.0) v = 1.0;
            if (v < 0.55) v = 0.55;
            _miniOpacity = v;

            if (_mini != null && !_mini.IsDisposed)
            {
                _mini.IdleOpacity = v;
                _mini.RefreshOpacity();
            }

            // 两边互相同步，避免来回触发
            _syncingOpacity = true;
            if (_numOpacity != null) _numOpacity.Value = (decimal)v;
            _syncingOpacity = false;

            if (fromBox) SaveSettings();
            Invalidate(_cardLook);
        }

        /// <summary>输入框里改数字：0.55–1.00，超过 1 按 1 处理。</summary>
        private void ApplyOpacityFromBox()
        {
            if (_syncingOpacity || _numOpacity == null) return;
            double v;
            if (!double.TryParse(_numOpacity.Text.Replace(",", "."), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out v)) return;      // 输到一半（如 "0."）先不管

            bool clamp = false;
            if (v > 1.0) { v = 1.0; clamp = true; }
            if (v < 0.55) { v = 0.55; clamp = true; }

            if (Math.Abs(v - _miniOpacity) < 0.0005 && !clamp) return;
            ApplyMiniOpacity(v, true);

            if (clamp)      // 只有真的越界时才回写规范化后的数字，正常输入不打断
            {
                _syncingOpacity = true;
                _numOpacity.Value = (decimal)v;
                _syncingOpacity = false;
            }
        }

        // ---------------- 设置持久化 ----------------

        private static string SettingsPath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "鼠标模拟器");
            try { Directory.CreateDirectory(dir); }
            catch { }
            return Path.Combine(dir, "settings.txt");
        }

        private void LoadSettings()
        {
            try
            {
                string path = SettingsPath();
                if (!File.Exists(path)) return;
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    if (k == "accent")
                    {
                        try
                        {
                            Color ac = ColorTranslator.FromHtml(v);
                            Theme.SetAccent(ac);
                            Theme.Glass = (ac.ToArgb() == Theme.GlassSwatch.ToArgb());
                        }
                        catch { }
                    }
                    else if (k == "glass") Theme.Glass = (v == "1");
                    else if (k == "clear") Theme.ClearGlass = (v == "1");
                    else if (k == "miniAccent")
                    {
                        try { _miniAccent = ColorTranslator.FromHtml(v); Theme.MiniAccent = _miniAccent; _miniAccentSet = true; }
                        catch { }
                    }
                    else if (k == "miniCustom")
                    {
                        try
                        {
                            Color mc = ColorTranslator.FromHtml(v);
                            _miniCustom = Color.FromArgb(mc.R, mc.G, mc.B);
                            _hasMiniCustom = true;
                        }
                        catch { }
                    }
                    else if (k == "editMini") _editMini = (v == "1");
                    else if (k == "miniOpacity")
                    {
                        double d;
                        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                            _miniOpacity = Math.Max(0.55, Math.Min(1.0, d));
                    }
                    else if (k == "custom")
                    {
                        try
                        {
                            Color cc = ColorTranslator.FromHtml(v);
                            _customColor = Color.FromArgb(cc.R, cc.G, cc.B);
                            _hasCustom = true;
                        }
                        catch { }
                    }
                    else if (k == "btn") { int bv; if (int.TryParse(v, out bv) && bv >= 0 && bv <= 2) _mouseBtn = bv; }
                    else if (k == "dbl") _dblClick = (v == "1");
                    else if (k == "fixed") _fixedPos = (v == "1");
                    else if (k == "px") { int pv; if (int.TryParse(v, out pv)) _savedX = pv; }
                    else if (k == "py") { int pv; if (int.TryParse(v, out pv)) _savedY = pv; }
                    else if (k == "miniPos")
                    {
                        string[] xy = v.Split(',');
                        int px, py;
                        if (xy.Length == 2 && int.TryParse(xy[0].Trim(), out px)
                            && int.TryParse(xy[1].Trim(), out py))
                            _miniPos = new Point(px, py);
                    }
                    else if (k == "galleryPos")
                    {
                        string[] xy = v.Split(',');
                        int px, py;
                        if (xy.Length == 2 && int.TryParse(xy[0].Trim(), out px)
                            && int.TryParse(xy[1].Trim(), out py))
                            Theme.GalleryPos = new Point(px, py);
                    }
                    else if (k == "fx")
                    {
                        Motion.Mask = 0;
                        if (v.Length > 0 && (v[0] == 'm' || v[0] == 'M'))
                        {
                            int mv;
                            if (int.TryParse(v.Substring(1), out mv)) Motion.Mask = mv & ((1 << Motion.Count) - 1);
                        }
                        else
                        {
                            int fv;                                  // 旧配置：单个模式 1..5
                            if (int.TryParse(v, out fv) && fv > 0 && fv <= 5) Motion.Mask = 1 << (fv - 1);
                        }
                    }
                    else if (k == "wind")
                    {
                        float wf;
                        if (float.TryParse(v, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out wf))
                        {
                            if (Math.Abs(wf) > 1.5f) wf /= 100f;      // 旧配置写的是百分数
                            if (wf > 1f) wf = 1f; else if (wf < -1f) wf = -1f;
                            Motion.Wind = wf;
                        }
                    }
                    else if (k == "rain")
                    {
                        int rl;
                        if (int.TryParse(v, out rl) && rl >= 0 && rl <= 3) Motion.RainLevel = rl;
                    }
                    else if (k == "fxPos")
                    {
                        string[] xy = v.Split(',');
                        int px, py;
                        if (xy.Length == 2 && int.TryParse(xy[0].Trim(), out px)
                            && int.TryParse(xy[1].Trim(), out py))
                            Theme.FxPos = new Point(px, py);
                    }
                    else if (k == "top")
                    {
                        _alwaysTop = (v == "1");
                        TopMost = _alwaysTop;
                    }
                }
            }
            catch { }
            ApplyClearKey();                    // 配置里写着 clear=1 就直接进真透明
        }

        private void SaveSettings()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                Color accentToSave = AccentTarget;
                sb.AppendLine("accent=" + ColorTranslator.ToHtml(Color.FromArgb(accentToSave.R, accentToSave.G, accentToSave.B)));
                if (_hasCustom)
                    sb.AppendLine("custom=" + ColorTranslator.ToHtml(Color.FromArgb(_customColor.R, _customColor.G, _customColor.B)));
                sb.AppendLine("miniOpacity=" + _miniOpacity.ToString("0.00", CultureInfo.InvariantCulture));
                sb.AppendLine("miniAccent=" + ColorTranslator.ToHtml(Color.FromArgb(_miniAccent.R, _miniAccent.G, _miniAccent.B)));
                if (_hasMiniCustom)
                    sb.AppendLine("miniCustom=" + ColorTranslator.ToHtml(Color.FromArgb(_miniCustom.R, _miniCustom.G, _miniCustom.B)));
                sb.AppendLine("editMini=" + (_editMini ? "1" : "0"));
                if (!_miniPos.IsEmpty) sb.AppendLine("miniPos=" + _miniPos.X + "," + _miniPos.Y);
                sb.AppendLine("btn=" + _mouseBtn);
                sb.AppendLine("dbl=" + (_dblClick ? "1" : "0"));
                sb.AppendLine("fixed=" + (_fixedPos ? "1" : "0"));
                if (_numX != null)
                {
                    sb.AppendLine("px=" + (int)_numX.Value);
                    sb.AppendLine("py=" + (int)_numY.Value);
                }
                sb.AppendLine("top=" + (_alwaysTop ? "1" : "0"));
                sb.AppendLine("fx=m" + Motion.Mask);
            if ((Motion.Mask & 128) != 0) sb.AppendLine("rain=" + Motion.RainLevel);
                if (Math.Abs(Motion.Wind) > 0.004f)
                    sb.AppendLine("wind=" + Motion.Wind.ToString("0.00",
                        System.Globalization.CultureInfo.InvariantCulture));
                if (Theme.Glass) sb.AppendLine("glass=1");
                if (Theme.ClearGlass) sb.AppendLine("clear=1");
                if (!Theme.FxPos.IsEmpty) sb.AppendLine("fxPos=" + Theme.FxPos.X + "," + Theme.FxPos.Y);
                if (!Theme.GalleryPos.IsEmpty) sb.AppendLine("galleryPos=" + Theme.GalleryPos.X + "," + Theme.GalleryPos.Y);
                File.WriteAllText(SettingsPath(), sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        // ---------------- 大窗淡入 ----------------

        /// <summary>从任务栏还原：0.30 → 1.00，10 帧 × 14ms ≈ 140ms。</summary>
        private void PlayRestoreFade()
        {
            if (_fadeTimer != null) _fadeTimer.Stop();
            Opacity = 0.30;
            if (_restoreTimer == null)
            {
                _restoreTimer = new WinTimer { Interval = 14 };
                _restoreTimer.Tick += delegate
                {
                    double next = Opacity + 0.07;
                    if (next >= 1.0)
                    {
                        Opacity = 1.0;
                        _restoreTimer.Stop();
                        // 淡入时会临时变成分层窗口（子控件会短暂不见），回到不透明后重算一次透明形状
                        if (Theme.ClearGlass) BeginInvoke((MethodInvoker)ReapplyClearKey);
                    }
                    else Opacity = next;
                };
            }
            _restoreTimer.Start();
        }

        private void FadeIn()
        {
            if (_fadeTimer == null)
            {
                _fadeTimer = new WinTimer { Interval = 16 };
                _fadeTimer.Tick += delegate
                {
                    Opacity = Math.Min(1.0, Opacity + 0.10);
                    if (Opacity >= 1.0) _fadeTimer.Stop();
                };
            }
            Opacity = 0.0;
            _fadeTimer.Start();
        }

        public void StopNow()
        {
            StopRun("手动停止");
        }

        private string StateForUi()
        {
            if (_engine.Running) return "运行中";
            if (_pendingStart) return "即将开始";
            if (_totalCount > 0 || _accumSeconds > 0) return "已暂停";
            return "待机";
        }

        private Color StateColor()
        {
            if (_engine.Running) return Color.FromArgb(74, 222, 128);
            if (_pendingStart) return Color.FromArgb(250, 204, 21);
            if (_totalCount == 0 && _accumSeconds == 0) return Color.FromArgb(150, 155, 165);
            return Color.FromArgb(251, 146, 60);
        }

        // ---------------- 核心操作 ----------------

        private void DoOnce()
        {
            if (_engine.Running) return;
            try
            {
                _numX.Commit();
                _numY.Commit();
                int x = (int)_numX.Value, y = (int)_numY.Value;
                bool ok = Native.SendClick(_mouseBtn, (int)_numHold.Value, _fixedPos, x, y);
                if (_dblClick)
                {
                    System.Threading.Thread.Sleep(24);
                    ok = Native.SendClick(_mouseBtn, (int)_numHold.Value, _fixedPos, x, y) && ok;
                }
                SetStatus(ok ? "已点一次（" + BtnName(_mouseBtn) + (_dblClick ? " 双击" : "") + "）"
                             : "点击失败（可能被安全软件拦截）");
                Log("单次点击 " + (ok ? "成功" : "失败"));
            }
            catch (Exception ex)
            {
                SetStatus("出错：" + ex.Message);
            }
        }

        /// <summary>0 左键 / 1 右键 / 2 中键。</summary>
        internal static string BtnName(int i)
        {
            return i == 1 ? "右键" : (i == 2 ? "中键" : "左键");
        }

        // ---------------- 固定坐标 ----------------

        /// <summary>固定坐标时坐标框可编辑，跟随光标时置灰。</summary>
        private void ApplyPosUi()
        {
            if (_numX == null) return;
            _numX.Enabled = _fixedPos;
            _numY.Enabled = _fixedPos;
        }

        private void SetFixedPos(bool on)
        {
            _fixedPos = on;
            ApplyPosUi();
            SaveSettings();
            Invalidate(_cardParams);
            Log(on ? "点击位置：固定坐标（" + (int)_numX.Value + ", " + (int)_numY.Value + "）"
                   : "点击位置：跟随光标");
        }

        /// <summary>拾取坐标：窗口淡下去，3 秒后把光标位置填进坐标框。</summary>
        private void PickPoint()
        {
            if (_engine.Running || _pendingStart)
            {
                SetStatus("先停下当前任务，再拾取坐标");
                return;
            }
            if (_pickTimer.Enabled) return;

            _pickLeft = 3;
            Opacity = 0.18;
            SetStatus("3 秒后记录光标位置，请把鼠标移到目标处…");
            Log("开始拾取坐标：3 秒后记录");
            _pickTimer.Start();
        }

        private void PickTick(object sender, EventArgs e)
        {
            _pickLeft--;
            if (_pickLeft > 0)
            {
                SetStatus(_pickLeft + " 秒后记录光标位置…");
                return;
            }

            _pickTimer.Stop();
            Point p = Native.CursorPos();
            int x = Math.Max(0, Math.Min(9999, p.X));
            int y = Math.Max(0, Math.Min(9999, p.Y));
            _numX.Value = x;
            _numY.Value = y;
            _fixedPos = true;
            ApplyPosUi();
            Opacity = 1.0;
            SaveSettings();
            Invalidate(_cardParams);
            SetStatus("已记录坐标（" + x + ", " + y + "），点击位置切到固定坐标");
            Log("拾取到坐标 " + x + ", " + y);
        }

        public void Toggle()
        {
            if (_engine.Running)
            {
                StopRun("已暂停");
                return;
            }
            if (_pendingStart)      // 倒计时期间按钮写着「取消」，按下去就该真的取消
            {
                CancelCountdown();
                return;
            }
            BeginStart();
        }

        private void CancelCountdown()
        {
            _countdownTimer.Stop();
            _pendingStart = false;
            _remainSeconds = 0;
            ResetUi();
            SetStatus("已取消 —— 还没开始点");
            Log("取消：倒计时被中断");
            if (_mini != null && !_mini.IsDisposed)
            {
                _mini.SetCountdown(-1);
                _mini.SetState("待机中", Color.FromArgb(148, 163, 184), false);
            }
        }

        private void BeginStart()
        {
            // 输入框平时只在失焦/回车时把文字转成数值，这里先收一遍，
            // 免得改完数字直接按 F10 还按旧值跑
            _numInterval.Commit();
            _numHold.Commit();
            _numCount.Commit();
            _numDelay.Commit();
            _numDuration.Commit();

            double interval = (double)_numInterval.Value;
            int hold = (int)_numHold.Value;
            int count = (int)_numCount.Value;
            int delay = (int)_numDelay.Value;
            double duration = (double)_numDuration.Value * 60.0;   // 界面填分钟，内部按秒算

            if (interval <= 0)
            {
                SetStatus("间隔必须大于 0");
                return;
            }

            _numX.Commit();
            _numY.Commit();

            _pendingIntervalMs = interval * 1000.0;
            _pendingHold = hold;
            _pendingCount = count;
            _pendingBtn = _mouseBtn;
            _pendingDbl = _dblClick;
            _pendingFixed = _fixedPos;
            _pendingPx = (int)_numX.Value;
            _pendingPy = (int)_numY.Value;
            _pendingDuration = duration;
            _btnOnce.Enabled = false;

            // 上一轮限时已经跑满 → 这次按全新一轮算，不然会一发就停
            if (duration > 0 && !_engine.Running && !_resuming && _accumSeconds >= duration)
            {
                _accumSeconds = 0;
                _totalCount = 0;
                _baseCount = 0;
            }

            if (delay <= 0)
            {
                Launch();
                return;
            }

            _pendingStart = true;
            _remainSeconds = delay;
            _btnToggle.Text = "取消（F10）";
            SetStatus(CountdownText());
            if (_mini != null && !_mini.IsDisposed)
            {
                _mini.SetState("即将开始", StateColor(), false);
                _mini.SetRemain(PendingRemain());   // 倒计时阶段也要显示“还要发几次”
                _mini.SetCountdown(_remainSeconds);
            }
            _countdownTimer.Start();
        }

        /// <summary>倒计时提示：固定坐标时提醒切窗口，跟随光标时提醒挪鼠标。</summary>
        private string CountdownText()
        {
            return _remainSeconds + " 秒后开始，" + (_pendingFixed ? "可以切到目标窗口了…" : "请把光标移到目标处…");
        }

        private void CountdownTick(object sender, EventArgs e)
        {
            _remainSeconds--;
            if (_remainSeconds > 0)
            {
                SetStatus(CountdownText());
                if (_mini != null && !_mini.IsDisposed) _mini.SetCountdown(_remainSeconds);
                return;
            }
            _countdownTimer.Stop();
            Launch();
        }

        private void Launch()
        {
            _pendingStart = false;
            _lastCount = 0;
            if (_resuming)
            {
                _baseCount = _totalCount;
            }
            else
            {
                _baseCount = 0;
                _totalCount = 0;
                _accumSeconds = 0;
            }
            _segStart = DateTime.Now;

            // 限时按“累计敲满”算：续跑时把剩余时长交给引擎，暂停过的时间不计
            double dur = 0;
            if (_pendingDuration > 0) dur = Math.Max(0.5, _pendingDuration - _accumSeconds);
            _engine.Start(_pendingIntervalMs, _pendingHold, _pendingCount, _pendingBtn,
                          _pendingDbl, _pendingFixed, _pendingPx, _pendingPy, dur);
            _btnToggle.Text = "暂停（F10）";
            string limitTxt = _pendingCount > 0 ? "共 " + _pendingCount + " 次" : "无限循环";
            if (_pendingDuration > 0) limitTxt += "，限时 " + Engine.FmtSpan(_pendingDuration);
            SetStatus("运行中：" + limitTxt);
            Log(string.Format("{0}连点，间隔 {1:0.##} 秒，按住 {2} 毫秒，{3} · {4}，{5}{6}",
                _resuming ? "继续" : "开始", _pendingIntervalMs / 1000.0, _pendingHold,
                BtnName(_pendingBtn), _pendingDbl ? "双击" : "单击",
                _pendingFixed ? "固定坐标 " + _pendingPx + ", " + _pendingPy : "跟随光标",
                _pendingDuration > 0 ? "，限时 " + Engine.FmtSpan(_pendingDuration) : ""));

            if (_mini != null && !_mini.IsDisposed)
            {
                _mini.SetCountdown(-1);
                _mini.SetCount(_totalCount);
                _mini.SetRemain(RemainCount());
                _mini.SetState("运行中", Color.FromArgb(74, 222, 128), true);
            }
        }

        private void StopRun(string reason)
        {
            _countdownTimer.Stop();
            bool wasRunning = _engine.Running;
            bool wasPendingOrRunning = _pendingStart || wasRunning;
            _pendingStart = false;
            if (wasRunning) _accumSeconds += (DateTime.Now - _segStart).TotalSeconds;

            _engine.Stop(reason);
            if (wasPendingOrRunning) ResetUi();

            bool finished = Engine.IsDone(reason) || reason.Contains("停止");
            _resuming = !finished;
            ApplyMiniState(reason);
        }

        private void ApplyMiniState(string reason)
        {
            if (_mini == null || _mini.IsDisposed) return;
            _mini.SetCountdown(-1);
            bool done = Engine.IsDone(reason);
            bool stopped = !done && reason.Contains("停止");
            string text = done ? "已完成" : (stopped ? "已停止" : "已暂停");
            Color color = done ? Color.FromArgb(96, 165, 250)
                        : (stopped ? Color.FromArgb(148, 163, 184) : Color.FromArgb(251, 146, 60));
            _mini.SetCount(_totalCount);
            _mini.SetRemain(RemainCount());
            _mini.SetState(text, color, false);
        }

        private void OnTicked(int n)
        {
            if (IsDisposed) return;
            if (n == _lastCount) return;
            _lastCount = n;
            _totalCount = _baseCount + n;
            BeginInvoke((MethodInvoker)delegate
            {
                if (IsDisposed) return;
                // 排队到这里的刷新可能晚于停止回调，此时不能再把状态栏改回「运行中」
                if (_engine.Running) SetStatus("运行中 —— 已点击 " + _totalCount + " 次" + LimitLeftText());
                if (_mini != null && !_mini.IsDisposed)
                {
                    _mini.SetCount(_totalCount);
                    _mini.SetRemain(RemainCount());
                }
            });
        }

        private void OnStopped(string reason)
        {
            if (IsDisposed) return;
            BeginInvoke((MethodInvoker)delegate
            {
                ResetUi();
                string why = reason;
                if (why.StartsWith("已跑满") && _pendingDuration > 0) why = "已跑满 " + Engine.FmtSpan(_pendingDuration);
                bool finished = Engine.IsDone(reason) || why.Contains("停止");
                if (finished) SetStatus("已停止（" + why + "）");
                else SetStatus("已暂停 —— 已点击 " + _totalCount + " 次，F10 继续" + LimitLeftText());
                Log(finished ? "停止：" + why : "暂停：" + why);
                ApplyMiniState(why);
            });
        }

        /// <summary>限时模式下离到点还剩几秒；不限时返回 -1（小窗据此决定显不显示）。</summary>
        internal int LimitLeftSec
        {
            get
            {
                if (_pendingDuration <= 0) return -1;
                double used = _accumSeconds;
                if (_engine.Running) used += (DateTime.Now - _segStart).TotalSeconds;
                double left = _pendingDuration - used;
                if (left < 0) left = 0;
                return (int)Math.Ceiling(left);
            }
        }

        /// <summary>限时模式下状态栏的剩余时间后缀，未限时返回空串。</summary>
        private string LimitLeftText()
        {
            if (_pendingDuration <= 0) return "";
            int s = LimitLeftSec;
            if (s < 0) s = 0;
            if (s >= 60) return s % 60 == 0 ? "，还剩 " + (s / 60) + " 分钟" : "，还剩 " + (s / 60) + " 分 " + (s % 60) + " 秒";
            return "，还剩 " + s + " 秒";
        }

        private void ResetUi()
        {
            _btnToggle.Text = "开始（F10）";
            _btnOnce.Enabled = true;
        }

        private void HotkeyTick(object sender, EventArgs e)
        {
            // 用「自上次读取后按下过」的标记位判断，快速轻点也不会被 60 毫秒轮询漏掉
            if (Native.WasPressed(Native.VK_F10)) Toggle();
            if (Native.WasPressed(Native.VK_F11) && (_engine.Running || _pendingStart)) StopRun("F11 紧急停止");
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool created;
            using (Mutex mutex = new Mutex(true, "MouseSimulator_SingleInstance_5E2A", out created))
            {
                if (!created)
                {
                    MessageBox.Show("鼠标模拟器已经在运行了。", "提示",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                try { Native.SetProcessDPIAware(); }
                catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }
    }
}
