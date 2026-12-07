using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Agents;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Agents.Tests;

[CollectionDefinition(Name)]
public sealed class AgentsDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Agents database";
}

/// <summary>
/// The API host on a test server with a team workspace whose owner has an instance of the scripted provider, the stub
/// Begin and agent node types in place of those of WP-6.5 and WP-6.6, a stub tool, and the MCP client of WP-6.9.
/// </summary>
public sealed class AgentsHost(PostgresFixture server) : IAsyncLifetime
{
    public const string Email = "agents-owner@example.com";

    public static string ChatModel => $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}";

    public static string EmbeddingModel => $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}";

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public string Team { get; private set; } = string.Empty;

    public UserId OwnerUser { get; private set; }

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(
            server,
            new ApiTestHostOptions
            {
                Configure = builder => Stubs(builder.Services),
                Plugins = [typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly, typeof(PrismRag.Plugins.Tools.Mcp.McpToolsPlugin).Assembly],
                Settings = new Dictionary<string, string?>
                {
                    ["PrismRag:Plugins:Load:Enabled:1"] = PrismRag.Plugins.Parsing.Text.ParsingTextPlugin.PluginId,
                    ["PrismRag:Plugins:Load:Enabled:2"] = PrismRag.Plugins.Tools.Mcp.McpToolsPlugin.PluginId,

                    // The MCP test server listens on loopback, which the outbound guard refuses unless the operator allows it.
                    ["PrismRag:Http:Outbound:AllowedHosts:0"] = "127.0.0.1",

                    // One stdio command is allowed, so that a stdio server can be registered; no test starts it.
                    ["PrismRag:Agents:Mcp:AllowStdio"] = "true",
                    ["PrismRag:Agents:Mcp:StdioCommands:0"] = "npx",

                    // The Responses-style endpoint (WP-10.6) is off by default.
                    ["PrismRag:Adapters:Responses:Enabled"] = "true",
                },
            },
            TestContext.Current.CancellationToken);
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        using var owner = await SignedInAsync(Email);
        Team = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Agents team" }, cancellationToken: TestContext.Current.CancellationToken))!.Id!;
        owner.Workspace = Team;
        OwnerUser = UserId.Parse((await SendAsync(owner, HttpMethod.Get, "api/v1/me")).Body.GetProperty("id").GetString()!);
        (await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey })).Status.Should().Be(HttpStatusCode.Created);
        await SendAsync(owner, HttpMethod.Put, "api/v1/default-models/embedding", new { model = EmbeddingModel });
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    // The Begin of agent canvases is the stub's; the pipelines keep the Ingestion module's.
    private static void Stubs(IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, StubBeginFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, StubAgentNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, StubLoopFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, SayNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, RememberNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, AskNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, ApproveNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, WaitNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.AI.Runs.IRunQuota, QueryQuota>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAgentToolProvider, StubToolProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IToolCredentialTester, StubCredentialTester>());
    }

    public PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });

    public async Task<PrismRagClient> SignedInAsync(string email, string? workspace = null)
    {
        var client = Connect();
        await client.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        client.Workspace = workspace;
        return client;
    }

    public Task<PrismRagClient> OwnerAsync() => SignedInAsync(Email, Team);

    /// <summary>A user who joins the team workspace in the role given.</summary>
    public async Task<PrismRagClient> MemberAsync(string role)
    {
        var email = $"member-{IdFactory.System.NewGuid():N}@example.com";
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Register.PostAsync(new Generated.RegisterRequest { Email = email, Password = ApiTestHost.Password, DisplayName = "Member" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        using var owner = await OwnerAsync();
        var invitation = await owner.V1.Workspaces[Team].Invitations.PostAsync(new Generated.InviteMemberRequest { Email = email, Role = role }, cancellationToken: TestContext.Current.CancellationToken);
        var token = Uri.UnescapeDataString(invitation!.Link!.Split("token=")[1]);
        var member = await SignedInAsync(email);
        await member.V1.Invitations[token].Accept.PostAsync(cancellationToken: TestContext.Current.CancellationToken);
        member.Workspace = Team;
        return member;
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body, string? ETag)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null, string? ifMatch = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative))
        {
            Content = body switch
            {
                null => null,
                string json => new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
                _ => JsonContent.Create(body),
            },
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), response.Headers.ETag?.Tag);
    }

    /// <summary>Creates an agent as the client and answers its id and entity tag.</summary>
    public static async Task<(string Id, string ETag)> AgentAsync(PrismRagClient client, string? name = null, string sharing = "private", string[]? tags = null)
    {
        var (status, body, etag) = await SendAsync(client, HttpMethod.Post, "api/v1/agents", new { name = name ?? $"Agent {IdFactory.System.NewGuid():N}", sharingScope = sharing, tags });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return (body.GetProperty("id").GetString()!, etag!);
    }

    /// <summary>Saves a canvas as the agent's draft and answers the draft and its new entity tag.</summary>
    public static async Task<(JsonElement Draft, string ETag)> SaveDraftAsync(PrismRagClient client, string agent, string canvas)
    {
        var (_, _, etag) = await SendAsync(client, HttpMethod.Get, $"api/v1/agents/{agent}/draft");
        var (status, body, saved) = await SendAsync(client, HttpMethod.Put, $"api/v1/agents/{agent}/draft", $$"""{"canvas":{{canvas}}}""", etag);
        status.Should().Be(HttpStatusCode.OK, body.ToString());
        return (body, saved!);
    }

    /// <summary>An agent with the canvas given as its draft, published unless told otherwise.</summary>
    public static async Task<string> PublishedAgentAsync(PrismRagClient client, string canvas, string sharing = "private", bool publish = true)
    {
        var (agent, _) = await AgentAsync(client, sharing: sharing);
        await SaveDraftAsync(client, agent, canvas);
        if (publish)
        {
            var (status, body, _) = await SendAsync(client, HttpMethod.Post, $"api/v1/agents/{agent}:publish", new { });
            status.Should().Be(HttpStatusCode.Created, body.ToString());
        }

        return agent;
    }

    /// <summary>Sends a request whose answer is a stream of server-sent events, read to its end.</summary>
    public static async Task<RunStream> StreamAsync(PrismRagClient client, HttpMethod method, string path, object? body = null, string? lastEventId = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative))
        {
            Content = body switch
            {
                null => null,
                string json => new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
                _ => JsonContent.Create(body),
            },
        };
        if (lastEventId is not null)
        {
            request.Headers.TryAddWithoutValidation("Last-Event-ID", lastEventId);
        }

        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var run = response.Headers.TryGetValues("X-Run-Id", out var runs) ? runs.First() : null;
        var session = response.Headers.TryGetValues("X-Session-Id", out var sessions) ? sessions.First() : null;
        return new RunStream(response.StatusCode, response.Content.Headers.ContentType?.MediaType, text, Events(text), run, session);
    }

    /// <summary>The events of a stream of server-sent events.</summary>
    public static IReadOnlyList<StreamedEvent> Events(string text)
    {
        var events = new List<StreamedEvent>();
        foreach (var block in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string? id = null;
            string? type = null;
            var data = new System.Text.StringBuilder();
            foreach (var line in block.Split('\n'))
            {
                if (line.StartsWith("id: ", StringComparison.Ordinal))
                {
                    id = line[4..];
                }
                else if (line.StartsWith("event: ", StringComparison.Ordinal))
                {
                    type = line[7..];
                }
                else if (line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    data.Append(line[6..]);
                }
            }

            if (type is not null)
            {
                events.Add(new StreamedEvent(long.Parse(id!, System.Globalization.CultureInfo.InvariantCulture), type, JsonDocument.Parse(data.ToString()).RootElement.Clone()));
            }
        }

        return events;
    }

    /// <summary>Waits until the run's status is the one given.</summary>
    public static async Task<JsonElement> UntilStatusAsync(PrismRagClient client, string agent, string run, params string[] statuses)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var (_, body, _) = await SendAsync(client, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run}");
            if (statuses.Contains(body.GetProperty("status").GetString()))
            {
                return body;
            }

            waited.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), $"the run becomes {string.Join(" or ", statuses)}; it is {body}");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Creates a dataset as the client, shared with the workspace or private.</summary>
    public static async Task<(string Id, string Name)> DatasetAsync(PrismRagClient client, string sharing = "workspace")
    {
        var name = $"Dataset {IdFactory.System.NewGuid():N}";
        var (status, body, _) = await SendAsync(client, HttpMethod.Post, "api/v1/datasets", new { name, embeddingModel = EmbeddingModel, sharingScope = sharing });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return (body.GetProperty("id").GetString()!, name);
    }
}

