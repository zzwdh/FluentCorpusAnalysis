using System.Globalization;
using System.Text;
using WordZ.Core.Storage;

namespace WordZ.Core.IO;

public sealed record ReferenceFrequencyImport(IReadOnlyList<ReferenceFrequencyEntry> Rows,
    long Population, int DocumentCount, bool HasDocumentRanges);

/// <summary>Reads counts, never corpus prose. Corpus totals must be supplied independently of displayed/filtered rows.</summary>
public static class ReferenceFrequencyImporter
{
    public static ReferenceFrequencyImport Parse(string text, long population, int documentCount = 0)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (population <= 0 || documentCount < 0) throw new ArgumentOutOfRangeException(nameof(population), global::WordZ.Core.CoreText.Text("请填写正整数总词数及非负文件总数。", "Enter a positive integer token population and a nonnegative document count."));
        var lines = DelimitedText.Read(text);
        if (lines.Count == 0) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("词频表为空。", "The Frequency list is empty."));
        var first = lines[0];
        int WordIndex(IReadOnlyList<string> row) => FindColumn(row, "word", "词", "item", "token", "headword", "词项");
        var wordColumn = WordIndex(first);
        var frequencyColumn = FindColumn(first, "freq", "frequency", "频次", "频数", "count");
        var rangeColumn = FindColumn(first, "range", "documentrange", "filerange", "range文件", "文件覆盖数", "覆盖文本数");
        var header = wordColumn >= 0 && frequencyColumn >= 0;
        if (!header)
        {
            if (first.Length < 2) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("每行至少需要词和频次两列。", "Each row requires at least an item and its Frequency."));
            if (first.Length >= 3 && IsInteger(first[0]) && IsInteger(first[1]))
            {
                wordColumn = first.Length - 1; frequencyColumn = 1;
                rangeColumn = first.Length >= 4 ? 2 : -1; // AntConc rank/freq[/range]/word.
            }
            else if (first.Length >= 3 && IsInteger(first[0]) && !IsInteger(first[1]))
            { wordColumn = 1; frequencyColumn = 2; rangeColumn = first.Length >= 4 ? 3 : -1; }
            else { wordColumn = 0; frequencyColumn = 1; rangeColumn = first.Length >= 3 ? 2 : -1; }
        }
        var entries = new List<ReferenceFrequencyEntry>();
        var words = new HashSet<string>(StringComparer.Ordinal);
        long sum = 0; bool? hasRange = null;
        for (var line = header ? 1 : 0; line < lines.Count; line++)
        {
            var row = lines[line];
            if (row.Length <= Math.Max(wordColumn, frequencyColumn)) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("第 {0} 行缺少词或频次。", "Row {0} is missing an item or Frequency.", line + 1));
            var word = row[wordColumn].Trim().Normalize(NormalizationForm.FormC);
            if (word.Length is 0 or > 4096 || !words.Add(word)) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("第 {0} 行词项为空、过长或重复：{1}", "Row {0} has an empty, oversized or duplicate item: {1}", line + 1, word));
            if (!long.TryParse(row[frequencyColumn], NumberStyles.None, CultureInfo.InvariantCulture, out var frequency) || frequency < 0)
                throw new InvalidDataException(global::WordZ.Core.CoreText.Text("第 {0} 行频次必须是非负整数。", "Frequency on row {0} must be a nonnegative integer.", line + 1));
            int? range = null;
            if (rangeColumn >= 0 && row.Length > rangeColumn && !string.IsNullOrWhiteSpace(row[rangeColumn]))
            {
                if (!int.TryParse(row[rangeColumn], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 0 || parsed > documentCount || parsed > frequency || frequency > 0 && parsed == 0)
                    throw new InvalidDataException(global::WordZ.Core.CoreText.Text("第 {0} 行文件 Range 无效；请检查文件总数。", "Document Range on row {0} is invalid. Check the document count.", line + 1));
                range = parsed;
            }
            if (hasRange.HasValue && hasRange != range.HasValue) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("文件 Range 必须整列提供或整列留空。", "Provide document Range for every row, or leave the entire column empty."));
            hasRange = range.HasValue;
            try { sum = checked(sum + frequency); } catch (OverflowException) { throw new InvalidDataException(global::WordZ.Core.CoreText.Text("词频总和超出整数范围。", "The frequency total exceeds the supported integer range.")); }
            if (sum > population) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("已列词频总和超过填写的语料总词数。", "The listed frequencies exceed the entered corpus token population."));
            entries.Add(new(word, frequency, range));
        }
        if (entries.Count == 0) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("词频表没有数据行。", "The Frequency list has no data rows."));
        return new(entries, population, documentCount, hasRange == true);
    }

    private static bool IsInteger(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    private static int FindColumn(IReadOnlyList<string> columns, params string[] names)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            var key = new string(columns[i].Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            if (names.Contains(key, StringComparer.Ordinal)) return i;
        }
        return -1;
    }
}

