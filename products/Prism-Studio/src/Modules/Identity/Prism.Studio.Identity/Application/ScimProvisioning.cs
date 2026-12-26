using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Application;

/// <summary>What a SCIM endpoint answers: a status, a body, and the resource's address for a creation.</summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="Body">The SCIM message or resource, or null for none.</param>
/// <param name="Location">The address of a resource created.</param>
internal sealed record ScimOutcome(int Status, JsonNode? Body, string? Location = null)
{
    public static ScimOutcome Of(ScimError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(error.Status, error.ToJson());
    }

    public static ScimOutcome Ok(JsonNode body) => new(200, body);

    public static ScimOutcome NoContent { get; } = new(204, null);
}

/// <summary>A page of a SCIM list: where it starts (1-based) and how many it holds at most (RFC 7644, section 3.4.2.4).</summary>
/// <param name="StartIndex">The 1-based index of the first resource.</param>
/// <param name="Count">The most resources the page holds.</param>
internal sealed record ScimPage(int StartIndex, int Count)
{
    /// <summary>The most resources a page holds, whatever is asked.</summary>
    public const int MaximumCount = 200;

    /// <summary>What a request without a count gets.</summary>
    public const int DefaultCount = 100;

    public static ScimPage Of(int? startIndex, int? count) =>
        new(Math.Max(1, startIndex ?? 1), Math.Clamp(count ?? DefaultCount, 0, MaximumCount));

    public JsonObject List(int total, IEnumerable<JsonObject> resources)
    {
        var page = new JsonArray([.. resources]);
        return new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.ListResponse),
            ["totalResults"] = total,
            ["startIndex"] = StartIndex,
            ["itemsPerPage"] = page.Count,
            ["Resources"] = page,
        };
    }
}

/// <summary>The attributes of a SCIM user that the platform keeps, as a request gives them or a patch leaves them.</summary>
internal sealed class ScimUserState
{
    public string? UserName { get; set; }

    public string? Email { get; set; }

    public string? DisplayName { get; set; }

    public string? GivenName { get; set; }

    public string? FamilyName { get; set; }

    public bool? Active { get; set; }

    public string? ExternalId { get; set; }

    /// <summary>The name to show: the display name, else the formatted or the given and family names.</summary>
    public string? Name => DisplayName is { Length: > 0 } shown ? shown : $"{GivenName} {FamilyName}".Trim() is { Length: > 0 } composed ? composed : null;

    /// <summary>The attributes of a resource in a request, as POST and PUT give them.</summary>
    public static ScimUserState From(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var state = new ScimUserState
        {
            UserName = ScimJson.Text(ScimJson.Member(body, "userName")),
            DisplayName = ScimJson.Text(ScimJson.Member(body, "displayName")),
            Active = ScimJson.Boolean(ScimJson.Member(body, "active")),
            ExternalId = ScimJson.Text(ScimJson.Member(body, "externalId")),
            Email = PreferredEmail(ScimJson.Member(body, "emails")),
        };
        if (ScimJson.Member(body, "name") is JsonObject name)
        {
            state.DisplayName ??= ScimJson.Text(ScimJson.Member(name, "formatted"));
            state.GivenName = ScimJson.Text(ScimJson.Member(name, "givenName"));
            state.FamilyName = ScimJson.Text(ScimJson.Member(name, "familyName"));
        }

        return state;
    }

    /// <summary>
    /// Applies a PATCH's operations (RFC 7644, section 3.5.2). The attributes kept are <c>userName</c>,
    /// <c>displayName</c>, <c>name</c>, <c>emails</c>, <c>active</c> and <c>externalId</c>; others, such as an enterprise
    /// extension's, are accepted and ignored.
    /// </summary>
    public Result Apply(IReadOnlyList<ScimPatchOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        foreach (var operation in operations)
        {
            if (operation.Path is null)
            {
                if (operation.Value is not JsonObject values)
                {
                    return Error.Validation("scim.invalid_value", "An operation without a path carries an object of attributes.");
                }

                foreach (var (name, value) in values)
                {
                    Set(name, operation.Op == "remove" ? null : value);
                }

                continue;
            }

            Set(operation.Path, operation.Op == "remove" ? null : operation.Value);
        }

        return Result.Success();
    }

