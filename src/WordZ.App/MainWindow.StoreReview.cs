using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using System.Security;
using System.Security.Principal;
using Windows.Services.Store;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private bool _storeReviewRequestActive;
    private Button? _storeReviewButton;
    private TextBlock? _storeReviewStatus;
    private string? _storeReviewLastMessage;

    private FrameworkElement BuildStoreReviewSettingsRow()
    {
        var unavailable = StoreReviewUnavailableMessage();
        var button = new Button
        {
            Content = L("评分与评论", "Rate and review"), MinHeight = 36,
            IsEnabled = unavailable is null && !_storeReviewRequestActive
        };
        AutomationProperties.SetAutomationId(button, "store-rate-review");
        AutomationProperties.SetName(button, L("在 Microsoft Store 中评分与评论", "Rate and review in Microsoft Store"));
        // This user-initiated event runs on the WinUI window thread. Never prompt at startup.
        button.Click += async (_, _) => await RequestStoreReviewAsync();
        _storeReviewButton = button;
        _storeReviewStatus = new TextBlock
        {
            Text = unavailable ?? (_storeReviewRequestActive
                ? L("正在打开 Microsoft Store 评分窗口…", "Opening the Microsoft Store rating dialog…")
                : _storeReviewLastMessage is { } message ? UiText.Translate(message)
                : L("由 Microsoft Store 打开原生评分窗口。", "Microsoft Store opens its native rating dialog.")),
            FontSize = 12, Opacity = .7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        };
        AutomationProperties.SetAutomationId(_storeReviewStatus, "store-rate-review-status");
        AutomationProperties.SetLiveSetting(_storeReviewStatus, AutomationLiveSetting.Polite);
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(SettingsRow(L("Microsoft Store 评分", "Microsoft Store rating"),
            L("分享你对 FluentCorpusAnalysis 的使用体验。", "Share your experience with FluentCorpusAnalysis."), button));
        panel.Children.Add(_storeReviewStatus);
        return panel;
    }

    private static string? StoreReviewUnavailableMessage()
    {
        if (!HasPackageIdentity)
            return L("当前为便携版；仅从 Microsoft Store 安装的版本支持应用内评分。",
                "This is the portable edition. In-app ratings are available only in the Microsoft Store installation.");
        if (StoreReviewIsElevated())
            return L("Microsoft Store 评分不支持管理员权限运行；请使用普通权限打开应用。",
                "Microsoft Store ratings are unavailable when running as administrator. Open the app with standard user privileges.");
        return null;
    }

    private static bool StoreReviewIsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or SecurityException)
        {
            // If the process token cannot be inspected, report any Store API error below.
            return false;
        }
    }

    private async Task RequestStoreReviewAsync()
    {
        if (_storeReviewRequestActive || _desktopDisposed) return;
        var unavailable = StoreReviewUnavailableMessage();
        if (unavailable is not null)
        {
            SetStoreReviewMessage(unavailable);
            if (_storeReviewButton is not null) _storeReviewButton.IsEnabled = false;
            return;
        }

        _storeReviewRequestActive = true;
        if (_storeReviewButton is not null) _storeReviewButton.IsEnabled = false;
        SetStoreReviewMessage(L("正在打开 Microsoft Store 评分窗口…", "Opening the Microsoft Store rating dialog…"));
        try
        {
            // StoreContext requires a retail Store license. Package identity alone is
            // insufficient; sideloaded packages can still return a licensing error.
            // https://learn.microsoft.com/uwp/api/windows.services.store.storecontext
            var context = StoreContext.GetDefault();
            var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(context, window);
            var result = await context.RequestRateAndReviewAppAsync();
            if (_desktopDisposed) return;
            var message = result.Status switch
            {
                StoreRateAndReviewStatus.Succeeded => result.WasUpdated
                    ? L("Microsoft Store 已更新你的评分或评论。", "Microsoft Store updated your rating or review.")
                    : L("Microsoft Store 已完成评分操作。", "Microsoft Store completed the rating request."),
                StoreRateAndReviewStatus.CanceledByUser => L("已关闭评分窗口。", "The rating dialog was closed."),
                StoreRateAndReviewStatus.NetworkError => StoreReviewErrorMessage(
                    L("无法连接 Microsoft Store，请检查网络后重试。", "Could not connect to Microsoft Store. Check your connection and try again."), result.ExtendedError),
                StoreRateAndReviewStatus.Error => StoreReviewErrorMessage(
                    L("Microsoft Store 暂时无法打开评分窗口。请确认应用由商店安装，并稍后重试。",
                        "Microsoft Store could not open the rating dialog. Check that the app was installed from the Store and try again later."), result.ExtendedError),
                _ => StoreReviewErrorMessage(L("Microsoft Store 未完成评分请求。", "Microsoft Store did not complete the rating request."), result.ExtendedError)
            };
            SetStoreReviewMessage(message);
        }
        catch (Exception exception)
        {
            DiagnosticsService.CaptureHandled(exception, "store.review");
            if (!_desktopDisposed)
                SetStoreReviewMessage(StoreReviewErrorMessage(
                    L("无法打开 Microsoft Store 评分窗口，请稍后重试。", "Could not open the Microsoft Store rating dialog. Try again later."), exception));
        }
        finally
        {
            _storeReviewRequestActive = false;
            // Settings may have been reopened while the Store dialog was active.
            if (!_desktopDisposed && _storeReviewButton is not null)
                _storeReviewButton.IsEnabled = StoreReviewUnavailableMessage() is null;
        }
    }

    private static string StoreReviewErrorMessage(string message, Exception? error)
        => error is null ? message : L("{0}（错误代码 0x{1:X8}）", "{0} (error code 0x{1:X8})",
            UiText.Fragment(message), unchecked((uint)error.HResult));

    private void SetStoreReviewMessage(string message)
    {
        _storeReviewLastMessage = message;
        if (_storeReviewStatus is not null) _storeReviewStatus.Text = message;
    }
}
