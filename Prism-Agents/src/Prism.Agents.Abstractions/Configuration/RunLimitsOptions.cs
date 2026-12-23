namespace Prism.Agents;

/// <summary>The limits of a run as settings (design 04, section 6; AGT-4). Every limit is finite and positive; only the cost may be
/// left unset. The defaults are the design's.</summary>
public class RunLimitsOptions
{
    /// <summary>The most steps a run takes. Default: 25.</summary>
    public int MaxSteps { get; set; } = 25;

    /// <summary>The most input and output tokens over the whole tree of runs. Default: 200,000.</summary>
    public long MaxTokens { get; set; } = 200_000;

    /// <summary>The most a run may cost, in the deployment's currency; null where no price is set. Default: null.</summary>
    public decimal? MaxCost { get; set; }

    /// <summary>The most time a run spends running; time parked is not counted. Default: 10 minutes.</summary>
    public TimeSpan MaxActiveTime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The most tool calls in one step. Default: 16.</summary>
    public int MaxToolCallsPerStep { get; set; } = 16;

    /// <summary>The most tool calls that run at once. Default: 4.</summary>
    public int MaxParallelToolCalls { get; set; } = 4;

    /// <summary>The most levels of delegation. Default: 3.</summary>
    public int MaxDepth { get; set; } = 3;

    /// <summary>The most agents in one tree of runs. Default: 8.</summary>
    public int MaxAgents { get; set; } = 8;

    /// <summary>How many times in a row the same tool may be called with the same arguments before the run ends. Default: 3.</summary>
    public int RepeatedCallLimit { get; set; } = 3;

    /// <summary>The most attempts to repair output that does not match its schema. Default: 2.</summary>
    public int MaxOutputRepairs { get; set; } = 2;
}
