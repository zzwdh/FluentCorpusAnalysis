using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private readonly FluentMotion _motion = new();
    private long _noticeMotionToken;

    private void InitializeMotion()
    {
        _noticeMotionToken = _notice.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) =>
        {
            if (_notice.IsOpen) _motion.Play(_notice, FluentMotionKind.Notice);
            else _motion.Stop(_notice);
        });
        ApplyMotionPreferences();
    }

    private void ApplyMotionPreferences()
    {
        // Custom visual motion replaces the old child transition, rather than stacking with it.
        _body.ChildrenTransitions = null;
        _motion.SetEnabled(DesktopAnimationsEnabled);
    }

    private void PlayContentMotion(FrameworkElement element)
        => _motion.Play(element, FluentMotionKind.Content);

    private void DisposeMotion()
    {
        _notice.UnregisterPropertyChangedCallback(InfoBar.IsOpenProperty, _noticeMotionToken);
        _motion.Dispose();
    }
}
