using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media;
using Windows.Media.Control;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace DynamicIsland.Services;

internal sealed record MediaState(string Title, string Artist, string Source, bool Playing, bool CanPrevious, bool CanNext,
    ImageSource? Art, TimeSpan Position, TimeSpan Duration,
    bool CanShuffle = false, bool ShuffleActive = false, bool CanRepeat = false, int RepeatMode = 0)
{
    public DateTime ReadAt { get; init; } = DateTime.UtcNow;
}

/// <summary>Windows system media transport controls (SMTC). Every WinRT call is allowed to fail.</summary>
internal sealed class MediaService
{
    private Manager? _manager;
    private Session? _session;
    private string _artKey = "";
    private ImageSource? _art;
    private int _artRetries;

    /// <summary>Returns null when no player is registered with Windows.</summary>
    public async Task<MediaState?> ReadAsync()
    {
        try { return await ReadCoreAsync(); }
        catch (Exception) { _manager = null; _session = null; return null; }
    }

    // Kept out of line so a missing WinRT runtime surfaces as a catchable exception in ReadAsync.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<MediaState?> ReadCoreAsync()
    {
        _manager ??= await Manager.RequestAsync();
        _session = Pick(_manager);
        if (_session is null) return null;

        var session = _session;
        var info = session.GetPlaybackInfo();
        var props = await session.TryGetMediaPropertiesAsync();
        var title = props?.Title ?? "";
        var artist = string.IsNullOrEmpty(props?.Artist) ? props?.AlbumArtist ?? "" : props!.Artist;
        bool playing = info?.PlaybackStatus == Status.Playing;
        if (title.Length == 0 && artist.Length == 0 && !playing) return null;

        // Players often publish the cover a moment after the title, so look again a few times.
        var key = session.SourceAppUserModelId + "|" + title + "|" + artist;
        if (key != _artKey) { _artKey = key; _art = null; _artRetries = 5; }
        if (_artRetries > 0)
        {
            _artRetries--;
            _art = await LoadArtAsync(props) ?? _art;
        }

        TimeSpan position = TimeSpan.Zero, duration = TimeSpan.Zero;
        try
        {
            var line = session.GetTimelineProperties();
            duration = line.EndTime - line.StartTime;
            position = line.Position - line.StartTime;
            var age = DateTimeOffset.Now - line.LastUpdatedTime;
            if (playing && age > TimeSpan.Zero && age < TimeSpan.FromHours(6)) position += age;
            if (position > duration) position = duration;
        }
        catch { }

        bool canShuffle = info?.Controls.IsShuffleEnabled ?? false;
        bool shuffleActive = info?.IsShuffleActive ?? false;
        bool canRepeat = info?.Controls.IsRepeatEnabled ?? false;
        int repeatMode = info?.AutoRepeatMode switch
        {
            MediaPlaybackAutoRepeatMode.List => 1,
            MediaPlaybackAutoRepeatMode.Track => 2,
            _ => 0,
        };

        return new MediaState(title, artist, SourceName(session.SourceAppUserModelId), playing,
            info?.Controls.IsPreviousEnabled ?? false, info?.Controls.IsNextEnabled ?? false, _art, position, duration,
            canShuffle, shuffleActive, canRepeat, repeatMode);
    }

    /// <summary>A session that is actually playing wins over the one Windows calls current.</summary>
    private static Session? Pick(Manager manager)
    {
        var current = manager.GetCurrentSession();
        if (IsPlaying(current)) return current;
        return manager.GetSessions().FirstOrDefault(IsPlaying) ?? current;
    }

    private static bool IsPlaying(Session? s)
    {
        try { return s?.GetPlaybackInfo()?.PlaybackStatus == Status.Playing; }
        catch { return false; }
    }

    private static async Task<ImageSource?> LoadArtAsync(GlobalSystemMediaTransportControlsSessionMediaProperties? props)
    {
        try
        {
            if (props?.Thumbnail is null) return null;
            using var stream = await props.Thumbnail.OpenReadAsync();
            using var source = stream.AsStreamForRead();
            var memory = new MemoryStream();
            await source.CopyToAsync(memory);
            memory.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 192;
            bitmap.StreamSource = memory;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch { return null; }
    }

    private static string SourceName(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var s = id.ToLowerInvariant();
        if (s.Contains("spotify")) return "Spotify";
        if (s.Contains("yandex") && (s.Contains("music") || s.Contains(global::DynamicIsland.Core.Loc.R("Alias_Music")))) return "Yandex Music";
        if (s.Contains(global::DynamicIsland.Core.Loc.R("Alias_Yandex")) && s.Contains(global::DynamicIsland.Core.Loc.R("Alias_Music"))) return "Yandex Music";
        if (s.Contains("a025c540.yandex.music")) return "Yandex Music";
        if (s.Contains("yandex")) return "Yandex Browser";
        if (s.Contains("msedge")) return "Microsoft Edge";
        if (s.Contains("chrome")) return "Google Chrome";
        if (s.Contains("firefox") || s.Contains("308046b0af4a39cb")) return "Firefox";
        if (s.Contains("opera")) return "Opera";
        if (s.Contains("zunemusic")) return "Media Player";
        var name = id.Split('!')[0].Split('\\')[^1];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name;
    }

    public Task PlayPauseAsync() => Run(async s => await s.TryTogglePlayPauseAsync());
    public Task NextAsync() => Run(async s => await s.TrySkipNextAsync());
    public Task PreviousAsync() => Run(async s => await s.TrySkipPreviousAsync());

    public Task ToggleShuffleAsync(bool next) => Run(async s =>
    {
        if (s.GetPlaybackInfo()?.Controls.IsShuffleEnabled == true)
            await s.TryChangeShuffleActiveAsync(next);
    });

    public Task CycleRepeatAsync(int currentMode) => Run(async s =>
    {
        if (s.GetPlaybackInfo()?.Controls.IsRepeatEnabled != true) return;
        var next = currentMode switch
        {
            0 => MediaPlaybackAutoRepeatMode.List,
            1 => MediaPlaybackAutoRepeatMode.Track,
            _ => MediaPlaybackAutoRepeatMode.None,
        };
        await s.TryChangeAutoRepeatModeAsync(next);
    });

    /// <summary>False when the player does not allow seeking.</summary>
    public async Task<bool> SeekAsync(TimeSpan position)
    {
        try
        {
            if (_session is not { } s || s.GetPlaybackInfo()?.Controls.IsPlaybackPositionEnabled != true) return false;
            return await s.TryChangePlaybackPositionAsync((s.GetTimelineProperties().StartTime + position).Ticks);
        }
        catch (Exception ex) { Core.Storage.Log(ex); return false; }
    }

    private async Task Run(Func<Session, Task> action)
    {
        try { if (_session is { } s) await action(s); }
        catch (Exception ex) { Core.Storage.Log(ex); }
    }
}
