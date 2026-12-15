// App lifecycle: single MainWindow hidden to tray, auto-connect on start,
// left-click tray icon reopens window centered. Close (X), minimize, or
// focus loss hides (taskbar entry only while active); Exit quits.

using NothingBuds.Services;

namespace NothingBuds;

public partial class App : System.Windows.Application
{
    private System.Windows.Forms.NotifyIcon? _tray;
    private MainWindow? _main;
    public DeviceManager Devices { get; } = new();

    // Single instance: two copies would fight over the buds' only control channel.
    // A second launch (Start menu, autostart) just asks the running one to show its window.
    private static System.Threading.Mutex? _instanceMutex;
    private const string ShowEventName = @"Local\NothingBuds.Show";

    protected override async void OnStartup(System.Windows.StartupEventArgs e)
    {
        _instanceMutex = new System.Threading.Mutex(true, @"Local\NothingBuds.Instance", out bool first);
        if (!first)
        {
            try
            {
                using var show = System.Threading.EventWaitHandle.OpenExisting(ShowEventName);
                if (!e.Args.Contains("--minimized")) show.Set();
            }
            catch { }
            Shutdown();
            return;
        }
        var showRequest = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, ShowEventName);
        new Thread(() => { while (showRequest.WaitOne()) Dispatcher.Invoke(ShowCentered); })
            { IsBackground = true, Name = "show-request" }.Start();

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
        Devices.Changed += () => Dispatcher.Invoke(UpdateBattery);

        // Battery: refresh tooltip + low-battery check every minute, also while the
        // phone holds the buds (Windows' own battery reading then).
        _batteryTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _batteryTimer.Tick += (_, _) => UpdateBattery();
        _batteryTimer.Start();

        _calls.CallStateChanged += OnCallStateChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, ev) =>
        {
            if (ev.Category == Microsoft.Win32.UserPreferenceCategory.General)
                Dispatcher.Invoke(() => { _trayIconLabel = ""; UpdateTrayText(); });
        };
        await Task.CompletedTask;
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
        }
        else if (Devices.Remembered.Count > 0)
        {
            var mac = Devices.Remembered.OrderByDescending(r => r.LastConnected).First().Mac;
            _windowsBattery = WindowsBattery.Read(mac);
            CheckLow("buds", "Earbuds", _windowsBattery, false);
        }
        UpdateTrayText();
    }

    private void CheckLow(string key, string label, int? level, bool charging)
    {
        if (level is not int v) return;
        if (charging || v >= BatteryRearm) { _lowWarned.Remove(key); return; }
        if (v > LowBattery || !_lowWarned.Add(key)) return;
        Log.Info($"Low battery: {label} {v}%");
        _tray?.ShowBalloonTip(8000, "Low battery", $"{label}: {v}% left. Time to put them in the case.",
            System.Windows.Forms.ToolTipIcon.Warning);
    }

    // ----- voice EQ during calls -----
    private readonly CallWatcher _calls = new();
    private int? _eqBeforeCall;

    private async void OnCallStateChanged(bool inCall)
    {
        if (!Devices.CallEq || Devices.Remembered.Count == 0) return;
        if (inCall)
        {
            await Devices.RunOnBudsAsync(async d =>
            {
                int voice = d.ActiveEq == NothingBuds.Bluetooth.EqStyle.Listening
                    ? (int)NothingBuds.Bluetooth.ListeningPreset.Vocals : 1; // legacy "Voice"
                if (d.EqValue == voice) return; // already voice: nothing to restore later
                _eqBeforeCall = d.EqValue;
                await d.SetEqAsync(voice);
                Log.Info($"Call EQ: {_eqBeforeCall} -> {voice}");
            });
        }
        else if (_eqBeforeCall is int previous)
        {
            _eqBeforeCall = null;
            await Devices.RunOnBudsAsync(d => d.SetEqAsync(previous));
            Log.Info($"Call EQ restored: {previous}");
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
        _tray.Click += (_, ev) =>
        {
            if (ev is System.Windows.Forms.MouseEventArgs me && me.Button == System.Windows.Forms.MouseButtons.Left)
                Dispatcher.Invoke(ShowCentered);
        };
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowCentered);
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => Dispatcher.Invoke(ShowCentered));
        // Noise control straight from the tray (borrows the buds if the phone has them)
        var ancItems = new (string Label, NothingBuds.Bluetooth.AncMode Mode)[]
        {
            ("Noise cancelling", NothingBuds.Bluetooth.AncMode.High),
            ("Adaptive", NothingBuds.Bluetooth.AncMode.Adaptive),
            ("Transparency", NothingBuds.Bluetooth.AncMode.Transparency),
            ("Off", NothingBuds.Bluetooth.AncMode.Off),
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
        menu.Items.Add("Refresh", null, async (_, _) => { Devices.Resume(); await Devices.RefreshActiveAsync(); });
        menu.Items.Add("Hand over to phone", null, (_, _) => Dispatcher.Invoke(() => { Devices.Release(); HideToTray(); }));
        menu.Items.Add("Take buds back", null, (_, _) => Devices.Resume());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Dispatcher.Invoke(Quit));
        _tray.ContextMenuStrip = menu;
    }

    private void UpdateTrayText()
    {
        if (_tray == null) return;
        var a = Devices.ActiveDevice;
        string win = _windowsBattery is int wb ? $" ({wb}%)" : "";
        _tray.Text = Devices.Released ? $"NothingBuds - shared with phone{win}"
            : a != null && a.Connected
            ? $"NothingBuds - {a.Name} (L:{a.BatteryLeft?.ToString() ?? "-"}% R:{a.BatteryRight?.ToString() ?? "-"}%)"
            : $"NothingBuds - disconnected{win}";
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
        _main.Left = area.Left / scaleX + (area.Width / scaleX - _main.Width) / 2;
        _main.Top = area.Top / scaleY + (area.Height / scaleY - _main.Height) / 2;
        _main.Topmost = true; _main.Topmost = false;
        _main.Focus();
    }

    public void HideToTray() => _main?.Hide();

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
