namespace WordZ.Workflows;

/// <summary>Copies the selected column order and numeric export policy before a file picker can yield.</summary>
public sealed class TabularExportSnapshot
{
    private TabularExportSnapshot(string[] columns, IReadOnlyList<object?>[] rows)
    { Columns = Array.AsReadOnly(columns); Rows = Array.AsReadOnly(rows); }

    public IReadOnlyList<string> Columns { get; }
    public IReadOnlyList<IReadOnlyList<object?>> Rows { get; }

    public static TabularExportSnapshot Create(IReadOnlyList<ResultColumn> columns, IReadOnlyList<ResultRow> rows,
        IReadOnlyList<int>? columnOrder = null)
    {
        var order = columnOrder?.ToArray() ?? Enumerable.Range(0, columns.Count).ToArray();
        if (order.Any(index => index < 0 || index >= columns.Count) || order.Distinct().Count() != order.Length)
            throw new ArgumentException("Export column order must contain unique, valid column indices.", nameof(columnOrder));
        var names = order.Select(index => columns[index].Name).ToArray();
        var values = new IReadOnlyList<object?>[rows.Count];
        for (var row = 0; row < rows.Count; row++)
        {
            if (rows[row].Values.Count != columns.Count)
                throw new ArgumentException("Result column and value counts must match.", nameof(rows));
            values[row] = Array.AsReadOnly(order.Select(index => ResultFormatting.ExportCellValue(rows[row].Values[index], columns[index])).ToArray());
        }
        return new(names, values);
    }
}
