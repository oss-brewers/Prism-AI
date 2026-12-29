using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Abstractions.Access;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Platform.Tests;

/// <summary>A caller of the API as a user of the test identity provider: each request carries a token for its workspace.</summary>
internal sealed class BrowserClient(HttpClient client, TestIdentities? identities = null) : IDisposable
{
    public TenantId? Workspace { get; set; }

    /// <summary>The user the caller is, once signed up.</summary>
    public TestUser? User { get; set; }

    public TestIdentities? Identities { get; } = identities;

    public async Task<HttpResponseMessage> GetAsync(string path) => await SendAsync(new HttpRequestMessage(HttpMethod.Get, path));

    public async Task<HttpResponseMessage> PostAsync(string path, object? body) =>
        await SendAsync(new HttpRequestMessage(HttpMethod.Post, path) { Content = body is null ? null : JsonContent.Create(body) });

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body) =>
        await SendAsync(new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) });

    public async Task<HttpResponseMessage> SendContentAsync(HttpMethod method, string path, HttpContent content) =>
        await SendAsync(new HttpRequestMessage(method, path) { Content = content });

    public void Dispose() => client.Dispose();

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        using (request)
        {
            if (Workspace is { } workspace)
            {
                request.Headers.Add(WorkspaceHeaders.TenantId, workspace.ToString());
            }

            if (Identities is not null && User is not null)
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Identities.Token(User, Workspace?.ToString()));
            }

            return await client.SendAsync(request, TestContext.Current.CancellationToken);
        }
    }
}

/// <summary>A signed-in user of the whole API, with their browser.</summary>
internal sealed record ApiUser(BrowserClient Browser, string Id, string Email, TenantId Personal);

/// <summary>
/// The whole API host, as production builds it, for usage, quotas and data retention (WP-9.3): users sign up through the
/// routes and make datasets, documents, assistants and conversations, and the host's ingestion workers parse the
/// documents and run the export and deletion jobs when the host is started with them.
/// </summary>
internal sealed class DataLifecycleApi : IAsyncDisposable
{
    /// <summary>The name of the scripted model provider's instance each workspace makes.</summary>
    public const string Instance = "main";

    private readonly List<BrowserClient> _browsers = [];

    private DataLifecycleApi(ApiTestHost host) => Host = host;

    public ApiTestHost Host { get; }

    /// <summary>What the host's audit sink received.</summary>
    public RecordingAuditSink Audit { get; private init; } = new();

    public IServiceProvider Services => Host.App.Services;

    public string Database => Host.Database;

    public static string ChatModel => $"{ScriptedModelProvider.ChatModel}@{Instance}@{ScriptedModelProvider.ProviderId}";

