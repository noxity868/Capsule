using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DynamicIsland.Services;

public sealed record GpuReading(string Name, int Utilization, int Temperature, ulong MemUsed, ulong MemTotal, string Source);

/// <summary>GPU load & temperature: NVIDIA NVML first, then vendor-neutral Windows PDH GPU Engine counters (Intel/AMD/NVIDIA).</summary>
internal static class GpuMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization { public uint Gpu; public uint Memory; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory { public ulong Total; public ulong Free; public ulong Used; }

    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")] private static extern int NvmlInit();
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] private static extern int NvmlHandle(uint index, out IntPtr device);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetName")] private static extern int NvmlName(IntPtr device, byte[] name, uint length);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates")] private static extern int NvmlUtil(IntPtr device, out NvmlUtilization util);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")] private static extern int NvmlTemp(IntPtr device, int sensor, out uint temp);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo")] private static extern int NvmlMem(IntPtr device, out NvmlMemory mem);

    // Vendor-neutral Windows PDH GPU Engine counter (GPU Engine(*engtype_3D)Utilization Percentage)
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_MORE_DATA = 0x800007D2;

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE { public uint CStatus; public double DoubleValue; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM { public IntPtr SzName; public PDH_FMT_COUNTERVALUE FmtValue; }

    [DllImport("pdh.dll")] private static extern uint PdhOpenQueryW(IntPtr src, IntPtr userData, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufSize, ref uint itemCount, IntPtr buf);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    private static readonly object Gate = new();
    private static int _nvmlState; // 0 unknown, 1 ready, -1 unavailable
    private static IntPtr _device;
    private static string _name = "";

    private static int _pdhState; // 0 unknown, 1 ready, -1 unavailable
    private static IntPtr _pdhQuery, _pdhCounter;
    private static string _pdhGpuName = "GPU";
    private static DateTime _pdhLastRead = DateTime.MinValue;
    private static GpuReading? _pdhCached;

    public static string LastError { get; private set; } = "";

    private static bool EnsureNvml()
    {
        if (_nvmlState != 0) return _nvmlState == 1;
        try
        {
            int rc = NvmlInit();
            if (rc == 0 && NvmlHandle(0, out _device) == 0)
            {
                var buf = new byte[96];
                if (NvmlName(_device, buf, (uint)buf.Length) == 0)
                {
                    int len = Array.IndexOf(buf, (byte)0);
                    _name = Encoding.UTF8.GetString(buf, 0, len < 0 ? buf.Length : len);
                }
                _nvmlState = 1;
                return true;
            }
            LastError = "nvmlInit rc=" + rc;
        }
        catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; }
        _nvmlState = -1;
        return false;
    }

    private static bool EnsurePdh()
    {
        if (_pdhState != 0) return _pdhState == 1;
        try
        {
            _pdhGpuName = ReadPrimaryAdapterName();
            if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out _pdhQuery) == 0 &&
                PdhAddEnglishCounterW(_pdhQuery, @"GPU Engine(*engtype_3D)Utilization Percentage", IntPtr.Zero, out _pdhCounter) == 0)
            {
                PdhCollectQueryData(_pdhQuery);
                _pdhState = 1;
                return true;
            }
            if (_pdhQuery != IntPtr.Zero) { PdhCloseQuery(_pdhQuery); _pdhQuery = IntPtr.Zero; }
        }
        catch (Exception ex) { LastError = ex.Message; }
        _pdhState = -1;
        return false;
    }

    private static string ReadPrimaryAdapterName()
    {
        try
        {
            for (uint i = 0; i < 8; i++)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevicesW(null, i, ref dd, 0)) break;
                if ((dd.StateFlags & 4) != 0 && !string.IsNullOrWhiteSpace(dd.DeviceString)) // DISPLAY_DEVICE_PRIMARY_DEVICE
                    return dd.DeviceString.Trim();
            }
        }
        catch { }
        return "GPU";
    }

    private static GpuReading? ReadPdh()
    {
        if (!EnsurePdh()) return null;
        if ((DateTime.UtcNow - _pdhLastRead).TotalSeconds < 1.8 && _pdhCached is not null)
            return _pdhCached;
        try
        {
            if (PdhCollectQueryData(_pdhQuery) != 0) return _pdhCached;
            uint bufSize = 0, itemCount = 0;
            uint status = PdhGetFormattedCounterArrayW(_pdhCounter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, IntPtr.Zero);
            if (status != PDH_MORE_DATA || bufSize == 0)
            {
                _pdhLastRead = DateTime.UtcNow;
                return _pdhCached ??= new GpuReading(_pdhGpuName, 0, -1, 0, 0, "pdh");
            }

            IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
            try
            {
                status = PdhGetFormattedCounterArrayW(_pdhCounter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, buf);
                if (status != 0) return _pdhCached;
                double sum = 0;
                int itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
                for (int i = 0; i < itemCount; i++)
                {
                    var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(IntPtr.Add(buf, i * itemSize));
                    if (item.FmtValue.CStatus == 0 && !double.IsNaN(item.FmtValue.DoubleValue) && item.FmtValue.DoubleValue > 0)
                        sum += item.FmtValue.DoubleValue;
                }
                int util = (int)Math.Clamp(Math.Round(sum), 0, 100);
                _pdhLastRead = DateTime.UtcNow;
                return _pdhCached = new GpuReading(_pdhGpuName, util, -1, 0, 0, "pdh");
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return _pdhCached; }
    }

    /// <summary>Latest reading, or null when no GPU telemetry exists. Safe to call from a background thread.</summary>
    public static GpuReading? Read()
    {
        lock (Gate)
        {
            if (EnsureNvml())
            {
                try
                {
                    int util = NvmlUtil(_device, out var u) == 0 ? (int)u.Gpu : -1;
                    int temp = NvmlTemp(_device, 0, out var t) == 0 ? (int)t : -1;
                    ulong used = 0, total = 0;
                    if (NvmlMem(_device, out var m) == 0) { used = m.Used; total = m.Total; }
                    if (util >= 0 || temp >= 0) return new GpuReading(_name, util, temp, used, total, "nvml");
                }
                catch (Exception ex) { LastError = ex.Message; _nvmlState = -1; }
            }
            return ReadPdh();
        }
    }

    public static System.Windows.Media.Color TempColor(int temp) => temp switch
    {
        < 0 => System.Windows.Media.Color.FromRgb(0x30, 0xD1, 0x58),
        < 65 => System.Windows.Media.Color.FromRgb(0x30, 0xD1, 0x58),
        <= 80 => System.Windows.Media.Color.FromRgb(0xFF, 0xB0, 0x2E),
        _ => System.Windows.Media.Color.FromRgb(0xFF, 0x45, 0x3A),
    };
}
