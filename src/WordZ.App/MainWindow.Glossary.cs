using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static WordZ.App.UiText;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private string _glossarySearchText = "";
    private string? _glossarySelectedName;
    private Grid? _glossaryRoot;
    private TextBox? _glossarySearch;
    private ListView? _glossaryList;
    private ContentControl? _glossaryDetails;
    private TextBlock? _glossaryIntroduction, _glossaryCount;
    private bool _glossaryUpdating, _termHelpOpening;
    private ContentDialog? _termHelpDialog;

    private FrameworkElement BuildGlossaryPage()
    {
        var root = new Grid { RowSpacing = 14 };
        _glossaryRoot = root;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _glossaryIntroduction = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = .7 };
        Put(root, _glossaryIntroduction, 0);
        _glossarySearch = new TextBox { Text = _glossarySearchText, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 220 };
        UiText.Protect(_glossarySearch);
        _glossaryCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = .65 };
        Put(root, Horizontal(_glossarySearch, _glossaryCount), 1);

        var workbench = new Grid { ColumnSpacing = 18, RowSpacing = 14 };
        workbench.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(285) });
        workbench.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        workbench.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        workbench.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _glossaryList = new ListView { SelectionMode = ListViewSelectionMode.Single, DisplayMemberPath = nameof(GlossaryEntry.Name) };
        UiText.Protect(_glossaryList);
        _glossaryDetails = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        Put(workbench, _glossaryList, 0);
        Grid.SetRowSpan(_glossaryList, 2);
        Put(workbench, _glossaryDetails, 0, 1);
        Grid.SetRowSpan(_glossaryDetails, 2);
        workbench.SizeChanged += (_, e) =>
        {
            if (!ReferenceEquals(_glossaryRoot, root)) return;
            var narrow = e.NewSize.Width < 740;
            workbench.ColumnDefinitions[0].Width = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(285);
            workbench.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            _glossaryList.Height = narrow ? 190 : double.NaN;
            Grid.SetColumnSpan(_glossaryList, narrow ? 2 : 1);
            Grid.SetRowSpan(_glossaryList, narrow ? 1 : 2);
            Grid.SetRow(_glossaryDetails, narrow ? 1 : 0);
            Grid.SetColumn(_glossaryDetails, narrow ? 0 : 1);
            Grid.SetColumnSpan(_glossaryDetails, narrow ? 2 : 1);
            Grid.SetRowSpan(_glossaryDetails, narrow ? 1 : 2);
        };
        Put(root, workbench, 2);
        _glossarySearch.TextChanged += (_, _) =>
        {
            if (_glossaryUpdating) return;
            _glossarySearchText = _glossarySearch.Text;
            PopulateGlossaryEntries();
        };
        _glossaryList.SelectionChanged += (_, _) =>
        {
            if (_glossaryUpdating) return;
            if (_glossaryList.SelectedItem is GlossaryEntry entry)
            {
                _glossarySelectedName = entry.Name;
                ShowGlossaryEntry(entry);
            }
        };
        RefreshGlossaryLanguage();
        return root;
    }

    private void RefreshGlossaryLanguage()
    {
        if (_glossaryRoot is not null && _glossarySearch is not null)
        {
            _glossaryIntroduction!.Text = L("按英文术语、中文或别名搜索。解释、例子与本软件统计口径可离线阅读；资料链接在浏览器中打开。",
                "Search English terms, Chinese or aliases. Read explanations, examples and this app's counting rules offline; source links open in your browser.");
            _glossarySearch.PlaceholderText = L("搜索术语或中文解释", "Search terms or explanations");
            AutomationProperties.SetName(_glossarySearch, L("搜索 Glossary", "Search glossary"));
            AutomationProperties.SetName(_glossaryList!, L("专业术语", "Technical terms"));
            PopulateGlossaryEntries();
        }
        if (_termHelpDialog is { } dialog && dialog.Tag is GlossaryEntry entry)
        {
            dialog.CloseButtonText = L("关闭", "Close");
            dialog.Content = GlossaryEntryScroll(entry, true);
        }
    }

    private void PopulateGlossaryEntries()
    {
        if (_glossaryList is null) return;
        _glossaryUpdating = true;
        try
        {
            var matches = GlossaryCatalog.All.Where(entry => entry.Matches(_glossarySearchText))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            _glossaryList.ItemsSource = matches;
            var selected = matches.FirstOrDefault(entry => entry.Name == _glossarySelectedName) ?? matches.FirstOrDefault();
            _glossaryList.SelectedItem = selected;
            if (selected is not null)
            {
                _glossarySelectedName = selected.Name;
                ShowGlossaryEntry(selected);
            }
            else _glossaryDetails!.Content = new TextBlock { Text = L("没有匹配术语。试试 KWIC、频次或 LogRatio。", "No matching terms. Try KWIC, frequency or LogRatio."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16) };
            _glossaryCount!.Text = L("{0} / {1} 个词条", "{0} / {1} entries", matches.Length, GlossaryCatalog.All.Count);
        }
        finally { _glossaryUpdating = false; }
    }

    private void ShowGlossaryEntry(GlossaryEntry entry)
    {
        if (_glossaryDetails is not null) _glossaryDetails.Content = GlossaryEntryScroll(entry, false);
    }

    private FrameworkElement GlossaryEntryScroll(GlossaryEntry entry, bool compact)
    {
        var panel = new StackPanel { Spacing = 16, Padding = new Thickness(compact ? 4 : 20), MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Stretch };
        UiText.Protect(panel);
        if (!compact) panel.Children.Add(new TextBlock { Text = entry.Name, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        panel.Children.Add(new TextBlock { Text = GlossaryCategory(entry.Category), FontSize = 12, Opacity = .65 });
        void Section(string zh, string en, GlossaryText text)
        {
            var section = new StackPanel { Spacing = 5 };
            section.Children.Add(new TextBlock { Text = L(zh, en), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            section.Children.Add(new TextBlock { Text = text.Current, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 14, LineHeight = 22 });
            panel.Children.Add(section);
        }
        Section("定义", "Definition", entry.Definition);
        Section("例子", "Example", entry.Example);
        Section("如何读结果", "Reading the result", entry.Interpretation);
        if (entry.Formula is not null)
        {
            Section("本软件公式", "Formula used by this app", entry.Formula);
            if (entry.Symbols is not null) Section("符号", "Symbols", entry.Symbols);
            if (entry.Calculation is not null) Section("计算示例", "Worked calculation", entry.Calculation);
        }
        Section("常见误解", "Common pitfalls", entry.Pitfall);
        Section("适用条件与本软件约定", "Conditions and app conventions", entry.Conditions);
        panel.Children.Add(new TextBlock { Text = L("参考资料", "Sources"), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        foreach (var source in entry.Sources)
        {
            var link = new HyperlinkButton
            {
                Content = new TextBlock { Text = source.Title, TextWrapping = TextWrapping.Wrap },
                NavigateUri = new Uri(source.Url), HorizontalAlignment = HorizontalAlignment.Left,
                HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(0), MaxWidth = 760
            };
            ToolTipService.SetToolTip(link, source.Url);
            AutomationProperties.SetName(link, L("{0}，在浏览器中打开", "{0}, open in browser", source.Title));
            panel.Children.Add(link);
        }
        panel.Children.Add(new TextBlock
        {
            Text = L("以上是结合本软件实现编写的摘要；外部资料不代表与其他软件的每个计数约定完全相同。",
                "These summaries describe this app's implementation; external references do not imply identical counting conventions in other software."),
            FontSize = 12, Opacity = .6, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
        });
        return new ScrollViewer { Content = panel, MaxHeight = compact ? 620 : double.PositiveInfinity, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private static string GlossaryCategory(string category) => category switch
    {
        "Corpus" => L("语料组织", "Corpus organization"),
        "Tools" => L("分析工具", "Analysis tools"),
        "Lexical rules" => L("分词与词形规则", "Token and lexical rules"),
        "Counts" => L("计数与分母", "Counts and denominators"),
        "Search" => L("检索与语境", "Search and context"),
        "Statistics" => L("统计与解释", "Statistics and interpretation"),
        "Dispersion" => L("位置分布", "Positional dispersion"),
        _ => category
    };

    private async void OpenTermHelp(string term)
    {
        if (_termHelpOpening || _termHelpDialog is not null || _page.XamlRoot is null) return;
        var entry = GlossaryCatalog.Find(term);
        if (entry is null) return;
        _termHelpOpening = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = _page.XamlRoot, Title = entry.Name, Tag = entry,
                Content = GlossaryEntryScroll(entry, true), CloseButtonText = L("关闭", "Close"),
                DefaultButton = ContentDialogButton.Close
            };
            _termHelpDialog = dialog;
            await dialog.ShowAsync();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // WinUI permits one ContentDialog per XamlRoot. An already-open
            // editor owns focus; another help click must not crash or replace it.
            System.Diagnostics.Debug.WriteLine($"Term help could not open: {ex.Message}");
        }
        finally { _termHelpDialog = null; _termHelpOpening = false; }
    }
}
