using System.Text.RegularExpressions;
using PrismRag.Abstractions.Common;

namespace PrismRag.Abstractions.Plugins;

/// <summary>How settled a plugin is. The host can refuse anything but stable plugins in production.</summary>
public enum PluginStability
{
    /// <summary>Supported and covered by its conformance kit.</summary>
    Stable = 0,

    /// <summary>Works, but its options or behaviour may still change.</summary>
    Preview = 1,

    /// <summary>For trying things out. No promise at all.</summary>
    Experimental = 2,
}

/// <summary>
/// The version of this contract assembly, and the rule that decides whether a plugin built against some
/// version of it can be loaded by this host.
/// </summary>
public static class ContractVersion
{
    /// <summary>
    /// The contract version this host implements, as major.minor: 2.0 since the ports of the carve-out were removed (C3.6).
    /// A plugin built for 1.x that implements only ports that stay still loads; one that implements a removed port is
    /// refused with where the port went (<see cref="PortId.Removed"/>).
    /// </summary>
    public const string Current = "2.2";

    /// <summary>Reads a contract version of the form major.minor. Nothing else is accepted.</summary>
    public static bool TryParse(string? text, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrEmpty(text) || text.Split('.').Length != 2 || !Version.TryParse(text, out var parsed))
        {
            return false;
        }

        version = parsed;
        return true;
    }

    /// <summary>
    /// True when a plugin built against <paramref name="pluginContractVersion"/> can run on a host that
    /// implements <paramref name="hostContractVersion"/>: the same major version and a minor version the host already
    /// has, or, on a 2.x host, any 1.x version, whose ports that stay are unchanged.
    /// </summary>
    public static bool IsCompatible(string? pluginContractVersion, string hostContractVersion = Current) =>
        TryParse(pluginContractVersion, out var plugin)
        && TryParse(hostContractVersion, out var host)
        && ((plugin.Major == host.Major && plugin.Minor <= host.Minor) || (host.Major == 2 && plugin.Major == 1));
}

/// <summary>What a plugin says about itself. The host reads it before it lets the plugin register anything.</summary>
public sealed partial record PluginManifest
{
    /// <summary>Lower-case, dot-separated and globally unique, for example <c>search.postgres</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown to administrators.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The version of the plugin itself.</summary>
    public required Version Version { get; init; }

    /// <summary>The contract version the plugin was built against, as major.minor.</summary>
    public required string ContractVersion { get; init; }

    /// <summary>The ports the plugin implements. At least one.</summary>
    public required IReadOnlyList<PortId> Implements { get; init; }

    /// <summary>How settled the plugin is.</summary>
    public PluginStability Stability { get; init; } = PluginStability.Stable;

    /// <summary>The SPDX identifier of the licence of the plugin and its mandatory dependencies.</summary>
    public string? License { get; init; }

    /// <summary>The ids of plugins that must be enabled for this one to work.</summary>
    public IReadOnlyList<string> RequiresPlugins { get; init; } = [];

    /// <summary>True when the plugin loads native code, which decides where the host may run it.</summary>
    public bool HasNativeDependencies { get; init; }

    /// <summary>The type the plugin's configuration section is bound to and validated as, if it has settings.</summary>
    public Type? OptionsType { get; init; }

    /// <summary>
    /// Checks what can be checked without loading anything else: the form of the id, the contract version,
    /// and that the plugin implements at least one port.
    /// </summary>
    public ValidationOutcome Validate()
    {
        var issues = new List<ValidationIssue>();

        if (!IsValidId(Id))
        {
            issues.Add(new ValidationIssue(nameof(Id), "A plugin id is lower-case words separated by dots, for example 'search.postgres'."));
        }

        if (string.IsNullOrWhiteSpace(DisplayName))
        {
            issues.Add(new ValidationIssue(nameof(DisplayName), "A plugin needs a display name."));
        }

        if (!Plugins.ContractVersion.TryParse(ContractVersion, out _))
        {
            issues.Add(new ValidationIssue(nameof(ContractVersion), "The contract version must have the form major.minor, for example '1.0'."));
        }

        if (Implements is null || Implements.Count == 0)
        {
            issues.Add(new ValidationIssue(nameof(Implements), "A plugin must implement at least one port."));
        }

        return issues.Count == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid([.. issues]);
    }

    /// <summary>True when the text has the form of a plugin id: lower-case words, hyphenated at will, with at least one dot between them.</summary>
    public static bool IsValidId(string? id) => !string.IsNullOrEmpty(id) && IdPattern().IsMatch(id);

    // Words of lower-case letters and digits, hyphenated at will, with at least one dot between them.
    [GeneratedRegex(@"^[a-z][a-z0-9]*(?:-[a-z0-9]+)*(?:\.[a-z0-9]+(?:-[a-z0-9]+)*)+$")]
    private static partial Regex IdPattern();
}

/// <summary>
/// Marks the entry point of a plugin assembly, so that the loader finds it without looking at every type:
/// <c>[assembly: PrismRagPlugin(typeof(MyPlugin))]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class PrismRagPluginAttribute(Type pluginType) : Attribute
{
    /// <summary>The type that implements <see cref="IPrismRagPlugin"/>.</summary>
    public Type PluginType { get; } = pluginType;
}
