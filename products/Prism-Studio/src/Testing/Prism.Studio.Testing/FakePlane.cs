using System.Text.Json;

using Prism.Studio.Planes;

namespace Prism.Studio.Testing;

/// <summary>What the fakes share: the permissions each member demands, as the components demand them, a failure a test can inject, and the
/// health a test can set.</summary>
public abstract class FakePlane
{
    private protected readonly Lock Gate = new();

    /// <summary>The component the fake stands for.</summary>
    public abstract string Component { get; }

    /// <summary>Whether the plane is there.</summary>
    public virtual bool IsAvailable => true;

    /// <summary>The health <see cref="CheckAsync"/> answers; reachable and supported by default.</summary>
    public PlaneHealth Health { get; set; } = new(Reachable: true, Version: "fake", Supported: true);

    /// <summary>A failure every member throws while it is set, such as a <see cref="PlaneException"/> of <c>studio.plane.unavailable</c>.</summary>
    public Exception? Failure { get; set; }

    /// <summary>Whether members demand the components' permissions of the principal, as the real components do. On by default.</summary>
    public bool EnforcePermissions { get; set; } = true;

    /// <summary>Called as a member that demands a permission is entered, with the permission: a benchmark's mark of the moment Studio calls the
    /// component.</summary>
    public Action<string>? Called { get; set; }

    /// <inheritdoc cref="IPlane.CheckAsync" />
    public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) => ValueTask.FromResult(Health);

    private protected void Enter(Principal by, string? permission)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (permission is not null)
        {
            Called?.Invoke(permission);
        }

        if (Failure is { } failure)
        {
            throw failure;
        }

        if (EnforcePermissions && permission is not null && !by.Permissions.Contains(permission))
        {
            throw new PlaneException(StudioErrors.Create(StudioErrors.AuthComponentRefused, $"The {Component} component refused a call that Studio's role map allowed.") with
            {
                Details = new Dictionary<string, string> { ["component"] = Component, ["permission"] = permission },
            });
        }
    }

    private protected void Enter()
    {
        if (Failure is { } failure)
        {
            throw failure;
        }
    }

    private protected static PlaneException NotFound(string what) => new(StudioErrors.Create(StudioErrors.NotFound, $"There is no such {what}."));

    private protected static PlaneConflictException Conflict(string component) =>
        new(StudioErrors.Create(StudioErrors.PlaneVersionConflict, $"The settings of {component} changed since they were read."));

    private protected static PlaneException Refusal(string code, string message, ErrorKind kind) => new(new Error(code, message, kind));

    private protected static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Plans.PlanJson.Options);
}
