using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces.Lifecycle;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Workspaces.Members;

/// <summary>A new workspace: its address, which is its identifier, and its name.</summary>
public sealed record NewWorkspace(string? Slug, string? Name);

/// <summary>A change of the workspace's name.</summary>
public sealed record WorkspaceRename(string? Name, string? Description);

/// <summary>A change of a member's role.</summary>
public sealed record MemberChange(string? Role);

/// <summary>Invitations to send.</summary>
public sealed record NewInvitations(IReadOnlyList<string>? Emails, string? Role);

/// <summary>An invitation's token, to accept it.</summary>
public sealed record InvitationAcceptance(string? Token);

/// <summary>Why an operator suspends a workspace.</summary>
public sealed record Suspension
{
    /// <summary>The reason, which the operation keeps.</summary>
    public string? Reason { get; init; }
}

/// <summary>A workspace as the deployment's operator reads it.</summary>
public sealed record AdminWorkspaceView(string Slug, string Name, WorkspaceState State, IReadOnlyList<string> Owners, int Members)
{
    /// <summary>What it used this month, from Prism Gateway's ledger (T11.3); null when the gateway did not say.</summary>
    public AdminWorkspaceUsage? Usage { get; init; }
}

/// <summary>A workspace's model usage since the start of the month (T11.3): an unknown cost is null and never zero, and the calls without a price
/// are counted.</summary>
/// <param name="Since">The month's first day.</param>
/// <param name="Currency">The currency of the costs.</param>
public sealed record AdminWorkspaceUsage(DateOnly Since, string Currency)
{
    /// <summary>The cost, when every call had a price.</summary>
    public string? Cost { get; init; }

    /// <summary>The cost of the calls that had a price.</summary>
    public string? PricedCost { get; init; }

    /// <summary>Calls.</summary>
    public long Calls { get; init; }

    /// <summary>Input and output tokens.</summary>
    public long Tokens { get; init; }

    /// <summary>Calls without a price.</summary>
    public long UnpricedCalls { get; init; }
}

