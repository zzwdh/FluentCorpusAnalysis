using System.Runtime.InteropServices;

namespace WordZ.App;

/// <summary>Small desktop-only interop surface. All calls are made on the window thread.</summary>
internal sealed class WindowsIntegration : IDisposable
{
    private readonly nint _window;
    private ITaskbarList3? _taskbar;
    private bool _ownsPowerPolicy;

    public WindowsIntegration(nint window)
    {
        _window = window;
        try
        {
            _taskbar = (ITaskbarList3)new TaskbarList();
            _taskbar.HrInit();
        }
        catch (COMException) { _taskbar = null; }
    }

    public static bool IsLowPower
    {
        get
        {
            if (!GetSystemPowerStatus(out var power)) return false;
            return power.SystemStatusFlag == 1 ||
                (power.AcLineStatus == 0 && power.BatteryLifePercent <= 20);
        }
    }

    public static string PowerDescription
    {
        get
        {
            if (!GetSystemPowerStatus(out var power)) return L("电源状态不可用", "Power status unavailable");
            if (power.BatteryFlag == 128) return L("交流电源", "AC power");
            var source = power.AcLineStatus == 1 ? L("正在接通电源", "Plugged in") : L("使用电池", "On battery");
            return power.BatteryLifePercent <= 100 ? L("{0} · {1}%", "{0} · {1}%", UiText.Fragment(source), power.BatteryLifePercent) : source;
        }
    }

    public static bool SystemAnimationsEnabled
    {
        get
        {
            var enabled = 1;
            return !SystemParametersInfo(0x1042, 0, ref enabled, 0) || enabled != 0;
        }
    }

    public static bool HighContrast
    {
        get
        {
            var info = new HighContrastInfo { Size = (uint)Marshal.SizeOf<HighContrastInfo>() };
            return SystemParametersInfo(0x0042, info.Size, ref info, 0) && (info.Flags & 1) != 0;
        }
    }

    public void SetBusy(bool busy)
    {
        try { _taskbar?.SetProgressState(_window, busy ? 1u : 0u); }
        catch (COMException) { /* The Explorer shell can restart independently of this app. */ }
    }

    public void SetProgress(ulong completed, ulong total)
    {
        if (total == 0) return;
        try { _taskbar?.SetProgressState(_window, 2u); _taskbar?.SetProgressValue(_window, Math.Min(completed, total), total); }
        catch (COMException) { }
    }

    public void SetPowerSaving(bool enabled)
    {
        if (!enabled && !_ownsPowerPolicy) return;
        // A zero ControlMask restores Windows' own QoS decisions after work completes.
        var state = new ProcessPowerThrottlingState { Version = 1, ControlMask = enabled ? 1u : 0u, StateMask = enabled ? 1u : 0u };
        if (SetProcessInformation(GetCurrentProcess(), 4, ref state, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>()))
            _ownsPowerPolicy = enabled;
    }

    public void Dispose()
    {
        SetBusy(false);
        SetPowerSaving(false);
        if (_taskbar is not null && Marshal.IsComObject(_taskbar)) Marshal.ReleaseComObject(_taskbar);
        _taskbar = null;
    }

    public static ThreadPowerScope BeginThreadPowerScope(bool efficiency, bool highPerformance)
        => new(efficiency, highPerformance);

    internal sealed class ThreadPowerScope : IDisposable
    {
        private nint _thread;
        public ThreadPowerScope(bool efficiency, bool highPerformance)
        {
            _thread = OpenThread(0x0020, false, GetCurrentThreadId()); // THREAD_SET_INFORMATION
            Update(efficiency, highPerformance);
        }
        public void Update(bool efficiency, bool highPerformance)
        {
            if (_thread == 0) return;
            var state = new ProcessPowerThrottlingState { Version = 1, ControlMask = efficiency || highPerformance ? 1u : 0u, StateMask = efficiency ? 1u : 0u };
            _ = SetThreadInformation(_thread, 3, ref state, (uint)Marshal.SizeOf<ProcessPowerThrottlingState>());
        }
        public void Dispose()
        {
            if (_thread == 0) return;
            Update(false, false); // Return this worker to system-managed QoS before the pool reuses it.
            _ = CloseHandle(_thread);
            _thread = 0;
        }
    }

    public static uint DpiForRect(Windows.Graphics.RectInt32 bounds)
    {
        var rectangle = new NativeRect { Left = bounds.X, Top = bounds.Y, Right = bounds.X + bounds.Width, Bottom = bounds.Y + bounds.Height };
        var monitor = MonitorFromRect(ref rectangle, 2);
        return monitor != 0 && GetDpiForMonitor(monitor, 0, out var x, out _) >= 0 ? x : 96u;
    }

    public static void BringToForeground(nint window)
    {
        if (IsIconic(window)) _ = ShowWindow(window, 9);
        _ = SetForegroundWindow(window);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref NativeRect rectangle, uint flags);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")]
    private static extern nint OpenThread(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint threadId);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadInformation(nint thread, int informationClass, ref ProcessPowerThrottlingState information, uint size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(nint process, int informationClass, ref ProcessPowerThrottlingState information, uint size);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref int value, uint flags);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref HighContrastInfo value, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPowerThrottlingState { public uint Version, ControlMask, StateMask; }
    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrastInfo { public uint Size, Flags; public nint DefaultScheme; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [ComImport, Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
    private class TaskbarList { }

    // ITaskbarList3 vtable starts with ITaskbarList and ITaskbarList2. Only the
    // progress methods are called, but all preceding slots must be declared.
    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(nint window);
        void DeleteTab(nint window);
        void ActivateTab(nint window);
        void SetActiveAlt(nint window);
        void MarkFullscreenWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        void SetProgressValue(nint window, ulong completed, ulong total);
        void SetProgressState(nint window, uint state);
    }
}
