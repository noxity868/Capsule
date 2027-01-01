using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DynamicIsland.Services;

public sealed record BtDevice(string Name, int Percent)
{
    public string PercentText => Percent + "%";
    public double Fraction => Percent / 100.0;
}

/// <summary>Reads the battery level Windows stores on Bluetooth PnP nodes. Best effort: many devices report none.</summary>
internal static class BluetoothBattery
{
    [StructLayout(LayoutKind.Sequential)] private struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct DEVPROPKEY { public Guid fmtid; public uint pid; }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string? enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll")] private static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type, byte[] buffer, int size, out int required, uint flags);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    private static readonly DEVPROPKEY BatteryKey = new() { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };
    private static readonly DEVPROPKEY NameKey = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
    private static readonly DEVPROPKEY ConnectedKey = new() { fmtid = new Guid("83da6326-97a6-4088-9453-a1923f573b29"), pid = 15 };
    private static readonly Regex Mac = new(@"(?:DEV_|_|&)([0-9A-F]{12})(?![0-9A-F])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<BtDevice> Read()
    {
        var names = new Dictionary<string, string>();
        var levels = new Dictionary<string, (int Level, string Name)>();
        var offline = new HashSet<string>();
        try
        {
            foreach (var enumerator in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" }) Scan(enumerator, names, levels, offline);
        }
        catch (Exception ex) { Core.Storage.Log(ex); }

        return levels.Where(p => !offline.Contains(p.Key))
            .Select(p => new BtDevice(names.TryGetValue(p.Key, out var n) ? n : p.Value.Name, p.Value.Level))
            .Take(2).ToList(); // the Home card has room for two
    }

    private static void Scan(string enumerator, Dictionary<string, string> names, Dictionary<string, (int, string)> levels, HashSet<string> offline)
    {
        const uint DIGCF_PRESENT = 2, DIGCF_ALLCLASSES = 4;
        var set = SetupDiGetClassDevsW(IntPtr.Zero, enumerator, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (set == new IntPtr(-1)) return;
        try
        {
            var data = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
            for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var id = new StringBuilder(512);
                if (!SetupDiGetDeviceInstanceIdW(set, ref data, id, id.Capacity, out _)) continue;
                var text = id.ToString();
                var matches = Mac.Matches(text);
                if (matches.Count == 0) continue;
                var mac = matches[^1].Groups[1].Value.ToUpperInvariant();
                if (mac == "000000000000") continue;

                var name = Property(set, ref data, NameKey) is { } n ? Encoding.Unicode.GetString(n).TrimEnd('\0') : "Bluetooth";
                bool isDeviceNode = text.Contains(@"\DEV_", StringComparison.OrdinalIgnoreCase);
                if (isDeviceNode) names[mac] = name;
                if (isDeviceNode && Property(set, ref data, ConnectedKey) is { Length: > 0 } c && c[0] == 0) offline.Add(mac);
                if (Property(set, ref data, BatteryKey) is { Length: > 0 } b && b[0] <= 100) levels[mac] = (b[0], name);
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    private static byte[]? Property(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        var buffer = new byte[1024];
        return SetupDiGetDevicePropertyW(set, ref data, ref key, out _, buffer, buffer.Length, out var size, 0) ? buffer[..size] : null;
    }
}
