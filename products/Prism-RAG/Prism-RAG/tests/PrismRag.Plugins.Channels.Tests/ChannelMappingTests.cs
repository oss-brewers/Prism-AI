using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NSubstitute;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Conformance;

namespace PrismRag.Plugins.Channels.Tests;

internal static class Json
{
    public static JsonElement Of(object value) => JsonSerializer.SerializeToElement(value);
}

[Trait("Category", "Unit")]
public sealed class SlackMappingTests
{
    private static JsonElement Callback(object item) => Json.Of(new { type = "event_callback", authorizations = new[] { new { user_id = "UBOT" } }, @event = item });

    [Fact]
    public void A_direct_message__is_addressed__and_its_channel_is_the_conversation()
    {
        var message = SlackChannel.Read(Callback(new { type = "message", channel = "D1", channel_type = "im", user = "U1", text = "hello", ts = "1733300000.000100" }))!;

        (message.ConversationKey, message.MessageId, message.Text, message.IsAddressedToAssistant).Should().Be(("D1", "D1:1733300000.000100", "hello", true));
        message.ReceivedAt.Should().Be(DateTimeOffset.FromUnixTimeMilliseconds(1733300000000));
    }

    [Fact]
    public void In_a_channel__a_mention_addresses_the_bot__is_left_out__and_the_message_starts_a_thread()
    {
        var mentioned = SlackChannel.Read(Callback(new { type = "message", channel = "C1", channel_type = "channel", user = "U1", text = "<@UBOT> what is new?", ts = "5.1" }))!;
        var reply = SlackChannel.Read(Callback(new { type = "message", channel = "C1", channel_type = "channel", user = "U1", text = "and then?", ts = "6.1", thread_ts = "5.1" }))!;
        var mention = SlackChannel.Read(Callback(new { type = "app_mention", channel = "C1", user = "U1", text = "<@UBOT> hi", ts = "7.1" }))!;

        (mentioned.ConversationKey, mentioned.Text, mentioned.IsAddressedToAssistant).Should().Be(("C1/5.1", "what is new?", true));
        (reply.ConversationKey, reply.IsAddressedToAssistant).Should().Be(("C1/5.1", false));
        (mention.ConversationKey, mention.MessageId, mention.IsAddressedToAssistant).Should().Be(("C1/7.1", "C1:7.1", true));
    }

    [Fact]
    public void Edits__bots__other_events_and_other_payloads__are_not_messages()
    {
        SlackChannel.Read(Callback(new { type = "message", subtype = "message_changed", channel = "D1", channel_type = "im", user = "U1", text = "x", ts = "1.1" })).Should().BeNull();
        SlackChannel.Read(Callback(new { type = "message", bot_id = "B1", channel = "D1", channel_type = "im", user = "U1", text = "x", ts = "1.1" })).Should().BeNull();
        SlackChannel.Read(Callback(new { type = "reaction_added", user = "U1" })).Should().BeNull();
        SlackChannel.Read(Json.Of(new { type = "url_verification", challenge = "c" })).Should().BeNull();
        SlackChannel.Read(Callback(new { type = "message", subtype = "file_share", channel = "D1", channel_type = "im", user = "U1", text = "see", ts = "1.1" }))!.Text.Should().Be("see");
    }

    [Fact]
    public void Markdown__becomes_slack_s_bold__links_and_headings()
    {
        SlackChannel.ToSlack("# Leave\nTake **ten** days, see [the policy](https://hr.example/leave). `code` stays.")
            .Should().Be("*Leave*\nTake *ten* days, see <https://hr.example/leave|the policy>. `code` stays.");
    }

