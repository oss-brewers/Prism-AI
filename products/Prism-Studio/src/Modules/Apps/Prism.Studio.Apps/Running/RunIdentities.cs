using System.Text.Json;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Running;

/// <summary>Who a run acts for when its knowledge reads a context layer (T10.5; L07, section 8), from the run's link: the person who started it, as a
/// reader with their directory groups, whose grants Prism-RAG applies; or the app it runs in for a visitor, a key, a schedule or a channel, with the app's permissions and its
/// <c>app_principal_scope</c>, the datasets of the context layers its design uses. A delegate's or a flow's child run acts for its parent's.</summary>
public sealed class RunIdentities(IRunLinkStore links, IAppStore apps, StudioDataSource source) : IRunIdentities
{
    /// <summary>A person's permission in Prism-RAG at run time: the least that reading needs, so that Prism-RAG's grants and the datasets' sharing
    /// decide what they read.</summary>
    public static readonly IReadOnlyList<string> Reader = ["rag.knowledge.read"];

    // How far up a tree of child runs the run that Studio started is looked for.
    private const int Depth = 8;

    /// <inheritdoc />
    public async ValueTask<RunIdentity?> FindAsync(WorkspaceId workspace, RunId run, CancellationToken ct)
    {
        var current = run;
        for (var level = 0; level < Depth; level++)
        {
            if (await links.GetAsync(workspace, current, ct) is { } link)
            {
                return await IdentityAsync(workspace, link, ct);
            }

            if (await ParentAsync(workspace, current, ct) is not { } parent)
            {
                return null;
            }

            current = parent;
        }

        return null;
    }

    private async ValueTask<RunIdentity?> IdentityAsync(WorkspaceId workspace, RunLink link, CancellationToken ct)
    {
        switch (link.StartedByKind)
        {
            case "user":
                // The person with their directory groups, as a request of theirs carries them, so that a Prism-RAG grant to a group applies too.
                return new RunIdentity(new Principal(workspace, link.StartedBy, PrincipalKind.User).WithPermissions(Reader)
                    with
                { Groups = await GroupsAsync(workspace, link.StartedBy, ct) });
            case "app" when (link.App ?? AppOf(link.StartedBy)) is { } id && await apps.GetAsync(workspace, id, ct) is { } app:
                return new RunIdentity(new Principal(workspace, $"app:{app.Id}", PrincipalKind.App).WithPermissions(PermissionMap.ForApp(PermissionMap.Rag)))
                {
                    Datasets = await ScopeAsync(workspace, app.Id, ct),
                };
            default:
                return null;
        }
    }

    // The names of the person's directory groups (L06, section 2.1); none for a subject that names no person.
    private async ValueTask<IReadOnlyList<string>> GroupsAsync(WorkspaceId workspace, string subject, CancellationToken ct)
    {
        if (!subject.StartsWith("user:", StringComparison.Ordinal) || !Guid.TryParse(subject.AsSpan(5), out var person))
        {
            return [];
        }

        var names = new List<string>();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using (var read = tx.Command("""
            SELECT g.display_name FROM prism_studio.group_members gm JOIN prism_studio.groups g ON g.id = gm.group_id
             WHERE gm.user_id = @u ORDER BY g.display_name
            """))
        {
            read.Parameters.AddWithValue("u", person);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                names.Add(reader.GetString(0));
            }
        }

        await tx.CommitAsync(ct);
        return names;
    }

    private static Guid? AppOf(string subject) =>
        subject.StartsWith("app:", StringComparison.Ordinal) && Guid.TryParse(subject.AsSpan(4), out var id) ? id : null;

    // The datasets an app's principal may read, as its last publication wrote them; none before one did.
    private async ValueTask<IReadOnlyList<string>> ScopeAsync(WorkspaceId workspace, Guid app, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT app_principal_scope FROM prism_studio.apps WHERE id = @id");
        read.Parameters.AddWithValue("id", app);
        var scope = await read.ExecuteScalarAsync(ct) as string;
        await tx.CommitAsync(ct);
        return AppScope.Datasets(scope);
    }

    private async ValueTask<RunId?> ParentAsync(WorkspaceId workspace, RunId child, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT run_id FROM prism_studio.run_children WHERE workspace_id = @w AND child_run_id = @c LIMIT 1");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("c", child.Value);
        var parent = await read.ExecuteScalarAsync(ct) as string;
        await tx.CommitAsync(ct);
        return parent is { Length: > 0 } ? new RunId(parent) : null;
    }
}

/// <summary>The form of <c>apps.app_principal_scope</c> (L02, section 6): <c>{ "datasets": [ … ] }</c>, the datasets of the context layers the app's
/// design uses, by Prism-RAG's identifiers.</summary>
public static class AppScope
{
    /// <summary>The datasets of a scope; none for an empty or unreadable one.</summary>
    public static IReadOnlyList<string> Datasets(string? scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(scope);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("datasets", out var datasets) && datasets.ValueKind == JsonValueKind.Array
                ? [.. datasets.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.String).Select(d => d.GetString()!)]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The scope of datasets, as the column holds it.</summary>
    public static string Of(IEnumerable<string> datasets) =>
        JsonSerializer.Serialize(new { datasets = datasets.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() });
}
