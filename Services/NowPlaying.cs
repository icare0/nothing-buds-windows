// What any app is playing (Spotify, browser, …) via Windows' media session API,
// with previous / play-pause / next. Idea from Deepanshu0211/nothing-buds-windows (MIT).

using Windows.Media.Control;

namespace NothingBuds.Services;

public sealed record TrackInfo(string Title, string Artist, string App, bool Playing);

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

    public static async Task<TrackInfo?> ReadAsync()
    {
        try
        {
            var s = Session();
            if (s == null) return null;
            var props = await s.TryGetMediaPropertiesAsync();
            bool playing = s.GetPlaybackInfo().PlaybackStatus ==
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string app = AppName(s.SourceAppUserModelId);
            return new TrackInfo(
                string.IsNullOrWhiteSpace(props.Title) ? "Unknown track" : props.Title,
                props.Artist ?? "", app, playing);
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

    public static async Task PreviousAsync() { if (Session() is { } s) await s.TrySkipPreviousAsync(); }
    public static async Task NextAsync() { if (Session() is { } s) await s.TrySkipNextAsync(); }
    public static async Task PlayPauseAsync() { if (Session() is { } s) await s.TryTogglePlayPauseAsync(); }
}
