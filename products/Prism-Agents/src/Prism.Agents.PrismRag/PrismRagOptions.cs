using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Prism.Agents.PrismRag;

/// <summary>The deployment's settings of the Prism-RAG connection, <c>Prism:Agents:PrismRag</c> (design 07, section 6). A tenant's address,
/// workspace and credential are its own settings (<c>TenantSettings.PrismRag</c>), never these.</summary>
public sealed class PrismRagOptions
{
    /// <summary>The configuration section: <c>Prism:Agents:PrismRag</c>.</summary>
    public const string SectionName = "Prism:Agents:PrismRag";

    /// <summary>How many more times a call refused with 429, 503 or 504 is sent, after the time Prism-RAG asks for: the policy of a read-only
    /// tool (design 07, section 6.8). Default: 2.</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>The time a call may take when neither the tenant nor the agent says. Default: 10 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The most characters of a passage or a chunk a tool's result holds; a longer one is cut with a marker. Default: 4,000.</summary>
    public int MaxPassageCharacters { get; set; } = 4_000;

    /// <summary>Reads the settings of a configuration section; a value that is absent or does not parse keeps its default, and the validator
    /// reports a value out of range.</summary>
    /// <param name="section">The section.</param>
    internal void Bind(IConfiguration section)
    {
        MaxRetries = int.TryParse(section[nameof(MaxRetries)], NumberStyles.Integer, CultureInfo.InvariantCulture, out var retries) ? retries : MaxRetries;
        Timeout = TimeSpan.TryParse(section[nameof(Timeout)], CultureInfo.InvariantCulture, out var timeout) ? timeout : Timeout;
        MaxPassageCharacters = int.TryParse(section[nameof(MaxPassageCharacters)], NumberStyles.Integer, CultureInfo.InvariantCulture, out var max) ? max : MaxPassageCharacters;
    }
}

/// <summary>Checks <see cref="PrismRagOptions"/> when the host starts.</summary>
internal sealed class PrismRagOptionsValidator : IValidateOptions<PrismRagOptions>
{
    public ValidateOptionsResult Validate(string? name, PrismRagOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();
        if (options.MaxRetries is < 0 or > 10)
        {
            errors.Add(string.Create(CultureInfo.InvariantCulture,
                $"{PrismRagOptions.SectionName}:MaxRetries is {options.MaxRetries}; set it from 0 to 10."));
        }

        if (options.Timeout <= TimeSpan.Zero || options.Timeout > TimeSpan.FromMinutes(5))
        {
            errors.Add($"{PrismRagOptions.SectionName}:Timeout is {options.Timeout}; set it above zero and at most five minutes.");
        }

        if (options.MaxPassageCharacters < 100)
        {
            errors.Add(string.Create(CultureInfo.InvariantCulture,
                $"{PrismRagOptions.SectionName}:MaxPassageCharacters is {options.MaxPassageCharacters}; set it to 100 or more."));
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
