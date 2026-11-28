using System.Diagnostics;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using WordZ.Core.Analysis;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunNativeDesktopSmokeAsync(List<object> checks)
    {
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        var preferences = _settings;
        SaveDesktopPreferences(preferences with { PowerMode = "saving" });
        Require(BackgroundConcurrency == 1, "Energy saver concurrency is not applied.");
        SaveDesktopPreferences(preferences with { PowerMode = "performance" });
        Require(BackgroundConcurrency is >= 1 and <= 8 && _engine.ExecutionOptions.MaxDegreeOfParallelism == BackgroundConcurrency,
            "Performance policy is not connected to the analysis engine.");
        await Task.Run(() => { using var outer = EnterBackgroundWorkScope(); using var inner = EnterBackgroundWorkScope(); });
        SaveDesktopPreferences(preferences);
        checks.Add(new { route = "power_policy_live_engine_and_nested_worker_scope", success = true });

        var originalPosition = AppWindow.Position; var originalSize = AppWindow.Size;
        var presenter = AppWindow.Presenter as OverlappedPresenter;
        var maximized = presenter?.State == OverlappedPresenterState.Maximized;
        presenter?.Restore();
        AppWindow.Resize(new SizeInt32(Math.Max(640, originalSize.Width - 40), Math.Max(480, originalSize.Height - 40)));
        await Task.Delay(650);
        var placement = DesktopStateFile.Read<DesktopWindowState>(Path.Combine(_dataDirectory, "window-placement.json"));
        Require(placement is { Width: > 0, Height: > 0, Dpi: > 0 }, "Window placement was not saved.");
        AppWindow.MoveAndResize(new RectInt32(originalPosition.X, originalPosition.Y, originalSize.Width, originalSize.Height));
        if (maximized) presenter?.Maximize();
        checks.Add(new { route = "window_placement_save", success = true, placement!.Dpi });

        var workspaceEnabled = _workspaceReady;
        _workspaceReady = true;
        try
        {
            await NavigateAsync("kwic");
            _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(c => c.Key == "all");
            _query.Text = "climate"; _searchMode.SelectedIndex = 0; _wholeWord.IsChecked = true; _caseSensitive.IsChecked = false;
            _advancedUseList.IsChecked = false; _advancedUseContext.IsChecked = false; _advancedUseMetadata.IsChecked = false;
            _useStopwords.IsChecked = false;
            await RunAnalysisAsync();
            Require(_allRows.Count > 0, "Notification task fixture has no matches.");
            var originalCount = _allRows.Count;
            _rowFilter.Text = "climate";
            // Task history must remain ordered after repeated insert/evict cycles, regardless of focus.
            for (var index = 0; index < 40; index++) CaptureNotificationAnalysis(Guid.NewGuid().ToString("N"), "kwic");
            var taskId = Guid.NewGuid().ToString("N");
            CaptureNotificationAnalysis(taskId, "kwic");
            _query.Text = "policy";
            await RunAnalysisAsync();
            Require(await RestoreNotificationAnalysisAsync(taskId, "kwic") && _query.Text == "climate" && _allRows.Count == originalCount,
                "Notification activation did not restore its exact task.");
            await NavigateAsync("frequency");
            var inboxFile = Path.Combine(_dataDirectory, "ActivationInbox", Guid.NewGuid().ToString("N") + ".json");
            DesktopStateFile.Write(inboxFile, new { Route = "kwic", TaskId = taskId });
            var activationDeadline = DateTime.UtcNow.AddSeconds(5);
            while ((_route != "kwic" || File.Exists(inboxFile)) && DateTime.UtcNow < activationDeadline) await Task.Delay(25);
            Require(_route == "kwic" && _query.Text == "climate" && _allRows.Count == originalCount && !File.Exists(inboxFile),
                "Relayed notification did not reach the main window or consume its local inbox entry.");
            checks.Add(new { route = "notification_exact_task_parameters_and_result", success = true });

            SaveWorkspaceSafely();
            var saved = WorkspaceStateStore.Load<SavedWorkspace>(WorkspacePath);
            Require(saved is { Route: "kwic" } && saved.Analyses["kwic"].Parameters.Query == "climate", "Workspace parameters were not persisted.");
            _workspaceRestoring = true;
            await NavigateAsync("library");
            _analysisSessions.Clear(); _savedAnalysisViews.Clear(); _notificationResults.Clear(); _notificationAnalyses.Clear();
            _workspaceRestoring = false;
            await RestoreWorkspaceAfterLaunchAsync(verification: true);
            Require(_route == "kwic" && _query.Text == "climate" && _lastCompletedCalculation is null,
                "A cold workspace must restore parameters without stale calculated results.");
            Require(_notificationAnalyses.ContainsKey(taskId), "Notification parameters did not survive a cold workspace reload.");
            await RunAnalysisAsync();
            Require(_allRows.Count == originalCount && _rowFilter.Text == "climate", "Restored query or result view differs after recalculation.");
            checks.Add(new { route = "workspace_persist_reload_recalculate_view", success = true });

            var priorWorkspace = saved!;
            var priorKwic = priorWorkspace.Analyses["kwic"];
            foreach (var priorSize in new[] { 55, 7 })
            {
                var priorResearch = priorKwic.Parameters.Research with { ContextSize = priorSize, ContextUnit = ContextUnit.Characters };
                priorWorkspace.Analyses["kwic"] = priorKwic with { Parameters = priorKwic.Parameters with { Research = priorResearch } };
                await NavigateAsync("library");
                WorkspaceStateStore.Save(WorkspacePath, priorWorkspace with { UsesWordContextDefaults = false });
                await RestoreWorkspaceAfterLaunchAsync(verification: true);
                var expected = priorSize == 55 ? ResearchParameters.Default : priorResearch;
                var restored = CaptureResearchParameters();
                Require(restored.ContextSize == expected.ContextSize &&
                    restored.ContextUnit == expected.ContextUnit, "KWIC context defaults or an explicit character window was restored incorrectly.");
            }
            checks.Add(new { route = "workspace_kwic_default_word_context_migration", success = true });
        }
        finally
        {
            _workspaceTimer?.Stop(); _workspaceSaveDebounce?.Stop();
            _workspaceRestoring = false; _workspaceReady = workspaceEnabled;
        }

        var activationSource = Path.Combine(_dataDirectory, "activation fixture with spaces.txt");
        await File.WriteAllTextAsync(activationSource, "external activation unique fixture climate token");
        var launch = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        launch.ArgumentList.Add(activationSource);
        using (var process = Process.Start(launch) ?? throw new InvalidOperationException("Could not launch the activation test process."))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
            Require(process.ExitCode == 0, "The secondary instance did not redirect cleanly.");
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!(await _repository.ListDocumentsAsync()).Any(d => d.SourcePath == activationSource) && DateTime.UtcNow < deadline) await Task.Delay(100);
            Require((await _repository.ListDocumentsAsync()).Any(d => d.SourcePath == activationSource), "File activation with spaces did not reach the existing instance.");
        }
        checks.Add(new { route = "single_instance_cross_process_file_activation_spaces", success = true });
    }
}
