using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Errors;
using PrismRag.Channels.Application;
using PrismRag.Channels.Contracts;
using PrismRag.Channels.Domain;
using PrismRag.Conformance;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Channels.Tests;

/// <summary>
/// A platform's message answered (FR-CH-003, FR-CH-004): the assistant's answer sent back, each platform conversation its
/// own session, a group message that does not mention the assistant left alone unless the channel answers everything.
/// </summary>
[Trait("Category", "Component")]
public sealed class ChannelInboxTests(ChannelsApiHost host) : IClassFixture<ChannelsApiHost>
{
    [Fact]
    public async Task A_message__is_answered_by_the_assistant__in_the_platform_conversation_s_own_session()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);
        var first = $"chat-{IdFactory.System.NewGuid():N}";
        var second = $"chat-{IdFactory.System.NewGuid():N}";

        (await host.WebhookAsync(channel, host.Platform.Request(first, "Hello there", addressed: true))).Should().Be(HttpStatusCode.OK);
        var reply = await host.RepliesAsync(first, 1);
        await host.WebhookAsync(channel, host.Platform.Request(first, "And again", addressed: true));
        await host.RepliesAsync(first, 2);
        await host.WebhookAsync(channel, host.Platform.Request(second, "Elsewhere", addressed: true));
        await host.RepliesAsync(second, 1);

        reply.Single().Should().Contain("Hello there");
        var sessions = new List<Guid?>();
        await host.InTeamAsync(async services =>
        {
            var context = services.GetRequiredService<Infrastructure.ChannelsDbContext>();
            sessions.Add((await context.Conversations.FirstAsync(conversation => conversation.ConversationKey == first, TestContext.Current.CancellationToken)).SessionId);
            sessions.Add((await context.Conversations.FirstAsync(conversation => conversation.ConversationKey == second, TestContext.Current.CancellationToken)).SessionId);
        });
        sessions.Should().OnlyContain(session => session != null).And.OnlyHaveUniqueItems("each platform conversation has a session of its own");
    }

    [Fact]
    public async Task A_group_message_that_does_not_mention_the_assistant__is_left_alone__unless_the_channel_answers_all()
    {
        using var owner = await host.OwnerAsync();
        var mention = await host.ChannelAsync(owner);
        var all = await host.ChannelAsync(owner, groupMode: "all");
        var quiet = $"group-{IdFactory.System.NewGuid():N}";
        var busy = $"group-{IdFactory.System.NewGuid():N}";

        await host.WebhookAsync(mention, host.Platform.Request(quiet, "chatter among people", addressed: false));
        await host.WebhookAsync(all, host.Platform.Request(busy, "chatter among people", addressed: false));
        await host.RepliesAsync(busy, 1);
        await Task.Delay(500, TestContext.Current.CancellationToken);

        host.Platform.Received.Should().NotContain(message => message.Conversation == quiet);
    }
}

/// <summary>The webhook route (FR-CH-003): an unsigned request refused, a signed one answered at once and processed afterwards.</summary>
[Trait("Category", "Component")]
public sealed class ChannelWebhookEndpointTests(ChannelsApiHost host) : IClassFixture<ChannelsApiHost>
{
    [Fact]
    public async Task An_unsigned_request__is_refused__and_a_disabled_or_unknown_channel_is_not_found()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);
        var conversation = $"forged-{IdFactory.System.NewGuid():N}";

        var forged = await host.WebhookAsync(channel, host.Platform.Request(conversation, "hello", addressed: true, secret: "not the platform's"));
        await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{channel}:disable");
        var disabled = await host.WebhookAsync(channel, host.Platform.Request(conversation, "hello", addressed: true));
        var unknown = await host.WebhookAsync(IdFactory.System.NewGuid().ToString(), host.Platform.Request(conversation, "hello", addressed: true));
        await Task.Delay(300, TestContext.Current.CancellationToken);

        (forged, disabled, unknown).Should().Be((HttpStatusCode.Unauthorized, HttpStatusCode.NotFound, HttpStatusCode.NotFound));
        host.Platform.Received.Should().NotContain(message => message.Conversation == conversation);
    }

    [Fact]
    public async Task A_signed_request__is_accepted_at_once__and_answered_afterwards()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);
        var conversation = $"fast-{IdFactory.System.NewGuid():N}";
        var started = TimeProvider.System.GetTimestamp();

        var accepted = await host.WebhookAsync(channel, host.Platform.Request(conversation, "Quick", addressed: true));
        var elapsed = TimeProvider.System.GetElapsedTime(started);
        var replies = await host.RepliesAsync(conversation, 1);

        accepted.Should().Be(HttpStatusCode.OK);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "the platform's request is answered before the assistant is");
        replies.Single().Should().Contain("Quick");
    }
}

