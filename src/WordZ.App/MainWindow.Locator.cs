using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using WordZ.Core.Analysis;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private RichTextBlock? _locatorText;
    private Run? _locatorHitRun;
    private ScrollViewer? _locatorScroll;
    private long _locatorRequest;
    private TextBlock? _locatorCaption, _locatorHitCount, _locatorPageCaption;
    private ComboBox? _locatorDocuments, _locatorSearchMode;
    private TextBox? _locatorQuery;
    private CheckBox? _locatorWholeWord, _locatorCaseSensitive;
    private Button? _locatorPreviousHit, _locatorNextHit, _locatorPreviousExcerpt, _locatorNextExcerpt;
    private TextDocument? _locatorDocument;
    private ResearchConcordanceQuery? _locatorLookup;
    private TokenizationOptions _locatorOptions = new();
    private IReadOnlyList<TextMatch> _locatorMatches = [];
    private int _locatorActiveMatch = -1, _locatorExcerptStart, _locatorExcerptLength;
    private bool _suppressNavigation, _locatorUpdating;
    private CancellationTokenSource? _locatorCancellation;
    private const int LocatorPageCharacters = 50_000;

    private void ShowLocator()
    {
        SetPageTitle(L("原文阅读", "Source Text"));
        _locatorCancellation?.Cancel(); _locatorRequest++;
        _locatorDocument = null; _locatorMatches = []; _locatorActiveMatch = -1; _locatorLookup = null;
        var grid = new Grid { RowSpacing = 12 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _locatorDocuments = new ComboBox { MaxWidth = 420, MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = _documents.Select(document => new ScopeChoice(document.Id.ToString(), document.Name)).ToArray(), PlaceholderText = L("选择文本", "Select a document") };
        AutomationProperties.SetName(_locatorDocuments, L("原文文本", "Source document"));
        _locatorDocuments.SelectionChanged += async (_, _) =>
        {
            if (_locatorUpdating) return;
            if (_locatorDocuments.SelectedItem is ScopeChoice choice)
                try { await ShowDocumentTextAsync(long.Parse(choice.Key), 0, 0, _locatorLookup, _locatorOptions); } catch (Exception ex) { ShowError(ex); }
        };
        _locatorQuery = new TextBox { Width = 320, PlaceholderText = L("在整篇原文中检索", "Search the full source text") };
        _locatorSearchMode = new ComboBox { Width = 125, ItemsSource = new[] { "Literal Search", "Wildcard", "Regex" }, SelectedIndex = 0 };
        _locatorWholeWord = new CheckBox { Content = "Whole Word", IsChecked = false };
        _locatorCaseSensitive = new CheckBox { Content = "Case Sensitive", IsChecked = false };
        _locatorQuery.KeyDown += async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            try { await SearchWholeDocumentAsync(); } catch (Exception ex) { ShowError(ex); }
        };
        AutomationProperties.SetName(_locatorQuery, L("全文检索内容", "Full-text query"));
        var search = ActionButton(L("搜索全文", "Search Full Text"), SearchWholeDocumentAsync, true);
        _locatorHitCount = new TextBlock { Text = L("0 个命中", "0 Hits"), VerticalAlignment = VerticalAlignment.Center, Opacity = .7 };
        AutomationProperties.SetLiveSetting(_locatorHitCount, AutomationLiveSetting.Polite);
        _locatorPreviousHit = ActionButton(L("上一个命中", "Previous Hit"), () => { MoveLocatorHit(-1); return Task.CompletedTask; });
        _locatorNextHit = ActionButton(L("下一个命中", "Next Hit"), () => { MoveLocatorHit(1); return Task.CompletedTask; });
        ToolTipService.SetToolTip(_locatorPreviousHit, L("上一个命中，首尾循环", "Previous Hit, wraps around")); ToolTipService.SetToolTip(_locatorNextHit, L("下一个命中，首尾循环", "Next Hit, wraps around"));
        var controls = new StackPanel { Spacing = 12 };
        controls.Children.Add(Horizontal(_locatorDocuments, _locatorQuery, _locatorSearchMode, search,
            ActionButton(L("检索全部语料", "Search Entire Corpus"), SearchCorpusFromLocatorAsync)));
        controls.Children.Add(Horizontal(_locatorWholeWord, _locatorCaseSensitive, _locatorPreviousHit, _locatorNextHit, _locatorHitCount));
        Put(grid, StudioSurface(controls), 0);
        _locatorCaption = new TextBlock { Text = L("选择文本，或从语境结果进入。", "Select a document or open it from KWIC results."), Opacity = .7, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Put(grid, _locatorCaption, 1);
        _locatorText = UiText.Protect(new RichTextBlock { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, FontSize = 16, Padding = new Thickness(22), LineHeight = 28 });
        UpdateReaderAppearance();
        AutomationProperties.SetName(_locatorText, "Source Text");
        _locatorScroll = new ScrollViewer { Content = _locatorText, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Put(grid, StudioSurface(_locatorScroll, new Thickness(0)), 2);
        _locatorPreviousExcerpt = ActionButton(L("上一段", "Previous Excerpt"), () => { MoveLocatorExcerpt(-1); return Task.CompletedTask; });
        _locatorNextExcerpt = ActionButton(L("下一段", "Next Excerpt"), () => { MoveLocatorExcerpt(1); return Task.CompletedTask; });
        _locatorPageCaption = new TextBlock { Opacity = .65, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        Put(grid, Horizontal(_locatorPreviousExcerpt, _locatorNextExcerpt, _locatorPageCaption), 3);
        _body.Children.Add(grid); UpdateLocatorNavigation();
    }

    private async Task OpenDocumentAsync(string documentId, int start, int length,
        ResearchConcordanceQuery? lookup = null, TokenizationOptions? options = null, TextDocument? frozen = null)
    {
        var sourceOptions = options ?? _lastTokenization;
        _suppressNavigation = true;
        _navigation.SelectedItem = _navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(item => (string)item.Tag == "locator");
        _suppressNavigation = false;
        await NavigateAsync("locator");
        await ShowDocumentTextAsync(long.Parse(documentId), start, length, lookup, sourceOptions, frozen);
    }

    private async Task ShowDocumentTextAsync(long id, int start, int length,
        ResearchConcordanceQuery? lookup = null, TokenizationOptions? options = null, TextDocument? frozen = null)
    {
        var previousDocumentId = _locatorDocument?.Id;
        _locatorCancellation?.Cancel();
        var generation = _generation; var request = ++_locatorRequest;
        var document = frozen;
        if (document is null && await _repository.LoadDocumentAsync(id) is { } current)
            document = new(current.Id.ToString(), current.Name, current.Text);
        if (generation != _generation || request != _locatorRequest || _route != "locator" || _locatorText is null) return;
        if (document is null) throw new InvalidOperationException(L("这篇文本已不存在或已在回收站中。", "This document no longer exists or is in the recycle bin."));
        start = ClampUtf16Boundary(document.Text, Math.Clamp(start, 0, document.Text.Length), false);
        var end = ClampUtf16Boundary(document.Text, Math.Clamp((long)start + Math.Max(0, length), start, document.Text.Length), true);
        length = end - start;
        _locatorDocument = document;
        _locatorOptions = AnalysisOptionsSnapshot.Tokenization(options);
        if (lookup is null && length > 0)
            lookup = new(new SearchOptions(document.Text.Substring(start, length), WholeWord: false, CaseSensitive: _locatorOptions.CaseSensitive));
        _locatorLookup = lookup;
        _locatorUpdating = true;
        try
        {
            _locatorDocuments!.SelectedItem = ((IEnumerable<ScopeChoice>)_locatorDocuments.ItemsSource).FirstOrDefault(choice => choice.Key == id.ToString());
            _locatorQuery!.Text = LocatorDisplayQuery(lookup);
            _locatorSearchMode!.SelectedIndex = (int)(lookup?.Search.Mode ?? SearchMode.Literal);
            _locatorWholeWord!.IsChecked = lookup?.Search.WholeWord ?? false;
            _locatorCaseSensitive!.IsChecked = lookup?.Search.CaseSensitive ?? _locatorOptions.CaseSensitive;
        }
        finally { _locatorUpdating = false; }
        var displayedDocument = _locatorDocument;
        var matches = FindLocatorMatchesAsync(lookup, start, length);
        // Full-text matching has its own request, which may be superseded while awaiting it.
        var matchRequest = _locatorRequest;
        await matches;
        if (previousDocumentId != displayedDocument.Id && generation == _generation && matchRequest == _locatorRequest &&
            ReferenceEquals(displayedDocument, _locatorDocument) && _route == "locator" && _auxiliaryKind is null &&
            _body.Visibility == Visibility.Visible && _locatorScroll is { IsLoaded: true, Visibility: Visibility.Visible })
            PlayContentMotion(_locatorScroll);
    }

    private static string LocatorDisplayQuery(ResearchConcordanceQuery? lookup)
        => lookup?.SequenceTokens is { Count: > 0 } sequence ? TokenSequence.Display(sequence) : lookup?.Search.Query ?? "";

    private async Task SearchWholeDocumentAsync()
    {
        if (_locatorDocument is null || _locatorQuery is null || _locatorSearchMode is null) return;
        var search = new SearchOptions(_locatorQuery.Text, (SearchMode)_locatorSearchMode.SelectedIndex,
            _locatorWholeWord?.IsChecked == true, _locatorCaseSensitive?.IsChecked == true);
        var lookup = _locatorLookup;
        if (lookup is null || LocatorDisplayQuery(lookup) != search.Query || lookup.Search.Mode != search.Mode ||
            lookup.Search.WholeWord != search.WholeWord || lookup.Search.CaseSensitive != search.CaseSensitive)
            lookup = string.IsNullOrWhiteSpace(search.Query) ? null : new(search);
        _locatorOptions = _locatorOptions with { CaseSensitive = search.CaseSensitive };
        await FindLocatorMatchesAsync(lookup, _locatorExcerptStart, 0);
    }

    private async Task SearchCorpusFromLocatorAsync()
    {
        if (_locatorQuery is null || _locatorSearchMode is null) return;
        var query = _locatorQuery.Text;
        if (string.IsNullOrWhiteSpace(query)) throw new InvalidOperationException(L("请输入检索词。", "Enter a query."));
        var mode = _locatorSearchMode.SelectedIndex; var wholeWord = _locatorWholeWord?.IsChecked == true;
        var caseSensitive = _locatorCaseSensitive?.IsChecked == true; var options = _locatorOptions;
        var lookup = _locatorLookup is { } current && LocatorDisplayQuery(current) == query &&
            (int)current.Search.Mode == mode && current.Search.WholeWord == wholeWord && current.Search.CaseSensitive == caseSensitive ? current : null;
        await NavigateAsync("kwic");
        if (_route != "kwic") return;
        ClearKwicWorkflowState();
        _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(choice => choice.Key == "all");
        _query.Text = query; _searchMode.SelectedIndex = mode; _wholeWord.IsChecked = wholeWord;
        _caseSensitive.IsChecked = caseSensitive; _lemmatize.IsChecked = options.LemmatizeEnglish;
        _useStopwords.IsChecked = options.Stopwords is not null;
        RestoreAdvancedSearchToControls(lookup?.Search ?? new SearchOptions(query, (SearchMode)mode, wholeWord, caseSensitive));
        _pendingKwicLookup = lookup; _pendingKwicDisplayQuery = query;
        await RunAnalysisAsync();
    }

    private async Task FindLocatorMatchesAsync(ResearchConcordanceQuery? lookup, int preferredStart, int preferredLength)
    {
        if (_locatorDocument is null) return;
        _locatorCancellation?.Cancel();
        var cts = new CancellationTokenSource(); _locatorCancellation = cts;
        var document = _locatorDocument; var options = _locatorOptions;
        var generation = _generation; var request = ++_locatorRequest;
        if (_locatorHitCount is not null) _locatorHitCount.Text = L("正在搜索全文…", "Searching full text…");
        try
        {
            IReadOnlyList<TextMatch> matches = lookup is null ? Array.Empty<TextMatch>() : await Task.Run(() => _engine.ResearchMatches(document, lookup, options, cts.Token), cts.Token);
            if (generation != _generation || request != _locatorRequest || _route != "locator") return;
            _locatorLookup = lookup; _locatorMatches = matches.OrderBy(match => match.Start).ThenBy(match => match.Length).ToArray();
            _locatorActiveMatch = -1;
            for (var index = 0; index < _locatorMatches.Count; index++)
                if (_locatorMatches[index].Start == preferredStart && _locatorMatches[index].Length == preferredLength) { _locatorActiveMatch = index; break; }
            if (_locatorActiveMatch < 0 && _locatorMatches.Count > 0)
                _locatorActiveMatch = Enumerable.Range(0, _locatorMatches.Count).MinBy(index => Math.Abs((long)_locatorMatches[index].Start - preferredStart));
            RenderLocatorExcerpt(_locatorActiveMatch >= 0 ? _locatorMatches[_locatorActiveMatch].Start : preferredStart, true);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_locatorCancellation, cts)) _locatorCancellation = null;
            cts.Dispose();
        }
    }

    private void MoveLocatorHit(int direction)
    {
        if (_locatorMatches.Count == 0) return;
        if (_locatorActiveMatch < 0)
        {
            var firstAfter = Enumerable.Range(0, _locatorMatches.Count).FirstOrDefault(index => _locatorMatches[index].Start >= _locatorExcerptStart, -1);
            _locatorActiveMatch = direction > 0 ? (firstAfter >= 0 ? firstAfter : 0) : (firstAfter > 0 ? firstAfter - 1 : _locatorMatches.Count - 1);
        }
        else _locatorActiveMatch = (_locatorActiveMatch + direction + _locatorMatches.Count) % _locatorMatches.Count;
        RenderLocatorExcerpt(_locatorMatches[_locatorActiveMatch].Start, true);
    }

    private void MoveLocatorExcerpt(int direction)
    {
        if (_locatorDocument is null) return;
        var start = direction > 0 ? _locatorExcerptStart + _locatorExcerptLength : Math.Max(0, _locatorExcerptStart - LocatorPageCharacters);
        if (start >= _locatorDocument.Text.Length || start == _locatorExcerptStart) return;
        _locatorActiveMatch = -1;
        RenderLocatorExcerpt(start, false);
    }

    private static int ClampUtf16Boundary(string text, long position, bool forward)
    {
        var index = (int)Math.Clamp(position, 0, text.Length);
        if (index > 0 && index < text.Length && char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1])) index += forward ? 1 : -1;
        return index;
    }

    private void RenderLocatorExcerpt(int anchor, bool centerOnHit)
    {
        if (_locatorDocument is null || _locatorText is null || _locatorCaption is null) return;
        var text = _locatorDocument.Text;
        var active = _locatorActiveMatch >= 0 ? _locatorMatches[_locatorActiveMatch] : null;
        var start = ClampUtf16Boundary(text, Math.Max(0, anchor - (centerOnHit ? LocatorPageCharacters / 2 : 0)), false);
        var end = ClampUtf16Boundary(text, Math.Min((long)text.Length, (long)start + LocatorPageCharacters), true);
        if (active is not null && centerOnHit) end = ClampUtf16Boundary(text, Math.Max(end, active.End), true);
        _locatorExcerptStart = start; _locatorExcerptLength = end - start; _locatorHitRun = null;
        var intervals = new List<(int Start, int End)>();
        foreach (var match in _locatorMatches)
        {
            if (match.Start >= end) break;
            if (match.End <= start || match.Length == 0) continue;
            var left = Math.Max(start, match.Start); var right = Math.Min(end, match.End);
            if (intervals.Count > 0 && left <= intervals[^1].End) intervals[^1] = (intervals[^1].Start, Math.Max(intervals[^1].End, right));
            else intervals.Add((left, right));
        }
        var paragraph = new Paragraph(); var cursor = start;
        void AppendText(int left, int right, bool highlighted, bool current = false)
        {
            if (right <= left) return;
            Run run;
            if (highlighted)
            {
                run = (Run)XamlReader.Load("<Run xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Foreground='{ThemeResource WordZHitBrush}' FontWeight='" + (current ? "Bold" : "SemiBold") + "'" + (current ? " TextDecorations='Underline'" : "") + "/>");
                if (current) _locatorHitRun = run;
            }
            else run = new Run();
            run.Text = text.Substring(left, right - left); paragraph.Inlines.Add(run);
        }
        foreach (var interval in intervals)
        {
            AppendText(cursor, interval.Start, false);
            if (active is not null && active.Start >= interval.Start && active.End <= interval.End)
            {
                AppendText(interval.Start, active.Start, true); AppendText(active.Start, active.End, true, true); AppendText(active.End, interval.End, true);
            }
            else AppendText(interval.Start, interval.End, true);
            cursor = interval.End;
        }
        AppendText(cursor, end, false);
        if (paragraph.Inlines.Count == 0) paragraph.Inlines.Add(new Run { Text = "" });
        _locatorText.Blocks.Clear(); _locatorText.Blocks.Add(paragraph);
        _locatorText.TextHighlighters.Clear();
        // Format the exact source Run instead of applying a second offset-based overlay.
        // This preserves character positions across paragraphs and supplementary characters;
        // the active hit is distinct through both bold weight and an underline.
        _locatorCaption.Text = L("{0} · {1:N0} 字符{2}{3}", "{0} · {1:N0} characters{2}{3}", _locatorDocument.Name, text.Length,
            UiText.Fragment(active is not null && centerOnHit ? L(" · Source Position {0:N0}", " · Source Position {0:N0}", active.Start + 1) : ""),
            UiText.Fragment(_locatorLookup?.Collocate is { } collocate ? L(" · Collocate 限定 {0}", " · Collocate constraint {0}", collocate) : ""));
        UpdateLocatorNavigation(); _locatorText.UpdateLayout();
        if (_locatorScroll is not null)
        {
            var target = _locatorHitRun?.ContentStart.GetCharacterRect(LogicalDirection.Forward).Y;
            _locatorScroll.ChangeView(null, target.HasValue ? Math.Max(0, target.Value - _locatorScroll.ActualHeight / 3) : 0, null, true);
        }
        _status.Text = L("{0:N0} 字符 · 全文 {1:N0} 个 Hit", "{0:N0} characters · {1:N0} Hits in full text", text.Length, _locatorMatches.Count);
    }

    private void UpdateLocatorNavigation()
    {
        if (_locatorHitCount is not null) _locatorHitCount.Text = _locatorActiveMatch >= 0
            ? L("{0:N0} / {1:N0} 个 Hit", "{0:N0} / {1:N0} Hits", _locatorActiveMatch + 1, _locatorMatches.Count) : L("{0:N0} 个 Hit", "{0:N0} Hits", _locatorMatches.Count);
        if (_locatorPreviousHit is not null) _locatorPreviousHit.IsEnabled = _locatorMatches.Count > 0;
        if (_locatorNextHit is not null) _locatorNextHit.IsEnabled = _locatorMatches.Count > 0;
        if (_locatorPreviousExcerpt is not null) _locatorPreviousExcerpt.IsEnabled = _locatorDocument is not null && _locatorExcerptStart > 0;
        if (_locatorNextExcerpt is not null) _locatorNextExcerpt.IsEnabled = _locatorDocument is not null && _locatorExcerptStart + _locatorExcerptLength < _locatorDocument.Text.Length;
        if (_locatorPageCaption is not null) _locatorPageCaption.Text = _locatorDocument is null ? "" : _locatorDocument.Text.Length == 0 ? L("空文本", "Empty document") :
            L("显示 {0:N0}–{1:N0} / {2:N0} 字符", "Showing {0:N0}–{1:N0} / {2:N0} characters", _locatorExcerptStart + 1, _locatorExcerptStart + _locatorExcerptLength, _locatorDocument.Text.Length);
    }
}
