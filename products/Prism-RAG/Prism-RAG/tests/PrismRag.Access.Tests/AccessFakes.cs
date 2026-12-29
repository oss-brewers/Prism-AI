using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using PrismRag.Abstractions.Access;
using PrismRag.Access.Application;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access.Tests;

/// <summary>The callers and stores the authoriser's tests make it decide for.</summary>
internal static class AccessFakes
{
    public static ClaimsPrincipal Token(string user, TenantId tenant, WorkspaceRole? role, params Guid[] groups) =>
        new(new ClaimsIdentity(
            [
                new Claim(PrismRagClaimTypes.Subject, user.ToString()),
                new Claim(PrismRagClaimTypes.Credential, CredentialKinds.Token),
                new Claim(PrismRagClaimTypes.Workspace, tenant.ToString()),
                .. role is { } held ? [new Claim(PrismRagClaimTypes.WorkspaceRole, held.ToWireName())] : Array.Empty<Claim>(),
                .. groups.Select(group => new Claim(PrismRagClaimTypes.Group, group.ToString())),
            ],
            "test"));

    public static ClaimsPrincipal Key(string user, TenantId tenant, WorkspaceRole role, string[] scopes, string[]? resources = null) =>
        new(new ClaimsIdentity(
            [
                new Claim(PrismRagClaimTypes.Subject, user.ToString()),
                new Claim(PrismRagClaimTypes.Credential, CredentialKinds.ApiKey),
                new Claim(PrismRagClaimTypes.Workspace, tenant.ToString()),
                new Claim(PrismRagClaimTypes.WorkspaceRole, role.ToWireName()),
                .. scopes.Select(scope => new Claim(PrismRagClaimTypes.Scope, scope)),
                .. (resources ?? []).Select(resource => new Claim(PrismRagClaimTypes.ResourceScope, resource)),
            ],
            "test"));

    internal sealed record Item(string OwnerSubject, SharingScope SharingScope) : IShareable;

    internal sealed class Context(TenantId? current, string? user, WorkspaceRole? role, IReadOnlyList<string>? groups = null) : IWorkspaceContext, IKnowledgeContext
    {
        public TenantId? Current => current;

        public string? User => user;

        public WorkspaceRole? Role => role;

        public bool IsSystem => false;

        public KnowledgePrincipal? Principal => current is { } tenant && user is { } subject ? new(tenant, subject, PrincipalKind.User) { Groups = groups ?? [] } : null;
    }

    internal sealed class Accessor(ClaimsPrincipal? principal) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = principal is null ? null : new DefaultHttpContext { User = principal };
    }

    /// <summary>Grants held in memory, to users and to groups.</summary>
    internal sealed class Grants : IGrantLookup
    {
        private readonly List<(string Kind, string Principal, ResourceKey Resource, WorkspaceRole Role)> _grants = [];

        public Grants To(string user, ResourceKey resource, WorkspaceRole role)
        {
            _grants.Add((GrantPrincipalKinds.User, user, resource, role));
            return this;
        }

        public Grants ToGroup(Guid group, ResourceKey resource, WorkspaceRole role)
        {
            _grants.Add((GrantPrincipalKinds.Group, group.ToString(), resource, role));
            return this;
        }

        public Task<WorkspaceRole?> RoleOnAsync(string user, IReadOnlyCollection<string> groups, TenantId workspace, ResourceKey resource, CancellationToken cancellationToken)
        {
            var roles = Held(user, groups).Where(grant => grant.Resource == resource).Select(grant => (WorkspaceRole?)grant.Role).ToList();
            return Task.FromResult(roles.Count == 0 ? null : roles.Max());
        }

        public Task<IReadOnlyCollection<string>> GrantedIdsAsync(string user, IReadOnlyCollection<string> groups, TenantId workspace, string kind, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<string>>([.. Held(user, groups).Where(grant => grant.Resource.Kind == kind).Select(grant => grant.Resource.Id).Distinct()]);

        private IEnumerable<(string Kind, string Principal, ResourceKey Resource, WorkspaceRole Role)> Held(string user, IReadOnlyCollection<string> groups) =>
            _grants.Where(grant => (grant.Kind == GrantPrincipalKinds.User && grant.Principal == user) || (grant.Kind == GrantPrincipalKinds.Group && groups.Contains(grant.Principal)));
    }
}
