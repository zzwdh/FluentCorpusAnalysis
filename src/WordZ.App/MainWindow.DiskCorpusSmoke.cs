using Microsoft.UI.Xaml.Controls;
using WordZ.Core.Storage;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunDiskCorpusSmokeAsync(List<object> checks)
    {
        var previousProfile = _lexicalPreferences;
        var selected = _selectedDocuments.ToArray();
        var created = new List<long>();
        try
        {
            SaveLexicalPreferences(new());
            string text = string.Join(' ', Enumerable.Range(0, 405).Select(i => $"term{i:D3} fox."));
            var hits = await _repository.ImportDocumentAsync("disk-smoke-hits.txt", text);
            created.Add(hits.Id);
            var padding = await _repository.ImportDocumentAsync("disk-smoke-pad.txt", new string(' ', 8 * 1024 * 1024) + "pad");
            created.Add(padding.Id);
            await RefreshCatalogAsync();
            _selectedDocuments.Clear();
            _selectedDocuments.UnionWith(created);
            await NavigateAsync("frequency");
            _targetScope.SelectedItem = ((IEnumerable<ScopeChoice>)_targetScope.ItemsSource).First(x => x.Key == "selected");
            _minFrequency.Value = 1;
            _minRange.Value = 1;
            _useStopwords.IsChecked = false;
            _lemmatize.IsChecked = false;
            await RunAnalysisAsync();
            if (_allRows is not IFrequencyResultRows || _allRows.Count != 407 || _lastAnalysisDocuments is not FileCorpusSnapshot)
                throw new InvalidOperationException("Desktop selection did not reach the disk frequency table.");
            var fox = _allRows[0];
            CaptureAnalysisSession();
            if (!ReferenceEquals(_analysisSessions["frequency"].Result, _lastCompletedCalculation))
                throw new InvalidOperationException("Saving the workspace dropped a disk-backed result.");
            _rowFilter.Text = "term";
            _sortColumn = 1;
            _sortDescending = true;
            RefreshResultTable();
            ChangeResultPage(1);
            if (_visibleRows.Count != 405 || _resultList.Items[0] is not ListViewItem { Tag: ResultRow row } ||
                (string?)row.Values[1] != "term204" || (long?)fox.Values[2] != 405L)
                throw new InvalidOperationException("Desktop disk frequency sort, filter or paging changed a row.");
            await ShowLinkedKwicAsync(fox);
            if (_allRows is not ConcordanceRows || _allRows.Count != 405)
                throw new InvalidOperationException("Disk frequency linkage did not recover all KWIC occurrences.");
            var occurrence = _allRows[^1];
            await _repository.DeleteDocumentAsync(hits.Id);
            await LocateRowAsync(occurrence);
            if (_route != "locator" || _locatorDocument?.Text != text ||
                text.Substring(occurrence.Start, occurrence.Length) != "fox")
                throw new InvalidOperationException("The reader lost the captured KWIC source after deletion.");
            checks.Add(new { route = "disk_corpus_frequency_page_and_kwic_reader", success = true, terms = 407, hits = 405 });
        }
        finally
        {
            foreach (var id in created) await _repository.DeleteDocumentAsync(id);
            SaveLexicalPreferences(previousProfile);
            _selectedDocuments.Clear();
            _selectedDocuments.UnionWith(selected);
            await RefreshCatalogAsync();
        }
    }
}
