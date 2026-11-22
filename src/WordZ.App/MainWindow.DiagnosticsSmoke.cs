using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task<bool> RunDiagnosticsSmokeIfRequestedAsync()
    {
        var directory = Environment.GetEnvironmentVariable("CORPUSANALYSIS_DIAGNOSTICS_SMOKE_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return false;
        Directory.CreateDirectory(directory);
        if (Environment.GetEnvironmentVariable("WORDZ_UI_SMOKE_HEADLESS") == "1") AppWindow.Hide();
        var checks = new List<string>();
        var previousSettings = _settings;
        var previousTab = _settingsTabIndex;
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        try
        {
            Require(Environment.GetEnvironmentVariable("CORPUSANALYSIS_DIAGNOSTICS_OFFLINE") == "1",
                "The diagnostics UI smoke must disable production network traffic.");
            Require(!_navigation.MenuItems.OfType<NavigationViewItemHeader>().Any(), "Sidebar group headings remain.");
            foreach (var route in new[] { "library", "frequency", "kwic", "plot", "locator", "ngram", "cluster", "collocate", "compare", "keyword", "chi", "glossary" })
                Require(_navigation.MenuItems.OfType<NavigationViewItem>().Any(item => item.Tag as string == route), "Navigation entry was removed: " + route);
            checks.Add("sidebar_group_headings_removed_and_navigation_preserved");

            await NavigateAsync("frequency");
            _query.Text = "private query: 语料库";
            var body = _body.Children[0];
            var generation = _generation;
            OpenAuxiliaryPage("settings");
            var tabs = (TabView)_auxiliaryContent.Children[0];
            tabs.SelectedIndex = 4;
            await Task.Yield();
            var errors = FindDiagnosticsSmokeControl<ToggleSwitch>(tabs, "automatic-error-reporting");
            var usage = FindDiagnosticsSmokeControl<ToggleSwitch>(tabs, "usage-telemetry");
            errors.IsOn = false; usage.IsOn = false;
            errors.IsOn = true;
            Require(_settings.AutomaticErrorReporting && !_settings.TelemetryEnabled, "Error reporting cannot be enabled independently.");
            Require(AppSettings.Load(_dataDirectory).AutomaticErrorReporting && !AppSettings.Load(_dataDirectory).TelemetryEnabled, "Error-only settings were not persisted.");
            errors.IsOn = false; usage.IsOn = true;
            Require(!_settings.AutomaticErrorReporting && _settings.TelemetryEnabled, "Usage telemetry cannot be enabled independently.");
            Require(!AppSettings.Load(_dataDirectory).AutomaticErrorReporting && AppSettings.Load(_dataDirectory).TelemetryEnabled, "Usage-only settings were not persisted.");
            checks.Add("independent_diagnostics_toggles_persist_immediately");

            using (var settingsLock = new FileStream(Path.Combine(_dataDirectory, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                usage.IsOn = false;
                Require(!_settings.TelemetryEnabled && !_settings.AutomaticErrorReporting, "A failed preference save reverted current-session consent.");
                Require(_notice.IsOpen, "A failed preference save was not explained.");
            }
            usage.IsOn = true;
            Require(AppSettings.Load(_dataDirectory).TelemetryEnabled, "Preferences could not be saved after the lock was released.");
            checks.Add("failed_preference_save_keeps_session_consent_revoked");

            ChangeInterfaceLanguage("en-US");
            Require(AutomationProperties.GetName(errors) == "Automatic error reporting" && AutomationProperties.GetName(usage) == "Usage telemetry", "English diagnostics labels are missing.");
            Require(!errors.IsOn && usage.IsOn && !_settings.AutomaticErrorReporting && _settings.TelemetryEnabled, "Changing to English reset diagnostics choices.");
            ChangeInterfaceLanguage("zh-CN");
            Require(AutomationProperties.GetName(errors) == "自动错误上报" && AutomationProperties.GetName(usage) == "使用数据遥测", "Chinese diagnostics labels are missing.");
            Require(!errors.IsOn && usage.IsOn, "Changing to Chinese reset diagnostics choices.");
            CloseAuxiliaryPage();
            Require(_generation == generation && _route == "frequency" && ReferenceEquals(body, _body.Children[0]) && _query.Text == "private query: 语料库", "Settings altered the analysis workspace.");
            checks.Add("diagnostics_language_switch_preserves_settings_and_workspace");

            OpenAuxiliaryPage("settings");
            tabs = (TabView)_auxiliaryContent.Children[0];
            tabs.SelectedIndex = 4;
            Require(!FindDiagnosticsSmokeControl<ToggleSwitch>(tabs, "automatic-error-reporting").IsOn && FindDiagnosticsSmokeControl<ToggleSwitch>(tabs, "usage-telemetry").IsOn,
                "Reopening Settings reset diagnostics choices.");
            tabs.SelectedIndex = 5;
            await Task.Yield();
            var rating = FindDiagnosticsSmokeControl<Button>(tabs, "store-rate-review");
            var ratingStatus = FindDiagnosticsSmokeControl<TextBlock>(tabs, "store-rate-review-status");
            if (!HasPackageIdentity)
            {
                Require(!rating.IsEnabled && ratingStatus.Text.Contains("便携版", StringComparison.Ordinal), "The portable rating action is not disabled with an explanation.");
                ChangeInterfaceLanguage("en-US");
                Require(ratingStatus.Text.Contains("portable edition", StringComparison.Ordinal), "The portable rating explanation did not switch to English.");
                Require(rating.Content as string == "Rate and review", "The rating action did not switch to English.");
            }
            checks.Add("store_rating_entry_and_portable_language_states");

            await File.WriteAllTextAsync(Path.Combine(directory, "diagnostics-smoke.json"), JsonSerializer.Serialize(new { success = true, checks }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception exception)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "diagnostics-smoke.json"), JsonSerializer.Serialize(new { success = false, checks, error = exception.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
            ShowError(exception);
        }
        finally
        {
            SaveDesktopPreferences(previousSettings);
            UiText.SetLanguage(previousSettings.Language);
            _settingsTabIndex = previousTab;
            if (Environment.GetEnvironmentVariable("CORPUSANALYSIS_DIAGNOSTICS_SMOKE_EXIT") != "0") DispatcherQueue.TryEnqueue(Close);
            else { RefreshLocalizedControls(); RefreshGlossaryLanguage(); }
        }
        return true;
    }

    private static T FindDiagnosticsSmokeControl<T>(DependencyObject root, string id) where T : DependencyObject
    {
        var visited = new HashSet<DependencyObject>();
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        while (pending.TryPop(out var current))
        {
            if (!visited.Add(current)) continue;
            if (current is T control && AutomationProperties.GetAutomationId(current) == id) return control;
            if (current is TabView tabs)
                foreach (var item in tabs.TabItems.OfType<DependencyObject>()) pending.Push(item);
            if (current is ContentControl content && content.Content is DependencyObject child) pending.Push(child);
            if (current is TabViewItem tab && tab.Content is DependencyObject tabContent) pending.Push(tabContent);
            if (current is Panel panel) foreach (var item in panel.Children) pending.Push(item);
            if (current is Border border && border.Child is not null) pending.Push(border.Child);
            if (current is ScrollViewer scroll && scroll.Content is DependencyObject scrollContent) pending.Push(scrollContent);
            if (current is UIElement)
                for (var index = 0; index < VisualTreeHelper.GetChildrenCount(current); index++) pending.Push(VisualTreeHelper.GetChild(current, index));
        }
        throw new InvalidOperationException("Missing control: " + id);
    }
}
