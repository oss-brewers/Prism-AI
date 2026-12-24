using Microsoft.Extensions.Options;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Checks the settings of the Prism AI Workflow host when the host starts: each error names the key and the fix.</summary>
internal sealed class PrismWorkflowRunHostOptionsValidator : IValidateOptions<PrismWorkflowRunHostOptions>
{
    public ValidateOptionsResult Validate(string? name, PrismWorkflowRunHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();
        const string Section = PrismWorkflowRunHostOptions.SectionName;
        if (options.MaxAttempts < 1)
        {
            errors.Add($"{Section}:MaxAttempts is {options.MaxAttempts}; set it to 1 or more (3 by default).");
        }

        if (options.DrainGrace <= TimeSpan.Zero)
        {
            errors.Add($"{Section}:DrainGrace is {options.DrainGrace}; set it to a positive time, such as 00:00:20.");
        }

        if (options.ProjectionSweepInterval <= TimeSpan.Zero)
        {
            errors.Add($"{Section}:ProjectionSweepInterval is {options.ProjectionSweepInterval}; set it to a positive time, such as 00:00:05.");
        }

        if (options.VersionGrace <= TimeSpan.Zero)
        {
            errors.Add($"{PrismWorkflowRunHostOptions.VersionGraceKey} is {options.VersionGrace}; set it to a positive time, such as 00:15:00.");
        }

        if (options.VersionReportInterval <= TimeSpan.Zero || options.VersionReportInterval >= options.VersionGrace)
        {
            errors.Add($"{Section}:VersionReportInterval is {options.VersionReportInterval}; set it to a positive time shorter than {PrismWorkflowRunHostOptions.VersionGraceKey} ({options.VersionGrace}), such as 00:05:00, so that a version that is held is reported before its grace ends.");
        }

        if (options.HostInstance is { } instance && string.IsNullOrWhiteSpace(instance))
        {
            errors.Add($"{Section}:HostInstance is blank; remove it to use the machine and the process, or name this process.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
