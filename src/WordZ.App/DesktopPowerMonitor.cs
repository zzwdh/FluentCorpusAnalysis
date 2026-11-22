using System.Runtime.InteropServices;

namespace WordZ.App;

internal sealed class DesktopPowerMonitor : IDisposable
{
    private readonly nint _window;
    private readonly Action _changed;
    private readonly SubclassProcedure _procedure;
    private readonly List<nint> _registrations = [];
    private bool _hooked;
    private const nuint SubclassId = 0x575A50;
    public bool IsRegistered => _hooked && _registrations.Count == 3;

    public DesktopPowerMonitor(nint window, Action changed)
    {
        _window = window; _changed = changed; _procedure = WindowProcedure;
        _hooked = SetWindowSubclass(window, _procedure, SubclassId, 0);
        if (!_hooked) return;
        // AC/DC source, battery percentage, and Windows battery saver.
        foreach (var value in new[] { "5D3E9A59-E9D5-4B00-A6BD-FF34FF516548", "A7AD8041-B45A-4CAE-87A3-EECBB468A9E1", "E00958C0-C213-4ACE-AC77-FECCED2EEEA5" })
        {
            var guid = new Guid(value);
            var registration = RegisterPowerSettingNotification(window, ref guid, 0);
            if (registration != 0) _registrations.Add(registration);
        }
    }

    private nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        try
        {
            if (message == 0x0218 && (wParam == 0x000A || wParam == 0x8013 || wParam == 0x0012)) _changed();
            if (message == 0x0082) Dispose();
        }
        catch { /* Never propagate a managed exception through the native callback. */ }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    public void Dispose()
    {
        foreach (var registration in _registrations) _ = UnregisterPowerSettingNotification(registration);
        _registrations.Clear();
        if (_hooked) _ = RemoveWindowSubclass(_window, _procedure, SubclassId);
        _hooked = false;
        GC.KeepAlive(_procedure);
    }

    private delegate nint SubclassProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint RegisterPowerSettingNotification(nint recipient, ref Guid setting, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterPowerSettingNotification(nint handle);
    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProcedure procedure, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure procedure, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}
