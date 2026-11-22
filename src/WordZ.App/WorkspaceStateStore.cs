using System.Text.Json;

namespace WordZ.App;

/// <summary>Versioned, atomic local state. Corpus contents and calculated results are never serialized.</summary>
internal static class WorkspaceStateStore
{
    private const int CurrentVersion = 1;
    private const long MaximumBytes = 4 * 1024 * 1024;
    private sealed record Envelope<T>(int Version, T State);

    public static T? Load<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaximumBytes) return null;
            using var stream = File.OpenRead(path);
            var envelope = JsonSerializer.Deserialize<Envelope<T>>(stream);
            return envelope?.Version == CurrentVersion ? envelope.State : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null; // Preserve an unreadable file for recovery.
        }
    }

    /// <returns>True when the complete state was saved; false when the bounded fallback was saved.</returns>
    public static bool Save<T>(string path, T state, T? oversizedFallback = null) where T : class
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope<T>(CurrentVersion, state));
        var complete = true;
        if (bytes.LongLength > MaximumBytes && oversizedFallback is not null)
        {
            bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope<T>(CurrentVersion, oversizedFallback));
            complete = false;
        }
        if (bytes.LongLength > MaximumBytes) throw new InvalidOperationException("The saved workspace is too large.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        return complete;
    }
}
