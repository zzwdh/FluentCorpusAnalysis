using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace WordZ.App;

internal sealed record PlotDrawingLayer(Color Color, double[] Positions, long[]? Bins = null, string? Label = null);

internal sealed record PlotSurfaceStyle(double LayerHeight = 32, double LineWidth = 2,
    Color? AxisColor = null, long? SharedPeak = null, bool HighContrast = false, double LabelSize = 12);

/// <summary>One visible plot: batched Direct2D geometry, with a XAML fallback if a device cannot draw.</summary>
internal sealed class GpuPlotSurface : Grid
{
    private readonly IReadOnlyList<PlotDrawingLayer> _layers;
    private readonly double _lengthRatio;
    private readonly PlotSurfaceStyle _style;
    private double LayerHeight => _style.LayerHeight;
    private double RowPitch => LayerHeight + 12;
    private bool HasLayerLabels => _layers.Count > 1 || _layers.Any(layer => layer.Label is not null);
    internal double PlotLeft => HasLayerLabels ? Math.Max(26, _style.LabelSize * 2) : 0;
    internal double PlotWidth => DrawingWidthFor(ActualWidth);
    private Color AxisColor => _style.AxisColor ?? Color.FromArgb(255, 100, 108, 118);
    private CanvasControl? _gpu;
    private Canvas? _fallback;
    private bool _failed;
    internal bool UsesWin2D => _gpu is not null && !_failed;
    internal int DrawnFrames { get; private set; }
    internal bool UsesCompatibilityRenderer => _fallback is not null;

    public GpuPlotSurface(IReadOnlyList<PlotDrawingLayer> layers, double lengthRatio, string description, bool useCompatibilityRendering = false, PlotSurfaceStyle? style = null)
    {
        _layers = layers;
        _lengthRatio = double.IsFinite(lengthRatio) ? Math.Clamp(lengthRatio, 0.001, 1) : 1;
        var requested = style ?? new PlotSurfaceStyle();
        _style = requested with
        {
            LayerHeight = double.IsFinite(requested.LayerHeight) ? Math.Clamp(requested.LayerHeight, 20, 120) : 32,
            LineWidth = double.IsFinite(requested.LineWidth) ? Math.Clamp(requested.LineWidth, requested.HighContrast ? 2.5 : 1, 6) : 2,
            LabelSize = double.IsFinite(requested.LabelSize) ? Math.Clamp(requested.LabelSize, 10, 24) : 12,
            SharedPeak = requested.SharedPeak is > 0 ? requested.SharedPeak : null
        };
        _failed = useCompatibilityRendering;
        Height = Math.Max(84, layers.Count * RowPitch + 12); MinWidth = 180;
        Background = new SolidColorBrush(Colors.Transparent);
        AutomationProperties.SetName(this, description);
        Loaded += (_, _) => AttachRenderer();
        Unloaded += (_, _) => ReleaseRenderer();
        SizeChanged += (_, _) => { _gpu?.Invalidate(); DrawFallback(); };
    }

    internal int LayerIndexAt(double y) => _layers.Count == 0 ? 0
        : Math.Clamp((int)Math.Floor((y - 6) / RowPitch), 0, _layers.Count - 1);

    internal double PositionRatioAt(double x) => Math.Clamp((x - PlotLeft) / PlotWidth, 0, 1);

    private double DrawingWidthFor(double available) => Math.Max(1, available - PlotLeft - 1) * _lengthRatio;

    internal long PeakForLayer(int index) => _style.SharedPeak ?? Math.Max(1, _layers[index].Bins?.DefaultIfEmpty().Max() ?? 1);

    private void AttachRenderer()
    {
        if (_gpu is not null || _fallback is not null) return;
        if (_failed) { UseFallback(); return; }
        try
        {
            // Create the shared device inside the guarded path, before XAML's Loaded processing.
            _ = CanvasDevice.GetSharedDevice();
            _gpu = new CanvasControl { IsHitTestVisible = false, ClearColor = Colors.Transparent };
            _gpu.Draw += Draw;
            Children.Add(_gpu);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or TypeLoadException or DllNotFoundException or EntryPointNotFoundException)
        {
            UseFallback();
        }
    }

