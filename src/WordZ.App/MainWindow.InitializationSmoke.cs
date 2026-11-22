using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunInitializationRecoverySmokeAsync(List<object> checks)
    {
        var originalStartup = _startup;
        var originallyRunning = _startupRunning;
        var attempts = new int[6];
        var steps = CreateApplicationStartupSteps();
        for (var index = 0; index < steps.Length; index++)
        {
            var step = steps[index]; var stage = index;
            steps[index] = async token =>
            {
                if (++attempts[stage] == 1 && stage == 1) throw new IOException("fixture initial catalog failure");
                await step(token);
            };
        }
        try
        {
            // Exercise the actual window startup and its retry button, with real repository,
            // watcher, navigation, workspace and activation callbacks.
            _startup = new StartupCoordinator(steps);
            _initialized = false; _startupRunning = false;
            DesktopActivationRouter.Detach();
            DesktopActivationRouter.Queue(new([], "chi"));
            await InitializeApplicationAsync();
            if (_initialized || _startup.CompletedSteps != 1 || _notice.ActionButton is not Button retry)
                throw new InvalidOperationException("Startup did not retain a recoverable failure and retry action.");
            await Task.Yield();
            var invoke = (IInvokeProvider)new ButtonAutomationPeer(retry).GetPattern(PatternInterface.Invoke);
            invoke.Invoke();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while ((!_initialized || _startupRunning) && DateTime.UtcNow < deadline) await Task.Delay(20);
            if (!_initialized || !_startup.IsComplete || _route != "chi" ||
                attempts.Where((count, index) => count != (index == 1 ? 2 : 1)).Any())
                throw new InvalidOperationException("Retry did not finish every startup step exactly once and drain queued activation.");
            await InitializeApplicationAsync();
            if (attempts.Sum() != 7) throw new InvalidOperationException("Completed startup repeated subscriptions.");
            checks.Add(new { route = "startup_failure_retry_completes_all_stages_and_activation", success = true, attempts });
        }
        finally
        {
            _startup = originalStartup;
            _startupRunning = originallyRunning;
        }
    }
}
