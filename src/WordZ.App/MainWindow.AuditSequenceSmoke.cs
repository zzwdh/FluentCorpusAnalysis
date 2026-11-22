using WordZ.Core.Analysis;
using System.Text.Json.Nodes;

namespace WordZ.App;

public sealed partial class MainWindow
{
    private async Task RunAuditSequenceSmokeAsync(List<object> checks)
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
        var ids = new List<long>();
        var workspaceBytes = File.Exists(WorkspacePath) ? await File.ReadAllBytesAsync(WorkspacePath) : null;
        var priorReady = _workspaceReady;
        var priorTimer = _workspaceTimer;
        var priorTimerEnabled = priorTimer?.IsEnabled == true;
        var priorDebounce = _workspaceSaveDebounce;
        var priorDebounceEnabled = priorDebounce?.IsEnabled == true;
        priorTimer?.Stop(); priorDebounce?.Stop();
        try
        {
            var first = await _repository.ImportDocumentAsync("audit-sequence-a.txt", "a b c"); ids.Add(first.Id);
            var second = await _repository.ImportDocumentAsync("audit-sequence-b.txt", "a\tb c"); ids.Add(second.Id);
            var star = await _repository.ImportDocumentAsync("audit-sequence-star.txt", "a * b. a c b."); ids.Add(star.Id);
            await RefreshCatalogAsync();
            var sources = new[] { new TextDocument(first.Id.ToString(), first.Name, "a b c"), new TextDocument(second.Id.ToString(), second.Name, "a\tb c") };
            var options = new TokenizationOptions { TokenPattern = "a b|b c|[a-z]", UsePersistentIndex = false };
            var sequences = _engine.ResearchSequences(sources, 2, options: options);
            Require(sequences.Rows.Count == 2 && sequences.Rows.All(row => row.Frequency == 1), "Custom-token sequences were merged.");
            var sequence = sequences.Rows.Single(row => row.PatternTokens[0] == "a b");
            var lookup = new ResearchConcordanceQuery(new SearchOptions(""), sequence.PatternTokens) { OpenSlotPositions = Array.Empty<int>() };
            await NavigateAsync("frequency");
            _lastTokenization = options; _lastAnalysisDocuments = sources;
            await ShowLinkedKwicAsync(new ResultRow(new object?[] { sequence.Pattern }, Lookup: lookup, Sources: sources));
            Require(_allRows.Count == 1 && _allRows[0].DocumentId == first.Id.ToString() && _query.Text == TokenSequence.Display(sequence.PatternTokens),
                "The linked KWIC query lost a custom token boundary.");
            await LocateRowAsync(_allRows[0]);
            Require(_locatorLookup?.SequenceTokens?.SequenceEqual(new[] { "a b", "c" }) == true && _locatorMatches.Count == 1,
                "The source reader lost the structured query.");

            _workspaceReady = true;
            SaveWorkspaceSafely();
            var saved = WorkspaceStateStore.Load<SavedWorkspace>(WorkspacePath);
            Require(saved?.Reader?.Lookup?.SequenceTokens?.SequenceEqual(new[] { "a b", "c" }) == true,
                "The workspace did not store the reader's token boundaries.");
            await NavigateAsync("library");
            _locatorOptions = new(); _locatorLookup = null;
            await RestoreWorkspaceAfterLaunchAsync(verification: true);
            Require(_route == "locator" && _locatorMatches.Count == 1 && _locatorOptions.TokenPattern == options.TokenPattern &&
                _locatorLookup?.SequenceTokens?.SequenceEqual(new[] { "a b", "c" }) == true,
                "Reloading the workspace changed the reader's query or token rules.");
            checks.Add(new { route = "audit_sequence_boundaries_kwic_reader_workspace", success = true });

            // Read the actual six-field legacy JSON, with both new properties absent.
            var legacyReader = new SavedReader(first.Id, 0, "a", (int)SearchMode.Literal, false, false);
            var legacy = saved! with { Route = "locator", Reader = legacyReader };
            WorkspaceStateStore.Save(WorkspacePath, legacy);
            var legacyJson = JsonNode.Parse(await File.ReadAllTextAsync(WorkspacePath))!;
            var legacyNode = legacyJson["State"]!["Reader"]!.AsObject();
            legacyNode.Remove("Lookup"); legacyNode.Remove("Rules");
            await File.WriteAllTextAsync(WorkspacePath, legacyJson.ToJsonString());
            await RestoreWorkspaceAfterLaunchAsync(verification: true);
            Require(_locatorDocument?.Id == first.Id.ToString() && _locatorQuery?.Text == "a" && _locatorMatches.Count == 1,
                "The six-field legacy reader workspace did not restore.");

            var invalidRules = SavedReaderRules.Capture(options with { TokenPattern = "[" });
            WorkspaceStateStore.Save(WorkspacePath, saved! with { Reader = saved.Reader! with { Rules = invalidRules } });
            await RestoreWorkspaceAfterLaunchAsync(verification: true);
            Require(_locatorDocument?.Id == first.Id.ToString() && _locatorLookup is null && _locatorOptions.TokenPattern is null &&
                _locatorText?.Blocks.Count > 0, "Invalid saved token rules blocked source restoration.");

            var collectionRules = options with
            {
                Stopwords = new HashSet<string>(new[] { "unused" }, StringComparer.Ordinal),
                HeadwordMap = new Dictionary<string, string>(StringComparer.Ordinal) { ["forms"] = "form" },
                CustomChineseWords = new[] { "词典条目" },
                StopwordLists = new IReadOnlySet<string>[] { new HashSet<string>(new[] { "stop-one" }), new HashSet<string>(new[] { "stop-two" }) },
                AllowwordLists = new IReadOnlySet<string>[] { new HashSet<string>(new[] { "a b", "c" }) }
            };
            WorkspaceStateStore.Save(WorkspacePath, saved! with { Reader = saved.Reader! with { Rules = SavedReaderRules.Capture(collectionRules) } });
            var roundtrip = WorkspaceStateStore.Load<SavedWorkspace>(WorkspacePath)!.Reader!.Rules!.Restore();
            Require(roundtrip.Stopwords!.SetEquals(collectionRules.Stopwords!) && roundtrip.HeadwordMap!["forms"] == "form" &&
                roundtrip.CustomChineseWords!.SequenceEqual(collectionRules.CustomChineseWords!) && roundtrip.StopwordLists!.Count == 2 &&
                roundtrip.StopwordLists[1].SetEquals(collectionRules.StopwordLists![1]) &&
                roundtrip.AllowwordLists![0].SetEquals(collectionRules.AllowwordLists![0]), "Saved reader collection rules changed during JSON roundtrip.");
            checks.Add(new { route = "audit_reader_restore_legacy_and_invalid_rule_fallback", success = true });

            var timeoutText = new string('a', 80_000) + "!";
            var timeoutDocument = await _repository.ImportDocumentAsync("audit-reader-timeout.txt", timeoutText); ids.Add(timeoutDocument.Id);
            await RefreshCatalogAsync();
            var timeoutRules = SavedReaderRules.Capture(new TokenizationOptions
                { TokenPattern = "^(a+)+$", TokenPatternTimeoutMilliseconds = 1, UsePersistentIndex = false });
            var timeoutReader = new SavedReader(timeoutDocument.Id, 0, "a", 0, false, false,
                new ResearchConcordanceQuery(new SearchOptions("a", WholeWord: false)), timeoutRules);
            WorkspaceStateStore.Save(WorkspacePath, saved! with { Reader = timeoutReader });
            await RestoreWorkspaceAfterLaunchAsync(verification: true);
            Require(_locatorDocument?.Id == timeoutDocument.Id.ToString() && _locatorLookup is null && _locatorOptions.TokenPattern is null &&
                _locatorText?.Blocks.Count > 0, "A timed-out saved rule blocked source restoration.");
            checks.Add(new { route = "audit_reader_restore_regex_timeout_fallback", success = true });

            _locatorOptions = AnalysisOptionsSnapshot.Tokenization(new TokenizationOptions
                { HeadwordMap = new Dictionary<string, string> { ["large"] = new string('x', 5 * 1024 * 1024) } });
            _locatorLookup = timeoutReader.Lookup;
            SaveWorkspaceSafely();
            var bounded = WorkspaceStateStore.Load<SavedWorkspace>(WorkspacePath);
            Require(bounded?.Reader?.DocumentId == timeoutDocument.Id && bounded.Reader.Rules is null &&
                bounded.Reader.Lookup is null && bounded.Reader.Query == "" && new FileInfo(WorkspacePath).Length < 4 * 1024 * 1024,
                "Large reader rules blocked workspace saving or retained a query with different rules.");
            checks.Add(new { route = "audit_reader_oversized_rules_preserve_source_workspace", success = true });

            var starSources = new[] { new TextDocument(star.Id.ToString(), star.Name, "a * b. a c b.") };
            options = new TokenizationOptions { TokenPattern = "[a-z]+|\\*", ExcludePunctuation = false, UsePersistentIndex = false };
            await NavigateAsync("frequency");
            _lastTokenization = options; _lastAnalysisDocuments = starSources;
            var literal = new ResearchConcordanceQuery(new SearchOptions(""), new[] { "a", "*", "b" }) { OpenSlotPositions = Array.Empty<int>() };
            await ShowLinkedKwicAsync(new ResultRow(new object?[] { "a * b" }, Lookup: literal, Sources: starSources));
            Require(_allRows.Count == 1 && _allRows[0].Lookup?.OpenSlotPositions?.Count == 0,
                "A literal star became an open slot in the linked view.");
            await NavigateAsync("frequency");
            _lastTokenization = options; _lastAnalysisDocuments = starSources;
            var open = literal with { OpenSlotPositions = new[] { 1 } };
            await ShowLinkedKwicAsync(new ResultRow(new object?[] { "a * b" }, Lookup: open, Sources: starSources));
            Require(_allRows.Count == 2 && _allRows.All(row => row.Lookup?.OpenSlotPositions?.SequenceEqual(new[] { 1 }) == true),
                "An open slot became a literal star in the linked view.");
            checks.Add(new { route = "audit_literal_star_and_open_slot_linkage", success = true });
        }
        finally
        {
            _workspaceReady = false;
            _workspaceTimer?.Stop();
            _workspaceSaveDebounce?.Stop();
            foreach (var id in ids) await _repository.DeleteDocumentAsync(id);
            await RefreshCatalogAsync();
            await NavigateAsync("library");
            _workspaceSaveDebounce?.Stop();
            if (workspaceBytes is null) File.Delete(WorkspacePath);
            else await File.WriteAllBytesAsync(WorkspacePath, workspaceBytes);
            _lastWorkspaceJson = null;
            _workspaceTimer = priorTimer; _workspaceSaveDebounce = priorDebounce;
            _workspaceReady = priorReady;
            if (priorTimerEnabled) priorTimer?.Start();
            if (priorDebounceEnabled) priorDebounce?.Start();
        }
    }
}
