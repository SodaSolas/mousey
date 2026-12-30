using System.Text;
using System.Threading.Channels;

namespace Mousey;

/// <summary>罗技 HID++。接收器上最多 6 台设备逐个问；直连的用 0xFF。</summary>
static class Hidpp
{
    // 罗技摄像头（08xx、09xx）被问会卡死，绝不打开
    public static bool Match(HidCollection c) => c.Vid == 0x046D && (c.Pid is < 0x0800 or > 0x09FF) && (IsLong(c) || IsShort(c));
    static bool IsLong(HidCollection c) => c is { InputLength: 20, OutputLength: 20 } and ({ UsagePage: 0xFF00, Usage: 2 } or { UsagePage: 0xFF43, Usage: 0x0202 });
    static bool IsShort(HidCollection c) => c is { UsagePage: 0xFF00, Usage: 1, InputLength: 7, OutputLength: 7 };

    public static async Task<List<Found>> Read(IReadOnlyList<HidCollection> channels)
    {
        foreach (var main in channels.Where(IsLong))
        {
            // 接收器用短报告回错误，两条通道一起听，空槽位才能马上跳过
            var side = channels.FirstOrDefault(c => IsShort(c) && c.Interface == main.Interface);
            await using var link = new Link(Hid.Open(main), side is null ? null : Hid.Open(side));
            var found = await ReadAll(link, main.Pid is >= 0xC500 and <= 0xC5FF);
            if (found.Count > 0) return found;
        }
        return [];
    }

    internal static async Task<List<Found>> ReadAll(Link link, bool receiver)
    {
        var found = new List<Found>();
        foreach (byte index in receiver ? new byte[] { 1, 2, 3, 4, 5, 6 } : [0xFF])
            if (await ReadDevice(link, index) is { } device) found.Add(device);
        return found;
    }

    static async Task<Found?> ReadDevice(Link link, byte index)
    {
        // 功能号 → 它在这台设备上的下标；0 表示没有这个功能
        async Task<(byte At, int Error)> Find(ushort feature)
        {
            var (data, error) = await link.Call(index, 0, 0, (byte)(feature >> 8), (byte)feature);
            return (data?[0] ?? 0, error);
        }

        var (at, fault) = await Find(0x1004);
        if (fault == 1) return await ReadOld(link, index);   // 只会 HID++ 1.0
        if (fault != 0) return null;                          // 没有设备，或者睡了

        Reading? reading = null;
        if (at != 0 && (await link.Call(index, at, 1)).Data is { } unified) reading = Unified(unified);
        if (reading is null && (await Find(0x1000)).At is > 0 and var status && (await link.Call(index, status, 0)).Data is { } s) reading = Status(s);
        if (reading is null && (await Find(0x1001)).At is > 0 and var voltage && (await link.Call(index, voltage, 0)).Data is { } v) reading = new(Percent(v[0] << 8 | v[1]), (v[2] & 0x80) != 0);
        if (reading is null && (await Find(0x1F20)).At is > 0 and var adc && (await link.Call(index, adc, 0)).Data is { } a && (a[2] & 1) != 0) reading = new(Percent(a[0] << 8 | a[1]), (a[2] & 2) != 0);
        if (reading is null) return null;

        string name = "罗技设备";
        var kind = Kind.Other;
        if ((await Find(0x0005)).At is > 0 and var naming)
        {
            if ((await link.Call(index, naming, 2)).Data is { } type) kind = type[0] switch { 0 or 2 => Kind.Keyboard, 3 or 4 or 5 => Kind.Mouse, 8 => Kind.Headset, _ => Kind.Other };
            if ((await link.Call(index, naming, 0)).Data is { } count)
            {
                var text = new List<byte>();
                while (text.Count < count[0] && (await link.Call(index, naming, 1, (byte)text.Count)).Data is { } part) text.AddRange(part.Take(count[0] - text.Count));
                if (text.Count > 0) name = Encoding.UTF8.GetString([.. text]).TrimEnd('\0');
            }
        }
        return new(index, name, kind, reading.Value);
    }

    static Reading? Unified(byte[] d)
    {
        // 有的型号只给四档，不给百分比
        int percent = d[0] is > 0 and <= 100 ? d[0] : (d[1] & 8) != 0 ? 90 : (d[1] & 4) != 0 ? 50 : (d[1] & 2) != 0 ? 20 : (d[1] & 1) != 0 ? 5 : 0;
        return percent == 0 ? null : new(percent, d[2] switch { 0 => false, 1 or 2 or 3 => true, _ => null });
    }

