using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using System.Runtime.CompilerServices;
using Windows.Services.Store;
using Windows.UI.ViewManagement;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private AppSettings _settings = new();
    private WindowsIntegration? _desktop;
    private UISettings? _systemUi;
    private bool _systemColorsSubscribed, _systemAnimationsSubscribed;
    private DispatcherQueueTimer? _powerTimer;
    private DesktopPowerMonitor? _powerMonitor;
    private DesktopWindowPlacement? _windowPlacement;
    private readonly DesktopWorkloadPolicy _workloadPolicy = new();
    internal int BackgroundConcurrency => _workloadPolicy.Snapshot.Concurrency;
    internal bool BackgroundEfficiencyRequested => _workloadPolicy.Snapshot.Efficiency;
    internal IDisposable EnterBackgroundWorkScope() => _workloadPolicy.Enter();
    private bool _desktopDisposed, _desktopWindowActive = true, _notificationsRegistered;
    private int _desktopBusyCount;
    private string? _notificationRegistrationError;
    private WindowsShellNotifications? _shellNotifications;
    private DispatcherQueueTimer? _shellNotificationCleanup;
    private TextBlock? _storeUpdateStatus;
    private Button? _storeInstallButton;
    private TextBlock? _powerStatus;
    private StoreContext? _storeContext;
    private IReadOnlyList<StorePackageUpdate> _availableStoreUpdates = [];
    private bool _checkingStoreUpdates;
    private sealed record OriginalHitTarget(double Height);
    private readonly ConditionalWeakTable<Control, OriginalHitTarget> _originalHitTargets = new();

    private bool DesktopAnimationsEnabled => _settings.Animations && !_settings.AccessibilityMode
        && WindowsIntegration.SystemAnimationsEnabled && !ReadingHighContrast;

    private static bool HasPackageIdentity
    {
        get
        {
            try { return !string.IsNullOrEmpty(Windows.ApplicationModel.Package.Current.Id.Name); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { return false; }
        }
    }

    private void InitializeDesktopFeatures()
    {
        _settings = AppSettings.Load(_dataDirectory);
        _desktop = new WindowsIntegration(WinRT.Interop.WindowNative.GetWindowHandle(this));
        _windowPlacement = new DesktopWindowPlacement(AppWindow, _dataDirectory, DispatcherQueue);
        try { _systemUi = new UISettings(); }
        catch (System.Runtime.InteropServices.COMException) { }
        if (_systemUi is not null)
        {
            try { _systemUi.ColorValuesChanged += SystemColorsChanged; _systemColorsSubscribed = true; }
            catch (System.Runtime.InteropServices.COMException) { }
            try { _systemUi.AnimationsEnabledChanged += SystemAnimationsChanged; _systemAnimationsSubscribed = true; }
            catch (System.Runtime.InteropServices.COMException) { }
        }
        Activated += DesktopWindowActivated;
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_status, L("任务状态", "Task status"));
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Assertive);
        ApplyDesktopPreferences();
        _powerMonitor = new DesktopPowerMonitor(WinRT.Interop.WindowNative.GetWindowHandle(this),
            () => DispatcherQueue.TryEnqueue(() => { if (!_desktopDisposed) UpdateDesktopPower(); }));
        if (!_powerMonitor.IsRegistered)
        {
            _powerTimer = DispatcherQueue.CreateTimer();
            _powerTimer.Interval = TimeSpan.FromSeconds(30);
            _powerTimer.Tick += (_, _) => UpdateDesktopPower();
            _powerTimer.Start();
        }
        if (_settings.AutoCheckStoreUpdates && HasPackageIdentity)
            _page.Loaded += AutoCheckStoreUpdatesOnLoaded;
    }

    private async void AutoCheckStoreUpdatesOnLoaded(object sender, RoutedEventArgs args)
    {
        _page.Loaded -= AutoCheckStoreUpdatesOnLoaded;
        await CheckStoreUpdatesAsync(false);
    }

    private void DesktopWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        _desktopWindowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        UpdateDesktopPower();
    }

    private void SystemColorsChanged(UISettings sender, object args)
        => DispatcherQueue.TryEnqueue(() => { if (!_desktopDisposed) ApplyDesktopPreferences(); });
    private void SystemAnimationsChanged(UISettings sender, object args)
        => DispatcherQueue.TryEnqueue(() => { if (!_desktopDisposed) ApplyDesktopPreferences(); });

    private void ApplyDesktopPreferences()
    {
        var theme = _settings.Theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            "contrast" => ElementTheme.Dark,
            _ => SystemElementTheme()
        };
        _navigation.RequestedTheme = theme;
        if (Content is FrameworkElement shell) shell.RequestedTheme = theme;
        ApplyReadingAppearance();
        _navigation.FontSize = Math.Max(_settings.AccessibilityMode ? 16 : 14, ReadingTextSize);
        ApplyMotionPreferences();
        ConfigureAccessibility(_page);
        ConfigureAccessibility(_captionTitle);
        ConfigureAccessibility(_catalogCaption);
        if (_navigation.PaneHeader is FrameworkElement paneHeader) ConfigureAccessibility(paneHeader);
        UpdateDesktopPower();
        RefreshPlotAppearance();
    }

    private ElementTheme SystemElementTheme()
    {
        try
        {
            if (_systemUi is not null)
            {
                var color = _systemUi.GetColorValue(UIColorType.Background);
                return 5 * color.G + 2 * color.R + color.B > 8 * 128 ? ElementTheme.Light : ElementTheme.Dark;
            }
        }
        catch (System.Runtime.InteropServices.COMException) { }
        using var personalize = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return personalize?.GetValue("AppsUseLightTheme") is int light && light == 0 ? ElementTheme.Dark : ElementTheme.Light;
    }

    private void ConfigureAccessibility(FrameworkElement element)
    {
        ApplyReadingElement(element);
        // WinUI supplies UIA peers and system text scaling. This option increases
        // keyboard/pointer targets as well; stored sizes let the switch be reversible.
        if (element is Control control && control is not ListViewItem && control is not ScrollViewer)
        {
            var original = _originalHitTargets.GetValue(control, item => new OriginalHitTarget(item.MinHeight));
            control.MinHeight = _settings.AccessibilityMode ? Math.Max(44, original.Height) : original.Height;
        }
        if (element is TextBox input && string.IsNullOrEmpty(AutomationProperties.GetName(input)) && !string.IsNullOrEmpty(input.PlaceholderText))
            AutomationProperties.SetName(input, input.PlaceholderText);
        if (element is Panel panel)
            foreach (var child in panel.Children.OfType<FrameworkElement>()) ConfigureAccessibility(child);
        else if (element is TabView tabs)
        {
            foreach (var tab in tabs.TabItems.OfType<TabViewItem>())
                if (tab.Content is FrameworkElement tabContent) ConfigureAccessibility(tabContent);
        }
        else if (element is ItemsControl items && items.ItemsPanelRoot is Panel realizedItems)
        {
            // Update only realized containers; never materialize a virtualized corpus list.
            foreach (var child in realizedItems.Children.OfType<FrameworkElement>()) ConfigureAccessibility(child);
        }
        else if (element is ContentControl content && content.Content is FrameworkElement child)
            ConfigureAccessibility(child);
        else if (element is Border border && border.Child is FrameworkElement borderChild)
            ConfigureAccessibility(borderChild);
        if (_route == "library" && element is ListViewItem item && item.Tag is WordZ.Core.Storage.CorpusDocumentInfo or ScopeChoice)
            ConfigureLibraryReadingItem(item);
    }

    private void SaveDesktopPreferences(AppSettings updated)
    {
        // Revoking consent must work even when the preferences file is unwritable.
        _settings = updated;
        DiagnosticsService.ApplyPreferences(updated);
        try
        {
            ApplyDesktopPreferences();
        }
        catch (Exception ex) { ShowError(ex); return; }
        try
        {
            var recoveryCopy = updated.Save(_dataDirectory);
            _settings = updated with { NeedsRecovery = false };
            if (recoveryCopy is not null)
                Notify(L("已保存当前设置，原设置已保留在：{0}", "Current settings saved. The original settings were preserved at: {0}", recoveryCopy));
        }
        catch (Exception ex)
        {
            ShowError(ex);
            _notice.Title = L("未能保存设置", "Could not save settings");
            _notice.Message = L("新设置在本次运行中有效。\n{0}", "The new settings apply for this session.\n{0}", ex.Message);
        }
    }

    private void SetDesktopBusy(bool busy)
    {
        _desktopBusyCount = Math.Max(0, _desktopBusyCount + (busy ? 1 : -1));
        _desktop?.SetBusy(_desktopBusyCount > 0);
        UpdateDesktopPower();
    }

    private void SetDesktopProgress(long completed, long total)
    {
        if (_desktopBusyCount > 0 && completed >= 0 && total > 0)
            _desktop?.SetProgress((ulong)completed, (ulong)total);
    }

    private void UpdateDesktopPower()
    {
        // Scope QoS applies only to active workers; the foreground/UI process stays system managed.
        _desktop?.SetPowerSaving(false);
        _workloadPolicy.Update(_settings.PowerMode, _settings.ReduceLoadOnBattery, WindowsIntegration.IsLowPower, _desktopWindowActive);
        ConfigureAnalysisExecution();
        if (_powerStatus is not null)
            _powerStatus.Text = WindowsIntegration.PowerDescription +
                L(" · 最多 {0} 个并行任务", " · Up to {0} parallel workers", BackgroundConcurrency);
    }

    private Task DesktopWorkDelayAsync(CancellationToken token)
        => _workloadPolicy.Snapshot.BatchDelayMilliseconds is > 0 and var delay ? Task.Delay(delay, token) : Task.CompletedTask;

    private bool EnsureDesktopNotifications()
    {
        _notificationsRegistered = DesktopNotificationRegistration.TryRegister();
        _notificationRegistrationError = DesktopNotificationRegistration.Error;
        return _notificationsRegistered;
    }

    private void NotifyDesktopCompletion(string title, string message, string? route = null, string? taskId = null)
    {
        if (!_settings.Notifications || _desktopWindowActive || _desktopDisposed) return;
        SendDesktopNotification(title, message, false, route ?? _route, taskId);
    }

    private void SendDesktopNotification(string title, string message, bool reportErrors, string? route = null, string? taskId = null)
    {
        _lastNotificationTarget = RecordNotificationTarget(route ?? _route, taskId);
        if (EnsureDesktopNotifications())
        {
            try
            {
                var notification = new AppNotificationBuilder().AddArgument("route", _lastNotificationTarget.Route)
                    .AddArgument("task", _lastNotificationTarget.TaskId).AddText(title).AddText(message).BuildNotification();
                AppNotificationManager.Default.Show(notification);
                return;
            }
            catch (Exception ex) { _notificationRegistrationError = ex.Message; }
        }
        _shellNotifications ??= new WindowsShellNotifications(WinRT.Interop.WindowNative.GetWindowHandle(this),
            () =>
            {
                if (!_desktopDisposed && _lastNotificationTarget is { } target)
                    DesktopActivationRouter.Queue(new([], target.Route, target.TaskId));
            });
        if (_shellNotifications.TryShow(title, message, out var shellError))
        {
            // Shell normally sends timeout/hide callbacks. The timer also removes
            // queued or suppressed icons, so fallback notifications never add a permanent tray icon.
            _shellNotificationCleanup ??= DispatcherQueue.CreateTimer();
            _shellNotificationCleanup.Stop();
            _shellNotificationCleanup.Interval = TimeSpan.FromMinutes(2);
            _shellNotificationCleanup.IsRepeating = false;
            _shellNotificationCleanup.Tick -= ClearTransientShellNotification;
            _shellNotificationCleanup.Tick += ClearTransientShellNotification;
            _shellNotificationCleanup.Start();
            return;
        }
        if (reportErrors) ShowError(new InvalidOperationException(shellError ?? L("Windows 未接收通知。", "Windows could not receive the notification.")));
    }

    private void ClearTransientShellNotification(DispatcherQueueTimer sender, object args) => _shellNotifications?.Clear();

    private void DisposeDesktopFeatures()
    {
        _desktopDisposed = true;
        DisposeMotion();
        _page.Loaded -= AutoCheckStoreUpdatesOnLoaded;
        _powerTimer?.Stop();
        _powerMonitor?.Dispose();
        _windowPlacement?.Dispose();
        _workloadPolicy.Dispose();
        DesktopActivationRouter.Detach();
        _shellNotificationCleanup?.Stop();
        if (_shellNotificationCleanup is not null) _shellNotificationCleanup.Tick -= ClearTransientShellNotification;
        _shellNotifications?.Dispose();
        if (_systemUi is not null)
        {
            try { if (_systemColorsSubscribed) _systemUi.ColorValuesChanged -= SystemColorsChanged; }
            catch (System.Runtime.InteropServices.COMException) { }
            try { if (_systemAnimationsSubscribed) _systemUi.AnimationsEnabledChanged -= SystemAnimationsChanged; }
            catch (System.Runtime.InteropServices.COMException) { }
        }
        Activated -= DesktopWindowActivated;
        DesktopNotificationRegistration.Unregister();
        _desktop?.Dispose();
        _originalHitTargets.Clear();
    }

    private void ShowSettings()
    {
        
        var tabs = new TabView { IsAddTabButtonVisible = false, CanDragTabs = false, CanReorderTabs = false, TabWidthMode = TabViewWidthMode.Equal };
        var appearance = new StackPanel { Spacing = 22 };
        if (_settings.NeedsRecovery) appearance.Children.Add(BuildSettingsRecoveryPanel());
        _languageSelector = new ComboBox { Width = 210, ItemsSource = UiText.Choices(L("跟随系统", "Follow system"), "简体中文", "English"),
            SelectedIndex = _settings.Language == "zh-CN" ? 1 : _settings.Language == "en-US" ? 2 : 0 };
        AutomationProperties.SetAutomationId(_languageSelector, "interface-language");
        AutomationProperties.SetName(_languageSelector, L("界面语言", "Interface language"));
        _languageSelector.SelectionChanged += (_, _) =>
        {
            if (_languageSelector.SelectedIndex < 0 || _refreshingLocale) return;
            ChangeInterfaceLanguage(_languageSelector.SelectedIndex == 1 ? "zh-CN" : _languageSelector.SelectedIndex == 2 ? "en-US" : "system");
        };
        appearance.Children.Add(SettingsSection(L("语言", "Language"), null,
            SettingsRow(L("界面语言", "Interface language"), L("立即生效；专业术语保留英文，分析会继续运行。", "Applies immediately. Technical terms remain in English and analysis continues running."), _languageSelector)));
        var theme = new ComboBox { Width = 210, ItemsSource = UiText.Choices(L("跟随 Windows", "Follow Windows"), L("柔和浅色", "Soft light"), L("炭灰深色", "Charcoal dark"), L("高对比度", "High contrast")), SelectedIndex = _settings.Theme == "light" ? 1 : _settings.Theme == "dark" ? 2 : _settings.Theme == "contrast" ? 3 : 0 };
        AutomationProperties.SetName(theme, L("主题", "Theme"));
        theme.SelectionChanged += (_, _) => SaveDesktopPreferences(_settings with { Theme = theme.SelectedIndex == 1 ? "light" : theme.SelectedIndex == 2 ? "dark" : theme.SelectedIndex == 3 ? "contrast" : "system" });
        var density = new ComboBox { Width = 210, ItemsSource = UiText.Choices(L("舒适", "Comfortable"), L("紧凑", "Compact")), SelectedIndex = ReadingComfortable ? 0 : 1 };
        AutomationProperties.SetName(density, L("阅读密度", "Reading density"));
        density.SelectionChanged += (_, _) => SaveDesktopPreferences(_settings with { ReadingDensity = density.SelectedIndex == 1 ? "compact" : "comfortable" });
        var textSize = new NumberBox { Width = 150, Minimum = 12, Maximum = 20, SmallChange = 1, Value = ReadingTextSize, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        AutomationProperties.SetName(textSize, L("阅读字号", "Reading text size"));
        textSize.ValueChanged += (_, _) => { if (double.IsFinite(textSize.Value) && textSize.Value is >= 12 and <= 20) SaveDesktopPreferences(_settings with { ReadingFontSize = textSize.Value }); };
        appearance.Children.Add(SettingsSection(L("外观", "Appearance"), null,
            SettingsRow(L("主题", "Theme"), L("高对比度会优先使用 Windows 对比度配色。", "Windows contrast colors take priority when enabled."), theme),
            SettingsRow(L("阅读密度", "Reading density"), L("调整结果行距与原文阅读间距。", "Adjust result rows and source-reader spacing."), density),
            SettingsRow(L("阅读字号", "Reading text size"), L("12–20；应用于结果表、说明与原文，保留系统文字缩放。", "12–20; applies to results, descriptions and source text, with system text scaling."), textSize),
            SettingsRow(L("界面动画", "Interface animations"), L("在页面切换与操作时保留轻量过渡。", "Use subtle transitions when navigating and working."), SettingsToggle(L("界面动画", "Interface animations"), _settings.Animations, value => _settings with { Animations = value }))));
        appearance.Children.Add(SettingsSection(L("无障碍", "Accessibility"), null,
            SettingsRow(L("无障碍模式", "Accessibility mode"), L("增大操作目标，并减少动效。", "Increase control sizes and reduce animations."), SettingsToggle(L("无障碍模式", "Accessibility mode"), _settings.AccessibilityMode, value => _settings with { AccessibilityMode = value })),
            SettingsRow(L("Windows 辅助功能", "Windows accessibility"), L("管理系统文字大小、对比度和屏幕阅读器。", "Manage system text size, contrast and screen readers."), ActionButton(L("打开系统设置", "Open system settings"), () => OpenSystemSettingsAsync("ms-settings:easeofaccess")))));
        AddSettingsTab(tabs, L("外观", "Appearance"), Symbol.View, appearance);

        var analysis = new StackPanel { Spacing = 22 };
        analysis.Children.Add(BuildAnalysisSettings());
        analysis.Children.Add(BuildLexicalSettings());
        AddSettingsTab(tabs, L("分析", "Analysis"), Symbol.Calculator, analysis);

        var corpus = new StackPanel { Spacing = 22 };
        corpus.Children.Add(BuildCorpusToolsSettings());
        AddSettingsTab(tabs, L("语料与索引", "Corpora and indexing"), Symbol.Library, corpus);

        var tasks = new StackPanel { Spacing = 22 };
        tasks.Children.Add(StudioSurface(BuildFolderWatchSettings()));
        _powerStatus = new TextBlock { Text = WindowsIntegration.PowerDescription, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        var power = new StackPanel { Spacing = 0 };
        var powerMode = new ComboBox { Width = 180, ItemsSource = UiText.Choices(L("自动", "Automatic"), L("节能", "Power saving"), L("高性能", "High performance")),
            SelectedIndex = _settings.PowerMode == "saving" ? 1 : _settings.PowerMode == "performance" ? 2 : 0 };
        powerMode.SelectionChanged += (_, _) => SaveDesktopPreferences(_settings with { PowerMode = powerMode.SelectedIndex == 1 ? "saving" : powerMode.SelectedIndex == 2 ? "performance" : "auto" });
        power.Children.Add(SettingsRow(L("任务性能", "Task performance"), L("调整任务并发；自动模式按电源状态调节。", "Adjust worker concurrency; automatic mode follows the power state."), powerMode));
        power.Children.Add(SettingsRow(L("低电量负载调节", "Low-battery workload"), L("电量较低时，减轻后台任务的负载。", "Reduce background workload when the battery is low."), SettingsToggle(L("低电量负载调节", "Low-battery workload"), _settings.ReduceLoadOnBattery, value => _settings with { ReduceLoadOnBattery = value })));
        power.Children.Add(_powerStatus);
        tasks.Children.Add(SettingsSection(L("任务与通知", "Tasks and notifications"), null,
            SettingsRow(L("后台完成通知", "Background completion notifications"), L("应用在后台时，提醒你查看已完成的任务。", "Notify you when a task finishes while the app is in the background."), SettingsToggle(L("后台完成通知", "Background completion notifications"), _settings.Notifications, value => _settings with { Notifications = value })),
            power,
            SettingsRow(L("通知测试", "Notification test"), null, ActionButton(L("发送测试通知", "Send test notification"), () => { SendDesktopNotification(ProductName, L("Windows 通知已连接。", "Windows notifications are connected."), true); return Task.CompletedTask; }))));
        AddSettingsTab(tabs, L("监控与任务", "Watching and tasks"), Symbol.Sync, tasks);

        var privacy = new StackPanel { Spacing = 22 };
        var errors = SettingsToggle(L("自动错误上报", "Automatic error reporting"), _settings.AutomaticErrorReporting,
            value => _settings with { AutomaticErrorReporting = value });
        AutomationProperties.SetAutomationId(errors, "automatic-error-reporting");
        var telemetry = SettingsToggle(L("使用数据遥测", "Usage telemetry"), _settings.TelemetryEnabled,
            value => _settings with { TelemetryEnabled = value });
        AutomationProperties.SetAutomationId(telemetry, "usage-telemetry");
        privacy.Children.Add(SettingsSection(L("隐私与诊断", "Privacy and diagnostics"),
            L("两类诊断报告可独立设置。设置即时生效并保存在本机。", "Control each type of diagnostic reporting separately. Changes apply immediately and are saved on this device."),
            SettingsRow(L("自动错误上报", "Automatic error reporting"),
                L("默认开启。通过 Sentry 发送故障级别、操作类型、错误代码、异常类型和程序调用位置。", "On by default. Sends the fault level, operation type, error code, exception type and code locations through Sentry."), errors),
            SettingsRow(L("使用数据遥测", "Usage telemetry"),
                L("默认关闭。开启后通过 Sentry 发送分析功能、完成状态和耗时区间。", "Off by default. When enabled, sends the analysis feature, completion status and duration range through Sentry."), telemetry)));
        privacy.Children.Add(SettingsSection(L("发送哪些数据", "What is sent"),
            L("两类诊断报告均附带应用和 SDK 版本、操作系统和运行时版本、处理器架构。语料、查询词、文件名、文件路径和原始错误消息由本机处理。", "Both report types include the app and SDK versions, operating system and runtime versions, and processor architecture. Corpus content, queries, file names, paths and original error messages are processed on your device.")));
        AddSettingsTab(tabs, L("隐私与诊断", "Privacy and diagnostics"), Symbol.Permissions, privacy);

        var data = new StackPanel { Spacing = 22 };
        var location = new TextBox { Text = _dataDirectory, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) };
        AutomationProperties.SetName(location, L("数据目录", "Data directory"));
        var directory = new StackPanel { Spacing = 0 };
        directory.Children.Add(location);
        directory.Children.Add(Horizontal(ActionButton(L("打开目录", "Open directory"), () => { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_dataDirectory) { UseShellExecute = true }); return Task.CompletedTask; }), ActionButton(L("备份语料库", "Back up library"), BackupAsync), ActionButton(L("恢复备份", "Restore backup"), RestoreBackupAsync)));
        data.Children.Add(SettingsSection(L("数据管理", "Data management"), null, directory));

        _storeUpdateStatus = new TextBlock { Text = HasPackageIdentity ? L("通过 Microsoft Store 获取更新。", "Get updates through Microsoft Store.") : L("便携版 · 商店版支持自动更新", "Portable edition · Automatic updates are available in the Store edition"), TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 8, 0, 12) };
        var check = ActionButton(L("检查更新", "Check for updates"), () => CheckStoreUpdatesAsync(true));
        check.IsEnabled = HasPackageIdentity;
        _storeInstallButton = ActionButton(L("下载并安装更新", "Download and install updates"), InstallStoreUpdatesAsync);
        _storeInstallButton.IsEnabled = HasPackageIdentity && _availableStoreUpdates.Count > 0;
        var updateActions = new StackPanel { Spacing = 0 };
        updateActions.Children.Add(_storeUpdateStatus); updateActions.Children.Add(Horizontal(check, _storeInstallButton));
        data.Children.Add(SettingsSection(L("版本与更新", "Version and updates"), ProductName + " " + (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.1.0"),
            SettingsRow(L("启动时检查更新", "Check for updates on startup"), L("通过 Microsoft Store 检查可用版本。", "Check for available versions through Microsoft Store."), SettingsToggle(L("启动时检查更新", "Check for updates on startup"), _settings.AutoCheckStoreUpdates, value => _settings with { AutoCheckStoreUpdates = value })), updateActions,
            BuildStoreReviewSettingsRow()));

        const string projectUrl = "https://github.com/zzwdh/FluentCorpusAnalysis";
        var projectHomepage = new HyperlinkButton
        {
            Content = L("打开主页", "Open homepage"),
            NavigateUri = new Uri(projectUrl),
            MinHeight = 36
        };
        AutomationProperties.SetAutomationId(projectHomepage, "project-homepage");
        AutomationProperties.SetName(projectHomepage, L("打开项目主页", "Open project homepage"));
        ToolTipService.SetToolTip(projectHomepage, projectUrl);
        var reportIssue = new HyperlinkButton
        {
            Content = L("新建 Issue", "New issue"),
            NavigateUri = new Uri(projectUrl + "/issues/new"),
            MinHeight = 36
        };
        AutomationProperties.SetAutomationId(reportIssue, "project-report-issue");
        AutomationProperties.SetName(reportIssue, L("在 GitHub 上提出 Issue", "Open an issue on GitHub"));
        ToolTipService.SetToolTip(reportIssue, reportIssue.NavigateUri.AbsoluteUri);
        data.Children.Add(SettingsSection(L("项目与反馈", "Project and feedback"), null,
            SettingsRow(L("项目主页", "Project homepage"),
                L("查看 GitHub 上的项目说明、源代码和使用文档。", "View project information, source code and documentation on GitHub."), projectHomepage),
            SettingsRow(L("提出 Issue", "Report an issue"),
                L("在 GitHub 上报告问题或提出功能建议。", "Report a problem or suggest a feature on GitHub."), reportIssue)));
        AddSettingsTab(tabs, L("数据与更新", "Data and updates"), Symbol.Save, data);
        tabs.SelectedIndex = Math.Clamp(_settingsTabIndex, 0, tabs.TabItems.Count - 1);
        tabs.SelectionChanged += (_, _) =>
        {
            _settingsTabIndex = tabs.SelectedIndex;
            if (tabs.IsLoaded && tabs.SelectedItem is TabViewItem { Content: FrameworkElement content })
                PlayContentMotion(content);
        };
        _auxiliaryContent.Children.Add(tabs);
    }

    private ToggleSwitch SettingsToggle(string title, bool value, Func<bool, AppSettings> update)
    {
        var toggle = new ToggleSwitch { IsOn = value, OnContent = "", OffContent = "", MinWidth = 46, HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(toggle, title);
        toggle.Toggled += (_, _) => SaveDesktopPreferences(update(toggle.IsOn));
        return toggle;
    }

    private static async Task OpenSystemSettingsAsync(string uri) { _ = await Windows.System.Launcher.LaunchUriAsync(new Uri(uri)); }

    private async Task CheckStoreUpdatesAsync(bool reportErrors)
    {
        if (_checkingStoreUpdates || _desktopDisposed || !HasPackageIdentity) return;
        _checkingStoreUpdates = true;
        _availableStoreUpdates = [];
        if (_storeInstallButton is not null) _storeInstallButton.IsEnabled = false;
        if (_storeUpdateStatus is not null) _storeUpdateStatus.Text = L("正在检查更新…", "Checking for updates…");
        try
        {
            _storeContext ??= StoreContext.GetDefault();
            WinRT.Interop.InitializeWithWindow.Initialize(_storeContext, WinRT.Interop.WindowNative.GetWindowHandle(this));
            _availableStoreUpdates = await _storeContext.GetAppAndOptionalStorePackageUpdatesAsync();
            if (_desktopDisposed) return;
            if (_storeInstallButton is not null) _storeInstallButton.IsEnabled = _availableStoreUpdates.Count > 0;
            if (_storeUpdateStatus is not null) _storeUpdateStatus.Text = _availableStoreUpdates.Count == 0 ? L("已是最新版本。", "You are up to date.") : L("有 {0} 项更新可用。", "{0} updates are available.", _availableStoreUpdates.Count);
            if (_availableStoreUpdates.Count > 0 && !reportErrors)
            {
                _notice.Title = L("FluentCorpusAnalysis 有新版本", "A new FluentCorpusAnalysis version is available");
                _notice.Message = L("在设置中下载并安装更新。", "Download and install updates in Settings.");
                _notice.Severity = InfoBarSeverity.Informational;
                _notice.IsOpen = true;
            }
        }
        catch (Exception ex)
        {
            if (_storeUpdateStatus is not null) _storeUpdateStatus.Text = L("暂时无法检查更新。", "Unable to check for updates at this time.");
            if (reportErrors && !_desktopDisposed) ShowError(ex);
        }
        finally { _checkingStoreUpdates = false; }
    }

    private async Task InstallStoreUpdatesAsync()
    {
        if (!HasPackageIdentity || _checkingStoreUpdates) return;
        await CheckStoreUpdatesAsync(true);
        if (_availableStoreUpdates.Count == 0 || _storeContext is null) return;
        SetDesktopBusy(true);
        try
        {
            var result = await _storeContext.RequestDownloadAndInstallStorePackageUpdatesAsync(_availableStoreUpdates);
            if (_storeUpdateStatus is not null) _storeUpdateStatus.Text = result.OverallState switch
            {
                StorePackageUpdateState.Completed => L("更新已完成。", "Update complete."),
                StorePackageUpdateState.Canceled => L("更新已取消。", "Update cancelled."),
                StorePackageUpdateState.ErrorLowBattery => L("电量不足，请接通电源后重试。", "Battery too low. Connect power and try again."),
                StorePackageUpdateState.ErrorWiFiRequired or StorePackageUpdateState.ErrorWiFiRecommended => L("请连接 Wi-Fi 后重试。", "Connect to Wi-Fi and try again."),
                _ => L("更新未完成，请在 Microsoft Store 中重试。", "Update incomplete. Try again in Microsoft Store.")
            };
        }
        finally { SetDesktopBusy(false); }
    }
}