    [Fact]
    public void The_signature__is_v0_hmac_of_the_timestamp_and_body__and_an_old_or_altered_request_fails()
    {
        var body = "{\"type\":\"event_callback\"}"u8.ToArray();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_733_300_000);
        var expected = "v0=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes("key"), Encoding.UTF8.GetBytes("v0:1733300000:{\"type\":\"event_callback\"}")));
        InboundHttpRequest Request(string stamp, string signature, byte[] content) => new("POST", "/", content)
        {
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["X-Slack-Request-Timestamp"] = stamp, ["X-Slack-Signature"] = signature },
        };

        SlackChannel.Signature("key", "1733300000", body).Should().Be(expected);
        SlackChannel.Verify("key", Request("1733300000", expected, body), now.AddMinutes(4)).Should().BeTrue();
        SlackChannel.Verify("key", Request("1733300000", expected, body), now.AddMinutes(6)).Should().BeFalse("a replayed request is older than five minutes");
        SlackChannel.Verify("key", Request("1733300000", expected, "{}"u8.ToArray()), now).Should().BeFalse();
        SlackChannel.Verify("key", Request("soon", expected, body), now).Should().BeFalse();
    }
}

[Trait("Category", "Unit")]
public sealed class TelegramMappingTests
{
    private static JsonElement Update(string chatType, string text, object? replyTo = null, long? topic = null, bool fromBot = false) =>
        Json.Of(TelegramUpdates.Of(10, "-100", text, chatType, replyTo, topic, fromBot));

    [Fact]
    public void A_private_chat__is_addressed__and_a_group_message_is_when_it_names_the_bot_or_answers_it()
    {
        TelegramChannel.Read(Update("private", "hello"), "4242", "prism_bot")!.IsAddressedToAssistant.Should().BeTrue();
        var named = TelegramChannel.Read(Update("supergroup", "@Prism_Bot what is new?"), "4242", "prism_bot")!;
        var answer = TelegramChannel.Read(Update("group", "and then?", replyTo: new { message_id = 9, from = new { id = 4242, is_bot = true } }), "4242", "prism_bot")!;
        var chatter = TelegramChannel.Read(Update("group", "lunch?"), "4242", "prism_bot")!;

        (named.Text, named.IsAddressedToAssistant, named.MessageId, named.ConversationKey).Should().Be(("what is new?", true, "-100:10", "-100"));
        answer.IsAddressedToAssistant.Should().BeTrue();
        chatter.IsAddressedToAssistant.Should().BeFalse();
    }

    [Fact]
    public void A_forum_topic__is_its_own_conversation__a_bot_s_message_is_ignored__and_a_caption_is_the_text()
    {
        TelegramChannel.Read(Update("supergroup", "@prism_bot hi", topic: 77), "4242", "prism_bot")!.ConversationKey.Should().Be("-100/77");
        TelegramChannel.Read(Update("private", "x", fromBot: true), "4242", "prism_bot").Should().BeNull();
        TelegramChannel.Read(Json.Of(new { update_id = 1, message = new { message_id = 1, date = 1, chat = new { id = 5, type = "private" }, from = new { id = 7 }, caption = "see this" } }), "4242", null)!.Text.Should().Be("see this");
        TelegramChannel.Read(Json.Of(new { update_id = 1, edited_message = new { message_id = 1 } }), "4242", null).Should().BeNull();
    }

    [Fact]
    public void The_webhook_secret__is_derived_from_the_token_and_the_channel()
    {
        var secret = TelegramChannel.WebhookSecret("1:a", "channel-1");

        secret.Should().MatchRegex("^[0-9a-f]{64}$").And.Be(TelegramChannel.WebhookSecret("1:a", "channel-1"));
        TelegramChannel.WebhookSecret("1:a", "channel-2").Should().NotBe(secret);
        TelegramChannel.WebhookSecret("1:b", "channel-1").Should().NotBe(secret);
    }
}

[Trait("Category", "Unit")]
public sealed class DiscordMappingTests
{
    private static JsonElement Created(string? guild, object[] mentions, string content, bool bot = false) =>
        Json.Of(new { id = "m1", channel_id = "c1", guild_id = guild, author = new { id = "u1", username = "dana", global_name = "Dana", bot }, content, mentions, timestamp = "2026-12-04T10:00:00+00:00" });

