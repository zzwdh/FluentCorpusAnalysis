using System.Xml.Linq;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;
using WordZ.Core.IO;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunResearchSmokeAsync(List<object> checks, string output)
    {
        static void Require(bool value, string error) { if (!value) throw new InvalidOperationException(error); }
        var a = await _repository.CreateSetAsync("Research smoke A");
        var b = await _repository.CreateSetAsync("Research smoke B");
        foreach (var (name, text, target) in new[]
        {
            ("research-a1.txt", "we see red fox today. we see blue fox today. we see red fox today.", true),
            ("research-a2.txt", "we see red fox today. rare alpha alpha.", true),
            ("research-b1.txt", "we see green fox today. common common common beta.", false),
            ("research-b2.txt", "fox green green beta common.", false)
        })
        {
            var doc = await _repository.ImportDocumentAsync(name, text);
            await _repository.SetDocumentMembershipAsync(doc.Id, target ? a.Id : b.Id, true);
        }
        await RefreshCatalogAsync();
        async Task Analyze(string route, Action? configure = null)
        {
            await NavigateAsync(route);
            _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(s => s.Key == "set:" + a.Id);
            _referenceScope.SelectedItem = ((IEnumerable<ScopeChoice>)_referenceScope.ItemsSource).First(s => s.Key == "set:" + b.Id);
            _query.Text = "fox"; _useStopwords.IsChecked = false; _n.Value = 3;
            _minFrequency.Value = 1; _minRange.Value = 1; _rangeUnit.SelectedIndex = 0;
            _normalization.SelectedItem = 10000d; _pThreshold.SelectedItem = 1d; _effectThreshold.Value = 0;
            configure?.Invoke();
            await RunAnalysisAsync();
            Require(!(_notice.IsOpen && _notice.Severity == Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error), _notice.Message ?? "分析出错");
            Require(_lastCompletedCalculation is not null, route + " 未生成结果");
        }
        await Analyze("frequency");
        var fox = _allRows.Single(r => (string)r.Values[1]! == "fox");
        Require((long)fox.Values[2]! == 4 && (long)fox.Values[4]! == 4 && (int)fox.Values[6]! == 2, "句/文件 Range 混淆");
        _minRange.Value = 4; await RunAnalysisAsync(); Require(_allRows.Count == 0, "文件 Min Range 未生效");
        _rangeUnit.SelectedIndex = 1; await RunAnalysisAsync(); Require(_allRows.Any(r => (string)r.Values[1]! == "fox"), "句 Min Range 未生效");
        checks.Add(new { route = "research_7_8_file_sentence_range_numeric_filters", success = true });
        foreach (var source in Enum.GetValues<ResearchItemSource>())
        {
            await Analyze("keyword", () => { _itemSource.SelectedItem = source; _keywordDirection.SelectedItem = KeywordDirection.Both; _openSlots.Text = source == ResearchItemSource.NGram ? "2" : ""; _leftWindow.Value = 2; _rightWindow.Value = 1; });
            Require(_allRows.Count > 0 && _columns.Count == 16, source + " 比较对象缺失");
            Require(_allRows.All(r => r.Lookup is not null && r.Sources is not null), source + " 联动上下文缺失");
            if (source == ResearchItemSource.Collocate) Require(_allRows.All(r => r.Lookup!.Collocate is not null && r.Lookup.Search.Query == "fox"), "搭配比较丢失节点");
        }
        await Analyze("keyword", () => { _itemSource.SelectedItem = ResearchItemSource.Word; _keywordDirection.SelectedItem = KeywordDirection.Negative; });
        Require(_allRows.Any(r => (string)r.Values[0]! == "common" && (long)r.Values[1]! == 0 && r.Sources!.All(d => d.Name.StartsWith("research-b"))), "负关键词未保留参照独有词或来源错误");
        _keywordDirection.SelectedItem = KeywordDirection.Positive; await RunAnalysisAsync(); Require(_allRows.All(r => (string)r.Values[15]! == "+ A"), "正关键词方向过滤失效");
        _keywordDirection.SelectedItem = KeywordDirection.Both;
        foreach (var method in Enum.GetValues<LikelihoodMeasure>())
        {
            _likelihoodMeasure.SelectedItem = method; _bonferroni.IsChecked = true; await RunAnalysisAsync();
            Require(_columns[11].Name == method.ToString(), "统计方法未切换");
            Require(_allRows.All(r => r.Values[12] is not double raw || r.Values[13] is double adjusted && adjusted >= raw && adjusted <= 1), "校正 p 无效");
        }
        foreach (var effect in Enum.GetValues<EffectMeasure>())
        {
            _effectMeasure.SelectedItem = effect; await RunAnalysisAsync(); Require(_columns[14].Name == effect.ToString(), "效应量未切换");
        }
        _pThreshold.SelectedItem = .05; await RunAnalysisAsync(); Require(_allRows.All(r => r.Values[13] is double p && p <= .05), "p 门槛失效");
        _pThreshold.SelectedItem = 1d; _effectMeasure.SelectedItem = EffectMeasure.LogRatio; _effectThreshold.Value = 2; await RunAnalysisAsync();
        Require(_allRows.All(r => r.Values[14] is double e && Math.Abs(e) >= 2), "效应量门槛失效");
        checks.Add(new { route = "research_9_12_sources_directions_methods_effects_thresholds", success = true });
        await Analyze("collocate", () => { _leftWindow.Value = 2; _rightWindow.Value = 1; });
        Require(_allRows.Count > 0 && _allRows.All(r => (long)r.Values[1]! == (long)r.Values[2]! + (long)r.Values[3]!), "Freq LR 不等于 L+R");
        checks.Add(new { route = "research_13_directional_collocation", success = true });
        await Analyze("ngram", () => _openSlots.Text = "2");
        var pattern = _allRows.Single(r => (string)r.Values[0]! == "see * fox");
        Require((long)pattern.Values[1]! == 4 && (int)pattern.Values[4]! == 2 && (long)pattern.Values[5]! == 2 && Math.Abs((double)pattern.Values[6]! - .5) < 1e-12 && pattern.Detail?.Rows.Count == 2, "开放槽或变体/TTR缺失");
        Require(Math.Abs((double)pattern.Values[7]! - .8112781244591328) < 1e-12, "槽位 entropy 错误");
        checks.Add(new { route = "research_14_slots_variants_ttr_entropy", success = true });
        foreach (var position in Enum.GetValues<ClusterNodePosition>())
        {
            await Analyze("cluster", () => { _n.Value = 2; _nodePosition.SelectedItem = position; });
            Require(_allRows.Count > 0, position + " 词串为空");
            Require(_allRows.All(r => position switch
            {
                ClusterNodePosition.Left => ((string)r.Values[0]!).StartsWith("fox "),
                ClusterNodePosition.Right => ((string)r.Values[0]!).EndsWith(" fox"),
                ClusterNodePosition.EitherEdge => ((string)r.Values[0]!).StartsWith("fox ") || ((string)r.Values[0]!).EndsWith(" fox"),
                _ => true
            }), position + " 节点位置错误");
        }
        checks.Add(new { route = "research_15_cluster_node_positions", success = true });
        await Analyze("plot", () => _plotQueries.Text = "red\nblue");
        Require(_plotDocuments.Count == 2 && _plotDocuments.All(p => p.Layers?.Count == 3), "Plot叠加查询缺失");
        _plotBinCount.Value = 5; _plotEqualLength.IsChecked = false; _plotSort.SelectedIndex = 3;
        foreach (var style in new[] { 0, 1, 2 }) { _plotStyle.SelectedIndex = style; Require(_plotContent.Children.Count > 2, "Plot显示模式无内容"); }
        var svg = BuildPlotSvg(); Require(XDocument.Parse(svg).Root!.Name.LocalName == "svg", "SVG导出无效");
        await File.WriteAllTextAsync(Path.Combine(output, "research-plot.svg"), svg);
        var table = PlotTable(); Require(table.Rows.Count == 6, "Plot统计表行缺失");
        await TabularExporter.ExportCsvAsync(Path.Combine(output, "research-plot.csv"), table.Columns.Select(c => c.Name).ToArray(), table.Rows.Select(r => r.Values).ToArray());
        checks.Add(new { route = "research_6_plot_overlays_dispersion_styles_export", success = true });
    }
}
