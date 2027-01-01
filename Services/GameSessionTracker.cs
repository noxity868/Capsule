using DynamicIsland.Core;

namespace DynamicIsland.Services;

public sealed class GameSessionRecord
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public DateTime EndedAt { get; set; }
    public int DurationSeconds { get; set; }
    /// <summary>Average real measured FPS (null if unavailable — never monitor Hz or an estimate).</summary>
    public int? AvgFps { get; set; }
    /// <summary>Average real measured internet ping in ms (null if unavailable).</summary>
    public int? AvgPingMs { get; set; }
    public int FpsSamples { get; set; }
    public int PingSamples { get; set; }
}

/// <summary>
/// v3.6.0: Tracks a detected game from launch/first foreground until its process actually exits
/// (survives brief Alt-Tab), averages only real FPS and ping samples, ignores very short sessions,
/// and stores a bounded local history in game_sessions.json.
/// </summary>
internal sealed class GameSessionTracker
{
    public const int MinSessionSeconds = 60;
    private const int MaxHistory = 30;
    private const string FileName = "game_sessions.json";

    private sealed class ActiveSession
    {
        public int Pid;
        public string Name = "";
        public string Path = "";
        public DateTime StartedAt;
        public long FpsSum;
        public int FpsCount;
        public long PingSum;
        public int PingCount;
    }

    private ActiveSession? _active;
    private List<GameSessionRecord> _history = new();

    public IReadOnlyList<GameSessionRecord> History => _history;

    public void Load()
    {
        var loaded = Storage.Load<List<GameSessionRecord>>(FileName);
        _history = loaded.Where(r => r.DurationSeconds > 0 && !string.IsNullOrWhiteSpace(r.Name)).Take(MaxHistory).ToList();
    }

    public void Save() => Storage.Save(FileName, _history);

    /// <summary>
    /// Called every second. Returns a completed GameSessionRecord only when a tracked game process
    /// actually exits and lasted at least MinSessionSeconds.
    /// </summary>
    public GameSessionRecord? Tick(int foregroundGamePid, string foregroundName, string foregroundPath, int? realFps, int? realPingMs)
    {
        GameSessionRecord? finished = null;

        // 1) If we have an active session, check if its process actually exited (NOT just alt-tabbed!).
        if (_active is not null)
        {
            if (!GameDetector.Alive(_active.Pid))
            {
                finished = Complete(_active);
                _active = null;
            }
            else if (foregroundGamePid != 0 && foregroundGamePid != _active.Pid)
            {
                // User switched to a completely different running game: finalize old only if exited; otherwise keep tracking new foreground game.
                // (Old game is still alive, so don't emit an exit summary yet; switch active tracking to the new foreground game.)
                _active = Start(foregroundGamePid, foregroundName, foregroundPath);
            }
        }

        // 2) Start tracking if a game came to foreground and nothing is tracked.
        if (_active is null && foregroundGamePid != 0)
            _active = Start(foregroundGamePid, foregroundName, foregroundPath);

        // 3) Record real samples ONLY while this game is actually in the foreground.
        if (_active is not null && foregroundGamePid == _active.Pid)
        {
            if (realFps is >= 1)
            {
                _active.FpsSum += realFps.Value;
                _active.FpsCount++;
            }
            if (realPingMs is >= 1)
            {
                _active.PingSum += realPingMs.Value;
                _active.PingCount++;
            }
        }

        return finished;
    }

    private static ActiveSession Start(int pid, string name, string path) => new()
    {
        Pid = pid,
        Name = string.IsNullOrWhiteSpace(name) ? "Game" : name,
        Path = path ?? "",
        StartedAt = DateTime.Now,
    };

    private GameSessionRecord? Complete(ActiveSession s)
    {
        var ended = DateTime.Now;
        int seconds = (int)Math.Max(0, (ended - s.StartedAt).TotalSeconds);
        if (seconds < MinSessionSeconds) return null;

        var rec = new GameSessionRecord
        {
            Name = s.Name,
            Path = s.Path,
            StartedAt = s.StartedAt,
            EndedAt = ended,
            DurationSeconds = seconds,
            AvgFps = s.FpsCount > 0 ? (int)Math.Round((double)s.FpsSum / s.FpsCount) : null,
            AvgPingMs = s.PingCount > 0 ? (int)Math.Round((double)s.PingSum / s.PingCount) : null,
            FpsSamples = s.FpsCount,
            PingSamples = s.PingCount,
        };
        _history.Insert(0, rec);
        if (_history.Count > MaxHistory) _history.RemoveRange(MaxHistory, _history.Count - MaxHistory);
        Save();
        return rec;
    }

    public void AddManualForPreview(GameSessionRecord rec)
    {
        _history.Insert(0, rec);
        if (_history.Count > MaxHistory) _history.RemoveRange(MaxHistory, _history.Count - MaxHistory);
    }
}
