using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Storage;
using Prism.Gateway;

namespace Prism.Agents.Models;

/// <summary>What one model call of a step reported (design 05, sections 5.3 and 6): the model that answered and the ones tried before it, the
/// attempts, the usage and cost, and how long the call took. It comes from the response alone.</summary>
/// <param name="Model">The model that answered, <c>connection/model</c>, where known.</param>
/// <param name="FailedOver">The models tried before it, in order.</param>
/// <param name="Attempts">The attempts sent to the model that answered.</param>
/// <param name="Usage">The usage and cost; a value not reported is null.</param>
/// <param name="Duration">From the start of the call to its end, the gateway's backoff included, where the gateway measured it.</param>
/// <param name="FromGateway">Whether the response came through Prism Gateway, which derived the cost.</param>
internal sealed record ModelCallReport(string? Model, IReadOnlyList<string> FailedOver, int Attempts, StepUsage Usage, TimeSpan? Duration, bool FromGateway)
{
    /// <summary>Whether a fallback model answered.</summary>
    public bool FellBack => FailedOver.Count > 0;
}

/// <summary>Reads a step's usage from the response of its model call (design 05, section 6; MDL-8). Prism Gateway attaches a
/// <see cref="ModelCallUsage"/> to every response, read with <c>GetGatewayUsage()</c>; a value the gateway did not report is unknown, never
/// zero. A response that did not come through the gateway is read from <see cref="ChatResponse.Usage"/>, with an unknown cost. Prism-Agents
/// holds no price and derives no cost.</summary>
internal static class StepUsageReader
{
    /// <summary>The report of a whole or assembled response.</summary>
    /// <param name="response">The response.</param>
    /// <returns>The report.</returns>
    public static ModelCallReport Read(ChatResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.GetGatewayUsage() is { } usage)
        {
            return From(usage);
        }

        var details = response.Usage;
        return new ModelCallReport(response.ModelId, [], 1, new StepUsage
        {
            InputTokens = details?.InputTokenCount,
            OutputTokens = details?.OutputTokenCount,
            CachedTokens = details?.CachedInputTokenCount,
            CacheWriteTokens = details?.AdditionalCounts?.TryGetValue(GatewayKeys.CacheWriteTokens, out var written) == true ? written : null,
            ReasoningTokens = details?.ReasoningTokenCount,
        }, null, false);
    }

    /// <summary>The report of the gateway's usage of one call.</summary>
    /// <param name="usage">The usage.</param>
    /// <returns>The report.</returns>
    public static ModelCallReport From(ModelCallUsage usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        var known = usage.TokensReported;
        return new ModelCallReport(usage.Model.ToString(), [.. usage.FailedOver.Select(m => m.ToString())], usage.Attempts, new StepUsage
        {
            InputTokens = known ? usage.InputTokens : null,
            OutputTokens = known ? usage.OutputTokens : null,
            CachedTokens = known ? usage.CachedInputTokens : null,
            CacheWriteTokens = known ? usage.CacheWriteTokens : null,
            ReasoningTokens = known ? usage.ReasoningTokens : null,
            Cost = usage.Cost,
            Currency = usage.Cost is null ? null : usage.Currency,
            PriceVersion = usage.PriceVersion,
        }, usage.Duration, true);
    }

    /// <summary>The journal's record of a step's response (design 02, section 6, T1), with the usage of the call.</summary>
    /// <param name="response">The response.</param>
    /// <param name="report">What the call reported.</param>
    /// <param name="agent">The agent that made the call.</param>
    /// <param name="startedAt">When the call started.</param>
    /// <param name="respondedAt">When the response was complete.</param>
    /// <param name="requestManifest">What the model was sent, where the step keeps it (OBS-6).</param>
    /// <returns>The record.</returns>
    public static ModelResponseRecord ToRecord(ChatResponse response, ModelCallReport report, string agent, DateTimeOffset startedAt, DateTimeOffset respondedAt,
        JsonElement? requestManifest = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(report);
        return new ModelResponseRecord
        {
            AgentName = agent,
            Model = report.Model,
            Response = JsonSerializer.SerializeToElement(response, AIJsonUtilities.DefaultOptions.GetTypeInfo<ChatResponse>()),
            FinishReason = response.FinishReason?.Value,
            Usage = report.Usage,
            Attempts = Math.Max(report.Attempts, 1),
            FailedOver = report.FellBack,
            RequestManifest = requestManifest,
            StartedAt = startedAt,
            RespondedAt = respondedAt,
        };
    }

    /// <summary>A recorded response as a new object, so that the function-invoking client never sees one an earlier segment saw (WP-0.5).</summary>
    /// <param name="record">The record.</param>
    /// <returns>The response.</returns>
    public static ChatResponse ToResponse(ModelResponseRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record.Response.Deserialize(AIJsonUtilities.DefaultOptions.GetTypeInfo<ChatResponse>())
            ?? throw new InvalidOperationException("The journal holds an empty response.");
    }
}
