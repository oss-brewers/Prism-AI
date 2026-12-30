using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Canvas;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Catalogue.Context;

/// <summary>A context binding as the API shows it (design 08, section 2.3): its state in the client's words, <c>reachable</c>, <c>unreachable</c>,
/// <c>unsupported</c> or <c>unknown</c> before its first check. The credential is a secret's name, never a value.</summary>
public sealed record ContextBindingView(string Id, string Name, string Mode, string State)
{
    /// <summary>The address of Prism-RAG, for a binding over HTTP.</summary>
    public string? Url { get; init; }

    /// <summary>The name of the secret that holds the binding's credential.</summary>
    public string? CredentialSecret { get; init; }

    /// <summary>The API version Prism-RAG reported at the last check.</summary>
    public string? Version { get; init; }

    /// <summary>What the last check said, when it found a fault.</summary>
    public string? Message { get; init; }

    /// <summary>When it was last checked.</summary>
    public DateTimeOffset? CheckedAt { get; init; }
}

/// <summary>The body of <c>POST /context-bindings</c>.</summary>
public sealed record ContextBindingBody
{
    /// <summary>The binding's slug: a lower-case letter, then lower-case letters, digits and hyphens, at most 63 characters.</summary>
    public string? Id { get; init; }

    /// <summary>Its name for people.</summary>
    public string? Name { get; init; }

    /// <summary><c>http</c> or <c>inprocess</c>.</summary>
    public string? Mode { get; init; }

    /// <summary>The address of Prism-RAG, for <c>http</c>: one of the operator's list.</summary>
    public string? Url { get; init; }

    /// <summary>The name of a secret of the workspace that holds the binding's credential, for <c>http</c>: a key Prism-RAG shares with Studio.</summary>
    public string? CredentialSecret { get; init; }
}

/// <summary>The body of <c>PATCH /context-bindings/{binding}</c>: what is sent changes, what is left out stays. A binding's slug and mode do not
/// change.</summary>
public sealed record ContextBindingPatchBody
{
    /// <summary>Its name for people.</summary>
    public string? Name { get; init; }

    /// <summary>The address of Prism-RAG, for a binding over HTTP: one of the operator's list.</summary>
    public string? Url { get; init; }

    /// <summary>The name of a secret of the workspace that holds the binding's credential, for a binding over HTTP; an empty text takes the
    /// credential away, so that the binding's token is signed by Studio's own keys again.</summary>
    public string? CredentialSecret { get; init; }
}

/// <summary>What a check of a binding found (<c>POST /context-bindings/{binding}:check</c>).</summary>
public sealed record ContextBindingCheckView(bool Ok, string State)
{
    /// <summary>The API version Prism-RAG reported.</summary>
    public string? Version { get; init; }

    /// <summary>What is wrong, when it is not ok.</summary>
    public string? Message { get; init; }
}

