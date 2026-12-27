using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Client;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Models;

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

    public static string EmbeddingModel => $"main/{ScriptedModelProvider.EmbeddingModel}";

    public static string ChatModel => $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}";

    public async ValueTask InitializeAsync()
    {
        var cancellation = TestContext.Current.CancellationToken;
        Script.Features.Add("agent");
        Script.Features.Add(Application.MemoryExtractionJobHandler.Feature);
        Script.Features.Add(PrismRag.Abstractions.Models.ModelFeatures.Extract("builtin/memory-items"));
        var server = await MemoryServer.ServerAsync();
        _host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Plugins = ScriptedCompletions.Plugins,
            Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
            {
                ["Prism:Rag:Jobs:Queues:memory:Concurrency"] = "1",
            },
            Configure = Script.Configure,
        }, cancellation);

        Host.Identities.Register(Email, platformAdmin: true);

        using var owner = await SignedInAsync(Email);
        Team = Host.Identities.CreateTenant(Host.Identities[Email]);
        owner.Workspace = Team;
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    public PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });

    /// <summary>A client that acts as the user registered under the address, with a token for each request.</summary>
    public PrismRagClient Connect(string email) => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.Identities.Handler(Host.Identities[email], Host.CreateHandler()), MaxRetries = 0 });

    public Task<PrismRagClient> SignedInAsync(string email, string? workspace = null)
    {
        var client = Connect(email);
        client.Workspace = workspace;
        return Task.FromResult(client);
    }

    public Task<PrismRagClient> OwnerAsync() => SignedInAsync(Email, Team);

    /// <summary>A user who joins the team workspace in the role given.</summary>
    public Task<PrismRagClient> MemberAsync(string role)
    {
        var email = $"member-{IdFactory.System.NewGuid():N}@example.com";
        Host.Identities.Join(Host.Identities.Register(email), Team, role);
        return SignedInAsync(email, Team);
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
        return (response.StatusCode, text.Length == 0 ? default : JsonElement.Parse(text).Clone(), response.Headers.ETag?.Tag);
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
