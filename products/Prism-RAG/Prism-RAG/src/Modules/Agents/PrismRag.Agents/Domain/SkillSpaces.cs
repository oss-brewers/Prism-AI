using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Domain;

/// <summary>
/// A skill space (FR-TOOL-030): a folder of the file manager whose skills are indexed, searchable and attachable to an
/// Agent node. The folder stays the file manager's; the space keeps its name, its description, and what its last indexing
/// found and could not take. Its skills are <see cref="IndexedSkill"/> rows, replaced at each indexing.
/// </summary>
internal sealed class SkillSpace : IWorkspaceOwned
{
    public const int MaximumNameLength = 100;

    public const int MaximumDescriptionLength = 1000;

    public SkillSpace(Guid id, WorkspaceId workspaceId, string name, Guid folderId, UserId createdBy, DateTimeOffset now)
    {
        Id = id;
        WorkspaceId = workspaceId;
        Name = name;
        FolderId = folderId;
        CreatedBy = createdBy;
        CreatedAt = Agent.Stored(now);
        UpdatedAt = CreatedAt;
    }

    private SkillSpace()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    /// <summary>The folder of the file manager.</summary>
    public Guid FolderId { get; private set; }

    public int SkillCount { get; private set; }

    public DateTimeOffset? IndexedAt { get; private set; }

    /// <summary>What the last indexing could not take, a JSON array of path and message.</summary>
    public string IndexIssues { get; private set; } = "[]";

    public UserId CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public void Rename(string name, DateTimeOffset now)
    {
        Name = name;
        UpdatedAt = Agent.Stored(now);
    }

    public void Describe(string? description, DateTimeOffset now)
    {
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        UpdatedAt = Agent.Stored(now);
    }

    public void Indexed(int skills, string issues, DateTimeOffset now)
    {
        SkillCount = skills;
        IndexIssues = issues;
        IndexedAt = Agent.Stored(now);
    }
}

/// <summary>A skill of a skill space, as its last indexing read it from the skill's <c>SKILL.md</c> and folder.</summary>
internal sealed class IndexedSkill : IWorkspaceOwned
{
    public const int MaximumNameLength = 64;

    public const int MaximumDescriptionLength = 1024;

    public IndexedSkill(Guid id, WorkspaceId workspaceId, Guid spaceId, string name, string description, string folder)
    {
        Id = id;
        WorkspaceId = workspaceId;
        SpaceId = spaceId;
        Name = name;
        Description = description;
        Folder = folder;
    }

    private IndexedSkill()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public Guid SpaceId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    /// <summary>The path of the skill's folder under the space's folder; empty for the space's folder.</summary>
    public string Folder { get; private set; } = string.Empty;

    public List<string> Resources { get; set; } = [];

    public List<string> Scripts { get; set; } = [];

    public string? License { get; set; }

    public string? Compatibility { get; set; }
}
