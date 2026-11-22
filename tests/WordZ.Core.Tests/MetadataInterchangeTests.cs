using WordZ.Core.IO;
using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class MetadataInterchangeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wordz-metadata-csv-" + Guid.NewGuid().ToString("N"));
    public MetadataInterchangeTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task VersionedExportsPreserveExactTextAcrossRepeatedImportsAndRemainFormulaSafe()
    {
        var repository = new CorpusRepository(Path.Combine(_directory, "library.db"));
        await repository.InitializeAsync();
        var document = await repository.ImportDocumentAsync("# notes.txt", "corpus text");
        string[] values = ["@alice", "=1+1", "+name", "-label", "  =formula", "\ttext", "\rtext", "'@alice", "''name", "'", "", "中文😀,\"quoted\"\n# data"];
        var original = values.Select((value, index) => new KeyValuePair<string, string?>("field" + index, value)).ToDictionary();
        original["@field"] = "=formula";
        original["'field"] = "'literal";
        await repository.SetDocumentMetadataAsync([document.Id], original);
        var path = Path.Combine(_directory, "metadata.csv");
        for (var iteration = 0; iteration < 3; iteration++)
        {
            await MetadataCsvExporter.ExportAsync(path, await repository.ListMetadataRowsAsync());
            var csv = await File.ReadAllTextAsync(path);
            var parsed = DelimitedText.Read(csv);
            Assert.Equal("CorpusAnalysisMetadataFormat", parsed[0][4]);
            Assert.All(parsed.Skip(1), row =>
            {
                Assert.Equal("formula-safe-v1", row[4]);
                foreach (var cell in row.Skip(1).Take(3))
                {
                    var trimmed = cell.TrimStart();
                    Assert.False(trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@');
                    Assert.False(cell.StartsWith('\t') || cell.StartsWith('\r'));
                }
            });
            await repository.SetDocumentMetadataAsync([document.Id], original.Keys.ToDictionary(key => key, _ => (string?)"changed"));
            Assert.Equal(original.Count, await repository.ImportMetadataCsvAsync(csv));
            var actual = await repository.GetDocumentMetadataAsync(document.Id);
            Assert.Equal(original.Count, actual.Count);
            foreach (var pair in original) Assert.Equal(pair.Value, actual[pair.Key]);
        }
        // Name-based resolution also decodes the document name, not just values.
        var byName = (await File.ReadAllTextAsync(path)).Replace(document.Id + ",", ",", StringComparison.Ordinal);
        Assert.Equal(original.Count, await repository.ImportMetadataCsvAsync(byName));
    }

    [Fact]
    public async Task LegacyCsvIsNotDecodedAndHashPrefixedDocumentNamesImport()
    {
        var repository = new CorpusRepository(Path.Combine(_directory, "library.db"));
        await repository.InitializeAsync();
        var document = await repository.ImportDocumentAsync("#notes.txt", "corpus text");
        var csv = "DocumentName,Field,Value\n\"#notes.txt\",author,\"'@alice\"\n#notes.txt,formula,=1+1";
        Assert.Equal(2, await repository.ImportMetadataCsvAsync(csv));
        var actual = await repository.GetDocumentMetadataAsync(document.Id);
        Assert.Equal("'@alice", actual["author"]);
        Assert.Equal("=1+1", actual["formula"]);
    }

    [Theory]
    [InlineData("formula-safe-v2", "ordinary")]
    [InlineData("formula-safe-v1", "'ordinary")]
    [InlineData("formula-safe-v1", "@unprotected")]
    [InlineData("", "ordinary")]
    public async Task UnsupportedMarkersAndNoncanonicalEncodingRollBackAllRows(string version, string value)
    {
        var repository = new CorpusRepository(Path.Combine(_directory, "library.db"));
        await repository.InitializeAsync();
        var document = await repository.ImportDocumentAsync("document", "corpus text");
        await repository.SetDocumentMetadataAsync([document.Id], new Dictionary<string, string?> { ["author"] = "original" });
        var csv = "DocumentId,Field,Value,CorpusAnalysisMetadataFormat\n" + document.Id + ",author,changed,formula-safe-v1\n"
            + document.Id + ",other," + value + "," + version;
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.ImportMetadataCsvAsync(csv));
        var actual = await repository.GetDocumentMetadataAsync(document.Id);
        Assert.Equal("original", actual["author"]);
        Assert.Single(actual);
    }

    [Fact]
    public async Task ReservedFormatColumnCannotBeImportedAsAnOrdinaryField()
    {
        var repository = new CorpusRepository(Path.Combine(_directory, "library.db"));
        await repository.InitializeAsync();
        var document = await repository.ImportDocumentAsync("document", "corpus text");
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.ImportMetadataCsvAsync(
            "DocumentId,author,CorpusAnalysisMetadataFormat\n" + document.Id + ",Alice,formula-safe-v1"));
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.ImportMetadataCsvAsync(
            "DocumentId,Field,Value,CorpusAnalysisMetadataFormat,CorpusAnalysisMetadataFormat\n" + document.Id + ",author,Alice,formula-safe-v1,formula-safe-v1"));
        Assert.Empty(await repository.GetDocumentMetadataAsync(document.Id));
    }

    public void Dispose() { try { Directory.Delete(_directory, true); } catch (IOException) { } }
}
