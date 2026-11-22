using WordZ.App;

namespace WordZ.Diagnostics.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void NewInstallEnablesErrorReportsAndLeavesUsageTelemetryOff()
    {
        using var data = new SettingsDirectory();
        var settings = AppSettings.Load(data.Path);
        Assert.True(settings.AutomaticErrorReporting);
        Assert.False(settings.TelemetryEnabled);
        Assert.Equal("system", settings.Language);
    }

    [Fact]
    public void ExistingSettingsKeepPreferencesAndReceiveDiagnosticsDefaults()
    {
        using var data = new SettingsDirectory();
        File.WriteAllText(System.IO.Path.Combine(data.Path, "settings.json"),
            """{"Theme":"dark","Language":"zh-CN","Notifications":false,"Animations":false}""");
        var settings = AppSettings.Load(data.Path);
        Assert.True(settings.AutomaticErrorReporting);
        Assert.False(settings.TelemetryEnabled);
        Assert.Equal("dark", settings.Theme);
        Assert.Equal("zh-CN", settings.Language);
        Assert.False(settings.Notifications);
        Assert.False(settings.Animations);
    }

    [Theory]
    [InlineData(false, false, "en-US")]
    [InlineData(true, false, "zh-CN")]
    [InlineData(false, true, "system")]
    [InlineData(true, true, "en-US")]
    public void IndependentChoicesSurviveSaveAndLanguageSwitch(bool errors, bool usage, string language)
    {
        using var data = new SettingsDirectory();
        var chosen = new AppSettings { AutomaticErrorReporting = errors, TelemetryEnabled = usage, Language = language };
        chosen.Save(data.Path);
        var reloaded = AppSettings.Load(data.Path);
        Assert.Equal(chosen, reloaded);
        (reloaded with { Language = language == "en-US" ? "zh-CN" : "en-US" }).Save(data.Path);
        var switched = AppSettings.Load(data.Path);
        Assert.Equal(errors, switched.AutomaticErrorReporting);
        Assert.Equal(usage, switched.TelemetryEnabled);
        Assert.False(File.Exists(System.IO.Path.Combine(data.Path, "settings.json.tmp")));
    }

    [Fact]
    public void MalformedSettingsArePreservedForRecovery()
    {
        using var data = new SettingsDirectory();
        var path = System.IO.Path.Combine(data.Path, "settings.json");
        const string damaged = "{ damaged preference file";
        File.WriteAllText(path, damaged);
        var settings = AppSettings.Load(data.Path);
        Assert.False(settings.AutomaticErrorReporting);
        Assert.False(settings.TelemetryEnabled);
        Assert.True(settings.NeedsRecovery);
        Assert.Equal(damaged, File.ReadAllText(path));
    }

    [Fact]
    public void NullSettingsRequireRecoveryAndNeverEnableDiagnostics()
    {
        using var data = new SettingsDirectory();
        File.WriteAllText(System.IO.Path.Combine(data.Path, "settings.json"), "null");
        var settings = AppSettings.Load(data.Path);
        Assert.True(settings.NeedsRecovery);
        Assert.False(settings.AutomaticErrorReporting);
        Assert.False(settings.TelemetryEnabled);
    }

    [Fact]
    public void UnreadableExistingSettingsKeepDiagnosticsOffAndCannotBeOverwritten()
    {
        using var data = new SettingsDirectory();
        var path = System.IO.Path.Combine(data.Path, "settings.json");
        const string original = "{\"AutomaticErrorReporting\":false,\"TelemetryEnabled\":false}";
        File.WriteAllText(path, original);
        AppSettings settings;
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            settings = AppSettings.Load(data.Path);
            Assert.True(settings.NeedsRecovery);
            Assert.False(settings.AutomaticErrorReporting);
            Assert.False(settings.TelemetryEnabled);
            Assert.Throws<IOException>(() => settings.Save(data.Path));
        }
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void SavingRecoveredPreferencesPreservesTheOriginalAndRetainsDisabledDiagnostics()
    {
        using var data = new SettingsDirectory();
        var path = System.IO.Path.Combine(data.Path, "settings.json");
        const string damaged = "{ broken preferences";
        File.WriteAllText(path, damaged);
        var settings = AppSettings.Load(data.Path) with { Theme = "dark" };
        var recoveryCopy = settings.Save(data.Path);
        Assert.NotNull(recoveryCopy);
        Assert.Equal(damaged, File.ReadAllText(recoveryCopy));
        var reopened = AppSettings.Load(data.Path);
        Assert.False(reopened.NeedsRecovery);
        Assert.Equal("dark", reopened.Theme);
        Assert.False(reopened.AutomaticErrorReporting);
        Assert.False(reopened.TelemetryEnabled);
        Assert.DoesNotContain("NeedsRecovery", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(data.Path, "*.tmp"));
    }

    [Fact]
    public void ReadingSettingsUpgradeWithoutOverwritingExistingChoices()
    {
        using var data = new SettingsDirectory();
        File.WriteAllText(System.IO.Path.Combine(data.Path, "settings.json"),
            """{"Theme":"dark","Language":"en-US","Animations":false}""");
        var actual = AppSettings.Load(data.Path);
        Assert.Equal("dark", actual.Theme);
        Assert.Equal("en-US", actual.Language);
        Assert.False(actual.Animations);
        Assert.Equal("comfortable", actual.ReadingDensity);
        Assert.Equal(14, actual.ReadingFontSize);
        (actual with { Theme = "contrast", ReadingDensity = "compact", ReadingFontSize = 18 }).Save(data.Path);
        var reopened = AppSettings.Load(data.Path);
        Assert.Equal("contrast", reopened.Theme);
        Assert.Equal("compact", reopened.ReadingDensity);
        Assert.Equal(18, reopened.ReadingFontSize);
        Assert.Equal("en-US", reopened.Language);
    }

    [Theory]
    [InlineData(-1, 12)]
    [InlineData(1000, 20)]
    public void InvalidReadingSizesAreBoundedAndUnknownDensityFallsBack(double stored, double expected)
    {
        using var data = new SettingsDirectory();
        File.WriteAllText(System.IO.Path.Combine(data.Path, "settings.json"),
            System.Text.Json.JsonSerializer.Serialize(new { ReadingFontSize = stored, ReadingDensity = "future-density" }));
        var actual = AppSettings.Load(data.Path);
        Assert.Equal(expected, actual.ReadingFontSize);
        Assert.Equal("comfortable", actual.ReadingDensity);
    }

    private sealed class SettingsDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "corpusanalysis-settings-test-" + Guid.NewGuid().ToString("N"));
        public SettingsDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }
}
