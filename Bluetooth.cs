using System.Runtime.InteropServices;

namespace Mousey;

/// <summary>读 Windows 自己存的蓝牙设备电量，不跟设备通信。只返回已连接的设备。</summary>
static class Bluetooth
{
    public record Device(string Id, string Name, Kind Kind, int Percent, bool Connected, string? Level = null, string Via = "蓝牙");

    static readonly PropertyKey Battery = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
    static readonly PropertyKey IsConnected = new("83DA6326-97A6-4088-9453-A1923F573B29", 15);
    static readonly PropertyKey Container = new("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C", 2);
    static readonly PropertyKey FriendlyName = new("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);

    public static List<Device> All()
    {
        // 电量挂在免提 / BLE 服务节点上，名字和连接状态在设备节点（…\DEV_xxx）上，靠容器 ID 对起来
        var nodes = new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE", "BTHHFENUM" }.SelectMany(Ids)
            .Select(id => (Id: id, Node: Locate(id))).Where(n => n.Node != 0)
            .Select(n => (n.Id, n.Node, Container: Get(n.Node, Container) is { Length: 16 } b ? new Guid(b) : Guid.Empty))
            .Where(n => n.Container != Guid.Empty).ToList();
        var result = new List<Device>();
        foreach (var group in nodes.GroupBy(n => n.Container))
        {
            var level = group.Select(n => (n.Id, Data: Get(n.Node, Battery))).FirstOrDefault(n => n.Data is { Length: 1 });
            if (level.Data is null || level.Data[0] > 100) continue;
            var root = group.FirstOrDefault(n => n.Id.Contains(@"\DEV_", StringComparison.OrdinalIgnoreCase));
            if (root.Node == 0) root = group.First();
            bool connected = group.Any(n => Get(n.Node, IsConnected) is { Length: 1 } c && c[0] != 0);
            string name = Get(root.Node, FriendlyName) is { } text ? System.Text.Encoding.Unicode.GetString(text).TrimEnd('\0') : "蓝牙设备";
            bool handsFree = group.Any(n => n.Id.Contains("0000111E", StringComparison.OrdinalIgnoreCase));
            result.Add(new(group.Key.ToString(), name, handsFree ? Kind.Headset : Families.GuessKind(name, Kind.Other), level.Data[0], connected));
        }
        return result;
    }

    static string[] Ids(string enumerator)
    {
        const uint flags = 0x1 | 0x100; // 按枚举器过滤，只要在场的
        if (CM_Get_Device_ID_List_SizeW(out uint length, enumerator, flags) != 0 || length < 2) return [];
        var buffer = new char[length];
        return CM_Get_Device_ID_ListW(enumerator, buffer, length, flags) != 0 ? []
            : new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    static uint Locate(string id) => CM_Locate_DevNodeW(out uint node, id, 0) == 0 ? node : 0;

    static byte[]? Get(uint node, PropertyKey key)
    {
        uint size = 0;
        CM_Get_DevNode_PropertyW(node, ref key, out _, null, ref size, 0);
        if (size == 0) return null;
        var data = new byte[size];
        return CM_Get_DevNode_PropertyW(node, ref key, out _, data, ref size, 0) == 0 ? data : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey(string guid, uint id) { public Guid Guid = new(guid); public uint Id = id; }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")]
    static extern int CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, [Out] byte[]? buffer, ref uint size, uint flags);
}
