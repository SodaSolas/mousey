namespace Mousey;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is ["--probe", var file]) { var m = App.NewMonitor(); m.Refresh(true, DateTime.Now).GetAwaiter().GetResult(); File.WriteAllText(file, m.Report()); return; }
        if (args is ["--render", var png]) { Render(png); return; }
        if (args is ["--update"])
        {
            if (Updater.Enabled && Updater.Check().GetAwaiter().GetResult() is { } update) Updater.Install(update).GetAwaiter().GetResult();
            return;
        }
        if (args is ["--after", var pid]) Updater.WaitForOld(int.Parse(pid));
        using var single = new Mutex(true, "Mousey-single", out bool first);
        using var hello = new EventWaitHandle(false, EventResetMode.AutoReset, "Mousey-hello");
        if (!first)
        {
            // 在跑的比自己旧，就换掉它：旧版占着位置，新版会像没打开一样
            if (Updater.StopOlder() is not { } replaced) { hello.Set(); return; } // 不旧就让它出来说一声
            App.MoveAutoStart(replaced);
        }
        Updater.CleanUp();
        Application.Run(new App(hello, greet: !args.Contains(App.AutoStartArg)));
    }

    /// <summary>把任务栏条的几种状态画成图，改样式时不用真等到没电。</summary>
    static void Render(string png)
    {
        Item I(Kind k, int p, bool c = false, bool a = true, string? level = null) => new("", "", k, p, c, a, DateTime.Now, level);
        using var strip = new Strip();
        strip.SetItems([I(Kind.Keyboard, 100), I(Kind.Mouse, 55), I(Kind.Headset, 80, true), I(Kind.Mouse, 12), I(Kind.Keyboard, 64, false, false), I(Kind.Gamepad, 85, true), I(Kind.Gamepad, 75, level: "高"), I(Kind.Gamepad, 5, level: "空"), I(Kind.Other, 40)], "");
        strip.Hide();
        using var dark = strip.Render(2, 96, false);
        using var light = strip.Render(2, 96, true);
        using var sheet = new Bitmap(dark.Width, 192);
        using var g = Graphics.FromImage(sheet);
        using var beige = new SolidBrush(Color.FromArgb(207, 196, 182));
        g.FillRectangle(beige, 0, 0, sheet.Width, 96);
        g.FillRectangle(Brushes.WhiteSmoke, 0, 96, sheet.Width, 96);
        g.DrawImage(dark, 0, 0);
        g.DrawImage(light, 0, 96);
        sheet.Save(png);
    }
}
