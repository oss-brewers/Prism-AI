using System.Text.RegularExpressions;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;

namespace PrismRag.Templates.Domain;

/// <summary>
/// A tenant's template (L02, section 4; L04, section 6): its draft, and the numbers of its latest and current published
/// versions. Built-in templates are not rows: they ship in the module and are read from it.
/// </summary>
internal sealed partial class Template : AggregateRoot<Guid>, IWorkspaceOwned
{
    public const int MaximumNameLength = 64;

    public const int MaximumDescriptionLength = 2000;

    public const string TenantSharing = "tenant";

    private Template(Guid id)
        : base(id)
    {
        Kind = string.Empty;
        Name = string.Empty;
        OwnerSubject = string.Empty;
        Sharing = TenantSharing;
    }

    public WorkspaceId WorkspaceId { get; private set; }

    /// <summary>The kind's wire name.</summary>
    public string Kind { get; private set; }

    public string Name { get; private set; }

    public string? Description { get; private set; }

    public string OwnerSubject { get; private set; }

    public string Sharing { get; private set; }

    /// <summary>The draft as the author wrote it, as JSON.</summary>
    public string? Draft { get; private set; }

    public string? DraftHash { get; private set; }

    public string? DraftUpdatedBy { get; private set; }

    public DateTimeOffset? DraftUpdatedAt { get; private set; }

    public int? LatestVersion { get; private set; }

    /// <summary>What a reference without a version resolves to.</summary>
    public int? CurrentVersion { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Whether a name is one a tenant's template may have: lower case words joined by hyphens, at most 64 characters.</summary>
    public static bool IsTenantName(string? name) => name is { Length: > 0 and <= MaximumNameLength } && NamePattern().IsMatch(name);

    public static Template Create(Guid id, WorkspaceId workspace, TemplateKind kind, string name, string owner, DateTimeOffset now) => new(id)
    {
        WorkspaceId = workspace,
        Kind = kind.ToWire(),
        Name = name,
        OwnerSubject = owner,
        CreatedAt = now,
        UpdatedAt = now,
    };

    /// <summary>Saves a draft if the stored one is still the one the caller started from.</summary>
    /// <returns>False when the draft changed since <paramref name="baseHash"/>.</returns>
    public bool SaveDraft(string? baseHash, string draft, string hash, string? description, string by, DateTimeOffset now)
    {
        if (!string.Equals(DraftHash, baseHash, StringComparison.Ordinal))
        {
            return false;
        }

        Draft = draft;
        DraftHash = hash;
        DraftUpdatedBy = by;
        DraftUpdatedAt = now;
        Description = description is { Length: > MaximumDescriptionLength } ? description[..MaximumDescriptionLength] : description;
        UpdatedAt = now;
        return true;
    }

    /// <summary>Publishes a version after the latest: it becomes the latest and the current one.</summary>
    public TemplateVersion Publish(Guid versionId, string identity, string document, string source, string refs, string? notes, string by, DateTimeOffset now)
    {
        var number = (LatestVersion ?? 0) + 1;
        var version = TemplateVersion.Create(versionId, WorkspaceId, Id, number, identity, document, source, refs, notes, by, now);
        LatestVersion = number;
        CurrentVersion = number;
        UpdatedAt = now;
        AddDomainEvent(new TemplateVersionPublished(WorkspaceId, Id, Kind, Name, number, versionId, identity, now));
        return version;
    }

    /// <summary>Makes a published version the one a reference without a version resolves to.</summary>
    public void SetCurrent(int number, DateTimeOffset now)
    {
        CurrentVersion = number;
        UpdatedAt = now;
    }

    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}

/// <summary>
/// A published version: the resolved document, its identity and what it pinned. Immutable but for its state, which the
/// database's trigger enforces.
/// </summary>
internal sealed class TemplateVersion : IWorkspaceOwned
{
    private TemplateVersion()
    {
        Identity = string.Empty;
        Document = string.Empty;
        Source = string.Empty;
        Refs = string.Empty;
        State = TemplateWire.Published;
        PublishedBy = string.Empty;
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public Guid TemplateId { get; private set; }

    public int Number { get; private set; }

    /// <summary>The SHA-256 of the canonical resolved document, lower-case hexadecimal.</summary>
    public string Identity { get; private set; }

    /// <summary>The resolved document, as JSON.</summary>
    public string Document { get; private set; }

    /// <summary>The document as the author wrote it, as JSON.</summary>
    public string Source { get; private set; }

    /// <summary>What it pinned, as JSON.</summary>
    public string Refs { get; private set; }

    public string State { get; private set; }

    public string? Notes { get; private set; }

    public string PublishedBy { get; private set; }

    public DateTimeOffset PublishedAt { get; private set; }

    public DateTimeOffset? RetiredAt { get; private set; }

    public bool IsRetired => State == TemplateWire.Retired;

    public static TemplateVersion Create(Guid id, WorkspaceId workspace, Guid template, int number, string identity, string document, string source, string refs, string? notes, string by, DateTimeOffset now) => new()
    {
        Id = id,
        WorkspaceId = workspace,
        TemplateId = template,
        Number = number,
        Identity = identity,
        Document = document,
        Source = source,
        Refs = refs,
        Notes = notes,
        PublishedBy = by,
        PublishedAt = now,
    };

    public void Retire(DateTimeOffset now)
    {
        State = TemplateWire.Retired;
        RetiredAt = now;
    }

    public void Restore()
    {
        State = TemplateWire.Published;
        RetiredAt = null;
    }
}

/// <summary>A version was published; it becomes <see cref="TemplatePublished"/> in the outbox.</summary>
internal sealed record TemplateVersionPublished(WorkspaceId Workspace, Guid Template, string Kind, string Name, int Version, Guid VersionId, string Identity, DateTimeOffset OccurredAt) : IDomainEvent;
