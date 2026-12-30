using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Mousey;

enum Kind { Keyboard, Mouse, Headset, Gamepad, Other }

/// <summary>一次成功读数。Charging 为 null 表示设备没说清楚；Level 是只报档位的设备的档位名。</summary>
readonly record struct Reading(int Percent, bool? Charging, string? Level = null);

/// <summary>某个接收器下面答了话的一台设备。Slot 区分同一接收器上的多台。</summary>
record Found(int Slot, string Name, Kind Kind, Reading Reading);

/// <summary>一族共用同一套电量协议的设备。Match 只看通道特征；对不上就一个字节都不发。
/// PerDevice = 没有共用的接收器，每个通道就是一台设备，拔掉就没了。</summary>
record Family(string Name, Func<HidCollection, bool> Match, Func<IReadOnlyList<HidCollection>, Task<List<Found>>> Read, bool PerDevice = false);

/// <summary>协议事实来源见 README。所有请求都是只读查询，回包过不了校验就当没读到。</summary>
static class Families
{
    public static readonly Family[] All =
    [
        new("Compx", c => c is { UsagePage: 0xFF02, Usage: 2, InputLength: 17, OutputLength: 17 }, c => Single(c, Kind.Mouse, ReadCompx)),
        new("BY", c => c is { UsagePage: 0xFF02, Usage: 2, InputLength: 20, OutputLength: 20 }, c => Single(c, Kind.Keyboard, ReadBy)),
        new("罗技 HID++", Hidpp.Match, Hidpp.Read),
        new("雷蛇", c => c is { Vid: 0x1532, FeatureLength: 91 }, ReadRazer),
        new("Evision", c => c is { UsagePage: 0xFF1C, Usage: 0x92, InputLength: 64, OutputLength: 64 }, c => Single(c, Kind.Keyboard, d => ReadEvision(d, c[0].Vid == 0x320F))),
        new("LAMZU", c => c is { Vid: 0x37B0 or 0x373E, UsagePage: 0xFFFF, Usage: 0, FeatureLength: 65 }, ReadLamzu),
        // 只认 20BC。手柄一关机，接收器就换成 20DD 报到，通道一模一样，但那也是它刷固件用的身份，绝不能写
        new("北通", c => c is { Vid: 0x20BC, Pid: >= 0x518A and <= 0x518D, UsagePage: 0x00FF, Usage: 3, InputLength: 64, OutputLength: 64 }, c => Single(c, Kind.Gamepad, ReadBetop)),
        new("盖世小鸡", IsGameSir, c => Single(c, Kind.Gamepad, ReadGameSir)),
        new("索尼手柄", Gamepad.IsSony, Gamepad.ReadSony, true),
        new("任天堂手柄", Gamepad.IsNintendo, Gamepad.ReadNintendo, true),
    ];

    // ---- 一个接收器一台设备、走输入输出报告的 ----

    static async Task<List<Found>> Single(IReadOnlyList<HidCollection> channels, Kind usual, Func<Stream, Task<Reading?>> read)
    {
        foreach (var c in channels)
        {
            await using var device = Hid.Open(c);
            if (await read(device) is { } reading) return [Name(c, usual, reading)];
        }
        return [];
    }

    internal static async Task<Reading?> ReadBy(Stream device)
    {
        var request = new byte[20];
        (request[0], request[1], request[2]) = (0x13, 0x4A, 0x01);
        request[19] = Sum(request);
        for (int i = 0; i < 3; i++)
            if (await Hid.Ask(device, request, 400, ParseBy) is { } reading) return reading;
        return null;
    }

    // 13 4A 01 00 xx <电量> <高 4 位 = 充电> .. <前 19 字节之和>；0 是接收器在替关机的键盘回话
    static Reading? ParseBy(byte[] b) =>
        b[0] == 0x13 && b[1] == 0x4A && b[2] == 0x01 && b[3] == 0 && b[19] == Sum(b.AsSpan(0, 19)) && b[5] is > 0 and <= 100
            ? new Reading(b[5], (b[6] >> 4) switch { 0 => false, 1 => true, _ => null }) : null;

    internal static async Task<Reading?> ReadCompx(Stream device)
    {
        // 先问 03（在不在线）。明确说不在线就不往下问；有的型号不答 03，照样问 04（电量）
        bool? online = await Hid.Ask<bool>(device, CompxRequest(0x03), 400, b => CompxOk(b, 0x03) ? b[6] == 1 : null);
        return online == false ? null : await Hid.Ask(device, CompxRequest(0x04), 600, ParseCompx);
    }

    static Reading? ParseCompx(byte[] b) =>
        CompxOk(b, 0x04) && b[6] is > 0 and <= 100 ? new Reading(b[6], b[7] switch { 0 => false, 1 or 2 => true, _ => null }) : null;

