using DynamicIsland.Core;

namespace DynamicIsland.Services;

public sealed class TelemetryPoint
{
    public long UnixSec { get; set; }
    public int? CpuLoad { get; set; }
    public int? GpuLoad { get; set; }
    public int? GpuTemp { get; set; }
}

/// <summary>
/// v3.6.0: Lightweight 60-minute ring buffer for GPU temperature, GPU load, and CPU load.
/// Samples every 15 seconds (max 240 points), bounded local storage in telemetry_60m.json.
/// CPU temperature is intentionally omitted because Windows has no reliable unprivileged/driverless API for it.
/// </summary>
internal sealed class TelemetryHistory
{
    public const int WindowSeconds = 3600;
    public const int SampleIntervalSeconds = 15;
    private const int MaxPoints = 260;
    private const string FileName = "telemetry_60m.json";

    private readonly List<TelemetryPoint> _points = new();
    private long _lastSampleUnix;
    private long _lastSaveUnix;

    public IReadOnlyList<TelemetryPoint> Points => _points;

    public void Load()
    {
        var loaded = Storage.Load<List<TelemetryPoint>>(FileName);
        long cutoff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - WindowSeconds;
        _points.Clear();
        foreach (var p in loaded.Where(p => p.UnixSec >= cutoff).OrderBy(p => p.UnixSec).TakeLast(MaxPoints))
            _points.Add(p);
        if (_points.Count > 0) _lastSampleUnix = _points[^1].UnixSec;
    }

    public void Save()
    {
        Prune(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Storage.Save(FileName, _points);
        _lastSaveUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    /// <summary>Records a sample if at least SampleIntervalSeconds have passed. Returns true if a point was added.</summary>
    public bool MaybeSample(int? cpuLoad, int? gpuLoad, int? gpuTemp)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (now - _lastSampleUnix < SampleIntervalSeconds) return false;
        _lastSampleUnix = now;
        _points.Add(new TelemetryPoint
        {
            UnixSec = now,
            CpuLoad = cpuLoad is >= 0 and <= 100 ? cpuLoad : null,
            GpuLoad = gpuLoad is >= 0 and <= 100 ? gpuLoad : null,
            GpuTemp = gpuTemp is >= 0 and <= 120 ? gpuTemp : null,
        });
        Prune(now);
        if (now - _lastSaveUnix >= 120) Save();
        return true;
    }

    public void ReplaceForPreview(IEnumerable<TelemetryPoint> points)
    {
        _points.Clear();
        _points.AddRange(points.OrderBy(p => p.UnixSec).TakeLast(MaxPoints));
    }

    private void Prune(long nowUnix)
    {
        long cutoff = nowUnix - WindowSeconds;
        int remove = 0;
        while (remove < _points.Count && _points[remove].UnixSec < cutoff) remove++;
        if (remove > 0) _points.RemoveRange(0, remove);
        if (_points.Count > MaxPoints) _points.RemoveRange(0, _points.Count - MaxPoints);
    }
}
