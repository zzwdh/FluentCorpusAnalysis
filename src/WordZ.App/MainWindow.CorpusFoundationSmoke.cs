using WordZ.Core.Analysis;
using WordZ.Core.IO;
using WordZ.Core.Storage;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunCorpusFoundationSmokeAsync(List<object> checks)
    {
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        var previousProfile = _lexicalPreferences; var previousSelection = _selectedDocuments.ToArray();
        var ids = new List<long>(); long referenceId = 0, metadataId = 0;
        try
        {
            SaveLexicalPreferences(new());
            var one = await _repository.ImportDocumentAsync("foundation-one.txt", "fox fox red"); ids.Add(one.Id);
            var two = await _repository.ImportDocumentAsync("foundation-two.txt", "fox blue"); ids.Add(two.Id);
            await _repository.SetDocumentMetadataAsync(new[] { one.Id }, new Dictionary<string, string?> { ["author"] = "Alpha", ["year"] = "2026", ["genre"] = "science" });
            await _repository.SetDocumentMetadataAsync(new[] { two.Id }, new Dictionary<string, string?> { ["author"] = "Beta", ["year"] = "2000", ["genre"] = "fiction" });
            var reference = await _repository.SaveReferenceFrequencyProfileAsync("Foundation reference", ReferenceFrequencyImporter.Parse("word,freq\nfox,1\nhare,4", 50)); referenceId = reference.Id;
            var scope = await _repository.SaveMetadataSubcorpusAsync("Foundation recent Alpha", new(new CorpusMetadataCondition[] { new("author", MetadataOperator.Equals, "Alpha"), new("year", MetadataOperator.GreaterOrEqual, "2020") })); metadataId = scope.Id;
            await RefreshCatalogAsync(); _selectedDocuments.Clear(); _selectedDocuments.UnionWith(new[] { one.Id, two.Id });
            await NavigateAsync("compare");
            _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(s => s.Key == "selected");
            _referenceScope.SelectedItem = ((IEnumerable<ScopeChoice>)_referenceScope.ItemsSource).First(s => s.Key == "ref:" + reference.Id);
            _itemSource.SelectedItem = ResearchItemSource.Word; _query.Text = ""; _useStopwords.IsChecked = false; _effectThreshold.Value = 0; _pThreshold.SelectedItem = 1d;
            _keywordDirection.SelectedItem = WordZ.Core.Statistics.KeywordDirection.Both;
            _likelihoodMeasure.SelectedItem = WordZ.Core.Statistics.LikelihoodMeasure.LogLikelihood4;
            await RunAnalysisAsync();
            Require(!(_notice.IsOpen && _notice.Severity == Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error), _notice.Message ?? "参照词表分析出错");
            var fox = _allRows.Single(r => (string)r.Values[0]! == "fox");
            Require((long)fox.Values[1]! == 3 && (long)fox.Values[2]! == 1 && fox.Values[6] is null && fox.Values[8] is null && fox.Values[10] is null, "参照词频或未知覆盖数错误");
            var hare = _allRows.Single(r => (string)r.Values[0]! == "hare"); Require(hare.LinkUnavailableReason is not null, "词频表独有词错误提供了原文链接");
            await LocateRowAsync(hare); Require(_route == "compare", "无原文词频项错误进入阅读页");
            checks.Add(new { route = "foundation_16_reference_list_without_body_or_invented_ranges", success = true });

            await NavigateAsync("frequency"); _minFrequency.Value = 1; _minRange.Value = 1; _useStopwords.IsChecked = false;
            _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(s => s.Key == "meta:" + scope.Id);
            await RunAnalysisAsync();
            Require(_corpusOverview?.DocumentCount == 1 && (long)_allRows.Single(r => (string)r.Values[1]! == "fox").Values[2]! == 2, "元数据子语料没有进入分析范围");
            await NavigateAsync("library");
            _libraryScope!.SelectedItem = ((IEnumerable<ScopeChoice>)_libraryScope.ItemsSource).First(s => s.Key == "meta:" + scope.Id); await PopulateLibraryAsync();
            Require(_libraryVisibleCount == 1 && LibraryScopeTitle(_libraryScope.SelectedItem as ScopeChoice) == "Foundation recent Alpha", "元数据子语料库视图或名称错误");
            checks.Add(new { route = "foundation_17_metadata_scope_analysis_and_library", success = true });

            var tagged = await _repository.ImportDocumentAsync("foundation-tagged.txt", "runs/VB ran/VBD dogs/NNS dog/NN"); ids.Add(tagged.Id); await RefreshCatalogAsync();
            SaveLexicalPreferences(new() { ReadPosTags = true, Grouping = LexicalGrouping.Headword, Headwords = new() { ["runs"] = "run", ["ran"] = "run", ["dogs"] = "dog" } });
            _selectedDocuments.Clear(); _selectedDocuments.Add(tagged.Id);
            await NavigateAsync("frequency"); _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(s => s.Key == "selected"); _minFrequency.Value = 1; _minRange.Value = 1; _useStopwords.IsChecked = false;
            await RunAnalysisAsync();
            var run = _allRows.Single(r => (string)r.Values[1]! == "run"); Require((long)run.Values[2]! == 2 && run.Detail?.Rows.Count == 2, "词头或成员词形表缺失");
            await LocateRowAsync(run.Detail!.Rows.Single(r => (string)r.Values[0]! == "runs"));
            Require(_allRows.Count == 1 && (string)_allRows[0].Values[2]! == "runs", "成员词形未准确回到原文表面词");
            SaveLexicalPreferences(new() { ReadPosTags = true, Grouping = LexicalGrouping.Pos });
            await NavigateAsync("frequency"); _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(s => s.Key == "selected"); await RunAnalysisAsync();
            Require(_allRows.Any(r => (string)r.Values[1]! == "vbd") && _allRows.All(r => (string)r.Values[1]! != "ran"), "POS 聚合未使用已有标注");
            checks.Add(new { route = "foundation_19_headword_members_pos_and_source_positions", success = true });

            SaveLexicalPreferences(new() { WordLists = new() { new() { Name = "allow A", Allow = true, Words = new[] { "fox", "blue" } }, new() { Name = "allow B", Allow = true, Words = new[] { "fox" } }, new() { Name = "stop", Allow = false, Words = new[] { "red" } } }, AllowlistMode = WordListCombination.All });
            _selectedDocuments.Clear(); _selectedDocuments.UnionWith(new[] { one.Id, two.Id });
            await NavigateAsync("frequency"); _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(s => s.Key == "selected"); _useStopwords.IsChecked = true; await RunAnalysisAsync();
            Require(_allRows.Count == 1 && (string)_allRows[0].Values[1]! == "fox" && _corpusOverview?.Tokens == 5, "组合词表改变了原始分母或交集未生效");
            checks.Add(new { route = "foundation_20_combined_word_lists_and_denominator", success = true });

            var tokenDoc = await _repository.ImportDocumentAsync("foundation-token-rule.txt", "blue-fox red 123"); ids.Add(tokenDoc.Id); await RefreshCatalogAsync();
            SaveLexicalPreferences(new() { TokenPattern = @"[\p{L}\p{N}-]+", ChineseWords = new[] { "数据语料标注系统" } });
            LoadLexicalPreferences(); Require(_lexicalPreferences.TokenPattern.Contains("-"), "分词规则未保存");
            _selectedDocuments.Clear(); _selectedDocuments.Add(tokenDoc.Id);
            await NavigateAsync("frequency"); _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(s => s.Key == "selected"); _useStopwords.IsChecked = false; await RunAnalysisAsync();
            Require(_corpusOverview?.Tokens == 3 && _allRows.Any(r => (string)r.Values[1]! == "blue-fox"), "自定义分词规则未进入实际分析");
            checks.Add(new { route = "foundation_22_saved_token_and_chinese_rules", success = true });
            await RebuildCorpusIndexAsync(); var before = _tokenIndex!.GetStatus(); await RunAnalysisAsync(); var after = _tokenIndex.GetStatus();
            Require(before.Documents == _documents.Count && before.Tokens > 0 && after.Hits > before.Hits, "持久索引未覆盖语料或重复分析未复用");
            var reopened = new SqliteAnalysisTokenCache(_tokenIndex.DatabasePath);
            Require(reopened.TryRead(new(tokenDoc.Id.ToString(), tokenDoc.Name, "blue-fox red 123"), TextAnalysisService.TokenIndexFingerprint(CreateConfiguredTokenizationOptions(false, false, false)))?.Count == 3, "索引重启后无法复用");
            checks.Add(new { route = "foundation_18_persistent_positions_rebuild_and_warm_reuse", success = true });
        }
        finally
        {
            foreach (var id in ids) await _repository.DeleteDocumentAsync(id);
            if (referenceId != 0) await _repository.DeleteReferenceFrequencyProfileAsync(referenceId);
            if (metadataId != 0) await _repository.DeleteMetadataSubcorpusAsync(metadataId);
            SaveLexicalPreferences(previousProfile); _selectedDocuments.Clear(); _selectedDocuments.UnionWith(previousSelection); await RefreshCatalogAsync();
        }
    }
}
