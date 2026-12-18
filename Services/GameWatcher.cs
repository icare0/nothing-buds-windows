// Detects a game in the foreground: an exclusive-fullscreen Direct3D app, or a
// borderless window covering its whole monitor whose process isn't a known
// browser / player / office app. Raised after a short debounce.

using System.Runtime.InteropServices;

namespace NothingBuds.Services;

public sealed class GameWatcher : IDisposable
{
    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(8);
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen",
        "vlc", "mpv", "mpc-hc64", "mpc-be64", "potplayermini64", "wmplayer", "Microsoft.Media.Player",
        "powerpnt", "winword", "excel", "acrord32", "acrobat", "explorer", "applicationframehost",
        "ms-teams", "teams", "zoom", "discord", "spotify", "obs64", "devenv", "code", "NothingBuds",
        "searchhost", "startmenuexperiencehost", "shellexperiencehost", "lockapp", "textinputhost",
    };

    private readonly System.Threading.Timer _timer;
    private bool _inGame;
    private DateTime? _since;
    private string? _candidate;

    /// <summary>True when a game comes to the foreground, false when it leaves (pool thread).</summary>
    public event Action<bool, string?>? GameStateChanged;

    public GameWatcher()
    {
        _timer = new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(4));
    }

    /// <summary>When it returns false, the foreground window isn't checked (option off).</summary>
    public Func<bool>? Wanted { get; set; }

    private void Tick()
    {
        if (!_inGame && Wanted?.Invoke() == false) return;
        string? game = ForegroundGame();
        if (game != null && game == _candidate) _since ??= DateTime.UtcNow;
        else { _candidate = game; _since = game != null ? DateTime.UtcNow : null; }
        bool now = game != null && DateTime.UtcNow - _since >= StartDelay;
        // Leaving: immediate once nothing qualifies (alt-tab out of a game counts).
        if (!now && _inGame && game != null) return; // still a game, just not debounced yet
        if (now == _inGame) return;
        _inGame = now;
        Log.Info(now ? $"Game detected: {game}" : "Game closed / left");
        try { GameStateChanged?.Invoke(now, game); } catch (Exception ex) { Log.Info("Game handler: " + ex.Message); }
    }

    public static string? ForegroundGame()
    {
        try
        {
            SHQueryUserNotificationState(out int quns);
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            GetWindowThreadProcessId(hwnd, out uint pid);
            string name;
            try { name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { return null; }
            if (NotGames.Contains(name)) return null;
            if (quns == 3 /*QUNS_RUNNING_D3D_FULL_SCREEN*/) return name;
            // Borderless fullscreen: window rect == monitor rect.
            var cls = new System.Text.StringBuilder(64);
            GetClassName(hwnd, cls, cls.Capacity);
            if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return null;
            if (!GetWindowRect(hwnd, out var r)) return null;
            var mon = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
            bool covers = r.L <= mon.Left && r.T <= mon.Top && r.R >= mon.Right && r.B >= mon.Bottom;
            return covers ? name : null;
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);

    public void Dispose() => _timer.Dispose();
}
