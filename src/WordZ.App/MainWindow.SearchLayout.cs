using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private Grid BuildClusterQueryBar()
    {
        _query.Width = double.NaN;
        AutomationProperties.SetName(_query, L("词串检索词", "Cluster search query"));
        var queryInput = Labeled("Query", _query);
        queryInput.VerticalAlignment = VerticalAlignment.Bottom;

        var caseOption = Horizontal(_caseSensitive, TermHelpButton("Case Sensitive"));
        caseOption.Spacing = 4;
        var matching = Horizontal(Labeled("Search Mode", _searchMode), _wholeWord, caseOption);
        matching.AlignItemsToBottom = true;
        matching.VerticalAlignment = VerticalAlignment.Bottom;

        var bar = new Grid { ColumnSpacing = 12 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Put(bar, queryInput, 0);
        Put(bar, matching, 0, 1);
        bar.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 650;
            Grid.SetColumnSpan(queryInput, compact ? 2 : 1);
            Grid.SetRow(matching, compact ? 1 : 0);
            Grid.SetColumn(matching, compact ? 0 : 1);
            Grid.SetColumnSpan(matching, compact ? 2 : 1);
            matching.Margin = new Thickness(0, compact ? 8 : 0, 0, 0);
        };
        return bar;
    }

    private static Grid BuildResultToolbar(FrameworkElement title, TextBox filter, params UIElement[] commands)
    {
        var actions = Horizontal(commands);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.VerticalAlignment = VerticalAlignment.Center;
        filter.VerticalAlignment = VerticalAlignment.Center;

        var toolbar = new Grid { ColumnSpacing = 12 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        toolbar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        toolbar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Put(toolbar, title, 0);
        Put(toolbar, filter, 0, 1);
        Put(toolbar, actions, 0, 2);
        toolbar.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 650;
            var narrow = e.NewSize.Width < 420;
            Grid.SetColumnSpan(title, narrow ? 3 : 1);
            Grid.SetRow(filter, compact ? 1 : 0);
            Grid.SetColumn(filter, compact ? 0 : 1);
            Grid.SetColumnSpan(filter, compact ? 3 : 1);
            filter.Margin = new Thickness(0, compact ? 8 : 0, 0, 0);
            Grid.SetRow(actions, narrow ? 2 : 0);
            Grid.SetColumn(actions, narrow ? 0 : 2);
            Grid.SetColumnSpan(actions, narrow ? 3 : 1);
            actions.Margin = new Thickness(0, narrow ? 8 : 0, 0, 0);
        };
        return toolbar;
    }
}
