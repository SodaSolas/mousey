using System.Threading.Channels;
using Mousey;
using Xunit;
using Monitor = Mousey.Monitor;

/// <summary>假设备：每收到一条请求，answer 决定回哪些报告。</summary>
class FakeDevice(Func<byte[], IEnumerable<byte[]>> answer) : Stream
{
    readonly Channel<byte[]> replies = Channel.CreateUnbounded<byte[]>();
    public readonly List<byte[]> Sent = [];
    public void Push(byte[] report) => replies.Writer.TryWrite(report);
    public FakeDevice? ErrorsTo; // 罗技接收器把错误从短通道回来

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken token = default)
    {
        Sent.Add(data.ToArray());
        foreach (var r in answer(data.ToArray())) (r.Length == 7 && ErrorsTo is not null ? ErrorsTo : this).replies.Writer.TryWrite(r);
        return ValueTask.CompletedTask;
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        var r = await replies.Reader.ReadAsync(token);
        r.CopyTo(buffer);
        return r.Length;
    }
    public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
    public override long Length => 0; public override long Position { get; set; }
    public override void Flush() { }
    public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
    public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    public override long Seek(long o, SeekOrigin s) => 0; public override void SetLength(long v) { }
}

public class CompxTests
{
    static byte[] Frame(byte command, byte b6, byte b7 = 0)
    {
        var f = new byte[17];
        (f[0], f[1], f[6], f[7]) = (8, command, b6, b7);
        f[16] = (byte)(0x55 - f.Sum(x => x));
        return f;
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(9, null)]
    public async Task 在线就读出电量和充电状态(byte status, bool? charging)
    {
        var d = new FakeDevice(r => r[1] == 3 ? [Frame(3, 1)] : [Frame(4, 55, status)]);
        Assert.Equal(new Reading(55, charging), await Families.ReadCompx(d));
    }

    [Fact]
    public async Task 说自己离线就不再问电量()
    {
        var d = new FakeDevice(r => [Frame(r[1], 0)]);
        Assert.Null(await Families.ReadCompx(d));
        Assert.Single(d.Sent);
    }

    [Fact]
    public async Task 不答在线查询的型号照样读电量() =>
        Assert.Equal(80, (await Families.ReadCompx(new FakeDevice(r => r[1] == 3 ? [] : [Frame(4, 80)])))?.Percent);

    [Fact]
    public async Task 校验不对或电量为零都不算()
    {
        var broken = Frame(4, 55); broken[6] = 56;
        Assert.Null(await Families.ReadCompx(new FakeDevice(r => r[1] == 3 ? [Frame(3, 1)] : [broken, Frame(4, 0)])));
    }
}

public class ByTests
{
    // 两帧来自公开资料里车主在 258A:024F 上的实录
    [Theory]
    [InlineData("134A010002630000000000000000000000000000C3", false)]
    [InlineData("134A010002631000000000000000000000000000D3", true)]
    public async Task 实录帧(string hex, bool charging)
    {
        var frame = Convert.FromHexString(hex.Remove(14, 2));
        Assert.Equal(20, frame.Length);
        Assert.Equal(new Reading(99, charging), await Families.ReadBy(new FakeDevice(_ => [frame])));
    }

    [Fact]
    public async Task 第一次没回会再问()
    {
        int asked = 0;
        var frame = Convert.FromHexString("134A0100026300000000000000000000000000C3");
        Assert.Equal(99, (await Families.ReadBy(new FakeDevice(_ => ++asked < 2 ? [] : [frame])))?.Percent);
    }
}

public class EvisionTests
{
    // IQUNIX ZX75（05AC:024F）实机回包，充电中
    static readonly byte[] real = [.. Convert.FromHexString("0400001A060000006401"), .. new byte[54]];
    static byte[] With(byte percent, byte charging) { var b = (byte[])real.Clone(); (b[8], b[9]) = (percent, charging); return b; }

    [Fact]
    public async Task 实机帧()
    {
        var d = new FakeDevice(_ => [real]);
        Assert.Equal(new Reading(100, true), await Families.ReadEvision(d));
        Assert.Equal("0400001A06", Convert.ToHexString(Assert.Single(d.Sent)[..5]));
    }

