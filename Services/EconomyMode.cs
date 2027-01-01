namespace DynamicIsland.Services;

/// <summary>
/// v3.7.0: Automatically reduces animations and slows non-critical polling under heavy PC load,
/// with hysteresis so it never flickers. Live game FPS readings stay full-speed.
/// Modes: "off", "auto", "always".
/// </summary>
internal sealed class EconomyMode
{
    private const int EnterCpu = 75, EnterGpu = 85, EnterSeconds = 6;
    private const int ExitCpu = 55, ExitGpu = 65, ExitSeconds = 10;

    private int _highStreak;
    private int _lowStreak;

    public bool IsActive { get; private set; }

    /// <summary>Evaluates once per second. Returns true if IsActive changed.</summary>
    public bool Update(string mode, int cpuPercent, int? gpuPercent)
    {
        bool prev = IsActive;
        if (mode == "off")
        {
            IsActive = false;
            _highStreak = _lowStreak = 0;
        }
        else if (mode == "always")
        {
            IsActive = true;
            _highStreak = _lowStreak = 0;
        }
        else // "auto"
        {
            int gpu = gpuPercent ?? 0;
            bool high = cpuPercent >= EnterCpu || gpu >= EnterGpu;
            bool low = cpuPercent <= ExitCpu && gpu <= ExitGpu;

            if (!IsActive)
            {
                _highStreak = high ? _highStreak + 1 : 0;
                if (_highStreak >= EnterSeconds) { IsActive = true; _highStreak = 0; _lowStreak = 0; }
            }
            else
            {
                _lowStreak = low ? _lowStreak + 1 : 0;
                if (_lowStreak >= ExitSeconds) { IsActive = false; _highStreak = 0; _lowStreak = 0; }
            }
        }
        return IsActive != prev;
    }
}
