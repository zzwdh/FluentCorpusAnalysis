using System.Text.Json;
using Microsoft.UI.Xaml;
using WordZ.Core.Analysis;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private sealed record SavedResultView(string Filter, int SortColumn, bool Descending, int Page);
    private sealed record SavedAnalysis(AnalysisParameters Parameters, SavedResultView? View);
    private sealed record SavedReader(long DocumentId, int Position, string Query, int SearchMode, bool WholeWord, bool CaseSensitive,
        ResearchConcordanceQuery? Lookup = null, SavedReaderRules? Rules = null);
    // Collection interfaces are kept out of the serialized rule storage so reload does not
    // depend on a serializer's ability to instantiate arbitrary IReadOnlySet implementations.
    private sealed record SavedReaderRules(TokenizationOptions Scalars, string[]? Stopwords,
        Dictionary<string, string>? Headwords, string[]? Chinese, string[][]? StopLists, string[][]? AllowLists)
    {
        public static SavedReaderRules Capture(TokenizationOptions options) => new(
            options with { Stopwords = null, HeadwordMap = null, CustomChineseWords = null, StopwordLists = null, AllowwordLists = null },
            options.Stopwords?.ToArray(), options.HeadwordMap?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            options.CustomChineseWords?.ToArray(), options.StopwordLists?.Select(list => list.ToArray()).ToArray(),
            options.AllowwordLists?.Select(list => list.ToArray()).ToArray());

        public TokenizationOptions Restore()
        {
            if (Scalars is null) throw new InvalidDataException("The saved reader rules are missing.");
            static IReadOnlyList<IReadOnlySet<string>>? Lists(string[][]? lists) => lists?.Select(list =>
                (IReadOnlySet<string>)(list ?? throw new InvalidDataException("A saved reader word list is invalid."))
                    .ToHashSet(StringComparer.Ordinal)).ToArray();
            return AnalysisOptionsSnapshot.Tokenization(Scalars with
            {
                Stopwords = Stopwords?.ToHashSet(StringComparer.Ordinal), HeadwordMap = Headwords, CustomChineseWords = Chinese,
                StopwordLists = Lists(StopLists), AllowwordLists = Lists(AllowLists)
            });
        }
    }
    private TokenizationOptions? _savedReaderRuleSource;
    private SavedReaderRules? _savedReaderRules;
    private sealed record SavedNotificationAnalysis(string Route, SavedAnalysis Analysis);
    private sealed record SavedWorkspace(string Route, long[] SelectedDocuments, string LibraryScope, string LibraryFilter,
        Dictionary<string, SavedAnalysis> Analyses, SavedReader? Reader, bool WasRunning,
        Dictionary<string, SavedNotificationAnalysis>? NotificationAnalyses = null, bool UsesWordContextDefaults = false);

    private DispatcherTimer? _workspaceTimer, _workspaceSaveDebounce;
    private bool _workspaceReady, _workspaceRestoring;
    private string? _lastWorkspaceJson;
    private readonly Dictionary<string, SavedAnalysis> _savedAnalysisViews = new();
    private readonly RecentTaskMap<SavedNotificationAnalysis> _notificationAnalyses = new();
    private readonly RecentTaskMap<AnalysisSession> _notificationResults = new();
    private string WorkspacePath => Path.Combine(_dataDirectory, "workspace.json");
    private static bool IsWorkspaceRoute(string route) => IsAnalysisRoute(route) || route is "library" or "locator" or "chi";

    private async Task RestoreWorkspaceAfterLaunchAsync(bool verification = false)
    {
        // Verification fixtures have a separate lifecycle and must start predictably.
        if (!verification && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WORDZ_UI_SMOKE_DIR")) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CORPUSANALYSIS_SENTRY_VERIFY_DIR")))) return;
        _workspaceRestoring = true;
        try
        {
            var saved = WorkspaceStateStore.Load<SavedWorkspace>(WorkspacePath);
            if (saved is null) return;
            var validIds = _documents.Select(d => d.Id).ToHashSet();
            foreach (var (taskId, notification) in saved.NotificationAnalyses ?? [])
                if (Guid.TryParseExact(taskId, "N", out _) && notification is not null && IsAnalysisRoute(notification.Route) &&
                    notification.Analysis is not null && CanRestoreParameters(notification.Analysis.Parameters))
                    _notificationAnalyses[taskId] = notification;
            _selectedDocuments.UnionWith((saved.SelectedDocuments ?? []).Where(validIds.Contains));
            foreach (var (route, analysis) in saved.Analyses ?? [])
            {
                if (!IsAnalysisRoute(route) || analysis is null || !CanRestoreParameters(analysis.Parameters)) continue;
                var parameters = analysis.Parameters;
                if (!saved.UsesWordContextDefaults && route == "kwic" &&
                    parameters.Research is { ContextSize: 55, ContextUnit: ContextUnit.Characters } research)
                {
                    parameters = parameters with
                    {
                        Research = research with
                        {
                            ContextSize = ResearchParameters.Default.ContextSize,
                            ContextUnit = ResearchParameters.Default.ContextUnit
                        }
                    };
                }
                _analysisSessions[route] = new AnalysisSession { Parameters = parameters, Revision = -1 };
                _savedAnalysisViews[route] = analysis with { Parameters = parameters };
            }
            var routeToOpen = IsWorkspaceRoute(saved.Route) ? saved.Route : "library";
            if (_libraryScope is not null && _libraryScope.ItemsSource is IEnumerable<ScopeChoice> choices)
                _libraryScope.SelectedItem = choices.FirstOrDefault(c => c.Key == saved.LibraryScope) ?? choices.First();
            if (_libraryFilter is not null) _libraryFilter.Text = saved.LibraryFilter ?? "";
            await NavigateAsync(routeToOpen);
            if (routeToOpen == "locator" && saved.Reader is { } reader && validIds.Contains(reader.DocumentId))
                await RestoreSavedReaderAsync(reader);
            if (IsAnalysisRoute(routeToOpen))
            {
                _status.Text = saved.WasRunning
                    ? L("已恢复参数，上次分析未完成。点击运行可重新分析。", "Parameters restored. The previous analysis did not finish. Run it again to continue.")
                    : L("已恢复工作区。点击运行以载入最新分析结果。", "Workspace restored. Run the analysis to load current results.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        {
            DiagnosticsService.CaptureHandled(ex, "workspace.restore");
        }
        finally
        {
            _workspaceTimer?.Stop();
            _workspaceRestoring = false;
            _workspaceReady = true;
            _workspaceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _workspaceTimer.Tick += (_, _) => SaveWorkspaceSafely();
            _workspaceTimer.Start();
        }
    }

    private async Task RestoreSavedReaderAsync(SavedReader reader)
    {
        try
        {
            if (reader.Lookup is { Search: null }) throw new InvalidDataException("The saved reader query is invalid.");
            var lookup = reader.Lookup is not null ? AnalysisOptionsSnapshot.Concordance(reader.Lookup)
                : string.IsNullOrWhiteSpace(reader.Query) ? null : new ResearchConcordanceQuery(new SearchOptions(
                reader.Query, Enum.IsDefined((SearchMode)reader.SearchMode) ? (SearchMode)reader.SearchMode : SearchMode.Literal,
                reader.WholeWord, reader.CaseSensitive));
            await ShowDocumentTextAsync(reader.DocumentId, Math.Max(0, reader.Position), 0, lookup, reader.Rules?.Restore());
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            DiagnosticsService.CaptureHandled(ex, "workspace.reader-query");
            await ShowDocumentTextAsync(reader.DocumentId, Math.Max(0, reader.Position), 0);
            _status.Text = L("已恢复原文，请重新设置检索条件。", "Source text restored. Set the search options again.");
        }
    }

    private static bool CanRestoreParameters(AnalysisParameters? p) => p is not null && p.Research is not null && p.Advanced is not null &&
        p.Mode is >= 0 and <= 2 && double.IsFinite(p.Normalization) && p.Normalization > 0 &&
        double.IsFinite(p.SttrSize) && p.SttrSize is >= 10 and <= 100000 &&
        double.IsFinite(p.N) && p.N is >= 1 and <= 100 &&
        double.IsFinite(p.Left) && p.Left is >= 0 and <= 100 &&
        double.IsFinite(p.Right) && p.Right is >= 0 and <= 100 &&
        double.IsFinite(p.Advanced.Left) && double.IsFinite(p.Advanced.Right) &&
        p.Advanced.Combination is >= 0 and <= 1 && p.Advanced.ContextMode is >= 0 and <= 2 &&
        p.Advanced.MetadataCombination is >= 0 and <= 1 &&
        Enum.IsDefined(p.Research.ContextUnit) && Enum.IsDefined(p.Research.Source) && Enum.IsDefined(p.Research.NodePosition) &&
        Enum.IsDefined(p.Research.Direction) && Enum.IsDefined(p.Research.Likelihood) && Enum.IsDefined(p.Research.Effect) &&
        p.Research.MinFrequency >= 1 && p.Research.MinRange >= 0 && p.Research.ContextSize is >= 0 and <= 10000 &&
        double.IsFinite(p.Research.EffectThreshold) && p.Research.EffectThreshold >= 0 &&
        p.Research.PThreshold is 1 or .05 or .01 or .001 or .0001;

    private void ScheduleWorkspaceSave()
    {
        if (!_workspaceReady || _workspaceRestoring) return;
        if (_workspaceSaveDebounce is null)
        {
            _workspaceSaveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
            _workspaceSaveDebounce.Tick += (_, _) => { _workspaceSaveDebounce.Stop(); SaveWorkspaceSafely(); };
        }
        _workspaceSaveDebounce.Stop();
        _workspaceSaveDebounce.Start();
    }

    private void SaveWorkspaceOnClose()
    {
        _workspaceTimer?.Stop();
        _workspaceSaveDebounce?.Stop();
        SaveWorkspaceSafely();
    }

    private void SaveWorkspaceSafely()
    {
        if (!_workspaceReady || _workspaceRestoring || !_initialized) return;
        try
        {
            CaptureAnalysisSession();
            var analyses = new Dictionary<string, SavedAnalysis>();
            foreach (var (route, session) in _analysisSessions)
            {
                if (!CanRestoreParameters(session.Parameters)) continue;
                var view = session.View;
                var savedView = view is null ? _savedAnalysisViews.GetValueOrDefault(route)?.View
                    : new SavedResultView(view.Filter, view.SortColumn, view.SortDescending, Math.Max(0, view.PageIndex));
                analyses[route] = new(session.Parameters, savedView);
            }
            SavedReader? reader = null;
            if (_locatorDocument is not null && long.TryParse(_locatorDocument.Id, out var readerId))
            {
                if (!ReferenceEquals(_savedReaderRuleSource, _locatorOptions))
                { _savedReaderRules = SavedReaderRules.Capture(_locatorOptions); _savedReaderRuleSource = _locatorOptions; }
                reader = new(readerId, _locatorActiveMatch >= 0 && _locatorActiveMatch < _locatorMatches.Count
                        ? _locatorMatches[_locatorActiveMatch].Start : _locatorExcerptStart,
                    _locatorQuery?.Text ?? "", _locatorSearchMode?.SelectedIndex ?? 0,
                    _locatorWholeWord?.IsChecked == true, _locatorCaseSensitive?.IsChecked == true,
                    _locatorLookup is null ? null : AnalysisOptionsSnapshot.Concordance(_locatorLookup), _savedReaderRules);
            }
            var saved = new SavedWorkspace(IsWorkspaceRoute(_route) ? _route : "library", _selectedDocuments.Order().ToArray(),
                (_libraryScope?.SelectedItem as ScopeChoice)?.Key ?? "all", _libraryFilter?.Text ?? "", analyses, reader,
                _analysisCancellation is not null || _libraryOperations.ImportInProgress,
                _notificationAnalyses.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal), UsesWordContextDefaults: true);
            var json = JsonSerializer.Serialize(saved);
            if (json == _lastWorkspaceJson) return;
            // Large reader dictionaries must not prevent the rest of the workspace from
            // being saved. Restore the source alone rather than rerunning a query with different rules.
            var sourceOnly = reader is null ? null : saved with
                { Reader = new SavedReader(reader.DocumentId, reader.Position, "", 0, false, false) };
            var complete = WorkspaceStateStore.Save(WorkspacePath, saved, sourceOnly);
            _lastWorkspaceJson = json;
            if (!complete)
                _status.Text = L("检索规则超出工作区保存上限，下次将恢复原文。", "Search rules exceed the workspace limit. Source text will be restored next time.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            DiagnosticsService.CaptureHandled(ex, "workspace.save");
        }
    }

    private void RestorePersistedResultView(AnalysisParameters parameters)
    {
        if (!_savedAnalysisViews.Remove(_route, out var saved) || saved.View is not { } view ||
            JsonSerializer.Serialize(saved.Parameters) != JsonSerializer.Serialize(parameters)) return;
        RestoreResultViewState(new(view.Filter ?? "", view.SortColumn, view.Descending, Math.Max(0, view.Page)));
    }

    private void CaptureNotificationAnalysis(string taskId, string route)
    {
        if (!IsAnalysisRoute(route) || route != _route) return;
        CaptureAnalysisSession();
        if (!_analysisSessions.TryGetValue(route, out var session) || !CanRestoreParameters(session.Parameters)) return;
        var view = session.View;
        _notificationAnalyses[taskId] = new(route, new(session.Parameters, view is null ? null :
            new SavedResultView(view.Filter, view.SortColumn, view.SortDescending, view.PageIndex)));
        _notificationResults[taskId] = session;
        // Notification results follow the same retention budgets as tool sessions.
        while (_notificationAnalyses.Count > 32) _notificationAnalyses.Remove(_notificationAnalyses.Keys.First());
        var budget = new ResultRetentionBudget();
        foreach (var id in _notificationResults.Keys.Reverse().ToArray())
            if (!budget.TryRetain(_notificationResults[id])) _notificationResults.Remove(id);
        SaveWorkspaceSafely();
    }

    private async Task<bool> RestoreNotificationAnalysisAsync(string taskId, string route)
    {
        if (!_notificationAnalyses.TryGetValue(taskId, out var target) || target.Route != route) return false;
        if (target.Analysis.Parameters.Target == "selected" || target.Analysis.Parameters.Reference == "selected")
        {
            var validIds = _documents.Select(d => d.Id).ToHashSet();
            _selectedDocuments.Clear();
            foreach (var part in target.Analysis.Parameters.SelectionFingerprint.Split(','))
                if (long.TryParse(part, out var id) && validIds.Contains(id)) _selectedDocuments.Add(id);
        }
        await NavigateAsync(route);
        _analysisOperations.Invalidate();
        _allRows = []; _visibleRows = []; _resultHost.Children.Clear();
        _run.IsEnabled = true; _cancel.IsEnabled = false; _cancel.Visibility = Visibility.Collapsed; _busy.IsActive = false;
        SetAnalysisInputsEnabled(true);
        _savedAnalysisViews[route] = target.Analysis;
        _analysisSessions[route] = _notificationResults.TryGetValue(taskId, out var snapshot) ? snapshot
            : new AnalysisSession { Parameters = target.Analysis.Parameters, Revision = -1 };
        RestoreAnalysisSession(route);
        if (_lastCompletedCalculation is null)
            _status.Text = L("已恢复这次任务的参数。运行分析以生成当前语料的结果。", "This task's parameters were restored. Run the analysis to generate results for the current corpus.");
        SaveWorkspaceSafely();
        return true;
    }
}
