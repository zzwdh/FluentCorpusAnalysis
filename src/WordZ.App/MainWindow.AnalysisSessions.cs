using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WordZ.Core.Analysis;
using System.Security.Cryptography;
using System.Text;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private sealed record AnalysisParameters(string Target, string Reference, string Query, int Mode,
        bool WholeWord, bool CaseSensitive, bool Lemmatize, bool UseStopwords,
        double Normalization, double SttrSize, double N, double Left, double Right, string SelectionFingerprint, string StopwordFingerprint,
        ResearchParameters Research, AdvancedQueryState Advanced, string LexicalFingerprint);

    private sealed class AnalysisSession
    {
        public AnalysisParameters Parameters = null!;
        public AnalysisParameters? CompletedParameters;
        public CalculationResult? Result;
        public IReadOnlyList<TextDocument> Documents = [];
        public TokenizationOptions Tokenization = new();
        public ResultViewState? View;
        public KwicWorkflowState? Workflow;
        public long Revision, Stamp;
        public string Status = "";
    }

    private readonly Dictionary<string, AnalysisSession> _analysisSessions = new();
    private CalculationResult? _lastCompletedCalculation;
    private AnalysisParameters? _lastCompletedParameters;
    private TextBlock _analysisScopeCaption = null!, _analysisChangedHint = null!;
    private string _lastAnalysisStatus = "";
    private long _catalogRevision, _analysisResultsRevision, _sessionStamp;
    private bool _restoringAnalysis;
    private string[]? _fingerprintWords;
    private string _stopwordFingerprint = "";

    private static bool IsAnalysisRoute(string route) => route is "frequency" or "kwic" or "plot" or "compare" or "keyword" or "ngram" or "cluster" or "collocate";

    private AnalysisParameters CaptureAnalysisParameters() => new(
        (_targetScope.SelectedItem as ScopeChoice)?.Key ?? "all", (_referenceScope.SelectedItem as ScopeChoice)?.Key ?? "all",
        _query.Text, _searchMode.SelectedIndex, _wholeWord.IsChecked == true, _caseSensitive.IsChecked == true,
        _lemmatize.IsChecked == true, _useStopwords.IsChecked == true, (double)(_normalization.SelectedItem ?? 10000d),
        _sttrSegment.Value, _n.Value, _leftWindow.Value, _rightWindow.Value,
        ((_targetScope.SelectedItem as ScopeChoice)?.Key == "selected" || (_referenceScope.SelectedItem as ScopeChoice)?.Key == "selected") ? string.Join(',', _selectedDocuments.Order()) : "",
        _useStopwords.IsChecked == true ? GetStopwordFingerprint() : "", CaptureResearchParameters(), CaptureAdvancedQueryState(),
        TextAnalysisService.TokenizationFingerprint(CreateConfiguredTokenizationOptions(_caseSensitive.IsChecked == true, _lemmatize.IsChecked == true, _useStopwords.IsChecked == true)));

    private string GetStopwordFingerprint()
    {
        if (!ReferenceEquals(_fingerprintWords, _analysisPreferences.Stopwords))
        {
            _fingerprintWords = _analysisPreferences.Stopwords;
            _stopwordFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', _fingerprintWords.Order(StringComparer.Ordinal)))));
        }
        return _stopwordFingerprint;
    }

    private void CaptureAnalysisSession()
    {
        if (!IsAnalysisRoute(_route) || _targetScope is null || _query is null) return;
        var session = new AnalysisSession
        {
            Parameters = CaptureAnalysisParameters(), CompletedParameters = _lastCompletedParameters,
            Result = _analysisResultsRevision == _catalogRevision ? _lastCompletedCalculation : null,
            Documents = _lastAnalysisDocuments, Tokenization = _lastTokenization,
            View = _lastCompletedCalculation?.Plots is null && _allRows.Count > 0 ? CaptureResultViewState() : null,
            Workflow = _route == "kwic" ? CaptureKwicWorkflowState() : null,
            Revision = _analysisResultsRevision, Stamp = ++_sessionStamp, Status = _lastAnalysisStatus
        };
        _analysisSessions[_route] = session;
        if (session.Result is null) { session.Documents = []; session.View = null; session.Workflow = null; }
        // Keep parameters for all tools, but bound retained text/result snapshots.
        var retained = _analysisSessions.Values.Where(s => s.Result is not null).OrderByDescending(s => s.Stamp).ToArray();
        var budget = new ResultRetentionBudget();
        for (var i = 0; i < retained.Length; i++)
        {
            if (!budget.TryRetain(retained[i]))
            { retained[i].Result = null; retained[i].Documents = []; retained[i].View = null; retained[i].Workflow = null; }
        }
    }

    // Memory-resident text and disk-backed versions have separate budgets. Reading a
    // session's size must never load document bodies on the dispatcher thread.
    private sealed class ResultRetentionBudget
    {
        private int _count;
        private long _memoryCharacters, _diskCharacters;

        public bool TryRetain(AnalysisSession session)
        {
            if (_count >= 4 || session.Result?.Rows is { Count: > 100000 } and not IImmutableResultRows) return false;
            if (session.Documents is WordZ.Core.Storage.FileCorpusSnapshot snapshot)
            {
                long size = snapshot.CharacterCount;
                if (size > (1L << 30) - _diskCharacters) return false;
                _diskCharacters += size;
            }
            else
            {
                long size = session.Documents.Sum(d => (long)d.Text.Length);
                if (size > (64L << 20) - _memoryCharacters) return false;
                _memoryCharacters += size;
            }
            _count++;
            return true;
        }
    }

    private void RestoreAnalysisSession(string route)
    {
        _lastCompletedCalculation = null; _lastCompletedParameters = null; _lastAnalysisStatus = "";
        _corpusOverview = null;
        if (!_analysisSessions.TryGetValue(route, out var session)) return;
        _restoringAnalysis = true;
        try
        {
            var p = session.Parameters;
            if (route == "kwic") RestoreKwicWorkflowState(session.Revision == _catalogRevision ? session.Workflow : null);
            void Select(ComboBox box, string key)
            {
                box.SelectedItem = ((IEnumerable<ScopeChoice>)box.ItemsSource).FirstOrDefault(s => s.Key == key) ?? ((IEnumerable<ScopeChoice>)box.ItemsSource).First();
            }
            Select(_targetScope, p.Target); Select(_referenceScope, p.Reference);
            _query.Text = p.Query; _searchMode.SelectedIndex = p.Mode;
            _wholeWord.IsChecked = p.WholeWord; _caseSensitive.IsChecked = p.CaseSensitive;
            _lemmatize.IsChecked = p.Lemmatize; _useStopwords.IsChecked = p.UseStopwords;
            _normalization.SelectedItem = p.Normalization; _sttrSegment.Value = p.SttrSize;
            _n.Value = p.N; _leftWindow.Value = p.Left; _rightWindow.Value = p.Right;
            RestoreResearchParameters(p.Research);
            RestoreAdvancedQueryState(p.Advanced);
            var current = CaptureAnalysisParameters();
            if (session.Result is null || session.Revision != _catalogRevision || session.CompletedParameters?.SelectionFingerprint != current.SelectionFingerprint || session.CompletedParameters?.StopwordFingerprint != current.StopwordFingerprint || session.CompletedParameters?.LexicalFingerprint != current.LexicalFingerprint)
            {
                if (session.CompletedParameters is not null)
                { _analysisChangedHint.Text = L("语料或停用词已更新，请重新分析。", "The corpus or Stopwords changed. Run the analysis again."); _analysisChangedHint.Visibility = Visibility.Visible; }
                return;
            }
            _lastCompletedCalculation = session.Result; _lastCompletedParameters = session.CompletedParameters;
            _lastAnalysisDocuments = session.Documents; _lastTokenization = session.Tokenization;
            _corpusOverview = session.Result.Overview; _analysisResultsRevision = session.Revision;
            _lastAnalysisStatus = session.Status;
            if (session.Result.Plots is not null) ShowPlotResults(session.Result.Plots);
            else
            {
                ShowTableResults(session.Result.Columns, session.Result.Rows);
                if (session.View is not null) RestoreResultViewState(session.View);
            }
            _status.Text = session.Status;
            _analysisChangedHint.Visibility = p == session.CompletedParameters ? Visibility.Collapsed : Visibility.Visible;
        }
        finally { _restoringAnalysis = false; }
    }

    private void InvalidateAnalysisSessions()
    {
        _catalogRevision++;
        _diskAnalysisSources = null;
        _smallAnalysisSources = null;
        foreach (var session in _analysisSessions.Values) { session.Result = null; session.Documents = []; session.View = null; session.Workflow = null; }
        ClearKwicWorkflowState();
        if (IsAnalysisRoute(_route) && _lastCompletedCalculation is not null && _analysisChangedHint is not null)
        {
            _analysisChangedHint.Text = L("语料已更新，重新分析以刷新结果。", "The corpus changed. Run the analysis again to refresh the results.");
            _analysisChangedHint.Visibility = Visibility.Visible;
        }
    }

    private void ConnectAnalysisParameterEvents()
    {
        void Changed()
        {
            if (_restoringAnalysis) return;
            ScheduleWorkspaceSave();
            UpdateAnalysisScopeCaption();
            if (_lastCompletedCalculation is null) return;
            _analysisChangedHint.Text = L("参数已更改，重新分析以更新结果。", "Parameters changed. Run the analysis again to update the results.");
            _analysisChangedHint.Visibility = CaptureAnalysisParameters() == _lastCompletedParameters && _analysisResultsRevision == _catalogRevision ? Visibility.Collapsed : Visibility.Visible;
        }
        _targetScope.SelectionChanged += (_, _) => Changed();
        _referenceScope.SelectionChanged += (_, _) => Changed();
        _searchMode.SelectionChanged += (_, _) => Changed();
        _normalization.SelectionChanged += (_, _) => Changed();
        Windows.Foundation.TypedEventHandler<AutoSuggestBox, AutoSuggestBoxTextChangedEventArgs> parameterChanged = (_, _) => Changed();
        RetainQueryTextHandler(_query, parameterChanged);
        foreach (var input in new[] { _wholeWord, _caseSensitive, _lemmatize, _useStopwords })
        { input.Checked += (_, _) => Changed(); input.Unchecked += (_, _) => Changed(); }
        foreach (var input in new[] { _sttrSegment, _n, _leftWindow, _rightWindow }) input.ValueChanged += (_, _) => Changed();
        foreach (var input in ResearchControls.OfType<NumberBox>()) input.ValueChanged += (_, _) => Changed();
        foreach (var input in ResearchControls.OfType<ComboBox>()) input.SelectionChanged += (_, _) => Changed();
        foreach (var input in ResearchControls.OfType<TextBox>()) input.TextChanged += (_, _) => Changed();
        _bonferroni.Checked += (_, _) => Changed(); _bonferroni.Unchecked += (_, _) => Changed();
        SetAdvancedQueryChangeHandler(Changed);
    }

    private void UpdateAnalysisScopeCaption()
    {
        if (_analysisScopeCaption is null || _targetScope.SelectedItem is not ScopeChoice scope) return;
        var count = scope.Key switch
        {
            "all" => _documents.Count,
            "selected" => _selectedDocuments.Count,
            "linked:kwic" => _linkedKwicDocuments?.Count ?? 0,
            var key when key.StartsWith("meta:") && long.TryParse(key[5..], out var metadataId) => _metadataSubcorpora.FirstOrDefault(s => s.Id == metadataId)?.DocumentCount ?? 0,
            var key when key.StartsWith("set:") && long.TryParse(key[4..], out var id) => _sets.FirstOrDefault(s => s.Id == id)?.DocumentCount ?? 0,
            _ => -1
        };
        _analysisScopeCaption.Text = count >= 0 ? L("{0:N0} 篇文本", "{0:N0} documents", count) : L("按所选文件夹分析", "Analyze the selected folder");
    }

    private void SetAnalysisInputsEnabled(bool enabled)
    {
        foreach (var control in new Control[] { _targetScope, _referenceScope, _query, _searchMode, _wholeWord, _caseSensitive, _lemmatize, _useStopwords, _normalization, _sttrSegment, _n, _leftWindow, _rightWindow }) control.IsEnabled = enabled;
        foreach (var control in ResearchControls) control.IsEnabled = enabled;
        SetAdvancedQueryInputsEnabled(enabled);
    }
}
