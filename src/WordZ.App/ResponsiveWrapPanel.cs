using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace WordZ.App;

/// <summary>Wraps command groups as the window or system text scale changes.</summary>
internal sealed class ResponsiveWrapPanel : Panel
{
    public double Spacing { get; set; } = 10;

    protected override Size MeasureOverride(Size availableSize)
    {
        double x = 0, y = 0, rowHeight = 0, width = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > availableSize.Width) { width = Math.Max(width, x - Spacing); x = 0; y += rowHeight + Spacing; rowHeight = 0; }
            x += size.Width + Spacing; rowHeight = Math.Max(rowHeight, size.Height);
        }
        return new Size(Math.Max(width, Math.Max(0, x - Spacing)), y + rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0, rowHeight = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > finalSize.Width) { x = 0; y += rowHeight + Spacing; rowHeight = 0; }
            child.Arrange(new Rect(x, y, Math.Min(size.Width, finalSize.Width), size.Height));
            x += size.Width + Spacing; rowHeight = Math.Max(rowHeight, size.Height);
        }
        return finalSize;
    }
}
