using WordZ.Core.Analysis;
using WordZ.Core.Storage;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunAdvancedQuerySmokeAsync(List<object> checks)
    {
        var fixtureIds = new List<long>(); var previousSelection = _selectedDocuments.ToArray();
        try
        {
            var one = await _repository.ImportDocumentAsync("advanced-query-one.txt", "red node blue. red other blue. green node black.");
            fixtureIds.Add(one.Id);
            var two = await _repository.ImportDocumentAsync("advanced-query-two.txt", "red node green. red other green. blue node black.");
            fixtureIds.Add(two.Id);
            await _repository.SetDocumentMetadataAsync(new[] { one.Id }, new Dictionary<string, string?> { ["author"] = "Alpha", ["year"] = "2020", ["genre"] = "science" });
            await _repository.SetDocumentMetadataAsync(new[] { two.Id }, new Dictionary<string, string?> { ["author"] = "Beta", ["year"] = "2000", ["genre"] = "fiction" });
            await RefreshCatalogAsync(); _selectedDocuments.Clear(); _selectedDocuments.UnionWith(fixtureIds);
            await NavigateAsync("kwic");
            _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(scope => scope.Key == "selected");
            _query.Text = ""; _searchMode.SelectedIndex = (int)SearchMode.Literal; _caseSensitive.IsChecked = false; _wholeWord.IsChecked = true;
            _useStopwords.IsChecked = false; _lemmatize.IsChecked = false;
            _advancedUseList.IsChecked = true; _advancedQueryList.Text = "node\nother";
            _advancedUseContext.IsChecked = true; _advancedContextTerms.Text = "red";
            _contextLeft.Value = 1; _contextRight.Value = 0; _contextCombination.SelectedIndex = 0; _contextMode.SelectedIndex = 0;
            _advancedUseMetadata.IsChecked = false;
            await RunAnalysisAsync();
            if (_allRows.Count != 4 || _allRows.Any(row => (string)row.Values[2]! is not ("node" or "other")))
                throw new InvalidOperationException("查询列表或定向上下文条件没有在 KWIC 生效。");
            _advancedUseMetadata.IsChecked = true; _metadataCombination.SelectedIndex = 0;
            _metadataEditors[0].Field.Text = "genre"; _metadataEditors[0].Operator.SelectedIndex = (int)MetadataOperator.Equals; _metadataEditors[0].Value.Text = "science";
            await RunAnalysisAsync();
            if (_allRows.Count != 2 || _allRows.Any(row => row.DocumentId != one.Id.ToString()))
                throw new InvalidOperationException("元数据查询未限制到目标子语料。");
            var state = CaptureAdvancedQueryState();
            await NavigateAsync("frequency"); await NavigateAsync("kwic");
            if (CaptureAdvancedQueryState() != state || _allRows.Count != 2)
                throw new InvalidOperationException("查询列表、上下文或元数据条件没有保存在分析会话中。");
            checks.Add(new { route = "advanced_query_list_context_metadata_session", success = true });

            var loaded = await _repository.LoadDocumentAsync(one.Id) ?? throw new InvalidOperationException("测试语料不存在。");
            var source = new TextDocument(loaded.Id.ToString(), loaded.Name, loaded.Text);
            var search = ConfigureAdvancedSearch(new SearchOptions("node"));
            await LocateRowAsync(new(["node"], Lookup: new ResearchConcordanceQuery(search), Sources: new[] { source }));
            if (_allRows.Count != 2 || _advancedUseList.IsChecked != true || _advancedUseContext.IsChecked != true || _advancedUseMetadata.IsChecked == true)
                throw new InvalidOperationException("全部 KWIC 联动没有恢复高级检索参数。");
            _contextSize.Value = 1; await RunAnalysisAsync();
            if (_allRows.Count != 2 || _allRows.Any(row => row.Lookup?.Search.Advanced?.ContextConditions.Count != 1))
                throw new InvalidOperationException("联动后重检丢失了上下文约束。");
            await LocateRowAsync(_allRows[0]);
            if (_locatorMatches.Count != 2) throw new InvalidOperationException("原文多命中没有保留高级检索条件。");
            await SearchCorpusFromLocatorAsync();
            var fixtureHits = _allRows.Where(row => fixtureIds.Contains(long.Parse(row.DocumentId!))).ToArray();
            if (fixtureHits.Length != 4 || _advancedUseList.IsChecked != true || _advancedUseContext.IsChecked != true)
                throw new InvalidOperationException("原文全语料检索没有保留查询列表和上下文条件。");
            checks.Add(new { route = "advanced_query_linked_reader_constraints", success = true });
        }
        finally
        {
            foreach (var id in fixtureIds) await _repository.DeleteDocumentAsync(id);
            _selectedDocuments.Clear(); _selectedDocuments.UnionWith(previousSelection);
            await RefreshCatalogAsync();
        }
    }
}
