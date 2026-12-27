using System.Globalization;
using System.Text.RegularExpressions;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Models;

/// <summary>A workspace's models (T8.1; L06, section 3.1; STU-CAT-1, STU-OPS-2, STU-DEP-12): the settings, the quotas, a connection's check, the
/// catalogue and the targets, all on the model plane alone. Studio keeps no table of connections, defaults or routes: they are Prism Gateway's
/// tenant settings, written whole with the version they were read at. A connection's credential is written to the workspace's secret store and
/// only its name goes into the settings. An administrator changes them; a member reads the catalogue and the targets.</summary>
public sealed partial class ModelSettingsService(IEnumerable<IModelPlane> models, IWorkspaceContext workspace, StudioDataSource source, IEnumerable<ISecretWriter> secrets,
    IStudioAuditor audit, TimeProvider time)
{
    /// <summary>The kinds of quota, in the order they are shown.</summary>
    public static IReadOnlyList<string> QuotaKinds { get; } = ["TokensPerDay", "TokensPerMonth", "CostPerDay", "CostPerMonth"];

    /// <summary>The tokens in and out of the typical call whose cost the picker shows.</summary>
    public const long TypicalInputTokens = 1_000, TypicalOutputTokens = 500;

    /// <summary>The prefix of the secret that holds a connection's credential.</summary>
    public const string SecretPrefix = "model-";

    /// <summary>The settings with their version and the quotas in force.</summary>
    public async Task<Result<ModelSettingsView>> GetSettingsAsync(CancellationToken ct)
    {
        if (Administrator("reads the model settings") is { } refused)
        {
            return refused;
        }

        if (Plane() is not { } plane)
        {
            return NoPlane();
        }

        var by = workspace.RequirePrincipal();
        var settings = await plane.GetSettingsAsync(by, ct) ?? new Versioned<ModelSettings>(new ModelSettings(), 0);
        var quotas = await plane.GetQuotasAsync(by, ct);
        return View(by.Workspace, settings, quotas);
    }

    /// <summary>Writes the settings against the version they were read at: <c>studio.plane.version_conflict</c> when it is stale. A connection's
    /// new credential is written to the secret store first, under <c>model-&lt;connection&gt;</c>, and the settings name it.</summary>
    public async Task<Result<ModelSettingsView>> PutSettingsAsync(ModelSettingsChange? change, int? ifMatch, CancellationToken ct)
    {
        if (Administrator("changes the model settings") is { } refused)
        {
            return refused;
        }

        if (Plane() is not { } plane)
        {
            return NoPlane();
        }

        if (change is null)
        {
            return Invalid("body", "The body is the model settings with the version they were read at.");
        }

        if ((ifMatch ?? change.Version) is not { } expected)
        {
            return Invalid("version", "Send the version the settings were read at, in the body or the If-Match header.");
        }

        if (Validate(change) is { Count: > 0 } invalid)
        {
            return new Error("studio.validation", "The model settings have values that are not valid.", ErrorKind.Validation) { Fields = invalid };
        }

        var by = workspace.RequirePrincipal();
        var current = await plane.GetSettingsAsync(by, ct) ?? new Versioned<ModelSettings>(new ModelSettings(), 0);
        if (current.Version != expected)
        {
            // Checked before a credential is written, so that a stale screen does not replace a credential the current settings use.
            return Conflict();
        }

        var credentials = change.Connections?.Where(c => !string.IsNullOrEmpty(c.Credential)).ToList() ?? [];
        if (credentials.Count > 0 && secrets.FirstOrDefault(s => s.CanWrite) is null)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, "The host's secret provider cannot be written by Studio: the operator fills it, and the settings name its secret.");
        }

        var edited = Apply(current.Value, change, by.Workspace);
        foreach (var connection in credentials)
        {
            await WriteSecretAsync(by, connection.Name!, connection.Credential!, ct);
        }

        Versioned<ModelSettings> written;
        try
        {
            written = await plane.UpdateSettingsAsync(by, edited, expected, ct);
        }
        catch (PlaneConflictException)
        {
            return Conflict();
        }

        await RecordAsync(by, written.Version, Changed(current.Value, written.Value), [.. credentials.Select(c => SecretOf(c.Name!))], ct);
        return View(by.Workspace, written, await plane.GetQuotasAsync(by, ct));
    }

    /// <summary>Checks a connection with the workspace's credential: the provider's answer, never the credential.</summary>
    public async Task<Result<ConnectionCheckView>> CheckAsync(string connection, CancellationToken ct)
    {
        if (Administrator("checks a connection") is { } refused)
        {
            return refused;
        }

        if (Plane() is not { } plane)
        {
            return NoPlane();
        }

        var check = await plane.CheckConnectionAsync(workspace.RequirePrincipal(), connection, ct);
        return new ConnectionCheckView(check.Connection, check.Reachable && check.Authenticated)
        {
            Reachable = check.Reachable,
            Authenticated = check.Authenticated,
            LatencyMs = (long)check.Duration.TotalMilliseconds,
            Message = check.Detail,
            ErrorCode = check.ErrorCode,
            ModelsFound = check.ModelsFound,
        };
    }

    /// <summary>The operator's assignment, the workspace's cap and what has been used.</summary>
    public async Task<Result<ModelQuotasView>> GetQuotasAsync(CancellationToken ct)
    {
        if (Administrator("reads the quotas") is { } refused)
        {
            return refused;
        }

        if (Plane() is not { } plane)
        {
            return NoPlane();
        }

        var by = workspace.RequirePrincipal();
        var settings = await plane.GetSettingsAsync(by, ct) ?? new Versioned<ModelSettings>(new ModelSettings(), 0);
        return QuotasView(settings, await plane.GetQuotasAsync(by, ct));
    }

    /// <summary>Sets the workspace's own cap on tokens and cost (STU-OPS-2), within the operator's assignment: a limit above it is
    /// <c>studio.policy.exceeds_deployment</c>, here and again in Prism Gateway. The cap is one field of the settings, edited as a function of the
    /// document so that a concurrent change of another field is kept.</summary>
    public async Task<Result<ModelQuotasView>> PutQuotasAsync(ModelQuotaLimits? cap, CancellationToken ct)
    {
        if (Administrator("sets the quotas") is { } refused)
        {
            return refused;
        }

        if (Plane() is not { } plane)
        {
            return NoPlane();
        }

        if (cap is null)
        {
            return Invalid("body", "The body is the workspace's limits on tokens and cost; a limit left out is none.");
        }

        if (QuotaKinds.Where(k => Limit(cap, k) is < 0).ToList() is { Count: > 0 } negative)
        {
            return new Error("studio.validation", "A quota is 0 or more; 0 refuses every call.", ErrorKind.Validation)
            {
                Fields = [.. negative.Select(k => new FieldError(Camel(k), "invalid", "A quota is 0 or more."))],
            };
        }

        var by = workspace.RequirePrincipal();
        var assigned = await plane.GetQuotasAsync(by, ct);
        var above = QuotaKinds.Where(k => Limit(cap, k) is { } asked && Limit(assigned, k) is { } allowed && asked > allowed).ToList();
        if (above.Count > 0)
        {
            return StudioErrors.Create(StudioErrors.PolicyExceedsDeployment,
                    $"The workspace's quotas cannot be above the operator's: {string.Join("; ", above.Select(k => $"{k} allows {Limit(assigned, k)!.Value.ToString(CultureInfo.InvariantCulture)}, not {Limit(cap, k)!.Value.ToString(CultureInfo.InvariantCulture)}"))}.") with
            {
                Fields = [.. above.Select(k => new FieldError(Camel(k), "exceeds_deployment", $"The operator allows {Limit(assigned, k)!.Value.ToString(CultureInfo.InvariantCulture)}."))],
                Details = new Dictionary<string, string>
                {
                    ["rule"] = "quotas." + Camel(above[0]),
                    ["allowed"] = Limit(assigned, above[0])!.Value.ToString(CultureInfo.InvariantCulture),
                    ["asked"] = Limit(cap, above[0])!.Value.ToString(CultureInfo.InvariantCulture),
                },
            };
        }

        var none = QuotaKinds.All(k => Limit(cap, k) is null);
        var edited = await SettingsEdit.EditAsync(
            read: c => plane.GetSettingsAsync(by, c),
            write: (settings, version, c) => plane.UpdateSettingsAsync(by, settings, version, c),
            edit: settings => settings with { Quotas = none ? null : cap },
            initial: new ModelSettings(),
            ct);
        if (edited.IsFailure)
        {
            return edited.Error!;
        }

        await RecordAsync(by, edited.Value.Version, ["quotas"], [], ct);
        return QuotasView(edited.Value, await plane.GetQuotasAsync(by, ct));
    }

    /// <summary>The models a member may choose, with kind, capabilities and price; with a target, the models it resolves to, the target first
    /// (<c>studio.model.bad_target</c> for one that does not parse, <c>studio.not_found</c> for one that names nothing).</summary>
    public async Task<Result<Page<ModelEntryView>>> ListModelsAsync(string? kind, string? target, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        if (Plane() is not { } plane)
        {
            return NoPlane();
        }

        var by = workspace.RequirePrincipal();
        IReadOnlyList<ModelInfo> found;
        if (target is { Length: > 0 })
        {
            RouteInfo? route;
            try
            {
                route = await plane.ResolveAsync(by, target, ct);
            }
            catch (PlaneException exception) when (exception.Error.Code == StudioErrors.ModelBadTarget)
            {
                return exception.Error;
            }

            if (route is null)
            {
                return StudioErrors.Create(StudioErrors.NotFound, $"'{target}' names no model the workspace may use.");
            }

            found = route.Models;
        }
        else
        {
            var settings = (await plane.GetSettingsAsync(Names(by.Workspace), ct))?.Value ?? new ModelSettings();
            var list = new List<ModelInfo>();
            foreach (var connection in ConnectionsOf(settings))
            {
                try
                {
                    list.AddRange(await plane.ListModelsAsync(by, connection, ct));
                }
                catch (PlaneException)
                {
                    // A connection the gateway does not know, or whose provider does not answer, offers nothing to choose.
                }
            }

            found = [.. list.DistinctBy(m => m.Reference, StringComparer.Ordinal).OrderBy(m => m.Reference, StringComparer.Ordinal)];
        }

        return new Page<ModelEntryView>([.. found.Where(m => kind is null || string.Equals(m.Kind, kind, StringComparison.OrdinalIgnoreCase)).Select(Entry)]);
    }

    /// <summary>The routes with their fallbacks and the defaults by kind, which a builder chooses a model by (STU-AGT-2).</summary>
    public async Task<Result<Page<ModelTargetView>>> ListTargetsAsync(CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        if (Plane() is not { } plane)
        {
            return NoPlane();
        }

        var settings = (await plane.GetSettingsAsync(Names(workspace.RequireWorkspace()), ct))?.Value ?? new ModelSettings();
        return new Page<ModelTargetView>(
        [
            .. settings.Routes.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => new ModelTargetView("route:" + r.Key, r.Key, "route", r.Value)),
            .. settings.Defaults.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => new ModelTargetView("default:" + d.Key, d.Key, "default", [d.Value])),
        ]);
    }

    /// <summary>The settings with a change applied: a function of the document it is given, so that the fields the change leaves out are kept.</summary>
    internal static ModelSettings Apply(ModelSettings current, ModelSettingsChange change, WorkspaceId workspace) => current with
    {
        Connections = change.Connections is { } connections
            ? connections.ToDictionary(c => c.Name!, c => new ModelConnection
            {
                Provider = string.IsNullOrWhiteSpace(c.Provider) ? null : c.Provider,
                Endpoint = string.IsNullOrWhiteSpace(c.Endpoint) ? null : new Uri(c.Endpoint, UriKind.Absolute),
                Settings = c.Settings ?? current.Connections.GetValueOrDefault(c.Name!)?.Settings ?? new Dictionary<string, string>(),
                Secret = !string.IsNullOrEmpty(c.Credential) ? ReferenceOf(workspace, SecretOf(c.Name!)) : current.Connections.GetValueOrDefault(c.Name!)?.Secret,
                AllowInsecureTransport = c.AllowInsecureTransport ?? current.Connections.GetValueOrDefault(c.Name!)?.AllowInsecureTransport ?? false,
            }, StringComparer.Ordinal)
            : current.Connections,
        Defaults = change.Defaults is { } defaults
            ? defaults.Where(d => !string.IsNullOrEmpty(d.Value)).ToDictionary(d => d.Key.ToLowerInvariant(), d => d.Value, StringComparer.Ordinal)
            : current.Defaults,
        Routes = change.Routes is { } routes ? routes.ToDictionary(r => r.Name, r => r.Models, StringComparer.Ordinal) : current.Routes,
        PermittedModels = change.PermittedModels is { } permitted ? permitted.Count == 0 ? null : permitted : current.PermittedModels,
    };

    /// <summary>The secret that holds a connection's credential.</summary>
    public static string SecretOf(string connection) => SecretPrefix + connection;

    /// <summary>The secret provider's name of a workspace's secret, as a setting names it (L08, section 5).</summary>
    public static string ReferenceOf(WorkspaceId workspace, string name) => $"studio/{workspace.Value}/{name}";

    private static ModelSettingsView View(WorkspaceId workspace, Versioned<ModelSettings> settings, ModelQuotas quotas) => new()
    {
        Version = settings.Version,
        Connections = [.. settings.Value.Connections.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => new ModelConnectionView(
            c.Key, c.Value.Provider ?? c.Key, c.Value.Endpoint?.ToString() ?? string.Empty, c.Value.Secret is not null)
        {
            Secret = ShortName(workspace, c.Value.Secret),
            Settings = c.Value.Settings,
            AllowInsecureTransport = c.Value.AllowInsecureTransport,
        })],
        Defaults = settings.Value.Defaults,
        Routes = [.. settings.Value.Routes.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => new ModelRouteView(r.Key, r.Value))],
        PermittedConnections = settings.Value.PermittedConnections,
        PermittedModels = settings.Value.PermittedModels,
        Quotas = Lines(settings.Value.Quotas, quotas),
        CaptureContent = settings.Value.CaptureContent,
        RetentionDays = settings.Value.RetentionDays,
    };

    private static ModelQuotasView QuotasView(Versioned<ModelSettings> settings, ModelQuotas assigned) => new()
    {
        Operator = new ModelQuotaLimits { TokensPerDay = assigned.TokensPerDay, TokensPerMonth = assigned.TokensPerMonth, CostPerDay = assigned.CostPerDay, CostPerMonth = assigned.CostPerMonth },
        Workspace = settings.Value.Quotas,
        Lines = Lines(settings.Value.Quotas, assigned),
        Currency = assigned.Currency,
        Version = settings.Version,
    };

    private static IReadOnlyList<QuotaLineView> Lines(ModelQuotaLimits? cap, ModelQuotas assigned) =>
    [
        .. QuotaKinds.Select(kind =>
        {
            var given = Limit(assigned, kind);
            var own = cap is null ? null : Limit(cap, kind);
            var limit = given is null ? own : own is null ? given : Math.Min(given.Value, own.Value);
            return limit is null
                ? null
                : new QuotaLineView(kind, limit.Value, assigned.Used.Where(u => u.Kind == kind).Sum(u => u.Used), kind.StartsWith("Cost", StringComparison.Ordinal) ? assigned.Currency ?? "USD" : "tokens")
                {
                    Operator = given,
                    Workspace = own,
                };
        }).OfType<QuotaLineView>(),
    ];

    private static decimal? Limit(ModelQuotaLimits limits, string kind) => kind switch
    {
        "TokensPerDay" => limits.TokensPerDay,
        "TokensPerMonth" => limits.TokensPerMonth,
        "CostPerDay" => limits.CostPerDay,
        _ => limits.CostPerMonth,
    };

    private static decimal? Limit(ModelQuotas limits, string kind) => kind switch
    {
        "TokensPerDay" => limits.TokensPerDay,
        "TokensPerMonth" => limits.TokensPerMonth,
        "CostPerDay" => limits.CostPerDay,
        _ => limits.CostPerMonth,
    };

    private static ModelEntryView Entry(ModelInfo model)
    {
        var slash = model.Reference.IndexOf('/', StringComparison.Ordinal);
        return new ModelEntryView(model.Reference, slash < 0 ? model.Reference : model.Reference[(slash + 1)..], slash < 0 ? string.Empty : model.Reference[..slash], model.Kind)
        {
            Capabilities = model.Capabilities,
            ContextWindow = model.ContextWindow,
            MaxOutputTokens = model.MaxOutputTokens,
            EmbeddingDimensions = model.EmbeddingDimensions,
            Price = model.Price,
            TypicalCall = model.Price is { } price
                ? new TypicalCallView(((price.InputPerMillion * TypicalInputTokens) + (price.OutputPerMillion * TypicalOutputTokens)) / 1_000_000m, price.Currency)
                : null,
            Corrected = model.Corrected,
        };
    }

    // The connections whose models the workspace can choose: its own, and every one its settings name.
    private static IEnumerable<string> ConnectionsOf(ModelSettings settings) =>
        settings.Connections.Keys
            .Concat(settings.PermittedConnections ?? [])
            .Concat(settings.Routes.Values.SelectMany(r => r).Concat(settings.Defaults.Values).Concat(settings.PermittedModels ?? []).Select(ConnectionOf).OfType<string>())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    private static string? ConnectionOf(string reference) => reference.IndexOf('/', StringComparison.Ordinal) is > 0 and var slash ? reference[..slash] : null;

    private static string? ShortName(WorkspaceId workspace, string? reference) =>
        reference is null ? null : reference.StartsWith($"studio/{workspace.Value}/", StringComparison.Ordinal) ? reference[($"studio/{workspace.Value}/".Length)..] : reference;

    // The settings' names only, which every member may see: read as a system call, since the gateway lets only an administrator read the
    // settings whole (PermissionMap's reason "catalogue").
    private static Principal Names(WorkspaceId workspace) =>
        new Principal(workspace, "system:catalogue", PrincipalKind.System).WithPermissions(PermissionMap.ForSystem("catalogue", PermissionMap.Gateway));

    private static List<FieldError> Validate(ModelSettingsChange change)
    {
        var errors = new List<FieldError>();
        foreach (var (connection, i) in (change.Connections ?? []).Select((c, i) => (c, i)))
        {
            if (connection.Name is null || !ConnectionName().IsMatch(connection.Name))
            {
                errors.Add(new FieldError($"connections[{i}].name", "invalid", "A connection's name is lower-case letters, digits and hyphens, starting with a letter, at most 48 characters."));
            }

            if (!string.IsNullOrWhiteSpace(connection.Endpoint) && !(Uri.TryCreate(connection.Endpoint, UriKind.Absolute, out var endpoint) && endpoint.Scheme is "https" or "http"))
            {
                errors.Add(new FieldError($"connections[{i}].endpoint", "invalid", "An endpoint is an absolute http or https address."));
            }

            if (connection.Credential is { Length: > 8192 })
            {
                errors.Add(new FieldError($"connections[{i}].credential", "invalid", "A credential has at most 8,192 characters."));
            }
        }

        if (change.Connections?.GroupBy(c => c.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            errors.Add(new FieldError("connections", "duplicate", $"The connection '{twice.Key}' is named twice."));
        }

        foreach (var (kind, model) in change.Defaults ?? new Dictionary<string, string>())
        {
            if (kind.ToLowerInvariant() is not ("chat" or "embedding" or "rerank"))
            {
                errors.Add(new FieldError($"defaults.{kind}", "invalid", "A default is for chat, embedding or rerank."));
            }
            else if (!string.IsNullOrEmpty(model) && !IsModelRef(model))
            {
                errors.Add(new FieldError($"defaults.{kind}", StudioErrors.ModelBadTarget, $"'{model}' is not <connection>/<model>."));
            }
        }

        foreach (var (route, i) in (change.Routes ?? []).Select((r, i) => (r, i)))
        {
            if (route.Name is null || !RouteName().IsMatch(route.Name))
            {
                errors.Add(new FieldError($"routes[{i}].name", "invalid", "A route's name is letters, digits, dots, hyphens and underscores, at most 64 characters."));
            }

            if (route.Models is null || route.Models.Count == 0 || route.Models.Any(m => !IsModelRef(m)))
            {
                errors.Add(new FieldError($"routes[{i}].models", StudioErrors.ModelBadTarget, "A route has one or more models, each <connection>/<model>."));
            }
        }

        if (change.PermittedModels?.FirstOrDefault(m => !IsModelRef(m)) is { } bad)
        {
            errors.Add(new FieldError("permittedModels", StudioErrors.ModelBadTarget, $"'{bad}' is not <connection>/<model> or <connection>/*."));
        }

        return errors;
    }

    private static bool IsModelRef(string text) => text.IndexOf('/', StringComparison.Ordinal) is > 0 and var slash && slash < text.Length - 1 && !text.Contains(' ', StringComparison.Ordinal);

    private static List<string> Changed(ModelSettings before, ModelSettings after)
    {
        var fields = new List<string>();
        if (!before.Connections.OrderBy(c => c.Key).SequenceEqual(after.Connections.OrderBy(c => c.Key), ConnectionComparer.Instance))
        {
            fields.Add("connections");
        }

        if (!before.Defaults.OrderBy(d => d.Key).SequenceEqual(after.Defaults.OrderBy(d => d.Key)))
        {
            fields.Add("defaults");
        }

        if (before.Routes.Count != after.Routes.Count || before.Routes.Any(r => !after.Routes.TryGetValue(r.Key, out var models) || !models.SequenceEqual(r.Value)))
        {
            fields.Add("routes");
        }

        if (!(before.PermittedModels ?? []).SequenceEqual(after.PermittedModels ?? []) || (before.PermittedModels is null) != (after.PermittedModels is null))
        {
            fields.Add("permittedModels");
        }

        return fields;
    }

    // The credential as one of the workspace's secrets: listed by name with the others, its value in the secret store (L08, section 5).
    private async Task WriteSecretAsync(Principal by, string connection, string value, CancellationToken ct)
    {
        var name = SecretOf(connection);
        var now = time.GetUtcNow();
        await using (var tx = await source.BeginForAsync(by.Workspace, ct))
        {
            await using var upsert = tx.Command("""
                INSERT INTO prism_studio.secrets (workspace_id, name, description, kind, created_by, created_at, updated_at) VALUES (@w, @n, @d, 'api-key', @by, @now, @now)
                ON CONFLICT (workspace_id, name) DO UPDATE SET version = secrets.version + 1, updated_at = EXCLUDED.updated_at
                """);
            upsert.Parameters.AddWithValue("w", by.Workspace.Value);
            upsert.Parameters.AddWithValue("n", name);
            upsert.Parameters.AddWithValue("d", $"The credential of the model connection {connection}.");
            upsert.Parameters.AddWithValue("by", by.Subject);
            upsert.Parameters.AddWithValue("now", now);
            await upsert.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await secrets.First(s => s.CanWrite).WriteAsync(by.Workspace, name, value, ct);
    }

    // studio.model_settings.changed (L08, section 7): the gateway's version, the fields changed and the secrets written, by name alone.
    private async Task RecordAsync(Principal by, int version, IReadOnlyList<string> fields, IReadOnlyList<string> secretNames, CancellationToken ct)
    {
        var (kind, id) = AuditActors.Of(by);
        var details = new Dictionary<string, string>
        {
            ["version"] = version.ToString(CultureInfo.InvariantCulture),
            ["fields"] = string.Join(",", fields),
        };
        if (secretNames.Count > 0)
        {
            details["secrets"] = string.Join(",", secretNames);
        }

        await audit.RecordAsync(by.Workspace, new AuditEntry(kind, id, "studio.model_settings.changed", "workspace", by.Workspace.Value, "success", time.GetUtcNow()) { Details = details }, ct);
    }

    private IModelPlane? Plane() => models.FirstOrDefault();

    private Error? Member() => workspace.Principal is null || workspace.IsKey || workspace.IsEmbed
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member reads the workspace's models.")
        : null;

    private Error? Administrator(string what) => Member() ?? (!workspace.Holds(Permission.ManageCatalogue)
        ? StudioErrors.Create(StudioErrors.AuthForbidden, $"Only an administrator or the owner {what}.")
        : null);

    private static Error NoPlane() => StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host has no model plane.");

    private static Error Conflict() => StudioErrors.Create(StudioErrors.PlaneVersionConflict, "The model settings changed since they were read: read them again and make the change there.");

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };

    private static string Camel(string kind) => char.ToLowerInvariant(kind[0]) + kind[1..];

    [GeneratedRegex("^[a-z][a-z0-9-]{0,47}$")]
    private static partial Regex ConnectionName();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex RouteName();

    private sealed class ConnectionComparer : IEqualityComparer<KeyValuePair<string, ModelConnection>>
    {
        public static readonly ConnectionComparer Instance = new();

        public bool Equals(KeyValuePair<string, ModelConnection> x, KeyValuePair<string, ModelConnection> y) =>
            x.Key == y.Key && x.Value.Provider == y.Value.Provider && x.Value.Endpoint == y.Value.Endpoint && x.Value.Secret == y.Value.Secret
            && x.Value.AllowInsecureTransport == y.Value.AllowInsecureTransport && x.Value.Settings.OrderBy(s => s.Key).SequenceEqual(y.Value.Settings.OrderBy(s => s.Key));

        public int GetHashCode(KeyValuePair<string, ModelConnection> obj) => obj.Key.GetHashCode(StringComparison.Ordinal);
    }
}
