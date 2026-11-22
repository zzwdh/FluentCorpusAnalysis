using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WordZ.App;

/// <summary>Transient native Shell notification, independent of Windows App Runtime registration.</summary>
internal sealed class WindowsShellNotifications : IDisposable
{
    private const uint IconId = 0x575A;
    private const nuint SubclassId = 0x575A;
    private readonly nint _window;
    private readonly Action _activate;
    private readonly SubclassProcedure _procedure;
    private uint _callbackMessage, _taskbarCreatedMessage;
    private nint _icon;
    private bool _ownsIcon, _hooked, _iconAdded, _disposed;

    public WindowsShellNotifications(nint window, Action activate)
    {
        _window = window;
        _activate = activate;
        _procedure = WindowProcedure; // Keep the managed reverse-P/Invoke delegate alive.
    }

    public bool TryShow(string title, string message, out string? error)
    {
        error = null;
        if (_disposed) { error = L("窗口已关闭。", "The window is closed."); return false; }
        try
        {
            if (!EnsureWindowHook(out error)) return false;
            var data = CreateIconData();
            if (!_iconAdded)
            {
                data.Flags = 0x01 | 0x02 | 0x04 | 0x80; // MESSAGE | ICON | TIP | SHOWTIP
                data.CallbackMessage = _callbackMessage;
                data.Icon = GetIcon();
                data.Tip = "FluentCorpusAnalysis";
                if (!ShellNotifyIcon(0, ref data)) { error = NativeError(L("无法建立通知图标", "Could not create the notification icon")); return false; }
                _iconAdded = true;
                data.TimeoutOrVersion = 4;
                if (!ShellNotifyIcon(4, ref data))
                {
                    error = NativeError(L("无法配置通知图标", "Could not configure the notification icon"));
                    Clear();
                    return false;
                }
            }

            data = CreateIconData();
            data.Flags = 0x10; // NIF_INFO
            data.InfoTitle = Truncate(title, 48);
            data.Info = Truncate(message, 200);
            data.InfoFlags = 0x01 | 0x10 | 0x80; // INFO | NOSOUND | RESPECT_QUIET_TIME
            if (ShellNotifyIcon(1, ref data)) return true;
            error = NativeError(L("Windows 未接收通知", "Windows did not accept the notification"));
            Clear();
            return false;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or Win32Exception)
        {
            error = ex.Message;
            Clear();
            return false;
        }
    }

    public void Clear()
    {
        if (!_iconAdded) return;
        _iconAdded = false;
        var data = CreateIconData();
        _ = ShellNotifyIcon(2, ref data);
    }

    private bool EnsureWindowHook(out string? error)
    {
        error = null;
        if (_hooked) return true;
        _callbackMessage = RegisterWindowMessage("WordZ.TransientNotification.97FC617D");
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        if (_callbackMessage == 0 || !SetWindowSubclass(_window, _procedure, SubclassId, 0))
        {
            error = NativeError(L("无法连接通知窗口", "Could not connect the notification window"));
            return false;
        }
        _hooked = true;
        return true;
    }

    private nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam, nuint subclassId, nuint reference)
    {
        try
        {
            if (message == _callbackMessage)
            {
                var value = unchecked((ulong)(long)lParam);
                if (((value >> 16) & 0xffff) == IconId)
                {
                    var notification = (uint)(value & 0xffff);
                    if (notification is 0x0400 or 0x0401 or 0x0405) // SELECT, KEYSELECT, BALLOONUSERCLICK
                    {
                        Clear();
                        _activate();
                        return 0;
                    }
                    if (notification is 0x0403 or 0x0404 or 0x007B) // HIDE, TIMEOUT, CONTEXTMENU
                    {
                        Clear();
                        return 0;
                    }
                }
            }
            if (message == _taskbarCreatedMessage) _iconAdded = false;
            if (message == 0x0082) // WM_NCDESTROY
            {
                Clear();
                _ = RemoveWindowSubclass(window, _procedure, SubclassId);
                _hooked = false;
            }
        }
        catch { /* A managed exception must never cross the native window-procedure boundary. */ }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private nint GetIcon()
    {
        if (_icon != 0) return _icon;
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "WordZ.ico");
        if (File.Exists(path))
        {
            _icon = LoadImage(0, path, 1, 0, 0, 0x10 | 0x40); // ICON | LOADFROMFILE | DEFAULTSIZE
            _ownsIcon = _icon != 0;
        }
        if (_icon == 0) _icon = LoadIcon(0, 32512); // Shared IDI_APPLICATION
        return _icon;
    }

    private NotifyIconData CreateIconData() => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = _window, Id = IconId,
        Tip = "", Info = "", InfoTitle = ""
    };

    private static string Truncate(string text, int maximum)
    {
        text = text.Replace('\0', ' ');
        if (text.Length <= maximum) return text;
        var end = maximum;
        if (char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end])) end--;
        return text[..end];
    }

    private static string NativeError(string message)
    {
        var code = Marshal.GetLastWin32Error();
        return code == 0 ? message + "。" : message + "：" + new Win32Exception(code).Message;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Clear();
        if (_hooked) _ = RemoveWindowSubclass(_window, _procedure, SubclassId);
        _hooked = false;
        if (_ownsIcon && _icon != 0) _ = DestroyIcon(_icon);
        _icon = 0;
        GC.KeepAlive(_procedure);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid GuidItem;
        public nint BalloonIcon;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProcedure(nint window, uint message, nuint wParam, nint lParam, nuint subclassId, nuint reference);
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string message);
    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProcedure procedure, nuint id, nuint reference);
    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure procedure, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode)]
    private static extern nint LoadImage(nint instance, string name, uint type, int width, int height, uint load);
    [DllImport("user32.dll", EntryPoint = "LoadIconW")]
    private static extern nint LoadIcon(nint instance, nint name);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);
}