/// <summary>The channel routes (FR-CH-001, FR-CH-005): made, read without its secret, changed, enabled, disabled and deleted, by owners and admins only.</summary>
[Trait("Category", "Component")]
public sealed class ChannelEndpointsTests(ChannelsApiHost host) : IClassFixture<ChannelsApiHost>
{
    [Fact]
    public async Task A_channel__is_made_without_showing_its_secret__changed__enabled__and_deleted()
    {
        using var owner = await host.OwnerAsync();
        var (listed, plugins) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/channel-plugins");
        var (created, channel) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/channels", new { name = "Support", pluginId = FakeChatChannel.Id, targetKind = "assistant", targetId = host.Assistant, secret = host.Platform.Secret });
        var id = channel.GetProperty("id").GetString()!;
        var (changed, renamed) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/channels/{id}", new { name = "Help desk", pluginId = FakeChatChannel.Id, targetKind = "assistant", targetId = host.Assistant, groupMode = "all" });
        var (enabled, on) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{id}:enable");
        var (_, runtime) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/channels/{id}/runtime");
        var (otherPlugin, _) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/channels/{id}", new { name = "Help desk", pluginId = FakeChatChannel.LiveId, targetKind = "assistant", targetId = host.Assistant });
        var (deleted, _) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/channels/{id}");
        var (gone, problem) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/channels/{id}");

        listed.Should().Be(HttpStatusCode.OK);
        plugins.EnumerateArray().Select(plugin => (plugin.GetProperty("id").GetString(), plugin.GetProperty("transport").GetString()))
            .Should().Contain([(FakeChatChannel.Id, "webhook"), (FakeChatChannel.LiveId, "long_lived")]);
        created.Should().Be(HttpStatusCode.Created, channel.ToString());
        (channel.GetProperty("hasSecret").GetBoolean(), channel.GetProperty("enabled").GetBoolean(), channel.GetProperty("groupMode").GetString(), channel.GetProperty("webhookPath").GetString())
            .Should().Be((true, false, "mention", $"/api/v1/hooks/channels/{id}"));
        channel.ToString().Should().NotContain(host.Platform.Secret);
        (changed, renamed.GetProperty("name").GetString(), renamed.GetProperty("groupMode").GetString(), renamed.GetProperty("hasSecret").GetBoolean()).Should().Be((HttpStatusCode.OK, "Help desk", "all", true));
        (enabled, on.GetProperty("enabled").GetBoolean()).Should().Be((HttpStatusCode.OK, true));
        runtime.GetProperty("state").GetString().Should().Be("idle", "a webhook channel holds no connection");
        otherPlugin.Should().Be(HttpStatusCode.BadRequest);
        deleted.Should().Be(HttpStatusCode.NoContent);
        (gone, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.NotFound, ChannelErrors.NotFound));
    }

    [Fact]
    public async Task Settings_the_schema_marks_as_secret__are_kept_in_the_secret_store__and_one_left_out_of_a_change_is_kept()
    {
        using var owner = await host.OwnerAsync();
        var name = $"Fields {IdFactory.System.NewGuid():N}";

        var (created, channel) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/channels", new { name, pluginId = SecretFieldsChannel.Id, targetKind = "assistant", targetId = host.Assistant, settings = new { workspaceName = "A", token = "first-token", signing = "first-signing" } });
        var id = channel.GetProperty("id").GetString()!;
        await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{id}:enable");
        var first = (host.Fields.Secret, host.Fields.Settings);
        var (_, changed) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/channels/{id}", new { name, pluginId = SecretFieldsChannel.Id, targetKind = "assistant", targetId = host.Assistant, settings = new { workspaceName = "B", token = "second-token" } });
        await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{id}:enable");

        created.Should().Be(HttpStatusCode.Created, channel.ToString());
        channel.GetProperty("settings").ToString().Should().Be("""{"workspaceName":"A"}""");
        channel.GetProperty("hasSecret").GetBoolean().Should().BeTrue();
        first.Secret.Should().Be("""{"token":"first-token","signing":"first-signing"}""");
        System.Text.Json.JsonDocument.Parse(first.Settings!).RootElement.EnumerateObject().Select(field => field.Name).Should().Equal("workspaceName");
        changed.GetProperty("settings").ToString().Should().Be("""{"workspaceName":"B"}""");
        System.Text.Json.JsonDocument.Parse(host.Fields.Secret!).RootElement.EnumerateObject().Select(field => (field.Name, field.Value.GetString()))
            .Should().BeEquivalentTo([("token", (string?)"second-token"), ("signing", (string?)"first-signing")]);
        var (_, single) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/channels/{id}", new { name, pluginId = SecretFieldsChannel.Id, targetKind = "assistant", targetId = host.Assistant, secret = "one-value", settings = new { workspaceName = "C" } });
        await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{id}:enable");
        single.GetProperty("hasSecret").GetBoolean().Should().BeTrue();
        System.Text.Json.JsonDocument.Parse(host.Fields.Secret!).RootElement.GetProperty("secret").GetString().Should().Be("one-value", "a single secret joins the fields kept");
    }

    [Theory]
    [InlineData("""{"type":"object","properties":{"token":{"type":"string","format":"secret"},"name":{"type":"string"},"size":{"format":5},"flag":true}}""", "token")]
    [InlineData("""{"type":"object","properties":[{"token":{"format":"secret"}}]}""", "")]
    [InlineData("""{"type":"object"}""", "")]
    [InlineData("""["not","a","schema"]""", "")]
    public void The_settings_a_schema_marks_as_secret__are_its_top_level_properties_with_the_secret_format(string schema, string secret)
    {
        using var document = JsonDocument.Parse(schema);

        ChannelService.SecretFields(document.RootElement).Should().Equal(secret.Length == 0 ? [] : [secret]);
    }

    [Theory]
    [InlineData("one plain value")]
    [InlineData("42")]
    public async Task A_secret_kept_as_one_value__has_no_fields_to_carry_into_a_plugin_whose_settings_are_secret(string kept)
    {
        using var owner = await host.OwnerAsync();
        var name = $"Kept {IdFactory.System.NewGuid():N}";
        var (_, channel) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/channels", new { name, pluginId = SecretFieldsChannel.Id, targetKind = "assistant", targetId = host.Assistant, settings = new { workspaceName = "A", signing = "first-signing" } });
        var id = Guid.Parse(channel.GetProperty("id").GetString()!);

        // A secret stored before the plugin named its fields: one value, not an object of them.
        await host.InTeamAsync(async services =>
        {
            var reference = await services.GetRequiredService<PrismRag.Abstractions.Security.ISecretStore>().StoreAsync(PrismRag.Abstractions.Security.SecretScope.ForWorkspace(WorkspaceId.Parse(host.Team)), ChannelService.SecretName(id), kept, TestContext.Current.CancellationToken);
            var context = services.GetRequiredService<PrismRag.Channels.Infrastructure.ChannelsDbContext>();
            (await context.Channels.SingleAsync(candidate => candidate.Id == id, TestContext.Current.CancellationToken)).KeepSecret(reference.Value, TimeProvider.System.GetUtcNow());
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        var (changed, body) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/channels/{id}", new { name, pluginId = SecretFieldsChannel.Id, targetKind = "assistant", targetId = host.Assistant, settings = new { workspaceName = "A", token = "moved-token" } });
        await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{id}:enable");

        changed.Should().Be(HttpStatusCode.OK, body.ToString());
        System.Text.Json.JsonDocument.Parse(host.Fields.Secret!).RootElement.EnumerateObject().Select(field => field.Name).Should().Equal("token");
    }

    [Fact]
    public async Task A_channel_that_is_not_valid__is_refused__and_one_without_its_secret_cannot_be_enabled()
    {
        using var owner = await host.OwnerAsync();

        var (unknown, unknownProblem) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/channels", new { name = "X", pluginId = "missing", targetKind = "assistant", targetId = host.Assistant });
        var (invalid, invalidProblem) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/channels", new { name = "", pluginId = FakeChatChannel.Id, targetKind = "robot", targetId = "", groupMode = "sometimes", settings = new[] { 1 } });
        var (badSettings, _) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/channels", new { name = "Y", pluginId = FakeChatChannel.Id, targetKind = "assistant", targetId = host.Assistant, settings = new { workspaceName = 7 } });
        var (_, secretless) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/channels", new { name = $"Z {IdFactory.System.NewGuid():N}", pluginId = FakeChatChannel.Id, targetKind = "agent", targetId = AgentId.New().ToString() });
        var (enabling, refusal) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{secretless.GetProperty("id").GetString()}:enable");

        (unknown, unknownProblem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ChannelErrors.PluginUnknown));
        invalid.Should().Be(HttpStatusCode.BadRequest);
        invalidProblem.GetProperty("errors").EnumerateObject().Select(field => field.Name).Should().BeEquivalentTo("name", "targetKind", "targetId", "groupMode", "settings");
        badSettings.Should().Be(HttpStatusCode.BadRequest);
        (enabling, refusal.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ChannelErrors.Invalid));
    }

    [Fact]
    public async Task Only_owners_and_admins__manage_channels__and_only_in_their_workspace()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);
        using var editor = await host.MemberAsync("editor");
        using var elsewhere = await host.SignedInAsync(ChannelsApiHost.Email);
        elsewhere.Workspace = (await elsewhere.V1.Workspaces.PostAsync(new Client.Generated.Models.CreateWorkspaceRequest { Name = $"Other {IdFactory.System.NewGuid():N}" }, cancellationToken: TestContext.Current.CancellationToken))!.Id!;

        var (forbidden, _) = await ChannelsApiHost.SendAsync(editor, HttpMethod.Get, "api/v1/channels");
        var (catalogue, _) = await ChannelsApiHost.SendAsync(editor, HttpMethod.Get, "api/v1/channel-plugins");
        var (notThere, _) = await ChannelsApiHost.SendAsync(elsewhere, HttpMethod.Get, $"api/v1/channels/{channel}");

        (forbidden, catalogue, notThere).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.OK, HttpStatusCode.NotFound));
    }
}

