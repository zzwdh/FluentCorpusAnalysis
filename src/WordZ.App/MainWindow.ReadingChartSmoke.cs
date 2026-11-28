using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunReadingChartSmokeAsync(List<object> checks)
    {
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        var originalSettings = _settings;
        var originalPlot = _plotPreferences;
        try
        {
            await NavigateAsync("library");
            var priorSelection = _libraryList!.SelectedItems.OfType<ListViewItem>().ToArray();
            SaveDesktopPreferences(_settings with { Theme = "contrast" });
            _libraryList.ApplyTemplate(); _libraryList.UpdateLayout();
            await Task.Delay(50);
            var libraryItem = _libraryList.Items.OfType<ListViewItem>().First();
            _libraryList.ScrollIntoView(libraryItem); _libraryList.UpdateLayout();
            _libraryList.SelectedItems.Clear();
            _libraryList.SelectedItems.Add(libraryItem);
            _libraryList.UpdateLayout();
            await Task.Delay(50);
            Require(SmokeLogicalElements(libraryItem).OfType<TextBlock>().All(block => block.Opacity == 1
                    && block.Foreground is SolidColorBrush brush && brush.Color == ReadingBrush("WordZSelectedTextBrush").Color)
                && libraryItem.BorderThickness.Bottom == 3,
                "Selected library names and descriptions did not use the paired high-contrast text color and thicker outline: "
                    + $"selected={libraryItem.IsSelected}, border={libraryItem.BorderThickness.Bottom}; "
                    + string.Join("; ", SmokeLogicalElements(libraryItem).OfType<TextBlock>().Select(block => $"{block.Text}: opacity={block.Opacity}, color={(block.Foreground as SolidColorBrush)?.Color}")));
            _libraryList.SelectedItems.Clear();
            foreach (var selectedItem in priorSelection) _libraryList.SelectedItems.Add(selectedItem);
            SaveDesktopPreferences(originalSettings);
            checks.Add(new { route = "reading_library_selected_primary_secondary_text_and_outline", success = true });
            await NavigateAsync("frequency");
            Require(SmokeLogicalElements(_analysisActionBar).Contains(_run) && !SmokeLogicalElements(_analysisOptionsHost).Contains(_run),
                "The primary analysis action must stay outside the advanced settings flyout.");
            Require(SmokeLogicalElements(_analysisOptionsHost).Contains(_minFrequency) && !SmokeLogicalElements(_analysisPrimaryControls).Contains(_minFrequency),
                "Less-used result filters must remain available in analysis settings.");
            _analysisCommandLayout.Width = 600; _analysisCommandLayout.UpdateLayout();
            await Task.Yield();
            Require(Grid.GetRow(_analysisActionBar) == 1 && _run.IsEnabled, "Narrow analysis commands did not move to a visible action row.");
            _analysisCommandLayout.Width = 980; _analysisCommandLayout.UpdateLayout();
            await Task.Yield();
            Require(Grid.GetRow(_analysisActionBar) == 0, "Wide analysis commands did not return beside the primary inputs.");
            _analysisCommandLayout.Width = double.NaN;
            checks.Add(new { route = "reading_primary_actions_and_collapsed_analysis_filters", success = true, narrowWidth = 600, wideWidth = 980 });

            await NavigateAsync("kwic");
            var kwicInputs = SmokeLogicalElements(_analysisPrimaryControls).ToArray();
            Require(kwicInputs.Contains(_contextSize) && kwicInputs.Contains(_contextUnit),
                "KWIC context size and unit must be available in the search bar.");
            foreach (var width in new[] { 600, 980 })
            {
                _analysisCommandLayout.Width = width;
                _analysisCommandLayout.UpdateLayout();
                await Task.Yield();
                foreach (var control in new Control[] { _contextSize, _contextUnit })
                {
                    var position = control.TransformToVisual(_analysisCommandLayout).TransformPoint(new(0, 0));
                    Require(control.IsEnabled && control.ActualWidth > 0 && position.X >= 0 &&
                        position.X + control.ActualWidth <= width + 1 && !string.IsNullOrEmpty(AutomationProperties.GetName(control)),
                        "The KWIC context controls must fit the search bar and have accessible labels.");
                }
            }
            _analysisCommandLayout.Width = double.NaN;
            checks.Add(new { route = "kwic_context_controls_in_search_bar", success = true });

            await NavigateAsync("ngram");
            var sequenceInputs = SmokeLogicalElements(_analysisPrimaryControls).ToArray();
            Require(sequenceInputs.Contains(_targetScope) && sequenceInputs.Contains(_n) &&
                sequenceInputs.Contains(_minFrequency) && sequenceInputs.Contains(_minRange) && sequenceInputs.Contains(_rangeUnit),
                "NGram must show the scope, sequence size and range filters in the same command area.");
            ShowTableResults(new ResultColumn[] { new("Sequence", 390), new("Frequency", 110) }, new ResultRow[] { new(["red fox", 2L]) });
            var resultToolbar = (Grid)_rowFilter.Parent;
            resultToolbar.Width = 900; resultToolbar.UpdateLayout();
            await Task.Yield();
            Require(Grid.GetRow(_rowFilter) == 0 && _rowFilter.ActualWidth > 250,
                "The result filter did not grow into the available toolbar space.");
            resultToolbar.Width = 560; resultToolbar.UpdateLayout();
            await Task.Yield();
            Require(Grid.GetRow(_rowFilter) == 1 && Grid.GetColumnSpan(_rowFilter) == 3 && _rowFilter.ActualWidth > 500,
                "The result filter did not get a full-width row when the toolbar narrowed.");
            resultToolbar.Width = double.NaN;

            await NavigateAsync("cluster");
            var queryInput = (FrameworkElement)_query.Parent;
            var queryBar = (Grid)queryInput.Parent;
            var queryControls = SmokeLogicalElements(queryBar).ToArray();
            Require(queryControls.Contains(_searchMode) && queryControls.Contains(_wholeWord) && queryControls.Contains(_caseSensitive) &&
                SmokeLogicalElements(_analysisPrimaryControls).Contains(_nodePosition), "The Cluster query controls are not visible in the command area.");
            queryBar.Width = 980; queryBar.UpdateLayout();
            await Task.Yield();
            Require(Grid.GetColumnSpan(queryInput) == 1 && _query.ActualWidth > 340,
                "The Cluster query did not grow beyond the original fixed width.");
            queryBar.Width = 550; queryBar.UpdateLayout();
            await Task.Yield();
            Require(Grid.GetColumnSpan(queryInput) == 2 && _query.ActualWidth > 500,
                "The Cluster query did not span the compact bar.");
            queryBar.Width = double.NaN;
            checks.Add(new { route = "sequence_search_and_responsive_result_filter", success = true });

            await NavigateAsync("frequency");

            SaveDesktopPreferences(_settings with { Theme = "light", ReadingFontSize = 18, ReadingDensity = "compact" });
            CheckReadingContrast();
            ShowTableResults(new ResultColumn[] { new("Rank", 80), new("Word", 180), new("Frequency", 100) }, new ResultRow[] { new([1, "reading sample", 1L]) });
            var text = (TextBlock)((AccessibleResultTable)_resultList).CellAt(0, 1)!.Content;
            Require(text.FontSize == 18 && text.Opacity == 1, "The reading size did not reach result cells with full-opacity text.");
            SaveDesktopPreferences(_settings with { ReadingFontSize = 16 });
            ShowTableResults(new ResultColumn[] { new("Rank", 80), new("Word", 180), new("Frequency", 100) }, new ResultRow[] { new([1, "recreated reading sample", 1L]) });
            text = (TextBlock)((AccessibleResultTable)_resultList).CellAt(0, 1)!.Content;
            ConfigureAccessibility(_body);
            Require(text.FontSize == 16, "Recreated result cells were scaled a second time by the general reading traversal.");
            SaveDesktopPreferences(_settings with { ReadingFontSize = 14 });
            Require(text.FontSize == 14, "Decreasing reading size did not restore the exact selected size.");
            SaveDesktopPreferences(_settings with { ReadingFontSize = 18 });
            Require(text.FontSize == 18, "Repeated reading-size changes accumulated an extra scale factor.");
            var compactHeight = _resultList.Items.OfType<ListViewItem>().First().MinHeight;
            var lightText = ReadingBrush("WordZTextBrush").Color;
            SaveDesktopPreferences(_settings with { Theme = "dark", ReadingDensity = "comfortable" });
            CheckReadingContrast();
            await Task.Yield();
            Require(_resultList.Items.OfType<ListViewItem>().First().MinHeight > compactHeight,
                "Comfortable density did not increase result row space.");
            if (!WindowsIntegration.HighContrast)
                Require(ReadingBrush("WordZTextBrush").Color != lightText, "Light and dark reading palettes did not update existing brushes.");
            SaveDesktopPreferences(_settings with { Theme = "contrast" });
            CheckReadingContrast();
            _resultList.SelectedIndex = 0;
            await Task.Yield();
            Require(ReadingHighContrast && ((SolidColorBrush)text.Foreground).Color == ReadingBrush("WordZSelectedTextBrush").Color,
                "High-contrast selected cells did not use the paired selected-text color.");
            Require(AppSettings.Load(_dataDirectory) is { Theme: "contrast", ReadingFontSize: 18, ReadingDensity: "comfortable" },
                "Reading preferences did not survive a settings reload.");
            checks.Add(new { route = "reading_live_theme_size_density_selection_and_persistence", success = true, themes = new[] { "light", "dark", "contrast" }, readingSize = 18 });
            SaveDesktopPreferences(originalSettings);

            await NavigateAsync("plot");
            _query.Text = "fox"; _plotQueries.Text = "climate";
            await RunAnalysisAsync();
            Require(_plotDocuments.Count > 0 && LayersOf(_plotDocuments[0]).Count >= 2, "Overlay queries were not available for chart interaction verification.");
            _plotStyle.SelectedIndex = 1; _plotSort.SelectedIndex = 1; _plotBinCount.Value = 7; _plotEqualLength.IsChecked = false;
            CommitPlotPreferences(_plotPreferences with { Scale = "shared",
                Palette = "accessible", LayerHeight = 48, LineWidth = 3, LabelSize = 16, ShowLegend = true, ShowTicks = true, HiddenQueries = [] });
            Require(_plotSharedPeak is > 0 && _plotStyle.SelectedIndex == 1 && PlotBins == 7, "The histogram shared scale or persisted display did not apply.");
            var expectedPeak = _plotSharedPeak;
            await NavigateAsync("frequency"); await NavigateAsync("plot");
            Require(_plotPreferences is { Display: 1, Sort: 1, Bins: 7, EqualLength: false, Scale: "shared", LayerHeight: 48, LineWidth: 3, LabelSize: 16 }
                && _plotStyle.SelectedIndex == 1 && _plotSharedPeak == expectedPeak,
                "Chart style, display, and comparison scale changed when the analysis page was restored.");
            var legend = (Panel)_plotContent.Children.First(element => Grid.GetRow((FrameworkElement)element) == 0);
            ToggleButton QueryButton(int ordinal) => SmokeLogicalElements(legend).OfType<ToggleButton>().Single(button => AutomationProperties.GetAutomationId(button) == "plot-query-" + ordinal);
            var secondQuery = _plotDocuments.SelectMany(LayersOf).Select(layer => layer.Query).Distinct().ElementAt(1);
            ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(QueryButton(2)).GetPattern(PatternInterface.Toggle)).Toggle();
            Require(_plotPreferences.HiddenQueries.Contains(secondQuery, StringComparer.Ordinal), "Toggling a chart legend through accessibility did not hide its query.");
            legend = (Panel)_plotContent.Children.First(element => Grid.GetRow((FrameworkElement)element) == 0);
            ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(QueryButton(1)).GetPattern(PatternInterface.Toggle)).Toggle();
            Require(_plotPreferences.HiddenQueries.Length == 1, "The chart legend allowed every query to become hidden.");
            legend = (Panel)_plotContent.Children.First(element => Grid.GetRow((FrameworkElement)element) == 0);
            ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(QueryButton(2)).GetPattern(PatternInterface.Toggle)).Toggle();
            Require(!_plotPreferences.HiddenQueries.Contains(secondQuery, StringComparer.Ordinal), "The chart legend could not restore a hidden query.");
            CommitPlotPreferences(_plotPreferences with { ShowLegend = false, ShowTicks = false, PositionUnit = "token" });
            Require(((FrameworkElement)_plotContent.Children.First(element => Grid.GetRow((FrameworkElement)element) == 0)).Visibility == Visibility.Collapsed,
                "The chart legend visibility preference was ignored.");
            var reloaded = PlotPreferences.Load(_dataDirectory);
            Require(!reloaded.ShowLegend && !reloaded.ShowTicks && reloaded.PositionUnit == "token" && reloaded.Scale == "shared",
                "Chart presentation preferences did not survive a settings reload.");
            checks.Add(new { route = "chart_saved_style_shared_scale_page_restore_and_accessible_legend", success = true, bins = 7, sharedPeak = expectedPeak });

            var renderLayers = new[] { new PlotDrawingLayer(Colors.Teal, [], [1, 2], "1"), new PlotDrawingLayer(Colors.Blue, [], [2, 8], "2") };
            var style = new PlotSurfaceStyle(LayerHeight: 48, LineWidth: 3, AxisColor: Colors.White, SharedPeak: 8, HighContrast: true, LabelSize: 16);
            var compatibility = new GpuPlotSurface(renderLayers, .5, "Styled compatibility plot", true, style);
            var gpu = new GpuPlotSurface(renderLayers, .5, "Styled GPU plot", style: style);
            var host = new StackPanel(); host.Children.Add(compatibility); host.Children.Add(gpu);
            _resultHost.Children.Clear(); _resultHost.Children.Add(host); host.UpdateLayout();
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while ((!compatibility.UsesCompatibilityRenderer || (!gpu.UsesWin2D && !gpu.UsesCompatibilityRenderer)) && DateTime.UtcNow < deadline) await Task.Delay(25);
            foreach (var surface in new[] { compatibility, gpu })
            {
                Require(surface.PeakForLayer(0) == 8 && surface.PeakForLayer(1) == 8,
                    "The renderer did not use the shared histogram maximum across layers.");
                Require(surface.LayerIndexAt(6 + 60 + 24) == 1 && surface.PositionRatioAt(surface.PlotLeft - 10) == 0
                    && Math.Abs(surface.PositionRatioAt(surface.PlotLeft + surface.PlotWidth / 2) - .5) < .0001,
                    "Styled chart hit testing no longer matches its displayed layer and horizontal coordinates.");
            }
            Require(compatibility.UsesCompatibilityRenderer && (gpu.UsesWin2D || gpu.UsesCompatibilityRenderer),
                "Styled chart rendering failed to attach.");
            checks.Add(new { route = "chart_styled_gpu_compatibility_shared_scale_and_hit_coordinates", success = true, layerHeight = 48, lineWidth = 3, sharedPeak = 8 });
        }
        finally
        {
            SaveDesktopPreferences(originalSettings);
            CommitPlotPreferences(originalPlot);
            await NavigateAsync("plot");
        }

        void CheckReadingContrast()
        {
            // User-defined system contrast colors remain authoritative; these assertions
            // check the three app-provided palettes when Windows has not overridden them.
            if (WindowsIntegration.HighContrast) return;
            foreach (var background in new[] { "WordZPageBrush", "WordZSurfaceBrush" })
                foreach (var foreground in new[] { "WordZTextBrush", "WordZSecondaryTextBrush" })
                    Require(SmokeContrast(ReadingBrush(foreground).Color, ReadingBrush(background).Color) >= 4.5,
                        $"Reading text contrast is below 4.5 in {_settings.Theme}: {foreground}/{background}.");
            Require(SmokeContrast(ReadingBrush("WordZSelectedTextBrush").Color, ReadingBrush("WordZSelectedBrush").Color) >= 4.5,
                "Selected text contrast is below 4.5.");
        }
    }

    private static double SmokeContrast(Windows.UI.Color first, Windows.UI.Color second)
    {
        static double Linear(byte channel) { var value = channel / 255d; return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4); }
        static double Luminance(Windows.UI.Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        var left = Luminance(first); var right = Luminance(second);
        return (Math.Max(left, right) + .05) / (Math.Min(left, right) + .05);
    }

    private static IEnumerable<FrameworkElement> SmokeLogicalElements(FrameworkElement element)
    {
        yield return element;
        IEnumerable<FrameworkElement> children = element switch
        {
            Panel panel => panel.Children.OfType<FrameworkElement>(),
            Border { Child: FrameworkElement child } => new FrameworkElement[] { child },
            ContentControl { Content: FrameworkElement child } => new FrameworkElement[] { child },
            _ => Array.Empty<FrameworkElement>()
        };
        foreach (var child in children)
            foreach (var descendant in SmokeLogicalElements(child)) yield return descendant;
    }
}
