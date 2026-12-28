using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Design.Designs;

/// <summary>The drafts of designs as the publication reads them (T6.5): a design found against a permission, its draft as 2.0, and a document
/// validated at the publish or test stage against the policy in force.</summary>
public sealed class DesignDrafts(SolutionService solutions, DraftService drafts, StudioDataSource source, IWorkspaceContext context, IPolicyReader policies)
    : IDesignDrafts
{
    /// <inheritdoc />
    public async ValueTask<Result<DesignHandle>> FindAsync(string solution, string design, Permission permission, CancellationToken ct)
    {
        var found = await solutions.FindDesignAsync(solution, design, permission, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var row = found.Value;
        return new DesignHandle(row.Id, row.SolutionSlug, row.Slug, CanvasSchema.Name(row.Kind), row.Latest) { Actor = People.IdOf(context.RequirePrincipal()), SolutionId = row.Solution };
    }

    /// <inheritdoc />
    public async ValueTask<DraftSnapshot?> ReadDraftAsync(DesignHandle design, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(design);
        await using var tx = await source.BeginForAsync(context.RequirePrincipal().Workspace, ct);
        return await DraftService.ReadAsync(tx, design.Id, forUpdate: false, ct) is { } draft
            ? new DraftSnapshot(draft.Document.ToJsonString(), draft.UpgradedHash ?? draft.Hash, draft.Revision)
            : null;
    }

    /// <inheritdoc />
    public async ValueTask<DesignValidation> ValidateAsync(DesignHandle design, string document, bool forTest, CancellationToken ct, IReadOnlySet<string>? release = null)
    {
        ArgumentNullException.ThrowIfNull(design);
        var found = await solutions.FindDesignAsync(design.Solution, design.Slug, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            throw new InvalidOperationException($"The design '{design.Slug}' was found a moment ago and is gone.");
        }

        var json = JsonNode.Parse(document)!;
        var validation = await drafts.ContextAsync(found.Value, ct, forTest ? PublicationStage.Test : PublicationStage.Publish, document: json);
        if (release is { Count: > 0 })
        {
            validation = validation with { Solution = (validation.Solution ?? new SolutionIndex()) with { Release = release } };
        }

        var report = ValidationTelemetry.Validate(json, validation, forTest ? "test" : "publish");
        return new DesignValidation(report.Findings, (await policies.GetEffectiveAsync(ct)).Version);
    }
}

/// <summary>A version's entry, as the app runner reads it for an app's live version (T6.5).</summary>
public sealed class DesignVersionEntries(StudioDataSource source) : IDesignVersions
{
    /// <inheritdoc />
    public async ValueTask<DesignVersionEntry?> EntryAsync(WorkspaceId workspace, Guid design, int number, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT id, artefacts -> 0 FROM prism_studio.design_versions WHERE design_id = @design AND number = @number");
        read.Parameters.AddWithValue("design", design);
        read.Parameters.AddWithValue("number", number);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || reader.IsDBNull(1))
        {
            return null;
        }

        var entry = JsonSerializer.Deserialize<ArtefactRef>(reader.GetString(1), PlanJson.Options)!;
        return new DesignVersionEntry(reader.GetGuid(0), entry);
    }
}