/// <summary>A workspace's context bindings (T10.1; L02, section 5): listed by its members, made, changed and removed by an administrator within the
/// operator's list of addresses and the workspace's policy, and checked against Prism-RAG's health and API version. A binding that a context layer's
/// draft names, or that a version in use was published through, is not removed (<c>studio.catalogue.in_use</c>, naming them). Without the context
/// plane every route answers <c>studio.context.not_installed</c>.</summary>
public sealed partial class ContextBindingService(PostgreSqlContextBindings store, IServiceProvider services, IConfiguration configuration, IPolicyReader policies,
    IStudioAuditor audit, IWorkspaceContext workspace, IProjectionNotifier projection, TimeProvider time)
{
    /// <summary>The context plane of the deployment: the null one when it has no Prism-RAG.</summary>
    public IContextPlane Plane => services.GetService<IContextPlane>() ?? NullContextPlane.Instance;

    /// <summary>One binding of a workspace, or null.</summary>
    public ValueTask<ContextBinding?> FindAsync(WorkspaceId workspaceId, string slug, CancellationToken ct) => store.FindAsync(workspaceId, slug, ct);

    /// <summary>The workspace's bindings.</summary>
    public async Task<Result<Page<ContextBindingView>>> ListAsync(CancellationToken ct)
    {
        if (NotInstalled() is { } absent)
        {
            return absent;
        }

        if (!workspace.HoldsOnOwn(Permission.Read))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member of the workspace sees its context bindings.");
        }

        var bindings = await store.ListWithDetailAsync(workspace.RequireWorkspace(), ct);
        return new Page<ContextBindingView>([.. bindings.Select(b => View(b.Binding, b.Detail))]);
    }

    /// <summary>Makes a binding, and asks the saga to make the workspace's tenant in its Prism-RAG.</summary>
    public async Task<Result<ContextBindingView>> CreateAsync(ContextBindingBody? body, CancellationToken ct)
    {
        if (NotInstalled() is { } absent)
        {
            return absent;
        }

        if (!workspace.Holds(Permission.ManageCatalogue))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner makes context bindings.");
        }

        if (body?.Id is not { } slug || !Slug().IsMatch(slug))
        {
            return Invalid("id", "A binding's id is a lower-case letter, then lower-case letters, digits and hyphens, at most 63 characters.");
        }

        if (body.Name is not { Length: > 0 and <= 100 } name)
        {
            return Invalid("name", "A binding has a name of 1 to 100 characters.");
        }

        ContextBinding binding;
        switch (body.Mode)
        {
            case "inprocess":
                if (body.Url is not null || body.CredentialSecret is not null)
                {
                    return Invalid("mode", "An in-process binding has no address and no credential.");
                }

                binding = new ContextBinding(slug, name, ContextBindingMode.InProcess);
                break;
            case "http":
                if (Address(body.Url, out var url) is { } badAddress)
                {
                    return badAddress;
                }

                if (body.CredentialSecret is { } secret && !Slug().IsMatch(secret))
                {
                    return Invalid("credentialSecret", "A credential is named by a secret of the workspace, not given as a value.");
                }

                binding = new ContextBinding(slug, name, ContextBindingMode.Http) { Endpoint = url, CredentialSecret = body.CredentialSecret };
                break;
            default:
                return Invalid("mode", "A binding's mode is http or inprocess.");
        }

        if (await OutsidePolicyAsync(slug, ct) is { } outside)
        {
            return outside;
        }

        var principal = workspace.RequirePrincipal();
        if (!await store.AddAsync(principal.Workspace, binding, principal.Subject, ct))
        {
            return StudioErrors.Create(StudioErrors.CatalogueInUse, $"The workspace has a context binding '{slug}' already.");
        }

        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, "studio.catalogue.changed", "context_binding", slug, "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string> { ["before"] = "none", ["after"] = HashOf(binding) },
        }, ct);

        // The workspace's tenant in that Prism-RAG, with its limits, is the provisioning target context:<slug>, which the store added.
        await projection.ChangedAsync(principal.Workspace, [PostgreSqlContextBindings.TargetOf(slug)], ct);
        return View((await store.ListWithDetailAsync(principal.Workspace, ct)).Single(b => b.Binding.Slug == slug));
    }

    /// <summary>Changes a binding's name, its address or its credential, as making one checks them: the address on the operator's list, the credential a
    /// secret's name, and, where the address or the credential changes, the workspace's policy. A new address or credential forgets what the last
    /// check found and asks the saga to make the workspace's tenant there.</summary>
    public async Task<Result<ContextBindingView>> UpdateAsync(string slug, ContextBindingPatchBody? body, CancellationToken ct)
    {
        if (NotInstalled() is { } absent)
        {
            return absent;
        }

        if (!workspace.Holds(Permission.ManageCatalogue))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner changes context bindings.");
        }

        if (body is null || (body.Name is null && body.Url is null && body.CredentialSecret is null))
        {
            return Invalid("name", "Send a name, url or credentialSecret.");
        }

        if (body.Name is { Length: 0 or > 100 })
        {
            return Invalid("name", "A binding has a name of 1 to 100 characters.");
        }

        var principal = workspace.RequirePrincipal();
        if (await store.FindAsync(principal.Workspace, slug, ct) is not { } existing)
        {
            return StudioErrors.Create(StudioErrors.NotFound, $"The workspace has no context binding '{slug}'.");
        }

        var changed = existing with { Name = body.Name ?? existing.Name };
        if (existing.Mode == ContextBindingMode.InProcess)
        {
            if (body.Url is not null || body.CredentialSecret is { Length: > 0 })
            {
                return Invalid(body.Url is not null ? "url" : "credentialSecret", "An in-process binding has no address and no credential.");
            }
        }
        else
        {
            if (body.Url is not null)
            {
                if (Address(body.Url, out var url) is { } badAddress)
                {
                    return badAddress;
                }

                changed = changed with { Endpoint = url };
            }

            if (body.CredentialSecret is { } secret)
            {
                if (secret.Length > 0 && !Slug().IsMatch(secret))
                {
                    return Invalid("credentialSecret", "A credential is named by a secret of the workspace, not given as a value.");
                }

                changed = changed with { CredentialSecret = secret.Length == 0 ? null : secret };
            }
        }

        var before = HashOf(existing);
        var after = HashOf(changed);
        var reaches = before != after;
        if (reaches && await OutsidePolicyAsync(slug, ct) is { } outside)
        {
            return outside;
        }

        if (!await store.UpdateAsync(principal.Workspace, changed, reaches, ct))
        {
            return StudioErrors.Create(StudioErrors.NotFound, $"The workspace has no context binding '{slug}'.");
        }

        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, "studio.catalogue.changed", "context_binding", slug, "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string> { ["before"] = before, ["after"] = after, ["renamed"] = changed.Name != existing.Name ? "true" : "false" },
        }, ct);

        if (reaches)
        {
            await projection.ChangedAsync(principal.Workspace, [PostgreSqlContextBindings.TargetOf(slug)], ct);
        }

        return View((await store.ListWithDetailAsync(principal.Workspace, ct)).Single(b => b.Binding.Slug == slug));
    }

    /// <summary>Removes a binding: refused while a context layer's draft names it, or a version published through it is live, run by an app or pinned
    /// by a live version (<c>studio.catalogue.in_use</c>, with the drafts, the versions and the apps). The workspace's tenant in that Prism-RAG and
    /// what it holds stay: only the deletion of the workspace erases them.</summary>
    public async Task<Result<bool>> DeleteAsync(string slug, CancellationToken ct)
    {
        if (NotInstalled() is { } absent)
        {
            return absent;
        }

        if (!workspace.Holds(Permission.ManageCatalogue))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner removes context bindings.");
        }

        var principal = workspace.RequirePrincipal();
        if (await store.FindAsync(principal.Workspace, slug, ct) is not { } existing)
        {
            return StudioErrors.Create(StudioErrors.NotFound, $"The workspace has no context binding '{slug}'.");
        }

        var (removed, inUse) = await store.RemoveAsync(principal.Workspace, slug, ct);
        if (inUse)
        {
            var (drafts, versions, apps) = await store.UsersAsync(principal.Workspace, slug, ct);
            return InUse(slug, drafts, versions, apps);
        }

        if (!removed)
        {
            return StudioErrors.Create(StudioErrors.NotFound, $"The workspace has no context binding '{slug}'.");
        }

        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, "studio.catalogue.changed", "context_binding", slug, "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string> { ["before"] = HashOf(existing), ["after"] = "deleted" },
        }, ct);
        return true;
    }

    /// <summary>Checks a binding against Prism-RAG's health and API version, and records what it found.</summary>
    public async Task<Result<ContextBindingCheckView>> CheckAsync(string slug, CancellationToken ct)
    {
        if (NotInstalled() is { } absent)
        {
            return absent;
        }

        if (!workspace.HoldsOnOwn(Permission.Read))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member of the workspace checks its context bindings.");
        }

        var principal = workspace.RequirePrincipal();
        if (await store.FindAsync(principal.Workspace, slug, ct) is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, $"The workspace has no context binding '{slug}'.");
        }

        var health = await Plane.CheckBindingAsync(principal, slug, ct);
        var state = !health.Supported ? ContextBindingState.Unsupported : !health.Reachable ? ContextBindingState.Unreachable : ContextBindingState.Ready;
        await store.RecordCheckAsync(principal.Workspace, slug, state, health.Version, health.Detail, ct);
        return new ContextBindingCheckView(state == ContextBindingState.Ready, StateName(state)) { Version = health.Version, Message = health.Detail };
    }

    /// <summary>The client's word for a state.</summary>
    public static string StateName(ContextBindingState state) => state switch
    {
        ContextBindingState.Ready => "reachable",
        ContextBindingState.Unreachable => "unreachable",
        ContextBindingState.Unsupported => "unsupported",
        _ => "unknown",
    };

    /// <summary>The registration hash of a binding: what decides where and how it reaches Prism-RAG.</summary>
    public static string HashOf(ContextBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        return Canonical.Hash(new JsonObject
        {
            ["mode"] = PostgreSqlContextBindings.ModeName(binding.Mode),
            ["url"] = binding.Endpoint?.ToString(),
            ["credentialSecret"] = binding.CredentialSecret,
        });
    }

    private static ContextBindingView View((ContextBinding Binding, string? Detail) row) => View(row.Binding, row.Detail);

    private static ContextBindingView View(ContextBinding binding, string? detail) =>
        new(binding.Slug, binding.Name, PostgreSqlContextBindings.ModeName(binding.Mode), StateName(binding.State))
        {
            Url = binding.Endpoint?.ToString(),
            CredentialSecret = binding.CredentialSecret,
            Version = binding.ApiVersion,
            Message = binding.State is ContextBindingState.Ready or ContextBindingState.Unchecked ? null : detail,
            CheckedAt = binding.CheckedAt,
        };

    // The refusal of a removal, naming what uses the binding: the details carry each list that is not empty, comma-separated, as tools' and MCP
    // servers' carry their versions.
    private static Error InUse(string slug, IReadOnlyList<string> drafts, IReadOnlyList<string> versions, IReadOnlyList<string> apps)
    {
        var parts = new List<string>();
        var details = new Dictionary<string, string> { ["binding"] = slug };
        void Add(string key, string words, IReadOnlyList<string> items)
        {
            if (items.Count > 0)
            {
                parts.Add($"{words} {string.Join(", ", items)}");
                details[key] = string.Join(",", items);
            }
        }

        Add("drafts", "the drafts of", drafts);
        Add("versions", "the versions", versions);
        Add("apps", "the apps", apps);
        var message = parts.Count == 0 ? $"The context binding '{slug}' is in use." : $"The context binding '{slug}' is in use: {string.Join("; ", parts)}.";
        return StudioErrors.Create(StudioErrors.CatalogueInUse, message) with { Details = details };
    }

    // An address as a binding over HTTP may name it: well formed, and on the operator's list.
    private Error? Address(string? address, out Uri url)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out url!) || !EndpointAllowList.IsWellFormed(url))
        {
            return Invalid("url", "A binding over HTTP has an absolute http or https address, with no user, query or fragment.");
        }

        if (!EndpointAllowList.IsAllowed(url, configuration.GetSection(EndpointAllowList.ContextKey).Get<string[]>()))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "The address is not on the operator's list of Prism-RAG addresses.") with
            {
                Fields = [new FieldError("url", "not_allowed", "The address is not on the operator's list of Prism-RAG addresses.")],
            };
        }

        return null;
    }

    private async Task<Error?> OutsidePolicyAsync(string slug, CancellationToken ct)
    {
        var policy = await policies.GetEffectiveAsync(ct);
        return policy.ContextAllowed && Patterns.Allows(policy.AllowedBindings, slug)
            ? null
            : StudioErrors.Create(StudioErrors.CatalogueOutsidePolicy, policy.ContextAllowed
                ? $"The workspace's policy does not allow the binding '{slug}' (context.allowedBindings)."
                : "The workspace's policy does not allow context layers (context.allowed is false).");
    }

    private Error? NotInstalled() => Plane.IsAvailable
        ? null
        : StudioErrors.Create(StudioErrors.ContextNotInstalled, "This deployment has no context layer: Prism-RAG is not installed.");

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };

    [GeneratedRegex("^[a-z][a-z0-9-]{0,62}$")]
    private static partial Regex Slug();
}
