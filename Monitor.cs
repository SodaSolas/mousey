namespace TaskbarBattery;

/// <summary>界面上的一项。Percent 为 null = 还没读到过；Awake 为 false = 设备睡了，显示的是上次的值。</summary>
record Item(string Id, string Name, Kind Kind, int? Percent, bool Charging, bool Awake, DateTime? ReadAt);

/// <summary>轮询：蓝牙每分钟看一眼系统里的值；接收器读到过就 5 分钟问一次，没读到就 1 分钟再试。</summary>
class Monitor
{
    static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(5);
    readonly Dictionary<Receiver, Item> receivers = [];

    public async Task<List<Item>> Refresh(bool force)
    {
        foreach (var r in Receivers.All)
        {
            receivers.TryGetValue(r, out var old);
            if (!force && old is { Awake: true, ReadAt: { } at } && DateTime.Now - at < Fresh) continue;
            var (found, reading) = await Receivers.Poll(r);
            if (!found) receivers.Remove(r);
            else if (reading is { } now) receivers[r] = new($"{r.Vid:X4}:{r.Pid:X4}", r.Name, r.Kind, now.Percent, now.Charging == true, true, DateTime.Now);
            else receivers[r] = old is null ? new($"{r.Vid:X4}:{r.Pid:X4}", r.Name, r.Kind, null, false, false, null) : old with { Awake = false, Charging = false };
        }
        return Receivers.All.Where(receivers.ContainsKey).Select(r => receivers[r])
            .Concat(Bluetooth.All().Where(d => d.Connected).Select(d => new Item(d.Id, d.Name, d.Kind, d.Percent, false, true, DateTime.Now)))
            .ToList();
    }
}
