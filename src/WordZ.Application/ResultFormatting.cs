using System.Globalization;

namespace WordZ.Workflows;

public static class ResultFormatting
{
    public const string PValueFormat = "p-value";
    public static string FormatCell(object? value, string? format)
    {
        if (value is null) return "—";
        if (value is double number)
        {
            if (double.IsNaN(number)) return "—";
            if (double.IsNegativeInfinity(number)) return "−∞";
            if (double.IsPositiveInfinity(number)) return "+∞";
            if (format == PValueFormat) return FormatPValue(number);
            return number.ToString(format ?? (number != 0 && Math.Abs(number) < .0001 ? "0.####E+0" : "0.####"), CultureInfo.CurrentCulture);
        }
        return Convert.ToString(value, CultureInfo.CurrentCulture) ?? "";
    }

    public static string FormatPValue(double value)
    {
        if (!double.IsFinite(value) || value < 0 || value > 1) return "—";
        return value == 0 ? "<5e-324" : value.ToString("G10", CultureInfo.CurrentCulture);
    }

    public static object? ExportCellValue(object? value, ResultColumn column)
    {
        if (value is double number)
        {
            if (double.IsNaN(number)) return null;
            if (double.IsNegativeInfinity(number)) return "-Infinity";
            if (double.IsPositiveInfinity(number)) return "Infinity";
            if (column.Format == PValueFormat && number == 0) return "<5e-324";
        }
        return value;
    }

}
