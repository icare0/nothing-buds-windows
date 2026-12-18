// App lifecycle: single MainWindow hidden to tray, auto-connect on start,
// left-click tray icon reopens window centered. Close (X), minimize, or
// focus loss hides (taskbar entry only while active); Exit quits.

using NothingBuds.Services;

namespace NothingBuds;

public partial class App : System.Windows.Application
{
    private System.Windows.Forms.NotifyIcon? _tray;
    private MainWindow? _main;
    private TrayFlyout? _flyout;
    public DeviceManager Devices { get; } = new();

    // Single instance: two copies would fight over the buds' only control channel.
    // A second launch (Start menu, autostart) just asks the running one to show its window.
    private static System.Threading.Mutex? _instanceMutex;
    private const string ShowEventName = @"Local\NothingBuds.Show";
    private const string PanelEventName = @"Local\NothingBuds.Panel";

    protected override async void OnStartup(System.Windows.StartupEventArgs e)
    {
        _instanceMutex = new System.Threading.Mutex(true, @"Local\NothingBuds.Instance", out bool first);
        if (!first)
        {
            try
            {
                // "--panel" opens the quick panel (handy for a shortcut or hotkey tool).
                using var show = System.Threading.EventWaitHandle.OpenExisting(
                    e.Args.Contains("--panel") ? PanelEventName : ShowEventName);
                if (!e.Args.Contains("--minimized")) show.Set();
            }
            catch { }
            Shutdown();
            return;
        }
        var showRequest = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, ShowEventName);
        new Thread(() => { while (showRequest.WaitOne()) Dispatcher.Invoke(ShowCentered); })
            { IsBackground = true, Name = "show-request" }.Start();
        var panelRequest = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, PanelEventName);
        new Thread(() => { while (panelRequest.WaitOne()) Dispatcher.Invoke(() => _flyout?.Toggle()); })
            { IsBackground = true, Name = "panel-request" }.Start();

        base.OnStartup(e);
        Log.Info("OnStartup");
        DispatcherUnhandledException += (_, ev) =>
        {
            Log.Info("UI crash: " + ev.Exception);
            ev.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
            Log.Info("Fatal: " + ev.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        { Log.Info("Task crash: " + ev.Exception); ev.SetObserved(); };
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

        _main = new MainWindow(Devices);
        _main.Hide();
        _flyout = new TrayFlyout(Devices, () => _windowsBattery, ShowCentered);
        _main.IsVisibleChanged += (_, _) => ScheduleTrim();
        _flyout.IsVisibleChanged += (_, _) => ScheduleTrim();

        SetupTray();

        bool minimized = e.Args.Contains("--minimized");
        if (!minimized) ShowCentered();

        // Auto-connect remembered devices (no manual selection screen)
        _ = Task.Run(async () =>
        {
            await Devices.AutoConnectAsync();
            Dispatcher.Invoke(() =>
            {
                UpdateTrayText();
                if (Devices.ConnectedDevices.Count == 0 && !minimized)
                    ShowCentered(); // first run: show Add-device UI
            });
        });
        Devices.Changed += () => Dispatcher.Invoke(() => { UpdateBattery(); WatchActive(); });
        Devices.PropertyChanged += (_, ev) =>
        {
            if (ev.PropertyName == nameof(DeviceManager.ActiveDevice)) Dispatcher.BeginInvoke(WatchActive);
        };

        // Battery: refresh tooltip + low-battery check every minute, also while the
        // phone holds the buds (Windows' own battery reading then).
        _batteryTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _batteryTimer.Tick += (_, _) => UpdateBattery();
        _batteryTimer.Start();

        _calls.CallStateChanged += OnCallStateChanged;
        _games.GameStateChanged += OnGameStateChanged;
        // Only watch the microphone and the games when an option uses them.
        _calls.Wanted = () => (Devices.CallEq || Devices.CallTransparency) && Devices.Remembered.Count > 0;
        _games.Wanted = () => Devices.GameLowLag && Devices.Remembered.Count > 0;
        _foreground.Changed += app => Dispatcher.BeginInvoke(() => OnForegroundChanged(app));
        _audioSwitch = new AudioAutoSwitch(Devices);
        _audioSwitch.Arrived += (mac, name) => Dispatcher.BeginInvoke(async () =>
        {
            Devices.ClearRetryDelay(); // back in Windows: reconnect without waiting
            // Give the control link a few seconds to bring the per-bud battery;
            // after that, Windows' single battery value will do.
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                var d = Devices.ConnectedDevices.FirstOrDefault(x => x.Mac == mac && x.Connected);
                if (d?.BatteryLeft != null || d?.BatteryRight != null) break;
            }
            ShowArrived(mac, name);
        });
        _ = NowPlaying.InitAsync();
        _ = CheckForUpdateAsync();
        _updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(24) };
        _updateTimer.Tick += (_, _) => _ = CheckForUpdateAsync();
        _updateTimer.Start();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, ev) =>
        {
            if (ev.Category == Microsoft.Win32.UserPreferenceCategory.General)
                Dispatcher.Invoke(() => { _trayIconLabel = ""; UpdateTrayText(); });
        };
        await Task.CompletedTask;
    }

    // ----- update check (GitHub release of this fork) -----
    private System.Windows.Threading.DispatcherTimer? _updateTimer;
    public bool UpdateAvailable { get; private set; }

    private async Task CheckForUpdateAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(20)); // let startup and the buds settle first
        if (await UpdateCheck.IsUpdateAvailableAsync() != true || UpdateAvailable) return;
        UpdateAvailable = true;
        _main?.SetUpdateAvailable(true);
        _tray?.ShowBalloonTip(6000, Loc.T("Update available"),
            Loc.T("A newer NothingBuds is on GitHub. Open Settings to download it."),
            System.Windows.Forms.ToolTipIcon.Info);
    }

    // ----- dot-matrix pop-up when the noise mode or EQ changes -----
    private ChangeOverlay? _overlay;
    private NothingBuds.Bluetooth.EarDevice? _watched;
    private DateTime _linkUpAt = DateTime.MinValue;
    private NothingBuds.Bluetooth.AncMode? _shownAnc;
    private int? _shownEq;

    private void WatchActive()
    {
        var a = Devices.ActiveDevice;
        if (a == _watched) return;
        if (_watched != null) _watched.PropertyChanged -= OnBudsChanged;
        _watched = a;
        Baseline();
        if (a != null) a.PropertyChanged += OnBudsChanged;
    }

    private void OnBudsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        string? p = e.PropertyName;
        if (p == "Connected") Dispatcher.BeginInvoke(Baseline);
        else if (p is "Anc" or "EqValue") Dispatcher.BeginInvoke(() => MaybeFlash(p));
    }

    // What the buds report right after (re)connecting is the starting point, not a change.
    private void Baseline()
    {
        _linkUpAt = DateTime.UtcNow;
        _shownAnc = _watched?.Anc;
        _shownEq = _watched?.EqValue;
    }

    /// <summary>Pops up only for real changes made away from the window and the panel,
    /// never for the values that stream in right after connecting.</summary>
    private void MaybeFlash(string prop)
    {
        var d = Devices.ActiveDevice;
        if (d == null || !d.Connected) return;
        bool settling = DateTime.UtcNow - _linkUpAt < TimeSpan.FromSeconds(5);
        string big;
        if (prop == "Anc")
        {
            bool changed = _shownAnc != d.Anc;
            _shownAnc = d.Anc;
            if (!changed || settling) return;
            big = d.Anc switch
            {
                NothingBuds.Bluetooth.AncMode.Transparency => Loc.T("TRANSPARENCY"),
                NothingBuds.Bluetooth.AncMode.Off => Loc.T("NOISE CONTROL OFF"),
                _ => $"ANC · {Loc.T(d.Anc.ToString()).ToUpperInvariant()}",
            };
        }
        else
        {
            bool changed = _shownEq != d.EqValue;
            _shownEq = d.EqValue;
            if (!changed || settling) return;
            var label = Loc.T(d.EqOptions.FirstOrDefault(o => o.Value == d.EqValue)?.Label ?? "Custom");
            big = $"EQ · {label.ToUpperInvariant()}";
        }
        // A minimized window can still count as "active", so look at what's really on screen.
        bool windowInFront = _main is { IsActive: true, IsVisible: true }
                             && _main.WindowState != System.Windows.WindowState.Minimized;
        bool show = Devices.ChangePopup && !windowInFront && _flyout?.IsVisible != true;
        Log.Info($"Pop-up: {big} {(show ? "shown" : "skipped (window in front or turned off)")}");
        if (show) Bubble(big, d.DisplayName);
    }

    private bool WindowInFront() =>
        _main is { IsActive: true, IsVisible: true } && _main.WindowState != System.Windows.WindowState.Minimized;

    private void Bubble(string big, string small, bool alert = false)
    {
        _overlay ??= new ChangeOverlay();
        _overlay.Flash(big, small, alert);
    }

    /// <summary>"CONNECTED" with the battery, when the buds come up in Windows.</summary>
    private void ShowArrived(string mac, string name)
    {
        if (!Devices.ChangePopup || WindowInFront() || _flyout?.IsVisible == true) return;
        var d = Devices.ConnectedDevices.FirstOrDefault(x => x.Mac == mac && x.Connected);
        string small;
        if (d != null && (d.BatteryLeft.HasValue || d.BatteryRight.HasValue))
        {
            static string P(int? v) => v.HasValue ? $"{v}%" : "-";
            small = (Loc.French ? $"G {P(d.BatteryLeft)}   D {P(d.BatteryRight)}" : $"L {P(d.BatteryLeft)}   R {P(d.BatteryRight)}")
                    + (d.BatteryCase.HasValue ? $"   {Loc.T("Case")} {d.BatteryCase}%" : "");
        }
        else small = WindowsBattery.Read(mac) is int w ? $"{w}%" : (d?.DisplayName ?? name);
        Log.Info($"Pop-up: CONNECTED {small}");
        Bubble(Loc.T("CONNECTED"), small);
    }

    // ----- battery (tooltip + low-battery notifications) -----
    private System.Windows.Threading.DispatcherTimer? _batteryTimer;
    private const int LowBattery = 15, BatteryRearm = 20;
    private readonly HashSet<string> _lowWarned = new();
    private int? _windowsBattery;

    private void UpdateBattery()
    {
        var a = Devices.ActiveDevice;
        if (a != null && a.Connected)
        {
            _windowsBattery = null;
            CheckLow("left", "Left earbud", a.BatteryLeft, a.ChargingLeft);
            CheckLow("right", "Right earbud", a.BatteryRight, a.ChargingRight);
            int? lowest = new[] { a.BatteryLeft, a.BatteryRight }.Where(v => v.HasValue).Min();
            bool charging = a.ChargingLeft || a.ChargingRight;
            Devices.Battery.Sample(a.Mac, lowest, charging);
            CheckFull("buds", "Earbuds", lowest, charging);
            CheckFull("case", "Case", a.BatteryCase, a.ChargingCase);
        }
        else if (Devices.Remembered.Count > 0)
        {
            var mac = Devices.Remembered.OrderByDescending(r => r.LastConnected).First().Mac;
            _windowsBattery = WindowsBattery.Read(mac);
            CheckLow("buds", "Earbuds", _windowsBattery, false);
            Devices.Battery.Sample(mac, _windowsBattery, false);
        }
        UpdateTrayText();
        if (_flyout?.IsVisible == true) _flyout.Refresh();
    }

    private void CheckLow(string key, string label, int? level, bool charging)
    {
        if (level is not int v) return;
        if (charging || v >= BatteryRearm) { _lowWarned.Remove(key); return; }
        if (v > LowBattery || !_lowWarned.Add(key)) return;
        Log.Info($"Low battery: {label} {v}%");
        string name = Devices.ActiveDevice?.DisplayName ?? "NothingBuds";
        // The dot-matrix pop-up, red; the Windows notification if pop-ups are off.
        string side = key switch { "left" => Loc.T("LEFT"), "right" => Loc.T("RIGHT"), _ => Loc.T("BUDS") };
        if (Devices.ChangePopup) Bubble($"{side} · {v}%", $"{name} · {Loc.T("low battery")}", alert: true);
        else _tray?.ShowBalloonTip(8000, Loc.T("Low battery"),
            Loc.French ? $"{Loc.T(label)} : {v} % restants. Range-les dans le boîtier."
                       : $"{label}: {v}% left. Time to put them in the case.",
            System.Windows.Forms.ToolTipIcon.Warning);
    }

    // Notifies once when something that was seen charging reaches 100 %.
    private readonly HashSet<string> _chargingSeen = new();
    private void CheckFull(string key, string label, int? level, bool charging)
    {
        if (level is not int v) return;
        if (v < 100) { if (charging) _chargingSeen.Add(key); return; }
        if (!_chargingSeen.Remove(key) || !Devices.ChargeNotify) return;
        Log.Info($"Fully charged: {label}");
        _tray?.ShowBalloonTip(6000, Loc.T("Fully charged"), $"{Loc.T(label)} : 100 %.", System.Windows.Forms.ToolTipIcon.Info);
    }

    // ----- per-app sound profiles -----
    private readonly ForegroundWatcher _foreground = new();
    private AudioAutoSwitch? _audioSwitch;
    public BudsRadar Radar { get; } = new();
    private AppProfile? _activeProfile;
    private (NothingBuds.Bluetooth.AncMode Anc, int Eq, bool LowLag)? _beforeProfile;
    private bool _profileBusy;

    private async void OnForegroundChanged(string app)
    {
        if (_profileBusy || _calls.InCall || Devices.Remembered.Count == 0) return;
        // Our own window: keep whatever is applied (you may be editing the profile).
        if (app.Equals("NothingBuds", StringComparison.OrdinalIgnoreCase)) return;
        var p = Devices.Profiles.FirstOrDefault(x => x.App.Equals(app, StringComparison.OrdinalIgnoreCase));
        if (p == _activeProfile) return;
        _profileBusy = true;
        try
        {
            var leaving = _activeProfile;
            var before = _beforeProfile;
            _activeProfile = p;
            await Devices.RunOnBudsAsync(async d =>
            {
                if (leaving != null && before is var (anc, eq, lag))
                {
                    if (leaving.Anc != null && d.Anc != anc) await d.SetAncAsync(anc);
                    if (leaving.Eq != null && d.EqValue != eq) await d.SetEqAsync(eq);
                    if (leaving.LowLag != null && d.Latency != lag) await d.SetLatencyAsync(lag);
                    Log.Info($"Profile {leaving.App} left, settings restored");
                }
                _beforeProfile = p == null ? null : (d.Anc, d.EqValue, d.Latency);
                if (p == null) return;
                if (p.Anc is NothingBuds.Bluetooth.AncMode a && d.Anc != a) await d.SetAncAsync(a);
                if (p.Eq is int e && d.EqValue != e) await d.SetEqAsync(e);
                if (p.LowLag is bool l && d.Latency != l) await d.SetLatencyAsync(l);
                Log.Info($"Profile {p.App} applied");
            });
        }
        finally { _profileBusy = false; }
    }

    // ----- low lag while gaming -----
    private readonly GameWatcher _games = new();
    private bool _latencyByGame;

    private async void OnGameStateChanged(bool inGame, string? game)
    {
        if (Devices.Remembered.Count == 0) return;
        if (inGame && Devices.GameLowLag)
        {
            await Devices.RunOnBudsAsync(async d =>
            {
                if (d.Latency) return; // already on: leave it on afterwards too
                _latencyByGame = true;
                await d.SetLatencyAsync(true);
                Log.Info($"Low lag on for {game}");
            });
        }
        else if (!inGame && _latencyByGame)
        {
            _latencyByGame = false;
            await Devices.RunOnBudsAsync(d => d.SetLatencyAsync(false));
            Log.Info("Low lag restored to off");
        }
    }

    // ----- voice EQ during calls -----
    private readonly CallWatcher _calls = new();
    private int? _eqBeforeCall;
    private NothingBuds.Bluetooth.AncMode? _ancBeforeCall;

    private async void OnCallStateChanged(bool inCall)
    {
        if ((!Devices.CallEq && !Devices.CallTransparency) || Devices.Remembered.Count == 0) return;
        if (inCall)
        {
            await Devices.RunOnBudsAsync(async d =>
            {
                if (Devices.CallTransparency && d.Profile.HasAnc &&
                    d.Anc != NothingBuds.Bluetooth.AncMode.Transparency)
                {
                    _ancBeforeCall = d.Anc;
                    await d.SetAncAsync(NothingBuds.Bluetooth.AncMode.Transparency);
                    Log.Info($"Call ANC: {_ancBeforeCall} -> Transparency");
                }
                if (!Devices.CallEq) return;
                int voice = d.ActiveEq == NothingBuds.Bluetooth.EqStyle.Listening
                    ? (int)NothingBuds.Bluetooth.ListeningPreset.Vocals : 1; // legacy "Voice"
                if (d.EqValue == voice) return; // already voice: nothing to restore later
                _eqBeforeCall = d.EqValue;
                await d.SetEqAsync(voice);
                Log.Info($"Call EQ: {_eqBeforeCall} -> {voice}");
            });
        }
        else if (_eqBeforeCall.HasValue || _ancBeforeCall.HasValue)
        {
            int? eq = _eqBeforeCall;
            var anc = _ancBeforeCall;
            _eqBeforeCall = null;
            _ancBeforeCall = null;
            await Devices.RunOnBudsAsync(async d =>
            {
                if (eq is int e) await d.SetEqAsync(e);
                if (anc is NothingBuds.Bluetooth.AncMode m) await d.SetAncAsync(m);
            });
            Log.Info($"Call settings restored: eq={eq} anc={anc}");
        }
    }

    private void SetupTray()
    {
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = MakeTrayIcon("N", false, out _trayIconHandle),
            Text = "NothingBuds",
            Visible = true,
        };
        // Left click: quick panel. Double click: the full window.
        _tray.MouseClick += (_, ev) =>
        {
            if (ev.Button == System.Windows.Forms.MouseButtons.Left)
                Dispatcher.Invoke(() => _flyout?.Toggle());
        };
        _tray.MouseDoubleClick += (_, ev) =>
        {
            if (ev.Button == System.Windows.Forms.MouseButtons.Left)
                Dispatcher.Invoke(() => { _flyout?.Hide(); ShowCentered(); });
        };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add(Loc.T("Open"), null, (_, _) => Dispatcher.Invoke(ShowCentered));
        // Noise control straight from the tray (borrows the buds if the phone has them)
        var ancItems = new (string Label, NothingBuds.Bluetooth.AncMode Mode)[]
        {
            (Loc.T("Noise cancelling"), NothingBuds.Bluetooth.AncMode.High),
            (Loc.T("Adaptive"), NothingBuds.Bluetooth.AncMode.Adaptive),
            (Loc.T("Transparency"), NothingBuds.Bluetooth.AncMode.Transparency),
            (Loc.T("Off"), NothingBuds.Bluetooth.AncMode.Off),
        }.Select(x =>
        {
            var item = new System.Windows.Forms.ToolStripMenuItem(x.Label) { Tag = x.Mode };
            item.Click += async (_, _) =>
            {
                bool ok = await Devices.RunOnBudsAsync(d => d.SetAncAsync(x.Mode));
                if (!ok) _tray?.ShowBalloonTip(4000, "NothingBuds", "Couldn't reach the buds (phone app open?).",
                    System.Windows.Forms.ToolTipIcon.Info);
            };
            return item;
        }).ToList();
        foreach (var item in ancItems) menu.Items.Add(item);
        menu.Opening += (_, _) =>
        {
            var a = Devices.ActiveDevice;
            bool known = a != null && a.Connected;
            foreach (var item in ancItems)
                item.Checked = known && a!.Anc == (NothingBuds.Bluetooth.AncMode)item.Tag!;
        };
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(Loc.T("Refresh"), null, async (_, _) => { Devices.Resume(); await Devices.RefreshActiveAsync(); });
        menu.Items.Add(Loc.T("Hand over to phone"), null, (_, _) => Dispatcher.Invoke(() => { Devices.Release(); HideToTray(); }));
        menu.Items.Add(Loc.T("Take buds back"), null, (_, _) => Devices.Resume());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(Loc.T("Quit"), null, (_, _) => Dispatcher.Invoke(Quit));
        _tray.ContextMenuStrip = menu;
    }

    private void UpdateTrayText()
    {
        if (_tray == null) return;
        var a = Devices.ActiveDevice;
        string win = _windowsBattery is int wb ? $" ({wb}%)" : "";
        string left = Devices.Battery.TimeLeft() is TimeSpan t
            ? (Loc.French ? $" - {BatteryTracker.Format(t, true)} restantes" : $" - {BatteryTracker.Format(t, true)} left") : "";
        _tray.Text = Devices.Released ? $"NothingBuds - {(Loc.French ? "partagé avec le téléphone" : "shared with phone")}{win}"
            : a != null && a.Connected
            ? $"{a.DisplayName} - L {a.BatteryLeft?.ToString() ?? "-"}% R {a.BatteryRight?.ToString() ?? "-"}%{left}"
            : $"NothingBuds - {(Loc.French ? "déconnecté" : "disconnected")}{win}";
        if (_tray.Text.Length >= 64) _tray.Text = _tray.Text[..63];
        UpdateTrayIcon(a);
    }

    // ----- battery % drawn in the tray icon -----
    private IntPtr _trayIconHandle;
    private string _trayIconLabel = "N";

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>Shows the lowest bud's battery in the icon ("N" when unknown).</summary>
    private void UpdateTrayIcon(NothingBuds.Bluetooth.EarDevice? a)
    {
        if (_tray == null) return;
        int? level = a != null && a.Connected
            ? new[] { a.BatteryLeft, a.BatteryRight }.Where(v => v.HasValue).Min()
            : _windowsBattery;
        // Capped at 99: three digits are unreadable at tray size (tooltip keeps the exact value).
        string label = level is int v ? Math.Min(v, 99).ToString() : "N";
        bool low = level is int lv && lv <= LowBattery;
        string key = label + (low ? "!" : "");
        if (key == _trayIconLabel) return;
        _trayIconLabel = key;
        var old = _tray.Icon;
        IntPtr oldHandle = _trayIconHandle;
        _tray.Icon = MakeTrayIcon(label, low, out _trayIconHandle);
        old?.Dispose();
        if (oldHandle != IntPtr.Zero) DestroyIcon(oldHandle);
    }

    public void ShowCentered()
    {
        if (_main == null) return;
        if (!_main.IsVisible) _main.Show();
        _main.WindowState = System.Windows.WindowState.Normal;
        _main.ShowInTaskbar = true;
        _main.Activate();
        // Center on the screen containing the cursor (multi-monitor safe)
        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var area = screen.WorkingArea;
        var src = System.Windows.PresentationSource.FromVisual(_main);
        double scaleX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        double scaleY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        // The window takes the height of the current tab, never more than the screen: on a
        // small or high-scale display the title bar would otherwise sit above the top edge.
        double areaW = area.Width / scaleX, areaH = area.Height / scaleY;
        _main.MaxHeight = areaH - 16;
        _main.SizeToContent = System.Windows.SizeToContent.Height;
        _main.Width = Math.Min(_main.Width, areaW - 16);
        _main.UpdateLayout();
        _main.Left = area.Left / scaleX + (areaW - _main.Width) / 2;
        _main.Top = Math.Max(area.Top / scaleY, area.Top / scaleY + (areaH - _main.ActualHeight) / 2);
        if (!_keepOnScreenHooked)
        {
            _keepOnScreenHooked = true;
            _main.SizeChanged += (_, _) => KeepOnScreen();
        }
        Log.Info($"ShowCentered: cursor={System.Windows.Forms.Cursor.Position} area={area} scale={scaleX:F2} -> {_main.Left:F0},{_main.Top:F0} {_main.Width:F0}x{_main.Height:F0}");
        _main.Topmost = true; _main.Topmost = false;
        _main.Focus();
    }

    private bool _keepOnScreenHooked;

    /// <summary>A taller tab grows the window downwards: slide it up if it would leave the screen.</summary>
    private void KeepOnScreen()
    {
        if (_main == null || !_main.IsVisible || _main.WindowState != System.Windows.WindowState.Normal) return;
        var src = System.Windows.PresentationSource.FromVisual(_main);
        double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        var handle = new System.Windows.Interop.WindowInteropHelper(_main).Handle;
        var area = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        double bottom = (area.Top + area.Height) / sy, top = area.Top / sy;
        if (_main.Top + _main.ActualHeight > bottom)
            _main.Top = Math.Max(top, bottom - _main.ActualHeight);
    }

    public void HideToTray() => _main?.Hide();

    // Once nothing is on screen, give the memory used to draw the window back to Windows.
    // It comes back by itself the next time the window opens, so nothing is lost.
    private System.Windows.Threading.DispatcherTimer? _trimTimer;
    private void ScheduleTrim()
    {
        _trimTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _trimTimer.Stop();
        _trimTimer.Tick -= TrimTick;
        _trimTimer.Tick += TrimTick;
        if (_main?.IsVisible != true && _flyout?.IsVisible != true) _trimTimer.Start();
    }
    private void TrimTick(object? sender, EventArgs e)
    {
        _trimTimer?.Stop();
        if (_main?.IsVisible == true || _flyout?.IsVisible == true) return;
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers();
        try { using var p = System.Diagnostics.Process.GetCurrentProcess(); SetProcessWorkingSetSize(p.Handle, -1, -1); } catch { }
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);

    // 3x5 dot-matrix digits (Nothing style). Each row is 3 bits, left to right.
    private static readonly int[][] DotDigits =
    {
        new[] { 7, 5, 5, 5, 7 }, new[] { 2, 6, 2, 2, 7 }, new[] { 7, 1, 7, 4, 7 }, new[] { 7, 1, 7, 1, 7 },
        new[] { 5, 5, 7, 1, 1 }, new[] { 7, 4, 7, 1, 7 }, new[] { 7, 4, 7, 5, 7 }, new[] { 7, 1, 1, 1, 1 },
        new[] { 7, 5, 7, 5, 7 }, new[] { 7, 5, 7, 1, 7 },
    };

    /// <summary>True when the taskbar uses the light theme (dots must then be dark).</summary>
    private static bool TaskbarIsLight()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    /// <summary>Tray glyph: battery % as dot-matrix digits on a transparent background
    /// (white on a dark taskbar, black on a light one, signal red when low), or the
    /// brand "N" tile with its red dot when the level is unknown.</summary>
    private static System.Drawing.Icon MakeTrayIcon(string label, bool low, out IntPtr handle)
    {
        var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.Transparent);
            var red = System.Drawing.Color.FromArgb(215, 25, 33);
            if (label.All(char.IsDigit))
            {
                var ink = low ? System.Drawing.Color.FromArgb(255, 70, 85)
                    : TaskbarIsLight() ? System.Drawing.Color.FromArgb(20, 20, 22)
                    : System.Drawing.Color.FromArgb(242, 242, 242);
                using var dot = new System.Drawing.SolidBrush(ink);
                const float pitch = 4.4f, d = 3.6f;
                int cols = label.Length * 3 + (label.Length - 1);
                float x0 = (32 - cols * pitch) / 2, y0 = (32 - 5 * pitch) / 2;
                for (int i = 0; i < label.Length; i++)
                {
                    int[] rows = DotDigits[label[i] - '0'];
                    for (int r = 0; r < 5; r++)
                        for (int c = 0; c < 3; c++)
                            if (((rows[r] >> (2 - c)) & 1) != 0)
                                g.FillEllipse(dot, x0 + (i * 4 + c) * pitch + (pitch - d) / 2,
                                    y0 + r * pitch + (pitch - d) / 2, d, d);
                }
            }
            else
            {
                using var tile = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(6, 8, 10));
                g.FillRectangle(tile, 0, 0, 32, 32);
                using var paper = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(240, 242, 242));
                using var font = new System.Drawing.Font(System.Drawing.FontFamily.GenericSansSerif,
                    17, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
                var sf = new System.Drawing.StringFormat
                {
                    Alignment = System.Drawing.StringAlignment.Center,
                    LineAlignment = System.Drawing.StringAlignment.Center
                };
                g.DrawString(label, font, paper, new System.Drawing.RectangleF(0, 1, 32, 30), sf);
                using var dot = new System.Drawing.SolidBrush(red);
                g.FillEllipse(dot, 23, 3, 6, 6);
            }
        }
        handle = bmp.GetHicon();
        bmp.Dispose();
        return System.Drawing.Icon.FromHandle(handle);
    }

    private void Quit()
    {
        _calls.Dispose();
        _games.Dispose();
        _foreground.Dispose();
        _audioSwitch?.Dispose();
        Radar.Dispose();
        if (_tray != null) _tray.Visible = false;
        Devices.Dispose();
        _tray?.Dispose();
        Shutdown();
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        if (_tray != null) _tray.Visible = false;
        Devices.Dispose();
        base.OnExit(e);
    }
}