    static Reading? Status(byte[] d) =>
        d[0] is > 0 and <= 100 ? new(d[0], d[2] switch { 0 => false, 1 or 2 or 3 or 4 => true, _ => null })
        : d[2] == 3 ? new(100, true) : null; // 充满时有的型号电量报 0

    static async Task<Found?> ReadOld(Link link, byte index)
    {
        if (await link.Register(index, 0x0D) is { } d && d[0] is > 0 and <= 100) return new(index, "罗技设备", Kind.Other, new(d[0], (d[2] & 0xF0) switch { 0x30 => false, 0x50 or 0x90 => true, _ => null }));
        if (await link.Register(index, 0x07) is { } r && r[0] switch { 7 => 90, 5 => 50, 3 => 20, 1 => 5, _ => 0 } is > 0 and var level) return new(index, "罗技设备", Kind.Other, new(level, r[1] != 0));
        return null;
    }

    // 锂电池放电曲线，中间按直线估
    static readonly (int Mv, int Percent)[] curve = [(4186, 100), (4067, 90), (3989, 80), (3922, 70), (3859, 60), (3811, 50), (3778, 40), (3751, 30), (3717, 20), (3671, 10), (3646, 5), (3579, 2), (3500, 1)];
    internal static int Percent(int mv)
    {
        if (mv >= curve[0].Mv) return 100;
        for (int i = 1; i < curve.Length; i++)
            if (mv >= curve[i].Mv)
                return curve[i].Percent + (curve[i - 1].Percent - curve[i].Percent) * (mv - curve[i].Mv) / (curve[i - 1].Mv - curve[i].Mv);
        return 1;
    }

    /// <summary>一问一答。罗技自己的软件也可能在用同一个接收器，所以按槽位、功能、软件号对回包。</summary>
    internal sealed class Link : IAsyncDisposable
    {
        const byte Me = 0x0B;
        readonly Stream main;
        readonly Stream? side;
        readonly Channel<byte[]> inbox = Channel.CreateUnbounded<byte[]>();
        readonly CancellationTokenSource stop = new();
        readonly Task pumps;

        public Link(Stream main, Stream? side)
        {
            (this.main, this.side) = (main, side);
            pumps = Task.WhenAll(Pump(main, 20), side is null ? Task.CompletedTask : Pump(side, 7));
        }

        async Task Pump(Stream from, int length)
        {
            try
            {
                while (true)
                {
                    var buffer = new byte[length];
                    if (await from.ReadAsync(buffer, stop.Token) == length) inbox.Writer.TryWrite(buffer);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException) { }
        }

        /// <summary>Error：0 正常，-1 没回，其余是设备给的错误码。</summary>
        public async Task<(byte[]? Data, int Error)> Call(byte index, byte feature, byte function, params byte[] args)
        {
            var request = new byte[20];
            byte tail = (byte)(function << 4 | Me);
            (request[0], request[1], request[2], request[3]) = (0x11, index, feature, tail);
            args.CopyTo(request, 4);
            return await Exchange(main, request, r =>
                r[1] != index ? null
                : r[2] is 0x8F or 0xFF && r[3] == feature && r[4] == tail ? (null, r[5] == 0 ? -1 : r[5])
                : r[2] == feature && r[3] == tail ? (Pad(r), 0) : null);
        }

        public async Task<byte[]?> Register(byte index, byte register)
        {
            if (side is null) return null;
            return (await Exchange(side, [0x10, index, 0x81, register, 0, 0, 0], r =>
                r[1] != index ? null
                : r[2] == 0x8F && r[3] == 0x81 && r[4] == register ? (null, r[5])
                : r[2] == 0x81 && r[3] == register ? (Pad(r), 0) : null)).Data;
        }

        static byte[] Pad(byte[] report) { var data = new byte[16]; report.AsSpan(4).CopyTo(data); return data; }

        async Task<(byte[]? Data, int Error)> Exchange(Stream to, byte[] request, Func<byte[], (byte[]?, int)?> match)
        {
            while (inbox.Reader.TryRead(out _)) { }
            using var cts = new CancellationTokenSource(500);
            try
            {
                await to.WriteAsync(request, cts.Token);
                while (true) if (match(await inbox.Reader.ReadAsync(cts.Token)) is { } answer) return answer;
            }
            catch (OperationCanceledException) { return (null, -1); }
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            await pumps;
            await main.DisposeAsync();
            if (side is not null) await side.DisposeAsync();
            stop.Dispose();
        }
    }
}
