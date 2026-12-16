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
            string app = s.SourceAppUserModelId.Split('!')[0];
            app = System.IO.Path.GetFileNameWithoutExtension(app);
            int dot = app.LastIndexOf('.'); // "SpotifyAB.SpotifyMusic_zpdnekdrzrea0" -> readable-ish
            if (app.Contains('_')) app = app[..app.IndexOf('_')];
            if (dot > 0 && app.Contains('.')) app = app[(app.LastIndexOf('.') + 1)..];
            return new TrackInfo(
                string.IsNullOrWhiteSpace(props.Title) ? "Unknown track" : props.Title,
                props.Artist ?? "", app, playing);
        }
        catch { return null; }
    }

    public static async Task PreviousAsync() { if (Session() is { } s) await s.TrySkipPreviousAsync(); }
    public static async Task NextAsync() { if (Session() is { } s) await s.TrySkipNextAsync(); }
    public static async Task PlayPauseAsync() { if (Session() is { } s) await s.TryTogglePlayPauseAsync(); }
}
