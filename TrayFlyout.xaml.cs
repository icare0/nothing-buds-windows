// Quick panel shown on a left click on the tray icon: battery, time left and the
// four noise-control modes. Hides as soon as it loses focus, like Windows' own flyouts.

using System.Windows;
using NothingBuds.Bluetooth;
using NothingBuds.Services;

namespace NothingBuds;

public partial class TrayFlyout : Window
{
    private readonly DeviceManager _devices;
    private readonly Func<int?> _windowsBattery;
    private readonly Action _openMain;
    private readonly System.Windows.Threading.DispatcherTimer _tick;
    private DateTime _hiddenAt = DateTime.MinValue;
    private AncMode? _pending; // mode just clicked, shown until the buds confirm it

    public TrayFlyout(DeviceManager devices, Func<int?> windowsBattery, Action openMain)
    {
        InitializeComponent();
        _devices = devices;
        _windowsBattery = windowsBattery;
        _openMain = openMain;
        _tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => Refresh();
        Deactivated += (_, _) => HideFlyout();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) HideFlyout(); };
    }

    /// <summary>Opens above the tray (or closes it if it is already open).</summary>
    public void Toggle()
    {
        // The click that steals focus already hid it: don't reopen on the same click.
        if (IsVisible || DateTime.UtcNow - _hiddenAt < TimeSpan.FromMilliseconds(350))
        {
            HideFlyout();
            return;
        }
        _pending = null;
        Refresh();
        Opacity = 0;
        Show();
        UpdateLayout();
        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var area = screen.WorkingArea;
        var src = PresentationSource.FromVisual(this);
        double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        // Bottom-right of the working area: right above a bottom taskbar, below a top one.
        bool topBar = screen.Bounds.Top < area.Top;
        Left = area.Right / sx - ActualWidth + 4;
        Top = topBar ? area.Top / sy - 4 : area.Bottom / sy - ActualHeight + 4;
        Opacity = 1;
        Activate();
        _tick.Start();
    }

    private void HideFlyout()
    {
        if (!IsVisible) return;
        _tick.Stop();
        _hiddenAt = DateTime.UtcNow;
        Hide();
    }

    public void Refresh()
    {
        var d = _devices.ActiveDevice;
        bool live = d != null && d.Connected;
        NameText.Text = d?.Profile.MarketingName
            ?? _devices.Remembered.OrderByDescending(r => r.LastConnected).FirstOrDefault()?.Name
            ?? "NothingBuds";
        StateText.Text = live ? "Connected" : _devices.Released ? "Shared with phone" : "Not connected";
        StateDot.Opacity = live ? 1 : 0.35;

        if (live)
        {
            LabelL.Text = "LEFT";
            ColR.Visibility = ColC.Visibility = Visibility.Visible;
            Set(ValL, UnitL, d!.BatteryLeft, d.ChargingLeft);
            Set(ValR, UnitR, d.BatteryRight, d.ChargingRight);
            Set(ValC, UnitC, d.BatteryCase, d.ChargingCase);
        }
        else
        {
            // Windows only knows one value (the lowest bud) while the phone has them.
            LabelL.Text = "BUDS";
            ColR.Visibility = ColC.Visibility = Visibility.Hidden;
            Set(ValL, UnitL, _windowsBattery(), false);
        }
        var left = _devices.Battery.TimeLeft();
        RemainingText.Text = left is TimeSpan t ? BatteryTracker.Format(t, false) : "";
        RemainingText.Visibility = left.HasValue ? Visibility.Visible : Visibility.Collapsed;

        AncMode? mode = _pending ?? (live ? d!.Anc : null);
        if (live && _pending == d!.Anc) _pending = null;
        ModeNc.IsChecked = mode is AncMode.High or AncMode.Mid or AncMode.Low;
        ModeAd.IsChecked = mode == AncMode.Adaptive;
        ModeTr.IsChecked = mode == AncMode.Transparency;
        ModeOff.IsChecked = mode == AncMode.Off;
        RefreshNowPlaying();
    }

    private bool _nowBusy;
    private byte[]? _coverShown;
    private async void RefreshNowPlaying()
    {
        if (_nowBusy) return;
        _nowBusy = true;
        try
        {
            var t = await NowPlaying.ReadAsync();
            NowRow.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible;
            if (t == null) return;
            NowTitle.Text = t.Title;
            NowSub.Text = string.IsNullOrEmpty(t.Artist) ? t.App : $"{t.Artist}  ·  {t.App}";
            NowGlyph.Text = t.Playing ? "\uE769" : "\uE768";
            var cover = await NowPlaying.CoverAsync();
            if (!ReferenceEquals(cover, _coverShown))
            {
                _coverShown = cover;
                NowCover.Background = cover == null
                    ? (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("CardBrush")
                    : new System.Windows.Media.ImageBrush(MainWindow.LoadImage(cover)) { Stretch = System.Windows.Media.Stretch.UniformToFill };
                NowCoverGlyph.Visibility = cover == null ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally { _nowBusy = false; }
    }

    private async void NowPrev_Click(object sender, RoutedEventArgs e)
    {
        await NowPlaying.PreviousAsync();
        await Task.Delay(400);
        RefreshNowPlaying();
    }

    private async void NowNext_Click(object sender, RoutedEventArgs e)
    {
        await NowPlaying.NextAsync();
        await Task.Delay(400);
        RefreshNowPlaying();
    }

    private async void NowPlay_Click(object sender, RoutedEventArgs e)
    {
        await NowPlaying.PlayPauseAsync();
        await Task.Delay(300);
        RefreshNowPlaying();
    }

    private static void Set(System.Windows.Documents.Run val, System.Windows.Documents.Run unit, int? v, bool charging)
    {
        val.Text = v?.ToString() ?? "—";
        unit.Text = !v.HasValue ? "" : charging ? "% +" : "%";
    }

    private async void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.RadioButton rb ||
            !Enum.TryParse<AncMode>(rb.Tag as string, out var mode)) return;
        _pending = mode;
        bool ok = await _devices.RunOnBudsAsync(dev => dev.SetAncAsync(mode));
        if (!ok)
        {
            _pending = null;
            StateText.Text = "Couldn't reach the buds";
        }
        Refresh();
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        _openMain();
    }
}
