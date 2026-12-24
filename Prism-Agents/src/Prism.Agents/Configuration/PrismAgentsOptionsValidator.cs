using Microsoft.Extensions.Options;

namespace Prism.Agents.Configuration;

/// <summary>Validates every section of <c>Prism:Agents</c> and reports every failure at once, not the first only (design 01, section 7;
/// EXT-3). <see cref="Hosting.PrismAgentsStartupCheck"/> runs it when the host starts.</summary>
internal sealed class PrismAgentsOptionsValidator : IValidateOptions<PrismAgentsOptions>
{
    public ValidateOptionsResult Validate(string? name, PrismAgentsOptions options) => ToResult(Collect(options));

    public static IReadOnlyList<ConfigurationError> Collect(PrismAgentsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return
        [
            .. TenancyOptionsValidator.Collect(options.Tenancy, TenancyOptionsValidator.Section),
            .. LimitsOptionsValidator.Collect(options.Limits, LimitsOptionsValidator.Section),
            .. StoresOptionsValidator.Collect(options.Stores, StoresOptionsValidator.Section),
            .. SecurityOptionsValidator.CollectTools(options.Tools, SecurityOptionsValidator.ToolsSection),
            .. SandboxOptionsValidator.Collect(options.Sandbox, SandboxOptionsValidator.Section),
            .. SecurityOptionsValidator.CollectSecrets(options.Secrets, SecurityOptionsValidator.SecretsSection),
            .. OutboundHttpOptionsValidator.Collect(options.Http, OutboundHttpOptionsValidator.Section),
            .. RunHostOptionsValidator.Collect(options.RunHost, RunHostOptionsValidator.Section),
            .. QuotasOptionsValidator.Collect(options.Quotas, QuotasOptionsValidator.Section),
            .. SessionsOptionsValidator.Collect(options.Sessions, SessionsOptionsValidator.Section),
            .. ContentOptionsValidator.CollectRedaction(options.Redaction, ContentOptionsValidator.RedactionSection),
            .. ContentOptionsValidator.CollectFiles(options.Files, ContentOptionsValidator.FilesSection),
            .. ApprovalsOptionsValidator.Collect(options.Approvals, ApprovalsOptionsValidator.Section),
            .. TelemetryOptionsValidator.Collect(options.Telemetry, TelemetryOptionsValidator.Section),
            .. RetentionOptionsValidator.Collect(options.Retention, RetentionOptionsValidator.Section),
        ];
    }

    public static ValidateOptionsResult ToResult(IEnumerable<ConfigurationError> errors)
    {
        var messages = errors.Select(e => e.ToString()).ToList();
        return messages.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(messages);
    }
}
