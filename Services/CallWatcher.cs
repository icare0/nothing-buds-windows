// Detects calls: an app (Teams, Zoom, Discord, browser…) is using the microphone.
// Windows records mic use per app under CapabilityAccessManager\ConsentStore\microphone:
// LastUsedTimeStop == 0 while the app still has the mic open. No admin needed.

using Microsoft.Win32;

namespace NothingBuds.Services;

public sealed class CallWatcher : IDisposable
{
    private const string MicKey =
        @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    // Mic use must last this long to count as a call (ignores brief voice-typing blips).
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(5);

    private readonly System.Threading.Timer _timer;
    private bool _inCall;
    private DateTime? _micSince;

    /// <summary>Raised with true when a call starts, false when it ends (on a pool thread).</summary>
    public event Action<bool>? CallStateChanged;
    public bool InCall => _inCall;

    public CallWatcher()
    {
        _timer = new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
    }

    /// <summary>When it returns false, the microphone isn't checked (no option needs it).</summary>
    public Func<bool>? Wanted { get; set; }

    private void Tick()
    {
        if (!_inCall && Wanted?.Invoke() == false) return;
        bool mic = IsMicInUse();
        if (mic) _micSince ??= DateTime.UtcNow; else _micSince = null;
        bool call = mic && DateTime.UtcNow - _micSince >= Debounce;
        if (call == _inCall) return;
        _inCall = call;
        Log.Info(call ? "Call started (microphone in use)" : "Call ended");
        try { CallStateChanged?.Invoke(call); } catch (Exception ex) { Log.Info("Call handler: " + ex.Message); }
    }

    private string? _lastApps;

    /// <summary>Any app holding a microphone: live audio sessions (all apps) or the
    /// privacy registry (Store apps), whichever sees it.</summary>
    public bool IsMicInUse()
    {
        var pids = MicSessions.ActiveCaptureProcesses();
        if (pids.Count > 0)
        {
            string apps = string.Join(", ", pids.Select(p =>
            { try { return System.Diagnostics.Process.GetProcessById(p).ProcessName; } catch { return p.ToString(); } }).Distinct());
            if (apps != _lastApps) { _lastApps = apps; Log.Info("Mic in use by: " + apps); }
            return true;
        }
        _lastApps = null;
        return IsMicInUseRegistry();
    }

    public static bool IsMicInUseRegistry()
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(MicKey);
            if (root == null) return false;
            if (AnyInUse(root)) return true;
            using var nonPackaged = root.OpenSubKey("NonPackaged");
            return nonPackaged != null && AnyInUse(nonPackaged);
        }
        catch { return false; }
    }

    private static bool AnyInUse(RegistryKey parent)
    {
        foreach (string name in parent.GetSubKeyNames())
        {
            if (name == "NonPackaged") continue;
            using var app = parent.OpenSubKey(name);
            if (app?.GetValue("LastUsedTimeStart") is long start && start != 0 &&
                app.GetValue("LastUsedTimeStop") is long stop && stop == 0)
                return true;
        }
        return false;
    }

    public void Dispose() => _timer.Dispose();
}
