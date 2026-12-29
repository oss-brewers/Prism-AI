using System.Text.Json;
using Prism.Studio.Extensions;
using Prism.Studio.Plugins.Channels;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Channels.Tests;

/// <summary>T9.6, the inbound path of L07, section 10: a platform's call verified, its message recorded once through the inbox table and queued, the
/// platform answered at once; the job starts one detached run of the channel's app with the trigger <c>channel</c> in the conversation's session, and
/// its follow sends the answer back.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ChannelInboundTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InboundHttpRequest Update(Channel channel, long id, string chat, string text, string chatType = "private", string? secret = null) =>
        new("POST", channel.WebhookPath, JsonSerializer.SerializeToUtf8Bytes(TelegramUpdates.Of(id, chat, text, chatType)))
        {
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["X-Telegram-Bot-Api-Secret-Token"] = secret ?? TelegramChannel.WebhookSecret(FakePlatforms.BotToken, channel.Id.ToString()),
            },
        };

    [Fact]
    public async Task A_platform_s_retry_of_one_message__starts_one_run__whose_answer_goes_back_to_the_conversation()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        var app = await rig.ChannelAppAsync("help");
        var channel = await rig.ChannelAsync(app, TelegramChannel.Id);

        var first = await rig.Receiver.ReceiveAsync(channel.Id, Update(channel, 41, "500", "When did A-7 ship?"), Ct);
        var retry = await rig.Receiver.ReceiveAsync(channel.Id, Update(channel, 41, "500", "When did A-7 ship?"), Ct);
        await rig.DrainAsync();

        (first.StatusCode, retry.StatusCode).Should().Be((200, 200));
        (await rig.CountAsync("SELECT count(*) FROM prism_studio.jobs WHERE kind = 'channel.message'")).Should().Be(1, "the retry is recorded once");
        (await rig.CountAsync("SELECT count(*) FROM prism_studio.run_links WHERE trigger = 'channel'")).Should().Be(1);
        rig.Platforms.Received("telegram").Should().Equal(("500", "It shipped on Monday."));
        var run = (await rig.ScalarAsync("SELECT run_id FROM prism_studio.run_links"))!;
        rig.Agents.StartOf(ChannelRig.Acme, new RunId(run))!.Detached.Should().BeTrue("no caller holds a channel's stream");
    }

    [Fact]
    public async Task A_request_that_fails_verification__is_401__and_queues_nothing__and_an_unknown_or_disabled_channel_is_404()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        var app = await rig.ChannelAppAsync("help");
        var channel = await rig.ChannelAsync(app, TelegramChannel.Id);

        var forged = await rig.Receiver.ReceiveAsync(channel.Id, Update(channel, 1, "500", "hi", secret: "guess"), Ct);
        var unknown = await rig.Receiver.ReceiveAsync(Guid.NewGuid(), Update(channel, 2, "500", "hi"), Ct);
        await rig.Store.EnableAsync(ChannelRig.Acme, channel.Id, false, Ct);
        var disabled = await rig.Receiver.ReceiveAsync(channel.Id, Update(channel, 3, "500", "hi"), Ct);

        (forged.StatusCode, unknown.StatusCode, disabled.StatusCode).Should().Be((401, 404, 404));
        (await rig.CountAsync("SELECT count(*) FROM prism_studio.jobs")).Should().Be(0);
    }

    [Fact]
    public async Task A_group_s_message_that_does_not_address_the_app__is_left_alone__unless_the_channel_answers_every_message()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        var app = await rig.ChannelAppAsync("help");
        var mentions = await rig.ChannelAsync(app, TelegramChannel.Id);
        var everything = await rig.ChannelAsync(app, TelegramChannel.Id, group: ChannelModes.All);

        await rig.Receiver.ReceiveAsync(mentions.Id, Update(mentions, 5, "-100", "lunch?", "group"), Ct);
        await rig.Receiver.ReceiveAsync(everything.Id, Update(everything, 6, "-100", "lunch?", "group"), Ct);

        (await rig.CountAsync("SELECT count(*) FROM prism_studio.jobs WHERE kind = 'channel.message'")).Should().Be(1);
    }

    [Fact]
    public async Task A_conversation_is_one_session__and_a_question_raised_by_the_run_is_answered_by_the_next_message()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        var app = await rig.ChannelAppAsync("triage", "support--triage");
        var channel = await rig.ChannelAsync(app, TelegramChannel.Id);

        await rig.Receiver.ReceiveAsync(channel.Id, Update(channel, 7, "600", "Where is my order?"), Ct);
        await rig.DrainAsync();
        rig.Platforms.Received("telegram").Should().ContainSingle().Which.Text.Should().StartWith("Which order?");

        await rig.Receiver.ReceiveAsync(channel.Id, Update(channel, 8, "600", "A-7"), Ct);
        await rig.DrainAsync();
        await rig.WakeAsync();
        await rig.DrainAsync();

        (await rig.CountAsync("SELECT count(*) FROM prism_studio.run_links")).Should().Be(1, "the answer continues the run that asked");
        (await rig.CountAsync("SELECT count(DISTINCT session_id) FROM prism_studio.channel_conversations")).Should().Be(1);
        (await rig.ScalarAsync("SELECT final_status FROM prism_studio.run_links")).Should().NotBeNull();
        rig.Platforms.Received("telegram").Select(r => r.Text).Should().Contain("Found it.");
        (await rig.CountAsync("SELECT count(*) FROM prism_studio.messages WHERE role = 'user' AND text = 'A-7'")).Should().Be(1);
    }

    [Fact]
    public async Task An_approval__shows_the_inbox_s_link__and_a_run_that_cannot_start_is_a_short_apology_with_its_code()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        var refunds = await rig.ChannelAsync(await rig.ChannelAppAsync("refunds", "support--refunds"), TelegramChannel.Id);
        var broken = await rig.ChannelAsync(await rig.ChannelAppAsync("broken", "support--missing"), TelegramChannel.Id);

        await rig.Receiver.ReceiveAsync(refunds.Id, Update(refunds, 9, "700", "Refund A-7"), Ct);
        await rig.Receiver.ReceiveAsync(broken.Id, Update(broken, 10, "701", "Hello"), Ct);
        await rig.DrainAsync();

        var received = rig.Platforms.Received("telegram");
        received.Should().Contain(r => r.Conversation == "700" && r.Text.Contains("Waiting for approval") && r.Text.Contains("https://studio.example/w/acme/inbox/ag%3A"));
        received.Should().Contain(r => r.Conversation == "701" && r.Text.StartsWith("Sorry, I could not answer that (agent.unknown)"));
    }

    [Fact]
    public async Task A_conversation_s_first_messages_arriving_at_once__begin_one_session__and_are_all_answered()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        var channel = await rig.ChannelAsync(await rig.ChannelAppAsync("help"), TelegramChannel.Id);

        await rig.Receiver.ReceiveAsync(channel.Id, Update(channel, 11, "900", "First?"), Ct);
        await rig.Receiver.ReceiveAsync(channel.Id, Update(channel, 12, "900", "Second?"), Ct);
        for (var round = 0; round < 4; round++)
        {
            await rig.DrainAsync();
            await rig.WakeAsync();
        }

        (await rig.CountAsync("SELECT count(*) FROM prism_studio.sessions")).Should().Be(1);
        (await rig.CountAsync("SELECT count(*) FROM prism_studio.run_links")).Should().Be(2);
        rig.Platforms.Received("telegram").Should().HaveCount(2).And.OnlyContain(r => r.Conversation == "900");
    }

    [Fact]
    public async Task One_conversation_on_two_channels__is_two_conversations_with_a_session_each__and_a_disabled_channel_s_queued_message_is_left()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        var app = await rig.ChannelAppAsync("help");
        var first = await rig.ChannelAsync(app, TelegramChannel.Id);
        var second = await rig.ChannelAsync(app, TelegramChannel.Id);
        var disabled = await rig.ChannelAsync(app, TelegramChannel.Id);

        await rig.Receiver.ReceiveAsync(first.Id, Update(first, 13, "950", "Hello"), Ct);
        await rig.Receiver.ReceiveAsync(second.Id, Update(second, 13, "950", "Hello"), Ct);
        await rig.Receiver.ReceiveAsync(disabled.Id, Update(disabled, 14, "951", "Hello"), Ct);
        await rig.Store.EnableAsync(ChannelRig.Acme, disabled.Id, false, Ct);
        await rig.DrainAsync();

        (await rig.CountAsync("SELECT count(DISTINCT session_id) FROM prism_studio.channel_conversations WHERE session_id IS NOT NULL")).Should().Be(2);
        (await rig.CountAsync("SELECT count(*) FROM prism_studio.run_links")).Should().Be(2, "the same message on two channels is two messages");
        rig.Platforms.Received("telegram").Should().NotContain(r => r.Conversation == "951");
    }
}
