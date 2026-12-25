using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using NpgsqlTypes;
using Prism.Studio.Canvas;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Guardrails;

/// <summary>A guardrail of the runtime's registry, as a builder chooses one (L05, section 8).</summary>
/// <param name="Id">The guardrail, such as <c>pii.mask</c>.</param>
/// <param name="Stages">The stages it guards.</param>
/// <param name="SettingsSchema">The JSON Schema of its settings.</param>
public sealed record GuardrailTypeView(string Id, IReadOnlyList<string> Stages, JsonElement SettingsSchema);

/// <summary>A guardrail choice of a workspace (L02, section 5).</summary>
public sealed record GuardrailChoiceView(Guid Id, string Slug, string Guardrail, string Stage, JsonElement Settings, string OnFinding, IReadOnlyList<string> EscalateTo,
    bool Required, string RegistrationHash);

/// <summary>The body of <c>PUT /guardrails/{slug}</c>.</summary>
public sealed record GuardrailChoiceBody
{
    /// <summary>The guardrail of the registry.</summary>
    public string? Guardrail { get; init; }

    /// <summary><c>input</c>, <c>toolCall</c> or <c>output</c>.</summary>
    public string? Stage { get; init; }

    /// <summary>The settings, by the guardrail's schema.</summary>
    public JsonElement? Settings { get; init; }

    /// <summary><c>block</c>, <c>change</c> or <c>escalate</c>.</summary>
    public string? OnFinding { get; init; }

    /// <summary>Who an escalation goes to.</summary>
    public IReadOnlyList<string>? EscalateTo { get; init; }

    /// <summary>Whether every agent of the workspace has it, which only an administrator sets.</summary>
    public bool Required { get; init; }
}

/// <summary>A workspace's guardrail choices (T8.5): a guardrail of the registry with a stage, settings its factory's schema accepts, what a finding
/// does and whether every agent must have it. A required choice reaches every agent through the compiler (T6.1). A builder makes a choice; only an
/// administrator or the owner makes one required (until permissions arrive, T4.3, by role).</summary>
public sealed partial class GuardrailChoiceService(StudioDataSource source, IEnumerable<IGuardrailFactory> factories, IWorkspaceContext workspace, IStudioAuditor audit, TimeProvider time)
{
    private static readonly string[] Findings = ["block", "change", "escalate"];

    /// <summary>The guardrails of the registry, extensions included.</summary>
    public IReadOnlyList<GuardrailTypeView> Types() => [.. factories.OrderBy(f => f.Id, StringComparer.Ordinal).Select(f => new GuardrailTypeView(f.Id, [.. f.Stages], f.SettingsSchema))];

    /// <summary>The choices.</summary>
    public async Task<Result<IReadOnlyList<GuardrailChoiceView>>> ListAsync(CancellationToken ct) =>
        Member() is { } refused ? refused : Result.Success(await ReadAsync(workspace.RequireWorkspace(), ct));

    /// <summary>Saves a choice: the guardrail must be in the registry, the stage one it guards, and the settings within its schema.</summary>
    public async Task<Result<GuardrailChoiceView>> PutAsync(string slug, GuardrailChoiceBody? body, CancellationToken ct)
    {
        if (Builder() is { } refused)
        {
            return refused;
        }

        if (body?.Required == true && workspace.Role is not (WorkspaceRole.Admin or WorkspaceRole.Owner))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner requires a guardrail of every agent.");
        }

        if (!Slug().IsMatch(slug))
        {
            return Invalid("slug", "A slug is lower-case letters, digits and hyphens, starting with a letter.");
        }

        if (factories.FirstOrDefault(f => f.Id == body?.Guardrail) is not { } factory)
        {
            return Invalid("guardrail", $"'{body?.Guardrail}' is not a guardrail of the registry: {string.Join(", ", factories.Select(f => f.Id).Order(StringComparer.Ordinal))}.");
        }

        if (body!.Stage is not { } stage || !factory.Stages.Contains(stage))
        {
            return Invalid("stage", $"The guardrail {factory.Id} guards {string.Join(", ", factory.Stages)}.");
        }

        var settings = body.Settings is { ValueKind: JsonValueKind.Object } given ? given.Clone() : PlanJson.EmptyObject;
        if (PlanSchema.Validate(factory.SettingsSchema, settings) is { Count: > 0 } errors)
        {
            return new Error("studio.validation", "The settings are outside the guardrail's schema.", ErrorKind.Validation)
            {
                Fields = [.. errors.Select(e => new FieldError("settings" + e.Path, "schema", e.Message))],
            };
        }

        var onFinding = body.OnFinding ?? "block";
        if (!Findings.Contains(onFinding))
        {
            return Invalid("onFinding", "A finding is block, change or escalate.");
        }

