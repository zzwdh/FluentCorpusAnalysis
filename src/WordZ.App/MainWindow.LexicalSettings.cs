using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WordZ.Core.Analysis;
using Windows.Storage.Pickers;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private sealed class NamedAnalysisWordList
    {
        public string Name { get; set; } = "";
        public bool Allow { get; set; }
        public bool Enabled { get; set; } = true;
        public string[] Words { get; set; } = [];
    }
    private sealed class LexicalPreferences
    {
        public LexicalGrouping Grouping { get; set; }
        public Dictionary<string, string> Headwords { get; set; } = new(StringComparer.Ordinal);
        public bool ReadPosTags { get; set; }
        public string PosDelimiter { get; set; } = "/";
        public string TokenPattern { get; set; } = "";
        public string[] ChineseWords { get; set; } = [];
        public bool ExcludePunctuation { get; set; } = true;
        public WordListCombination AllowlistMode { get; set; }
        public List<NamedAnalysisWordList> WordLists { get; set; } = [];
    }
    private LexicalPreferences _lexicalPreferences = new();

    private void LoadLexicalPreferences()
    {
        try
        {
            var path = Path.Combine(_dataDirectory, "lexical-profile.json");
            if (File.Exists(path)) _lexicalPreferences = JsonSerializer.Deserialize<LexicalPreferences>(File.ReadAllText(path)) ?? new();
            _lexicalPreferences.Headwords ??= new(StringComparer.Ordinal); _lexicalPreferences.ChineseWords ??= [];
            _lexicalPreferences.WordLists ??= []; _lexicalPreferences.PosDelimiter ??= "/"; _lexicalPreferences.TokenPattern ??= "";
            foreach (var list in _lexicalPreferences.WordLists) list.Words ??= [];
            TextAnalysisService.ValidateTokenizationOptions(CreateConfiguredTokenizationOptions(false, false, false));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException)
        { _lexicalPreferences = new(); }
    }

    private TokenizationOptions CreateConfiguredTokenizationOptions(bool caseSensitive, bool lemmatize, bool useStopwords)
    {
        var p = _lexicalPreferences;
        return new(caseSensitive, lemmatize, true, useStopwords ? _analysisPreferences.Stopwords.ToHashSet(StringComparer.Ordinal) : null)
        {
            Grouping = p.Grouping, HeadwordMap = new Dictionary<string, string>(p.Headwords, StringComparer.Ordinal),
            ReadPosTags = p.ReadPosTags, PosDelimiter = p.PosDelimiter, TokenPattern = p.TokenPattern,
            CustomChineseWords = p.ChineseWords.ToArray(), ExcludePunctuation = p.ExcludePunctuation,
            AllowlistMode = p.AllowlistMode,
            StopwordLists = useStopwords ? p.WordLists.Where(l => l.Enabled && !l.Allow).Select(l => (IReadOnlySet<string>)l.Words.ToHashSet(StringComparer.Ordinal)).ToArray() : [],
            AllowwordLists = p.WordLists.Where(l => l.Enabled && l.Allow).Select(l => (IReadOnlySet<string>)l.Words.ToHashSet(StringComparer.Ordinal)).ToArray()
        };
    }

    private void SaveLexicalPreferences(LexicalPreferences preferences)
    {
        var previous = _lexicalPreferences; _lexicalPreferences = preferences;
        try
        {
            TextAnalysisService.ValidateTokenizationOptions(CreateConfiguredTokenizationOptions(false, false, false));
            var path = Path.Combine(_dataDirectory, "lexical-profile.json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(preferences, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(path + ".tmp", path, true);
        }
        catch { _lexicalPreferences = previous; throw; }
        _suggestionCancellation?.Cancel(); _suggestionCacheKey = null;
        InvalidateAnalysisSessions();
    }

    private static Dictionary<string, string> ParseHeadwordMap(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (raw, index) in text.Split('\n').Select((s, i) => (s.Trim(), i + 1)))
        {
            if (raw.Length == 0 || raw.StartsWith('#')) continue;
            var parts = raw.Contains('\t') ? raw.Split('\t', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                : raw.Contains('=') ? raw.Split('=', StringSplitOptions.TrimEntries) : raw.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace)) throw new InvalidOperationException(L("映射第 {0} 行应为 Surface<TAB>Headword。", "Mapping line {0} must contain Surface<TAB>Headword.", index));
            var form = parts[0].Normalize(NormalizationForm.FormC); var head = parts[1].Normalize(NormalizationForm.FormC);
            if (map.TryGetValue(form, out var previous) && previous != head) throw new InvalidOperationException(L("Surface {0} 有不同的 Headword 映射。", "Surface {0} has conflicting Headword mappings.", form));
            map[form] = head;
        }
        if (map.Count > 100000) throw new InvalidOperationException(L("词头映射最多 100,000 项。", "Headword Mapping supports up to 100,000 entries."));
        return map;
    }

    private static string[] ParseAnalysisWordLines(string text) => text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Where(w => !w.StartsWith('#')).Select(w => w.Normalize(NormalizationForm.FormC)).Distinct(StringComparer.Ordinal).ToArray();

    private async Task<string?> ImportLexicalTextAsync()
    {
        var picker = InitializePicker(new FileOpenPicker()); picker.FileTypeFilter.Add(".txt"); picker.FileTypeFilter.Add(".tsv"); picker.FileTypeFilter.Add(".csv");
        var file = await picker.PickSingleFileAsync(); if (file is null) return null;
        if (new FileInfo(file.Path).Length > 8 * 1024 * 1024) throw new InvalidOperationException(L("词表文件不能超过 8 MB。", "Word list files must not exceed 8 MB."));
        return await File.ReadAllTextAsync(file.Path);
    }

    private async Task ExportLexicalTextAsync(string name, string text)
    {
        var picker = InitializePicker(new FileSavePicker { SuggestedFileName = name }); picker.FileTypeChoices.Add(L("UTF-8 文本", "UTF-8 Text"), new List<string> { ".txt" });
        var file = await picker.PickSaveFileAsync(); if (file is not null) await File.WriteAllTextAsync(file.Path, text, new UTF8Encoding(false));
    }

    private FrameworkElement BuildLexicalSettings()
    {
        var panel = new StackPanel { Spacing = 22 };
        var grouping = new ComboBox { ItemsSource = Enum.GetValues<LexicalGrouping>(), SelectedItem = _lexicalPreferences.Grouping, Width = 190 };
        var tags = new CheckBox { Content = L("读取已有词性标注", "Read POS Tags"), IsChecked = _lexicalPreferences.ReadPosTags };
        var delimiter = new TextBox { Text = _lexicalPreferences.PosDelimiter, Width = 80, MaxLength = 8 };
        var map = new TextBox { Text = string.Join('\n', _lexicalPreferences.Headwords.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "\t" + p.Value)), AcceptsReturn = true, Height = 160, TextWrapping = TextWrapping.NoWrap, PlaceholderText = L("词形<TAB>词头，例如 ran<TAB>run", "Surface<TAB>Headword, for example ran<TAB>run") };
        var mappingEditor = new StackPanel { Spacing = 10 }; mappingEditor.Children.Add(map);
        mappingEditor.Children.Add(Horizontal(ActionButton(L("导入映射", "Import Mapping"), async () => { var text = await ImportLexicalTextAsync(); if (text is not null) map.Text = text; }),
            ActionButton(L("导出映射", "Export Mapping"), () => ExportLexicalTextAsync("FluentCorpusAnalysis-headwords", map.Text))));
        panel.Children.Add(SettingsSection("Lexical Forms and Tags", null,
            SettingsRow("Lexical Grouping", "Surface / Headword / Pos / HeadwordPos", grouping),
            Horizontal(tags, Labeled("word/POS Delimiter", delimiter)),
            new Expander { Header = "Headword Mapping", Content = mappingEditor, HorizontalAlignment = HorizontalAlignment.Stretch }));

        var tokenPattern = new TextBox { Text = _lexicalPreferences.TokenPattern, PlaceholderText = L(@"留空使用默认规则，如 [\p{L}\p{M}\p{N}]+(?:-[\p{L}\p{M}\p{N}]+)*", @"Leave blank for defaults, e.g. [\p{L}\p{M}\p{N}]+(?:-[\p{L}\p{M}\p{N}]+)*"), TextWrapping = TextWrapping.Wrap };
        var punctuation = new CheckBox { Content = L("过滤纯标点候选", "Exclude Punctuation-only Candidates"), IsChecked = _lexicalPreferences.ExcludePunctuation };
        var chinese = new TextBox { Text = string.Join('\n', _lexicalPreferences.ChineseWords), AcceptsReturn = true, Height = 140, TextWrapping = TextWrapping.Wrap, PlaceholderText = L("每行一个完整词条", "One complete lexicon entry per line") };
        var dictionaryEditor = new StackPanel { Spacing = 10 }; dictionaryEditor.Children.Add(chinese);
        dictionaryEditor.Children.Add(Horizontal(ActionButton(L("导入词典", "Import Lexicon"), async () => { var text = await ImportLexicalTextAsync(); if (text is not null) chinese.Text = text; }),
            ActionButton(L("导出词典", "Export Lexicon"), () => ExportLexicalTextAsync("FluentCorpusAnalysis-Chinese-dictionary", chinese.Text))));
        panel.Children.Add(SettingsSection("Tokenization", null, Labeled("Token Regex", tokenPattern), punctuation,
            new Expander { Header = "Chinese Segmentation Lexicon", Content = dictionaryEditor, HorizontalAlignment = HorizontalAlignment.Stretch }));

        var allowMode = new ComboBox { ItemsSource = Enum.GetValues<WordListCombination>(), SelectedItem = _lexicalPreferences.AllowlistMode, Width = 150 };
        var lists = new ComboBox { Width = 240, PlaceholderText = L("选择词表", "Select a word list") };
        var listName = new TextBox { Width = 230, PlaceholderText = L("词表名称", "Word list name") };
        var listType = new ComboBox { ItemsSource = new[] { "Stopword List", "Allowlist" }, SelectedIndex = 0, Width = 130 };
        var listEnabled = new CheckBox { Content = L("启用", "Enable"), IsChecked = true };
        var words = new TextBox { AcceptsReturn = true, Height = 160, TextWrapping = TextWrapping.Wrap, PlaceholderText = L("每行一个当前聚合项", "One item per line, using the current Lexical Grouping") };
        var workingLists = _lexicalPreferences.WordLists.Select(l => new NamedAnalysisWordList { Name = l.Name, Allow = l.Allow, Enabled = l.Enabled, Words = l.Words.ToArray() }).ToList();
        string? currentName = null;
        void RefreshLists(string? selected = null)
        {
            lists.ItemsSource = workingLists.Select(l => l.Name).Order(StringComparer.Ordinal).ToArray();
            lists.SelectedItem = selected;
        }
        lists.SelectionChanged += (_, _) =>
        {
            currentName = lists.SelectedItem as string;
            var item = workingLists.FirstOrDefault(l => l.Name == currentName);
            if (item is null) return;
            listName.Text = item.Name; listType.SelectedIndex = item.Allow ? 1 : 0; listEnabled.IsChecked = item.Enabled; words.Text = string.Join('\n', item.Words);
        };
        RefreshLists();
        var listEditor = new StackPanel { Spacing = 10 };
        listEditor.Children.Add(Horizontal(lists, ActionButton(L("新建", "New"), () => { currentName = null; lists.SelectedItem = null; listName.Text = ""; words.Text = ""; listEnabled.IsChecked = true; return Task.CompletedTask; })));
        listEditor.Children.Add(Horizontal(listName, listType, listEnabled)); listEditor.Children.Add(words);
        listEditor.Children.Add(Horizontal(ActionButton(L("保存词表", "Save Word List"), () =>
        {
            var name = listName.Text.Trim(); if (name.Length is < 1 or > 100) throw new InvalidOperationException(L("词表名称应为 1–100 个字符。", "Word list names must contain 1–100 characters."));
            if (workingLists.Any(l => l.Name == name && l.Name != currentName)) throw new InvalidOperationException(L("同名词表已存在。", "A word list with this name already exists."));
            workingLists.RemoveAll(l => l.Name == currentName);
            workingLists.Add(new() { Name = name, Allow = listType.SelectedIndex == 1, Enabled = listEnabled.IsChecked == true, Words = ParseAnalysisWordLines(words.Text) });
            RefreshLists(name); return Task.CompletedTask;
        }), ActionButton(L("移除词表", "Remove Word List"), () => { workingLists.RemoveAll(l => l.Name == currentName); currentName = null; RefreshLists(); words.Text = ""; listName.Text = ""; return Task.CompletedTask; }),
            ActionButton(L("导入词表", "Import Word List"), async () => { var text = await ImportLexicalTextAsync(); if (text is not null) words.Text = text; }),
            ActionButton(L("导出词表", "Export Word List"), () => ExportLexicalTextAsync("FluentCorpusAnalysis-wordlist", words.Text))));
        panel.Children.Add(SettingsSection("Word List Filtering", L("停用词表取并集；允许词表 Any 取并集，All 取交集。停用词开关控制停用表，已启用允许表始终生效。", "Stopword Lists use their union. Allowlists use their union for Any and intersection for All. The Stopwords switch controls Stopword Lists; enabled Allowlists always apply."),
            SettingsRow("Allowlist Combination", null, allowMode), listEditor));

        panel.Children.Add(ActionButton(L("应用分词与词表", "Apply Tokenization and Word Lists"), () =>
        {
            var candidate = new LexicalPreferences
            {
                Grouping = (LexicalGrouping)grouping.SelectedItem, ReadPosTags = tags.IsChecked == true, PosDelimiter = delimiter.Text,
                Headwords = ParseHeadwordMap(map.Text), TokenPattern = tokenPattern.Text, ChineseWords = ParseAnalysisWordLines(chinese.Text),
                ExcludePunctuation = punctuation.IsChecked == true, AllowlistMode = (WordListCombination)allowMode.SelectedItem, WordLists = workingLists.ToList()
            };
            SaveLexicalPreferences(candidate); Notify(L("分词与词表已应用。", "Tokenization and word lists applied.")); return Task.CompletedTask;
        }, true));
        return panel;
    }
}
