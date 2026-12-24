using System.Text.Json;

namespace PrismRag.Channels.Contracts;

/// <summary>The codes of the errors of the Channels module.</summary>
public static class ChannelErrors
{
    /// <summary>The channel does not exist in the workspace.</summary>
    public const string NotFound = "channel.not_found";

    /// <summary>A field of a channel is out of its range or against its plugin's schema.</summary>
    public const string Invalid = "channel.invalid";

    /// <summary>No enabled channel plugin has the id given.</summary>
    public const string PluginUnknown = "channel.plugin_unknown";
}

/// <summary>A chat platform a plugin brings: how it is reached, its message limit and its settings schema.</summary>
/// <param name="Id">The plugin's channel id.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="Transport">How it is reached: <c>webhook</c> or <c>long_lived</c>.</param>
/// <param name="MaximumMessageLength">The longest message it sends.</param>
/// <param name="SupportsMarkdown">Whether it shows Markdown.</param>
/// <param name="ConfigSchema">The JSON Schema of its settings.</param>
public sealed record ChannelPluginDto(string Id, string DisplayName, string Transport, int MaximumMessageLength, bool SupportsMarkdown, JsonElement ConfigSchema);

/// <summary>A channel to create or change.</summary>
/// <param name="Name">Its name, unique in the workspace.</param>
/// <param name="PluginId">The plugin's channel id; a channel keeps its plugin.</param>
/// <param name="TargetKind">What answers: <c>assistant</c> or <c>agent</c>.</param>
/// <param name="TargetId">The assistant or agent.</param>
public sealed record ChannelRequest(string Name, string PluginId, string TargetKind, string TargetId)
{
    /// <summary>The settings, checked against the plugin's schema.</summary>
    public JsonElement? Settings { get; init; }

    /// <summary>The platform's secret (a bot token or signing secret), kept in the secret store; a change without it keeps the one kept.</summary>
    public string? Secret { get; init; }

    /// <summary>In a group, whether the channel answers only when mentioned (<c>mention</c>, the default) or every message (<c>all</c>).</summary>
    public string? GroupMode { get; init; }
}

/// <summary>Where a channel's connection or webhook stands.</summary>
/// <param name="State"><c>idle</c>, <c>connecting</c>, <c>connected</c>, <c>reconnecting</c> or <c>failed</c>.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record ChannelRuntimeDto(string State, DateTimeOffset UpdatedAt)
{
    /// <summary>The last error, if the last attempt failed.</summary>
    public string? LastError { get; init; }

    /// <summary>When the connection was made.</summary>
    public DateTimeOffset? ConnectedAt { get; init; }

    /// <summary>When the next attempt is made, after a failure.</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }
}

/// <summary>A channel as its owners see it; its secret is never shown.</summary>
/// <param name="Id">The channel.</param>
/// <param name="Name">Its name.</param>
/// <param name="PluginId">Its plugin.</param>
/// <param name="TargetKind">What answers.</param>
/// <param name="TargetId">The assistant or agent.</param>
/// <param name="Settings">Its settings.</param>
/// <param name="Enabled">Whether it answers.</param>
/// <param name="GroupMode">How it answers in groups.</param>
/// <param name="HasSecret">Whether a secret is kept.</param>
/// <param name="WebhookPath">The path the platform sends its webhooks to.</param>
/// <param name="Runtime">Where its connection stands.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record ChannelDto(Guid Id, string Name, string PluginId, string TargetKind, string TargetId, JsonElement Settings, bool Enabled, string GroupMode, bool HasSecret, string WebhookPath, ChannelRuntimeDto Runtime, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
