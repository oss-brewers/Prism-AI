using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Messaging;
using PrismRag.Channels.Application;
using PrismRag.Conformance;
using PrismRag.Conversations.Contracts;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Jobs;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Channels.Tests;

/// <summary>
/// What a channel does when its answer cannot come as usual (WP-8.6): an agent answers in its session; an assistant that
/// is gone, or a target that is not an id, gets an apology on the platform; a disabled channel's message is left; a
/// channel whose plugin is gone fails its job; and the routes refuse a change they cannot make.
/// </summary>
[Trait("Category", "Component")]
public sealed class ChannelEdgeTests(ChannelsApiHost host) : IClassFixture<ChannelsApiHost>
{
    private const string Apology = "Sorry, I could not answer that.";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(host.Host.Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Cancellation);
    }

    private async Task<HttpStatusCode> MessageAsync(string channel, string conversation, string text) =>
        await host.WebhookAsync(channel, host.Platform.Request(conversation, text, addressed: true));

    [Fact]
    public async Task An_agent__answers_its_channel_s_messages_in_one_session()
    {
        using var owner = await host.OwnerAsync();
        var (created, agent) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/agents", new { name = $"Echo {IdFactory.System.NewGuid():N}" });
        var agentId = agent.GetProperty("id").GetString()!;
        var canvas = JsonSerializer.Serialize(new
        {
            schemaVersion = "1.0",
            kind = "agent",
            variables = new { },
            nodes = new object[] { new { id = "begin", type = "begin", config = new { mode = "conversational" } }, new { id = "say", type = "message", config = new { text = "Agent heard: {{sys.query}}" } } },
            edges = new[] { new { from = "begin", to = "say" } },
        });
        using (var draft = new HttpRequestMessage(HttpMethod.Get, new Uri($"api/v1/agents/{agentId}/draft", UriKind.Relative)))
        using (var answer = await owner.Http.SendAsync(draft, Cancellation))
        using (var save = new HttpRequestMessage(HttpMethod.Put, new Uri($"api/v1/agents/{agentId}/draft", UriKind.Relative)) { Content = new StringContent($$"""{"canvas":{{canvas}}}""", System.Text.Encoding.UTF8, "application/json") })
        {
            save.Headers.TryAddWithoutValidation("If-Match", answer.Headers.ETag?.ToString());
            using var saved = await owner.Http.SendAsync(save, Cancellation);
            saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Cancellation));
        }

        var (published, publication) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agentId}:publish", new { });
        published.Should().Be(HttpStatusCode.Created, publication.ToString());
        var (made, channel) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/channels", new { name = $"Agent {IdFactory.System.NewGuid():N}", pluginId = FakeChatChannel.Id, targetKind = "agent", targetId = agentId, secret = host.Platform.Secret });
        var id = channel.GetProperty("id").GetString()!;
        await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{id}:enable");
        var conversation = $"agent-{IdFactory.System.NewGuid():N}";

        await MessageAsync(id, conversation, "first");
        var first = await host.RepliesAsync(conversation, 1);
        await MessageAsync(id, conversation, "second");
        var both = await host.RepliesAsync(conversation, 2);

        (created, made).Should().Be((HttpStatusCode.Created, HttpStatusCode.Created));
        first.Should().ContainSingle().Which.Should().Be("Agent heard: first");
        both[1].Should().Be("Agent heard: second");
    }

    [Fact]
    public async Task An_assistant_that_is_gone__or_a_target_that_is_not_an_id__is_answered_with_an_apology()
    {
        using var owner = await host.OwnerAsync();
        var gone = await host.ChannelAsync(owner);
        var notAnId = await host.ChannelAsync(owner);
        await ExecuteAsync($"UPDATE channels SET target_id = '{AssistantId.New()}' WHERE id = '{gone}'");
        await ExecuteAsync($"UPDATE channels SET target_id = 'not-an-id' WHERE id = '{notAnId}'");
        var agentChannel = await host.ChannelAsync(owner);
        await ExecuteAsync($"UPDATE channels SET target_kind = 'agent', target_id = 'not-an-id' WHERE id = '{agentChannel}'");
        var noAgent = await host.ChannelAsync(owner);
        await ExecuteAsync($"UPDATE channels SET target_kind = 'agent', target_id = '{AgentId.New()}' WHERE id = '{noAgent}'");

        await MessageAsync(gone, "gone-1", "Hello?");
        await MessageAsync(notAnId, "bad-1", "Hello?");
        await MessageAsync(agentChannel, "bad-agent-1", "Hello?");
        await MessageAsync(noAgent, "no-agent-1", "Hello?");

        (await host.RepliesAsync("gone-1", 1)).Should().Equal(Apology);
        (await host.RepliesAsync("bad-1", 1)).Should().Equal(Apology);
        (await host.RepliesAsync("bad-agent-1", 1)).Should().Equal(Apology);
        (await host.RepliesAsync("no-agent-1", 1)).Should().Equal(Apology);
    }

    [Fact]
    public async Task A_disabled_channel_s_message__is_left__and_a_channel_whose_plugin_is_gone__fails_its_job()
    {
        using var owner = await host.OwnerAsync();
        var disabled = await host.ChannelAsync(owner);
        await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{disabled}:disable");
        var orphan = await host.ChannelAsync(owner);
        await ExecuteAsync($"UPDATE channels SET plugin_id = 'gone' WHERE id = '{orphan}'");

        var left = await HandleAsync(disabled, "left-1");
        var failed = await HandleAsync(orphan, "orphan-1");
        var webhook = await MessageAsync(orphan, "orphan-2", "hello");

        left.Should().Be(JobOutcome.Completed);
        failed.Should().Be(JobOutcome.Fail("The channel plugin gone is not enabled."));
        webhook.Should().Be(HttpStatusCode.NotFound);
        host.Platform.Received.Should().NotContain(message => message.Conversation == "left-1" || message.Conversation == "orphan-1");
    }

    [Fact]
    public async Task A_change__to_a_channel_that_is_not_there__or_to_settings_its_plugin_refuses__is_refused()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);
        var name = $"Changed {IdFactory.System.NewGuid():N}";

        var (missing, _) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/channels/{Guid.Empty}", new { name, pluginId = FakeChatChannel.Id, targetKind = "assistant", targetId = host.Assistant });
        var (badSettings, _) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/channels/{channel}", new { name, pluginId = FakeChatChannel.Id, targetKind = "assistant", targetId = host.Assistant, settings = new { workspaceName = 7 } });
        var (badName, _) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/channels/{channel}", new { name = "", pluginId = FakeChatChannel.Id, targetKind = "assistant", targetId = host.Assistant });
        await ExecuteAsync($"UPDATE channels SET plugin_id = 'gone' WHERE id = '{channel}'");
        var (orphan, _) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/channels/{channel}", new { name, pluginId = "gone", targetKind = "assistant", targetId = host.Assistant });
        var (runtime, _) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/channels/{Guid.Empty}/runtime");
        var (enable, _) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{Guid.Empty}:enable");
        var (delete, _) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/channels/{Guid.Empty}");
        var (listed, list) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/channels");

        (missing, badSettings, badName, orphan, runtime).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.NotFound));
        (enable, delete, listed).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.OK));
        list.EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Contain(channel);
    }

    [Fact]
    public async Task The_runtime__runs_only_on_a_host_with_the_channels_role__and_stops_when_asked()
    {
        RoleGate Gate(string roles) => new(HostRoleOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [HostRoleOptions.Setting] = roles }).Build(), HostKind.Worker));
        using var idle = ActivatorUtilities.CreateInstance<ChannelRuntimeService>(host.Host.App.Services, Gate("sync"));
        using var running = ActivatorUtilities.CreateInstance<ChannelRuntimeService>(host.Host.App.Services, Gate("channels"));

        await idle.StartAsync(Cancellation);
        await idle.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
        await running.StartAsync(Cancellation);
        await Task.Delay(300, Cancellation);
        await running.StopAsync(Cancellation);

        idle.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
        running.ExecuteTask!.IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task A_connection_another_host_holds__is_left_to_it__and_one_the_platform_refuses__waits_and_says_why()
    {
        using var owner = await host.OwnerAsync();
        var held = Guid.Parse(await host.ChannelAsync(owner, FakeChatChannel.LiveId));
        ChannelRuntimeService Runtime() => ActivatorUtilities.CreateInstance<ChannelRuntimeService>(host.Host.App.Services,
            Microsoft.Extensions.Options.Options.Create(new ChannelRuntimeOptions { Backoff = TimeSpan.FromMinutes(5), MaximumBackoff = TimeSpan.FromMinutes(10) }));
        var first = Runtime();
        var second = Runtime();

        await first.ReconcileAsync(Cancellation);
        await second.ReconcileAsync(Cancellation);
        var heldByFirst = (first.Connected.Contains(held), second.Connected.Contains(held));
        await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{held}:disable");
        await first.ReconcileAsync(Cancellation);

        var refused = await host.ChannelAsync(owner, FakeChatChannel.LiveId);
        host.Platform.RefuseConnections = true;
        try
        {
            await second.ReconcileAsync(Cancellation);
            await second.ReconcileAsync(Cancellation);
        }
        finally
        {
            host.Platform.RefuseConnections = false;
        }

        var (_, runtime) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/channels/{refused}/runtime");
        heldByFirst.Should().Be((true, false), "one host holds a connection under its lease");
        runtime.GetProperty("state").GetString().Should().NotBe("connected");
        runtime.GetProperty("lastError").GetString().Should().Contain("cannot be reached");
        second.Connected.Should().NotContain(Guid.Parse(refused));
        await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{refused}:disable");
        await second.ReconcileAsync(Cancellation);
    }

    [Fact]
    public async Task A_message_whose_conversation_is_being_answered__is_put_off__and_answered_once_it_is_free()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);
        var conversation = $"busy-{IdFactory.System.NewGuid():N}";
        var leases = host.Host.App.Services.GetRequiredService<ILeaseProvider>();
        var lease = (await leases.TryAcquireAsync(ChannelMessageJobHandler.LeaseOf(Guid.Parse(channel), conversation), TimeSpan.FromMinutes(1), Cancellation))!;

        var outcome = await HandleAsync(channel, conversation);
        await Task.Delay(2500, Cancellation);
        var whileBusy = host.Platform.Received.Count(message => message.Conversation == conversation);
        await lease.ReleaseAsync(Cancellation);
        var replies = await host.RepliesAsync(conversation, 1);

        outcome.Should().Be(JobOutcome.Completed, "the message waits in the queue, not in a worker");
        whileBusy.Should().Be(0);
        replies.Should().Equal("You said: hello");
        (await leases.TryAcquireAsync(ChannelMessageJobHandler.LeaseOf(Guid.Parse(channel), $"{conversation}-other"), TimeSpan.FromSeconds(5), Cancellation)).Should().NotBeNull("another conversation is not held up");
    }

    [Fact]
    public async Task A_message_whose_session_answers_a_question_of_the_owner__is_put_off_too__and_not_apologised_for()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);
        var conversation = $"owner-{IdFactory.System.NewGuid():N}";

        var outcome = await HandleAsync(channel, conversation, replaced: new BusyAssistant());
        var replies = await host.RepliesAsync(conversation, 1);

        outcome.Should().Be(JobOutcome.Completed);
        replies.Should().Equal("You said: hello");
    }

    [Fact]
    public async Task A_message_whose_conversation_stays_busy__is_given_up_after_an_hour()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);
        var conversation = $"stuck-{IdFactory.System.NewGuid():N}";

        var outcome = await HandleAsync(channel, conversation, age: TimeSpan.FromMinutes(61), replaced: new BusyAssistant());

        outcome.Should().BeOfType<FailedJobOutcome>().Which.Reason.Should().Contain("busy");
    }

    /// <summary>The services of the host, with an assistant whose conversation is answering already.</summary>
    private sealed class BusyAssistant : IAssistantCompletionService
    {
        public Task<Result<ICompletionStream>> StartAsync(WorkspaceId workspace, AssistantId assistant, CompletionRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<Result<ICompletionStream>>(Error.Conflict(CompletionErrors.InProgress, "The conversation is answering a question already."));

        public Task<IReadOnlyList<AssistantSummary>> ListAssistantsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AssistantSummary>>([]);
    }

    private sealed class Replacing(IServiceProvider services, IAssistantCompletionService completions) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IAssistantCompletionService) ? completions : services.GetService(serviceType);
    }

    // Answers a message of a channel as a worker of the channels queue would.
    private async Task<JobOutcome> HandleAsync(string channel, string conversation, TimeSpan age = default, IAssistantCompletionService? replaced = null)
    {
        var message = new InboundMessage { MessageId = $"m-{IdFactory.System.NewGuid():N}", ConversationKey = conversation, SenderId = "u1", Text = "hello", ReceivedAt = TimeProvider.System.GetUtcNow() - age };
        var job = new ChannelMessageJob(WorkspaceId.Parse(host.Team), Guid.Parse(channel), message);
        var envelope = new JobEnvelope { JobId = IdFactory.System.NewGuid().ToString("N"), Queue = ChannelMessageJob.Queue, JobType = ChannelMessageJob.JobType, Workspace = job.Workspace, Routing = new Dictionary<string, string>(StringComparer.Ordinal) };
        JobOutcome outcome = JobOutcome.Completed;
        await host.InTeamAsync(async services =>
            outcome = await ActivatorUtilities.CreateInstance<ChannelMessageJobHandler>(services, replaced is null ? services : new Replacing(services, replaced)).HandleAsync(job, new JobContext(envelope, 1, 3), Cancellation));
        return outcome;
    }
}
