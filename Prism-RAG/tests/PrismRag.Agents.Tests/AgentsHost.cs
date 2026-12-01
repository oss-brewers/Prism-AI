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
/// Begin and agent node types in place of those of WP-6.5 and WP-6.6, and a stub tool.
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
        _host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions { Configure = builder => Stubs(builder.Services) }, TestContext.Current.CancellationToken);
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

    // The shared Begin of the Ingestion module takes no configuration; the stub takes the agent modes.
    private static void Stubs(IServiceCollection services)
    {
        foreach (var begin in services.Where(descriptor => descriptor.ServiceType == typeof(IWorkflowNodeFactory) && descriptor.ImplementationType?.Name == "BeginNodeFactory").ToList())
        {
            services.Remove(begin);
        }

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, StubBeginFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, StubAgentNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, StubLoopFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAgentToolProvider, StubToolProvider>());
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

    /// <summary>Creates a dataset as the client, shared with the workspace or private.</summary>
    public static async Task<(string Id, string Name)> DatasetAsync(PrismRagClient client, string sharing = "workspace")
    {
        var name = $"Dataset {IdFactory.System.NewGuid():N}";
        var (status, body, _) = await SendAsync(client, HttpMethod.Post, "api/v1/datasets", new { name, embeddingModel = EmbeddingModel, sharingScope = sharing });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return (body.GetProperty("id").GetString()!, name);
    }
}
