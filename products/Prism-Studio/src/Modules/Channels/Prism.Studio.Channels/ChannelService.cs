using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Prism.Studio.Apps;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Channels;

/// <summary>The chat platforms the plugins bring.</summary>
public sealed class ChannelCatalog(IEnumerable<IChatChannel> platforms)
{
    /// <summary>A platform by its identifier; null when none is installed.</summary>
    public IChatChannel? Find(string? id) => platforms.FirstOrDefault(platform => string.Equals(platform.Descriptor.Id, id?.Trim(), StringComparison.Ordinal));

    /// <summary>The platforms, by name.</summary>
    public IReadOnlyList<ChannelPlatformView> List() =>
        [.. platforms.OrderBy(platform => platform.Descriptor.DisplayName, StringComparer.OrdinalIgnoreCase).Select(platform => new ChannelPlatformView(
            platform.Descriptor.Id,
            platform.Descriptor.DisplayName,
            platform.Descriptor.Transport == ChannelTransport.LongLived ? "long_lived" : "webhook",
            platform.Descriptor.MaximumMessageLength,
            platform.Descriptor.SupportsMarkdown,
            platform.Descriptor.SupportsMessageEdit,
            platform.Descriptor.SupportsButtons,
            platform.Descriptor.ConfigSchema))];

    /// <summary>The top-level settings a platform's schema marks as secret (<c>"format": "secret"</c>).</summary>
    public static IReadOnlyList<string> SecretFields(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
            ? [.. properties.EnumerateObject()
                .Where(property => property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("format", out var format)
                                   && format.ValueKind == JsonValueKind.String && format.GetString() == "secret")
                .Select(property => property.Name)]
            : [];
}

/// <summary>A channel's secret settings (L08, section 5; T4.7): one JSON object of them, a secret of the workspace written through
/// <see cref="ISecretWriter"/> and read at the moment of use.</summary>
public sealed class ChannelSecrets(StudioDataSource source, IEnumerable<ISecretWriter> writers, IServiceProvider services)
{
    /// <summary>The secret's name of a channel.</summary>
    public static string NameOf(Guid channel) => $"channel-{channel:N}";

    /// <summary>Whether the host's secret provider can be written by Studio.</summary>
    public bool CanWrite => writers.Any(writer => writer.CanWrite);

