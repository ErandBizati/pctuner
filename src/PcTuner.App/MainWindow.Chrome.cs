using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace PcTuner.App;

/// <summary>
/// The window's own title bar, in place of Windows' white one. It is drawn by the dashboard but stays a real
/// title bar: dragging, double-clicking, the right-click menu, edge resizing, snapping and Windows 11's snap
/// layouts all work, because Windows is told what each spot is rather than those being imitated.
/// </summary>
public partial class MainWindow
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmNcHitTest = 0x0084, WmNcMouseMove = 0x00A0, WmNcLeftDown = 0x00A1, WmNcLeftUp = 0x00A2, WmNcLeftDouble = 0x00A3, WmNcMouseLeave = 0x02A2;
    private const int HitMaximize = 9;

    private static readonly Geometry MaximizeGlyph = Geometry.Parse("M0.5,0.5 H9.5 V9.5 H0.5 Z");
    private static readonly Geometry RestoreGlyph = Geometry.Parse("M0.5,2.5 H7.5 V9.5 H0.5 Z M2.5,2.5 V0.5 H9.5 V7.5 H7.5");

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        if (HwndSource.FromHwnd(handle) is not { } source) return;
        // Added after WindowChrome's own hook, so it is asked first.
        source.AddHook(ChromeMessage);
        StartPresence(handle, source);

        PaintChrome();
        FitChrome();
    }

    /// <summary>The theme's colours for the little that Windows still draws. Versions without these settings ignore them.</summary>
    private void PaintChrome()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || HwndSource.FromHwnd(handle) is not { } source) return;
        // Windows paints this colour before the first frame and while resizing; its default is white.
        if (source.CompositionTarget is { } target) target.BackgroundColor = Theme.Hex(Theme.Current.Bar);
        var line = Theme.Hex(Theme.Current.Edge);
        int dark = Theme.Current.Dark ? 1 : 0, border = line.B << 16 | line.G << 8 | line.R;
        _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        _ = DwmSetWindowAttribute(handle, 34, ref border, sizeof(int));
    }

    /// <summary>Puts the title bar right for the window's state: the glyph, its name, and room for the overhang.</summary>
    private void FitChrome()
    {
        bool full = WindowState == WindowState.Maximized;
        MaximizeButton.Glyph = full ? RestoreGlyph : MaximizeGlyph;
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, full ? "Restore" : "Maximize");
        // Left to Windows, a maximized window is larger than the screen by its resize border on every side, and
        // the edge of everything would be cut off. This one asks to stay on its own monitor instead (see
        // Occlusion.Maximized), so there is normally a pixel or nothing to make room for; whatever does hang
        // over, should Windows place it otherwise, is measured rather than assumed.
        Chrome.Margin = full ? Overhang() : default;
    }

    /// <summary>How far the window reaches beyond its monitor's working area on each side, in the window's own units.</summary>
    private Thickness Overhang()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (handle == 0 || !GetWindowRect(handle, out var window) || !GetMonitorInfo(MonitorFromWindow(handle, 2), ref monitor)) return default;
        var dpi = VisualTreeHelper.GetDpi(this);
        var work = monitor.Work;
        return new Thickness(
            Math.Max(0, work.Left - window.Left) / dpi.DpiScaleX, Math.Max(0, work.Top - window.Top) / dpi.DpiScaleY,
            Math.Max(0, window.Right - work.Right) / dpi.DpiScaleX, Math.Max(0, window.Bottom - work.Bottom) / dpi.DpiScaleY);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        FitChrome();
    }

    private void MinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeClicked(object sender, RoutedEventArgs e) => ToggleMaximized();

    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximized() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// Tells Windows which spot is the maximize button. That is what makes its snap layouts open there, and it
    /// means the button's hover and press arrive as title bar messages, handled here.
    /// </summary>
    private IntPtr ChromeMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case WmGetMinMaxInfo:
                // Not marked handled: WPF adds the least and greatest size to the same answer.
                var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                if (lParam != 0 && GetMonitorInfo(MonitorFromWindow(window, 2), ref monitor))
                {
                    var whole = new Occlusion.Box(monitor.Whole.Left, monitor.Whole.Top, monitor.Whole.Right, monitor.Whole.Bottom);
                    // SM_CXSCREEN and SM_CYSCREEN: the primary monitor, which Windows measures the answer against.
                    if (Occlusion.MaximizedOn(whole, new Occlusion.Box(monitor.Work.Left, monitor.Work.Top, monitor.Work.Right, monitor.Work.Bottom),
                            (monitor.Flags & 1) != 0, GetSystemMetrics(0), GetSystemMetrics(1)) is not { } box)
                        return IntPtr.Zero; // a monitor larger than the primary one: Windows' own size stands
                    // How large is asked in pixels; where, from the corner of the monitor.
                    Marshal.WriteInt32(lParam, 8, box.Right - box.Left);
                    Marshal.WriteInt32(lParam, 12, box.Bottom - box.Top);
                    Marshal.WriteInt32(lParam, 16, box.Left - whole.Left);
                    Marshal.WriteInt32(lParam, 20, box.Top - whole.Top);
                }
                return IntPtr.Zero;

            case WmNcHitTest:
                // The outermost pixels resize the window, over the buttons too, as on any other window.
                if (OverEdge(lParam) is var edge and not 0)
                {
                    handled = true;
                    return edge;
                }
                if (!OverMaximize(lParam)) return IntPtr.Zero;
                handled = true;
                return HitMaximize;

            case WmNcMouseMove:
                bool over = wParam == HitMaximize;
                if (over && !MaximizeButton.Over)
                {
                    var track = new TrackMouse { Size = (uint)Marshal.SizeOf<TrackMouse>(), Flags = 0x12, Window = window }; // leave, non-client
                    TrackMouseEvent(ref track);
                }
                MaximizeButton.Over = over;
                if (!over) MaximizeButton.Down = false;
                return IntPtr.Zero;

            case WmNcMouseLeave:
                MaximizeButton.Over = MaximizeButton.Down = false;
                return IntPtr.Zero;

            case WmNcLeftDown or WmNcLeftDouble when wParam == HitMaximize:
                // Left to itself, Windows would draw its own button here while this one is held down.
                MaximizeButton.Down = true;
                handled = true;
                return IntPtr.Zero;

            case WmNcLeftUp when wParam == HitMaximize:
                bool pressed = MaximizeButton.Down;
                MaximizeButton.Down = false;
                handled = true;
                if (pressed) ToggleMaximized();
                return IntPtr.Zero;
        }
        return IntPtr.Zero;
    }

    /// <summary>The resize edge over the title bar's buttons at this spot (Windows' code for it), or 0. The other edges are WindowChrome's.</summary>
    private int OverEdge(IntPtr lParam)
    {
        const double Edge = 6, Corner = 12;
        if (WindowState != WindowState.Normal || PresentationSource.FromVisual(TitleBar) is null) return 0;
        var at = TitleBar.PointFromScreen(Spot(lParam));
        double right = TitleBar.ActualWidth - at.X;
        if (at.X < 0 || right < 0 || at.Y < 0 || at.Y >= TitleBar.ActualHeight) return 0;
        bool top = at.Y < Edge, side = right <= Edge;
        if (top && right <= Corner || side && at.Y < Corner) return 14;
        return top ? at.X < Corner ? 0 : 12 : side ? 11 : 0;
    }

    // Screen coordinates, each a signed 16-bit half: a monitor left of or above the main one is negative.
    private static Point Spot(IntPtr lParam)
    {
        long packed = lParam;
        return new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF));
    }

    private bool OverMaximize(IntPtr lParam)
    {
        if (!MaximizeButton.IsVisible || PresentationSource.FromVisual(MaximizeButton) is null) return false;
        var at = MaximizeButton.PointFromScreen(Spot(lParam));
        return at.X >= 0 && at.Y >= 0 && at.X < MaximizeButton.ActualWidth && at.Y < MaximizeButton.ActualHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouse
    {
        public uint Size, Flags;
        public IntPtr Window;
        public uint HoverTime;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public Edges Whole, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint otherwise);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TrackMouseEvent(ref TrackMouse track);
}
