using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Evaluation;

/// <summary>
/// The models a run reaches through a provider of the platform: the scripted provider (hash embeddings) by default, or an
/// OpenAI-compatible endpoint for a run that records (design 10 §7.2: the scheduled Live job).
/// </summary>
/// <param name="ProviderId">The provider.</param>
/// <param name="ChatModel">The chat model's name.</param>
/// <param name="EmbeddingModel">The embedding model's name.</param>
/// <param name="ApiKey">The key of the instance.</param>
/// <param name="BaseUrl">The endpoint, for an OpenAI-compatible provider.</param>
public sealed record EvaluationProvider(string ProviderId, string ChatModel, string EmbeddingModel, string ApiKey, Uri? BaseUrl = null)
{
    /// <summary>The scripted provider of the tests.</summary>
    public static EvaluationProvider Scripted { get; } = new(ScriptedModelProvider.ProviderId, ScriptedModelProvider.ChatModel, ScriptedModelProvider.EmbeddingModel, ScriptedModelProvider.ValidKey);

    /// <summary>
    /// The OpenAI-compatible endpoint the environment names (<c>PRISM_RAG_EVAL_BASE_URL</c>, <c>PRISM_RAG_EVAL_API_KEY</c>,
    /// <c>PRISM_RAG_EVAL_CHAT_MODEL</c>, <c>PRISM_RAG_EVAL_EMBEDDING_MODEL</c>), or null when it names none.
    /// </summary>
    public static EvaluationProvider? FromEnvironment()
    {
        var baseUrl = Environment.GetEnvironmentVariable("PRISM_RAG_EVAL_BASE_URL");
        var chat = Environment.GetEnvironmentVariable("PRISM_RAG_EVAL_CHAT_MODEL");
        var embedding = Environment.GetEnvironmentVariable("PRISM_RAG_EVAL_EMBEDDING_MODEL");
        return string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(chat) || string.IsNullOrWhiteSpace(embedding)
            ? null
            : new EvaluationProvider("openai-compatible", chat, embedding, Environment.GetEnvironmentVariable("PRISM_RAG_EVAL_API_KEY") ?? string.Empty, new Uri(baseUrl));
    }
}

/// <summary>The search stores an evaluation runs on.</summary>
public static class SearchStores
{
    /// <summary>The test toolkit's store in memory, which the committed baseline was made on.</summary>
    public const string Memory = "memory";

    /// <summary>The PostgreSQL store.</summary>
    public const string Postgres = "postgres";

    /// <summary>The Qdrant store, in a container of its own.</summary>
    public const string Qdrant = "qdrant";
}

/// <summary>
/// The platform an evaluation runs on: PostgreSQL in a container and the API host with the ingestion role, the shipped
/// parsers of every P0 format, chunker and analyser, and the run's models; with an administrator signed in, whose
/// workspace has the provider's chat and embedding models as its defaults.
/// </summary>
public sealed class EvaluationHost : IAsyncDisposable
{
    private const string Email = "evaluation@example.com";

    private readonly PostgresFixture _server;
    private readonly ApiTestHost _host;
    private readonly QdrantFixture? _qdrant;

    private EvaluationHost(PostgresFixture server, ApiTestHost host, PrismRagClient client, QdrantFixture? qdrant)
    {
        _server = server;
        _host = host;
        _qdrant = qdrant;
        Client = client;
    }

    /// <summary>The signed-in administrator.</summary>
    public PrismRagClient Client { get; }

    /// <summary>The host's services, for a judge that reaches a model through the platform.</summary>
    public IServiceProvider Services => _host.App.Services;