    /// <summary>The secret settings of a channel; empty without any or where this host cannot read them.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ReadAsync(Channel channel, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        if (channel.SecretName is not { } name || services.GetService(typeof(ProtectedSecretStore)) is not ProtectedSecretStore store
            || await store.ReadAsync(channel.Workspace, name, ct) is not { } value)
        {
            return found;
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            foreach (var property in document.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 }))
            {
                found[property.Name] = property.Value.GetString()!;
            }
        }
        catch (JsonException)
        {
            // A value that is not an object holds no named settings.
        }

        return found;
    }

    /// <summary>Writes a channel's secret settings as its secret, its row first.</summary>
    public async Task WriteAsync(WorkspaceId workspace, Guid channel, string by, IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var writer = writers.First(w => w.CanWrite);
        var name = NameOf(channel);
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await using var upsert = tx.Command("""
                INSERT INTO prism_studio.secrets (workspace_id, name, description, kind, created_by, created_at, updated_at) VALUES (@w, @n, @d, 'token', @by, now(), now())
                ON CONFLICT (workspace_id, name) DO UPDATE SET version = secrets.version + 1, updated_at = EXCLUDED.updated_at
                """);
            upsert.Parameters.AddWithValue("w", workspace.Value);
            upsert.Parameters.AddWithValue("n", name);
            upsert.Parameters.AddWithValue("d", $"The secret settings of the channel {channel}.");
            upsert.Parameters.AddWithValue("by", by);
            await upsert.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await writer.WriteAsync(workspace, name, JsonSerializer.Serialize(values), ct);
    }

    /// <summary>Deletes a channel's secret, its value with it.</summary>
    public async Task DeleteAsync(WorkspaceId workspace, Guid channel, CancellationToken ct)
    {
        foreach (var writer in writers.Where(w => w.CanWrite))
        {
            await writer.DeleteAsync(workspace, NameOf(channel), ct);
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var delete = tx.Command("DELETE FROM prism_studio.secrets WHERE workspace_id = @w AND name = @n");
        delete.Parameters.AddWithValue("w", workspace.Value);
        delete.Parameters.AddWithValue("n", NameOf(channel));
        await delete.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>The configuration a channel's platform is given: its settings and its secret settings.</summary>
    public async Task<ChannelConfig> ConfigAsync(Channel channel, CancellationToken ct) =>
        new(channel.Id.ToString(), channel.Settings) { Secrets = await ReadAsync(channel, ct) };
}

/// <summary>
/// The channels of a workspace (T9.6; moved from Prism-RAG's Channels module): an app of kind <c>channel</c> on a platform, its settings checked
/// against the platform's schema, its secret settings kept in the secret store, enabled once the platform accepts them, and deleted with its
/// conversations and its secret. Builders see them; administrators and owners change them, since a channel holds the platform's credentials.
/// Each change is audited.
/// </summary>
public sealed class ChannelService(ChannelStore store, ChannelCatalog catalog, ChannelSecrets secrets, IChannelRuns apps, IWorkspaceContext workspace, IStudioAuditor audit,
    TimeProvider time)
{
    /// <summary>The longest name.</summary>
    public const int MaximumNameLength = 128;

    /// <summary>The platforms the plugins bring.</summary>
    public Result<IReadOnlyList<ChannelPlatformView>> Platforms() => Reader() is { } refused ? refused : Result.Success(catalog.List());

    /// <summary>The workspace's channels.</summary>
    public async Task<Result<Page<ChannelView>>> ListAsync(CancellationToken ct)
    {
        if (Reader() is { } refused)
        {
            return refused;
        }

        return new Page<ChannelView>([.. (await store.ListAsync(workspace.RequireWorkspace(), 500, ct)).Select(c => c.ToView())]);
    }

    /// <summary>A channel.</summary>
    public async Task<Result<ChannelView>> GetAsync(Guid id, CancellationToken ct)
    {
        if (Reader() is { } refused)
        {
            return refused;
        }

        return await store.GetAsync(workspace.RequireWorkspace(), id, ct) is { } channel ? channel.ToView() : NotFound();
    }

    /// <summary>Makes a channel, disabled until it is enabled.</summary>
    public async Task<Result<ChannelView>> CreateAsync(ChannelBody? body, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        if (body is null)
        {
            return Invalid("body", "Give the channel's name, platform and app.");
        }

        if (catalog.Find(body.Platform) is not { } platform)
        {
            return new Error(ChannelErrors.PlatformUnknown, $"No platform '{body.Platform}' is installed.", ErrorKind.Unprocessable)
            {
                Fields = [new FieldError("platform", "unknown", $"No platform '{body.Platform}' is installed.")],
            };
        }

        var principal = workspace.RequirePrincipal();
        var now = time.GetUtcNow();
        var draft = new Channel(Guid.CreateVersion7(now), principal.Workspace, body.App ?? Guid.Empty, platform.Descriptor.Id, string.Empty)
        {
            CreatedBy = principal.Subject,
            CreatedAt = now,
            UpdatedAt = now,
            Runtime = new ChannelRuntime("idle", now),
        };
        var applied = await ApplyAsync(draft, platform, body, ct);
        if (applied.IsFailure)
        {
            return applied.Error!;
        }

        var (channel, given) = applied.Value!;
        if (given.Count > 0)
        {
            await secrets.WriteAsync(principal.Workspace, channel.Id, principal.Subject, given, ct);
        }

        if (!await store.AddAsync(channel, ct))
        {
            if (given.Count > 0)
            {
                await secrets.DeleteAsync(principal.Workspace, channel.Id, ct);
            }

            return Conflict(channel.Name);
        }

        await AuditAsync("studio.channel.created", channel, ct);
        return channel.ToView();
    }

    /// <summary>Replaces a channel's name, app, settings and modes; its platform stays, and a secret setting left out stays as it was kept.</summary>
    public async Task<Result<ChannelView>> UpdateAsync(Guid id, ChannelBody? body, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        var ws = workspace.RequireWorkspace();
        if (await store.GetAsync(ws, id, ct) is not { } current)
        {
            return NotFound();
        }

        if (body is null)
        {
            return Invalid("body", "Give the channel's name, platform and app.");
        }

        if (body.Platform is { } named && !string.Equals(named.Trim(), current.Platform, StringComparison.Ordinal))
        {
            return Invalid("platform", "A channel keeps its platform; make another channel for another platform.");
        }

        if (catalog.Find(current.Platform) is not { } platform)
        {
            return new Error(ChannelErrors.PlatformUnknown, $"The platform '{current.Platform}' is not installed.", ErrorKind.Unprocessable);
        }

        var applied = await ApplyAsync(current with { App = body.App ?? current.App }, platform, body, ct);
        if (applied.IsFailure)
        {
            return applied.Error!;
        }

        var (channel, given) = applied.Value!;
        if (given.Count > 0)
        {
            var kept = new Dictionary<string, string>(await secrets.ReadAsync(current, ct), StringComparer.Ordinal);
            foreach (var (name, value) in given)
            {
                kept[name] = value;
            }

            await secrets.WriteAsync(ws, channel.Id, workspace.RequirePrincipal().Subject, kept, ct);
            channel = channel with { SecretName = ChannelSecrets.NameOf(channel.Id), SecretSettings = [.. kept.Keys.Order(StringComparer.Ordinal)] };
        }

        if (!await store.UpdateAsync(channel, ct))
        {
            return Conflict(channel.Name);
        }

        await AuditAsync("studio.channel.changed", channel, ct);
        return (await store.GetAsync(ws, id, ct))!.ToView();
    }

    /// <summary>Enables a channel once its platform accepts its settings, or disables it.</summary>
    public async Task<Result<ChannelView>> EnableAsync(Guid id, bool enabled, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        var ws = workspace.RequireWorkspace();
        if (await store.GetAsync(ws, id, ct) is not { } channel)
        {
            return NotFound();
        }

        if (enabled)
        {
            if (catalog.Find(channel.Platform) is not { } platform)
            {
                return new Error(ChannelErrors.PlatformUnknown, $"The platform '{channel.Platform}' is not installed.", ErrorKind.Unprocessable);
            }

            var outcome = await platform.ValidateAsync(await secrets.ConfigAsync(channel, ct), ct);
            if (!outcome.IsValid)
            {
                return new Error(ChannelErrors.Refused, "The platform refused the channel's settings.", ErrorKind.Unprocessable)
                {
                    Fields = [.. outcome.Issues.Select(issue => new FieldError($"settings.{issue.Field}", "refused", issue.Message))],
                };
            }
        }

        await store.EnableAsync(ws, id, enabled, ct);
        await AuditAsync(enabled ? "studio.channel.enabled" : "studio.channel.disabled", channel, ct);
        return (await store.GetAsync(ws, id, ct))!.ToView();
    }

    /// <summary>Deletes a channel, its conversations and its secret; the sessions of its conversations stay the app's.</summary>
    public async Task<Result<Guid>> DeleteAsync(Guid id, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        var ws = workspace.RequireWorkspace();
        if (await store.GetAsync(ws, id, ct) is not { } channel || !await store.DeleteAsync(ws, id, ct))
        {
            return NotFound();
        }

        if (channel.SecretName is not null)
        {
            await secrets.DeleteAsync(ws, id, ct);
        }

        await AuditAsync("studio.channel.deleted", channel, ct);
        return id;
    }

    // The name, app, settings and modes of a body applied to a channel, with the secret settings it gave taken out of the settings.
    private async Task<Result<(Channel Channel, IReadOnlyDictionary<string, string> Secrets)>> ApplyAsync(Channel channel, IChatChannel platform, ChannelBody body, CancellationToken ct)
    {
        var name = body.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaximumNameLength)
        {
            return Invalid("name", $"A channel is named in 1 to {MaximumNameLength} characters.");
        }

        if (channel.App == Guid.Empty || !await apps.IsChannelAppAsync(channel.Workspace, channel.App, ct))
        {
            return Invalid("app", "Name an app of kind channel of the workspace.");
        }

        var group = body.GroupMode?.Trim() is { Length: > 0 } g ? g : channel.GroupMode;
        if (group is not (ChannelModes.Mention or ChannelModes.All))
        {
            return Invalid("groupMode", "In a group a channel answers when mentioned (mention) or every message (all).");
        }

        var identity = body.Identity?.Trim() is { Length: > 0 } i ? i : channel.Identity;
        if (identity is not (ChannelModes.Visitor or ChannelModes.Directory))
        {
            return Invalid("identity", "A sender is a visitor of the app (visitor) or the member with the directory's address (directory).");
        }

        if (body.Settings is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined) })
        {
            return Invalid("settings", "The settings are a JSON object.");
        }

        var settings = body.Settings is { ValueKind: JsonValueKind.Object } given ? given : JsonElement.Parse("{}");
        var faults = PlanSchema.Validate(platform.Descriptor.ConfigSchema, settings);
        if (faults.Count > 0)
        {
            return new Error("studio.validation", "The settings do not match the platform's schema.", ErrorKind.Validation)
            {
                Fields = [.. faults.Select(f => new FieldError($"settings{f.Path.TrimStart('$')}", "invalid", f.Message))],
            };
        }

        var secretFields = ChannelCatalog.SecretFields(platform.Descriptor.ConfigSchema);
        var kept = new JsonObject();
        var taken = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in settings.EnumerateObject())
        {
            if (!secretFields.Contains(property.Name))
            {
                kept[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
            else if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 } value)
            {
                taken[property.Name] = value.Trim();
            }
        }

        if (taken.Count > 0 && !secrets.CanWrite)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, "The host's secret provider cannot be written by Studio: the operator fills it.");
        }

        var applied = channel with
        {
            Name = name,
            GroupMode = group,
            Identity = identity,
            Settings = JsonSerializer.SerializeToElement(kept),
            SecretName = taken.Count > 0 ? ChannelSecrets.NameOf(channel.Id) : channel.SecretName,
            SecretSettings = taken.Count > 0 ? [.. channel.SecretSettings.Union(taken.Keys).Order(StringComparer.Ordinal)] : channel.SecretSettings,
        };
        return (applied, taken);
    }

    private async Task AuditAsync(string action, Channel channel, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, action, "channel", channel.Id.ToString(), "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string> { ["name"] = channel.Name, ["platform"] = channel.Platform, ["app"] = channel.App.ToString() },
            TraceId = Activity.Current?.TraceId.ToString(),
        }, ct);
    }

    private Error? Reader() => workspace.Holds(Permission.Create) ? null
        : StudioErrors.Create(StudioErrors.AuthForbidden, "Only a builder, an administrator or the owner reads the channels.");

    private Error? Administrator() => workspace.Holds(Permission.ManageCatalogue) ? null
        : StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner changes a channel, since it holds the platform's credentials.");

    private static Error NotFound() => StudioErrors.Create(StudioErrors.NotFound, "There is no such channel.");

    private static Error Conflict(string name) =>
        new("studio.channel.name_taken", $"The workspace has a channel called '{name}'.", ErrorKind.Conflict) { Fields = [new FieldError("name", "taken", "The name is taken.")] };

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}
