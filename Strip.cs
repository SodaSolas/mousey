using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace TaskbarBattery;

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
        bool light = Win11.Light;
        if (!Visible) Show();
        // WinForms 显示窗口时会改掉归属，所以显示之后再挂；被改掉了下一轮会补
        if (GetWindow(Handle, 4) != taskbar) SetWindowLongPtrW(Handle, -8, taskbar);
        if (drawn == (bounds, light, hot)) return;
        using var image = new Bitmap(bounds.Width, Math.Max(1, bounds.Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Draw(image, scale, light);
        Push(image, bounds.Location);
        drawn = (bounds, light, hot);
    }

    public Bitmap Render(float scale, int height, bool light)
    {
        using var probe = new Bitmap(1, 1);
        var image = new Bitmap(Draw(probe, scale, light), height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Draw(image, scale, light);
        return image;
    }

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
            string glyph = Glyph(item.Kind), text = item.Percent?.ToString() ?? "–";
            g.DrawString(glyph, icons, brush, x, middle + scale, format);
            x += g.MeasureString(glyph, icons, 1000, format).Width + 4 * scale;
            g.DrawString(text, digits, brush, x, middle, format);
            x += g.MeasureString(text, digits, 1000, format).Width + 12 * scale;
        }
        return (int)Math.Ceiling(x - 6 * scale);
    }

    static string Glyph(Kind kind) => kind switch { Kind.Keyboard => "\uE765", Kind.Mouse => "\uE962", Kind.Headset => "\uE7F6", _ => "\uE702" };

    public static Color ColorOf(Item item, bool light)
    {
        var color = item.Percent is <= App.LowPercent && !item.Charging ? (light ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 120, 110))
            : item.Charging ? (light ? Color.FromArgb(15, 123, 15) : Color.FromArgb(108, 203, 95))
            : light ? Color.FromArgb(28, 28, 28) : Color.White;
        return item.Awake ? color : Color.FromArgb(120, color);
    }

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
