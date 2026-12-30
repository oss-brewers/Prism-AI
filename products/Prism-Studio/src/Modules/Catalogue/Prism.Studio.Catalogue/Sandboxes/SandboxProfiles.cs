using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Canvas;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Catalogue.Sandboxes;

/// <summary>The limits of one sandbox; a null is the provider's default.</summary>
public sealed record SandboxLimits
{
    /// <summary>Processors.</summary>
    public double? Processors { get; init; }

    /// <summary>Memory, in bytes.</summary>
    public long? MemoryBytes { get; init; }

    /// <summary>Wall-clock time of one execution.</summary>
    public TimeSpan? WallClock { get; init; }

    /// <summary>Output, in bytes.</summary>
    public long? OutputBytes { get; init; }
}

/// <summary>A sandbox profile as the API shows it (L02, section 5).</summary>
public sealed record SandboxProfileView(Guid Id, string Slug, string Isolation, SandboxLimits Limits, IReadOnlyList<string> AllowedDestinations, int IdleLimitSeconds,
    string RegistrationHash)
{
    /// <summary>Whether the profile is within the policy in force now; a lowered ceiling leaves it outside, and the designs that name it are told.</summary>
    public bool WithinPolicy { get; init; } = true;

    /// <summary>The rules it is outside, when it is.</summary>
    public IReadOnlyList<string> OutsideRules { get; init; } = [];

    /// <summary>The live versions that pin the profile, each as <c>solution/design@number</c>: the version an app runs, or a design's live version.
    /// While there is one the profile is not deleted. Null where it was not read.</summary>
    public IReadOnlyList<string>? UsedBy { get; init; }
}

/// <summary>The body of <c>PUT /sandboxes/{slug}</c>.</summary>
public sealed record SandboxProfileBody
{
    /// <summary><c>SharedKernel</c>, <c>UserSpaceKernel</c> or <c>VirtualMachine</c>.</summary>
    public string? Isolation { get; init; }

    /// <summary>The limits.</summary>
    public SandboxLimits? Limits { get; init; }

    /// <summary>The destinations, <c>host:port</c>.</summary>
    public IReadOnlyList<string>? AllowedDestinations { get; init; }

    /// <summary>How long an idle sandbox lives, in seconds.</summary>
    public int? IdleLimitSeconds { get; init; }
}

/// <summary>The body of <c>POST /sandboxes/{slug}:run</c>.</summary>
public sealed record SandboxRunBody
{
    /// <summary>The language, such as <c>python</c>.</summary>
    public string? Language { get; init; }

    /// <summary>The code.</summary>
    public string? Code { get; init; }

    /// <summary>The inputs.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Inputs { get; init; }
}

