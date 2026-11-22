using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task<bool> RunLocalizationSmokeIfRequestedAsync()
    {
        var directory = Environment.GetEnvironmentVariable("CORPUSANALYSIS_LOCALIZATION_SMOKE_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return false;
        Directory.CreateDirectory(directory);
        if (Environment.GetEnvironmentVariable("WORDZ_UI_SMOKE_HEADLESS") == "1") AppWindow.Hide();
        var checks = new List<string>();
        var previousSettings = _settings;
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        try
        {
            Require(Title.StartsWith(ProductName, StringComparison.Ordinal), "New product title is missing.");
            Require(AppSettings.Load(_dataDirectory).Language is "system" or "en-US" or "zh-CN", "Language preference is invalid.");
            checks.Add("brand_and_language_preference");

            if (_documents.Count == 0) await ImportDemoAsync();
            var words = Enumerable.Range(0, 700).Select(i => "term" + (char)('a' + i / 676) + (char)('a' + i / 26 % 26) + (char)('a' + i % 26));
            await _repository.ImportDocumentAsync("Import", string.Join(' ', words));
            await RefreshCatalogAsync();
            await NavigateAsync("frequency");
            _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(choice => choice.Key == "all");
            _minFrequency.Value = 1; _minRange.Value = 1; _useStopwords.IsChecked = false;
            _query.Text = "导入 Import";
            await RunAnalysisAsync();
            Require(_lastCompletedCalculation is not null && _allRows.Count >= 700, "Baseline analysis failed: " + _notice.Message);
            _rowFilter.Text = "term";
            _sortColumn = 1; _sortDescending = false; _pageIndex = 2;
            RefreshResultTable();
            _resultList.SelectedIndex = 2;
            var rows = _allRows; var resultList = _resultList; var body = _body.Children[0];
            var selected = _resultList.SelectedItem; var columnOrder = _columnOrder.ToArray(); var widths = _columnWidths.ToArray();
            var generation = _generation;
            OpenAuxiliaryPage("settings");
            ChangeInterfaceLanguage("en-US");
            Require(UiText.IsEnglish && AppSettings.Load(_dataDirectory).Language == "en-US", "English preference was not persisted.");
            Require(ReferenceEquals(rows, _allRows) && ReferenceEquals(resultList, _resultList) && ReferenceEquals(body, _body.Children[0]), "Language switch rebuilt the analysis view or rows.");
            Require(_query.Text == "导入 Import" && _rowFilter.Text == "term" && _pageIndex == 2 && _sortColumn == 1 && !_sortDescending, "Query, filter, page or sort changed.");
            Require(ReferenceEquals(selected, _resultList.SelectedItem) && _columnOrder.SequenceEqual(columnOrder) && _columnWidths.SequenceEqual(widths), "Selection or column layout changed.");
            Require(_generation == generation && _route == "frequency", "Opening Settings changed the analysis generation or route.");
            ChangeInterfaceLanguage("zh-CN");
            CloseAuxiliaryPage();
            Require(ReferenceEquals(rows, _allRows) && _pageIndex == 2, "Returning from Settings changed the results.");
            Require(_navigation.MenuItems.OfType<NavigationViewItem>().Any(item => item.Content as string == "Collocates"), "Technical terms were translated in Chinese mode.");
            checks.Add("completed_results_query_filter_sort_paging_selection_and_columns_preserved");

            var uiLabel = new TextBlock { Text = L("导入", "Import") };
            var corpusLabel = UiText.Protect(new TextBlock { Text = "导入" });
            var userInput = new TextBox { Text = "导入", PlaceholderText = L("输入词或短语", "Enter a word or phrase") };
            var testPanel = new StackPanel(); testPanel.Children.Add(uiLabel); testPanel.Children.Add(corpusLabel); testPanel.Children.Add(userInput);
            ChangeInterfaceLanguage("en-US"); UiText.ApplyTo(testPanel);
            Require(uiLabel.Text == "Import" && corpusLabel.Text == "导入" && userInput.Text == "导入", "A data value was translated or a UI label failed to translate.");
            Require(userInput.PlaceholderText == "Enter a word or phrase", "Placeholder localization failed.");
            var nested = L("{0} · 共 {1} 项", "{0} · {1} items total", UiText.Fragment(L("已完成", "Complete")), 2);
            ChangeInterfaceLanguage("zh-CN");
            Require(UiText.Translate(nested) == "已完成 · 共 2 项", "Nested application messages did not switch language.");
            var identicalWrapper = L("{0}", "{0}", UiText.Fragment(L("就绪", "Ready")));
            ChangeInterfaceLanguage("en-US");
            Require(UiText.Translate(identicalWrapper) == "Ready", "An identity wrapper recursively resolved its own message.");
            ChangeInterfaceLanguage("zh-CN");
            checks.Add("user_text_protected_placeholders_and_nested_messages_localized");

            // Hold the actual analysis gate to make the in-flight lifecycle deterministic.
            var analysisLease = await _analysisOperations.EnterExclusiveAsync();
            Task? pending = null;
            try
            {
                pending = RunAnalysisAsync();
                var cancellation = _analysisCancellation;
                var pendingGeneration = _generation;
                Require(cancellation is not null && !pending.IsCompleted, "Analysis did not enter its queued state.");
                OpenAuxiliaryPage("settings"); ChangeInterfaceLanguage("en-US");
                Require(!cancellation!.IsCancellationRequested && ReferenceEquals(cancellation, _analysisCancellation) && _generation == pendingGeneration, "Settings or a language switch cancelled the running analysis.");
                CloseAuxiliaryPage();
            }
            finally { analysisLease.Dispose(); }
            if (pending is not null) await pending;
            Require(_lastCompletedCalculation is not null && _allRows.Count >= 700 && _run.IsEnabled && _analysisCancellation is null, "Analysis failed to finish after a language switch: " + _notice.Message);
            Require(_status.Text.Contains("target documents", StringComparison.Ordinal), "Completion status did not use the new language.");
            checks.Add("in_flight_analysis_continues_through_settings_and_language_switch");

            await NavigateAsync("plot"); _query.Text = "climate"; await RunAnalysisAsync();
            var plots = _plotDocuments; var plotPage = _body.Children[0];
            OpenAuxiliaryPage("settings"); ChangeInterfaceLanguage("zh-CN"); CloseAuxiliaryPage();
            Require(ReferenceEquals(plots, _plotDocuments) && ReferenceEquals(plotPage, _body.Children[0]), "Plot state was rebuilt on a language switch.");
            var zhSvg = BuildPlotSvg();
            ChangeInterfaceLanguage("en-US"); var enSvg = BuildPlotSvg();
            Require(zhSvg.Contains("位置", StringComparison.Ordinal) && enSvg.Contains("token position", StringComparison.Ordinal) && !enSvg.Contains("位置", StringComparison.Ordinal), "Plot export did not follow the interface language.");
            checks.Add("plot_state_and_export_language");

            Require(GlossaryCatalog.All.Count() >= 45, "The glossary does not cover the agreed analysis scope.");
            foreach (var name in new[] { "KWIC", "Collocates", "Keyness", "Lemmatization", "TTR", "STTR", "LogDice", "MI", "T-score", "Chi-square" })
                Require(GlossaryCatalog.Find(name) is not null, "Missing glossary entry: " + name);
            OpenAuxiliaryPage("glossary");
            Require(_auxiliaryContent.Children.Count > 0 && _route == "plot", "The glossary replaced the analysis route.");
            OpenAuxiliaryPage("settings"); ChangeInterfaceLanguage("zh-CN");
            OpenAuxiliaryPage("glossary"); CloseAuxiliaryPage();
            checks.Add("glossary_entries_and_non_destructive_navigation");

            await File.WriteAllTextAsync(Path.Combine(directory, "localization-smoke.json"), JsonSerializer.Serialize(new { success = true, checks }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception exception)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "localization-smoke.json"), JsonSerializer.Serialize(new { success = false, checks, error = exception.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
            ShowError(exception);
        }
        finally
        {
            _settings = previousSettings; previousSettings.Save(_dataDirectory); UiText.SetLanguage(previousSettings.Language);
            if (Environment.GetEnvironmentVariable("CORPUSANALYSIS_LOCALIZATION_SMOKE_EXIT") != "0") DispatcherQueue.TryEnqueue(Close);
            else { RefreshLocalizedControls(); RefreshGlossaryLanguage(); }
        }
        return true;
    }
}
