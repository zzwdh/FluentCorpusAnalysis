using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using WordZ.Core.Analysis;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private sealed record KwicViewState(string[] SortKeys, bool Descending, string[] Excluded, string[]? Retained,
        string[]? Sample, string? PatternFilter, int PatternWidth, int SampleCount, int Seed,
        ResearchConcordanceQuery? Lookup, string? DisplayQuery);

    private readonly HashSet<string> _kwicExcluded = new(StringComparer.Ordinal);
    private HashSet<string>? _kwicRetained, _kwicSample;
    private static readonly int[] AllKwicColumns = [0, 1, 2, 3, 4];
    private string[] _kwicSortKeys = ["none", "none", "none"];
    private bool _kwicSortDescending;
    private string? _kwicPatternFilter;
    private int _kwicPatternWidth = 1, _kwicRequestedSample = 100, _kwicSeed = 42;
    private ComboBox[] _kwicSortControls = [];
    private ComboBox? _kwicOrderControl;
    private NumberBox? _kwicSampleSize, _kwicSampleSeed, _kwicPatternSize;
    private Button? _kwicKeepButton, _kwicExcludeButton, _kwicRestoreButton, _kwicPatternClear;
    private TextBlock? _kwicViewCaption;

    private void ResetKwicView(IReadOnlyList<ResultRow> rows)
    {
        _kwicExcluded.Clear(); _kwicRetained = null; _kwicSample = null; _kwicPatternFilter = null;
        _kwicSortKeys = ["none", "none", "none"]; _kwicSortDescending = false;
        _kwicSortControls = []; _kwicOrderControl = null; _kwicViewCaption = null;
        _kwicKeepButton = null; _kwicExcludeButton = null; _kwicRestoreButton = null; _kwicPatternClear = null;
        _kwicPatternWidth = 1; _kwicRequestedSample = Math.Min(100, Math.Max(1, rows.Count)); _kwicSeed = 42;
        if (_route != "kwic") return;
        _linkedKwicLookup = rows.FirstOrDefault()?.Lookup ?? _preparedKwicLookup ?? _linkedKwicLookup;
        _linkedKwicDisplayQuery = _linkedKwicLookup is null ? null : _query.Text;
        _linkedKwicScopeKey = (_targetScope.SelectedItem as ScopeChoice)?.Key;
        _linkedKwicTokenization = _lastTokenization;
        _preparedKwicLookup = null;
    }

    private FrameworkElement BuildKwicTools()
    {
        var panel = new StackPanel { Spacing = 10 };
        var sortChoices = new List<ScopeChoice> { new("none", "Original Order"), new("hit", "Hit") };
        for (var position = 1; position <= 8; position++) { sortChoices.Add(new($"L{position}", $"L{position}")); sortChoices.Add(new($"R{position}", $"R{position}")); }
        _kwicSortControls = Enumerable.Range(0, 3).Select(index =>
        {
            var selector = new ComboBox { Width = 78, ItemsSource = sortChoices, SelectedIndex = 0 };
            AutomationProperties.SetName(selector, L("第 {0} 级 Context Position Sort", "Context Position Sort level {0}", index + 1));
            selector.SelectionChanged += (_, _) =>
            {
                _kwicSortKeys[index] = (selector.SelectedItem as ScopeChoice)?.Key ?? "none";
                _sortColumn = -1; _pageIndex = 0;
                if (_resultList is not null && _route == "kwic") RefreshResultTable();
            };
            return selector;
        }).ToArray();
        _kwicOrderControl = new ComboBox { Width = 90, ItemsSource = new[] { "A → Z", "Z → A" }, SelectedIndex = 0 };
        _kwicOrderControl.SelectionChanged += (_, _) => { _kwicSortDescending = _kwicOrderControl.SelectedIndex == 1; _sortColumn = -1; _pageIndex = 0; RefreshResultTable(); };
        ToolTipService.SetToolTip(_kwicSortControls[0], L("L1 / R1 为离命中最近的左 / 右词；依次比较三个词位。", "L1 / R1 are the nearest words to the left / right of the Hit. Three positions are compared in order."));
        var sortBar = Horizontal(new TextBlock { Text = "Context Position Sort", Opacity = .7, VerticalAlignment = VerticalAlignment.Center },
            _kwicSortControls[0], _kwicSortControls[1], _kwicSortControls[2], _kwicOrderControl);
        _kwicKeepButton = ActionButton(L("仅保留所选", "Keep Selected Only"), KeepSelectedKwicRowsAsync);
        _kwicExcludeButton = ActionButton(L("剔除所选", "Exclude Selected"), ExcludeSelectedKwicRowsAsync);
        _kwicRestoreButton = ActionButton(L("恢复全部", "Restore All"), RestoreAllKwicRowsAsync);
        ToolTipService.SetToolTip(_kwicRestoreButton, L("恢复当前检索的全部命中行。", "Restore all Hit rows for the current query."));
        var selection = Horizontal(_kwicKeepButton, _kwicExcludeButton, _kwicRestoreButton);
        _kwicSampleSize = new NumberBox { Width = 95, Minimum = 1, Maximum = 1_000_000, Value = _kwicRequestedSample, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        _kwicSampleSeed = new NumberBox { Width = 105, Minimum = 0, Maximum = int.MaxValue, Value = _kwicSeed };
        AutomationProperties.SetName(_kwicSampleSize, "Sample Size"); AutomationProperties.SetName(_kwicSampleSeed, "Random Seed");
        var sample = ActionButton(L("抽样", "Sample"), SampleKwicRowsAsync);
        ToolTipService.SetToolTip(sample, L("对当前可见命中抽样；相同结果和种子产生相同样本。", "Samples the currently visible Hits; identical results and Seed produce the same sample."));
        _kwicPatternSize = new NumberBox { Width = 72, Minimum = 1, Maximum = 4, Value = _kwicPatternWidth, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        AutomationProperties.SetName(_kwicPatternSize, "Pattern Width");
        _kwicPatternSize.ValueChanged += (_, _) =>
        {
            if (!double.IsFinite(_kwicPatternSize.Value) || _kwicPatternSize.Value < 1 || _kwicPatternSize.Value > 4) return;
            _kwicPatternWidth = (int)_kwicPatternSize.Value;
            _kwicPatternFilter = null;
            if (_route == "kwic") { _pageIndex = 0; RefreshResultTable(); }
        };
        Button pattern = null!;
        pattern = ActionButton("Keyword Pattern Frequency", () => ShowKwicPatternsAsync(pattern));
        ToolTipService.SetToolTip(pattern, L("按命中及其左右指定词数组合，统计 Keyword Pattern Frequency。", "Counts Keyword Pattern Frequency using each Hit and the specified words on both sides."));
        _kwicPatternClear = ActionButton(L("清除模式", "Clear Pattern"), () => { _kwicPatternFilter = null; _pageIndex = 0; RefreshResultTable(); return Task.CompletedTask; });
        var operations = new StackPanel { Spacing = 16 };
        operations.Children.Add(selection);
        operations.Children.Add(Horizontal(Labeled("Sample Size", _kwicSampleSize), Labeled("Seed", _kwicSampleSeed), sample));
        operations.Children.Add(Horizontal(Labeled("Pattern Window", _kwicPatternSize), pattern, _kwicPatternClear));
        foreach (var control in new FrameworkElement[] { selection, sample, pattern, _kwicPatternClear }) control.VerticalAlignment = VerticalAlignment.Bottom;
        var operationScroller = new ScrollViewer { Content = operations, Width = Math.Clamp(_page.ActualWidth - 100, 320, 680), MaxHeight = 400,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var operationsFlyout = new Flyout { Content = operationScroller };
        operationsFlyout.Opening += (_, _) => operationScroller.Width = Math.Clamp(_page.ActualWidth - 100, 320, 680);
        var management = new Button { Content = L("行管理与抽样", "Manage Rows and Sampling"), Flyout = operationsFlyout };
        sortBar.Children.Add(management);
        _kwicViewCaption = new TextBlock { FontSize = 12, Opacity = .7, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(sortBar); panel.Children.Add(_kwicViewCaption);
        return panel;
    }

    private static string KwicRowKey(ResultRow row) => $"{row.DocumentId}:{row.Start}:{row.Length}";

    private HashSet<string> SelectedKwicKeys() => _resultList.SelectedItems.OfType<ListViewItem>()
        .Select(item => (ResultRow)item.Tag).Select(KwicRowKey).ToHashSet(StringComparer.Ordinal);

    private Task KeepSelectedKwicRowsAsync()
    {
        var selected = SelectedKwicKeys();
        if (selected.Count == 0) return Task.CompletedTask;
        _kwicRetained = selected; _kwicSample = null; _pageIndex = 0; RefreshResultTable(); return Task.CompletedTask;
    }

    private Task ExcludeSelectedKwicRowsAsync()
    {
        _kwicExcluded.UnionWith(SelectedKwicKeys()); _pageIndex = 0; RefreshResultTable(); return Task.CompletedTask;
    }

    private Task RestoreAllKwicRowsAsync()
    {
        _kwicExcluded.Clear(); _kwicRetained = null; _kwicSample = null; _kwicPatternFilter = null;
        _pageIndex = 0; RefreshResultTable(); return Task.CompletedTask;
    }

    private ConcordanceRows FilterKwic(ConcordanceRows source, string? filter, IReadOnlyList<int> columns, bool includePattern, bool includeSample, bool sort)
    {
        bool keyFilter = _kwicExcluded.Count != 0 || _kwicRetained is not null || (includeSample && _kwicSample is not null);
        bool patternFilter = includePattern && _kwicPatternFilter is not null;
        return source.View(filter, columns, sort ? _sortColumn : -1, _sortDescending,
            sort ? _kwicSortKeys : [], _kwicSortDescending, keyFilter || patternFilter ? Accept : null);
        bool Accept(ConcordanceOccurrence h)
        {
            if (keyFilter)
            {
                var key = $"{h.DocumentId}:{h.Start}:{h.Length}";
                if (_kwicExcluded.Contains(key) || (_kwicRetained is not null && !_kwicRetained.Contains(key)) ||
                    (includeSample && _kwicSample is not null && !_kwicSample.Contains(key))) return false;
            }
            return !patternFilter || CompactPattern(h, _kwicPatternWidth, _lastTokenization.CaseSensitive) == _kwicPatternFilter;
        }
    }

    private static string CompactPattern(ConcordanceOccurrence h, int width, bool caseSensitive)
    {
        string Word(int pos) => h.Word(pos) is { Length: > 0 } w ? w : "∅";
        var hit = h.Text(2).ToString();
        return string.Join(' ', Enumerable.Range(1, width).Reverse().Select(i => Word(-i)))
            + " ⟦" + (caseSensitive ? hit : hit.ToLowerInvariant()) + "⟧ "
            + string.Join(' ', Enumerable.Range(1, width).Select(Word));
    }

    private IEnumerable<ResultRow> ApplyKwicRowPolicy(IEnumerable<ResultRow> rows, bool includePattern = true, bool includeSample = true)
    {
        rows = rows.Where(row => !_kwicExcluded.Contains(KwicRowKey(row)) &&
            (_kwicRetained is null || _kwicRetained.Contains(KwicRowKey(row))) &&
            (!includeSample || _kwicSample is null || _kwicSample.Contains(KwicRowKey(row))));
        if (includePattern && _kwicPatternFilter is not null) rows = rows.Where(row => KwicPattern(row, _kwicPatternWidth) == _kwicPatternFilter);
        return rows;
    }

    private IEnumerable<ResultRow> SortKwicRows(IEnumerable<ResultRow> rows)
    {
        if (_kwicSortKeys.All(key => key == "none")) return rows;
        var keys = _kwicSortKeys.ToArray(); var descending = _kwicSortDescending;
        return rows.OrderBy(row => row, Comparer<ResultRow>.Create((a, b) =>
        {
            foreach (var key in keys)
            {
                if (key == "none") continue;
                var comparison = StringComparer.CurrentCultureIgnoreCase.Compare(KwicWordAt(a, key), KwicWordAt(b, key));
                if (comparison != 0) return descending ? -comparison : comparison;
            }
            var document = StringComparer.Ordinal.Compare(a.DocumentId, b.DocumentId);
            return document != 0 ? document : a.Start.CompareTo(b.Start);
        }));
    }

    private static string KwicWordAt(ResultRow row, string key)
    {
        if (key == "hit") return Convert.ToString(row.Values[2], CultureInfo.CurrentCulture) ?? "";
        if (key.Length < 2 || !int.TryParse(key.AsSpan(1), out var position) || position < 1 || row.Kwic is null) return "";
        var words = key[0] == 'L' ? row.Kwic.LeftWords : row.Kwic.RightWords;
        return position <= words.Count ? words[position - 1] : "";
    }

    private string KwicPattern(ResultRow row, int width)
    {
        var left = Enumerable.Range(1, width).Reverse().Select(position => KwicWordAt(row, $"L{position}")).Select(word => word.Length == 0 ? "∅" : word);
        var right = Enumerable.Range(1, width).Select(position => KwicWordAt(row, $"R{position}")).Select(word => word.Length == 0 ? "∅" : word);
        var hit = Convert.ToString(row.Values[2], CultureInfo.CurrentCulture) ?? "";
        if (!_lastTokenization.CaseSensitive) hit = hit.ToLowerInvariant();
        return string.Join(' ', left) + " ⟦" + hit + "⟧ " + string.Join(' ', right);
    }

    private async Task SampleKwicRowsAsync()
    {
        if (_kwicSampleSize is null || _kwicSampleSeed is null) return;
        var count = ReadInteger(_kwicSampleSize, "Sample Size", 1, 1_000_000);
        var seed = ReadInteger(_kwicSampleSeed, "Random Seed", 0, int.MaxValue);
        var filter = _rowFilter.Text;
        IEnumerable<string> keys;
        if (_allRows is ConcordanceRows compact)
        {
            var view = FilterKwic(compact, filter, AllKwicColumns, true, false, false);
            keys = Enumerable.Range(0, view.Count).Select(i => { var h = view.At(i); return $"{h.DocumentId}:{h.Start}:{h.Length}"; });
        }
        else keys = ApplyKwicRowPolicy(_allRows, includeSample: false).Where(row => string.IsNullOrWhiteSpace(filter) ||
            row.Values.Any(value => Convert.ToString(value, CultureInfo.CurrentCulture)?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) == true)).Select(KwicRowKey).ToArray();
        var generation = _generation;
        var sample = await Task.Run(() => keys.Distinct(StringComparer.Ordinal)
            .Select(key => (Key: key, Hash: Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed.ToString(CultureInfo.InvariantCulture) + "\n" + key)))))
            .OrderBy(item => item.Hash, StringComparer.Ordinal).ThenBy(item => item.Key, StringComparer.Ordinal)
            .Take(count).Select(item => item.Key).ToHashSet(StringComparer.Ordinal));
        if (generation != _generation || _route != "kwic") return;
        _kwicRequestedSample = count; _kwicSeed = seed; _kwicSample = sample; _pageIndex = 0;
        RefreshResultTable();
    }

    private async Task ShowKwicPatternsAsync(Button owner)
    {
        var width = ReadInteger(_kwicPatternSize!, "Pattern Width", 1, 4);
        _kwicPatternWidth = width;
        var filter = _rowFilter.Text;
        IReadOnlyList<ResultRow> source = _allRows is ConcordanceRows compact
            ? FilterKwic(compact, filter, AllKwicColumns, false, true, false)
            : ApplyKwicRowPolicy(_allRows, false).Where(row => string.IsNullOrWhiteSpace(filter) ||
                row.Values.Any(value => Convert.ToString(value, CultureInfo.CurrentCulture)?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) == true)).ToArray();
        var generation = _generation;
        var groups = await Task.Run(() => BuildKwicPatternRows(source, width));
        if (generation != _generation || _route != "kwic") return;
        ResultColumn[] columns = [new("Pattern", 500), new("Frequency", 90), new("Range (documents)", 115), new("Proportion", 90, "P2")];
        var content = new Grid { RowSpacing = 12, Width = Math.Min(720, Math.Max(360, _page.ActualWidth - 120)), MaxHeight = 480 };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Put(content, Horizontal(new TextBlock { Text = L("{0:N0} 个 Pattern · {1:N0} 行", "{0:N0} Patterns · {1:N0} rows", groups.Length, source.Count), VerticalAlignment = VerticalAlignment.Center },
            ActionButton("CSV", () => SaveTabularAsync(false, "FluentCorpusAnalysis-KPF", columns, groups)), ActionButton("Excel", () => SaveTabularAsync(true, "FluentCorpusAnalysis-KPF", columns, groups))), 0);
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 340 };
        foreach (var group in groups)
        {
            var label = new TextBlock { Text = $"{group.Values[1],6:N0}   {group.Values[0]}", TextWrapping = TextWrapping.Wrap, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), Padding = new Thickness(0, 5, 0, 5) };
            UiText.Protect(label);
            list.Items.Add(new ListViewItem { Content = label, Tag = group });
        }
        var flyout = new Flyout { Content = content };
        void SelectPattern()
        {
            if (list.SelectedItem is not ListViewItem { Tag: ResultRow row }) return;
            _kwicPatternFilter = (string)row.Values[0]!; _pageIndex = 0; RefreshResultTable(); flyout.Hide();
        }
        list.DoubleTapped += (_, _) => SelectPattern();
        var apply = ActionButton(L("显示所选模式的语境", "Show Contexts for Selected Pattern"), () => { SelectPattern(); return Task.CompletedTask; });
        Put(content, list, 1); Put(content, apply, 2); flyout.ShowAt(owner);
    }

    private ResultRow[] BuildKwicPatternRows(IReadOnlyList<ResultRow> source, int width)
    {
        IEnumerable<(string Pattern, string? Id)> pairs = source is ConcordanceRows compact
            ? Enumerable.Range(0, compact.Count).Select(i => { var h = compact.At(i); return (CompactPattern(h, width, _lastTokenization.CaseSensitive), (string?)h.DocumentId); })
            : source.Select(r => (KwicPattern(r, width), r.DocumentId));
        return pairs.GroupBy(row => row.Pattern, StringComparer.Ordinal)
            .Select(group => new ResultRow([group.Key, group.Count(), group.Select(row => row.Id).Distinct().Count(), source.Count == 0 ? 0d : (double)group.Count() / source.Count]))
            .OrderByDescending(row => (int)row.Values[1]!).ThenBy(row => (string)row.Values[0]!, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private void UpdateKwicSelectionActions()
    {
        if (_route != "kwic") return;
        var selected = _resultList is not null && _resultList.SelectedItems.Count > 0;
        if (_kwicKeepButton is not null) _kwicKeepButton.IsEnabled = selected;
        if (_kwicExcludeButton is not null) _kwicExcludeButton.IsEnabled = selected;
        if (_kwicRestoreButton is not null) _kwicRestoreButton.IsEnabled = _kwicExcluded.Count > 0 || _kwicRetained is not null || _kwicSample is not null || _kwicPatternFilter is not null;
        if (_kwicPatternClear is not null) _kwicPatternClear.IsEnabled = _kwicPatternFilter is not null;
    }

    private void UpdateKwicViewCaption()
    {
        if (_route != "kwic" || _kwicViewCaption is null) return;
        var details = new List<string>();
        if (_linkedKwicLookup?.Collocate is { } collocate) details.Add(L("Collocate 限定：{0} · L{1}/R{2}", "Collocate constraint: {0} · L{1}/R{2}", collocate, _linkedKwicLookup.LeftWindow, _linkedKwicLookup.RightWindow));
        if (_linkedKwicLookup is { } lookup && (lookup.OpenSlotPositions is { } slots ? slots.Count > 0 : lookup.SequenceTokens?.Contains("*") == true))
            details.Add(L("* = 一个开放词位", "* = one Open Slot"));
        if (_kwicExcluded.Count > 0) details.Add(L("已剔除 {0:N0} 行", "Excluded {0:N0} rows", _kwicExcluded.Count));
        if (_kwicRetained is not null) details.Add(L("保留集合 {0:N0} 行", "Retained set {0:N0} rows", _kwicRetained.Count));
        if (_kwicSample is not null) details.Add(L("样本 {0:N0} 行 · Seed {1}", "Sample {0:N0} rows · Seed {1}", _kwicSample.Count, _kwicSeed));
        // All entries except the optional Pattern are application messages. Keep the Pattern as data.
        var arguments = details.Select(value => (object?)UiText.Fragment(value)).ToList();
        if (_kwicPatternFilter is not null) { details.Add(_kwicPatternFilter); arguments.Add(_kwicPatternFilter); }
        var format = string.Join(" · ", Enumerable.Range(0, details.Count).Select(index => "{" + index + "}"));
        _kwicViewCaption.Text = details.Count == 0 ? "" : L(format, format, arguments.ToArray());
        _kwicViewCaption.Visibility = details.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private KwicViewState CaptureKwicViewState() => new(_kwicSortKeys.ToArray(), _kwicSortDescending,
        _kwicExcluded.ToArray(), _kwicRetained?.ToArray(), _kwicSample?.ToArray(), _kwicPatternFilter,
        _kwicPatternWidth, _kwicRequestedSample, _kwicSeed, _linkedKwicLookup, _linkedKwicDisplayQuery);

    private void RestoreKwicViewState(KwicViewState state)
    {
        _kwicExcluded.UnionWith(state.Excluded); _kwicRetained = state.Retained?.ToHashSet(StringComparer.Ordinal);
        _kwicSample = state.Sample?.ToHashSet(StringComparer.Ordinal); _kwicPatternFilter = state.PatternFilter;
        _kwicPatternWidth = state.PatternWidth; _kwicRequestedSample = state.SampleCount; _kwicSeed = state.Seed;
        _linkedKwicLookup = state.Lookup; _linkedKwicDisplayQuery = state.DisplayQuery;
        // Restoring controls can trigger refresh; all policy fields are ready first.
        for (var i = 0; i < Math.Min(3, state.SortKeys.Length); i++)
            _kwicSortControls[i].SelectedItem = ((IEnumerable<ScopeChoice>)_kwicSortControls[i].ItemsSource).FirstOrDefault(choice => choice.Key == state.SortKeys[i]);
        if (_kwicOrderControl is not null) _kwicOrderControl.SelectedIndex = state.Descending ? 1 : 0;
        if (_kwicSampleSize is not null) _kwicSampleSize.Value = state.SampleCount;
        if (_kwicSampleSeed is not null) _kwicSampleSeed.Value = state.Seed;
        if (_kwicPatternSize is not null) _kwicPatternSize.Value = state.PatternWidth;
        _kwicPatternFilter = state.PatternFilter;
    }
}
