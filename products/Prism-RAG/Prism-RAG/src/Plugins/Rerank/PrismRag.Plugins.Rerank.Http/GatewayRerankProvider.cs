using System.Globalization;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using Gateway = Prism.Gateway;
using Providers = Prism.Gateway.Providers;

namespace PrismRag.Plugins.Rerank.Http;

/// <summary>
/// The HTTP reranking client as Prism Gateway's reranking provider (C2.2, RAG-DEP-1): a connection of the provider
/// <c>rerank-http</c> names the endpoint, the dialect (<c>cohere</c>, <c>jina</c>, <c>voyage</c>, <c>tei</c>) and the
/// time-out; the gateway gives the credential and the guarded transport. Kept until the gateway ships a reranker of its own.
/// </summary>
public sealed class GatewayRerankProvider : Providers.IRerankModelProvider
{
    /// <summary>The provider's id, which a connection names.</summary>
    public const string ProviderId = "rerank-http";

    /// <summary>The connection setting that names the API's dialect.</summary>
    public const string DialectSetting = "dialect";

    /// <summary>The connection setting that limits a call, in seconds.</summary>
    public const string TimeoutSetting = "timeoutSeconds";

    /// <inheritdoc />
    public string Id => ProviderId;

    /// <inheritdoc />
    public IReadOnlySet<Gateway.ModelKind> Kinds { get; } = new HashSet<Gateway.ModelKind> { Gateway.ModelKind.Rerank };

    /// <inheritdoc />
    public Providers.ConnectionSchema Schema { get; } = new(
        [
            new Providers.ConnectionSetting(DialectSetting, "The API the endpoint speaks: cohere, jina, voyage or tei.", Required: false, Default: "cohere"),
            new Providers.ConnectionSetting(TimeoutSetting, "How long a call may take, in seconds.", Required: false, Default: "30"),
        ],
        CredentialRequired: false,
        DefaultEndpoint: null);

    /// <inheritdoc />
    public IReadOnlyList<Gateway.ModelDescriptor> DescribeKnownModels(string connection) => [];

    /// <inheritdoc />
    public ValueTask<Gateway.ModelDescriptor?> DescribeAsync(Providers.ConnectionContext connection, string model, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return ValueTask.FromResult<Gateway.ModelDescriptor?>(new Gateway.ModelDescriptor(new Gateway.ModelRef(connection.Name, model), Gateway.ModelKind.Rerank, Gateway.ModelCapabilities.None));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<string>> ListModelsAsync(Providers.ConnectionContext connection, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<string>>([]);

    /// <inheritdoc />
    public ValueTask<Gateway.ConnectionCheck> CheckAsync(Providers.ConnectionContext connection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        try
        {
            Dialect(connection);
            return ValueTask.FromResult(new Gateway.ConnectionCheck { Connection = connection.Name, Reachable = true, Authenticated = true, Duration = TimeSpan.Zero });
        }
        catch (PermanentPortException refused)
        {
            return ValueTask.FromResult(new Gateway.ConnectionCheck { Connection = connection.Name, Reachable = false, Authenticated = false, ErrorCode = Gateway.GatewayErrorCodes.Configuration, Detail = refused.Message, Duration = TimeSpan.Zero });
        }
    }

    /// <inheritdoc />
    public Gateway.IReranker CreateReranker(Providers.ConnectionContext connection, Gateway.ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        var timeout = int.TryParse(connection.GetSetting(TimeoutSetting), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0 ? seconds : 30;
        var http = new HttpClient(connection.Transport, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(timeout) };
        var credential = connection.Credential is { } secret ? new Credential(secret.Reveal()) : null;
        var reranker = new HttpReranker(http, new Uri(connection.Endpoint.ToString().TrimEnd('/') + "/rerank"), Dialect(connection), model.Reference.Model, credential ?? new Credential(string.Empty), credential is null ? null : Credential.Reference);
        return new Adapter(reranker);
    }

    private static RerankDialect Dialect(Providers.ConnectionContext connection) => connection.GetSetting(DialectSetting, "cohere") switch
    {
        "cohere" => RerankDialect.Cohere,
        "jina" => RerankDialect.Jina,
        "voyage" => RerankDialect.Voyage,
        "tei" => RerankDialect.Tei,
        var other => throw new PermanentPortException($"The rerank API '{other}' is not one this provider speaks: cohere, jina, voyage or tei."),
    };

    /// <summary>The gateway's reranker over the client's.</summary>
    private sealed class Adapter(HttpReranker inner) : Gateway.IReranker
    {
        public async ValueTask<Gateway.RerankResponse> RerankAsync(string query, IReadOnlyList<string> documents, int? topN, CancellationToken ct)
        {
            var scores = await inner.RerankAsync(query, documents, new Abstractions.Models.RerankOptions { TopN = topN }, ct).ConfigureAwait(false);
            return new Gateway.RerankResponse { Results = [.. scores.Select(score => new Gateway.RerankResult(score.Index, score.Score))] };
        }
    }

    /// <summary>The credential the gateway revealed, given to the client as the one secret it reads.</summary>
    private sealed class Credential(string value) : ISecretStore
    {
        public static SecretRef Reference { get; } = new("gateway-connection");

        public Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken) => Task.FromResult(value);

        public Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RotateKeysAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
