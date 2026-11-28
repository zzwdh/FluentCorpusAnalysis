using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private NumberBox _minFrequency = null!, _minRange = null!, _contextSize = null!, _effectThreshold = null!;
    private ComboBox _rangeUnit = null!, _contextUnit = null!, _itemSource = null!, _nodePosition = null!;
    private ComboBox _keywordDirection = null!, _likelihoodMeasure = null!, _effectMeasure = null!, _pThreshold = null!;
    private CheckBox _bonferroni = null!;
    private TextBox _openSlots = null!, _plotQueries = null!;

    private static NumberBox ResearchNumber(double value, double min, double max, double width = 100)
        => new() { Value = value, Minimum = min, Maximum = max, Width = width, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };

    private static ComboBox ResearchSelector<T>(T selected, double width = 165) where T : struct, Enum
        => new() { ItemsSource = Enum.GetValues<T>(), SelectedItem = selected, Width = width };

    private void BuildResearchControls(string route, Panel controls, Panel options)
    {
        _minFrequency = ResearchNumber(1, 1, int.MaxValue);
        _minRange = ResearchNumber(1, 0, int.MaxValue);
        _rangeUnit = new ComboBox { ItemsSource = new[] { "Documents", "Sentences" }, SelectedIndex = 0, Width = 100 };
        _contextSize = ResearchNumber(ResearchParameters.Default.ContextSize, 0, 10000);
        _contextUnit = ResearchSelector(ResearchParameters.Default.ContextUnit, 135);
        _itemSource = ResearchSelector(ResearchItemSource.Word, 135);
        _nodePosition = ResearchSelector(ClusterNodePosition.Anywhere, 145);
        _keywordDirection = ResearchSelector(KeywordDirection.Both, 135);
        _likelihoodMeasure = ResearchSelector(LikelihoodMeasure.LogLikelihood4, 190);
        _effectMeasure = ResearchSelector(EffectMeasure.LogRatio, 155);
        _effectThreshold = ResearchNumber(0, 0, 100000);
        _pThreshold = new ComboBox { ItemsSource = new[] { 1d, .05, .01, .001, .0001 }, SelectedItem = 1d, Width = 110 };
        _bonferroni = new CheckBox { Content = "Bonferroni Correction", IsChecked = false };
        _openSlots = new TextBox { Width = 180, PlaceholderText = L("如 2 或 2,4", "For example, 2 or 2,4") };
        _plotQueries = new TextBox { Width = 300, AcceptsReturn = true, Height = 90, PlaceholderText = L("每行一个叠加查询（最多 4 个）", "One overlay query per line (up to four)") };
        ToolTipService.SetToolTip(_openSlots, L("位置从 1 开始；最多两个开放槽，至少保留一个固定词。空白为普通 NGram。", "Positions start at 1. Use at most two Open Slots and keep at least one fixed word. Leave blank for ordinary NGram."));
        ToolTipService.SetToolTip(_rangeUnit, L("最小 Range 按所选单位筛选。NormRange（句）和 NormRange（文件）的分母分别为非空句子数和文本数。", "Min Range uses the selected unit. NormRange (sentences) and NormRange (documents) use nonempty sentences and documents as their respective denominators."));
        var filters = new StackPanel { Spacing = 10 };
        var statistics = new StackPanel { Spacing = 10 };
        if (route is "ngram" or "cluster")
        {
            _rangeUnit.Width = 112;
            controls.Children.Add(Labeled("Min Freq", _minFrequency));
            controls.Children.Add(Labeled("Min Range", _minRange));
            controls.Children.Add(Labeled("Range Unit", _rangeUnit));
            if (route == "cluster") controls.Children.Add(Labeled("Node Position", _nodePosition));
        }
        else if (route is not "kwic" and not "plot")
        {
            filters.Children.Add(Horizontal(Labeled("Min Freq", _minFrequency), Labeled(route is "compare" or "keyword" ? "Min Range (documents)" : "Min Range", _minRange)));
            if (route is not "compare" and not "keyword") filters.Children.Add(Labeled("Range Unit", _rangeUnit));
        }
        if (route == "kwic")
        {
            var sizeLabel = L("每侧语境长度", "Context Size per Side");
            var unitLabel = L("语境单位", "Context Unit");
            AutomationProperties.SetName(_contextSize, sizeLabel);
            AutomationProperties.SetName(_contextUnit, unitLabel);
            controls.Children.Add(Horizontal(Labeled(sizeLabel, _contextSize), Labeled(unitLabel, _contextUnit)));
        }
        if (route == "plot") filters.Children.Add(Labeled("Overlay Queries", _plotQueries));
        if (route == "ngram") filters.Children.Add(Labeled("Open Slots", _openSlots));
        if (route is "compare" or "keyword")
        {
            controls.Children.Insert(0, Labeled("Item Source", _itemSource));
            filters.Children.Add(Labeled("Direction", _keywordDirection));
            statistics.Children.Add(Labeled("Normalization Base", _normalization));
            statistics.Children.Add(Horizontal(Labeled("Statistic", _likelihoodMeasure), Labeled("Max p", _pThreshold)));
            statistics.Children.Add(_bonferroni);
            statistics.Children.Add(BuildEffectControls());
            var sequence = Horizontal(Labeled(SequenceLengthLabel, _n), Labeled("Node Position", _nodePosition), Labeled("Open Slots", _openSlots));
            var query = Horizontal(Labeled("Node Query", _query), Labeled("Search Mode", _searchMode));
            var window = Horizontal(Labeled("Left Window", _leftWindow), Labeled("Right Window", _rightWindow));
            filters.Children.Add(sequence); filters.Children.Add(query); filters.Children.Add(window); filters.Children.Add(_wholeWord);
            void SourceChanged()
            {
                var source = (ResearchItemSource)_itemSource.SelectedItem;
                sequence.Visibility = source is ResearchItemSource.NGram or ResearchItemSource.Cluster ? Visibility.Visible : Visibility.Collapsed;
                query.Visibility = source is ResearchItemSource.Cluster or ResearchItemSource.Collocate ? Visibility.Visible : Visibility.Collapsed;
                window.Visibility = source == ResearchItemSource.Collocate ? Visibility.Visible : Visibility.Collapsed;
                _nodePosition.Visibility = source == ResearchItemSource.Cluster ? Visibility.Visible : Visibility.Collapsed;
                _openSlots.Visibility = source == ResearchItemSource.NGram ? Visibility.Visible : Visibility.Collapsed;
            }
            _itemSource.SelectionChanged += (_, _) => SourceChanged(); SourceChanged();
        }
        if (route == "collocate")
        {
            _likelihoodMeasure.ItemsSource = new[] { LikelihoodMeasure.LogLikelihood4, LikelihoodMeasure.LogLikelihood2, LikelihoodMeasure.PearsonChiSquare };
            _likelihoodMeasure.SelectedItem = LikelihoodMeasure.LogLikelihood4; _effectMeasure.SelectedItem = EffectMeasure.LogDice;
            statistics.Children.Add(Horizontal(Labeled("Statistic", _likelihoodMeasure), Labeled("Max p", _pThreshold)));
            statistics.Children.Add(_bonferroni);
            statistics.Children.Add(BuildEffectControls());
        }
        if (filters.Children.Count > 0) options.Children.Add(AnalysisOptionGroup(L("范围与结果筛选", "Scope and result filters"), filters));
        if (statistics.Children.Count > 0) options.Children.Add(AnalysisOptionGroup(L("统计与阈值", "Statistics and thresholds"), statistics));
        AddAdvancedQueryControls(route, options);
        _referenceScope.SelectionChanged += (_, _) =>
        {
            if (_restoringAnalysis) return;
            if ((_referenceScope.SelectedItem as ScopeChoice)?.Key.StartsWith("ref:", StringComparison.Ordinal) == true)
            { _itemSource.SelectedItem = ResearchItemSource.Word; _minRange.Value = 0; }
        };
    }

    private FrameworkElement BuildEffectControls()
    {
        var panel = new StackPanel { Spacing = 4 };
        var label = StudioThemedText("", "TextFillColorSecondaryBrush"); label.FontSize = 12;
        void Update() => label.Text = (EffectMeasure)_effectMeasure.SelectedItem == EffectMeasure.LogRatio ? "Min |LogRatio| (0 = unrestricted)" : "Min Effect Size (0 = unrestricted)";
        Update(); _effectMeasure.SelectionChanged += (_, _) => Update();
        panel.Children.Add(label); panel.Children.Add(_effectThreshold);
        return Horizontal(Labeled("Effect Size", _effectMeasure), panel);
    }

    private ResearchParameters CaptureResearchParameters() => new(
        SnapshotResearchInteger(_minFrequency), SnapshotResearchInteger(_minRange), _rangeUnit.SelectedIndex == 1,
        SnapshotResearchInteger(_contextSize), (ContextUnit)_contextUnit.SelectedItem,
        (ResearchItemSource)_itemSource.SelectedItem, (ClusterNodePosition)_nodePosition.SelectedItem,
        _openSlots.Text, (KeywordDirection)_keywordDirection.SelectedItem, (LikelihoodMeasure)_likelihoodMeasure.SelectedItem,
        (EffectMeasure)_effectMeasure.SelectedItem, _effectThreshold.Value, (double)_pThreshold.SelectedItem,
        _bonferroni.IsChecked == true, _plotQueries.Text);

    private static int SnapshotResearchInteger(NumberBox box) => double.IsFinite(box.Value) && box.Value >= 0 && box.Value <= int.MaxValue ? (int)box.Value : 0;

    private void RestoreResearchParameters(ResearchParameters p)
    {
        _minFrequency.Value = p.MinFrequency; _minRange.Value = p.MinRange; _rangeUnit.SelectedIndex = p.SentenceRange ? 1 : 0;
        _contextSize.Value = p.ContextSize; _contextUnit.SelectedItem = p.ContextUnit; _itemSource.SelectedItem = p.Source;
        _nodePosition.SelectedItem = p.NodePosition; _openSlots.Text = p.OpenSlots; _keywordDirection.SelectedItem = p.Direction;
        _likelihoodMeasure.SelectedItem = p.Likelihood; _effectMeasure.SelectedItem = p.Effect; _effectThreshold.Value = p.EffectThreshold;
        _pThreshold.SelectedItem = p.PThreshold; _bonferroni.IsChecked = p.Bonferroni; _plotQueries.Text = p.PlotQueries;
    }

    private int[] ReadOpenSlots(string text, int n) => _analysisCalculator.ReadOpenSlots(text, n);

    private IEnumerable<Control> ResearchControls => new Control[] { _minFrequency, _minRange, _rangeUnit, _contextSize, _contextUnit,
        _itemSource, _nodePosition, _keywordDirection, _likelihoodMeasure, _effectMeasure, _effectThreshold, _pThreshold, _bonferroni, _openSlots, _plotQueries };
}
