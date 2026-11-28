using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using System.Text.Json;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Xaml.Markup;
using WordZ.Core.Analysis;
using WordZ.Core.IO;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Path = System.IO.Path;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private IReadOnlyList<ResultColumn> _columns = [];
    private IReadOnlyList<ResultRow> _allRows = [];
    private IReadOnlyList<ResultRow> _visibleRows = [];
    private TextBox _rowFilter = null!;
    private ListView _resultList = null!;
    private TextBlock _pageLabel = null!;
    private StackPanel _tableHeader = null!;
    private Grid _tableGrid = null!;
    private List<int> _columnOrder = [];
    private List<int> _layoutColumnOrder = [];
    private double[] _columnWidths = [];
    private long _columnDragGeneration;
    private long _lastHeaderDragTime = long.MinValue / 2;
    private sealed record SavedColumnLayout(string[] Names, double[] Widths, bool ShowSingleDocumentRange = false, bool AutoFit = false);
    private int _pageIndex;
    private int _sortColumn = -1;
    private bool _sortDescending = true;
    private Button _copyResultButton = null!, _previousResultPage = null!, _nextResultPage = null!;
    private TextBlock _resultCountLabel = null!;
    private FrameworkElement _resultEmptyState = null!;
    private ScrollViewer? _resultScroller;
    private string? _restoredResultFilter;
    private bool _showSingleDocumentRange;
    private bool _autoFitResultColumns;
    private double _resultViewportWidth;
    private double _measuredResultFontSize = double.NaN;
    private double[] _measuredResultColumnWidths = [];
    private Style? _evenResultRowStyle, _oddResultRowStyle, _kwicHitStyle;
    private double _maxResultFrequency;
    private sealed record ResultViewState(string Filter, int SortColumn, bool SortDescending, int PageIndex, KwicViewState? Kwic = null);
    private const int PageSize = 200;
    private const double ResultCellPadding = 12;
    private const double ResultHeaderActionPadding = 34;

    private double VisibleResultColumnsWidth => _columnOrder.Sum(column => _columnWidths[column]);

    private void ShowTableResults(IReadOnlyList<ResultColumn> columns, IReadOnlyList<ResultRow> rows)
    {
        _motion.StopWithin(_resultHost);
        _resultHost.Children.Clear(); _columns = columns; _allRows = rows;
        _resultViewportWidth = 0;
        _measuredResultFontSize = double.NaN;
        _maxResultFrequency = _route == "frequency" && rows.Count > 0
            ? Math.Max(1, rows is IFrequencyResultRows ? Convert.ToDouble(rows[0].Values[2], CultureInfo.InvariantCulture)
                : rows.Max(row => Convert.ToDouble(row.Values[2], CultureInfo.InvariantCulture))) : 1;
        EnsureResultPresentationStyles();
        LoadColumnLayout();
        if (_autoFitResultColumns && _route != "kwic") _columnWidths = GetMeasuredResultColumnWidths().ToArray();
        _sortColumn = -1; _sortDescending = true; _pageIndex = 0;
        ResetKwicView(rows);
        var root = new Grid { RowSpacing = 14 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _rowFilter = new TextBox
        {
            PlaceholderText = _route is "ngram" or "cluster" ? L("筛选词串…", "Filter sequences…")
                : L("筛选结果中的词或文本", "Filter words or text in the results")
        };
        var filterControl = _rowFilter;
        AutomationProperties.SetName(_rowFilter, L("筛选当前结果", "Filter current results"));
        _rowFilter.TextChanged += (_, _) =>
        {
            if (!ReferenceEquals(filterControl, _rowFilter)) return;
            if (_restoredResultFilter != _rowFilter.Text) _pageIndex = 0;
            _restoredResultFilter = null;
            RefreshResultTable();
        };
        _copyResultButton = ActionButton(L("复制", "Copy"), CopySelectedRowsAsync);
        _copyResultButton.IsEnabled = false;
        AutomationProperties.SetName(_copyResultButton, L("复制选中行", "Copy selected rows"));
        ToolTipService.SetToolTip(_copyResultButton, L("复制选中行，保留当前列顺序", "Copy selected rows in the current column order"));
        var exportMenu = new MenuFlyout();
        exportMenu.Items.Add(StudioMenuItem(L("结果表 · CSV", "Results · CSV"), () => ExportResultsAsync(false)));
        exportMenu.Items.Add(StudioMenuItem(L("结果表 · Excel", "Results · Excel"), () => ExportResultsAsync(true)));
        exportMenu.Items.Add(StudioMenuItem(L("所选行 · CSV", "Selected Rows · CSV"), () => ExportSelectedResultsAsync(false)));
        exportMenu.Items.Add(StudioMenuItem(L("所选行 · Excel", "Selected Rows · Excel"), () => ExportSelectedResultsAsync(true)));
        var export = new DropDownButton { Content = L("导出", "Export"), Flyout = exportMenu, MinHeight = 34 };
        var moreMenu = new MenuFlyout();
        moreMenu.Items.Add(StudioMenuItem(L("重置列宽与顺序", "Reset Column Widths and Order"), () =>
        {
            ResetResultColumnLayout();
            return Task.CompletedTask;
        }));
        if (_columns.Any(column => column.HiddenByDefault))
        {
            var documentRange = new ToggleMenuFlyoutItem
            {
                Text = L("显示单篇语料的 Range (documents)", "Show Range (documents) for Single-Document Corpora"),
                IsChecked = _showSingleDocumentRange
            };
            documentRange.Click += (_, _) => SetResultDocumentRangeVisibility(documentRange.IsChecked);
            moreMenu.Items.Add(documentRange);
        }
        var more = new Button { Content = new SymbolIcon(Symbol.More), Flyout = moreMenu, MinHeight = 34, MinWidth = 36 };
        AutomationProperties.SetName(more, L("结果显示选项", "Result display options"));
        ToolTipService.SetToolTip(more, L("显示选项", "Display options"));
        _resultCountLabel = new TextBlock { FontSize = 12, Opacity = .65, VerticalAlignment = VerticalAlignment.Center };
        var resultTitle = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        resultTitle.Children.Add(new TextBlock { Text = L("分析结果", "Analysis Results"), FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        resultTitle.Children.Add(_resultCountLabel);
        var toolbar = BuildResultToolbar(resultTitle, _rowFilter, _copyResultButton, export, more);
        var tableActions = new StackPanel { Spacing = 14 };
        if (_corpusOverview is not null && _route == "frequency")
        {
            tableActions.Children.Add(BuildCorpusOverview(_corpusOverview));
            exportMenu.Items.Add(new MenuFlyoutSeparator());
            exportMenu.Items.Add(StudioMenuItem(L("语料概况 · CSV", "Corpus Overview · CSV"), () => ExportCorpusOverviewAsync(false)));
            exportMenu.Items.Add(StudioMenuItem(L("语料概况 · Excel", "Corpus Overview · Excel"), () => ExportCorpusOverviewAsync(true)));
        }
        tableActions.Children.Add(toolbar);
        if (_route == "kwic") tableActions.Children.Add(BuildKwicTools());
        Put(root, tableActions, 0);
        var table = new Grid { MinWidth = VisibleResultColumnsWidth };
        _tableGrid = table;
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _tableHeader = new StackPanel { Orientation = Orientation.Horizontal };
        BuildTableHeaders();
        _resultList = new AccessibleResultTable
        {
            SelectionMode = ListViewSelectionMode.Extended, MinHeight = 120, TableColumnCount = _columnOrder.Count,
            // Animate the result surface once; row transitions compound across a 200-row page.
            ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection(),
            Headers = () => _tableHeader.Children.OfType<Grid>().Select(cell => (FrameworkElement)cell.Children[0]).ToArray()
        };
        _activeResultColumn = 0;
        _resultKeyboardAnchor = -1;
        AutomationProperties.SetName(_resultList, L("分析结果表", "Analysis results table"));
        AutomationProperties.SetHelpText(_resultList, L("方向键浏览单元格；F2 转到列标题并按 Enter 排序；Ctrl+C 复制选中行；Ctrl+Shift+C 复制当前单元格；Enter 查看语境。", "Use arrow keys to navigate cells; F2 focuses the column header and Enter sorts; Ctrl+C copies selected rows; Ctrl+Shift+C copies the current cell; Enter opens contexts."));
        _resultList.SelectionChanged += (_, _) => { _copyResultButton.IsEnabled = _resultList.SelectedItems.Count > 0; UpdateKwicSelectionActions(); UpdateResultReadingAppearance(); };
        _resultList.DoubleTapped += async (_, _) =>
        {
            if (_resultList.SelectedItem is ListViewItem { Tag: ResultRow row })
                try { await LocateRowAsync(row); } catch (Exception ex) { ShowError(ex); }
        };
        // Tunnel before ListView's built-in row navigation consumes arrow keys.
        _resultList.PreviewKeyDown += async (_, e) =>
        {
            await HandleResultGridKeyAsync(e);
            if (e.Handled) return;
            if (e.Key == Windows.System.VirtualKey.Enter && _resultList.SelectedItem is ListViewItem { Tag: ResultRow row })
            {
                e.Handled = true;
                try { await LocateRowAsync(row); } catch (Exception ex) { ShowError(ex); }
            }
        };
        _resultEmptyState = StudioEmptyState(L("没有匹配结果", "No matching results"), L("调整筛选词，或更换分析范围。", "Adjust the filter or select another corpus scope."));
        _resultEmptyState.VerticalAlignment = VerticalAlignment.Center;
        _resultEmptyState.HorizontalAlignment = HorizontalAlignment.Center;
        Put(table, _tableHeader, 0); Put(table, _resultList, 1);
        var scroller = new ScrollViewer { Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _resultScroller = scroller;
        scroller.SizeChanged += (_, e) =>
        {
            if (!ReferenceEquals(scroller, _resultScroller)) return;
            _resultViewportWidth = e.NewSize.Width; FitResultColumnsToViewport();
        };
        var tableViewport = new Grid();
        tableViewport.Children.Add(scroller);
        tableViewport.Children.Add(_resultEmptyState);
        Put(root, StudioSurface(tableViewport, new Thickness(0)), 1);
        _pageLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.65 };
        _previousResultPage = CreatePageButton(L("上一页", "Previous"), -1);
        _nextResultPage = CreatePageButton(L("下一页", "Next"), 1);
        var footer = new Grid { ColumnSpacing = 16 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Put(footer, _pageLabel, 0);
        var pageButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        pageButtons.Children.Add(_previousResultPage);
        pageButtons.Children.Add(_nextResultPage);
        Put(footer, pageButtons, 0, 1);
        Put(root, footer, 2);
        _resultHost.Children.Add(root); RefreshResultTable();
        // Session restoration is already covered by the parent page entrance.
        if (_resultHost.IsLoaded && _body.Visibility == Visibility.Visible && _auxiliaryKind is null)
            PlayContentMotion(root);
    }

    private ResultViewState CaptureResultViewState()
        => new(_rowFilter?.Text ?? "", _sortColumn, _sortDescending, _pageIndex, _route == "kwic" ? CaptureKwicViewState() : null);

    private void RestoreResultViewState(ResultViewState state)
    {
        if (state.Kwic is not null && _route == "kwic") RestoreKwicViewState(state.Kwic);
        _sortColumn = _columnOrder.Contains(state.SortColumn) ? state.SortColumn : -1;
        _sortDescending = state.SortDescending;
        _restoredResultFilter = state.Filter;
        _rowFilter.Text = state.Filter;
        _pageIndex = state.PageIndex;
        RefreshResultTable();
    }

    private void RefreshResultTable()
    {
        var filter = _rowFilter.Text;
        if (_route == "kwic" && _allRows is ConcordanceRows compact)
        {
            _visibleRows = FilterKwic(compact, filter, _columnOrder, true, true, true);
            RenderResultPage();
            return;
        }
        if (_allRows is IFrequencyResultRows frequency)
        {
            _visibleRows = frequency.CreateView(filter, _columnOrder, _sortColumn, _sortDescending, CultureInfo.CurrentCulture);
            RenderResultPage();
            return;
        }
        if (_route != "kwic" && _allRows is IImmutableResultRows && string.IsNullOrWhiteSpace(filter) && _sortColumn < 0)
        {
            _visibleRows = _allRows;
            RenderResultPage();
            return;
        }
        IEnumerable<ResultRow> rows = _allRows;
        if (_route == "kwic") rows = ApplyKwicRowPolicy(rows);
        if (!string.IsNullOrWhiteSpace(filter)) rows = rows.Where(r => _columnOrder.Any(column =>
            Convert.ToString(r.Values[column], CultureInfo.CurrentCulture)?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) == true));
        if (_sortColumn >= 0)
        {
            var comparer = Comparer<object?>.Create((a, b) =>
            {
                if (a is double da && b is double db) return da.CompareTo(db);
                if (a is long la && b is long lb) return la.CompareTo(lb);
                if (a is int ia && b is int ib) return ia.CompareTo(ib);
                return StringComparer.CurrentCultureIgnoreCase.Compare(Convert.ToString(a), Convert.ToString(b));
            });
            rows = _sortDescending ? rows.OrderByDescending(r => r.Values[_sortColumn], comparer) : rows.OrderBy(r => r.Values[_sortColumn], comparer);
        }
        else if (_route == "kwic") rows = SortKwicRows(rows);
        _visibleRows = rows.ToArray();
        RenderResultPage();
    }

    private Button CreatePageButton(string title, int delta)
    {
        var button = CreateCommandButton(title);
        button.Click += (_, _) =>
        {
            try { ChangeResultPage(delta); }
            catch (Exception ex) { ShowError(ex); }
        };
        return button;
    }

    private void ChangeResultPage(int delta)
    {
        var page = Math.Clamp(_pageIndex + delta, 0, Math.Max(0, (_visibleRows.Count - 1) / PageSize));
        if (page == _pageIndex) return;
        _pageIndex = page;
        RenderResultPage();
        PlayContentMotion(_resultList);
    }

    // _visibleRows owns the current filter/order. Presentation changes never recompute that view.
    private void RenderResultPage()
    {
        _pageIndex = Math.Clamp(_pageIndex, 0, Math.Max(0, (_visibleRows.Count - 1) / PageSize));
        _resultList.Items.Clear();
        _resultKeyboardAnchor = -1;
        var rowIndex = 0;
        var firstRow = _pageIndex * PageSize;
        var pageEnd = Math.Min(firstRow + PageSize, _visibleRows.Count);
        for (var visibleIndex = firstRow; visibleIndex < pageEnd; visibleIndex++)
        {
            var row = _visibleRows[visibleIndex];
            var cells = new StackPanel { Orientation = Orientation.Horizontal };
            for (var displayedColumn = 0; displayedColumn < _columnOrder.Count; displayedColumn++)
            {
                var column = _columnOrder[displayedColumn];
                var text = FormatCell(row.Values[column], _columns[column].Format);
                var presentation = CreateResultCell(column, row.Values[column], text);
                presentation.Width = double.NaN;
                var cell = new AccessibleResultCell
                {
                    Table = (AccessibleResultTable)_resultList, TableRow = rowIndex, TableColumn = displayedColumn,
                    CellValue = text, Content = presentation, Width = _columnWidths[column],
                    UseSystemFocusVisuals = true, FocusVisualPrimaryThickness = new Thickness(2),
                    FocusVisualPrimaryBrush = ReadingBrush("WordZSelectionBorderBrush"),
                    FocusVisualSecondaryBrush = ReadingBrush("WordZPageBrush")
                };
                AutomationProperties.SetName(cell, L("第 {0} 行，{1}，{2}", "Row {0}, {1}, {2}", _pageIndex * PageSize + rowIndex + 1, _columns[column].Name, text));
                ToolTipService.SetToolTip(cell, string.IsNullOrEmpty(_columns[column].ToolTip) ? text : text + "\n" + _columns[column].ToolTip);
                cells.Children.Add(cell);
            }
            var item = new ListViewItem { Content = cells, Tag = row, Style = rowIndex++ % 2 == 0 ? _evenResultRowStyle : _oddResultRowStyle };
            AutomationProperties.SetName(item, L("第 {0} 行，共 {1} 行", "Row {0} of {1}", _pageIndex * PageSize + rowIndex, _visibleRows.Count));
            AutomationProperties.SetPositionInSet(item, _pageIndex * PageSize + rowIndex);
            AutomationProperties.SetSizeOfSet(item, _visibleRows.Count);
            AttachResultRowActions(item, row);
            _resultList.Items.Add(item);
        }
        for (var i = 0; i < _columnOrder.Count; i++)
        {
            var column = _columnOrder[i];
            var header = (Button)((Grid)_tableHeader.Children[i]).Children[0];
            header.Content = _columns[column].Name + (column == _sortColumn ? (_sortDescending ? " ↓" : " ↑") : "");
            AutomationProperties.SetName(header, _columns[column].Name + (column == _sortColumn ? (_sortDescending ? L("，降序", ", descending") : L("，升序", ", ascending")) : L("，未排序", ", not sorted")));
        }
        _resultCountLabel.Text = _visibleRows.Count == _allRows.Count ? L("{0:N0} 条", "{0:N0} results", _allRows.Count) : L("{0:N0} / {1:N0} 条", "{0:N0} / {1:N0} results", _visibleRows.Count, _allRows.Count);
        _resultEmptyState.Visibility = _visibleRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _previousResultPage.IsEnabled = _pageIndex > 0;
        _nextResultPage.IsEnabled = (_pageIndex + 1) * PageSize < _visibleRows.Count;
        _pageLabel.Text = _visibleRows.Count == 0 ? L("0 条结果", "0 results")
            : L("第 {0} / {1} 页 · 双击或 Enter {2}", "Page {0} / {1} · double-click or Enter to {2}",
                _pageIndex + 1, (_visibleRows.Count + PageSize - 1) / PageSize,
                UiText.Fragment(_route == "kwic" ? L("查看原文", "view source text") : L("查看全部语境", "view all contexts")));
        AutomationProperties.SetItemStatus(_resultList, L("第 {0} 页，{1} 行，{2} 列", "Page {0}, {1} rows, {2} columns", _pageIndex + 1, _resultList.Items.Count, _columns.Count));
        UpdateKwicSelectionActions(); UpdateKwicViewCaption();
        UpdateResultReadingAppearance();
    }

    private bool IsNumericColumn(int column)
        => _allRows.Count > 0 && column < _allRows[0].Values.Count && IsNumericValue(_allRows[0].Values[column]);

    private static bool IsNumericValue(object? value)
        => value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;

    private FrameworkElement CreateResultCell(int column, object? value, string text)
    {
        var name = _columns[column].Name;
        var isHit = _route == "kwic" && name == "Hit";
        var cell = UiText.Protect(new TextBlock());
        if (isHit) cell.Style = _kwicHitStyle;
        cell.Text = text; cell.Width = _columnWidths[column];
        cell.Padding = ResultCellInsets; cell.FontSize = ReadingTextSize;
        cell.Tag = isHit ? "reading-hit" : _route == "kwic" && name is "Document" or "Source Position" ? "reading-secondary" : "reading-text";
        if (isHit) cell.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
        cell.TextTrimming = TextTrimming.CharacterEllipsis;
        cell.VerticalAlignment = VerticalAlignment.Center;
        cell.TextAlignment = _route != "kwic" || isHit ? TextAlignment.Center
            : IsNumericValue(value) || name == "Left Context" ? TextAlignment.Right : TextAlignment.Left;
        cell.FontWeight = ResultCellFontWeight(name);
        if (_route == "frequency" && column == 2 && IsNumericValue(value))
        {
            cell.Width = double.NaN;
            var frequency = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            var bar = new ProgressBar { Minimum = 0, Maximum = _maxResultFrequency, Value = frequency, Height = ReadingHighContrast ? 5 : 4, Foreground = ReadingBrush("WordZHitBrush"), IsTabStop = false, IsHitTestVisible = false, Margin = new Thickness(ResultCellPadding, 0, ResultCellPadding, 8) };
            AutomationProperties.SetAccessibilityView(bar, AccessibilityView.Raw);
            var content = new Grid { Width = _columnWidths[column] };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Put(content, cell, 0); Put(content, bar, 1);
            return content;
        }
        return cell;
    }

    private void EnsureResultPresentationStyles()
    {
        const string start = "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ListViewItem'><Setter Property='BorderBrush' Value='{ThemeResource CardStrokeColorDefaultBrush}'/><Setter Property='BorderThickness' Value='0,0,0,1'/><Setter Property='MinHeight' Value='38'/><Setter Property='Padding' Value='0'/><Setter Property='HorizontalContentAlignment' Value='Stretch'/>";
        _evenResultRowStyle ??= (Style)XamlReader.Load(start + "</Style>");
        _oddResultRowStyle ??= (Style)XamlReader.Load(start + "<Setter Property='Background' Value='{ThemeResource SubtleFillColorSecondaryBrush}'/></Style>");
        _kwicHitStyle ??= (Style)XamlReader.Load("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='TextBlock'><Setter Property='Foreground' Value='{ThemeResource WordZHitBrush}'/></Style>");
    }

    private void BuildTableHeaders()
    {
        _tableHeader.Children.Clear();
        foreach (var column in _columnOrder)
        {
            var headerCell = new Grid { Width = _columnWidths[column], AllowDrop = true };
            var header = (Button)XamlReader.Load("<Button xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Background=\"{ThemeResource SubtleFillColorSecondaryBrush}\" BorderBrush=\"{ThemeResource CardStrokeColorDefaultBrush}\" />");
            header.Content = _columns[column].Name; header.HorizontalAlignment = HorizontalAlignment.Stretch;
            header.HorizontalContentAlignment = _route != "kwic" ? HorizontalAlignment.Center
                : IsNumericColumn(column) ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            header.BorderThickness = new Thickness(0, 0, 0, 1); header.CornerRadius = new CornerRadius(0);
            header.Padding = ResultHeaderInsets(_columns[column].Name); header.FontSize = Math.Max(12, ReadingTextSize - 1);
            header.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            AutomationProperties.SetName(header, _columns[column].Name);
            AutomationProperties.SetHelpText(header, L("按 Enter 排序；Shift+F10 打开列宽和顺序选项。", "Press Enter to sort; Shift+F10 opens column size and order options."));
            var instructions = L("点击排序 · 拖动换序 · 右键调整列", "Click to sort · drag to reorder · right-click for column options");
            ToolTipService.SetToolTip(header, _columns[column].ToolTip is { Length: > 0 } tip
                ? L("{0}\n{1}", "{0}\n{1}", UiText.Fragment(tip), UiText.Fragment(instructions)) : instructions);
            void SortThisColumn()
            {
                if (Environment.TickCount64 - _lastHeaderDragTime < 350) return;
                if (_sortColumn == column) _sortDescending = !_sortDescending;
                else { _sortColumn = column; _sortDescending = true; }
                _pageIndex = 0; RefreshResultTable();
            }
            header.Click += (_, _) => SortThisColumn();
            header.KeyDown += (_, e) =>
            {
                if (e.Key is not (Windows.System.VirtualKey.Down or Windows.System.VirtualKey.Escape) || _resultList is not AccessibleResultTable resultTable || resultTable.Items.Count == 0) return;
                _activeResultColumn = _columnOrder.IndexOf(column);
                var row = Math.Max(0, resultTable.SelectedIndex);
                resultTable.ScrollIntoView(resultTable.Items[row]);
                resultTable.CellAt(row, _activeResultColumn)?.Focus(FocusState.Keyboard);
                e.Handled = true;
            };
            double dragStartX = 0;
            bool pointerDown = false, moved = false;
            header.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
            {
                if (!e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) return;
                dragStartX = e.GetCurrentPoint(_tableHeader).Position.X;
                pointerDown = true; moved = false; _columnDragGeneration = _generation;
                // The cell owns capture so Button's internal release handling cannot
                // clear the drag before our PointerReleased handler runs.
                header.Focus(FocusState.Pointer);
                pointerDown = headerCell.CapturePointer(e.Pointer);
            }), true);
            headerCell.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
            {
                if (!pointerDown || _columnDragGeneration != _generation) return;
                if (Math.Abs(e.GetCurrentPoint(_tableHeader).Position.X - dragStartX) < 8 && !moved) return;
                moved = true; _lastHeaderDragTime = Environment.TickCount64;
                header.Opacity = .55;
            }), true);
            headerCell.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
            {
                if (!pointerDown) return;
                pointerDown = false; header.Opacity = 1;
                var tablePoint = e.GetCurrentPoint(_tableHeader).Position;
                var cellPoint = e.GetCurrentPoint(headerCell).Position;
                var validGeneration = _columnDragGeneration == _generation;
                var insideHeader = tablePoint.Y >= 0 && tablePoint.Y <= _tableHeader.ActualHeight;
                var shouldSort = !moved && validGeneration && insideHeader && cellPoint.X >= 0 && cellPoint.X <= headerCell.ActualWidth;
                headerCell.ReleasePointerCaptures();
                if (moved && validGeneration && insideHeader)
                {
                    _lastHeaderDragTime = Environment.TickCount64;
                    var position = tablePoint.X;
                    double edge = 0; var destination = _columnOrder.Count - 1;
                    for (var i = 0; i < _columnOrder.Count; i++)
                    { edge += _columnWidths[_columnOrder[i]]; if (position < edge) { destination = i; break; } }
                    MoveColumn(column, destination);
                    e.Handled = true;
                }
                else if (shouldSort) { SortThisColumn(); e.Handled = true; }
            }), true);
            headerCell.PointerCanceled += (_, e) => { if (ReferenceEquals(e.OriginalSource, headerCell)) { pointerDown = false; header.Opacity = 1; } };
            headerCell.PointerCaptureLost += (_, e) => { if (ReferenceEquals(e.OriginalSource, headerCell)) { pointerDown = false; header.Opacity = 1; } };
            var menu = new MenuFlyout();
            void AddMenu(string text, Action action)
            {
                var item = new MenuFlyoutItem { Text = text };
                item.Click += (_, _) => action(); menu.Items.Add(item);
            }
            AddMenu(L("向左移动", "Move Left"), () => MoveColumn(column, _columnOrder.IndexOf(column) - 1));
            AddMenu(L("向右移动", "Move Right"), () => MoveColumn(column, _columnOrder.IndexOf(column) + 1));
            AddMenu(L("加宽", "Widen"), () => { ResizeColumn(column, 30); SaveColumnLayout(); });
            AddMenu(L("缩窄", "Narrow"), () => { ResizeColumn(column, -30); SaveColumnLayout(); });
            header.ContextFlyout = menu;
            var thumb = new Thumb { Width = 8, HorizontalAlignment = HorizontalAlignment.Right, Background = ReadingBrush("WordZStrokeBrush"), IsTabStop = true };
            AutomationProperties.SetName(thumb, L("调整 {0} 列宽，左右方向键调整", "Resize {0}; use the left and right arrow keys", _columns[column].Name));
            ToolTipService.SetToolTip(thumb, L("拖动调整列宽", "Drag to resize the column"));
            thumb.DragDelta += (_, e) => ResizeColumn(column, e.HorizontalChange);
            thumb.DragCompleted += (_, _) => SaveColumnLayout();
            thumb.KeyDown += (_, e) =>
            {
                if (e.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right)
                { ResizeColumn(column, e.Key == Windows.System.VirtualKey.Right ? 15 : -15); SaveColumnLayout(); e.Handled = true; }
            };
            // Help is a sibling of the sort button. Its pointer events cannot initiate a header drag.
            var termHelp = TermHelpButton(_columns[column].Name);
            termHelp.HorizontalAlignment = HorizontalAlignment.Right;
            termHelp.VerticalAlignment = VerticalAlignment.Center;
            termHelp.Margin = new Thickness(0, 0, 10, 0);
            headerCell.Children.Add(header); headerCell.Children.Add(termHelp); headerCell.Children.Add(thumb); _tableHeader.Children.Add(headerCell);
        }
        _tableGrid.MinWidth = VisibleResultColumnsWidth;
    }

    private void MoveColumn(int source, int destination)
    {
        if (destination < 0 || destination >= _columnOrder.Count) return;
        var destinationColumn = _columnOrder[destination];
        if (source == destinationColumn) return;
        var layoutDestination = _layoutColumnOrder.IndexOf(destinationColumn);
        if (_route == "kwic") _autoFitResultColumns = false;
        _layoutColumnOrder.Remove(source);
        _layoutColumnOrder.Insert(layoutDestination, source);
        UpdateVisibleResultColumns();
        BuildTableHeaders(); RenderResultPage(); SaveColumnLayout();
    }

    private void ResizeColumn(int column, double delta)
    {
        _autoFitResultColumns = false;
        _columnWidths[column] = Math.Clamp(_columnWidths[column] + delta, 65, 1400);
        var displayed = _columnOrder.IndexOf(column);
        ((Grid)_tableHeader.Children[displayed]).Width = _columnWidths[column];
        _tableGrid.MinWidth = VisibleResultColumnsWidth;
        if (_resultList is null) return;
        foreach (var item in _resultList.Items.OfType<ListViewItem>())
            if (item.Content is StackPanel row) ((FrameworkElement)row.Children[displayed]).Width = _columnWidths[column];
    }

    private void LoadColumnLayout()
    {
        _autoFitResultColumns = true;
        _showSingleDocumentRange = false;
        _layoutColumnOrder = Enumerable.Range(0, _columns.Count).ToList();
        _columnWidths = _columns.Select(c => c.Width).ToArray();
        try
        {
            var path = Path.Combine(_dataDirectory, "table-layouts.json");
            if (!File.Exists(path)) return;
            var layouts = JsonSerializer.Deserialize<Dictionary<string, SavedColumnLayout>>(File.ReadAllText(path));
            if (layouts is null || !layouts.TryGetValue(_route, out var layout) || layout is null) return;
            _showSingleDocumentRange = layout.ShowSingleDocumentRange;
            if (layout.Names is null || layout.Widths is null || layout.Names.Length != _columns.Count || layout.Widths.Length != _columns.Count) return;
            var order = layout.Names.Select(name => Enumerable.Range(0, _columns.Count).FirstOrDefault(i => _columns[i].Name == CanonicalColumnName(name), -1)).ToList();
            if (order.Any(i => i < 0) || order.Distinct().Count() != _columns.Count) return;
            _layoutColumnOrder = order;
            for (var i = 0; i < order.Count; i++) if (double.IsFinite(layout.Widths[i])) _columnWidths[order[i]] = Math.Clamp(layout.Widths[i], 65, 1400);
            _autoFitResultColumns = layout.AutoFit;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        finally { UpdateVisibleResultColumns(); }
    }

    private void UpdateVisibleResultColumns()
        => _columnOrder = _layoutColumnOrder.Where(column => _showSingleDocumentRange || !_columns[column].HiddenByDefault).ToList();

    private void ResetResultColumnLayout()
    {
        _layoutColumnOrder = Enumerable.Range(0, _columns.Count).ToList();
        _columnWidths = _route == "kwic" ? _columns.Select(column => column.Width).ToArray() : GetMeasuredResultColumnWidths().ToArray();
        _autoFitResultColumns = true;
        UpdateVisibleResultColumns();
        BuildTableHeaders();
        RenderResultPage();
        FitResultColumnsToViewport();
        SaveColumnLayout();
    }

    private void SetResultDocumentRangeVisibility(bool show)
    {
        _showSingleDocumentRange = show;
        UpdateVisibleResultColumns();
        if (!_columnOrder.Contains(_sortColumn)) _sortColumn = -1;
        _activeResultColumn = Math.Min(_activeResultColumn, _columnOrder.Count - 1);
        ((AccessibleResultTable)_resultList).TableColumnCount = _columnOrder.Count;
        BuildTableHeaders();
        RefreshResultTable();
        FitResultColumnsToViewport();
        SaveColumnLayout();
    }

    // These Chinese strings are legacy persisted column identities, not interface messages.
    // Accept them on read so the terminology refresh preserves existing widths and ordering.
    private static string CanonicalColumnName(string name)
    {
        var fixedName = name switch
        {
            "词" => "Word", "频次" => "Frequency", "词串" => "Sequence", "搭配词" => "Collocates",
            "文本" => "Document", "左侧语境" => "Left Context", "命中" => "Hit", "右侧语境" => "Right Context", "原文位置" => "Source Position",
            "Range（句）" => "Range (sentences)", "Range（文件）" => "Range (documents)", "变体数" => "Variants",
            "词 / 词串" => "Word / Sequence", "A 频次" => "A Frequency", "B 频次" => "B Frequency",
            "A Range（文件）" => "A Range (documents)", "B Range（文件）" => "B Range (documents)",
            "A NormRange（文件比例）" => "A NormRange (documents)", "B NormRange（文件比例）" => "B NormRange (documents)",
            "A Range（句）" => "A Range (sentences)", "B Range（句）" => "B Range (sentences)",
            "p（原始）" => "p (raw)", "p（Bonferroni）" => "p (Bonferroni)", "p（用于筛选）" => "p (filtered)",
            "方向" => "Direction", "命中窗口数" => "Hit Windows", "共现率" => "Co-occurrence Rate",
            "全库频次" => "Corpus Frequency", "统计共现" => "Unique Window Frequency", _ => name
        };
        return fixedName.Replace("标准频次 /", "Normalized Frequency /", StringComparison.Ordinal)
            .Replace("NormRange（句）/", "NormRange (sentences) /", StringComparison.Ordinal)
            .Replace("NormRange（文件）/", "NormRange (documents) /", StringComparison.Ordinal);
    }

    private void FitResultColumnsToViewport()
    {
        if (!_autoFitResultColumns || _columns.Count == 0) return;
        if (_route == "kwic")
        {
            if (_resultViewportWidth <= 0) return;
            var scale = Math.Max(1, (_resultViewportWidth - 2) / _columns.Sum(column => column.Width));
            for (var i = 0; i < _columns.Count; i++) _columnWidths[i] = Math.Clamp(_columns[i].Width * scale, 65, 1400);
        }
        else
        {
            GetMeasuredResultColumnWidths().CopyTo(_columnWidths, 0);
        }

        for (var displayed = 0; displayed < _columnOrder.Count; displayed++)
        {
            var width = _columnWidths[_columnOrder[displayed]];
            var header = (Grid)_tableHeader.Children[displayed];
            if (header.Width == width) continue;
            header.Width = width;
            foreach (var item in _resultList.Items.OfType<ListViewItem>())
                if (item.Content is StackPanel cells) ((FrameworkElement)cells.Children[displayed]).Width = width;
        }
        _tableGrid.MinWidth = VisibleResultColumnsWidth;
    }

    private Thickness ResultCellInsets
    {
        get
        {
            var vertical = ReadingComfortable ? 10 : 6;
            return new Thickness(ResultCellPadding, vertical, _route == "kwic" ? 16 : ResultCellPadding, vertical);
        }
    }

    private Thickness ResultHeaderInsets(string name)
    {
        var vertical = ReadingComfortable ? 11 : 7;
        if (_route == "kwic") return new Thickness(12, vertical, 42, vertical);
        var horizontal = CenteredResultHeaderPadding(name, ResultHeaderActionPadding);
        return new Thickness(horizontal, vertical, horizontal, vertical);
    }

    private static double CenteredResultHeaderPadding(string name, double actionPadding)
        => GlossaryCatalog.Find(name) is null ? ResultCellPadding : actionPadding;

    private Windows.UI.Text.FontWeight ResultCellFontWeight(string name)
        => (_route == "kwic" && name == "Hit") || name is "Word" or "Sequence" or "Collocates"
            ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;

    private double[] GetMeasuredResultColumnWidths()
    {
        if (_measuredResultFontSize == ReadingTextSize) return _measuredResultColumnWidths;
        _measuredResultColumnWidths = MeasureNonKwicResultColumnWidths(_columns, _allRows, ResultHeaderActionPadding);
        _measuredResultFontSize = ReadingTextSize;
        return _measuredResultColumnWidths;
    }

    private double[] MeasureNonKwicResultColumnWidths(IReadOnlyList<ResultColumn> columns, IReadOnlyList<ResultRow> rows, double headerPadding, double? fontSize = null)
    {
        const double maxWidth = 520;
        var available = new Windows.Foundation.Size(maxWidth, double.PositiveInfinity);
        var text = new TextBlock { TextWrapping = TextWrapping.NoWrap };
        double Measure(string value)
        {
            text.Text = value;
            text.Measure(available);
            return text.DesiredSize.Width;
        }

        // Measure the leading results and a bounded sample across the rest. A fixed
        // sample keeps the layout stable when sorting, filtering or paging large result sets.
        const int sampleSize = 64;
        var head = Math.Min(rows.Count, sampleSize);
        var tail = Math.Min(rows.Count - head, sampleSize);
        var widths = new double[columns.Count];
        for (var column = 0; column < columns.Count; column++)
        {
            var definition = columns[column];
            text.FontSize = fontSize ?? Math.Max(12, ReadingTextSize - 1);
            text.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var header = headerPadding > ResultCellPadding ? definition.Name + " ↓" : definition.Name;
            var width = Measure(header) + 2 * CenteredResultHeaderPadding(definition.Name, headerPadding);
            text.FontSize = fontSize ?? ReadingTextSize;
            text.FontWeight = ResultCellFontWeight(definition.Name);
            for (var sample = 0; sample < head + tail && width < maxWidth; sample++)
            {
                var index = sample < head ? sample : head + (int)((long)(sample - head) * (rows.Count - head - 1) / Math.Max(1, tail - 1));
                var value = FormatCell(rows[index].Values[column], definition.Format);
                width = Math.Max(width, Measure(value) + 2 * ResultCellPadding);
            }
            widths[column] = Math.Clamp(Math.Ceiling(width), 65, maxWidth);
        }
        return widths;
    }

    private void SaveColumnLayout()
    {
        try
        {
            var path = Path.Combine(_dataDirectory, "table-layouts.json");
            Dictionary<string, SavedColumnLayout> layouts;
            try { layouts = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, SavedColumnLayout>>(File.ReadAllText(path)) ?? new() : new(); }
            catch (JsonException) { layouts = new(); }
            layouts[_route] = new(_layoutColumnOrder.Select(i => _columns[i].Name).ToArray(),
                _layoutColumnOrder.Select(i => _columnWidths[i]).ToArray(), _showSingleDocumentRange, _autoFitResultColumns);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(layouts)); File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError(ex); }
    }

    private Task CopySelectedRowsAsync()
    {
        var rows = SelectedResultRows();
        if (rows.Length == 0) throw new InvalidOperationException(L("请选择结果行。", "Select result rows first."));
        var package = new DataPackage();
        package.SetText(string.Join("\t", _columnOrder.Select(i => _columns[i].Name)) + "\n" + string.Join("\n", rows.Select(r => string.Join("\t", _columnOrder.Select(i => Convert.ToString(ExportCellValue(r.Values[i], _columns[i]), CultureInfo.InvariantCulture))))));
        Clipboard.SetContent(package); Notify(L("已复制 {0} 行。", "Copied {0} rows.", rows.Length)); return Task.CompletedTask;
    }

    private Task ExportResultsAsync(bool xlsx)
        => SaveTabularAsync(xlsx, $"FluentCorpusAnalysis-{_route}-{DateTime.Now:yyyyMMdd-HHmm}", _columns, _visibleRows, _columnOrder);

    private ResultRow[] SelectedResultRows() => _resultList.Items.OfType<ListViewItem>().Where(item => item.IsSelected).Select(item => (ResultRow)item.Tag).ToArray();

    private Task ExportSelectedResultsAsync(bool xlsx)
    {
        var rows = SelectedResultRows();
        if (rows.Length == 0) throw new InvalidOperationException(L("请选择结果行。", "Select result rows first."));
        return SaveTabularAsync(xlsx, $"FluentCorpusAnalysis-{_route}-selection-{DateTime.Now:yyyyMMdd-HHmm}",
            _columns, rows, _columnOrder);
    }

    private async Task SaveTabularAsync(bool xlsx, string suggestedFileName, IReadOnlyList<ResultColumn> columns, IReadOnlyList<ResultRow> rows,
        IReadOnlyList<int>? columnOrder = null)
    {
        if (columns.Count == 0) throw new InvalidOperationException(L("请先完成分析。", "Run an analysis first."));
        // Snapshot the supplied result before the picker yields; navigation must not change the export.
        var snapshot = TabularExportSnapshot.Create(columns, rows, columnOrder);
        var picker = InitializePicker(new FileSavePicker { SuggestedFileName = suggestedFileName });
        picker.FileTypeChoices.Add(xlsx ? L("Excel 工作簿", "Excel Workbook") : L("CSV 表格", "CSV Table"), new List<string> { xlsx ? ".xlsx" : ".csv" });
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        if (xlsx) await TabularExporter.ExportXlsxAsync(file.Path, snapshot.Columns, snapshot.Rows);
        else await TabularExporter.ExportCsvAsync(file.Path, snapshot.Columns, snapshot.Rows);
        Notify(L("已导出 {0:N0} 条结果。", "Exported {0:N0} results.", snapshot.Rows.Count));
    }

    private async Task LocateRowAsync(ResultRow row)
    {
        if (row.LinkUnavailableReason is not null) { Notify(row.LinkUnavailableReason); return; }
        if (row.DocumentId is not null)
        {
            var frozenRows = _allRows;
            var policy = _lastTokenization;
            var generation = _generation;
            var frozen = frozenRows is ConcordanceRows source ? await Task.Run(() => source.Source(row.DocumentId)) : null;
            if (_generation != generation || !ReferenceEquals(_allRows, frozenRows)) return;
            await OpenDocumentAsync(row.DocumentId, row.Start, row.Length, row.Lookup, policy, frozen);
            return;
        }
        if (row.Lookup is null && string.IsNullOrWhiteSpace(row.LocatePhrase)) return;
        await ShowLinkedKwicAsync(row);
    }
}
