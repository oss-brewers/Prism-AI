using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Operations;
using PrismRag.Client;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Models.Tests;

[CollectionDefinition(Name)]
public sealed class ModelsDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Models database";
}

/// <summary>
/// The API host on a test server with the scripted model provider, an operator default for chat, every log record
/// and span tag kept for the secret-leak test, and every usage record the gateway writes. It makes a platform administrator, who acts in a team workspace.
/// </summary>
public sealed class ModelsHost(PostgresFixture server) : IAsyncLifetime
{
    public const string Email = "models-owner@example.com";

    /// <summary>The operator's default chat model for new workspaces.</summary>
    public const string PlatformChatDefault = "scripted-chat@main@scripted";

    private readonly ConcurrentQueue<string> _logs = new();
    private readonly ConcurrentQueue<string> _tags = new();
    private ActivityListener? _listener;
    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    /// <summary>Every log message written so far, formatted, with its exception.</summary>
    public IReadOnlyCollection<string> Logs => _logs;

    /// <summary>Every span tag value seen so far.</summary>
    public IReadOnlyCollection<string> Tags => _tags;

    /// <summary>Every usage record the gateway wrote.</summary>
    public RecordingUsageSink Usage { get; } = new();

    public ScriptedModelProvider Provider => Host.App.Services.GetServices<IModelProviderPlugin>().OfType<ScriptedModelProvider>().Single();

    /// <summary>The team workspace the owner acts in.</summary>
    public string Team { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                foreach (var tag in activity.TagObjects)
                {
                    _tags.Enqueue($"{tag.Key}={tag.Value}");
                }
            },
        };
        ActivitySource.AddActivityListener(_listener);
        _host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["PrismRag:Models:PlatformDefaults:chat"] = PlatformChatDefault,
                ["PrismRag:Models:Gateway:UsageFlushInterval"] = "00:00:00.050",
            },
            Configure = builder =>
            {
                builder.Logging.AddProvider(new CollectingLoggerProvider(_logs));
                builder.Services.AddSingleton<IUsageSink>(Usage);
            },
        }, TestContext.Current.CancellationToken);

        using var client = Connect();
        await client.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: TestContext.Current.CancellationToken);
        using var owner = await SignedInAsync(Email);
        var team = await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Models team" }, cancellationToken: TestContext.Current.CancellationToken);
        Team = team!.Id!;
    }

    public async ValueTask DisposeAsync()
    {
        _listener?.Dispose();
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

    /// <summary>The owner, acting in the team workspace.</summary>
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

    /// <summary>Creates an instance of the scripted provider in the team workspace, with the valid key unless told otherwise.</summary>
    public static async Task<ProviderInstanceResponse> InstanceAsync(PrismRagClient owner, string? name = null, string? apiKey = ScriptedModelProvider.ValidKey, Dictionary<string, string>? settings = null)
    {
        var created = await SendAsync<ProviderInstanceResponse>(owner, HttpMethod.Post, "api/v1/provider-instances", new CreateProviderInstanceRequest(ScriptedModelProvider.ProviderId, name ?? $"instance-{IdFactory.System.NewGuid():N}", Settings: settings, ApiKey: apiKey), HttpStatusCode.Created);
        return created;
    }

    /// <summary>Sends a request and reads the answer, which must have the status given.</summary>
    public static async Task<T> SendAsync<T>(PrismRagClient client, HttpMethod method, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await SendRawAsync(client, method, path, body);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(expected, text);
        return System.Text.Json.JsonSerializer.Deserialize<T>(text, System.Text.Json.JsonSerializerOptions.Web)!;
    }

    public static async Task<HttpResponseMessage> SendRawAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        return await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Keeps every log message, formatted, with its exception.</summary>
    private sealed class CollectingLoggerProvider(ConcurrentQueue<string> messages) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Collecting(messages);

        public void Dispose()
        {
        }

        private sealed class Collecting(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                messages.Enqueue(state.ToString() ?? string.Empty);
                return null;
            }

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                messages.Enqueue($"{formatter(state, exception)} {exception}");
        }
    }
}
