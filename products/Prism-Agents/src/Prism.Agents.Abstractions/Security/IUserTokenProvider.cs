using Prism.Agents.Tenancy;

namespace Prism.Agents.Security;

/// <summary>Supplies the token of a run's user for another service, such as the user's Prism-RAG access token (design 07, section 6.3; CTX-5).
/// The host implements it. A run that its request gave a token (<c>RunRequest.UserTokens</c>) uses that one while it runs in the process that
/// received it; a run that resumes elsewhere, or later, has none and asks this provider for a fresh one. A token is never stored: it is in no
/// journal, checkpoint or event.</summary>
public interface IUserTokenProvider
{
    /// <summary>A token of the user for an audience.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="user">The run's user.</param>
    /// <param name="audience">The service, such as <c>prism-rag</c>.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The token, or null when none can be had.</returns>
    ValueTask<string?> GetTokenAsync(TenantId tenant, RunPrincipal user, string audience, CancellationToken ct);
}

/// <summary>The tokens that a run's request carried (<c>RunRequest.UserTokens</c>), held in memory by the process that received the request,
/// for as long as the run has not ended there (design 07, section 6.3). Registered by <c>AddPrismAgents</c>.</summary>
public interface IRunTokens
{
    /// <summary>The token the run's request gave for an audience.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="audience">The service, such as <c>prism-rag</c>.</param>
    /// <returns>The token, or null.</returns>
    string? Find(TenantId tenant, RunId run, string audience);
}
