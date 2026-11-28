using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunAuditResultsSmokeAsync(List<object> checks, string directory)
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }

        await NavigateAsync("frequency");
        _corpusOverview = null;
        var measurePerformance = Environment.GetEnvironmentVariable("WORDZ_AUDIT_PERFORMANCE") == "1";
        var rowCount = measurePerformance ? 80_000 : 405;
        var trials = measurePerformance ? 10 : 0;
        ShowTableResults(new ResultColumn[] { new("Rank", 80), new("Word", 180), new("Frequency", 110) },
            Enumerable.Range(1, rowCount).Select(index => new ResultRow(
                [index, "term-" + index.ToString("D6", CultureInfo.InvariantCulture), (long)index])).ToArray());
        var table = (AccessibleResultTable)_resultList;
        Require(table.CellAt(0, _columnOrder.IndexOf(0))?.Content is TextBlock { TextAlignment: TextAlignment.Center } &&
            table.CellAt(0, _columnOrder.IndexOf(1))?.Content is TextBlock { TextAlignment: TextAlignment.Center } &&
            _tableHeader.Children.OfType<Grid>().All(cell =>
                cell.Children[0] is Button { HorizontalContentAlignment: HorizontalAlignment.Center }),
            "Tabular result headers and values must be centered.");
        var shortText = MeasureNonKwicResultColumnWidths(_columns, new ResultRow[] { new([1, "fox", 2L]) }, ResultHeaderActionPadding);
        var longText = MeasureNonKwicResultColumnWidths(_columns, new ResultRow[] { new([1, new string('W', 36), 2L]) }, ResultHeaderActionPadding);
        Require(longText[1] > shortText[1] + 100 && longText[0] == shortText[0] && longText[2] == shortText[2],
            "Column sizing did not adapt to longer text while maintaining the other columns.");
        _sortColumn = 2; _sortDescending = true;
        _rowFilter.Text = "term-";
        RefreshResultTable();
        var view = _visibleRows;
        var provider = (IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(_nextResultPage).GetPattern(PatternInterface.Invoke);
        provider.Invoke();
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (_pageIndex != 1 && DateTime.UtcNow < deadline) await Task.Delay(10);
        Require(_pageIndex == 1 && ReferenceEquals(view, _visibleRows), "Paging rebuilt the filtered/sorted result view.");
        Require(((ResultRow)((ListViewItem)_resultList.Items[0]).Tag).Values[2] is long frequency && frequency == rowCount - PageSize,
            "Paging did not preserve numeric sort order.");
        MoveColumn(2, 0);
        ResizeColumn(2, 20);
        Require(ReferenceEquals(view, _visibleRows), "Changing columns rebuilt the result view.");

        // The full refresh still executes the pre-optimization filter/sort path. Compare it
        // with the page renderer on the same rows and controls, alternating trial order.
        RefreshResultTable(); RenderResultPage();
        var fullRefresh = new List<(double Milliseconds, long Bytes)>();
        var pageRefresh = new List<(double Milliseconds, long Bytes)>();
        for (var trial = 0; trial < trials; trial++)
        {
            _pageIndex = trial + 2;
            if (trial % 2 == 0)
            { fullRefresh.Add(await MeasureAuditUiActionAsync(RefreshResultTable)); pageRefresh.Add(await MeasureAuditUiActionAsync(RenderResultPage)); }
            else
            { pageRefresh.Add(await MeasureAuditUiActionAsync(RenderResultPage)); fullRefresh.Add(await MeasureAuditUiActionAsync(RefreshResultTable)); }
        }

        var priorExport = new List<(double Milliseconds, long Bytes)>();
        var singleExport = new List<(double Milliseconds, long Bytes)>();
        TabularExportSnapshot PriorExport()
        {
            var columns = _columnOrder.Select(index => _columns[index]).ToArray();
            var rows = _visibleRows.Select(row => new ResultRow(_columnOrder.Select(index => row.Values[index]).ToArray())).ToArray();
            return TabularExportSnapshot.Create(columns, rows);
        }
        TabularExportSnapshot SingleExport() => TabularExportSnapshot.Create(_columns, _visibleRows, _columnOrder);
        var prior = PriorExport(); var current = SingleExport();
        Require(prior.Columns.SequenceEqual(current.Columns) && prior.Rows.Count == current.Rows.Count &&
            prior.Rows.Zip(current.Rows).All(pair => pair.First.SequenceEqual(pair.Second)), "The single export snapshot changed values or column order.");
        for (var trial = 0; trial < trials; trial++)
        {
            if (trial % 2 == 0)
            { priorExport.Add(MeasureAuditAction(() => GC.KeepAlive(PriorExport()))); singleExport.Add(MeasureAuditAction(() => GC.KeepAlive(SingleExport()))); }
            else
            { singleExport.Add(MeasureAuditAction(() => GC.KeepAlive(SingleExport()))); priorExport.Add(MeasureAuditAction(() => GC.KeepAlive(PriorExport()))); }
        }
        var originalValue = current.Rows[0][0];
        _columnOrder.Reverse();
        _rowFilter.Text = "term-000001";
        deadline = DateTime.UtcNow.AddSeconds(3);
        while ((_visibleRows.Count != 1 || _pageIndex != 0) && DateTime.UtcNow < deadline) await Task.Delay(10);
        Require(_visibleRows.Count == 1 && _pageIndex == 0 && !ReferenceEquals(view, _visibleRows), "Filtering reused an obsolete view or page index.");
        Require(current.Rows.Count == rowCount && Equals(current.Rows[0][0], originalValue), "Pending export changed after changing the result view.");
        if (measurePerformance)
        {
            var report = new
            {
                scope = "Same-process UI microbenchmark; filter/order and page-control construction included; asynchronous layout, file picker and disk IO excluded.",
                pagingProtocol = "Alternating balanced order; dispatcher drain and managed GC before each sample, outside timing. Raw samples retained; no latency threshold.",
                rows = rowCount, columns = 3, trials, pageSize = PageSize,
                allocationScope = "Managed allocation on the UI thread; native allocations and peak working set are not measured.",
                paging = new { fullRebuild = AuditMedian(fullRefresh), reusedView = AuditMedian(pageRefresh) },
                exportPreparation = new { priorProjectionAndSnapshot = AuditMedian(priorExport), singleSnapshot = AuditMedian(singleExport) }
            };
            await File.WriteAllTextAsync(Path.Combine(directory, "audit-results-performance.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
        checks.Add(new { route = "audit_result_view_paging_filter_and_export_snapshot", success = true, rows = rowCount });

        await NavigateAsync("ngram");
        ResultColumn[] singleDocumentColumns = [new("Sequence", 390), new("Frequency", 110), new("Range (documents)", 145, HiddenByDefault: true)];
        ResultRow[] sequenceRows = [new(["red fox", 2L, 1L])];
        ShowTableResults(singleDocumentColumns, sequenceRows);
        Require(_columnOrder.Count == 2 && ((AccessibleResultTable)_resultList).TableColumnCount == 2,
            "The single-document Range was visible by default.");
        SetResultDocumentRangeVisibility(true);
        ShowTableResults(singleDocumentColumns, sequenceRows);
        Require(_columnOrder.Contains(2) && ((AccessibleResultTable)_resultList).TableColumnCount == 3,
            "The document Range display preference was not retained.");
        SetResultDocumentRangeVisibility(false);
        var multipleDocumentColumns = singleDocumentColumns.ToArray();
        multipleDocumentColumns[2] = multipleDocumentColumns[2] with { HiddenByDefault = false };
        ShowTableResults(multipleDocumentColumns, sequenceRows);
        Require(_columnOrder.Contains(2), "The multi-document Range was hidden.");
        checks.Add(new { route = "result_document_range_visibility", success = true });

        await NavigateAsync("kwic");
        Require(current.Rows.Count == rowCount && Equals(current.Rows[0][0], originalValue), "Pending export changed after navigation.");
        _query.Text = "climate"; await RunAnalysisAsync();
        Require(_allRows.Count > 1, "KWIC fixtures were unavailable for view invalidation.");
        var kwicTable = (AccessibleResultTable)_resultList;
        Require(kwicTable.CellAt(0, _columnOrder.IndexOf(1))?.Content is TextBlock { TextAlignment: TextAlignment.Right } &&
            kwicTable.CellAt(0, _columnOrder.IndexOf(2))?.Content is TextBlock { TextAlignment: TextAlignment.Center } &&
            kwicTable.CellAt(0, _columnOrder.IndexOf(3))?.Content is TextBlock { TextAlignment: TextAlignment.Left },
            "KWIC lost its alignment around the hit.");
        var originalRows = _allRows.Count;
        _resultList.SelectedIndex = 0;
        await ExcludeSelectedKwicRowsAsync();
        Require(_visibleRows.Count == originalRows - 1, "KWIC exclusion reused the previous view.");
        view = _visibleRows;
        ChangeResultPage(1);
        Require(ReferenceEquals(view, _visibleRows), "KWIC paging rebuilt the policy view.");
        await RestoreAllKwicRowsAsync();
        Require(_visibleRows.Count == originalRows, "KWIC restore retained an obsolete filtered view.");
        checks.Add(new { route = "audit_kwic_policy_view_invalidation", success = true });
    }

    private static (double Milliseconds, long Bytes) MeasureAuditAction(Action action)
    {
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        action();
        return (Stopwatch.GetElapsedTime(started).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - bytes);
    }

    private static async Task<(double Milliseconds, long Bytes)> MeasureAuditUiActionAsync(Action action)
    {
        // Let detached XAML controls finish unloading before comparing another page.
        await Task.Delay(30);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        await Task.Yield();
        return MeasureAuditAction(action);
    }

    private static object AuditMedian(List<(double Milliseconds, long Bytes)> values)
    {
        static double Median(IEnumerable<double> samples)
        {
            var ordered = samples.Order().ToArray();
            return (ordered[(ordered.Length - 1) / 2] + ordered[ordered.Length / 2]) / 2;
        }
        return new { medianMilliseconds = Median(values.Select(value => value.Milliseconds)),
            medianAllocatedBytes = Median(values.Select(value => (double)value.Bytes)),
            samples = values.Select(value => new { milliseconds = value.Milliseconds, allocatedBytes = value.Bytes }).ToArray() };
    }
}
