using System.Text.Json;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunUiSmokeIfRequestedAsync()
    {
        var directory = Environment.GetEnvironmentVariable("WORDZ_UI_SMOKE_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        if (Environment.GetEnvironmentVariable("WORDZ_UI_SMOKE_HEADLESS") == "1") AppWindow.Hide();
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "checkpoint.txt"), "starting");
        var checks = new List<object>();
        static async Task WaitForUiAsync(Func<bool> ready)
        {
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (!ready() && DateTime.UtcNow < deadline) await Task.Delay(25);
        }
        try
        {
            if (Environment.GetEnvironmentVariable("CORPUSANALYSIS_EXPECT_PACKAGE_IDENTITY") == "1" && !HasPackageIdentity)
                throw new InvalidOperationException("The MSIX smoke process has no package identity.");
            if (_documents.Count == 0) await ImportDemoAsync();
            foreach (var route in new[] { "frequency", "kwic", "plot", "ngram", "cluster", "collocate", "compare", "keyword" })
            {
                await File.WriteAllTextAsync(Path.Combine(directory, "checkpoint.txt"), "navigate:" + route);
                await NavigateAsync(route);
                await File.WriteAllTextAsync(Path.Combine(directory, "checkpoint.txt"), "parameters:" + route);
                _query.Text = route is "cluster" or "kwic" or "plot" or "collocate" ? "climate" : "";
                if (route is "compare" or "keyword")
                {
                    _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(s => s.Label.Contains("科技"));
                    _referenceScope.SelectedItem = ((IEnumerable<ScopeChoice>)_referenceScope.ItemsSource).First(s => s.Label.Contains("日常"));
                }
                await File.WriteAllTextAsync(Path.Combine(directory, "checkpoint.txt"), "calculate:" + route);
                await RunAnalysisAsync();
                if (_notice.IsOpen && _notice.Severity == Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error) throw new InvalidOperationException(_notice.Message);
                if (route != "plot" && _allRows.Count == 0) throw new InvalidOperationException(route + " 没有结果");
                checks.Add(new { route, success = true, rows = route == "plot" ? -1 : _allRows.Count });
            }
            await NavigateAsync("frequency");
            _sttrSegment.Value = 10; _normalization.SelectedItem = 10000d; await RunAnalysisAsync();
            if (_columns.Count != 8 || _corpusOverview is not { Tokens: > 0, Types: > 0, STTR: not null }) throw new InvalidOperationException("词频或整体统计缺失");
            if (_allRows.Any(r => (long)r.Values[4]! > _corpusOverview.SentenceCount)) throw new InvalidOperationException("句子Range超出整体句子数");
            var baseline = (double)_allRows[0].Values[3]!;
            _normalization.SelectedItem = 1000d; await RunAnalysisAsync();
            if (Math.Abs((double)_allRows[0].Values[3]! * 10 - baseline) > 1e-8) throw new InvalidOperationException("标准频次基数未生效");
            checks.Add(new { route = "profile_and_normalization", success = true });
            MoveColumn(1, 0); ResizeColumn(1, 47); SaveColumnLayout();
            var width = _columnWidths[1];
            await RunAnalysisAsync();
            if (_columnOrder[0] != 1 || _columnWidths[1] != width) throw new InvalidOperationException("表格列序或宽度未保存");
            _rowFilter.Text = "climate";
            await WaitForUiAsync(() => _visibleRows.Count == 1 && (string)_visibleRows[0].Values[1]! == "climate");
            if (_visibleRows.Count != 1 || (string)_visibleRows[0].Values[1]! != "climate") throw new InvalidOperationException("表格筛选失效");
            checks.Add(new { route = "table_layout_filter", success = true });
            _analysisPreferences.Stopwords = ["climate"]; _useStopwords.IsChecked = true; await RunAnalysisAsync();
            if (_allRows.Any(r => (string)r.Values[1]! == "climate")) throw new InvalidOperationException("停用词未过滤");
            if (_corpusOverview!.IncludedTokens >= _corpusOverview.Tokens) throw new InvalidOperationException("停用词统计缺失");
            checks.Add(new { route = "stopwords", success = true });
            _analysisPreferences.Stopwords = []; _analysisPreferences.UseStopwords = false; SaveAnalysisPreferences();
            await NavigateAsync("kwic"); _useStopwords.IsChecked = false; _query.Text = "cli"; await UpdateSuggestionsAsync(_query);
            if (_query.ItemsSource is not IEnumerable<string> suggestions || !suggestions.Contains("climate")) throw new InvalidOperationException("语料联想词缺失");
            checks.Add(new { route = "search_suggestions", success = true });
            _query.Text = "climate"; await RunAnalysisAsync();
            _rowFilter.Text = "policy";
            await WaitForUiAsync(() => _visibleRows.Count > 0 && _visibleRows.Count < _allRows.Count);
            if (_visibleRows.Count == 0 || _visibleRows.Count >= _allRows.Count)
                throw new InvalidOperationException("会话验证前，语境行筛选未完成");
            var preservedCount = _allRows.Count;
            var preservedVisible = _visibleRows.Count;
            await NavigateAsync("frequency"); await NavigateAsync("kwic");
            await Task.Delay(50);
            if (_query.Text != "climate" || _allRows.Count != preservedCount || _rowFilter.Text != "policy" || _visibleRows.Count != preservedVisible)
                throw new InvalidOperationException($"切换工具后丢失分析会话：query={_query.Text}, rows={_allRows.Count}/{preservedCount}, filter={_rowFilter.Text}, visible={_visibleRows.Count}/{preservedVisible}");
            checks.Add(new { route = "analysis_session_restore", success = true });
            await NavigateAsync("settings");
            var settingsBefore = _settings;
            SaveDesktopPreferences(_settings with { Theme = "dark" });
            if (_navigation.RequestedTheme != Microsoft.UI.Xaml.ElementTheme.Dark) throw new InvalidOperationException("深色主题未生效");
            SaveDesktopPreferences(_settings with { Theme = "light", AccessibilityMode = true });
            if (_navigation.RequestedTheme != Microsoft.UI.Xaml.ElementTheme.Light || DesktopAnimationsEnabled) throw new InvalidOperationException("浅色/无障碍设置未生效");
            if (AppSettings.Load(_dataDirectory).Theme != "light") throw new InvalidOperationException("设置未保存");
            SaveDesktopPreferences(settingsBefore);
            checks.Add(new { route = "settings_theme_accessibility", success = true, storeIdentity = HasPackageIdentity });
            SetDesktopBusy(true); SetDesktopProgress(1, 2); SetDesktopBusy(false);
            if (_desktopBusyCount != 0) throw new InvalidOperationException("任务栏进度计数未复原");
            checks.Add(new { route = "desktop_task_lifecycle", success = true });
            var watchRoot = Path.Combine(_dataDirectory, "watch-fixture");
            Directory.CreateDirectory(watchRoot);
            var watchSource = Path.Combine(watchRoot, "watched.txt");
            await File.WriteAllTextAsync(watchSource, "watched initial source unique fixture");
            _folderWatchOptions = new FolderWatchOptions(watchRoot, true, true);
            SaveAndRestartFolderWatcher();
            WordZ.Core.Storage.CorpusDocumentInfo? watched = null;
            for (var attempt = 0; attempt < 30 && watched is null; attempt++)
            {
                await Task.Delay(300);
                await ProcessFolderWatchQueueAsync();
                watched = (await _repository.ListDocumentsAsync()).FirstOrDefault(d => d.SourcePath == watchSource);
            }
            if (watched is null) throw new InvalidOperationException("监控文件未导入");
            await File.WriteAllTextAsync(watchSource, "watched updated source unique fixture extra");
            var watchUpdated = false;
            for (var attempt = 0; attempt < 30 && !watchUpdated; attempt++)
            {
                await Task.Delay(300);
                await ProcessFolderWatchQueueAsync();
                watchUpdated = (await _repository.LoadDocumentAsync(watched.Id))?.Text == "watched updated source unique fixture extra";
            }
            if (!watchUpdated) throw new InvalidOperationException("监控文件修改未同步");
            File.Delete(watchSource);
            await Task.Delay(400);
            if ((await _repository.LoadDocumentAsync(watched.Id))?.DeletedAt is not null) throw new InvalidOperationException("监控源删除影响了语料库");
            _folderWatchOptions = _folderWatchOptions with { Enabled = false }; SaveAndRestartFolderWatcher();
            checks.Add(new { route = "folder_watch_create_update_delete", success = true });
            var notificationRegistered = EnsureDesktopNotifications();
            checks.Add(new { route = "notification_registration", available = notificationRegistered, fallback = !notificationRegistered, detail = _notificationRegistrationError });
            await NavigateAsync("chi"); checks.Add(new { route = "chi", success = _body.Children.Count > 0 });
            var backup = Path.Combine(_dataDirectory, "ui-smoke-restore.db");
            await _repository.BackupAsync(backup);
            var importStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var importTask = RunImportOperationAsync("验证中的批量导入", async token =>
            {
                await _repository.ImportDocumentAsync("before-restore.txt", "temporary import", cancellationToken: token);
                importStarted.SetResult();
                await Task.Delay(Timeout.Infinite, token);
                await _repository.ImportDocumentAsync("late-import.txt", "must never be written", cancellationToken: token);
                return new LibraryImportOutcome(2, []);
            });
            await importStarted.Task;
            await RestoreLibraryFromPathAsync(backup);
            await importTask;
            var afterRestore = await _repository.ListDocumentsAsync();
            if (afterRestore.Any(d => d.Name is "before-restore.txt" or "late-import.txt")) throw new InvalidOperationException("批量导入与恢复发生交叉写入");
            checks.Add(new { route = "import_restore_exclusion", success = true });
            await NavigateAsync("kwic"); _query.Text = "climate";
            var oldAnalysis = RunAnalysisAsync();
            await NavigateAsync("ngram");
            var expectedRows = _allRows;
            await oldAnalysis;
            if (_route != "ngram" || !ReferenceEquals(_allRows, expectedRows))
                throw new InvalidOperationException("切换页面后回放了旧分析结果");
            checks.Add(new { route = "stale_results_exclusion", success = true });
            var first = _documents.First(d => d.Name.Contains("Climate"));
            await OpenDocumentAsync(first.Id.ToString(), 0, 7);
            if (_locatorHitRun?.Text != "Climate" || _locatorText?.TextHighlighters.Count != 0 || _locatorText.Blocks.Count != 1) throw new InvalidOperationException("原文定位字符高亮不一致");
            checks.Add(new { route = "locator", success = true });
            await NavigateAsync("frequency");
            if (_lastCompletedCalculation is not null) throw new InvalidOperationException("恢复语料库后仍复用了旧语料结果");
            checks.Add(new { route = "analysis_session_invalidation", success = true });
            await RunResearchSmokeAsync(checks, directory);
            await RunWorkflowResearchSmokeAsync(checks);
            await RunAdvancedQuerySmokeAsync(checks);
            await RunCorpusFoundationSmokeAsync(checks);
            await RunDiskCorpusSmokeAsync(checks);
            await RunGraphicsAccessibilitySmokeAsync(checks);
            await RunAuditResultsSmokeAsync(checks, directory);
            await RunAuditSequenceSmokeAsync(checks);
            await RunNativeDesktopSmokeAsync(checks);
            await RunInitializationRecoverySmokeAsync(checks);
            await RunSettingsRecoverySmokeAsync(checks);
            await RunMotionSmokeAsync(checks);
            await NavigateAsync("frequency");
            _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(s => s.Key == "all");
            _minFrequency.Value = 1; _minRange.Value = 1; _useStopwords.IsChecked = false;
            _advancedUseMetadata.IsChecked = false;
            _rowFilter.Text = "";
            await RunAnalysisAsync();
            if (_notice.IsOpen && _notice.Severity == Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error)
                throw new InvalidOperationException(_notice.Message);
            if (_lastCompletedCalculation is null || _allRows.Count == 0 || _corpusOverview?.DocumentCount != _documents.Count)
                throw new InvalidOperationException("验证完成后未恢复全部语料的词频工作区");
            checks.Add(new { route = "final_default_workspace", success = true, documents = _documents.Count, rows = _allRows.Count });
            await File.WriteAllTextAsync(Path.Combine(directory, "checkpoint.txt"), "completed");
            await File.WriteAllTextAsync(Path.Combine(directory, "ui-smoke.json"), JsonSerializer.Serialize(new { success = true, checks }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "ui-smoke.json"), JsonSerializer.Serialize(new { success = false, checks, error = ex.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
            ShowError(ex);
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("WORDZ_UI_SMOKE_EXIT") == "1") DispatcherQueue.TryEnqueue(Close);
        }
    }
}
