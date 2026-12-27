using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Workspaces.Members;

/// <summary>A person's membership of a workspace: their strongest role, directly or through a directory group, and the workspace's state.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Name">Its name.</param>
/// <param name="State"><c>provisioning</c>, <c>active</c>, <c>suspended</c> or <c>deleting</c>.</param>
/// <param name="Role">The role.</param>
public sealed record Membership(WorkspaceId Workspace, string Name, string State, WorkspaceRole Role);

/// <summary>Reads memberships across workspaces through <c>prism_studio.memberships_of</c> (migration 0015), which reads one person's rows past
/// row-level security; and answers the Identity module's contracts: a person's workspaces in <c>GET /me</c>, and whether an address holds an
/// invitation (L08, section 2; T4.2).</summary>
public sealed class MembershipReader(StudioDataSource source, WorkspaceSettings settings, TimeProvider time) : IUserWorkspaces, IRegistrationInvitations
{
    /// <inheritdoc />
    public bool CanCreate => settings.AllowCreation;

    /// <summary>Every membership of the person.</summary>
    public async Task<IReadOnlyList<Membership>> OfAsync(Guid user, CancellationToken ct)
    {
        await using var tx = await source.BeginAsync(ct);
        await using var read = tx.Command("SELECT workspace_id, name, state, role FROM prism_studio.memberships_of(@u) ORDER BY name, workspace_id");
        read.Parameters.AddWithValue("u", user);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var memberships = new List<Membership>();
        while (await reader.ReadAsync(ct))
        {
            memberships.Add(new Membership(new WorkspaceId(reader.GetString(0)), reader.GetString(1), reader.GetString(2), Roles.Of(reader.GetString(3))));
        }

        return memberships;
    }

