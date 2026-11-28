using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Controls.Primitives;
using WordZ.Core.Analysis;
using WordZ.Core.Statistics;
using Windows.Storage.Pickers;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private static readonly string[] PlotColors = ["#177E89", "#CF5C36", "#8C52A2", "#3977C3", "#748C34"];
    private IReadOnlyList<PlotDocument> _plotDocuments = [];
    private IReadOnlyList<PlotDocument> _orderedPlots = [];
    private ComboBox _plotStyle = null!, _plotSort = null!;
    private CheckBox _plotEqualLength = null!;
    private NumberBox _plotBinCount = null!;
    private Grid _plotContent = null!;
    private readonly Dictionary<(string, string, int), ResearchPlotStatistics> _plotStatistics = new();
    private PlotPreferences _plotPreferences = new();
    private bool _plotPreferencesLoaded, _plotPreferencesSaveFailed;
    private long? _plotSharedPeak;
    private static DataTemplate? _plotRowTemplate;

    private static DataTemplate PlotRowTemplate => _plotRowTemplate ??= (DataTemplate)XamlReader.Load(
        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ContentControl HorizontalAlignment='Stretch' HorizontalContentAlignment='Stretch' VerticalContentAlignment='Stretch' IsTabStop='False'/></DataTemplate>");

    private void ShowPlotResults(IReadOnlyList<PlotDocument> plots)
    {
        if (!_plotPreferencesLoaded) { _plotPreferences = PlotPreferences.Load(_dataDirectory); _plotPreferencesLoaded = true; }
        _motion.StopWithin(_resultHost);
        _resultHost.Children.Clear(); _plotDocuments = plots; _plotStatistics.Clear();
        var root = new Grid { RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _plotStyle = new ComboBox { ItemsSource = new[] { "Barcode Plot", "Binned Histogram", "Statistics Table" }, SelectedIndex = _plotPreferences.Display, Width = 160 };
        _plotSort = new ComboBox { ItemsSource = new[] { "Document Name", "Hit Frequency", "Normalized Frequency", "Juilland D", "Range (bins)", "SD", "Normalized SD" }, SelectedIndex = _plotPreferences.Sort, Width = 170 };
        _plotEqualLength = new CheckBox { Content = "Equal Document Length", IsChecked = _plotPreferences.EqualLength, VerticalAlignment = VerticalAlignment.Bottom };
        _plotBinCount = ResearchNumber(_plotPreferences.Bins, 2, 100);
        var export = new MenuFlyout();
        export.Items.Add(StudioMenuItem(L("图形 · SVG", "Graphic · SVG"), ExportPlotSvgAsync));
        export.Items.Add(StudioMenuItem(L("统计表 · CSV", "Statistics Table · CSV"), () => ExportPlotTableAsync(false)));
        export.Items.Add(StudioMenuItem(L("统计表 · Excel", "Statistics Table · Excel"), () => ExportPlotTableAsync(true)));
        var toolbar = Horizontal(Labeled(L("显示", "Display"), _plotStyle), Labeled(L("排序", "Sort"), _plotSort), Labeled("Bins", _plotBinCount), _plotEqualLength,
            BuildPlotStyleButton(),
            new DropDownButton { Content = L("导出", "Export"), Flyout = export, VerticalAlignment = VerticalAlignment.Bottom });
        Put(root, toolbar, 0);
        _plotContent = new Grid { RowSpacing = 14, Padding = new Thickness(12) };
        _plotContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _plotContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _plotContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Put(root, StudioSurface(_plotContent, new Thickness(0)), 1);
        _resultHost.Children.Add(root);
        void SaveView() => CommitPlotPreferences(_plotPreferences with { Display = _plotStyle.SelectedIndex, Sort = _plotSort.SelectedIndex,
            Bins = PlotBins, EqualLength = _plotEqualLength.IsChecked == true });
        _plotStyle.SelectionChanged += (_, _) => SaveView(); _plotSort.SelectionChanged += (_, _) => SaveView();
        _plotEqualLength.Checked += (_, _) => SaveView(); _plotEqualLength.Unchecked += (_, _) => SaveView();
        _plotBinCount.ValueChanged += (_, _) => { if (double.IsFinite(_plotBinCount.Value) && _plotBinCount.Value == Math.Truncate(_plotBinCount.Value) && _plotBinCount.Value is >= 2 and <= 100) SaveView(); };
        ConfigureAccessibility(root);
        RefreshPlot();
        // Keep restored pages still until their parent is ready to enter.
        if (_resultHost.IsLoaded && _body.Visibility == Visibility.Visible && _auxiliaryKind is null)
            PlayContentMotion(root);
    }

    private int PlotBins => double.IsFinite(_plotBinCount.Value) ? Math.Clamp((int)_plotBinCount.Value, 2, 100) : 10;
    private ResearchPlotStatistics PlotStats(PlotDocument plot, PlotLayer layer)
    {
        var key = (plot.Document.Id, layer.Query, PlotBins);
        if (!_plotStatistics.TryGetValue(key, out var stats))
        {
            stats = ResearchPlot.AnalyzeTokenStarts(plot.Document, plot.TokenStarts ?? [], layer.Matches, PlotBins, tokenEnds: plot.TokenEnds);
            _plotStatistics[key] = stats;
        }
        return stats;
    }

    private static IReadOnlyList<PlotLayer> LayersOf(PlotDocument plot) => plot.Layers ?? new PlotLayer[] { new(L("检索", "Search"), plot.Matches) };

    private void RefreshPlot()
    {
        if (_plotContent is null || _route != "plot") return;
        _plotContent.Children.Clear();
        var layers = _plotDocuments.SelectMany(LayersOf).Select(l => l.Query).Distinct().ToArray();
        if (layers.Length > 0 && layers.All(q => _plotPreferences.HiddenQueries.Contains(q, StringComparer.Ordinal)))
            _plotPreferences = _plotPreferences with { HiddenQueries = _plotPreferences.HiddenQueries.Except(layers, StringComparer.Ordinal).ToArray() };
        var legend = Horizontal();
        for (var i = 0; i < layers.Length; i++)
        {
            var query = layers[i];
            var visible = !_plotPreferences.HiddenQueries.Contains(query, StringComparer.Ordinal);
            var label = UiText.Protect(new TextBlock { Text = visible ? $"{i + 1} · {query}" : L("{0} · {1}（隐藏）", "{0} · {1} (hidden)", i + 1, query), Tag = "plot-styled-text", FontSize = _plotPreferences.LabelSize, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var pill = new ToggleButton { Content = label, IsChecked = !_plotPreferences.HiddenQueries.Contains(query, StringComparer.Ordinal), Padding = new Thickness(10, 6, 10, 6),
                BorderThickness = new Thickness(2), BorderBrush = PlotBrush(i) };
            foreach (var state in new[] { "", "PointerOver", "Pressed", "Checked", "CheckedPointerOver", "CheckedPressed" })
            {
                var selected = state.StartsWith("Checked", StringComparison.Ordinal);
                pill.Resources["ToggleButtonBackground" + state] = ReadingBrush(selected ? "WordZSelectedBrush" : "WordZSurfaceBrush");
                pill.Resources["ToggleButtonForeground" + state] = ReadingBrush(selected ? "WordZSelectedTextBrush" : "WordZTextBrush");
                pill.Resources["ToggleButtonBorderBrush" + state] = ReadingHighContrast && selected ? ReadingBrush("WordZSelectedTextBrush") : PlotBrush(i);
            }
            AutomationProperties.SetAutomationId(pill, "plot-query-" + (i + 1));
            AutomationProperties.SetName(pill, L("查询 {0}：{1}，切换显示", "Query {0}: {1}, toggle visibility", i + 1, query));
            ToolTipService.SetToolTip(pill, L("点击隐藏或显示；至少保留一个查询。", "Toggle visibility; at least one query stays visible."));
            var restoring = false;
            void ToggleQuery(object sender, RoutedEventArgs args)
            {
                if (restoring) return;
                var hidden = _plotPreferences.HiddenQueries.ToHashSet(StringComparer.Ordinal);
                if (pill.IsChecked == true) hidden.Remove(query); else hidden.Add(query);
                if (layers.All(hidden.Contains)) { restoring = true; pill.IsChecked = true; restoring = false; return; }
                CommitPlotPreferences(_plotPreferences with { HiddenQueries = hidden.ToArray() });
            }
            pill.Checked += ToggleQuery; pill.Unchecked += ToggleQuery;
            legend.Children.Add(pill);
        }
        if (!_plotPreferences.ShowLegend) legend.Visibility = Visibility.Collapsed;
        Put(_plotContent, legend, 0);
        var note = StudioThemedText(_plotStyle.SelectedIndex == 1
            ? (_plotPreferences.Scale == "shared"
                ? L("统一尺度为所有可见查询使用同一频次上限，可按柱高比较。", "A shared scale uses one frequency maximum for all visible queries so you can compare bar heights.")
                : L("独立尺度按各行的峰值缩放，用于比较命中的分布位置。", "Independent scales use each row’s peak to compare where hits occur."))
            : L("横轴为文本位置 · 点击图形或按 Enter 查看原文 · 图例编号对应各查询行", "The horizontal axis shows document position · click a plot or press Enter for context · legend numbers identify query rows"), "TextFillColorSecondaryBrush");
        note.TextWrapping = TextWrapping.Wrap; note.FontSize = Math.Max(12, _plotPreferences.LabelSize - 1); note.Tag = "plot-styled-text";
        Put(_plotContent, note, 1);
        double SortKey(PlotDocument p)
        {
            var stat = PlotStats(p, LayersOf(p)[0]);
            return _plotSort.SelectedIndex switch { 1 => stat.Frequency, 2 => stat.NormalizedFrequency ?? 0, 3 => stat.JuillandsD ?? 0, 4 => stat.Range, 5 => stat.StandardDeviation, 6 => stat.NormalizedStandardDeviation ?? 0, _ => 0 };
        }
        _orderedPlots = (_plotSort.SelectedIndex == 0 ? _plotDocuments.OrderBy(p => p.Document.Name, StringComparer.CurrentCultureIgnoreCase) : _plotDocuments.OrderByDescending(SortKey).ThenBy(p => p.Document.Name)).ToArray();
        if (_plotStyle.SelectedIndex == 2)
        {
            var (columns, rows) = PlotTable(visibleOnly: true);
            Put(_plotContent, BuildAccessiblePlotTable(columns, rows), 2); return;
        }
        var maxTokens = Math.Max(1, _plotDocuments.Select(p => p.TokenCount).DefaultIfEmpty().Max());
        _plotSharedPeak = _plotPreferences.Scale == "shared" && _plotStyle.SelectedIndex == 1
            ? Math.Max(1, _plotDocuments.SelectMany(p => LayersOf(p).Where(l => !_plotPreferences.HiddenQueries.Contains(l.Query, StringComparer.Ordinal)).SelectMany(l => PlotStats(p, l).Bins.Select(b => b.Frequency))).DefaultIfEmpty().Max()) : null;
        var list = new ListView
        {
            ItemsSource = _orderedPlots, ItemTemplate = PlotRowTemplate, SelectionMode = ListViewSelectionMode.Single,
            ItemContainerStyle = (Style)XamlReader.Load("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ListViewItem'><Setter Property='HorizontalContentAlignment' Value='Stretch'/><Setter Property='Padding' Value='4,6'/><Setter Property='Margin' Value='0,2'/><Setter Property='BorderThickness' Value='1'/><Setter Property='BorderBrush' Value='{ThemeResource WordZStrokeBrush}'/></Style>")
        };
        AutomationProperties.SetName(list, L("文档分布图", "Document distribution plots"));
        AutomationProperties.SetHelpText(list, L("方向键选择文本，Enter 打开第一个可见查询的命中语境。", "Use arrow keys to select a document; Enter opens a hit from the first visible query."));
        list.SelectionChanged += (_, e) =>
        {
            foreach (var item in e.RemovedItems.Concat(e.AddedItems))
                if (list.ContainerFromItem(item) is ListViewItem container) UpdatePlotSelectionOutline(container);
        };
        list.KeyDown += async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || list.SelectedItem is not PlotDocument plot) return;
            var layer = LayersOf(plot).FirstOrDefault(l => !_plotPreferences.HiddenQueries.Contains(l.Query, StringComparer.Ordinal) && l.Matches.Count > 0);
            if (layer is null) return;
            e.Handled = true; await OpenPlotMatchAsync(layer, layer.Matches[0]);
        };
        // Keep the data item in ItemContainer.Content. Populate only the explicit template
        // root after WinUI has prepared it, so a later ContentPresenter update cannot replace the visuals.
        void PopulatePlotRow(ListViewBase sender, ContainerContentChangingEventArgs e)
        {
            e.Handled = true;
            var host = e.ItemContainer.ContentTemplateRoot as ContentControl;
            if (e.InRecycleQueue) { if (host is not null) host.Content = null; return; }
            if (e.Phase == 0 || host is null)
            {
                if (host is not null) host.Content = null;
                e.RegisterUpdateCallback(PopulatePlotRow); return;
            }
            if (e.Item is not PlotDocument plot) return;
            if (e.ItemContainer is ListViewItem container) UpdatePlotSelectionOutline(container);
            host.Content = BuildPlotBlock(plot, layers, maxTokens);
        }
        list.ContainerContentChanging += PopulatePlotRow;
        Put(_plotContent, list, 2);
        if (_orderedPlots.Count == 0) Put(_plotContent, StudioEmptyState(L("没有文本", "No documents"), L("选择语料后重新检索。", "Select a corpus and search again.")), 2);
    }

    private FrameworkElement BuildPlotBlock(PlotDocument plot, string[] layers, int maxTokens)
    {
        var block = new StackPanel { Spacing = ReadingComfortable ? 8 : 4, Background = ReadingBrush("WordZSurfaceBrush"), Padding = new Thickness(8, ReadingComfortable ? 8 : 3, 8, ReadingComfortable ? 8 : 3) };
        var documentLayers = LayersOf(plot).Where(l => !_plotPreferences.HiddenQueries.Contains(l.Query, StringComparer.Ordinal)).ToArray();
        if (documentLayers.Length == 0) return block;
        var description = $"{plot.Document.Name} · {plot.TokenCount:N0} tokens";
        block.Children.Add(UiText.Protect(new TextBlock { Text = description, Foreground = ReadingBrush("WordZTextBrush"), Tag = "plot-styled-text", TextTrimming = TextTrimming.CharacterEllipsis, FontSize = _plotPreferences.LabelSize, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }));
        var tokenStarts = plot.TokenStarts ?? [];
        var coordinates = Math.Max(1, tokenStarts.Count > 0 ? tokenStarts.Count : plot.Document.Text.Length);
        var ratio = _plotEqualLength.IsChecked == true ? 1d : (double)Math.Max(1, plot.TokenCount) / maxTokens;
        var drawingLayers = documentLayers.Select(layer => new PlotDrawingLayer(
            PlotBrush(Array.IndexOf(layers, layer.Query)).Color,
            _plotStyle.SelectedIndex == 1 ? [] : layer.Matches.Select(match => PlotTokenPosition(match, tokenStarts, plot.TokenEnds) / (double)coordinates).Distinct().Order().ToArray(),
            _plotStyle.SelectedIndex == 1 ? PlotStats(plot, layer).Bins.Select(bin => bin.Frequency).ToArray() : null,
            (Array.IndexOf(layers, layer.Query) + 1).ToString(CultureInfo.InvariantCulture))).ToArray();
        var surface = new GpuPlotSurface(drawingLayers, ratio, description, style: new PlotSurfaceStyle(
            LayerHeight: _plotPreferences.LayerHeight, LineWidth: _plotPreferences.LineWidth, AxisColor: PlotAxisColor(),
            SharedPeak: _plotSharedPeak, HighContrast: ReadingHighContrast, LabelSize: _plotPreferences.LabelSize));
        var tooltipText = UiText.Protect(new TextBlock { TextWrapping = TextWrapping.Wrap });
        var tooltip = new ToolTip { Content = tooltipText }; ToolTipService.SetToolTip(surface, tooltip);
        var lastLayer = -1; var lastBucket = -1;
        surface.PointerMoved += (_, e) =>
        {
            var point = e.GetCurrentPoint(surface).Position;
            var layerIndex = surface.LayerIndexAt(point.Y); var layer = documentLayers[layerIndex];
            var fraction = surface.PositionRatioAt(point.X);
            var bucket = PlotHoverBucket(plot, layer, fraction);
            if (layerIndex == lastLayer && bucket == lastBucket) return;
            lastLayer = layerIndex; lastBucket = bucket;
            tooltipText.Text = BuildPlotHoverText(plot, layer, fraction);
        };
        surface.PointerPressed += async (_, e) =>
        {
            var point = e.GetCurrentPoint(surface).Position;
            var layer = documentLayers[surface.LayerIndexAt(point.Y)];
            if (layer.Matches.Count == 0) return;
            var position = surface.PositionRatioAt(point.X) * coordinates;
            var hit = layer.Matches.MinBy(m => Math.Abs(PlotTokenPosition(m, tokenStarts, plot.TokenEnds) - position))!;
            e.Handled = true; await OpenPlotMatchAsync(layer, hit);
        };
        block.Children.Add(surface);
        if (_plotPreferences.ShowTicks) block.Children.Add(BuildPlotTicks(surface, coordinates));
        if (_plotStyle.SelectedIndex == 1)
        {
            var peaks = string.Join(" · ", documentLayers.Select(l => L("查询 {0}：0–{1:N0}", "Query {0}: 0–{1:N0}", Array.IndexOf(layers, l.Query) + 1,
                _plotSharedPeak ?? Math.Max(1, PlotStats(plot, l).Bins.Max(b => b.Frequency)))));
            var scaleNote = StudioThemedText(peaks, "TextFillColorSecondaryBrush"); scaleNote.Tag = "plot-styled-text"; scaleNote.FontSize = Math.Max(12, _plotPreferences.LabelSize - 1); scaleNote.TextWrapping = TextWrapping.Wrap;
            block.Children.Add(scaleNote);
        }
        return block;
    }

    private FrameworkElement BuildAccessiblePlotTable(ResultColumn[] columns, IReadOnlyList<ResultRow> rows)
    {
        var widths = MeasureNonKwicResultColumnWidths(columns, rows, ResultCellPadding, _plotPreferences.LabelSize);
        var padding = new Thickness(ResultCellPadding, 8, ResultCellPadding, 8);
        var headers = new StackPanel { Orientation = Orientation.Horizontal };
        for (var column = 0; column < columns.Length; column++)
            headers.Children.Add(new TextBlock { Text = columns[column].Name, Width = widths[column], Padding = padding, FontSize = _plotPreferences.LabelSize,
                Tag = "plot-styled-text", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Center });
        var list = new AccessibleResultTable
        {
            ItemsSource = rows, ItemTemplate = PlotRowTemplate, TableColumnCount = columns.Length, SelectionMode = ListViewSelectionMode.Single,
            Headers = () => headers.Children.OfType<FrameworkElement>().ToArray(),
            ItemContainerStyle = (Style)XamlReader.Load("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ListViewItem'><Setter Property='HorizontalContentAlignment' Value='Stretch'/><Setter Property='Padding' Value='0'/></Style>")
        };
        AutomationProperties.SetName(list, L("分布统计表", "Plot statistics table"));
        void PopulateStatisticsRow(ListViewBase sender, ContainerContentChangingEventArgs e)
        {
            e.Handled = true;
            var host = e.ItemContainer.ContentTemplateRoot as ContentControl;
            if (e.InRecycleQueue) { if (host is not null) host.Content = null; return; }
            if (e.Phase == 0 || host is null)
            {
                if (host is not null) host.Content = null;
                e.RegisterUpdateCallback(PopulateStatisticsRow); return;
            }
            if (e.Item is not ResultRow row) return;
            var cells = new StackPanel { Orientation = Orientation.Horizontal };
            var index = e.ItemIndex;
            for (var column = 0; column < columns.Length; column++)
            {
                var value = FormatCell(row.Values[column], columns[column].Format);
                var cell = new AccessibleResultCell { Table = list, TableRow = index, TableColumn = column, CellValue = value, Width = widths[column],
                    Content = UiText.Protect(new TextBlock { Text = value, Padding = padding, FontSize = _plotPreferences.LabelSize,
                        Tag = "plot-styled-text", TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center }) };
                AutomationProperties.SetName(cell, L("第 {0} 行，{1}，{2}", "Row {0}, {1}, {2}", index + 1, columns[column].Name, value));
                cells.Children.Add(cell);
            }
            host.Content = cells;
        }
        list.ContainerContentChanging += PopulateStatisticsRow;
        var activeColumn = 0;
        // Handle cell movement during tunneling, before ListView changes row selection.
        list.PreviewKeyDown += (_, e) =>
        {
            var row = Math.Max(0, list.SelectedIndex);
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Left: activeColumn--; break;
                case Windows.System.VirtualKey.Right: activeColumn++; break;
                case Windows.System.VirtualKey.Up: row--; break;
                case Windows.System.VirtualKey.Down: row++; break;
                case Windows.System.VirtualKey.Home: activeColumn = 0; break;
                case Windows.System.VirtualKey.End: activeColumn = columns.Length - 1; break;
                default: return;
            }
            if (rows.Count == 0) return;
            activeColumn = Math.Clamp(activeColumn, 0, columns.Length - 1); row = Math.Clamp(row, 0, rows.Count - 1);
            list.SelectedIndex = row; list.ScrollIntoView(list.Items[row]); list.UpdateLayout();
            list.CellAt(row, activeColumn)?.Focus(FocusState.Keyboard); e.Handled = true;
        };
        var table = new Grid { MinWidth = widths.Sum() };
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Put(table, headers, 0); Put(table, list, 1);
        return new ScrollViewer { Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private static int PlotTokenPosition(TextMatch match, IReadOnlyList<int> tokenStarts, IReadOnlyList<int>? tokenEnds = null)
    {
        if (tokenStarts.Count == 0) return match.Start;
        if (match.TokenIndex >= 0) return Math.Min(match.TokenIndex, tokenStarts.Count - 1);
        if (tokenEnds is not null)
        {
            var low = 0; var high = tokenEnds.Count;
            while (low < high) { var mid = low + (high - low) / 2; if (tokenEnds[mid] <= match.Start) low = mid + 1; else high = mid; }
            return Math.Min(low, tokenStarts.Count - 1);
        }
        var first = 0; var last = tokenStarts.Count;
        while (first < last) { var mid = first + (last - first) / 2; if (tokenStarts[mid] < match.Start) first = mid + 1; else last = mid; }
        return Math.Min(first, tokenStarts.Count - 1);
    }
    private SolidColorBrush PlotBrush(int index) => new(PlotColor(index));
    private static string PlotNumber(double? number) => number?.ToString("0.####", CultureInfo.CurrentCulture) ?? "—";

    private static FrameworkElement PlotTableLine(object?[] values, bool header)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Padding = new Thickness(4, 8, 4, 8) };
        if (!header) UiText.Protect(row);
        foreach (var value in values) row.Children.Add(new TextBlock { Text = value is double d ? PlotNumber(d) : Convert.ToString(value), Width = 145, IsTextSelectionEnabled = true, FontWeight = header ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
        return row;
    }
    private (ResultColumn[] Columns, IReadOnlyList<ResultRow> Rows) PlotTable(bool visibleOnly = false)
    {
        ResultColumn[] columns = [new("Documents", 180), new("Query", 150), new("Tokens", 110), new("Frequency", 100), new("Normalized Frequency / 10K", 145), new("Juilland D", 120), new("Range (bins)", 120), new("SD", 110), new("Normalized SD", 120), new("Bin Frequencies", 300)];
        var rows = new List<ResultRow>();
        foreach (var p in _orderedPlots)
        foreach (var layer in LayersOf(p))
        {
            if (visibleOnly && _plotPreferences.HiddenQueries.Contains(layer.Query, StringComparer.Ordinal)) continue;
            var s = PlotStats(p, layer);
            rows.Add(new([p.Document.Name, layer.Query, p.TokenCount, s.Frequency, s.NormalizedFrequency, s.JuillandsD, s.Range, s.StandardDeviation, s.NormalizedStandardDeviation, string.Join(";", s.Bins.Select(b => b.Frequency))]));
        }
        return (columns, rows);
    }
    private Task ExportPlotTableAsync(bool xlsx)
    {
        var table = PlotTable(); return SaveTabularAsync(xlsx, "FluentCorpusAnalysis-Plot", table.Columns, table.Rows);
    }
    private string BuildPlotSvg()
    {
        XNamespace ns = "http://www.w3.org/2000/svg";
        var queries = _plotDocuments.SelectMany(LayersOf).Select(l => l.Query).Distinct().ToArray();
        const int width = 1400, left = 290, right = 1380;
        var svg = new XElement(ns + "svg", new XAttribute("width", width), new XAttribute("height", 90 + 110 * _orderedPlots.Count), new XAttribute("viewBox", $"0 0 {width} {90 + 110 * _orderedPlots.Count}"));
        svg.Add(new XElement(ns + "rect", new XAttribute("width", "100%"), new XAttribute("height", "100%"), new XAttribute("fill", "#ffffff")));
        void Text(string text, double x, double y, string fill = "#333333") => svg.Add(new XElement(ns + "text", new XAttribute("x", x), new XAttribute("y", y), new XAttribute("fill", fill), new XAttribute("font-size", 14), new XAttribute("font-family", "Segoe UI,Microsoft YaHei,sans-serif"), text));
        Text(L("FluentCorpusAnalysis · token 位置 · {0} 个 bins", "FluentCorpusAnalysis · token position · {0} bins", PlotBins), 20, 24);
        for (var i = 0; i < queries.Length; i++) Text(queries[i], 20 + i * 270, 53, PlotColors[i % PlotColors.Length]);
        var max = Math.Max(1, _plotDocuments.Select(p => p.TokenCount).DefaultIfEmpty().Max());
        for (var pi = 0; pi < _orderedPlots.Count; pi++)
        {
            var plot = _orderedPlots[pi]; var y = 90 + pi * 110d;
            Text(plot.Document.Name, 20, y + 10); Text($"{plot.TokenCount:N0} tokens", 20, y + 32);
            var length = (right - left) * (_plotEqualLength.IsChecked == true ? 1 : (double)Math.Max(1, plot.TokenCount) / max);
            var starts = plot.TokenStarts ?? [];
            var coordinates = Math.Max(1, starts.Count > 0 ? starts.Count : plot.Document.Text.Length);
            var plotLayers = LayersOf(plot);
            for (var li = 0; li < plotLayers.Count; li++)
            {
                var layer = plotLayers[li]; var color = PlotColors[Array.IndexOf(queries, layer.Query) % PlotColors.Length];
                var bottom = y + li * 15 + 12;
                svg.Add(new XElement(ns + "line", new XAttribute("x1", left), new XAttribute("x2", left + length), new XAttribute("y1", bottom), new XAttribute("y2", bottom), new XAttribute("stroke", "#dddddd")));
                if (_plotStyle.SelectedIndex == 1)
                {
                    var counts = PlotStats(plot, layer).Bins.Select(b => b.Frequency).ToArray(); var peak = Math.Max(1, counts.Max());
                    for (var b = 0; b < counts.Length; b++)
                    {
                        var h = counts[b] * 12d / peak;
                        svg.Add(new XElement(ns + "rect", new XAttribute("x", left + b * length / counts.Length), new XAttribute("y", bottom - h), new XAttribute("width", Math.Max(1, length / counts.Length - 1)), new XAttribute("height", h), new XAttribute("fill", color)));
                    }
                }
                else foreach (var x in layer.Matches.Select(hit => Math.Round(left + PlotTokenPosition(hit, starts, plot.TokenEnds) / (double)coordinates * length, 1)).Distinct())
                {
                    svg.Add(new XElement(ns + "line", new XAttribute("x1", x), new XAttribute("x2", x), new XAttribute("y1", bottom - 11), new XAttribute("y2", bottom), new XAttribute("stroke", color), new XAttribute("stroke-width", 1.5)));
                }
            }
        }
        return new XDocument(new XDeclaration("1.0", "utf-8", null), svg).ToString();
    }
    private async Task ExportPlotSvgAsync()
    {
        var content = BuildPlotSvg();
        var picker = InitializePicker(new FileSavePicker { SuggestedFileName = "FluentCorpusAnalysis-Plot" });
        picker.FileTypeChoices.Add(L("SVG 图形", "SVG Graphic"), new List<string> { ".svg" });
        var file = await picker.PickSaveFileAsync(); if (file is null) return;
        await File.WriteAllTextAsync(file.Path, content, new UTF8Encoding(false)); Notify(L("已导出 SVG 图形。", "SVG graphic exported."));
    }
}
