using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Mousey;

/// <summary>跟着系统（任务栏）的深浅色走的一组颜色和小工具。</summary>
static class Win11
{
    public static bool Light => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;
    public static Color Back => Light ? Color.FromArgb(249, 249, 249) : Color.FromArgb(44, 44, 44);
    public static Color Edge => Light ? Color.FromArgb(218, 218, 218) : Color.FromArgb(28, 28, 28);
    public static Color Text => Light ? Color.FromArgb(27, 27, 27) : Color.White;
    public static Color Dim => Light ? Color.FromArgb(160, 160, 160) : Color.FromArgb(125, 125, 125);
    public static Color Hover => Light ? Color.FromArgb(240, 240, 240) : Color.FromArgb(56, 56, 56);
    public static Color Line => Light ? Color.FromArgb(229, 229, 229) : Color.FromArgb(62, 62, 62);

    /// <summary>让系统来画圆角、描边和阴影。small 是提示框的小圆角，否则是菜单的大圆角。</summary>
    public static void Round(nint window, bool small)
    {
        int corner = small ? 3 : 2, edge = ColorTranslator.ToWin32(Edge);
        DwmSetWindowAttribute(window, 33, ref corner, 4);
        DwmSetWindowAttribute(window, 34, ref edge, 4);
    }

    public static void FillRounded(Graphics g, Color color, RectangleF r, float radius)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(color);
        using var path = new GraphicsPath();
        path.AddRoundedRectangle(r, new SizeF(radius * 2, radius * 2));
        g.FillPath(brush, path);
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}

/// <summary>任务栏图标旁边那种提示卡片。</summary>
class Flyout : Form
{
    string text = "";
    float scale = 1;

    public Flyout()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        DoubleBuffered = true;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x8000000 | 0x80 | 0x20 | 0x8; return p; } // 不抢焦点、不进 Alt+Tab、鼠标穿透、置顶
    }

    /// <summary>居中放在 anchor 上方，左右超出屏幕就往里收；任务栏在屏幕顶部时上方没地方，放到下方。</summary>
    internal static Point Beside(Rectangle anchor, Size size, Rectangle screen, int gap)
    {
        int left = Math.Clamp(anchor.Left + (anchor.Width - size.Width) / 2, screen.Left + gap, Math.Max(screen.Left + gap, screen.Right - size.Width - gap));
        int above = anchor.Top - size.Height - gap;
        return new(left, above >= screen.Top ? above : anchor.Bottom + gap);
    }

    public void Popup(string content, Rectangle anchor, float dpiScale)
    {
        (text, scale) = (content, dpiScale);
        using var font = NewFont();
        var size = TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        int padX = (int)(9 * scale), padY = (int)(8 * scale), gap = (int)(12 * scale);
        var screen = Screen.FromRectangle(anchor).Bounds;
        Size = new(size.Width + padX * 2, size.Height + padY * 2);
        Location = Beside(anchor, Size, screen, gap);
        BackColor = Win11.Back;
        Win11.Round(Handle, true);
        Invalidate();
        if (!Visible) Show();
    }

    Font NewFont() => new("Microsoft YaHei UI", 12 * scale, GraphicsUnit.Pixel);

    protected override void OnPaint(PaintEventArgs e)
    {
        using var font = NewFont();
        TextRenderer.DrawText(e.Graphics, text, font, new Point((int)(9 * scale), (int)(8 * scale)), Win11.Text, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Win11 样子的右键菜单：圆角、悬停高亮带圆角、左边一列线条图标（放在各项的 Tag 里）。</summary>
class Win11Menu : ContextMenuStrip
{
    public Win11Menu()
    {
        Renderer = new Painter();
        Font = new Font("Microsoft YaHei UI", 9f);
        Padding = new Padding(0, 4, 0, 4);
        ShowImageMargin = true;
        DropShadowEnabled = false; // 阴影交给系统画，免得圆角外面多一圈方的
    }

    protected override void OnItemAdded(ToolStripItemEventArgs e)
    {
        base.OnItemAdded(e);
        if (e.Item is ToolStripMenuItem item) item.Padding = new Padding(0, 5, 0, 5);
    }

    protected override void OnOpening(System.ComponentModel.CancelEventArgs e)
    {
        BackColor = Win11.Back;
        Win11.Round(Handle, false);
        base.OnOpening(e);
    }

    class Painter : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Win11.Back);
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            float s = e.ToolStrip!.DeviceDpi / 96f;
            if (e.Item is { Selected: true, Enabled: true }) Win11.FillRounded(e.Graphics, Win11.Hover, new RectangleF(4 * s, 1 * s, e.Item.Width - 9 * s, e.Item.Height - 2 * s), 4 * s);
            string? glyph = e.Item is ToolStripMenuItem { Checked: true } ? "\uE73E" : e.Item.Tag as string;
            if (glyph is null) return;
            using var font = new Font("Segoe Fluent Icons", 14 * s, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(e.Item.Enabled ? Win11.Text : Win11.Dim);
            using var center = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            e.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            e.Graphics.DrawString(glyph, font, brush, new RectangleF(6 * s, 1 * s, 24 * s, e.Item.Height), center);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Win11.Text : Win11.Dim;
            e.TextRectangle = new Rectangle(e.TextRectangle.X, 0, e.TextRectangle.Width, e.Item.Height);
            e.TextFormat = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Win11.Line);
            e.Graphics.DrawLine(pen, 0, e.Item.Height / 2, e.Item.Width, e.Item.Height / 2);
        }
    }
}
