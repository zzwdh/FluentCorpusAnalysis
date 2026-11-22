using WordZ.App;

namespace WordZ.Diagnostics.Tests;

public sealed class PlotPreferencesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "corpusanalysis-plot-test-" + Guid.NewGuid().ToString("N"));

    public PlotPreferencesTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public void LegacyInstallWithoutPlotSettingsUsesReadableDefaults()
    {
        var actual = PlotPreferences.Load(_directory);
        Assert.Equal(10, actual.Bins);
        Assert.Equal("independent", actual.Scale);
        Assert.True(actual.ShowLegend);
        Assert.True(actual.ShowTicks);
        Assert.Empty(actual.HiddenQueries);
    }

    [Theory]
    [InlineData("{ damaged")]
    [InlineData("{\"Bins\":\"many\"}")]
    [InlineData("null")]
    public void InvalidFileFallsBackWithoutDestroyingRecoverablePreferences(string damaged)
    {
        var path = Path.Combine(_directory, "plot-preferences.json");
        File.WriteAllText(path, damaged);
        Assert.Equal(10, PlotPreferences.Load(_directory).Bins);
        Assert.Equal(damaged, File.ReadAllText(path));
    }

    [Fact]
    public void UntrustedStoredValuesAreBoundedBeforeTheyReachRendering()
    {
        File.WriteAllText(Path.Combine(_directory, "plot-preferences.json"),
            """{"Display":99,"Sort":-4,"Bins":1000000,"LayerHeight":-2,"LineWidth":100,"LabelSize":1000,"Scale":"unknown","Palette":null,"PositionUnit":null,"HiddenQueries":null}""");
        var actual = PlotPreferences.Load(_directory);
        Assert.Equal(2, actual.Display);
        Assert.Equal(0, actual.Sort);
        Assert.Equal(100, actual.Bins);
        Assert.Equal(24, actual.LayerHeight);
        Assert.Equal(5, actual.LineWidth);
        Assert.Equal(22, actual.LabelSize);
        Assert.Equal("independent", actual.Scale);
        Assert.Equal("default", actual.Palette);
        Assert.Equal("percent", actual.PositionUnit);
        Assert.Empty(actual.HiddenQueries);
    }

    [Fact]
    public void SavingNonfiniteControlValuesProducesUsableJson()
    {
        (new PlotPreferences { LayerHeight = double.NaN, LineWidth = double.PositiveInfinity, LabelSize = double.NegativeInfinity }).Save(_directory);
        var actual = PlotPreferences.Load(_directory);
        Assert.Equal(32, actual.LayerHeight);
        Assert.Equal(2, actual.LineWidth);
        Assert.Equal(14, actual.LabelSize);
        Assert.False(File.Exists(Path.Combine(_directory, "plot-preferences.json.tmp")));
    }

    [Fact]
    public void ReopenPreservesViewAndStyleWithoutChangingInterfacePreferences()
    {
        var settings = new AppSettings { Theme = "dark", Language = "zh-CN" };
        settings.Save(_directory);
        (new PlotPreferences
        {
            Display = 1, Sort = 2, Bins = 24, EqualLength = false, Scale = "shared", Palette = "accessible",
            LayerHeight = 64, LineWidth = 3, LabelSize = 18, ShowLegend = false, ShowTicks = false,
            PositionUnit = "token", HiddenQueries = ["alpha", "beta", "alpha", " "]
        }).Save(_directory);
        var actual = PlotPreferences.Load(_directory);
        Assert.Equal(1, actual.Display);
        Assert.Equal(2, actual.Sort);
        Assert.Equal(24, actual.Bins);
        Assert.False(actual.EqualLength);
        Assert.Equal("shared", actual.Scale);
        Assert.Equal("accessible", actual.Palette);
        Assert.Equal(64, actual.LayerHeight);
        Assert.Equal(3, actual.LineWidth);
        Assert.Equal(18, actual.LabelSize);
        Assert.False(actual.ShowLegend);
        Assert.False(actual.ShowTicks);
        Assert.Equal("token", actual.PositionUnit);
        Assert.Equal(new[] { "alpha", "beta" }, actual.HiddenQueries);
        Assert.Equal(settings, AppSettings.Load(_directory));
    }

    public void Dispose() => Directory.Delete(_directory, true);
}
