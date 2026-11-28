using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using WordZ.Core.Analysis;
using Windows.ApplicationModel.DataTransfer;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private ResearchConcordanceQuery? _linkedKwicLookup;
    private string? _linkedKwicDisplayQuery;
    private IReadOnlyList<TextDocument>? _linkedKwicDocuments;
    private TokenizationOptions? _linkedKwicTokenization;
    private string? _linkedKwicScopeKey;
    private ResearchConcordanceQuery? _preparedKwicLookup, _pendingKwicLookup;
    private string? _pendingKwicDisplayQuery;
    private long _linkedKwicRevision;
    private const string LinkedKwicScope = "linked:kwic";
    private sealed record KwicWorkflowState(ResearchConcordanceQuery? Lookup, string? DisplayQuery,
        IReadOnlyList<TextDocument> Sources, TokenizationOptions Tokenization, long Revision, string ScopeKey = LinkedKwicScope);
    private static IReadOnlyList<ResultColumn> KwicColumns => AnalysisCalculator.KwicColumns;
    private static IReadOnlyList<ResultRow> BuildKwicResultRows(IReadOnlyList<ResearchKwicHit> hits, ResearchConcordanceQuery? lookup = null)
        => AnalysisCalculator.BuildKwicResultRows(hits, lookup);

    // A linked node + collocate or open-slot query remains intact when the user
    // changes context size. Editing the query or matching mode starts a new search.
    private ResearchConcordanceQuery ResolveKwicLookup(SearchOptions search)
    {
        var pending = _pendingKwicLookup;
        _pendingKwicLookup = null;
        var query = new ResearchConcordanceQuery(search);
        if (pending is not null && search.Query == _pendingKwicDisplayQuery &&
            search.Mode == pending.Search.Mode && search.WholeWord == pending.Search.WholeWord && search.CaseSensitive == pending.Search.CaseSensitive)
            query = pending;
        else if (_route == "kwic" && _linkedKwicLookup is { } linked &&
            (_targetScope.SelectedItem as ScopeChoice)?.Key == _linkedKwicScopeKey &&
            _linkedKwicTokenization?.LemmatizeEnglish == (_lemmatize.IsChecked == true) &&
            search.Query == _linkedKwicDisplayQuery && search.Mode == linked.Search.Mode &&
            search.WholeWord == linked.Search.WholeWord && search.CaseSensitive == linked.Search.CaseSensitive && AdvancedSearchEquivalent(search, linked.Search))
            query = linked;
        _preparedKwicLookup = query;
        _pendingKwicDisplayQuery = null;
        return query;
    }

    private static bool AdvancedSearchEquivalent(SearchOptions a, SearchOptions b) => a.MatchSurface == b.MatchSurface &&
        System.Text.Json.JsonSerializer.Serialize(a.Advanced) == System.Text.Json.JsonSerializer.Serialize(b.Advanced);

    private IReadOnlyList<TextDocument>? TryGetLinkedKwicDocuments(SearchOptions search, string? scopeKey)
        => _route == "kwic" && scopeKey == LinkedKwicScope && _linkedKwicRevision == _catalogRevision
            ? _linkedKwicDocuments : null;

    private KwicWorkflowState? CaptureKwicWorkflowState()
        => _route == "kwic" && _linkedKwicLookup is not null && _lastCompletedCalculation is not null && _analysisResultsRevision == _catalogRevision
            ? new(_linkedKwicLookup, _linkedKwicDisplayQuery, _linkedKwicDocuments ?? _lastAnalysisDocuments,
                _linkedKwicTokenization ?? _lastTokenization, _catalogRevision, _linkedKwicScopeKey ?? "all") : null;

    private void RestoreKwicWorkflowState(KwicWorkflowState? state)
    {
        ClearKwicWorkflowState();
        if (state is null || state.Revision != _catalogRevision) return;
        _linkedKwicLookup = state.Lookup; _linkedKwicDisplayQuery = state.DisplayQuery;
        _linkedKwicDocuments = state.ScopeKey == LinkedKwicScope ? state.Sources : null;
        _linkedKwicTokenization = state.Tokenization; _linkedKwicRevision = state.Revision; _linkedKwicScopeKey = state.ScopeKey;
        if (state.ScopeKey != LinkedKwicScope) return;
        var choices = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).Where(choice => choice.Key != LinkedKwicScope).ToList();
        choices.Add(new(LinkedKwicScope, L("联动来源（{0:N0} 篇）", "Linked Sources ({0:N0} documents)", state.Sources.Count)));
        _targetScope.ItemsSource = choices;
    }

    private void ClearKwicWorkflowState()
    {
        _linkedKwicLookup = null; _linkedKwicDisplayQuery = null; _linkedKwicDocuments = null;
        _linkedKwicTokenization = null; _linkedKwicRevision = -1; _linkedKwicScopeKey = null;
        _preparedKwicLookup = null; _pendingKwicLookup = null; _pendingKwicDisplayQuery = null;
    }

    private async Task ShowLinkedKwicAsync(ResultRow sourceRow)
    {
        var documents = sourceRow.Sources ?? _lastAnalysisDocuments;
        var options = _lastTokenization;
        var revision = _catalogRevision;
        var lookup = sourceRow.Lookup;
        if (lookup is null)
        {
            var phrase = sourceRow.LocatePhrase ?? "";
            var words = _engine.Tokenize(new TextDocument("query", "query", phrase), options with { UsePersistentIndex = false }).Select(token => token.Normalized).ToArray();
            if (words.Length == 0) { Notify(L("没有可检索的词。", "There are no searchable words.")); return; }
            lookup = new(new SearchOptions("", CaseSensitive: options.CaseSensitive), SequenceTokens: words) { OpenSlotPositions = Array.Empty<int>() };
        }
        var displayQuery = lookup.SequenceTokens is { Count: > 0 } sequence ? TokenSequence.Display(sequence) : lookup.Search.Query;
        await NavigateAsync("kwic");
        if (_route != "kwic" || revision != _catalogRevision) return;
        _restoringAnalysis = true;
        try
        {
            RestoreKwicWorkflowState(new(lookup, displayQuery, documents, options, revision));
            _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(choice => choice.Key == LinkedKwicScope);
            _query.Text = displayQuery;
            _searchMode.SelectedIndex = (int)lookup.Search.Mode;
            _wholeWord.IsChecked = lookup.Search.WholeWord;
            _caseSensitive.IsChecked = options.CaseSensitive;
            _lemmatize.IsChecked = options.LemmatizeEnglish;
            _useStopwords.IsChecked = options.Stopwords is not null;
            RestoreAdvancedSearchToControls(lookup.Search);
            _linkedKwicLookup = lookup; _linkedKwicDisplayQuery = displayQuery;
            _preparedKwicLookup = lookup;
        }
        finally { _restoringAnalysis = false; }
        using var operation = _analysisOperations.Begin();
        var generation = operation.Generation;
        var token = operation.Token;
        var contextSize = ReadInteger(_contextSize, "Context Size", 0, 10000);
        var contextUnit = (ContextUnit)_contextUnit.SelectedItem;
        _run.IsEnabled = false; _cancel.IsEnabled = true; _cancel.Visibility = Visibility.Visible; _busy.IsActive = true;
        SetAnalysisInputsEnabled(false); SetDesktopBusy(true);
        _status.Text = L("正在汇集全部语境…", "Gathering all contexts…");
        try
        {
            await operation.EnterAsync();
            ConfigureAnalysisExecution();
            SaveWorkspaceSafely();
            var hits = await Task.Run(() =>
            {
                using var workload = EnterBackgroundWorkScope();
                return _engine.OpenConcordance(documents, lookup, contextSize, contextUnit, options, token);
            }, token);
            token.ThrowIfCancellationRequested();
            if (_generation != generation || _route != "kwic" || revision != _catalogRevision) return;
            _lastAnalysisDocuments = documents; _lastTokenization = options;
            var rows = new ConcordanceRows(hits, lookup);
            _lastCompletedCalculation = new(KwicColumns, rows);
            _lastCompletedParameters = CaptureAnalysisParameters();
            _analysisResultsRevision = revision;
            ShowTableResults(KwicColumns, rows);
            _analysisChangedHint.Visibility = Visibility.Collapsed;
            _status.Text = L("{0:N0} 篇文本 · {1:N0} 个 Hit", "{0:N0} documents · {1:N0} Hits", documents.Count, rows.Count);
            _lastAnalysisStatus = _status.Text;
        }
        catch (OperationCanceledException) { if (_generation == generation) _status.Text = L("检索已取消。", "Search canceled."); }
        finally
        {
            operation.Dispose();
            SetDesktopBusy(false);
            if (_generation == generation)
            {
                _run.IsEnabled = true; _cancel.IsEnabled = false; _cancel.Visibility = Visibility.Collapsed; _busy.IsActive = false;
                SetAnalysisInputsEnabled(true);
            }
            SaveWorkspaceSafely();
        }
    }

    private void AttachResultRowActions(ListViewItem item, ResultRow row)
    {
        var menu = new MenuFlyout();
        var locate = StudioMenuItem(row.DocumentId is null ? L("查看全部语境", "View All Contexts") : L("查看原文", "View Source Text"), () => LocateRowAsync(row));
        if (row.LinkUnavailableReason is not null) { locate.IsEnabled = false; ToolTipService.SetToolTip(locate, row.LinkUnavailableReason); }
        menu.Items.Add(locate);
        if (row.Detail is not null) menu.Items.Add(StudioMenuItem(L("查看变体", "View Variants"), () => ShowResultDetailAsync(row.Detail)));
        if (_route == "kwic")
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(StudioMenuItem(L("剔除此行", "Exclude This Row"), () => { _kwicExcluded.Add(KwicRowKey(row)); _pageIndex = 0; RefreshResultTable(); return Task.CompletedTask; }));
        }
        item.ContextFlyout = menu;
    }

    private async Task ShowResultDetailAsync(ResultDetail detail)
    {
        ContentDialog dialog = null!;
        ResultRow? requestedRow = null;
        void OpenDetailRow(ResultRow row) { requestedRow = row; dialog.Hide(); }
        var visibleColumns = Enumerable.Range(0, detail.Columns.Count)
            .Where(index => _showSingleDocumentRange || !detail.Columns[index].HiddenByDefault).ToArray();
        var widths = MeasureNonKwicResultColumnWidths(detail.Columns, detail.Rows, ResultCellPadding);
        var panel = new Grid { RowSpacing = 12, MaxHeight = 610, MinWidth = 460 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var copy = ActionButton(L("复制表格", "Copy Table"), () =>
        {
            var data = new DataPackage();
            data.SetText(string.Join('\t', visibleColumns.Select(index => detail.Columns[index].Name)) + "\n" +
                string.Join('\n', detail.Rows.Select(row => string.Join('\t', visibleColumns.Select(index =>
                    Convert.ToString(ExportCellValue(row.Values[index], detail.Columns[index]), CultureInfo.InvariantCulture))))));
            Clipboard.SetContent(data); return Task.CompletedTask;
        });
        Put(panel, Horizontal(new TextBlock { Text = L("{0:N0} 条", "{0:N0} rows", detail.Rows.Count), VerticalAlignment = VerticalAlignment.Center, Opacity = .7 }, copy,
            ActionButton("CSV", () => SaveTabularAsync(false, "FluentCorpusAnalysis-variants", detail.Columns, detail.Rows, visibleColumns)),
            ActionButton("Excel", () => SaveTabularAsync(true, "FluentCorpusAnalysis-variants", detail.Columns, detail.Rows, visibleColumns))), 0);
        var table = new StackPanel();
        StackPanel MakeDetailRow(IReadOnlyList<object?> values, bool header)
        {
            var cells = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var index in visibleColumns)
            {
                var column = detail.Columns[index];
                var text = new TextBlock { Text = header ? column.Name : FormatCell(values[index], column.Format),
                    Width = widths[index], Padding = new Thickness(ResultCellPadding, 8, ResultCellPadding, 8),
                    TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                    FontSize = header ? Math.Max(12, ReadingTextSize - 1) : ReadingTextSize,
                    FontWeight = header ? Microsoft.UI.Text.FontWeights.SemiBold : ResultCellFontWeight(column.Name) };
                if (!header) UiText.Protect(text);
                cells.Children.Add(text);
            }
            return cells;
        }
        table.Children.Add(MakeDetailRow([], true));
        foreach (var row in detail.Rows)
        {
            var cells = MakeDetailRow(row.Values, false);
            if (row.Lookup is not null || row.LocatePhrase is not null || row.DocumentId is not null)
            {
                var view = ActionButton(L("全部语境", "All Contexts"), () => { OpenDetailRow(row); return Task.CompletedTask; });
                view.VerticalAlignment = VerticalAlignment.Center; view.Margin = new Thickness(8, 0, 8, 0);
                cells.Children.Add(view);
                cells.DoubleTapped += (_, _) => OpenDetailRow(row);
            }
            table.Children.Add(cells);
        }
        Put(panel, new ScrollViewer { Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 1);
        dialog = new ContentDialog { XamlRoot = _page.XamlRoot, Title = detail.Title, Content = panel, CloseButtonText = L("关闭", "Close"), DefaultButton = ContentDialogButton.Close };
        AutomationProperties.SetName(dialog, detail.Title);
        await dialog.ShowAsync();
        if (requestedRow is not null) await LocateRowAsync(requestedRow);
    }
}