        var choice = new GuardrailChoiceView(Guid.CreateVersion7(time.GetUtcNow()), slug, factory.Id, stage, settings, onFinding, body.EscalateTo ?? [], body.Required, string.Empty);
        choice = choice with { RegistrationHash = HashOf(choice) };
        var principal = workspace.RequirePrincipal();
        var now = time.GetUtcNow();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var upsert = tx.Command("""
                INSERT INTO prism_studio.guardrail_choices (id, workspace_id, slug, guardrail, stage, settings, on_finding, escalate_to, required, registration_hash, created_by, created_at, updated_at)
                VALUES (@id, @w, @slug, @guardrail, @stage, @settings, @finding, @escalate, @required, @hash, @by, @now, @now)
                ON CONFLICT (workspace_id, slug) DO UPDATE SET guardrail = EXCLUDED.guardrail, stage = EXCLUDED.stage, settings = EXCLUDED.settings,
                       on_finding = EXCLUDED.on_finding, escalate_to = EXCLUDED.escalate_to, required = EXCLUDED.required, registration_hash = EXCLUDED.registration_hash,
                       updated_at = EXCLUDED.updated_at
                """);
            upsert.Parameters.AddWithValue("id", choice.Id);
            upsert.Parameters.AddWithValue("w", principal.Workspace.Value);
            upsert.Parameters.AddWithValue("slug", slug);
            upsert.Parameters.AddWithValue("guardrail", factory.Id);
            upsert.Parameters.AddWithValue("stage", stage);
            upsert.Parameters.Add(new Npgsql.NpgsqlParameter("settings", NpgsqlDbType.Jsonb) { Value = settings.GetRawText() });
            upsert.Parameters.AddWithValue("finding", onFinding);
            upsert.Parameters.AddWithValue("escalate", choice.EscalateTo.ToArray());
            upsert.Parameters.AddWithValue("required", choice.Required);
            upsert.Parameters.AddWithValue("hash", choice.RegistrationHash);
            upsert.Parameters.AddWithValue("by", principal.Subject);
            upsert.Parameters.AddWithValue("now", now);
            await upsert.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, "studio.catalogue.changed", "guardrail", slug, "success", now)
        {
            Details = new Dictionary<string, string> { ["after"] = choice.RegistrationHash, ["required"] = choice.Required ? "true" : "false" },
        }, ct);
        return (await ReadAsync(principal.Workspace, ct)).Single(c => c.Slug == slug);
    }

    /// <summary>The choices every agent must have, for the compiler (T6.1).</summary>
    public async Task<IReadOnlyList<GuardrailChoiceView>> RequiredAsync(WorkspaceId ws, CancellationToken ct) => [.. (await ReadAsync(ws, ct)).Where(c => c.Required)];

    /// <summary>The registration hash: the canonical form of what decides how the guardrail behaves.</summary>
    public static string HashOf(GuardrailChoiceView choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        return Canonical.Hash(new JsonObject
        {
            ["guardrail"] = choice.Guardrail,
            ["stage"] = choice.Stage,
            ["settings"] = JsonNode.Parse(choice.Settings.GetRawText()),
            ["onFinding"] = choice.OnFinding,
            ["escalateTo"] = new JsonArray([.. choice.EscalateTo.Select(e => (JsonNode)e)]),
        });
    }

    private async Task<IReadOnlyList<GuardrailChoiceView>> ReadAsync(WorkspaceId ws, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(ws, ct);
        await using var read = tx.Command("""
            SELECT id, slug, guardrail, stage, settings, on_finding, escalate_to, required, registration_hash FROM prism_studio.guardrail_choices WHERE workspace_id = @w ORDER BY slug
            """);
        read.Parameters.AddWithValue("w", ws.Value);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var choices = new List<GuardrailChoiceView>();
        while (await reader.ReadAsync(ct))
        {
            choices.Add(new GuardrailChoiceView(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), JsonElement.Parse(reader.GetString(4)),
                reader.GetString(5), reader.GetFieldValue<string[]>(6), reader.GetBoolean(7), reader.GetString(8)));
        }

        return choices;
    }

    private Error? Member() => workspace.Principal is null || workspace.IsKey || workspace.IsEmbed
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member reads the workspace's guardrails.")
        : null;

    private Error? Builder() => Member() ?? (workspace.Role is not { } role || !role.IsAtLeast(WorkspaceRole.Builder)
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only a builder, an administrator or the owner chooses guardrails.")
        : null);

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };

    [GeneratedRegex("^[a-z][a-z0-9-]{0,62}$")]
    private static partial Regex Slug();
}

/// <summary>The routes of guardrails (L09, section 3.8).</summary>
public sealed class GuardrailEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var guardrails = endpoints.MapWorkspaceGroup("guardrails", "Catalogue");
        guardrails.MapGet("/types", (GuardrailChoiceService service) => Results.Ok(service.Types()))
            .WithName("ListGuardrailTypes").WithSummary("The guardrails of the registry, extensions included, with their stages and settings' schemas.")
            .Produces<IReadOnlyList<GuardrailTypeView>>();
        guardrails.MapGet("/", async (GuardrailChoiceService service, CancellationToken ct) => (await service.ListAsync(ct)).ToHttpResult())
            .WithName("ListGuardrailChoices").WithSummary("The workspace's guardrail choices.").Produces<IReadOnlyList<GuardrailChoiceView>>();
        guardrails.MapPut("/{slug}", async (GuardrailChoiceService service, string slug, [FromBody] GuardrailChoiceBody? body, CancellationToken ct) => (await service.PutAsync(slug, body, ct)).ToHttpResult())
            .WithName("PutGuardrailChoice").WithSummary("Saves a guardrail choice.")
            .Produces<GuardrailChoiceView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
    }
}
