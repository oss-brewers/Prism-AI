using System.Text.Json;
using Prism.Studio.Workspaces.Policy;
using Prism.Studio.Workspaces.Retention;

namespace Prism.Studio.Workspaces;

/// <summary>The policy and the retention of a workspace, for its package (T12.1).</summary>
public sealed class WorkspaceSettingsPackaging(PolicyService policies, RetentionService retention) : IWorkspaceSettingsPackaging
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    /// <inheritdoc />
    public async ValueTask<Result<JsonElement>> ExportAsync(CancellationToken ct)
    {
        var policy = await policies.GetAsync(ct);
        if (!policy.IsSuccess)
        {
            return policy.Error;
        }

        var kept = await retention.GetAsync(ct);
        if (!kept.IsSuccess)
        {
            return kept.Error;
        }

        return JsonSerializer.SerializeToElement(new { policy = policy.Value.Policy, retention = kept.Value }, Web);
    }

    /// <inheritdoc />
    public async ValueTask<Result<bool>> ImportAsync(JsonElement settings, CancellationToken ct)
    {
        if (settings.ValueKind != JsonValueKind.Object)
        {
            return true;
        }

        if (settings.TryGetProperty("policy", out var policy) && policy.ValueKind == JsonValueKind.Object)
        {
            var current = await policies.GetAsync(ct);
            var saved = await policies.PutAsync(policy.Deserialize<WorkspacePolicy>(Web), current.IsSuccess ? current.Value.Version : null, ct);
            if (!saved.IsSuccess)
            {
                return saved.Error;
            }
        }

        if (settings.TryGetProperty("retention", out var days) && days.ValueKind == JsonValueKind.Object)
        {
            var saved = await retention.SetAsync(days.Deserialize<RetentionView>(Web), ct);
            if (!saved.IsSuccess)
            {
                return saved.Error;
            }
        }

        return true;
    }
}
