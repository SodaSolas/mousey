using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Mousey;

/// <summary>贴在任务栏托盘左边的一条：图标 + 数字。归属于任务栏窗口，所以始终在它上面，点任务栏也不会被盖住。</summary>
class Strip : Form
{
    const int WmDeviceChange = 0x219, WmMouseActivate = 0x21;
    readonly nint taskbar = FindWindowW("Shell_TrayWnd", null);
    readonly Flyout tip = new();
    string tooltip = "";
    bool hot;
    IReadOnlyList<Item> items = [];
    (Rectangle Bounds, bool Light, bool Hot)? drawn;
    public event Action? DevicesChanged;

    public Strip()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = true; // 设成 false 的话 WinForms 会另塞一个隐藏窗口当归属窗口；0x80 样式已经保证不出任务栏按钮
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x80000 | 0x8000000 | 0x80 | 0x8; // 分层、不抢焦点、不进 Alt+Tab、置顶
            return p;
        }
    }

    public void SetItems(IReadOnlyList<Item> value, string text)
    {
        items = value;
        drawn = null;
        tooltip = text;
        Place();
        if (tip.Visible) ShowTip();
    }

    /// <summary>跟着任务栏走；位置和主题都没变就什么也不做。</summary>
    public void Place()
    {
        if (items.Count == 0 || taskbar == 0 || !GetWindowRect(taskbar, out var bar) || FullScreenAppOnTop()) { if (Visible) Hide(); tip.Hide(); return; }
        var tray = FindWindowExW(taskbar, 0, "TrayNotifyWnd", null);
        int right = tray != 0 && GetWindowRect(tray, out var t) && t.Left > bar.Left ? t.Left : bar.Right;
        float scale = GetDpiForWindow(taskbar) / 96f;
        using var probe = new Bitmap(1, 1);
        int width = Draw(probe, scale, false);
        var bounds = new Rectangle(right - width - (int)(6 * scale), bar.Top, width, bar.Bottom - bar.Top);
        bool light = OnLightBack(bounds);
        if (!Visible) Show();
        // WinForms 显示窗口时会改掉归属，所以显示之后再挂；被改掉了下一轮会补
        if (GetWindow(Handle, 4) != taskbar) SetWindowLongPtrW(Handle, -8, taskbar);
        if (drawn == (bounds, light, hot)) return;
        using var image = new Bitmap(bounds.Width, Math.Max(1, bounds.Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Draw(image, scale, light);
        Push(image, bounds.Location);
        drawn = (bounds, light, hot);
    }

    // 任务栏可以用主题色或透出壁纸，深色模式下底色也可能很浅，所以看实际底色，不看系统深浅色。
    // 取自己这块最上面没有字的一行像素，十秒看一次
    bool OnLightBack(Rectangle bounds)
    {
        if (light is { } known && Environment.TickCount64 < sampleDue && bounds == sampled) return known;
        try
        {
            using var row = new Bitmap(bounds.Width, 1);
            using (var g = Graphics.FromImage(row)) g.CopyFromScreen(bounds.Left, bounds.Top + 2, 0, 0, row.Size);
            light = PickLight(Enumerable.Range(0, row.Width).Select(x => row.GetPixel(x, 0)), light);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or ArgumentException) { light = Win11.Light; } // 锁屏时截不到
        (sampleDue, sampled) = (Environment.TickCount64 + 10_000, bounds);
        return light.Value;
    }

    bool? light;
    long sampleDue;
    Rectangle sampled;

    /// <summary>深色字和白字哪个对比度高用哪个；差不多时保持原样，免得来回跳。</summary>
    internal static bool PickLight(IEnumerable<Color> back, bool? current)
    {
        static double Linear(byte v) => v <= 10 ? v / 3294.6 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
        double luminance = back.Average(c => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B));
        double white = 1.05 / (luminance + 0.05), dark = (luminance + 0.05) / 0.0616;
        return dark > white * current switch { true => 0.8, false => 1.25, null => 1 };
    }

    public Bitmap Render(float scale, int height, bool light)
    {
        using var probe = new Bitmap(1, 1);
        var image = new Bitmap(Draw(probe, scale, light), height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Draw(image, scale, light);
        return image;
    }

    static readonly PointF[] bolt = [new(0.62f, 0), new(0, 0.58f), new(0.42f, 0.58f), new(0.32f, 1), new(1, 0.38f), new(0.56f, 0.38f)];

    int Draw(Bitmap image, float scale, bool light)
    {
        using var g = Graphics.FromImage(image);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(1, 128, 128, 128)); // 几乎全透明，但鼠标点得到
        if (hot) Win11.FillRounded(g, light ? Color.FromArgb(150, 255, 255, 255) : Color.FromArgb(28, 255, 255, 255), new RectangleF(0, 4 * scale, image.Width - 1, image.Height - 8 * scale), 4 * scale);
        using var icons = new Font("Segoe Fluent Icons", 14 * scale, GraphicsUnit.Pixel);
        using var digits = new Font("Segoe UI Variable Text", 13 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var format = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center };
        float x = 6 * scale, middle = image.Height / 2f;
        foreach (var item in items)
        {
            using var brush = new SolidBrush(ColorOf(item, light));
            string glyph = Glyph(item.Kind), text = item.Percent.ToString();
            float glyphWidth = g.MeasureString(glyph, icons, 1000, format).Width + 4 * scale, textWidth = g.MeasureString(text, digits, 1000, format).Width;
            if (IsLow(item)) Win11.FillRounded(g, LowBack(item), new RectangleF(x - 5 * scale, middle - 11 * scale, glyphWidth + textWidth + 10 * scale, 22 * scale), 4 * scale);
            g.DrawString(glyph, icons, brush, x, middle + scale, format);
            g.DrawString(text, digits, brush, x + glyphWidth, middle, format);
            x += glyphWidth + textWidth;
            if (item.Charging)
            {
                // 自带图标里的闪电是空心的，这个尺寸看不清，自己画实心的
                float left = x + 4 * scale, top = middle - 5.5f * scale, w = 7 * scale, h = 11 * scale;
                g.FillPolygon(brush, bolt.Select(p => new PointF(left + p.X * w, top + p.Y * h)).ToArray());
                x += 11 * scale;
            }
            x += 12 * scale;
        }
        return (int)Math.Ceiling(x - 6 * scale);
    }

    static string Glyph(Kind kind) => kind switch { Kind.Keyboard => "\uE765", Kind.Mouse => "\uE962", Kind.Headset => "\uE7F6", _ => "\uE772" };

    // 任务栏底色跟着壁纸和主题色变，彩色的字很容易糊，所以字只用黑白：充电加闪电，低电量垫红底
    public static bool IsLow(Item item) => item.Percent <= App.LowPercent && !item.Charging;
    public static Color LowBack(Item item) => Color.FromArgb(item.Awake ? 255 : 140, 196, 43, 28);
    public static Color ColorOf(Item item, bool light) => Color.FromArgb(item.Awake ? 255 : 150, light && !IsLow(item) ? Color.FromArgb(28, 28, 28) : Color.White);

    void Push(Bitmap image, Point at)
    {
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen), bitmap = image.GetHbitmap(Color.FromArgb(0)), old = SelectObject(memory, bitmap);
        try
        {
            var (size, source) = (image.Size, Point.Empty);
            var blend = new Blend { Alpha = 255, Format = 1 };
            UpdateLayeredWindow(Handle, screen, ref at, ref size, memory, ref source, 0, ref blend, 2);
        }
        finally { SelectObject(memory, old); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(0, screen); }
    }

    static bool FullScreenAppOnTop()
    {
        nint window = GetForegroundWindow();
        if (window == 0 || !GetWindowRect(window, out var r)) return false;
        var name = new char[64];
        int n = GetClassNameW(window, name, 64);
        if (new string(name, 0, n) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "XamlExplorerHostIslandWindow" or "Windows.UI.Core.CoreWindow") return false;
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom).Contains(Screen.PrimaryScreen!.Bounds) && (GetWindowLongW(window, -16) & 0xC00000) != 0xC00000;
    }

    // 位置用 drawn 里的：UpdateLayeredWindow 移动窗口不会更新 WinForms 的 Bounds
    void ShowTip() { if (drawn is { } d) tip.Popup(tooltip, d.Bounds, GetDpiForWindow(taskbar) / 96f); }
    void SetHot(bool value) { hot = value; if (Visible) Place(); }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); SetHot(true); }
    protected override void OnMouseHover(EventArgs e) { base.OnMouseHover(e); SetHot(true); ShowTip(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHot(false); tip.Hide(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); tip.Hide(); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmDeviceChange) DevicesChanged?.Invoke();
        if (m.Msg == WmMouseActivate) { m.Result = 3; return; }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Blend { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowW(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint after, string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint window, [Out] char[] name, int max);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] static extern nint GetWindow(nint window, uint relation);
    [DllImport("user32.dll")] static extern nint SetWindowLongPtrW(nint window, int index, nint value);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(nint window, nint screen, ref Point at, ref Size size, nint source, ref Point from, int key, ref Blend blend, int flags);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
}
