using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WordZ.Core.Analysis;
using WordZ.Core.Storage;
using WordZ.Core.Statistics;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private (long Revision, HashSet<long> Ids, FileCorpusSnapshot Snapshot)? _diskAnalysisSources;
    private (long Revision, HashSet<long> Ids, Dictionary<long, TextDocument> Documents)? _smallAnalysisSources;
    private ComboBox _targetScope = null!, _referenceScope = null!, _searchMode = null!;
    private AutoSuggestBox _query = null!;
    private CheckBox _caseSensitive = null!, _wholeWord = null!, _lemmatize = null!;
    private NumberBox _n = null!, _leftWindow = null!, _rightWindow = null!;
    private Button _run = null!, _cancel = null!;
    private ProgressRing _busy = null!;
    private Grid _resultHost = null!;
    private ComboBox _normalization = null!;
    private NumberBox _sttrSegment = null!;
    private CheckBox _useStopwords = null!;
    private CorpusOverview? _corpusOverview;
    private IReadOnlyList<TextDocument> _lastAnalysisDocuments = [];
    private TokenizationOptions _lastTokenization = new();
    private long _requestedHotCacheBudget = 64L * 1024 * 1024;
    private readonly object _hotCachePolicyGate = new();
    private Grid _analysisCommandLayout = null!;
    private Panel _analysisPrimaryControls = null!, _analysisActionBar = null!;
    private StackPanel _analysisOptionsHost = null!;
    private string SequenceLengthLabel => L("N（词数）", "N (words)");

    private void ShowAnalysisPage(string route)
    {
        var isSequence = route is "ngram" or "cluster";
        var title = route switch
        {
            "frequency" => "Frequency", "kwic" => "KWIC", "plot" => "Plot",
            "compare" => "Corpus Comparison", "keyword" => "Keywords", "ngram" => "NGram",
            "cluster" => "Clusters", _ => "Collocates"
        };
        SetPageTitle(title);
        var grid = new Grid { RowSpacing = 12 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var parameters = new StackPanel { Spacing = 10 };
        var scopes = ScopeChoices();
        _targetScope = new ComboBox { Width = 240, ItemsSource = scopes, SelectedIndex = _selectedDocuments.Count > 0 ? 1 : 0 };
        _referenceScope = new ComboBox { Width = 240, ItemsSource = ScopeChoices(false, reference: true), SelectedIndex = 0 };
        _lemmatize = new CheckBox { Content = "Lemmatization", IsChecked = false };
        _caseSensitive = new CheckBox { Content = "Case Sensitive", IsChecked = false };
        _useStopwords = new CheckBox { Content = "Stopwords", IsChecked = _analysisPreferences.UseStopwords };
        ToolTipService.SetToolTip(_useStopwords, L("在设置中编辑词表；过滤统计候选。", "Edit the word list in Settings; filters statistical candidates."));
        _analysisScopeCaption = StudioThemedText("", "TextFillColorSecondaryBrush");
        _analysisScopeCaption.FontSize = 12;
        _analysisScopeCaption.VerticalAlignment = isSequence ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        _analysisScopeCaption.Margin = new Thickness(0, 0, 0, isSequence ? 0 : 8);
        _analysisScopeCaption.TextWrapping = TextWrapping.Wrap;
        var targetScopeInput = Labeled(route is "compare" or "keyword" ? "Target Corpus A" : "Corpus Scope", _targetScope,
            isSequence ? _analysisScopeCaption : null);
        if (!isSequence)
        {
            var scopeBar = Horizontal(targetScopeInput);
            if (route is "compare" or "keyword") scopeBar.Children.Add(Labeled("Reference Corpus B", _referenceScope));
            scopeBar.Children.Add(_analysisScopeCaption);
            parameters.Children.Add(scopeBar);
        }
        _query = new AutoSuggestBox { Width = 340, PlaceholderText = L("输入词或短语", "Enter a word or phrase"), QueryIcon = new SymbolIcon(Symbol.Find) };
        _searchMode = new ComboBox { Width = 125, ItemsSource = new[] { "Literal Search", "Wildcard", "Regex" }, SelectedIndex = 0 };
        _wholeWord = new CheckBox { Content = "Whole Word", IsChecked = true };
        _n = new NumberBox { Width = 85, Minimum = 1, Maximum = 100, Value = 3, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        _leftWindow = new NumberBox { Width = 80, Minimum = 0, Maximum = 100, Value = 5, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        _rightWindow = new NumberBox { Width = 80, Minimum = 0, Maximum = 100, Value = 5, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        _run = ActionButton(route switch { "frequency" => L("生成词表", "Generate List"), "kwic" or "plot" => L("检索", "Search"), "compare" or "keyword" => L("比较语料", "Compare Corpora"), "ngram" or "cluster" => L("提取词串", "Extract Sequences"), _ => L("分析搭配", "Analyze Collocates") }, RunAnalysisAsync, true);
        _run.MinWidth = 112; _run.Height = 38;
        ToolTipService.SetToolTip(_run, "Ctrl + Enter");
        _cancel = ActionButton(L("取消", "Cancel"), () => { _analysisOperations.CancelCurrent(); return Task.CompletedTask; }); _cancel.IsEnabled = false; _cancel.Visibility = Visibility.Collapsed;
        _busy = new ProgressRing { Width = 22, Height = 22, IsActive = false };
        var controls = Horizontal(); _analysisPrimaryControls = controls;
        _normalization = CreateNormalizationSelector(_analysisPreferences.NormalizationBase);
        _sttrSegment = new NumberBox { Width = 115, Minimum = 10, Maximum = 100000, Value = _analysisPreferences.SttrSegmentSize, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        if (route == "frequency")
        {
            controls.Children.Add(Labeled("Normalization Base", _normalization));
        }
        if (route is "kwic" or "plot" or "collocate")
        {
            controls.Children.Add(Labeled("Query", _query)); controls.Children.Add(Labeled("Search Mode", _searchMode));
        }
        if (isSequence)
        {
            controls.AlignItemsToBottom = true;
            controls.Children.Add(targetScopeInput);
            controls.Children.Add(Labeled(SequenceLengthLabel, _n));
        }
        var options = new StackPanel { Spacing = 10, MinWidth = 260, MaxWidth = 500 };
        _analysisOptionsHost = options;
        var basicOptions = new StackPanel { Spacing = 10 };
        var tokenizationControls = Horizontal(_lemmatize, TermHelpButton("Lemmatization"));
        if (route != "cluster")
        {
            tokenizationControls.Children.Add(_caseSensitive);
            tokenizationControls.Children.Add(TermHelpButton("Case Sensitive"));
        }
        tokenizationControls.Children.Add(_useStopwords);
        tokenizationControls.Children.Add(TermHelpButton("Stopwords"));
        basicOptions.Children.Add(tokenizationControls);
        if (route is "kwic" or "plot" or "collocate") basicOptions.Children.Add(_wholeWord);
        if (route == "frequency") basicOptions.Children.Add(Labeled("STTR Segment Size", _sttrSegment));
        if (route == "collocate") basicOptions.Children.Add(Horizontal(Labeled("Left Window", _leftWindow), Labeled("Right Window", _rightWindow)));
        options.Children.Add(AnalysisOptionGroup(L("文本与匹配", "Text and matching"), basicOptions, true));
        BuildResearchControls(route, controls, options);
        ConfigureAccessibility(options);
        var optionsScroll = new ScrollViewer { Content = options, MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var settingsFlyout = new Flyout { Content = optionsScroll };
        settingsFlyout.Opening += (_, _) => optionsScroll.MaxHeight = Math.Clamp(_page.ActualHeight - 140, 200, 560);
        var settings = new Button { Content = L("分析设置", "Analysis Settings"), Height = 38, Flyout = settingsFlyout, VerticalAlignment = VerticalAlignment.Bottom };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(settings, L("分析设置：文本、筛选和高级条件", "Analysis settings: text, filters and advanced conditions"));
        _run.VerticalAlignment = VerticalAlignment.Bottom; _cancel.VerticalAlignment = VerticalAlignment.Bottom; _busy.VerticalAlignment = VerticalAlignment.Bottom;
        var actions = Horizontal(_run, settings, _cancel, _busy); _analysisActionBar = actions;
        actions.AlignItemsToBottom = isSequence;
        _analysisCommandLayout = new Grid { ColumnSpacing = 18, RowSpacing = 10 };
        _analysisCommandLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _analysisCommandLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _analysisCommandLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _analysisCommandLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Put(_analysisCommandLayout, controls, 0);
        actions.VerticalAlignment = VerticalAlignment.Bottom;
        if (isSequence)
        {
            Grid.SetColumnSpan(controls, 2);
            controls.Children.Add(actions);
            if (route == "cluster")
            {
                var queryBar = BuildClusterQueryBar();
                Put(_analysisCommandLayout, queryBar, 1);
                Grid.SetColumnSpan(queryBar, 2);
            }
        }
        else
        {
            Put(_analysisCommandLayout, actions, 0, 1);
            var queryControl = _query;
            _analysisCommandLayout.SizeChanged += (_, e) =>
            {
                var narrow = e.NewSize.Width < 820;
                Grid.SetColumnSpan(controls, narrow ? 2 : 1);
                Grid.SetRow(actions, narrow ? 1 : 0); Grid.SetColumn(actions, narrow ? 0 : 1);
                Grid.SetColumnSpan(actions, narrow ? 2 : 1);
                queryControl.Width = Math.Clamp(e.NewSize.Width - 24, 180, 340);
            };
        }
        var targetScope = _targetScope; var referenceScope = _referenceScope;
        parameters.SizeChanged += (_, e) =>
        {
            var width = Math.Clamp(e.NewSize.Width - 16, 160, 240);
            targetScope.Width = width; referenceScope.Width = width;
        };
        parameters.Children.Add(_analysisCommandLayout);
        _analysisChangedHint = StudioThemedText(L("参数已更改，重新分析以更新结果。", "Parameters changed. Run the analysis again to update the results."), "TextFillColorSecondaryBrush");
        _analysisChangedHint.FontSize = 12; _analysisChangedHint.Visibility = Visibility.Collapsed; _analysisChangedHint.TextWrapping = TextWrapping.Wrap;
        parameters.Children.Add(_analysisChangedHint);
        Put(grid, StudioSurface(parameters, new Thickness(14)), 0);
        ConfigureSuggestions();
        _resultHost = new Grid(); Put(grid, _resultHost, 1);
        _resultHost.Children.Add(StudioEmptyState(L("尚无结果", "No results yet"), ""));
        _body.Children.Add(grid);
        RestoreAnalysisSession(route);
        ConnectAnalysisParameterEvents();
        UpdateAnalysisScopeCaption();
        _page.KeyboardAccelerators.Clear();
        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Enter, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        accelerator.Invoked += async (_, e) => { e.Handled = true; if (_run.IsEnabled) try { await RunAnalysisAsync(); } catch (Exception ex) { ShowError(ex); } };
        _page.KeyboardAccelerators.Add(accelerator);
    }

    private static Expander AnalysisOptionGroup(string title, FrameworkElement content, bool expanded = false)
        => new() { Header = title, Content = content, IsExpanded = expanded, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch };

    private async Task RunAnalysisAsync()
    {
        _suggestionCancellation?.Cancel();
        var route = _route;
        var scope = _targetScope.SelectedItem as ScopeChoice;
        var referenceScope = _referenceScope.SelectedItem as ScopeChoice;
        var tokenization = AnalysisOptionsSnapshot.Tokenization(CreateConfiguredTokenizationOptions(_caseSensitive.IsChecked == true, _lemmatize.IsChecked == true, _useStopwords.IsChecked == true));
        var normalizationBase = (double)_normalization.SelectedItem;
        var sttrSize = ReadInteger(_sttrSegment, "STTR Segment Size", 10, 100000);
        _analysisPreferences.UseStopwords = _useStopwords.IsChecked == true;
        _analysisPreferences.NormalizationBase = normalizationBase;
        _analysisPreferences.SttrSegmentSize = sttrSize;
        SaveAnalysisPreferences();
        var search = AnalysisOptionsSnapshot.Search(ConfigureAdvancedSearch(new SearchOptions(_query.Text, (SearchMode)_searchMode.SelectedIndex, _wholeWord.IsChecked == true, _caseSensitive.IsChecked == true)));
        var metadataFilter = CaptureMetadataFilter();
        var n = ReadInteger(_n, "N", 1, 100);
        var left = ReadInteger(_leftWindow, "Left Window", 0, 100);
        var right = ReadInteger(_rightWindow, "Right Window", 0, 100);
        var research = CaptureResearchParameters();
        var concordanceQuery = route == "kwic" ? ResolveKwicLookup(search) : new ResearchConcordanceQuery(search);
        var linkedDocuments = route == "kwic" ? TryGetLinkedKwicDocuments(search, scope?.Key) : null;
        if (route == "kwic" && scope?.Key == LinkedKwicScope && linkedDocuments is null)
            throw new InvalidOperationException(L("联动来源语料已更新，请从分析结果重新进入全部语境。", "The linked source corpus changed. Open all contexts again from the analysis results."));
        ReadInteger(_minFrequency, "Min Freq", 1, int.MaxValue); ReadInteger(_minRange, "Min Range", 0, int.MaxValue);
        ReadInteger(_contextSize, "Context Size", 0, 10000);
        if (!double.IsFinite(research.EffectThreshold) || research.EffectThreshold < 0) throw new InvalidOperationException(L("效应量阈值必须为非负数。", "The Effect Size threshold must be nonnegative."));
        if (route is "kwic" or "plot" or "cluster" or "collocate" && !IsSearchSpecified(search)) throw new InvalidOperationException(L("请输入检索词或查询列表。", "Enter a query or a Query List."));
        if (route is "compare" or "keyword" && research.Source is ResearchItemSource.Cluster or ResearchItemSource.Collocate && !IsSearchSpecified(search)) throw new InvalidOperationException(L("所选比较对象需要节点检索词或查询列表。", "This Item Source requires a Node Query or a Query List."));
        if (route == "ngram" || route is "compare" or "keyword" && research.Source == ResearchItemSource.NGram) ReadOpenSlots(research.OpenSlots, n);
        using var operation = _analysisOperations.Begin();
        var token = operation.Token;
        var generation = operation.Generation;
        _run.IsEnabled = false; _cancel.IsEnabled = true; _busy.IsActive = true;
        _cancel.Visibility = Visibility.Visible;
        SetAnalysisInputsEnabled(false);
        var requestParameters = CaptureAnalysisParameters();
        var revision = _catalogRevision;
        SetDesktopBusy(true);
        SaveWorkspaceSafely();
        _status.Text = L("正在读取语料…", "Reading corpus…");
        var stopwatch = Stopwatch.StartNew();
        Stopwatch? usageStopwatch = null;
        var usageOutcome = "error";
        try
        {
            await operation.EnterAsync();
            ConfigureAnalysisExecution();
            var linkedIds = linkedDocuments is FileCorpusSnapshot linkedSnapshot
                ? Enumerable.Range(0, linkedSnapshot.Count).Select(linkedSnapshot.GetId).ToHashSet(StringComparer.Ordinal)
                : linkedDocuments?.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
            var infos = linkedIds is null ? await DocumentsForScopeAsync(scope, token) : _documents.Where(d => linkedIds.Contains(d.Id.ToString())).ToArray();
            if (metadataFilter is not null)
            {
                var metadataIds = (await _repository.QueryDocumentsAsync(metadataFilter, cancellationToken: token)).Select(d => d.Id).ToHashSet();
                infos = infos.Where(d => metadataIds.Contains(d.Id)).ToArray();
            }
            var referenceList = route is "compare" or "keyword" ? await LoadReferenceFrequencyListAsync(referenceScope?.Key ?? "all", tokenization, token) : null;
            if (referenceList is not null && research.Source != ResearchItemSource.Word)
                throw new InvalidOperationException(L("参照词频表适用于 Word 比较；其他比较对象请选择正文语料。", "Reference frequency lists support Word comparisons. Select full-text corpora for other Item Sources."));
            var referenceInfos = route is "compare" or "keyword" ? await DocumentsForScopeAsync(referenceScope, token) : [];
            if (infos.Count == 0) throw new InvalidOperationException(L("所选分析范围没有文本。请导入或选择语料。", "The selected scope has no documents. Import or select a corpus."));
            if (route is "compare" or "keyword" && referenceList is null && referenceInfos.Count == 0) throw new InvalidOperationException(L("参照语料 B 没有文本。", "Reference Corpus B has no documents."));
            long bytes = infos.Concat(referenceInfos).DistinctBy(d => d.Id).Sum(d => d.Utf8ByteCount);
            int limitMiB = route is "frequency" or "kwic" ? 1024 : 200;
            if (bytes > (long)limitMiB * 1024 * 1024)
                throw new InvalidOperationException(L("当前工具单次可分析 {0:N0} MiB 正文，请缩小语料范围。", "This tool supports {0:N0} MiB per analysis. Select a smaller corpus.", limitMiB));
            IReadOnlyList<TextDocument> documents, references;
            if (linkedDocuments is null && bytes >= 8L * 1024 * 1024)
            {
                var ids = infos.Concat(referenceInfos).Select(d => d.Id).Distinct().ToArray();
                if (_diskAnalysisSources is not { } cache || cache.Revision != revision || !cache.Ids.IsSupersetOf(ids))
                {
                    var snapshot = await Task.Run(() => FileCorpusSnapshot.Capture(_repository, ids, token), token);
                    _diskAnalysisSources = (revision, ids.ToHashSet(), snapshot);
                }
                var version = _diskAnalysisSources.Value.Snapshot;
                documents = version.SelectOrdered(infos.Select(d => d.Id));
                references = version.SelectOrdered(referenceInfos.Select(d => d.Id));
            }
            else if (linkedDocuments is not null)
            {
                var selectedIds = infos.Select(d => d.Id.ToString()).ToHashSet(StringComparer.Ordinal);
                documents = linkedDocuments is FileCorpusSnapshot pinned ? pinned.SelectIds(selectedIds) :
                    linkedDocuments.Where(d => selectedIds.Contains(d.Id)).ToArray();
                references = [];
            }
            else
            {
                var ids = infos.Concat(referenceInfos).Select(d => d.Id).ToHashSet();
                if (_smallAnalysisSources is not { } cache || cache.Revision != revision || !cache.Ids.IsSupersetOf(ids))
                {
                    var loaded = await _repository.LoadDocumentsAsync(ids.ToArray(), token);
                    var byId = loaded.Where(d => d.DeletedAt is null)
                        .ToDictionary(d => d.Id, d => new TextDocument(d.Id.ToString(), d.Name, d.Text));
                    _smallAnalysisSources = (revision, ids, byId);
                }
                var source = _smallAnalysisSources.Value.Documents;
                documents = infos.Where(d => source.ContainsKey(d.Id)).Select(d => source[d.Id]).ToArray();
                references = referenceInfos.Where(d => source.ContainsKey(d.Id)).Select(d => source[d.Id]).ToArray();
            }
            _status.Text = L("正在分词与计算，可随时取消…", "Tokenizing and calculating; you can cancel at any time…");
            // Only record an actual calculation after the query and corpus scope have
            // passed validation. Parameters and corpus contents never enter diagnostics.
            usageStopwatch = Stopwatch.StartNew();
            await DesktopWorkDelayAsync(token);
            var request = new AnalysisRequest(route, documents, references, search, tokenization, n, left, right,
                normalizationBase, sttrSize, research, concordanceQuery, referenceList);
            var result = await Task.Run(() =>
            {
                using var workload = EnterBackgroundWorkScope();
                return _analysisCalculator.Calculate(request, token);
            }, token);
            token.ThrowIfCancellationRequested();
            if (generation != _generation || route != _route) { usageOutcome = "canceled"; return; }
            _lastAnalysisDocuments = references.Count == 0 ? documents : documents is FileCorpusSnapshot a && references is FileCorpusSnapshot b
                ? a.Union(b) : documents.Concat(references).DistinctBy(d => d.Id).ToArray();
            _lastTokenization = request.Tokenization;
            _corpusOverview = result.Overview;
            _lastCompletedCalculation = result;
            _lastCompletedParameters = requestParameters;
            _analysisResultsRevision = revision;
            if (result.Plots is not null) ShowPlotResults(result.Plots);
            else { ShowTableResults(result.Columns, result.Rows); RestorePersistedResultView(requestParameters); }
            _status.Text = L("{0:N0} 篇目标文本 · {1:N0} 条结果 · {2:N2} 秒", "{0:N0} target documents · {1:N0} results · {2:N2} seconds", infos.Count, result.Rows.Count, stopwatch.Elapsed.TotalSeconds);
            if (result.Summary is not null) _status.Text = L("{0} · {1}", "{0} · {1}", UiText.Fragment(_status.Text), UiText.Fragment(result.Summary));
            if (result.Plots is not null) _status.Text = L("{0:N0} 篇文本 · {1:N0} 个 Hit · {2:N2} 秒", "{0:N0} documents · {1:N0} Hits · {2:N2} seconds", documents.Count, result.Plots.Sum(p => p.Matches.Count), stopwatch.Elapsed.TotalSeconds);
            _lastAnalysisStatus = _status.Text;
            _analysisChangedHint.Visibility = revision == _catalogRevision ? Visibility.Collapsed : Visibility.Visible;
            NotifyDesktopCompletion(L("分析完成", "Analysis complete"), L("{0:N0} 篇文本 · {1:N0} 条结果", "{0:N0} documents · {1:N0} results", infos.Count, result.Rows.Count), route);
            usageOutcome = "success";
        }
        catch (OperationCanceledException)
        {
            usageOutcome = "canceled";
            if (generation == _generation) _status.Text = L("分析已取消。", "Analysis canceled.");
        }
        catch (Exception ex) { if (generation == _generation) ShowError(ex); }
        finally
        {
            if (usageStopwatch is not null) DiagnosticsService.TrackAnalysis(route, usageOutcome, usageStopwatch.Elapsed);
            operation.Dispose();
            SetDesktopBusy(false);
            if (generation == _generation) { _run.IsEnabled = true; _cancel.IsEnabled = false; _cancel.Visibility = Visibility.Collapsed; _busy.IsActive = false; SetAnalysisInputsEnabled(true); }
            SaveWorkspaceSafely();
        }
    }

    private static int ReadInteger(NumberBox input, string name, int minimum, int maximum)
    {
        if (!double.IsFinite(input.Value) || input.Value != Math.Truncate(input.Value) || input.Value < minimum || input.Value > maximum)
            throw new InvalidOperationException(L("{0} 必须是 {1}–{2} 的整数。", "{0} must be an integer between {1} and {2}.", name, minimum, maximum));
        return (int)input.Value;
    }

    private async Task<IReadOnlyList<TextDocument>> LoadAnalysisDocumentsAsync(IReadOnlyList<WordZ.Core.Storage.CorpusDocumentInfo> infos, CancellationToken token)
    {
        if (infos.Count == 0) return [];
        var documents = await _repository.LoadDocumentsAsync(infos.Select(info => info.Id).ToArray(), token);
        return documents.Where(doc => doc.DeletedAt is null).Select(doc => new TextDocument(doc.Id.ToString(), doc.Name, doc.Text)).ToArray();
    }

    private void ConfigureAnalysisExecution()
    {
        _engine.ExecutionOptions = new AnalysisExecutionOptions
        {
            MaxDegreeOfParallelism = BackgroundConcurrency,
            EnergySaver = BackgroundEfficiencyRequested,
            MemoryBudgetBytes = BackgroundEfficiencyRequested ? 32L * 1024 * 1024 : 64L * 1024 * 1024,
            EnterWorkerScope = EnterBackgroundWorkScope
        };
        if (_tokenIndex is not null)
        {
            var budget = BackgroundEfficiencyRequested ? 16L * 1024 * 1024 : 64L * 1024 * 1024;
            if (Interlocked.Exchange(ref _requestedHotCacheBudget, budget) != budget)
            {
                var index = _tokenIndex;
                // A cache write can hold its gate while indexing a large document.
                // Power/window events must never wait for that gate on the UI thread.
                _ = Task.Run(() =>
                {
                    lock (_hotCachePolicyGate)
                    {
                        var requested = Interlocked.Read(ref _requestedHotCacheBudget);
                        index.HotCacheBudgetBytes = requested;
                        if (requested < 64L * 1024 * 1024) index.ClearMemoryCache();
                    }
                });
            }
        }
    }

    private CalculationResult Calculate(string route, IReadOnlyList<TextDocument> docs, IReadOnlyList<TextDocument> refs, SearchOptions search, TokenizationOptions options, int n, int left, int right, CancellationToken ct, double normalizationBase = 10000, int sttrSegmentSize = 1000, ResearchParameters? research = null, ResearchConcordanceQuery? concordanceQuery = null, ResearchFrequencyList? referenceList = null)
        => _analysisCalculator.Calculate(new AnalysisRequest(route, docs, refs, search, options, n, left, right,
            normalizationBase, sttrSegmentSize, research, concordanceQuery, referenceList), ct);

    private void ShowChiSquare()
    {
        SetPageTitle("Chi-square");
        var panel = new StackPanel { Spacing = 18, MaxWidth = 780, HorizontalAlignment = HorizontalAlignment.Left };
        var table = new Grid { ColumnSpacing = 18, RowSpacing = 12 };
        for (var i = 0; i < 3; i++) { table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) }); }
        Put(table, new TextBlock { Text = "Corpus A", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }, 0, 1);
        Put(table, new TextBlock { Text = "Corpus B", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }, 0, 2);
        Put(table, new TextBlock { Text = "Target Word", VerticalAlignment = VerticalAlignment.Center }, 1);
        Put(table, new TextBlock { Text = "Other Words", VerticalAlignment = VerticalAlignment.Center }, 2);
        NumberBox CountBox() => new() { Minimum = 0, Value = 0, Width = 170 };
        var a = CountBox(); var b = CountBox(); var c = CountBox(); var d = CountBox();
        Put(table, a, 1, 1); Put(table, b, 1, 2); Put(table, c, 2, 1); Put(table, d, 2, 2);
        var yates = new CheckBox { Content = "Yates Correction", IsChecked = false };
        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 16, IsTextSelectionEnabled = true };
        ResultColumn[] exportColumns = [new("Target A", 100), new("Target B", 100), new("Other A", 100), new("Other B", 100),
            new("Expected Target A", 110), new("Expected Target B", 110), new("Expected Other A", 110), new("Expected Other B", 110),
            new("χ²", 100), new("df", 80), new("p (uncorrected)", 160, PValueFormat), new("Yates Applied", 100), new("Degenerate Table", 80), new("Expected Count Below 5", 140)];
        ResultRow[] exportRows = [];
        var csv = ActionButton(L("导出 CSV", "Export CSV"), () => SaveTabularAsync(false, $"FluentCorpusAnalysis-chi-square-{DateTime.Now:yyyyMMdd-HHmm}", exportColumns, exportRows));
        var xlsx = ActionButton(L("导出 XLSX", "Export XLSX"), () => SaveTabularAsync(true, $"FluentCorpusAnalysis-chi-square-{DateTime.Now:yyyyMMdd-HHmm}", exportColumns, exportRows));
        csv.IsEnabled = false; xlsx.IsEnabled = false;
        var calculate = ActionButton(L("计算卡方", "Calculate Chi-square"), () =>
        {
            var values = new[] { a.Value, b.Value, c.Value, d.Value };
            if (values.Any(v => !double.IsFinite(v) || v < 0 || v != Math.Truncate(v))) throw new InvalidOperationException(L("四格计数必须是非负整数。", "All four cell counts must be nonnegative integers."));
            var r = ContingencyTable.Analyze(a.Value, b.Value, c.Value, d.Value, yates.IsChecked == true);
            var warning = r.IsDegenerate
                ? L("\n\n存在总计为 0 的行或列。独立性检验需要各行各列的总计均大于 0。", "\n\nA row or column total is 0. The independence test requires positive totals in every row and column.")
                : r.HasSmallExpectedCounts
                    ? L("\n\n存在小于 5 的 Expected Count，渐近 Chi-square p-value 的近似精度可能降低。", "\n\nExpected Counts below 5 can reduce the accuracy of the asymptotic Chi-square p-value.") : "";
            var underflow = r.PValue == 0
                ? L("\n\n<5e-324 表示计算值小于浮点数能表示的最小正值。", "\n\n<5e-324 indicates that the computed value fell below the smallest positive floating-point value.") : "";
            result.Text = L("χ² = {0:G10}    df = {1}\np（未作多重比较校正）= {2}\n\nExpected Counts\nTarget Word：A {3:G8} / B {4:G8}\nOther Words：A {5:G8} / B {6:G8}{7}{8}",
                "χ² = {0:G10}    df = {1}\np (without multiple-comparison correction) = {2}\n\nExpected Counts\nTarget Word: A {3:G8} / B {4:G8}\nOther Words: A {5:G8} / B {6:G8}{7}{8}",
                r.ChiSquare, r.DegreesOfFreedom, FormatPValue(r.PValue), r.ExpectedA, r.ExpectedB, r.ExpectedC, r.ExpectedD,
                UiText.Fragment(warning), UiText.Fragment(underflow));
            exportRows = [new ResultRow([a.Value, b.Value, c.Value, d.Value, r.ExpectedA, r.ExpectedB, r.ExpectedC, r.ExpectedD,
                r.ChiSquare, r.DegreesOfFreedom, r.PValue, r.YatesApplied, r.IsDegenerate, r.HasSmallExpectedCounts])];
            csv.IsEnabled = true; xlsx.IsEnabled = true;
            return Task.CompletedTask;
        }, true);
        void InvalidateResult()
        {
            if (exportRows.Length > 0) result.Text = L("输入已更改，请重新计算。", "Inputs changed. Calculate again.");
            exportRows = [];
            csv.IsEnabled = false; xlsx.IsEnabled = false;
        }
        foreach (var input in new[] { a, b, c, d }) input.ValueChanged += (_, _) => InvalidateResult();
        yates.Checked += (_, _) => InvalidateResult();
        yates.Unchecked += (_, _) => InvalidateResult();
        panel.Children.Add(table); panel.Children.Add(yates); panel.Children.Add(Horizontal(calculate, csv, xlsx)); panel.Children.Add(result);
        _body.Children.Add(panel);
    }
}
