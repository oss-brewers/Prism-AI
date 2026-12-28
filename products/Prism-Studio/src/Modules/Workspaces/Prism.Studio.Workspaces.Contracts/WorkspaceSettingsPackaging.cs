using System.Text.Json;

namespace Prism.Studio.Workspaces;

/// <summary>A workspace's settings as its package holds them (T12.1): its policy and its retention, read and written through their own services,
/// so that a write is checked against the target deployment's bounds as an administrator's change would be.</summary>
public interface IWorkspaceSettingsPackaging
{
    /// <summary>The settings of the workspace of the request: <c>{ "policy": …, "retention": … }</c>.</summary>
    ValueTask<Result<JsonElement>> ExportAsync(CancellationToken ct);

    /// <summary>Writes settings into the workspace of the request.</summary>
    ValueTask<Result<bool>> ImportAsync(JsonElement settings, CancellationToken ct);
}
