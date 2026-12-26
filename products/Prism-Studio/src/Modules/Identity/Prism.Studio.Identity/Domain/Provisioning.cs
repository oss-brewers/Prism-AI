using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Domain;

/// <summary>
/// The secret of a provisioning token (FR-ID-007), <c>prismrag_scim_&lt;prefix&gt;_&lt;secret&gt;</c>: an 8-character
/// prefix that locates the token's row, and a 43-character secret of which only the SHA-256 is kept. It has the form of
/// an API key with <c>scim</c> before the prefix, so that neither is ever taken for the other.
/// </summary>
internal sealed partial record ScimTokenSecret(string Prefix, string Secret)
{
    public const string Scheme = "prismrag_scim";

    /// <summary>The whole token, as the identity provider sends it.</summary>
    public string Value => $"{Scheme}_{Prefix}_{Secret}";

    /// <summary>The SHA-256 of the secret, as hex: what the database keeps.</summary>
    public string Hash => ApiKeySecret.HashOf(Secret);

    /// <summary>A new token from the cryptographic random number generator.</summary>
    public static ScimTokenSecret New()
    {
        var key = ApiKeySecret.New();
        return new ScimTokenSecret(key.Prefix, key.Secret);
    }

    /// <summary>Reads a token; null when the text is not one.</summary>
    public static ScimTokenSecret? Parse(string? text)
    {
        var match = text is null ? null : Format().Match(text);
        return match is { Success: true } ? new ScimTokenSecret(match.Groups["prefix"].Value, match.Groups["secret"].Value) : null;
    }

    /// <summary>Whether the secret is the one whose hash is kept, compared in constant time.</summary>
    public bool Matches(string storedHash) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash), Encoding.ASCII.GetBytes(storedHash ?? string.Empty));

    /// <summary>The token without its secret, for logs.</summary>
    public override string ToString() => $"{Scheme}_{Prefix}_…";

    [GeneratedRegex(@"^prismrag_scim_(?<prefix>[A-Za-z0-9]{8})_(?<secret>[A-Za-z0-9_-]{43})$", RegexOptions.CultureInvariant)]
    private static partial Regex Format();
}

/// <summary>
/// A provisioning token (FR-ID-007): the bearer credential an identity provider's SCIM client calls the platform's
/// SCIM endpoints with. A platform administrator makes it; it belongs to the platform, not to a workspace or a user, and
/// opens the SCIM endpoints only.
/// </summary>
internal sealed class ScimToken
{
    /// <summary>The longest name.</summary>
    public const int MaximumNameLength = 100;

    public ScimToken(Guid id, string name, ScimTokenSecret secret, UserId createdBy, DateTimeOffset? expiresAt, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(secret);
        Id = id;
        Name = name;
        Prefix = secret.Prefix;
        TokenHash = secret.Hash;
        CreatedBy = createdBy;
        ExpiresAt = expiresAt;
        CreatedAt = createdAt;
    }

    private ScimToken()
    {
        Name = Prefix = TokenHash = string.Empty;
    }

    public Guid Id { get; private set; }

    public string Name { get; private set; }

    public string Prefix { get; private set; }

    /// <summary>The SHA-256 of the secret, as hex.</summary>
    public string TokenHash { get; private set; }

    /// <summary>The administrator who made it.</summary>
    public UserId CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ExpiresAt { get; private set; }

    public DateTimeOffset? LastUsedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public bool IsUsable(DateTimeOffset now) => RevokedAt is null && (ExpiresAt is null || ExpiresAt > now);

    /// <summary>Whether a use now should be written down: at most once a minute.</summary>
    public bool IsUseToRecord(DateTimeOffset now) => LastUsedAt is null || now - LastUsedAt >= ApiKey.LastUseInterval;

    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;
}

/// <summary>
/// A user as an identity provider provisioned it over SCIM (FR-ID-007): the provider's own id for the user and the
/// user name it sent, which the SCIM resource gives back. A user without one was not provisioned, but the provider can
/// still find the account by its address and take it over.
/// </summary>
internal sealed class ProvisionedUser
{
    /// <summary>The longest user name or external id kept.</summary>
    public const int MaximumLength = 300;

    public ProvisionedUser(UserId userId, string userName, string? externalId, DateTimeOffset now)
    {
        UserId = userId;
        UserName = userName;
        ExternalId = externalId;
        CreatedAt = UpdatedAt = now;
    }

    private ProvisionedUser()
    {
        UserName = string.Empty;
    }

    public UserId UserId { get; private set; }

    public string UserName { get; private set; }

    public string? ExternalId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public void Update(string userName, string? externalId, DateTimeOffset now)
    {
        UserName = userName;
        ExternalId = externalId;
        UpdatedAt = now;
    }
}

/// <summary>A member of a group.</summary>
internal sealed class GroupMember(Guid groupId, UserId userId)
{
    public Guid GroupId { get; private set; } = groupId;

    public UserId UserId { get; private set; } = userId;
}