    [Fact]
    public void A_direct_message__is_addressed__and_in_a_server_a_mention_is__left_out_of_the_text()
    {
        var direct = DiscordChannel.Read(Created(null, [], "hello"), "99")!;
        var mentioned = DiscordChannel.Read(Created("g1", [new { id = "99" }], "<@99> <@!99> hi"), "99")!;
        var chatter = DiscordChannel.Read(Created("g1", [new { id = "12" }], "<@12> hi"), "99")!;

        (direct.IsAddressedToAssistant, direct.ConversationKey, direct.SenderName, direct.ReceivedAt).Should().Be((true, "c1", "Dana", new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero)));
        (mentioned.IsAddressedToAssistant, mentioned.Text).Should().Be((true, "hi"));
        chatter.IsAddressedToAssistant.Should().BeFalse();
        DiscordChannel.Read(Created(null, [], "x", bot: true), "99").Should().BeNull();
    }
}

[Trait("Category", "Unit")]
public sealed class TeamsMappingTests
{
    private static JsonElement Activity(string type, string conversationType, object[] entities, string text = "<at>Prism</at> hello") =>
        Json.Of(new { type, id = "a1", timestamp = "2026-12-04T10:00:00Z", conversation = new { id = "19:c@thread.tacv2;messageid=1", conversationType }, from = new { id = "29:u", name = "Dana" }, recipient = new { id = "28:bot" }, text, entities });

    [Fact]
    public void A_personal_chat__is_addressed__and_elsewhere_a_mention_of_the_bot_is__left_out_of_the_text()
    {
        var personal = TeamsChannel.Read(Activity("message", "personal", [], "hello"))!;
        var mentioned = TeamsChannel.Read(Activity("message", "channel", [new { type = "mention", mentioned = new { id = "28:bot" }, text = "<at>Prism</at>" }]))!;
        var other = TeamsChannel.Read(Activity("message", "groupChat", [new { type = "mention", mentioned = new { id = "29:other" } }]))!;

        (personal.IsAddressedToAssistant, personal.SenderName).Should().Be((true, "Dana"));
        (mentioned.IsAddressedToAssistant, mentioned.Text, mentioned.ConversationKey).Should().Be((true, "hello", "19:c@thread.tacv2;messageid=1"));
        other.IsAddressedToAssistant.Should().BeFalse();
        TeamsChannel.Read(Activity("conversationUpdate", "personal", [])).Should().BeNull();
    }

    [Fact]
    public async Task A_token__is_refused_for_another_audience__another_key__out_of_date__or_another_algorithm()
    {
        await using var platforms = new FakePlatforms();
        using var other = RSA.Create(2048);
        var key = platforms.TeamsKey.ExportParameters(includePrivateParameters: false);
        var now = TimeProvider.System.GetUtcNow();

        TeamsChannel.Verify(platforms.TeamsToken("https://service.example/"), key, FakePlatforms.TeamsAppId, now).Should().NotBeNull();
        TeamsChannel.Verify(platforms.TeamsToken("https://service.example/", audience: "another-app"), key, FakePlatforms.TeamsAppId, now).Should().BeNull();
        TeamsChannel.Verify(platforms.TeamsToken("https://service.example/", other), key, FakePlatforms.TeamsAppId, now).Should().BeNull();
        TeamsChannel.Verify(platforms.TeamsToken("https://service.example/", age: TimeSpan.FromHours(2)), key, FakePlatforms.TeamsAppId, now).Should().BeNull();
        var token = platforms.TeamsToken("https://service.example/").Split('.');
        var none = Base64Url.EncodeToString("{\"alg\":\"none\",\"kid\":\"k1\"}"u8);
        TeamsChannel.Verify($"{none}.{token[1]}.{token[2]}", key, FakePlatforms.TeamsAppId, now).Should().BeNull();
        TeamsChannel.Verify("not.a-token", key, FakePlatforms.TeamsAppId, now).Should().BeNull();
    }
}

