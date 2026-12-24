using Microsoft.Extensions.Options;
using Prism.Agents.Security;
using Prism.Gateway.Hosting;
using PrismRag.Client;

namespace Prism.Agents.PrismRag;

/// <summary>Who a call to Prism-RAG acts as (design 07, section 6.3; CTX-5).</summary>
public enum PrismRagIdentityKind
{
    /// <summary>The run's user, with the user's own Prism-RAG token: Prism-RAG's dataset permissions and document access lists apply.</summary>
    User,

    /// <summary>The tenant's API key, the service identity: the key's own scope applies.</summary>
    TenantKey,
}

/// <summary>Makes the clients of a tenant's Prism-RAG (design 07, sections 6.1 to 6.3): over the outbound guard, which checks every connection to
/// the tenant's address (SEC-11), with the API version the generated client was made from (<c>/api/v1</c>), the tenant's workspace, the
/// retries of a read-only tool, and the identity of the call as its bearer credential. A client is made for one call of one run and disposed of
/// after it: none is shared between tenants or between users, and a user's token lives in no cache.</summary>
public sealed class PrismRagClientFactory
{
    private readonly IGuardedHttpClientFactory _guard;
    private readonly IServiceProvider _services;
    private readonly IOptions<PrismRagOptions> _options;

    /// <summary>Creates the factory.</summary>
    /// <param name="guard">The outbound guard's clients.</param>
    /// <param name="services">The host's services, for its secret provider.</param>
    /// <param name="options">The deployment's settings.</param>
    public PrismRagClientFactory(IGuardedHttpClientFactory guard, IServiceProvider services, IOptions<PrismRagOptions> options)
    {
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        _guard = guard;
        _services = services;
        _options = options;
    }

    /// <summary>A client of the tenant's Prism-RAG acting as a user, with the user's token.</summary>
    /// <param name="connection">The tenant's connection.</param>
    /// <param name="userToken">The user's Prism-RAG token.</param>
    /// <returns>The client; dispose of it after the call.</returns>
    public PrismRagClient CreateForUser(PrismRagConnection connection, string userToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(userToken);
        return Create(connection, userToken);
    }

    /// <summary>A client of the tenant's Prism-RAG acting as the tenant, with its API key fetched from the host's secret provider in the tenant's
    /// scope when the client is made.</summary>
    /// <param name="connection">The tenant's connection, which names its credential.</param>
    /// <param name="ct">Cancels the fetch of the key.</param>
    /// <returns>The client; dispose of it after the call.</returns>
    /// <exception cref="KnowledgeUnavailableException">The connection names no credential, or the key cannot be had (<c>refused</c>).</exception>
    public async ValueTask<PrismRagClient> CreateForTenantAsync(PrismRagConnection connection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.Credential is not { } reference)
        {
            throw new KnowledgeUnavailableException(KnowledgeFailureCause.Refused, $"The tenant '{connection.Tenant}' has no Prism-RAG credential to retrieve as the tenant.");
        }

        if (_services.GetService(typeof(ISecretProvider)) is not ISecretProvider secrets)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
                $"The tenant '{connection.Tenant}' names a Prism-RAG credential, and no ISecretProvider is registered. Call AddPrismGateway, whose provider reads .NET configuration, or register the host's own."));
        }

        SecretValue key;
        try
        {
            key = await secrets.GetAsync(new SecretReference(reference), connection.Tenant, ct);
        }
        catch (Exception failure) when (failure is not OperationCanceledException and not AgentException)
        {
            throw new KnowledgeUnavailableException(KnowledgeFailureCause.Refused, $"The Prism-RAG credential of the tenant '{connection.Tenant}' cannot be had: {failure.GetType().Name}.", failure);
        }

        return Create(connection, key.Reveal());
    }

    private PrismRagClient Create(PrismRagConnection connection, string bearer) => PrismRagClient.Create(new PrismRagClientOptions
    {
        BaseAddress = connection.Endpoint,
        ApiKey = bearer,
        Workspace = connection.Workspace,
        MaxRetries = _options.Value.MaxRetries,
        Transport = new GuardedTransport(_guard.CreateClient("prism-rag:" + connection.Tenant.Value)),
    });
}

/// <summary>The transport of a Prism-RAG client: each request is sent through a client of the outbound guard, as a copy, since a request is sent
/// once by each client that sends it. The response keeps the original request.</summary>
internal sealed class GuardedTransport(HttpClient guarded) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The copy shares the content and is not disposed of here: disposing of it would dispose of the content that a retry sends again.
        var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Content = request.Content, Version = request.Version, VersionPolicy = request.VersionPolicy };
        foreach (var header in request.Headers)
        {
            copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        var response = await guarded.SendAsync(copy, cancellationToken).ConfigureAwait(false);
        response.RequestMessage = request;
        return response;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            guarded.Dispose();
        }

        base.Dispose(disposing);
    }
}
