namespace Prism.Agents.Security;

/// <summary>What an operation acts on, as an authorizer sees it (design 09, section 6): a kind and an identifier within the tenant.</summary>
/// <param name="Kind">The kind, such as <c>run</c> or <c>session</c>.</param>
/// <param name="Id">The identifier.</param>
public sealed record ResourceRef(string Kind, string Id)
{
    /// <summary>A run.</summary>
    /// <param name="run">The run.</param>
    /// <returns>The reference.</returns>
    public static ResourceRef Run(RunId run) => new("run", run.Value);

    /// <summary>A session.</summary>
    /// <param name="session">The session.</param>
    /// <returns>The reference.</returns>
    public static ResourceRef Session(SessionId session) => new("session", session.Value);
}
