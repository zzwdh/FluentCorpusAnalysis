using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WordZ.Core.Storage;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private Grid? _libraryPresentationRoot, _libraryEmptyHost, _libraryFileHeader;
    private Border? _libraryScopeSidebar, _librarySelectionBar;
    private ListView? _libraryRangeList;
    private ColumnDefinition? _librarySidebarColumn;
    private TextBlock? _libraryScopeTitle, _libraryCountLabel, _librarySelectedLabel;
    private int _libraryVisibleCount;
    private bool _libraryWideFileRows, _librarySyncingRange;
    private Dictionary<string, long> _libraryScopeCounts = [];

    private FrameworkElement BuildLibraryOverviewToolbar()
    {
        var summary = new StackPanel { Spacing = 4, MinWidth = 230 };
        summary.Children.Add(new TextBlock { Text = L("{0:N0} 篇文本  ·  {1:N0} 字符  ·  {2:N0} 个语料集", "{0:N0} documents  ·  {1:N0} characters  ·  {2:N0} corpus sets", _documents.Count, _documents.Sum(d => d.CharacterCount), _sets.Count), FontSize = 14, Opacity = .8, TextWrapping = TextWrapping.Wrap });
        var importMenu = new MenuFlyout();
        importMenu.Items.Add(StudioMenuItem(L("导入文件…", "Import files…"), ImportFilesAsync));
        importMenu.Items.Add(StudioMenuItem(L("导入文件夹…", "Import folder…"), ImportFolderAsync));
        var import = new Button { Content = L("导入语料", "Import documents"), Flyout = importMenu, MinHeight = 38, Padding = new Thickness(18, 7, 18, 7), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var createMenu = new MenuFlyout();
        createMenu.Items.Add(StudioMenuItem(L("新建文件夹…", "New folder…"), CreateFolderAsync));
        createMenu.Items.Add(StudioMenuItem(L("新建语料集…", "New corpus set…"), CreateSetAsync));
        var create = new Button { Content = L("新建", "New"), Flyout = createMenu, MinHeight = 38 };
        var moreMenu = new MenuFlyout();
        moreMenu.Items.Add(StudioMenuItem(L("回收站", "Recycle bin"), ShowRecycleBinAsync));
        moreMenu.Items.Add(StudioMenuItem(L("检查并整理语料库", "Check and optimize library"), OrganizeLibraryAsync));
        moreMenu.Items.Add(new MenuFlyoutSeparator());
        moreMenu.Items.Add(StudioMenuItem(L("载入示例语料", "Load example corpora"), ImportDemoAsync));
        var more = new Button { Content = new SymbolIcon(Symbol.More), Flyout = moreMenu, MinHeight = 38, MinWidth = 38 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, L("更多语料操作", "More corpus actions"));
        ToolTipService.SetToolTip(more, L("更多操作", "More actions"));
        var commands = Horizontal(import, create, more, _cancelImportButton!);
        var toolbar = new Grid { ColumnSpacing = 20, RowSpacing = 12 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Put(toolbar, summary, 0); Put(toolbar, commands, 0, 1);
        toolbar.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 650;
            if (toolbar.RowDefinitions.Count == 0) { toolbar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); toolbar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); }
            Grid.SetRow(commands, compact ? 1 : 0); Grid.SetColumn(commands, compact ? 0 : 1); Grid.SetColumnSpan(commands, compact ? 2 : 1);
            Grid.SetColumnSpan(summary, compact ? 2 : 1);
        };
        return toolbar;
    }

    private Border BuildLibraryScopeSidebar(IReadOnlyList<ScopeChoice> choices)
    {
        PrepareLibraryScopeCounts();
        var sidebar = new Grid { RowSpacing = 12 };
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Put(sidebar, StudioEyebrow(L("语料范围", "Corpus scope")), 0);
        var ranges = new ListView { SelectionMode = ListViewSelectionMode.Single, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        _libraryRangeList = ranges;
        string? group = null;
        foreach (var choice in choices)
        {
            var nextGroup = choice.Key.StartsWith("folder:") ? L("文件夹", "Folders") : choice.Key.StartsWith("set:") ? L("语料集", "Corpus sets") : choice.Key.StartsWith("meta:") ? L("元数据子语料", "Metadata subcorpora") : L("全部", "All");
            if (nextGroup != group && nextGroup != L("全部", "All"))
                ranges.Items.Add(new ListViewItem { Content = StudioEyebrow(nextGroup), IsEnabled = false, Padding = new Thickness(8, 16, 8, 4) });
            group = nextGroup;
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var symbol = choice.Key.StartsWith("folder:") ? Symbol.Folder : choice.Key.StartsWith("set:") ? Symbol.Library : Symbol.Document;
            Put(row, new SymbolIcon(symbol) { Opacity = .65 }, 0);
            var scopeName = new TextBlock { Text = LibraryScopeTitle(choice), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
            if (choice.Key != "all") UiText.Protect(scopeName);
            Put(row, scopeName, 0, 1);
            Put(row, new TextBlock { Text = LibraryScopeDocumentCount(choice).ToString("N0"), Opacity = .5, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, 0, 2);
            var item = new ListViewItem { Content = row, Tag = choice, Padding = new Thickness(8, 5, 8, 5), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            ToolTipService.SetToolTip(item, choice.Label);
            ConfigureAccessibility(row);
            ranges.Items.Add(item);
            if (choice.Key == "all") ranges.SelectedItem = item;
        }
        ranges.SelectionChanged += (_, _) =>
        {
            if (_librarySyncingRange || ranges.SelectedItem is not ListViewItem { Tag: ScopeChoice choice } || _libraryScope is null) return;
            _libraryScope.SelectedItem = choice;
        };
        Put(sidebar, ranges, 1);
        Put(sidebar, new TextBlock { Text = L("拖入文件或文件夹\nTXT · DOCX · PDF", "Drop files or folders here\nTXT · DOCX · PDF"), Opacity = .55, FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 20 }, 2);
        return StudioSurface(sidebar, new Thickness(12, 16, 12, 16));
    }

    private Border BuildLibrarySelectionBar()
    {
        _librarySelectedLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(4, 0, 8, 0) };
        var content = Horizontal(_librarySelectedLabel,
            ActionButton(L("分析所选", "Analyze selected"), () => NavigateAsync("frequency"), true),
            ActionButton(L("移到文件夹", "Move to folder"), MoveSelectedAsync), ActionButton(L("管理语料集", "Manage corpus sets"), EditMembershipAsync));
        var selectionMenu = new MenuFlyout();
        selectionMenu.Items.Add(StudioMenuItem(L("用 KWIC 检索所选", "Search selected with KWIC"), () => NavigateAsync("kwic")));
        selectionMenu.Items.Add(StudioMenuItem(L("编辑元数据", "Edit metadata"), () => ShowMetadataEditorAsync(_selectedDocuments.ToArray())));
        selectionMenu.Items.Add(StudioMenuItem(L("移入回收站", "Move to recycle bin"), DeleteSelectedAsync));
        selectionMenu.Items.Add(new MenuFlyoutSeparator());
        selectionMenu.Items.Add(StudioMenuItem(L("取消选择", "Clear selection"), () =>
        {
            _selectedDocuments.Clear(); _libraryList?.SelectedItems.Clear(); UpdateLibrarySelectionPresentation(); return Task.CompletedTask;
        }));
        content.Children.Add(new Button { Content = L("更多", "More"), Flyout = selectionMenu });
        var border = StudioSurface(content, new Thickness(10)); border.Visibility = Visibility.Collapsed;
        return border;
    }

    private Grid BuildLibraryFileHeader()
    {
        var header = LibraryRowGrid();
        header.Margin = new Thickness(44, 0, 8, 0);
        foreach (var (text, column) in new[] { (L("文件名", "File name"), 0), (L("位置", "Location"), 1), (L("字符", "Characters"), 2), (L("导入时间", "Imported"), 3) })
            Put(header, new TextBlock { Text = text, FontSize = 12, Opacity = .55, Padding = new Thickness(0, 4, 8, 6) }, 0, column);
        return header;
    }

    private static Grid LibraryRowGrid()
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 180 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        return grid;
    }

    private FrameworkElement BuildLibraryFileRow(CorpusDocumentInfo info)
    {
        var grid = LibraryRowGrid(); grid.MinHeight = 54;
        var title = new Grid { ColumnSpacing = 12 };
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Put(title, new SymbolIcon(Symbol.Document) { Opacity = .55, VerticalAlignment = VerticalAlignment.Center }, 0);
        var words = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var documentName = new TextBlock { Text = info.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
        UiText.Protect(documentName);
        words.Children.Add(documentName);
        var extension = Path.GetExtension(info.Name).TrimStart('.').ToUpperInvariant();
        words.Children.Add(new TextBlock { Text = _libraryWideFileRows ? L("{0}  ·  {1:N1} KB", "{0}  ·  {1:N1} KB", extension.Length > 0 ? extension : L("文本", "Text"), info.Utf8ByteCount / 1024d) : L("{0}  ·  {1:N0} 字符  ·  {2:yyyy/MM/dd}", "{0}  ·  {1:N0} characters  ·  {2:yyyy/MM/dd}", FolderPath(info.FolderId), info.CharacterCount, info.ImportedAt.ToLocalTime()), FontSize = 12, Opacity = .55, TextTrimming = TextTrimming.CharacterEllipsis });
        Put(title, words, 0, 1); Put(grid, title, 0);
        var folderName = new TextBlock { Text = FolderPath(info.FolderId), Opacity = .65, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        UiText.Protect(folderName);
        Put(grid, folderName, 0, 1);
        Put(grid, new TextBlock { Text = info.CharacterCount.ToString("N0"), Opacity = .75, VerticalAlignment = VerticalAlignment.Center }, 0, 2);
        Put(grid, new TextBlock { Text = info.ImportedAt.ToLocalTime().ToString("yyyy/MM/dd"), Opacity = .65, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 }, 0, 3);
        if (!_libraryWideFileRows)
        {
            for (var i = 1; i < 4; i++) { grid.ColumnDefinitions[i].Width = new GridLength(0); grid.Children[i].Visibility = Visibility.Collapsed; }
        }
        ToolTipService.SetToolTip(grid, info.Name + "\n" + FolderPath(info.FolderId));
        ConfigureAccessibility(grid);
        return grid;
    }

    private void RefreshLibraryLanguage()
    {
        if (_libraryScopeTitle is not null) _libraryScopeTitle.Text = LibraryScopeTitle(_libraryScope?.SelectedItem as ScopeChoice);
        if (_libraryList is not null)
            foreach (var item in _libraryList.Items.OfType<ListViewItem>())
                if (item.Tag is CorpusDocumentInfo info) { item.Content = BuildLibraryFileRow(info); ConfigureLibraryReadingItem(item); }
    }

    private string LibraryScopeTitle(ScopeChoice? choice)
    {
        if (choice?.Key.StartsWith("folder:") == true && long.TryParse(choice.Key[7..], out var folderId))
            return _folders.FirstOrDefault(folder => folder.Id == folderId)?.Name ?? L("文件夹", "Folders");
        if (choice?.Key.StartsWith("set:") == true && long.TryParse(choice.Key[4..], out var setId))
            return _sets.FirstOrDefault(set => set.Id == setId)?.Name ?? L("语料集", "Corpus sets");
        if (choice?.Key.StartsWith("meta:") == true && long.TryParse(choice.Key[5..], out var metadataId))
            return _metadataSubcorpora.FirstOrDefault(scope => scope.Id == metadataId)?.Name ?? L("元数据子语料", "Metadata subcorpora");
        return L("全部文本", "All documents");
    }

    private void SyncLibrarySidebarSelection()
    {
        if (_libraryRangeList is null || _libraryScope?.SelectedItem is not ScopeChoice selected) return;
        _librarySyncingRange = true;
        try { _libraryRangeList.SelectedItem = _libraryRangeList.Items.OfType<ListViewItem>().FirstOrDefault(item => item.Tag is ScopeChoice choice && choice.Key == selected.Key); }
        finally { _librarySyncingRange = false; }
    }

    private long LibraryScopeDocumentCount(ScopeChoice choice) => _libraryScopeCounts.GetValueOrDefault(choice.Key);

    private void PrepareLibraryScopeCounts()
    {
        _libraryScopeCounts = new() { ["all"] = _documents.Count };
        foreach (var set in _sets) _libraryScopeCounts[$"set:{set.Id}"] = set.DocumentCount;
        foreach (var scope in _metadataSubcorpora) _libraryScopeCounts[$"meta:{scope.Id}"] = scope.DocumentCount;
        var folders = _folders.ToDictionary(folder => folder.Id);
        foreach (var group in _documents.Where(document => document.FolderId.HasValue).GroupBy(document => document.FolderId!.Value))
        {
            long? current = group.Key;
            var count = group.LongCount();
            var seen = new HashSet<long>();
            while (current.HasValue && seen.Add(current.Value))
            {
                var key = $"folder:{current.Value}";
                _libraryScopeCounts[key] = _libraryScopeCounts.GetValueOrDefault(key) + count;
                current = folders.TryGetValue(current.Value, out var folder) ? folder.ParentId : null;
            }
        }
    }

    private void ApplyLibraryPresentationLayout(double width)
    {
        if (_route != "library" || _libraryPresentationRoot is null) return;
        var sidebar = width >= 850;
        if (_librarySidebarColumn is not null) _librarySidebarColumn.Width = new GridLength(sidebar ? 220 : 0);
        if (_libraryScopeSidebar is not null) _libraryScopeSidebar.Visibility = sidebar ? Visibility.Visible : Visibility.Collapsed;
        if (_libraryScope is not null) _libraryScope.Visibility = sidebar ? Visibility.Collapsed : Visibility.Visible;
        var wideRows = width - (sidebar ? 272 : 52) >= 780;
        if (_libraryFileHeader is not null) _libraryFileHeader.Visibility = wideRows ? Visibility.Visible : Visibility.Collapsed;
        if (_libraryWideFileRows == wideRows) return;
        _libraryWideFileRows = wideRows;
        if (_libraryList is not null)
            foreach (var item in _libraryList.Items.OfType<ListViewItem>())
                if (item.Tag is CorpusDocumentInfo info) { item.Content = BuildLibraryFileRow(info); ConfigureLibraryReadingItem(item); }
    }

    private void UpdateLibraryEmptyPresentation(int scopeCount, bool filtered)
    {
        if (_libraryEmptyHost is null) return;
        _libraryEmptyHost.Children.Clear();
        _libraryEmptyHost.Visibility = _libraryVisibleCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_libraryVisibleCount != 0) return;
        if (filtered && scopeCount > 0)
            _libraryEmptyHost.Children.Add(StudioEmptyState(L("没有找到匹配的文本", "No matching documents"), L("换个文件名关键词，或切换语料范围。", "Try a different file name or corpus scope.")));
        else if (_documents.Count == 0)
            _libraryEmptyHost.Children.Add(StudioEmptyState(L("语料库为空", "The corpus library is empty"), L("导入 TXT、DOCX、PDF，或拖入文件。", "Import TXT, DOCX or PDF files, or drop files here.")));
        else
            _libraryEmptyHost.Children.Add(StudioEmptyState(L("这个范围还没有文本", "No documents in this scope"), (_libraryScope?.SelectedItem as ScopeChoice)?.Key.StartsWith("set:") == true ? L("选择库内文本后，可将它们加入这个语料集。", "Select documents in the library, then add them to this corpus set.") : L("导入文件，或将现有文本移到这个文件夹。", "Import files or move existing documents into this folder.")));
    }

    private void UpdateLibrarySelectionPresentation()
    {
        if (_libraryList is not null)
            foreach (var item in _libraryList.Items.OfType<ListViewItem>()) ConfigureLibraryReadingItem(item);
        var count = _selectedDocuments.Count;
        if (_librarySelectionBar is not null)
        {
            var visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_librarySelectionBar.Visibility != visibility)
            {
                _librarySelectionBar.Visibility = visibility;
                if (visibility == Visibility.Visible) PlayContentMotion(_librarySelectionBar);
                else _motion.Stop(_librarySelectionBar);
            }
        }
        if (_librarySelectedLabel is not null) _librarySelectedLabel.Text = L("已选 {0:N0} 篇", "{0:N0} selected", count);
        if (_route == "library") _status.Text = count > 0 ? L("已选择 {0:N0} 篇文本", "Selected {0:N0} documents", count) : L("双击文本查看原文", "Double-click a document to read its text");
    }
}
