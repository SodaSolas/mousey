namespace TaskbarBattery;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is ["--probe", var file]) { File.WriteAllText(file, Probe().GetAwaiter().GetResult()); return; }
        if (args is ["--render", var png]) { Render(png); return; }
        if (args is ["--update"])
        {
            if (Updater.Enabled && Updater.Check().GetAwaiter().GetResult() is { } update) Updater.Install(update).GetAwaiter().GetResult();
            return;
        }
        if (args is ["--after", var pid]) Updater.WaitForOld(int.Parse(pid));
        using var single = new Mutex(true, "TaskbarBattery-single", out bool first);
        if (!first) return;
        Updater.CleanUp();
        Application.Run(new App());
    }

    /// <summary>新设备读不出来时用：列出每个接收器的通道和读数。不含序列号和蓝牙地址。</summary>
    static async Task<string> Probe()
    {
        var lines = new List<string>();
        foreach (var r in Receivers.All)
        {
            var channels = Hid.Find(r.Vid, r.Pid);
            var (found, reading) = await Receivers.Poll(r);
            lines.Add($"{r.Vid:X4}:{r.Pid:X4} {r.Name} found={found} {reading}\n  {string.Join(" ", channels.Select(c => $"{c.UsagePage:X4}:{c.Usage:X4}[{c.InputLength}/{c.OutputLength}]"))}");
        }
        lines.AddRange(Bluetooth.All().Select(d => $"蓝牙 {d.Name} {d.Kind} {d.Percent}% connected={d.Connected}"));
        return string.Join("\n", lines);
    }

    /// <summary>把任务栏条的几种状态画成图，改样式时不用真等到没电。</summary>
    static void Render(string png)
    {
        Item I(Kind k, int? p, bool c = false, bool a = true) => new("", "", k, p, c, a, DateTime.Now);
        using var strip = new Strip();
        strip.SetItems([I(Kind.Keyboard, 100), I(Kind.Mouse, 55), I(Kind.Headset, 80, true), I(Kind.Mouse, 12), I(Kind.Keyboard, 64, false, false), I(Kind.Other, null, false, false)], "");
        strip.Hide();
        using var dark = strip.Render(2, 96, false);
        using var light = strip.Render(2, 96, true);
        using var sheet = new Bitmap(dark.Width, 192);
        using var g = Graphics.FromImage(sheet);
        g.FillRectangle(Brushes.Black, 0, 0, sheet.Width, 96);
        g.FillRectangle(Brushes.WhiteSmoke, 0, 96, sheet.Width, 96);
        g.DrawImage(dark, 0, 0);
        g.DrawImage(light, 0, 96);
        sheet.Save(png);
    }
}