/// <summary>Refuses a run whose message is <see cref="Refused"/>, as a workspace past a quota would.</summary>
internal sealed class QueryQuota : PrismRag.AI.Runs.IRunQuota
{
    public const string Refused = "over the quota";

    public ValueTask<string?> RefusalAsync(PrismRag.AI.Runs.RunRequest request, CancellationToken cancellationToken) =>
        new(request.Input.TryGetProperty("query", out var query) && query.GetString() == Refused ? "The workspace is past its run quota." : null);
}

/// <summary>A stream of a run's events, read to its end.</summary>
public sealed record RunStream(HttpStatusCode Status, string? MediaType, string Text, IReadOnlyList<StreamedEvent> Events, string? Run, string? Session)
{
    /// <summary>The text of the run's content events.</summary>
    public string Content => string.Concat(Events.Where(found => found.Type == "content.delta").Select(found => found.Data.GetProperty("data").GetProperty("text").GetString()));

    /// <summary>The types of the events, in order.</summary>
    public IReadOnlyList<string> Types => [.. Events.Select(found => found.Type)];
}

/// <summary>One server-sent event: its id, its type, and its data, a run event.</summary>
public sealed record StreamedEvent(long Id, string Type, JsonElement Data);

/// <summary>Tests credentials of the kind <c>stub-test</c>: <c>good</c> works; anything else fails, with a message that repeats it.</summary>
internal sealed class StubCredentialTester : IToolCredentialTester
{
    public const string Kind = "stub-test";

    string IToolCredentialTester.Kind => Kind;

    public Task<ToolCredentialTestResult> TestAsync(string value, CancellationToken cancellationToken) =>
        Task.FromResult(value == "good" ? new ToolCredentialTestResult(true, "Connected.") : new ToolCredentialTestResult(false, $"Refused {value}."));
}
