using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TaskbarBattery;

/// <summary>一个 HID 顶层集合：路径加上报告长度，用来确认是不是要找的那条厂商通道。</summary>
record HidCollection(string Path, ushort Vid, ushort Pid, ushort UsagePage, ushort Usage, int InputLength, int OutputLength);

static partial class Hid
{
    public static List<HidCollection> Find(ushort vid, ushort pid)
    {
        HidD_GetHidGuid(out var guid);
        var result = new List<HidCollection>();
        string wanted = $"vid_{vid:x4}&pid_{pid:x4}";
        foreach (var path in Interfaces(guid))
        {
            if (!path.Contains(wanted, StringComparison.OrdinalIgnoreCase)) continue;
            // 访问权限给 0 只查能力，不会跟键鼠输入抢设备
            using var handle = CreateFileW(path, 0, 3, 0, 3, 0, 0);
            if (handle.IsInvalid || !HidD_GetPreparsedData(handle, out var data)) continue;
            try
            {
                if (HidP_GetCaps(data, out var caps) == 0x00110000)
                    result.Add(new(path, vid, pid, caps.UsagePage, caps.Usage, caps.InputReportByteLength, caps.OutputReportByteLength));
            }
            finally { HidD_FreePreparsedData(data); }
        }
        return result;
    }

    /// <summary>发一条输出报告，在限定时间内等到第一条能被 parse 认出的输入报告。</summary>
    public static async Task<T?> Ask<T>(FileStream device, byte[] request, int replyLength, int timeoutMs, Func<byte[], T?> parse) where T : struct
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await device.WriteAsync(request, cts.Token);
            while (true)
            {
                var buffer = new byte[replyLength];
                int read = await device.ReadAsync(buffer, cts.Token);
                if (read == replyLength && parse(buffer) is { } value) return value;
            }
        }
        catch (OperationCanceledException) { return null; }
    }

    public static FileStream Open(HidCollection c)
    {
        var handle = CreateFileW(c.Path, 0xC0000000, 3, 0, 3, 0x40000000, 0);
        if (handle.IsInvalid) throw new IOException($"打不开 HID 通道，错误码 {Marshal.GetLastPInvokeError()}");
        return new FileStream(handle, FileAccess.ReadWrite, 0, isAsync: true);
    }

    static string[] Interfaces(Guid guid)
    {
        if (CM_Get_Device_Interface_List_SizeW(out uint length, ref guid, null, 0) != 0 || length < 2) return [];
        var buffer = new char[length];
        return CM_Get_Device_Interface_ListW(ref guid, null, buffer, length, 0) != 0 ? []
            : new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct HidCaps
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        public fixed ushort Reserved[27];
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(nint data, out HidCaps caps);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid guid, string? id, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? id, [Out] char[] buffer, uint length, uint flags);
}