    static byte[] CompxRequest(byte command)
    {
        var request = new byte[17];
        (request[0], request[1]) = (0x08, command);
        request[16] = (byte)(0x55 - Sum(request));
        return request;
    }

    // 整帧 17 字节加起来必须是 0x55
    static bool CompxOk(byte[] b, byte command) => b[0] == 0x08 && b[1] == command && Sum(b) == 0x55;

    /// <summary>atk = 320F 的键盘（ATK、VGN、VXE 等），先用 ATK 驱动的问法，不答再用 VGN 的。它们答得慢，多等一会儿。</summary>
    internal static async Task<Reading?> ReadEvision(Stream device, bool atk = false)
    {
        var request = new byte[64];
        (request[0], request[3], request[4]) = (0x04, 0x1A, 0x06);
        var first = (byte[])request.Clone();
        if (atk) (first[1], first[4]) = (0x01, 0);
        return await Hid.Ask(device, first, atk ? 1000 : 500, ParseEvision) ?? await Hid.Ask(device, request, atk ? 1500 : 500, ParseEvision);
    }

    // 04 xx xx 1A .. <电量> <充电>；0 和 FF 是接收器在替睡着的设备回话
    static Reading? ParseEvision(byte[] b) =>
        b[0] == 0x04 && b[3] == 0x1A && b[8] is > 0 and <= 100 ? new Reading(b[8], b[9] switch { 0 => false, 1 or 2 => true, _ => null }) : null;

    internal static async Task<Reading?> ReadBetop(Stream device)
    {
        var request = new byte[64];
        (request[0], request[1]) = (0x02, 0x15);
        for (int i = 0; i < 2; i++)
            if (await Hid.Ask(device, request, 500, ParseBetop) is { } reading) return reading;
        return null;
    }

    // 02 15 <电量> xx <低 4 位 = 充电>
    static Reading? ParseBetop(byte[] b) =>
        b[0] == 0x02 && b[1] == 0x15 && b[2] is > 0 and <= 100 ? new Reading(b[2], (b[4] & 15) switch { 0 => false, 1 => true, _ => null }) : null;

    // 风行者 2 和 G7 Pro 8K 各版本。0575 是风行者 2 插线，也是好几款没连上手柄的空接收器，名字里有 Cyclone 才算
    static bool IsGameSir(HidCollection c) => c is { Vid: 0x3537, UsagePage: 0xFFF0, Usage: 0x40, InputLength: 64, OutputLength: 64 }
        && (c.Pid is 0x100B or 0x10B7 or 0x10B9 or >= 0x10C5 and <= 0x10CE or 0x10FD or 0x10FE || c.Pid == 0x0575 && c.Product.Contains("cyclone", StringComparison.OrdinalIgnoreCase));

    internal static async Task<Reading?> ReadGameSir(Stream device)
    {
        // 读当前配置，官方软件打开时也发这条；手柄随后会报一次状态，里面带电量
        var request = new byte[64];
        (request[0], request[1]) = (0x0F, 0x0B);
        for (int i = 0; i < 2; i++)
            if (await Hid.Ask(device, request, 600, ParseGameSir) is { } reading) return reading;
        return null;
    }

    // 12 .. [35] 最低位 = 充电 [36] 电量；刚开始会先来几帧全 0 的
    static Reading? ParseGameSir(byte[] b) => b[0] == 0x12 && b[36] is > 0 and <= 100 ? new Reading(b[36], (b[35] & 1) != 0) : null;

    static byte Sum(ReadOnlySpan<byte> bytes)
    {
        int sum = 0;
        foreach (byte b in bytes) sum += b;
        return (byte)sum;
    }

    // ---- 雷蛇：90 字节特性报告 ----

    // 事务号因型号而异，挨个试，试对的记下来
    static readonly byte[] razerIds = [0x1F, 0x3F, 0xFF, 0x9F, 0x08];
    static readonly ConcurrentDictionary<ushort, byte> razerWorking = new();

    static async Task<List<Found>> ReadRazer(IReadOnlyList<HidCollection> channels)
    {
        foreach (var c in channels)
        {
            using var pipe = new Hid.FeaturePipe(c);
            if (await RazerExchange(pipe, c.Pid) is { } reading) return [Name(c, Kind.Mouse, reading)];
        }
        return [];
    }

    internal static async Task<Reading?> RazerExchange(IFeaturePipe pipe, ushort pid)
    {
        foreach (byte id in razerWorking.TryGetValue(pid, out byte worked) ? [worked] : razerIds)
        {
            // 0 分不清是真没电还是没读到，不报
            if (await RazerQuery(pipe, id, 0x80) is not (> 0 and var level)) continue;
            razerWorking[pid] = id;
            return new(Math.Max(1, (int)Math.Round(level * 100 / 255.0)), await RazerQuery(pipe, id, 0x84) is { } charging ? charging != 0 : null);
        }
        return null;
    }

