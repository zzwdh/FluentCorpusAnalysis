using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private int _settingsTabIndex;

    private static FrameworkElement SettingsRow(string title, string? description, FrameworkElement control)
    {
        var row = new Grid { ColumnSpacing = 24, Padding = new Thickness(0, 12, 0, 12) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(description))
            label.Children.Add(StudioDescription(description));
        control.VerticalAlignment = VerticalAlignment.Center;
        if (string.IsNullOrEmpty(AutomationProperties.GetName(control))) AutomationProperties.SetName(control, title);
        Put(row, label, 0); Put(row, control, 0, 1);
        row.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 480;
            if (narrow)
            {
                if (row.RowDefinitions.Count == 0)
                {
                    row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }
                Grid.SetColumnSpan(label, 2); Grid.SetRow(control, 1); Grid.SetColumn(control, 0); Grid.SetColumnSpan(control, 2);
                control.HorizontalAlignment = HorizontalAlignment.Left; control.Margin = new Thickness(0, 10, 0, 0);
            }
            else
            {
                Grid.SetColumnSpan(label, 1); Grid.SetRow(control, 0); Grid.SetColumn(control, 1); Grid.SetColumnSpan(control, 1);
                control.HorizontalAlignment = HorizontalAlignment.Right; control.Margin = new Thickness(0);
            }
        };
        return row;
    }

    private static FrameworkElement SettingsSection(string title, string? description, params UIElement[] rows)
    {
        var section = new StackPanel { Spacing = 10 };
        var heading = new StackPanel { Spacing = 4 };
        heading.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (!string.IsNullOrWhiteSpace(description)) heading.Children.Add(StudioDescription(description));
        section.Children.Add(heading);
        var content = new StackPanel { Spacing = 0 };
        foreach (var row in rows) content.Children.Add(row);
        section.Children.Add(StudioSurface(content, new Thickness(20, 8, 20, 8)));
        return section;
    }

    private void AddSettingsTab(TabView tabs, string title, Symbol symbol, StackPanel content)
    {
        content.Margin = new Thickness(0, 22, 16, 16);
        content.HorizontalAlignment = HorizontalAlignment.Left;
        var scroll = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalContentAlignment = HorizontalAlignment.Left };
        scroll.SizeChanged += (_, e) => content.Width = Math.Max(0, Math.Min(1080, e.NewSize.Width - 18));
        tabs.TabItems.Add(new TabViewItem { Header = title, IconSource = new SymbolIconSource { Symbol = symbol }, IsClosable = false, Content = scroll });
        ConfigureAccessibility(content);
    }
}
