using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Client;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Plugins.Nodes;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Memory.Tests;

/// <summary>
/// The API host with the real agent nodes, the memory queue served, the chat model's answers to agents and to the
/// extraction scripted, and a team workspace whose owner has the scripted provider, with its chat and embedding models as
/// the defaults.
/// </summary>
public sealed class MemoryApiHost : IAsyncLifetime
{
    public const string Email = "memory-owner@example.com";

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public ScriptedCompletions Script { get; } = new() { ScriptRetrieval = true };

    public string Team { get; private set; } = string.Empty;

    public static string EmbeddingModel => $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}";

    public static string ChatModel => $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}";

    public async ValueTask InitializeAsync()
    {
        var cancellation = TestContext.Current.CancellationToken;
        Script.Features.Add("agent");
        Script.Features.Add(Application.MemoryExtractionJobHandler.Feature);
        var server = await MemoryServer.ServerAsync();
        _host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Plugins = [.. ScriptedCompletions.Plugins, typeof(NodesPlugin).Assembly],
            Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
            {
                ["PrismRag:Plugins:Load:Enabled:6"] = NodesPlugin.PluginId,
                ["PrismRag:Jobs:Queues:memory:Concurrency"] = "1",
            },
            Configure = Script.Configure,
        }, cancellation);

        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: cancellation);
        }

        using var owner = await SignedInAsync(Email);
        Team = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Memory team" }, cancellationToken: cancellation))!.Id!;
        owner.Workspace = Team;
        (await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey })).Status.Should().Be(HttpStatusCode.Created);
        (await SendAsync(owner, HttpMethod.Put, "api/v1/default-models/embedding", new { model = EmbeddingModel })).Status.Should().Be(HttpStatusCode.OK);
        (await SendAsync(owner, HttpMethod.Put, "api/v1/default-models/chat", new { model = ChatModel })).Status.Should().Be(HttpStatusCode.OK);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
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

    /// <summary>Runs work with the host's services in the team workspace.</summary>
    public async Task InTeamAsync(Func<IServiceProvider, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        using (WorkspaceScope.Begin(WorkspaceId.Parse(Team)))
        {
            await using var scope = Host.App.Services.CreateAsyncScope();
            await work(scope.ServiceProvider);
        }
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        var (status, answer, _) = await SendWithTagAsync(client, method, path, body);
        return (status, answer);
    }

    /// <summary>Sends a request, with an entity tag in <c>If-Match</c> when one is given, and answers the entity tag of the answer as well.</summary>
    public static async Task<(HttpStatusCode Status, JsonElement Body, string? ETag)> SendWithTagAsync(PrismRagClient client, HttpMethod method, string path, object? body = null, string? ifMatch = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative))
        {
            Content = body switch
            {
                null => null,
                string json => new StringContent(json, Encoding.UTF8, "application/json"),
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

    /// <summary>Waits until the condition holds of what the path answers, and answers that.</summary>
    public static async Task<JsonElement> WaitForAsync(PrismRagClient client, string path, Func<JsonElement, bool> condition, string what)
    {
        var until = TimeProvider.System.GetUtcNow() + TimeSpan.FromMinutes(2);
        while (true)
        {
            var (status, body) = await SendAsync(client, HttpMethod.Get, path);
            status.Should().Be(HttpStatusCode.OK, body.ToString());
            if (condition(body))
            {
                return body;
            }

            if (TimeProvider.System.GetUtcNow() > until)
            {
                throw new TimeoutException($"{what} did not happen: {body}");
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }
}
