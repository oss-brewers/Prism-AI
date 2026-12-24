using Microsoft.Extensions.Options;
using Prism.Agents.Tenancy;
using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Tenancy</c> (design 09, sections 1 and 5).</summary>
internal sealed class TenancyOptionsValidator : IValidateOptions<TenancyOptions>
{
    public const string Section = PrismAgentsOptions.SectionName + ":Tenancy";

    public ValidateOptionsResult Validate(string? name, TenancyOptions options) => PrismAgentsOptionsValidator.ToResult(Collect(options, Section));

    public static IEnumerable<ConfigurationError> Collect(TenancyOptions? options, string prefix)
    {
        if (options is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, prefix, "The section is empty.", "Remove the null value, or give the section its settings.");
            yield break;
        }

        if (!Enum.IsDefined(options.Mode))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.Mode)), $"The mode is {Show(options.Mode)}, which is not a tenancy mode.",
                "Set it to Resolver, with an ITenantResolver of the host, or to SingleTenant.");
        }

        if (TenantReason(options.DefaultTenant) is { } reason)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.DefaultTenant)), $"The tenant is {Show(options.DefaultTenant)}. {reason}",
                "Set it to at most 128 letters, digits, hyphens, underscores and dots, such as 'default'.");
        }

        if (options.DeletionGrace < TimeSpan.Zero)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.DeletionGrace)), $"The grace period is {Show(options.DeletionGrace)}, which is negative.",
                "Set it to zero or more, such as 7.00:00:00 for seven days.");
        }

        if (options.SettingsCacheExpiry <= TimeSpan.Zero)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.SettingsCacheExpiry)), $"The expiry is {Show(options.SettingsCacheExpiry)}, which is not positive.",
                "Set it above zero, such as 00:00:30.");
        }

        if (options.DeletionDeadline <= options.DeletionGrace || options.DeletionDeadline <= TimeSpan.Zero)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.DeletionDeadline)),
                $"The deadline is {Show(options.DeletionDeadline)}, which is not longer than the grace period of {Show(options.DeletionGrace)} ({Key(prefix, nameof(options.DeletionGrace))}).",
                "Set it longer than the grace period, such as 30.00:00:00 for thirty days.");
        }
    }

    private static string? TenantReason(string? value)
    {
        try
        {
            _ = TenantId.Parse(value!);
            return null;
        }
        catch (Exception exception) when (exception is FormatException or ArgumentNullException)
        {
            return exception.Message;
        }
    }
}