    public static string EmbeddingModel => $"{ScriptedModelProvider.EmbeddingModel}@{Instance}@{ScriptedModelProvider.ProviderId}";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Starts the host; with workers, it serves the ingestion queue, which parses documents and runs the jobs.</summary>
    public static async Task<DataLifecycleApi> StartAsync(PostgresFixture server, bool workers, IReadOnlyDictionary<string, string?>? settings = null, ScriptedCompletions? script = null, Action<IServiceCollection>? services = null)
    {
        var values = new Dictionary<string, string?>(settings ?? new Dictionary<string, string?>());
        var plugins = new List<System.Reflection.Assembly>();
        if (workers)
        {
            values["Prism:Rag:Host:Roles"] = "ingestion";
            values["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "2";
            values["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text";
            values["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin";
            values["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100";
            values["Prism:Rag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050";
            plugins.Add(typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly);
            plugins.Add(typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly);
        }

        if (script is not null)
        {
            foreach (var (key, value) in ScriptedCompletions.Settings)
            {
                values[key] = value;
            }

            plugins.AddRange(ScriptedCompletions.Plugins);
        }

        var audit = new RecordingAuditSink();
        return new DataLifecycleApi(await ApiTestHost.StartAsync(
            server,
            new ApiTestHostOptions
            {
                Settings = values,
                Plugins = plugins,
                Configure = builder =>
                {
                    script?.Configure(builder);
                    builder.Services.AddSingleton<PrismRag.Abstractions.Hosting.IKnowledgeAuditSink>(audit);
                    services?.Invoke(builder.Services);
                },
            },
            Cancellation))
        { Audit = audit };
    }

    public BrowserClient NewBrowser()
    {
        var client = Host.App.GetTestClient();
        client.BaseAddress = Host.Address;
        var browser = new BrowserClient(client, Host.Identities);
        _browsers.Add(browser);
        return browser;
    }

    /// <summary>A user of the test identity provider whose tokens say they administer the deployment.</summary>
    public Task<ApiUser> AdministratorAsync() =>
        Task.FromResult(SignedIn(NewBrowser(), Host.Identities.Register($"administrator-{IdFactory.System.NewGuid():N}@example.com", platformAdmin: true)));

    public Task<ApiUser> SignUpAsync(string name) =>
        Task.FromResult(SignedIn(NewBrowser(), Host.Identities.Register($"{name}-{IdFactory.System.NewGuid():N}@example.com")));

    public static Task<TenantId> TeamAsync(ApiUser owner, string name, params (ApiUser Member, string Role)[] members)
    {
        ArgumentNullException.ThrowIfNull(owner);
        owner.Browser.Workspace = null;
        var identities = owner.Browser.Identities!;
        var team = identities.CreateTenant(owner.Browser.User!);
        foreach (var (member, role) in members)
        {
            identities.Join(member.Browser.User!, team, role);
        }

        return Task.FromResult(TenantId.Parse(team));
    }

    public static async Task ModelsAsync(ApiUser owner, TenantId workspace)
    {
        owner.Browser.Workspace = workspace;
    }

    /// <summary>A dataset in the workspace, embedded with the workspace's scripted model; its id and width.</summary>
    public static async Task<(string Id, int Dimensions)> DatasetAsync(ApiUser owner, TenantId workspace, string? name = null)
    {
        owner.Browser.Workspace = workspace;
        var dataset = await ReadAsync<JsonElement>(await owner.Browser.PostAsync("/api/v1/datasets", new { name = name ?? $"dataset-{IdFactory.System.NewGuid():N}", embeddingModel = EmbeddingModel }));
        return (dataset.GetProperty("id").GetString()!, dataset.GetProperty("embeddingDimensions").GetInt32());
    }

    /// <summary>Uploads a text document to the dataset, parsed at once when asked to; the answer.</summary>
    public static async Task<HttpResponseMessage> UploadAsync(ApiUser uploader, TenantId workspace, string dataset, string name, string content, bool parse = false)
    {
        uploader.Browser.Workspace = workspace;
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(content)), "files", name);
        return await uploader.Browser.SendContentAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/documents{(parse ? "?autoParse=true" : string.Empty)}", body);
    }

    /// <summary>Uploads a text document to the dataset; its id.</summary>
    public static async Task<string> DocumentAsync(ApiUser uploader, TenantId workspace, string dataset, string name, string content, bool parse = false)
    {
        var uploaded = await ReadAsync<JsonElement>(await UploadAsync(uploader, workspace, dataset, name, content, parse));
        return uploaded.EnumerateArray().Single().GetProperty("id").GetString()!;
    }

    /// <summary>Waits for the ingestion workers to parse and index the document.</summary>
    public static async Task IndexedAsync(ApiUser user, TenantId workspace, string dataset, string document)
    {
        user.Browser.Workspace = workspace;
        await Eventually.BecomesTrueAsync(
            async () =>
            {
                var read = await ReadAsync<JsonElement>(await user.Browser.GetAsync($"/api/v1/datasets/{dataset}/documents/{document}"));
                var status = read.GetProperty("status").GetString();
                return status == "failed" ? throw new InvalidOperationException($"The document failed to ingest: {read}") : status == "succeeded";
            },
            "the ingestion worker parses and indexes the document",
            TimeSpan.FromMinutes(2),
            Cancellation);
    }

    /// <summary>An assistant of the user's in the workspace, with the workspace's default chat model; its id.</summary>
    public static async Task<string> AssistantAsync(ApiUser owner, TenantId workspace, string name)
    {
        owner.Browser.Workspace = workspace;
        return (await ReadAsync<JsonElement>(await owner.Browser.PostAsync("/api/v1/assistants", new { name }))).GetProperty("id").GetString()!;
    }

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        response.IsSuccessStatusCode.Should().BeTrue($"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri} answered {(int)response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web)!;
    }

    public static async Task<(HttpStatusCode Status, string? Code, string Body)> ProblemAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        using var document = body.Length > 0 && body.TrimStart().StartsWith('{', StringComparison.Ordinal) ? JsonDocument.Parse(body) : null;
        return (response.StatusCode, document?.RootElement.TryGetProperty("code", out var code) == true ? code.GetString() : null, body);
    }

    /// <summary>A count from the database, past every layer, with positional parameters <c>@p0</c>, <c>@p1</c>, ….</summary>
    public async Task<long> ScalarAsync(string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        for (var index = 0; index < parameters.Length; index++)
        {
            command.Parameters.AddWithValue($"p{index}", parameters[index]);
        }

        return Convert.ToInt64(await command.ExecuteScalarAsync(Cancellation), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Runs a statement as the database's owner, past every layer.</summary>
    public async Task ExecuteAsync(string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        for (var index = 0; index < parameters.Length; index++)
        {
            command.Parameters.AddWithValue($"p{index}", parameters[index]);
        }

        await command.ExecuteNonQueryAsync(Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var browser in _browsers)
        {
            browser.Dispose();
        }

        await Host.DisposeAsync();
    }

    private static ApiUser SignedIn(BrowserClient browser, TestUser user)
    {
        browser.User = user;
        return new ApiUser(browser, user.Id, user.Email, TenantId.Parse(user.PersonalTenant));
    }
}
