
using System.Text;
using Microsoft.Data.Sqlite;
using WordZ.Core.IO;
using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class ImportAndSnapshotTests
{
    [Fact]
    public async Task ReadSnapshotPinsOriginalDocumentAndOrderAcrossUpdatesAndRollbacks()
    {
        using var temp = new Temp();
        var repo = new CorpusRepository(temp.PathFor("library.db"));
        await repo.InitializeAsync();
        var a = await repo.ImportUniqueDocumentAsync("a", "before", "a.txt");
        var b = await repo.ImportUniqueDocumentAsync("b", "second");
        using var snapshot = repo.OpenReadSnapshot();
        await repo.ImportUniqueDocumentAsync("a", "after", "a.txt", updateTrackedSource: true);
        var rows = snapshot.ReadInOrder([b.Document.Id, 999, a.Document.Id, a.Document.Id]).ToArray();
        Assert.Equal(["second", "before"], rows.Select(x=>x.Text));
        Assert.Equal("after", (await repo.LoadDocumentAsync(a.Document.Id))!.Text);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => snapshot.Get(a.Document.Id, cancelled.Token));
    }

    [Fact]
    public async Task ChunkBoundariesLegacyAndHashCandidatesKeepExactBodyEquality()
    {
        using var temp = new Temp();
        var txt = temp.PathFor("source.txt");
        string text = new string('a', 65535) + "😀汉字\t\nЖ";
        await File.WriteAllTextAsync(txt, text, new UTF8Encoding(true));
        var imported = await CorpusFileImporter.ReadAsync(txt);
        Assert.Equal(text, imported.Text);
        var repo = new CorpusRepository(temp.PathFor("library.db"));
        await repo.InitializeAsync();
        var legacy = await repo.ImportUniqueDocumentAsync("legacy", text);
        Assert.Equal(legacy.Document.Id, (await repo.ImportUniqueDocumentAsync(imported)).Document.Id);
        var widePath = temp.PathFor("wide.txt");
        await File.WriteAllTextAsync(widePath, text, new UnicodeEncoding(false, true, true));
        var wide = await CorpusFileImporter.ReadAsync(widePath);
        Assert.Equal(legacy.Document.Id, (await repo.ImportUniqueDocumentAsync(wide)).Document.Id);
        var changed = imported with { Text = text.Replace('a', 'b') };
        var separate = await repo.ImportUniqueDocumentAsync(changed);
        Assert.True(separate.Added);
        Assert.Equal(Encoding.UTF8.GetByteCount(changed.Text), separate.Document.Utf8ByteCount);
        await File.WriteAllTextAsync(txt, text.Replace('a', 'c'));
        var update = await repo.ImportUniqueDocumentAsync(await CorpusFileImporter.ReadAsync(txt), updateTrackedSource: true);
        Assert.True(update.Updated);
        Assert.Equal(separate.Document.Id, update.Document.Id);
    }

    [Fact]
    public async Task ForcedHashCollisionAndFailedInsertCannotHideOrLeaveRecords()
    {
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64) return;
        using var temp = new Temp();
        var repo = new CorpusRepository(temp.PathFor("library.db"));
        await repo.InitializeAsync();
        async Task<ImportedText> FileWith(string name, string text)
        {
            var path = temp.PathFor(name);
            await File.WriteAllTextAsync(path, text);
            return await CorpusFileImporter.ReadAsync(path);
        }
        var a = await FileWith("a.txt", "A2345");
        var b = await FileWith("b.txt", "B2345");
        var ai = await repo.ImportUniqueDocumentAsync(a);
        var bi = await repo.ImportUniqueDocumentAsync(b);
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=repo.DatabasePath, Pooling=false }.ToString());
        conn.Open();
        using var sql = conn.CreateCommand();
        // Seed A as a same-signature candidate for B and remove B itself.
        sql.CommandText = "UPDATE import_fingerprints SET fingerprint=(SELECT fingerprint FROM import_fingerprints WHERE document_id=$b) WHERE document_id=$a; DELETE FROM documents WHERE id=$b;";
        sql.Parameters.AddWithValue("$a", ai.Document.Id);
        sql.Parameters.AddWithValue("$b", bi.Document.Id);
        sql.ExecuteNonQuery(); sql.Parameters.Clear();
        Assert.True((await repo.ImportUniqueDocumentAsync(b)).Added);
        sql.CommandText = "CREATE TRIGGER abort_fingerprint BEFORE INSERT ON import_fingerprints BEGIN SELECT RAISE(ABORT,'fixture'); END";
        sql.ExecuteNonQuery();
        var c = await FileWith("c.txt","other");
        await Assert.ThrowsAsync<SqliteException>(() => repo.ImportUniqueDocumentAsync(c));
        Assert.Equal(2, (await repo.ListDocumentsAsync()).Count);
    }

    [Fact]
    public async Task LateUtf8FailureRetriesGB18030WithoutRetainingPartialFacts()
    {
        using var temp = new Temp();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var path = temp.PathFor("late.txt");
        var body = new string('x', 65535) + "中文";
        await File.WriteAllBytesAsync(path, Encoding.GetEncoding("GB18030").GetBytes(body));
        var imported = await CorpusFileImporter.ReadAsync(path);
        Assert.Equal(body, imported.Text);
        Assert.Equal("gb18030", imported.EncodingName);
        await Assert.ThrowsAsync<DecoderFallbackException>(() => CorpusFileImporter.ReadAsync(path, "utf-8"));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-32")]
    [InlineData("gb18030")]
    [InlineData("big5")]
    public async Task EncodingsCrossChunkBoundariesAndRejectBinary(string name)
    {
        using var temp = new Temp();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var codec = Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        string text = new string('x', 65535) + "中文\n";
        var path = temp.PathFor("bytes.txt");
        await File.WriteAllBytesAsync(path, codec.GetBytes(text));
        Assert.Equal(text, (await CorpusFileImporter.ReadAsync(path, name)).Text);
        await File.WriteAllBytesAsync(path, codec.GetBytes(text+"\0"));
        await Assert.ThrowsAsync<InvalidDataException>(() => CorpusFileImporter.ReadAsync(path, name));
    }

    private sealed class Temp : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("wordz-import-").FullName;
        public string PathFor(string file) => Path.Combine(_root,file);
        public void Dispose() => Directory.Delete(_root, true);
    }
}
