using System.Text.RegularExpressions;
using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Redaction</c> and <c>Prism:Agents:Files</c> (design 02, section 9; design 10, section 15).</summary>
internal static partial class ContentOptionsValidator
{
    public const string RedactionSection = PrismAgentsOptions.SectionName + ":Redaction";

    public const string FilesSection = PrismAgentsOptions.SectionName + ":Files";

    public static IEnumerable<ConfigurationError> CollectRedaction(RedactionOptions? options, string prefix)
    {
        if (options is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, prefix, "The section is empty.", "Remove the null value, or give the section its settings.");
        }
    }

    public static IEnumerable<ConfigurationError> CollectFiles(FilesOptions? options, string prefix)
    {
        if (options is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, prefix, "The section is empty.", "Remove the null value, or give the section its settings.");
            yield break;
        }

        if (options.MaxFileBytes <= 0)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.MaxFileBytes)), $"The largest file is {Show(options.MaxFileBytes)} bytes, which is not above zero.",
                "Set it above zero, such as 67108864 (64 MiB).");
        }

        if (options.MaxModelPartBytes <= 0)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.MaxModelPartBytes)),
                $"The largest part of an input that goes to a model is {Show(options.MaxModelPartBytes)} bytes, which is not above zero.", "Set it above zero, such as 20971520 (20 MiB).");
        }

        if (options.MaxRunBytes < options.MaxFileBytes)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.MaxRunBytes)),
                $"The files of a run may hold {Show(options.MaxRunBytes)} bytes, fewer than one file may ({Show(options.MaxFileBytes)}).",
                "Set it at least to MaxFileBytes, such as 268435456 (256 MiB).");
        }

        if (options.MaxTenantBytes is { } tenant && tenant < options.MaxFileBytes)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.MaxTenantBytes)),
                $"The files of a tenant may hold {Show(tenant)} bytes, fewer than one file may ({Show(options.MaxFileBytes)}).",
                "Set it at least to MaxFileBytes, or leave it unset for no limit.");
        }

        if (options.AllowedMediaTypes is null || options.AllowedMediaTypes.Any(t => t is null || !MediaType().IsMatch(t)))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.AllowedMediaTypes)),
                "The list holds a value that is not a media type such as text/csv or a range such as image/*.", "Name each media type as type/subtype, or type/*; leave the list empty to allow every type.");
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9!#$&^_.+-]*/(\*|[A-Za-z0-9][A-Za-z0-9!#$&^_.+-]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex MediaType();
}
