namespace Mousey;

/// <summary>界面上的一项。Awake 为 false = 设备睡了，显示的是上次的值。</summary>
record Item(string Id, string Name, Kind Kind, int Percent, bool Charging, bool Awake, DateTime ReadAt);

/// <summary>轮询。蓝牙每分钟看一眼系统里的值；接收器读到过就 5 分钟问一次，睡了就 1 分钟再试。
/// 从来没答过话的多半不是这一族，越问越少，最多 10 分钟一次。</summary>
class Monitor(Func<List<HidCollection>> channels, Func<List<Bluetooth.Device>> bluetooth, IReadOnlyList<Family> families)
{
    public class Source
    {
        public required Family Family;
        public required List<HidCollection> Channels;
        public List<Item> Items = [];
        public int Misses;
        public DateTime Due;
        public string? Error;
    }

    readonly Dictionary<string, Source> sources = [];
    public IReadOnlyDictionary<string, Source> Sources => sources;

    public async Task<List<Item>> Refresh(bool force, DateTime now)
    {
        var present = channels().SelectMany(c => families.Where(f => f.Match(c)).Select(f => (Family: f, Channel: c)))
            .GroupBy(x => $"{x.Channel.Vid:X4}:{x.Channel.Pid:X4} {x.Family.Name}").ToDictionary(g => g.Key);
        foreach (var gone in sources.Keys.Where(k => !present.ContainsKey(k)).ToList()) sources.Remove(gone);
        foreach (var (key, group) in present)
        {
            if (!sources.TryGetValue(key, out var source)) sources[key] = source = new() { Family = group.First().Family, Channels = [] };
            source.Channels = group.Select(x => x.Channel).ToList();
            if (force || now >= source.Due) await Poll(key, source, now);
        }
        return sources.Values.SelectMany(s => s.Items.Where(i => !SameDeviceAwake(s, i)))
            .Concat(bluetooth().Where(d => d.Connected).Select(d => new Item(d.Id, d.Name, d.Kind, d.Percent, false, true, now)))
            .OrderBy(i => i.Kind).ToList();
    }

    // 鼠标插线充电时会换一个 PID 从 USB 报到，接收器那边就没回应了。
    // 同厂商、同协议、同类的另一个接口上有醒着的，睡着的这个就是它，不重复显示
    bool SameDeviceAwake(Source source, Item item) => !item.Awake && sources.Values.Any(other => other != source
        && other.Family == source.Family && other.Channels[0].Vid == source.Channels[0].Vid && other.Items.Any(i => i.Awake && i.Kind == item.Kind));

    static async Task Poll(string key, Source s, DateTime now)
    {
        List<Found> found = [];
        s.Error = null;
        try { found = await s.Family.Read(s.Channels); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { s.Error = e.Message; }

        var fresh = found.Select(f => new Item($"{key}#{f.Slot}", f.Name, f.Kind, f.Reading.Percent, f.Reading.Charging == true, true, now)).ToList();
        s.Items = [.. fresh, .. s.Items.Where(old => fresh.All(f => f.Id != old.Id)).Select(old => old with { Awake = false, Charging = false })];
        s.Misses = s.Items.Count > 0 ? 0 : s.Misses + 1;
        int minutes = s.Items.Count == 0 ? Math.Min(10, 1 << Math.Clamp(s.Misses - 3, 0, 4)) : s.Items.All(i => i.Awake) ? 5 : 1;
        s.Due = now.AddMinutes(minutes).AddSeconds(-5); // 定时器一分钟一跳，留点余量免得差几毫秒错过一轮
    }

    /// <summary>给别人看的诊断：不含序列号、设备路径和蓝牙设备名。</summary>
    public string Report()
    {
        var lines = new List<string> { $"Mousey {Updater.Current.ToString(3)}，Windows {Environment.OSVersion.Version}", "", "[读电量]" };
        foreach (var (key, s) in sources)
            lines.Add($"{key}: " + (s.Items.Count > 0 ? string.Join("；", s.Items.Select(i => $"{i.Name} {i.Percent}%{(i.Charging ? " 充电" : "")}{(i.Awake ? "" : " 休眠")}")) : s.Error ?? "没有回应"));
        lines.AddRange(bluetooth().Select(d => $"蓝牙 {d.Kind}: {d.Percent}% {(d.Connected ? "已连接" : "未连接")}"));
        lines.AddRange(["", "[HID 通道] 用途码[输入/输出/特性报告长度]"]);
        foreach (var g in channels().GroupBy(c => (c.Vid, c.Pid)))
            lines.Add($"{g.Key.Vid:X4}:{g.Key.Pid:X4} \"{g.Select(c => c.Product).FirstOrDefault(p => p != "")}\"\n  {string.Join(" ", g.Select(c => c.Shape))}");
        return string.Join("\n", lines) + "\n";
    }
}
