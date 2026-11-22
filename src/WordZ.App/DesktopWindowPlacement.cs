using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace WordZ.App;

internal sealed record DesktopWindowState(int X, int Y, int Width, int Height, int WorkX, int WorkY, uint Dpi, bool Maximized);

internal sealed class DesktopWindowPlacement : IDisposable
{
    private readonly AppWindow _window;
    private readonly string _path;
    private readonly DispatcherQueueTimer _timer;
    private DesktopWindowState? _normal;
    private bool _restoring, _disposed;

    public DesktopWindowPlacement(AppWindow window, string directory, DispatcherQueue queue)
    {
        _window = window; _path = Path.Combine(directory, "window-placement.json");
        _timer = queue.CreateTimer(); _timer.Interval = TimeSpan.FromMilliseconds(450); _timer.IsRepeating = false;
        _timer.Tick += SaveTimer;
        Restore();
        _window.Changed += Changed;
    }

    private void Restore()
    {
        _restoring = true;
        try
        {
            var saved = DesktopStateFile.Read<DesktopWindowState>(_path);
            var proposed = saved is { Width: > 0, Height: > 0 }
                ? new RectInt32(saved.X, saved.Y, saved.Width, saved.Height)
                : new RectInt32(_window.Position.X, _window.Position.Y, 1560, 1040);
            var area = DisplayArea.GetFromRect(proposed, DisplayAreaFallback.Nearest).WorkArea;
            var dpi = WindowsIntegration.DpiForRect(area);
            var scale = saved is { Dpi: >= 48 and <= 768 } ? (double)dpi / saved.Dpi : 1d;
            var x = saved is null ? area.X + (area.Width - Math.Min(proposed.Width, area.Width)) / 2
                : area.X + (int)Math.Round((saved.X - saved.WorkX) * scale);
            var y = saved is null ? area.Y + (area.Height - Math.Min(proposed.Height, area.Height)) / 2
                : area.Y + (int)Math.Round((saved.Y - saved.WorkY) * scale);
            var width = Math.Clamp((int)Math.Round(proposed.Width * scale), Math.Min(640, area.Width), area.Width);
            var height = Math.Clamp((int)Math.Round(proposed.Height * scale), Math.Min(480, area.Height), area.Height);
            x = Math.Clamp(x, area.X, area.X + area.Width - width);
            y = Math.Clamp(y, area.Y, area.Y + area.Height - height);
            _window.MoveAndResize(new RectInt32(x, y, width, height));
            _normal = new(x, y, width, height, area.X, area.Y, dpi, saved?.Maximized == true);
            if (saved?.Maximized == true && _window.Presenter is OverlappedPresenter presenter) presenter.Maximize();
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // A stale monitor description must never prevent opening the library.
        }
        finally { _restoring = false; }
    }

    private void Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_disposed || _restoring || !(args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange)) return;
        Capture(); _timer.Stop(); _timer.Start();
    }

    private void Capture()
    {
        if (_window.Presenter is not OverlappedPresenter presenter || presenter.State == OverlappedPresenterState.Minimized) return;
        if (presenter.State == OverlappedPresenterState.Maximized)
        {
            if (_normal is not null) _normal = _normal with { Maximized = true };
            return;
        }
        var bounds = new RectInt32(_window.Position.X, _window.Position.Y, _window.Size.Width, _window.Size.Height);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var area = DisplayArea.GetFromRect(bounds, DisplayAreaFallback.Nearest).WorkArea;
        _normal = new(bounds.X, bounds.Y, bounds.Width, bounds.Height, area.X, area.Y, WindowsIntegration.DpiForRect(bounds), false);
    }

    private void SaveTimer(DispatcherQueueTimer sender, object args) => Save();
    private void Save()
    {
        try { Capture(); if (_normal is not null) DesktopStateFile.Write(_path, _normal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _timer.Stop(); _timer.Tick -= SaveTimer;
        _window.Changed -= Changed;
        Save();
    }
}