/// <summary>The routes of workspaces, their members and invitations, and the operator's routes over every workspace (L09, section 3.1; T4.2).</summary>
public sealed class WorkspaceEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var mine = endpoints.MapApiGroup("workspaces", "Workspaces").Protected();
        mine.MapGet("/", async (HttpContext http, MembershipReader memberships, int? limit, CancellationToken ct) =>
                SessionUser(http) is not { } person ? SignIn()
                : Results.Ok(new ItemsPage<WorkspaceView>([.. (await memberships.OfAsync(person, ct)).Take(Limit(limit))
                    .Select(m => new WorkspaceView(m.Workspace.Value, m.Workspace.Value, m.Name, WorkspaceStates.Of(m.State), m.Role.ToWireName()))])))
            .WithName("ListWorkspaces").WithSummary("The workspaces of the person signed in, with their role in each.")
            .Produces<ItemsPage<WorkspaceView>>();
        mine.MapPost("/", CreateAsync)
            .WithName("CreateWorkspace").WithSummary("Creates a workspace with the person signed in as its owner, as an operation to follow.")
            .Produces<WorkspaceOperationView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        endpoints.MapApiGroup("invitations:accept", "Workspaces").Protected()
            .MapPost("/", async (HttpContext http, MemberService members, IUserDirectory directory, [FromBody] InvitationAcceptance? body, CancellationToken ct) =>
            {
                if (SessionUser(http) is not { } person || await directory.FindAsync([person], ct) is not { } found || !found.TryGetValue(person, out var me))
                {
                    return SignIn();
                }

                return (await members.AcceptAsync(person, me.Email, body?.Token, ct)).ToHttpResult();
            })
            .WithName("AcceptInvitation").WithSummary("Accepts an invitation sent to the address of the person signed in: they become a member with its role.")
            .Produces<WorkspaceView>().ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        var workspace = endpoints.MapWorkspaceGroup(string.Empty, "Workspaces");
        workspace.MapGet("/", async (MemberService members, CancellationToken ct) => (await members.GetAsync(ct)).ToHttpResult())
            .WithName("GetWorkspace").WithSummary("The workspace, with the caller's role.").Produces<WorkspaceView>();
        workspace.MapPatch("/", async (MemberService members, [FromBody] WorkspaceRename? body, CancellationToken ct) => (await members.RenameAsync(body?.Name, ct)).ToHttpResult())
            .WithName("RenameWorkspace").WithSummary("Renames the workspace; an administrator or the owner.").Produces<WorkspaceView>();
        workspace.MapPost("/provisioning:retry", async (WorkspaceLifecycle lifecycle, IWorkspaceContext context, CancellationToken ct) =>
            {
                if (!context.Holds(Permission.ManagePolicy))
                {
                    return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner asks provisioning to try again.").ToProblem();
                }

                await lifecycle.KickAsync(context.RequireWorkspace(), ct);
                return Results.NoContent();
            })
            .WithName("RetryProvisioning").WithSummary("Asks the workspace's provisioning to try the components again now.").Produces(StatusCodes.Status204NoContent);

        workspace.MapGet("/members", async (MemberService members, int? limit, CancellationToken ct) => (await members.ListAsync(Limit(limit), ct)).ToHttpResult())
            .WithName("ListMembers").WithSummary("The workspace's members, directly or through a directory group.").Produces<ItemsPage<MemberView>>();
        workspace.MapPatch("/members/{member}", async (string member, MemberService members, [FromBody] MemberChange? body, CancellationToken ct) =>
                (await members.ChangeRoleAsync(member, body?.Role, ct)).ToHttpResult())
            .WithName("ChangeMemberRole").WithSummary("Changes a member's role; only the owner makes an owner, and the last owner stays one.").Produces<MemberView>();
        workspace.MapDelete("/members/{member}", async (string member, MemberService members, CancellationToken ct) =>
                (await members.RemoveAsync(member, ct)) is { IsFailure: true } failed ? failed.Error!.ToProblem() : Results.NoContent())
            .WithName("RemoveMember").WithSummary("Removes a member, or the caller leaves; the last owner stays.").Produces(StatusCodes.Status204NoContent);

        workspace.MapGet("/invitations", async (MemberService members, CancellationToken ct) => (await members.InvitationsAsync(ct)).ToHttpResult())
            .WithName("ListInvitations").WithSummary("The pending invitations.").Produces<ItemsPage<InvitationView>>();
        workspace.MapPost("/invitations", async (MemberService members, [FromBody] NewInvitations? body, CancellationToken ct) =>
            {
                var sent = await members.InviteAsync(body?.Emails, body?.Role, ct);
                return sent.IsSuccess ? Results.Json(sent.Value, statusCode: StatusCodes.Status201Created) : sent.Error!.ToProblem();
            })
            .WithName("Invite").WithSummary("Invites addresses to a role below owner, each by email with a token.").Produces<ItemsPage<InvitationView>>(StatusCodes.Status201Created);
        workspace.MapDelete("/invitations/{invitation}", async (string invitation, MemberService members, CancellationToken ct) =>
                (await members.RevokeAsync(invitation, ct)) is { IsFailure: true } failed ? failed.Error!.ToProblem() : Results.NoContent())
            .WithName("RevokeInvitation").WithSummary("Revokes a pending invitation.").Produces(StatusCodes.Status204NoContent);

        // The deployment's operator (L08, section 2): every workspace, and the deployment's policy.
        var admin = endpoints.MapApiGroup("admin", "Administration").Protected().AddEndpointFilter(OperatorOnlyAsync);
        admin.MapGet("/workspaces", (AdminWorkspaces workspaces, HttpContext http, int? limit, CancellationToken ct) => workspaces.ListAsync(Limit(limit), Operator(http), ct))
            .WithName("AdminListWorkspaces").WithSummary("Every workspace of the deployment, with its owners, number of members and model usage this month.")
            .Produces<ItemsPage<AdminWorkspaceView>>();
        admin.MapDelete("/workspaces/{workspace}", (string workspace, HttpContext http, AdminWorkspaces workspaces, CancellationToken ct) =>
                workspaces.DeleteAsync(workspace, Operator(http), ct))
            .WithName("AdminDeleteWorkspace").WithSummary("Deletes a workspace in Studio and in every component, as an operation to follow.")
            .Produces<WorkspaceOperationView>(StatusCodes.Status202Accepted);
        admin.MapPost("/workspaces/{workspace}:suspend", (string workspace, HttpContext http, AdminWorkspaces workspaces, [FromBody] Suspension? body, CancellationToken ct) =>
                workspaces.SuspendAsync(workspace, body?.Reason, Operator(http), ct))
            .WithName("AdminSuspendWorkspace").WithSummary("Suspends an active workspace: its members read only, and its tenant is suspended in Prism-Agents.")
            .Produces<AdminWorkspaceView>();
        admin.MapPost("/workspaces/{workspace}:resume", (string workspace, HttpContext http, AdminWorkspaces workspaces, CancellationToken ct) =>
                workspaces.ResumeAsync(workspace, Operator(http), ct))
            .WithName("AdminResumeWorkspace").WithSummary("Resumes a suspended workspace.").Produces<AdminWorkspaceView>();
        admin.MapGet("/policy", (DeploymentPolicy policy) => Results.Ok(policy))
            .WithName("AdminGetDeploymentPolicy").WithSummary("The deployment's policy, the ceiling of every workspace's.").Produces<DeploymentPolicy>();
    }

    private static async Task<IResult> CreateAsync(HttpContext http, MembershipReader memberships, WorkspaceLifecycle lifecycle, [FromBody] NewWorkspace? body, CancellationToken ct)
    {
        if (SessionUser(http) is not { } person)
        {
            return SignIn();
        }

        if (!memberships.CanCreate)
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "This deployment's operator creates its workspaces.").ToProblem();
        }

        var name = body?.Name?.Trim() ?? string.Empty;
        if (!WorkspaceId.TryParse(body?.Slug?.Trim(), out var workspace))
        {
            return Invalid("slug", "invalid", "An address has 3 to 40 lower-case letters, digits and hyphens, and starts with a letter.").ToProblem();
        }

        if (name.Length is 0 or > 100)
        {
            return Invalid("name", "invalid", "A name has 1 to 100 characters.").ToProblem();
        }

        var taken = Invalid("slug", "taken", "That address is taken.", ErrorKind.Unprocessable).ToProblem();
        if (await memberships.ExistsAsync(workspace, ct))
        {
            return taken;
        }

        var (operation, created) = await lifecycle.CreateAsync(workspace, name, person, SessionPrincipals.Prefix + person.ToString("D"), ct);
        return created
            ? Results.Accepted($"/api/v1/workspaces/{workspace.Value}/provisioning", operation)
            : taken;
    }

    private static async ValueTask<object?> OperatorOnlyAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var user = invocation.HttpContext.User;
        if (SessionUser(invocation.HttpContext) is null)
        {
            return SignIn();
        }

        return user.HasClaim(IdentityClaimTypes.Operator, "true")
            ? await next(invocation)
            : StudioErrors.Create(StudioErrors.AuthForbidden, "Only the deployment's operator may do this.").ToProblem();
    }

    /// <summary>How many items a page holds: 200 unless asked, at most 500.</summary>
    internal static int Limit(int? limit) => Math.Clamp(limit ?? 200, 1, 500);

    private static Guid? SessionUser(HttpContext http) => WorkspaceRequestMiddleware.SessionUserOf(http);

    private static Guid Operator(HttpContext http) => SessionUser(http) ?? throw new InvalidOperationException("The operator's filter admits a person signed in only.");

    private static IResult SignIn() => StudioErrors.Create(StudioErrors.AuthRequired, "Sign in first.").ToProblem();

    internal static Error Invalid(string field, string code, string message, ErrorKind kind = ErrorKind.Validation) =>
        new("studio.validation", message, kind) { Fields = [new FieldError(field, code, message)] };
}

