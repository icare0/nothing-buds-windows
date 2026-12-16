// Remembered-device store + auto-connect + multi-device active selection.
// No manual selection on restart: remembered MACs are dialed automatically.

using NothingBuds.Bluetooth;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace NothingBuds.Services;

public sealed record RememberedDevice(string Mac, string Name, string BaseModel, string SelectedColor, DateTime LastConnected, bool LatencyOn = false, string Alias = "")
{
    /// <summary>What the app shows: the user's name for the buds, else their Bluetooth name.</summary>
    public string Shown => string.IsNullOrWhiteSpace(Alias) ? Name : Alias;
}

public sealed class DeviceManager : INotifyPropertyChanged, IDisposable
{
    private static readonly string StoreDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NothingBuds");
    private static readonly string StoreFile = Path.Combine(StoreDir, "devices.json");

    private readonly List<RememberedDevice> _remembered = new();
    public IReadOnlyList<RememberedDevice> Remembered => _remembered.AsReadOnly();

    public ObservableCollection<EarDevice> ConnectedDevices { get; } = new();

    private EarDevice? _active;
    public EarDevice? ActiveDevice { get => _active; private set => SetField(ref _active, value); }

    private string _state = "Idle";
    public string State { get => _state; private set => SetField(ref _state, value); }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? Changed;

    private System.Threading.Timer? _watchdog;
    private readonly SemaphoreSlim _watchdogGate = new(1, 1);
    private bool _disposed;

    public DeviceManager() { Load(); LoadSettings(); }

    // ----- sharing the control channel with the phone -----
    // The buds accept a single control connection. With ShareWithPhone on, the PC only
    // holds it while the window is open (plus a grace period), so Nothing X on the phone
    // can use it the rest of the time.
    private static readonly string SettingsFile = Path.Combine(StoreDir, "settings.json");
    private static readonly TimeSpan ReleaseAfterHidden = TimeSpan.FromSeconds(30);
    private sealed record Settings(bool ShareWithPhone = true, bool CallEq = true,
        bool CallTransparency = true, bool GameLowLag = true, bool ChargeNotify = true,
        bool SoundFollowsBuds = true, List<AppProfile>? Profiles = null, bool ChangePopup = true);

    private bool _shareWithPhone = true;
    public bool ShareWithPhone
    {
        get => _shareWithPhone;
        set
        {
            if (!SetField(ref _shareWithPhone, value)) return;
            SaveSettings();
            if (!value) Resume();
        }
    }

    private bool _callEq = true;
    /// <summary>Switch the buds to the voice EQ preset during calls, restore it afterwards.</summary>
    public bool CallEq
    {
        get => _callEq;
        set { if (SetField(ref _callEq, value)) SaveSettings(); }
    }

    private bool _callTransparency = true, _gameLowLag = true, _chargeNotify = true;
    /// <summary>Switch noise control to Transparency during calls (hear your own voice).</summary>
    public bool CallTransparency
    {
        get => _callTransparency;
        set { if (SetField(ref _callTransparency, value)) SaveSettings(); }
    }
    /// <summary>Turn low-lag mode on while a fullscreen game is in the foreground.</summary>
    public bool GameLowLag
    {
        get => _gameLowLag;
        set { if (SetField(ref _gameLowLag, value)) SaveSettings(); }
    }
    /// <summary>Notify when the buds or the case finish charging.</summary>
    public bool ChargeNotify
    {
        get => _chargeNotify;
        set { if (SetField(ref _chargeNotify, value)) SaveSettings(); }
    }

    private bool _soundFollowsBuds = true;
    /// <summary>Make the buds Windows' default output the moment they connect.</summary>
    public bool SoundFollowsBuds
    {
        get => _soundFollowsBuds;
        set { if (SetField(ref _soundFollowsBuds, value)) SaveSettings(); }
    }

    private bool _changePopup = true;
    /// <summary>Show a dot-matrix pop-up when the noise mode or EQ changes away from the window.</summary>
    public bool ChangePopup
    {
        get => _changePopup;
        set { if (SetField(ref _changePopup, value)) SaveSettings(); }
    }

