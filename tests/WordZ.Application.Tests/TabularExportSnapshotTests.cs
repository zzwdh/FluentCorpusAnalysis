using WordZ.Workflows;

namespace WordZ.Workflows.Tests;

public sealed class TabularExportSnapshotTests
{
    [Fact]
    public void ExportKeepsRawNumbersAndSelectedOrderWhileProtectingExceptionalStatistics()
    {
        const double raw = 0.123456789012345;
        ResultColumn[] columns = [new("p", 120, ResultFormatting.PValueFormat), new("Value", 100, "F2"),
            new("Missing", 100), new("Effect", 100), new("Text", 100)];
        object?[] values = [0d, raw, double.NaN, double.PositiveInfinity, "alpha"];
        var row = new ResultRow(values);
        var order = new[] { 4, 1, 0, 2, 3 };
        var snapshot = TabularExportSnapshot.Create(columns, [row], order);
        values[1] = 999d; columns[1] = new("Changed", 1); order[0] = 0;
        Assert.Equal(new[] { "Text", "Value", "p", "Missing", "Effect" }, snapshot.Columns);
        var exported = Assert.Single(snapshot.Rows);
        Assert.Equal("alpha", exported[0]);
        Assert.Equal(raw, Assert.IsType<double>(exported[1]));
        Assert.Equal("<5e-324", exported[2]);
        Assert.Null(exported[3]);
        Assert.Equal("Infinity", exported[4]);
    }

    [Fact]
    public void InvalidColumnMappingFailsBeforeAFileCanBeSelectedOrWritten()
    {
        ResultColumn[] columns = [new("A", 100), new("B", 100)];
        Assert.Throws<ArgumentException>(() => TabularExportSnapshot.Create(columns, [new([1])], [0]));
        Assert.Throws<ArgumentException>(() => TabularExportSnapshot.Create(columns, [new([1, 2])], [0, 0]));
        Assert.Throws<ArgumentException>(() => TabularExportSnapshot.Create(columns, [new([1, 2])], [2]));
    }
}