    [Fact]
    public async Task 请求回显和睡着的回话都不算()
    {
        Assert.Null(await Families.ReadEvision(new FakeDevice(r => [r, With(0xFF, 0)])));
        Assert.Equal(new Reading(42, false), await Families.ReadEvision(new FakeDevice(r => [r, With(42, 0)])));
    }
}

public class AtkKeyboardTests
{
    static byte[] Frame(string head) { var b = new byte[64]; Convert.FromHexString(head).CopyTo(b, 0); return b; }

    // 公开资料里 V75X 插线（320F:5055）和接收器的实录
    [Theory]
    [InlineData("0401011A000000005B01", 91, true)]
    [InlineData("04017B1A000000003C02", 60, true)]
    [InlineData("04017C1A000000003E00", 62, false)]
    public async Task 实录帧(string head, int percent, bool charging)
    {
        var d = new FakeDevice(r => [r, Frame(head)]);
        Assert.Equal(new Reading(percent, charging), await Families.ReadEvision(d, atk: true));
        Assert.Equal("0401001A00", Convert.ToHexString(Assert.Single(d.Sent)[..5]));
    }

    [Fact]
    public async Task 不答ATK的问法就换VGN的()
    {
        var d = new FakeDevice(r => r[1] == 1 ? [Frame("040100FF")] : [Frame("0400001A060000004800")]);
        Assert.Equal(new Reading(72, false), await Families.ReadEvision(d, atk: true));
        Assert.Equal(["0401001A00", "0400001A06"], d.Sent.Select(s => Convert.ToHexString(s[..5])));
    }
}

public class GameSirTests
{
    static byte[] State(byte charging, byte percent, byte id = 0x12) { var b = new byte[64]; (b[0], b[1], b[35], b[36]) = (id, 1, charging, percent); return b; }

    [Theory]
    [InlineData(0, 85, false)]
    [InlineData(1, 96, true)]
    public async Task 跳过按键和全零帧(byte charging, byte percent, bool expected)
    {
        var d = new FakeDevice(_ => [State(1, 50, 0x10), State(0, 0), State(charging, percent)]);
        Assert.Equal(new Reading(percent, expected), await Families.ReadGameSir(d));
        Assert.Equal([0x0F, 0x0B, 0, 0], Assert.Single(d.Sent)[..4]);
    }

    [Theory]
    [InlineData(0x100B, "", true)]
    [InlineData(0x10C6, "", true)]
    [InlineData(0x0575, "GameSir-Cyclone 2", true)]
    [InlineData(0x0575, "Gamepad", false)] // 没连上手柄的接收器
    [InlineData(0x1053, "", false)]
    public void 只认有依据的型号(int pid, string product, bool known) =>
        Assert.Equal(known ? "盖世小鸡" : null, Families.All.SingleOrDefault(f => f.Match(new("", 0x3537, (ushort)pid, 0xFFF0, 0x40, 64, 64, 0, product)))?.Name);
}

public class ReplaceTests
{
    [Theory]
    [InlineData("Mousey", "1.2.0.0", true)]
    [InlineData("Mousey", "1.5.0.0", false)]
    [InlineData("Mousey", "1.6.0.0", false)]
    [InlineData("Other", "1.0.0.0", false)]
    [InlineData("Mousey", null, false)]
    public void 只换掉比自己旧的(string product, string? version, bool older) => Assert.Equal(older, Updater.Older(product, version, new(1, 5, 0, 0)));
}

public class BetopTests
{
    // 公开资料里 KP70C2 的实录，没在充电
    static readonly byte[] real = [.. Convert.FromHexString("02155B0050010050010200FFFF0BE8E7"), .. new byte[48]];

    [Fact]
    public async Task 实录帧()
    {
        var d = new FakeDevice(_ => [real]);
        Assert.Equal(new Reading(91, false), await Families.ReadBetop(d));
        Assert.Equal([0x02, 0x15, 0, 0], Assert.Single(d.Sent)[..4]);
    }

    [Fact]
    public async Task 充电看低四位而别的报告不算()
    {
        var charging = (byte[])real.Clone(); charging[4] = 0x51;
        var key = (byte[])real.Clone(); key[1] = 0x25;
        Assert.Equal(new Reading(91, true), await Families.ReadBetop(new FakeDevice(_ => [key, charging])));
        Assert.Null(await Families.ReadBetop(new FakeDevice(r => [r, key])));
    }
}

