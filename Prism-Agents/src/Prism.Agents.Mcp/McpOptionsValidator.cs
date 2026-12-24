using Microsoft.Extensions.Options;

namespace Prism.Agents.Mcp;

/// <summary>Checks <c>Prism:Agents:Mcp</c> when the host starts (design 11, section 8): every failure names its key.</summary>
internal sealed class McpOptionsValidator : IValidateOptions<McpOptions>
{
    public ValidateOptionsResult Validate(string? name, McpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        void Positive(TimeSpan value, string key)
        {
            if (value <= TimeSpan.Zero)
            {
                failures.Add($"{McpOptions.SectionName}:{key} must be positive.");
            }
        }

        Positive(options.IdleTimeout, nameof(McpOptions.IdleTimeout));
        Positive(options.ToolListRefresh, nameof(McpOptions.ToolListRefresh));
        Positive(options.ConnectTimeout, nameof(McpOptions.ConnectTimeout));
        Positive(options.ReaperInterval, nameof(McpOptions.ReaperInterval));
        if (options.ConnectTimeout > TimeSpan.FromMinutes(5))
        {
            failures.Add($"{McpOptions.SectionName}:{nameof(McpOptions.ConnectTimeout)} must be at most 5 minutes.");
        }

        if (options.MaxConnectionsPerTenant < 1)
        {
            failures.Add($"{McpOptions.SectionName}:{nameof(McpOptions.MaxConnectionsPerTenant)} must be at least 1.");
        }

        if (options.MaxDescriptionLength is < 64 or > 8192)
        {
            failures.Add($"{McpOptions.SectionName}:{nameof(McpOptions.MaxDescriptionLength)} must be between 64 and 8192.");
        }

        if (options.AllowStdio && options.StdioCommands.Any(string.IsNullOrWhiteSpace))
        {
            failures.Add($"{McpOptions.SectionName}:{nameof(McpOptions.StdioCommands)} holds an empty command.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
