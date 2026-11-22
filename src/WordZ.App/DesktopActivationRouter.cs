using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Windows.ApplicationModel.Activation;

namespace WordZ.App;

/// <summary>One registered instance per local library. Activation payloads never enter diagnostics.</summary>
internal static class DesktopActivationRouter
{
    private static readonly ConcurrentQueue<DesktopActivationRequest> Pending = new();
    private static AppInstance? _instance;
    private static Action? _wake;
    private static string? _notificationInbox;
    private static FileSystemWatcher? _inboxWatcher;
    private static readonly object InboxGate = new();
    private sealed record InboxNotification(string? Route, string? TaskId);

    public static bool RedirectOrRegister(string directory)
    {
        var canonical = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        var key = "CorpusAnalysis-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        _instance = AppInstance.FindOrRegisterForKey(key);
        _notificationInbox = Path.Combine(directory, "ActivationInbox");
        if (_instance.IsCurrent)
        {
            _instance.Activated += Activated;
            StartInboxWatcher();
        }
        // Register before GetActivatedEventArgs: the SDK's notification deserializer waits
        // for the COM registration to deliver its payload, including during a cold launch.
        // https://learn.microsoft.com/windows/apps/develop/notifications/app-notifications/app-notifications-quickstart
        var notificationsRegistered = DesktopNotificationRegistration.TryRegister();
        if (!notificationsRegistered && Environment.GetCommandLineArgs().Any(value =>
                value.StartsWith("----AppNotificationActivated:", StringComparison.OrdinalIgnoreCase)))
        {
            // Without a COM registration the SDK cannot deserialize this launch payload.
            // Open/focus the workspace instead of waiting for an event that cannot arrive.
            Queue(new([]));
            return !_instance.IsCurrent;
        }
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        if (!_instance.IsCurrent)
        {
            // Revoke only this process's cookie before redirection. A callback received during
            // this short registration is relayed via the bounded inbox, never to an absent UI.
            DesktopNotificationRegistration.Unregister();
            // Keep the STA pumping COM while AppLifecycle completes cross-process redirection.
            // https://learn.microsoft.com/windows/apps/windows-app-sdk/applifecycle/applifecycle-single-instance
            using var completed = new EventWaitHandle(false, EventResetMode.ManualReset);
            Exception? failure = null;
            var target = _instance;
            _ = AllowSetForegroundWindow(target.ProcessId);
            var redirect = Task.Run(async () =>
            {
                try { await target.RedirectActivationToAsync(activation); }
                catch (Exception ex) { failure = ex; }
                finally { completed.Set(); }
            });
            var handles = new[] { completed.SafeWaitHandle.DangerousGetHandle() };
            var result = CoWaitForMultipleObjects(0, uint.MaxValue, 1, handles, out _);
            if (result < 0) Marshal.ThrowExceptionForHR(result);
            redirect.GetAwaiter().GetResult();
            if (failure is not null) throw new InvalidOperationException(L("无法切回已打开的窗口。", "Could not return to the open window."));
            return true;
        }
        DrainInbox();
        Pending.Enqueue(Parse(activation, initial: true));
        return false;
    }

    public static void Attach(Action wake)
    {
        Volatile.Write(ref _wake, wake);
        DrainInbox();
        if (!Pending.IsEmpty) wake();
    }

    public static bool TryDequeue(out DesktopActivationRequest request) => Pending.TryDequeue(out request!);
    public static void Queue(DesktopActivationRequest request)
    {
        if (_instance is { IsCurrent: false }) { WriteNotificationInbox(request); return; }
        Pending.Enqueue(request); Volatile.Read(ref _wake)?.Invoke();
    }
    public static void Detach() => Volatile.Write(ref _wake, null);

    private static void Activated(object? sender, AppActivationArguments args) { DrainInbox(); Queue(Parse(args, initial: false)); }

    public static void Shutdown()
    {
        DesktopNotificationRegistration.Unregister();
        _inboxWatcher?.Dispose(); _inboxWatcher = null;
        Detach();
    }

