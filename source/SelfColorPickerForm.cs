using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class SelfColorPickerForm : Form
{
    private static readonly string[] PaletteHex = new string[]
    {
            "#243B8F",
            "#4A5AD6",
            "#5B62E0",
            "#4A7EFF",
            "#2E8FF5",
            "#A9D6FF",
            "#7FC4F0",
            "#16294F",
            "#101834",
            "#0E7490",
            "#0096A8",
            "#18B0CC",
            "#17BFA0",
            "#48C6B6",
            "#5CBED7",
            "#86D7C8",
            "#A8CEC8",
            "#84A29E",
            "#2F5D50",
            "#226E48",
            "#6B8E23",
            "#2EB276",
            "#5FC24A",
            "#6EAA6E",
            "#92A882",
            "#7FE0B0",
            "#A8C63C",
            "#E8620C",
            "#FA8A3D",
            "#EA9864",
            "#E7B02E",
            "#E2B33C",
            "#F5D547",
            "#DEBE8C",
            "#C8A15A",
            "#F9E7A6",
            "#96283C",
            "#BC3028",
            "#B04A3A",
            "#F2604E",
            "#E23A6B",
            "#F05498",
            "#E8837A",
            "#D9A19A",
            "#FFB3C7",
            "#482860",
            "#7B3FA0",
            "#6E4E7A",
            "#C24DE8",
            "#8A5CF6",
            "#6860DE",
            "#963E74",
            "#C3A5F0",
            "#BC9EC4",
            "#643E2E",
            "#96522E",
            "#C97B4A",
            "#BAA084",
            "#7C7A30",
            "#606C8A",
            "#6C747E",
            "#B8CBE0",
            "#C4BAAA",
            "#00E5FF",
            "#A2EB78",
            "#FFB300",
            "#FF7A06",
            "#FF4711",
            "#FF0E43",
            "#FA1095",
            "#F222D8",
            "#E218FA",
            "#4A5A6E",
            "#7A90A8",
            "#988AA6",
            "#C6A6A6",
            "#B68A78",
            "#CEBEA6",
            "#90A48E",
            "#969694",
            "#C9E0E8",
            "#BFDCC4",
            "#BCE672",
            "#4B8E8B",
            "#177CB0",
            "#3D3B4F",
            "#56004F",
            "#8C4356",
            "#B36D61",
    };

    private readonly bool _dark;
    private readonly Rectangle _rSv = new Rectangle(20, 64, 390, 166);
    private readonly Rectangle _rHue = new Rectangle(20, 242, 390, 22);
    private readonly Rectangle _rClose = new Rectangle(382, 14, 28, 28);
    private readonly Rectangle _rPreview = new Rectangle(20, 570, 38, 34);
    private readonly Rectangle[] _cells;

    private float _h, _s, _v;
    private bool _dragSv, _dragHue, _sync;
    private int _hotCell = -1;
    private bool _hotClose;
    private TextBox _hex;
    private NumericUpDown _rNum, _gNum, _bNum;
    private Button _ok, _cancel, _pickScreen;

    public Color SelectedColor { get; private set; }

    public SelfColorPickerForm(Color start) : this(start, false) { }

    public SelfColorPickerForm(Color start, bool dark)
    {
        _dark = dark;
        SelectedColor = start;
        FromRgb(start);

        Text = "自定义颜色";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(430, 704);
        ShowInTaskbar = false;
        KeyPreview = true;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        BackColor = Dark ? Color.FromArgb(13, 23, 38) : Color.FromArgb(246, 248, 252);
        Font = new Font("Microsoft YaHei UI", 9F);

        _cells = new Rectangle[PaletteHex.Length];
        const int cols = 12, cellW = 26, cellH = 22, gapX = 6, gapY = 6;
        int gridW = cols * cellW + (cols - 1) * gapX;
        int startX = 20 + (390 - gridW) / 2;
        for (int i = 0; i < _cells.Length; i++)
        {
            int col = i % cols, row = i / cols;
            _cells[i] = new Rectangle(startX + col * (cellW + gapX), 340 + row * (cellH + gapY), cellW, cellH);
        }

        BuildControls();
        SyncControls();
    }

    private bool Dark { get { return _dark; } }
    private Color C_bg { get { return Dark ? Color.FromArgb(13, 23, 38) : Color.FromArgb(246, 248, 252); } }
    private Color C_card { get { return Dark ? Color.FromArgb(24, 36, 55) : Color.White; } }
    private Color C_text { get { return Dark ? Color.FromArgb(239, 245, 252) : Color.FromArgb(38, 48, 68); } }
    private Color C_sub { get { return Dark ? Color.FromArgb(154, 168, 187) : Color.FromArgb(122, 132, 150); } }
    private Color C_line { get { return Dark ? Color.FromArgb(43, 58, 80) : Color.FromArgb(225, 231, 240); } }
    private Color C_input { get { return Dark ? Color.FromArgb(15, 24, 38) : Color.White; } }
    private Color C_accent { get { return Color.FromArgb(46, 143, 245); } }

    private void BuildControls()
    {
        _hex = new TextBox();
        _hex.BorderStyle = BorderStyle.FixedSingle;
        _hex.BackColor = C_input;
        _hex.ForeColor = C_text;
        _hex.Font = new Font("Consolas", 9.5F);
        _hex.Location = new Point(54, 278);
        _hex.Size = new Size(106, 28);
        _hex.TextChanged += delegate { if (!_sync) { Color c; if (TryParseHex(_hex.Text, out c)) SetColor(c); } };
        _hex.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) Commit(); else if (e.KeyCode == Keys.Escape) Cancel(); };
        Controls.Add(_hex);

        _rNum = MakeNum(190, 278);
        _gNum = MakeNum(262, 278);
        _bNum = MakeNum(334, 278);
        _rNum.ValueChanged += delegate { RgbChanged(); };
        _gNum.ValueChanged += delegate { RgbChanged(); };
        _bNum.ValueChanged += delegate { RgbChanged(); };
        Controls.Add(_rNum); Controls.Add(_gNum); Controls.Add(_bNum);

        _pickScreen = MakeButton("屏幕取色", new Rectangle(20, 646, 104, 36), false);
        _pickScreen.Click += delegate { PickFromScreen(); };
        Controls.Add(_pickScreen);

        _cancel = MakeButton("取消", new Rectangle(246, 646, 72, 36), false);
        _cancel.Click += delegate { Cancel(); };
        Controls.Add(_cancel);

        _ok = MakeButton("确定", new Rectangle(326, 646, 84, 36), true);
        _ok.Click += delegate { Commit(); };
        Controls.Add(_ok);
    }

    private NumericUpDown MakeNum(int x, int y)
    {
        NumericUpDown n = new NumericUpDown();
        n.Minimum = 0; n.Maximum = 255;
        n.BackColor = C_input; n.ForeColor = C_text;
        n.BorderStyle = BorderStyle.FixedSingle;
        n.Font = new Font("Consolas", 9F);
        n.Location = new Point(x, y);
        n.Size = new Size(48, 28);
        return n;
    }

    private Button MakeButton(string text, Rectangle r, bool primary)
    {
        Button b = new Button();
        b.Text = text;
        b.Location = r.Location;
        b.Size = r.Size;
        b.FlatStyle = FlatStyle.Flat;
        b.Font = new Font("Microsoft YaHei UI", 9F, primary ? FontStyle.Bold : FontStyle.Regular);
        b.Cursor = Cursors.Hand;
        if (primary)
        {
            b.BackColor = C_accent;
            b.ForeColor = Color.White;
            b.FlatAppearance.BorderColor = C_accent;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(72, 158, 255);
        }
        else
        {
            b.BackColor = C_card;
            b.ForeColor = C_text;
            b.FlatAppearance.BorderColor = C_line;
            b.FlatAppearance.MouseOverBackColor = Dark ? Color.FromArgb(34, 48, 70) : Color.FromArgb(238, 242, 248);
        }
        return b;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        using (GraphicsPath p = Round(new RectangleF(0, 0, Width, Height), 16f))
            Region = new Region(p);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_hex != null)
        {
            _hex.SelectionStart = _hex.TextLength;
            _hex.SelectionLength = 0;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { Cancel(); return; }
        if (e.KeyCode == Keys.Enter && !_hex.Focused && !_rNum.Focused && !_gNum.Focused && !_bNum.Focused) { Commit(); return; }
        base.OnKeyDown(e);
    }

    private void Cancel() { DialogResult = DialogResult.Cancel; Close(); }
    private void Commit()
    {
        Color c;
        if (TryParseHex(_hex.Text, out c)) SetColor(c);
        SelectedColor = Current;
        DialogResult = DialogResult.OK;
        Close();
    }

    private Color Current { get { return HsvToRgb(_h, _s, _v); } }

    private void SetColor(Color c)
    {
        FromRgb(c);
        SyncControls();
        Invalidate();
    }

    private void RgbChanged()
    {
        if (_sync) return;
        SetColor(Color.FromArgb((int)_rNum.Value, (int)_gNum.Value, (int)_bNum.Value));
    }

    private void SyncControls()
    {
        Color c = Current;
        _sync = true;
        if (_hex != null) _hex.Text = HexOf(c);
        if (_rNum != null) _rNum.Value = c.R;
        if (_gNum != null) _gNum.Value = c.G;
        if (_bNum != null) _bNum.Value = c.B;
        _sync = false;
    }

    private void PickFromScreen()
    {
        Hide();
        try
        {
            using (ScreenPickForm picker = new ScreenPickForm())
            {
                if (picker.ShowDialog(this) == DialogResult.OK) SetColor(picker.Picked);
            }
        }
        finally { Show(); Activate(); }
    }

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
        return Color.FromArgb((int)Math.Round((r + m) * 255f), (int)Math.Round((g + m) * 255f), (int)Math.Round((b + m) * 255f));
    }

    private static string HexOf(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }

    private static bool TryParseHex(string text, out Color c)
    {
        c = Color.Empty;
        if (text == null) return false;
        string s = text.Trim().TrimStart('#').Trim();
        if (s.Length == 3) s = new string(new char[] { s[0], s[0], s[1], s[1], s[2], s[2] });
        if (s.Length != 6) return false;
        int v;
        if (!int.TryParse(s, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out v)) return false;
        c = Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255);
        return true;
    }

    private static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = radius * 2;
        GraphicsPath p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private void SetFromSv(Point pt)
    {
        _s = Math.Max(0f, Math.Min(1f, (pt.X - _rSv.X) / (float)_rSv.Width));
        _v = 1f - Math.Max(0f, Math.Min(1f, (pt.Y - _rSv.Y) / (float)_rSv.Height));
        SyncControls(); Invalidate();
    }

    private void SetFromHue(Point pt)
    {
        _h = Math.Max(0f, Math.Min(0.9986f, (pt.Y - _rHue.Y) / (float)_rHue.Height)) * 360f;
        SyncControls(); Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_rClose.Contains(e.Location)) { Cancel(); return; }
        if (_rSv.Contains(e.Location)) { _dragSv = true; SetFromSv(e.Location); return; }
        if (_rHue.Contains(e.Location)) { _dragHue = true; SetFromHue(e.Location); return; }
        for (int i = 0; i < _cells.Length; i++)
        {
            if (_cells[i].Contains(e.Location)) { SetColor(ColorTranslator.FromHtml(PaletteHex[i])); return; }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragSv) SetFromSv(e.Location);
        else if (_dragHue) SetFromHue(e.Location);

        int hot = -1;
        for (int i = 0; i < _cells.Length; i++) if (_cells[i].Contains(e.Location)) { hot = i; break; }
        bool close = _rClose.Contains(e.Location);
        if (hot != _hotCell || close != _hotClose) { _hotCell = hot; _hotClose = close; Invalidate(); }
        Cursor = (_rSv.Contains(e.Location) || _rHue.Contains(e.Location) || hot >= 0 || close) ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragSv = false; _dragHue = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (SolidBrush bg = new SolidBrush(C_bg)) g.FillRectangle(bg, ClientRectangle);

        TextRenderer.DrawText(g, "自定义颜色", new Font("Microsoft YaHei UI", 13F, FontStyle.Bold),
            new Rectangle(20, 14, 180, 26), C_text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, "拖动方盘、色条，或点自研色板", new Font("Microsoft YaHei UI", 8.5F),
            new Rectangle(20, 39, 260, 18), C_sub, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

        using (Pen pen = new Pen(_hotClose ? C_text : C_sub, 1.7f))
        {
            int cx = _rClose.X + _rClose.Width / 2, cy = _rClose.Y + _rClose.Height / 2;
            g.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5);
            g.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5);
        }

        using (GraphicsPath p = Round(_rSv, 9f))
        using (LinearGradientBrush b = new LinearGradientBrush(_rSv, Color.White, HsvToRgb(_h, 1f, 1f), 0f))
            g.FillPath(b, p);
        using (GraphicsPath p = Round(_rSv, 9f))
        using (LinearGradientBrush b = new LinearGradientBrush(_rSv, Color.FromArgb(0, 0, 0, 0), Color.Black, 90f))
            g.FillPath(b, p);
        using (GraphicsPath p = Round(_rSv, 9f))
        using (Pen pen = new Pen(C_line, 1f)) g.DrawPath(pen, p);
        float px = _rSv.X + _s * _rSv.Width;
        float py = _rSv.Y + (1f - _v) * _rSv.Height;
        using (SolidBrush b = new SolidBrush(Color.FromArgb(70, 10, 14, 22))) g.FillEllipse(b, px - 7.5f, py - 7.5f, 15f, 15f);
        using (Pen pen = new Pen(Color.White, 2f)) g.DrawEllipse(pen, px - 6f, py - 6f, 12f, 12f);

        using (GraphicsPath p = Round(_rHue, 8f))
        {
            ColorBlend blend = new ColorBlend();
            blend.Positions = new float[] { 0f, 1f / 6f, 2f / 6f, .5f, 4f / 6f, 5f / 6f, 1f };
            blend.Colors = new Color[] { Color.Red, Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta, Color.Red };
            using (LinearGradientBrush b = new LinearGradientBrush(_rHue, Color.White, Color.Black, 90f))
            {
                b.InterpolationColors = blend;
                g.FillPath(b, p);
            }
        }
        using (GraphicsPath p = Round(_rHue, 8f))
        using (Pen pen = new Pen(C_line, 1f)) g.DrawPath(pen, p);
        float hy = _rHue.Y + (_h / 360f) * _rHue.Height;
        using (GraphicsPath p = Round(new RectangleF(_rHue.X - 4, hy - 3.5f, _rHue.Width + 8, 7f), 3.5f))
        {
            using (Pen pen = new Pen(Color.FromArgb(150, 10, 14, 22), 3.2f)) g.DrawPath(pen, p);
            using (Pen pen = new Pen(Color.White, 1.8f)) g.DrawPath(pen, p);
        }

        TextRenderer.DrawText(g, "HEX", new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold), new Rectangle(20, 281, 32, 22), C_sub, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, "R", new Font("Consolas", 9F, FontStyle.Bold), new Rectangle(174, 281, 14, 22), C_sub, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, "G", new Font("Consolas", 9F, FontStyle.Bold), new Rectangle(246, 281, 14, 22), C_sub, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, "B", new Font("Consolas", 9F, FontStyle.Bold), new Rectangle(318, 281, 14, 22), C_sub, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

        TextRenderer.DrawText(g, "自研色板 · 89 色", new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
            new Rectangle(20, 318, 180, 18), C_text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, "点击色块即可换色", new Font("Microsoft YaHei UI", 8F),
            new Rectangle(250, 318, 160, 18), C_sub, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);

        Color now = Current;
        for (int i = 0; i < _cells.Length; i++)
        {
            Rectangle r = _cells[i];
            Color c = ColorTranslator.FromHtml(PaletteHex[i]);
            bool selected = c.ToArgb() == now.ToArgb();
            bool hot = i == _hotCell;
            if (hot)
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(42, c)))
                    g.FillRectangle(halo, r.X - 3, r.Y - 3, r.Width + 6, r.Height + 6);
            using (GraphicsPath p = Round(r, 5f))
            using (SolidBrush b = new SolidBrush(c))
                g.FillPath(b, p);
            using (GraphicsPath p = Round(r, 5f))
            using (Pen pen = new Pen(selected ? C_accent : Color.FromArgb(45, 0, 0, 0), selected ? 2f : 1f))
                g.DrawPath(pen, p);
            if (selected)
                using (Pen pen = new Pen(Color.White, 1.2f))
                using (GraphicsPath p = Round(new RectangleF(r.X + 2.5f, r.Y + 2.5f, r.Width - 5, r.Height - 5), 3.5f))
                    g.DrawPath(pen, p);
        }

        using (GraphicsPath p = Round(_rPreview, 9f))
        using (SolidBrush b = new SolidBrush(now)) g.FillPath(b, p);
        using (GraphicsPath p = Round(_rPreview, 9f))
        using (Pen pen = new Pen(C_line, 1f)) g.DrawPath(pen, p);
        TextRenderer.DrawText(g, HexOf(now) + "    R " + now.R + "  G " + now.G + "  B " + now.B,
            new Font("Consolas", 9F), new Rectangle(_rPreview.Right + 12, _rPreview.Y, 250, 18), C_text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, "点色板只改当前颜色，点确定后应用", new Font("Microsoft YaHei UI", 8F),
            new Rectangle(_rPreview.Right + 12, _rPreview.Y + 17, 250, 16), C_sub,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

        using (Pen pen = new Pen(C_line, 1f)) g.DrawLine(pen, 20, 624, ClientSize.Width - 20, 624);
    }

    private sealed class ScreenPickForm : Form
    {
        public Color Picked = Color.Black;

        public ScreenPickForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen;
            TopMost = true;
            BackColor = Color.Black;
            Opacity = 0.08;
            Cursor = Cursors.Cross;
            KeyPreview = true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Point p = Cursor.Position;
            Hide();
            Application.DoEvents();
            System.Threading.Thread.Sleep(90);
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(p.X, p.Y, 0, 0, new Size(1, 1));
                Picked = bmp.GetPixel(0, 0);
            }
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            base.OnKeyDown(e);
        }
    }
}
