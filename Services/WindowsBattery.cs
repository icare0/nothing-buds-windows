// Battery level Windows itself reads from the buds (hands-free profile), available
// without the Nothing control channel, e.g. while the phone holds it.
// One combined value (Windows reports the lowest bud), no left/right/case split.

using System.Runtime.InteropServices;

namespace NothingBuds.Services;

public static class WindowsBattery
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey { public Guid FmtId; public uint Pid; }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out int len, string? filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string? filter, char[] buffer, int len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DevPropKey key, out uint type,
        byte[] buffer, ref int size, uint flags);

    private const uint FilterEnumerator = 0x1, FilterPresent = 0x100;
    // DEVPKEY_Bluetooth_Battery (as shown in Settings > Bluetooth & devices)
    private static readonly Guid BatteryFmt = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5");

    /// <summary>Battery % Windows reports for the device with this MAC, or null if unknown.</summary>
    public static int? Read(string mac)
    {
        try
        {
            string hex = mac.Replace(":", "").Replace("-", "").ToUpperInvariant();
            const uint flags = FilterEnumerator | FilterPresent;
            if (CM_Get_Device_ID_List_SizeW(out int len, "BTHENUM", flags) != 0 || len <= 1) return null;
            var buf = new char[len];
            if (CM_Get_Device_ID_ListW("BTHENUM", buf, len, flags) != 0) return null;
            foreach (string id in new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!id.ToUpperInvariant().Contains(hex)) continue;
                if (CM_Locate_DevNodeW(out uint node, id, 0) != 0) continue;
                var key = new DevPropKey { FmtId = BatteryFmt, Pid = 2 };
                var value = new byte[8];
                int size = value.Length;
                if (CM_Get_DevNode_PropertyW(node, ref key, out _, value, ref size, 0) == 0 && size >= 1
                    && value[0] <= 100)
                    return value[0];
            }
        }
        catch { }
        return null;
    }
}
