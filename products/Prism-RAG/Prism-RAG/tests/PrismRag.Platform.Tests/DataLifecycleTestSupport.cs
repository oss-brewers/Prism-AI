using PrismRag.Abstractions.Access;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Platform.Tests;

/// <summary>A client that keeps the cookies the server sets, and sends the anti-forgery token on state-changing requests.</summary>
internal sealed class BrowserClient(HttpClient client) : IDisposable
{
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);
    private string? _antiforgery;

    /// <summary>The workspace sent in <c>X-Workspace-Id</c>, if any.</summary>
    public WorkspaceId? Workspace { get; set; }

    public async Task<HttpResponseMessage> GetAsync(string path) => await SendAsync(new HttpRequestMessage(HttpMethod.Get, path));

    public async Task<HttpResponseMessage> PostAsync(string path, object? body) =>
        await SendAsync(new HttpRequestMessage(HttpMethod.Post, path) { Content = body is null ? null : JsonContent.Create(body) }, withAntiforgery: true);

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body) =>
        await SendAsync(new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) }, withAntiforgery: method != HttpMethod.Get);

    /// <summary>Sends content of any kind, such as a multipart upload, with the anti-forgery token.</summary>
    public async Task<HttpResponseMessage> SendContentAsync(HttpMethod method, string path, HttpContent content) =>
        await SendAsync(new HttpRequestMessage(method, path) { Content = content }, withAntiforgery: true);

    /// <summary>Fetches a fresh anti-forgery token: a token belongs to the user, so it changes when one signs in.</summary>
    public async Task RefreshAntiforgeryAsync()
    {
        var response = await GetAsync("/api/v1/auth/antiforgery");
        _antiforgery = (await response.Content.ReadFromJsonAsync<AntiforgeryResponse>(TestContext.Current.CancellationToken))!.Token;
    }

    public void Dispose() => client.Dispose();

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, bool withAntiforgery = false)
    {
        using (request)
        {
            if (_cookies.Count > 0)
            {
                request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(cookie => $"{cookie.Key}={cookie.Value}")));
            }

            if (Workspace is { } workspace)
            {
                request.Headers.Add(WorkspaceHeaders.WorkspaceId, workspace.ToString());
            }

            if (withAntiforgery && _antiforgery is not null)
            {
                request.Headers.Add("X-CSRF-TOKEN", _antiforgery);
            }

            var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            foreach (var header in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
            {
                var pair = header.Split(';')[0];
                var separator = pair.IndexOf('=', StringComparison.Ordinal);
                var name = pair[..separator];
                var value = pair[(separator + 1)..];
                if (value.Length == 0 || header.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
                {
                    _cookies.Remove(name);
                }
                else
                {
                    _cookies[name] = value;
                }
            }

            return response;
        }
    }
}

