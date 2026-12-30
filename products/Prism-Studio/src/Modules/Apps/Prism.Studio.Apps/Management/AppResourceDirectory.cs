using Prism.Studio.Apps.Domain;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Management;

/// <summary>The module's resources as a grant names them (L08, sections 3.1 and 3.2): an app by its identifier or its slug, as
/// <see cref="AppResources.Of(App)"/> builds it, with its owner, its sharing and its solution as its parent.</summary>
internal sealed class AppResourceDirectory(StudioDataSource source) : IResourceDirectory
{
    /// <inheritdoc />
    public IReadOnlyCollection<string> Kinds { get; } = [ResourceKinds.App];

    /// <inheritdoc />
    public async ValueTask<ResourceRef?> FindAsync(WorkspaceId workspace, string kind, string id, CancellationToken ct) =>
        kind == ResourceKinds.App && await AppRecords.FindAsync(source, workspace, id, ct) is { } record ? AppResources.Of(record.App) : null;
}
