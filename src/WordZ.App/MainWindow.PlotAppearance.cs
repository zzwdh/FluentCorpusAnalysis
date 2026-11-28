using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Windows.UI.ViewManagement;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private void CommitPlotPreferences(PlotPreferences preferences)
    {
        _plotPreferences = preferences.Normalize();
        try { _plotPreferences.Save(_dataDirectory); _plotPreferencesSaveFailed = false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_plotPreferencesSaveFailed) Notify(L("图表样式保存失败。新样式在本次运行中有效。", "Could not save the chart style. The new style applies for this session."));
            _plotPreferencesSaveFailed = true;
        }
        RefreshPlot();
    }

    private void RefreshPlotAppearance()
    {
        if (_route == "plot" && _plotContent is not null && _plotPreferencesLoaded) RefreshPlot();
    }

    private Button BuildPlotStyleButton()
    {
        var content = new StackPanel { Spacing = 16, Width = 390 };
        content.Children.Add(new TextBlock { Text = L("图表样式", "Chart style"), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var hint = StudioThemedText(L("更改立即预览并自动保存，切换页面后保留。", "Changes preview immediately and stay saved when switching pages."), "TextFillColorSecondaryBrush");
        hint.TextWrapping = TextWrapping.Wrap; content.Children.Add(hint);

        ComboBox Choice(string title, string[] items, int selected, Action<int> changed, string automationId)
        {
            var box = new ComboBox { ItemsSource = items, SelectedIndex = selected, MinWidth = 210 };
            AutomationProperties.SetAutomationId(box, automationId); AutomationProperties.SetName(box, title);
            box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) changed(box.SelectedIndex); };
            content.Children.Add(Labeled(title, box)); return box;
        }
        void Numeric(string title, double value, double min, double max, Action<double> changed, string automationId)
        {
            var box = ResearchNumber(value, min, max, 150);
            AutomationProperties.SetAutomationId(box, automationId); AutomationProperties.SetName(box, title);
            box.ValueChanged += (_, _) => { if (double.IsFinite(box.Value) && box.Value >= min && box.Value <= max) changed(box.Value); };
            content.Children.Add(Labeled(title, box));
        }
        void Toggle(string title, bool value, Action<bool> changed, string automationId)
        {
            var toggle = new ToggleSwitch { Header = title, IsOn = value };
            AutomationProperties.SetAutomationId(toggle, automationId); AutomationProperties.SetName(toggle, title);
            toggle.Toggled += (_, _) => changed(toggle.IsOn); content.Children.Add(toggle);
        }

        Choice(L("图表配色", "Chart palette"), [L("主题适配", "Theme colors"), L("色觉友好", "Color vision friendly"), L("单色＋编号", "Monochrome + numbers")],
            _plotPreferences.Palette == "accessible" ? 1 : _plotPreferences.Palette == "monochrome" ? 2 : 0,
            i => CommitPlotPreferences(_plotPreferences with { Palette = i == 1 ? "accessible" : i == 2 ? "monochrome" : "default" }), "plot-palette");
        var contrastHint = StudioThemedText(L("高对比度模式优先使用系统前景色，并保留查询编号。", "Contrast mode prioritizes the system foreground and keeps query numbers."), "TextFillColorSecondaryBrush");
        contrastHint.TextWrapping = TextWrapping.Wrap; content.Children.Add(contrastHint);
        Choice(L("直方图尺度", "Histogram scale"), [L("独立：比较分布位置", "Independent: compare distribution"), L("统一：比较频次大小", "Shared: compare frequencies")],
            _plotPreferences.Scale == "shared" ? 1 : 0,
            i => CommitPlotPreferences(_plotPreferences with { Scale = i == 1 ? "shared" : "independent" }), "plot-scale");
        Choice(L("位置刻度", "Position units"), [L("相对位置（%）", "Relative position (%)"), L("Token 位置", "Token position")],
            _plotPreferences.PositionUnit == "token" ? 1 : 0,
            i => CommitPlotPreferences(_plotPreferences with { PositionUnit = i == 1 ? "token" : "percent" }), "plot-position-unit");
        Numeric(L("每行图高", "Plot height per query"), _plotPreferences.LayerHeight, 24, 96,
            value => CommitPlotPreferences(_plotPreferences with { LayerHeight = value }), "plot-layer-height");
        Numeric(L("数据线宽", "Data line width"), _plotPreferences.LineWidth, 1, 5,
            value => CommitPlotPreferences(_plotPreferences with { LineWidth = value }), "plot-line-width");
        Numeric(L("标签字号", "Label size"), _plotPreferences.LabelSize, 12, 22,
            value => CommitPlotPreferences(_plotPreferences with { LabelSize = value }), "plot-label-size");
        Toggle(L("显示图例", "Show legend"), _plotPreferences.ShowLegend,
            value => CommitPlotPreferences(_plotPreferences with { ShowLegend = value }), "plot-show-legend");
        Toggle(L("显示位置刻度", "Show position ticks"), _plotPreferences.ShowTicks,
            value => CommitPlotPreferences(_plotPreferences with { ShowTicks = value }), "plot-show-ticks");

        var actions = Horizontal();
        actions.Children.Add(ActionButton(L("显示全部查询", "Show all queries"), () =>
        {
            CommitPlotPreferences(_plotPreferences with { HiddenQueries = [] }); return Task.CompletedTask;
        }));
        var flyout = new Flyout();
        actions.Children.Add(ActionButton(L("恢复默认", "Restore defaults"), () =>
        {
            CommitPlotPreferences(new()); flyout.Hide(); ShowPlotResults(_plotDocuments); return Task.CompletedTask;
        }));
        content.Children.Add(actions); ConfigureAccessibility(content);
        flyout.Content = new ScrollViewer { Content = content, MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var button = new Button { Content = L("图表样式", "Chart style"), Flyout = flyout, VerticalAlignment = VerticalAlignment.Bottom };
        AutomationProperties.SetAutomationId(button, "plot-style-settings"); return button;
    }

    private Color PlotAxisColor()
    {
        if (ReadingHighContrast)
            return ReadingBrush("WordZTextBrush").Color;
        return HexColor(ReadingDark ? "#AEB8C3" : "#667078");
    }

    private Color PlotColor(int index)
    {
        if (ReadingHighContrast) return PlotAxisColor();
        if (_plotPreferences.Palette == "monochrome") return HexColor(ReadingDark ? "#E8EDF3" : "#2C3640");
        string[] colors = (_plotPreferences.Palette == "accessible", ReadingDark) switch
        {
            (true, true) => ["#56B4E9", "#FFB84D", "#40D5AD", "#F0A5DA", "#F0DF70"],
            (true, false) => ["#0072B2", "#A34D00", "#007B59", "#9F4B85", "#706000"],
            (false, true) => ["#56CBD2", "#FFA875", "#D6A3ED", "#86BBFF", "#C4DA75"],
            _ => ["#006F7B", "#AF451A", "#784496", "#2163A5", "#536B12"]
        };
        return HexColor(colors[(int)((uint)index % colors.Length)]);
    }

    private static Color HexColor(string hex) => ColorHelper.FromArgb(255, Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16));

    private void UpdatePlotSelectionOutline(ListViewItem container)
    {
        // A thicker outline remains visible around the plot's own background.
        container.BorderThickness = new Thickness(container.IsSelected ? 3 : 1);
        container.BorderBrush = ReadingBrush(container.IsSelected ? "WordZSelectionBorderBrush" : "WordZStrokeBrush");
    }

    private int PlotHoverBucket(PlotDocument plot, PlotLayer layer, double fraction)
    {
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        if (_plotStyle.SelectedIndex == 1)
        {
            var actualBins = PlotStats(plot, layer).Bins.Count;
            return Math.Min(Math.Max(0, actualBins - 1), (int)(fraction * actualBins));
        }
        var coordinates = plot.TokenStarts is { Count: > 0 } starts ? starts.Count : plot.Document.Text.Length;
        return (int)(fraction * coordinates);
    }

    private string BuildPlotHoverText(PlotDocument plot, PlotLayer layer, double fraction)
    {
        var stats = PlotStats(plot, layer);
        var bucket = PlotHoverBucket(plot, layer, fraction);
        if (_plotStyle.SelectedIndex == 1 && stats.Bins.Count > 0)
        {
            var bin = stats.Bins[bucket];
            var tokenBasis = stats.CoordinateBasis == PlotCoordinateBasis.Tokens;
            var start = tokenBasis ? bin.StartToken : bin.StartCharacter;
            var end = tokenBasis ? bin.StartToken + bin.TokenCount : bin.EndCharacter;
            return tokenBasis
                ? L("{0} · 查询 {1}\n分箱 {2}/{3} · Token 范围 [{4:N0}, {5:N0})\n频次 {6:N0} · 全文命中 {7:N0}", "{0} · query {1}\nBin {2}/{3} · Token range [{4:N0}, {5:N0})\nFrequency {6:N0} · total hits {7:N0}", plot.Document.Name, layer.Query, bucket + 1, stats.Bins.Count, start, end, bin.Frequency, stats.Frequency)
                : L("{0} · 查询 {1}\n分箱 {2}/{3} · 字符范围 [{4:N0}, {5:N0})\n频次 {6:N0} · 全文命中 {7:N0}", "{0} · query {1}\nBin {2}/{3} · Character range [{4:N0}, {5:N0})\nFrequency {6:N0} · total hits {7:N0}", plot.Document.Name, layer.Query, bucket + 1, stats.Bins.Count, start, end, bin.Frequency, stats.Frequency);
        }
        var coordinates = stats.CoordinateBasis == PlotCoordinateBasis.Tokens ? stats.TokenCount : plot.Document.Text.Length;
        var relative = coordinates > 0 ? bucket / (double)coordinates : 0;
        return stats.CoordinateBasis == PlotCoordinateBasis.Tokens
            ? L("{0} · 查询 {1}\n位置 {2:P1} · Token {3:N0}/{4:N0}\n全文命中 {5:N0} · 点击查看最近命中", "{0} · query {1}\nPosition {2:P1} · Token {3:N0}/{4:N0}\nTotal hits {5:N0} · click for nearest hit", plot.Document.Name, layer.Query, relative, bucket, coordinates, stats.Frequency)
            : L("{0} · 查询 {1}\n位置 {2:P1} · 字符 {3:N0}/{4:N0}\n全文命中 {5:N0} · 点击查看最近命中", "{0} · query {1}\nPosition {2:P1} · Character {3:N0}/{4:N0}\nTotal hits {5:N0} · click for nearest hit", plot.Document.Name, layer.Query, relative, bucket, coordinates, stats.Frequency);
    }

    private FrameworkElement BuildPlotTicks(GpuPlotSurface surface, int coordinates)
    {
        var ticks = new Canvas { Height = _plotPreferences.LabelSize + 14, HorizontalAlignment = HorizontalAlignment.Left };
        var labels = new TextBlock[5]; var marks = new Line[5];
        var color = new SolidColorBrush(PlotAxisColor());
        for (var i = 0; i < labels.Length; i++)
        {
            var position = i / 4d;
            labels[i] = UiText.Protect(new TextBlock { Text = _plotPreferences.PositionUnit == "token" ? (position * coordinates).ToString("N0") : position.ToString("P0"), Tag = "plot-styled-text",
                FontSize = Math.Max(12, _plotPreferences.LabelSize - 1), Width = 96, Foreground = color, TextAlignment = i == 0 ? TextAlignment.Left : i == 4 ? TextAlignment.Right : TextAlignment.Center });
            marks[i] = new Line { X1 = 0, X2 = 0, Y1 = 0, Y2 = 4, Stroke = color, StrokeThickness = ReadingHighContrast ? 2 : 1 };
            ticks.Children.Add(marks[i]); ticks.Children.Add(labels[i]); Canvas.SetTop(labels[i], 6);
        }
        void Layout()
        {
            ticks.Width = surface.PlotWidth; ticks.Margin = new Thickness(surface.PlotLeft, 0, 0, 0);
            for (var i = 0; i < labels.Length; i++)
            {
                var x = i * surface.PlotWidth / 4;
                Canvas.SetLeft(marks[i], x); Canvas.SetLeft(labels[i], x - (i == 0 ? 0 : i == 4 ? 96 : 48));
            }
        }
        surface.SizeChanged += (_, _) => Layout(); ticks.Loaded += (_, _) => Layout();
        return ticks;
    }

    private async Task OpenPlotMatchAsync(PlotLayer layer, TextMatch hit)
    {
        try
        {
            await OpenDocumentAsync(hit.DocumentId, hit.Start, hit.Length,
                new ResearchConcordanceQuery(layer.Search ?? new SearchOptions(layer.Query, (SearchMode)_searchMode.SelectedIndex,
                    _wholeWord.IsChecked == true, _caseSensitive.IsChecked == true)), _lastTokenization);
        }
        catch (Exception ex) { ShowError(ex); }
    }
}