    private void Set(string path, JsonNode? value)
    {
        var lower = path.ToLowerInvariant();
        if (lower.StartsWith(ScimSchemas.User.ToLowerInvariant() + ":", StringComparison.Ordinal))
        {
            lower = lower[(ScimSchemas.User.Length + 1)..];
        }

        switch (lower)
        {
            case "username":
                UserName = ScimJson.Text(value) ?? UserName;
                break;
            case "displayname":
                DisplayName = ScimJson.Text(value);
                break;
            case "name.formatted":
                DisplayName = ScimJson.Text(value) ?? DisplayName;
                break;
            case "name.givenname":
                GivenName = ScimJson.Text(value);
                break;
            case "name.familyname":
                FamilyName = ScimJson.Text(value);
                break;
            case "name" when value is JsonObject name:
                DisplayName = ScimJson.Text(ScimJson.Member(name, "formatted")) ?? DisplayName;
                GivenName = ScimJson.Text(ScimJson.Member(name, "givenName")) ?? GivenName;
                FamilyName = ScimJson.Text(ScimJson.Member(name, "familyName")) ?? FamilyName;
                break;
            case "active":
                Active = ScimJson.Boolean(value) ?? Active;
                break;
            case "externalid":
                ExternalId = ScimJson.Text(value);
                break;
            case "emails":
                Email = PreferredEmail(value) ?? Email;
                break;
            default:
                // emails[type eq "work"].value, emails[primary eq true].value and emails.value name the address too.
                if (lower.StartsWith("emails", StringComparison.Ordinal) && lower.EndsWith(".value", StringComparison.Ordinal) && ScimJson.Text(value) is { } address)
                {
                    Email = address;
                }

                break;
        }
    }

    // The primary address, else the work address, else the first.
    private static string? PreferredEmail(JsonNode? emails)
    {
        if (emails is not JsonArray list)
        {
            return null;
        }

        var entries = list.OfType<JsonObject>().ToList();
        var chosen = entries.Find(entry => ScimJson.Boolean(ScimJson.Member(entry, "primary")) == true)
            ?? entries.Find(entry => string.Equals(ScimJson.Text(ScimJson.Member(entry, "type")), "work", StringComparison.OrdinalIgnoreCase))
            ?? entries.FirstOrDefault();
        return chosen is null ? null : ScimJson.Text(ScimJson.Member(chosen, "value"));
    }
}

