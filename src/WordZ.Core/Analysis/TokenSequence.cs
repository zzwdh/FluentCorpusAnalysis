using System.Globalization;
using System.Text;
using System.Text.Json;

namespace WordZ.Core.Analysis;

/// <summary>Token boundaries are data; displayed spaces must never serve as sequence identity.</summary>
public static class TokenSequence
{
    public static string Key(IReadOnlyList<string> tokens)
    {
        var builder = new StringBuilder();
        foreach (var token in tokens)
            builder.Append(token.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(token);
        return builder.ToString();
    }

    public static string Display(IReadOnlyList<string> tokens) => string.Join(" ", tokens.Select(token =>
        token.Any(char.IsWhiteSpace) || token.StartsWith('"') ? JsonSerializer.Serialize(token) : token));

    public static string PatternKey(IReadOnlyList<string> tokens, IReadOnlyList<int> slots)
    {
        var positions = slots.ToHashSet();
        var canonical = slots.Count == 0 ? tokens : tokens.Select((token, position) => positions.Contains(position) ? "*" : token).ToArray();
        return Key(canonical) + "|" + string.Join(",", slots.Order());
    }

    public static IReadOnlyList<string> Capture(IEnumerable<string> tokens) => Array.AsReadOnly(tokens.ToArray());
}
