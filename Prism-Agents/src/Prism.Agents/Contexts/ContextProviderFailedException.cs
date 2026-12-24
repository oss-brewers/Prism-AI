namespace Prism.Agents.Contexts;

/// <summary>A context provider registered with <see cref="ContextProviderFailure.FailRun"/> failed or took too long (design 07, section 4): the
/// stepper ends the run with <c>KnowledgeUnavailable</c>.</summary>
internal sealed class ContextProviderFailedException : Exception
{
    public ContextProviderFailedException(string key, string message, Exception? inner)
        : base(message, inner)
    {
        Key = key;
    }

    /// <summary>The provider's key.</summary>
    public string Key { get; }
}
