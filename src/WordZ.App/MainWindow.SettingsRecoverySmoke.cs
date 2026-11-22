using System.Text.Json;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunSettingsRecoverySmokeAsync(List<object> checks)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WORDZ_UI_SMOKE_DIR")) ||
            Environment.GetEnvironmentVariable("CORPUSANALYSIS_DIAGNOSTICS_OFFLINE") != "1")
            throw new InvalidOperationException("Settings recovery verification requires isolated data and offline diagnostics.");
        var original = _settings;
        var originalTab = _settingsTabIndex;
        var path = Path.Combine(_dataDirectory, "settings.json");
        var originalFile = File.Exists(path) ? await File.ReadAllBytesAsync(path) : null;
        var oldCopies = Directory.GetFiles(_dataDirectory, "settings.before-recovery-*.json").ToHashSet(StringComparer.OrdinalIgnoreCase);
        const string damaged = "{ damaged settings for recovery verification";
        try
        {
            await File.WriteAllTextAsync(path, damaged);
            _settings = AppSettings.Load(_dataDirectory);
            DiagnosticsService.ApplyPreferences(_settings);
            ShowSettingsRecoveryNotice();
            if (!_settings.NeedsRecovery || _settings.AutomaticErrorReporting || _settings.TelemetryEnabled || _notice.ActionButton is null)
                throw new InvalidOperationException("Unreadable preferences did not pause diagnostics and expose a recovery action.");
            CloseAuxiliaryPage(); _settingsTabIndex = 0; OpenAuxiliaryPage("settings");
            await Task.Yield();
            var save = FindDiagnosticsSmokeControl<Button>(_auxiliaryContent, "settings-recovery-save");
            ((IInvokeProvider)new ButtonAutomationPeer(save).GetPattern(PatternInterface.Invoke)).Invoke();
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (_settings.NeedsRecovery && DateTime.UtcNow < deadline) await Task.Delay(20);
            var recovered = AppSettings.Load(_dataDirectory);
            var copies = Directory.GetFiles(_dataDirectory, "settings.before-recovery-*.json").Where(copy => !oldCopies.Contains(copy)).ToArray();
            if (_settings.NeedsRecovery || recovered.NeedsRecovery || recovered.AutomaticErrorReporting || recovered.TelemetryEnabled ||
                copies.Length != 1 || await File.ReadAllTextAsync(copies[0]) != damaged)
                throw new InvalidOperationException("Saving recovered preferences lost the original file or re-enabled diagnostics.");
            checks.Add(new { route = "settings_recovery_action_preserves_file_and_disabled_consent", success = true });

            await File.WriteAllTextAsync(path, damaged);
            _settings = AppSettings.Load(_dataDirectory);
            CloseAuxiliaryPage(); OpenAuxiliaryPage("settings");
            await Task.Yield();
            var reload = FindDiagnosticsSmokeControl<Button>(_auxiliaryContent, "settings-recovery-reload");
            var manuallyRestored = original with { AutomaticErrorReporting = false, TelemetryEnabled = false, Theme = "dark", NeedsRecovery = false };
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(manuallyRestored));
            ((IInvokeProvider)new ButtonAutomationPeer(reload).GetPattern(PatternInterface.Invoke)).Invoke();
            deadline = DateTime.UtcNow.AddSeconds(3);
            while (_settings.NeedsRecovery && DateTime.UtcNow < deadline) await Task.Delay(20);
            if (_settings.NeedsRecovery || _settings.Theme != "dark" || _settings.AutomaticErrorReporting || _settings.TelemetryEnabled)
                throw new InvalidOperationException("Reloading a restored settings file did not retain its saved choices.");
            checks.Add(new { route = "settings_recovery_reload_restored_preferences", success = true });
        }
        finally
        {
            CloseAuxiliaryPage();
            if (originalFile is null) File.Delete(path); else await File.WriteAllBytesAsync(path, originalFile);
            _settings = original; _settingsTabIndex = originalTab;
            DiagnosticsService.ApplyPreferences(original); UiText.SetLanguage(original.Language); ApplyDesktopPreferences();
            _notice.IsOpen = false; _notice.ActionButton = null;
        }
    }
}
