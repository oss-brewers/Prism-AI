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
    public ValueTask<Error?> CheckAsync(JsonElement settings, CancellationToken ct)
    {
        if (settings.ValueKind != JsonValueKind.Object)
        {
            return ValueTask.FromResult<Error?>(null);
        }

        try
        {
            if (settings.TryGetProperty("policy", out var policy) && policy.ValueKind == JsonValueKind.Object && policies.Check(policy.Deserialize<WorkspacePolicy>(Web)) is { } refused)
            {
                return ValueTask.FromResult<Error?>(refused with { Message = $"The package's policy would be refused: {refused.Message}" });
            }

            if (settings.TryGetProperty("retention", out var days) && days.ValueKind == JsonValueKind.Object && retention.Check(days.Deserialize<RetentionView>(Web)) is { } kept)
            {
                return ValueTask.FromResult<Error?>(kept with { Message = $"The package's retention would be refused: {kept.Message}" });
            }
        }
        catch (JsonException exception)
        {
            return ValueTask.FromResult<Error?>(new Error("studio.validation", $"The package's settings cannot be read: {exception.Message}", ErrorKind.Validation)
            {
                Fields = [new FieldError("settings", "invalid", "The package's settings are not a policy and a retention this Studio reads.")],
            });
        }

        return ValueTask.FromResult<Error?>(null);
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
                // The policy before it is in force already: the refusal says so.
                return settings.TryGetProperty("policy", out var written) && written.ValueKind == JsonValueKind.Object
                    ? saved.Error with { Details = new Dictionary<string, string>(saved.Error.Details) { ["applied"] = "policy" } }
                    : saved.Error;
            }
        }

        return true;
    }
}
