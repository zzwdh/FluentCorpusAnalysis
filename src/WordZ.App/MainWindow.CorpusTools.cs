using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WordZ.Core.Analysis;
using WordZ.Core.IO;
using WordZ.Core.Storage;
using Windows.Storage.Pickers;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private IReadOnlyList<ReferenceFrequencyProfileSummary> _referenceProfiles = [];
    private IReadOnlyList<CorpusMetadataSubcorpus> _metadataSubcorpora = [];
    private SqliteAnalysisTokenCache? _tokenIndex;
    private CancellationTokenSource? _indexRebuildCancellation;

    private async Task RefreshCorpusToolsCatalogAsync(CancellationToken cancellationToken = default)
    {
        _referenceProfiles = await _repository.ListReferenceFrequencySummariesAsync(cancellationToken);
        _metadataSubcorpora = await _repository.ListMetadataSubcorporaAsync(cancellationToken);
        var active = _documents.Select(document => document.Id.ToString()).ToHashSet(StringComparer.Ordinal);
        if (_tokenIndex is not null) await Task.Run(() => _tokenIndex.PruneDocuments(active, cancellationToken), cancellationToken);
    }
    private void AppendCorpusToolScopes(List<ScopeChoice> choices, bool reference)
    {
        choices.AddRange(_metadataSubcorpora.Select(row => new ScopeChoice($"meta:{row.Id}", L("元数据 / {0}（{1}）", "Metadata / {0} ({1})", row.Name, row.DocumentCount))));
        if (reference) choices.AddRange(_referenceProfiles.Select(row => new ScopeChoice($"ref:{row.Id}", L("参照词表 / {0}（{1:N0} tokens）", "Reference list / {0} ({1:N0} tokens)", row.Name, row.Population))));
    }

    private async Task<ResearchFrequencyList?> LoadReferenceFrequencyListAsync(string? scopeKey, TokenizationOptions options, CancellationToken cancellationToken = default)
    {
        if (scopeKey?.StartsWith("ref:", StringComparison.Ordinal) != true) return null;
        var profile = await _repository.LoadReferenceFrequencyProfileAsync(long.Parse(scopeKey[4..], CultureInfo.InvariantCulture), cancellationToken)
            ?? throw new InvalidOperationException(L("参照词频表已不存在。", "The reference Frequency list no longer exists."));
        return await Task.Run(() => NormalizeReferenceProfile(profile, options, cancellationToken), cancellationToken);
    }

    private static ResearchFrequencyList NormalizeReferenceProfile(ReferenceFrequencyProfile profile, TokenizationOptions options, CancellationToken cancellationToken)
    {
        // Virtual word-list items must not occupy persistent corpus document indexes.
        var engine = new TextAnalysisService(); var groups = new Dictionary<string, List<ReferenceFrequencyEntry>>(StringComparer.Ordinal);
        foreach (var row in profile.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var document = new TextDocument("reference-item", "reference-item", row.Item);
            var tokens = engine.Tokenize(document, options, cancellationToken);
            if (tokens.Count != 1) throw new InvalidOperationException(L("参照词项“{0}”按当前规则不能解析为一个 token，请调整分词规则或词频表。", "Reference item “{0}” cannot be parsed as a single token with the current rules. Adjust Tokenization or the Frequency list.", row.Item));
            if (options.Grouping is LexicalGrouping.Pos or LexicalGrouping.HeadwordPos && string.IsNullOrWhiteSpace(tokens[0].Pos))
                throw new InvalidOperationException(L("参照词频表缺少 POS 标注，不能进行 POS 聚合比较。", "The reference Frequency list has no POS tags and cannot be compared using POS aggregation."));
            var allowed = engine.WordFrequencies(new[] { document }, options, cancellationToken).Rows.Count > 0;
            if (!allowed) continue;
            var key = tokens[0].Normalized;
            if (!groups.TryGetValue(key, out var members)) groups[key] = members = [];
            members.Add(row);
        }
        // Aggregated word forms carry no document identities, so their true range union is unknown.
        var rangesKnown = profile.HasDocumentRanges && groups.Values.All(group => group.Count == 1);
        return new ResearchFrequencyList(groups.Select(pair => new ResearchFrequencyRow(pair.Key, pair.Value.Sum(row => row.Frequency),
            rangesKnown ? pair.Value[0].DocumentRange ?? 0 : 0)).ToArray(), profile.Population, profile.DocumentCount, ResearchItemSource.Word, L("预计算词表总词数", "Precomputed Frequency list token population"))
        { HasDocumentRanges = rangesKnown, HasSentenceRanges = false };
    }

    private FrameworkElement BuildCorpusToolsSettings()
    {
        var panel = new StackPanel { Spacing = 20 };
        var settingsEpoch = _libraryEpoch;
        var referenceList = new ComboBox { Width = 330, ItemsSource = _referenceProfiles.Select(row => new ScopeChoice(row.Id.ToString(), $"{row.Name} · {row.Population:N0} tokens")).ToArray(), DisplayMemberPath = "Label", SelectedIndex = _referenceProfiles.Count > 0 ? 0 : -1 };
        async Task RefreshReferences()
        {
            if (_libraryClosed || settingsEpoch != _libraryEpoch) return;
            await RefreshCorpusToolsCatalogAsync(_libraryOperations.LifetimeToken);
            if (_libraryClosed || settingsEpoch != _libraryEpoch) return;
            referenceList.ItemsSource = _referenceProfiles.Select(row => new ScopeChoice(row.Id.ToString(), $"{row.Name} · {row.Population:N0} tokens")).ToArray();
            referenceList.SelectedIndex = _referenceProfiles.Count > 0 ? 0 : -1;
        }
        var referenceActions = Horizontal(ActionButton(L("导入词频表", "Import Frequency list"), async () => { await ImportReferenceFrequencyAsync(); await RefreshReferences(); }), ActionButton(L("移除词频表", "Remove Frequency list"), async () =>
        {
            if (referenceList.SelectedItem is not ScopeChoice choice) return;
            await RunLibraryOperationAsync(L("移除参照词频表", "Remove reference Frequency list"), async token =>
            {
                if (!await ConfirmAsync(L("移除参照词频表", "Remove reference Frequency list"), choice.Label)) return;
                token.ThrowIfCancellationRequested();
                await _repository.DeleteReferenceFrequencyProfileAsync(long.Parse(choice.Key), token);
                await RefreshReferences(); InvalidateAnalysisSessions();
            }, expectedEpoch: settingsEpoch);
        }));
        var referenceContent = new StackPanel { Spacing = 10 }; referenceContent.Children.Add(referenceList); referenceContent.Children.Add(referenceActions);
        panel.Children.Add(SettingsSection(L("参照词频表", "Reference Frequency lists"), L("用于语料对比或关键词的参照来源。", "Reference sources for Corpus comparison or Keyness analysis."), referenceContent));

        var metadataActions = Horizontal(ActionButton(L("导入元数据 CSV", "Import metadata CSV"), ImportMetadataCsvAsync), ActionButton(L("导出元数据 CSV", "Export metadata CSV"), ExportMetadataCsvAsync));
        var metadataHint = new TextBlock { Text = L("DocumentId,Field,Value；也可使用 DocumentName 和作者、年代、体裁等多列。", "DocumentId,Field,Value; alternatively use DocumentName with columns such as author, year and genre."), FontSize = 12, Opacity = .7, TextWrapping = TextWrapping.Wrap };
        var metadataContent = new StackPanel { Spacing = 10 }; metadataContent.Children.Add(metadataActions); metadataContent.Children.Add(metadataHint);
        panel.Children.Add(SettingsSection(L("文档元数据", "Document metadata"), L("在语料库选择文本后可批量编辑字段。", "Select documents in the library to edit their fields together."), metadataContent));

        var saved = new ComboBox { Width = 330, ItemsSource = _metadataSubcorpora.Select(row => new ScopeChoice(row.Id.ToString(), L("{0} · {1:N0} 篇", "{0} · {1:N0} documents", row.Name, row.DocumentCount))).ToArray(), DisplayMemberPath = "Label", SelectedIndex = _metadataSubcorpora.Count > 0 ? 0 : -1 };
        var subcorpus = new StackPanel { Spacing = 10 }; subcorpus.Children.Add(saved);
        subcorpus.Children.Add(Horizontal(ActionButton(L("新建条件子语料", "New conditional subcorpus"), async () =>
        {
            await CreateMetadataSubcorpusAsync();
            if (_libraryClosed || settingsEpoch != _libraryEpoch) return;
            await RefreshCorpusToolsCatalogAsync(_libraryOperations.LifetimeToken);
            saved.ItemsSource = _metadataSubcorpora.Select(row => new ScopeChoice(row.Id.ToString(), L("{0} · {1:N0} 篇", "{0} · {1:N0} documents", row.Name, row.DocumentCount))).ToArray(); saved.SelectedIndex = 0;
        }), ActionButton(L("移除子语料条件", "Remove subcorpus filter"), async () =>
        {
            if (saved.SelectedItem is not ScopeChoice choice) return;
            await RunLibraryOperationAsync(L("移除子语料条件", "Remove subcorpus filter"), async token =>
            {
                if (!await ConfirmAsync(L("移除子语料条件", "Remove subcorpus filter"), choice.Label)) return;
                token.ThrowIfCancellationRequested();
                await _repository.DeleteMetadataSubcorpusAsync(long.Parse(choice.Key), token);
                await RefreshCorpusToolsCatalogAsync(token); InvalidateAnalysisSessions();
                saved.ItemsSource = _metadataSubcorpora.Select(row => new ScopeChoice(row.Id.ToString(), L("{0} · {1:N0} 篇", "{0} · {1:N0} documents", row.Name, row.DocumentCount))).ToArray(); saved.SelectedIndex = _metadataSubcorpora.Count > 0 ? 0 : -1;
            }, expectedEpoch: settingsEpoch);
        })));
        panel.Children.Add(SettingsSection(L("动态子语料", "Dynamic subcorpora"), L("条件会随元数据更新重新匹配。", "Filters are evaluated again when metadata changes."), subcorpus));

        var status = new TextBlock { FontSize = 12, Opacity = .7, TextWrapping = TextWrapping.Wrap };
        async Task RefreshIndexStatus()
        {
            try
            {
                if (_libraryClosed) return;
                var index = await Task.Run(() => _tokenIndex?.GetStatus());
                if (_libraryClosed) return;
                status.Text = index is null ? L("索引未启用", "Index disabled") : L("{0:N0} 篇 · {1:N0} token · {2:N2} MB · 命中 {3:N0} / 未命中 {4:N0}", "{0:N0} documents · {1:N0} tokens · {2:N2} MB · {3:N0} cache hits / {4:N0} misses", index.Documents, index.Tokens, index.Bytes / 1048576d, index.Hits, index.Misses);
                if (_tokenIndex?.RecoveryPath is not null) status.Text = L("{0}{1}", "{0}{1}", UiText.Fragment(status.Text),
                    UiText.Fragment(L(" · 已重建损坏的派生索引，原文件已保留", " · A damaged derived index was rebuilt; the original file was kept")));
            }
            catch (Exception exception) { ShowError(exception); }
        }
        _ = RefreshIndexStatus();
        var indexPanel = new StackPanel { Spacing = 10 }; indexPanel.Children.Add(status);
        indexPanel.Children.Add(Horizontal(ActionButton(L("重建全部索引", "Rebuild all indexes"), async () => { await RebuildCorpusIndexAsync(); await RefreshIndexStatus(); }),
            ActionButton(L("取消建索引", "Cancel indexing"), () => { _indexRebuildCancellation?.Cancel(); return Task.CompletedTask; }),
            ActionButton(L("清除派生索引", "Clear derived index"), () => RunLibraryOperationAsync(L("清除派生索引", "Clear derived index"), async token =>
            {
                using var lease = await _analysisOperations.EnterExclusiveAsync(token);
                if (_tokenIndex is not null) await Task.Run(() => _tokenIndex.Clear(token), token);
                await RefreshIndexStatus();
            }, expectedEpoch: settingsEpoch)),
            ActionButton(L("刷新索引状态", "Refresh index status"), RefreshIndexStatus)));
        panel.Children.Add(SettingsSection(L("持久检索索引", "Persistent search index"), L("原文或分析规则变化时自动重建对应文本的词位。", "Token positions are rebuilt for affected documents when text or analysis rules change."), indexPanel));
        return panel;
    }

    private async Task ImportReferenceFrequencyAsync()
    {
        RejectBusyLibraryOperation();
        var epoch = _libraryEpoch;
        var token = _libraryOperations.LifetimeToken;
        var picker = InitializePicker(new FileOpenPicker()); foreach (var extension in new[] { ".csv", ".tsv", ".txt" }) picker.FileTypeFilter.Add(extension);
        var file = await picker.PickSingleFileAsync(); if (file is null) return;
        CheckPickerLibraryEpoch(epoch);
        if (new FileInfo(file.Path).Length > 64L * 1024 * 1024) throw new InvalidOperationException(L("词频表不能超过 64 MB。", "The Frequency list must not exceed 64 MB."));
        var text = await File.ReadAllTextAsync(file.Path, token);
        CheckPickerLibraryEpoch(epoch);
        var name = new TextBox { Header = L("名称", "Name"), Text = Path.GetFileNameWithoutExtension(file.Name), Width = 350 };
        var total = new TextBox { Header = L("原语料总词数", "Corpus token population"), PlaceholderText = L("完整语料的 token 总数", "Total tokens in the complete corpus") };
        var documents = new NumberBox { Header = L("原语料文件总数（无 Range 可为 0）", "Corpus documents (0 if Range is unavailable)"), Value = 0, Minimum = 0, Maximum = int.MaxValue };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.IndianRed) };
        var panel = new StackPanel { Spacing = 12 }; panel.Children.Add(name); panel.Children.Add(total); panel.Children.Add(documents); panel.Children.Add(error);
        ReferenceFrequencyImport? parsed = null;
        var dialog = new ContentDialog { XamlRoot = _page.XamlRoot, Title = L("导入参照词频表", "Import reference Frequency list"), Content = panel, PrimaryButtonText = L("导入", "Import"), CloseButtonText = L("取消", "Cancel"), DefaultButton = ContentDialogButton.Primary };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name.Text)) throw new InvalidDataException(L("请输入名称。", "Enter a name."));
                if (!long.TryParse(total.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var population)) throw new InvalidDataException(L("总词数必须为正整数。", "The token population must be a positive integer."));
                parsed = ReferenceFrequencyImporter.Parse(text, population, ReadInteger(documents, L("文件总数", "Document count"), 0, int.MaxValue));
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidDataException or InvalidOperationException)
            { args.Cancel = true; error.Text = exception.Message; }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || parsed is null) return;
        await RunLibraryOperationAsync(L("导入词频表", "Import Frequency list"), async operationToken =>
        {
            await _repository.SaveReferenceFrequencyProfileAsync(name.Text.Trim(), parsed, operationToken);
            await RefreshCorpusToolsCatalogAsync(operationToken); InvalidateAnalysisSessions();
            Notify(L("已导入 {0:N0} 个参照词项。", "Imported {0:N0} reference items.", parsed.Rows.Count));
        }, expectedEpoch: epoch);
    }

    private Task ShowMetadataEditorAsync(IReadOnlyList<long> ids) => RunLibraryOperationAsync(L("编辑元数据", "Edit metadata"), async token =>
    {
        if (ids.Count == 0) return;
        var existing = ids.Count == 1 ? await _repository.GetDocumentMetadataAsync(ids[0], token) : new Dictionary<string, string>();
        var editor = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinWidth = 420, Height = 260, PlaceholderText = L("author=作者\nyear=2026\ngenre=体裁\ncustom=值", "author=author name\nyear=2026\ngenre=genre\ncustom=value"), Text = string.Join('\n', existing.Select(pair => pair.Key + "=" + pair.Value)) };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = L("{0:N0} 篇文本 · 每行 字段=值；空值删除该字段。", "{0:N0} documents · One field=value per line; leave the value empty to remove a field.", ids.Count), TextWrapping = TextWrapping.Wrap, Opacity = .7 }); panel.Children.Add(editor);
        var dialog = new ContentDialog { XamlRoot = _page.XamlRoot, Title = L("编辑元数据", "Edit metadata"), Content = panel, PrimaryButtonText = L("应用", "Apply"), CloseButtonText = L("取消", "Cancel"), DefaultButton = ContentDialogButton.Primary };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in editor.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf('='); if (separator <= 0) throw new InvalidOperationException(L("元数据格式为每行 字段=值。", "Enter metadata as one field=value pair per line."));
            var key = line[..separator].Trim(); var value = line[(separator + 1)..].Trim();
            if (!values.TryAdd(key, value.Length == 0 ? null : value)) throw new InvalidOperationException(L("同一字段不能重复填写。", "Do not enter the same field more than once."));
        }
        token.ThrowIfCancellationRequested();
        await _repository.SetDocumentMetadataAsync(ids, values, token); await RefreshAfterLibraryChangeAsync();
    }, expectedEpoch: _libraryEpoch);

    private async Task ImportMetadataCsvAsync()
    {
        RejectBusyLibraryOperation();
        var epoch = _libraryEpoch;
        var token = _libraryOperations.LifetimeToken;
        var picker = InitializePicker(new FileOpenPicker()); picker.FileTypeFilter.Add(".csv"); picker.FileTypeFilter.Add(".tsv");
        var file = await picker.PickSingleFileAsync(); if (file is null) return;
        CheckPickerLibraryEpoch(epoch);
        if (new FileInfo(file.Path).Length > 16L * 1024 * 1024) throw new InvalidOperationException(L("元数据文件不能超过 16 MB。", "The metadata file must not exceed 16 MB."));
        var text = await File.ReadAllTextAsync(file.Path, token);
        await RunLibraryOperationAsync(L("导入元数据 CSV", "Import metadata CSV"), async operationToken =>
        {
            var changes = await _repository.ImportMetadataCsvAsync(text, operationToken);
            await RefreshCorpusToolsCatalogAsync(operationToken); InvalidateAnalysisSessions();
            Notify(L("已导入 {0:N0} 个元数据值。", "Imported {0:N0} metadata values.", changes));
        }, expectedEpoch: epoch);
    }
    private async Task ExportMetadataCsvAsync()
    {
        var rows = await _repository.ListMetadataRowsAsync(_libraryOperations.LifetimeToken);
        var picker = InitializePicker(new FileSavePicker { SuggestedFileName = "FluentCorpusAnalysis-metadata" }); picker.FileTypeChoices.Add("CSV", new List<string> { ".csv" });
        var file = await picker.PickSaveFileAsync(); if (file is null) return;
        await MetadataCsvExporter.ExportAsync(file.Path, rows, _libraryOperations.LifetimeToken);
    }

    private Task CreateMetadataSubcorpusAsync() => RunLibraryOperationAsync(L("新建条件子语料", "New conditional subcorpus"), async token =>
    {
        var name = new TextBox { Header = L("名称", "Name"), Width = 420 };
        var panel = new StackPanel { Spacing = 12 }; panel.Children.Add(name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(name, "subcorpus-name");
        // Settings is an auxiliary page over the active analysis. Keep this editor
        // local so opening or cancelling it cannot replace the analysis controls.
        var combination = new ComboBox
        {
            ItemsSource = UiText.Choices(L("全部元数据条件（AND）", "All Metadata Conditions (AND)"),
                L("任一元数据条件（OR）", "Any Metadata Condition (OR)")),
            SelectedIndex = 0, Width = 240
        };
        var rows = new StackPanel { Spacing = 8 };
        var editors = new List<(Panel Row, TextBox Field, ComboBox Operator, TextBox Value)>();
        void AddCondition()
        {
            if (editors.Count >= 32)
                throw new InvalidOperationException(L("最多设置 32 个元数据条件。", "You can add up to 32 Metadata Conditions."));
            var field = new TextBox { Text = "author", Width = 105, PlaceholderText = "author / year / genre" };
            var comparison = new ComboBox
            {
                ItemsSource = UiText.Choices(L("等于", "Equals"), L("不等于", "Not Equal"), L("包含", "Contains"),
                    L("开头为", "Starts With"), L("大于或等于", "Greater Than or Equal"), L("小于或等于", "Less Than or Equal"),
                    L("字段存在", "Field Exists"), L("字段缺失", "Field Missing")),
                SelectedIndex = (int)MetadataOperator.Equals, Width = 160
            };
            var value = new TextBox { Width = 140, PlaceholderText = L("值", "Value") };
            var row = Horizontal(field, comparison, value);
            var editor = ((Panel)row, field, comparison, value);
            row.Children.Add(ActionButton(L("移除", "Remove"), () =>
            {
                editors.Remove(editor); rows.Children.Remove(row); return Task.CompletedTask;
            }));
            editors.Add(editor); rows.Children.Add(row);
        }
        panel.Children.Add(combination); panel.Children.Add(rows);
        var add = ActionButton(L("添加元数据条件", "Add Metadata Condition"), () => { AddCondition(); return Task.CompletedTask; });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(add, "subcorpus-add-condition");
        panel.Children.Add(add);
        AddCondition();
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = .8 }; panel.Children.Add(error);
        CorpusMetadataFilter? filter = null;
        var dialog = new ContentDialog { XamlRoot = _page.XamlRoot, Title = L("新建元数据子语料", "New metadata subcorpus"), Content = new ScrollViewer { Content = panel, MaxHeight = 450 }, PrimaryButtonText = L("保存", "Save"), CloseButtonText = L("取消", "Cancel") };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name.Text)) throw new InvalidOperationException(L("请输入名称。", "Enter a name."));
                var conditions = editors.Select(editor => new CorpusMetadataCondition(editor.Field.Text.Trim(),
                    (MetadataOperator)editor.Operator.SelectedIndex, editor.Value.Text)).ToArray();
                if (conditions.Length == 0 || conditions.Any(condition => string.IsNullOrWhiteSpace(condition.Field)))
                    throw new InvalidOperationException(L("元数据条件需要字段名称。", "A Metadata Condition requires a field name."));
                filter = new CorpusMetadataFilter(conditions, combination.SelectedIndex == 0);
                CorpusRepository.ValidateMetadataFilter(filter);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException) { args.Cancel = true; error.Text = exception.Message; }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        token.ThrowIfCancellationRequested();
        await _repository.SaveMetadataSubcorpusAsync(name.Text, filter!, cancellationToken: token);
        await RefreshCorpusToolsCatalogAsync(token); InvalidateAnalysisSessions();
    }, expectedEpoch: _libraryEpoch);

    private Task RebuildCorpusIndexAsync() => RunLibraryOperationAsync(L("重建全部索引", "Rebuild all indexes"), async operationToken =>
    {
        if (_tokenIndex is null) return;
        if (_indexRebuildCancellation is not null) throw new InvalidOperationException(L("正在建立索引。", "Indexing is already in progress."));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(operationToken);
        _indexRebuildCancellation = cancellation; var ct = cancellation.Token;
        var options = CreateConfiguredTokenizationOptions(false, false, _analysisPreferences.UseStopwords);
        IDisposable? engineLease = null;
        SetDesktopBusy(true);
        try
        {
            var infos = (await _repository.ListDocumentsAsync(cancellationToken: ct)).ToArray();
            engineLease = await _analysisOperations.EnterExclusiveAsync(ct);
            await Task.Run(() => _tokenIndex.Clear(ct), ct);
            for (var index = 0; index < infos.Length; index++)
            {
                ct.ThrowIfCancellationRequested();
                var doc = await _repository.LoadDocumentAsync(infos[index].Id, ct); if (doc is null || doc.DeletedAt is not null) continue;
                await Task.Run(() => _engine.Tokenize(new(doc.Id.ToString(), doc.Name, doc.Text), options, ct), ct);
                SetDesktopProgress(index + 1, infos.Length); _status.Text = L("正在建立索引 {0:N0}/{1:N0}", "Indexing {0:N0}/{1:N0}", index + 1, infos.Length);
            }
            Notify(L("索引重建完成。", "Index rebuild complete."));
        }
        catch (OperationCanceledException) { if (!_libraryClosed) Notify(L("索引构建已取消。", "Indexing cancelled.")); }
        finally { engineLease?.Dispose(); _indexRebuildCancellation = null; SetDesktopBusy(false); }
    }, expectedEpoch: _libraryEpoch);
}