[Trait("Category", "Unit")]
public sealed class WhatsAppMappingTests
{
    [Fact]
    public void Text_and_button_replies_are_read__other_numbers_and_media_are_not()
    {
        var body = Json.Of(new
        {
            entry = new[]
            {
                new { changes = new[] { new { value = (object)new
                {
                    metadata = new { phone_number_id = "p1" },
                    contacts = new[] { new { wa_id = "4479", profile = new { name = "Dana" } } },
                    messages = new object[]
                    {
                        new { from = "4479", id = "w1", timestamp = "1733300000", type = "text", text = new { body = " hi " } },
                        new { from = "4479", id = "w2", timestamp = "1733300001", type = "button", button = new { text = "Yes" } },
                        new { from = "4479", id = "w3", timestamp = "1733300002", type = "image", image = new { id = "m" } },
                    },
                } } } },
                new { changes = new[] { new { value = (object)new { metadata = new { phone_number_id = "p2" }, messages = new[] { new { from = "1", id = "w4", timestamp = "1", type = "text", text = new { body = "other" } } } } } } },
            },
        });

        var messages = WhatsAppChannel.Read(body, "p1").ToList();

        messages.Select(message => (message.MessageId, message.Text, message.ConversationKey, message.SenderName, message.IsAddressedToAssistant))
            .Should().Equal(("w1", "hi", "4479", "Dana", true), ("w2", "Yes", "4479", "Dana", true));
    }

    [Fact]
    public void The_signature__is_sha256_hmac_of_the_body_under_the_app_secret()
    {
        var expected = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData("secret"u8, "{}"u8));

        WhatsAppChannel.Signature("secret", "{}"u8).Should().Be(expected);
    }
}

[Trait("Category", "Unit")]
public sealed class ChannelSupportTests
{
    [Fact]
    public async Task Secrets__are_read_from_a_json_object__or_as_one_value_under_its_name()
    {
        var store = new Testing.Plugins.InMemorySecretStore();
        var cancellation = TestContext.Current.CancellationToken;
        var many = await store.StoreAsync(Abstractions.Security.SecretScope.Platform, "a", "{\"botToken\":\"one\",\"blank\":\"\"}", cancellation);
        var single = await store.StoreAsync(Abstractions.Security.SecretScope.Platform, "b", "{not json", cancellation);
        var settings = Json.Of(new { });

        (await ChannelSupport.SecretsAsync(store, new ChannelConfig("c", settings) { Credential = many }, "botToken", cancellation)).Should().Equal(new Dictionary<string, string> { ["botToken"] = "one" });
        (await ChannelSupport.SecretsAsync(store, new ChannelConfig("c", settings) { Credential = single }, "botToken", cancellation)).Should().Equal(new Dictionary<string, string> { ["botToken"] = "{not json" });
        (await ChannelSupport.SecretsAsync(store, new ChannelConfig("c", settings), "botToken", cancellation)).Should().BeEmpty();
    }

    [Fact]
    public void A_wait_in_the_body__is_read_at_its_root_or_under_parameters()
    {
        ChannelSupport.RetryAfterOf(Json.Of(new { retry_after = 1.5 })).Should().Be(TimeSpan.FromSeconds(1.5));
        ChannelSupport.RetryAfterOf(Json.Of(new { parameters = new { retry_after = 7 } })).Should().Be(TimeSpan.FromSeconds(7));
        ChannelSupport.RetryAfterOf(Json.Of(new { retry_after = 0.2 })).Should().Be(TimeSpan.FromSeconds(1));
        ChannelSupport.RetryAfterOf(Json.Of(new { })).Should().BeNull();
    }
}

/// <summary>What each channel does with the platform beyond the kit: handshakes, registrations, tokens, refusals and reconnects.</summary>
[Trait("Category", "Component")]
public sealed class ChannelPlatformTests : IAsyncLifetime
{
    private readonly PlatformFixture[] _fixtures = [new TeamsFixture(), new SlackFixture(), new SlackSocketFixture(), new DiscordFixture(), new TelegramFixture(), new WhatsAppFixture()];

    private TeamsFixture Teams => (TeamsFixture)_fixtures[0];

    private SlackFixture Slack => (SlackFixture)_fixtures[1];

    private SlackSocketFixture Socket => (SlackSocketFixture)_fixtures[2];

    private DiscordFixture Discord => (DiscordFixture)_fixtures[3];

    private TelegramFixture Telegram => (TelegramFixture)_fixtures[4];

