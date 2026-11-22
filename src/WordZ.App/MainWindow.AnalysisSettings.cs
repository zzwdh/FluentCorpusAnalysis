using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WordZ.Core.Analysis;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private sealed class AnalysisPreferences
    {
        public bool UseStopwords { get; set; }
        public string[] Stopwords { get; set; } = [];
        public double NormalizationBase { get; set; } = 10000;
        public int SttrSegmentSize { get; set; } = 1000;
    }
    private AnalysisPreferences _analysisPreferences = new();
    private static readonly double[] NormalizationBases = [100, 1000, 10000, 100000, 1000000];
    private CancellationTokenSource? _suggestionCancellation;
    private string? _suggestionCacheKey;
    private IReadOnlyList<WordFrequencyRow> _suggestionVocabulary = [];

    private void LoadAnalysisPreferences()
    {
        try
        {
            var path = Path.Combine(_dataDirectory, "analysis-options.json");
            if (File.Exists(path)) _analysisPreferences = JsonSerializer.Deserialize<AnalysisPreferences>(File.ReadAllText(path)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { _analysisPreferences = new(); }
        if (!NormalizationBases.Contains(_analysisPreferences.NormalizationBase)) _analysisPreferences.NormalizationBase = 10000;
        _analysisPreferences.SttrSegmentSize = Math.Clamp(_analysisPreferences.SttrSegmentSize, 10, 100000);
        _analysisPreferences.Stopwords ??= [];
    }

    private void SaveAnalysisPreferences()
    {
        var path = Path.Combine(_dataDirectory, "analysis-options.json");
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_analysisPreferences, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, true);
    }

    private static ComboBox CreateNormalizationSelector(double value) => new() { Width = 150, ItemsSource = NormalizationBases, SelectedItem = value };

    private FrameworkElement BuildAnalysisSettings()
    {
        var panel = new StackPanel { Spacing = 22 };
        var normalization = CreateNormalizationSelector(_analysisPreferences.NormalizationBase);
        var sttr = new NumberBox { Minimum = 10, Maximum = 100000, Value = _analysisPreferences.SttrSegmentSize, Width = 180, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var enabled = new ToggleSwitch { IsOn = _analysisPreferences.UseStopwords, OnContent = "", OffContent = "" };
        void SaveDefaults(Action update)
        {
            try { update(); SaveAnalysisPreferences(); _suggestionCacheKey = null; _suggestionCancellation?.Cancel(); }
            catch (Exception ex) { ShowError(ex); }
        }
        normalization.SelectionChanged += (_, _) => SaveDefaults(() => _analysisPreferences.NormalizationBase = (double)normalization.SelectedItem);
        sttr.ValueChanged += (_, _) =>
        {
            if (double.IsFinite(sttr.Value) && sttr.Value == Math.Truncate(sttr.Value) && sttr.Value is >= 10 and <= 100000)
                SaveDefaults(() => _analysisPreferences.SttrSegmentSize = (int)sttr.Value);
        };
        enabled.Toggled += (_, _) => SaveDefaults(() => _analysisPreferences.UseStopwords = enabled.IsOn);
        panel.Children.Add(SettingsSection(L("统计默认值", "Statistical Defaults"), L("应用于下一次分析，也可以在分析页单独调整。", "Applied to the next analysis; you can also adjust them on each analysis page."),
            SettingsRow("Normalization Base", L("词频与句子覆盖率使用同一基数。", "Frequency and sentence coverage use the same Normalization Base."), normalization),
            SettingsRow("STTR Segment Size", L("按完整分段计算标准化词汇丰富度。", "Calculates STTR over complete segments."), sttr)));

        var words = new TextBox { PlaceholderText = L("每行输入一个停用词", "Enter one Stopword per line"), Text = string.Join(Environment.NewLine, _analysisPreferences.Stopwords), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 210, IsSpellCheckEnabled = false };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(words, L("停用词表，每行一个词", "Stopword List, one word per line"));
        ScrollViewer.SetVerticalScrollBarVisibility(words, ScrollBarVisibility.Auto);
        var editor = new StackPanel { Spacing = 12 };
        var wordCount = new TextBlock { Text = L("{0:N0} 个词", "{0:N0} words", _analysisPreferences.Stopwords.Length), FontSize = 12, Opacity = 0.65 };
        words.TextChanged += (_, _) => wordCount.Text = L("词表已修改 · 尚未应用", "Word list modified · not applied");
        editor.Children.Add(words);
        var import = ActionButton(L("导入 TXT", "Import TXT"), async () =>
        {
            var picker = InitializePicker(new Windows.Storage.Pickers.FileOpenPicker());
            picker.FileTypeFilter.Add(".txt");
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            if (new FileInfo(file.Path).Length > 4 * 1024 * 1024) throw new InvalidOperationException(L("停用词表不能超过 4 MB。", "The Stopword List must not exceed 4 MB."));
            words.Text = await File.ReadAllTextAsync(file.Path);
        });
        var apply = ActionButton(L("应用词表", "Apply Word List"), () =>
        {
            _analysisPreferences.Stopwords = words.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray();
            SaveAnalysisPreferences(); _suggestionCacheKey = null; _suggestionCancellation?.Cancel();
            wordCount.Text = L("已应用 · {0:N0} 个词", "Applied · {0:N0} words", _analysisPreferences.Stopwords.Length);
            return Task.CompletedTask;
        }, true);
        editor.Children.Add(Horizontal(import, apply, wordCount));
        var wordList = new Expander { Header = L("编辑停用词表", "Edit Stopword List"), Content = editor, IsExpanded = _analysisPreferences.Stopwords.Length == 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(SettingsSection("Stopwords", L("过滤统计候选，保留原文与整体统计口径。", "Filters statistical candidates while preserving source text and full-corpus totals."),
            SettingsRow(L("在分析中启用停用词", "Enable Stopwords in analysis"), null, enabled), wordList));
        return panel;
    }

    private void ConfigureSuggestions()
    {
        Windows.Foundation.TypedEventHandler<AutoSuggestBox, AutoSuggestBoxTextChangedEventArgs> suggestionChanged = async (sender, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            await UpdateSuggestionsAsync(sender);
        };
        RetainQueryTextHandler(_query, suggestionChanged);
        _query.SuggestionChosen += (sender, args) => { if (args.SelectedItem is string word) sender.Text = word; };
        _query.QuerySubmitted += async (_, _) => { if (_run.IsEnabled) try { await RunAnalysisAsync(); } catch (Exception ex) { ShowError(ex); } };
        void Invalidate()
        {
            _suggestionCancellation?.Cancel(); _suggestionCacheKey = null; _query.ItemsSource = null;
        }
        _targetScope.SelectionChanged += (_, _) => Invalidate();
        _searchMode.SelectionChanged += (_, _) => Invalidate();
        _caseSensitive.Click += (_, _) => Invalidate();
        _lemmatize.Click += (_, _) => Invalidate();
        _useStopwords.Click += (_, _) => Invalidate();
    }

    // Keep delegates rooted through native callbacks without retaining retired visual trees/results.
    private readonly List<(AutoSuggestBox Box, Windows.Foundation.TypedEventHandler<AutoSuggestBox, AutoSuggestBoxTextChangedEventArgs> Handler)> _queryTextHandlers = new();
    private readonly Queue<Windows.Foundation.TypedEventHandler<AutoSuggestBox, AutoSuggestBoxTextChangedEventArgs>> _retiredQueryTextHandlers = new();
    private void RetainQueryTextHandler(AutoSuggestBox box, Windows.Foundation.TypedEventHandler<AutoSuggestBox, AutoSuggestBoxTextChangedEventArgs> handler)
    {
        _queryTextHandlers.Add((box, handler));
        box.TextChanged += handler;
    }

    private void RetireAnalysisQueryHandlers()
    {
        foreach (var retired in _queryTextHandlers)
        {
            retired.Box.TextChanged -= retired.Handler;
            _retiredQueryTextHandlers.Enqueue(retired.Handler);
        }
        _queryTextHandlers.Clear();
        while (_retiredQueryTextHandlers.Count > 32) _retiredQueryTextHandlers.Dequeue();
    }

    private async Task UpdateSuggestionsAsync(AutoSuggestBox sender)
    {
        _suggestionCancellation?.Cancel();
        sender.ItemsSource = null;
        var prefix = sender.Text.Trim();
        if (prefix.Length == 0 || _searchMode.SelectedIndex != 0) return;
        using var cancellation = new CancellationTokenSource();
        _suggestionCancellation = cancellation;
        var ct = cancellation.Token; var generation = _generation;
        var options = CreateConfiguredTokenizationOptions(_caseSensitive.IsChecked == true, _lemmatize.IsChecked == true, _useStopwords.IsChecked == true);
        var scope = _targetScope.SelectedItem as ScopeChoice;
        var cacheKey = $"{scope?.Key}|{TextAnalysisService.TokenizationFingerprint(options)}|{string.Join(',', _selectedDocuments.Order())}|{_catalogRevision}";
        IDisposable? engineLease = null;
        try
        {
            await Task.Delay(220, ct);
            if (_suggestionCacheKey != cacheKey)
            {
                engineLease = await _analysisOperations.EnterExclusiveAsync(ct);
                var infos = await DocumentsForScopeAsync(scope, ct);
                if (infos.Sum(d => d.Utf8ByteCount) > 200L * 1024 * 1024) return;
                var documents = await LoadAnalysisDocumentsAsync(infos, ct);
                var vocabulary = await Task.Run(() => _engine.WordFrequencies(documents, options, ct), ct);
                ct.ThrowIfCancellationRequested();
                if (generation != _generation) return;
                _suggestionVocabulary = vocabulary.Rows; _suggestionCacheKey = cacheKey;
            }
            ct.ThrowIfCancellationRequested();
            if (generation != _generation || !ReferenceEquals(sender, _query)) return;
            var vocabularySnapshot = _suggestionVocabulary;
            var suggestions = await Task.Run(() => _engine.SuggestWords(vocabularySnapshot, prefix, options, cancellationToken: ct), ct);
            ct.ThrowIfCancellationRequested();
            if (generation == _generation && ReferenceEquals(sender, _query)) sender.ItemsSource = suggestions;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { sender.ItemsSource = null; }
        finally
        {
            engineLease?.Dispose();
            if (ReferenceEquals(_suggestionCancellation, cancellation)) _suggestionCancellation = null;
        }
    }

    private FrameworkElement BuildCorpusOverview(CorpusOverview overview)
    {
        var metrics = Horizontal();
        metrics.Spacing = 18;
        foreach (var (label, value, detail, tooltip) in new[]
        {
            ("Tokens", overview.Tokens.ToString("N0"), "All Tokens", L("语料中的全部 token 数，保留停用词。", "All Tokens in the corpus, including Stopwords.")),
            ("Types", overview.Types.ToString("N0"), "Distinct Types", L("按当前大小写与词形还原设置，统计不同词。", "Counts distinct Types using the current Case Sensitive and Lemmatization settings.")),
            ("TTR", overview.TTR.ToString("P2"), "Lexical Diversity", L("不同词数 ÷ 总词数。", "Types ÷ Tokens.")),
            ("STTR", overview.STTR?.ToString("P2") ?? "—", "Standardized Lexical Diversity", L("每篇文本内完整 {0:N0} 词分段的 TTR 平均值，共 {1:N0} 段；不足一段显示 —。", "Mean TTR over complete {0:N0}-Token segments within each document; {1:N0} segments. Displays — when no complete segment exists.", overview.SttrSegmentSize, overview.SttrSegmentCount)),
            ("Sentences", overview.SentenceCount.ToString("N0"), "Nonempty Sentences", L("至少包含一个 token 的句子数。", "Number of sentences containing at least one Token."))
        })
        {
            var metric = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 0, 2), VerticalAlignment = VerticalAlignment.Center };
            metric.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = .65 });
            metric.Children.Add(new TextBlock { Text = value, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            ToolTipService.SetToolTip(metric, tooltip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(metric,
                L("{0}，{1}，{2}", "{0}, {1}, {2}", label, UiText.Fragment(detail), value));
            metrics.Children.Add(metric);
        }
        return metrics;
    }

    private Task ExportCorpusOverviewAsync(bool xlsx)
    {
        var overview = _corpusOverview ?? throw new InvalidOperationException(L("请先完成分析。", "Run an analysis first."));
        ResultColumn[] columns = [new("Tokens", 100), new("Types", 100), new("TTR", 100), new("STTR", 100), new("Sentences", 100), new("Documents", 100), new("STTR Segment Size", 120), new("STTR Complete Segments", 120), new("Included Tokens", 120), new("Included Types", 120)];
        return SaveTabularAsync(xlsx, $"FluentCorpusAnalysis-overview-{DateTime.Now:yyyyMMdd-HHmm}", columns,
            new ResultRow[] { new([overview.Tokens, overview.Types, overview.TTR, overview.STTR, overview.SentenceCount, overview.DocumentCount, overview.SttrSegmentSize, overview.SttrSegmentCount, overview.IncludedTokens, overview.IncludedTypes]) });
    }
}