    private List<AppProfile> _profiles = new();
    /// <summary>Per-app sound profiles, applied while that app is in the foreground.</summary>
    public IReadOnlyList<AppProfile> Profiles => _profiles;
    public void SaveProfile(AppProfile p)
    {
        _profiles.RemoveAll(x => x.App.Equals(p.App, StringComparison.OrdinalIgnoreCase));
        _profiles.Add(p);
        _profiles.Sort((a, b) => string.Compare(a.App, b.App, StringComparison.OrdinalIgnoreCase));
        SaveSettings();
    }
    public void RemoveProfile(string app)
    {
        if (_profiles.RemoveAll(x => x.App.Equals(app, StringComparison.OrdinalIgnoreCase)) > 0) SaveSettings();
    }

    /// <summary>Time-left estimate from the drain rate (fed by the app's battery timer).</summary>
    public BatteryTracker Battery { get; } = new();

    private bool _released;
    /// <summary>True while the PC has handed the control channel to another device.</summary>
    public bool Released { get => _released; private set => SetField(ref _released, value); }

    private bool _windowVisible;
    private DateTime _hiddenSince = DateTime.UtcNow;
    public bool WindowVisible
    {
        get => _windowVisible;
        set
        {
            if (_windowVisible == value) return;
            _windowVisible = value;
            if (!value) _hiddenSince = DateTime.UtcNow;
            else ClearRetryDelay(); // opening the window = try again now
        }
    }

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsFile) &&
                JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)) is Settings st)
            {
                _shareWithPhone = st.ShareWithPhone;
                _callEq = st.CallEq;
                _callTransparency = st.CallTransparency;
                _gameLowLag = st.GameLowLag;
                _chargeNotify = st.ChargeNotify;
                _soundFollowsBuds = st.SoundFollowsBuds;
                _changePopup = st.ChangePopup;
                _profiles = st.Profiles ?? new();
            }
        }
        catch { }
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(StoreDir);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Settings(_shareWithPhone, _callEq,
                _callTransparency, _gameLowLag, _chargeNotify, _soundFollowsBuds, _profiles, _changePopup)));
        }
        catch { }
    }

    /// <summary>Disconnects every device and stops reconnecting until Resume().</summary>
    public void Release()
    {
        if (Released) return;
        Released = true;
        Log.Info("Control channel released to other devices");
        var devs = ConnectedDevices.ToList();
        App.Current.Dispatcher.Invoke(() => ConnectedDevices.Clear());
        ActiveDevice = null;
        foreach (var d in devs) { d.ConnectionLost -= OnLinkLost; d.Dispose(); }
        State = "Shared with your phone. Open this window to take control back";
        Changed?.Invoke();
    }

    /// <summary>Runs an action on the active buds from the tray or a background feature.
    /// If the channel was handed to the phone, borrows it for the action and gives it back.</summary>
    private int _busy; // actions in progress: no automatic release meanwhile

    public async Task<bool> RunOnBudsAsync(Func<EarDevice, Task> action)
    {
        Interlocked.Increment(ref _busy);
        try { return await RunOnBudsCoreAsync(action); }
        finally { Interlocked.Decrement(ref _busy); }
    }

    private async Task<bool> RunOnBudsCoreAsync(Func<EarDevice, Task> action)
    {
        bool borrowed = Released;
        if (borrowed)
        {
            Released = false;
            await AutoConnectAsync();
        }
        var d = ActiveDevice;
        bool ok = d != null && d.Connected;
        if (ok)
        {
            try { await action(d!); await Task.Delay(400); } // let the buds apply/echo
            catch (Exception ex) { Log.Info($"Action failed: {ex.Message}"); ok = false; }
        }
        if (borrowed && ShareWithPhone && !WindowVisible) Release();
        return ok;
    }

    /// <summary>Takes the control channel back (no-op unless released).</summary>
    public void Resume()
    {
        if (!Released) return;
        Released = false;
        Log.Info("Taking the control channel back");
        _ = AutoConnectAsync();
    }

    private void OnLinkLost(EarDevice dev)
    {
        Changed?.Invoke(); // refresh status/controls immediately
        _ = ReconnectSoonAsync(dev.Mac);
    }

    private void StartWatchdog()
    {
        _watchdog ??= new System.Threading.Timer(
            _ => _ = WatchdogTickAsync(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    private async Task ReconnectSoonAsync(string mac)
    {
        await Task.Delay(2500);
        if (_disposed || Released || !IsRemembered(mac)) return;
        var live = ConnectedDevices.FirstOrDefault(d => d.Mac == mac);
        if (live != null && live.Connected) return;
        var rec = _remembered.FirstOrDefault(d => d.Mac == mac);
        if (rec != null) await TryConnectAsync(rec, CancellationToken.None, 5000);
    }

    private async Task WatchdogTickAsync()
    {
        if (_disposed || !await _watchdogGate.WaitAsync(0)) return;
        try
        {
            try
            {
                if (ShareWithPhone && !Released && !WindowVisible && Volatile.Read(ref _busy) == 0 &&
                    DateTime.UtcNow - _hiddenSince > ReleaseAfterHidden)
                    Release();
                if (Released) return;
                await AutoAddAsync();
                foreach (var r in _remembered.ToList())
                {
                    var live = ConnectedDevices.FirstOrDefault(d => d.Mac == r.Mac);
                    if (live != null && live.Connected) continue;
                    if (!WindowVisible)
                    {
                        // Each attempt keeps the buds' radio busy and can make the music
                        // drop, on the phone too. Leave them alone while Windows itself
                        // sees them disconnected, and space out the failed tries.
                        if (AudioDevices.BudsOutput(r.Name)?.Active == false) continue;
                        if (_retryAt.TryGetValue(r.Mac, out var at) && DateTime.UtcNow < at) continue;
                    }
                    await TryConnectAsync(r, CancellationToken.None, 4000);
                }
                UpdateState();
            }
            catch (Exception ex) { Log.Info($"Watchdog: {ex.Message}"); }
        }
        finally { _watchdogGate.Release(); }
    }

    // Failed reconnects wait 10 s, 20 s, 40 s… up to 2 min before the next try.
    private readonly Dictionary<string, int> _retryFails = new();
    private readonly Dictionary<string, DateTime> _retryAt = new();

    private void NoteConnectResult(string mac, bool ok)
    {
        lock (_retryFails)
        {
            if (ok) { _retryFails.Remove(mac); _retryAt.Remove(mac); return; }
            int fails = _retryFails.GetValueOrDefault(mac) + 1;
            _retryFails[mac] = fails;
            double wait = Math.Min(120, 10 * Math.Pow(2, Math.Min(fails - 1, 4)));
            _retryAt[mac] = DateTime.UtcNow.AddSeconds(wait);
            if (fails >= 2) Log.Info($"Next try for {mac} in {wait:0} s");
        }
    }

    /// <summary>Called when the buds come back in Windows or the window opens.</summary>
    public void ClearRetryDelay()
    {
        lock (_retryFails) { _retryFails.Clear(); _retryAt.Clear(); }
    }

    private DateTime _autoAddAt = DateTime.MinValue;

    /// <summary>Nothing/CMF buds that are paired and connected to Windows but not in the list
    /// yet are added by themselves, so a new pair shows up without "Add device".</summary>
    /// <remarks>Adapted from Deepanshu0211/nothing-buds-windows (MIT).</remarks>
    private async Task AutoAddAsync()
    {
        if (DateTime.UtcNow - _autoAddAt < TimeSpan.FromSeconds(15)) return;
        _autoAddAt = DateTime.UtcNow;
        foreach (var p in PairedScanner.GetPairedDevices())
        {
            if (IsRemembered(p.Mac)) continue;
            if (DeviceCatalog.Resolve(p.Name) == DeviceCatalog.Generic) continue; // not Nothing/CMF buds
            if (AudioDevices.BudsOutput(p.Name)?.Active != true) continue;        // not connected to Windows
            Log.Info($"Auto-adding {p.Name} ({p.Mac}): connected to Windows");
            await AddAndConnectAsync(p);
        }
    }

    private void UpdateState()
    {
        int live = ConnectedDevices.Count(d => d.Connected);
        if (_remembered.Count == 0) State = "No remembered devices. Use Add device";
        else if (live == ConnectedDevices.Count && live == _remembered.Count && live > 0)
            State = $"Connected ({live})";
        else if (live > 0) State = (Loc.French ? $"Connecté ({live}/{_remembered.Count}), nouvel essai…" : $"Connected ({live}/{_remembered.Count}), retrying…");
        else if (ConnectedDevices.Count > 0) State = "Reconnecting…";
        else State = "No remembered devices reachable, retrying…";
    }

    // ----- persistence -----
    private void Load()
    {
        try
        {
            if (File.Exists(StoreFile))
            {
                var json = File.ReadAllText(StoreFile);
                var arr = JsonSerializer.Deserialize<List<RememberedDevice>>(json);
                if (arr != null)
                    foreach (var d in arr)
                    {
                        string model = string.IsNullOrEmpty(d.BaseModel)
                            ? DeviceCatalog.Resolve(d.Name).ModelId : d.BaseModel;
                        _remembered.Add(new RememberedDevice(
                            BluetoothEndPoint.Normalize(d.Mac), d.Name, model,
                            d.SelectedColor ?? "", d.LastConnected, d.LatencyOn, d.Alias ?? ""));
                    }
            }
        }
        catch { }
    }
    private void Save()
    {
        try
        {
            Directory.CreateDirectory(StoreDir);
            File.WriteAllText(StoreFile, JsonSerializer.Serialize(_remembered,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public void Remember(string mac, string name, string baseModel = "B172")
    {
        mac = BluetoothEndPoint.Normalize(mac);
        string keepColor = _remembered.FirstOrDefault(d => d.Mac == mac)?.SelectedColor ?? "";
        bool keepLatency = _remembered.FirstOrDefault(d => d.Mac == mac)?.LatencyOn ?? false;
        string keepAlias = _remembered.FirstOrDefault(d => d.Mac == mac)?.Alias ?? "";
        _remembered.RemoveAll(d => d.Mac == mac);
        _remembered.Add(new RememberedDevice(mac, name, baseModel, keepColor, DateTime.UtcNow, keepLatency, keepAlias));
        Save(); Changed?.Invoke();
    }

    public void RememberColor(string mac, string color)
    {
        mac = BluetoothEndPoint.Normalize(mac);
        int i = _remembered.FindIndex(d => d.Mac == mac);
        if (i >= 0 && _remembered[i].SelectedColor != color)
        {
            _remembered[i] = _remembered[i] with { SelectedColor = color };
            Save();
        }
    }
    /// <summary>Gives the buds a name of the user's choice; empty goes back to the model name.</summary>
    public void Rename(string mac, string alias)
    {
        mac = BluetoothEndPoint.Normalize(mac);
        alias = alias?.Trim() ?? "";
        int i = _remembered.FindIndex(d => d.Mac == mac);
        if (i < 0) return;
        _remembered[i] = _remembered[i] with { Alias = alias };
        Save();
        foreach (var d in ConnectedDevices.Where(d => d.Mac == mac)) d.Alias = alias;
        Log.Info($"Renamed {mac} to '{alias}'");
        Changed?.Invoke();
    }

    public bool LatencyFor(string mac)
        => _remembered.FirstOrDefault(d => d.Mac == BluetoothEndPoint.Normalize(mac))?.LatencyOn ?? false;
    public void RememberLatency(string mac, bool on)
    {
        mac = BluetoothEndPoint.Normalize(mac);
        int i = _remembered.FindIndex(d => d.Mac == mac);
        if (i >= 0 && _remembered[i].LatencyOn != on)
        {
            _remembered[i] = _remembered[i] with { LatencyOn = on };
            Save();
        }
    }
    public void Forget(string mac)    {
        mac = BluetoothEndPoint.Normalize(mac);
        _remembered.RemoveAll(d => d.Mac == mac);
        var live = ConnectedDevices.FirstOrDefault(d => d.Mac == mac);
        if (live != null)
        {
            if (ActiveDevice == live) ActiveDevice = ConnectedDevices.FirstOrDefault(d => d != live);
            ConnectedDevices.Remove(live);
            live.Dispose();
        }
        Save(); Changed?.Invoke();
    }
    public bool IsRemembered(string mac)
        => _remembered.Any(d => d.Mac == BluetoothEndPoint.Normalize(mac));

    // ----- auto-connect (no manual selection) -----
    public async Task AutoConnectAsync(CancellationToken ct = default)
    {
        StartWatchdog();
        Log.Info($"AutoConnect start, remembered={_remembered.Count}");
        if (_remembered.Count == 0) { State = "No remembered devices. Use Add device"; return; }
        State = $"Connecting to {_remembered.Count} remembered device(s)…";
        var ordered = _remembered.OrderByDescending(d => d.LastConnected).ToList();
        var tasks = ordered.Select(r => TryConnectAsync(r, ct)).ToArray();
        await Task.WhenAll(tasks);
        Log.Info($"AutoConnect done, connected={ConnectedDevices.Count}");
        PickActive();
        UpdateState();
        Changed?.Invoke();
    }

    private void PickActive()
    {
        var live = ConnectedDevices.Where(d => d.Connected).ToList();
        if (live.Count == 0) return;
        if (ActiveDevice != null && ActiveDevice.Connected) return;
        var lastMac = _remembered.OrderByDescending(d => d.LastConnected).First().Mac;
        ActiveDevice = live.FirstOrDefault(d => d.Mac == lastMac) ?? live.First();
    }

    // MACs with a connect in flight: the watchdog, a reconnect and Resume() can all fire at
    // once, and parallel attempts on the same buds just block each other's channel.
    private readonly HashSet<string> _connecting = new();

    private async Task TryConnectAsync(RememberedDevice r, CancellationToken ct, int timeoutMs = 8000)
    {
        lock (_connecting) if (!_connecting.Add(r.Mac)) return;
        try { await TryConnectCoreAsync(r, ct, timeoutMs); }
        finally { lock (_connecting) _connecting.Remove(r.Mac); }
    }

    private async Task TryConnectCoreAsync(RememberedDevice r, CancellationToken ct, int timeoutMs)
    {
        var existing = ConnectedDevices.FirstOrDefault(d => d.Mac == r.Mac);
        if (existing != null)
        {
            if (existing.Connected) return;
            // Drop the dead shell so a fresh device takes its place
            App.Current.Dispatcher.Invoke(() => ConnectedDevices.Remove(existing));
            if (ActiveDevice == existing) ActiveDevice = null;
            existing.Dispose();
        }
        var dev = new EarDevice(r.Mac, r.Name);
        dev.ApplyModel(r.BaseModel);
        dev.Alias = r.Alias;
        if (!string.IsNullOrEmpty(r.SelectedColor) &&
            dev.Profile.Colors.Contains(r.SelectedColor))
            dev.SelectedColor = r.SelectedColor;
        dev.ConnectionLost += OnLinkLost;
        try
        {
            await dev.ConnectAsync(ct, timeoutMs);
            if (Released) { dev.Dispose(); return; } // released while connecting
            App.Current.Dispatcher.Invoke(() =>
            {
                if (!ConnectedDevices.Any(d => d.Mac == r.Mac))
                    ConnectedDevices.Add(dev);
            });
            Touch(r.Mac);
            UpdateModel(r.Mac, dev.BaseModel);
            // Buds forget low-latency on power-off: re-apply the saved
            // preference on every connect (refresh already read true state).
            if (r.LatencyOn && !dev.Latency)
            {
                try { await dev.SetLatencyAsync(true); Log.Info($"Latency re-applied on {r.Mac}"); }
                catch (Exception ex) { Log.Info($"Latency re-apply failed: {ex.Message}"); }
            }
            PickActive();
            UpdateState();
            NoteConnectResult(r.Mac, true);
            Log.Info($"Connected {r.Mac} ({dev.Name}) fw={dev.Firmware} L={dev.BatteryLeft} R={dev.BatteryRight} C={dev.BatteryCase} anc={dev.Anc} eq={dev.Listening}");
        }
        catch (Exception ex)
        {
            Log.Info($"Connect failed {r.Mac}: {ex.Message}");
            dev.Dispose();
            NoteConnectResult(r.Mac, false);
        }
        Changed?.Invoke();
    }

    private void Touch(string mac)
    {
        int i = _remembered.FindIndex(d => d.Mac == mac);
        if (i >= 0)
        {
            var d = _remembered[i];
            _remembered[i] = d with { LastConnected = DateTime.UtcNow };
            Save();
        }
    }

    private void UpdateModel(string mac, string modelId)
    {
        int i = _remembered.FindIndex(d => d.Mac == mac);
        if (i >= 0 && _remembered[i].BaseModel != modelId)
        {
            _remembered[i] = _remembered[i] with { BaseModel = modelId };
            Save();
        }
    }

    /// <summary>Nothing/CMF-named devices the last scan could not talk to (channel busy, out of range…).</summary>
    public IReadOnlyList<ScannedDevice> LastScanUnreachable { get; private set; } = Array.Empty<ScannedDevice>();

    // ----- one-time add flow: scan paired + probe -----
    public async Task<List<ScannedDevice>> ScanForNothingDevicesAsync(
        Action<string>? progress = null, CancellationToken ct = default)
    {
        var all = PairedScanner.GetPairedDevices();
        // BTHPORT can list hundreds of devices; probing each takes seconds.
        // Probe only names that look like Nothing/CMF buds, fall back to all if none match.
        const System.Text.RegularExpressions.RegexOptions ci = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
        var paired = all.Where(d =>
            System.Text.RegularExpressions.Regex.IsMatch(d.Name, @"nothing|cmf|\bear\b|ear \(|ear\(|headphone", ci) &&
            !System.Text.RegularExpressions.Regex.IsMatch(d.Name, @"\bphone\b", ci)).ToList(); // skip Nothing phones
        bool byName = paired.Count > 0;
        if (!byName) paired = all;
        progress?.Invoke($"Probing {paired.Count} of {all.Count} paired Bluetooth device(s)…");
        var found = new List<ScannedDevice>();
        var unreachable = new List<ScannedDevice>();
        var gate = new SemaphoreSlim(4);
        var tasks = paired.Select(async p =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var r = await NothingProbe.ProbeAsync(p.Mac);
                if (r.IsNothing) lock (found) found.Add(p);
                else if (byName) lock (unreachable) unreachable.Add(p);
            }
            finally { gate.Release(); }
        }).ToArray();
        await Task.WhenAll(tasks);
        LastScanUnreachable = unreachable;
        progress?.Invoke($"Found {found.Count} Nothing/CMF device(s)");
        return found;
    }

    public async Task<EarDevice?> AddAndConnectAsync(ScannedDevice scanned, CancellationToken ct = default)
    {
        StartWatchdog();
        Remember(scanned.Mac, scanned.Name);
        var dev = new EarDevice(scanned.Mac, scanned.Name);
        dev.ConnectionLost += OnLinkLost;
        try
        {
            await dev.ConnectAsync(ct);
            App.Current.Dispatcher.Invoke(() => ConnectedDevices.Add(dev));
            ActiveDevice = dev;
            Touch(dev.Mac);
            State = $"Connected ({ConnectedDevices.Count})";
            Changed?.Invoke();
            return dev;
        }
        catch (Exception ex)
        {
            dev.Dispose();
            State = $"Connect failed: {ex.Message}";
            return null;
        }
    }

    public void SetActive(string mac)
    {
        var dev = ConnectedDevices.FirstOrDefault(d => d.Mac == BluetoothEndPoint.Normalize(mac));
        if (dev != null) { ActiveDevice = dev; Touch(dev.Mac); Changed?.Invoke(); }
    }

    public async Task RefreshActiveAsync()
    {
        var a = ActiveDevice;
        if (a == null) return;
        if (!a.Connected)
        {
            // Refresh on a dead link = reconnect now instead of silently doing nothing
            var rec = _remembered.FirstOrDefault(d => d.Mac == a.Mac);
            if (rec != null) await TryConnectAsync(rec, CancellationToken.None, 6000);
            return;
        }
        try { await a.RefreshAllAsync(); }
        catch (Exception ex) { Log.Info($"Refresh failed: {ex.Message}"); }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        try { _watchdog?.Dispose(); } catch { }
        foreach (var d in ConnectedDevices) d.Dispose();
    }
}

/// <summary>Sound settings for one app (process name). Null = leave that setting alone.</summary>
public sealed record AppProfile(string App, NothingBuds.Bluetooth.AncMode? Anc, int? Eq, bool? LowLag)
{
    public string Summary(Func<int, string> eqName) => string.Join("  ·  ", new[]
    {
        Anc is { } a ? Loc.T(a == NothingBuds.Bluetooth.AncMode.High ? "Noise cancelling" : a.ToString()) : null,
        Eq is int e ? eqName(e) : null,
        LowLag is bool l ? Loc.T(l ? "Low lag" : "Normal lag") : null,
    }.Where(x => x != null));
}