/// <summary>A signed-in user of the whole API, with their browser.</summary>
internal sealed record ApiUser(BrowserClient Browser, UserId Id, string Email, WorkspaceId Personal);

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

    public IServiceProvider Services => Host.App.Services;

    public string Database => Host.Database;

    public static string ChatModel => $"{ScriptedModelProvider.ChatModel}@{Instance}@{ScriptedModelProvider.ProviderId}";

    public static string EmbeddingModel => $"{ScriptedModelProvider.EmbeddingModel}@{Instance}@{ScriptedModelProvider.ProviderId}";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Starts the host; with workers, it serves the ingestion queue, which parses documents and runs the jobs.</summary>
    public static async Task<DataLifecycleApi> StartAsync(PostgresFixture server, bool workers, IReadOnlyDictionary<string, string?>? settings = null, ScriptedCompletions? script = null)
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

        return new DataLifecycleApi(await ApiTestHost.StartAsync(
            server,
            new ApiTestHostOptions { Settings = values, Plugins = plugins, Configure = script is null ? null : script.Configure },
            Cancellation));
    }

    public BrowserClient NewBrowser()
    {
        var client = Host.App.GetTestClient();
        client.BaseAddress = Host.Address;
        var browser = new BrowserClient(client);
        _browsers.Add(browser);
        return browser;
    }

    /// <summary>Creates the platform administrator with the bootstrap code and signs in; only while no user exists.</summary>
    public async Task<ApiUser> AdministratorAsync()
    {
        var browser = NewBrowser();
        var email = $"administrator-{IdFactory.System.NewGuid():N}@example.com";
        await browser.RefreshAntiforgeryAsync();
        (await browser.PostAsync("/api/v1/auth/bootstrap", new BootstrapRequest(ApiTestHost.BootstrapCode, email, ApiTestHost.Password, "Administrator"))).StatusCode.Should().Be(HttpStatusCode.Created);
        return await SignedInAsync(browser, email);
    }

    /// <summary>Registers an account, signs it in, and waits for its personal workspace.</summary>
    public async Task<ApiUser> SignUpAsync(string name)
    {
        var browser = NewBrowser();
        var email = $"user-{IdFactory.System.NewGuid():N}@example.com";
        await browser.RefreshAntiforgeryAsync();
        (await browser.PostAsync("/api/v1/auth/register", new RegisterRequest(email, ApiTestHost.Password, name))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        return await SignedInAsync(browser, email);
    }

    /// <summary>A workspace of the owner's, with the members given joined in their roles.</summary>
    public static async Task<WorkspaceId> TeamAsync(ApiUser owner, string name, params (ApiUser Member, string Role)[] members)
    {
        owner.Browser.Workspace = null;
        var team = (await ReadAsync<WorkspaceResponse>(await owner.Browser.PostAsync("/api/v1/workspaces", new CreateWorkspaceRequest(name)))).Id;
        foreach (var (member, role) in members)
        {
            var invitation = await ReadAsync<InvitationResponse>(await owner.Browser.PostAsync($"/api/v1/workspaces/{team}/invitations", new InviteMemberRequest(member.Email, role)));
            var token = Uri.UnescapeDataString(invitation.Link!.Split("token=")[1]);
            (await member.Browser.PostAsync($"/api/v1/invitations/{Uri.EscapeDataString(token)}/accept", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        return team;
    }

    /// <summary>The scripted model provider's instance in the workspace, and its chat and embedding models as the defaults.</summary>
    public static async Task ModelsAsync(ApiUser owner, WorkspaceId workspace)
    {
        owner.Browser.Workspace = workspace;
        (await owner.Browser.PostAsync("/api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = Instance, apiKey = ScriptedModelProvider.ValidKey })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await owner.Browser.SendAsync(HttpMethod.Put, "/api/v1/default-models/chat", new { model = ChatModel })).IsSuccessStatusCode.Should().BeTrue();
        (await owner.Browser.SendAsync(HttpMethod.Put, "/api/v1/default-models/embedding", new { model = EmbeddingModel })).IsSuccessStatusCode.Should().BeTrue();
    }

    /// <summary>A dataset in the workspace, embedded with the workspace's scripted model; its id and width.</summary>
    public static async Task<(string Id, int Dimensions)> DatasetAsync(ApiUser owner, WorkspaceId workspace, string? name = null)
    {
        owner.Browser.Workspace = workspace;
        var dataset = await ReadAsync<JsonElement>(await owner.Browser.PostAsync("/api/v1/datasets", new { name = name ?? $"dataset-{IdFactory.System.NewGuid():N}", embeddingModel = EmbeddingModel }));
        return (dataset.GetProperty("id").GetString()!, dataset.GetProperty("embeddingDimensions").GetInt32());
    }

    /// <summary>Uploads a text document to the dataset, parsed at once when asked to; the answer.</summary>
    public static async Task<HttpResponseMessage> UploadAsync(ApiUser uploader, WorkspaceId workspace, string dataset, string name, string content, bool parse = false)
    {
        uploader.Browser.Workspace = workspace;
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(content)), "files", name);
        return await uploader.Browser.SendContentAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/documents{(parse ? "?autoParse=true" : string.Empty)}", body);
    }

    /// <summary>Uploads a text document to the dataset; its id.</summary>
    public static async Task<string> DocumentAsync(ApiUser uploader, WorkspaceId workspace, string dataset, string name, string content, bool parse = false)
    {
        var uploaded = await ReadAsync<JsonElement>(await UploadAsync(uploader, workspace, dataset, name, content, parse));
        return uploaded.EnumerateArray().Single().GetProperty("id").GetString()!;
    }

    /// <summary>Waits for the ingestion workers to parse and index the document.</summary>
    public static async Task IndexedAsync(ApiUser user, WorkspaceId workspace, string dataset, string document)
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
    public static async Task<string> AssistantAsync(ApiUser owner, WorkspaceId workspace, string name)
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

    private static async Task<ApiUser> SignedInAsync(BrowserClient browser, string email)
    {
        (await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest(email, ApiTestHost.Password))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await browser.RefreshAntiforgeryAsync();
        var profile = await ReadAsync<ProfileResponse>(await browser.GetAsync("/api/v1/me"));
        List<WorkspaceResponse> workspaces = [];
        await Eventually.BecomesTrueAsync(
            async () => (workspaces = await ReadAsync<List<WorkspaceResponse>>(await browser.GetAsync("/api/v1/workspaces"))).Count >= 1,
            "the personal workspace follows from the registration event",
            cancellationToken: Cancellation);
        return new ApiUser(browser, profile.Id, email, workspaces[0].Id);
    }
}
