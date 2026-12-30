using System.Runtime.InteropServices;

namespace Mousey;

/// <summary>手柄。只听它自己发的报告，或者发不改状态的查询。</summary>
static class Gamepad
{
    // 有的手柄只报档位不报百分比。界面上写档位，百分比只用来排序和判断要不要提醒
    static readonly (int Percent, string Name)[] levels = [(5, "空"), (25, "低"), (50, "中"), (75, "高"), (100, "满")];
    internal static Reading Level(int level, bool? charging) => new(levels[level].Percent, charging, levels[level].Name);

    // ---- 索尼 ----

    public static bool IsSony(HidCollection c) => c is { Vid: 0x054C, UsagePage: 1, Usage: 5, Pid: 0x0CE6 or 0x0DF2 or 0x05C4 or 0x09CC or 0x0BA0 };

    public static async Task<List<Found>> ReadSony(IReadOnlyList<HidCollection> channels)
    {
        var c = channels[0];
        await using var device = Hid.Open(c);
        string name = c.Pid switch { 0x0CE6 => "DualSense", 0x0DF2 => "DualSense Edge", _ => "DualShock 4" };
        return await Hid.Exchange(device, null, c.InputLength, 500, b => ParseSony(b, c.Pid, c.Bluetooth)) is { } reading ? [new(0, name, Kind.Gamepad, reading)] : [];
    }

    // 蓝牙刚连上时发的是不带电量的精简报告。读一下校准数据就能切成完整报告，但 DirectInput 游戏从此收不到按键，
    // 要断开重连才恢复，所以不去切；Steam 或支持它的游戏切过之后就读得到
    internal static Reading? ParseSony(byte[] b, ushort pid, bool bluetooth)
    {
        if (pid is 0x0CE6 or 0x0DF2)
        {
            int at = bluetooth ? 54 : 53;
            if (b.Length <= at || b[0] != (bluetooth ? 0x31 : 0x01)) return null;
            int percent = Math.Min((b[at] & 15) * 10 + 5, 100);
            return (b[at] >> 4) switch { 0 => new(percent, false), 1 => new(percent, true), 2 => new(100, true), _ => null };
        }
        int status = bluetooth ? 32 : 30;
        if (b.Length <= status + 1 || b[0] != (bluetooth ? 0x11 : 0x01) || bluetooth && (b[1] & 0x80) == 0) return null;
        if (pid == 0x0BA0 && (b[status + 1] & 4) != 0) return null; // 接收器在，手柄没连
        bool cable = (b[status] & 16) != 0;
        int level = b[status] & 15;
        return cable && level > 11 ? null : new(level < 10 ? level * 10 + 5 : 100, cable);
    }

    // ---- 任天堂，以及切到 Switch 模式的国产手柄 ----

    public static bool IsNintendo(HidCollection c) => c is { Vid: 0x057E, UsagePage: 1, Usage: 4 or 5, Pid: 0x2006 or 0x2007 or 0x2009 };

    public static async Task<List<Found>> ReadNintendo(IReadOnlyList<HidCollection> channels)
    {
        var c = channels[0];
        await using var device = Hid.Open(c);
        string name = c.Pid switch { 0x2006 => "Joy-Con 左", 0x2007 => "Joy-Con 右", _ => "Switch 手柄" };
        return await NintendoExchange(device, c) is { } reading ? [new(0, name, Kind.Gamepad, reading)] : [];
    }

    internal static async Task<Reading?> NintendoExchange(Stream device, HidCollection c)
    {
        // 有游戏在用时它一直在发完整报告，听就够了；USB 上没握过手的不会答话，也只听
        if (await Hid.Exchange(device, null, c.InputLength, 150, ParseNintendo) is { } heard) return heard;
        if (!c.Bluetooth || c.OutputLength < 11) return null;
        var request = new byte[c.OutputLength];
        new byte[] { 0x01, 0, 0, 1, 0x40, 0x40, 0, 1, 0x40, 0x40, 0x02 }.CopyTo(request, 0); // 不震动 + 查设备信息，回话里带电量
        return await Hid.Exchange(device, request, c.InputLength, 500, ParseNintendo);
    }

    internal static Reading? ParseNintendo(byte[] b) =>
        b.Length > 12 && b[0] is 0x21 or 0x30 or 0x31 && b[2] >> 5 <= 4 ? Level(b[2] >> 5, (b[2] & 16) != 0) : null;

    // ---- XInput：Xbox 接收器，以及走 XInput 模式的其他手柄 ----

    /// <summary>系统里存的手柄电量，不跟手柄通信。有线的、自称有线的都没有电量。</summary>
    public static List<Bluetooth.Device> XInput(IReadOnlyList<Bluetooth.Device> bluetooth)
    {
        var result = new List<Bluetooth.Device>();
        for (uint slot = 0; slot < 4; slot++)
        {
            if (XInputGetBatteryInformation(slot, 0, out var battery) != 0) continue;
            var id = XInputGetCapabilitiesEx(1, slot, 0, out var found) == 0 ? found : default;
            if (Describe(slot, battery.Type, battery.Level, id.Vid) is { } pad && !(bluetooth.Any(d => d is { Kind: Kind.Gamepad, Connected: true }) && Hid.OnBluetooth(id.Vid, id.Pid))) result.Add(pad);
        }
        return result;
    }

    internal static Bluetooth.Device? Describe(uint slot, byte type, byte level, ushort vid)
    {
        if (type is not (2 or 3) || level > 3) return null; // 2 干电池，3 充电电池
        string name = vid switch { 0x045E => "Xbox 手柄", 0x20BC => "北通手柄", _ => "手柄" };
        var reading = Level(level, null);
        return new($"xinput{slot}", slot == 0 ? name : $"{name} {slot + 1}", Kind.Gamepad, reading.Percent, true, reading.Level, "XInput");
    }

    [StructLayout(LayoutKind.Sequential)] struct Battery { public byte Type, Level; }
    [StructLayout(LayoutKind.Explicit, Size = 32)] struct Capabilities { [FieldOffset(20)] public ushort Vid; [FieldOffset(22)] public ushort Pid; }
    [DllImport("xinput1_4.dll")] static extern uint XInputGetBatteryInformation(uint slot, byte device, out Battery battery);
    [DllImport("xinput1_4.dll", EntryPoint = "#108")] static extern uint XInputGetCapabilitiesEx(uint reserved, uint slot, uint flags, out Capabilities capabilities); // 没写进文档，SDL 也这么拿厂商号
}