    /// <summary>Starts the platform with the search store named: the test toolkit's in-memory one, PostgreSQL or Qdrant (WP-5.13).</summary>
    public static async Task<EvaluationHost> StartAsync(EvaluationModels models, EvaluationProvider provider, CancellationToken cancellationToken, string search = SearchStores.Memory)
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(provider);
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        QdrantFixture? qdrant = null;
        var stores = new Dictionary<string, string?>();
        if (search == SearchStores.Qdrant)
        {
            qdrant = new QdrantFixture();
            await qdrant.InitializeAsync().ConfigureAwait(false);
            stores["Prism:Rag:Plugins:Load:Enabled:8"] = "search.qdrant";
            stores["Prism:Rag:Plugins:SearchIndex:Provider"] = SearchStores.Qdrant;
            stores["Prism:Rag:Plugins:Catalogue:search.qdrant:Endpoint"] = qdrant.Endpoint.ToString();
        }
        else if (search != SearchStores.Memory && search != SearchStores.Postgres)
        {
            throw new ArgumentException($"The search store is memory, postgres or qdrant, not {search}.", nameof(search));
        }

        var host = await ApiTestHost.StartAsync(
            server,
            new ApiTestHostOptions
            {
                PostgresSearch = search == SearchStores.Postgres,
                Settings = new Dictionary<string, string?>(stores)
                {
                    ["Prism:Rag:Host:Roles"] = "ingestion",
                    ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "4",
                    ["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text",
                    ["Prism:Rag:Plugins:Load:Enabled:2"] = "parsing.web",
                    ["Prism:Rag:Plugins:Load:Enabled:3"] = "parsing.office",
                    ["Prism:Rag:Plugins:Load:Enabled:4"] = "parsing.pdf",
                    ["Prism:Rag:Plugins:Load:Enabled:5"] = "chunking.builtin",
                    ["Prism:Rag:Plugins:Load:Enabled:6"] = "analysis.standard",
                    // The provider's models through Prism Gateway (C2.3): one connection, main, and the defaults.
                    ["Prism:Gateway:Connections:main:Provider"] = Prism.Gateway.Providers.OpenAI.OpenAICompatibleModelProvider.ProviderId,
                    ["Prism:Gateway:Connections:main:Endpoint"] = provider.BaseUrl?.ToString(),
                    ["Prism:Gateway:Connections:main:Credential"] = provider.ApiKey,
                    ["Prism:Gateway:Connections:main:AllowInsecureTransport"] = "true",
                    ["Prism:Gateway:Defaults:Chat"] = $"main/{provider.ChatModel}",
                    ["Prism:Gateway:Defaults:Embedding"] = $"main/{provider.EmbeddingModel}",

                    // The CJK analyser serves the Chinese suite's dataset (WP-5.14); it serves no other language.
                    ["Prism:Rag:Plugins:Load:Enabled:9"] = "analysis.cjk",
                    ["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                    ["Prism:Rag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
                    ["Prism:Rag:Models:Http:AllowPrivateNetworks"] = "true",
                    // The run says what it found; the host's own logging is for a run that goes wrong.
                    ["Logging:LogLevel:Default"] = "Warning",
                    ["Logging:LogLevel:Microsoft.EntityFrameworkCore"] = "Warning",
                },
                Plugins =
                [
                    typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly,
                    typeof(PrismRag.Plugins.Parsing.Web.ParsingWebPlugin).Assembly,
                    typeof(PrismRag.Plugins.Parsing.Office.ParsingOfficePlugin).Assembly,
                    typeof(PrismRag.Plugins.Parsing.Pdf.ParsingPdfPlugin).Assembly,
                    typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly,
                    typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly,
                    typeof(PrismRag.Plugins.Search.Qdrant.SearchQdrantPlugin).Assembly,
                    typeof(PrismRag.Plugins.Analysis.Cjk.AnalysisCjkPlugin).Assembly,
                ],
                Configure = builder =>
                {
                    models.Configure(builder);
                    builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<Prism.Gateway.Providers.IModelProvider, Prism.Gateway.Providers.OpenAI.OpenAICompatibleModelProvider>());
                },
            },
            cancellationToken).ConfigureAwait(false);

        using (var anonymous = Connect(host))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Evaluation" }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        var client = Connect(host);
        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellationToken).ConfigureAwait(false);
        return new EvaluationHost(server, host, client, qdrant);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _host.DisposeAsync().ConfigureAwait(false);
        await _server.DisposeAsync().ConfigureAwait(false);
        if (_qdrant is not null)
        {
            await _qdrant.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static PrismRagClient Connect(ApiTestHost host) =>
        PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler(), MaxRetries = 0 });
}