public class LamzuTests
{
    class Pipe(params byte[][] replies) : IFeaturePipe
    {
        int next;
        public byte[]? Sent;
        public bool Set(byte[] r) { Sent = r; return true; }
        public bool Get(byte[] r) { replies[Math.Min(next++, replies.Length - 1)].CopyTo(r, 0); return true; }
    }

    // LAMZU Crystal V2 8K 接收器（37B0:0054）实机回包，没在充电
    static byte[] Reply(byte status = 0xA1, byte charging = 0, byte percent = 100, byte command = 0x83) => [0, status, 0, 2, 2, 0, command, charging, percent];

    [Fact]
    public async Task 实机帧()
    {
        var pipe = new Pipe(Reply());
        Assert.Equal(new Reading(100, false), await Families.LamzuExchange(pipe));
        Assert.Equal("00000002020083", Convert.ToHexString(pipe.Sent![..7]));
        Assert.Equal(65, pipe.Sent!.Length);
    }

    [Fact]
    public async Task 忙就再等一下() =>
        Assert.Equal(new Reading(55, true), await Families.LamzuExchange(new Pipe(Reply(0), Reply(0xA0), Reply(0xA3), Reply(charging: 1, percent: 55))));

    [Fact]
    public async Task 不支持或答非所问或电量为零都不算()
    {
        Assert.Null(await Families.LamzuExchange(new Pipe(Reply(0xA2))));
        Assert.Null(await Families.LamzuExchange(new Pipe(Reply(command: 0x81))));
        Assert.Null(await Families.LamzuExchange(new Pipe(Reply(percent: 0))));
    }
}

public class RazerTests
{
    class Pipe(byte id, byte level, byte status = 2, bool breakCrc = false) : IFeaturePipe
    {
        byte[] last = new byte[91];
        int polls;
        public readonly List<byte> Ids = [];
        public bool Set(byte[] r) { last = (byte[])r.Clone(); polls = 0; Ids.Add(r[2]); return true; }
        public bool Get(byte[] r)
        {
            last.CopyTo(r, 0);
            if (polls++ == 0) { r[1] = 1; return true; } // 第一次总是「忙」
            r[1] = last[2] == id ? status : (byte)5;
            r[10] = last[8] == 0x80 ? level : (byte)1;
            byte x = 0; for (int i = 3; i < 89; i++) x ^= r[i];
            r[89] = breakCrc ? (byte)~x : x;
            return true;
        }
    }

    [Fact]
    public async Task 试出事务号后就只用那一个()
    {
        var pipe = new Pipe(0x3F, 128);
        Assert.Equal(new Reading(50, true), await Families.RazerExchange(pipe, 0xFFF1));
        pipe.Ids.Clear();
        await Families.RazerExchange(pipe, 0xFFF1);
        Assert.Equal([0x3F, 0x3F], pipe.Ids);
    }

    [Fact]
    public async Task 不支持或校验不对或电量为零都不算()
    {
        Assert.Null(await Families.RazerExchange(new Pipe(0x1F, 200, status: 5), 0xFFF2));
        Assert.Null(await Families.RazerExchange(new Pipe(0x1F, 200, breakCrc: true), 0xFFF3));
        Assert.Null(await Families.RazerExchange(new Pipe(0x1F, 0), 0xFFF4));
    }
}

public class HidppTests
{
    static byte[] Reply(byte[] ask, params byte[] data) { var r = new byte[20]; ask.AsSpan(0, 4).CopyTo(r); data.CopyTo(r, 4); return r; }
    static byte[] Error(byte[] ask, byte code) => [0x10, ask[1], 0x8F, ask[2], ask[3], code, 0];

    /// <summary>新式设备：features 是功能号表，下标就是位置；call 回答具体功能。</summary>
    static IEnumerable<byte[]> Modern(byte[] ask, ushort[] features, Func<ushort, int, byte[], byte[]> call)
    {
        if (ask[2] == 0) return [Reply(ask, (byte)Math.Max(0, Array.IndexOf(features, (ushort)(ask[4] << 8 | ask[5]))))];
        return [Reply(ask, call(features[ask[2]], ask[3] >> 4, ask[4..]))];
    }

    static byte[] Naming(int function, byte[] args, string name, byte type) =>
        function == 0 ? [(byte)name.Length] : function == 2 ? [type] : System.Text.Encoding.UTF8.GetBytes(name).Skip(args[0]).Take(16).ToArray();

