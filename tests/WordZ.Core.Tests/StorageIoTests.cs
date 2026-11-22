using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using WordZ.Core.IO;
using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class StorageIoTests
{
    [Fact]
    public async Task FolderHierarchyAndManyToManySetsKeepOneDocument()
    {
        await using var workspace = new TestWorkspace();
        var repository = await workspace.CreateRepositoryAsync();
        var folder = await repository.CreateFolderAsync("新闻");
        var child = await repository.CreateFolderAsync("2026", folder.Id);
        var firstSet = await repository.CreateSetAsync("科技");
        var secondSet = await repository.CreateSetAsync("今年");
        var document = await repository.ImportDocumentAsync("中文 test", "A 中文 test. 😀", folderId: folder.Id);
        await repository.MoveDocumentAsync(document.Id, child.Id);
        await repository.SetDocumentMembershipAsync(document.Id, firstSet.Id, true);
        await repository.SetDocumentMembershipAsync(document.Id, secondSet.Id, true);

        Assert.Single(await repository.ListDocumentsAsync());
        Assert.Equal(document.Id, Assert.Single(await repository.ListDocumentsAsync(child.Id)).Id);
        Assert.Equal(document.Id, Assert.Single(await repository.ListDocumentsAsync(setId: firstSet.Id)).Id);
        Assert.Equal(new[] { firstSet.Id, secondSet.Id }, (await repository.ListSetMembershipAsync(document.Id)).ToArray());
        Assert.All(await repository.ListSetsAsync(), set => Assert.Equal(1, set.DocumentCount));
        await repository.RenameFolderAsync(child.Id, "二〇二六");
        await repository.RenameSetAsync(firstSet.Id, "科技新闻");
        Assert.Equal("二〇二六", (await repository.ListFoldersAsync()).Single(item => item.Id == child.Id).Name);
        Assert.Equal("科技新闻", (await repository.ListSetsAsync()).Single(item => item.Id == firstSet.Id).Name);
    }

    [Fact]
    public async Task SoftDeleteAndRestorePreserveTextAndMemberships()
    {
        await using var workspace = new TestWorkspace();
        var repository = await workspace.CreateRepositoryAsync();
        var set = await repository.CreateSetAsync("研究");
        var document = await repository.ImportDocumentAsync("中文 test", "A 中文 test. 😀");
        await repository.SetDocumentMembershipAsync(document.Id, set.Id, true);

        await repository.DeleteDocumentAsync(document.Id);
        Assert.Empty(await repository.ListDocumentsAsync());
        Assert.Equal(document.Id, Assert.Single(await repository.ListDeletedDocumentsAsync()).Id);
        Assert.Equal(0, Assert.Single(await repository.ListSetsAsync()).DocumentCount);

        await repository.RestoreDocumentAsync(document.Id);
        Assert.Equal(document.Id, Assert.Single(await repository.ListDocumentsAsync()).Id);
        Assert.Equal(new[] { set.Id }, (await repository.ListSetMembershipAsync(document.Id)).ToArray());
        Assert.Equal(1, Assert.Single(await repository.ListSetsAsync()).DocumentCount);
        Assert.Equal("A 中文 test. 😀", (await repository.LoadDocumentAsync(document.Id))!.Text);
    }

    [Fact]
    public async Task BackupRestorePreservesPreRestoreSnapshot()
    {
        await using var workspace = new TestWorkspace();
        var repository = await workspace.CreateRepositoryAsync();
        await repository.ImportDocumentAsync("original", "原始正文");
        var backup = workspace.PathFor("snapshot.db");
        await repository.BackupAsync(backup);
        await repository.ImportDocumentAsync("second", "another document");

        var rollbackPath = await repository.RestoreAsync(backup);
        Assert.Equal("original", Assert.Single(await repository.ListDocumentsAsync()).Name);
        Assert.True(File.Exists(rollbackPath));
        Assert.NotEqual(Path.GetFullPath(backup), Path.GetFullPath(rollbackPath));
        var rollbackRepository = new CorpusRepository(rollbackPath);
        await rollbackRepository.InitializeAsync();
        Assert.Equal(2, (await rollbackRepository.ListDocumentsAsync()).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidOrForeignBackupLeavesLiveDataUnchanged(bool foreignDatabase)
    {
        await using var workspace = new TestWorkspace();
        var repository = await workspace.CreateRepositoryAsync();
        await repository.ImportDocumentAsync("original", "原始正文");
        var backup = workspace.PathFor("invalid.db");
        if (foreignDatabase)
        {
            using var connection = new SqliteConnection($"Data Source={backup};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE foreign_data(value TEXT); INSERT INTO foreign_data VALUES('keep');";
            command.ExecuteNonQuery();
        }
        else await File.WriteAllTextAsync(backup, "not a SQLite database");

        await Assert.ThrowsAnyAsync<Exception>(() => repository.RestoreAsync(backup));
        var remaining = Assert.Single(await repository.ListDocumentsAsync());
        Assert.Equal("original", remaining.Name);
        Assert.Equal("原始正文", (await repository.LoadDocumentAsync(remaining.Id))!.Text);
    }

    [Fact]
    public async Task CannotBackUpOverLiveDatabase()
    {
        await using var workspace = new TestWorkspace();
        var repository = await workspace.CreateRepositoryAsync();
        await repository.ImportDocumentAsync("original", "keep");
        await Assert.ThrowsAsync<ArgumentException>(() => repository.BackupAsync(repository.DatabasePath));
        Assert.Single(await repository.ListDocumentsAsync());
    }

    [Fact]
    public async Task CancelledImportDoesNotPersist()
    {
        await using var workspace = new TestWorkspace();
        var repository = await workspace.CreateRepositoryAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.ImportDocumentAsync(
            "cancelled", "text", cancellationToken: cancellation.Token));
        Assert.Empty(await repository.ListDocumentsAsync());
    }

    [Theory]
    [InlineData("utf8-bom")]
    [InlineData("utf16")]
    [InlineData("utf16-be")]
    [InlineData("utf32-be")]
    [InlineData("gb18030")]
    public async Task CommonTxtEncodingsPreserveText(string encodingName)
    {
        await using var workspace = new TestWorkspace();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = encodingName switch
        {
            "utf8-bom" => new UTF8Encoding(true),
            "utf16" => new UnicodeEncoding(false, true, true),
            "utf16-be" => new UnicodeEncoding(true, true, true),
            "utf32-be" => new UTF32Encoding(true, true, true),
            _ => Encoding.GetEncoding(encodingName)
        };
        const string original = "中文测试 alpha\r\nbeta";
        var file = workspace.PathFor(encodingName + ".txt");
        await File.WriteAllTextAsync(file, original, encoding);
        var result = await CorpusFileImporter.ReadAsync(file);
        Assert.Equal(original, result.Text);
        Assert.Equal(Path.GetFullPath(file), result.SourcePath);
    }

    [Fact]
    public async Task ExplicitBig5OverridePreservesTraditionalChinese()
    {
        await using var workspace = new TestWorkspace();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var file = workspace.PathFor("繁體.txt");
        await File.WriteAllTextAsync(file, "繁體中文", Encoding.GetEncoding("big5"));
        Assert.Equal("繁體中文", (await CorpusFileImporter.ReadAsync(file, "big5")).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BinaryPseudoTxtAndEmptyFilesAreRejected(bool empty)
    {
        await using var workspace = new TestWorkspace();
        var file = workspace.PathFor("invalid.txt");
        await File.WriteAllBytesAsync(file, empty
            ? Encoding.UTF8.GetBytes(" \r\n")
            : new byte[] { 0x41, 0, 0, 0x42, 0, 0 });
        await Assert.ThrowsAsync<InvalidDataException>(() => CorpusFileImporter.ReadAsync(file));
    }

    [Fact]
    public async Task DocxPreservesParagraphsTabsEntitiesAndUnicode()
    {
        await using var workspace = new TestWorkspace();
        var file = workspace.PathFor("document.docx");
        await WriteDocxAsync(file, """
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
            <w:p><w:r><w:t>alpha &amp; 中文</w:t><w:tab/><w:t>beta</w:t></w:r></w:p>
            <w:p><w:r><w:t>第二行😀</w:t></w:r></w:p></w:body></w:document>
            """);
        Assert.Equal("alpha & 中文\tbeta\n第二行😀\n", (await CorpusFileImporter.ReadAsync(file)).Text);
    }

    [Fact]
    public async Task DocxProhibitsDtdExpansion()
    {
        await using var workspace = new TestWorkspace();
        var file = workspace.PathFor("dtd.docx");
        await WriteDocxAsync(file, """
            <!DOCTYPE w:document [<!ENTITY value "expanded">]>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>&value;</w:t></w:r></w:p></w:body></w:document>
            """);
        await Assert.ThrowsAsync<XmlException>(() => CorpusFileImporter.ReadAsync(file));
    }

    [Fact]
    public async Task PdfExtractsTextWithoutModifyingSource()
    {
        await using var workspace = new TestWorkspace();
        var file = workspace.PathFor("text.pdf");
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(PageSize.A4);
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        page.AddText("Corpus analysis test", 11, new PdfPoint(30, 700), font);
        var bytes = builder.Build();
        await File.WriteAllBytesAsync(file, bytes);
        Assert.Contains("Corpus analysis test", (await CorpusFileImporter.ReadAsync(file)).Text);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
    }

    [Fact]
    public async Task CsvEscapesFormulaStringsAndPreservesNumericValues()
    {
        await using var workspace = new TestWorkspace();
        var file = workspace.PathFor("results.csv");
        await TabularExporter.ExportCsvAsync(file, Columns, Rows);
        var text = await File.ReadAllTextAsync(file);
        Assert.Contains("\"'=1+1\",-2,,0.123456789012345", text);
        Assert.Contains("中文😀 <&> _x0001_", text);
        Assert.DoesNotContain("'-2", text);
    }

    [Fact]
    public async Task XlsxUsesTypedCellsAndKeepsOriginalPrecision()
    {
        await using var workspace = new TestWorkspace();
        var file = workspace.PathFor("results.xlsx");
        await TabularExporter.ExportXlsxAsync(file, Columns, Rows);
        using var archive = ZipFile.OpenRead(file);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        await using var sheetStream = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var sheet = XDocument.Load(sheetStream);
        var cells = sheet.Descendants(ns + "c").ToDictionary(element => (string)element.Attribute("r")!);

        Assert.Equal("inlineStr", cells["A2"].Attribute("t")!.Value);
        Assert.Equal("=1+1", cells["A2"].Descendants(ns + "t").Single().Value);
        Assert.Empty(sheet.Descendants(ns + "f"));
        Assert.Equal("-2", cells["B2"].Element(ns + "v")!.Value);
        Assert.Equal("0.123456789012345", cells["D2"].Element(ns + "v")!.Value);
        Assert.False(cells.ContainsKey("C2"));
        Assert.False(cells.ContainsKey("C3"));
        Assert.Equal("中文😀 <&> _x005F_x0001_", cells["A3"].Descendants(ns + "t").Single().Value);
        Assert.Equal(ns + "worksheet", sheet.Root!.Name);
        Assert.NotNull(sheet.Root.Element(ns + "sheetData"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledExportPreservesExistingDestination(bool xlsx)
    {
        await using var workspace = new TestWorkspace();
        var file = workspace.PathFor(xlsx ? "keep.xlsx" : "keep.csv");
        await File.WriteAllTextAsync(file, "KEEP");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => xlsx
            ? TabularExporter.ExportXlsxAsync(file, Columns, Rows, cancellation.Token)
            : TabularExporter.ExportCsvAsync(file, Columns, Rows, cancellation.Token));
        Assert.Equal("KEEP", await File.ReadAllTextAsync(file));
        Assert.Empty(Directory.EnumerateFiles(workspace.Root, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MalformedRowsDoNotOverwriteExistingDestination(bool xlsx)
    {
        await using var workspace = new TestWorkspace();
        var file = workspace.PathFor(xlsx ? "keep.xlsx" : "keep.csv");
        await File.WriteAllTextAsync(file, "KEEP");
        IReadOnlyList<object?>[] invalidRows = [new object?[] { "one column only" }];
        await Assert.ThrowsAsync<InvalidDataException>(() => xlsx
            ? TabularExporter.ExportXlsxAsync(file, Columns, invalidRows)
            : TabularExporter.ExportCsvAsync(file, Columns, invalidRows));
        Assert.Equal("KEEP", await File.ReadAllTextAsync(file));
        Assert.Empty(Directory.EnumerateFiles(workspace.Root, "*.tmp"));
    }

    [Fact]
    public async Task ImportMetadataRecordsUtf8BytesAndUtf16CharacterOffsets()
    {
        await using var workspace = new TestWorkspace();
        var repository = await workspace.CreateRepositoryAsync();
        const string text = "A 中文 😀";
        var info = await repository.ImportDocumentAsync("unicode", text);
        Assert.Equal(text.Length, info.CharacterCount);
        Assert.Equal(Encoding.UTF8.GetByteCount(text), info.Utf8ByteCount);
    }

    [Fact]
    public async Task InitializationDoesNotRewriteForeignDatabase()
    {
        await using var workspace = new TestWorkspace();
        var path = workspace.PathFor("foreign.db");
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE foreign_data(value TEXT); INSERT INTO foreign_data VALUES('keep');";
            command.ExecuteNonQuery();
        }
        var before = await File.ReadAllBytesAsync(path);
        var repository = new CorpusRepository(path);
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.InitializeAsync());
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
    }

    private static readonly string[] Columns = ["Text", "Number", "Blank", "Exact"];
    private static readonly IReadOnlyList<object?>[] Rows =
    [
        new object?[] { "=1+1", -2, double.NaN, 0.123456789012345 },
        new object?[] { "中文😀 <&> _x0001_", 1L, double.PositiveInfinity, -0.5m }
    ];

    private static async Task WriteDocxAsync(string path, string xml)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        await using var writer = new StreamWriter(archive.CreateEntry("word/document.xml").Open());
        await writer.WriteAsync(xml);
    }

    private sealed class TestWorkspace : IAsyncDisposable
    {
        private readonly string _allowedParent;
        public string Root { get; }

        public TestWorkspace()
        {
            _allowedParent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "WordZ.Core.Tests", "StorageIo"));
            Root = Path.GetFullPath(Path.Combine(_allowedParent, Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(Root);
        }

        public string PathFor(string fileName) => Path.Combine(Root, fileName);

        public async Task<CorpusRepository> CreateRepositoryAsync()
        {
            var repository = new CorpusRepository(PathFor("library.db"));
            await repository.InitializeAsync();
            return repository;
        }

        public ValueTask DisposeAsync()
        {
            var resolved = Path.GetFullPath(Root);
            var permittedPrefix = _allowedParent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!resolved.StartsWith(permittedPrefix, StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(Path.GetFileName(resolved), "N", out _))
                throw new InvalidOperationException("拒绝清理测试创建目录以外的路径。");
            if (Directory.Exists(resolved)) Directory.Delete(resolved, recursive: true);
            return ValueTask.CompletedTask;
        }
    }
}
