using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Mousey;

/// <summary>托盘图标 + 任务栏条 + 定时器。</summary>
class App : ApplicationContext
{
    public const int LowPercent = 20;
    public const string AutoStartArg = "--autostart";
    const string RunKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Mousey";

    public static Monitor NewMonitor() => new(Hid.All, () => { var known = Bluetooth.All(); return [.. known, .. Gamepad.XInput(known)]; }, Families.All);
    readonly Monitor monitor = NewMonitor();
    readonly NotifyIcon tray = new() { Text = "设备电量", Visible = true };
    readonly Win11Menu menu = new();
    readonly System.Windows.Forms.Timer place = new() { Interval = 2000 }, poll = new() { Interval = 60_000 }, settle = new() { Interval = 2000 }, daily = new() { Interval = 60_000 };
    readonly HashSet<string> warned = [];
    readonly ToolStripMenuItem updateItem = new("检查更新") { Tag = "\uE896" };
    Updater.Update? update;
    Strip strip;
    List<Item> items = [];
    bool busy, greet;

    /// <summary>greet = 是人打开的，不是开机自己起来的，读完第一遍电量就弹卡片说明自己在哪。</summary>
    public App(EventWaitHandle hello, bool greet)
    {
        this.greet = greet;
        if (AutoStart) SetAutoStart(true); // 旧版写的开机启动没带参数，补上
        var autoStart = new ToolStripMenuItem("开机启动");
        autoStart.Click += (_, _) => SetAutoStart(!AutoStart);
        menu.Items.Add("立即刷新", null, (_, _) => Refresh(true)).Tag = "\uE72C";
        menu.Items.Add("导出诊断", null, async (_, _) => await ExportReport()).Tag = "\uE9D9";
        menu.Items.Add(autoStart);
        if (Updater.Enabled) menu.Items.Add(updateItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitThread()).Tag = "\uE711";
        menu.Opening += (_, _) => autoStart.Checked = AutoStart;
        updateItem.Click += async (_, _) => { if (update is null) await CheckUpdate(true); else await InstallUpdate(update); };
        // 开机一分钟后查一次，之后每天一次，没连上就一小时后再试；自动查只改菜单文字，不弹窗
        daily.Tick += async (_, _) => { daily.Stop(); daily.Interval = await CheckUpdate(false) ? 24 * 3600_000 : 3600_000; daily.Start(); };
        if (Updater.Enabled) daily.Start();
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Refresh(true); };

