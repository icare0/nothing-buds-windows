// Reports the process name of the foreground window whenever it changes
// (polled every 2 s; cheap and needs no hook). Used by per-app profiles.

using System.Runtime.InteropServices;

namespace NothingBuds.Services;

public sealed class ForegroundWatcher : IDisposable
{
    private readonly System.Threading.Timer _timer;
    private string? _current;

    /// <summary>New foreground process name (pool thread).</summary>
    public event Action<string>? Changed;

    public ForegroundWatcher()
    {
        _timer = new System.Threading.Timer(_ => Tick(), null, 3000, 2000);
    }

    private void Tick()
    {
        string? app = Current();
        if (app == null || app == _current) return;
        _current = app;
        try { Changed?.Invoke(app); } catch (Exception ex) { Log.Info("Foreground handler: " + ex.Message); }
    }

    public static string? Current()
    {
        try
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return null;
            GetWindowThreadProcessId(h, out uint pid);
            return System.Diagnostics.Process.GetProcessById((int)pid).ProcessName;
        }
        catch { return null; }
    }

    /// <summary>Apps with a visible window right now, for the profile picker.</summary>
    public static List<string> RunningApps() =>
        System.Diagnostics.Process.GetProcesses()
            .Where(p => { try { return p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrEmpty(p.MainWindowTitle); } catch { return false; } })
            .Select(p => p.ProcessName)
            .Where(n => !n.Equals("NothingBuds", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    public void Dispose() => _timer.Dispose();
}
