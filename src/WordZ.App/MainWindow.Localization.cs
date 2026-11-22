using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private readonly Grid _auxiliaryPanel = new() { Visibility = Visibility.Collapsed, RowSpacing = 14 };
    private readonly Grid _auxiliaryContent = new();
    private string? _auxiliaryKind;
    private string _mainPageTitle = "";
    private TextBlock? _auxiliaryTitle;
    private ComboBox? _languageSelector;
    private bool _refreshingLocale;

    private void InitializeLocalization()
    {
        _auxiliaryPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _auxiliaryPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var heading = new Grid { ColumnSpacing = 16 };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var back = ActionButton(L("返回工作区", "Back to workspace"), () => { CloseAuxiliaryPage(); return Task.CompletedTask; });
        _auxiliaryTitle = new TextBlock { FontSize = 24, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Put(heading, back, 0); Put(heading, _auxiliaryTitle, 0, 1);
        Put(_auxiliaryPanel, heading, 0); Put(_auxiliaryPanel, _auxiliaryContent, 1);
        _page.Loaded += (_, _) => RefreshLocalizedControls();
        UpdateLocalizedWindowTitle();
    }

    private void OpenAuxiliaryPage(string kind)
    {
        if (_auxiliaryKind == kind) return;
        _motion.StopWithin(_body);
        _motion.StopWithin(_auxiliaryPanel);
        _auxiliaryKind = kind;
        _body.Visibility = Visibility.Collapsed;
        _auxiliaryPanel.Visibility = Visibility.Visible;
        _auxiliaryContent.Children.Clear();
        if (kind == "settings") ShowSettings();
        else _auxiliaryContent.Children.Add(BuildGlossaryPage());
        _suppressNavigation = true;
        _navigation.SelectedItem = kind == "settings" ? _navigation.SettingsItem
            : _navigation.MenuItems.OfType<NavigationViewItem>().First(item => item.Tag as string == kind);
        _suppressNavigation = false;
        ConfigureAccessibility(_auxiliaryPanel);
        RefreshLocalizedControls();
        _motion.Play(_auxiliaryPanel, FluentMotionKind.DrillIn);
    }

    private void CloseAuxiliaryPage()
    {
        if (_auxiliaryKind is null) return;
        _motion.StopWithin(_auxiliaryPanel);
        _auxiliaryKind = null;
        _auxiliaryPanel.Visibility = Visibility.Collapsed;
        _body.Visibility = Visibility.Visible;
        _suppressNavigation = true;
        _navigation.SelectedItem = _navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(item => item.Tag as string == _route);
        _suppressNavigation = false;
        UpdateLocalizedWindowTitle();
        _motion.Play(_body, FluentMotionKind.DrillOut);
    }

    private void UpdateLocalizedWindowTitle()
    {
        var title = _auxiliaryKind switch { "settings" => L("设置", "Settings"), "glossary" => L("术语词典", "Glossary"), _ => UiText.Translate(_mainPageTitle) };
        Title = string.IsNullOrEmpty(title) ? ProductName : $"{ProductName} · {title}";
        _captionTitle.Text = Title;
        if (_auxiliaryTitle is not null) _auxiliaryTitle.Text = title;
    }

    private void RefreshLocalizedControls()
    {
        if (_desktopDisposed || _refreshingLocale || Content is not DependencyObject root) return;
        _refreshingLocale = true;
        try
        {
            UiText.ApplyTo(root);
            if (_navigation.SettingsItem is NavigationViewItem item) item.Content = L("设置", "Settings");
            UpdateLocalizedWindowTitle();
        }
        finally { _refreshingLocale = false; }
    }

    private void ChangeInterfaceLanguage(string language)
    {
        if (_settings.Language == language) return;
        var next = _settings with { Language = language };
        try { next.Save(_dataDirectory); }
        catch (Exception exception) { ShowError(exception); return; }
        _settings = next;
        UiText.SetLanguage(language);
        RefreshLocalizedControls();
        RefreshLibraryLanguage();
        RefreshGlossaryLanguage();
        UpdateDesktopPower();
        // A second pass updates newly realized selection-box and tab templates.
        DispatcherQueue.TryEnqueue(RefreshLocalizedControls);
    }

    private Button TermHelpButton(string term)
    {
        var button = new Button { Content = "?", MinWidth = 24, MinHeight = 24, Width = 24, Height = 24,
            Padding = new Thickness(0), FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Visibility = GlossaryCatalog.Find(term) is null ? Visibility.Collapsed : Visibility.Visible };
        AutomationProperties.SetName(button, L("解释 {0}", "Explain {0}", term));
        ToolTipService.SetToolTip(button, L("查看定义、公式与例子", "View definition, formulas and examples"));
        button.Click += (_, _) => OpenTermHelp(term);
        button.Tapped += (_, args) => args.Handled = true;
        return button;
    }
}
