using System.Globalization;
using System.Text.Json;
using Prism.Studio.Canvas;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Design.Designs;

/// <summary>A version of a design, as the version panel lists it (L09, section 2.3).</summary>
/// <param name="Id">The version.</param>
/// <param name="Number">Its number.</param>
/// <param name="DocumentHash">The hash of the document it was built from.</param>
/// <param name="PublishedAt">When.</param>
/// <param name="PublishedBy">By whom.</param>
public sealed record DesignVersionView(Guid Id, int Number, string DocumentHash, DateTimeOffset PublishedAt, PersonView PublishedBy)
{
    /// <summary>What it brings.</summary>
    public string? Notes { get; init; }

    /// <summary>The document, when one version is read.</summary>
    public JsonElement? Document { get; init; }
}

/// <summary>A restore: the hash of the draft the builder looked at.</summary>
public sealed record RestoreBody
{
    /// <summary>The draft's hash.</summary>
    public string? DraftHash { get; init; }
}

/// <summary>What changed between two documents of a design, node by node and edge by edge.</summary>
/// <param name="Nodes">Each node added, removed or changed.</param>
/// <param name="Edges">Each edge added or removed.</param>
public sealed record VersionDiffView(IReadOnlyList<DiffItem> Nodes, IReadOnlyList<DiffItem> Edges);

/// <summary>A release of a solution, as its list shows it (L09, section 2.3): the designs it published together, each with the version it gave.</summary>
/// <param name="Id">The release.</param>
/// <param name="Number">Its number in the solution, from 1.</param>
/// <param name="PublishedAt">When.</param>
/// <param name="PublishedBy">By whom.</param>
/// <param name="Publications">Each design it published, by slug, with the version it gave that design.</param>
public sealed record SolutionReleaseView(Guid Id, int Number, DateTimeOffset PublishedAt, PersonView PublishedBy, IReadOnlyList<ReleasedVersionView> Publications)
{
    /// <summary>What it brings.</summary>
    public string? Notes { get; init; }
}

/// <summary>A design a release published, and the version it gave it.</summary>
/// <param name="Design">The design's slug.</param>
/// <param name="Version">The version's number.</param>
public sealed record ReleasedVersionView(string Design, int Version);