/// <summary>The operator's reading and changing of every workspace: each read opens an audited system scope (L08, section 2).</summary>
public sealed class AdminWorkspaces(StudioDataSource source, SystemScope system, WorkspaceLifecycle lifecycle, IUserDirectory directory, IStudioAuditor audit, TimeProvider time,
    IEnumerable<IModelPlane>? models = null)
{
    /// <summary>Every workspace, by name, with what each used this month.</summary>
    public async Task<IResult> ListAsync(int limit, Guid by, CancellationToken ct)
    {
        var rows = (await ReadAsync(null, ct)).Take(limit).ToList();
        var usage = await UsageAsync(by, ct);
        return Results.Ok(new ItemsPage<AdminWorkspaceView>([.. (await ViewsAsync(rows, ct)).Select(view => view with
        {
            // A workspace the ledger has nothing for used nothing this month, which costs zero; one the gateway did not answer for is not said.
            Usage = usage is null ? null : usage.Value.Sums.GetValueOrDefault(view.Slug) ?? new AdminWorkspaceUsage(usage.Value.Since, usage.Value.Currency) { Cost = "0" },
        })]));
    }

    // The month's sums by workspace from Prism Gateway's ledger, as a sum across tenants, which the gateway allows a system caller only and
    // audits under the operator's name. Empty when there is no model plane or the gateway does not answer: the list stands without them.
    private async Task<(DateOnly Since, string Currency, IReadOnlyDictionary<string, AdminWorkspaceUsage> Sums)?> UsageAsync(Guid by, CancellationToken ct)
    {
        if (models?.FirstOrDefault() is not { } plane)
        {
            return null;
        }

        var now = time.GetUtcNow().ToUniversalTime();
        var since = new DateOnly(now.Year, now.Month, 1);
        var caller = new Principal(new WorkspaceId("operator"), SessionPrincipals.Prefix + by.ToString("D"), PrincipalKind.System)
            .WithPermissions(PermissionMap.ForSystem("operator", PermissionMap.Gateway));
        try
        {
            var sums = await plane.SumUsageAsync(caller, new UsageSumRequest
            {
                From = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero),
                To = time.GetUtcNow().AddSeconds(1),
                GroupBy = ["Tenant"],
                AllWorkspaces = true,
            }, ct);
            var currency = sums.Select(s => s.Currency).FirstOrDefault(c => c is not null) ?? "USD";
            return (since, currency, sums.Where(s => s.Group.ContainsKey("Tenant")).GroupBy(s => s.Group["Tenant"], StringComparer.Ordinal).ToDictionary(g => g.Key, g =>
            {
                var unpriced = g.Sum(s => s.UnpricedCalls);
                var priced = g.Where(s => s.PricedCost is not null || s.UnpricedCalls == 0).Select(s => s.PricedCost ?? s.Cost).OfType<decimal>().ToList();
                return new AdminWorkspaceUsage(since, currency)
                {
                    Cost = unpriced > 0 || priced.Count == 0 ? null : Money(priced.Sum()),
                    PricedCost = priced.Count == 0 ? null : Money(priced.Sum()),
                    Calls = g.Sum(s => s.Calls),
                    Tokens = g.Sum(s => s.InputTokens + s.OutputTokens),
                    UnpricedCalls = unpriced,
                };
            }, StringComparer.Ordinal));
        }
        catch (PlaneException)
        {
            return null;
        }
    }

    private static string Money(decimal value) => value.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Deletes a workspace.</summary>
    public async Task<IResult> DeleteAsync(string slug, Guid by, CancellationToken ct)
    {
        if (!WorkspaceId.TryParse(slug, out var workspace) || (await ReadAsync(workspace, ct)).Count == 0)
        {
            return NotFound();
        }

        var deleted = await lifecycle.DeleteAsync(workspace, SessionPrincipals.Prefix + by.ToString("D"), ct);
        if (deleted.IsFailure)
        {
            return deleted.Error!.ToProblem();
        }

        await RecordAsync(workspace, by, "studio.workspace.deleted", "requested", new() { ["operation"] = deleted.Value.Id.ToString() }, ct);
        return Results.Accepted($"/api/v1/workspaces/{workspace.Value}/provisioning", deleted.Value);
    }

    /// <summary>Suspends an active workspace.</summary>
    public Task<IResult> SuspendAsync(string slug, string? reason, Guid by, CancellationToken ct) =>
        ChangeAsync(slug, by, "studio.workspace.suspended", workspace => lifecycle.SuspendAsync(workspace, string.IsNullOrWhiteSpace(reason) ? "By the operator." : reason.Trim(),
            SessionPrincipals.Prefix + by.ToString("D"), ct), ct);

    /// <summary>Resumes a suspended workspace.</summary>
    public Task<IResult> ResumeAsync(string slug, Guid by, CancellationToken ct) =>
        ChangeAsync(slug, by, "studio.workspace.resumed", workspace => lifecycle.ResumeAsync(workspace, SessionPrincipals.Prefix + by.ToString("D"), ct), ct);

    private async Task<IResult> ChangeAsync(string slug, Guid by, string action, Func<WorkspaceId, Task<Result<WorkspaceOperationView>>> change, CancellationToken ct)
    {
        if (!WorkspaceId.TryParse(slug, out var workspace) || (await ReadAsync(workspace, ct)).Count == 0)
        {
            return NotFound();
        }

        var changed = await change(workspace);
        if (changed.IsFailure)
        {
            return changed.Error!.ToProblem();
        }

        // The request is recorded at once; the saga's record says when Prism-Agents has it.
        await RecordAsync(workspace, by, action, "requested", new() { ["operation"] = changed.Value.Id.ToString() }, ct);
        return Results.Ok((await ViewsAsync(await ReadAsync(workspace, ct), ct)).Single());
    }

    private async Task RecordAsync(WorkspaceId workspace, Guid by, string action, string outcome, Dictionary<string, string> details, CancellationToken ct) =>
        await audit.RecordAsync(workspace, new AuditEntry(AuditActors.User, SessionPrincipals.Prefix + by.ToString("D"), action, "workspace", workspace.Value, outcome, time.GetUtcNow())
        {
            Details = details,
        }, ct);

    private async Task<List<(string Id, string Name, string State, Guid[] Owners, int Members)>> ReadAsync(WorkspaceId? only, CancellationToken ct)
    {
        var rows = new List<(string Id, string Name, string State, Guid[] Owners, int Members)>();
        using (system.Begin("operator.workspaces"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using var read = tx.Command("""
                SELECT w.id, w.name, w.state,
                       coalesce((SELECT array_agg(m.user_id ORDER BY m.joined_at) FROM prism_studio.workspace_members m WHERE m.workspace_id = w.id AND m.role = 'owner'), '{}'),
                       (SELECT count(*)::int FROM prism_studio.workspace_members m WHERE m.workspace_id = w.id)
                  FROM prism_studio.workspaces w WHERE @only::text IS NULL OR w.id = @only ORDER BY w.name, w.id
                """);
            read.Parameters.AddWithValue("only", (object?)only?.Value ?? DBNull.Value);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<Guid[]>(3), reader.GetInt32(4)));
            }
        }

        return rows;
    }

    private async Task<IReadOnlyList<AdminWorkspaceView>> ViewsAsync(List<(string Id, string Name, string State, Guid[] Owners, int Members)> rows, CancellationToken ct)
    {
        var people = await directory.FindAsync([.. rows.SelectMany(row => row.Owners).Distinct()], ct);
        return [.. rows.Select(row => new AdminWorkspaceView(row.Id, row.Name, WorkspaceStates.Of(row.State),
            [.. row.Owners.Select(owner => people.TryGetValue(owner, out var person) ? person.Email : owner.ToString())], row.Members))];
    }

    private static IResult NotFound() => StudioErrors.Create(StudioErrors.NotFound, "There is no such workspace.").ToProblem();
}