    /// <summary>Whether a workspace of the address exists, whoever's it is.</summary>
    public async Task<bool> ExistsAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT EXISTS (SELECT 1 FROM prism_studio.workspaces WHERE id = @w)");
        read.Parameters.AddWithValue("w", workspace.Value);
        return (bool)(await read.ExecuteScalarAsync(ct))!;
    }

    /// <summary>The person's membership of one workspace; null when they are not a member.</summary>
    public async Task<Membership?> OfAsync(Guid user, WorkspaceId workspace, CancellationToken ct) =>
        (await OfAsync(user, ct)).FirstOrDefault(membership => membership.Workspace == workspace);

    /// <summary>The names of the person's directory groups, which the components read from their caller: Prism AI Workflow's group assignees and
    /// Prism-Agents' approval queues (L06, section 2.1).</summary>
    public async Task<IReadOnlyList<string>> GroupsOfAsync(Guid user, WorkspaceId workspace, CancellationToken ct)
    {
        var names = new List<string>();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT g.display_name FROM prism_studio.group_members gm JOIN prism_studio.groups g ON g.id = gm.group_id WHERE gm.user_id = @u ORDER BY g.display_name
            """);
        read.Parameters.AddWithValue("u", user);
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<UserWorkspace>> ListAsync(Guid user, CancellationToken cancellationToken) =>
        [.. (await OfAsync(user, cancellationToken)).Select(m => new UserWorkspace(m.Workspace.Value, m.Workspace.Value, m.Name, m.Role.ToWireName()))];

    /// <inheritdoc />
    public async ValueTask<bool> IsInvitedAsync(string email, string token, CancellationToken cancellationToken) =>
        await PendingAsync(token, cancellationToken) is { } invitation && string.Equals(invitation.Email, email, StringComparison.OrdinalIgnoreCase)
        && invitation.ExpiresAt > time.GetUtcNow();

    /// <summary>The pending invitation a token names, in any workspace.</summary>
    public async Task<(Guid Id, WorkspaceId Workspace, string Email, WorkspaceRole Role, DateTimeOffset ExpiresAt)?> PendingAsync(string token, CancellationToken ct)
    {
        await using var tx = await source.BeginAsync(ct);
        await using var read = tx.Command("SELECT id, workspace_id, email::text, role, expires_at FROM prism_studio.invitation_by_token(@h)");
        read.Parameters.AddWithValue("h", Invitations.Hash(token));
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? (reader.GetGuid(0), new WorkspaceId(reader.GetString(1)), reader.GetString(2), Roles.Of(reader.GetString(3)), reader.GetFieldValue<DateTimeOffset>(4))
            : null;
    }
}

/// <summary>Roles as storage keeps them.</summary>
internal static class Roles
{
    /// <summary>A stored role; an unknown one grants the least.</summary>
    public static WorkspaceRole Of(string text) => WorkspaceRoles.TryParse(text, out var role) ? role : WorkspaceRole.Viewer;
}

/// <summary>The deployment's settings of workspaces, under <c>Prism:Studio:Workspaces</c>.</summary>
public sealed class WorkspaceSettings
{
    /// <summary>The section.</summary>
    public const string Section = "Prism:Studio:Workspaces";

    /// <summary>Whether a signed-in person may create workspaces.</summary>
    public bool AllowCreation { get; set; } = true;

    /// <summary>How long an invitation stays open.</summary>
    public TimeSpan InvitationLifetime { get; set; } = TimeSpan.FromDays(7);
}

/// <summary>Invitation tokens: 32 random bytes, base64url; only the SHA-256 is kept.</summary>
public static class Invitations
{
    /// <summary>A new token.</summary>
    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The hash kept of a token.</summary>
    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>Where a workspace stands in its life (L06, section 6).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WorkspaceState>))]
public enum WorkspaceState
{
    /// <summary>Being created in the components.</summary>
    [JsonStringEnumMemberName("provisioning")]
    Provisioning,

    /// <summary>In use.</summary>
    [JsonStringEnumMemberName("active")]
    Active,

    /// <summary>Suspended by the operator: its administrators read it only.</summary>
    [JsonStringEnumMemberName("suspended")]
    Suspended,

    /// <summary>Being deleted.</summary>
    [JsonStringEnumMemberName("deleting")]
    Deleting,
}

/// <summary>Workspace states as storage keeps them.</summary>
public static class WorkspaceStates
{
    /// <summary>A stored state.</summary>
    public static WorkspaceState Of(string text) => text switch
    {
        "provisioning" => WorkspaceState.Provisioning,
        "active" => WorkspaceState.Active,
        "suspended" => WorkspaceState.Suspended,
        _ => WorkspaceState.Deleting,
    };
}

/// <summary>A workspace as its member reads it.</summary>
public sealed record WorkspaceView(string Id, string Slug, string Name, WorkspaceState State, string Role);

/// <summary>A member: the person, their role and the directory groups that give them one here.</summary>
public sealed record MemberView(string Id, MemberPerson Person, string Role, IReadOnlyList<string> Groups, DateTimeOffset JoinedAt);

/// <summary>Who a member is.</summary>
public sealed record MemberPerson(string Id, string Name, string Email);

/// <summary>An invitation as the workspace's administrators read it.</summary>
public sealed record InvitationView(string Id, string Email, string Role, MemberPerson InvitedBy, DateTimeOffset InvitedAt, DateTimeOffset ExpiresAt);

/// <summary>A page of items.</summary>
public sealed record ItemsPage<T>(IReadOnlyList<T> Items);

/// <summary>Workspaces, their members and invitations (L08, sections 2 and 3.2; T4.2): a member reads the workspace and its members;
/// an administrator or the owner changes members, invites and revokes; only the owner makes an owner, and the last owner stays.</summary>
public sealed class MemberService(StudioDataSource source, IWorkspaceContext context, IUserDirectory directory, IInvitationMail mail, MembershipReader memberships,
    WorkspaceSettings settings, IStudioAuditor audit, TimeProvider time)
{
    private const string Invalid = "studio.validation";

    /// <summary>The workspace as the caller reads it.</summary>
    public async Task<Result<WorkspaceView>> GetAsync(CancellationToken ct)
    {
        if (context.Role is not { } role)
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member reads the workspace.");
        }

        await using var tx = await source.BeginAsync(ct);
        await using var read = tx.Command("SELECT id, name, state FROM prism_studio.workspaces WHERE id = @w");
        read.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new WorkspaceView(reader.GetString(0), reader.GetString(0), reader.GetString(1), WorkspaceStates.Of(reader.GetString(2)), role.ToWireName())
            : StudioErrors.Create(StudioErrors.NotFound, "There is no such workspace.");
    }

    /// <summary>Renames the workspace; administrators and the owner.</summary>
    public async Task<Result<WorkspaceView>> RenameAsync(string? name, CancellationToken ct)
    {
        if (!context.Holds(Permission.ManagePolicy))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner renames the workspace.");
        }

        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > 100)
        {
            return Field("name", "A name has 1 to 100 characters.");
        }

        await using (var tx = await source.BeginAsync(ct))
        {
            await using var update = tx.Command("UPDATE prism_studio.workspaces SET name = @n WHERE id = @w");
            update.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
            update.Parameters.AddWithValue("n", trimmed);
            await update.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        return await GetAsync(ct);
    }

    /// <summary>The members, by name.</summary>
    public async Task<Result<ItemsPage<MemberView>>> ListAsync(int limit, CancellationToken ct)
    {
        if (context.Role is null)
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member reads the members.");
        }

        var rows = await RowsAsync(ct);
        var people = await directory.FindAsync([.. rows.Select(row => row.User)], ct);
        return new ItemsPage<MemberView>([.. rows.Select(row => View(row, people)).OrderBy(member => member.Person.Name, StringComparer.OrdinalIgnoreCase).Take(limit)]);
    }

    /// <summary>Changes a member's role: an administrator below owner; only the owner makes or unmakes an owner; the last owner stays one.</summary>
    public async Task<Result<MemberView>> ChangeRoleAsync(string member, string? role, CancellationToken ct)
    {
        if (!IsAdmin())
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner changes a member's role.");
        }

        if (!Guid.TryParse(member, out var user))
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such member.");
        }

        if (!WorkspaceRoles.TryParse(role ?? string.Empty, out var wanted))
        {
            return Field("role", "A role is viewer, builder, admin or owner.");
        }

        var rows = await RowsAsync(ct);
        if (rows.FirstOrDefault(row => row.User == user) is not { } current)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such member.");
        }

        if ((wanted == WorkspaceRole.Owner || current.Role == WorkspaceRole.Owner) && !context.Holds(Permission.TransferOwnership))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only the owner makes or unmakes an owner.");
        }

        if (current.Role == WorkspaceRole.Owner && wanted != WorkspaceRole.Owner && rows.Count(row => row.Role == WorkspaceRole.Owner) == 1)
        {
            return LastOwner();
        }

        await using (var tx = await source.BeginAsync(ct))
        {
            // A member through a group only becomes a member directly, with the role given.
            await using var update = tx.Command("""
                INSERT INTO prism_studio.workspace_members (workspace_id, user_id, role, joined_at) VALUES (@w, @u, @r, @now)
                ON CONFLICT (workspace_id, user_id) DO UPDATE SET role = EXCLUDED.role
                """);
            update.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
            update.Parameters.AddWithValue("u", user);
            update.Parameters.AddWithValue("r", wanted.ToWireName());
            update.Parameters.AddWithValue("now", time.GetUtcNow());
            await update.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync("studio.member.role_changed", user, new() { ["from"] = current.Role.ToWireName(), ["to"] = wanted.ToWireName() }, ct);
        var people = await directory.FindAsync([user], ct);
        return View(current with { Role = wanted, Direct = true }, people);
    }

    /// <summary>Removes a member; a member may leave on their own; the last owner stays.</summary>
    public async Task<Result<bool>> RemoveAsync(string member, CancellationToken ct)
    {
        if (!Guid.TryParse(member, out var user))
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such member.");
        }

        var self = Me() == user;
        if (!self && !IsAdmin())
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner removes a member.");
        }

        var rows = await RowsAsync(ct);
        if (rows.FirstOrDefault(row => row.User == user) is not { } current)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such member.");
        }

        if (current.Role == WorkspaceRole.Owner && !self && !context.Holds(Permission.TransferOwnership))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an owner removes an owner.");
        }

        if (current.Role == WorkspaceRole.Owner && rows.Count(row => row.Role == WorkspaceRole.Owner) == 1)
        {
            return LastOwner();
        }

        if (!current.Direct)
        {
            return Field("member", $"Their role here comes from the group {string.Join(", ", current.Groups)}: take them out of it in the directory.");
        }

        await using (var tx = await source.BeginAsync(ct))
        {
            await using var delete = tx.Command("DELETE FROM prism_studio.workspace_members WHERE workspace_id = @w AND user_id = @u");
            delete.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
            delete.Parameters.AddWithValue("u", user);
            await delete.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync("studio.member.removed", user, new() { ["from"] = current.Role.ToWireName() }, ct);
        return true;
    }

    /// <summary>The pending invitations; administrators and the owner.</summary>
    public async Task<Result<ItemsPage<InvitationView>>> InvitationsAsync(CancellationToken ct)
    {
        if (!IsAdmin())
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner reads the invitations.");
        }

        var rows = new List<(Guid Id, string Email, string Role, Guid By, DateTimeOffset At, DateTimeOffset Expires)>();
        await using (var tx = await source.BeginAsync(ct))
        {
            await using var read = tx.Command("""
                SELECT id, email::text, role, invited_by, invited_at, expires_at FROM prism_studio.invitations
                 WHERE workspace_id = @w AND accepted_at IS NULL AND revoked_at IS NULL AND expires_at > @now ORDER BY invited_at DESC
                """);
            read.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
            read.Parameters.AddWithValue("now", time.GetUtcNow());
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add((reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetGuid(3), reader.GetFieldValue<DateTimeOffset>(4), reader.GetFieldValue<DateTimeOffset>(5)));
            }
        }

        var people = await directory.FindAsync([.. rows.Select(row => row.By).Distinct()], ct);
        return new ItemsPage<InvitationView>([.. rows.Select(row => new InvitationView(row.Id.ToString(), row.Email, row.Role, Person(row.By, people), row.At, row.Expires))]);
    }

    /// <summary>Invites addresses to a role below owner, each with a token sent by email; an address invited already gets a new invitation in
    /// place of the old, and a member's address is refused.</summary>
    public async Task<Result<ItemsPage<InvitationView>>> InviteAsync(IReadOnlyList<string>? emails, string? role, CancellationToken ct)
    {
        if (!IsAdmin() || Me() is not { } inviter)
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner invites.");
        }

        if (!WorkspaceRoles.TryParse(role ?? string.Empty, out var wanted) || wanted == WorkspaceRole.Owner)
        {
            return Field("role", "An invitation is to viewer, builder or admin.");
        }

        var addresses = (emails ?? []).Select(email => email.Trim()).Where(email => email.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (addresses.Count == 0 || addresses.Any(email => !email.Contains('@', StringComparison.Ordinal) || email.Length > 254))
        {
            return Field("emails", "Give one or more email addresses.");
        }

        var members = await RowsAsync(ct);
        foreach (var email in addresses)
        {
            if (await directory.FindByEmailAsync(email, ct) is { } person && members.Any(member => member.User == person.Id))
            {
                return Field("emails", $"{email} is a member already.");
            }
        }

        var workspace = context.RequireWorkspace();
        var now = time.GetUtcNow();
        var expires = now + settings.InvitationLifetime;
        var sent = new List<(Guid Id, string Email, string Token)>();
        string name;
        await using (var tx = await source.BeginAsync(ct))
        {
            await using (var read = tx.Command("SELECT name FROM prism_studio.workspaces WHERE id = @w"))
            {
                read.Parameters.AddWithValue("w", workspace.Value);
                name = (string)(await read.ExecuteScalarAsync(ct))!;
            }

            foreach (var email in addresses)
            {
                var id = Guid.CreateVersion7(now);
                var token = Invitations.NewToken();
                await using var insert = tx.Command("""
                    UPDATE prism_studio.invitations SET revoked_at = @now WHERE workspace_id = @w AND email = @e AND accepted_at IS NULL AND revoked_at IS NULL;
                    INSERT INTO prism_studio.invitations (id, workspace_id, email, role, token_hash, invited_by, invited_at, expires_at)
                    VALUES (@id, @w, @e, @r, @h, @by, @now, @exp)
                    """);
                insert.Parameters.AddWithValue("id", id);
                insert.Parameters.AddWithValue("w", workspace.Value);
                insert.Parameters.AddWithValue("e", email);
                insert.Parameters.AddWithValue("r", wanted.ToWireName());
                insert.Parameters.AddWithValue("h", Invitations.Hash(token));
                insert.Parameters.AddWithValue("by", inviter);
                insert.Parameters.AddWithValue("now", now);
                insert.Parameters.AddWithValue("exp", expires);
                await insert.ExecuteNonQueryAsync(ct);
                sent.Add((id, email, token));
            }

            await tx.CommitAsync(ct);
        }

        foreach (var (id, email, token) in sent)
        {
            await mail.SendAsync(email, name, wanted.ToWireName(), token, (int)settings.InvitationLifetime.TotalDays, ct);
            await AuditAsync("studio.invitation.sent", "invitation", id.ToString(), new() { ["to"] = wanted.ToWireName() }, ct);
        }

        var people = await directory.FindAsync([inviter], ct);
        return new ItemsPage<InvitationView>([.. sent.Select(invitation => new InvitationView(invitation.Id.ToString(), invitation.Email, wanted.ToWireName(), Person(inviter, people), now, expires))]);
    }

    /// <summary>Revokes an invitation; administrators and the owner.</summary>
    public async Task<Result<bool>> RevokeAsync(string invitation, CancellationToken ct)
    {
        if (!IsAdmin())
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner revokes an invitation.");
        }

        if (!Guid.TryParse(invitation, out var id))
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such invitation.");
        }

        await using var tx = await source.BeginAsync(ct);
        await using var update = tx.Command("UPDATE prism_studio.invitations SET revoked_at = @now WHERE workspace_id = @w AND id = @id AND accepted_at IS NULL AND revoked_at IS NULL");
        update.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
        update.Parameters.AddWithValue("id", id);
        update.Parameters.AddWithValue("now", time.GetUtcNow());
        if (await update.ExecuteNonQueryAsync(ct) == 0)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such invitation.");
        }

        await tx.CommitAsync(ct);
        await AuditAsync("studio.invitation.revoked", "invitation", id.ToString(), [], ct);
        return true;
    }

    /// <summary>Accepts an invitation as the signed-in person whose address it was sent to: they become a member with its role.</summary>
    public async Task<Result<WorkspaceView>> AcceptAsync(Guid user, string email, string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || await memberships.PendingAsync(token, ct) is not { } invitation || invitation.ExpiresAt <= time.GetUtcNow())
        {
            return StudioErrors.Create(StudioErrors.InvitationInvalid, "This invitation has expired, was revoked or was already used.");
        }

        if (!string.Equals(invitation.Email, email, StringComparison.OrdinalIgnoreCase))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "This invitation was sent to another address.");
        }

        var now = time.GetUtcNow();
        await using (var tx = await source.BeginForAsync(invitation.Workspace, ct))
        {
            await using var accept = tx.Command("""
                UPDATE prism_studio.invitations SET accepted_at = @now, accepted_by = @u WHERE id = @id AND accepted_at IS NULL AND revoked_at IS NULL;
                INSERT INTO prism_studio.workspace_members (workspace_id, user_id, role, joined_at) VALUES (@w, @u, @r, @now)
                ON CONFLICT (workspace_id, user_id) DO UPDATE SET role = CASE WHEN prism_studio.role_rank(EXCLUDED.role) > prism_studio.role_rank(prism_studio.workspace_members.role)
                    THEN EXCLUDED.role ELSE prism_studio.workspace_members.role END
                """);
            accept.Parameters.AddWithValue("id", invitation.Id);
            accept.Parameters.AddWithValue("w", invitation.Workspace.Value);
            accept.Parameters.AddWithValue("u", user);
            accept.Parameters.AddWithValue("r", invitation.Role.ToWireName());
            accept.Parameters.AddWithValue("now", now);
            await accept.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync("studio.member.added", user, new() { ["to"] = invitation.Role.ToWireName(), ["invitation"] = invitation.Id.ToString() }, ct,
            SessionPrincipals.For(invitation.Workspace, user));
        var membership = await memberships.OfAsync(user, invitation.Workspace, ct);
        return membership is null
            ? StudioErrors.Create(StudioErrors.NotFound, "There is no such workspace.")
            : new WorkspaceView(membership.Workspace.Value, membership.Workspace.Value, membership.Name, WorkspaceStates.Of(membership.State), membership.Role.ToWireName());
    }

    private Task AuditAsync(string action, Guid user, Dictionary<string, string> details, CancellationToken ct, Principal? actor = null) =>
        AuditAsync(action, "user", user.ToString(), details, ct, actor);

    private async Task AuditAsync(string action, string targetKind, string target, Dictionary<string, string> details, CancellationToken ct, Principal? actor = null)
    {
        var principal = actor ?? context.RequirePrincipal();
        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, action, targetKind, target, "success", time.GetUtcNow()) { Details = details }, ct);
    }

    private bool IsAdmin() => context.Holds(Permission.ManageMembers);

    private Guid? Me() => context.Principal is { Kind: PrincipalKind.User } principal && SessionPrincipals.UserOf(principal) is { } user ? user : null;

    private async Task<List<MemberRow>> RowsAsync(CancellationToken ct)
    {
        var rows = new List<MemberRow>();
        await using var tx = await source.BeginAsync(ct);
        await using var read = tx.Command("SELECT user_id, role, joined_at FROM prism_studio.workspace_members WHERE workspace_id = @w");
        read.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new MemberRow(reader.GetGuid(0), Roles.Of(reader.GetString(1)), reader.GetFieldValue<DateTimeOffset>(2), Direct: true, []));
        }

        await reader.DisposeAsync();

        // The directory groups that hold a role here: each names its members' groups, and a person in one who is no member directly holds the
        // group's role (the strongest, when several).
        await using var groups = tx.Command("""
            SELECT gm.user_id, g.display_name, r.role, r.granted_at FROM prism_studio.group_workspace_roles r JOIN prism_studio.groups g ON g.id = r.group_id
              JOIN prism_studio.group_members gm ON gm.group_id = r.group_id WHERE r.workspace_id = @w ORDER BY g.display_name
            """);
        groups.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
        await using var names = await groups.ExecuteReaderAsync(ct);
        while (await names.ReadAsync(ct))
        {
            var (user, name, role, at) = (names.GetGuid(0), names.GetString(1), Roles.Of(names.GetString(2)), names.GetFieldValue<DateTimeOffset>(3));
            var index = rows.FindIndex(row => row.User == user);
            if (index < 0)
            {
                rows.Add(new MemberRow(user, role, at, Direct: false, [name]));
                continue;
            }

            var row = rows[index];
            row.Groups.Add(name);
            if (!row.Direct && role > row.Role)
            {
                rows[index] = row with { Role = role, JoinedAt = at < row.JoinedAt ? at : row.JoinedAt };
            }
        }

        return rows;
    }

    private static MemberView View(MemberRow row, IReadOnlyDictionary<Guid, DirectoryPerson> people) =>
        new(row.User.ToString(), Person(row.User, people), row.Role.ToWireName(), row.Groups, row.JoinedAt);

    private static MemberPerson Person(Guid user, IReadOnlyDictionary<Guid, DirectoryPerson> people) =>
        people.TryGetValue(user, out var person) ? new MemberPerson(user.ToString(), person.Name, person.Email) : new MemberPerson(user.ToString(), user.ToString(), string.Empty);

    private static Error LastOwner() => StudioErrors.Create(StudioErrors.WorkspaceLastOwner, "A workspace keeps an owner: make another member an owner first.");

    private static Error Field(string field, string message) => new(Invalid, message, ErrorKind.Validation) { Fields = [new FieldError(field, Invalid, message)] };
}

/// <summary>A member as storage holds them: directly, or through directory groups that hold a role in the workspace.</summary>
internal sealed record MemberRow(Guid User, WorkspaceRole Role, DateTimeOffset JoinedAt, bool Direct, List<string> Groups);

/// <summary>How a signed-in person's principal names them: <c>user:</c> and their id.</summary>
public static class SessionPrincipals
{
    /// <summary>The prefix.</summary>
    public const string Prefix = "user:";

    /// <summary>The principal of a person in a workspace.</summary>
    public static Principal For(WorkspaceId workspace, Guid user) => new(workspace, Prefix + user.ToString("D"), PrincipalKind.User);

    /// <summary>The person a principal names, when it names one by id.</summary>
    public static Guid? UserOf(Principal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.Subject.StartsWith(Prefix, StringComparison.Ordinal) && Guid.TryParse(principal.Subject[Prefix.Length..], out var user) ? user : null;
    }
}
