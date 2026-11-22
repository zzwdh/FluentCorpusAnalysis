using WordZ.Core.Storage;

namespace WordZ.Core.IO;

/// <summary>Formula-safe metadata interchange with an explicit, reversible text encoding.</summary>
public static class MetadataCsvExporter
{
    public static Task ExportAsync(string path, IReadOnlyList<CorpusMetadataRow> rows,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return TabularExporter.ExportCsvAsync(path,
            ["DocumentId", "DocumentName", "Field", "Value", MetadataCsvFormat.Column],
            rows.Select(row => (IReadOnlyList<object?>)new object?[]
            {
                row.DocumentId, MetadataCsvFormat.Encode(row.DocumentName), MetadataCsvFormat.Encode(row.Field),
                MetadataCsvFormat.Encode(row.Value), MetadataCsvFormat.Version
            }), cancellationToken);
    }
}

internal static class MetadataCsvFormat
{
    internal const string Column = "CorpusAnalysisMetadataFormat";
    internal const string Version = "formula-safe-v1";

    // A literal leading apostrophe is doubled; formula-like text receives one.
    // Ordinary text is unchanged. Generic CSV export adds no further prefix.
    internal static string Encode(string value)
        => value.StartsWith('\'') || TabularExporter.NeedsCsvFormulaProtection(value) ? "'" + value : value;

    internal static string Decode(string value)
    {
        var decoded = value.StartsWith('\'') ? value[1..] : value;
        // The marker is a format declaration, not permission to strip arbitrary
        // apostrophes. Reject noncanonical or unprotected text instead of guessing.
        if (!string.Equals(Encode(decoded), value, StringComparison.Ordinal))
            throw new InvalidDataException(global::WordZ.Core.CoreText.Text(
                "元数据 CSV 的文本编码无效，导入已停止。", "The metadata CSV text encoding is invalid. Import stopped."));
        return decoded;
    }
}