/// <summary>The connections of long-lived channels (FR-CH-007): made when enabled, closed when disabled, made again after a drop, the status saying why, one host at a time.</summary>
[Trait("Category", "Component")]
public sealed class ChannelRuntimeServiceTests(ChannelsApiHost host) : IClassFixture<ChannelsApiHost>
{
    private ChannelRuntimeService Runtime() => ActivatorUtilities.CreateInstance<ChannelRuntimeService>(host.Host.App.Services,
        Options.Create(new ChannelRuntimeOptions { Backoff = TimeSpan.FromMilliseconds(200), MaximumBackoff = TimeSpan.FromSeconds(1) }));

    private static async Task<JsonElement> RuntimeOfAsync(Client.PrismRagClient owner, string channel) =>
        (await ChannelsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/channels/{channel}/runtime")).Body;

    [Fact]
    public async Task Enabling__connects__a_pushed_message_is_answered__and_disabling_closes_the_connection()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner, FakeChatChannel.LiveId);
        var runtime = Runtime();
        var conversation = $"live-{IdFactory.System.NewGuid():N}";

        await runtime.ReconcileAsync(TestContext.Current.CancellationToken);
        var connected = await RuntimeOfAsync(owner, channel);
        await host.Platform.PushAsync(conversation, "Over the connection", TestContext.Current.CancellationToken);
        var replies = await host.RepliesAsync(conversation, 1);
        await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{channel}:disable");
        await runtime.ReconcileAsync(TestContext.Current.CancellationToken);