    private static void StartInboxWatcher()
    {
        try
        {
            Directory.CreateDirectory(_notificationInbox!);
            _inboxWatcher = new FileSystemWatcher(_notificationInbox!, "*.json") { NotifyFilter = NotifyFilters.FileName };
            _inboxWatcher.Created += (_, _) => DrainInbox();
            _inboxWatcher.Renamed += (_, _) => DrainInbox();
            _inboxWatcher.Error += (_, _) => DrainInbox();
            _inboxWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // AppInstance activations and Attach still drain the inbox when watching is unavailable.
        }
    }

    private static void WriteNotificationInbox(DesktopActivationRequest request)
    {
        if (_notificationInbox is null) return;
        Directory.CreateDirectory(_notificationInbox);
        var route = DesktopActivationRequest.IsKnownRoute(request.Route) ? request.Route : null;
        var task = Guid.TryParseExact(request.TaskId, "N", out var id) ? id.ToString("N") : null;
        DesktopStateFile.Write(Path.Combine(_notificationInbox, Guid.NewGuid().ToString("N") + ".json"), new InboxNotification(route, task));
        foreach (var stale in Directory.EnumerateFiles(_notificationInbox, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).Skip(64))
        {
            try { File.Delete(stale); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void DrainInbox()
    {
        if (_instance is not { IsCurrent: true } || _notificationInbox is null) return;
        lock (InboxGate)
        {
            try
            {
                if (!Directory.Exists(_notificationInbox)) return;
                foreach (var path in Directory.EnumerateFiles(_notificationInbox, "*.json").Take(64))
                {
                    try
                    {
                        var notification = new FileInfo(path).Length <= 1024 ? DesktopStateFile.Read<InboxNotification>(path) : null;
                        if (notification is not null)
                        {
                            var route = DesktopActivationRequest.IsKnownRoute(notification.Route) ? notification.Route : null;
                            var task = Guid.TryParseExact(notification.TaskId, "N", out var id) ? id.ToString("N") : null;
                            Pending.Enqueue(new([], route, task));
                        }
                        File.Delete(path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                if (!Pending.IsEmpty) Volatile.Read(ref _wake)?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static DesktopActivationRequest Parse(AppActivationArguments args, bool initial)
    {
        if (args.Data is AppNotificationActivatedEventArgs notification)
            return DesktopActivationRequest.FromNotification(notification.Argument);
        if (args.Data is IToastNotificationActivatedEventArgs toast)
            return DesktopActivationRequest.FromNotification(toast.Argument);
        if (args.Data is IFileActivatedEventArgs files)
            return new(files.Files.Select(file => file.Path).Where(IsSupportedPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        if (args.Data is ICommandLineActivatedEventArgs command)
        {
            var values = ParseCommandLine(command.Operation.Arguments);
            if (values.Any(value => value.StartsWith("--", StringComparison.Ordinal))) return new([]);
            return new(LaunchFiles(values.Select(path => Path.IsPathRooted(path) ? path : Path.Combine(command.Operation.CurrentDirectoryPath, path))));
        }
        if (args.Data is ILaunchActivatedEventArgs launch)
            return new(LaunchFiles(string.IsNullOrWhiteSpace(launch.Arguments) && initial ? Environment.GetCommandLineArgs().Skip(1) : ParseCommandLine(launch.Arguments)));
        return new(initial ? LaunchFiles(Environment.GetCommandLineArgs().Skip(1)) : []);
    }

    private static string[] LaunchFiles(IEnumerable<string> arguments)
    {
        var values = arguments.ToArray();
        // Developer command modes carry directory arguments which are not corpus imports.
        if (values.Any(value => value.StartsWith("--", StringComparison.Ordinal))) return [];
        return values.Where(IsSupportedPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsSupportedPath(string path) => !string.IsNullOrWhiteSpace(path) &&
        (Directory.Exists(path) || WordZ.Core.IO.CorpusFileImporter.IsSupported(path));

    internal static string[] ParseCommandLine(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return [];
        var pointer = CommandLineToArgvW(commandLine, out var count);
        if (pointer == 0) return [];
        try
        {
            var result = new string[count];
            for (var i = 0; i < count; i++) result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * IntPtr.Size)) ?? "";
            return result;
        }
        finally { _ = LocalFree(pointer); }
    }

    [DllImport("ole32.dll")]
    private static extern int CoWaitForMultipleObjects(uint flags, uint milliseconds, uint count, nint[] handles, out uint index);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
