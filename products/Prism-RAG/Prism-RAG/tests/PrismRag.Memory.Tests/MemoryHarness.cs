using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using NSubstitute;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Memory.Application;
using PrismRag.Memory.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using PrismRag.Testing.Plugins;

namespace PrismRag.Memory.Tests;

/// <summary>One PostgreSQL container for the tests of this assembly that need no API host, and a migrated database for each harness.</summary>
internal static class MemoryServer
{
    private static readonly Lazy<Task<PostgresFixture>> _server = new(StartAsync);

    public static Task<PostgresFixture> ServerAsync() => _server.Value;

    public static async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        var server = await _server.Value.ConfigureAwait(false);
        var database = await server.CreateDatabaseAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using (var infrastructure = new InfrastructureDbContext((DbContextOptions<InfrastructureDbContext>)new DbContextOptionsBuilder<InfrastructureDbContext>().UsePrismRagPostgres<InfrastructureDbContext>(database, MigrationsAssembly.Name).Options))
        {
            await infrastructure.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var memory = ModuleContexts.Memory(database))
        {
            await memory.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        return database;
    }

    private static async Task<PostgresFixture> StartAsync()
    {
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    }
}

/// <summary>
/// A chat model that answers an extraction by the type its system prompt is for: with the items set for that type, as the
/// JSON the extraction asks for. It records each request, and fails while told to.
/// </summary>
internal sealed class ExtractingChatClient : IChatClient
{
    public ConcurrentDictionary<string, object[]> Items { get; } = new(StringComparer.Ordinal);

    public ConcurrentQueue<(string Type, string System, string User, float? Temperature)> Requests { get; } = new();

    public bool Fails { get; set; }

    /// <summary>Answers a request from its type and user prompt, in place of <see cref="Items"/>, when set.</summary>
    public Func<string, string, object[]>? Answer { get; set; }

    /// <summary>The type an extraction's system prompt is for, by the words of the defaults, or <c>custom</c>.</summary>
    public static string TypeOf(string system) =>
        system.Contains("lasting facts", StringComparison.Ordinal) ? MemoryTypes.Semantic
        : system.Contains("extract events", StringComparison.Ordinal) ? MemoryTypes.Episodic
        : system.Contains("how-to", StringComparison.Ordinal) ? MemoryTypes.Procedural
        : "custom";

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var system = list.FirstOrDefault(message => message.Role == ChatRole.System)?.Text ?? string.Empty;
        var user = list.LastOrDefault(message => message.Role == ChatRole.User)?.Text ?? string.Empty;
        var type = TypeOf(system);
        Requests.Enqueue((type, system, user, options?.Temperature));
        if (Fails)
        {
            throw new InvalidOperationException("The model is down.");
        }

        var items = Answer is { } answer ? answer(type, user) : Items.TryGetValue(type, out var found) ? found : [];
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new { items }))));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }

    /// <summary>An item as the model answers it.</summary>
    public static object Item(string content, int[] sources, string? at = null) => new { content, sources, at, validFrom = (string?)null, validTo = (string?)null };
}

/// <summary>
/// The Memory module on a database of its own, with a fake clock, the in-memory search store, the hash embeddings of 64
/// dimensions and a chat model that extracts what it is told; the permission service allows everything.
/// </summary>
internal sealed class MemoryHarness : IAsyncDisposable
{
    public const string EmbeddingModel = "embed@main@scripted";

    public const string OtherEmbeddingModel = "embed-large@main@scripted";

    private MemoryHarness(string database, FakeTimeProvider clock)
    {
        Database = database;
        Clock = clock;
    }

    public string Database { get; }

    public FakeTimeProvider Clock { get; }

    public ServiceProvider Provider { get; private set; } = null!;

    public WorkspaceId Workspace { get; } = WorkspaceId.New();

    public UserId Owner { get; } = UserId.New();

    public InMemorySearchIndexProvider Search { get; } = new();

    public ExtractingChatClient Chat { get; } = new();

    public HashEmbeddingGenerator Embeddings { get; } = new(64);

