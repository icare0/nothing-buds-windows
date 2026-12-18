// "Hot / cold" finder: listens to the buds' Bluetooth LE advertisements (Nothing's
// company id 0x0CCB carries the buds' address) and reports their signal strength.
// The buds only advertise while out of the case. From Deepanshu0211/nothing-buds-windows (MIT).

using NothingBuds.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;

namespace NothingBuds.Services;

public sealed class BudsRadar : IDisposable
{
    private BluetoothLEAdvertisementWatcher? _w;
    private byte[] _macRev = [];
    private double? _smooth;
    // Adverts come in every 1 to 8 s and the same spot reads anywhere from -40 to -80 dBm:
    // fades only ever weaken the signal, so the strongest of the last seconds is the honest one.
    private readonly List<(DateTime At, double Dbm)> _recent = [];
    private readonly List<(DateTime At, double Dbm)> _history = [];
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(6), TrendSpan = TimeSpan.FromSeconds(8);
    public DateTime LastSeen { get; private set; } = DateTime.MinValue;

    /// <summary>Smoothed signal strength in dBm (higher = closer), on a pool thread.</summary>
    public event Action<double>? Signal;
    public bool Running => _w != null;

    public void Start(string mac)
    {
        Stop();
        _macRev = BluetoothEndPoint.ParseMac(mac).Reverse().ToArray();
        _smooth = null;
        lock (_recent) { _recent.Clear(); _history.Clear(); }
        LastSeen = DateTime.MinValue;
        _w = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        _w.Received += (_, a) =>
        {
            foreach (var m in a.Advertisement.ManufacturerData)
            {
                if (m.CompanyId != 0x0CCB) continue;
                var data = new byte[m.Data.Length];
                using (var r = Windows.Storage.Streams.DataReader.FromBuffer(m.Data)) r.ReadBytes(data);
                bool mine = Contains(data, _macRev);
                Probe(mine, a.RawSignalStrengthInDBm, a.BluetoothAddress);
                if (!mine) continue;
                var now = DateTime.UtcNow;
                double v;
                lock (_recent)
                {
                    _recent.Add((now, a.RawSignalStrengthInDBm));
                    _recent.RemoveAll(x => now - x.At > Window);
                    double peak = _recent.Max(x => x.Dbm);
                    _smooth = _smooth == null ? peak : _smooth * 0.65 + peak * 0.35;
                    v = _smooth.Value;
                    _history.Add((now, v));
                    _history.RemoveAll(x => now - x.At > TrendSpan + TimeSpan.FromSeconds(6));
                }
                LastSeen = now;
                Signal?.Invoke(v);
            }
        };
        _w.Start();
        Log.Info("Radar started");
    }

    public void Stop()
    {
        if (_w == null) return;
        try { _w.Stop(); } catch { }
        _w = null;
        Log.Info("Radar stopped");
    }

    // Measurement log, every 5 s while running: how many adverts, and their spread.
    private readonly List<short> _probe = [];
    private int _others;
    private readonly HashSet<ulong> _otherAddrs = [];
    private DateTime _probeAt = DateTime.UtcNow;
    private void Probe(bool mine, short rssi, ulong addr)
    {
        lock (_probe)
        {
            if (mine) _probe.Add(rssi); else { _others++; _otherAddrs.Add(addr); }
            if (DateTime.UtcNow - _probeAt < TimeSpan.FromSeconds(5)) return;
            _probe.Sort();
            Log.Info(_probe.Count == 0 ? $"Radar probe: 0 adverts from the buds, {_others} other Nothing adverts ({_otherAddrs.Count} senders)"
                : $"Radar probe: {_probe.Count} adverts, min {_probe[0]} med {_probe[_probe.Count / 2]} max {_probe[^1]} dBm; {_others} other Nothing adverts");
            _probe.Clear(); _others = 0; _otherAddrs.Clear(); _probeAt = DateTime.UtcNow;
        }
    }

    private static bool Contains(byte[] hay, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= hay.Length; i++)
            if (hay.AsSpan(i, needle.Length).SequenceEqual(needle)) return true;
        return false;
    }

    /// <summary>+1 getting closer, -1 moving away, 0 steady, null not enough data yet.
    /// Compares now with about 8 s ago; 4 dB either way counts as a change.</summary>
    public int? Trend()
    {
        lock (_recent)
        {
            if (_history.Count < 2 || _smooth is not double now) return null;
            var t = DateTime.UtcNow - TrendSpan;
            var old = _history.LastOrDefault(x => x.At <= t);
            if (old.At == default) return null;
            double d = now - old.Dbm;
            return d >= 4 ? 1 : d <= -4 ? -1 : 0;
        }
    }

    public const int MaxBars = 10;

    /// <summary>0 (nothing) to 10 (right here): one dot per 5 dB from -95 to -45 dBm.</summary>
    public static int Bars(double? dbm) => dbm is double d ? Math.Clamp((int)Math.Round((d + 95) / 5), 1, MaxBars) : 0;

    public static string Describe(double dbm) => dbm switch
    {
        >= -50 => "Right here",
        >= -60 => "Very close",
        >= -70 => "Close",
        >= -80 => "Getting warm",
        _ => "Far away",
    };

    public void Dispose() => Stop();
}
