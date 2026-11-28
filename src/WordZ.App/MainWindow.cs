using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WordZ.Core.Analysis;
using WordZ.Core.Storage;
using Windows.Graphics;

namespace WordZ.App;

public sealed partial class MainWindow : Window
{
    private readonly NavigationView _navigation = new() { IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed, IsSettingsVisible = true, OpenPaneLength = 226, PaneDisplayMode = NavigationViewPaneDisplayMode.Auto, ExpandedModeThresholdWidth = 1000, CompactModeThresholdWidth = 700, IsTitleBarAutoPaddingEnabled = false };
    private readonly Grid _page = new() { RowSpacing = 8, Padding = new Thickness(28, 18, 28, 12) };
    private readonly InfoBar _notice = new() { IsClosable = true };
    private readonly TextBlock _captionTitle = new() { Text = ProductName, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _catalogCaption = new() { FontSize = 12, Opacity = .65, TextWrapping = TextWrapping.Wrap };
    private readonly Grid _body = new();
    private readonly TextBlock _status = new() { Text = L("正在打开语料库…", "Opening the corpus library…"), FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap };
    private readonly TextAnalysisService _engine;
    private readonly AnalysisCalculator _analysisCalculator;
    private readonly CorpusRepository _repository;
    private readonly string _dataDirectory;
    private IReadOnlyList<CorpusDocumentInfo> _documents = [];
    private IReadOnlyList<CorpusFolder> _folders = [];
    private IReadOnlyList<CorpusSet> _sets = [];
    private readonly HashSet<long> _selectedDocuments = [];
    private readonly AnalysisCoordinator _analysisOperations = new();
    private AnalysisCoordinator.AnalysisOperation? _analysisCancellation => _analysisOperations.Current;
    private long _generation => _analysisOperations.Generation;
    private bool _initialized;
    private string _route = "library";

    public MainWindow()
    {
        Title = ProductName;
        AppWindow.Resize(new SizeInt32(1560, 1040));
        SystemBackdrop = new MicaBackdrop();
        _dataDirectory = Environment.GetEnvironmentVariable("WORDZ_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordZ");
        Directory.CreateDirectory(_dataDirectory);
        _repository = new CorpusRepository(Path.Combine(_dataDirectory, "library.db"));
        _tokenIndex = new SqliteAnalysisTokenCache(Path.Combine(_dataDirectory, "token-index.db"));
        _engine = new TextAnalysisService(tokenCache: _tokenIndex);
        _analysisCalculator = new AnalysisCalculator(_engine, UiText.L, UiText.Fragment);

        var brand = new StackPanel { Margin = new Thickness(16, 10, 8, 8) };
        var brandName = StudioThemedText(ProductName, "AccentTextFillColorPrimaryBrush");
        brandName.FontSize = 16; brandName.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        brandName.TextWrapping = TextWrapping.Wrap;
        brand.Children.Add(brandName);
        _navigation.PaneHeader = brand;
        AddNavigation(L("语料库", "Library"), "library", Symbol.Library);
        AddNavigation("Frequency", "frequency", Symbol.Calculator);
        AddNavigation("KWIC", "kwic", Symbol.Find);
        AddNavigation("Plot", "plot", Symbol.ShowResults);
        AddNavigation(L("原文阅读", "Source reader"), "locator", Symbol.Document);
        AddNavigation("NGram", "ngram", Symbol.List);
        AddNavigation("Clusters", "cluster", Symbol.Link);
        AddNavigation("Collocates", "collocate", Symbol.People);
        AddNavigation("Corpus Comparison", "compare", Symbol.Switch);
        AddNavigation("Keywords", "keyword", Symbol.Important);
        AddNavigation("Chi-square", "chi", Symbol.Calculator);
        AddNavigation(L("术语词典", "Glossary"), "glossary", Symbol.Help);
        _navigation.PaneFooter = new Border { Child = _catalogCaption, Padding = new Thickness(18, 10, 14, 14) };

        _page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var bodyLayer = new Grid(); bodyLayer.Children.Add(_body); bodyLayer.Children.Add(_auxiliaryPanel);
        Put(_page, _notice, 0); Put(_page, bodyLayer, 1); Put(_page, _status, 2);
        _navigation.Content = _page;
        var shell = new Grid();
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var titleBar = new Grid { Padding = new Thickness(16, 0, 160, 0) };
        titleBar.Children.Add(_captionTitle);
        Put(shell, titleBar, 0); Put(shell, _navigation, 1);
        Content = shell;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(titleBar);
        LoadAnalysisPreferences();
        LoadLexicalPreferences();
        InitializeDesktopFeatures();
        InitializeLocalization();
        InitializeMotion();
        _page.SizeChanged += (_, e) => _page.Padding = new Thickness(e.NewSize.Width < 720 ? 14 : 28, 18, e.NewSize.Width < 720 ? 14 : 28, 12);
        _navigation.SelectionChanged += async (_, args) =>
        {
            if (!_initialized || _suppressNavigation) return;
            try
            {
                var selectedRoute = args.IsSettingsSelected ? "settings" : (args.SelectedItemContainer?.Tag as string ?? "library");
                if (selectedRoute != _route || _auxiliaryKind is not null) await NavigateAsync(selectedRoute);
            }
            catch (Exception ex) { ShowError(ex); }
        };
        _navigation.SelectedItem = _navigation.MenuItems.OfType<NavigationViewItem>().First();
        _page.Loaded += async (_, _) => await InitializeApplicationAsync();
        Closed += (_, _) => { SaveWorkspaceOnClose(); CancelLibraryOperationsOnClose(); _analysisOperations.Invalidate(); _suggestionCancellation?.Cancel(); DisposeFolderWatcher(); DisposeDesktopFeatures(); };
    }

    private void AddNavigation(string label, string tag, Symbol icon)
    {
        var item = new NavigationViewItem { Content = label, Tag = tag, Icon = new SymbolIcon(icon), MinHeight = 36 };
        ToolTipService.SetToolTip(item, label);
        _navigation.MenuItems.Add(item);
    }

    private async Task NavigateAsync(string route)
    {
        if (route is "settings" or "glossary") { OpenAuxiliaryPage(route); return; }
        if (_auxiliaryKind is not null)
        {
            CloseAuxiliaryPage();
            if (route == _route) return;
        }
        RetireAnalysisQueryHandlers();
        CaptureAnalysisSession();
        ClearKwicWorkflowState();
        _plotDocuments = []; _orderedPlots = []; _plotStatistics.Clear();
        _lastCompletedCalculation = null; _lastCompletedParameters = null;
        _suggestionCancellation?.Cancel();
        _analysisOperations.Invalidate();
        _allRows = [];
        _visibleRows = [];
        _lastAnalysisDocuments = [];
        _motion.StopWithin(_body);
        if (_resultHost is not null) _resultHost.Children.Clear();
        if (_resultList is not null) _resultList.Items.Clear();
        _route = route;
        _suppressNavigation = true;
        _navigation.SelectedItem = route == "settings" ? _navigation.SettingsItem : _navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(item => item.Tag as string == route);
        _suppressNavigation = false;
        _notice.IsOpen = false;
        _status.Text = L("{0:N0} 篇文本 · {1:N0} 字符 · {2} 个语料集", "{0:N0} documents · {1:N0} characters · {2} corpus sets", _documents.Count, _documents.Sum(d => d.CharacterCount), _sets.Count);
        _body.Children.Clear();
        _page.KeyboardAccelerators.Clear();
        if (route == "library") await ShowLibraryAsync();
        else if (route == "locator") ShowLocator();
        else if (route == "chi") ShowChiSquare();
        else ShowAnalysisPage(route);
        ConfigureAccessibility(_body);
        RefreshLocalizedControls();
        ScheduleWorkspaceSave();
        if (_route == route && _auxiliaryKind is null) _motion.Play(_body, FluentMotionKind.Page);
    }

    private async Task RefreshCatalogAsync(CancellationToken cancellationToken = default)
    {
        _suggestionCacheKey = null; _suggestionCancellation?.Cancel();
        _documents = await _repository.ListDocumentsAsync(cancellationToken: cancellationToken);
        _folders = await _repository.ListFoldersAsync(cancellationToken);
        _sets = await _repository.ListSetsAsync(cancellationToken);
        await RefreshCorpusToolsCatalogAsync(cancellationToken);
        _catalogCaption.Text = L("本地语料库\n{0:N0} 篇文本 · {1:N0} 个语料集", "Local corpus library\n{0:N0} documents · {1:N0} corpus sets", _documents.Count, _sets.Count);
        InvalidateAnalysisSessions();
        _selectedDocuments.IntersectWith(_documents.Select(d => d.Id));
        _status.Text = L("{0:N0} 篇文本 · {1:N0} 字符 · {2} 个语料集", "{0:N0} documents · {1:N0} characters · {2} corpus sets", _documents.Count, _documents.Sum(d => d.CharacterCount), _sets.Count);
    }

    private void SetPageTitle(string title)
    {
        _mainPageTitle = title;
        UpdateLocalizedWindowTitle();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_body, title);
    }

