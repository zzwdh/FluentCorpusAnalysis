using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WordZ.Core.Analysis;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunPlotInteractionSmokeAsync(List<object> checks)
    {
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        await NavigateAsync("plot");
        var originalPreferences = _plotPreferences;
        var originalDocuments = _plotDocuments;
        try
        {
            var document = new TextDocument("plot-tooltip-short-token", "short-token.txt", "a b");
            var first = new TextMatch(document.Id, document.Name, 0, 1, 0, 1);
            var second = new TextMatch(document.Id, document.Name, 2, 1, 1, 1);
            var a = new PlotLayer("visible-a", new TextMatch[] { first });
            var b = new PlotLayer("hidden-b", new TextMatch[] { second });
            var plot = new PlotDocument(document, new TextMatch[] { first, second }, new PlotLayer[] { a, b },
                2, new int[] { 0, 2 }, new int[] { 1, 3 });
            ShowPlotResults(new PlotDocument[] { plot });
            _plotStyle.SelectedIndex = 1; _plotBinCount.Value = 100;
            CommitPlotPreferences(_plotPreferences with { HiddenQueries = [], LabelSize = 18, ShowLegend = true, ShowTicks = true });
            await VerifyRealizedPlotAsync(plot);
            _plotStyle.SelectedIndex = 0;
            await VerifyRealizedPlotAsync(plot);
            _plotStyle.SelectedIndex = 1;
            await VerifyRealizedPlotAsync(plot);
            checks.Add(new { route = "chart_realized_barcode_and_histogram_template_visuals_stable_after_layout", success = true });
            Require(PlotStats(plot, a).Bins.Count == 2 && PlotHoverBucket(plot, a, 1) == 1,
                "A short document did not cap tooltip indexing to its actual histogram bins.");
            Require(BuildPlotHoverText(plot, a, 1).Contains("2/2", StringComparison.Ordinal)
                && BuildPlotHoverText(plot, a, 1).Contains("[1, 2)", StringComparison.Ordinal)
                && PlotHoverBucket(plot, a, .51) == PlotHoverBucket(plot, a, .99),
                "Histogram hover details did not report the actual bin count and source token interval.");

            var characters = new TextDocument("plot-tooltip-short-character", "characters.txt", "xy");
            var characterMatch = new TextMatch(characters.Id, characters.Name, 1, 1, -1, 0);
            var characterLayer = new PlotLayer("characters", new TextMatch[] { characterMatch });
            var characterPlot = new PlotDocument(characters, new TextMatch[] { characterMatch }, new PlotLayer[] { characterLayer });
            var characterTip = BuildPlotHoverText(characterPlot, characterLayer, 1);
            Require(characterTip.Contains("2/2", StringComparison.Ordinal) && characterTip.Contains("[1, 2)", StringComparison.Ordinal)
                && (characterTip.Contains("字符", StringComparison.Ordinal) || characterTip.Contains("Character", StringComparison.Ordinal)),
                "Character-coordinate fallback was labelled as tokens or indexed beyond its actual bins.");
            checks.Add(new { route = "chart_short_document_histogram_hover_actual_bins_and_character_units", success = true, requestedBins = 100, actualBins = 2 });

            var recyclePlots = Enumerable.Range(0, 40).Select(index =>
            {
                var source = new TextDocument("plot-recycle-" + index, $"recycle-{index:00}.txt", "a b");
                var match = new TextMatch(source.Id, source.Name, index % 2 == 0 ? 0 : 2, 1, index % 2, 1);
                var layer = new PlotLayer("recycle-query", new TextMatch[] { match });
                return new PlotDocument(source, new TextMatch[] { match }, new PlotLayer[] { layer }, 2, new int[] { 0, 2 }, new int[] { 1, 3 });
            }).ToArray();
            ShowPlotResults(recyclePlots);
            var recycleList = _plotContent.Children.OfType<ListView>().Single();
            await VerifyRealizedPlotAsync(recyclePlots[0]);
            var viewport = PlotSmokeVisualElements(recycleList).OfType<ScrollViewer>().First();
            Require(viewport.ScrollableHeight > 0 && PlotSmokeVisualElements(recycleList).OfType<GpuPlotSurface>().Count() < recyclePlots.Length,
                "The recycling verification did not create an overflowing, virtualized plot viewport.");
            var lastScroll = await ScrollPlotViewportAsync(recycleList, viewport, recyclePlots.Length - 1, toEnd: true);
            await VerifyRealizedPlotAsync(recyclePlots[^1], recyclePlots.Length - 1);
            var firstScroll = await ScrollPlotViewportAsync(recycleList, viewport, 0, toEnd: false);
            await VerifyRealizedPlotAsync(recyclePlots[0]);
            checks.Add(new { route = "chart_virtualized_template_recycling_last_document_and_return", success = true,
                documents = recyclePlots.Length, lastScroll, firstScroll });
            ShowPlotResults(new PlotDocument[] { plot });
            await VerifyRealizedPlotAsync(plot);

            var plotList = _plotContent.Children.OfType<ListView>().Single();
            plotList.ApplyTemplate(); plotList.UpdateLayout(); plotList.SelectedIndex = 0;
            await Task.Yield(); plotList.UpdateLayout();
            Require(plotList.ContainerFromIndex(0) is ListViewItem { BorderThickness.Left: 3 },
                "The selected chart document did not gain a thicker visible outline.");
            plotList.SelectedIndex = -1;
            Require(plotList.ContainerFromIndex(0) is ListViewItem { BorderThickness.Left: 1 },
                "The chart selection outline did not return to its unselected width.");
            checks.Add(new { route = "chart_selection_outline_non_color_indicator", success = true });

            CommitPlotPreferences(_plotPreferences with { HiddenQueries = new string[] { "hidden-b" } });
            _plotStyle.SelectedIndex = 2;
            var visibleTable = PlotTable(visibleOnly: true); var exportTable = PlotTable();
            Require(visibleTable.Rows.Count == 1 && (string)visibleTable.Rows[0].Values[1]! == "visible-a" && exportTable.Rows.Count == 2,
                "The statistics view did not match visible queries, or the existing complete export scope changed.");
            var tableHost = (Grid)_plotContent.Children.OfType<ScrollViewer>().Single().Content;
            var table = tableHost.Children.OfType<AccessibleResultTable>().Single();
            table.ApplyTemplate(); table.UpdateLayout();
            var tableDeadline = DateTime.UtcNow.AddSeconds(3);
            while (table.CellAt(0, 1) is null && DateTime.UtcNow < tableDeadline) { await Task.Delay(25); table.UpdateLayout(); }
            await Task.Delay(150); table.UpdateLayout();
            Require(table.Items.Count == 1 && table.Headers().OfType<TextBlock>().All(header => header.FontSize == 18)
                && table.CellAt(0, 1)?.Content is TextBlock { FontSize: 18 },
                "Chart label size did not reach the statistics table headers and cells.");
            var tableContainer = table.ContainerFromIndex(0) as ListViewItem;
            Require(tableContainer is { ContentTemplateRoot: ContentControl { Content: StackPanel } }
                && ReferenceEquals(table.ItemFromContainer(tableContainer), table.Items[0])
                && table.ItemFromContainer(tableContainer) is ResultRow mappedRow && (string)mappedRow.Values[1]! == "visible-a"
                && PlotSmokeVisualElements(tableContainer).OfType<TextBlock>().Any(block => block.Text == "visible-a" && block.ActualWidth > 0 && block.ActualHeight > 0),
                "The statistics cells existed only as detached content instead of visible template-root children. " + PlotContainerDiagnostic(tableContainer));
            checks.Add(new { route = "chart_statistics_visible_query_filter_label_size_and_export_scope", success = true, visibleRows = 1, exportRows = 2, labelSize = 18 });
        }
        finally
        {
            CommitPlotPreferences(originalPreferences);
            ShowPlotResults(originalDocuments);
        }

        async Task VerifyRealizedPlotAsync(PlotDocument expected, int itemIndex = 0)
        {
            var list = _plotContent.Children.OfType<ListView>().Single();
            list.ApplyTemplate(); list.UpdateLayout();
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline)
            {
                if (list.ContainerFromIndex(itemIndex) is ListViewItem realized
                    && PlotSmokeVisualElements(realized).OfType<GpuPlotSurface>().Any()) break;
                await Task.Delay(25); list.UpdateLayout();
            }
            // Check after a later layout frame as well: WinUI must not overwrite our content
            // when its ContentPresenter finishes applying the item template.
            await Task.Delay(150); list.UpdateLayout();
            var container = list.ContainerFromIndex(itemIndex) as ListViewItem;
            Require(container is not null && ReferenceEquals(list.Items[itemIndex], expected)
                && ReferenceEquals(list.ItemFromContainer(container), expected)
                && container.ContentTemplateRoot is ContentControl { Content: StackPanel },
                "The virtualized chart row lost its data item or explicit item-template content. " + PlotContainerDiagnostic(container));
            var visuals = PlotSmokeVisualElements(container!).ToArray();
            Require(visuals.OfType<TextBlock>().Any(block => block.Text.Contains(expected.Document.Name, StringComparison.Ordinal) && block.ActualHeight > 0)
                && visuals.OfType<GpuPlotSurface>().Any(surface => surface.ActualHeight >= 84 && surface.ActualWidth > 0)
                && visuals.OfType<Canvas>().Any(canvas => canvas.ActualHeight > 0),
                "The chart document title, drawing surface, and ticks were not present in the live visual tree after layout. " + PlotContainerDiagnostic(container));
        }

        async Task<string> ScrollPlotViewportAsync(ListView list, ScrollViewer viewport, int itemIndex, bool toEnd)
        {
            // ScrollIntoView may enqueue an animated bring-into-view request which never
            // advances in a hidden verification window. Drive the real viewport without
            // animation as well, and recalculate the target as virtualized row sizes settle.
            list.ScrollIntoView(list.Items[itemIndex], ScrollIntoViewAlignment.Leading);
            list.UpdateLayout();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            var accepted = false; var attempts = 0;
            while (DateTime.UtcNow < deadline)
            {
                viewport.UpdateLayout();
                var target = toEnd ? viewport.ScrollableHeight : 0;
                accepted |= viewport.ChangeView(null, target, null, disableAnimation: true);
                attempts++;
                await Task.Delay(25); list.UpdateLayout();
                var settledTarget = toEnd ? viewport.ScrollableHeight : 0;
                if (Math.Abs(viewport.VerticalOffset - settledTarget) <= 1.5
                    && list.ContainerFromIndex(itemIndex) is ListViewItem container
                    && PlotSmokeVisualElements(container).OfType<GpuPlotSurface>().Any()) break;
            }
            var expectedOffset = toEnd ? viewport.ScrollableHeight : 0;
            var diagnostic = $"index={itemIndex}; toEnd={toEnd}; changeAccepted={accepted}; attempts={attempts}; Offset={viewport.VerticalOffset}; Target={expectedOffset}; Extent={viewport.ExtentHeight}; Viewport={viewport.ViewportHeight}; Scrollable={viewport.ScrollableHeight}; Loaded={list.IsLoaded}; Visibility={list.Visibility}; "
                + PlotContainerDiagnostic(list.ContainerFromIndex(itemIndex) as ListViewItem);
            Require(Math.Abs(viewport.VerticalOffset - expectedOffset) <= 1.5,
                "The hidden-window chart viewport did not reach the requested non-animated scroll position. " + diagnostic);
            Require(list.ContainerFromIndex(itemIndex) is ListViewItem containerAtTarget
                && PlotSmokeVisualElements(containerAtTarget).OfType<GpuPlotSurface>().Any(),
                "The chart viewport reached the requested offset, but its target row did not realize drawing content. " + diagnostic);
            return diagnostic;
        }
    }

    private static IEnumerable<DependencyObject> PlotSmokeVisualElements(DependencyObject element)
    {
        yield return element;
        var count = VisualTreeHelper.GetChildrenCount(element);
        for (var index = 0; index < count; index++)
            foreach (var descendant in PlotSmokeVisualElements(VisualTreeHelper.GetChild(element, index))) yield return descendant;
    }

    private static string PlotContainerDiagnostic(ListViewItem? container)
    {
        if (container is null) return "container=null";
        var root = container.ContentTemplateRoot;
        var rootContent = root is ContentControl control ? control.Content : null;
        return $"container={container.GetType().FullName}; Content={container.Content?.GetType().FullName ?? "null"}; TemplateRoot={root?.GetType().FullName ?? "null"}; RootContent={rootContent?.GetType().FullName ?? "null"}; Template={container.ContentTemplate?.GetType().FullName ?? "null"}; Size={container.ActualWidth}x{container.ActualHeight}; VisualClasses="
            + string.Join(",", PlotSmokeVisualElements(container).Select(node => node.GetType().Name).Distinct());
    }
}
