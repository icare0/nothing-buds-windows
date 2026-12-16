// What any app is playing (Spotify, browser, …) via Windows' media session API,
// with previous / play-pause / next. Idea from Deepanshu0211/nothing-buds-windows (MIT).

using System.IO;
using Windows.Media.Control;

namespace NothingBuds.Services;

public sealed record TrackInfo(string Title, string Artist, string App, bool Playing,
    TimeSpan Position = default, TimeSpan Duration = default);

public static class NowPlaying
{
    private static GlobalSystemMediaTransportControlsSessionManager? _mgr;
    public static event Action? Changed;

    public static async Task InitAsync()
    {
        if (_mgr != null) return;
        try
        {
            _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _mgr.SessionsChanged += (_, _) => Changed?.Invoke();
            _mgr.CurrentSessionChanged += (_, _) => Changed?.Invoke();
        }
        catch (Exception ex) { Log.Info("Now playing unavailable: " + ex.Message); }
    }

    private static GlobalSystemMediaTransportControlsSession? Session() =>
        _mgr?.GetCurrentSession() ?? _mgr?.GetSessions().FirstOrDefault();

    // NOTHINGBUDS_NO_MEDIA=1 hides the player, for screenshots that shouldn't show what you listen to.
    private static readonly bool Hidden = Environment.GetEnvironmentVariable("NOTHINGBUDS_NO_MEDIA") == "1";

    public static async Task<TrackInfo?> ReadAsync()
    {
        if (Hidden) return null;
        try
        {
            var s = Session();
            if (s == null) return null;
            var props = await s.TryGetMediaPropertiesAsync();
            bool playing = s.GetPlaybackInfo().PlaybackStatus ==
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string app = AppName(s.SourceAppUserModelId);
            // The position is as of LastUpdatedTime: move it on by the time since, while playing.
            var tl = s.GetTimelineProperties();
            var dur = tl.EndTime - tl.StartTime;
            var pos = tl.Position - tl.StartTime;
            if (playing && tl.LastUpdatedTime > DateTimeOffset.MinValue) pos += DateTimeOffset.Now - tl.LastUpdatedTime;
            if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
            if (dur > TimeSpan.Zero && pos > dur) pos = dur;
            return new TrackInfo(
                string.IsNullOrWhiteSpace(props.Title) ? Loc.T("Unknown track") : props.Title,
                props.Artist ?? "", app, playing, pos, dur);
        }
        catch { return null; }
    }

    private static string _coverKey = "";
    private static byte[]? _cover;

    /// <summary>The album art of the current track (PNG/JPEG bytes), cached per track; null if none.</summary>
    public static async Task<byte[]?> CoverAsync()
    {
        try
        {
            var s = Session();
            if (s == null) return null;
            var props = await s.TryGetMediaPropertiesAsync();
            string key = $"{s.SourceAppUserModelId}|{props.Title}|{props.Artist}|{props.AlbumTitle}";
            if (key == _coverKey) return _cover;
            // Apps often send the picture a moment after the title: only cache once we have it.
            if (props.Thumbnail == null) return null;
            using var ras = await props.Thumbnail.OpenReadAsync();
            using var st = ras.AsStreamForRead();
            using var ms = new MemoryStream();
            await st.CopyToAsync(ms);
            if (ms.Length == 0) return null;
            _cover = ms.ToArray();
            _coverKey = key;
            return _cover;
        }
        catch { return null; }
    }

    private static readonly (string Key, string Name)[] KnownApps =
    {
        ("spotify", "Spotify"), ("deezer", "Deezer"), ("tidal", "Tidal"), ("applemusic", "Apple Music"),
        ("amazonmusic", "Amazon Music"), ("youtube", "YouTube Music"), ("msedge", "Edge"), ("edge", "Edge"),
        ("chrome", "Chrome"), ("brave", "Brave"), ("firefox", "Firefox"), ("opera", "Opera"),
        ("vivaldi", "Vivaldi"), ("vlc", "VLC"), ("zunemusic", "Media Player"), ("zunevideo", "Media Player"),
        ("foobar", "foobar2000"), ("musicbee", "MusicBee"), ("plex", "Plex"), ("discord", "Discord"),
    };

    /// <summary>"SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify" -> "Spotify".</summary>
    public static string AppName(string aumid)
    {
        string id = aumid.ToLowerInvariant().Replace(" ", "");
        foreach (var (key, name) in KnownApps)
            if (id.Contains(key)) return name;
        string raw = aumid.Split('!')[0];
        if (raw.Contains('_')) raw = raw[..raw.IndexOf('_')];               // package family suffix
        raw = System.IO.Path.GetFileName(raw);                               // full exe path
        if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) raw = raw[..^4];
        if (raw.Contains('.')) raw = raw[(raw.LastIndexOf('.') + 1)..];     // Publisher.App
        return raw.Length > 0 ? char.ToUpperInvariant(raw[0]) + raw[1..] : "an app";
    }

    /// <summary>Jumps to a point of the track (0..1). Some apps (often browsers) ignore it.</summary>
    public static async Task<bool> SeekAsync(double fraction)
    {
        try
        {
            if (Session() is not { } s) return false;
            var tl = s.GetTimelineProperties();
            var dur = tl.EndTime - tl.StartTime;
            if (dur <= TimeSpan.Zero) return false;
            var target = tl.StartTime + TimeSpan.FromTicks((long)(dur.Ticks * Math.Clamp(fraction, 0, 1)));
            return await s.TryChangePlaybackPositionAsync(target.Ticks);
        }
        catch { return false; }
    }

    public static async Task PreviousAsync() { if (Session() is { } s) await s.TrySkipPreviousAsync(); }
    public static async Task NextAsync() { if (Session() is { } s) await s.TrySkipNextAsync(); }
    public static async Task PlayPauseAsync() { if (Session() is { } s) await s.TryTogglePlayPauseAsync(); }
}