        connected.GetProperty("state").GetString().Should().Be("connected");
        runtime.Connected.Should().NotContain(Guid.Parse(channel));
        replies.Should().Contain(reply => reply.Contains("Over the connection", StringComparison.Ordinal), "the other tests' channels may answer too");
        await runtime.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_dropped_connection__is_made_again_after_a_backoff__and_the_status_says_why()
    {
        using var owner = await host.OwnerAsync();
        var channel = Guid.Parse(await host.ChannelAsync(owner, FakeChatChannel.LiveId));
        var runtime = Runtime();
        await runtime.ReconcileAsync(TestContext.Current.CancellationToken);

        host.Platform.RefuseConnections = true;
        host.Platform.Drop();
        await runtime.ReconcileAsync(TestContext.Current.CancellationToken);
        var dropped = await RuntimeOfAsync(owner, channel.ToString());
        await runtime.ReconcileAsync(TestContext.Current.CancellationToken);
        var refused = await RuntimeOfAsync(owner, channel.ToString());
        host.Platform.RefuseConnections = false;
        await Task.Delay(1200, TestContext.Current.CancellationToken);
        await runtime.ReconcileAsync(TestContext.Current.CancellationToken);
        var back = await RuntimeOfAsync(owner, channel.ToString());

        (dropped.GetProperty("state").GetString(), dropped.GetProperty("lastError").GetString()).Should().Be(("reconnecting", "The platform dropped the connection."));
        refused.GetProperty("state").GetString().Should().Be("reconnecting");
        back.GetProperty("state").GetString().Should().Be("connected");
        runtime.Connected.Should().Contain(channel);
        await runtime.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Two_hosts__do_not_both_connect_a_channel()
    {
        using var owner = await host.OwnerAsync();
        var channel = Guid.Parse(await host.ChannelAsync(owner, FakeChatChannel.LiveId));
        var (first, second) = (Runtime(), Runtime());

        await Task.WhenAll(first.ReconcileAsync(TestContext.Current.CancellationToken), second.ReconcileAsync(TestContext.Current.CancellationToken));

        new[] { first.Connected.Contains(channel), second.Connected.Contains(channel) }.Count(held => held).Should().Be(1);
        await first.StopAsync(TestContext.Current.CancellationToken);
        await second.StopAsync(TestContext.Current.CancellationToken);
    }
}

/// <summary>The dispatcher (FR-CH-006): a long answer split at the limit in order, Markdown made plain, the rate kept, a transient failure tried again.</summary>
[Trait("Category", "Unit")]
public sealed class ChannelDispatcherTests
{
    private static ChannelDispatcher Dispatcher(TimeSpan interval) => new(Options.Create(new ChannelDispatchOptions { MinimumInterval = interval, Backoff = TimeSpan.FromMilliseconds(5) }), TimeProvider.System);

