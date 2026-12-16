using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Security;
using PrismRag.Client;
using PrismRag.Conformance;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Channels.Tests;

/// <summary>One PostgreSQL container for the API hosts of this assembly.</summary>
internal static class ChannelsServer
{
    private static readonly Lazy<Task<PostgresFixture>> _server = new(StartAsync);

    public static Task<PostgresFixture> ServerAsync() => _server.Value;

    private static async Task<PostgresFixture> StartAsync()
    {
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    }
}

/// <summary>
/// The API host with the kit's fake chat platform behind two channels (a webhook one and a long-lived one), the
/// <c>channels</c> queue served, and a team workspace whose owner has the scripted provider in its echo mode, which
/// answers "You said: …", as the default chat model, and an assistant.
/// </summary>
public sealed class ChannelsApiHost : IAsyncLifetime
{
    public const string Email = "channels-owner@example.com";

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public FakePlatform Platform { get; } = new();

    /// <summary>What the channel whose schema marks settings as secret was last given, when it was validated.</summary>
    public SecretFieldsRecord Fields { get; } = new();

    public string Team { get; private set; } = string.Empty;

    public string Assistant { get; private set; } = string.Empty;

    public static string EchoModel => $"{ScriptedModelProvider.ChatModel}@echo@{ScriptedModelProvider.ProviderId}";

    public async ValueTask InitializeAsync()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var server = await ChannelsServer.ServerAsync();
        _host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Plugins = [.. ScriptedCompletions.Plugins, typeof(PrismRag.Plugins.Nodes.NodesPlugin).Assembly],
            Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
            {
                ["PrismRag:Plugins:Load:Enabled:6"] = PrismRag.Plugins.Nodes.NodesPlugin.PluginId,
                ["PrismRag:Jobs:Queues:channels:Concurrency"] = "2",
                ["PrismRag:Channels:Dispatch:MinimumInterval"] = "00:00:00.010",
                ["PrismRag:Channels:Dispatch:Backoff"] = "00:00:00.010",
                ["PrismRag:Channels:Runtime:Lease"] = "00:00:47",
            },
            Configure = builder =>
            {
                builder.Services.AddSingleton<IChatChannel>(provider => new FakeChatChannel(Platform, provider.GetRequiredService<ISecretStore>()));
                builder.Services.AddSingleton<IChatChannel>(provider => new FakeChatChannel(Platform, provider.GetRequiredService<ISecretStore>(), ChannelTransport.LongLived));
                builder.Services.AddSingleton<IChatChannel>(provider => new SecretFieldsChannel(Fields, provider.GetRequiredService<ISecretStore>()));
            },
        }, cancellation);

        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: cancellation);
        }

        using var owner = await SignedInAsync(Email);
        Team = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Channels team" }, cancellationToken: cancellation))!.Id!;
        owner.Workspace = Team;
        (await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "echo", apiKey = ScriptedModelProvider.ValidKey, settings = new Dictionary<string, string> { ["mode"] = "echo" } })).Status.Should().Be(HttpStatusCode.Created);
        (await SendAsync(owner, HttpMethod.Put, "api/v1/default-models/chat", new { model = EchoModel })).Status.Should().Be(HttpStatusCode.OK);
        var (created, assistant) = await SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Helper" });
        created.Should().Be(HttpStatusCode.Created, assistant.ToString());
        Assistant = assistant.GetProperty("id").GetString()!;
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

    /// <summary>A channel of the assistant on the fake platform, enabled, with the platform's secret.</summary>
    public async Task<string> ChannelAsync(PrismRagClient owner, string plugin = FakeChatChannel.Id, string groupMode = "mention")
    {
        var (status, channel) = await SendAsync(owner, HttpMethod.Post, "api/v1/channels", new
        {
            name = $"Channel {IdFactory.System.NewGuid():N}",
            pluginId = plugin,
            targetKind = "assistant",
            targetId = Assistant,
            secret = Platform.Secret,
            groupMode,
            settings = new { workspaceName = "Acme" },
        });
        status.Should().Be(HttpStatusCode.Created, channel.ToString());
        var id = channel.GetProperty("id").GetString()!;
        (await SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{id}:enable")).Status.Should().Be(HttpStatusCode.OK);
        return id;
    }

    /// <summary>Posts a platform's webhook request to a channel, as the platform would, without a session.</summary>
    public async Task<HttpStatusCode> WebhookAsync(string channel, InboundHttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var anonymous = Connect();
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/hooks/channels/{channel}", UriKind.Relative)) { Content = new ByteArrayContent(request.Body.ToArray()) };
        foreach (var (name, value) in request.Headers)
        {
            message.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await anonymous.Http.SendAsync(message, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    /// <summary>Waits until the platform has received the messages of a conversation given, and answers them.</summary>
    public async Task<List<string>> RepliesAsync(string conversation, int count)
    {
        var until = TimeProvider.System.GetUtcNow().AddMinutes(1);
        while (true)
        {
            var replies = Platform.Received.Where(message => message.Conversation == conversation).Select(message => message.Text).ToList();
            if (replies.Count >= count)
            {
                return replies;
            }

            TimeProvider.System.GetUtcNow().Should().BeBefore(until, $"{count} replies reach the platform");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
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
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }
}

/// <summary>What <see cref="SecretFieldsChannel"/> was last given.</summary>
public sealed class SecretFieldsRecord
{
    public string? Secret { get; set; }

    public string? Settings { get; set; }
}

/// <summary>
/// A platform whose schema marks two settings as secret (<c>"format": "secret"</c>), which the module keeps in the secret
/// store as one JSON object; validating it records the secret and settings it was given.
/// </summary>
public sealed class SecretFieldsChannel(SecretFieldsRecord record, ISecretStore secrets) : IChatChannel
{
    public const string Id = "fake-fields";

    public ChannelDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Fake platform (secret settings)",
        Transport = ChannelTransport.Webhook,
        ConfigSchema = PrismRag.Abstractions.Common.JsonSchemaDocument.Parse("""
            {"type":"object","properties":{"workspaceName":{"type":"string"},"token":{"type":"string","format":"secret"},"signing":{"type":"string","format":"secret"}}}
            """),
    };

    public async Task<PrismRag.Abstractions.Common.ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        record.Secret = config.Credential is { } reference ? await secrets.RevealAsync(reference, cancellationToken) : null;
        record.Settings = config.Settings.GetRawText();
        return PrismRag.Abstractions.Common.ValidationOutcome.Valid;
    }

    public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken) => Task.FromResult(WebhookReply.Accepted);

    public Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken) => Task.CompletedTask;
}
