using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Abstractions.Security;
using PrismRag.Channels.Contracts;
using PrismRag.Channels.Domain;
using PrismRag.Channels.Endpoints;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Channels.Tests;

/// <summary>
/// A message and the channel it came through (FR-CH-001 to FR-CH-004): answered once however often the platform sends it,
/// in a session of its channel, however many arrive at once; a webhook's body only up to the limit; the lists in order;
/// and a deleted channel's secret deleted with it.
/// </summary>
[Trait("Category", "Component")]
public sealed class ChannelMessageTests(ChannelsApiHost host) : IClassFixture<ChannelsApiHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private async Task<List<(Guid Channel, Guid? Session)>> SessionsAsync(string conversation)
    {
        await using var connection = new NpgsqlConnection(host.Host.Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand("SELECT channel_id, session_id FROM channel_conversations WHERE conversation_key = @key", connection);
        command.Parameters.AddWithValue("key", conversation);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        var sessions = new List<(Guid, Guid?)>();
        while (await reader.ReadAsync(Cancellation))
        {
            sessions.Add((reader.GetGuid(0), await reader.IsDBNullAsync(1, Cancellation) ? null : reader.GetGuid(1)));
        }

        return sessions;
    }

    [Fact]
    public async Task A_message_the_platform_sends_again__is_answered_once()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);
        var conversation = $"again-{IdFactory.System.NewGuid():N}";
        var message = host.Platform.Request(conversation, "Once, please", addressed: true);

        var statuses = new[] { await host.WebhookAsync(channel, message), await host.WebhookAsync(channel, message) };
        await host.WebhookAsync(channel, host.Platform.Request(conversation, "And then this", addressed: true));
        await host.RepliesAsync(conversation, 2);
        await Task.Delay(1000, Cancellation);

        statuses.Should().OnlyContain(status => status == HttpStatusCode.OK || status == HttpStatusCode.Accepted);
        host.Platform.Received.Count(received => received.Conversation == conversation).Should().Be(2, "one answer for each message, not for each delivery");
    }

    [Fact]
    public async Task One_conversation_name_on_two_channels__is_two_conversations_with_a_session_each()
    {
        using var owner = await host.OwnerAsync();
        var channels = new[] { await host.ChannelAsync(owner), await host.ChannelAsync(owner) };
        var conversation = $"shared-{IdFactory.System.NewGuid():N}";

        foreach (var channel in channels)
        {
            await host.WebhookAsync(channel, host.Platform.Request(conversation, "Hello", addressed: true));
        }

        await host.RepliesAsync(conversation, 2);
        await Testing.Infrastructure.Eventually.BecomesTrueAsync(async () => (await SessionsAsync(conversation)).Count(found => found.Session is not null) == 2, "each conversation has its session", TimeSpan.FromSeconds(20), cancellationToken: Cancellation);
        var sessions = await SessionsAsync(conversation);

        sessions.Select(found => found.Channel).Should().BeEquivalentTo(channels.Select(Guid.Parse));
        sessions.Select(found => found.Session).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task The_first_messages_of_a_conversation__arriving_at_once__begin_it_once_and_are_all_answered()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);
        var conversation = $"burst-{IdFactory.System.NewGuid():N}";

        await Task.WhenAll(Enumerable.Range(1, 6).Select(index => host.WebhookAsync(channel, host.Platform.Request(conversation, $"Message {index}", addressed: true))));
        var replies = await host.RepliesAsync(conversation, 6);

        replies.Should().HaveCount(6).And.OnlyContain(reply => reply.Contains("Message", StringComparison.Ordinal));
        (await SessionsAsync(conversation)).Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_webhook_body__is_read_up_to_the_limit_and_no_further__whether_or_not_its_length_is_given(bool length)
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner);

        var fits = await PostAsync(channel, new byte[ChannelsEndpointModule.MaximumWebhookBytes], length);
        var over = await PostAsync(channel, new byte[ChannelsEndpointModule.MaximumWebhookBytes + 1], length);

        fits.Should().Be(HttpStatusCode.Unauthorized, "the body is read, and is not signed");
        over.Should().Be(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task The_lists__are_by_name__and_a_channel_is_found_by_its_own_id()
    {
        using var owner = await host.OwnerAsync();
        var channels = new[] { await host.ChannelAsync(owner), await host.ChannelAsync(owner), await host.ChannelAsync(owner) };

        var (_, plugins) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/channel-plugins");
        var (_, listed) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/channels");

        plugins.EnumerateArray().Select(plugin => plugin.GetProperty("displayName").GetString()).Should().HaveCountGreaterThan(2).And.BeInAscendingOrder(StringComparer.OrdinalIgnoreCase);
        listed.EnumerateArray().Select(channel => channel.GetProperty("name").GetString()).Should().HaveCountGreaterThan(2).And.BeInAscendingOrder(StringComparer.Ordinal);
        foreach (var channel in channels)
        {
            (await ChannelsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/channels/{channel}")).Body.GetProperty("id").GetString().Should().Be(channel);
        }
    }

    [Fact]
    public async Task A_deleted_channel__leaves_no_secret__and_an_unknown_plugin_is_named()
    {
        using var owner = await host.OwnerAsync();
        var channel = Guid.Parse(await host.ChannelAsync(owner));
        SecretRef reference = default;
        await host.InTeamAsync(async services => reference = new SecretRef((await services.GetRequiredService<Infrastructure.ChannelsDbContext>().Channels.FindAsync([channel], Cancellation))!.SecretRef!));
        var secrets = host.Host.App.Services.GetRequiredService<ISecretStore>();
        (await secrets.RevealAsync(reference, Cancellation)).Should().Be(host.Platform.Secret);

        (await ChannelsApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/channels/{channel}")).Status.Should().Be(HttpStatusCode.NoContent);
        var (refused, problem) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/channels", new { name = "Pager", pluginId = "pager", targetKind = "assistant", targetId = host.Assistant });

        await FluentActions.Awaiting(() => secrets.RevealAsync(reference, Cancellation)).Should().ThrowAsync<Exception>("the secret went with its channel");
        refused.Should().Be(HttpStatusCode.BadRequest);
        (problem.GetProperty("code").GetString(), problem.GetProperty("errors").GetProperty("pluginId")[0].GetString()).Should().Be((ChannelErrors.PluginUnknown, "No enabled channel plugin is 'pager'."));
    }

    private async Task<HttpStatusCode> PostAsync(string channel, byte[] body, bool length)
    {
        using var anonymous = host.Connect();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/hooks/channels/{channel}", UriKind.Relative)) { Content = length ? new ByteArrayContent(body) : new UnmeasuredContent(body) };
        using var response = await anonymous.Http.SendAsync(request, Cancellation);
        return response.StatusCode;
    }

    /// <summary>A body whose length is not known before it is sent.</summary>
    private sealed class UnmeasuredContent(byte[] body) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(body, 0, body.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}

/// <summary>What is said of each field of a channel that cannot be made, and the longest name that can (FR-CH-001).</summary>
[Trait("Category", "Unit")]
public sealed class ChannelRequestTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private static Result<Channel> Make(ChannelRequest request) => Channel.Create(IdFactory.System.NewGuid(), WorkspaceId.New(), UserId.New(), request, _now);

    [Fact]
    public void Each_field_that_is_wrong__is_explained()
    {
        var refused = Make(new ChannelRequest(" ", "fake", "robot", " ") { GroupMode = "some", Settings = System.Text.Json.JsonSerializer.SerializeToElement(new[] { 1 }) });

        ((ValidationError)refused.Error).Errors.ToDictionary(error => error.Key, error => error.Value.Single()).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["name"] = $"A channel is named in 1 to {Channel.MaximumNameLength} characters.",
            ["targetKind"] = "A channel answers with an assistant or an agent.",
            ["targetId"] = "Name the assistant or agent that answers.",
            ["groupMode"] = "In a group a channel answers when mentioned (mention) or every message (all).",
            ["settings"] = "The settings are a JSON object.",
        });
    }

    [Fact]
    public void The_longest_name__is_taken__and_one_longer_is_not()
    {
        Make(new ChannelRequest(new string('n', Channel.MaximumNameLength), "fake", "assistant", "a")).IsSuccess.Should().BeTrue();
        Make(new ChannelRequest(new string('n', Channel.MaximumNameLength + 1), "fake", "assistant", "a")).IsSuccess.Should().BeFalse();
    }
}
