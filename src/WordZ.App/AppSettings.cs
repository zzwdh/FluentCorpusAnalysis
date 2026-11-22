using System.Text.Json;
using System.Text.Json.Serialization;

namespace WordZ.App;

internal sealed record AppSettings
{
    public string Theme { get; init; } = "system";
    public string ReadingDensity { get; init; } = "comfortable";
    public double ReadingFontSize { get; init; } = 14;
    public string Language { get; init; } = "system";
    public bool Animations { get; init; } = true;
    public bool AccessibilityMode { get; init; }
    public bool Notifications { get; init; } = true;
    public bool ReduceLoadOnBattery { get; init; } = true;
    public string PowerMode { get; init; } = "auto";
    public bool AutoCheckStoreUpdates { get; init; } = true;
    public bool AutomaticErrorReporting { get; init; } = true;
    public bool TelemetryEnabled { get; init; }
    [JsonIgnore] public bool NeedsRecovery { get; init; }

    public static AppSettings Load(string directory)
    {
        var path = Path.Combine(directory, "settings.json");
        try
        {
            var value = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path))
                ?? throw new JsonException("The settings file contains no settings object.");
            return value with { Theme = value.Theme is "light" or "dark" or "contrast" ? value.Theme : "system",
                ReadingDensity = value.ReadingDensity == "compact" ? "compact" : "comfortable",
                ReadingFontSize = double.IsFinite(value.ReadingFontSize) ? Math.Clamp(value.ReadingFontSize, 12, 20) : 14,
                Language = value.Language is "zh-CN" or "en-US" ? value.Language : "system",
                PowerMode = value.PowerMode is "saving" or "performance" ? value.PowerMode : "auto" };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Keep the original file so a malformed preference file never loses user data.
            return new() { AutomaticErrorReporting = false, TelemetryEnabled = false, NeedsRecovery = true };
        }
    }

    public string? Save(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "settings.json");
        string? recoveryCopy = null;
        if (NeedsRecovery)
        {
            recoveryCopy = Path.Combine(directory, $"settings.before-recovery-{DateTimeOffset.UtcNow:yyyyMMddTHHmmssfff}-{Guid.NewGuid():N}.json");
            try { File.Copy(path, recoveryCopy, overwrite: false); }
            catch (FileNotFoundException) { recoveryCopy = null; }
        }
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return recoveryCopy;
    }
}
