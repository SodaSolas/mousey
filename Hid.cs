using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Mousey;

/// <summary>一个 HID 顶层集合。用途码和报告长度就是用来判断「是不是这一族」的通道特征。</summary>
record HidCollection(string Path, ushort Vid, ushort Pid, ushort UsagePage, ushort Usage, int InputLength, int OutputLength, int FeatureLength, string Product)
{
    /// <summary>同一个接口下的集合这一段相同，用来配对罗技的长短报告通道。</summary>
    public string Interface => Path.IndexOf("&col", StringComparison.OrdinalIgnoreCase) is > 0 and var i ? Path[..i] : Path;
    public bool Bluetooth => Hid.IsBluetooth(Path);
    public string Shape => $"{UsagePage:X4}:{Usage:X4}[{InputLength}/{OutputLength}/{FeatureLength}]";
}

static class Hid
{
    static readonly ConcurrentDictionary<string, HidCollection?> known = new();

    internal static bool IsBluetooth(string path) => path.StartsWith(@"\\?\hid#{", StringComparison.OrdinalIgnoreCase);

    // 索尼和任天堂的手柄走蓝牙时 Windows 不给电量，得自己读
    static bool Wanted(string path) => !IsBluetooth(path) || path.Contains("054c_pid&", StringComparison.OrdinalIgnoreCase) || path.Contains("057e_pid&", StringComparison.OrdinalIgnoreCase);

    public static bool OnBluetooth(ushort vid, ushort pid)
    {
        HidD_GetHidGuid(out var guid);
        return Interfaces(guid).Any(p => IsBluetooth(p) && p.Contains($"{vid:x4}_pid&{pid:x4}", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>所有 USB / 2.4G 的 HID 集合。蓝牙的只要上面那两家，其余的电量由 Windows 给。</summary>
    public static List<HidCollection> All()
    {
        HidD_GetHidGuid(out var guid);
        var paths = Interfaces(guid).Where(Wanted).ToHashSet();
        foreach (var gone in known.Keys.Where(p => !paths.Contains(p))) known.TryRemove(gone, out _);
        return paths.Select(p => known.GetOrAdd(p, Describe)).OfType<HidCollection>().ToList();
    }

    static HidCollection? Describe(string path)
    {
        using var handle = OpenQuery(path);
        var id = new Attributes { Size = Marshal.SizeOf<Attributes>() };
        if (handle.IsInvalid || !HidD_GetAttributes(handle, ref id) || !HidD_GetPreparsedData(handle, out var data)) return null;
        try
        {
            if (HidP_GetCaps(data, out var caps) != 0x00110000) return null;
            var name = new char[127];
            string product = !IsBluetooth(path) && HidD_GetProductString(handle, name, 254) ? new string(name).Split('\0')[0].Trim() : "";
            return new(path, id.Vid, id.Pid, caps.UsagePage, caps.Usage, caps.InputReportByteLength, caps.OutputReportByteLength, caps.FeatureReportByteLength, product);
        }
        finally { HidD_FreePreparsedData(data); }
    }

    // 访问权限给 0：只能查能力和收发特性报告，不跟系统抢键鼠输入
    static SafeFileHandle OpenQuery(string path) => CreateFileW(path, 0, 3, 0, 3, 0, 0);

    public static Stream Open(HidCollection c)
    {
        var handle = CreateFileW(c.Path, 0xC0000000, 3, 0, 3, 0x40000000, 0);
        if (handle.IsInvalid) throw new IOException($"打不开 HID 通道，错误码 {Marshal.GetLastPInvokeError()}");
        return new FileStream(handle, FileAccess.ReadWrite, 0, isAsync: true);
    }

    /// <summary>写一条输出报告，在限定时间内等到第一条能被 parse 认出的输入报告。</summary>
    public static Task<T?> Ask<T>(Stream device, byte[] request, int timeoutMs, Func<byte[], T?> parse) where T : struct =>
        Exchange(device, request, request.Length, timeoutMs, b => b.Length == request.Length ? parse(b) : null);

    /// <summary>同上，但收发长度可以不同；request 为 null 时只听不写。</summary>
    public static async Task<T?> Exchange<T>(Stream device, byte[]? request, int replyLength, int timeoutMs, Func<byte[], T?> parse) where T : struct
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            if (request is not null) await device.WriteAsync(request, cts.Token);
            while (true)
            {
                var buffer = new byte[replyLength];
                int read = await device.ReadAsync(buffer, cts.Token);
                if (read > 0 && parse(buffer[..read]) is { } value) return value;
            }
        }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>特性报告通道：Set 写一份，Get 读一份（首字节是报告号）。</summary>
    public sealed class FeaturePipe(HidCollection c) : IFeaturePipe, IDisposable
    {
        readonly SafeFileHandle handle = OpenQuery(c.Path);
        public bool Set(byte[] report) => !handle.IsInvalid && HidD_SetFeature(handle, report, report.Length);
        public bool Get(byte[] report) => !handle.IsInvalid && HidD_GetFeature(handle, report, report.Length);
        public void Dispose() => handle.Dispose();
    }

    static string[] Interfaces(Guid guid)
    {
        if (CM_Get_Device_Interface_List_SizeW(out uint length, ref guid, null, 0) != 0 || length < 2) return [];
        var buffer = new char[length];
        return CM_Get_Device_Interface_ListW(ref guid, null, buffer, length, 0) != 0 ? []
            : new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Attributes { public int Size; public ushort Vid, Pid, Version; }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct HidCaps
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        public fixed ushort Reserved[27];
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle handle, ref Attributes attributes);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(SafeFileHandle handle, [Out] char[] text, int bytes);
    [DllImport("hid.dll")] static extern bool HidD_SetFeature(SafeFileHandle handle, byte[] report, int length);
    [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle handle, [In, Out] byte[] report, int length);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(nint data, out HidCaps caps);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid guid, string? id, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? id, [Out] char[] buffer, uint length, uint flags);
}

interface IFeaturePipe { bool Set(byte[] report); bool Get(byte[] report); }
