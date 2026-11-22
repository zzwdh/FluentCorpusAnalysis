using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WordZ.Core.IO;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using FileAttributes = System.IO.FileAttributes;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private sealed record FolderWatchOptions(string Path = "", bool Enabled = false, bool IncludeSubdirectories = true);
    private sealed record WatchedFileStamp(long Length, DateTime LastWriteTimeUtc);
    private FolderWatchOptions _folderWatchOptions = new();
    private FileSystemWatcher? _folderWatcher;
    private DispatcherQueueTimer? _folderWatchTimer;
    private CancellationTokenSource? _folderWatchCancellation;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _folderWatchPending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WatchedFileStamp> _folderWatchImported = new(StringComparer.OrdinalIgnoreCase);
    private bool _folderWatchProcessing;
    private int _folderWatchRescan;
    private TextBlock? _folderWatchStatus;
    private string? _folderWatchError;
    private string FolderWatchOptionsPath => System.IO.Path.Combine(_dataDirectory, "watched-folders.json");

    private void InitializeFolderWatcher()
    {
        try
        {
            if (File.Exists(FolderWatchOptionsPath))
                _folderWatchOptions = JsonSerializer.Deserialize<FolderWatchOptions>(File.ReadAllText(FolderWatchOptionsPath)) ?? new();
            StartFolderWatcher();
        }
        catch (Exception ex)
        {
            DiagnosticsService.CaptureHandled(ex, "watcher.initialize");
            _folderWatchOptions = _folderWatchOptions with { Enabled = false };
            _status.Text = L("文件夹监控未启动：{0}", "Folder watch did not start: {0}", UiText.Fragment(ex.Message));
        }
    }

    private FrameworkElement BuildFolderWatchSettings()
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = L("文件夹监控", "Folder watch"), FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var path = new TextBox { Header = L("监控目录", "Watched folder"), Text = _folderWatchOptions.Path, IsReadOnly = true };
        var enabled = new ToggleSwitch { Header = L("应用打开时自动导入新增和修改的文件", "Import new and modified files while the app is open"), IsOn = _folderWatchOptions.Enabled };
        var recursive = new CheckBox { Content = L("包含子文件夹", "Include subfolders"), IsChecked = _folderWatchOptions.IncludeSubdirectories };
        _folderWatchStatus = new TextBlock { Text = FolderWatchStatusText(), TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
        var choose = ActionButton(L("选择文件夹", "Choose folder"), async () =>
        {
            var picker = InitializePicker(new FolderPicker()); picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            _folderWatchOptions = _folderWatchOptions with { Path = folder.Path };
            path.Text = folder.Path;
            SaveAndRestartFolderWatcher();
        });
        enabled.Toggled += (_, _) =>
        {
            try
            {
                if (enabled.IsOn && !Directory.Exists(_folderWatchOptions.Path))
                    throw new InvalidOperationException(L("请先选择可用的监控目录。", "Choose an accessible watched folder first."));
                _folderWatchOptions = _folderWatchOptions with { Enabled = enabled.IsOn };
                SaveAndRestartFolderWatcher();
            }
            catch (Exception ex) { enabled.IsOn = false; ShowError(ex); }
        };
        recursive.Checked += (_, _) => ChangeRecursive(true);
        recursive.Unchecked += (_, _) => ChangeRecursive(false);
        void ChangeRecursive(bool value)
        {
            try { _folderWatchOptions = _folderWatchOptions with { IncludeSubdirectories = value }; SaveAndRestartFolderWatcher(); }
            catch (Exception ex) { ShowError(ex); }
        }
        panel.Children.Add(path); panel.Children.Add(choose); panel.Children.Add(enabled); panel.Children.Add(recursive);
        panel.Children.Add(_folderWatchStatus);
        return panel;
    }

    private string FolderWatchStatusText() => _folderWatchError ?? (_folderWatchOptions.Enabled
        ? L("监控 TXT / DOCX / PDF · 删除源文件保留库内文本", "Watching TXT / DOCX / PDF · Deleting source files keeps their library copies")
        : L("未启用", "Disabled"));

    private void SaveAndRestartFolderWatcher()
    {
        var temporary = FolderWatchOptionsPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_folderWatchOptions));
        File.Move(temporary, FolderWatchOptionsPath, true);
        StartFolderWatcher();
        if (_folderWatchStatus is not null) _folderWatchStatus.Text = FolderWatchStatusText();
    }

    private void StartFolderWatcher()
    {
        DisposeFolderWatcher();
        _folderWatchImported.Clear();
        _folderWatchError = null;
        if (!_folderWatchOptions.Enabled || _libraryClosed) return;
        if (!Directory.Exists(_folderWatchOptions.Path)) throw new DirectoryNotFoundException(L("监控目录不可用。", "The watched folder is unavailable."));
        _folderWatchCancellation = CancellationTokenSource.CreateLinkedTokenSource(_libraryOperations.LifetimeToken);
        _folderWatcher = new FileSystemWatcher(_folderWatchOptions.Path)
        {
            IncludeSubdirectories = _folderWatchOptions.IncludeSubdirectories,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName,
            InternalBufferSize = 32768
        };
        _folderWatcher.Created += (_, e) => QueueWatchedPath(e.FullPath);
        _folderWatcher.Changed += (_, e) => QueueWatchedPath(e.FullPath);
        _folderWatcher.Renamed += (_, e) => QueueWatchedPath(e.FullPath);
        _folderWatcher.Error += (_, _) => Interlocked.Exchange(ref _folderWatchRescan, 1);
        _folderWatcher.EnableRaisingEvents = true;
        Interlocked.Exchange(ref _folderWatchRescan, 1);
        _folderWatchTimer = DispatcherQueue.CreateTimer();
        _folderWatchTimer.Interval = TimeSpan.FromSeconds(2);
        _folderWatchTimer.Tick += async (_, _) => await ProcessFolderWatchQueueAsync();
        _folderWatchTimer.Start();
    }

    private void QueueWatchedPath(string path)
    {
        if (CorpusFileImporter.IsSupported(path)) _folderWatchPending[path] = DateTimeOffset.UtcNow;
        else if (Directory.Exists(path)) Interlocked.Exchange(ref _folderWatchRescan, 1);
    }

    private void DisposeFolderWatcher()
    {
        _folderWatchTimer?.Stop(); _folderWatchTimer = null;
        _folderWatcher?.Dispose(); _folderWatcher = null;
        _folderWatchCancellation?.Cancel(); _folderWatchCancellation?.Dispose(); _folderWatchCancellation = null;
        _folderWatchPending.Clear();
    }

    private void ResetFolderWatcherAfterRestore()
    {
        _folderWatchImported.Clear();
        Interlocked.Exchange(ref _folderWatchRescan, 1);
    }

    private async Task ProcessFolderWatchQueueAsync()
    {
        if (!_initialized || _folderWatchProcessing || _libraryClosed || _libraryRestorePending || _libraryOperations.IsBusy || _folderWatchCancellation is null) return;
        var cancellation = _folderWatchCancellation;
        var token = cancellation.Token;
        var options = _folderWatchOptions;
        _folderWatchProcessing = true;
        var desktopBusy = false;
        try
        {
            if (Interlocked.Exchange(ref _folderWatchRescan, 0) != 0)
            {
                var paths = await Task.Run(() => Directory.EnumerateFiles(options.Path, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = options.IncludeSubdirectories, IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
                }).Where(path => { token.ThrowIfCancellationRequested(); return CorpusFileImporter.IsSupported(path); }).ToArray(), token);
                foreach (var path in paths) _folderWatchPending.TryAdd(path, DateTimeOffset.UtcNow.AddSeconds(-3));
            }
            token.ThrowIfCancellationRequested();
            var batch = _folderWatchPending.Where(p => DateTimeOffset.UtcNow - p.Value >= TimeSpan.FromSeconds(1.2)).Take(20).Select(p => p.Key).ToArray();
            if (batch.Length == 0) return;
            SetDesktopBusy(true); desktopBusy = true;
            await RunLibraryOperationAsync(L("监控导入", "Watched-folder import"), async operationToken =>
            {
                var changed = 0;
                var errors = new List<string>();
                foreach (var path in batch)
                {
                    operationToken.ThrowIfCancellationRequested();
                    _folderWatchPending.TryRemove(path, out _);
                    if (!File.Exists(path)) continue;
                    try
                    {
                        var before = await WaitForStableFileAsync(path, operationToken);
                        if (before is null) { _folderWatchPending[path] = DateTimeOffset.UtcNow; continue; }
                        if (_folderWatchImported.TryGetValue(path, out var previous) && previous == before) continue;
                        using var stableReadLock = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                        var current = new FileInfo(path);
                        if (before != new WatchedFileStamp(current.Length, current.LastWriteTimeUtc))
                        { _folderWatchPending[path] = DateTimeOffset.UtcNow; continue; }
                        var outcome = await ImportPathsCoreAsync(new string[] { path }, options.Path, null, operationToken, updateTrackedSource: true);
                        operationToken.ThrowIfCancellationRequested();
                        if (outcome.Errors.Count > 0) { errors.AddRange(outcome.Errors); continue; }
                        changed += outcome.Imported;
                        _folderWatchImported[path] = before;
                    }
                    catch (IOException) { _folderWatchPending[path] = DateTimeOffset.UtcNow; }
                    catch (UnauthorizedAccessException ex) { errors.Add(System.IO.Path.GetFileName(path) + "：" + ex.Message); }
                }
                if (changed > 0)
                {
                    await RefreshAfterLibraryChangeAsync();
                    NotifyDesktopCompletion(L("语料库已更新", "Corpus library updated"), L("监控文件夹更新 {0} 篇文本", "The watched folder updated {0} documents", changed));
                    _status.Text = L("监控文件夹更新 {0} 篇文本", "The watched folder updated {0} documents", changed);
                }
                if (errors.Count > 0)
                {
                    _folderWatchError = L("{0} 项未导入：{1}", "{0} items were not imported: {1}", errors.Count, errors[0]);
                    if (_folderWatchStatus is not null) _folderWatchStatus.Text = _folderWatchError;
                    _status.Text = L("文件夹监控：{0}", "Folder watch: {0}", UiText.Fragment(_folderWatchError));
                }
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            DiagnosticsService.CaptureHandled(ex, "watcher.process");
            _folderWatchError = L("监控未完成：{0}", "Folder watch did not finish: {0}", UiText.Fragment(ex.Message));
            if (_folderWatchStatus is not null) _folderWatchStatus.Text = _folderWatchError;
            _status.Text = L("文件夹监控：{0}", "Folder watch: {0}", UiText.Fragment(ex.Message));
        }
        finally { if (desktopBusy) SetDesktopBusy(false); _folderWatchProcessing = false; }
    }

    private static async Task<WatchedFileStamp?> WaitForStableFileAsync(string path, CancellationToken token)
    {
        var first = new FileInfo(path);
        if (!first.Exists) return null;
        var stamp = new WatchedFileStamp(first.Length, first.LastWriteTimeUtc);
        await Task.Delay(350, token);
        var second = new FileInfo(path);
        if (!second.Exists || stamp != new WatchedFileStamp(second.Length, second.LastWriteTimeUtc)) return null;
        // Do not import a source while another process still has it open for writing.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return stamp;
    }

    private void LibraryDragOver(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(StandardDataFormats.StorageItems) || _libraryOperations.IsBusy) return;
        args.AcceptedOperation = DataPackageOperation.Copy;
        args.DragUIOverride.Caption = L("导入语料", "Import documents");
        args.Handled = true;
    }

    private async void LibraryDrop(object sender, DragEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            RejectBusyLibraryOperation();
            var epoch = _libraryEpoch;
            var destination = SelectedLibraryFolder();
            var items = await args.DataView.GetStorageItemsAsync();
            CheckPickerLibraryEpoch(epoch);
            await RunImportOperationAsync(L("拖入导入", "Drag-and-drop import"), async token =>
            {
                var imported = 0; var skipped = 0; var errors = new List<string>();
                foreach (var item in items)
                {
                    token.ThrowIfCancellationRequested();
                    IEnumerable<string> paths;
                    string? root = null;
                    if (item is StorageFolder)
                    {
                        root = item.Path;
                        paths = await Task.Run(() => Directory.EnumerateFiles(item.Path, "*", new EnumerationOptions
                        { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System })
                            .Where(path => { token.ThrowIfCancellationRequested(); return CorpusFileImporter.IsSupported(path); }).ToArray(), token);
                    }
                    else if (CorpusFileImporter.IsSupported(item.Path)) paths = new string[] { item.Path };
                    else { errors.Add(L("{0}：不支持此格式", "{0}: Unsupported format", item.Name)); continue; }
                    var result = await ImportPathsCoreAsync(paths, root, destination, token);
                    imported += result.Imported; skipped += result.Skipped; errors.AddRange(result.Errors);
                }
                return new LibraryImportOutcome(imported, errors, Skipped: skipped);
            });
            args.Handled = true;
        }
        catch (Exception ex) { if (!_libraryClosed) ShowError(ex); }
        finally { deferral.Complete(); }
    }
}
