using System.Collections.Concurrent;
using System.Text.Json;
using Xunit;

namespace Prism.Studio.Extensions.Testing;

/// <summary>An inbox that records what a platform delivers.</summary>
public sealed class RecordingInbox : IChannelInbox
{
    private readonly ConcurrentQueue<InboundMessage> _messages = new();

    /// <summary>What was delivered, in order.</summary>
    public IReadOnlyList<InboundMessage> Messages => [.. _messages];

    /// <inheritdoc />
    public Task DeliverAsync(InboundMessage message, CancellationToken cancellationToken)
    {
        _messages.Enqueue(message);
        return Task.CompletedTask;
    }

    /// <summary>Waits up to ten seconds for <paramref name="count"/> messages.</summary>
    public async Task WaitForAsync(int count, CancellationToken cancellationToken)
    {
        var until = TimeProvider.System.GetUtcNow().AddSeconds(10);
        while (_messages.Count < count && TimeProvider.System.GetUtcNow() < until)
        {
            await Task.Delay(20, cancellationToken);
        }
    }
}

/// <summary>What TCK-CHANNEL needs of a platform under test: the platform, a configuration of it, and a scripted far end that can sign, forge and
/// push messages, limit a send and show what it received.</summary>
public abstract class ChannelFixture : IAsyncLifetime
{
    /// <summary>The platform.</summary>
    public abstract IChatChannel Channel { get; }

    /// <summary>A configuration of it, pointed at the far end.</summary>
    public abstract ChannelConfig Config { get; }

    /// <summary>What the far end received, by conversation.</summary>
    public abstract IReadOnlyList<(string Conversation, string Text)> Received { get; }

    /// <summary>The edits the far end received.</summary>
    public abstract IReadOnlyList<(string Conversation, string Message, string Text)> Edits { get; }

    /// <summary>The settings, beyond the secret ones, that a platform may name when its secrets are missing.</summary>
    public virtual IReadOnlyList<string> RequiredSettings => [];

