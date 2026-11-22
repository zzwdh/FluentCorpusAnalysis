using System.Text.Json;

namespace WordZ.App;

internal sealed record PlotPreferences
{
    public int Display { get; init; }
    public int Sort { get; init; }
    public int Bins { get; init; } = 10;
    public bool EqualLength { get; init; } = true;
    public string Scale { get; init; } = "independent";
    public string Palette { get; init; } = "default";
    public double LayerHeight { get; init; } = 32;
    public double LineWidth { get; init; } = 2;
    public double LabelSize { get; init; } = 14;
    public bool ShowLegend { get; init; } = true;
    public bool ShowTicks { get; init; } = true;
    public string PositionUnit { get; init; } = "percent";
    public string[] HiddenQueries { get; init; } = [];

    public PlotPreferences Normalize() => this with
    {
        Display = Math.Clamp(Display, 0, 2), Sort = Math.Clamp(Sort, 0, 6), Bins = Math.Clamp(Bins, 2, 100),
        Scale = Scale == "shared" ? "shared" : "independent",
        Palette = Palette is "accessible" or "monochrome" ? Palette : "default",
        LayerHeight = Bound(LayerHeight, 24, 96, 32), LineWidth = Bound(LineWidth, 1, 5, 2),
        LabelSize = Bound(LabelSize, 12, 22, 14), PositionUnit = PositionUnit == "token" ? "token" : "percent",
        HiddenQueries = (HiddenQueries ?? []).Where(q => !string.IsNullOrWhiteSpace(q) && q.Length <= 2048).Distinct(StringComparer.Ordinal).Take(32).ToArray()
    };

    private static double Bound(double value, double min, double max, double fallback)
        => double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    public static PlotPreferences Load(string directory)
    {
        try
        {
            var path = Path.Combine(directory, "plot-preferences.json");
            return File.Exists(path) ? (JsonSerializer.Deserialize<PlotPreferences>(File.ReadAllText(path)) ?? new()).Normalize() : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "plot-preferences.json");
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(Normalize(), new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, true);
    }
}
