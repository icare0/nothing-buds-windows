// Nothing-style dot-matrix pop-up shown when the noise mode or EQ changes away from
// the window (a tap on the buds, a per-app profile, a call or a game). Never takes
// focus, clicks pass through it, and it fades out by itself.
//
// Adapted from Deepanshu0211/nothing-buds-windows (MIT), Overlays.cs.

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Orientation = System.Windows.Controls.Orientation;

namespace NothingBuds;

public sealed class ChangeOverlay : Window
{
    private readonly TextBlock _big = new(), _small = new();
    private readonly System.Windows.Threading.DispatcherTimer _hold = new() { Interval = TimeSpan.FromSeconds(1.6) };

    public ChangeOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        Opacity = 0;

        _big.FontFamily = Font("NDot");
        _big.FontSize = 26;
        _big.Foreground = Brushes.White;
        _small.FontFamily = Font("Inter");
        _small.FontSize = 12;
        _small.Foreground = Res("FaintBrush");
        _small.Margin = new Thickness(0, 4, 0, 0);

        var dot = new Ellipse
        {
            Width = 9, Height = 9, Fill = Res("RedBrush"),
            Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        var text = new StackPanel();
        text.Children.Add(_big);
        text.Children.Add(_small);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot);
        row.Children.Add(text);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x2A)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(26),
            Padding = new Thickness(26, 16, 30, 16),
            Child = row,
        };
        SourceInitialized += (_, _) => MakeFloating();
        _hold.Tick += (_, _) => { _hold.Stop(); Fade(0, 260, hideAfter: true); };
    }

    /// <summary>Shows e.g. ("TRANSPARENCY", "CMF Buds Pro 2") low in the middle of the cursor's screen.</summary>
    public void Flash(string big, string small, bool alert = false)
    {
        _big.Text = big;
        _big.Foreground = alert ? Res("RedTextBrush") : Brushes.White;
        _hold.Interval = TimeSpan.FromSeconds(alert ? 4 : 1.6);
        _small.Text = small;
        if (!IsVisible) Show();
        UpdateLayout();
        var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        var src = PresentationSource.FromVisual(this);
        double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        Left = area.Left / sx + (area.Width / sx - ActualWidth) / 2;
        Top = area.Top / sy + area.Height / sy * 0.82 - ActualHeight / 2;
        Fade(1, 140, hideAfter: false);
        _hold.Stop();
        _hold.Start();
    }

    private void Fade(double to, int ms, bool hideAfter)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms));
        if (hideAfter) a.Completed += (_, _) => { if (Opacity == 0) Hide(); };
        BeginAnimation(OpacityProperty, a);
    }

    // No taskbar / Alt-Tab entry, never activated, clicks go through to what's below.
    private void MakeFloating()
    {
        const int GwlExStyle = -20, ToolWindow = 0x80, NoActivate = 0x08000000, Transparent = 0x20;
        var h = new WindowInteropHelper(this).Handle;
        SetWindowLong(h, GwlExStyle, GetWindowLong(h, GwlExStyle) | ToolWindow | NoActivate | Transparent);
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    private static FontFamily Font(string key) => (FontFamily)Application.Current.FindResource(key);

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
}
