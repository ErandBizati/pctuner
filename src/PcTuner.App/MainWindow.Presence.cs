using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PcTuner.App;

/// <summary>
/// Whether anyone can see the window. WPF goes on drawing a window that is behind another one, on another
/// virtual desktop, or on a display that is switched off, and the graphics card goes on being paid for it:
/// measured, a covered Cockpit cost exactly what a visible one did. So the window looks for itself, once
/// with every reading and whenever its own state changes, and while it cannot be seen it draws nothing at
/// all: readings are kept (the newest one, and the history lines) and shown the moment it can be seen again.
///
/// Being wrong must be harmless, so every doubt counts as "seen": a window above this one hides it only if
/// it is an ordinary opaque one (not layered, not click-through, not cut to a shape, not cloaked, not this
/// app's own, and not composed by its own app unless it is a browser's frame: see
/// <see cref="Occlusion.Hides"/>). A see-through terminal over the dashboard therefore hides nothing, and
/// the dashboard goes on drawing behind it.
///
/// Battery power and a remote session are looked at here too: they do not hide the window, but both make
/// every frame dear, so animation is off while they last (see <see cref="Motion.Sparing"/>).
/// </summary>
public partial class MainWindow
{
    private const int WmPowerBroadcast = 0x0218, PowerSettingChange = 0x8013, WmSessionChange = 0x02B1, SessionLock = 7, SessionUnlock = 8;
    private static Guid _consoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    private bool _hidden, _displayOff, _locked;
    private IntPtr _powerNotice;
    private bool _sessionNotice;

    private void StartPresence(IntPtr handle, HwndSource source)
    {
        source.AddHook(PresenceMessage);
        // Neither is needed for the rest to work: without them a dark display or a locked session is just not noticed.
        _powerNotice = RegisterPowerSettingNotification(handle, ref _consoleDisplayState, 0);
        _sessionNotice = WTSRegisterSessionNotification(handle, 0);
        Closed += (_, _) =>
        {
            if (_powerNotice != 0) UnregisterPowerSettingNotification(_powerNotice);
            if (_sessionNotice) WTSUnRegisterSessionNotification(handle);
        };
    }

    private IntPtr PresenceMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmPowerBroadcast && (int)wParam == PowerSettingChange && lParam != 0)
        {
            // POWERBROADCAST_SETTING: the setting's GUID, the length of its data, the data. For the display: 0 off, 1 on, 2 dimmed.
            if (Marshal.PtrToStructure<Guid>(lParam) == _consoleDisplayState)
            {
                _displayOff = Marshal.ReadInt32(lParam, 20) == 0;
                LookAgain();
            }
        }
        else if (message == WmSessionChange && (int)wParam is SessionLock or SessionUnlock)
        {
            _locked = (int)wParam == SessionLock;
            LookAgain();
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Finds out again whether the window can be seen and whether frames are to be spared, and acts on a change:
    /// motion stops or may go on, and a reading that was held back while nobody could see it is shown.
    /// </summary>
    private void LookAgain()
    {
        var handle = new WindowInteropHelper(this).Handle;
        bool hidden = WindowState == WindowState.Minimized;
        bool sparing = false;
        // A capture run draws into a picture, not onto the screen: it is neither hidden nor spared by where it happens to stand.
        if (!hidden && !_options.Unattended && handle != 0)
        {
            hidden = _displayOff || _locked || Cloaked(handle) || CoveredByOthers(handle);
            sparing = OnBattery() || GetSystemMetrics(0x1000) != 0; // SM_REMOTESESSION
        }
        if (hidden == _hidden && sparing == Motion.Sparing) return;
        _hidden = hidden;
        Motion.Suspended = hidden;
        Motion.Sparing = sparing;
        ShowSystemMotion();
        DriftChanged();
        if (!hidden && _unshown is { } missed)
        {
            _unshown = null;
            Show(missed);
        }
    }

    private static bool OnBattery() => GetSystemPowerStatus(out var power) && power.AcLine == 0;

    // Windows keeps a window "visible" while it is on another virtual desktop, and hides it by cloaking.
    private static bool Cloaked(IntPtr window) => DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    private static bool BoxOf(IntPtr window, out Occlusion.Box box)
    {
        // The frame as it is drawn, in real pixels; GetWindowRect counts an invisible resize border as well.
        bool got = DwmGetWindowAttribute(window, 9, out Edges edges, Marshal.SizeOf<Edges>()) == 0 || GetWindowRect(window, out edges);
        box = new Occlusion.Box(edges.Left, edges.Top, edges.Right, edges.Bottom);
        return got && !box.Empty;
    }

    private static bool CoveredByOthers(IntPtr window)
    {
        if (!BoxOf(window, out var mine)) return false;
        var above = new List<Occlusion.Box>();
        IntPtr shape = 0;
        try
        {
            int looked = 0;
            char[] name = new char[64];
            // From this window up to the top of the pile: only what is above it can hide it.
            for (IntPtr other = GetWindow(window, 3); other != 0 && looked++ < 4000; other = GetWindow(other, 3))
            {
                if (!IsWindowVisible(other) || IsIconic(other)) continue;
                int length = GetClassName(other, name, name.Length);
                if (!Occlusion.Hides((long)GetWindowLongPtr(other, -20), new string(name, 0, Math.Max(0, length)))) continue;
                _ = GetWindowThreadProcessId(other, out uint owner);
                if (owner == (uint)Environment.ProcessId || Cloaked(other)) continue;
                if (shape == 0) shape = CreateRectRgn(0, 0, 0, 0);
                if (shape == 0 || GetWindowRgn(other, shape) != 0) continue; // cut to a shape: it may hide less than its box
                if (BoxOf(other, out var box)) above.Add(box);
            }
        }
        finally
        {
            if (shape != 0) DeleteObject(shape);
        }
        return Occlusion.Covered(mine, above);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Edges
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte AcLine, BatteryFlag, BatteryPercent, SystemStatus;
        public uint LifeTime, FullLifeTime;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint which);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
    private static extern int GetClassName(IntPtr window, [Out] char[] name, int capacity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(IntPtr window, IntPtr region);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Edges edges);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr thing);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Edges value, int size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    [DllImport("user32.dll")]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr notice);

    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(IntPtr window, int flags);

    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr window);
}
