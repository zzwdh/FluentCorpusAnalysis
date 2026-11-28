using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace WordZ.App;

/// <summary>Wraps command groups as the window or system text scale changes.</summary>
internal sealed class ResponsiveWrapPanel : Panel
{
    public double Spacing { get; set; } = 10;
    public bool AlignItemsToBottom { get; set; }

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
        var rowStart = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            var size = Children[i].DesiredSize;
            if (x > 0 && x + size.Width > finalSize.Width)
            {
                ArrangeRow(rowStart, i);
                y += rowHeight + Spacing;
                x = rowHeight = 0;
                rowStart = i;
            }
            x += size.Width + Spacing; rowHeight = Math.Max(rowHeight, size.Height);
        }
        ArrangeRow(rowStart, Children.Count);
        return finalSize;

        void ArrangeRow(int start, int end)
        {
            double left = 0;
            for (var i = start; i < end; i++)
            {
                var child = Children[i];
                var size = child.DesiredSize;
                var top = AlignItemsToBottom ? y + rowHeight - size.Height : y;
                child.Arrange(new Rect(left, top, Math.Min(size.Width, finalSize.Width), size.Height));
                left += size.Width + Spacing;
            }
        }
    }
}
