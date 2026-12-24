using Microsoft.Extensions.AI;
using Prism.Gateway;

namespace Prism.Agents.Models;

/// <summary>Writes an agent's <see cref="ModelParameters"/> onto the <see cref="ChatOptions"/> of a call (design 05, section 4; MDL-7). Each
/// parameter that is set replaces the option's value; one that is not leaves it, so that a default of the gateway for the connection or the
/// model applies (GW-API-5). <see cref="ModelParameters.Additional"/> is passed through <see cref="ChatOptions.AdditionalProperties"/> by
/// name, for a provider package to read.</summary>
/// <remarks>What the models' descriptors do not support follows the descriptor: a reasoning effort for a model that does not declare
/// <see cref="ModelCapabilities.Reasoning"/>, or the prompt-caching hint (<see cref="GatewayKeys.PromptCacheHint"/>) for a route with a model
/// that does not declare <see cref="ModelCapabilities.PromptCaching"/>, is dropped with a warning: neither changes what the answer says, and
/// the gateway would refuse the hint. A reasoning effort that names no effort is refused, because it cannot be written at all.</remarks>
internal static class ModelParameterMapper
{
    /// <summary>The options of a call with the parameters written on.</summary>
    /// <param name="parameters">The parameters in effect.</param>
    /// <param name="options">The options to start from; they are not changed. New options when null.</param>
    /// <param name="route">The descriptors of the models that could answer, the target first; none when unknown, and then nothing is dropped.</param>
    /// <returns>The options, and a warning for each parameter that was dropped.</returns>
    /// <exception cref="AgentException"><c>configuration.invalid</c>: the reasoning effort names no effort.</exception>
    public static (ChatOptions Options, IReadOnlyList<string> Warnings) Map(ModelParameters parameters, ChatOptions? options, IReadOnlyList<ModelDescriptor> route)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(route);
        var mapped = options?.Clone() ?? new ChatOptions();
        var warnings = new List<string>();
        mapped.Temperature = parameters.Temperature ?? mapped.Temperature;
        mapped.TopP = parameters.TopP ?? mapped.TopP;
        mapped.MaxOutputTokens = parameters.MaxOutputTokens ?? mapped.MaxOutputTokens;
        mapped.Seed = parameters.Seed ?? mapped.Seed;
        if (parameters.StopSequences is { } stops)
        {
            mapped.StopSequences = [.. stops];
        }

        if (parameters.ReasoningEffort is { } name)
        {
            var effort = ParseEffort(name) ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
                $"The reasoning effort '{name}' names no effort. Use one of: {string.Join(", ", Enum.GetNames<ReasoningEffort>())}."));
            if (route.FirstOrDefault(m => !m.Has(ModelCapabilities.Reasoning)) is { } plain)
            {
                warnings.Add($"The reasoning effort '{name}' is dropped: the model {plain.Reference} does not declare reasoning.");
            }
            else
            {
                mapped.Reasoning = new ReasoningOptions { Effort = effort, Output = mapped.Reasoning?.Output };
            }
        }

        foreach (var (key, value) in parameters.Additional)
        {
            if (string.Equals(key, GatewayKeys.PromptCacheHint, StringComparison.Ordinal)
                && route.FirstOrDefault(m => !m.Has(ModelCapabilities.PromptCaching)) is { } uncached)
            {
                warnings.Add($"The prompt-caching hint is dropped: the model {uncached.Reference} does not declare prompt caching.");
                continue;
            }

            (mapped.AdditionalProperties ??= [])[key] = value;
        }

        return (mapped, warnings);
    }

    /// <summary>A reasoning effort by name, case ignored; null for a name that is no effort.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The effort.</returns>
    public static ReasoningEffort? ParseEffort(string name) =>
        !string.IsNullOrEmpty(name) && name.All(char.IsAsciiLetter) && Enum.TryParse<ReasoningEffort>(name, ignoreCase: true, out var effort) && Enum.IsDefined(effort)
            ? effort
            : null;
}