/// <summary>Small RFC4180-style CSV/TSV reader; whitespace TXT is accepted when no delimiter is present.</summary>
public static class DelimitedText
{
    public static IReadOnlyList<string[]> Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.TrimStart('\uFEFF');
        var delimiter = DetectDelimiter(text);
        if (delimiter == '\0') return text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !IsCommentLine(line)).Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToArray();
        var rows = new List<string[]>(); var row = new List<string>(); var field = new StringBuilder(); bool quoted = false, recordStart = true;
        void EndField() { row.Add(field.ToString()); field.Clear(); }
        void EndRow() { EndField(); if (row.Any(value => !string.IsNullOrWhiteSpace(value))) rows.Add(row.ToArray()); row.Clear(); }
        for (var i = 0; i < text.Length; i++)
        {
            if (recordStart)
            {
                var end = PhysicalLineEnd(text, i);
                if (IsCommentLine(text.AsSpan(i, end - i))) { i = end - 1; recordStart = false; continue; }
                recordStart = false;
            }
            var c = text[i];
            if (c == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (quoted || field.Length == 0) quoted = !quoted;
                else throw new InvalidDataException(global::WordZ.Core.CoreText.Text("CSV 引号必须从字段起始位置开始。", "A quoted CSV field must begin with the quote character."));
            }
            else if (!quoted && c == delimiter) EndField();
            else if (!quoted && c is '\r' or '\n') { EndRow(); recordStart = true; if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++; }
            else field.Append(c);
        }
        if (quoted) throw new InvalidDataException(global::WordZ.Core.CoreText.Text("CSV 引号未闭合。", "A CSV quote was not closed."));
        if (field.Length > 0 || row.Count > 0) EndRow();
        return rows;
    }

    private static char DetectDelimiter(string text)
    {
        var start = 0;
        while (start < text.Length)
        {
            var end = PhysicalLineEnd(text, start);
            var line = text.AsSpan(start, end - start);
            if (!line.IsWhiteSpace() && !IsCommentLine(line)) break;
            start = end;
            while (start < text.Length && text[start] is '\r' or '\n') start++;
        }
        var quoted = false; var comma = false; var tab = false;
        for (var index = start; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '"')
            {
                if (quoted && index + 1 < text.Length && text[index + 1] == '"') index++;
                else quoted = !quoted;
            }
            else if (!quoted)
            {
                if (character is '\r' or '\n') break;
                if (character == '\t') tab = true;
                else if (character == ',') comma = true;
            }
        }
        return tab ? '\t' : comma ? ',' : '\0';
    }

    private static int PhysicalLineEnd(string text, int start)
    {
        var end = start;
        while (end < text.Length && text[end] is not ('\r' or '\n')) end++;
        return end;
    }

    // An unquoted "# " (or a lone "#") starts a comment. A hashtag or quoted
    // filename is data; inspecting parsed cell values would silently discard it.
    private static bool IsCommentLine(ReadOnlySpan<char> line)
    {
        line = line.TrimStart();
        return !line.IsEmpty && line[0] == '#' && (line.Length == 1 || char.IsWhiteSpace(line[1]));
    }
}
