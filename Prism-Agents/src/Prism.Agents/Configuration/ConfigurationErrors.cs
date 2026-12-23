using System.Globalization;

namespace Prism.Agents.Configuration;

/// <summary>Helpers that word a validation failure: the key, the value found, and what would be valid (design 01, section 7; EXT-3).</summary>
internal static class ConfigurationErrors
{
    public static string Key(string prefix, string name) => string.IsNullOrEmpty(prefix) ? name : $"{prefix}:{name}";

    public static string Show(object? value) => value switch
    {
        null => "empty",
        string s => $"'{s}'",
        TimeSpan t => t.ToString("c", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "empty",
    };
}
