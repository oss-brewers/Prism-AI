namespace Prism.Agents;

/// <summary>The limits of a run (design 04, section 6; AGT-4). Every limit is finite; only the cost may be left unset, where no price is set.
/// The deployment sets a ceiling for each (<c>Prism:Agents:Limits:Ceiling</c>), a tenant may lower it, an agent sets its own values and a
/// request may override them, and nothing exceeds the ceiling above it.</summary>
public sealed record RunLimits
{
    /// <summary>The design's defaults: 25 steps, 200,000 tokens, no cost budget, 10 minutes of active time, 16 tool calls in a step, 4 at once,
    /// 3 levels, 8 agents, 3 repeated calls, 2 repairs.</summary>
    public static RunLimits Default { get; } = new();

    /// <summary>The most steps a run takes. Default: 25.</summary>
    public int MaxSteps { get; init; } = 25;

    /// <summary>The most input and output tokens, over the whole tree of runs. Default: 200,000.</summary>
    public long MaxTokens { get; init; } = 200_000;

    /// <summary>The most a run may cost, in the deployment's currency; null where no price is set. Default: null.</summary>
    public decimal? MaxCost { get; init; }

    /// <summary>The most time a run spends running; time parked is not counted. Default: 10 minutes.</summary>
    public TimeSpan MaxActiveTime { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>The most tool calls in one step. Default: 16.</summary>
    public int MaxToolCallsPerStep { get; init; } = 16;

    /// <summary>The most tool calls that run at once. Default: 4.</summary>
    public int MaxParallelToolCalls { get; init; } = 4;

    /// <summary>The most levels of delegation. Default: 3.</summary>
    public int MaxDepth { get; init; } = 3;

    /// <summary>The most agents in one tree of runs. Default: 8.</summary>
    public int MaxAgents { get; init; } = 8;

    /// <summary>How many times in a row the same tool may be called with the same arguments before the run ends. Default: 3.</summary>
    public int RepeatedCallLimit { get; init; } = 3;

    /// <summary>The most attempts to repair output that does not match its schema. Default: 2.</summary>
    public int MaxOutputRepairs { get; init; } = 2;

    /// <summary>The limits of a settings section, such as the deployment's defaults or its ceiling.</summary>
    /// <param name="options">The settings.</param>
    /// <returns>The limits.</returns>
    public static RunLimits FromOptions(RunLimitsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new RunLimits
        {
            MaxSteps = options.MaxSteps,
            MaxTokens = options.MaxTokens,
            MaxCost = options.MaxCost,
            MaxActiveTime = options.MaxActiveTime,
            MaxToolCallsPerStep = options.MaxToolCallsPerStep,
            MaxParallelToolCalls = options.MaxParallelToolCalls,
            MaxDepth = options.MaxDepth,
            MaxAgents = options.MaxAgents,
            RepeatedCallLimit = options.RepeatedCallLimit,
            MaxOutputRepairs = options.MaxOutputRepairs,
        };
    }

    /// <summary>These limits narrowed to a ceiling: each limit is the lower of the two, and a cost ceiling applies where these set none. A
    /// ceiling narrows and never widens.</summary>
    /// <param name="ceiling">The ceiling.</param>
    /// <returns>The narrowed limits.</returns>
    public RunLimits NarrowTo(RunLimits ceiling)
    {
        ArgumentNullException.ThrowIfNull(ceiling);
        return new RunLimits
        {
            MaxSteps = Math.Min(MaxSteps, ceiling.MaxSteps),
            MaxTokens = Math.Min(MaxTokens, ceiling.MaxTokens),
            MaxCost = (MaxCost, ceiling.MaxCost) switch
            {
                ({ } mine, { } top) => Math.Min(mine, top),
                (null, { } top) => top,
                var (mine, _) => mine,
            },
            MaxActiveTime = MaxActiveTime < ceiling.MaxActiveTime ? MaxActiveTime : ceiling.MaxActiveTime,
            MaxToolCallsPerStep = Math.Min(MaxToolCallsPerStep, ceiling.MaxToolCallsPerStep),
            MaxParallelToolCalls = Math.Min(MaxParallelToolCalls, ceiling.MaxParallelToolCalls),
            MaxDepth = Math.Min(MaxDepth, ceiling.MaxDepth),
            MaxAgents = Math.Min(MaxAgents, ceiling.MaxAgents),
            RepeatedCallLimit = Math.Min(RepeatedCallLimit, ceiling.RepeatedCallLimit),
            MaxOutputRepairs = Math.Min(MaxOutputRepairs, ceiling.MaxOutputRepairs),
        };
    }
}
