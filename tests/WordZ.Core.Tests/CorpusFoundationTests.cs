using Microsoft.Data.Sqlite;
using WordZ.Core.Analysis;
using WordZ.Core.IO;
using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class CorpusFoundationTests
{
    [Theory]
    [InlineData("Word,Freq\nfox,2\ncat,3", false)]
    [InlineData("Rank\tFreq\tRange\tWord\n1\t3\t2\tcat\n2\t2\t1\tfox", true)]
    [InlineData("1 fox 2\n2 cat 3", false)]
    [InlineData("1 3 2 cat\n2 2 1 fox", true)]
    public void ReferenceImportRecognizesCountsInsteadOfCorpusProse(string source, bool range)
    {
        var parsed = ReferenceFrequencyImporter.Parse(source, 100, 5);
        Assert.Equal(100, parsed.Population); Assert.Equal(range, parsed.HasDocumentRanges);
        Assert.Equal(5, parsed.Rows.Sum(row => row.Frequency));
        Assert.Equal(2, parsed.Rows.Single(row => row.Item == "fox").Frequency);
    }

    [Theory]
    [InlineData("word,freq\nfox,2\nfox,3")]
    [InlineData("word,freq\nfox,-1")]
    [InlineData("word,freq\nfox,101")]
    [InlineData("word,freq,range\nfox,2,3")]
    [InlineData("word,freq,range\nfox,2,1\ncat,3,")]
    public void ReferenceImportRejectsAmbiguousOrInvalidCounts(string source)
        => Assert.Throws<InvalidDataException>(() => ReferenceFrequencyImporter.Parse(source, 100, 5));

    [Fact]
    public void ReferenceCaseMergeDoesNotInventDocumentUnion()
    {
        var reference = new ReferenceFrequencyProfile(1, "r", 100, 10, true,
            new ReferenceFrequencyEntry[] { new("Fox", 4, 2), new("fox", 3, 2) }, DateTimeOffset.UtcNow);
        var folded = reference.ToFrequencyList();
        Assert.False(folded.HasDocumentRanges); Assert.Equal(7, Assert.Single(folded.Rows).Frequency);
        Assert.Equal(0, Assert.Single(folded.Rows).DocumentRange);
        Assert.True(reference.ToFrequencyList(true).HasDocumentRanges);
    }

    [Fact]
    public async Task ReferenceMetadataAndDynamicSubcorpusSurviveRestartAndBackupRestore()
    {
        using var temp = new Workspace(); var repository = new CorpusRepository(temp.File("library.db"));
        await repository.InitializeAsync();
        var a = await repository.ImportDocumentAsync("a", "red fox");
        var b = await repository.ImportDocumentAsync("b", "blue fox");
        await repository.SetDocumentMetadataAsync(new[] { a.Id }, new Dictionary<string, string?> { ["Author"] = "Alpha", ["year"] = "2026", ["genre"] = "news" });
        await repository.SetDocumentMetadataAsync(new[] { b.Id }, new Dictionary<string, string?> { ["author"] = "Beta", ["year"] = "unknown", ["genre"] = "book" });
        var filter = new CorpusMetadataFilter(new CorpusMetadataCondition[] { new("author", MetadataOperator.Equals, "alpha"), new("year", MetadataOperator.GreaterOrEqual, "2020") });
        var saved = await repository.SaveMetadataSubcorpusAsync("recent Alpha", filter);
        Assert.Equal(a.Id, Assert.Single(await repository.QueryDocumentsAsync(filter)).Id);
        var reference = await repository.SaveReferenceFrequencyProfileAsync("baseline", ReferenceFrequencyImporter.Parse("fox 5\ncat 3", 100));
        var backup = temp.File("backup.db"); await repository.BackupAsync(backup);
        var reopened = new CorpusRepository(repository.DatabasePath); await reopened.InitializeAsync();
        Assert.Equal(100, (await reopened.LoadReferenceFrequencyProfileAsync(reference.Id))!.Population);
        Assert.Equal(1, (await reopened.LoadMetadataSubcorpusAsync(saved.Id))!.DocumentCount);
        await reopened.SetDocumentMetadataAsync(new[] { b.Id }, new Dictionary<string, string?> { ["author"] = "Alpha", ["year"] = "2025" });
        Assert.Equal(2, (await reopened.LoadMetadataSubcorpusAsync(saved.Id))!.DocumentCount);
        await reopened.RestoreAsync(backup);
        Assert.Equal("Beta", (await reopened.GetDocumentMetadataAsync(b.Id))["author"]);
        Assert.Equal(1, (await reopened.LoadMetadataSubcorpusAsync(saved.Id))!.DocumentCount);
        Assert.Single(await reopened.QueryDocumentsAsync(new(new CorpusMetadataCondition[] { new("year", MetadataOperator.LessOrEqual, "2030") })));
    }

    [Fact]
    public async Task MetadataImportIsAtomicAndValuesCannotBecomeSql()
    {
        using var temp = new Workspace(); var repository = new CorpusRepository(temp.File("db.db")); await repository.InitializeAsync();
        var a = await repository.ImportDocumentAsync("same", "alpha"); await repository.ImportDocumentAsync("same", "beta");
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.ImportMetadataCsvAsync("DocumentName,author\nsame,one"));
        await Assert.ThrowsAnyAsync<Exception>(() => repository.ImportMetadataCsvAsync($"DocumentId,Field,Value\n{a.Id},author,changed\n999999,author,wrong"));
        Assert.Empty(await repository.GetDocumentMetadataAsync(a.Id));
        var attack = "' OR 1=1 --"; await repository.SetDocumentMetadataAsync(new[] { a.Id }, new Dictionary<string, string?> { ["author"] = attack });
        Assert.Equal(a.Id, Assert.Single(await repository.QueryDocumentsAsync(new(new CorpusMetadataCondition[] { new("author", MetadataOperator.Equals, attack) }))).Id);
        Assert.Empty(await repository.QueryDocumentsAsync(new(new CorpusMetadataCondition[] { new("author", MetadataOperator.Equals, "something else") })));
    }

    [Fact]
    public async Task VersionOneLibrariesUpgradeWithoutChangingCorpusText()
    {
        using var temp = new Workspace(); var repository = new CorpusRepository(temp.File("db.db")); await repository.InitializeAsync();
        var doc = await repository.ImportDocumentAsync("original", "原文 😀");
        using (var connection = new SqliteConnection($"Data Source={repository.DatabasePath};Pooling=False"))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE reference_profiles; DROP TABLE document_metadata; DROP TABLE metadata_subcorpora; PRAGMA user_version=1;"; command.ExecuteNonQuery();
        }
        var reopened = new CorpusRepository(repository.DatabasePath); await reopened.InitializeAsync();
        Assert.Equal("原文 😀", (await reopened.LoadDocumentAsync(doc.Id))!.Text);
        await reopened.SetDocumentMetadataAsync(new[] { doc.Id }, new Dictionary<string, string?> { ["genre"] = "test" });
        Assert.Equal("test", (await reopened.GetDocumentMetadataAsync(doc.Id))["genre"]);
    }

    [Fact]
    public void PersistentPositionsSurviveRestartAndRejectChangedTextOrRules()
    {
        using var temp = new Workspace(); var cache = new SqliteAnalysisTokenCache(temp.File("index.db"));
        var engine = new TextAnalysisService(tokenCache: cache); var doc = new TextDocument("1", "source", "red fox red");
        var cold = engine.Search(doc, new("red")); Assert.Equal(2, cold.Count);
        var reopenedCache = new SqliteAnalysisTokenCache(cache.DatabasePath); var warm = new TextAnalysisService(tokenCache: reopenedCache);
        Assert.Equal(cold.ToArray(), warm.Search(doc, new("red")).ToArray()); Assert.True(reopenedCache.GetStatus().Hits > 0);
        Assert.Null(reopenedCache.TryRead(doc with { Text = "blue fox" }, TextAnalysisService.TokenIndexFingerprint()));
        Assert.Null(reopenedCache.TryRead(doc, TextAnalysisService.TokenIndexFingerprint(new(CaseSensitive: true))));
        var fingerprint = TextAnalysisService.TokenIndexFingerprint();
        var hit = Assert.Single(reopenedCache.TrySearchLiteral(doc, fingerprint, "fox", 10)!);
        Assert.Equal(4, hit.Start); Assert.Equal(1, hit.TokenIndex);
        Assert.Throws<InvalidOperationException>(() => reopenedCache.TrySearchLiteral(doc, fingerprint, "red", 1));
        reopenedCache.RemoveDocuments(new[] { "1" }); Assert.Equal(0, reopenedCache.GetStatus().Documents);
    }

    [Fact]
    public void CorpusAnalysisRebuildsIndexesWrittenBeforeTheTitlePeriodFix()
    {
        const string legacyDefaultFingerprint = "AC263503004F625A2039ABC30DC7D9784CB4EDFB740353B5A4984CE981823009";
        using var temp = new Workspace();
        var document = new TextDocument("1", "source", "Mr.Jin");
        var oldCache = new SqliteAnalysisTokenCache(temp.File("index.db"));
        oldCache.Write(document, legacyDefaultFingerprint,
            [new("Mr", "mr", 0, 2, 0), new("Jin", "jin", 3, 3, 1)]);

        var cache = new SqliteAnalysisTokenCache(oldCache.DatabasePath);
        var engine = new TextAnalysisService(tokenCache: cache);
        Assert.Equal(1, engine.AnalyzeCorpus([document]).Overview.SentenceCount);
        cache.ClearMemoryCache();
        var rebuilt = cache.TryRead(document, TextAnalysisService.TokenIndexFingerprint());
        Assert.NotNull(rebuilt);
        Assert.Equal(new[] { 0, 0 }, rebuilt.Select(token => token.SentenceIndex));
    }

    [Theory]
    [InlineData("red,fox and red,fox", "red,fox")]
    [InlineData("café cafe\u0301 café", "cafe\u0301")]
    [InlineData("语言研究需要语料库。语言研究支持发展。", "语言研究")]
    [InlineData("s ſ S", "s")]
    public void WarmAndColdSearchRemainIdenticalForMultiTokenAndUnicodeQueries(string text, string query)
    {
        using var temp = new Workspace(); var engine = new TextAnalysisService(tokenCache: new SqliteAnalysisTokenCache(temp.File("index.db")));
        var document = new TextDocument("1", "source", text); var expected = new TextAnalysisService().Search(document, new(query));
        engine.Tokenize(document); var actual = engine.Search(document, new(query));
        Assert.Equal(expected.ToArray(), actual.ToArray());
    }

    [Fact]
    public void CustomTokenRulesKeepCrossTokenLiteralMatchesIdenticalAfterIndexing()
    {
        using var temp = new Workspace();
        var engine = new TextAnalysisService(tokenCache: new SqliteAnalysisTokenCache(temp.File("index.db")));
        var document = new TextDocument("1", "source", "x red");
        var options = new TokenizationOptions { TokenPattern = @"^red$|[a-z]" };
        var query = new SearchOptions("red");
        var expected = Assert.Single(new TextAnalysisService().Search(document, query, options));
        Assert.Equal(3, expected.TokenLength);
        engine.Tokenize(document, options);
        Assert.Equal(expected, Assert.Single(engine.Search(document, query, options)));
    }

    [Fact]
    public void VirtualQueriesDoNotPolluteCorpusIndexes()
    {
        using var temp = new Workspace(); var cache = new SqliteAnalysisTokenCache(temp.File("index.db")); var engine = new TextAnalysisService(tokenCache: cache);
        engine.Tokenize(new("query", "query", "cats"), new() { UsePersistentIndex = false });
        engine.Search(new("1", "source", "cats run"), new("cat"), new(LemmatizeEnglish: true));
        Assert.Equal(1, cache.GetStatus().Documents);
    }

    [Fact]
    public void DamagedDerivedIndexIsQuarantinedAndCanBeRebuilt()
    {
        using var temp = new Workspace(); var path = temp.File("index.db"); System.IO.File.WriteAllText(path, "damaged SQLite file");
        var cache = new SqliteAnalysisTokenCache(path); Assert.NotNull(cache.RecoveryPath); Assert.True(System.IO.File.Exists(cache.RecoveryPath));
        var engine = new TextAnalysisService(tokenCache: cache); engine.Tokenize(new("1", "source", "fox")); engine.Tokenize(new("2", "source", "cat"));
        cache.PruneDocuments(new HashSet<string> { "2" }); Assert.Equal(1, cache.GetStatus().Documents);
        Assert.Single(engine.Search(new("2", "source", "cat"), new("cat")));
    }

    [Fact]
    public void CachedTaggedTokensPreserveHeadwordsPosAndAnnotationOffsets()
    {
        using var temp = new Workspace(); var cache = new SqliteAnalysisTokenCache(temp.File("index.db"));
        var options = new TokenizationOptions { ReadPosTags = true, Grouping = LexicalGrouping.HeadwordPos, HeadwordMap = new Dictionary<string, string> { ["runs"] = "run" } };
        var document = new TextDocument("1", "tagged", "runs/VB dog/NN"); var first = new TextAnalysisService(tokenCache: cache).Tokenize(document, options);
        var reopened = new TextAnalysisService(tokenCache: new SqliteAnalysisTokenCache(cache.DatabasePath));
        Assert.Equal(first.ToArray(), reopened.Tokenize(document, options).ToArray());
        Assert.Equal("run/vb", first[0].Normalized); Assert.Equal("VB", first[0].Pos); Assert.Equal(7, first[0].AnnotationEnd);
    }

    [Fact]
    public void CancelledPostingWriteRollsBackToThePreviousValidDocument()
    {
        using var temp = new Workspace(); var cache = new SqliteAnalysisTokenCache(temp.File("index.db")); var document = new TextDocument("1", "source", "one two three four");
        var tokens = new TextAnalysisService().Tokenize(document); cache.Write(document, "original", tokens);
        using var cancellation = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => cache.Write(document, "replacement", new CancellingTokens(tokens, cancellation), cancellation.Token));
        Assert.Equal(tokens.ToArray(), cache.TryRead(document, "original")!.ToArray()); Assert.Null(cache.TryRead(document, "replacement"));
    }

    [Theory]
    [InlineData(AnalysisBackend.Managed)]
    [InlineData(AnalysisBackend.Auto)]
    [InlineData(AnalysisBackend.Rust)]
    public void BatchedPostingsRoundTripAllColumnsAndRollBackLateFailures(AnalysisBackend backend)
    {
        if (backend == AnalysisBackend.Rust && (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)) return;
        using var temp = new Workspace();
        var cache = new SqliteAnalysisTokenCache(temp.File("postings.db"), hotCacheBudgetBytes: 0);
        var doc = new TextDocument("doc'中", "text", new string('x', 271));
        var tokens = Enumerable.Range(0, doc.Text.Length).Select(i => new AnalysisToken("x",
            i % 2 == 0 ? "中\0文😀" : "", i, 1, i / 4)
        {
            Headword = i % 2 == 0 ? "本词" : null, Pos = i % 3 == 0 ? "" : "N", AnnotationEnd = i == 1 ? -3 : i % 2 == 0 ? i + 1 : null
        }).ToArray();
        cache.Write(doc, "original", tokens, backend, default);
        Assert.Equal(tokens, cache.TryRead(doc, "original")!.ToArray());
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = cache.DatabasePath, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TRIGGER reject_late BEFORE INSERT ON token_postings WHEN NEW.token_index=253 BEGIN SELECT RAISE(ABORT,'late error'); END;";
            command.ExecuteNonQuery();
        }
        Assert.Throws<SqliteException>(() => cache.Write(doc, "replacement", tokens, backend, default));
        Assert.Null(cache.TryRead(doc, "replacement"));
        Assert.Equal(tokens, cache.TryRead(doc, "original")!.ToArray());
    }

    private sealed class CancellingTokens(IReadOnlyList<AnalysisToken> tokens, CancellationTokenSource cancellation) : IReadOnlyList<AnalysisToken>
    {
        public int Count => tokens.Count;
        public AnalysisToken this[int index] { get { if (index == 2) cancellation.Cancel(); return tokens[index]; } }
        public IEnumerator<AnalysisToken> GetEnumerator() => tokens.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class Workspace : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "wordz-foundation-" + Guid.NewGuid().ToString("N"));
        public Workspace() => Directory.CreateDirectory(_root);
        public string File(string name) => Path.Combine(_root, name);
        public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }
    }
}
