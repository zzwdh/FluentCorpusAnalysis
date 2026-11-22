using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunGraphicsAccessibilitySmokeAsync(List<object> checks)
    {
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        await NavigateAsync("frequency");
        _corpusOverview = null;
        ShowTableResults(new ResultColumn[] { new("Rank", 80), new("Word", 180), new("Frequency", 110) },
            Enumerable.Range(1, 205).Select(index => new ResultRow([index, "sample-" + index, (long)index])).ToArray());
        // Persisted layouts from an earlier smoke run must not change these coordinate assertions.
        _columnOrder = Enumerable.Range(0, _columns.Count).ToList();
        _columnWidths = _columns.Select(column => column.Width).ToArray();
        _lastHeaderDragTime = long.MinValue / 2;
        BuildTableHeaders(); RefreshResultTable();
        var table = (AccessibleResultTable)_resultList;
        table.ApplyTemplate(); table.UpdateLayout();
        await Task.Yield();
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(table);
        var grid = peer.GetPattern(PatternInterface.Grid) as IGridProvider;
        var tablePattern = peer.GetPattern(PatternInterface.Table) as ITableProvider;
        Require(peer.GetAutomationControlType() == AutomationControlType.DataGrid && grid is { RowCount: 200, ColumnCount: 3 }, "Result grid automation dimensions missing.");
        Require(tablePattern?.GetColumnHeaders().Length == 3 && grid!.GetItem(0, 1) is not null, "Result table headers or cell provider missing.");
        var cellPeer = FrameworkElementAutomationPeer.CreatePeerForElement(table.CellAt(0, 1)!);
        var item = cellPeer.GetPattern(PatternInterface.GridItem) as IGridItemProvider;
        var tableItem = cellPeer.GetPattern(PatternInterface.TableItem) as ITableItemProvider;
        var value = cellPeer.GetPattern(PatternInterface.Value) as IValueProvider;
        Require(table.TabFocusNavigation == Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Once && cellPeer.IsKeyboardFocusable(),
            "Result cells must be keyboard focusable inside a single Tab navigation scope.");
        Require(item is { Row: 0, Column: 1, RowSpan: 1, ColumnSpan: 1 } && item.ContainingGrid is not null
            && tableItem?.GetColumnHeaderItems().Length == 1 && value is { IsReadOnly: true, Value: "sample-1" }, "Result cell automation semantics missing.");
        var header = (Button)((Grid)_tableHeader.Children[2]).Children[0];
        ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(header).GetPattern(PatternInterface.Invoke)).Invoke();
        var sortDeadline = DateTime.UtcNow.AddSeconds(3);
        while (_sortColumn != 2 && DateTime.UtcNow < sortDeadline) await Task.Delay(25);
        Require((long)_visibleRows[0].Values[2]! == 205, "Keyboard/invoke header sorting failed.");
        MoveColumn(2, 0);
        Require(table.CellAt(0, 0)?.CellValue == "205", "Accessible cell order did not follow reordered columns.");
        _pageIndex = 1; RefreshResultTable();
        Require(grid!.RowCount == 5 && table.CellAt(4, 0)?.CellValue == "1", "Accessible result page dimensions are stale.");
        checks.Add(new { route = "accessible_table_grid_headers_cells_sort_reorder_paging", success = true, cellsKeyboardFocusable = true, tabNavigation = "once" });

        // The forced compatibility surface exercises the same coordinate data without requiring a driver fault.
        var layer = new PlotDrawingLayer(Colors.Teal, [0, .25, .5, .75, 1]);
        var compatibility = new GpuPlotSurface(new[] { layer }, 1, "Compatibility plot", useCompatibilityRendering: true);
        var gpu = new GpuPlotSurface(new[] { layer }, 1, "GPU plot");
        var host = new StackPanel(); host.Children.Add(compatibility); host.Children.Add(gpu);
        _resultHost.Children.Clear(); _resultHost.Children.Add(host);
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while ((!compatibility.UsesCompatibilityRenderer || (!gpu.UsesWin2D && !gpu.UsesCompatibilityRenderer)) && DateTime.UtcNow < deadline) await Task.Delay(25);
        Require(compatibility.UsesCompatibilityRenderer && (gpu.UsesWin2D || gpu.UsesCompatibilityRenderer), "Plot renderer did not attach or fall back.");
        checks.Add(new { route = "plot_win2d_and_compatibility_renderer", success = true, renderer = gpu.UsesWin2D ? "win2d" : "xaml", renderedFrames = gpu.DrawnFrames });
        await NavigateAsync("plot");
        _query.Text = "fox";
        await RunAnalysisAsync();
        // The chart now deliberately restores its view instead of resetting on navigation.
        _plotStyle.SelectedIndex = 0;
        // Item containers are generated during layout, including in a hidden smoke window.
        _plotContent.UpdateLayout();
        var plotList = _plotContent.Children.OfType<ListView>().Single();
        plotList.ApplyTemplate(); plotList.UpdateLayout();
        Require(plotList.Items.Count == _orderedPlots.Count && plotList.ItemsPanelRoot is ItemsStackPanel, "Plot list virtualization is missing.");
        checks.Add(new { route = "plot_virtualized_document_containers", success = true, documents = plotList.Items.Count });
        await RunReadingChartSmokeAsync(checks);
        await RunPlotInteractionSmokeAsync(checks);
    }
}