    private WhatsAppFixture WhatsApp => (WhatsAppFixture)_fixtures[5];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        foreach (var fixture in _fixtures)
        {
            await fixture.InitializeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var fixture in _fixtures)
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Slack_s_url_verification__is_answered_with_its_challenge__once_signed()
    {
        var body = "{\"type\":\"url_verification\",\"challenge\":\"abc\"}"u8.ToArray();
        var stamp = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var request = new InboundHttpRequest("POST", "/", body)
        {
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["X-Slack-Request-Timestamp"] = stamp, ["X-Slack-Signature"] = SlackChannel.Signature(SlackFixture.SigningSecret, stamp, body) },
        };

        var reply = await Slack.Channel.HandleWebhookAsync(Slack.Config, request, new RecordingInbox(), Cancellation);

        (reply.StatusCode, reply.Body).Should().Be((200, "abc"));
    }

    [Fact]
    public async Task Slack__posts_into_the_thread_of_the_conversation__and_a_refused_token_is_an_authentication_failure()
    {
        await Slack.Channel.SendAsync(Slack.Config, new OutboundMessage("C1/5.1", "**Yes**"), Cancellation);
        var refused = await Slack.ConfigAsync(new { apiBaseUrl = Slack.Platforms.At("slack/api") }, new Dictionary<string, string> { ["botToken"] = "xoxb-wrong", ["signingSecret"] = "s" });

        Slack.Received.Should().ContainSingle().Which.Should().Be(("C1/5.1", "*Yes*"));
        await Slack.Channel.Invoking(channel => channel.SendAsync(refused, new OutboundMessage("C1", "x"), Cancellation)).Should().ThrowAsync<AuthenticationPortException>();
        (await Slack.Channel.ValidateAsync(refused, Cancellation)).IsValid.Should().BeFalse();
        (await Slack.Channel.ValidateAsync(await Slack.ConfigAsync(new { }, new { }), Cancellation)).Issues.Select(issue => issue.Field).Should().BeEquivalentTo("botToken", "signingSecret");
    }

    [Fact]
    public async Task Slack_s_socket__is_acknowledged__and_a_disconnect_ends_the_connection_as_a_drop()
    {
        var inbox = new RecordingInbox();
        var connection = (IChannelConnection)await Socket.Channel.ConnectAsync(Socket.Config, inbox, Cancellation);
        await Socket.PushAsync("D9", "hello", Cancellation);
        await inbox.WaitForAsync(1, Cancellation);

        await Socket.Platforms.BroadcastAsync("slack", new { type = "disconnect", reason = "refresh_requested" }, Cancellation);

        await connection.Completion.Invoking(completion => completion).Should().ThrowAsync<TransientPortException>();
        await connection.DisposeAsync();
        (await Socket.Channel.HandleWebhookAsync(Socket.Config, new InboundHttpRequest("POST", "/", Array.Empty<byte>()), inbox, Cancellation)).StatusCode.Should().Be(404);
    }

    [Fact]
    public async Task Discord__identifies_with_its_intents__and_a_reconnect_request_ends_the_connection_as_a_drop()
    {
        var connection = (IChannelConnection)await Discord.Channel.ConnectAsync(Discord.Config, new RecordingInbox(), Cancellation);
        (await Discord.PushAsync("c1", "hi", Cancellation)).Should().BeTrue();

        Discord.Platforms.LastBodies["discord.identify"].GetProperty("d").GetProperty("intents").GetInt32().Should().Be(DiscordChannel.Intents);
        await Discord.Platforms.BroadcastAsync("discord", new { op = 1 }, Cancellation);
        await Discord.Platforms.BroadcastAsync("discord", new { op = 7 }, Cancellation);
        await connection.Completion.Invoking(completion => completion).Should().ThrowAsync<TransientPortException>();
        await connection.DisposeAsync();
        Discord.Platforms.Calls.Should().Contain("discord.heartbeat");
    }

    [Fact]
    public async Task Discord__sends_without_mentions__and_its_rate_limit_waits_as_long_as_the_body_says()
    {
        await Discord.Channel.SendAsync(Discord.Config, new OutboundMessage("c1", "@everyone hi") { ReplyToMessageId = "m1" }, Cancellation);
        Discord.Platforms.ThrottleNext("discord", TimeSpan.FromSeconds(3.5));

        var sent = Discord.Platforms.LastBodies["discord.send"];
        sent.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength().Should().Be(0);
        sent.GetProperty("message_reference").GetProperty("message_id").GetString().Should().Be("m1");
        (await Discord.Channel.Invoking(channel => channel.SendAsync(Discord.Config, new OutboundMessage("c1", "x"), Cancellation)).Should().ThrowAsync<ThrottledPortException>())
            .Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(3.5));
        (await Discord.Channel.HandleWebhookAsync(Discord.Config, new InboundHttpRequest("POST", "/", Array.Empty<byte>()), new RecordingInbox(), Cancellation)).StatusCode.Should().Be(404);
    }

    [Fact]
    public async Task Telegram__registers_its_webhook_with_its_secret_when_enabled__and_answers_into_a_topic()
    {
        (await Telegram.Channel.ValidateAsync(Telegram.Config, Cancellation)).IsValid.Should().BeTrue();
        await Telegram.Channel.SendAsync(Telegram.Config, new OutboundMessage("-100/77", "hi"), Cancellation);

        var registered = Telegram.Platforms.LastBodies["telegram.setWebhook"];
        registered.GetProperty("url").GetString().Should().Be($"https://rag.example/api/v1/hooks/channels/{Telegram.ChannelId}");
        registered.GetProperty("secret_token").GetString().Should().Be(TelegramChannel.WebhookSecret(FakePlatforms.BotToken, Telegram.ChannelId));
        Telegram.Received.Should().Contain(("-100/77", "hi"));
    }

    [Fact]
    public async Task Telegram__reads_a_group_message_naming_the_bot__and_a_wrong_token_is_invalid()
    {
        var inbox = new RecordingInbox();
        var request = new InboundHttpRequest("POST", "/", JsonSerializer.SerializeToUtf8Bytes(TelegramUpdates.Of(5, "-1", "@prism_bot hi", "group")))
        {
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["X-Telegram-Bot-Api-Secret-Token"] = TelegramChannel.WebhookSecret(FakePlatforms.BotToken, Telegram.ChannelId) },
        };

        await Telegram.Channel.HandleWebhookAsync(Telegram.Config, request, inbox, Cancellation);
        var wrong = await Telegram.ConfigAsync(new { apiBaseUrl = Telegram.Platforms.At("telegram") }, new Dictionary<string, string> { ["botToken"] = "1:" + "wrong" });

        (inbox.Messages.Single().Text, inbox.Messages.Single().IsAddressedToAssistant).Should().Be(("hi", true));
        (await Telegram.Channel.ValidateAsync(wrong, Cancellation)).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task WhatsApp__answers_the_subscription_check_with_the_right_token_only()
    {
        InboundHttpRequest Check(string token) => new("GET", "/", Array.Empty<byte>())
        {
            Query = new Dictionary<string, string> { ["hub.mode"] = "subscribe", ["hub.verify_token"] = token, ["hub.challenge"] = "1158201444" },
        };

        var accepted = await WhatsApp.Channel.HandleWebhookAsync(WhatsApp.Config, Check(WhatsAppFixture.VerifyToken), new RecordingInbox(), Cancellation);
        var refused = await WhatsApp.Channel.HandleWebhookAsync(WhatsApp.Config, Check("guess"), new RecordingInbox(), Cancellation);

        (accepted.StatusCode, accepted.Body).Should().Be((200, "1158201444"));
        refused.StatusCode.Should().Be(403);
    }

    [Fact]
    public async Task WhatsApp__an_answer_outside_the_24_hour_window_is_permanent__and_media_and_other_numbers_deliver_nothing()
    {
        WhatsApp.Platforms.WindowClosed["4400"] = true;
        var inbox = new RecordingInbox();

        await WhatsApp.Channel.Invoking(channel => channel.SendAsync(WhatsApp.Config, new OutboundMessage("4400", "late"), Cancellation))
            .Should().ThrowAsync<PermanentPortException>().WithMessage("*24 hours*");
        await WhatsApp.Channel.HandleWebhookAsync(WhatsApp.Config, WhatsApp.Notification("4401", "x", WhatsAppFixture.AppSecret, type: "image"), inbox, Cancellation);
        await WhatsApp.Channel.HandleWebhookAsync(WhatsApp.Config, WhatsApp.Notification("4401", "x", WhatsAppFixture.AppSecret, phone: "other"), inbox, Cancellation);
        inbox.Messages.Should().BeEmpty();
        (await WhatsApp.Channel.ValidateAsync(await WhatsApp.ConfigAsync(new { phoneNumberId = "unknown", apiBaseUrl = WhatsApp.Platforms.At("whatsapp") }, new Dictionary<string, string> { ["accessToken"] = FakePlatforms.BotToken, ["appSecret"] = "a", ["verifyToken"] = "v" }), Cancellation))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Teams__keeps_its_token_between_answers__refuses_a_token_for_another_service__and_reports_a_wrong_secret()
    {
        await Teams.Channel.SendAsync(Teams.Config, new OutboundMessage("a:1", "one"), Cancellation);
        await Teams.Channel.SendAsync(Teams.Config, new OutboundMessage("a:1", "two"), Cancellation);
        var elsewhere = Teams.Activity("a:2", "hi", addressed: true, Teams.Platforms.TeamsToken("https://elsewhere.example/"));
        var wrong = await Teams.ConfigAsync(new { appId = FakePlatforms.TeamsAppId, tokenUrl = Teams.Platforms.At("teams/token") }, new Dictionary<string, string> { ["appPassword"] = "wrong" });

        Teams.Platforms.Calls.Count(call => call == "teams.token").Should().Be(1);
        Teams.Platforms.LastBodies["teams.send"].GetProperty("textFormat").GetString().Should().Be("markdown");
        (await Teams.Channel.HandleWebhookAsync(Teams.Config, elsewhere, new RecordingInbox(), Cancellation)).StatusCode.Should().Be(401);
        (await Teams.Channel.ValidateAsync(wrong, Cancellation)).Issues.Should().ContainSingle().Which.Field.Should().Be("appPassword");
    }

    [Fact]
    public async Task A_platform_on_a_private_address__is_refused_by_the_guard()
    {
        var guarded = new SlackChannel(LocalClients.Guarded, Slack.Secrets, TimeProvider.System);

        await guarded.Invoking(channel => channel.SendAsync(Slack.Config, new OutboundMessage("C1", "x"), Cancellation)).Should().ThrowAsync<PortException>();
        Slack.Received.Should().NotContain(message => message.Conversation == "C1" && message.Text == "x");
    }
}

[Trait("Category", "Unit")]
public sealed class ChannelPluginTests
{
    [Fact]
    public void Each_plugin__adds_its_channel__under_its_own_id()
    {
        IPrismRagPlugin[] plugins = [new TeamsPlugin(), new SlackPlugin(), new SlackSocketPlugin(), new DiscordPlugin(), new TelegramPlugin(), new TelegramPollingPlugin(), new WhatsAppPlugin()];
        var builder = Substitute.For<IPluginBuilder>();

        foreach (var plugin in plugins)
        {
            plugin.Register(builder);
        }

        plugins.Select(plugin => plugin.Manifest.Id).Should().Equal("channel.teams", "channel.slack", "channel.slack-socket", "channel.discord", "channel.telegram", "channel.telegram-polling", "channel.whatsapp");
        builder.Received(1).AddChannel<TeamsChannel>();
        builder.Received(1).AddChannel<SlackChannel>();
        builder.Received(1).AddChannel<SlackSocketChannel>();
        builder.Received(1).AddChannel<DiscordChannel>();
        builder.Received(1).AddChannel<TelegramChannel>();
        builder.Received(1).AddChannel<TelegramPollingChannel>();
        builder.Received(1).AddChannel<WhatsAppChannel>();
    }
}