    private static ChannelConfig Config => new("channel-1", JsonDocument.Parse("{}").RootElement) { Credential = new Abstractions.Security.SecretRef("fake-platform-signing-value") };

    [Fact]
    public void A_long_answer__is_split_at_paragraphs_lines_sentences_and_words__in_order()
    {
        var text = string.Join("\n\n", Enumerable.Range(1, 6).Select(index => $"Paragraph {index} " + new string('x', 30) + "."));

        var parts = ChannelDispatcher.Split(text, 100);

        parts.Should().OnlyContain(part => part.Length <= 100);
        string.Join("\n\n", parts).Should().Be(text);
        ChannelDispatcher.Split("One sentence here. Another one follows! And a last?", 30).Should().Equal("One sentence here.", "Another one follows!", "And a last?");
        ChannelDispatcher.Split(new string('y', 25), 10).Should().Equal(new string('y', 10), new string('y', 10), new string('y', 5));
    }

    [Fact]
    public void Markdown__is_made_plain_for_a_platform_that_does_not_show_it()
    {
        ChannelDispatcher.Plain("## Title\n**Bold** and *italic* with `code` and [a link](https://x.example).")
            .Should().Be("Title\nBold and italic with code and a link (https://x.example).");
    }

    [Fact]
    public async Task Parts__are_sent_in_order__no_faster_than_the_interval__and_a_transient_failure_is_tried_again()
    {
        var platform = new FakePlatform { FailNextSends = 2 };
        var channel = new FakeChatChannel(platform);
        var started = TimeProvider.System.GetTimestamp();

        await Dispatcher(TimeSpan.FromMilliseconds(100)).SendAsync(channel, Config, "c1", new string('a', 150) + " " + new string('b', 150), "m1", TestContext.Current.CancellationToken);

        platform.Received.Select(message => message.Text[0]).Should().Equal('a', 'b');
        TimeProvider.System.GetElapsedTime(started).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(90), "the second part waits the interval");
    }

