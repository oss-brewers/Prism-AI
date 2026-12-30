using Npgsql;
using Prism.Studio.Canvas;
using Prism.Studio.Kernel;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Design.Designs;

/// <summary>The Design module's part of the search of a workspace (L10, section 8): solutions and designs whose slug, name or description holds
/// the text, each under the check of its list route (<see cref="SolutionService"/>): a solution the caller may read, and a design the caller
/// may read in a solution the caller may read, by role, ownership, sharing and grants (L08, section 3.1). The rows are read under the
/// workspace's row-level security.</summary>
public sealed class DesignSearchSource(StudioDataSource source, IWorkspaceContext context, IPermissionService permissions) : IWorkspaceSearchSource
{
    // The most rows of one kind that are read and checked: the search answers the first of them the caller may read.
    private const int Candidates = 500;

    /// <inheritdoc />
    public IReadOnlyList<string> Kinds { get; } = [SearchKinds.Solution, SearchKinds.Design];

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SearchHit>> FindAsync(WorkspaceSearch search, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (context.Principal is not { Kind: PrincipalKind.User } principal || search.Terms.Count == 0)
        {
            return [];
        }

        // Every word of the text is in the object for it to match at all, so the first word narrows what is read; the rest is ranked in memory.
        var term = search.Terms[0];
        var solutions = new List<SolutionRow>();
        var designs = new List<DesignRow>();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            if (search.Wants(SearchKinds.Solution))
            {
                await using var read = tx.Command($"""
                    SELECT s.id, s.slug, s.name, s.description, s.owner_user_id, s.sharing_scope, s.updated_at, s.updated_by
                      FROM prism_studio.solutions s
                     WHERE s.workspace_id = prism_studio.current_workspace() AND s.deleted_at IS NULL
                       AND (strpos(lower(s.slug), @term) > 0 OR strpos(lower(s.name), @term) > 0 OR strpos(lower(coalesce(s.description, '')), @term) > 0)
                     ORDER BY s.slug LIMIT {Candidates}
                    """);
                read.Parameters.AddWithValue("term", term);
                await using var reader = await read.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    solutions.Add(Solution(reader, 0));
                }
            }

            if (search.Wants(SearchKinds.Design))
            {
                await using var read = tx.Command($"""
                    SELECT s.id, s.slug, s.name, s.description, s.owner_user_id, s.sharing_scope, s.updated_at, s.updated_by,
                           d.id, d.kind, d.slug, d.name, d.description, d.latest_version, d.live_version, d.owner_user_id, d.sharing_scope, d.updated_at, d.updated_by
                      FROM prism_studio.designs d JOIN prism_studio.solutions s ON s.id = d.solution_id AND s.deleted_at IS NULL
                     WHERE d.workspace_id = prism_studio.current_workspace() AND d.deleted_at IS NULL
                       AND (strpos(lower(d.slug), @term) > 0 OR strpos(lower(d.name), @term) > 0 OR strpos(lower(coalesce(d.description, '')), @term) > 0)
                     ORDER BY d.slug, s.slug LIMIT {Candidates}
                    """);
                read.Parameters.AddWithValue("term", term);
                await using var reader = await read.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var solution = Solution(reader, 0);
                    if (Prism.Studio.Design.Designs.Kinds.Parse(reader.GetString(9)) is { } kind)
                    {
                        designs.Add(new DesignRow(reader.GetGuid(8), solution.Id, solution.Slug, kind, reader.GetString(10), reader.GetString(11),
                            reader.IsDBNull(12) ? null : reader.GetString(12), reader.IsDBNull(13) ? null : reader.GetInt32(13), reader.IsDBNull(14) ? null : reader.GetInt32(14),
                            reader.GetGuid(15), Sharing(reader.GetString(16)), reader.GetFieldValue<DateTimeOffset>(17), reader.GetGuid(18), 0, solution));
                    }
                }
            }
        }

        var hits = new List<SearchHit>();
        var taken = 0;
        foreach (var row in solutions)
        {
            if (taken >= search.Limit)
            {
                break;
            }

            if (search.Rank(row.Name, row.Slug, row.Description) is not null && await permissions.CheckAsync(principal, Permission.Read, SolutionService.ResourceOf(row), ct))
            {
                hits.Add(new SearchHit(SearchKinds.Solution, row.Id.ToString("D"), row.Name) { Slug = row.Slug, Description = row.Description, UpdatedAt = row.UpdatedAt });
                taken++;
            }
        }

        // A design is listed in its solution: the caller reads the solution, and then the design.
        var readable = new Dictionary<Guid, bool>();
        taken = 0;
        foreach (var row in designs)
        {
            if (taken >= search.Limit)
            {
                break;
            }

            if (search.Rank(row.Name, row.Slug, row.Description) is null)
            {
                continue;
            }

            if (!readable.TryGetValue(row.Solution, out var open))
            {
                readable[row.Solution] = open = await permissions.CheckAsync(principal, Permission.Read, SolutionService.ResourceOf(row.SolutionRow), ct);
            }

            if (open && await permissions.CheckAsync(principal, Permission.Read, SolutionService.ResourceOf(row), ct))
            {
                hits.Add(new SearchHit(SearchKinds.Design, row.Id.ToString("D"), row.Name)
                {
                    Slug = row.Slug,
                    Description = row.Description,
                    Type = CanvasSchema.Name(row.Kind),
                    Solution = new SearchReference { Id = row.SolutionRow.Id.ToString("D"), Slug = row.SolutionRow.Slug, Name = row.SolutionRow.Name },
                    UpdatedAt = row.UpdatedAt,
                });
                taken++;
            }
        }

        return hits;
    }

    private static SolutionRow Solution(NpgsqlDataReader reader, int at) =>
        new(reader.GetGuid(at), reader.GetString(at + 1), reader.GetString(at + 2), reader.IsDBNull(at + 3) ? null : reader.GetString(at + 3), reader.GetGuid(at + 4),
            Sharing(reader.GetString(at + 5)), reader.GetFieldValue<DateTimeOffset>(at + 6), reader.GetGuid(at + 7));

    private static SharingScope Sharing(string text) => text == "workspace" ? SharingScope.Workspace : SharingScope.Private;
}
