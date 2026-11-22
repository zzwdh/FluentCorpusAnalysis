using WordZ.Core.IO;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private bool _processingDesktopActivation;
    private string? _lastHandledNotificationTask;
    private long _lastHandledNotificationTick;
    private DesktopNotificationTarget? _lastNotificationTarget;
    private readonly Dictionary<string, DesktopNotificationTarget> _notificationTargets = new(StringComparer.Ordinal);

    private void InitializeDesktopActivation()
    {
        foreach (var target in (DesktopStateFile.Read<DesktopNotificationTarget[]>(Path.Combine(_dataDirectory, "notification-targets.json")) ?? []).OfType<DesktopNotificationTarget>())
            if (target is not null && Guid.TryParseExact(target.TaskId, "N", out _) && DesktopActivationRequest.IsKnownRoute(target.Route))
                _notificationTargets[target.TaskId] = target;
        DesktopActivationRouter.Attach(() => DispatcherQueue.TryEnqueue(async () => await ProcessDesktopActivationsAsync()));
        _ = EnsureDesktopNotifications(); // Registration also receives notification launches after a cold start.
    }

    private async Task ProcessDesktopActivationsAsync()
    {
        if (_processingDesktopActivation || !_initialized || _desktopDisposed) return;
        _processingDesktopActivation = true;
        try
        {
            while (DesktopActivationRouter.TryDequeue(out var request))
            {
                try { await HandleDesktopActivationAsync(request); }
                catch (Exception ex) { if (!_desktopDisposed) ShowError(ex); }
            }
        }
        finally { _processingDesktopActivation = false; }
    }

    internal async Task HandleDesktopActivationAsync(DesktopActivationRequest request)
    {
        if (_desktopDisposed) return;
        WindowsIntegration.BringToForeground(WinRT.Interop.WindowNative.GetWindowHandle(this));
        Activate();
        if (request.Files.Length > 0)
        {
            // Repeated Explorer opens queue behind an in-progress import instead of losing files.
            await _libraryOperations.WaitForIdleAsync();
            await NavigateAsync("library");
            RejectBusyLibraryOperation();
            await RunImportOperationAsync(L("打开文件", "Open files"), async token =>
            {
                var paths = await Task.Run(() => EnumerateActivatedFiles(request.Files, token)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), token);
                return await ImportPathsCoreAsync(paths, null, null, token);
            });
            return;
        }
        if (request.TaskId is not null)
        {
            var now = Environment.TickCount64;
            if (_lastHandledNotificationTask == request.TaskId && now - _lastHandledNotificationTick < 1500) return;
            _lastHandledNotificationTask = request.TaskId; _lastHandledNotificationTick = now;
        }
        var targetRoute = request.TaskId is not null && _notificationTargets.TryGetValue(request.TaskId, out var target)
            ? target.Route : request.Route;
        if (!DesktopActivationRequest.IsKnownRoute(targetRoute)) return;
        if (request.TaskId is not null && await RestoreNotificationAnalysisAsync(request.TaskId, targetRoute!)) return;
        // Keep the completed in-memory result when the user is already on its page.
        if (_route != targetRoute || _auxiliaryKind is not null) await NavigateAsync(targetRoute!);
        if (request.TaskId is not null && IsAnalysisRoute(targetRoute!) && _lastCompletedCalculation is null)
            Notify(L("已打开对应分析；请运行分析以生成当前语料的结果。", "The analysis is open. Run it to generate results for the current corpus."));
    }

    private static IEnumerable<string> EnumerateActivatedFiles(IEnumerable<string> paths, CancellationToken token)
    {
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(path))
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true,
                    IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System }))
                {
                    token.ThrowIfCancellationRequested();
                    if (CorpusFileImporter.IsSupported(file)) yield return file;
                }
            }
            else if (CorpusFileImporter.IsSupported(path)) yield return path;
        }
    }

    private DesktopNotificationTarget RecordNotificationTarget(string? route, string? taskId)
    {
        var safeRoute = DesktopActivationRequest.IsKnownRoute(route) ? route! : "library";
        var safeId = Guid.TryParseExact(taskId, "N", out var parsed) ? parsed.ToString("N") : Guid.NewGuid().ToString("N");
        var target = new DesktopNotificationTarget(safeId, safeRoute, DateTimeOffset.UtcNow);
        CaptureNotificationAnalysis(safeId, safeRoute);
        _notificationTargets[safeId] = target;
        var retained = _notificationTargets.Values.OrderByDescending(value => value.Created).Take(64).ToArray();
        _notificationTargets.Clear();
        foreach (var item in retained) _notificationTargets[item.TaskId] = item;
        try { DesktopStateFile.Write(Path.Combine(_dataDirectory, "notification-targets.json"), retained); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return target;
    }
}
