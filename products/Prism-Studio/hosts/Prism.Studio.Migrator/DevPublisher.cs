using System.Text.Json.Nodes;
using Npgsql;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Migrator;

/// <summary><c>prism-studio dev publish-plan</c> (T3.1): validates a hand-written agent plan, writes it to the store as an artefact of the workspace
/// and makes it the live entry of an API app, for tests and the first milestone, before designs and the compiler exist (T5, T6).</summary>
public static class DevPublisher
{
    /// <summary>What was published.</summary>
    public sealed record Published(App App, ArtefactRef Artefact, bool NewApp);

    /// <summary>Publishes a plan file.</summary>
    /// <exception cref="PlanFormatException">The file is not a valid agent plan.</exception>
    public static async Task<Published> PublishPlanAsync(string connection, WorkspaceId workspace, string file, string? appSlug, TimeProvider time, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        ArgumentNullException.ThrowIfNull(time);
        var plan = AgentPlanReader.Read(await File.ReadAllBytesAsync(file, ct));
        var content = AgentPlanWriter.Write(plan);
        var artefact = new PublishedArtefact(workspace, new ArtefactRef(ArtefactKind.Agent, plan.Name, AgentPlanVersion.Of(workspace, plan)))
        {
            Schema = AgentPlan.Schema,
            Content = content,
            ContentHash = Canonical.Hash(JsonNode.Parse(content)),
        };

        await using var data = NpgsqlDataSource.Create(connection);
        var source = new StudioDataSource(data);
        await EnsureWorkspaceAsync(source, workspace, time, ct);
        await new PostgreSqlArtifactWriter(source, time).AddAsync(artefact, ct);

        var apps = new PostgreSqlAppStore(source);
        var slug = appSlug ?? SlugOf(plan.Name);
        var entry = new AppEntry(ArtefactKind.Agent, artefact.Ref.Name, artefact.Ref.Version);
        if (await apps.FindBySlugAsync(workspace, slug, ct) is { } existing)
        {
            existing.PublishEntry(entry, time.GetUtcNow());
            await apps.UpdateAsync(existing, ct);
            return new Published(existing, artefact.Ref, NewApp: false);
        }

        var created = App.Create(Guid.CreateVersion7(time.GetUtcNow()), workspace, Guid.CreateVersion7(time.GetUtcNow()), Guid.CreateVersion7(time.GetUtcNow()),
            DesignKind.Agent, slug, plan.Name, AppKind.Api, Guid.Empty, time.GetUtcNow());
        if (created.IsFailure)
        {
            throw new InvalidOperationException(created.Error!.Message);
        }

        var app = created.Value;
        app.SetAccess(AppAccess.Key, time.GetUtcNow());
        app.PublishEntry(entry, time.GetUtcNow());
        await apps.AddAsync(app, ct);
        return new Published(app, artefact.Ref, NewApp: true);
    }

    // The workspace's row, active, when it has none: the workspaces of the Workspaces module arrive with T4.2.
    private static async Task EnsureWorkspaceAsync(StudioDataSource source, WorkspaceId workspace, TimeProvider time, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES (@w, @w, 'active', @by, @at, @at)
            ON CONFLICT (id) DO NOTHING
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("by", Guid.Empty);
        command.Parameters.AddWithValue("at", time.GetUtcNow());
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>The app's slug from an artefact name: its hyphens kept single, at most 40 characters.</summary>
    public static string SlugOf(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var slug = string.Join('-', name.Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length <= 40 ? slug : slug[..40].TrimEnd('-');
    }
}
