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
    public DateTime LastSeen { get; private set; } = DateTime.MinValue;

    /// <summary>Smoothed signal strength in dBm (higher = closer), on a pool thread.</summary>
    public event Action<double>? Signal;
    public bool Running => _w != null;

    public void Start(string mac)
    {
        Stop();
        _macRev = BluetoothEndPoint.ParseMac(mac).Reverse().ToArray();
        _smooth = null;
        LastSeen = DateTime.MinValue;
        _w = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        _w.Received += (_, a) =>
        {
            foreach (var m in a.Advertisement.ManufacturerData)
            {
                if (m.CompanyId != 0x0CCB) continue;
                var data = new byte[m.Data.Length];
                using (var r = Windows.Storage.Streams.DataReader.FromBuffer(m.Data)) r.ReadBytes(data);
                if (!Contains(data, _macRev)) continue;
                double rssi = a.RawSignalStrengthInDBm;
                _smooth = _smooth == null ? rssi : _smooth * 0.6 + rssi * 0.4;
                LastSeen = DateTime.UtcNow;
                Signal?.Invoke(_smooth.Value);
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

    private static bool Contains(byte[] hay, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= hay.Length; i++)
            if (hay.AsSpan(i, needle.Length).SequenceEqual(needle)) return true;
        return false;
    }

    /// <summary>0 (nothing) to 5 (right here).</summary>
    public static int Bars(double? dbm) => dbm switch
    { null => 0, >= -50 => 5, >= -62 => 4, >= -72 => 3, >= -82 => 2, _ => 1 };

    public static string Describe(double dbm) => dbm switch
    {
        >= -50 => "Right here",
        >= -62 => "Very close",
        >= -72 => "Close",
        >= -82 => "Getting warm",
        _ => "Far away",
    };

    public void Dispose() => Stop();
}