    private void Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        try
        {
            var width = (float)DrawingWidthFor(sender.ActualWidth);
            var left = (float)PlotLeft;
            using var format = new CanvasTextFormat { FontSize = (float)_style.LabelSize, VerticalAlignment = CanvasVerticalAlignment.Center };
            for (var index = 0; index < _layers.Count; index++)
            {
                var layer = _layers[index];
                var top = (float)(6 + index * RowPitch); var bottom = top + (float)LayerHeight;
                if (HasLayerLabels)
                    args.DrawingSession.DrawText(layer.Label ?? (index + 1).ToString(), new Windows.Foundation.Rect(0, top, left - 4, LayerHeight), AxisColor, format);
                args.DrawingSession.DrawLine(left, bottom, left + width, bottom, AxisColor, _style.HighContrast ? 2 : 1);
                if (layer.Bins is { } bins)
                {
                    var peak = PeakForLayer(index);
                    for (var b = 0; b < bins.Length; b++)
                    {
                        var height = (float)(Math.Clamp(bins[b] / (double)peak, 0, 1) * LayerHeight);
                        args.DrawingSession.FillRectangle(left + b * width / bins.Length, bottom - height, Math.Max(1, width / bins.Length - 1), height, layer.Color);
                    }
                }
                else
                {
                    if (layer.Positions.Length == 0) continue;
                    using var path = new CanvasPathBuilder(sender);
                    foreach (var x in layer.Positions.Select(position => left + (float)Math.Round(Math.Clamp(position, 0, 1) * width)).Distinct())
                    {
                        path.BeginFigure(x, top); path.AddLine(x, bottom); path.EndFigure(CanvasFigureLoop.Open);
                    }
                    using var geometry = CanvasGeometry.CreatePath(path);
                    args.DrawingSession.DrawGeometry(geometry, layer.Color, (float)_style.LineWidth);
                }
            }
            DrawnFrames++;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Device removal/remote sessions/unsupported adapters must not lose the results.
            _failed = true;
            DispatcherQueue.TryEnqueue(UseFallback);
        }
    }

    private void UseFallback()
    {
        _failed = true;
        ReleaseGpu();
        if (_fallback is null) { _fallback = new Canvas { IsHitTestVisible = false }; Children.Add(_fallback); }
        DrawFallback();
    }

    private void DrawFallback()
    {
        if (_fallback is null) return;
        _fallback.Children.Clear();
        var width = PlotWidth;
        var left = PlotLeft;
        for (var index = 0; index < _layers.Count; index++)
        {
            var layer = _layers[index]; var top = 6 + index * RowPitch; var bottom = top + LayerHeight;
            var brush = new SolidColorBrush(layer.Color);
            if (HasLayerLabels)
            {
                var label = new TextBlock { Text = layer.Label ?? (index + 1).ToString(), FontSize = _style.LabelSize, Foreground = new SolidColorBrush(AxisColor), Width = left - 4 };
                Canvas.SetLeft(label, 0); Canvas.SetTop(label, top + Math.Max(0, (LayerHeight - _style.LabelSize * 1.4) / 2));
                _fallback.Children.Add(label);
            }
            _fallback.Children.Add(new Line { X1 = left, X2 = left + width, Y1 = bottom, Y2 = bottom, Stroke = new SolidColorBrush(AxisColor), StrokeThickness = _style.HighContrast ? 2 : 1 });
            if (layer.Bins is { } bins)
            {
                var peak = PeakForLayer(index);
                for (var b = 0; b < bins.Length; b++)
                {
                    var height = Math.Clamp(bins[b] / (double)peak, 0, 1) * LayerHeight;
                    var bar = new Rectangle { Width = Math.Max(1, width / bins.Length - 1), Height = height, Fill = brush };
                    Canvas.SetLeft(bar, left + b * width / bins.Length); Canvas.SetTop(bar, bottom - height); _fallback.Children.Add(bar);
                }
            }
            else
            {
                var marks = new GeometryGroup();
                foreach (var x in layer.Positions.Select(position => left + Math.Round(Math.Clamp(position, 0, 1) * width)).Distinct())
                    marks.Children.Add(new LineGeometry { StartPoint = new(x, top), EndPoint = new(x, bottom) });
                _fallback.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = marks, Stroke = brush, StrokeThickness = _style.LineWidth });
            }
        }
    }

    private void ReleaseGpu()
    {
        if (_gpu is null) return;
        var gpu = _gpu; _gpu = null;
        gpu.Draw -= Draw;
        gpu.RemoveFromVisualTree();
        Children.Remove(gpu);
    }

    private void ReleaseRenderer()
    {
        ReleaseGpu();
        if (_fallback is not null) { Children.Remove(_fallback); _fallback = null; }
    }
}
