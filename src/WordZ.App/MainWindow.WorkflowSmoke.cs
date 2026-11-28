using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using WordZ.Core.Analysis;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunWorkflowResearchSmokeAsync(List<object> checks)
    {
        var fixtureIds = new List<long>();
        try
        {
            var texts = new[] { "b a node z x. blue node red.", "a a node y z. red remote candidate.", "a a node y a. blue node green." };
            var sources = new List<TextDocument>();
            for (var index = 0; index < texts.Length; index++)
            {
                var imported = await _repository.ImportDocumentAsync($"workflow-{index + 1}.txt", texts[index]);
                fixtureIds.Add(imported.Id); sources.Add(new(imported.Id.ToString(), imported.Name, texts[index]));
            }
            var longText = "😀 needle 🧪 needle.\n";
            longText += new string('x', 49_999 - longText.Length) + "😀 needle tail.\n" + new string('y', 55_000) + " last needle.";
            var longDocument = await _repository.ImportDocumentAsync("workflow-long-unicode.txt", longText);
            fixtureIds.Add(longDocument.Id);
            await RefreshCatalogAsync();
            await NavigateAsync("frequency"); _lastAnalysisDocuments = sources; _lastTokenization = new();

            await LocateRowAsync(new([1, "node", 5L], LocatePhrase: "node", Sources: sources));
            if (_route != "kwic" || _allRows.Count != 5 || _allRows.Any(row => (string)row.Values[2]! != "node"))
                throw new InvalidOperationException("词表联动没有列出所有 KWIC 命中。");
            if ((_targetScope.SelectedItem as ScopeChoice)?.Key != LinkedKwicScope || _linkedKwicDocuments?.Count != 3)
                throw new InvalidOperationException("联动语料范围没有保留。");
            if (_contextUnit.SelectedItem is not ContextUnit.Words)
                throw new InvalidOperationException("KWIC 的默认语境单位应为词。");
            _contextSize.Value = 1;
            await RunAnalysisAsync();
            if (_allRows.Count != 5 || _lastAnalysisDocuments.Count != 3 || _allRows.Any(row => row.Lookup?.SequenceTokens?.SingleOrDefault() != "node"))
                throw new InvalidOperationException("语境长度重检丢失了联动条件或来源。");
            var wordContext = (string)_allRows[0].Values[1]!;
            _contextSize.Value = 1; _contextUnit.SelectedItem = ContextUnit.Characters; await RunAnalysisAsync();
            if ((string)_allRows[0].Values[1]! == wordContext || ((string)_allRows[0].Values[1]!).Length > 2)
                throw new InvalidOperationException("词数和字符语境单位没有生效。");
            checks.Add(new { route = "workflow_all_kwic_and_context", success = true, hits = _allRows.Count });

            // Restrict to the first node in each fixture: L1 ties, R1 ties for two
            // rows, and R2 must break that tie. This tests all three controls.
            _kwicRetained = _allRows.Where(row => row.Kwic?.LeftWords.FirstOrDefault() == "a").Select(KwicRowKey).ToHashSet(StringComparer.Ordinal);
            var sortKeys = new[] { "L1", "R1", "R2" };
            for (var index = 0; index < 3; index++) _kwicSortControls[index].SelectedItem =
                ((IEnumerable<ScopeChoice>)_kwicSortControls[index].ItemsSource).First(choice => choice.Key == sortKeys[index]);
            RefreshResultTable();
            if (_visibleRows.Count != 3 || _visibleRows[0].DocumentId != sources[2].Id || _visibleRows[1].DocumentId != sources[1].Id || _visibleRows[2].DocumentId != sources[0].Id)
                throw new InvalidOperationException("KWIC 三词位排序没有按 L1/R1/R2 的层级生效。");
            var patterns = BuildKwicPatternRows(_visibleRows, 1);
            if (patterns.Length != 2 || (int)patterns[0].Values[1]! != 2 || patterns.Sum(row => (int)row.Values[1]!) != 3)
                throw new InvalidOperationException("Keyword Pattern Frequency 分组计数不正确。");
            _kwicPatternFilter = (string)patterns[0].Values[0]!; RefreshResultTable();
            if (_visibleRows.Count != 2) throw new InvalidOperationException("模式筛选没有回到对应 KWIC 行。");
            await RestoreAllKwicRowsAsync();
            _resultList.SelectedItems.Add(_resultList.Items[0]);
            await KeepSelectedKwicRowsAsync();
            if (_visibleRows.Count != 1 || _allRows.Count != 5) throw new InvalidOperationException("保留行改变了原始命中集合。");
            await RestoreAllKwicRowsAsync();
            _resultList.SelectedItems.Add(_resultList.Items[0]);
            await ExcludeSelectedKwicRowsAsync();
            if (_visibleRows.Count != 4 || _allRows.Count != 5) throw new InvalidOperationException("剔除行没有只作用于当前结果视图。");
            await RestoreAllKwicRowsAsync();
            _kwicSampleSize!.Value = 3; _kwicSampleSeed!.Value = 20261031;
            await SampleKwicRowsAsync(); var firstSample = _kwicSample!.Order(StringComparer.Ordinal).ToArray();
            await SampleKwicRowsAsync();
            if (_visibleRows.Count != 3 || !firstSample.SequenceEqual(_kwicSample!.Order(StringComparer.Ordinal)))
                throw new InvalidOperationException("相同种子没有复现相同样本。");
            _resultList.SelectedItems.Add(_resultList.Items[0]); await ExcludeSelectedKwicRowsAsync();
            var excluded = _kwicExcluded.Single(); var beforeSessionCount = _visibleRows.Count;
            await NavigateAsync("frequency"); await NavigateAsync("kwic");
            if (_visibleRows.Count != beforeSessionCount || !_kwicExcluded.Contains(excluded) ||
                _kwicSample is null || !firstSample.SequenceEqual(_kwicSample.Order(StringComparer.Ordinal)) ||
                !_kwicSortKeys.SequenceEqual(sortKeys) || _linkedKwicDocuments?.Count != 3)
                throw new InvalidOperationException("KWIC 会话丢失了行策略、词位排序、样本或联动来源。");
            await RestoreAllKwicRowsAsync();
            if (_visibleRows.Count != 5) throw new InvalidOperationException("恢复全部没有还原全部 KWIC 行。");
            checks.Add(new { route = "workflow_sort_kpf_sample_row_session", success = true });

            await NavigateAsync("collocate"); _lastAnalysisDocuments = sources; _lastTokenization = new();
            var collocateLookup = new ResearchConcordanceQuery(new SearchOptions("node"), Collocate: "red", LeftWindow: 0, RightWindow: 1);
            await LocateRowAsync(new(["red", 1L], Lookup: collocateLookup, Sources: sources));
            if (_allRows.Count != 1 || _allRows[0].DocumentId != sources[0].Id || _allRows[0].Start != sources[0].Text.IndexOf("node red", StringComparison.Ordinal))
                throw new InvalidOperationException("搭配联动没有保留节点与候选窗口约束。");
            _contextUnit.SelectedItem = ContextUnit.Words; _contextSize.Value = 2; await RunAnalysisAsync();
            if (_allRows.Count != 1 || _allRows[0].Lookup?.Collocate != "red") throw new InvalidOperationException("搭配联动重检丢失组合约束。");
            await LocateRowAsync(_allRows[0]);
            if (_locatorMatches.Count != 1 || _locatorHitRun?.Text != "node") throw new InvalidOperationException("搭配 KWIC 没有定位到约束节点。");
            await SearchCorpusFromLocatorAsync();
            if (_allRows.Count != 1 || _allRows[0].Lookup?.Collocate != "red" || (_targetScope.SelectedItem as ScopeChoice)?.Key != "all")
                throw new InvalidOperationException("原文全语料检索丢失了搭配组合约束。");
            _contextSize.Value = 3; await RunAnalysisAsync();
            await NavigateAsync("frequency"); await NavigateAsync("kwic");
            if (_allRows.Count != 1 || ResolveKwicLookup(new SearchOptions("node")).Collocate != "red")
                throw new InvalidOperationException("全语料联动重检或会话丢失了组合约束。");
            checks.Add(new { route = "workflow_collocate_linkage", success = true });

            var emptySlotLookup = new ResearchConcordanceQuery(new SearchOptions(""), new string[] { "missingfixedword", "*", "absentfixedword" });
            await LocateRowAsync(new(["missingfixedword * absentfixedword"], Lookup: emptySlotLookup, Sources: sources));
            if (_allRows.Count != 0) throw new InvalidOperationException("空开放槽 fixture 意外命中。");
            await NavigateAsync("frequency"); await NavigateAsync("kwic");
            if (ResolveKwicLookup(new SearchOptions("missingfixedword * absentfixedword")).SequenceTokens?.Contains("*") != true)
                throw new InvalidOperationException("零结果会话丢失了开放槽检索条件。");
            checks.Add(new { route = "workflow_empty_query_persistence", success = true });

            // The first 50k page ends inside the second emoji's surrogate pair.
            // Rendering expands that boundary, and hit navigation still searches
            // the entire >100k-character document.
            var needleLookup = new ResearchConcordanceQuery(new SearchOptions("needle"));
            await OpenDocumentAsync(longDocument.Id.ToString(), 3, 6, needleLookup, new());
            if (_locatorMatches.Count != 4 || _locatorHitRun?.Text != "needle" || _locatorText?.TextHighlighters.Count != 0 || _locatorText.Blocks.Count != 1)
                throw new InvalidOperationException("全文阅读缺少全命中统计或字符高亮。");
            var firstRuns = ((Paragraph)_locatorText.Blocks[0]).Inlines.OfType<Run>().ToArray();
            if (firstRuns.Count(run => run.Text == "needle") != 2 || !string.Concat(firstRuns.Select(run => run.Text)).EndsWith("😀", StringComparison.Ordinal))
                throw new InvalidOperationException("全文页面没有高亮所有可见命中或截断了 Unicode 字符。");
            MoveLocatorHit(1); MoveLocatorHit(1);
            if (_locatorActiveMatch != 2 || _locatorExcerptStart == 0 || _locatorHitRun?.Text != "needle")
                throw new InvalidOperationException("命中导航没有跨越长文本片段。");
            MoveLocatorHit(-1);
            if (_locatorActiveMatch != 1) throw new InvalidOperationException("上一命中导航索引错误。");
            _locatorQuery!.Text = "last"; await SearchWholeDocumentAsync();
            if (_locatorMatches.Count != 1 || _locatorMatches[0].Start < 100_000 || _locatorHitRun?.Text != "last")
                throw new InvalidOperationException("原文搜索只检索了当前片段。");
            _locatorQuery.Text = "😀"; _locatorWholeWord!.IsChecked = false; await SearchWholeDocumentAsync();
            if (_locatorMatches.Count != 2 || _locatorMatches.Any(match => match.Length != 2) || _locatorHitRun?.Text != "😀")
                throw new InvalidOperationException("Unicode 全文命中的 UTF-16 定位错误。");
            checks.Add(new { route = "workflow_full_reader_unicode_navigation", success = true, characters = longText.Length });
            _locatorQuery.Text = "node"; _locatorWholeWord.IsChecked = true;
            await SearchCorpusFromLocatorAsync();
            if (_route != "kwic" || (_targetScope.SelectedItem as ScopeChoice)?.Key != "all" ||
                sources.Any(document => !_allRows.Any(row => row.DocumentId == document.Id)) || _allRows.Count < 5)
                throw new InvalidOperationException("原文阅读的全语料检索没有扩展到其他文本。");
            checks.Add(new { route = "workflow_reader_corpus_search", success = true });
        }
        finally
        {
            foreach (var id in fixtureIds) await _repository.DeleteDocumentAsync(id);
            await RefreshCatalogAsync();
        }
    }
}
