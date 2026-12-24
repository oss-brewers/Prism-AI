namespace Prism.Agents;

/// <summary>What a context provider's failure or timeout does to the run (design 07, section 4).</summary>
public enum ContextProviderFailure
{
    /// <summary>The run ends with <c>KnowledgeUnavailable</c>. The default.</summary>
    FailRun,

    /// <summary>The run goes on without the provider's context, and the step's request manifest and the log say so.</summary>
    Continue,
}
