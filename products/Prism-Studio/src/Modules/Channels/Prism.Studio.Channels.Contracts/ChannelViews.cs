using System.Text.Json;

namespace Prism.Studio.Channels;

/// <summary>The Channels module's own error codes (T9.6).</summary>
public static class ChannelErrors
{
    /// <summary>No platform of that identifier is installed (422).</summary>
    public const string PlatformUnknown = "studio.channel.platform_unknown";

    /// <summary>The platform refused the channel's settings when it was enabled (422).</summary>
    public const string Refused = "studio.channel.refused";
}

/// <summary>A chat platform a plugin brings.</summary>
/// <param name="Id">Its identifier, which a channel names.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="Transport"><c>webhook</c>, or <c>long_lived</c> for a platform whose connection the role <c>channels</c> holds.</param>
/// <param name="MaximumMessageLength">The longest message it takes.</param>
/// <param name="SupportsMarkdown">Whether it shows Markdown.</param>
/// <param name="SupportsMessageEdit">Whether an answer is shown while it is written.</param>
/// <param name="SupportsButtons">Whether a request shows buttons.</param>
/// <param name="ConfigSchema">The JSON Schema of its settings; a property with <c>"format": "secret"</c> goes to the secret store.</param>
public sealed record ChannelPlatformView(string Id, string DisplayName, string Transport, int MaximumMessageLength, bool SupportsMarkdown, bool SupportsMessageEdit,
    bool SupportsButtons, JsonElement ConfigSchema);

/// <summary>A channel to create, or to replace.</summary>
/// <param name="Name">Its name, unique in the workspace.</param>
/// <param name="Platform">The platform's identifier; a channel keeps its platform.</param>
/// <param name="App">The app of kind <c>channel</c> that answers, by identifier.</param>
public sealed record ChannelBody(string? Name, string? Platform, Guid? App)
{
    /// <summary>The settings, checked against the platform's schema. Its secret settings are kept in the secret store; a replacement that leaves
    /// one out keeps the one kept.</summary>
    public JsonElement? Settings { get; init; }

    /// <summary>In a group, whether the channel answers only when mentioned (<c>mention</c>, the default) or every message (<c>all</c>).</summary>
    public string? GroupMode { get; init; }

    /// <summary>Who a sender is (L07, section 10): a visitor of the app (<c>visitor</c>, the default), or the member of the workspace with the
    /// platform directory's address (<c>directory</c>).</summary>
    public string? Identity { get; init; }
}

/// <summary>Where a channel's connection stands.</summary>
/// <param name="State"><c>idle</c>, <c>connected</c>, <c>reconnecting</c> or <c>failed</c>.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record ChannelRuntimeView(string State, DateTimeOffset UpdatedAt)
{
    /// <summary>The last error, when the last attempt failed.</summary>
    public string? LastError { get; init; }

    /// <summary>When the connection was made.</summary>
    public DateTimeOffset? ConnectedAt { get; init; }

    /// <summary>When the next attempt is made, after a failure.</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }
}

/// <summary>A channel as its builders see it; its secret settings are never shown.</summary>
/// <param name="Id">The channel.</param>
/// <param name="Name">Its name.</param>
/// <param name="Platform">Its platform.</param>
/// <param name="App">The app that answers.</param>
/// <param name="Settings">Its settings, without the secret ones.</param>
/// <param name="Enabled">Whether it answers.</param>
/// <param name="GroupMode">How it answers in groups.</param>
/// <param name="Identity">Who a sender is.</param>
/// <param name="SecretSettings">The names of the secret settings that are kept.</param>
/// <param name="WebhookPath">The path the platform sends its calls to.</param>
/// <param name="Runtime">Where its connection stands.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record ChannelView(Guid Id, string Name, string Platform, Guid App, JsonElement Settings, bool Enabled, string GroupMode, string Identity,
    IReadOnlyList<string> SecretSettings, string WebhookPath, ChannelRuntimeView Runtime, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
