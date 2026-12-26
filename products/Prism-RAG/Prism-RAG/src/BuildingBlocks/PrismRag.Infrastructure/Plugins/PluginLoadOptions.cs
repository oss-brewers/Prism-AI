using Microsoft.Extensions.Configuration;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Infrastructure.Plugins;

/// <summary>
/// Thrown at start-up when the plugins cannot be loaded as configured. The message names the plugin or the
/// setting at fault, so that an operator can correct it without reading a stack trace.
/// </summary>
public sealed class PluginLoadException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PluginLoadException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public PluginLoadException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public PluginLoadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The plugin at fault, when one is.</summary>
    public string? PluginId { get; init; }

    /// <summary>The path of the setting at fault, when one is, for example <c>Prism:Rag:Plugins:BlobStore:Provider</c>.</summary>
    public string? Setting { get; init; }
}

/// <summary>Which plugins a host loads, read from <c>Prism:Rag:Plugins:Load</c>.</summary>
public sealed class PluginLoadOptions
{
    /// <summary>The configuration section these options are read from.</summary>
    public const string SectionPath = "Prism:Rag:Plugins:Load";

    private const int Sha256HexLength = 64;

    /// <summary>The ids of the plugins to load. A plugin that is present but not listed stays disabled.</summary>
    public IList<string> Enabled { get; } = [];

    /// <summary>
    /// The folder dynamically loaded plugins are read from, one sub-folder per plugin id. Null, the default,
    /// switches dynamic loading off. A relative path is taken from the content root of the host.
    /// </summary>
    public string? DynamicDirectory { get; set; }

    /// <summary>The SHA-256 hashes, in hexadecimal, of the plugin assemblies that may be loaded dynamically.</summary>
    public IList<string> AllowList { get; } = [];

    /// <summary>Reads the options from configuration.</summary>
    public static PluginLoadOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(SectionPath);
        var options = new PluginLoadOptions { DynamicDirectory = NullIfBlank(section[nameof(DynamicDirectory)]) };

        foreach (var id in Values(section.GetSection(nameof(Enabled))))
        {
            options.Enabled.Add(id);
        }

        foreach (var hash in Values(section.GetSection(nameof(AllowList))))
        {
            options.AllowList.Add(hash);
        }

        return options;
    }

    /// <summary>Checks the form of the ids and hashes, and that no plugin is listed twice.</summary>
    public ValidationOutcome Validate()
    {
        var issues = new List<ValidationIssue>();

        foreach (var id in Enabled.Where(id => !PluginManifest.IsValidId(id)))
        {
            issues.Add(new ValidationIssue($"{SectionPath}:{nameof(Enabled)}", $"'{id}' does not have the form of a plugin id, for example 'search.postgres'."));
        }

        foreach (var repeated in Enabled.GroupBy(id => id, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            issues.Add(new ValidationIssue($"{SectionPath}:{nameof(Enabled)}", $"'{repeated.Key}' is listed more than once."));
        }

        foreach (var hash in AllowList.Where(hash => hash.Length != Sha256HexLength || !hash.All(char.IsAsciiHexDigit)))
        {
            issues.Add(new ValidationIssue($"{SectionPath}:{nameof(AllowList)}", $"'{hash}' is not a SHA-256 hash of 64 hexadecimal digits."));
        }

        return issues.Count == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid([.. issues]);
    }

    private static IEnumerable<string> Values(IConfigurationSection section) =>
        section.GetChildren().Select(child => child.Value).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim());

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
