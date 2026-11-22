using Microsoft.Windows.AppNotifications;

namespace WordZ.App;

/// <summary>One process owns one COM registration cookie; the window reuses this early registration.</summary>
internal static class DesktopNotificationRegistration
{
    private static readonly object Gate = new();
    private static AppNotificationManager? _manager;
    private static bool _attempted, _registered;
    public static string? Error { get; private set; }

    public static bool TryRegister()
    {
        lock (Gate)
        {
            if (_attempted) return _registered;
            _attempted = true;
            AppNotificationManager? manager = null;
            try
            {
                if (!AppNotificationManager.IsSupported())
                {
                    Error = L("当前运行方式不支持 Windows 通知，请使用普通权限运行。", "Windows notifications are unavailable in this mode. Run with standard user privileges.");
                    return false;
                }
                manager = AppNotificationManager.Default;
                // A COM activation can arrive before any window exists. Subscribe before Register.
                manager.NotificationInvoked += NotificationInvoked;
                manager.Register();
                _manager = manager; _registered = true; Error = null;
                return true;
            }
            catch (Exception ex)
            {
                if (manager is not null) manager.NotificationInvoked -= NotificationInvoked;
                Error = ex.Message;
                return false;
            }
        }
    }

    private static void NotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        try { DesktopActivationRouter.Queue(DesktopActivationRequest.FromNotification(args.Argument)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Activation arguments remain local and never enter diagnostics.
        }
    }

    public static void Unregister()
    {
        lock (Gate)
        {
            if (!_registered || _manager is null) return;
            try { _manager.Unregister(); }
            catch (System.Runtime.InteropServices.COMException) { }
            // Keep the callback attached until process exit so an already-connected COM caller
            // can finish relaying its notification. Never call UnregisterAll: that removes assets.
            _registered = false;
        }
    }
}
