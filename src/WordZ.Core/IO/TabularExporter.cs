using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace WordZ.Core.IO;

/// <summary>Typed, invariant-number exports. Existing destination files survive failed/cancelled exports.</summary>
public static class TabularExporter
{
    private const string SpreadsheetNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelationshipNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static async Task ExportCsvAsync(string path, IReadOnlyList<string> columns,
        IEnumerable<IReadOnlyList<object?>> rows, CancellationToken cancellationToken = default)
    {
        ValidateArguments(path, columns, rows);
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(true)))
            {
                await writer.WriteLineAsync(string.Join(',', columns.Select(CsvString)).AsMemory(), cancellationToken).ConfigureAwait(false);
                foreach (var row in rows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ValidateRow(row, columns.Count);
                    await writer.WriteLineAsync(string.Join(',', row.Select(CsvValue)).AsMemory(), cancellationToken).ConfigureAwait(false);
                }
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { TryDelete(temporary); }
    }

    public static async Task ExportXlsxAsync(string path, IReadOnlyList<string> columns,
        IEnumerable<IReadOnlyList<object?>> rows, CancellationToken cancellationToken = default)
    {
        ValidateArguments(path, columns, rows);
        if (columns.Count > 16384) throw new ArgumentException(global::WordZ.Core.CoreText.Text("XLSX 最多支持 16,384 列。", "XLSX supports at most 16,384 columns."), nameof(columns));
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await Task.Run(() => WriteWorkbook(temporary, columns, rows, cancellationToken), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { TryDelete(temporary); }
    }

    private static void WriteWorkbook(string path, IReadOnlyList<string> columns,
        IEnumerable<IReadOnlyList<object?>> rows, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true, Encoding.UTF8))
        {
            WriteXml(archive, "[Content_Types].xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                  <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
                </Types>
                """);
            WriteXml(archive, "_rels/.rels", """
                <?xml version="1.0" encoding="utf-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            WriteXml(archive, "xl/workbook.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="FluentCorpusAnalysis Results" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            WriteXml(archive, "xl/_rels/workbook.xml.rels", """
                <?xml version="1.0" encoding="utf-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                  <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                </Relationships>
                """);
            WriteXml(archive, "xl/styles.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts>
                  <fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>
                  <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
                  <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
                  <cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/></cellXfs>
                  <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
                </styleSheet>
                """);

            var entry = archive.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal);
            using var sheetStream = entry.Open();
            using var writer = XmlWriter.Create(sheetStream, new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false), CloseOutput = false, NewLineHandling = NewLineHandling.Entitize
            });
            writer.WriteStartDocument();
            writer.WriteStartElement("worksheet", SpreadsheetNamespace);
            writer.WriteStartElement("sheetViews");
            writer.WriteStartElement("sheetView");
            writer.WriteAttributeString("workbookViewId", "0");
            writer.WriteStartElement("pane");
            writer.WriteAttributeString("ySplit", "1");
            writer.WriteAttributeString("topLeftCell", "A2");
            writer.WriteAttributeString("activePane", "bottomLeft");
            writer.WriteAttributeString("state", "frozen");
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteStartElement("sheetData");
            var rowIndex = 1;
            WriteRow(writer, rowIndex, columns.Cast<object?>().ToArray(), true);
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ValidateRow(row, columns.Count);
                if (++rowIndex > 1048576) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("结果超过 XLSX 的 1,048,576 行限制，请使用 CSV 导出。", "The results exceed the XLSX limit of 1,048,576 rows. Export as CSV instead."));
                WriteRow(writer, rowIndex, row, false);
            }
            writer.WriteEndElement();
            writer.WriteStartElement("autoFilter");
            writer.WriteAttributeString("ref", $"A1:{ColumnName(columns.Count)}{rowIndex}");
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
        stream.Flush(true);
    }

    private static void WriteRow(XmlWriter writer, int rowIndex, IReadOnlyList<object?> values, bool header)
    {
        writer.WriteStartElement("row");
        writer.WriteAttributeString("r", rowIndex.ToString(CultureInfo.InvariantCulture));
        for (var index = 0; index < values.Count; index++)
        {
            var value = values[index];
            if (value is null || value is double d && !double.IsFinite(d) || value is float f && !float.IsFinite(f)) continue;
            writer.WriteStartElement("c");
            writer.WriteAttributeString("r", $"{ColumnName(index + 1)}{rowIndex}");
            if (header) writer.WriteAttributeString("s", "1");
            if (IsNumeric(value))
            {
                writer.WriteStartElement("v");
                writer.WriteString(InvariantString(value));
                writer.WriteEndElement();
            }
            else if (value is bool boolean)
            {
                writer.WriteAttributeString("t", "b");
                writer.WriteElementString("v", boolean ? "1" : "0");
            }
            else
            {
                var text = InvariantString(value);
                if (text.Length > 32767) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("某个单元格超过 XLSX 的 32,767 字符限制，请使用 CSV 导出。", "A cell exceeds the XLSX limit of 32,767 characters. Export as CSV instead."));
                writer.WriteAttributeString("t", "inlineStr");
                writer.WriteStartElement("is");
                writer.WriteStartElement("t");
                writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
                writer.WriteString(SpreadsheetText(text));
                writer.WriteEndElement();
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
    }

    private static string SpreadsheetText(string value)
    {
        value = Regex.Replace(value, "_x[0-9a-fA-F]{4}_", match => "_x005F_" + match.Value[1..],
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsHighSurrogate(character) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
            {
                builder.Append(character).Append(value[++index]);
            }
            else if (XmlConvert.IsXmlChar(character)) builder.Append(character);
            else builder.Append("_x").Append(((int)character).ToString("X4", CultureInfo.InvariantCulture)).Append('_');
        }
        return builder.ToString();
    }

    private static string CsvValue(object? value)
    {
        if (value is null || value is double d && !double.IsFinite(d) || value is float f && !float.IsFinite(f)) return "";
        return IsNumeric(value) || value is bool ? InvariantString(value) : CsvString(InvariantString(value));
    }

    private static string CsvString(string value)
    {
        // CSV has no explicit text cell type. Prefix risky strings before Excel can interpret a formula.
        if (NeedsCsvFormulaProtection(value))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    internal static bool NeedsCsvFormulaProtection(string value)
    {
        var trimmed = value.AsSpan().TrimStart();
        return !trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@' || value.StartsWith('\t') || value.StartsWith('\r');
    }

    private static bool IsNumeric(object value) => value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;

    private static string InvariantString(object value) => value switch
    {
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        float number => number.ToString("R", CultureInfo.InvariantCulture),
        DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? "",
        _ => value.ToString() ?? ""
    };

    private static string ColumnName(int number)
    {
        var name = "";
        while (number > 0) { number--; name = (char)('A' + number % 26) + name; number /= 26; }
        return name;
    }

    private static void WriteXml(ZipArchive archive, string name, string xml)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(xml);
    }

    private static void ValidateArguments(string path, IReadOnlyList<string> columns, IEnumerable<IReadOnlyList<object?>> rows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        if (columns.Count == 0) throw new ArgumentException(global::WordZ.Core.CoreText.Text("至少需要一列。", "At least one column is required."), nameof(columns));
        if (columns.Any(column => column is null)) throw new ArgumentException(global::WordZ.Core.CoreText.Text("列名不能为 null。", "Column names cannot be null."), nameof(columns));
    }

    private static void ValidateRow(IReadOnlyList<object?> row, int columnCount)
    {
        if (row is null || row.Count != columnCount) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("结果行与列数不一致，导出已停止。", "A result row does not match the number of columns. Export stopped."));
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
