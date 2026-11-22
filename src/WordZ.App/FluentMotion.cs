using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.Foundation;

namespace WordZ.App;

internal enum FluentMotionKind { Page, DrillIn, DrillOut, Content, Notice }

/// <summary>Interruptible visual-only motion. Never delays an operation, focus or layout.</summary>
internal sealed class FluentMotion : IDisposable
{
    private sealed class Run(FrameworkElement element, FluentMotionKind kind)
    {
        internal readonly FrameworkElement Element = element;
        internal readonly FluentMotionKind Kind = kind;
        internal Visual? Visual;
        internal CompositionScopedBatch? Batch;
        internal TypedEventHandler<object, CompositionBatchCompletedEventArgs>? Completed;
        internal RoutedEventHandler? Loaded, Unloaded;
    }

    private readonly Dictionary<FrameworkElement, Run> _runs = new();
    private bool _disposed;
    internal bool Enabled { get; private set; }
    internal int ActiveCount => _runs.Count;

    internal void SetEnabled(bool enabled)
    {
        Enabled = enabled && !_disposed;
        if (!Enabled)
            foreach (var element in _runs.Keys.ToArray()) Stop(element);
    }

    internal void Play(FrameworkElement element, FluentMotionKind kind)
    {
        Stop(element);
        if (!Enabled || element.Visibility != Visibility.Visible) return;
        var run = new Run(element, kind);
        _runs.Add(element, run);
        run.Unloaded = (_, _) => Stop(element);
        element.Unloaded += run.Unloaded;
        if (element.IsLoaded) Start(run);
        else
        {
            // New result roots join the visual tree on the next layout pass.
            run.Loaded = (_, _) => Start(run);
            element.Loaded += run.Loaded;
            // A new root can be replaced before its first Loaded event. Do not retain it
            // indefinitely if rapid navigation removes it in the same UI turn.
            if (!element.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (_runs.TryGetValue(element, out var pending) && ReferenceEquals(pending, run)
                        && !element.IsLoaded) Stop(element);
                })) Stop(element);
        }
    }

    internal void StopWithin(FrameworkElement root)
    {
        foreach (var element in _runs.Keys.ToArray())
            for (DependencyObject? ancestor = element; ancestor is not null; ancestor = (ancestor as FrameworkElement)?.Parent)
                if (ReferenceEquals(ancestor, root)) { Stop(element); break; }
    }

    private void Start(Run run)
    {
        var element = run.Element;
        if (!_runs.TryGetValue(element, out var current) || !ReferenceEquals(current, run)) return;
        if (run.Loaded is not null) { element.Loaded -= run.Loaded; run.Loaded = null; }
        if (!Enabled || element.Visibility != Visibility.Visible) { Stop(element); return; }
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = run.Visual = ElementCompositionPreview.GetElementVisual(element);
            var compositor = visual.Compositor;
            var duration = TimeSpan.FromMilliseconds(run.Kind switch
            {
                FluentMotionKind.DrillIn => 240,
                FluentMotionKind.Page or FluentMotionKind.DrillOut => 200,
                _ => 160
            });
            var y = run.Kind switch { FluentMotionKind.Content => 8f, FluentMotionKind.Notice => -6f, _ => 0f };
            var scale = run.Kind switch { FluentMotionKind.DrillIn => .985f, FluentMotionKind.DrillOut => 1.015f, _ => 1f };
            var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(.1f, .9f), new Vector2(.2f, 1f));
            run.Batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            run.Completed = (_, _) =>
            {
                // A superseded run must never reset the current page's animation.
                if (_runs.TryGetValue(element, out var active) && ReferenceEquals(active, run)) Stop(element);
            };
            run.Batch.Completed += run.Completed;

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = duration;
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, (float)element.Opacity, easing);
            visual.StartAnimation("Opacity", fade);
            if (y != 0)
            {
                var move = compositor.CreateVector3KeyFrameAnimation();
                move.Duration = duration;
                move.InsertKeyFrame(0, new Vector3(0, y, 0));
                move.InsertKeyFrame(1, Vector3.Zero, easing);
                visual.StartAnimation("Translation", move);
            }
            if (scale != 1)
            {
                visual.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
                var depth = compositor.CreateVector3KeyFrameAnimation();
                depth.Duration = duration;
                depth.InsertKeyFrame(0, new Vector3(scale, scale, 1));
                depth.InsertKeyFrame(1, Vector3.One, easing);
                visual.StartAnimation("Scale", depth);
            }
            run.Batch.End();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            // A disconnected visual must not turn a successful operation into an error.
            Stop(element);
        }
    }

    internal void Stop(FrameworkElement element)
    {
        if (!_runs.Remove(element, out var run)) return;
        if (run.Loaded is not null) element.Loaded -= run.Loaded;
        if (run.Unloaded is not null) element.Unloaded -= run.Unloaded;
        if (run.Batch is not null && run.Completed is not null) run.Batch.Completed -= run.Completed;
        try
        {
            if (run.Visual is { } visual)
            {
                visual.StopAnimation("Opacity");
                visual.StopAnimation("Translation");
                visual.StopAnimation("Scale");
                visual.Opacity = (float)element.Opacity;
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                visual.Scale = Vector3.One;
                visual.CenterPoint = Vector3.Zero;
            }
        }
        catch (COMException) { /* The window's compositor can already be disconnected on close. */ }
        finally { run.Batch?.Dispose(); }
    }

    public void Dispose()
    {
        _disposed = true;
        SetEnabled(false);
    }
}
