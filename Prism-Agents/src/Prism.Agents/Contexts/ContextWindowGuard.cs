using System.Globalization;
using Microsoft.Extensions.AI;
using Prism.Gateway;

namespace Prism.Agents.Contexts;

/// <summary>The usable window of one model the step could be answered from (design 07, section 3): its context window less the maximum output,
/// and the counter that estimates a request for it.</summary>
/// <param name="Model">The model.</param>
/// <param name="Window">Its context window.</param>
/// <param name="Output">The tokens kept for the output.</param>
/// <param name="Counter">The counter for its tokenizer, or an estimate.</param>
internal sealed record ModelWindow(ModelDescriptor Model, int Window, int Output, ITokenCounter Counter)
{
    /// <summary>The tokens the request may take.</summary>
    public int Usable => Window - Output;

    /// <summary>The usable window less the guard's margin: none with an exact counter, a tenth with an estimate.</summary>
    public int Allowed => Counter.IsApproximate ? Usable - Margin : Usable;

    /// <summary>The guard's margin for this model.</summary>
    public int Margin => Counter.IsApproximate ? Math.Max(0, Usable / ContextWindowGuard.EstimateMarginDivisor) : 0;
}

/// <summary>The last line before a model call (design 07, section 3): a request that still exceeds the usable window of a model it could be
/// answered from, after the strategy, is refused before the call with <c>context.window_exceeded</c>, rather than sent and rejected. Where the
/// gateway has no counter for the model's tokenizer, the estimate is conservative and the guard keeps a margin of a tenth of the window.</summary>
internal static class ContextWindowGuard
{
    /// <summary>The share of the usable window kept as a margin with an estimated count: one part in this many.</summary>
    public const int EstimateMarginDivisor = 10;

    /// <summary>The windows of the models a step could be answered from that state a window.</summary>
    /// <param name="catalogue">The gateway's catalogue.</param>
    /// <param name="route">The models.</param>
    /// <param name="options">The options of the call.</param>
    /// <returns>The windows.</returns>
    public static IReadOnlyList<ModelWindow> WindowsOf(IModelCatalogue? catalogue, IReadOnlyList<ModelDescriptor> route, ChatOptions? options)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (catalogue is null)
        {
            return [];
        }

        return [.. route.Where(m => m.ContextWindow is not null)
            .Select(m => new ModelWindow(m, m.ContextWindow!.Value, options?.MaxOutputTokens ?? m.MaxOutputTokens ?? 0, catalogue.GetTokenCounter(m)))];
    }

    /// <summary>The largest estimate of a request over the models.</summary>
    /// <param name="windows">The windows.</param>
    /// <param name="messages">The messages.</param>
    /// <param name="options">The options.</param>
    /// <returns>The estimate.</returns>
    public static int Estimate(IReadOnlyList<ModelWindow> windows, IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        ArgumentNullException.ThrowIfNull(windows);
        var list = messages as IList<ChatMessage> ?? [.. messages];
        return windows.Count == 0 ? 0 : windows.Max(w => w.Counter.Count(list, options));
    }

    /// <summary>Refuses a request that does not fit a model it could be answered from.</summary>
    /// <param name="windows">The windows.</param>
    /// <param name="messages">The messages.</param>
    /// <param name="options">The options.</param>
    /// <exception cref="AgentException"><c>context.window_exceeded</c>.</exception>
    public static void Check(IReadOnlyList<ModelWindow> windows, IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        ArgumentNullException.ThrowIfNull(windows);
        var list = messages as IList<ChatMessage> ?? [.. messages];
        foreach (var window in windows)
        {
            var estimate = window.Counter.Count(list, options);
            if (estimate > window.Allowed)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ContextWindowExceeded,
                    string.Create(CultureInfo.InvariantCulture,
                        $"The request is estimated at {estimate} tokens, and the model {window.Model.Reference} has {window.Usable} of its window of {window.Window} for it, after {window.Output} for the output{(window.Margin > 0 ? $", less a margin of {window.Margin} since the count is an estimate" : string.Empty)}."),
                    metadata: new Dictionary<string, object?>
                    {
                        ["model"] = window.Model.Reference.ToString(),
                        ["estimate"] = estimate,
                        ["usable"] = window.Usable,
                        ["window"] = window.Window,
                        ["margin"] = window.Margin,
                        ["approximate"] = window.Counter.IsApproximate,
                    }));
            }
        }
    }
}
