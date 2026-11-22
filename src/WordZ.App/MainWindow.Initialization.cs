using Microsoft.UI.Xaml.Controls;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private StartupCoordinator? _startup;
    private bool _startupRunning, _startupProbesStarted;

    private Func<CancellationToken, Task>[] CreateApplicationStartupSteps() => [
        token => _repository.InitializeAsync(token),
        token => RefreshCatalogAsync(token),
        _ => { InitializeFolderWatcher(); return Task.CompletedTask; },
        _ => NavigateAsync("library"),
        _ => RestoreWorkspaceAfterLaunchAsync(),
        _ => { InitializeDesktopActivation(); return Task.CompletedTask; }
    ];

    private async Task InitializeApplicationAsync()
    {
        if (_startupRunning || _initialized || _libraryClosed) return;
        _startupRunning = true;
        _startup ??= new StartupCoordinator(CreateApplicationStartupSteps());
        try
        {
            await _startup.RunAsync(_libraryOperations.LifetimeToken);
            if (_libraryClosed) return;
            _initialized = true;
            // Attach can wake while startup is still incomplete; drain once the window is ready.
            await ProcessDesktopActivationsAsync();
            ShowSettingsRecoveryNotice();
            if (_startupProbesStarted) return;
            _startupProbesStarted = true;
            if (await RunDiagnosticsSmokeIfRequestedAsync()) return;
            if (await RunLocalizationSmokeIfRequestedAsync()) return;
            await RunUiSmokeIfRequestedAsync();
        }
        catch (OperationCanceledException) when (_libraryClosed) { }
        catch (Exception ex)
        {
            if (_libraryClosed) return;
            ShowError(ex);
            _notice.ActionButton = ActionButton(L("重试打开语料库", "Retry opening the library"), InitializeApplicationAsync);
        }
        finally { _startupRunning = false; }
    }
}
