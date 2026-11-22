using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;

namespace WordZ.App;

public sealed partial class MainWindow
{
    // ThemeResource stays attached to the element, so explicit and system themes update together.
    private static Border StudioSurface(UIElement child, Thickness? padding = null)
    {
        var border = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource CardBackgroundFillColorDefaultBrush}' BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}' BorderThickness='1' CornerRadius='12'/>");
        border.Padding = padding ?? new Thickness(20);
        border.Child = child;
        return border;
    }

    private static TextBlock StudioEyebrow(string text)
    {
        var block = StudioDescription(text);
        block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        block.CharacterSpacing = 45;
        return block;
    }

    private static TextBlock StudioDescription(string text, double size = 12)
    {
        var block = StudioThemedText(text, "WordZSecondaryTextBrush");
        block.FontSize = size;
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    private static FrameworkElement StudioEmptyState(string title, string detail)
    {
        var content = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, MaxWidth = 440, Margin = new Thickness(12) };
        content.Children.Add(StudioDescription(title, 14));
        if (!string.IsNullOrWhiteSpace(detail)) content.Children.Add(StudioDescription(detail));
        AutomationProperties.SetName(content, title);
        return content;
    }

    private MenuFlyoutItem StudioMenuItem(string title, Func<Task> action)
    {
        var item = new MenuFlyoutItem { Text = title };
        item.Click += async (_, _) =>
        {
            item.IsEnabled = false;
            try { await action(); }
            catch (Exception ex) { ShowError(ex); }
            finally { item.IsEnabled = true; }
        };
        return item;
    }

    private static TextBlock StudioThemedText(string text, string resource)
    {
        var block = (TextBlock)XamlReader.Load($"<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Foreground='{{ThemeResource {resource}}}'/>");
        block.Text = text;
        return block;
    }

    private static Border StudioPill(string text)
    {
        var label = StudioThemedText(text, "AccentTextFillColorPrimaryBrush");
        label.FontSize = 12; label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var border = StudioSurface(label, new Thickness(10, 5, 10, 5));
        border.CornerRadius = new CornerRadius(16);
        return border;
    }
}
