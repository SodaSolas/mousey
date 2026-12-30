using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TaskbarBattery;

/// <summary>托盘图标 + 任务栏条 + 定时器。</summary>
class App : ApplicationContext
{
    public const int LowPercent = 20;
    const string RunKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", RunName = "TaskbarBattery";

    readonly Monitor monitor = new();
    readonly NotifyIcon tray = new() { Text = "设备电量", Visible = true };
    readonly ContextMenuStrip menu = new();
    readonly System.Windows.Forms.Timer place = new() { Interval = 2000 }, poll = new() { Interval = 60_000 }, settle = new() { Interval = 2000 };
    readonly HashSet<string> warned = [];
    Strip strip;
    List<Item> items = [];
    bool busy;

    public App()
    {
        var autoStart = new ToolStripMenuItem("开机启动");
        autoStart.Click += (_, _) => SetAutoStart(!AutoStart);
        menu.Items.Add("立即刷新", null, (_, _) => Refresh(true));
        menu.Items.Add(autoStart);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitThread());
        menu.Opening += (_, _) => autoStart.Checked = AutoStart;
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Refresh(true); };

        strip = NewStrip();
        // 资源管理器重启会把归属于任务栏的窗口一起带走，发现没了就重建
        place.Tick += (_, _) => { if (strip.IsDisposed || !strip.IsHandleCreated) { strip.Dispose(); strip = NewStrip(); Show(); } else strip.Place(); };
        poll.Tick += (_, _) => Refresh(false);
        settle.Tick += (_, _) => { settle.Stop(); Refresh(true); };
        Refresh(true);
        place.Start();
        poll.Start();
    }

    Strip NewStrip()
    {
        var s = new Strip { ContextMenuStrip = menu };
        s.DevicesChanged += () => { settle.Stop(); settle.Start(); };
        _ = s.Handle;
        return s;
    }

    async void Refresh(bool force)
    {
        if (busy) return;
        busy = true;
        try { items = await Task.Run(() => monitor.Refresh(force)); Show(); Warn(); }
        finally { busy = false; }
    }

    void Show()
    {
        string tooltip = items.Count == 0 ? "没有找到设备" : string.Join("\n", items.Select(Describe));
        if (!strip.IsDisposed) strip.SetItems(items, tooltip);
        tray.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        var old = tray.Icon;
        tray.Icon = TrayIcon();
        if (old is not null) { DestroyIcon(old.Handle); old.Dispose(); }
    }

    static string Describe(Item i) => $"{i.Name}  " + (i.Percent is null ? "未读到" : $"{i.Percent}%") + (i.Charging ? "  充电中" : i is { Awake: false, ReadAt: { } at } ? $"  休眠，{at:HH:mm} 的读数" : "");

    // 托盘图标只画最低的那个数，任务栏条被挡住时也看得到
    Icon TrayIcon()
    {
        int size = SystemInformation.SmallIconSize.Width;
        using var image = new Bitmap(size, size);
        using var g = Graphics.FromImage(image);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        bool light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;
        var lowest = items.Where(i => i.Percent is not null).MinBy(i => i.Percent);
        string text = lowest?.Percent?.ToString() ?? "–";
        using var font = new Font("Segoe UI", size * (text.Length > 2 ? 0.56f : 0.8f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(lowest is null ? Color.Gray : Strip.ColorOf(lowest, light));
        using var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip };
        g.DrawString(text, font, brush, new RectangleF(0, 0, size, size), format);
        return Icon.FromHandle(image.GetHicon());
    }

    // 每台设备掉到阈值只提醒一次，充电或回到阈值 +5 以上才重新算
    void Warn()
    {
        foreach (var i in items)
        {
            if (i.Charging || i.Percent > LowPercent + 5) warned.Remove(i.Id);
            else if (i is { Awake: true, Percent: <= LowPercent } && warned.Add(i.Id))
                tray.ShowBalloonTip(5000, "该充电了", $"{i.Name} 还剩 {i.Percent}%", ToolTipIcon.None);
        }
    }

    static bool AutoStart => Registry.GetValue(RunKey, RunName, null) is string s && s == $"\"{Environment.ProcessPath}\"";
    static void SetAutoStart(bool on)
    {
        if (on) Registry.SetValue(RunKey, RunName, $"\"{Environment.ProcessPath}\"");
        else { using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true); key?.DeleteValue(RunName, false); }
    }

    protected override void ExitThreadCore() { tray.Visible = false; strip.Dispose(); base.ExitThreadCore(); }

    [DllImport("user32.dll")] static extern bool DestroyIcon(nint icon);
}