/// <summary>The versions of a design (T6.5): listed newest first, read with their document, compared with another version or the draft, and restored
/// as the draft, through the draft's own compare-and-set.</summary>
public sealed class VersionService(StudioDataSource source, IWorkspaceContext context, SolutionService solutions, DraftService drafts)
{
    /// <summary>The versions, newest first, a page at a time; the cursor is the number to continue below.</summary>
    public async Task<Result<Page<DesignVersionView>>> ListAsync(string solution, string design, string? cursor, int limit, CancellationToken ct)
    {
        var found = await solutions.FindDesignAsync(solution, design, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var below = int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue;
        var rows = await ReadAsync(found.Value.Id, number: null, below, limit + 1, withDocument: false, ct);
        var names = await solutions.NamesAsync([.. rows.Select(r => r.By)], ct);
        var page = rows.Take(limit).Select(r => View(r, names)).ToList();
        return new Page<DesignVersionView>(page, rows.Count > limit ? page[^1].Number.ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <summary>The releases of a solution (T13.4), newest first, a page at a time; the cursor is the number to continue below. Whoever may read the
    /// solution reads its releases.</summary>
    public async Task<Result<Page<SolutionReleaseView>>> ReleasesAsync(string solution, string? cursor, int limit, CancellationToken ct)
    {
        var found = await solutions.FindSolutionAsync(solution, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var below = int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue;
        var releases = new List<(Guid Id, int Number, string? Notes, Guid By, DateTimeOffset At)>();
        var publications = new Dictionary<Guid, List<ReleasedVersionView>>();
        await using (var tx = await source.BeginForAsync(context.RequirePrincipal().Workspace, ct))
        {
            await using (var read = tx.Command("""
                SELECT id, number, notes, published_by, published_at FROM prism_studio.releases
                 WHERE solution_id = @solution AND number < @below ORDER BY number DESC LIMIT @limit
                """))
            {
                read.Parameters.AddWithValue("solution", found.Value!.Id);
                read.Parameters.AddWithValue("below", below);
                read.Parameters.AddWithValue("limit", limit + 1);
                await using var reader = await read.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    releases.Add((reader.GetGuid(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetGuid(3), reader.GetFieldValue<DateTimeOffset>(4)));
                }
            }

            // The versions of the page's releases, each with its design's slug; a design deleted since keeps its place in the releases it was in.
            await using (var read = tx.Command("""
                SELECT v.release_id, d.slug, v.number FROM prism_studio.design_versions v JOIN prism_studio.designs d ON d.id = v.design_id
                 WHERE v.release_id = ANY(@releases) ORDER BY d.slug
                """))
            {
                read.Parameters.AddWithValue("releases", releases.Take(limit).Select(r => r.Id).ToArray());
                await using var reader = await read.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var release = reader.GetGuid(0);
                    if (!publications.TryGetValue(release, out var list))
                    {
                        publications[release] = list = [];
                    }

                    list.Add(new ReleasedVersionView(reader.GetString(1), reader.GetInt32(2)));
                }
            }
        }

        var names = await solutions.NamesAsync([.. releases.Select(r => r.By)], ct);
        var page = releases.Take(limit).Select(r => new SolutionReleaseView(r.Id, r.Number, r.At, SolutionService.Person(r.By, names),
            publications.TryGetValue(r.Id, out var list) ? list : [])
        { Notes = r.Notes }).ToList();
        return new Page<SolutionReleaseView>(page, releases.Count > limit ? page[^1].Number.ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <summary>A version, with its document.</summary>
    public async Task<Result<DesignVersionView>> GetAsync(string solution, string design, int number, CancellationToken ct)
    {
        var found = await solutions.FindDesignAsync(solution, design, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var rows = await ReadAsync(found.Value.Id, number, int.MaxValue, 1, withDocument: true, ct);
        if (rows.Count == 0)
        {
            return NoSuchVersion();
        }

        return View(rows[0], await solutions.NamesAsync([rows[0].By], ct));
    }

    /// <summary>The difference from a version to another (a number) or to the draft (<c>draft</c>).</summary>
    public async Task<Result<VersionDiffView>> DiffAsync(string solution, string design, int number, string? against, CancellationToken ct)
    {
        var from = await GetAsync(solution, design, number, ct);
        if (!from.IsSuccess)
        {
            return from.Error!;
        }

        JsonElement to;
        if (against is null or "draft")
        {
            var draft = await drafts.GetAsync(solution, design, ct);
            if (!draft.IsSuccess)
            {
                return draft.Error!;
            }

            to = draft.Value!.Document;
        }
        else if (int.TryParse(against, NumberStyles.None, CultureInfo.InvariantCulture, out var other))
        {
            var version = await GetAsync(solution, design, other, ct);
            if (!version.IsSuccess)
            {
                return version.Error!;
            }

            to = version.Value!.Document!.Value;
        }
        else
        {
            return new Error("studio.validation", "against is a version's number or draft.", ErrorKind.Validation) { Fields = [new FieldError("against", "invalid", "a number or draft")] };
        }

        var difference = CanvasDiff.Between(CanvasReader.Read(from.Value!.Document!.Value.GetRawText()).Document!, CanvasReader.Read(to.GetRawText()).Document!);
        return new VersionDiffView(difference.Nodes, difference.Edges);
    }

    /// <summary>Makes a version's document the draft, against the draft's hash the builder looked at.</summary>
    public async Task<SaveOutcome> RestoreAsync(string solution, string design, int number, RestoreBody? body, CancellationToken ct)
    {
        var version = await GetAsync(solution, design, number, ct);
        if (!version.IsSuccess)
        {
            return new SaveOutcome(version.Error!);
        }

        return await drafts.SaveAsync(solution, design, new DraftBody { BaseHash = body?.DraftHash, Document = version.Value!.Document }, ct);
    }

    private static Error NoSuchVersion() => StudioErrors.Create(StudioErrors.NotFound, "The design has no such version.");

    private static DesignVersionView View(Row row, IReadOnlyDictionary<Guid, string> names) =>
        new(row.Id, row.Number, row.Hash, row.At, SolutionService.Person(row.By, names)) { Notes = row.Notes, Document = row.Document };

    private async Task<List<Row>> ReadAsync(Guid design, int? number, int below, int limit, bool withDocument, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(context.RequirePrincipal().Workspace, ct);
        await using var read = tx.Command($"""
            SELECT id, number, document_hash, published_at, published_by, notes{(withDocument ? ", document" : string.Empty)}
              FROM prism_studio.design_versions WHERE design_id = @design AND (@number IS NULL OR number = @number) AND number < @below
             ORDER BY number DESC LIMIT @limit
            """);
        read.Parameters.AddWithValue("design", design);
        read.Parameters.AddWithValue("number", (object?)number ?? DBNull.Value);
        read.Parameters["number"].NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer;
        read.Parameters.AddWithValue("below", below);
        read.Parameters.AddWithValue("limit", limit);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var rows = new List<Row>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new Row(reader.GetGuid(0), reader.GetInt32(1), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3), reader.GetGuid(4),
                reader.IsDBNull(5) ? null : reader.GetString(5), withDocument ? JsonElement.Parse(reader.GetString(6)) : null));
        }

        return rows;
    }

    private sealed record Row(Guid Id, int Number, string Hash, DateTimeOffset At, Guid By, string? Notes, JsonElement? Document);
}