    private void ShowError(Exception exception)
    {
        _notice.ActionButton = null;
        DiagnosticsService.CaptureHandled(exception, "ui.operation");
        _notice.Title = L("操作未完成", "Operation incomplete");
        _notice.Message = exception is OperationCanceledException ? L("操作已取消。", "The operation was cancelled.") : exception.Message;
        _notice.Severity = exception is OperationCanceledException ? InfoBarSeverity.Informational : InfoBarSeverity.Error;
        _notice.IsOpen = true;
    }

    private void Notify(string message)
    {
        _notice.ActionButton = null;
        _notice.Title = ""; _notice.Message = message; _notice.Severity = InfoBarSeverity.Success; _notice.IsOpen = true;
    }

    private static Button CreateCommandButton(string title) =>
        new() { Content = title, MinHeight = 36, CornerRadius = new CornerRadius(6), Padding = new Thickness(13, 7, 13, 7) };

    private Button ActionButton(string title, Func<Task> action, bool accent = false)
    {
        var button = CreateCommandButton(title);
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); }
            catch (Exception ex) { ShowError(ex); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    private static ResponsiveWrapPanel Horizontal(params UIElement[] elements)
    {
        var panel = new ResponsiveWrapPanel { Spacing = 10 };
        foreach (var element in elements) panel.Children.Add(element);
        return panel;
    }

    private static void Put(Grid grid, FrameworkElement element, int row, int column = 0)
    {
        Grid.SetRow(element, row); Grid.SetColumn(element, column); grid.Children.Add(element);
    }

    private StackPanel Labeled(string label, FrameworkElement control, FrameworkElement? headingDetail = null)
    {
        var panel = new StackPanel { Spacing = 5 };
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        heading.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
        var term = GlossaryCatalog.Find(label);
        if (term is not null) heading.Children.Add(TermHelpButton(label));
        if (headingDetail is not null) heading.Children.Add(headingDetail);
        panel.Children.Add(heading);
        panel.Children.Add(control); return panel;
    }

    private async Task<string?> AskTextAsync(string title, string label)
    {
        var input = new TextBox { Header = label, MinWidth = 320 };
        var dialog = new ContentDialog { Title = title, Content = input, PrimaryButtonText = L("确定", "OK"), CloseButtonText = L("取消", "Cancel"), DefaultButton = ContentDialogButton.Primary, XamlRoot = _page.XamlRoot };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? input.Text.Trim() : null;
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var dialog = new ContentDialog { Title = title, Content = message, PrimaryButtonText = L("确定", "OK"), CloseButtonText = L("取消", "Cancel"), XamlRoot = _page.XamlRoot };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

}