        strip = NewStrip();
        SystemEvents.UserPreferenceChanged += ThemeChanged;
        // 资源管理器重启会把归属于任务栏的窗口一起带走，发现没了就重建
        place.Tick += (_, _) => { if (strip.IsDisposed || !strip.IsHandleCreated) { strip.Dispose(); strip = NewStrip(); Show(); } else strip.Place(); };
        poll.Tick += (_, _) => Refresh(false);
        settle.Tick += (_, _) => { settle.Stop(); Refresh(true); };
        Refresh(true);
        place.Start();
        poll.Start();
        var ui = SynchronizationContext.Current!;
        ThreadPool.RegisterWaitForSingleObject(hello, (_, _) => ui.Post(_ => Greet(), null), null, Timeout.Infinite, false);
    }

    // 托盘图标常被收进「^」里，没认出设备时任务栏上又什么都没有，不说一声就像没打开
    void Greet() => strip.Greet(items.Count > 0 ? "Mousey 正在运行，电量显示在这里" : "Mousey 正在运行，但没有找到能读电量的设备\n图标在托盘里，没看到就点一下「^」\n设备开着却没认出来：右键图标，点「导出诊断」");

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
        try { items = await Task.Run(() => monitor.Refresh(force, DateTime.Now)); Show(); Warn(); }
        finally { busy = false; }
        if (greet) { greet = false; Greet(); }
    }

    void Show()
    {
        string tooltip = items.Count == 0 ? "没有找到设备" : string.Join("\n\n", items.Select(Describe));
        if (!strip.IsDisposed) strip.SetItems(items, tooltip);
        tray.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        var old = tray.Icon;
        tray.Icon = TrayIcon();
        if (old is not null) { DestroyIcon(old.Handle); old.Dispose(); }
    }

    static string Describe(Item i) => $"{i.Name}\n{i.Full}" + (i.Charging ? "，充电中" : i.Awake ? "" : $"，休眠（{i.ReadAt:HH:mm} 的读数）");

    // 托盘图标只画最低的那个数，任务栏条被挡住时也看得到
    Icon TrayIcon()
    {
        int size = SystemInformation.SmallIconSize.Width;
        using var image = new Bitmap(size, size);
        using var g = Graphics.FromImage(image);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        bool light = Win11.Light;
        var lowest = items.MinBy(i => i.Percent);
        string text = lowest?.Text ?? "–";
        using var font = new Font("Segoe UI", size * (text.Length > 2 ? 0.56f : 0.8f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(lowest is null ? Color.Gray : Strip.ColorOf(lowest, light));
        using var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip };
        if (lowest is not null && Strip.IsLow(lowest)) Win11.FillRounded(g, Strip.LowBack(lowest), new RectangleF(0, 0, size - 1, size - 1), size / 5f);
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
                tray.ShowBalloonTip(5000, "该充电了", i.Level is null ? $"{i.Name} 还剩 {i.Percent}%" : $"{i.Name} 快没电了", ToolTipIcon.None);
        }
    }

    // 设备认不出来时用：重新问一遍，把结果写成文本打开
    async Task ExportReport()
    {
        while (busy) await Task.Delay(100);
        busy = true;
        try
        {
            string file = Path.Combine(Path.GetTempPath(), "Mousey-诊断.txt");
            await Task.Run(async () => { await monitor.Refresh(true, DateTime.Now); File.WriteAllText(file, monitor.Report()); });
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
        }
        finally { busy = false; }
    }

    async Task<bool> CheckUpdate(bool manual)
    {
        try
        {
            update = await Updater.Check();
            updateItem.Text = update is null ? "检查更新" : $"更新到 v{update.Version}";
            if (manual) tray.ShowBalloonTip(3000, "检查更新", update is null ? $"已经是最新版 v{Updater.Current.ToString(3)}" : $"有新版 v{update.Version}，再点一次菜单就更新", ToolTipIcon.None);
            return true;
        }
        catch (Exception e) { if (manual) tray.ShowBalloonTip(5000, "检查更新失败", Updater.Explain(e), ToolTipIcon.None); return false; }
    }

    async Task InstallUpdate(Updater.Update target)
    {
        updateItem.Enabled = false;
        updateItem.Text = "正在更新…";
        try { await Updater.Install(target); ExitThread(); }
        catch (Exception e)
        {
            updateItem.Enabled = true;
            updateItem.Text = $"更新到 v{target.Version}";
            tray.ShowBalloonTip(5000, "更新失败", Updater.Explain(e), ToolTipIcon.None);
        }
    }

    static bool AutoStart => Registry.GetValue(RunKey, RunName, null) is string s && s.StartsWith($"\"{Environment.ProcessPath}\"", StringComparison.OrdinalIgnoreCase);

    /// <summary>开机启动还指着刚换掉的旧程序的话，改成指自己，不然下次开机起来的又是旧版。</summary>
    public static void MoveAutoStart(string old)
    {
        if (Registry.GetValue(RunKey, RunName, null) is string s && s.StartsWith($"\"{old}\"", StringComparison.OrdinalIgnoreCase)) SetAutoStart(true);
    }

    static void SetAutoStart(bool on)
    {
        if (on) Registry.SetValue(RunKey, RunName, $"\"{Environment.ProcessPath}\" {AutoStartArg}");
        else { using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true); key?.DeleteValue(RunName, false); }
    }

    // 系统切换深浅色时马上重画，不等下一次刷新
    void ThemeChanged(object sender, UserPreferenceChangedEventArgs e) { if (e.Category == UserPreferenceCategory.General) Show(); }

    protected override void ExitThreadCore() { SystemEvents.UserPreferenceChanged -= ThemeChanged; tray.Visible = false; strip.Dispose(); base.ExitThreadCore(); }

    [DllImport("user32.dll")] static extern bool DestroyIcon(nint icon);
}
