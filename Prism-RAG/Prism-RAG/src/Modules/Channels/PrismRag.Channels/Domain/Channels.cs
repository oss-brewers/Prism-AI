using System.Text.Json;
using PrismRag.Channels.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Channels.Domain;

/// <summary>The kinds of what answers on a channel.</summary>
internal static class ChannelTargets
{
    public const string Assistant = "assistant";

    public const string Agent = "agent";
}

/// <summary>How a channel answers in a group.</summary>
internal static class GroupModes
{
    /// <summary>Only a message that mentions the assistant (the default).</summary>
    public const string Mention = "mention";

    /// <summary>Every message.</summary>
    public const string All = "all";
}

/// <summary>The states of a channel's connection.</summary>
internal static class RuntimeStates
{
    public const string Idle = "idle";

    public const string Connected = "connected";

    public const string Reconnecting = "reconnecting";

    public const string Failed = "failed";
}

/// <summary>Where a channel's connection stands, kept with it.</summary>
internal sealed record ChannelRuntime(string State, DateTimeOffset UpdatedAt, string? LastError = null, DateTimeOffset? ConnectedAt = null, DateTimeOffset? NextAttemptAt = null)
{
    public ChannelRuntimeDto ToDto() => new(State, UpdatedAt) { LastError = LastError, ConnectedAt = ConnectedAt, NextAttemptAt = NextAttemptAt };
}

/// <summary>
/// A channel (design document 02, section 4.10; FR-CH-001): a published assistant or agent on a chat platform, through
/// the platform's plugin, with its settings and secret (kept in the secret store by reference). It answers as the user
/// who made it, in the workspace it belongs to; in a group it answers when mentioned unless it answers everything.
/// </summary>
internal sealed class Channel : AggregateRoot<Guid>, IWorkspaceOwned
{
    public const int MaximumNameLength = 128;

    private Channel(Guid id)
        : base(id)
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    /// <summary>The user the channel answers as, who made it.</summary>
    public UserId OwnerId { get; private set; }

    public string PluginId { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public string TargetKind { get; private set; } = ChannelTargets.Assistant;

    public string TargetId { get; private set; } = string.Empty;

    public JsonElement Settings { get; private set; }

    public string? SecretRef { get; private set; }

    public bool Enabled { get; private set; }

    public string GroupMode { get; private set; } = GroupModes.Mention;

    public ChannelRuntime Runtime { get; private set; } = new(RuntimeStates.Idle, DateTimeOffset.UnixEpoch);

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Result<Channel> Create(Guid id, WorkspaceId workspace, UserId owner, ChannelRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var channel = new Channel(id) { WorkspaceId = workspace, OwnerId = owner, PluginId = request.PluginId?.Trim() ?? string.Empty, CreatedAt = now, Runtime = new(RuntimeStates.Idle, now) };
        var applied = channel.Apply(request, now);
        return applied.IsFailure ? applied.Error : channel;
    }

    /// <summary>Replaces the name, target, settings and group mode; the plugin stays the one it was made with.</summary>
    public Result Replace(ChannelRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        return !string.Equals(request.PluginId?.Trim(), PluginId, StringComparison.Ordinal)
            ? Invalid("pluginId", "A channel keeps its plugin; make another for another platform.")
            : Apply(request, now);
    }

    /// <summary>
    /// Takes the fields of the settings that the plugin's schema marks as secret out of them, so that they are kept in
    /// the secret store and never shown back; the non-empty ones are returned.
    /// </summary>
    public IReadOnlyDictionary<string, string> TakeSecrets(IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var taken = new Dictionary<string, string>(StringComparer.Ordinal);
        if (names.Count == 0 || Settings.ValueKind != JsonValueKind.Object)
        {
            return taken;
        }

        var kept = new System.Text.Json.Nodes.JsonObject();
        foreach (var property in Settings.EnumerateObject())
        {
            if (!names.Contains(property.Name))
            {
                kept[property.Name] = System.Text.Json.Nodes.JsonNode.Parse(property.Value.GetRawText());
            }
            else if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 } value)
            {
                taken[property.Name] = value.Trim();
            }
        }

        Settings = JsonSerializer.SerializeToElement(kept);
        return taken;
    }

    public void KeepSecret(string secretRef, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secretRef);
        SecretRef = secretRef;
        UpdatedAt = now;
    }

    public void Enable(bool enabled, DateTimeOffset now)
    {
        Enabled = enabled;
        if (!enabled)
        {
            Runtime = new(RuntimeStates.Idle, now);
        }

        UpdatedAt = now;
    }

    public void Record(ChannelRuntime runtime) => Runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));

    public ChannelDto ToDto() => new(Id, Name, PluginId, TargetKind, TargetId, Settings, Enabled, GroupMode, SecretRef is not null, $"/api/v1/hooks/channels/{Id}", Runtime.ToDto(), CreatedAt, UpdatedAt);

    private static ValidationError Invalid(string field, string message) => new([new(field, message)], ChannelErrors.Invalid);

    private Result Apply(ChannelRequest request, DateTimeOffset now)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaximumNameLength)
        {
            failures.Add(new("name", $"A channel is named in 1 to {MaximumNameLength} characters."));
        }

        var kind = request.TargetKind?.Trim();
        if (kind is not (ChannelTargets.Assistant or ChannelTargets.Agent))
        {
            failures.Add(new("targetKind", "A channel answers with an assistant or an agent."));
        }

        if (string.IsNullOrWhiteSpace(request.TargetId))
        {
            failures.Add(new("targetId", "Name the assistant or agent that answers."));
        }

        var mode = request.GroupMode?.Trim() is { Length: > 0 } given ? given : GroupModes.Mention;
        if (mode is not (GroupModes.Mention or GroupModes.All))
        {
            failures.Add(new("groupMode", "In a group a channel answers when mentioned (mention) or every message (all)."));
        }

        if (request.Settings is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined) })
        {
            failures.Add(new("settings", "The settings are a JSON object."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, ChannelErrors.Invalid);
        }

        Name = name;
        TargetKind = kind!;
        TargetId = request.TargetId.Trim();
        GroupMode = mode;
        Settings = request.Settings is { ValueKind: JsonValueKind.Object } settings ? settings.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
        UpdatedAt = now;
        return Result.Success();
    }
}

/// <summary>A conversation of a platform (a chat, a thread) and the session that answers it (FR-CH-004).</summary>
internal sealed class ChannelConversation : IWorkspaceOwned
{
    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public Guid ChannelId { get; set; }

    public string ConversationKey { get; set; } = string.Empty;

    /// <summary>The assistant's conversation or the agent's session it continues; null until the first answer.</summary>
    public Guid? SessionId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastMessageAt { get; set; }
}