/// <summary>A role that a group's members hold in a workspace, as a platform administrator mapped it.</summary>
internal sealed class GroupWorkspaceRole(Guid groupId, WorkspaceId workspaceId, WorkspaceRole role)
{
    public Guid GroupId { get; private set; } = groupId;

    public WorkspaceId WorkspaceId { get; private set; } = workspaceId;

    public WorkspaceRole Role { get; internal set; } = role;
}

/// <summary>
/// A group of users (FR-ID-007), as an identity provider provisions it over SCIM: a name, the provider's id for it and
/// its members. A platform administrator maps a group to a role in one or more workspaces; its members then hold that
/// role there (<see cref="MembershipSource.Group"/>). Groups belong to the platform, not to a workspace, so that the
/// fine-grained grants of a later work package can name them too.
/// </summary>
internal sealed class Group
{
    /// <summary>The longest name.</summary>
    public const int MaximumNameLength = 256;

    private readonly List<GroupMember> _members = [];
    private readonly List<GroupWorkspaceRole> _roles = [];

    public Group(Guid id, string displayName, string? externalId, DateTimeOffset now)
    {
        Id = id;
        DisplayName = displayName;
        ExternalId = externalId;
        CreatedAt = UpdatedAt = now;
    }

    private Group()
    {
        DisplayName = string.Empty;
    }

    public Guid Id { get; private set; }

    public string DisplayName { get; private set; }

    /// <summary>The identity provider's id for the group.</summary>
    public string? ExternalId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<GroupMember> Members => _members;

    public IReadOnlyList<GroupWorkspaceRole> Roles => _roles;

    /// <summary>A name checked for a group.</summary>
    public static Result<string> CheckName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        return trimmed.Length is 0 or > MaximumNameLength
            ? new ValidationError("displayName", $"Enter a name of 1 to {MaximumNameLength} characters.")
            : trimmed;
    }

    public void Rename(string displayName, DateTimeOffset now)
    {
        DisplayName = displayName;
        UpdatedAt = now;
    }

    public void SetExternalId(string? externalId, DateTimeOffset now)
    {
        ExternalId = externalId;
        UpdatedAt = now;
    }

    /// <summary>Adds the users not in the group yet; the ones added are returned.</summary>
    public IReadOnlyList<UserId> AddMembers(IEnumerable<UserId> users, DateTimeOffset now)
    {
        var added = new List<UserId>();
        foreach (var user in users.Distinct())
        {
            if (!_members.Exists(member => member.UserId == user))
            {
                _members.Add(new GroupMember(Id, user));
                added.Add(user);
            }
        }

        UpdatedAt = now;
        return added;
    }

    /// <summary>Removes the users in the group; the ones removed are returned.</summary>
    public IReadOnlyList<UserId> RemoveMembers(IEnumerable<UserId> users, DateTimeOffset now)
    {
        var removed = new List<UserId>();
        foreach (var user in users.Distinct())
        {
            if (_members.Find(member => member.UserId == user) is { } member)
            {
                _members.Remove(member);
                removed.Add(user);
            }
        }

        UpdatedAt = now;
        return removed;
    }

    /// <summary>Makes the members exactly the users given; the users whose membership changed are returned.</summary>
    public IReadOnlyList<UserId> ReplaceMembers(IEnumerable<UserId> users, DateTimeOffset now)
    {
        var wanted = users.ToHashSet();
        var removed = RemoveMembers(_members.Select(member => member.UserId).Where(user => !wanted.Contains(user)).ToList(), now);
        var added = AddMembers(wanted, now);
        return [.. removed, .. added];
    }

    /// <summary>
    /// Maps the group to roles in workspaces, replacing the mapping before; owner is not a role a group grants. The
    /// workspaces of the old mapping and the new are returned, whose memberships may change.
    /// </summary>
    public Result<IReadOnlyList<WorkspaceId>> MapRoles(IEnumerable<(WorkspaceId Workspace, WorkspaceRole Role)> roles, DateTimeOffset now)
    {
        var wanted = roles.ToList();
        if (wanted.Exists(role => role.Role == WorkspaceRole.Owner))
        {
            return new ValidationError("roles", "A group grants admin, editor or viewer; a workspace's owner is a person.");
        }

        if (wanted.Select(role => role.Workspace).Distinct().Count() != wanted.Count)
        {
            return new ValidationError("roles", "Map a group to one role in each workspace.");
        }

        var touched = _roles.Select(role => role.WorkspaceId).Concat(wanted.Select(role => role.Workspace)).Distinct().ToList();

        // A row kept is changed in place, so that a workspace mapped again is not a row removed and added under one key.
        _roles.RemoveAll(role => !wanted.Exists(candidate => candidate.Workspace == role.WorkspaceId));
        foreach (var (workspace, role) in wanted)
        {
            if (_roles.Find(candidate => candidate.WorkspaceId == workspace) is { } kept)
            {
                kept.Role = role;
            }
            else
            {
                _roles.Add(new GroupWorkspaceRole(Id, workspace, role));
            }
        }

        UpdatedAt = now;
        return touched;
    }
}
