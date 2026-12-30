namespace TaskbarBattery;

enum Kind { Keyboard, Mouse, Headset, Other }

/// <summary>一次成功读数。Charging 为 null 表示设备没说清楚。</summary>
readonly record struct Reading(int Percent, bool? Charging);

/// <summary>一种 2.4G 接收器：靠 VID/PID 加 FF02:0002 集合的报告长度认，长度对不上就一个字节都不发。</summary>
record Receiver(ushort Vid, ushort Pid, string Name, Kind Kind, int ReportLength, Func<FileStream, Task<Reading?>> Read);

static class Receivers
{
    // 协议事实来源见 README。加新型号：协议相同就在这里加一行。
    public static readonly Receiver[] All =
    [
        new(0x258A, 0x024F, "VGN V98 Pro V3", Kind.Keyboard, 20, ReadVgn),
        new(0x258A, 0x027F, "VGN V98 Pro V3", Kind.Keyboard, 20, ReadVgn),
        new(0x260D, 0x1175, "达尔优鼠标", Kind.Mouse, 17, ReadDareu),
    ];

    /// <summary>接收器没插返回 found=false；插着但设备睡了 / 关了返回 found=true、reading=null。</summary>
    public static async Task<(bool Found, Reading? Reading)> Poll(Receiver r)
    {
        var channel = Hid.Find(r.Vid, r.Pid).FirstOrDefault(c =>
            c is { UsagePage: 0xFF02, Usage: 2 } && c.InputLength == r.ReportLength && c.OutputLength == r.ReportLength);
        if (channel is null) return (false, null);
        try
        {
            await using var device = Hid.Open(channel);
            return (true, await r.Read(device));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (true, null); }
    }

    static async Task<Reading?> ReadVgn(FileStream device)
    {
        var request = new byte[20];
        (request[0], request[1], request[2]) = (0x13, 0x4A, 0x01);
        request[19] = Sum(request);
        for (int i = 0; i < 3; i++)
            if (await Hid.Ask(device, request, 20, 400, ParseVgn) is { } reading) return reading;
        return null;
    }

    // 13 4A 01 00 xx <电量> <高 4 位 = 充电> .. <前 19 字节之和>；0 是接收器在替关机的键盘回话
    internal static Reading? ParseVgn(byte[] b) =>
        b[0] == 0x13 && b[1] == 0x4A && b[2] == 0x01 && b[3] == 0 && b[19] == Sum(b.AsSpan(0, 19)) && b[5] is > 0 and <= 100
            ? new Reading(b[5], (b[6] >> 4) switch { 0 => false, 1 => true, _ => null }) : null;

    static async Task<Reading?> ReadDareu(FileStream device)
    {
        // 先问 03（鼠标在不在线），在线才问 04（电量）
        bool? online = await Hid.Ask<bool>(device, DareuRequest(0x03), 17, 600, b => DareuOk(b, 0x03) ? b[6] == 1 : null);
        return online == true ? await Hid.Ask(device, DareuRequest(0x04), 17, 600, ParseDareu) : null;
    }

    internal static Reading? ParseDareu(byte[] b) =>
        DareuOk(b, 0x04) && b[6] <= 100 ? new Reading(b[6], b[7] switch { 0 => false, 1 or 2 => true, _ => null }) : null;

    static byte[] DareuRequest(byte command)
    {
        var request = new byte[17];
        (request[0], request[1]) = (0x08, command);
        request[16] = (byte)(0x55 - Sum(request));
        return request;
    }

    // 整帧 17 字节加起来必须是 0x55
    static bool DareuOk(byte[] b, byte command) => b[0] == 0x08 && b[1] == command && Sum(b) == 0x55;

    static byte Sum(ReadOnlySpan<byte> bytes)
    {
        int sum = 0;
        foreach (byte b in bytes) sum += b;
        return (byte)sum;
    }
}
