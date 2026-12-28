using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Domain;

/// <summary>The names of files and folders: 1 to 255 characters, none of them a path separator, unique in their folder whatever their case.</summary>
internal static class ItemNames
{
    /// <summary>The longest name.</summary>
    public const int MaximumLength = 255;

    /// <summary>The name trimmed, or the problem with it.</summary>
    public static Result<string> Check(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        return trimmed.Length is 0 or > MaximumLength || trimmed.IndexOfAny(['/', '\\']) >= 0 || trimmed is "." or ".."
            ? new ValidationError([new("name", $"A name has 1 to {MaximumLength} characters and no slash, and is not . or ..")], FileErrorCodes.Invalid)
            : trimmed;
    }

    /// <summary>The key a name is unique by in its folder.</summary>
    public static string KeyOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Trim().ToUpperInvariant();
    }
}

/// <summary>
/// A folder of the workspace's file manager (design document 02, section 4.3; FR-FILE-001). Its path is the ids of the
/// folders from the root down to it, each between slashes, so that its descendants are the folders whose path starts with its.
/// </summary>
internal sealed class Folder : ITenantOwned
{
    private Folder()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public Guid? ParentId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string NameKey { get; private set; } = string.Empty;

    /// <summary><c>/{root id}/…/{own id}/</c>.</summary>
    public string Path { get; private set; } = string.Empty;

    public string CreatedBy { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Result<Folder> Create(Guid id, TenantId workspace, Folder? parent, string name, string createdBy, DateTimeOffset now)
    {
        var checkedName = ItemNames.Check(name);
        if (checkedName.IsFailure)
        {
            return checkedName.Error;
        }

        var at = Times.Stored(now);
        return new Folder
        {
            Id = id,
            TenantId = workspace,
            ParentId = parent?.Id,
            Name = checkedName.Value,
            NameKey = ItemNames.KeyOf(checkedName.Value),
            Path = $"{parent?.Path ?? "/"}{id:N}/",
            CreatedBy = createdBy,
            CreatedAt = at,
            UpdatedAt = at,
        };
    }

    public Result Rename(string name, DateTimeOffset now)
    {
        var checkedName = ItemNames.Check(name);
        if (checkedName.IsFailure)
        {
            return checkedName.Error;
        }

        Name = checkedName.Value;
        NameKey = ItemNames.KeyOf(checkedName.Value);
        UpdatedAt = Times.Stored(now);
        return Result.Success();
    }

    /// <summary>Whether a folder is this one or lies within it.</summary>
    public bool Contains(Folder other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return other.Path.StartsWith(Path, StringComparison.Ordinal);
    }

    /// <summary>Moves under another folder, or to the root; the caller moves the paths of the folders within it.</summary>
    public void MoveTo(Folder? parent, DateTimeOffset now)
    {
        ParentId = parent?.Id;
        Path = $"{parent?.Path ?? "/"}{Id:N}/";
        UpdatedAt = Times.Stored(now);
    }

    /// <summary>A folder within one that moved takes its new path: the part of its path that was the moved folder's is replaced.</summary>
    public void Rebase(string oldPrefix, string newPrefix)
    {
        ArgumentNullException.ThrowIfNull(oldPrefix);
        ArgumentNullException.ThrowIfNull(newPrefix);
        if (Path.StartsWith(oldPrefix, StringComparison.Ordinal))
        {
            Path = newPrefix + Path[oldPrefix.Length..];
        }
    }

    public FolderDto ToDto() => new(Id, Name, ParentId, CreatedAt);
}

/// <summary>
/// A file of the workspace's file manager (design document 02, section 4.3; FR-FILE-001…006): a name in a folder for a
/// stored blob, which it holds a reference to. Linking it to a dataset makes a document that shares the blob.
/// </summary>
internal sealed class StoredFile : ITenantOwned
{
    private StoredFile()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public Guid? FolderId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string NameKey { get; private set; } = string.Empty;

    public Guid BlobId { get; private set; }

    public long SizeBytes { get; private set; }

    public string MediaType { get; private set; } = string.Empty;

    /// <summary><c>upload</c> or <c>url</c>.</summary>
    public string Source { get; private set; } = "upload";

    public string? SourceUrl { get; private set; }

    public string CreatedBy { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Result<StoredFile> Create(Guid id, TenantId workspace, Guid? folder, Blob blob, string name, string source, string? sourceUrl, string createdBy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(blob);
        var checkedName = ItemNames.Check(name);
        if (checkedName.IsFailure)
        {
            return checkedName.Error;
        }

        var at = Times.Stored(now);
        return new StoredFile
        {
            Id = id,
            TenantId = workspace,
            FolderId = folder,
            Name = checkedName.Value,
            NameKey = ItemNames.KeyOf(checkedName.Value),
            BlobId = blob.Id,
            SizeBytes = blob.SizeBytes,
            MediaType = blob.MediaType,
            Source = source,
            SourceUrl = sourceUrl,
            CreatedBy = createdBy,
            CreatedAt = at,
            UpdatedAt = at,
        };
    }

    public Result Rename(string name, DateTimeOffset now)
    {
        var checkedName = ItemNames.Check(name);
        if (checkedName.IsFailure)
        {
            return checkedName.Error;
        }

        Name = checkedName.Value;
        NameKey = ItemNames.KeyOf(checkedName.Value);
        UpdatedAt = Times.Stored(now);
        return Result.Success();
    }

    public void MoveTo(Guid? folder, DateTimeOffset now)
    {
        FolderId = folder;
        UpdatedAt = Times.Stored(now);
    }

    public FileDto ToDto(IReadOnlyList<FileLink> links) => new(Id, Name, FolderId, SizeBytes, MediaType, Source, SourceUrl is { } url ? new Uri(url) : null, links, CreatedAt, UpdatedAt);
}
