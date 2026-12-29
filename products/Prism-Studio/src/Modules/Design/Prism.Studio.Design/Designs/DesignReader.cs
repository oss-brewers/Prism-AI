using System.Text.Json;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Design.Designs;

/// <summary>The designs of a solution as the resolver reads them (T6.4; L04, section 8): a design at <c>designs.latest_version</c>, with the artefacts
/// its version stored and, for an agent's entry, the entry's plan.</summary>
public sealed class DesignReader(SolutionService solutions, StudioDataSource source, IWorkspaceContext context) : IDesignReader
{
    /// <inheritdoc />
    public async ValueTask<Lookup<DesignVersionInfo>> LatestAsync(string solution, string design, CancellationToken ct)
    {
        var (state, row) = await solutions.LookupDesignAsync(solution, design, ct);
        if (state != LookupState.Found)
        {
            return new Lookup<DesignVersionInfo>(state, null);
        }

        if (row!.Latest is not { } number)
        {
            return Lookup.Unpublished<DesignVersionInfo>();
        }

        await using var tx = await source.BeginForAsync(context.RequirePrincipal().Workspace, ct);
        await using var read = tx.Command("""
            SELECT v.artefacts, a.content
              FROM prism_studio.design_versions v
              LEFT JOIN prism_studio.published_artefacts a
                ON a.workspace_id = v.workspace_id AND a.kind = 'agent' AND a.name = v.artefacts -> 0 ->> 'name' AND a.version = v.artefacts -> 0 ->> 'version'
                   AND v.artefacts -> 0 ->> 'kind' = 'agent'
             WHERE v.design_id = @id AND v.number = @number
            """);
        read.Parameters.AddWithValue("id", row.Id);
        read.Parameters.AddWithValue("number", number);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return Lookup.Unpublished<DesignVersionInfo>();
        }

        // A context layer's version holds its templates' identities and pins, not artefacts (T10.4).
        var artefacts = row.Kind == CanvasKind.Context ? [] : JsonSerializer.Deserialize<List<ArtefactRef>>(reader.GetString(0), PlanJson.Options) ?? [];
        return Lookup.Found(new DesignVersionInfo(row.Slug, CanvasSchema.Name(row.Kind), number)
        {
            Artefacts = artefacts,
            EntryAgentPlan = reader.IsDBNull(1) ? null : (byte[])reader.GetValue(1),
            Description = row.Description,
        });
    }

    /// <inheritdoc />
    public async ValueTask<Lookup<ContextLayerVersion>> ContextLayerAsync(string solution, string design, bool orLatest, CancellationToken ct)
    {
        var (state, row) = await solutions.LookupDesignAsync(solution, design, ct);
        if (state != LookupState.Found)
        {
            return new Lookup<ContextLayerVersion>(state, null);
        }

        if (row!.Kind != CanvasKind.Context)
        {
            return Lookup.Missing<ContextLayerVersion>();
        }

        if ((row.Live ?? (orLatest ? row.Latest : null)) is not { } number)
        {
            return Lookup.Unpublished<ContextLayerVersion>();
        }

        await using var tx = await source.BeginForAsync(context.RequirePrincipal().Workspace, ct);
        await using var read = tx.Command("SELECT artefacts FROM prism_studio.design_versions WHERE design_id = @id AND number = @number");
        read.Parameters.AddWithValue("id", row.Id);
        read.Parameters.AddWithValue("number", number);
        return await read.ExecuteScalarAsync(ct) is string artefacts
            ? Lookup.Found(new ContextLayerVersion(row.Slug, number, artefacts))
            : Lookup.Unpublished<ContextLayerVersion>();
    }
}