/// <summary>A workspace's sandbox profiles (T8.5; L02, section 5): each checked against the policy in force when it is saved; together they are the
/// tenant's sandbox ceiling, which the projection gives Prism-Agents. Profiles are tried from Studio through the agent plane, where the runtime is
/// in process. Managing them is <c>ManageCatalogue</c>: until permissions arrive (T4.3), the role administrator or owner.</summary>
public sealed partial class SandboxProfileService(StudioDataSource source, IPolicyReader policies, IWorkspaceContext workspace, IProjectionNotifier projection,
    IEnumerable<IAgentPlane> agents, IStudioAuditor audit, TimeProvider time) : ISandboxCeilingReader
{
    /// <summary>The profiles, each with whether it is within the policy in force.</summary>
    public async Task<Result<IReadOnlyList<SandboxProfileView>>> ListAsync(CancellationToken ct)
    {
        if (workspace.Principal is null || workspace.IsKey || workspace.IsEmbed)
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member reads the sandbox profiles.");
        }

        var policy = await policies.GetEffectiveAsync(ct);
        var ws = workspace.RequireWorkspace();
        var users = await UsersAsync(ws, ct);
        return Result.Success<IReadOnlyList<SandboxProfileView>>([.. (await ReadProfilesAsync(ws, ct))
            .Select(p => WithPolicy(p, policy) with { UsedBy = users.GetValueOrDefault(p.Slug) ?? [] })]);
    }

    /// <summary>Saves a profile, refused when it is outside the policy in force (<c>studio.catalogue.outside_policy</c>, each rule named).</summary>
    public async Task<Result<SandboxProfileView>> PutAsync(string slug, SandboxProfileBody? body, CancellationToken ct)
    {
        if (Admin() is { } refused)
        {
            return refused;
        }

        if (!Slug().IsMatch(slug))
        {
            return Invalid("slug", "A slug is lower-case letters, digits and hyphens, starting with a letter.");
        }

        var isolation = body?.Isolation is { } named ? Isolations.All.FirstOrDefault(i => string.Equals(i, named, StringComparison.OrdinalIgnoreCase)) : null;
        if (isolation is null)
        {
            return Invalid("isolation", $"A profile's isolation is one of {string.Join(", ", Isolations.All)}.");
        }

        var limits = body!.Limits ?? new SandboxLimits();
        if (new decimal?[] { (decimal?)limits.Processors, limits.MemoryBytes, (decimal?)limits.WallClock?.TotalSeconds, limits.OutputBytes }.Any(v => v is <= 0))
        {
            return Invalid("limits", "A limit is greater than zero.");
        }

        var destinations = body.AllowedDestinations ?? [];
        if (destinations.FirstOrDefault(d => !Destination().IsMatch(d)) is { } bad)
        {
            return Invalid("allowedDestinations", $"'{bad}' is not a destination: host:port.");
        }

        var idle = body.IdleLimitSeconds ?? 300;
        if (idle is < 1 or > 86_400)
        {
            return Invalid("idleLimitSeconds", "An idle limit is 1 second to a day.");
        }

        var profile = new SandboxProfileView(Guid.CreateVersion7(time.GetUtcNow()), slug, isolation, limits, destinations, idle, string.Empty);
        profile = profile with { RegistrationHash = HashOf(profile) };
        var policy = await policies.GetEffectiveAsync(ct);
        if (Outside(profile, policy) is { Count: > 0 } outside)
        {
            return StudioErrors.Create(StudioErrors.CatalogueOutsidePolicy, $"The profile is outside the workspace's policy: {string.Join("; ", outside)}.") with
            {
                Fields = [.. outside.Select(o => new FieldError(o.Split(' ')[0], "outside_policy", o))],
            };
        }

        var principal = workspace.RequirePrincipal();
        var now = time.GetUtcNow();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var upsert = tx.Command("""
                INSERT INTO prism_studio.sandbox_profiles (id, workspace_id, slug, isolation, limits, allowed_destinations, idle_limit_seconds, registration_hash, created_by, created_at, updated_at)
                VALUES (@id, @w, @slug, @isolation, @limits, @destinations, @idle, @hash, @by, @now, @now)
                ON CONFLICT (workspace_id, slug) DO UPDATE SET isolation = EXCLUDED.isolation, limits = EXCLUDED.limits, allowed_destinations = EXCLUDED.allowed_destinations,
                       idle_limit_seconds = EXCLUDED.idle_limit_seconds, registration_hash = EXCLUDED.registration_hash, updated_at = EXCLUDED.updated_at
                """);
            upsert.Parameters.AddWithValue("id", profile.Id);
            upsert.Parameters.AddWithValue("w", principal.Workspace.Value);
            upsert.Parameters.AddWithValue("slug", slug);
            upsert.Parameters.AddWithValue("isolation", isolation);
            upsert.Parameters.Add(new NpgsqlParameter("limits", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(limits, PlanJson.Options) });
            upsert.Parameters.AddWithValue("destinations", destinations.ToArray());
            upsert.Parameters.AddWithValue("idle", idle);
            upsert.Parameters.AddWithValue("hash", profile.RegistrationHash);
            upsert.Parameters.AddWithValue("by", principal.Subject);
            upsert.Parameters.AddWithValue("now", now);
            await upsert.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync(slug, profile.RegistrationHash, ct);
        await projection.ChangedAsync(principal.Workspace, ["agents"], ct);
        return (await ReadProfilesAsync(principal.Workspace, ct)).Single(p => p.Slug == slug) with
        {
            UsedBy = (await UsersAsync(principal.Workspace, ct)).GetValueOrDefault(slug) ?? [],
        };
    }

    /// <summary>Deletes a profile: refused while a live version pins it (<c>studio.catalogue.in_use</c>, with the versions), as a tool is.</summary>
    public async Task<Result<bool>> DeleteAsync(string slug, CancellationToken ct)
    {
        if (Admin() is { } refused)
        {
            return refused;
        }

        var ws = workspace.RequireWorkspace();
        await using (var tx = await source.BeginForAsync(ws, ct))
        {
            await using (var exists = tx.Command("SELECT 1 FROM prism_studio.sandbox_profiles WHERE workspace_id = @w AND slug = @slug FOR UPDATE"))
            {
                exists.Parameters.AddWithValue("w", ws.Value);
                exists.Parameters.AddWithValue("slug", slug);
                if (await exists.ExecuteScalarAsync(ct) is null)
                {
                    return StudioErrors.Create(StudioErrors.NotFound, "There is no such profile.");
                }
            }

            var live = await Tools.ToolService.LiveVersionsAsync(tx, slug, ct, "sandboxes");
            if (live.Count > 0)
            {
                return StudioErrors.Create(StudioErrors.CatalogueInUse, $"Live versions use the sandbox profile '{slug}': {string.Join(", ", live)}.") with
                {
                    Details = new Dictionary<string, string> { ["sandbox"] = slug, ["versions"] = string.Join(",", live) },
                };
            }

            await using var delete = tx.Command("DELETE FROM prism_studio.sandbox_profiles WHERE workspace_id = @w AND slug = @slug");
            delete.Parameters.AddWithValue("w", ws.Value);
            delete.Parameters.AddWithValue("slug", slug);
            if (await delete.ExecuteNonQueryAsync(ct) == 0)
            {
                return StudioErrors.Create(StudioErrors.NotFound, "There is no such profile.");
            }

            await tx.CommitAsync(ct);
        }

        await AuditAsync(slug, null, ct);
        await projection.ChangedAsync(ws, ["agents"], ct);
        return true;
    }

    /// <summary>The isolation the provider gives, against the profile's: through the agent plane, where the runtime is in process.</summary>
    public async Task<Result<SandboxProbeResult>> ProbeAsync(string slug, CancellationToken ct)
    {
        if (Admin() is { } refused)
        {
            return refused;
        }

        return await PlanOfAsync(slug, ct) is { } plan
            ? Result.Success(await Agents().ProbeSandboxAsync(workspace.RequirePrincipal(), plan, ct))
            : StudioErrors.Create(StudioErrors.NotFound, "There is no such profile.");
    }

    /// <summary>Runs code once in a sandbox of the profile, with its limits and destinations.</summary>
    public async Task<Result<SandboxRunResult>> RunAsync(string slug, SandboxRunBody? body, CancellationToken ct)
    {
        if (Admin() is { } refused)
        {
            return refused;
        }

        if (body?.Language is not { Length: > 0 } language || body.Code is not { Length: > 0 } code)
        {
            return Invalid("code", "A run has a language and code.");
        }

        if (await PlanOfAsync(slug, ct) is not { } plan)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such profile.");
        }

        var request = new SandboxRunRequest(language, code) { Inputs = body.Inputs ?? new Dictionary<string, JsonElement>(), TimeLimit = TimeSpan.FromSeconds(60) };
        return await Agents().RunInSandboxAsync(workspace.RequirePrincipal(), plan, request, ct);
    }

    /// <inheritdoc />
    public async ValueTask<SandboxCeiling?> ReadAsync(WorkspaceId workspace, CancellationToken ct)
    {
        var profiles = await ReadProfilesAsync(workspace, ct);
        if (profiles.Count == 0)
        {
            return null;
        }

        static T? Widest<T>(IEnumerable<T?> values)
            where T : struct, IComparable<T> => values.Any(v => v is null) ? null : values.Max();

        return new SandboxCeiling(profiles.MinBy(p => Isolations.Rank(p.Isolation))!.Isolation)
        {
            Processors = Widest(profiles.Select(p => p.Limits.Processors)),
            MemoryBytes = Widest(profiles.Select(p => p.Limits.MemoryBytes)),
            WallClock = Widest(profiles.Select(p => p.Limits.WallClock)),
            OutputBytes = Widest(profiles.Select(p => p.Limits.OutputBytes)),
            Destinations = [.. profiles.SelectMany(p => p.AllowedDestinations).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)],
        };
    }

    /// <summary>The rules of the policy in force that a profile is outside of, each as a sentence starting with the rule's name.</summary>
    public static IReadOnlyList<string> Outside(SandboxProfileView profile, EffectivePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(policy);
        var outside = new List<string>();
        if (!policy.SandboxAllowed)
        {
            outside.Add("sandbox.allowed is false: the workspace uses no sandbox");
        }

        if (Isolations.Rank(profile.Isolation) < Isolations.Rank(policy.MinimumIsolation))
        {
            outside.Add($"sandbox.minimumIsolation is {policy.MinimumIsolation}, above {profile.Isolation}");
        }

        void Limit(string name, double? asked, double? allowed)
        {
            if (allowed is { } a && (asked is null || asked > a))
            {
                outside.Add($"sandbox.widestLimits.{name} is {a.ToString(CultureInfo.InvariantCulture)}, below {(asked is { } v ? v.ToString(CultureInfo.InvariantCulture) : "no limit")}");
            }
        }

        Limit("processors", profile.Limits.Processors, policy.WidestLimits.Processors);
        Limit("memoryBytes", profile.Limits.MemoryBytes, policy.WidestLimits.MemoryBytes);
        Limit("wallClock", profile.Limits.WallClock?.TotalSeconds, policy.WidestLimits.WallClock?.TotalSeconds);
        Limit("outputBytes", profile.Limits.OutputBytes, policy.WidestLimits.OutputBytes);
        return outside;
    }

    /// <summary>The registration hash: the canonical form of what decides how the sandbox behaves.</summary>
    public static string HashOf(SandboxProfileView profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Canonical.Hash(new JsonObject
        {
            ["isolation"] = profile.Isolation,
            ["limits"] = JsonSerializer.SerializeToNode(profile.Limits, PlanJson.Options),
            ["allowedDestinations"] = new JsonArray([.. profile.AllowedDestinations.Order(StringComparer.Ordinal).Select(d => (JsonNode)d)]),
            ["idleLimitSeconds"] = profile.IdleLimitSeconds,
        });
    }

    private async Task<SandboxPlan?> PlanOfAsync(string slug, CancellationToken ct) =>
        (await ReadProfilesAsync(workspace.RequireWorkspace(), ct)).FirstOrDefault(p => p.Slug == slug) is { } profile
            ? new SandboxPlan(profile.Slug, profile.RegistrationHash)
            {
                Isolation = profile.Isolation,
                Limits = JsonSerializer.SerializeToElement(profile.Limits, PlanJson.Options),
                AllowedDestinations = profile.AllowedDestinations,
            }
            : null;

    private async Task<IReadOnlyList<SandboxProfileView>> ReadProfilesAsync(WorkspaceId ws, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(ws, ct);
        await using var read = tx.Command("""
            SELECT id, slug, isolation, limits, allowed_destinations, idle_limit_seconds, registration_hash FROM prism_studio.sandbox_profiles WHERE workspace_id = @w ORDER BY slug
            """);
        read.Parameters.AddWithValue("w", ws.Value);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var profiles = new List<SandboxProfileView>();
        while (await reader.ReadAsync(ct))
        {
            profiles.Add(new SandboxProfileView(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                JsonSerializer.Deserialize<SandboxLimits>(reader.GetString(3), PlanJson.Options) ?? new SandboxLimits(), reader.GetFieldValue<string[]>(4), reader.GetInt32(5),
                reader.GetString(6)));
        }

        return profiles;
    }

    // The live versions that pin each profile, by the profile's slug: the version an app runs, or a design's live version, as
    // solution/design@number; the same versions that refuse a deletion.
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> UsersAsync(WorkspaceId ws, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(ws, ct);
        await using var read = tx.Command("""
            SELECT p.slug, s.slug, d.slug, v.number FROM prism_studio.design_versions v
              JOIN prism_studio.designs d ON d.id = v.design_id AND d.deleted_at IS NULL
              JOIN prism_studio.solutions s ON s.id = d.solution_id
              JOIN prism_studio.sandbox_profiles p ON p.workspace_id = v.workspace_id AND v.pins -> 'sandboxes' ? p.slug
             WHERE v.workspace_id = @w
               AND (d.live_version = v.number OR EXISTS (SELECT 1 FROM prism_studio.apps a WHERE a.design_id = v.design_id AND a.live_version = v.number))
             ORDER BY p.slug, s.slug, d.slug, v.number
            """);
        read.Parameters.AddWithValue("w", ws.Value);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var users = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct))
        {
            if (!users.TryGetValue(reader.GetString(0), out var versions))
            {
                users[reader.GetString(0)] = versions = [];
            }

            versions.Add(string.Create(CultureInfo.InvariantCulture, $"{reader.GetString(1)}/{reader.GetString(2)}@{reader.GetInt32(3)}"));
        }

        return users.ToDictionary(u => u.Key, u => (IReadOnlyList<string>)u.Value, StringComparer.Ordinal);
    }

    private IAgentPlane Agents() => agents.FirstOrDefault()
        ?? throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnsupported, "Sandboxes are tried where the runtime is in process; this host has no agent plane."));

    private static SandboxProfileView WithPolicy(SandboxProfileView profile, EffectivePolicy policy) =>
        Outside(profile, policy) is { Count: > 0 } outside ? profile with { WithinPolicy = false, OutsideRules = outside } : profile;

    private async Task AuditAsync(string slug, string? hash, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, "studio.catalogue.changed", "sandbox_profile", slug, "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string> { ["after"] = hash ?? "deleted" },
        }, ct);
    }

    private Error? Admin() => !workspace.Holds(Permission.ManageCatalogue)
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner manages sandbox profiles.")
        : null;

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };

    [GeneratedRegex("^[a-z][a-z0-9-]{0,62}$")]
    private static partial Regex Slug();

    [GeneratedRegex(@"^[A-Za-z0-9.-]+:\d{1,5}$")]
    private static partial Regex Destination();
}

