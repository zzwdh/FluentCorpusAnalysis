using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WordZ.Core.Analysis;
using WordZ.Core.Storage;
using Windows.ApplicationModel.DataTransfer;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private CheckBox _advancedUseList = null!, _advancedUseContext = null!, _contextCase = null!, _advancedUseMetadata = null!;
    private TextBox _advancedQueryList = null!, _advancedContextTerms = null!;
    private ComboBox _contextCombination = null!, _contextMode = null!, _metadataCombination = null!;
    private NumberBox _contextLeft = null!, _contextRight = null!;
    private StackPanel _metadataRowsHost = null!;
    private readonly List<MetadataConditionEditor> _metadataEditors = [];
    private Action? _advancedQueryChanged;
    private AdvancedQueryPlan? _restoredAdvancedPlan;
    private AdvancedQueryState? _restoredAdvancedState;
    private SearchOptions? _restoredAdvancedSearch;
    private sealed record MetadataConditionEditor(Panel Row, TextBox Field, ComboBox Operator, TextBox Value);
    private sealed record MetadataConditionState(string Field, MetadataOperator Operator, string Value);
    private sealed record AdvancedQueryState(bool UseList, string QueryList, bool UseContext, string ContextTerms,
        int Combination, int ContextMode, bool ContextCase, double Left, double Right,
        bool UseMetadata, int MetadataCombination, string MetadataJson);

    private void AddAdvancedQueryControls(string route, Panel options)
    {
        _advancedQueryChanged = null; _metadataEditors.Clear();
        _restoredAdvancedPlan = null; _restoredAdvancedState = null; _restoredAdvancedSearch = null;
        _advancedUseList = new CheckBox { Content = "Query List (OR)", IsChecked = false };
        _advancedUseContext = new CheckBox { Content = "Context Conditions", IsChecked = false };
        _advancedUseMetadata = new CheckBox { Content = route is "compare" or "keyword" ? "Target Corpus Metadata" : "Metadata Conditions", IsChecked = false };
        _advancedQueryList = new TextBox { AcceptsReturn = true, Height = 100, MinWidth = 280, MaxWidth = 460, AllowDrop = true,
            PlaceholderText = L("每行一个查询，使用主检索的匹配方式", "One query per line, using the main Search Mode") };
        ToolTipService.SetToolTip(_advancedQueryList, L("最多 {0} 项；可粘贴或拖入 TXT。", "Up to {0} queries; paste or drop TXT.", AdvancedQueryPlan.MaximumQueries));
        _advancedQueryList.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.Text) || e.DataView.Contains(StandardDataFormats.StorageItems))
            { e.AcceptedOperation = DataPackageOperation.Copy; e.Handled = true; }
        };
        _advancedQueryList.Drop += async (_, e) =>
        {
            e.Handled = true;
            try
            {
                var pieces = new List<string>();
                if (e.DataView.Contains(StandardDataFormats.Text)) pieces.Add(await e.DataView.GetTextAsync());
                else if (e.DataView.Contains(StandardDataFormats.StorageItems))
                    foreach (var item in await e.DataView.GetStorageItemsAsync())
                    {
                        if (item is not Windows.Storage.StorageFile file || !file.FileType.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(L("请拖入 TXT 查询列表。", "Drop a TXT Query List."));
                        if (new FileInfo(file.Path).Length > 1_048_576) throw new InvalidOperationException(L("查询列表不能超过 1 MB。", "The Query List must not exceed 1 MB."));
                        pieces.Add(await File.ReadAllTextAsync(file.Path));
                    }
                AppendQueryList(string.Join(Environment.NewLine, pieces));
            }
            catch (Exception ex) { ShowError(ex); }
        };
        _advancedContextTerms = new TextBox { AcceptsReturn = true, Height = 90, MinWidth = 280, MaxWidth = 460,
            PlaceholderText = L("每行一个词；! 开头表示排除该词", "One word per line; prefix with ! to exclude it") };
        _contextCombination = new ComboBox { ItemsSource = UiText.Choices(L("全部条件（AND）", "All conditions (AND)"), L("任一条件（OR）", "Any condition (OR)")), SelectedIndex = 0, Width = 180 };
        _contextMode = new ComboBox { ItemsSource = new[] { "Literal Search", "Wildcard", "Regex" }, SelectedIndex = 0, Width = 125 };
        _contextCase = new CheckBox { Content = "Context Case Sensitive", IsChecked = false };
        _contextLeft = ResearchNumber(5, 0, 100, 80); _contextRight = ResearchNumber(5, 0, 100, 80);
        _metadataCombination = new ComboBox { ItemsSource = UiText.Choices(L("全部元数据条件（AND）", "All Metadata Conditions (AND)"), L("任一元数据条件（OR）", "Any Metadata Condition (OR)")), SelectedIndex = 0, Width = 220 };
        _metadataRowsHost = new StackPanel { Spacing = 8 };
        if (route is "kwic" or "plot" or "cluster" or "collocate" or "compare" or "keyword")
        {
            var list = new StackPanel { Spacing = 6 };
            list.Children.Add(_advancedUseList); list.Children.Add(_advancedQueryList);
            list.Children.Add(Horizontal(ActionButton(L("导入查询 TXT", "Import Queries TXT"), ImportQueryListAsync), ActionButton(L("导出查询 TXT", "Export Queries TXT"), ExportQueryListAsync)));
            var listGroup = AnalysisOptionGroup(L("查询列表", "Query list"), list);
            options.Children.Add(listGroup);
            var context = new StackPanel { Spacing = 6 };
            context.Children.Add(_advancedUseContext); context.Children.Add(_advancedContextTerms);
            context.Children.Add(Horizontal(_contextCombination, _contextMode));
            context.Children.Add(Horizontal(Labeled("Left Context", _contextLeft), Labeled("Right Context", _contextRight), _contextCase));
            var contextGroup = AnalysisOptionGroup(L("上下文条件", "Context conditions"), context);
            options.Children.Add(contextGroup);
            if (route is "compare" or "keyword")
            {
                void ShowSourceControls()
                {
                    var active = (ResearchItemSource)_itemSource.SelectedItem is ResearchItemSource.Cluster or ResearchItemSource.Collocate;
                    listGroup.Visibility = contextGroup.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                }
                _itemSource.SelectionChanged += (_, _) => ShowSourceControls(); ShowSourceControls();
            }
            void UpdateListGroup()
            {
                listGroup.Header = _advancedUseList.IsChecked == true ? L("查询列表 · 已启用", "Query list · enabled") : L("查询列表", "Query list");
                if (_advancedUseList.IsChecked == true) listGroup.IsExpanded = true;
                SetAdvancedQueryInputsEnabled(true);
            }
            void UpdateContextGroup()
            {
                contextGroup.Header = _advancedUseContext.IsChecked == true ? L("上下文条件 · 已启用", "Context conditions · enabled") : L("上下文条件", "Context conditions");
                if (_advancedUseContext.IsChecked == true) contextGroup.IsExpanded = true;
                SetAdvancedQueryInputsEnabled(true);
            }
            _advancedUseList.Checked += (_, _) => UpdateListGroup(); _advancedUseList.Unchecked += (_, _) => UpdateListGroup();
            _advancedUseContext.Checked += (_, _) => UpdateContextGroup(); _advancedUseContext.Unchecked += (_, _) => UpdateContextGroup();
        }
        var metadata = new StackPanel { Spacing = 8 };
        metadata.Children.Add(_advancedUseMetadata); metadata.Children.Add(_metadataCombination); metadata.Children.Add(_metadataRowsHost);
        metadata.Children.Add(ActionButton(L("添加元数据条件", "Add Metadata Condition"), () => { AddMetadataConditionEditor(new("author", MetadataOperator.Equals, "")); return Task.CompletedTask; }));
        AddMetadataConditionEditor(new("author", MetadataOperator.Equals, ""));
        var metadataGroup = AnalysisOptionGroup(L("元数据条件", "Metadata conditions"), metadata);
        options.Children.Add(metadataGroup);
        void UpdateMetadataGroup()
        {
            metadataGroup.Header = _advancedUseMetadata.IsChecked == true ? L("元数据条件 · 已启用", "Metadata conditions · enabled") : L("元数据条件", "Metadata conditions");
            if (_advancedUseMetadata.IsChecked == true) metadataGroup.IsExpanded = true;
        }
        _advancedUseMetadata.Checked += (_, _) => UpdateMetadataGroup(); _advancedUseMetadata.Unchecked += (_, _) => UpdateMetadataGroup();
        SetAdvancedQueryInputsEnabled(true);
    }

    private void AddMetadataConditionEditor(MetadataConditionState state)
    {
        if (_metadataEditors.Count >= 32) throw new InvalidOperationException(L("最多设置 32 个元数据条件。", "You can add up to 32 Metadata Conditions."));
        var field = new TextBox { Text = state.Field, Width = 105, PlaceholderText = "author / year / genre" };
        var comparison = new ComboBox { ItemsSource = UiText.Choices(L("等于", "Equals"), L("不等于", "Not Equal"), L("包含", "Contains"), L("开头为", "Starts With"), L("大于或等于", "Greater Than or Equal"), L("小于或等于", "Less Than or Equal"), L("字段存在", "Field Exists"), L("字段缺失", "Field Missing")), SelectedIndex = (int)state.Operator, Width = 130 };
        var value = new TextBox { Text = state.Value, Width = 140, PlaceholderText = L("值", "Value") };
        var row = Horizontal(field, comparison, value);
        var editor = new MetadataConditionEditor(row, field, comparison, value);
        row.Children.Add(ActionButton(L("移除", "Remove"), () =>
        {
            _metadataEditors.Remove(editor); _metadataRowsHost.Children.Remove(row); _advancedQueryChanged?.Invoke(); return Task.CompletedTask;
        }));
        _metadataEditors.Add(editor); _metadataRowsHost.Children.Add(row);
        field.TextChanged += (_, _) => _advancedQueryChanged?.Invoke(); value.TextChanged += (_, _) => _advancedQueryChanged?.Invoke();
        comparison.SelectionChanged += (_, _) => _advancedQueryChanged?.Invoke(); _advancedQueryChanged?.Invoke();
    }

    private AdvancedQueryState CaptureAdvancedQueryState() => new(
        _advancedUseList.IsChecked == true, _advancedQueryList.Text,
        _advancedUseContext.IsChecked == true, _advancedContextTerms.Text, _contextCombination.SelectedIndex,
        _contextMode.SelectedIndex, _contextCase.IsChecked == true, _contextLeft.Value, _contextRight.Value,
        _advancedUseMetadata.IsChecked == true, _metadataCombination.SelectedIndex,
        JsonSerializer.Serialize(_metadataEditors.Select(editor => new MetadataConditionState(editor.Field.Text,
            (MetadataOperator)editor.Operator.SelectedIndex, editor.Value.Text)).ToArray()));

    private void RestoreAdvancedQueryState(AdvancedQueryState state)
    {
        _advancedUseList.IsChecked = state.UseList; _advancedQueryList.Text = state.QueryList;
        _advancedUseContext.IsChecked = state.UseContext; _advancedContextTerms.Text = state.ContextTerms;
        _contextCombination.SelectedIndex = state.Combination; _contextMode.SelectedIndex = state.ContextMode;
        _contextCase.IsChecked = state.ContextCase; _contextLeft.Value = state.Left; _contextRight.Value = state.Right;
        _advancedUseMetadata.IsChecked = state.UseMetadata; _metadataCombination.SelectedIndex = state.MetadataCombination;
        _metadataEditors.Clear(); _metadataRowsHost.Children.Clear();
        foreach (var row in JsonSerializer.Deserialize<MetadataConditionState[]>(state.MetadataJson) ?? []) AddMetadataConditionEditor(row);
    }

    private SearchOptions ConfigureAdvancedSearch(SearchOptions search)
    {
        if (_restoredAdvancedPlan is not null && _restoredAdvancedState == CaptureAdvancedQueryState() && _restoredAdvancedSearch is { } restored &&
            search.Mode == restored.Mode && search.CaseSensitive == restored.CaseSensitive && search.WholeWord == restored.WholeWord &&
            search.RegexTimeoutMilliseconds == restored.RegexTimeoutMilliseconds && search.MaxMatches == restored.MaxMatches)
            return search with { Advanced = _restoredAdvancedPlan };
        if (_route is "compare" or "keyword" && (ResearchItemSource)_itemSource.SelectedItem is ResearchItemSource.Word or ResearchItemSource.NGram) return search;
        var queries = _advancedUseList.IsChecked == true ? QueryLines(_advancedQueryList.Text)
            .Select(query => search with { Query = query, Advanced = null }).ToArray() : Array.Empty<SearchOptions>();
        var conditions = new List<ContextCondition>();
        if (_advancedUseContext.IsChecked == true)
        {
            var left = ReadInteger(_contextLeft, "Left Context", 0, 100);
            var right = ReadInteger(_contextRight, "Right Context", 0, 100);
            foreach (var item in QueryLines(_advancedContextTerms.Text))
            {
                var excluded = item.StartsWith('!'); var query = excluded ? item[1..].Trim() : item;
                if (query.Length == 0) throw new InvalidOperationException(L("上下文排除符后需要一个检索词。", "Enter a query after the context exclusion prefix."));
                conditions.Add(new(new SearchOptions(query, (SearchMode)_contextMode.SelectedIndex, true, _contextCase.IsChecked == true,
                    search.RegexTimeoutMilliseconds, search.MaxMatches), left, right, excluded));
            }
        }
        if (queries.Length > AdvancedQueryPlan.MaximumQueries || conditions.Count > AdvancedQueryPlan.MaximumConditions)
            throw new InvalidOperationException(L("Query List 最多 {0} 项，Context Conditions 最多 {1} 条。", "Query List supports up to {0} entries and Context Conditions up to {1}.", AdvancedQueryPlan.MaximumQueries, AdvancedQueryPlan.MaximumConditions));
        return queries.Length == 0 && conditions.Count == 0 ? search : search with
        {
            Advanced = new AdvancedQueryPlan(queries, conditions, (QueryCombination)_contextCombination.SelectedIndex)
        };
    }

    private void RestoreAdvancedSearchToControls(SearchOptions search)
    {
        var plan = search.Advanced;
        _advancedUseList.IsChecked = plan?.Queries.Count > 0;
        _advancedQueryList.Text = plan is null ? "" : string.Join(Environment.NewLine, plan.Queries.Select(query => query.Query));
        _advancedUseContext.IsChecked = plan?.ContextConditions.Count > 0;
        _advancedContextTerms.Text = plan is null ? "" : string.Join(Environment.NewLine,
            plan.ContextConditions.Select(condition => (condition.Exclude ? "!" : "") + condition.Search.Query));
        _contextCombination.SelectedIndex = (int)(plan?.Combination ?? QueryCombination.All);
        var first = plan?.ContextConditions.FirstOrDefault();
        _contextMode.SelectedIndex = (int)(first?.Search.Mode ?? SearchMode.Literal);
        _contextCase.IsChecked = first?.Search.CaseSensitive ?? false;
        _contextLeft.Value = first?.LeftWindow ?? 5; _contextRight.Value = first?.RightWindow ?? 5;
        // The source documents were already selected by metadata. Reapplying an unrelated target
        // predicate here would silently shrink a linked result or an explicitly requested all-corpus search.
        _advancedUseMetadata.IsChecked = false;
        _restoredAdvancedPlan = plan; _restoredAdvancedSearch = search;
        _restoredAdvancedState = CaptureAdvancedQueryState();
        SetAdvancedQueryInputsEnabled(true);
    }

    private CorpusMetadataFilter? CaptureMetadataFilter()
    {
        if (_advancedUseMetadata.IsChecked != true) return null;
        var conditions = _metadataEditors.Select(editor => new CorpusMetadataCondition(editor.Field.Text.Trim(),
            (MetadataOperator)editor.Operator.SelectedIndex, editor.Value.Text)).ToArray();
        if (conditions.Length == 0 || conditions.Any(condition => string.IsNullOrWhiteSpace(condition.Field)))
            throw new InvalidOperationException(L("元数据条件需要字段名称。", "A Metadata Condition requires a field name."));
        return new(conditions, _metadataCombination.SelectedIndex == 0);
    }

    private static string[] QueryLines(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.Ordinal).ToArray();
    private static bool IsSearchSpecified(SearchOptions search) => !string.IsNullOrWhiteSpace(search.Query) || search.Advanced?.Queries.Count > 0;

    private IEnumerable<Control> AdvancedQueryControls => new Control[] { _advancedUseList, _advancedUseContext, _advancedUseMetadata,
        _advancedQueryList, _advancedContextTerms, _contextCombination, _contextMode, _contextCase,
        _contextLeft, _contextRight, _metadataCombination }.Concat(_metadataEditors.SelectMany(editor => new Control[] { editor.Field, editor.Operator, editor.Value }));

    private void SetAdvancedQueryInputsEnabled(bool enabled)
    {
        foreach (var control in AdvancedQueryControls) control.IsEnabled = enabled;
        if (!enabled) return;
        _advancedQueryList.IsEnabled = _advancedUseList.IsChecked == true;
        foreach (var control in new Control[] { _advancedContextTerms, _contextCombination, _contextMode, _contextLeft, _contextRight, _contextCase })
            control.IsEnabled = _advancedUseContext.IsChecked == true;
    }

    private void SetAdvancedQueryChangeHandler(Action handler)
    {
        _advancedQueryChanged = handler;
        foreach (var box in new[] { _advancedUseList, _advancedUseContext, _advancedUseMetadata, _contextCase })
        { box.Checked += (_, _) => handler(); box.Unchecked += (_, _) => handler(); }
        _advancedQueryList.TextChanged += (_, _) => handler(); _advancedContextTerms.TextChanged += (_, _) => handler();
        foreach (var selector in new[] { _contextCombination, _contextMode, _metadataCombination }) selector.SelectionChanged += (_, _) => handler();
        _contextLeft.ValueChanged += (_, _) => handler(); _contextRight.ValueChanged += (_, _) => handler();
    }

    private async Task ImportQueryListAsync()
    {
        var picker = InitializePicker(new Windows.Storage.Pickers.FileOpenPicker()); picker.FileTypeFilter.Add(".txt");
        var file = await picker.PickSingleFileAsync(); if (file is null) return;
        if (new FileInfo(file.Path).Length > 1_048_576) throw new InvalidOperationException(L("查询列表不能超过 1 MB。", "The Query List must not exceed 1 MB."));
        var text = await File.ReadAllTextAsync(file.Path);
        if (QueryLines(text).Length > AdvancedQueryPlan.MaximumQueries) throw new InvalidOperationException(L("Query List 最多 {0} 项。", "Query List supports up to {0} entries.", AdvancedQueryPlan.MaximumQueries));
        _advancedQueryList.Text = text; _advancedUseList.IsChecked = true;
    }

    private void AppendQueryList(string text)
    {
        if (text.Length > 1_048_576) throw new InvalidOperationException(L("查询列表不能超过 1 MB。", "The Query List must not exceed 1 MB."));
        var lines = QueryLines(_advancedQueryList.Text + Environment.NewLine + text);
        if (lines.Length > AdvancedQueryPlan.MaximumQueries) throw new InvalidOperationException(L("Query List 最多 {0} 项。", "Query List supports up to {0} entries.", AdvancedQueryPlan.MaximumQueries));
        _advancedQueryList.Text = string.Join(Environment.NewLine, lines); _advancedUseList.IsChecked = true;
    }

    private async Task ExportQueryListAsync()
    {
        var text = string.Join(Environment.NewLine, QueryLines(_advancedQueryList.Text));
        var picker = InitializePicker(new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = "FluentCorpusAnalysis-queries" });
        picker.FileTypeChoices.Add("Query List", new List<string> { ".txt" });
        var file = await picker.PickSaveFileAsync(); if (file is null) return; await File.WriteAllTextAsync(file.Path, text);
    }
}
