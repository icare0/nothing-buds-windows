// Estimates the time left on the buds from how fast the lowest bud drains.
// Learns a drain rate (%/hour) per device across sessions; the current session's
// own rate takes over once it has seen a real drop.

using System.IO;
using System.Text.Json;

namespace NothingBuds.Services;

public sealed class BatteryTracker
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NothingBuds", "battery.json");
    private const double MinRate = 3, MaxRate = 60; // %/h sanity bounds

    private Dictionary<string, double> _rates = new();
    private string? _mac;
    private DateTime _startAt;
    private int _startLevel, _last;

    public BatteryTracker()
    {
        try
        {
            if (File.Exists(FilePath))
                _rates = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
    }

    /// <summary>Feed the current lowest level; charging or a rise restarts the window.</summary>
    public void Sample(string mac, int? level, bool charging)
    {
        if (level is not int v) return;
        var now = DateTime.UtcNow;
        bool restart = mac != _mac || charging || v > _last || now - _startAt > TimeSpan.FromHours(14);
        if (restart && _mac == mac && !charging) Learn();
        if (restart)
        {
            _mac = mac; _startAt = now; _startLevel = v; _last = v;
            if (charging) _startLevel = -1; // no estimate while charging
            return;
        }
        _last = v;
    }

    private double? SessionRate()
    {
        if (_startLevel < 0) return null;
        int drop = _startLevel - _last;
        double hours = (DateTime.UtcNow - _startAt).TotalHours;
        if (drop < 5 || hours < 0.25) return null;
        double r = drop / hours;
        return r is >= MinRate and <= MaxRate ? r : null;
    }

    private void Learn()
    {
        if (_mac == null || SessionRate() is not double r) return;
        _rates[_mac] = _rates.TryGetValue(_mac, out var old) ? old * 0.6 + r * 0.4 : r;
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(_rates)); } catch { }
    }

    /// <summary>Time left on the lowest bud, or null when unknown / charging.</summary>
    public TimeSpan? TimeLeft()
    {
        if (_mac == null || _startLevel < 0 || _last <= 0) return null;
        double? session = SessionRate();
        // Persist progressively so a learned rate survives a crash or reboot.
        if (session is double sr && (!_rates.TryGetValue(_mac, out var known) || Math.Abs(known - sr) > 1))
            Learn();
        double? rate = session ?? (_rates.TryGetValue(_mac, out var r) ? r : null);
        return rate is double rr ? TimeSpan.FromHours(_last / rr) : null;
    }

    /// <summary>"About 3 h 10 left" (long) or "3h10" (short), rounded to 10 min.</summary>
    public static string Format(TimeSpan t, bool shortForm)
    {
        int mins = Math.Max(10, (int)Math.Round(t.TotalMinutes / 10) * 10);
        string v = mins >= 60
            ? (shortForm ? $"{mins / 60}h{mins % 60:00}" : $"{mins / 60} h {mins % 60:00}")
            : $"{mins} min";
        return shortForm ? v : Loc.French ? $"Environ {v} restantes" : $"About {v} left";
    }
}