/// <summary>The routes of sandbox profiles (L09, section 3.8).</summary>
public sealed class SandboxEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var sandboxes = endpoints.MapWorkspaceGroup("sandboxes", "Catalogue");
        sandboxes.MapGet("/", async (SandboxProfileService service, CancellationToken ct) => (await service.ListAsync(ct)).ToHttpResult())
            .WithName("ListSandboxProfiles").WithSummary("The workspace's sandbox profiles, each with whether the policy in force still allows it and the live versions that pin it.")
            .Produces<IReadOnlyList<SandboxProfileView>>();
        sandboxes.MapPut("/{slug}", async (SandboxProfileService service, string slug, [FromBody] SandboxProfileBody? body, CancellationToken ct) => (await service.PutAsync(slug, body, ct)).ToHttpResult())
            .WithName("PutSandboxProfile").WithSummary("Saves a sandbox profile, which must be within the workspace's policy.")
            .Produces<SandboxProfileView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        sandboxes.MapDelete("/{slug}", async (SandboxProfileService service, string slug, CancellationToken ct) =>
                await service.DeleteAsync(slug, ct) is { IsSuccess: false } failed ? failed.Error!.ToProblem() : Results.NoContent())
            .WithName("DeleteSandboxProfile").WithSummary("Deletes a sandbox profile that no live version pins.").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        sandboxes.MapPost("/{slug}:probe", async (SandboxProfileService service, string slug, CancellationToken ct) => (await service.ProbeAsync(slug, ct)).ToHttpResult())
            .WithName("ProbeSandboxProfile").WithSummary("The isolation the provider gives, against the profile's.")
            .Produces<SandboxProbeResult>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status501NotImplemented);
        sandboxes.MapPost("/{slug}:run", async (SandboxProfileService service, string slug, [FromBody] SandboxRunBody? body, CancellationToken ct) => (await service.RunAsync(slug, body, ct)).ToHttpResult())
            .WithName("RunInSandboxProfile").WithSummary("Runs code once in a sandbox of the profile.")
            .Produces<SandboxRunResult>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status501NotImplemented);
    }
}