    static async Task<int?> RazerQuery(IFeaturePipe pipe, byte id, byte command)
    {
        // [报告号 0] 状态 事务号 剩余x2 协议 长度 类别 命令 参数x80 异或校验 保留
        var request = new byte[91];
        (request[2], request[6], request[7], request[8]) = (id, 0x02, 0x07, command);
        request[89] = Xor(request);
        if (!pipe.Set(request)) return null;
        for (int i = 0; i < 6; i++)
        {
            await Task.Delay(40);
            var reply = new byte[91];
            if (!pipe.Get(reply)) return null;
            if (reply[1] is 0 or 1) continue; // 还没处理完
            return reply[1] == 2 && reply[2] == id && reply[7] == 0x07 && reply[8] == command && reply[89] == Xor(reply) ? reply[10] : null;
        }
        return null;
    }

    static byte Xor(byte[] report)
    {
        byte x = 0;
        for (int i = 3; i < 89; i++) x ^= report[i];
        return x;
    }

    // ---- LAMZU：64 字节特性报告 ----

    static async Task<List<Found>> ReadLamzu(IReadOnlyList<HidCollection> channels)
    {
        foreach (var c in channels)
        {
            using var pipe = new Hid.FeaturePipe(c);
            if (await LamzuExchange(pipe) is { } reading) return [Name(c, Kind.Mouse, reading)];
        }
        return [];
    }

    internal static async Task<Reading?> LamzuExchange(IFeaturePipe pipe)
    {
        // [报告号 0] 状态 保留 对象（2 = 鼠标） 长度 页 命令 充电 电量
        var request = new byte[65];
        (request[3], request[4], request[6]) = (0x02, 0x02, 0x83);
        if (!pipe.Set(request)) return null;
        for (int i = 0; i < 6; i++)
        {
            await Task.Delay(50);
            var b = new byte[65];
            if (!pipe.Get(b)) return null;
            if (b[1] is 0 or 0xA0 or 0xA3) continue; // 还没处理完
            return b[1] == 0xA1 && b[3] == 0x02 && b[5] == 0 && b[6] == 0x83 && b[8] is > 0 and <= 100
                ? new(b[8], b[7] switch { 0 => false, 1 or 2 => true, _ => null }) : null;
        }
        return null;
    }

    // ---- 名字 ----

    static readonly Dictionary<(ushort, ushort), string> names = new() { [(0x258A, 0x024F)] = "VGN V98 Pro V3", [(0x260D, 0x1175)] = "达尔优 A950 Air", [(0x260D, 0x1262)] = "达尔优 A950 Air",
        [(0x20BC, 0x518A)] = "北通鲲鹏 70", [(0x20BC, 0x518B)] = "北通鲲鹏 70", [(0x20BC, 0x518C)] = "北通鲲鹏 70", [(0x20BC, 0x518D)] = "北通鲲鹏 70",
        [(0x3537, 0x0575)] = "盖世小鸡风行者 2", [(0x3537, 0x100B)] = "盖世小鸡风行者 2" };

    static Found Name(HidCollection c, Kind usual, Reading reading)
    {
        var kind = GuessKind(c.Product, usual);
        return new(0, names.TryGetValue((c.Vid, c.Pid), out var name) ? name : CleanName(c.Product, kind), kind, reading);
    }

    internal static Kind GuessKind(string product, Kind usual) =>
        Regex.IsMatch(product, "keyboard|键盘|BlackWidow|DeathStalker|Huntsman|Pro Type|Joro", RegexOptions.IgnoreCase) ? Kind.Keyboard
        : Regex.IsMatch(product, "headset|headphone|耳机|BlackShark|Barracuda|Kraken|Nari|Hammerhead", RegexOptions.IgnoreCase) ? Kind.Headset
        : Regex.IsMatch(product, "gamepad|controller|joy-?con|dualsense|dualshock|手柄", RegexOptions.IgnoreCase) ? Kind.Gamepad
        : Regex.IsMatch(product, "mouse|鼠标", RegexOptions.IgnoreCase) ? Kind.Mouse : usual;

    /// <summary>接收器报的名字去掉「2.4G Dongle」这类词；去完没剩什么就用类别名。</summary>
    internal static string CleanName(string product, Kind kind)
    {
        string name = Regex.Replace(product, @"\b(2\.4\s*G(Hz)?|wireless|dongle|receiver|usb|\d+K|mechanical keyboard)\b", " ", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\s+", " ").Trim(' ', '-', '_');
        return name.Length > 1 && !Regex.IsMatch(name, "^(gaming )?(mouse|keyboard|device)$", RegexOptions.IgnoreCase) ? name
            : kind switch { Kind.Keyboard => "无线键盘", Kind.Mouse => "无线鼠标", Kind.Headset => "无线耳机", Kind.Gamepad => "无线手柄", _ => "无线设备" };
    }
}
