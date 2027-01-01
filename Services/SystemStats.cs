using System.Runtime.InteropServices;

namespace DynamicIsland.Services;

internal record struct MemoryInfo(double UsedGb, double TotalGb, int Percent);
internal record struct PowerInfo(bool HasBattery, bool OnAc, bool Charging, int Percent);

internal sealed class SystemStats
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    private long _idle, _total;

    /// <summary>Load across all cores since the previous call. Kernel time already includes idle.</summary>
    public int Cpu()
    {
        try
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
            long total = kernel + user, dTotal = total - _total, dIdle = idle - _idle;
            bool first = _total == 0;
            _total = total; _idle = idle;
            if (first || dTotal <= 0) return 0;
            return (int)Math.Clamp(Math.Round(100.0 * (dTotal - dIdle) / dTotal), 0, 100);
        }
        catch { return 0; }
    }

    public MemoryInfo Memory()
    {
        try
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref m)) return default;
            const double gb = 1024d * 1024 * 1024;
            return new MemoryInfo((m.ullTotalPhys - m.ullAvailPhys) / gb, m.ullTotalPhys / gb, (int)m.dwMemoryLoad);
        }
        catch { return default; }
    }

    public PowerInfo Power()
    {
        try
        {
            if (!GetSystemPowerStatus(out var p)) return new PowerInfo(false, true, false, 0);
            bool has = (p.BatteryFlag & 128) == 0 && p.BatteryFlag != 255 && p.BatteryLifePercent <= 100;
            return new PowerInfo(has, p.ACLineStatus == 1, has && (p.BatteryFlag & 8) != 0, has ? p.BatteryLifePercent : 0);
        }
        catch { return new PowerInfo(false, true, false, 0); }
    }
}
