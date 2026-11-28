using System.IO.Compression;
using WordZ.Core.Analysis;
using System.Text;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace WordZ.Core.IO;

public sealed record ImportedText(string Name, string Text, string SourcePath, string EncodingName)
{
    internal ImportFacts? Facts { get; init; }
}

/// <summary>Read-only extraction. Source files are never changed or moved.</summary>
public static class CorpusFileImporter
{
    public const long MaximumFileBytes = 200L * 1024 * 1024;
    public const int MaximumTextCharacters = 200 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".docx", ".pdf" };

    static CorpusFileImporter() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static IReadOnlyList<string> SupportedExtensions { get; } = new[] { ".txt", ".docx", ".pdf" };

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path));

    public static Task<ImportedText> ReadAsync(string path, CancellationToken cancellationToken = default) =>
        ReadAsync(path, null, cancellationToken);

    /// <param name="encodingName">Optional TXT override, for example big5, gb18030, utf-8 or utf-16.</param>
    public static async Task<ImportedText> ReadAsync(string path, string? encodingName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        if (!IsSupported(path)) throw new NotSupportedException(global::WordZ.Core.CoreText.Text("支持导入 TXT、DOCX 和文本型 PDF。", "Import supports TXT, DOCX and text-based PDF files."));
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException(global::WordZ.Core.CoreText.Text("找不到要导入的文件。", "The file to import was not found."), path);
        if (info.Length > MaximumFileBytes)
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text("单个文件超过 200 MiB，请拆分后导入。", "The file exceeds 200 MiB. Split it before importing."));
        cancellationToken.ThrowIfCancellationRequested();

        var extension = info.Extension.ToLowerInvariant();
        (string Text, string Encoding, ImportFacts? Facts) txt = default;
        if (extension == ".txt")
        {
            txt = await ReadTextAsync(path, encodingName, cancellationToken).ConfigureAwait(false);
            if (txt.Facts is not null)
                return new ImportedText(info.Name, txt.Text, path, txt.Encoding) { Facts = txt.Facts };
        }
        var (text, encoding) = extension switch
        {
            ".txt" => (txt.Text!, txt.Encoding!),
            ".docx" => (await ReadDocxAsync(path, cancellationToken).ConfigureAwait(false), "DOCX XML"),
            ".pdf" => (await Task.Run(() => ReadPdf(path, cancellationToken), cancellationToken).ConfigureAwait(false), "PDF text"),
            _ => throw new NotSupportedException()
        };
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException(extension == ".pdf"
                ? global::WordZ.Core.CoreText.Text("此 PDF 缺少可提取文字。扫描件可先运行 OCR，再导入处理后的 PDF。", "This PDF has no extractable text. For scanned documents, run OCR before importing the resulting PDF.")
                : global::WordZ.Core.CoreText.Text("文件中没有可分析的正文。", "The file contains no text to analyze."));
        if (Encoding.UTF8.GetByteCount(text) > MaximumFileBytes)
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text("提取后的正文超过 200 MiB，请拆分后导入。", "The extracted text exceeds 200 MiB. Split the document before importing."));
        RejectBinaryText(text);
        return new ImportedText(info.Name, text, path, encoding);
    }

    private static async Task<(string Text, string Encoding, ImportFacts? Facts)> ReadTextAsync(
        string path, string? encodingName, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var sample = new byte[8192];
        var length = await stream.ReadAtLeastAsync(sample, sample.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        var encoding = string.IsNullOrWhiteSpace(encodingName)
            ? DetectEncoding(sample.AsSpan(0, length))
            : Encoding.GetEncoding(encodingName, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        stream.Position = 0;
        async Task<(string, string, ImportFacts?)> DecodeAsync(Encoding selected)
        {
            if (NativeAnalysisEngine.ShouldUse(AnalysisBackend.Auto))
            {
                var bom = 0;
                if (selected.CodePage == Encoding.UTF8.CodePage)
                {
                    // Match StreamReader preamble handling and the importer's removal of one leading BOM.
                    if (selected.Preamble.Length != 0 && sample.AsSpan(0, length).StartsWith(selected.Preamble)) bom = selected.Preamble.Length;
                    if (sample.AsSpan(bom, length - bom).StartsWith("\uFEFF"u8)) bom += 3;
                }
                var facts = await NativeImportReader.ReadAsync(stream, selected, bom, cancellationToken).ConfigureAwait(false);
                return (facts.Source, selected.WebName, facts);
            }
            return (await ReadLimitedAsync(stream, selected, cancellationToken).ConfigureAwait(false), selected.WebName, null);
        }
        try
        {
            return await DecodeAsync(encoding).ConfigureAwait(false);
        }
        catch (DecoderFallbackException) when (string.IsNullOrWhiteSpace(encodingName) && encoding.CodePage == Encoding.UTF8.CodePage)
        {
            stream.Position = 0;
            encoding = Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            return await DecodeAsync(encoding).ConfigureAwait(false);
        }
    }

    private static Encoding DetectEncoding(ReadOnlySpan<byte> sample)
    {
        if (sample.StartsWith(new byte[] { 0xff, 0xfe, 0, 0 })) return new UTF32Encoding(false, true, true);
        if (sample.StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) return new UTF32Encoding(true, true, true);
        if (sample.StartsWith(new byte[] { 0xff, 0xfe })) return new UnicodeEncoding(false, true, true);
        if (sample.StartsWith(new byte[] { 0xfe, 0xff })) return new UnicodeEncoding(true, true, true);
        if (sample.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) return StrictUtf8;
        if (sample.Length >= 8)
        {
            var evenZeros = 0;
            var oddZeros = 0;
            for (var index = 0; index < sample.Length; index++)
                if (sample[index] == 0) { if (index % 2 == 0) evenZeros++; else oddZeros++; }
            if (oddZeros > sample.Length / 5 && evenZeros < sample.Length / 20)
                return new UnicodeEncoding(false, false, true);
            if (evenZeros > sample.Length / 5 && oddZeros < sample.Length / 20)
                return new UnicodeEncoding(true, false, true);
        }
        try
        {
            // flush:false allows a multibyte character to continue past the sample boundary.
            var decoder = StrictUtf8.GetDecoder();
            var characters = new char[sample.Length];
            decoder.Convert(sample, characters, false, out _, out _, out _);
            return StrictUtf8;
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
    }

    private static async Task<string> ReadLimitedAsync(Stream stream, Encoding encoding, CancellationToken cancellationToken)
    {
        // Encoding was detected above. Disabling StreamReader's second BOM detection
        // preserves the exception fallback of our strict decoders.
        using var reader = new StreamReader(stream, encoding, false, 16384, leaveOpen: true);
        var buffer = new char[16384];
        var builder = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            EnsureSize(builder.Length + (long)count);
            builder.Append(buffer, 0, count);
        }
        var text = builder.ToString();
        return text.Length > 0 && text[0] == '\ufeff' ? text[1..] : text;
    }

    private static async Task<string> ReadDocxAsync(string path, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.GetEntry("word/document.xml")
            ?? throw new InvalidDataException(global::WordZ.Core.CoreText.Text("DOCX 缺少 word/document.xml，无法读取正文。", "The DOCX file is missing word/document.xml, so its text cannot be read."));
        if (entry.Length > MaximumFileBytes * 2)
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text("DOCX 正文 XML 过大，请拆分文档后导入。", "The DOCX document XML is too large. Split the document before importing."));
        await using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumFileBytes * 2,
            MaxCharactersFromEntities = 0
        });
        const string wordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string strictWordNamespace = "http://purl.oclc.org/ooxml/wordprocessingml/main";
        var builder = new StringBuilder();
        var inText = false;
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isWordElement = reader.NamespaceURI is wordNamespace or strictWordNamespace;
            if (reader.NodeType == XmlNodeType.Element && isWordElement)
            {
                switch (reader.LocalName)
                {
                    case "t": inText = !reader.IsEmptyElement; break;
                    case "tab": builder.Append('\t'); break;
                    case "br":
                    case "cr": builder.Append('\n'); break;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && isWordElement)
            {
                if (reader.LocalName == "t") inText = false;
                else if (reader.LocalName == "p") builder.Append('\n');
                else if (reader.LocalName == "tc") builder.Append('\t');
            }
            else if (inText && reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                builder.Append(reader.Value);
            EnsureSize(builder.Length);
        }
        return builder.ToString();
    }

    private static string ReadPdf(string path, CancellationToken cancellationToken)
    {
        using var document = PdfDocument.Open(path);
        var builder = new StringBuilder();
        foreach (var page in document.GetPages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageText = ContentOrderTextExtractor.GetText(page);
            EnsureSize(builder.Length + (long)pageText.Length + 2);
            if (builder.Length != 0) builder.Append("\n\f\n");
            builder.Append(pageText);
        }
        return builder.ToString();
    }

    private static void EnsureSize(long characters)
    {
        if (characters > MaximumTextCharacters)
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text("提取后的正文过大，请拆分后导入。", "The extracted text is too large. Split the document before importing."));
    }

    private static void RejectBinaryText(string text)
    {
        var controls = 0;
        foreach (var character in text)
        {
            if (character == '\0') throw new InvalidDataException(global::WordZ.Core.CoreText.Text("解码后的内容含有空字符。请选择文本文件并核对编码。", "The decoded content contains null characters. Select a text file and check its encoding."));
            if (char.IsControl(character) && character is not '\r' and not '\n' and not '\t' and not '\f') controls++;
        }
        if (controls > Math.Max(8, text.Length / 100))
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text("文件包含较多二进制控制字符，无法作为正文导入。", "The file contains too many binary control characters to import as text."));
    }
}
