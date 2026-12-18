using NothingBuds.Bluetooth;
using NothingBuds.Services;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace NothingBuds;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private readonly DeviceManager _devices;
    private EarDevice? _bound;
    private bool _syncing;
    private List<ScannedDevice> _lastScan = new();

    public MainWindow(DeviceManager devices)
    {
        _devices = devices;
        InitializeComponent();
        Services.Loc.Apply(this); PaintRadar(null);
        // A click anywhere outside the name being edited saves it, like renaming a file.
        PreviewMouseDown += (_, _) => { if (_renameBox != null && !_renameBox.IsMouseOver) FinishRename(true); };
        Deactivated += (_, _) => { if (_renameBox != null) FinishRename(true); };
        SourceInitialized += (_, _) =>
        {
            // Dark title bar to match the app + Windows dark theme
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, 4);
            }
            catch { }
        };

        _syncing = true;
        try { AutoStartCheck.IsChecked = AutoStart.IsEnabled(); } catch { }
        ShareCheck.IsChecked = _devices.ShareWithPhone;
        ChangePopupCheck.IsChecked = _devices.ChangePopup;
        SetUpdateAvailable(((App)System.Windows.Application.Current).UpdateAvailable);
        CallEqCheck.IsChecked = _devices.CallEq;
        CallAncCheck.IsChecked = _devices.CallTransparency;
        GameLagCheck.IsChecked = _devices.GameLowLag;
        ChargeNotifyCheck.IsChecked = _devices.ChargeNotify;
        SoundFollowsCheck.IsChecked = _devices.SoundFollowsBuds;
        _syncing = false;
        InitProfileEditor();
        InitNowPlaying();

        _devices.Changed += RefreshAll;
        _devices.ConnectedDevices.CollectionChanged += (_, _) =>
            Dispatcher.Invoke(RefreshAll);
        Closing += (_, e) =>
        {
            e.Cancel = true;
            ShowInTaskbar = false;
            Hide(); // background tray app: X hides, Quit exits
        };
        // Minimize or X hides to tray; tray reopens (and refreshes). Focus loss no longer
        // hides the window: a notification or a click elsewhere made it vanish mid-connect.
        Activated += (_, _) =>
        {
            ShowInTaskbar = true;
            _devices.Resume(); // phone-sharing: take the control channel back while visible
            RefreshIfStale();
        };
        IsVisibleChanged += (_, _) => _devices.WindowVisible = IsVisible;
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
                ShowInTaskbar = false;
                Hide();
            }
        };
        ScanResults.MouseDoubleClick += ScanResults_DoubleClick;

        RefreshAll();
    }

    private void RefreshAll()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(RefreshAll); return; }

        // Multi-device switch: only visible with 2+ connected (mobile-app style)
        var connected = _devices.ConnectedDevices.ToList();
        DeviceSwitcherPanel.Visibility =
            connected.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        _syncing = true;
        try
        {
            DeviceCombo.ItemsSource = null;
            DeviceCombo.ItemsSource = connected;
            DeviceCombo.SelectedItem = _devices.ActiveDevice;
        }
        finally { _syncing = false; }

        FillRemembered();

        var active = _devices.ActiveDevice;
        if (_bound != active)
        {
            if (_bound != null) _bound.PropertyChanged -= Active_Changed;
            _bound = active;
            if (_bound != null) _bound.PropertyChanged += Active_Changed;
        }
        UpdateFromDevice();
    }

    private Dictionary<string, string>? _btNames;
    private HashSet<string>? _localMacs;

    /// <summary>"Also connected: My Phone" from the sources the buds announced this session.</summary>
    private string DescribeSources(IReadOnlyList<string> macs)
    {
        if (macs.Count == 0) return "";
        _localMacs ??= PairedScanner.GetLocalAdapterMacs();
        _btNames ??= PairedScanner.GetPairedDevices()
            .GroupBy(x => x.Mac).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
        var names = macs.Select(m =>
            _localMacs.Contains(m) ? "this PC"
            : _btNames.TryGetValue(m, out var n) && n != m ? n
            : "another device").ToList();
        names.Remove("this PC");
        if (names.Count == 0) return "";
        return Services.Loc.T("Also connected: ") + string.Join(", ", names.Distinct());
    }

    private void Active_Changed(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.Invoke(UpdateFromDevice);

    private void UpdateFromDevice()
    {
        var d = _devices.ActiveDevice;
        _syncing = true;
        try
        {
            bool live = d?.Connected == true;
            DeviceControls.IsEnabled = live;
            PageSound.IsEnabled = live;
            FindCard.IsEnabled = live;
            if (d == null)
            {
                DeviceNameText.Text = Services.Loc.T("My devices");
                StatusText.Text = Services.Loc.T(_devices.State);
                FirmwareText.Text = Services.Loc.T("Firmware: -");
                SourcesText.Visibility = Visibility.Collapsed;
                BattLRun.Text = BattRRun.Text = "-";
                BattLUnit.Text = BattRUnit.Text = "";
                BattBarL.Value = BattBarR.Value = 0;
                BattCaseText.Text = "";
                RemainingText.Text = "";
                AncSub.Text = "-";
                BassSub.Text = "-";
                return;
            }
            var p = d.Profile;
            DeviceNameText.Text = d.DisplayName;
            StatusText.Text = Services.Loc.T(live ? "Connected" : "Disconnected, retrying…");
            FirmwareText.Text = Services.Loc.T(string.IsNullOrEmpty(d.Firmware) ? "Firmware: -" : $"Firmware: {d.Firmware}")
                + (string.IsNullOrEmpty(d.SerialNumber) ? "" : $"  ·  S/N {d.SerialNumber}");
            string sources = DescribeSources(d.Sources);
            SourcesText.Text = sources;
            SourcesText.Visibility = live && sources.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            BattLRun.Text = Batt(d.BatteryLeft);
            BattLUnit.Text = BattUnit(d.BatteryLeft, d.ChargingLeft);
            BattRRun.Text = Batt(d.BatteryRight);
            BattRUnit.Text = BattUnit(d.BatteryRight, d.ChargingRight);
            BattBarL.Value = d.BatteryLeft ?? 0;
            BattBarR.Value = d.BatteryRight ?? 0;
            // The buds only report the case battery while at least one bud sits in it.
            BattCaseText.Text = d.BatteryCase.HasValue
                ? $"{Services.Loc.T("Case")}  {d.BatteryCase}%{(d.ChargingCase ? "  ·  " + Services.Loc.T("charging") : "")}"
                : live ? Services.Loc.T("Case  ·  place a bud inside to read it") : "";

            var timeLeft = _devices.Battery.TimeLeft();
            RemainingText.Text = live && timeLeft is TimeSpan tl ? Services.BatteryTracker.Format(tl, false) : "";

            // Feature gating per model profile.
            NoiseCard.Visibility = p.HasAnc ? Visibility.Visible : Visibility.Collapsed;
            BassCard.Visibility = p.HasBass ? Visibility.Visible : Visibility.Collapsed;
            InEarCheck.Visibility = p.HasInEar ? Visibility.Visible : Visibility.Collapsed;
            PersonalAncCheck.Visibility = p.HasPersonalAnc ? Visibility.Visible : Visibility.Collapsed;

            SyncDual(d, live);
            UpdateHeroImages(d);
            SetAnc(d.Anc);
            AncSub.Text = AncSubtitle(d.Anc);
            SyncEqGrid(d);
            UpdateEqLayout(d);
            BassEnable.IsChecked = d.BassEnabled;
            PaintBass(d.BassLevel, d.BassEnabled);
            BassSub.Text = d.BassEnabled ? $"{Services.Loc.T("On")} · {(Services.Loc.French ? "Niveau" : "Level")} {d.BassLevel}" : Services.Loc.T("Off");
            RingL.Content = Services.Loc.T(d.RingingLeft ? "Stop left" : "Ring left");
            RingR.Content = Services.Loc.T(d.RingingRight ? "Stop right" : "Ring right");
            InEarCheck.IsChecked = d.InEar;
            PersonalAncCheck.IsChecked = d.PersonalAnc;
            LatencyCheck.IsChecked = d.Latency;
        }
        finally { _syncing = false; }
    }

    private string _dotsFor = "";
    private void UpdateHeroImages(EarDevice d)
    {
        var p = d.Profile;
        bool single = p.SingleImage;
        BudPairGrid.Visibility = (p.ImagePrefix != null && !single) ? Visibility.Visible : Visibility.Collapsed;
        BudImgSingle.Visibility = (p.ImagePrefix != null && single) ? Visibility.Visible : Visibility.Collapsed;
        ColorRow.Visibility = p.ImagePrefix == null ? Visibility.Collapsed : Visibility.Visible;
        if (p.ImagePrefix == null) { ColorDots.Children.Clear(); _dotsFor = ""; return; }
        if (!single)
        {
            SetImage(BudImgL, d.ImageLeft);
            SetImage(BudImgR, d.ImageRight);
        }
        else SetImage(BudImgSingle, d.ImageSingle);
        string key = d.Mac + "|" + p.ModelId + "|" + d.SelectedColor;
        if (key != _dotsFor) { BuildColorDots(d); _dotsFor = key; }
    }

    private static void SetImage(System.Windows.Controls.Image img, string? rel)
    {
        try
        {
            if ((img.Tag as string) == rel) return;
            img.Tag = rel;
            img.Source = rel == null ? null
                : new System.Windows.Media.Imaging.BitmapImage(
                    new Uri($"pack://application:,,,/{rel}"));
        }
        catch { img.Source = null; }
    }

    private void BuildColorDots(EarDevice d)
    {
        ColorDots.Children.Clear();
        var colors = d.Profile.Colors;
        if (colors.Length <= 1) return;
        foreach (string c in colors)
        {
            string color = c; // closure copy
            var btn = new System.Windows.Controls.Button
            {
                Width = 26, Height = 26, Margin = new Thickness(2, 0, 2, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = color,
                MinHeight = 0, Padding = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
            };
            // Flat template: skip the global pill-button chrome.
            var root = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
            root.SetValue(System.Windows.Controls.Border.BackgroundProperty,
                System.Windows.Media.Brushes.Transparent);
            var presenter = new FrameworkElementFactory(typeof(System.Windows.Controls.ContentPresenter));
            presenter.SetValue(System.Windows.Controls.ContentPresenter.HorizontalAlignmentProperty,
                System.Windows.HorizontalAlignment.Center);
            presenter.SetValue(System.Windows.Controls.ContentPresenter.VerticalAlignmentProperty,
                System.Windows.VerticalAlignment.Center);
            root.AppendChild(presenter);
            btn.Template = new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.Button))
            {
                VisualTree = root,
            };
            var ring = new System.Windows.Controls.Border
            {
                Width = 24, Height = 24, CornerRadius = new System.Windows.CornerRadius(12),
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(color == d.SelectedColor ? 2 : (NeedsOutline(color) ? 1 : 0)),
                BorderBrush = color == d.SelectedColor
                    ? System.Windows.Media.Brushes.White
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6e, 0x72, 0x76)),
                Child = new System.Windows.Shapes.Ellipse
                {
                    Width = 16, Height = 16, Fill = ColorDotBrush(color),
                },
            };
            btn.Content = ring;
            btn.Click += (_, _) =>
            {
                var dev = _devices.ActiveDevice;
                if (dev == null) return;
                dev.SelectedColor = color;
                _devices.RememberColor(dev.Mac, color);
                UpdateHeroImages(dev);
            };
            ColorDots.Children.Add(btn);
        }
    }

    private static System.Windows.Media.Brush ColorDotBrush(string color) =>
        color.ToLowerInvariant().Replace(" ", "") switch
        {
            "black" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0x00, 0x00)),
            "darkgrey" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3a, 0x3d, 0x40)),
            "white" => System.Windows.Media.Brushes.WhiteSmoke,
            "orange" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xe8, 0x6a, 0x1f)),
            "blue" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3a, 0x6e, 0xa5)),
            "green" or "lightgreen" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x9d, 0xbe, 0x8c)),
            "yellow" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xe8, 0xc5, 0x1f)),
            "grey" or "gray" or "lightgrey" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xb9, 0xbd, 0xc2)),
            _ => System.Windows.Media.Brushes.Gray,
        };

    /// <summary>Dark fills need a permanent hairline or they melt into the card.</summary>
    private static bool NeedsOutline(string color) =>
        color.ToLowerInvariant().Replace(" ", "") switch
        {
            "black" or "darkgrey" => true,
            _ => false,
        };

    private string _eqGridKey = "";

    private void SyncEqGrid(EarDevice d)
    {
        var opts = d.EqOptions;
        string key = d.Mac + "|" + d.Profile.ModelId + "|" + (int)d.ActiveEq + "|" + opts.Count;
        if (key != _eqGridKey)
        {
            _eqGridKey = key;
            // First preset (Dirac / Balanced) spans the full width above the grid.
            var head = MakeEqPreset(opts[0]);
            _eqHead = head;
            EqPresetBox.Children.Clear();
            EqPresetBox.Children.Add(head);
            bool hasCustomFooter = opts.Count > 0 && opts[^1].Value == d.CustomValue;
            var cells = opts.Skip(1).Take(opts.Count - (hasCustomFooter ? 2 : 1)).ToList();
            // Custom is a standard-size cell completing the last row
            // (right of Classical), not a full-width footer.
            if (hasCustomFooter) cells.Add(opts[^1]);
            if (cells.Count > 0)
            {
                var ug = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
                foreach (var o in cells) ug.Children.Add(MakeEqPreset(o));
                EqPresetBox.Children.Add(ug);
            }
        }
        UpdateEqHeadWidth();
        foreach (var rb in EqPresetRadios())
            rb.IsChecked = rb.Tag is int v && v == d.EqValue;
    }

    private System.Windows.Controls.RadioButton? _eqHead;

    /// <summary>Title-row pill spans 2 grid cells: 2 buttons + the gap
    /// between them (2*cell - 2*button-margin).</summary>
    private void UpdateEqHeadWidth()
    {
        // Full-width head chip: nothing to size (kept for the resize hook).
    }

    private void EqPresetBox_Resize(object sender, SizeChangedEventArgs e) =>
        UpdateEqHeadWidth();

    private System.Collections.Generic.IEnumerable<System.Windows.Controls.RadioButton> EqPresetRadios()
    {
        if (EqCard.Header is System.Windows.Controls.Grid hg)
            foreach (var rb in hg.Children.OfType<System.Windows.Controls.RadioButton>())
                yield return rb;
        foreach (var rb in EqPresetBox.Children.OfType<System.Windows.Controls.RadioButton>())
            yield return rb;
        foreach (var ug in EqPresetBox.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>())
            foreach (var rb in ug.Children.OfType<System.Windows.Controls.RadioButton>())
                yield return rb;
    }

    private System.Windows.Controls.RadioButton MakeEqPreset(EqOption o)
    {
        var rb = new System.Windows.Controls.RadioButton
        {
            Content = Services.Loc.T(o.Label),
            Tag = o.Value,
            GroupName = "EQPRESET",
            Style = (System.Windows.Style)FindResource("Chip"),
        };
        rb.Checked += EqPreset_Checked;
        return rb;
    }

    private async void EqPreset_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        if (sender is not System.Windows.Controls.RadioButton rb) return;
        if (!rb.IsChecked.GetValueOrDefault() || rb.Tag is not int v) return;
        var dev = _devices.ActiveDevice;
        await dev.SetEqAsync(v);
        if (v == dev.CustomValue) await dev.FireGetCustomEq();
    }

    private void UpdateEqLayout(EarDevice d)
    {
        bool custom = d.IsCustomMode && d.CustomSupported;
        EqSliders.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (custom)
        {
            _eqB = d.CustomBass;
            _eqM = d.CustomMid;
            _eqT = d.CustomTreble;
            RefreshEqFaders();
        }
    }

    private static string FmtEq(double v) => (v > 0 ? "+" : "") + v.ToString("0");

    // --- Custom-EQ vertical faders: same physics/design as the Ultra Bass
    // bar, rotated: press/drag anywhere on the track, snap to integer
    // -6..+6, white fill from the zero middle, white knob circle at the
    // value end (bare circle at 0, line length zero), debounced commit.
    private int _eqB, _eqM, _eqT;
    private const double EqKnob = 11.0;
    private const double EqR = 8.5;

    private (System.Windows.Controls.Grid track, System.Windows.Controls.Canvas dots,
             System.Windows.Controls.Border fill) EqParts(string tag) => tag switch
    {
        "M" => (EqTrackMid, EqDotsMid, EqFillMid),
        "T" => (EqTrackTreble, EqDotsTreble, EqFillTreble),
        _ => (EqTrackBass, EqDotsBass, EqFillBass),
    };

    private int EqVal(string tag) => tag switch { "M" => _eqM, "T" => _eqT, _ => _eqB };

    private void RefreshEqFaders()
    {
        EqValBass.Text = FmtEq(_eqB);
        EqValMid.Text = FmtEq(_eqM);
        EqValTreble.Text = FmtEq(_eqT);
        PaintEq("B"); PaintEq("M"); PaintEq("T");
    }

    private void PaintEq(string tag)
    {
        var (track, _, fill) = EqParts(tag);
        double h = track.ActualHeight;
        double w = track.ActualWidth;
        if (h <= 0) return;
        int v = EqVal(tag);
        double y0 = h / 2;
        double travel = y0 - EqR / 3 - EqKnob / 2;
        double yc = y0 - v / 6.0 * travel;
        double top = Math.Min(yc, y0) - EqKnob / 2;
        double bottom = Math.Max(yc, y0) + EqKnob / 2;
        fill.Height = bottom - top;
        fill.Margin = new Thickness(0, top, 0, 0);
        PaintEqDots(tag, w, y0, travel);
    }

    private readonly System.Collections.Generic.Dictionary<string,
        System.Collections.Generic.List<System.Windows.Shapes.Ellipse>> _eqDots = new();

    /// <summary>Muted step dots at -6..-1/+1..+6 (no zero dot: the fill's
    /// rounded caps always cover the middle). Fill paints over dots it
    /// reaches, same as the bass bar.</summary>
    private void PaintEqDots(string tag, double w, double y0, double travel)
    {
        var (_, canvas, _) = EqParts(tag);
        if (!_eqDots.TryGetValue(tag, out var list))
        {
            list = new System.Collections.Generic.List<System.Windows.Shapes.Ellipse>();
            var muted = (System.Windows.Media.Brush)FindResource("MutedBrush");
            for (int i = 0; i < 12; i++)
            {
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 4, Height = 4, Fill = muted,
                };
                list.Add(dot);
                canvas.Children.Add(dot);
            }
            _eqDots[tag] = list;
        }
        double left = Math.Max((w - 4) / 2, 0);
        int i2 = 0;
        for (int v = -6; v <= 6 && i2 < list.Count; v++)
        {
            if (v == 0) continue;
            double yc = y0 - v / 6.0 * travel;
            System.Windows.Controls.Canvas.SetLeft(list[i2], left);
            System.Windows.Controls.Canvas.SetTop(list[i2], yc - 2);
            i2++;
        }
    }

    private void EqTrack_Resize(object sender, SizeChangedEventArgs e) =>
        RefreshEqFaders();

    private void EqTrack_Press(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is System.Windows.UIElement el)
        {
            el.CaptureMouse();
            if (sender is FrameworkElement fe && fe.Tag is string tag)
                EqTrack_Set(tag, e);
            e.Handled = true;
        }
    }

    private void EqTrack_Move(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is System.Windows.UIElement el && el.IsMouseCaptured &&
            sender is FrameworkElement fe && fe.Tag is string tag)
            EqTrack_Set(tag, e);
    }

    private void EqTrack_Release(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is System.Windows.UIElement el && el.IsMouseCaptured)
            el.ReleaseMouseCapture();
    }

    private void EqTrack_Set(string tag, System.Windows.Input.MouseEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        var (track, _, _) = EqParts(tag);
        double h = Math.Max(track.ActualHeight, 1);
        double y = e.GetPosition(track).Y;
        double y0 = h / 2;
        double travel = Math.Max(y0 - EqR / 3 - EqKnob / 2, 1);
        int v = Math.Clamp((int)Math.Round((y0 - y) / travel * 6), -6, 6);
        Services.Log.Info($"Eq tap {tag} y={y:F1} h={h:F1} -> v={v}");
        switch (tag)
        {
            case "M": _eqM = v; break;
            case "T": _eqT = v; break;
            default: _eqB = v; break;
        }
        RefreshEqFaders();
        CommitEqDebounced();
    }

    private System.Threading.CancellationTokenSource? _eqCts;
    private void CommitEqDebounced()
    {
        _eqCts?.Cancel();
        var cts = _eqCts = new System.Threading.CancellationTokenSource();
        var dev = _devices.ActiveDevice;
        if (dev == null) return;
        int b = _eqB, m = _eqM, t = _eqT;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, cts.Token);
                await dev.SetCustomEqAsync(b, m, t);
            }
            catch (TaskCanceledException) { }
        });
    }

    // Big dot-matrix number + small unit ("%", "% +" while charging).
    private static string Batt(int? v) => v.HasValue ? v.Value.ToString() : "-";
    private static string BattUnit(int? v, bool chg) => !v.HasValue ? "" : chg ? "% +" : "%";

    private static string AncSubtitle(AncMode m) => m switch
    {
        AncMode.Off => "Off",
        AncMode.Transparency => "Transparency",
        AncMode.Low => "On · Low",
        AncMode.Mid => "On · Mid",
        AncMode.High => "On · High",
        AncMode.Adaptive => "On · Adaptive",
        _ => m.ToString(),
    };

    private static bool IsNcFamily(AncMode m) =>
        m is AncMode.Low or AncMode.Mid or AncMode.High or AncMode.Adaptive;

    private void SetAnc(AncMode m)
    {
        AncNc.IsChecked = IsNcFamily(m);
        AncTr.IsChecked = m == AncMode.Transparency;
        AncOff.IsChecked = m == AncMode.Off;
        LvlLow.IsChecked = m == AncMode.Low;
        LvlMid.IsChecked = m == AncMode.Mid;
        LvlHigh.IsChecked = m == AncMode.High;
        LvlAdapt.IsChecked = m == AncMode.Adaptive;
        // Always readable and clickable: picking a strength (or Adaptive) from
        // Transparency / Off switches straight to it.
        AncLevelRow.IsEnabled = true;
        AncLevelRow.Opacity = 1;
    }

    private async void AncMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        if (sender is not System.Windows.Controls.RadioButton rb) return;
        if (!rb.IsChecked.GetValueOrDefault()) return;
        AncMode target = (rb.CommandParameter as string) switch
        {
            "TR" => AncMode.Transparency,
            "OFF" => AncMode.Off,
            // NC circle keeps current strength, defaulting to High
            _ => IsNcFamily(_devices.ActiveDevice.Anc) ? _devices.ActiveDevice.Anc : AncMode.High,
        };
        await _devices.ActiveDevice.SetAncAsync(target);
    }

    private async void AncLevel_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        if (sender is not System.Windows.Controls.RadioButton rb || rb.Tag is not string tag) return;
        if (!rb.IsChecked.GetValueOrDefault()) return;
        await _devices.ActiveDevice.SetAncAsync((AncMode)int.Parse(tag));
    }

    private void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // While the list is open, arrow-key highlight moves must not switch devices.
        if (_syncing || DeviceCombo.IsDropDownOpen) return;
        if (DeviceCombo.SelectedItem is EarDevice dev)
            _devices.SetActive(dev.Mac);
    }

    // Commit-on-close for the device dropdown: Esc (or no change) resyncs
    // the UI, anything else commits. Prevents highlight-walking from firing.
    private bool _comboEsc;
    private object? _devOpenItem;

    private void Combo_EscMark(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape) _comboEsc = true;
    }

    private void DeviceCombo_Opened(object sender, EventArgs e)
    {
        _devOpenItem = DeviceCombo.SelectedItem;
        _comboEsc = false;
    }

    private void DeviceCombo_Closed(object? sender, EventArgs e)
    {
        if (_syncing) { _comboEsc = false; return; }
        try
        {
            if (_comboEsc || Equals(DeviceCombo.SelectedItem, _devOpenItem))
            {
                _syncing = true;
                try { DeviceCombo.SelectedItem = _devices.ActiveDevice; }
                finally { _syncing = false; }
                return;
            }
            if (DeviceCombo.SelectedItem is EarDevice dev)
                _devices.SetActive(dev.Mac);
        }
        finally { _comboEsc = false; }
    }

    private async void PersonalAnc_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        await _devices.ActiveDevice.SetPersonalAncAsync(PersonalAncCheck.IsChecked.GetValueOrDefault());
    }

    // Track geometry: height 34 -> R = 17. The fill is inset R/3 on both ends
    // so its rounded ends stay concentric with the track's curves.
    private const double BassR = 17.0;

    private void PaintBass(int level, bool enabled)
    {
        level = Math.Clamp(level, 1, 5);
        double w = BassTrack.ActualWidth;
        double span = w - 2 * BassR / 3;
        BassFill.Width = w > 0 ? Math.Max(span * level / 5.0, 22) : 22;
        BassTrack.Opacity = enabled ? 1 : 0.35;
        PaintBassDots(w);
    }

    private readonly List<System.Windows.Shapes.Ellipse> _bassDots = new();

    /// <summary>Step dots at 40/60/80/100%, each shifted R left so fill
    /// edges never bisect them.</summary>
    private void PaintBassDots(double w)
    {
        if (_bassDots.Count == 0 && BassDots != null)
        {
            var muted = (System.Windows.Media.Brush)FindResource("MutedBrush");
            for (int i = 0; i < 4; i++)
            {
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 8, Height = 8, Fill = muted,
                };
                _bassDots.Add(dot);
                BassDots.Children.Add(dot);
            }
        }
        if (w <= 0) return;
        double[] fracs = { 0.4, 0.6, 0.8, 1.0 };
        double top = Math.Max((BassTrack.ActualHeight - 8) / 2, 0);
        for (int i = 0; i < _bassDots.Count && i < fracs.Length; i++)
        {
            System.Windows.Controls.Canvas.SetLeft(_bassDots[i], w * fracs[i] - BassR - 4);
            System.Windows.Controls.Canvas.SetTop(_bassDots[i], top);
        }
    }

    private void BassTrack_Resize(object sender, SizeChangedEventArgs e)
    {
        var d = _devices.ActiveDevice;
        if (d != null) PaintBass(d.BassLevel, d.BassEnabled);
    }

    private async void Bass_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        bool en = BassEnable.IsChecked.GetValueOrDefault();
        int lvl = _devices.ActiveDevice.BassLevel;
        await _devices.ActiveDevice.SetBassAsync(en, lvl);
        PaintBass(lvl, en);
        BassSub.Text = en ? $"{Services.Loc.T("On")} · {(Services.Loc.French ? "Niveau" : "Level")} {lvl}" : Services.Loc.T("Off");
    }

    private bool _bassDrag;
    private System.Threading.CancellationTokenSource? _bassCts;

    private void BassTrack_Press(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _bassDrag = true;
        BassTrack.CaptureMouse();
        BassTrack_Set(e);
        e.Handled = true;
    }

    private void BassTrack_Move(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_bassDrag) BassTrack_Set(e);
    }

    private void BassTrack_Release(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _bassDrag = false;
        BassTrack.ReleaseMouseCapture();
    }

    private void BassTrack_Set(System.Windows.Input.MouseEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        double w = Math.Max(BassTrack.ActualWidth, 1);
        double x = e.GetPosition(BassTrack).X;
        double frac = (x - BassR / 3) / (w - 2 * BassR / 3);
        frac = Math.Clamp(frac, 0, 1);
        // Dots sit on level boundaries; a dot tap belongs to its level.
        // Epsilon counters FP noise (0.4*5 can read 2.0000000004 -> ceiling 3).
        int lvl = Math.Clamp((int)Math.Ceiling(frac * 5 - 1e-9), 1, 5);
        Services.Log.Info($"Bass tap x={x:F1} w={w:F1} frac={frac:F3} -> lvl={lvl}");
        bool en = BassEnable.IsChecked.GetValueOrDefault();
        PaintBass(lvl, en);
        BassSub.Text = en ? $"{Services.Loc.T("On")} · {(Services.Loc.French ? "Niveau" : "Level")} {lvl}" : Services.Loc.T("Off");
        _bassCts?.Cancel();
        var cts = _bassCts = new System.Threading.CancellationTokenSource();
        var dev = _devices.ActiveDevice;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, cts.Token);
                await dev.SetBassAsync(en, lvl);
            }
            catch (TaskCanceledException) { }
        });
    }

    private async void InEar_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        await _devices.ActiveDevice.SetInEarAsync(InEarCheck.IsChecked.GetValueOrDefault());
    }

    private async void Latency_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        bool on = LatencyCheck.IsChecked.GetValueOrDefault();
        await _devices.ActiveDevice.SetLatencyAsync(on);
        _devices.RememberLatency(_devices.ActiveDevice.Mac, on);
    }

    private void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        AutoStart.SetEnabled(AutoStartCheck.IsChecked.GetValueOrDefault());
    }

    private void Share_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _devices.ShareWithPhone = ShareCheck.IsChecked.GetValueOrDefault();
    }

    private void CallAnc_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _devices.CallTransparency = CallAncCheck.IsChecked.GetValueOrDefault();
    }

    private void GameLag_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _devices.GameLowLag = GameLagCheck.IsChecked.GetValueOrDefault();
    }

    // ----- dual connection (adapted from Deepanshu0211's fork, MIT) -----
    private string _dualKey = "";

    private void SyncDual(EarDevice d, bool live)
    {
        DualCard.Visibility = d.DualEnabled.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (!d.DualEnabled.HasValue) return;
        DualCard.IsEnabled = live;
        DualCheck.IsChecked = d.DualEnabled;
        DualNote.Text = Services.Loc.T(d.DualEnabled != true ? "Off: the buds stay with one device at a time."
            : d.DualDevices.Count == 0 ? "Looking for the devices these buds know…"
            : "");
        DualNote.Visibility = DualNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        string key = string.Join("|", d.DualDevices.Select(x => $"{x.Mac}{x.Connected}{x.IsSelf}")) + d.DualEnabled;
        if (key == _dualKey) return;
        _dualKey = key;
        DualList.Children.Clear();
        if (d.DualEnabled != true) return;
        // Connected devices first, then the ones the buds remember.
        foreach (var dev in d.DualDevices.OrderByDescending(x => x.Connected).ThenByDescending(x => x.IsSelf))
        {
            DualList.Children.Add(new Border { Style = (Style)FindResource("RowDivider") });
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            if (!dev.IsSelf)
            {
                var b = new System.Windows.Controls.Button
                {
                    Content = Services.Loc.T(dev.Connected ? "Disconnect" : "Connect"),
                    Style = (Style)FindResource("SecondaryButton"),
                    Margin = new Thickness(12, 0, 0, 0), Padding = new Thickness(18, 0, 18, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var target = dev;
                b.Click += async (_, _) =>
                {
                    b.IsEnabled = false;
                    var a = _devices.ActiveDevice;
                    if (a != null) await _devices.RunOnBudsAsync(x => x.DualConnectAsync(target.Mac, !target.Connected));
                };
                DockPanel.SetDock(b, Dock.Right);
                row.Children.Add(b);
            }
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = dev.IsSelf ? Services.Loc.T("This PC") : dev.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            var state = new TextBlock { Text = Services.Loc.T(dev.Connected ? "Connected" : "Not connected"), Margin = new Thickness(0, 2, 0, 0) };
            state.Style = (Style)FindResource("Caption");
            text.Children.Add(state);
            row.Children.Add(text);
            DualList.Children.Add(row);
        }
    }

    private async void Dual_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        bool on = DualCheck.IsChecked == true;
        await _devices.RunOnBudsAsync(x => x.SetDualAsync(on));
    }

    public void SetUpdateAvailable(bool on)
    {
        UpdateRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Services.UpdateCheck.ReleasePage)
                { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Info($"Open release page: {ex.Message}"); }
    }

    private void ChangePopup_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _devices.ChangePopup = ChangePopupCheck.IsChecked.GetValueOrDefault();
    }

    private void ChargeNotify_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _devices.ChargeNotify = ChargeNotifyCheck.IsChecked.GetValueOrDefault();
    }

    private void CallEq_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _devices.CallEq = CallEqCheck.IsChecked.GetValueOrDefault();
    }

    // Frees the buds for the phone and hides to tray; reopening the window takes them back.
    private void Release_Click(object sender, RoutedEventArgs e)
    {
        _devices.Release();
        ShowInTaskbar = false;
        Hide();
    }

    private async void RingL_Click(object sender, RoutedEventArgs e)
    {
        var dev = _devices.ActiveDevice;
        if (dev == null) return;
        // Toggle this side, like the web/mobile app (Stop silences both).
        await dev.RingAsync(left: true, on: !dev.RingingLeft);
    }
    private async void RingR_Click(object sender, RoutedEventArgs e)
    {
        var dev = _devices.ActiveDevice;
        if (dev == null) return;
        await dev.RingAsync(left: false, on: !dev.RingingRight);
    }
    private async void RingStop_Click(object sender, RoutedEventArgs e)
    {
        if (_devices.ActiveDevice != null) await _devices.ActiveDevice.RingStopAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) =>
        await _devices.RefreshActiveAsync();

    // F5 always refreshes now; foreground activation refreshes at most
    // every 5s so alt-tabbing doesn't spam the buds with GET bursts.
    private DateTime _lastFgRefresh = DateTime.MinValue;

    private async void RefreshIfStale()
    {
        if ((DateTime.UtcNow - _lastFgRefresh).TotalSeconds < 5) return;
        _lastFgRefresh = DateTime.UtcNow;
        await _devices.RefreshActiveAsync();
    }

    private async void Window_PreviewKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (TrySwitchTab(e)) return;
        if (e.Key == System.Windows.Input.Key.F5)
        {
            e.Handled = true;
            _lastFgRefresh = DateTime.UtcNow;
            await _devices.RefreshActiveAsync();
        }
    }

    private async void AddDevice_Click(object sender, RoutedEventArgs e)
    {
        AddDeviceButton.IsEnabled = false;
        ScanStatus.Text = Services.Loc.T("Scanning paired Bluetooth devices…");
        try
        {
            _lastScan = await _devices.ScanForNothingDevicesAsync(s => ScanStatus.Text = s);
            var silent = _devices.LastScanUnreachable;
            if (_lastScan.Count == 0 && silent.Count > 0)
            {
                ScanStatus.Text = (Services.Loc.French ? $"{string.Join(", ", silent.Select(s => s.Name).Distinct())} trouvé mais ne répond pas. "
                                         : $"Found {string.Join(", ", silent.Select(s => s.Name).Distinct())} but it did not answer. ") +
                    Services.Loc.T("Only one app can control the buds at a time: close Nothing X on your phone (or turn its Bluetooth off), open the case, then scan again.");
                ScanResults.Visibility = Visibility.Collapsed;
            }
            else if (_lastScan.Count == 0)
            {
                ScanStatus.Text = Services.Loc.T("No Nothing/CMF buds found. Pair them in Windows Bluetooth settings first (case open, setup button 2s), then scan again.");
                ScanResults.Visibility = Visibility.Collapsed;
            }
            else
            {
                ScanStatus.Text = Services.Loc.French ? $"{_lastScan.Count} trouvé(s) : double-clique pour l'ajouter et le connecter."
                                                   : $"Found {_lastScan.Count}: double-click to remember + connect.";
                ScanResults.ItemsSource = _lastScan.Select(s => $"{s.Name}  ({s.Mac})").ToList();
                ScanResults.Visibility = Visibility.Visible;
            }
        }
        finally { AddDeviceButton.IsEnabled = true; }
    }

    private async void ScanResults_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        int i = ScanResults.SelectedIndex;
        if (i < 0 || i >= _lastScan.Count) return;
        var pick = _lastScan[i];
        ScanStatus.Text = Services.Loc.French ? $"Connexion à {pick.Name}…" : $"Connecting to {pick.Name}…";
        var dev = await _devices.AddAndConnectAsync(pick);
        ScanStatus.Text = dev != null
            ? (Services.Loc.French ? $"{pick.Name} ajouté, connexion auto au prochain lancement." : $"Added {pick.Name}, will auto-connect next launch.")
            : Services.Loc.T("Connect failed.");
        ScanResults.Visibility = Visibility.Collapsed;
    }

    // ----- remembered devices, renamed in place -----
    private RememberedDevice? _renaming;
    private System.Windows.Controls.TextBox? _renameBox;

    /// <summary>One row per device: its name (editable in place), then its address.</summary>
    private void FillRemembered()
    {
        if (_renameBox != null) return; // don't rebuild the row being edited
        int sel = RememberedList.SelectedIndex;
        RememberedList.Items.Clear();
        foreach (var r in _devices.Remembered)
        {
            var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Tag = r.Mac };
            row.Children.Add(new System.Windows.Controls.TextBlock { Text = r.Shown });
            var box = new System.Windows.Controls.TextBox { Style = (System.Windows.Style)FindResource("InlineEdit"), MaxLength = 32, MinWidth = 24, Visibility = Visibility.Collapsed };
            box.KeyDown += RenameBox_KeyDown;
            box.LostKeyboardFocus += (_, _) => FinishRename(true);
            row.Children.Add(box);
            row.Children.Add(new System.Windows.Controls.TextBlock { Text = $"  ({r.Mac})" });
            // Normal weight even when selected: the row must look the same while you rename it.
            var li = new System.Windows.Controls.ListBoxItem { Content = row, FontWeight = FontWeights.Normal };
            System.Windows.Automation.AutomationProperties.SetName(li, $"{r.Shown}  ({r.Mac})");
            RememberedList.Items.Add(li);
        }
        if (sel >= 0 && sel < RememberedList.Items.Count) RememberedList.SelectedIndex = sel;
    }

    /// <summary>Click on a name: it turns editable right where it is, cursor at the end.</summary>
    private void RememberedList_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (System.Windows.Controls.ItemsControl.ContainerFromElement(RememberedList, e.OriginalSource as DependencyObject)
            is not System.Windows.Controls.ListBoxItem { Content: System.Windows.Controls.StackPanel row } || row.Tag is not string mac) return;
        if (_renameBox != null) return; // already editing
        _renaming = _devices.Remembered.FirstOrDefault(r => r.Mac == mac);
        if (_renaming == null) return;
        var label = (System.Windows.Controls.TextBlock)row.Children[0];
        var box = (System.Windows.Controls.TextBox)row.Children[1];
        box.Text = label.Text;
        // Same look as the name it replaces, so only the cursor shows up.
        box.FontFamily = label.FontFamily; box.FontSize = label.FontSize;
        box.FontWeight = label.FontWeight; box.FontStretch = label.FontStretch;
        System.Windows.Media.TextOptions.SetTextFormattingMode(box, System.Windows.Media.TextOptions.GetTextFormattingMode(label));
        label.Visibility = Visibility.Collapsed;
        box.Visibility = Visibility.Visible;
        _renameBox = box;
        Dispatcher.BeginInvoke(() => { box.Focus(); box.CaretIndex = box.Text.Length; },
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private void RenameBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) { FinishRename(true); e.Handled = true; }
        else if (e.Key == System.Windows.Input.Key.Escape) { FinishRename(false); e.Handled = true; }
    }

    private void FinishRename(bool save)
    {
        var box = _renameBox; var dev = _renaming;
        _renameBox = null; _renaming = null;
        if (box == null || dev == null) return;
        if (box.Parent is System.Windows.Controls.StackPanel row) { row.Children[0].Visibility = Visibility.Visible; box.Visibility = Visibility.Collapsed; }
        if (save)
        {
            // Typing the model name back (or nothing) returns to the default.
            var live = _devices.ConnectedDevices.FirstOrDefault(d => d.Mac == dev.Mac);
            string text = box.Text.Trim();
            if (text == (live?.Profile.MarketingName ?? "") || text == dev.Name) text = "";
            if (text != dev.Alias) _devices.Rename(dev.Mac, text);
        }
        FillRemembered();
    }

    private void RemoveDevice_Click(object sender, RoutedEventArgs e)
    {
        int i = RememberedList.SelectedIndex;
        if (i < 0) return;
        var all = _devices.Remembered.ToList();
        if (i < all.Count) _devices.Forget(all[i].Mac);
    }

    private void SoundFollows_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _devices.SoundFollowsBuds = SoundFollowsCheck.IsChecked.GetValueOrDefault();
    }

    // ----- now playing -----
    private void InitNowPlaying()
    {
        NowPlaying.Changed += () => Dispatcher.BeginInvoke(RefreshNowPlaying);
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) => { if (IsVisible) RefreshNowPlaying(); };
        t.Start();
        IsVisibleChanged += (_, _) => { if (IsVisible) RefreshNowPlaying(); };
    }

    private async void RefreshNowPlaying()
    {
        var t = await NowPlaying.ReadAsync();
        NowRow.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible;
        if (t == null) return;
        NowTitle.Text = t.Title;
        NowArtist.Text = string.IsNullOrEmpty(t.Artist) ? t.App : $"{t.Artist}  ·  {t.App}";
        bool timed = t.Duration > TimeSpan.Zero;
        NowTimeRow.Visibility = timed ? Visibility.Visible : Visibility.Collapsed;
        if (timed)
        {
            // Snap to whole dots, like the battery meters.
            double dots = Math.Max(1, Math.Floor(NowProgress.ActualWidth / 5));
            NowProgress.Value = Math.Round(t.Position / t.Duration * dots) / dots;
            NowTime.Text = $"{Clock(t.Position)} / {Clock(t.Duration)}";
        }
        var cover = await NowPlaying.CoverAsync();
        if (!ReferenceEquals(cover, _coverShown))
        {
            _coverShown = cover;
            NowCover.Background = cover == null ? (System.Windows.Media.Brush)FindResource("Card2Brush")
                : new System.Windows.Media.ImageBrush(LoadImage(cover)) { Stretch = System.Windows.Media.Stretch.UniformToFill };
            NowCoverGlyph.Visibility = cover == null ? Visibility.Visible : Visibility.Collapsed;
        }
        NowPlayGlyph.Text = t?.Playing == true ? "\uE769" : "\uE768";
    }

    private byte[]? _coverShown;

    private async void NowSeek_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement track || track.ActualWidth <= 0) return;
        double f = e.GetPosition(track).X / track.ActualWidth;
        NowProgress.Value = f; // move at once; the next refresh shows where the app really is
        bool ok = await NowPlaying.SeekAsync(f);
        if (!ok) Log.Info("Seek: the app playing didn't accept it");
        await Task.Delay(300);
        RefreshNowPlaying();
    }

    private static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    internal static System.Windows.Media.Imaging.BitmapImage LoadImage(byte[] data)
    {
        var img = new System.Windows.Media.Imaging.BitmapImage();
        using var ms = new System.IO.MemoryStream(data);
        img.BeginInit();
        img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        img.DecodePixelWidth = 128;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    private async void NowPrev_Click(object sender, RoutedEventArgs e) { await NowPlaying.PreviousAsync(); RefreshNowPlaying(); }
    private async void NowNext_Click(object sender, RoutedEventArgs e) { await NowPlaying.NextAsync(); RefreshNowPlaying(); }
    private async void NowPlay_Click(object sender, RoutedEventArgs e) { await NowPlaying.PlayPauseAsync(); await Task.Delay(300); RefreshNowPlaying(); }

    // ----- radar -----
    private System.Windows.Threading.DispatcherTimer? _radarTimer;
    private bool _radarHooked;

    private void Radar_Click(object sender, RoutedEventArgs e)
    {
        var radar = ((App)System.Windows.Application.Current).Radar;
        if (!_radarHooked)
        {
            _radarHooked = true;
            radar.Signal += dbm => Dispatcher.BeginInvoke(() => PaintRadar(dbm));
        }
        if (radar.Running)
        {
            radar.Stop();
            _radarTimer?.Stop();
            RadarButton.Content = Services.Loc.T("Start radar");
            RadarText.Text = Services.Loc.T("OFF");
            PaintRadar(null);
            return;
        }
        string? mac = _devices.ActiveDevice?.Mac
            ?? _devices.Remembered.OrderByDescending(r => r.LastConnected).FirstOrDefault()?.Mac;
        if (mac == null) { RadarText.Text = Services.Loc.T("NO DEVICE"); return; }
        try { radar.Start(mac); }
        catch (Exception ex)
        {
            Log.Info("Radar failed: " + ex.Message);
            RadarText.Text = Services.Loc.T("BLUETOOTH LE UNAVAILABLE");
            return;
        }
        RadarButton.Content = Services.Loc.T("Stop radar");
        RadarText.Text = Services.Loc.T("SEARCHING…");
        PaintRadar(null);
        // No advert for a while: the buds are in the case, off, or out of range.
        _radarTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _radarTimer.Tick -= RadarTimer_Tick;
        _radarTimer.Tick += RadarTimer_Tick;
        _radarTimer.Start();
    }

    private void RadarTimer_Tick(object? sender, EventArgs e)
    {
        var radar = ((App)System.Windows.Application.Current).Radar;
        if (!radar.Running) { _radarTimer?.Stop(); return; }
        if (DateTime.UtcNow - radar.LastSeen > TimeSpan.FromSeconds(15))
        {
            PaintRadar(null);
            RadarText.Text = Services.Loc.T(radar.LastSeen == DateTime.MinValue ? "SEARCHING…" : "LOST SIGNAL");
        }
    }

    private void PaintRadar(double? dbm)
    {
        if (RadarDots.Children.Count == 0)
            for (int k = 0; k < BudsRadar.MaxBars; k++)
                RadarDots.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 12, Height = 12, Margin = new Thickness(0, 0, k < BudsRadar.MaxBars - 1 ? 6 : 0, 0),
                    Fill = (System.Windows.Media.Brush)FindResource("TrackOffBrush"),
                });
        int bars = BudsRadar.Bars(dbm);
        var on = (System.Windows.Media.Brush)FindResource("RedBrush");
        var white = System.Windows.Media.Brushes.WhiteSmoke;
        var off = (System.Windows.Media.Brush)FindResource("TrackOffBrush");
        int i = 0;
        foreach (var dot in RadarDots.Children.OfType<System.Windows.Shapes.Ellipse>())
            dot.Fill = i++ < bars ? (bars >= BudsRadar.MaxBars ? on : white) : off;
        if (dbm is double d)
        {
            string text = Services.Loc.T(BudsRadar.Describe(d)).ToUpperInvariant();
            int? trend = ((App)System.Windows.Application.Current).Radar.Trend();
            if (trend == 1) text += "  ·  " + Services.Loc.T("WARMER");
            else if (trend == -1) text += "  ·  " + Services.Loc.T("COLDER");
            RadarText.Text = text;
        }
    }

    // ----- per-app profiles -----
    private static readonly (string Label, AncMode? Mode)[] AncChoices =
    {
        ("Don't change", null), ("Noise cancelling", AncMode.High), ("Adaptive", AncMode.Adaptive),
        ("Transparency", AncMode.Transparency), ("Off", AncMode.Off),
    };
    private static readonly (string Label, bool? Value)[] LagChoices =
        { ("Don't change", null), ("On", true), ("Off", false) };

    private static ComboBoxItem Item(string label, object? tag) => new() { Content = Services.Loc.T(label), Tag = tag };

    private void InitProfileEditor()
    {
        foreach (var c in AncChoices) ProfileAnc.Items.Add(Item(c.Label, c.Mode));
        foreach (var c in LagChoices) ProfileLag.Items.Add(Item(c.Label, c.Value));
        ProfileAnc.SelectedIndex = ProfileLag.SelectedIndex = 0;
        FillEqChoices(null);
        RefreshProfiles();
    }

    private string EqName(int v) =>
        Services.Loc.T(_devices.ActiveDevice?.EqOptions.FirstOrDefault(o => o.Value == v)?.Label ?? $"EQ {v}");

    private void FillEqChoices(int? select)
    {
        ProfileEq.Items.Clear();
        ProfileEq.Items.Add(Item("Don't change", null));
        var opts = _devices.ActiveDevice?.EqOptions ?? Array.Empty<EqOption>();
        foreach (var o in opts) ProfileEq.Items.Add(Item(o.Label, o.Value));
        if (select is int v && !opts.Any(o => o.Value == v)) ProfileEq.Items.Add(Item($"EQ {v}", v));
        ProfileEq.SelectedItem = ProfileEq.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => Equals(i.Tag, select)) ?? ProfileEq.Items[0];
    }

    private void ProfileEq_Opened(object? sender, EventArgs e) =>
        FillEqChoices((ProfileEq.SelectedItem as ComboBoxItem)?.Tag as int?);

    private void ProfileApp_Opened(object? sender, EventArgs e)
    {
        string? current = (ProfileApp.SelectedItem as ComboBoxItem)?.Tag as string;
        ProfileApp.Items.Clear();
        var names = ForegroundWatcher.RunningApps()
            .Concat(_devices.Profiles.Select(p => p.App))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
        foreach (var n in names) ProfileApp.Items.Add(Item(n, n));
        ProfileApp.SelectedItem = ProfileApp.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, current, StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshProfiles()
    {
        ProfileList.Items.Clear();
        foreach (var p in _devices.Profiles)
        {
            string sum = p.Summary(EqName);
            ProfileList.Items.Add(new ListBoxItem
            {
                Tag = p.App,
                Content = new TextBlock
                {
                    Inlines =
                    {
                        new System.Windows.Documents.Run(p.App) { FontWeight = FontWeights.SemiBold },
                        new System.Windows.Documents.Run("   " + (sum.Length > 0 ? sum : "no change"))
                            { Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush") },
                    },
                },
            });
        }
        ProfileList.Visibility = _devices.Profiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ProfileEmpty.Visibility = _devices.Profiles.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        ProfileRemove.IsEnabled = ProfileList.SelectedItem != null;
    }

    private void ProfileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ProfileRemove.IsEnabled = ProfileList.SelectedItem != null;
        if ((ProfileList.SelectedItem as ListBoxItem)?.Tag is not string app) return;
        var p = _devices.Profiles.FirstOrDefault(x => x.App == app);
        if (p == null) return;
        ProfileApp.Items.Clear();
        ProfileApp.Items.Add(Item(p.App, p.App));
        ProfileApp.SelectedIndex = 0;
        ProfileAnc.SelectedIndex = Math.Max(0, Array.FindIndex(AncChoices, c => c.Mode == p.Anc));
        ProfileLag.SelectedIndex = Math.Max(0, Array.FindIndex(LagChoices, c => c.Value == p.LowLag));
        FillEqChoices(p.Eq);
    }

    private void ProfileSave_Click(object sender, RoutedEventArgs e)
    {
        if ((ProfileApp.SelectedItem as ComboBoxItem)?.Tag is not string app) { ProfileApp.IsDropDownOpen = true; return; }
        var p = new AppProfile(app,
            (ProfileAnc.SelectedItem as ComboBoxItem)?.Tag as AncMode?,
            (ProfileEq.SelectedItem as ComboBoxItem)?.Tag as int?,
            (ProfileLag.SelectedItem as ComboBoxItem)?.Tag as bool?);
        _devices.SaveProfile(p);
        RefreshProfiles();
    }

    private void ProfileRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((ProfileList.SelectedItem as ListBoxItem)?.Tag is not string app) return;
        _devices.RemoveProfile(app);
        RefreshProfiles();
    }

    // ----- tabs -----
    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (PageHome == null) return; // fires while the XAML is still loading
        var pages = new (System.Windows.Controls.Primitives.ToggleButton Tab, FrameworkElement Page)[]
        {
            (TabHome, PageHome), (TabSound, PageSound), (TabFind, PageFind),
            (TabAuto, PageAuto), (TabSettings, PageSettings),
        };
        foreach (var (tab, page) in pages)
            page.Visibility = tab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageScroll.ScrollToTop();
    }

    /// <summary>Ctrl+1..5 jumps between tabs.</summary>
    private bool TrySwitchTab(System.Windows.Input.KeyEventArgs e)
    {
        if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == 0) return false;
        var tabs = new[] { TabHome, TabSound, TabFind, TabAuto, TabSettings };
        int i = e.Key - System.Windows.Input.Key.D1;
        if (i < 0 || i >= tabs.Length) return false;
        tabs[i].IsChecked = true;
        e.Handled = true;
        return true;
    }
}