    /// <summary>A webhook call the platform signed; null for a platform without a webhook, or one that has no unaddressed message.</summary>
    public abstract InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed);

    /// <summary>A webhook call that is not the platform's; null for a platform without a webhook.</summary>
    public abstract InboundHttpRequest? ForgedMessage(string conversation, string text);

    /// <summary>Pushes a message over an open connection; false for a platform without one.</summary>
    public virtual Task<bool> PushAsync(string conversation, string text, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>Makes the far end limit the next send.</summary>
    public abstract Task<bool> ThrottleNextAsync(CancellationToken cancellationToken);

    /// <inheritdoc />
    public abstract ValueTask InitializeAsync();

    /// <inheritdoc />
    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    /// <summary>The settings a schema marks secret (<c>"format": "secret"</c>), as Studio keeps them apart in the secret store.</summary>
    public static IReadOnlyList<string> SecretFields(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
            ? [.. properties.EnumerateObject()
                .Where(property => property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("format", out var format)
                                   && format.ValueKind == JsonValueKind.String && format.GetString() == "secret")
                .Select(property => property.Name)]
            : [];
}

/// <summary>
/// TCK-CHANNEL (T9.6, published by T12.2; STU-EXT-2, STU-EXT-4): what every platform of the channel port does. Its descriptor is well formed and its
/// secret settings are named in its schema; a webhook platform delivers a signed message once with its conversation, refuses a forged one with
/// <c>401</c>, and marks a group's message that does not address the app; a long-lived platform delivers a pushed message and closes when disposed;
/// a message sent reaches its conversation and is named for an edit; an edit, where the platform can, replaces the text; a limited send is a
/// throttled failure with its wait; and settings without their secrets are invalid, naming each.
/// </summary>
/// <typeparam name="TFixture">The fixture of the platform under test.</typeparam>
public abstract partial class ChatChannelConformanceTests<TFixture>(TFixture fixture)
    where TFixture : ChannelFixture
{
    /// <summary>The fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Unique(string prefix) => $"{prefix}{Guid.NewGuid():N}"[..12];

    /// <summary>The descriptor is well formed, and names its secret settings in its schema.</summary>
    [Fact]
    public void The_descriptor__is_well_formed__and_names_its_secret_settings_in_its_schema()
    {
        var descriptor = Fixture.Channel.Descriptor;

        Assert.Matches(IdPattern(), descriptor.Id);
        Assert.False(string.IsNullOrWhiteSpace(descriptor.DisplayName));
        Assert.InRange(descriptor.MaximumMessageLength, 500, 100_000);
        Assert.Equal("object", descriptor.ConfigSchema.GetProperty("type").GetString());
        Assert.NotEmpty(ChannelFixture.SecretFields(descriptor.ConfigSchema));
    }

    /// <summary>A signed message is delivered once with its conversation, and a forged one is refused with 401.</summary>
    [Fact]
    public async Task A_signed_message__is_delivered_once_with_its_conversation__and_a_forged_one_is_refused_with_401()
    {
        var conversation = Unique("c");
        if (Fixture.SignedMessage(conversation, "hello", addressed: true) is not { } signed)
        {
            Assert.Skip("The platform has no webhook.");
            return;
        }

        var inbox = new RecordingInbox();
        var reply = await Fixture.Channel.HandleWebhookAsync(Fixture.Config, signed, inbox, Ct);
        var forged = await Fixture.Channel.HandleWebhookAsync(Fixture.Config, Fixture.ForgedMessage(conversation, "evil")!, inbox, Ct);

        Assert.Equal(200, reply.StatusCode);
        var message = Assert.Single(inbox.Messages);
        Assert.True(message.ConversationKey.StartsWith(conversation, StringComparison.Ordinal) && message.Text == "hello" && message.IsAddressedToAssistant,
            "The signed message is delivered with its conversation, its text, and as addressed to the app.");
        Assert.Equal(401, forged.StatusCode);
        Assert.Single(inbox.Messages);
    }

    /// <summary>A group message that does not address the app is marked so.</summary>
    [Fact]
    public async Task A_group_message_that_does_not_address_the_app__is_marked_so()
    {
        if (Fixture.SignedMessage(Unique("g"), "lunch?", addressed: false) is not { } signed)
        {
            Assert.Skip("The platform has no webhook, or no message that is not to the app.");
            return;
        }

        var inbox = new RecordingInbox();
        await Fixture.Channel.HandleWebhookAsync(Fixture.Config, signed, inbox, Ct);

        Assert.All(inbox.Messages, m => Assert.False(m.IsAddressedToAssistant));
    }

    /// <summary>A long lived platform delivers a pushed message, and closes when disposed.</summary>
    [Fact]
    public async Task A_long_lived_platform__delivers_a_pushed_message__and_closes_when_disposed()
    {
        if (Fixture.Channel.Descriptor.Transport != ChannelTransport.LongLived)
        {
            Assert.Skip("The platform has a webhook.");
            return;
        }

        var inbox = new RecordingInbox();
        var connection = await Fixture.Channel.ConnectAsync(Fixture.Config, inbox, Ct);
        var conversation = Unique("p");
        Assert.True(await Fixture.PushAsync(conversation, "pushed", Ct));
        await inbox.WaitForAsync(1, Ct);
        await connection.DisposeAsync();

        Assert.Contains(inbox.Messages, m => m.ConversationKey == conversation && m.Text == "pushed");
        if (connection is IChannelConnection ended)
        {
            Assert.True(ended.Completion.IsCompleted);
        }
    }

    /// <summary>A message sent reaches its conversation, and is named for an edit.</summary>
    [Fact]
    public async Task A_message_sent__reaches_its_conversation__and_is_named_for_an_edit()
    {
        var conversation = Unique("s");

        var sent = await Fixture.Channel.SendAsync(Fixture.Config, new OutboundMessage(conversation, "the answer"), Ct);

        Assert.Contains(Fixture.Received, r => r.Conversation == conversation && r.Text.Contains("the answer", StringComparison.Ordinal));
        Assert.Equal(conversation, sent.ConversationKey);
        Assert.False(string.IsNullOrEmpty(sent.MessageId));
    }

    /// <summary>An edit replaces the text where the platform can.</summary>
    [Fact]
    public async Task An_edit__replaces_the_text_where_the_platform_can()
    {
        var conversation = Unique("e");
        var sent = await Fixture.Channel.SendAsync(Fixture.Config, new OutboundMessage(conversation, "draft"), Ct);
        if (!Fixture.Channel.Descriptor.SupportsMessageEdit)
        {
            await Assert.ThrowsAsync<NotSupportedException>(() => Fixture.Channel.EditAsync(Fixture.Config, sent, new OutboundMessage(conversation, "final"), Ct));
            return;
        }

        await Fixture.Channel.EditAsync(Fixture.Config, sent, new OutboundMessage(conversation, "final"), Ct);

        Assert.Contains(Fixture.Edits, e => e.Message == sent.MessageId && e.Text.Contains("final", StringComparison.Ordinal));
    }

    /// <summary>A limited send is a throttled failure with its wait.</summary>
    [Fact]
    public async Task A_limited_send__is_a_throttled_failure_with_its_wait()
    {
        Assert.True(await Fixture.ThrottleNextAsync(Ct));

        var failure = await Assert.ThrowsAsync<ChannelFailureException>(() => Fixture.Channel.SendAsync(Fixture.Config, new OutboundMessage(Unique("t"), "x"), Ct));

        Assert.Equal(ChannelFailureKind.Throttled, failure.Kind);
        Assert.True(failure.RetryAfter > TimeSpan.Zero);
        Assert.True(failure.IsRetryable);
    }

    /// <summary>Settings without their secrets are invalid, naming each.</summary>
    [Fact]
    public async Task Settings_without_their_secrets__are_invalid__naming_each()
    {
        var bare = Fixture.Config with { Secrets = new Dictionary<string, string>() };

        var outcome = await Fixture.Channel.ValidateAsync(bare, Ct);

        Assert.False(outcome.IsValid);
        var named = ChannelFixture.SecretFields(Fixture.Channel.Descriptor.ConfigSchema).Concat(Fixture.RequiredSettings).ToHashSet(StringComparer.Ordinal);
        Assert.All(outcome.Issues, issue => Assert.Contains(issue.Field, named));
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z][a-z0-9-]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex IdPattern();
}
