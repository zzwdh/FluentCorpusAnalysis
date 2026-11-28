using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private void ShowSettingsRecoveryNotice()
    {
        if (!_settings.NeedsRecovery) return;
        _notice.Title = L("需要检查设置", "Settings need attention");
        _notice.Message = L("原设置未能读取，错误上报和使用数据发送已暂停。打开设置可重新读取或保存当前偏好。",
            "The original settings could not be read. Error reporting and usage telemetry are paused. Open Settings to reload or save your current preferences.");
        _notice.Severity = InfoBarSeverity.Warning;
        _notice.ActionButton = ActionButton(L("检查设置", "Review settings"), () =>
        {
            _settingsTabIndex = 0;
            OpenAuxiliaryPage("settings");
            return Task.CompletedTask;
        });
        _notice.IsOpen = true;
    }

    private FrameworkElement BuildSettingsRecoveryPanel()
    {
        var reload = ActionButton(L("重新读取设置", "Reload settings"), () =>
            {
                var reloaded = AppSettings.Load(_dataDirectory);
                if (reloaded.NeedsRecovery) { ShowSettingsRecoveryNotice(); return Task.CompletedTask; }
                _settings = reloaded;
                DiagnosticsService.ApplyPreferences(reloaded);
                UiText.SetLanguage(reloaded.Language);
                ApplyDesktopPreferences();
                _auxiliaryContent.Children.Clear(); ShowSettings(); RefreshLocalizedControls();
                Notify(L("已重新读取设置。", "Settings reloaded."));
                return Task.CompletedTask;
            });
        AutomationProperties.SetAutomationId(reload, "settings-recovery-reload");
        var save = ActionButton(L("保存当前设置", "Save current settings"), () =>
            {
                SaveDesktopPreferences(_settings);
                if (!_settings.NeedsRecovery) { _auxiliaryContent.Children.Clear(); ShowSettings(); RefreshLocalizedControls(); }
                return Task.CompletedTask;
            });
        AutomationProperties.SetAutomationId(save, "settings-recovery-save");
        var open = ActionButton(L("打开设置所在文件夹", "Open settings folder"), () =>
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_dataDirectory) { UseShellExecute = true });
                return Task.CompletedTask;
            });
        var actions = Horizontal(reload, save, open);
        AutomationProperties.SetAutomationId(actions, "settings-recovery-actions");
        return SettingsSection(L("恢复设置", "Recover settings"),
            L("设置读取失败，诊断发送已暂停。恢复设置文件后选择“重新读取设置”，或选择“保存当前设置”并备份原文件。",
                "Could not read settings. Diagnostic reporting is paused. Restore the settings file and select Reload settings, or select Save current settings to back up the original file."), actions);
    }
}