/// <summary>
/// Keeps the memberships that directory groups grant (FR-ID-007): for each user and workspace concerned, the highest
/// role among the user's groups mapped to the workspace. A user without a membership gets one with that role; a
/// membership a group made follows it, and goes when no mapped group has the user any more. A membership made by hand,
/// the owner's included, is left as it is.
/// </summary>
internal sealed class GroupRoleReconciler(IdentityDbContext context, TimeProvider timeProvider)
{
    /// <summary>Reconciles the users and workspaces given, with the groups changed in this unit of work as they are now.</summary>
    public async Task ReconcileAsync(IReadOnlyCollection<UserId> users, IReadOnlyCollection<WorkspaceId> workspaces, IReadOnlyCollection<Group> changed, CancellationToken cancellationToken)
    {
        if (users.Count == 0 || workspaces.Count == 0)
        {
            return;
        }

        var changedIds = changed.Select(group => group.Id).ToList();
        var granting = await context.GroupRoles.Where(role => workspaces.Contains(role.WorkspaceId) && !changedIds.Contains(role.GroupId)).Select(role => role.GroupId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        var stored = await context.Groups.Include(group => group.Members).Include(group => group.Roles).AsSplitQuery()
            .Where(group => granting.Contains(group.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var groups = stored.Concat(changed.Where(group => context.Entry(group).State is not (EntityState.Deleted or EntityState.Detached))).ToList();
        var living = await context.Users.Where(user => users.Contains(user.Id) && user.Status != UserStatus.Deleted).Select(user => user.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var spaces = await context.Workspaces.Include(workspace => workspace.Members)
            .Where(workspace => workspaces.Contains(workspace.Id) && workspace.DeletedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        var ids = new IdFactory(timeProvider);
        foreach (var workspace in spaces)
        {
            foreach (var user in users)
            {
                var desired = living.Contains(user) ? Highest(groups, user, workspace.Id) : null;
                var member = workspace.Members.FirstOrDefault(candidate => candidate.UserId == user);
                if (member is null)
                {
                    if (desired is { } role)
                    {
                        workspace.Add(ids.NewGuid(), user, role, now, MembershipSource.Group);
                    }
                }
                else if (member.Source == MembershipSource.Group)
                {
                    if (desired is not { } role)
                    {
                        workspace.Remove(user, now);
                    }
                    else if (member.Role != role)
                    {
                        workspace.ChangeRole(user, role, now, byGroup: true);
                    }
                }
            }
        }
    }

    private static WorkspaceRole? Highest(IEnumerable<Group> groups, UserId user, WorkspaceId workspace)
    {
        WorkspaceRole? highest = null;
        foreach (var group in groups.Where(group => group.Members.Any(member => member.UserId == user)))
        {
            foreach (var role in group.Roles.Where(role => role.WorkspaceId == workspace))
            {
                highest = highest is { } held && held.IsAtLeast(role.Role) ? held : role.Role;
            }
        }

        return highest;
    }
}

/// <summary>Writes the platform's users and groups as SCIM resources (RFC 7643, sections 4.1 and 4.2).</summary>
internal static class ScimResources
{
    public static JsonObject User(User user, ProvisionedUser? link, IEnumerable<(Guid Id, string Name)> groups, string baseUrl) => new()
    {
        ["schemas"] = new JsonArray(ScimSchemas.User),
        ["id"] = user.Id.ToString(),
        ["externalId"] = link?.ExternalId,
        ["userName"] = link?.UserName ?? user.Email,
        ["displayName"] = user.DisplayName,
        ["name"] = new JsonObject { ["formatted"] = user.DisplayName },
        ["emails"] = new JsonArray(new JsonObject { ["value"] = user.Email, ["type"] = "work", ["primary"] = true }),
        ["active"] = user.Status == UserStatus.Active,
        ["groups"] = new JsonArray([.. groups.Select(group => new JsonObject { ["value"] = group.Id.ToString(), ["display"] = group.Name, ["$ref"] = $"{baseUrl}/Groups/{group.Id}" })]),
        ["meta"] = Meta("User", user.CreatedAt, link?.UpdatedAt ?? user.CreatedAt, $"{baseUrl}/Users/{user.Id}"),
    };

    public static JsonObject Group(Group group, IReadOnlyDictionary<UserId, string> emails, bool withMembers, string baseUrl)
    {
        var resource = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.Group),
            ["id"] = group.Id.ToString(),
            ["externalId"] = group.ExternalId,
            ["displayName"] = group.DisplayName,
        };
        if (withMembers)
        {
            resource["members"] = new JsonArray([.. group.Members.Select(member => new JsonObject
            {
                ["value"] = member.UserId.ToString(),
                ["display"] = emails.GetValueOrDefault(member.UserId),
                ["$ref"] = $"{baseUrl}/Users/{member.UserId}",
            })]);
        }

        resource["meta"] = Meta("Group", group.CreatedAt, group.UpdatedAt, $"{baseUrl}/Groups/{group.Id}");
        return resource;
    }

    private static JsonObject Meta(string type, DateTimeOffset created, DateTimeOffset modified, string location) => new()
    {
        ["resourceType"] = type,
        ["created"] = created.ToString("O", CultureInfo.InvariantCulture),
        ["lastModified"] = modified.ToString("O", CultureInfo.InvariantCulture),
        ["location"] = location,
    };
}

/// <summary>
/// The SCIM users of FR-ID-007 (RFC 7644, section 3): every account of the platform but deleted ones, which an
/// identity provider finds by <c>userName</c>, creates, replaces, patches, deactivates and deletes. The account's key is
/// its email address: the primary address of <c>emails</c>, else <c>userName</c>. A provisioned account has no
/// password and signs in through the identity provider's single sign-on; deactivating it ends its sessions, and
/// deleting it deletes the account as an administrator would. The last active platform administrator is neither
/// deactivated nor deleted.
/// </summary>
internal sealed class ScimUserService(IdentityDbContext context, UnitOfWork<IdentityDbContext> unit, IDispatcher dispatcher, TimeProvider timeProvider)
{
    private static readonly HashSet<string> _attributes = ["id", "username", "externalid", "displayname", "active", "emails", "emails.value", "name.formatted"];

    public async Task<ScimOutcome> ListAsync(string? filter, ScimPage page, string baseUrl, CancellationToken cancellationToken)
    {
        var comparisons = ScimFilter.Parse(filter);
        if (comparisons.IsFailure)
        {
            return ScimOutcome.Of(ScimError.InvalidFilter(comparisons.Error.Message));
        }

        if (comparisons.Value.FirstOrDefault(comparison => !_attributes.Contains(comparison.Attribute)) is { } unknown)
        {
            return ScimOutcome.Of(ScimError.InvalidFilter($"Users cannot be filtered by '{unknown.Attribute}'."));
        }

        var rows = await Narrow(Rows(), comparisons.Value).ToListAsync(cancellationToken).ConfigureAwait(false);
        var matching = rows.Where(row => comparisons.Value.All(comparison => comparison.Matches(Values(row.User, row.Link, comparison.Attribute))))
            .OrderBy(row => row.User.CreatedAt).ThenBy(row => row.User.Id).ToList();
        var shown = matching.Skip(page.StartIndex - 1).Take(page.Count).ToList();
        var groups = await GroupsOfAsync([.. shown.Select(row => row.User.Id)], cancellationToken).ConfigureAwait(false);
        return ScimOutcome.Ok(page.List(matching.Count, shown.Select(row => ScimResources.User(row.User, row.Link, groups[row.User.Id], baseUrl))));
    }

    public async Task<ScimOutcome> GetAsync(string id, string baseUrl, CancellationToken cancellationToken)
    {
        var found = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        return found is { } row ? ScimOutcome.Ok(await ResourceAsync(row.User, row.Link, baseUrl, cancellationToken).ConfigureAwait(false)) : ScimOutcome.Of(ScimError.NotFound("The user"));
    }

    /// <summary>Creates an account without a password, its address counted as confirmed, as an external sign-in's is.</summary>
    public async Task<ScimOutcome> CreateAsync(JsonObject body, string baseUrl, CancellationToken cancellationToken)
    {
        var state = ScimUserState.From(body);
        if (string.IsNullOrWhiteSpace(state.UserName))
        {
            return ScimOutcome.Of(ScimError.InvalidValue("A user needs a userName."));
        }

        var address = EmailAddress.Normalise(state.Email ?? state.UserName);
        if (address.IsFailure)
        {
            return ScimOutcome.Of(ScimError.InvalidValue("A user needs an email address: give one in emails, or a userName that is one."));
        }

        if (await context.Users.AnyAsync(user => user.Email == address.Value, cancellationToken).ConfigureAwait(false))
        {
            return ScimOutcome.Of(ScimError.Uniqueness("An account has this email address already. Find it by userName and update it instead."));
        }

        var now = timeProvider.GetUtcNow();
        var created = Domain.User.CreateExternal(UserId.New(new IdFactory(timeProvider)), address.Value, state.Name, now);
        if (created.IsFailure)
        {
            return ScimOutcome.Of(ScimError.From(created.Error));
        }

        var user = created.Value;
        if (state.Active == false)
        {
            user.Disable();
        }

        var link = new ProvisionedUser(user.Id, Trim(state.UserName) ?? address.Value, Trim(state.ExternalId), now);
        context.Users.Add(user);
        context.ProvisionedUsers.Add(link);
        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return ScimOutcome.Of(ScimError.From(saved.Error));
        }

        var resource = ScimResources.User(user, link, [], baseUrl);
        return new ScimOutcome(201, resource, $"{baseUrl}/Users/{user.Id}");
    }

    /// <summary>Replaces the attributes the platform keeps (PUT); <c>active</c> left out leaves the account as it is.</summary>
    public async Task<ScimOutcome> ReplaceAsync(string id, JsonObject body, string baseUrl, CancellationToken cancellationToken)
    {
        var found = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (found is not { } row)
        {
            return ScimOutcome.Of(ScimError.NotFound("The user"));
        }

        var state = ScimUserState.From(body);
        if (string.IsNullOrWhiteSpace(state.UserName))
        {
            return ScimOutcome.Of(ScimError.InvalidValue("A user needs a userName."));
        }

        return await ChangeAsync(row.User, row.Link, state, baseUrl, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Applies a PATCH's operations, such as <c>replace active false</c>, which deactivates the account.</summary>
    public async Task<ScimOutcome> PatchAsync(string id, JsonObject body, string baseUrl, CancellationToken cancellationToken)
    {
        var found = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (found is not { } row)
        {
            return ScimOutcome.Of(ScimError.NotFound("The user"));
        }

        var operations = ScimJson.Operations(body);
        if (operations.IsFailure)
        {
            return ScimOutcome.Of(ScimError.InvalidSyntax(operations.Error.Message));
        }

        var state = new ScimUserState
        {
            UserName = row.Link?.UserName ?? row.User.Email,
            Email = row.User.Email,
            DisplayName = row.User.DisplayName,
            Active = row.User.Status == UserStatus.Active,
            ExternalId = row.Link?.ExternalId,
        };
        var applied = state.Apply(operations.Value);
        return applied.IsFailure
            ? ScimOutcome.Of(ScimError.InvalidValue(applied.Error.Message))
            : await ChangeAsync(row.User, row.Link, state, baseUrl, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes the account as an administrator would (FR-ID-042): it stops at once, and a job removes its data.</summary>
    public async Task<ScimOutcome> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return ScimOutcome.Of(ScimError.NotFound("The user"));
        }

        var deleted = await dispatcher.SendAsync(new AdminDeleteUserCommand(row.User.Id), cancellationToken).ConfigureAwait(false);
        return deleted.IsFailure ? ScimOutcome.Of(ScimError.From(deleted.Error)) : ScimOutcome.NoContent;
    }

    private async Task<ScimOutcome> ChangeAsync(User user, ProvisionedUser? link, ScimUserState state, string baseUrl, CancellationToken cancellationToken)
    {
        var address = EmailAddress.Normalise(state.Email ?? state.UserName);
        if (address.IsFailure)
        {
            return ScimOutcome.Of(ScimError.InvalidValue("A user needs an email address: give one in emails, or a userName that is one."));
        }

        if (address.Value != user.Email)
        {
            if (await context.Users.AnyAsync(other => other.Email == address.Value && other.Id != user.Id, cancellationToken).ConfigureAwait(false))
            {
                return ScimOutcome.Of(ScimError.Uniqueness("Another account has this email address."));
            }

            user.ChangeEmail(address.Value);
        }

        if (state.Name is { } name && name != user.DisplayName)
        {
            var renamed = user.ChangeDisplayName(name);
            if (renamed.IsFailure)
            {
                return ScimOutcome.Of(ScimError.From(renamed.Error));
            }
        }

        var now = timeProvider.GetUtcNow();
        if (state.Active == true && user.Status == UserStatus.Disabled)
        {
            user.Enable();
        }
        else if (state.Active == false && user.Status == UserStatus.Active)
        {
            if (user.IsPlatformAdmin && !await UserAdministration.AnotherAdministratorAsync(context, user.Id, cancellationToken).ConfigureAwait(false))
            {
                return ScimOutcome.Of(ScimError.Mutability(UserAdministration.LastPlatformAdmin.Message));
            }

            user.Disable();
            await UserAdministration.EndSessionsAsync(context, user.Id, now, cancellationToken).ConfigureAwait(false);
        }

        // An account the provider found by its address becomes one it provisioned with the first change it makes.
        var userName = Trim(state.UserName) ?? user.Email;
        if (link is null)
        {
            link = new ProvisionedUser(user.Id, userName, Trim(state.ExternalId), now);
            context.ProvisionedUsers.Add(link);
        }
        else
        {
            link.Update(userName, Trim(state.ExternalId), now);
        }

        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return saved.IsFailure
            ? ScimOutcome.Of(ScimError.From(saved.Error))
            : ScimOutcome.Ok(await ResourceAsync(user, link, baseUrl, cancellationToken).ConfigureAwait(false));
    }

    private async Task<JsonObject> ResourceAsync(User user, ProvisionedUser? link, string baseUrl, CancellationToken cancellationToken)
    {
        var groups = await GroupsOfAsync([user.Id], cancellationToken).ConfigureAwait(false);
        return ScimResources.User(user, link, groups[user.Id], baseUrl);
    }

    private async Task<ILookup<UserId, (Guid Id, string Name)>> GroupsOfAsync(IReadOnlyCollection<UserId> users, CancellationToken cancellationToken)
    {
        var rows = await context.GroupMembers.AsNoTracking().Where(member => users.Contains(member.UserId))
            .Join(context.Groups, member => member.GroupId, group => group.Id, (member, group) => new { member.UserId, group.Id, group.DisplayName })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.ToLookup(row => row.UserId, row => (row.Id, row.DisplayName));
    }

    private async Task<(User User, ProvisionedUser? Link)?> FindAsync(string id, CancellationToken cancellationToken)
    {
        if (!UserId.TryParse(id, out var userId))
        {
            return null;
        }

        var user = await context.Users.SingleOrDefaultAsync(candidate => candidate.Id == userId && candidate.Status != UserStatus.Deleted, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return null;
        }

        return (user, await context.ProvisionedUsers.SingleOrDefaultAsync(link => link.UserId == userId, cancellationToken).ConfigureAwait(false));
    }

    private IQueryable<UserRow> Rows() =>
        from user in context.Users.AsNoTracking()
        where user.Status != UserStatus.Deleted
        join link in context.ProvisionedUsers.AsNoTracking() on user.Id equals link.UserId into links
        from link in links.DefaultIfEmpty()
        select new UserRow { User = user, Link = link };

    // The comparison identity providers send to find one user, userName eq "…", is narrowed in the database; the rest in memory.
    private static IQueryable<UserRow> Narrow(IQueryable<UserRow> rows, IReadOnlyList<ScimComparison> comparisons)
    {
        foreach (var comparison in comparisons.Where(comparison => comparison is { Operator: "eq", Value: string }))
        {
            var value = (string)comparison.Value!;
            var lower = value.ToLowerInvariant();
            var pattern = Literal(value);
            rows = comparison.Attribute switch
            {
                "id" => UserId.TryParse(value, out var id) ? rows.Where(row => row.User.Id == id) : rows.Where(_ => false),
                "username" => rows.Where(row => row.User.Email == lower || (row.Link != null && EF.Functions.ILike(row.Link.UserName, pattern))),
                "emails" or "emails.value" => rows.Where(row => row.User.Email == lower),
                "externalid" => rows.Where(row => row.Link != null && row.Link.ExternalId == value),
                _ => rows,
            };
        }

        return rows;
    }

    /// <summary>A pattern of <c>ILIKE</c> that matches the text exactly, without regard to case: its wildcards taken literally.</summary>
    public static string Literal(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private static IEnumerable<object?> Values(User user, ProvisionedUser? link, string attribute) => attribute switch
    {
        "id" => [user.Id.ToString()],
        "username" => [link?.UserName ?? user.Email],
        "externalid" => [link?.ExternalId],
        "displayname" or "name.formatted" => [user.DisplayName],
        "active" => [user.Status == UserStatus.Active],
        _ => [user.Email],
    };

    private static string? Trim(string? text) => text?.Trim() is { Length: > 0 } trimmed ? trimmed[..Math.Min(trimmed.Length, ProvisionedUser.MaximumLength)] : null;

    // A class with settable members rather than a positional record, so that the database can filter on its members.
    private sealed class UserRow
    {
        public required User User { get; init; }

        public ProvisionedUser? Link { get; init; }
    }
}

/// <summary>
/// The SCIM groups of FR-ID-007: an identity provider creates them, renames them and changes their members; a
/// platform administrator maps each to a role in workspaces, and the members hold that role there
/// (<see cref="GroupRoleReconciler"/>). Every change of members or of the mapping reconciles the memberships at once.
/// </summary>
internal sealed class ScimGroupService(IdentityDbContext context, UnitOfWork<IdentityDbContext> unit, GroupRoleReconciler reconciler, TimeProvider timeProvider)
{
    private static readonly HashSet<string> _attributes = ["id", "displayname", "externalid", "members", "members.value"];

    public async Task<ScimOutcome> ListAsync(string? filter, ScimPage page, bool withMembers, string baseUrl, CancellationToken cancellationToken)
    {
        var comparisons = ScimFilter.Parse(filter);
        if (comparisons.IsFailure)
        {
            return ScimOutcome.Of(ScimError.InvalidFilter(comparisons.Error.Message));
        }

        if (comparisons.Value.FirstOrDefault(comparison => !_attributes.Contains(comparison.Attribute)) is { } unknown)
        {
            return ScimOutcome.Of(ScimError.InvalidFilter($"Groups cannot be filtered by '{unknown.Attribute}'."));
        }

        var query = context.Groups.AsNoTracking().Include(group => group.Members).AsSplitQuery();
        foreach (var comparison in comparisons.Value.Where(comparison => comparison is { Operator: "eq", Value: string }))
        {
            var value = (string)comparison.Value!;
            var pattern = ScimUserService.Literal(value);
            query = comparison.Attribute switch
            {
                "id" => Guid.TryParse(value, out var id) ? query.Where(group => group.Id == id) : query.Where(_ => false),
                "displayname" => query.Where(group => EF.Functions.ILike(group.DisplayName, pattern)),
                "externalid" => query.Where(group => group.ExternalId == value),
                _ => query,
            };
        }

        var groups = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        var matching = groups.Where(group => comparisons.Value.All(comparison => comparison.Matches(Values(group, comparison.Attribute))))
            .OrderBy(group => group.CreatedAt).ThenBy(group => group.Id).ToList();
        var shown = matching.Skip(page.StartIndex - 1).Take(page.Count).ToList();
        var emails = await EmailsAsync(shown, cancellationToken).ConfigureAwait(false);
        return ScimOutcome.Ok(page.List(matching.Count, shown.Select(group => ScimResources.Group(group, emails, withMembers, baseUrl))));
    }

    public async Task<ScimOutcome> GetAsync(string id, bool withMembers, string baseUrl, CancellationToken cancellationToken)
    {
        var group = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        return group is null ? ScimOutcome.Of(ScimError.NotFound("The group")) : ScimOutcome.Ok(await ResourceAsync(group, withMembers, baseUrl, cancellationToken).ConfigureAwait(false));
    }

    public async Task<ScimOutcome> CreateAsync(JsonObject body, string baseUrl, CancellationToken cancellationToken)
    {
        var name = Group.CheckName(ScimJson.Text(ScimJson.Member(body, "displayName")));
        if (name.IsFailure)
        {
            return ScimOutcome.Of(ScimError.InvalidValue("A group needs a displayName of 1 to 256 characters."));
        }

        if (await context.Groups.AnyAsync(group => group.DisplayName == name.Value, cancellationToken).ConfigureAwait(false))
        {
            return ScimOutcome.Of(ScimError.Uniqueness("A group has this displayName already."));
        }

        var members = await MembersAsync(ScimJson.Member(body, "members"), cancellationToken).ConfigureAwait(false);
        if (members.IsFailure)
        {
            return ScimOutcome.Of(ScimError.InvalidValue(members.Error.Message));
        }

        var now = timeProvider.GetUtcNow();
        var group = new Group(new IdFactory(timeProvider).NewGuid(), name.Value, Trim(ScimJson.Text(ScimJson.Member(body, "externalId"))), now);
        group.AddMembers(members.Value, now);
        context.Groups.Add(group);
        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return ScimOutcome.Of(ScimError.From(saved.Error));
        }

        return new ScimOutcome(201, await ResourceAsync(group, true, baseUrl, cancellationToken).ConfigureAwait(false), $"{baseUrl}/Groups/{group.Id}");
    }

    public async Task<ScimOutcome> ReplaceAsync(string id, JsonObject body, string baseUrl, CancellationToken cancellationToken)
    {
        var group = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (group is null)
        {
            return ScimOutcome.Of(ScimError.NotFound("The group"));
        }

        var name = Group.CheckName(ScimJson.Text(ScimJson.Member(body, "displayName")));
        if (name.IsFailure)
        {
            return ScimOutcome.Of(ScimError.InvalidValue("A group needs a displayName of 1 to 256 characters."));
        }

        var members = await MembersAsync(ScimJson.Member(body, "members"), cancellationToken).ConfigureAwait(false);
        if (members.IsFailure)
        {
            return ScimOutcome.Of(ScimError.InvalidValue(members.Error.Message));
        }

        var now = timeProvider.GetUtcNow();
        group.Rename(name.Value, now);
        group.SetExternalId(Trim(ScimJson.Text(ScimJson.Member(body, "externalId"))), now);
        var changed = group.ReplaceMembers(members.Value, now);
        return await SaveAsync(group, changed, baseUrl, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies a PATCH: <c>displayName</c> and <c>externalId</c> replaced; <c>members</c> added, replaced or removed, a
    /// member removed by the path <c>members[value eq "…"]</c> or by a value listing the members.
    /// </summary>
    public async Task<ScimOutcome> PatchAsync(string id, JsonObject body, string baseUrl, CancellationToken cancellationToken)
    {
        var group = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (group is null)
        {
            return ScimOutcome.Of(ScimError.NotFound("The group"));
        }

        var operations = ScimJson.Operations(body);
        if (operations.IsFailure)
        {
            return ScimOutcome.Of(ScimError.InvalidSyntax(operations.Error.Message));
        }

        var now = timeProvider.GetUtcNow();
        var changed = new List<UserId>();
        foreach (var operation in operations.Value)
        {
            // Without a path the value is an object of attributes, each applied as if it were the path.
            var steps = operation.Path is null && operation.Value is JsonObject values
                ? values.Select(pair => (Path: (string?)pair.Key, Value: pair.Value))
                : [(operation.Path, operation.Value)];
            foreach (var (path, value) in steps)
            {
                var applied = await ApplyAsync(group, operation.Op, path, value, changed, now, cancellationToken).ConfigureAwait(false);
                if (applied is not null)
                {
                    return ScimOutcome.Of(applied);
                }
            }
        }

        return await SaveAsync(group, changed, baseUrl, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a group; the memberships it granted go.</summary>
    public async Task<ScimOutcome> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        var group = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (group is null)
        {
            return ScimOutcome.Of(ScimError.NotFound("The group"));
        }

        var members = group.Members.Select(member => member.UserId).ToList();
        var workspaces = group.Roles.Select(role => role.WorkspaceId).ToList();
        context.Groups.Remove(group);
        await reconciler.ReconcileAsync(members, workspaces, [group], cancellationToken).ConfigureAwait(false);
        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return saved.IsFailure ? ScimOutcome.Of(ScimError.From(saved.Error)) : ScimOutcome.NoContent;
    }

    private async Task<ScimError?> ApplyAsync(Group group, string op, string? path, JsonNode? value, List<UserId> changed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var lower = path?.ToLowerInvariant();
        switch (lower)
        {
            case "displayname":
                var name = Group.CheckName(ScimJson.Text(value));
                if (op == "remove" || name.IsFailure)
                {
                    return ScimError.InvalidValue("A group needs a displayName of 1 to 256 characters.");
                }

                group.Rename(name.Value, now);
                return null;
            case "externalid":
                group.SetExternalId(op == "remove" ? null : Trim(ScimJson.Text(value)), now);
                return null;
            case "members":
                if (op == "remove" && value is null)
                {
                    changed.AddRange(group.RemoveMembers([.. group.Members.Select(member => member.UserId)], now));
                    return null;
                }

                var members = await MembersAsync(value, cancellationToken).ConfigureAwait(false);
                if (members.IsFailure)
                {
                    return ScimError.InvalidValue(members.Error.Message);
                }

                changed.AddRange(op switch
                {
                    "add" => group.AddMembers(members.Value, now),
                    "remove" => group.RemoveMembers(members.Value, now),
                    _ => group.ReplaceMembers(members.Value, now),
                });
                return null;
            case not null when lower.StartsWith("members[", StringComparison.Ordinal) && op == "remove":
                var filter = ScimFilter.Parse(path);
                if (filter.IsFailure || filter.Value is not [{ Attribute: "members.value", Operator: "eq", Value: string member }] || !UserId.TryParse(member, out var removed))
                {
                    return ScimError.InvalidPath("Remove a member with the path members[value eq \"<user id>\"].");
                }

                changed.AddRange(group.RemoveMembers([removed], now));
                return null;
            default:
                // Attributes the platform does not keep are accepted and ignored, as identity providers send several.
                return null;
        }
    }

    private async Task<ScimOutcome> SaveAsync(Group group, IReadOnlyCollection<UserId> changed, string baseUrl, CancellationToken cancellationToken)
    {
        await reconciler.ReconcileAsync(changed, [.. group.Roles.Select(role => role.WorkspaceId)], [group], cancellationToken).ConfigureAwait(false);
        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return saved.IsFailure ? ScimOutcome.Of(ScimError.From(saved.Error)) : ScimOutcome.Ok(await ResourceAsync(group, true, baseUrl, cancellationToken).ConfigureAwait(false));
    }

    // The users a members value names, as [{ "value": "<user id>" }]; every one must be an account that is not deleted.
    private async Task<Result<IReadOnlyList<UserId>>> MembersAsync(JsonNode? value, CancellationToken cancellationToken)
    {
        if (value is null)
        {
            return Result.Success<IReadOnlyList<UserId>>([]);
        }

        var entries = value is JsonArray array ? array.ToList() : [value];
        var ids = new List<UserId>();
        foreach (var entry in entries)
        {
            var text = entry is JsonObject member ? ScimJson.Text(ScimJson.Member(member, "value")) : ScimJson.Text(entry);
            if (!UserId.TryParse(text, out var id))
            {
                return Error.Validation("scim.invalid_value", $"'{text}' is not the id of a user.");
            }

            ids.Add(id);
        }

        var known = await context.Users.Where(user => ids.Contains(user.Id) && user.Status != UserStatus.Deleted).Select(user => user.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var missing = ids.Except(known).ToList();
        return missing.Count > 0
            ? Error.Validation("scim.invalid_value", $"No user has the id {missing[0]}.")
            : Result.Success<IReadOnlyList<UserId>>([.. ids.Distinct()]);
    }

    private async Task<JsonObject> ResourceAsync(Group group, bool withMembers, string baseUrl, CancellationToken cancellationToken) =>
        ScimResources.Group(group, await EmailsAsync([group], cancellationToken).ConfigureAwait(false), withMembers, baseUrl);

    private async Task<IReadOnlyDictionary<UserId, string>> EmailsAsync(IEnumerable<Group> groups, CancellationToken cancellationToken)
    {
        var ids = groups.SelectMany(group => group.Members).Select(member => member.UserId).Distinct().ToList();
        return await context.Users.AsNoTracking().Where(user => ids.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.Email, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Group?> FindAsync(string id, CancellationToken cancellationToken) =>
        Guid.TryParse(id, out var groupId)
            ? await context.Groups.Include(group => group.Members).Include(group => group.Roles).AsSplitQuery().SingleOrDefaultAsync(group => group.Id == groupId, cancellationToken).ConfigureAwait(false)
            : null;

    private static IEnumerable<object?> Values(Group group, string attribute) => attribute switch
    {
        "id" => [group.Id.ToString()],
        "displayname" => [group.DisplayName],
        "externalid" => [group.ExternalId],
        _ => group.Members.Select(member => (object?)member.UserId.ToString()),
    };

    private static string? Trim(string? text) => text?.Trim() is { Length: > 0 } trimmed ? trimmed[..Math.Min(trimmed.Length, ProvisionedUser.MaximumLength)] : null;
}
