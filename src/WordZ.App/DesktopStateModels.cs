using System.Text.Json;

namespace WordZ.App;

internal sealed record DesktopActivationRequest(string[] Files, string? Route = null, string? TaskId = null)
{
    public static bool IsKnownRoute(string? route) => route is "library" or "frequency" or "kwic" or "plot" or "locator"
        or "ngram" or "cluster" or "collocate" or "compare" or "keyword" or "chi" or "settings" or "glossary";

    public static DesktopActivationRequest FromNotification(string? arguments)
    {
        string? route = null, task = null;
        foreach (var part in (arguments ?? "").Split([';', '&'], StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2) continue;
            try
            {
                var value = Uri.UnescapeDataString(pair[1]);
                if (pair[0] == "route" && IsKnownRoute(value)) route = value;
                if (pair[0] == "task" && Guid.TryParseExact(value, "N", out var id)) task = id.ToString("N");
            }
            catch (UriFormatException) { }
        }
        return new([], route, task);
    }
}

internal sealed record DesktopNotificationTarget(string TaskId, string Route, DateTimeOffset Created);

internal static class DesktopStateFile
{
    public static T? Read<T>(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : default; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return default; }
    }

    public static void Write<T>(string path, T value)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value));
        File.Move(temporary, path, true);
    }
}

internal sealed record DesktopWorkloadSnapshot(int Concurrency, bool Efficiency, bool HighPerformance, int BatchDelayMilliseconds);
