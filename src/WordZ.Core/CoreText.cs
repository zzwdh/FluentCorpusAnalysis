using System.Globalization;

namespace WordZ.Core;

/// <summary>Allows the native host to localize user-facing diagnostics without coupling the analysis engine to UI assemblies.</summary>
public static class CoreText
{
    public static Func<string, string, object?[], string>? Localize { get; set; }

    public static string Text(string chinese, string english, params object?[] arguments)
        => Localize is { } localize ? localize(chinese, english, arguments)
            : arguments.Length == 0 ? english : string.Format(CultureInfo.InvariantCulture, english, arguments);
}