    [Fact]
    public async Task A_platform_that_asks_to_wait__is_waited_for__and_a_failure_that_lasts_is_raised()
    {
        var platform = new FakePlatform { ThrottleNext = TimeSpan.FromMilliseconds(50) };
        var channel = new FakeChatChannel(platform);
        await Dispatcher(TimeSpan.Zero).SendAsync(channel, Config, "c2", "hello", null, TestContext.Current.CancellationToken);
        platform.FailNextSends = 10;

        var failing = () => Dispatcher(TimeSpan.Zero).SendAsync(channel, Config, "c3", "hello", null, TestContext.Current.CancellationToken);

        platform.Received.Should().ContainSingle(message => message.Conversation == "c2");
        await failing.Should().ThrowAsync<TransientPortException>();
    }
}

/// <summary>A channel's rules (FR-CH-001): its name, target, group mode and settings, and its plugin kept.</summary>
[Trait("Category", "Unit")]
public sealed class ChannelDomainTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_channel__keeps_its_plugin__and_disabling_it_rests_its_runtime()
    {
        var channel = Channel.Create(IdFactory.System.NewGuid(), WorkspaceId.New(), UserId.New(), new ChannelRequest("Support", "fake", "agent", AgentId.New().ToString()), _now).Value;
        channel.Enable(true, _now);
        channel.Record(new ChannelRuntime(RuntimeStates.Connected, _now));

        var other = channel.Replace(new ChannelRequest("Support", "other", "agent", channel.TargetId), _now);
        channel.Enable(false, _now);

        ((ValidationError)other.Error).Errors.Keys.Should().Equal("pluginId");
        (channel.GroupMode, channel.Enabled, channel.Runtime.State, channel.Settings.ValueKind).Should().Be(("mention", false, "idle", JsonValueKind.Object));
        channel.ToDto().HasSecret.Should().BeFalse();
    }

    [Fact]
    public void A_request_without_its_fields__is_refused_for_each__and_a_secret_setting_that_is_empty_is_dropped()
    {
        var empty = Channel.Create(IdFactory.System.NewGuid(), WorkspaceId.New(), UserId.New(), new ChannelRequest(null!, null!, null!, null!), _now);
        var channel = Channel.Create(IdFactory.System.NewGuid(), WorkspaceId.New(), UserId.New(), new ChannelRequest("Support", "fake", "assistant", AssistantId.New().ToString()) { Settings = JsonSerializer.SerializeToElement(new { team = "a", token = "", signing = 5, keep = "b" }) }, _now).Value;

        var taken = channel.TakeSecrets(["token", "signing"]);
        var noPlugin = channel.Replace(new ChannelRequest("Support", null!, "assistant", channel.TargetId), _now);

        ((ValidationError)empty.Error).Errors.Keys.Should().Contain(["name", "targetKind", "targetId"]);
        taken.Should().BeEmpty("a secret setting that is empty, or not text, is not kept");
        channel.Settings.EnumerateObject().Select(property => property.Name).Should().Equal("team", "keep");
        ((ValidationError)noPlugin.Error).Errors.Keys.Should().Equal("pluginId");
        channel.TakeSecrets([]).Should().BeEmpty();
        FluentActions.Invoking(() => channel.Record(null!)).Should().Throw<ArgumentNullException>();
    }
}