    public static async Task<MemoryHarness> CreateAsync(IDictionary<string, string?>? settings = null)
    {
        var database = await MemoryServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);
        var harness = new MemoryHarness(database, new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero)));
        var values = new Dictionary<string, string?> { ["ConnectionStrings:prismrag"] = database };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            values[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<TimeProvider>(harness.Clock);
        services.AddPrismRagTenancy();
        services.AddPrismRagPersistence(configuration, checkSchemaVersion: false);
        services.AddSingleton<Abstractions.Search.ISearchIndexProvider>(harness.Search);
        services.AddSingleton<IPlatformModelResolver>(new Models(harness));
        services.AddSingleton<PrismRag.Abstractions.Models.IModelResolver>(provider => provider.GetRequiredService<IPlatformModelResolver>());
        services.AddSingleton(Substitute.For<Identity.Contracts.IPermissionService>());
        services.AddSingleton(Substitute.For<PrismRag.Abstractions.Hosting.IKnowledgeAuthorizer>());
        services.AddMemoryModule(configuration);
        harness.Provider = services.BuildServiceProvider();
        return harness;
    }

    /// <summary>Runs work in the harness's workspace, as its owner, in a scope of its own.</summary>
    public async Task<T> InAsync<T>(Func<IServiceProvider, Task<T>> work, WorkspaceId? workspace = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        using (WorkspaceScope.Begin(workspace ?? Workspace, Owner, WorkspaceRole.Owner))
        {
            await using var scope = Provider.CreateAsyncScope();
            return await work(scope.ServiceProvider);
        }
    }

    public Task InAsync(Func<IServiceProvider, Task> work, WorkspaceId? workspace = null) =>
        InAsync(async services =>
        {
            await work(services);
            return true;
        }, workspace);

    /// <summary>A memory of the harness's workspace, made with the request given.</summary>
    public Task<MemoryDto> MemoryAsync(MemoryRequest? request = null) =>
        InAsync(async services =>
        {
            var created = await services.GetRequiredService<Memories>().CreateAsync(request ?? new MemoryRequest("Memory") { Types = MemoryTypes.All }, TestContext.Current.CancellationToken);
            created.IsSuccess.Should().BeTrue(created.IsFailure ? created.Error.Message : null);
            return created.Value;
        });

    /// <summary>Writes messages to a memory, as its service does.</summary>
    public Task<MemoryWriteReceipt> WriteAsync(Guid memory, params MemoryMessageInput[] messages) =>
        InAsync(async services =>
        {
            var written = await services.GetRequiredService<IMemoryService>().WriteAsync(memory, messages, TestContext.Current.CancellationToken);
            written.IsSuccess.Should().BeTrue(written.IsFailure ? written.Error.Message : null);
            return written.Value;
        });

    /// <summary>Runs the extraction of a memory once, as the worker would, on the attempt given of the three allowed.</summary>
    public Task<JobOutcome> ExtractAsync(Guid memory, int attempt = 1) =>
        InAsync(services =>
        {
            var job = new MemoryExtractionJob(Workspace, memory);
            var envelope = new Abstractions.Messaging.JobEnvelope { JobId = "j", Queue = MemoryExtractionJob.Queue, JobType = MemoryExtractionJob.JobType, Workspace = Workspace };
            return services.GetRequiredService<MemoryExtractionJobHandler>().HandleAsync(job, new JobContext(envelope, attempt, 3), TestContext.Current.CancellationToken);
        });

    /// <summary>Searches memories, as an agent would.</summary>
    public Task<Result<IReadOnlyList<MemoryHit>>> SearchAsync(MemoryQuery query, WorkspaceId? workspace = null) =>
        InAsync(services => services.GetRequiredService<IMemoryService>().SearchAsync(query, TestContext.Current.CancellationToken), workspace);

    /// <summary>A value of the database, read as its owner, past row-level security.</summary>
    public async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), CultureInfo.InvariantCulture);
    }

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        using var connection = new NpgsqlConnection(Database);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>The models of the harness: two embedding models (64 and 32 dimensions), the extracting chat model as the default.</summary>
    private sealed class Models(MemoryHarness harness) : IPlatformModelResolver
    {
        public ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => ValueTask.FromResult<IChatClient>(harness.Chat);

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IEmbeddingGenerator<string, Embedding<float>>>(model?.ToString() == OtherEmbeddingModel ? new HashEmbeddingGenerator(32) : harness.Embeddings);

        public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw None();

        public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw None();

        public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw None();

        public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw None();

        public ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default) =>
            model.ToString() switch
            {
                EmbeddingModel => ValueTask.FromResult(new ModelDescriptor("embed", ModelCapabilities.Embedding, EmbeddingDimensions: 64)),
                OtherEmbeddingModel => ValueTask.FromResult(new ModelDescriptor("embed-large", ModelCapabilities.Embedding, EmbeddingDimensions: 32)),
                _ => ValueTask.FromResult(new ModelDescriptor("chat", ModelCapabilities.Chat)),
            };

        public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(ModelRef.Parse(capability == ModelCapabilities.Embedding ? EmbeddingModel : "chat@main@scripted"));

        public IPlatformModelResolver InWorkspace(WorkspaceId owningWorkspace) => this;

        private static ModelResolutionException None() => new("No such model in the harness.");
    }
}
