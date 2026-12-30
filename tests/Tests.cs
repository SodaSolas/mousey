using System.Threading.Channels;
using Mousey;
using Xunit;
using Monitor = Mousey.Monitor;

/// <summary>假设备：每收到一条请求，answer 决定回哪些报告。</summary>
class FakeDevice(Func<byte[], IEnumerable<byte[]>> answer) : Stream
{
    readonly Channel<byte[]> replies = Channel.CreateUnbounded<byte[]>();
    public readonly List<byte[]> Sent = [];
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
    [InlineData("", "无线鼠标")]
    public void 接收器名字清理(string product, string name) => Assert.Equal(name, Families.CleanName(product, Kind.Mouse));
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
    public async Task 从不答话的越问越少但手动刷新马上问()
    {
        reply = null;
        var m = Make();
        for (int i = 0; i < 60; i++) Assert.Empty(await m.Refresh(false, start.AddMinutes(i)));
        Assert.InRange(asked, 6, 12);
        int before = asked;
        await m.Refresh(true, start.AddMinutes(60));
        Assert.Equal(before + 1, asked);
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

public class ColorTests
{
    [Theory]
    [InlineData(207, 196, 182, null, true)]    // 浅米色
    [InlineData(243, 243, 243, null, true)]    // 系统浅色任务栏
    [InlineData(28, 28, 28, null, false)]      // 系统深色任务栏
    [InlineData(0, 90, 158, null, false)]      // 深蓝主题色
    [InlineData(124, 124, 124, true, true)]    // 中间灰：保持原来的
    [InlineData(124, 124, 124, false, false)]
    public void 按底色选字色(int r, int g, int b, bool? current, bool darkText) =>
        Assert.Equal(darkText, Strip.PickLight([System.Drawing.Color.FromArgb(r, g, b)], current));
}
