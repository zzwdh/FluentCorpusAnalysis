using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WordZ.Workflows;
using WordZ.Core.IO;
using WordZ.Core.Storage;
using Windows.Storage.Pickers;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private ListView? _libraryList;
    private ComboBox? _libraryScope;
    private TextBox? _libraryFilter;
    private Button? _cancelImportButton;
    private readonly LibraryOperationCoordinator _libraryOperations = new();
    private Task? _libraryImportCompletion => _libraryOperations.ImportCompletion;
    private string? _libraryOperationName => _libraryOperations.OperationName;
    private bool _libraryRestorePending => _libraryOperations.RestorePending;
    private bool _libraryClosed => _libraryOperations.IsClosed;
    private bool _updatingLibraryList;
    private long _libraryEpoch => _libraryOperations.Epoch;
    private long _libraryListVersion;
    private sealed record LibraryImportOutcome(int Imported, IReadOnlyList<string> Errors, string? Message = null, int Skipped = 0);
    private sealed record ScopeChoice(string Key, string Text, bool IsUserText = false) : UiText.ILocalizedChoice
    {
        public string Label => IsUserText ? Text : UiText.Translate(Text);
        public override string ToString() => Label;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public void RefreshLanguage() => PropertyChanged?.Invoke(this, new(nameof(Label)));
    }

    private void CancelLibraryOperationsOnClose()
    {
        _libraryOperations.Close();
        _indexRebuildCancellation?.Cancel();
    }

    private Exception LocalizeLibraryFailure(LibraryOperationException exception) => new InvalidOperationException(exception.Failure switch
    {
        LibraryOperationFailure.RestorePending => L("正在准备恢复语料库，请等待恢复完成后再修改语料。", "The corpus library is being restored. Wait until restoration finishes before changing it."),
        LibraryOperationFailure.PickerExpired => L("语料库已恢复，请重新打开当前页面并重新选择文件或操作项。", "The corpus library was restored. Reopen the current page and select the files or items again."),
        LibraryOperationFailure.RestoreBusy => L("正在处理：{0}，请等待完成后再恢复。", "Operation in progress: {0}. Wait until it finishes before restoring the library.", UiText.Fragment(exception.OperationName ?? L("处理语料库", "Update corpus library"))),
        _ => LibraryBusyMessage()
    }, exception);

    private void CheckLibraryCanChange()
    {
        try { _libraryOperations.CheckCanChange(); }
        catch (LibraryOperationException ex) { throw LocalizeLibraryFailure(ex); }
    }

    private void CheckPickerLibraryEpoch(long epoch)
    {
        try { _libraryOperations.CheckPickerEpoch(epoch); }
        catch (LibraryOperationException ex) { throw LocalizeLibraryFailure(ex); }
    }

    private void RejectBusyLibraryOperation()
    {
        try { _libraryOperations.CheckAvailable(); }
        catch (LibraryOperationException ex) { throw LocalizeLibraryFailure(ex); }
    }

    private string LibraryBusyMessage() => L("正在处理：{0}。{1}", "Operation in progress: {0}. {1}", UiText.Fragment(_libraryOperationName ?? L("处理语料库", "Update corpus library")),
        UiText.Fragment(_libraryImportCompletion is not null ? L("请等待完成或先取消导入。", "Wait until it finishes, or cancel the import first.") : L("请等待完成后再修改语料库。", "Wait until it finishes before changing the corpus library.")));

    private async Task RunLibraryOperationAsync(string name, Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default, long? expectedEpoch = null)
    {
        try { await _libraryOperations.RunOperationAsync(name, action, cancellationToken, expectedEpoch); }
        catch (LibraryOperationException ex) { throw LocalizeLibraryFailure(ex); }
    }

    private void UpdateCancelImportButton()
    {
        if (!_libraryClosed && _cancelImportButton is not null)
            _cancelImportButton.IsEnabled = _libraryOperations.CanCancelImport;
    }

    private async Task RunImportOperationAsync(string name, Func<CancellationToken, Task<LibraryImportOutcome>> action)
    {
        CancellationToken importToken = default;
        try
        {
            await _libraryOperations.RunImportAsync(name, async token =>
            {
                importToken = token;
                try
                {
                    var outcome = await action(token);
                    token.ThrowIfCancellationRequested();
                    if (_libraryRestorePending || _libraryClosed) return;
                    await RefreshAfterLibraryChangeAsync();
                    if (outcome.Errors.Count > 0)
                        ShowError(new InvalidOperationException(L("已导入 {0} 篇；{1} 项未导入。\n{2}", "Imported {0} documents; {1} items were not imported.\n{2}", outcome.Imported, outcome.Errors.Count, string.Join("\n", outcome.Errors.Take(8)))));
                    else Notify(outcome.Message ?? (outcome.Skipped > 0
                        ? L("已导入 {0} 篇 · 跳过 {1} 篇重复正文", "Imported {0} documents · Skipped {1} documents with duplicate content", outcome.Imported, outcome.Skipped)
                        : L("已导入 {0} 篇", "Imported {0} documents", outcome.Imported)));
                    if (outcome.Imported > 0) NotifyDesktopCompletion(L("导入完成", "Import complete"), L("已导入 {0} 篇文本", "Imported {0} documents", outcome.Imported), "library");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    if (_libraryRestorePending || _libraryClosed) return;
                    await RefreshAfterLibraryChangeAsync();
                    Notify(L("导入已取消，已经完成的文本保留在语料库中。", "Import cancelled. Documents already imported remain in the corpus library."));
                }
            }, started: () => { UpdateCancelImportButton(); SetDesktopBusy(true); },
                finished: () => { UpdateCancelImportButton(); SetDesktopBusy(false); });
        }
        catch (LibraryOperationException ex) { throw LocalizeLibraryFailure(ex); }
        catch (OperationCanceledException) when (importToken.IsCancellationRequested)
        {
            if (!_libraryClosed && !_libraryRestorePending) Notify(L("导入已取消。", "Import cancelled."));
        }
    }

    private async Task RefreshAfterLibraryChangeAsync(bool navigateToLibrary = false)
    {
        if (_libraryClosed) return;
        var epoch = _libraryEpoch;
        var documents = await _repository.ListDocumentsAsync(cancellationToken: _libraryOperations.LifetimeToken);
        var folders = await _repository.ListFoldersAsync(_libraryOperations.LifetimeToken);
        var sets = await _repository.ListSetsAsync(_libraryOperations.LifetimeToken);
        if (_libraryClosed || epoch != _libraryEpoch) return;
        _documents = documents; _folders = folders; _sets = sets;
        await RefreshCorpusToolsCatalogAsync(_libraryOperations.LifetimeToken);
        _selectedDocuments.IntersectWith(documents.Select(document => document.Id));
        _suggestionCacheKey = null; _suggestionCancellation?.Cancel();
        _catalogCaption.Text = L("本地语料库\n{0:N0} 篇文本 · {1:N0} 个语料集", "Local corpus library\n{0:N0} documents · {1:N0} corpus sets", _documents.Count, _sets.Count);
        InvalidateAnalysisSessions();
        if (navigateToLibrary || _route == "library") await NavigateAsync("library");
    }

    private List<ScopeChoice> ScopeChoices(bool includeSelected = true, bool reference = false)
    {
        var choices = new List<ScopeChoice> { new("all", L("全部语料", "All corpora")) };
        if (includeSelected) choices.Add(new("selected", L("库内选中项（{0}）", "Selected documents ({0})", _selectedDocuments.Count)));
        choices.AddRange(_folders.Select(f => new ScopeChoice($"folder:{f.Id}", L("文件夹 / {0}", "Folder / {0}", FolderPath(f.Id)))));
        choices.AddRange(_sets.Select(s => new ScopeChoice($"set:{s.Id}", L("语料集 / {0}（{1}）", "Corpus set / {0} ({1})", s.Name, s.DocumentCount))));
        AppendCorpusToolScopes(choices, reference);
        return choices;
    }

    private string FolderPath(long? id)
    {
        var names = new List<string>();
        var seen = new HashSet<long>();
        while (id.HasValue && seen.Add(id.Value))
        {
            var folder = _folders.FirstOrDefault(f => f.Id == id.Value);
            if (folder is null) break;
            names.Insert(0, folder.Name); id = folder.ParentId;
        }
        return names.Count == 0 ? L("未分类", "Unfiled") : string.Join(" / ", names);
    }

    private async Task ShowLibraryAsync()
    {
        SetPageTitle(L("语料库", "Corpus library"));
        var root = new Grid { RowSpacing = 18, AllowDrop = true };
        root.DragOver += LibraryDragOver;
        root.Drop += LibraryDrop;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var cancelImportButton = new Button { Content = L("取消导入", "Cancel import"), MinHeight = 36 };
        _cancelImportButton = cancelImportButton;
        cancelImportButton.IsEnabledChanged += (_, _) => cancelImportButton.Visibility = cancelImportButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        cancelImportButton.Click += (_, _) =>
        {
            _libraryOperations.CancelImport();
            UpdateCancelImportButton();
            _status.Text = L("正在取消导入…", "Cancelling import…");
        };
        UpdateCancelImportButton();
        _cancelImportButton.Visibility = _cancelImportButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        var previousScopeKey = (_libraryScope?.SelectedItem as ScopeChoice)?.Key;
        var previousFilter = _libraryFilter?.Text ?? "";
        var choices = ScopeChoices(false);
        _libraryScope = new ComboBox { MinWidth = 190, MaxWidth = 300, ItemsSource = choices, SelectedItem = choices.FirstOrDefault(choice => choice.Key == previousScopeKey) ?? choices[0], HorizontalAlignment = HorizontalAlignment.Stretch };
        _libraryFilter = new TextBox { PlaceholderText = L("搜索文件名", "Search file names"), Text = previousFilter, MinWidth = 190, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Stretch };
        var libraryList = new ListView { SelectionMode = ListViewSelectionMode.Multiple, IsMultiSelectCheckBoxEnabled = true, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        _libraryList = libraryList;
        _libraryPresentationRoot = root;
        _libraryVisibleCount = 0;
        _libraryScopeTitle = new TextBlock { Text = L("全部文本", "All documents"), FontSize = 19, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        UiText.Protect(_libraryScopeTitle);
        _libraryCountLabel = new TextBlock { Opacity = .65, VerticalAlignment = VerticalAlignment.Center };
        _libraryFileHeader = BuildLibraryFileHeader();
        _libraryEmptyHost = new Grid();
        _librarySelectionBar = BuildLibrarySelectionBar();

        Put(root, BuildLibraryOverviewToolbar(), 0);
        var workbench = new Grid { ColumnSpacing = 16 };
        _librarySidebarColumn = new ColumnDefinition { Width = new GridLength(220) };
        workbench.ColumnDefinitions.Add(_librarySidebarColumn);
        workbench.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _libraryScopeSidebar = BuildLibraryScopeSidebar(choices);
        Put(workbench, _libraryScopeSidebar, 0);

        var main = new Grid { RowSpacing = 14 };
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var title = Horizontal(_libraryScopeTitle, _libraryCountLabel);
        var filters = Horizontal(_libraryScope, _libraryFilter);
        var mainHeader = new StackPanel { Spacing = 12 };
        mainHeader.Children.Add(title); mainHeader.Children.Add(filters);
        Put(main, mainHeader, 0); Put(main, _librarySelectionBar, 1); Put(main, _libraryFileHeader, 2);
        var files = new Grid(); files.Children.Add(libraryList); files.Children.Add(_libraryEmptyHost);
        Put(main, files, 3);
        Put(workbench, StudioSurface(main, new Thickness(18, 16, 18, 12)), 0, 1);
        Put(root, workbench, 1);

        var libraryEpoch = _libraryEpoch;
        libraryList.SelectionChanged += (_, _) =>
        {
            if (_updatingLibraryList || _libraryClosed || _libraryRestorePending || libraryEpoch != _libraryEpoch ||
                _route != "library" || !ReferenceEquals(libraryList, _libraryList)) return;
            // Preserve selections outside the current folder/filter.
            foreach (ListViewItem item in libraryList.Items)
                if (item.Tag is CorpusDocumentInfo info)
                {
                    if (libraryList.SelectedItems.Contains(item)) _selectedDocuments.Add(info.Id);
                    else _selectedDocuments.Remove(info.Id);
                }
            UpdateLibrarySelectionPresentation();
        };
        libraryList.DoubleTapped += async (_, _) =>
        {
            if (!_libraryClosed && libraryEpoch == _libraryEpoch && ReferenceEquals(libraryList, _libraryList) &&
                libraryList.SelectedItem is ListViewItem { Tag: CorpusDocumentInfo info })
                await OpenDocumentAsync(info.Id.ToString(), 0, 0);
        };
        libraryList.KeyDown += async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || _libraryClosed || libraryEpoch != _libraryEpoch ||
                !ReferenceEquals(libraryList, _libraryList) || libraryList.SelectedItem is not ListViewItem { Tag: CorpusDocumentInfo info }) return;
            try { await OpenDocumentAsync(info.Id.ToString(), 0, 0); } catch (Exception ex) { ShowError(ex); }
            e.Handled = true;
        };
        _libraryScope.SelectionChanged += async (_, _) =>
        {
            SyncLibrarySidebarSelection();
            try { await PopulateLibraryAsync(); } catch (Exception ex) { ShowError(ex); }
        };
        _libraryFilter.TextChanged += async (_, _) => { try { await PopulateLibraryAsync(); } catch (Exception ex) { ShowError(ex); } };
        root.SizeChanged += (_, e) => { if (ReferenceEquals(root, _libraryPresentationRoot)) ApplyLibraryPresentationLayout(e.NewSize.Width); };
        _body.Children.Add(root);
        SyncLibrarySidebarSelection();
        ApplyLibraryPresentationLayout(_body.ActualWidth);
        await PopulateLibraryAsync();
    }

    private async Task<IReadOnlyList<CorpusDocumentInfo>> DocumentsForScopeAsync(ScopeChoice? scope, CancellationToken ct = default)
    {
        var key = scope?.Key ?? "all";
        if (key.StartsWith("meta:", StringComparison.Ordinal))
        {
            var subcorpus = await _repository.LoadMetadataSubcorpusAsync(long.Parse(key[5..]), ct)
                ?? throw new InvalidOperationException(L("元数据子语料已不存在。", "The metadata subcorpus no longer exists."));
            return await _repository.QueryDocumentsAsync(subcorpus.Filter, cancellationToken: ct);
        }
        if (key.StartsWith("ref:", StringComparison.Ordinal)) return [];
        if (key == "selected") return _documents.Where(d => _selectedDocuments.Contains(d.Id)).ToArray();
        if (key.StartsWith("folder:"))
        {
            var root = long.Parse(key[7..]);
            var descendants = new HashSet<long> { root };
            bool added;
            do { added = false; foreach (var f in _folders) if (f.ParentId.HasValue && descendants.Contains(f.ParentId.Value)) added |= descendants.Add(f.Id); } while (added);
            return _documents.Where(d => d.FolderId.HasValue && descendants.Contains(d.FolderId.Value)).ToArray();
        }
        if (key.StartsWith("set:")) return await _repository.ListDocumentsAsync(setId: long.Parse(key[4..]), cancellationToken: ct);
        return _documents;
    }

    private async Task PopulateLibraryAsync()
    {
        var list = _libraryList;
        if (list is null || _route != "library") return;
        var epoch = _libraryEpoch;
        var version = ++_libraryListVersion;
        var docs = await DocumentsForScopeAsync(_libraryScope?.SelectedItem as ScopeChoice);
        if (_libraryClosed || _libraryRestorePending || epoch != _libraryEpoch || version != _libraryListVersion ||
            _route != "library" || !ReferenceEquals(list, _libraryList)) return;
        var filter = _libraryFilter?.Text.Trim() ?? "";
        var visible = docs.Where(d => d.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        _updatingLibraryList = true;
        try
        {
            list.Items.Clear();
            foreach (var info in visible)
            {
                var item = new ListViewItem { Content = BuildLibraryFileRow(info), Tag = info, Padding = new Thickness(4, 3, 8, 3), HorizontalContentAlignment = HorizontalAlignment.Stretch };
                list.Items.Add(item);
                if (_selectedDocuments.Contains(info.Id)) list.SelectedItems.Add(item);
            }
        }
        finally { _updatingLibraryList = false; }
        _libraryVisibleCount = visible.Length;
        if (_libraryScopeTitle is not null) _libraryScopeTitle.Text = LibraryScopeTitle(_libraryScope?.SelectedItem as ScopeChoice);
        if (_libraryCountLabel is not null) _libraryCountLabel.Text = filter.Length > 0 ? L("{0:N0} / {1:N0} 篇文本", "{0:N0} / {1:N0} documents", visible.Length, docs.Count) : L("{0:N0} 篇文本", "{0:N0} documents", visible.Length);
        UpdateLibraryEmptyPresentation(docs.Count, filter.Length > 0);
        UpdateLibrarySelectionPresentation();
    }

    private T InitializePicker<T>(T picker) where T : class
    {
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return picker;
    }

    private async Task ImportFilesAsync()
    {
        RejectBusyLibraryOperation();
        var epoch = _libraryEpoch;
        var folderId = SelectedLibraryFolder();
        var picker = InitializePicker(new FileOpenPicker());
        foreach (var ext in new[] { ".txt", ".docx", ".pdf" }) picker.FileTypeFilter.Add(ext);
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count == 0) return;
        CheckPickerLibraryEpoch(epoch);
        await RunImportOperationAsync(L("导入文件", "Import files"), token => ImportPathsCoreAsync(files.Select(file => file.Path), null, folderId, token));
    }

    private async Task ImportFolderAsync()
    {
        RejectBusyLibraryOperation();
        var epoch = _libraryEpoch;
        var picker = InitializePicker(new FolderPicker()); picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        CheckPickerLibraryEpoch(epoch);
        await RunImportOperationAsync(L("导入文件夹", "Import folder"), async token =>
        {
            var paths = await Task.Run(() =>
            {
                var result = new List<string>();
                foreach (var path in Directory.EnumerateFiles(folder.Path, "*", new EnumerationOptions
                         { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System }))
                {
                    token.ThrowIfCancellationRequested();
                    if (CorpusFileImporter.IsSupported(path)) result.Add(path);
                }
                return result;
            }, token);
            return await ImportPathsCoreAsync(paths, folder.Path, null, token);
        });
    }

    private long? SelectedLibraryFolder() => _route == "library" &&
        _libraryScope?.SelectedItem is ScopeChoice { Key: var key } && key.StartsWith("folder:")
            ? long.Parse(key[7..]) : null;

    private async Task<LibraryImportOutcome> ImportPathsCoreAsync(
        IEnumerable<string> paths, string? root, long? destinationFolderId, CancellationToken token,
        bool updateTrackedSource = false)
    {
        var service = new LibraryImportService(_repository);
        var result = await service.ImportAsync(paths,
            new(root, destinationFolderId, updateTrackedSource, BackgroundConcurrency), token,
            progress: async (progress, cancellation) =>
            {
                if (progress.Completed) SetDesktopProgress(progress.Processed, progress.Total);
                else
                {
                    await DesktopWorkDelayAsync(cancellation);
                    _status.Text = L("正在导入：{0}", "Importing: {0}", Path.GetFileName(progress.Path));
                }
            }, failed: failure => DiagnosticsService.CaptureHandled(failure.Error, failure.Operation));
        return new LibraryImportOutcome(result.Imported,
            result.Failures.Select(failure => L("{0}：{1}", "{0}: {1}", Path.GetFileName(failure.Path), UiText.Fragment(failure.Error.Message))).ToArray(),
            Skipped: result.Skipped);
    }

    private Task OrganizeLibraryAsync() => RunLibraryOperationAsync(L("整理语料库", "Optimize corpus library"), async token =>
    {
        await _repository.OptimizeAsync(token);
        var summary = await _repository.GetLibrarySummaryAsync(token);
        Notify(L("已检查并优化 · {0:N0} 篇文本 · {1:N1} MiB · 回收站 {2:N0} 篇", "Checked and optimized · {0:N0} documents · {1:N1} MiB · {2:N0} in recycle bin", summary.Documents, summary.Utf8Bytes / 1048576d, summary.DeletedDocuments));
    });

    private Task CreateFolderAsync() => RunLibraryOperationAsync(L("新建文件夹", "New folder"), async token =>
    {
        var parent = SelectedLibraryFolder();
        var name = await AskTextAsync(L("新建文件夹", "New folder"), L("文件夹名称", "Folder name"));
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(name)) return;
        await _repository.CreateFolderAsync(name, parent, token);
        await RefreshAfterLibraryChangeAsync();
    });

    private Task CreateSetAsync() => RunLibraryOperationAsync(L("新建语料集", "New corpus set"), CreateSetCoreAsync);

    private async Task CreateSetCoreAsync(CancellationToken token)
    {
        var ids = _selectedDocuments.ToArray();
        var name = await AskTextAsync(L("新建语料集", "New corpus set"), L("语料集名称", "Corpus set name"));
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(name)) return;
        var set = await _repository.CreateSetAsync(name, token);
        foreach (var id in ids) await _repository.SetDocumentMembershipAsync(id, set.Id, true, token);
        await RefreshAfterLibraryChangeAsync();
        if (!_libraryClosed) Notify(L("已创建“{0}”，包含 {1} 篇已选文本。", "Created “{0}” with {1} selected documents.", name, ids.Length));
    }

    private Task MoveSelectedAsync() => RunLibraryOperationAsync(L("移动文本", "Move documents"), async token =>
    {
        var ids = _selectedDocuments.ToArray();
        if (ids.Length == 0) throw new InvalidOperationException(L("请先在语料库中选择文本。", "Select documents in the corpus library first."));
        var folders = new ComboBox { MinWidth = 320 };
        folders.Items.Add(new ScopeChoice("0", L("未分类", "Unfiled")));
        foreach (var f in _folders) folders.Items.Add(new ScopeChoice(f.Id.ToString(), FolderPath(f.Id), true));
        folders.SelectedIndex = 0;
        var dialog = new ContentDialog { Title = L("移到文件夹", "Move to folder"), Content = folders, PrimaryButtonText = L("移动", "Move"), CloseButtonText = L("取消", "Cancel"), XamlRoot = _page.XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        token.ThrowIfCancellationRequested();
        var value = long.Parse(((ScopeChoice)folders.SelectedItem).Key);
        foreach (var id in ids) await _repository.MoveDocumentAsync(id, value == 0 ? null : value, token);
        await RefreshAfterLibraryChangeAsync();
    });

    private Task EditMembershipAsync() => RunLibraryOperationAsync(L("修改语料集", "Edit corpus sets"), async token =>
    {
        var ids = _selectedDocuments.ToArray();
        if (ids.Length == 0) throw new InvalidOperationException(L("请先选择文本。", "Select documents first."));
        if (_sets.Count == 0) { await CreateSetCoreAsync(token); return; }
        var memberships = new List<IReadOnlyList<long>>();
        foreach (var id in ids) memberships.Add(await _repository.ListSetMembershipAsync(id, token));
        var content = new StackPanel { Spacing = 8 };
        var boxes = new List<(long Id, CheckBox Box)>();
        foreach (var set in _sets)
        {
            var count = memberships.Count(m => m.Contains(set.Id));
            var box = new CheckBox { Content = set.Name, IsThreeState = true, IsChecked = count == ids.Length ? true : count == 0 ? false : null };
            UiText.Protect(box);
            boxes.Add((set.Id, box)); content.Children.Add(box);
        }
        var dialog = new ContentDialog { Title = L("管理 {0} 篇文本的语料集", "Manage corpus sets for {0} documents", ids.Length), Content = content, PrimaryButtonText = L("保存", "Save"), CloseButtonText = L("取消", "Cancel"), XamlRoot = _page.XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        token.ThrowIfCancellationRequested();
        foreach (var (setId, box) in boxes)
            if (box.IsChecked.HasValue)
                foreach (var id in ids) await _repository.SetDocumentMembershipAsync(id, setId, box.IsChecked.Value, token);
        await RefreshAfterLibraryChangeAsync();
    });

    private Task DeleteSelectedAsync() => RunLibraryOperationAsync(L("移动到回收站", "Move to recycle bin"), async token =>
    {
        var ids = _selectedDocuments.ToArray();
        if (ids.Length == 0) throw new InvalidOperationException(L("请先选择文本。", "Select documents first."));
        foreach (var id in ids) await _repository.DeleteDocumentAsync(id, token);
        _selectedDocuments.Clear();
        await RefreshAfterLibraryChangeAsync();
        if (!_libraryClosed) Notify(L("已移入回收站，可在回收站恢复。", "Moved to the recycle bin. You can restore the documents there."));
    });

    private Task ShowRecycleBinAsync() => RunLibraryOperationAsync(L("处理回收站", "Manage recycle bin"), async token =>
    {
        var deleted = await _repository.ListDeletedDocumentsAsync(token);
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 400, MinWidth = 400 };
        foreach (var doc in deleted)
        {
            var item = new ListViewItem { Content = doc.Name, Tag = doc.Id };
            UiText.Protect(item);
            list.Items.Add(item);
        }
        var dialog = new ContentDialog { Title = L("回收站（{0}）", "Recycle bin ({0})", deleted.Count), Content = list, PrimaryButtonText = L("恢复选中项", "Restore selected"), CloseButtonText = L("关闭", "Close"), XamlRoot = _page.XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        token.ThrowIfCancellationRequested();
        foreach (ListViewItem item in list.SelectedItems) await _repository.RestoreDocumentAsync((long)item.Tag, token);
        await RefreshAfterLibraryChangeAsync();
    });

    private Task BackupAsync() => RunLibraryOperationAsync(L("备份语料库", "Back up corpus library"), async token =>
    {
        var picker = InitializePicker(new FileSavePicker { SuggestedFileName = $"FluentCorpusAnalysis-backup-{DateTime.Now:yyyyMMdd-HHmm}" });
        picker.FileTypeChoices.Add(L("FluentCorpusAnalysis 数据库备份", "FluentCorpusAnalysis database backup"), new List<string> { ".db" });
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        token.ThrowIfCancellationRequested();
        await _repository.BackupAsync(file.Path, token);
        if (!_libraryClosed) Notify(L("备份已保存。", "Backup saved."));
    });

    private async Task RestoreBackupAsync()
    {
        CheckRestoreAvailable();
        var epoch = _libraryEpoch;
        var picker = InitializePicker(new FileOpenPicker()); picker.FileTypeFilter.Add(".db");
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        CheckPickerLibraryEpoch(epoch);
        if (!await ConfirmAsync(L("恢复语料库", "Restore corpus library"), L("当前语料库将由备份替换，恢复前会保留独立回滚副本。", "The backup will replace the current corpus library. A separate rollback copy will be kept before restoration."))) return;
        CheckPickerLibraryEpoch(epoch);
        await RestoreLibraryFromPathAsync(file.Path);
    }

    private async Task RestoreLibraryFromPathAsync(string sourcePath)
    {
        try
        {
            await _libraryOperations.RunRestoreAsync(L("恢复语料库", "Restore corpus library"), async token =>
            {
                _analysisOperations.Invalidate();
                var rollback = await _repository.RestoreAsync(sourcePath, token);
                await _repository.InitializeAsync(token);
                ResetFolderWatcherAfterRestore();
                _libraryOperations.CompleteReplacement(); _libraryListVersion++;
                _selectedDocuments.Clear();
                if (_libraryClosed) return;
                // Population resumes only after the replacement and the epoch change.
                await RefreshAfterLibraryChangeAsync(navigateToLibrary: true);
                if (!_libraryClosed) Notify(L("语料库已恢复。恢复前副本：{0}", "Corpus library restored. Pre-restoration copy: {0}", rollback));
            }, cancellingImport: () =>
            {
                UpdateCancelImportButton();
                if (!_libraryClosed) _status.Text = L("正在取消导入，等待当前文件结束后恢复语料库…", "Cancelling import. The library will be restored after the current file finishes…");
            });
        }
        catch (LibraryOperationException ex) { throw LocalizeLibraryFailure(ex); }
    }

    private void CheckRestoreAvailable()
    {
        try { _libraryOperations.CheckRestoreAvailable(); }
        catch (LibraryOperationException ex) { throw LocalizeLibraryFailure(ex); }
    }

    private Task ImportDemoAsync() => RunImportOperationAsync(L("载入示例", "Load examples"), async token =>
    {
        var suffix = DateTime.Now.ToString("HHmmssfff");
        var folder = await _repository.CreateFolderAsync("示例语料 " + suffix, cancellationToken: token);
        var target = await _repository.CreateSetAsync("示例 · 科技 " + suffix, token);
        var reference = await _repository.CreateSetAsync("示例 · 日常 " + suffix, token);
        var examples = new[] {
            ("Climate research.txt", "Climate change affects global climate policy. Research on climate change supports better climate policy. Scientists run tests and ran new models. They are running climate models.", true),
            ("Technology.txt", "Artificial intelligence supports language research. Language models analyze large text corpora. Researchers study language and compare research results.", true),
            ("中文研究.txt", "人工智能改变生活。语料库研究需要准确的语言分析。人工智能支持语料库分析，语言研究支持科学发展。", true),
            ("Daily life.txt", "People walk to the park and enjoy daily life. The family makes dinner at home. Children play games and read books. Friends talk about travel and food.", false),
            ("中文生活.txt", "今天我们去公园散步。家人一起做饭，朋友一起读书。生活需要快乐，生活也需要学习。", false)
        };
        foreach (var (name, text, isTarget) in examples)
        {
            token.ThrowIfCancellationRequested();
            var doc = await _repository.ImportDocumentAsync(name, text, folderId: folder.Id, cancellationToken: token);
            await _repository.SetDocumentMembershipAsync(doc.Id, isTarget ? target.Id : reference.Id, true, token);
        }
        return new LibraryImportOutcome(examples.Length, [], L("示例已载入；可用“示例 · 科技”和“示例 · 日常”进行对比。", "Examples loaded. Compare the “示例 · 科技” and “示例 · 日常” corpus sets."));
    });
}
