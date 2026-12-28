using System.Diagnostics.CodeAnalysis;

namespace PrismRag.Platform.Contracts;

/// <summary>The states of a tenant (L02, section 8).</summary>
public static class TenantStates
{
    /// <summary>It works.</summary>
    public const string Active = "active";

    /// <summary>Its credentials are refused until an operator lifts the suspension.</summary>
    public const string Suspended = "suspended";

    /// <summary>Its data is being erased; its credentials are refused with 410 and its queued jobs are dropped.</summary>
    public const string Erasing = "erasing";

    /// <summary>Whether a state is one an operator may set.</summary>
    public static bool IsSettable(string? state) => state is Active or Suspended;
}

/// <summary>A tenant as an operator sees it.</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="DisplayName">Its name, if an operator gave one.</param>
/// <param name="State">Its state.</param>
/// <param name="UpdatedAt">When an operator last changed it; none for a tenant the deployment keeps nothing of.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record TenantResponse(string Tenant, string? DisplayName, string State, DateTimeOffset? UpdatedAt)
{
    /// <summary>The tenant's own domains: a source item shared with one of them is open to every reader of its dataset (C6.3).</summary>
    public IReadOnlyList<string> OwnDomains { get; init; } = [];
}

/// <summary>A change of a tenant: its name, its state, or both.</summary>
/// <param name="DisplayName">Its name; unchanged when not given.</param>
/// <param name="State"><c>active</c> or <c>suspended</c>; unchanged when not given.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record UpdateTenantRequest(string? DisplayName = null, string? State = null)
{
    /// <summary>The tenant's own domains, such as <c>example.org</c>, replacing those it had; unchanged when not given.</summary>
    public IReadOnlyList<string>? OwnDomains { get; init; }
}

/// <summary>The stable codes of the tenants' errors.</summary>
public static class TenantErrorCodes
{
    /// <summary>The route names no tenant.</summary>
    public const string Invalid = "tenant.invalid";

    /// <summary>The state is not one an operator may set.</summary>
    public const string InvalidState = "tenant.invalid_state";

    /// <summary>The tenant is being erased; nothing of it changes until the erasure ends.</summary>
    public const string Erasing = "tenant.erasing";

    /// <summary>An operator asked to erase the tenant of their own credential, which would erase the erasure's operation with it.</summary>
    public const string EraseOwnTenant = "tenant.erase_own";

    /// <summary>Something of the tenant remained after its erasure; the operation's result lists it.</summary>
    public const string EraseIncomplete = "tenant.erase_incomplete";
}