    [Fact]
    public async Task 接收器上的多台设备都读得出来()
    {
        var side = new FakeDevice(ask => ask[1] == 4 && ask[3] == 0x07 ? [[0x10, 4, 0x81, 7, 5, 0, 0]] : [[0x10, ask[1], 0x8F, 0x81, ask[3], 2, 0]]);
        var main = new FakeDevice(ask => ask[1] switch
        {
            // 混进别的软件的回包，不能当成自己的
            1 => Modern(ask, [0, 0x0005, 0x1004], (f, fn, args) => f == 5 ? Naming(fn, args, "PRO X SUPERLIGHT 2 DEX", 3) : [73, 8, 0]).Prepend([0x11, 1, ask[2], 0x1A, 9, 9, 9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
            2 => Modern(ask, [0, 0x1001], (_, _, _) => [0x0E, 0xE3, 0x80]),   // 3811 mV，充电
            3 => Modern(ask, [0, 0x1000, 0x0005], (f, fn, args) => f == 5 ? Naming(fn, args, "MX Keys", 0) : [0, 0, 3]), // 充满时报 0
            4 => [Error(ask, 1)],                                          // 只会 HID++ 1.0
            5 => [],                                                       // 睡着，不回
            _ => [Error(ask, 8)],                                          // 空槽位
        }) { ErrorsTo = side };
        await using var link = new Hidpp.Link(main, side);
        var found = await Hidpp.ReadAll(link, receiver: true);
        Assert.Equal(
        [
            new(1, "PRO X SUPERLIGHT 2 DEX", Kind.Mouse, new(73, false)),
            new(2, "罗技设备", Kind.Other, new(50, true)),
            new(3, "MX Keys", Kind.Keyboard, new(100, true)),
            new(4, "罗技设备", Kind.Other, new(50, false)),
        ], found);
    }

    [Fact]
    public async Task 直连设备只问FF()
    {
        var main = new FakeDevice(ask => Modern(ask, [0, 0x1004], (_, _, _) => [0, 2, 1]));
        await using var link = new Hidpp.Link(main, null);
        Assert.Equal(new Reading(20, true), Assert.Single(await Hidpp.ReadAll(link, receiver: false)).Reading);
        Assert.All(main.Sent, r => Assert.Equal(0xFF, r[1]));
    }

    [Theory]
    [InlineData(4300, 100)]
    [InlineData(3811, 50)]
    [InlineData(4028, 85)]
    [InlineData(3000, 1)]
    public void 电压换算(int mv, int percent) => Assert.Equal(percent, Hidpp.Percent(mv));
}

public class MatchTests
{
    static string? Family(ushort vid, ushort pid, ushort page, ushort usage, int input, int output, int feature = 0) =>
        Families.All.SingleOrDefault(f => f.Match(new("", vid, pid, page, usage, input, output, feature, "")))?.Name;

    [Fact]
    public void 只认特征完全对上的通道()
    {
        Assert.Equal("Compx", Family(0x3554, 0xF58A, 0xFF02, 2, 17, 17));
        Assert.Equal("BY", Family(0x258A, 0x024F, 0xFF02, 2, 20, 20));
        Assert.Equal("罗技 HID++", Family(0x046D, 0xC547, 0xFF00, 2, 20, 20));
        Assert.Equal("雷蛇", Family(0x1532, 0x00B7, 1, 2, 8, 0, 91));
        Assert.Equal("Evision", Family(0x05AC, 0x024F, 0xFF1C, 0x92, 64, 64));
        Assert.Equal("LAMZU", Family(0x37B0, 0x0054, 0xFFFF, 0, 0, 0, 65));
        Assert.Equal("北通", Family(0x20BC, 0x518D, 0x00FF, 3, 64, 64));
        Assert.Null(Family(0x20DD, 0x518D, 0x00FF, 3, 64, 64));  // 北通手柄关机后的接收器，不能写
        Assert.Null(Family(0x10D6, 0x4801, 0xFF90, 1, 64, 64));  // K02BS 接收器，没有已知的电量协议
        Assert.Null(Family(0x3554, 0xF58A, 0xFF02, 2, 17, 0));   // 没有输出报告
        Assert.Null(Family(0x3554, 0xF58A, 0xFF02, 2, 64, 64));  // 长度不对
        Assert.Null(Family(0x046D, 0x0825, 0xFF00, 2, 20, 20));  // 罗技摄像头
        Assert.Null(Family(0x1234, 0xC547, 0xFF00, 2, 20, 20));  // 不是罗技
        Assert.Null(Family(0x048D, 0x5702, 0xFF89, 0xCC, 64, 64, 64)); // 主板灯控
    }

    [Theory]
    [InlineData("VGN V98Pro V3 2.4G Dongle", "VGN V98Pro V3")]
    [InlineData("2.4G Wireless Receiver", "无线鼠标")]
    [InlineData("Razer Viper V3 Pro", "Razer Viper V3 Pro")]
    [InlineData("USB Gaming Mouse", "无线鼠标")]
    [InlineData("LAMZU Crystal V2 8K Dongle", "LAMZU Crystal V2")]
    [InlineData("IQUNIX ZX75 Mechanical Keyboard", "IQUNIX ZX75")]
    [InlineData("", "无线鼠标")]
    public void 接收器名字清理(string product, string name) => Assert.Equal(name, Families.CleanName(product, Kind.Mouse));
}

public class FlyoutTests
{
    [Theory]
    [InlineData(0, 1032, 1700, 1610, 920)]     // 任务栏在底部，放上方
    [InlineData(0, 0, 1700, 1610, 60)]         // 在顶部，放下方
    [InlineData(-1080, -1080, 1700, 1610, -1020)] // 顶部，屏幕的坐标是负的
    [InlineData(0, 0, 1860, 1708, 60)]         // 靠右边，往里收
    public void 提示卡片始终在屏幕里(int screenTop, int barTop, int barLeft, int left, int top) =>
        Assert.Equal(new System.Drawing.Point(left, top), Flyout.Beside(new(barLeft, barTop, 20, 48), new(200, 100), new(0, screenTop, 1920, 1080), 12));
}

public class MonitorTests
{
    readonly HidCollection receiver = new("p", 1, 2, 0xFF02, 2, 17, 17, 0, "");
    readonly DateTime start = new(2026, 1, 1);
    int asked;
    Reading? reply = new Reading(60, true);
    bool plugged = true;

    Monitor Make() => new(() => plugged ? [receiver] : [], () => [],
        [new("测试", _ => true, _ => { asked++; return Task.FromResult<List<Found>>(reply is { } r ? [new(0, "鼠标", Kind.Mouse, r)] : []); })]);

    [Fact]
    public async Task 睡着时保留上次的值并且一分钟后再问()
    {
        var m = Make();
        await m.Refresh(false, start);
        reply = null;
        await m.Refresh(false, start.AddMinutes(4));
        Assert.Equal(1, asked);
        var item = Assert.Single(await m.Refresh(false, start.AddMinutes(5)));
        Assert.Equal((60, false, false, start), (item.Percent, item.Awake, item.Charging, item.ReadAt));
        await m.Refresh(false, start.AddMinutes(6));
        Assert.Equal(3, asked);
        plugged = false;
        Assert.Empty(await m.Refresh(false, start.AddMinutes(7)));
    }

    [Fact]
    public async Task 启动时睡着的设备睡再久醒来也在一分钟内显示()
    {
        (var m, reply) = (Make(), null);
        for (int i = 0; i < 60; i++) Assert.Empty(await m.Refresh(false, start.AddMinutes(i)));
        reply = new Reading(60, false);
        Assert.Equal(60, Assert.Single(await m.Refresh(false, start.AddMinutes(60))).Percent);
    }

    // (厂商, 产品) → 当前答话的设备
    static Monitor Several(Dictionary<(ushort Vid, ushort Pid), List<Found>> devices) => new(
        () => devices.Keys.Select(k => new HidCollection($"{k}", k.Vid, k.Pid, 0xFF02, 2, 17, 17, 0, "")).ToList(), () => [],
        [new("测试", _ => true, c => Task.FromResult(devices[(c[0].Vid, c[0].Pid)]))]);

    static Found Mouse(int percent, bool charging = false, int slot = 0) => new(slot, "鼠标", Kind.Mouse, new(percent, charging));

    [Fact]
    public async Task 插线充电时不重复显示拔线后恢复()
    {
        var devices = new Dictionary<(ushort, ushort), List<Found>> { [(1, 2)] = [Mouse(50)] };
        var m = Several(devices);
        await m.Refresh(true, start);
        (devices[(1, 2)], devices[(1, 3)]) = ([], [Mouse(60, true)]);
        var item = Assert.Single(await m.Refresh(true, start.AddMinutes(1)));
        Assert.Equal((60, true, true), (item.Percent, item.Charging, item.Awake));
        devices.Remove((1, 3));
        Assert.False(Assert.Single(await m.Refresh(true, start.AddMinutes(2))).Awake);
        devices[(1, 2)] = [Mouse(61)];
        Assert.Equal(61, Assert.Single(await m.Refresh(true, start.AddMinutes(3))).Percent);
    }

    [Fact]
    public async Task 别家的鼠标和同一接收器上的另一只不会被合并()
    {
        var devices = new Dictionary<(ushort, ushort), List<Found>> { [(1, 2)] = [Mouse(50, slot: 1), Mouse(40, slot: 2)], [(9, 2)] = [Mouse(30)] };
        var m = Several(devices);
        await m.Refresh(true, start);
        devices[(1, 2)] = [Mouse(50, slot: 1)];
        devices[(9, 2)] = [];
        Assert.Equal([30, 40, 50], (await m.Refresh(true, start.AddMinutes(1))).Select(i => i.Percent).Order());
    }
}

public class GamepadTests
{
    static byte[] Report(int length, params (int At, byte Value)[] bytes)
    {
        var r = new byte[length];
        foreach (var (at, value) in bytes) r[at] = value;
        return r;
    }

    static HidCollection Pad(ushort vid, ushort pid, bool bluetooth, string id = "1") =>
        new(bluetooth ? $@"\\?\hid#{{00001124}}_vid&0002{vid:x4}_pid&{pid:x4}#{id}" : $@"\\?\hid#vid_{vid:x4}&pid_{pid:x4}#{id}", vid, pid, 1, 5, 64, 49, 0, "");

    [Theory]
    [InlineData(false, 0x07, 75, false)]
    [InlineData(true, 0x07, 75, false)]
    [InlineData(true, 0x13, 35, true)]
    [InlineData(false, 0x0A, 100, false)]
    [InlineData(false, 0x28, 100, true)]   // 充满
    [InlineData(false, 0xF5, null, null)]  // 充电出错，电量不可信
    public void 读DualSense(bool bluetooth, byte status, int? percent, bool? charging)
    {
        var report = bluetooth ? Report(78, (0, 0x31), (54, status)) : Report(64, (0, 1), (53, status));
        Assert.Equal(percent is { } p ? new Reading(p, charging) : null, Gamepad.ParseSony(report, 0x0CE6, bluetooth));
    }

    [Theory]
    [InlineData(false, 0x05, 55, false)]
    [InlineData(true, 0x05, 55, false)]
    [InlineData(false, 0x15, 55, true)]
    [InlineData(true, 0x1B, 100, true)]
    [InlineData(false, 0x1E, null, null)]
    public void 读DualShock4(bool bluetooth, byte status, int? percent, bool? charging)
    {
        var report = bluetooth ? Report(547, (0, 0x11), (1, 0xC0), (32, status)) : Report(64, (0, 1), (30, status));
        Assert.Equal(percent is { } p ? new Reading(p, charging) : null, Gamepad.ParseSony(report, 0x09CC, bluetooth));
    }

    [Fact]
    public void 索尼的精简报告和没连手柄的接收器都不算()
    {
        Assert.Null(Gamepad.ParseSony(Report(78, (0, 1), (54, 5)), 0x0CE6, true));
        Assert.Null(Gamepad.ParseSony(Report(547, (0, 1), (32, 5)), 0x09CC, true));
        Assert.Null(Gamepad.ParseSony(Report(10, (0, 1)), 0x0CE6, true));
        Assert.Null(Gamepad.ParseSony(Report(64, (0, 1), (30, 5), (31, 4)), 0x0BA0, false));
    }

    [Theory]
    [InlineData(0x80, "满", false)]
    [InlineData(0x70, "高", true)]
    [InlineData(0x40, "中", false)]
    [InlineData(0x21, "低", false)]
    [InlineData(0x00, "空", false)]
    [InlineData(0xE0, null, null)]
    public void 任天堂只有档位(byte battery, string? level, bool? charging)
    {
        var reading = Gamepad.ParseNintendo(Report(49, (0, 0x30), (2, battery)));
        Assert.Equal((level, charging), (reading?.Level, reading?.Charging));
        Assert.Null(Gamepad.ParseNintendo(Report(49, (0, 0x3F), (2, battery))));
    }

    [Fact]
    public async Task 任天堂已经在发就只听()
    {
        var d = new FakeDevice(_ => []);
        d.Push(Report(49, (0, 0x30), (2, 0x60)));
        Assert.Equal("高", (await Gamepad.NintendoExchange(d, Pad(0x057E, 0x2009, true)))?.Level);
        Assert.Empty(d.Sent);
    }

    [Fact]
    public async Task 任天堂没在发时蓝牙查一次而USB只听()
    {
        IEnumerable<byte[]> Answer(byte[] r) => r[0] == 1 && r[10] == 2 ? [Report(49, (0, 0x21), (2, 0x40))] : [];
        var bluetooth = new FakeDevice(Answer);
        Assert.Equal("中", (await Gamepad.NintendoExchange(bluetooth, Pad(0x057E, 0x2009, true)))?.Level);
        Assert.Equal(49, Assert.Single(bluetooth.Sent).Length);
        var usb = new FakeDevice(Answer);
        Assert.Null(await Gamepad.NintendoExchange(usb, Pad(0x057E, 0x2009, false)));
        Assert.Empty(usb.Sent);
    }

    [Theory]
    [InlineData(1, 3, null)]     // 有线
    [InlineData(0xFF, 0, null)]  // 刚连上还不知道
    [InlineData(2, 3, "高")]
    [InlineData(3, 0, "空")]
    public void XInput只认带电池的(byte type, byte level, string? shown) =>
        Assert.Equal(shown, Gamepad.Describe(0, type, level, 0x045E)?.Level);

    [Fact]
    public void XInput按厂商和插槽起名()
    {
        Assert.Equal("Xbox 手柄", Gamepad.Describe(0, 2, 3, 0x045E)!.Name);
        Assert.Equal("北通手柄 2", Gamepad.Describe(1, 3, 3, 0x20BC)!.Name);
    }

    [Theory]
    [InlineData("Xbox Wireless Controller", nameof(Kind.Gamepad))]
    [InlineData("BETOP Gamepad", nameof(Kind.Gamepad))]
    [InlineData("ROG Keyboard", nameof(Kind.Keyboard))]
    [InlineData("MX Master 3", nameof(Kind.Other))]
    public void 蓝牙按名字分类(string name, string kind) => Assert.Equal(kind, Families.GuessKind(name, Kind.Other).ToString());

    // 通道 → 当前读数
    static Monitor Several(Dictionary<HidCollection, Reading?> pads) => new(() => [.. pads.Keys], () => [],
        [new("手柄", _ => true, c => Task.FromResult<List<Found>>(pads[c[0]] is { } r ? [new(0, "手柄", Kind.Gamepad, r)] : []), true)]);

    [Fact]
    public async Task 两个同款手柄各算各的断开就消失()
    {
        var (a, b) = (Pad(0x054C, 0x0CE6, true, "a"), Pad(0x054C, 0x0CE6, true, "b"));
        var pads = new Dictionary<HidCollection, Reading?> { [a] = new(45, false), [b] = new(75, false) };
        var m = Several(pads);
        Assert.Equal([45, 75], (await m.Refresh(true, DateTime.Now)).Select(i => i.Percent).Order());
        Assert.DoesNotContain("hid#", m.Report());
        pads.Remove(a);
        Assert.Equal(75, Assert.Single(await m.Refresh(true, DateTime.Now)).Percent);
    }

    [Fact]
    public async Task 蓝牙连着又插线只显示一个()
    {
        var pads = new Dictionary<HidCollection, Reading?> { [Pad(0x054C, 0x09CC, true)] = new(55, true), [Pad(0x054C, 0x09CC, false)] = new(55, true) };
        Assert.Single(await Several(pads).Refresh(true, DateTime.Now));
        pads[Pad(0x054C, 0x09CC, true)] = new(85, false); // 没在充电，是另一个
        Assert.Equal(2, (await Several(pads).Refresh(true, DateTime.Now)).Count);
    }
}
