using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;

namespace WordZ.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        try { Run(); }
        catch (Exception exception)
        {
            try
            {
                var directory = Environment.GetEnvironmentVariable("WORDZ_DATA_DIR")
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordZ");
                Directory.CreateDirectory(Path.Combine(directory, "Diagnostics"));
                File.AppendAllText(Path.Combine(directory, "Diagnostics", "startup-errors.log"), $"{DateTimeOffset.Now:O} {exception}\n");
            }
            catch { /* Preserve the startup failure if local logging is unavailable. */ }
            throw;
        }
        finally { DesktopActivationRouter.Shutdown(); }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Run()
    {
        var arguments = Environment.GetCommandLineArgs();
        if (arguments.Length == 3 && arguments[1] == "--package-smoke")
        {
            var reportDirectory = Path.GetFullPath(arguments[2]);
            Environment.SetEnvironmentVariable("WORDZ_DATA_DIR", reportDirectory + "-data-" + Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable("WORDZ_UI_SMOKE_DIR", reportDirectory);
            Environment.SetEnvironmentVariable("WORDZ_UI_SMOKE_EXIT", "1");
            Environment.SetEnvironmentVariable("WORDZ_UI_SMOKE_HEADLESS", "1");
            Environment.SetEnvironmentVariable("CORPUSANALYSIS_DIAGNOSTICS_OFFLINE", "1");
            Environment.SetEnvironmentVariable("CORPUSANALYSIS_EXPECT_PACKAGE_IDENTITY", "1");
        }
        var dataDirectory = Environment.GetEnvironmentVariable("WORDZ_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordZ");
        Directory.CreateDirectory(dataDirectory);
        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (DesktopActivationRouter.RedirectOrRegister(dataDirectory)) return;
        UiText.SetLanguage(AppSettings.Load(dataDirectory).Language);
        WordZ.Core.CoreText.Localize = (zh, en, args) => L(zh, en, args);
        FileStream directoryLock;
        try
        {
            directoryLock = new FileStream(Path.Combine(dataDirectory, ".instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            _ = MessageBoxW(IntPtr.Zero, L("已有实例正在使用这个语料库，请切回已打开的窗口。", "Another instance is using this corpus library. Return to the open window."), ProductName, 0x40);
            return;
        }
        using var instanceLock = directoryLock;
        using var diagnostics = DiagnosticsService.Initialize(AppSettings.Load(dataDirectory));
        // Explicit developer verification uses the same initialization as a normal launch.
        if (Environment.GetEnvironmentVariable("CORPUSANALYSIS_SENTRY_VERIFY_DIR") is { Length: > 0 } verificationDirectory)
        {
            Directory.CreateDirectory(verificationDirectory);
            var eventId = DiagnosticsService.CaptureVerificationError();
            DiagnosticsService.FlushAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            File.WriteAllText(Path.Combine(verificationDirectory, "sentry-verification.json"),
                System.Text.Json.JsonSerializer.Serialize(new { eventId, delivery = DiagnosticsService.LastDeliverySnapshot },
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
            {
                DiagnosticsService.CaptureUnhandled(exception, "runtime.unhandled");
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) => DiagnosticsService.CaptureUnhandled(args.Exception, "task.unobserved");
        Application.Start(initialization =>
        {
            var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(queue));
            _ = new WordZApplication();
        });
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr window, string text, string caption, uint type);
}

internal sealed class WordZApplication : Application, Microsoft.UI.Xaml.Markup.IXamlMetadataProvider
{
    private MainWindow? _window;
    private readonly Microsoft.UI.Xaml.XamlTypeInfo.XamlControlsXamlMetaDataProvider _metadata = new();

    public Microsoft.UI.Xaml.Markup.IXamlType GetXamlType(Type type) => _metadata.GetXamlType(type);
    public Microsoft.UI.Xaml.Markup.IXamlType GetXamlType(string fullName) => _metadata.GetXamlType(fullName);
    public Microsoft.UI.Xaml.Markup.XmlnsDefinition[] GetXmlnsDefinitions() => _metadata.GetXmlnsDefinitions();

    public WordZApplication()
    {
        UnhandledException += (_, e) =>
        {
            DiagnosticsService.CaptureUnhandled(e.Exception, "winui.unhandled");
            try
            {
                var directory = Path.Combine(Environment.GetEnvironmentVariable("WORDZ_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordZ"), "Diagnostics");
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "errors.log"), $"{DateTimeOffset.Now:O} {e.Exception}\n");
            }
            catch { /* Preserve the original exception if diagnostic writing fails. */ }
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Resources.MergedDictionaries.Add(new Microsoft.UI.Xaml.Controls.XamlControlsResources());
        _window = new MainWindow();
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "WordZ.ico");
        if (File.Exists(iconPath)) _window.AppWindow.SetIcon(iconPath);
        _window.Activate();
    }
}
