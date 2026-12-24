using Prism.Agents.Tenancy;

namespace Prism.Agents.Memory;

/// <summary>Removes what a component holds for a user or a tenant, wherever it holds it (design 07, section 5; MEM-6, TEN-8). Every memory
/// provider is one, so that deleting a user's memory reaches what it stored; the host registers each with <c>AddUserDataEraser</c>.</summary>
public interface IUserDataEraser
{
    /// <summary>Removes what is held for a user of a tenant.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="user">The user.</param>
    /// <param name="ct">Cancels the erasure.</param>
    /// <returns>A task that completes when nothing of the user is held.</returns>
    ValueTask EraseAsync(TenantId tenant, UserId user, CancellationToken ct);

    /// <summary>Removes what is held for a tenant, when the tenant itself is deleted (TEN-8).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the erasure.</param>
    /// <returns>A task that completes when nothing of the tenant is held.</returns>
    ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct);
}
