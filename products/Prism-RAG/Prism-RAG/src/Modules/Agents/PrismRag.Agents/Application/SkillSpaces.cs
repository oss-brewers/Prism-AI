using PrismRag.Abstractions.Access;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Skills;
using PrismRag.Identity.Contracts;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Application;

/// <summary>
/// The skill spaces of a workspace (FR-TOOL-030): made over a folder of the file manager, renamed, described, deleted,
/// indexed again on demand; their skills listed, read and searched. A space is indexed when it is made.
/// </summary>
internal sealed class SkillSpaces(AgentsDbContext context, IWorkspaceContext workspace, IFileTree files, SkillIndexer indexer, TimeProvider timeProvider)
{
    public static readonly Error NotFound = Error.NotFound(AgentsErrors.SkillSpaceNotFound, "There is no such skill space in the workspace.");

    public static readonly Error SkillMissing = Error.NotFound(AgentsErrors.SkillNotFound, "The skill space has no skill of that name.");

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<SkillSpaceDto>> ListAsync(CancellationToken cancellationToken) =>
        [.. (await context.SkillSpaces.AsNoTracking().OrderBy(space => space.Name).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(Dto)];

    public async Task<Result<SkillSpaceDto>> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await context.SkillSpaces.AsNoTracking().FirstOrDefaultAsync(space => space.Id == id, cancellationToken).ConfigureAwait(false) is { } space ? Dto(space) : NotFound;

    public async Task<Result<SkillSpaceDto>> CreateAsync(CreateSkillSpaceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.Current is not { } current || workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A skill space is made by a user in a workspace.");
        }

        var failures = new List<KeyValuePair<string, string>>();
        var name = request.Name?.Trim() ?? string.Empty;
        CheckName(name, failures);
        CheckDescription(request.Description, failures);
        if (failures.Count == 0 && (await files.FolderAsync(request.FolderId, cancellationToken).ConfigureAwait(false)).IsFailure)
        {
            failures.Add(new("folderId", "The folder is not in the workspace's file manager."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, AgentsErrors.SkillSpaceInvalid);
        }

        if (await context.SkillSpaces.AnyAsync(space => space.Name == name, cancellationToken).ConfigureAwait(false))
        {
            return Error.Conflict(AgentsErrors.SkillSpaceNameTaken, $"The workspace has a skill space called '{name}'.");
        }

        var now = timeProvider.GetUtcNow();
        var created = new SkillSpace(new IdFactory(timeProvider).NewGuid(), current, name, request.FolderId, user, now);
        created.Describe(request.Description, now);
        context.SkillSpaces.Add(created);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await indexer.IndexAsync(created, cancellationToken).ConfigureAwait(false);
        return Dto(created);
    }

    public async Task<Result<SkillSpaceDto>> UpdateAsync(Guid id, UpdateSkillSpaceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.SkillSpaces.FirstOrDefaultAsync(space => space.Id == id, cancellationToken).ConfigureAwait(false) is not { } space)
        {
            return NotFound;
        }

        var failures = new List<KeyValuePair<string, string>>();
        var name = request.Name?.Trim();
        if (name is not null)
        {
            CheckName(name, failures);
        }

        CheckDescription(request.Description, failures);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, AgentsErrors.SkillSpaceInvalid);
        }

        var now = timeProvider.GetUtcNow();
        if (name is not null && name != space.Name)
        {
            if (await context.SkillSpaces.AnyAsync(other => other.Name == name && other.Id != id, cancellationToken).ConfigureAwait(false))
            {
                return Error.Conflict(AgentsErrors.SkillSpaceNameTaken, $"The workspace has a skill space called '{name}'.");
            }

            space.Rename(name, now);
        }

        if (request.Description is not null)
        {
            space.Describe(request.Description, now);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(space);
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await context.SkillSpaces.FirstOrDefaultAsync(space => space.Id == id, cancellationToken).ConfigureAwait(false) is not { } space)
        {
            return NotFound;
        }

        context.SkillSpaces.Remove(space);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result<SkillSpaceDto>> ReindexAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await context.SkillSpaces.FirstOrDefaultAsync(space => space.Id == id, cancellationToken).ConfigureAwait(false) is not { } space)
        {
            return NotFound;
        }

        await indexer.IndexAsync(space, cancellationToken).ConfigureAwait(false);
        return Dto(space);
    }

    public async Task<Result<IReadOnlyList<SkillDto>>> SkillsAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await context.SkillSpaces.AnyAsync(space => space.Id == id, cancellationToken).ConfigureAwait(false))
        {
            return NotFound;
        }

        var skills = await context.Skills.AsNoTracking().Where(skill => skill.SpaceId == id).OrderBy(skill => skill.Name).ToListAsync(cancellationToken).ConfigureAwait(false);
        return skills.Select(skill => SkillDto(skill)).ToList();
    }

    public async Task<Result<SkillDto>> SkillAsync(Guid id, string name, CancellationToken cancellationToken)
    {
        if (await context.SkillSpaces.AsNoTracking().FirstOrDefaultAsync(space => space.Id == id, cancellationToken).ConfigureAwait(false) is not { } space)
        {
            return NotFound;
        }

        if (await context.Skills.AsNoTracking().FirstOrDefaultAsync(skill => skill.SpaceId == id && skill.Name == name, cancellationToken).ConfigureAwait(false) is not { } skill)
        {
            return SkillMissing;
        }

        var text = await indexer.ReadAsync(space.FolderId, Descriptor(skill).PathOf(SkillDocument.FileName), cancellationToken).ConfigureAwait(false);
        return SkillDto(skill) with { Instructions = text is null ? null : SkillDocument.Body(text).Trim() };
    }

    /// <summary>The descriptor of an indexed skill, as the skills source of an Agent node takes it.</summary>
    public static SkillDescriptor Descriptor(IndexedSkill skill)
    {
        ArgumentNullException.ThrowIfNull(skill);
        return new SkillDescriptor(skill.SpaceId, skill.Name, skill.Description, skill.Folder)
        {
            Resources = skill.Resources,
            Scripts = skill.Scripts,
            License = skill.License,
            Compatibility = skill.Compatibility,
        };
    }

    private static SkillDto SkillDto(IndexedSkill skill) =>
        new(skill.SpaceId, skill.Name, skill.Description, skill.Folder, skill.Resources, skill.Scripts) { License = skill.License, Compatibility = skill.Compatibility };

    private static SkillSpaceDto Dto(SkillSpace space) => new(space.Id, space.Name, space.FolderId, space.SkillCount, space.CreatedAt, space.UpdatedAt)
    {
        Description = space.Description,
        IndexedAt = space.IndexedAt,
        Issues = JsonSerializer.Deserialize<List<SkillIndexIssueDto>>(space.IndexIssues, _json) ?? [],
    };

    private static void CheckName(string name, List<KeyValuePair<string, string>> failures)
    {
        if (name.Length is 0 or > SkillSpace.MaximumNameLength)
        {
            failures.Add(new("name", $"A name has 1 to {SkillSpace.MaximumNameLength} characters."));
        }
    }

    private static void CheckDescription(string? description, List<KeyValuePair<string, string>> failures)
    {
        if (description is { Length: > SkillSpace.MaximumDescriptionLength })
        {
            failures.Add(new("description", $"A description has at most {SkillSpace.MaximumDescriptionLength} characters."));
        }
    }
}

/// <summary>
/// Indexes a skill space (FR-TOOL-030): every <c>SKILL.md</c> under the space's folder makes the folder it is in a skill.
/// The skill's name and description come from the file's front matter and must meet the skill format's rules; the files
/// beside it, in its folder and below, are its resources (texts an agent may read) and its scripts (Python or JavaScript
/// an agent may run in the sandbox). What cannot be taken — a skill without a valid name or description, a name another
/// skill of the space has, a file too large or of another kind — is left out and recorded with the reason.
/// </summary>
internal sealed class SkillIndexer(AgentsDbContext context, IFileTree files, TimeProvider timeProvider)
{
    /// <summary>The largest <c>SKILL.md</c> read, in bytes.</summary>
    public const long MaximumInstructionsBytes = 256 * 1024;

    /// <summary>The largest resource or script an agent may read, in bytes.</summary>
    public const long MaximumFileBytes = 1024 * 1024;

    /// <summary>The most skills one space holds.</summary>
    public const int MaximumSkills = 500;

    /// <summary>The extensions of the files a skill's resources may have.</summary>
    public static readonly IReadOnlySet<string> ResourceExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".txt", ".json", ".yaml", ".yml", ".csv", ".tsv", ".xml", ".html", ".htm", ".sql", ".ini", ".toml",
    };

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>Indexes the space again: its skills are replaced by what its folder holds now.</summary>
    public async Task IndexAsync(SkillSpace space, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(space);
        var issues = new List<SkillIndexIssueDto>();
        var found = new List<IndexedSkill>();
        var listed = await files.FilesAsync(space.FolderId, cancellationToken).ConfigureAwait(false);
        if (listed.IsFailure)
        {
            issues.Add(new SkillIndexIssueDto(string.Empty, "The space's folder is no longer in the file manager."));
        }
        else
        {
            found.AddRange(await ReadSkillsAsync(space, listed.Value, issues, cancellationToken).ConfigureAwait(false));
        }

        await context.Skills.Where(skill => skill.SpaceId == space.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        context.Skills.AddRange(found);
        space.Indexed(found.Count, JsonSerializer.Serialize(issues, _json), timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The text of a file of a space's folder by its path, or null when there is none or it is too large.</summary>
    public async Task<string?> ReadAsync(Guid folder, string path, CancellationToken cancellationToken)
    {
        var listed = await files.FilesAsync(folder, cancellationToken).ConfigureAwait(false);
        if (listed.IsFailure || listed.Value.FirstOrDefault(entry => entry.Path == path) is not { } entry || entry.SizeBytes > MaximumFileBytes)
        {
            return null;
        }

        return await TextAsync(entry.FileId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<IndexedSkill>> ReadSkillsAsync(SkillSpace space, IReadOnlyList<FileTreeEntry> entries, List<SkillIndexIssueDto> issues, CancellationToken cancellationToken)
    {
        var skills = new List<IndexedSkill>();
        var ids = new IdFactory(timeProvider);
        var documents = entries.Where(entry => string.Equals(FileName(entry.Path), SkillDocument.FileName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.Path.Count(character => character == '/')).ThenBy(entry => entry.Path, StringComparer.Ordinal).ToList();
        var folders = documents.Select(document => FolderOf(document.Path)).ToList();
        foreach (var document in documents)
        {
            var folder = FolderOf(document.Path);
            if (skills.Count >= MaximumSkills)
            {
                issues.Add(new SkillIndexIssueDto(document.Path, $"A space holds at most {MaximumSkills} skills."));
                continue;
            }

            if (document.SizeBytes > MaximumInstructionsBytes)
            {
                issues.Add(new SkillIndexIssueDto(document.Path, $"A {SkillDocument.FileName} has at most {MaximumInstructionsBytes / 1024} KiB."));
                continue;
            }

            var text = await TextAsync(document.FileId, cancellationToken).ConfigureAwait(false);
            var front = SkillDocument.FrontMatter(text);
            var name = front.TryGetValue("name", out var given) ? given.Trim() : string.Empty;
            var description = front.TryGetValue("description", out var said) ? said.Trim() : string.Empty;
            if (!AgentSkillFrontmatter.ValidateName(name, out var nameProblem))
            {
                issues.Add(new SkillIndexIssueDto(document.Path, $"The front matter's name is not valid: {nameProblem}"));
                continue;
            }

            if (!AgentSkillFrontmatter.ValidateDescription(description, out var descriptionProblem))
            {
                issues.Add(new SkillIndexIssueDto(document.Path, $"The front matter's description is not valid: {descriptionProblem}"));
                continue;
            }

            if (skills.Any(skill => skill.Name == name))
            {
                issues.Add(new SkillIndexIssueDto(document.Path, $"Another skill of the space is named '{name}'."));
                continue;
            }

            var skill = new IndexedSkill(ids.NewGuid(), space.WorkspaceId, space.Id, name, description, folder)
            {
                License = front.TryGetValue("license", out var license) && license.Length > 0 ? license : null,
                Compatibility = front.TryGetValue("compatibility", out var compatibility) && compatibility.Length > 0 ? compatibility : null,
            };

            // The files of the skill's folder and below, but not those of a skill folder nested within it: each file belongs
            // to the skill whose folder is the nearest above it.
            var prefix = folder.Length == 0 ? string.Empty : folder + "/";
            foreach (var entry in entries.Where(entry => entry.FileId != document.FileId && OwnerOf(entry.Path, folders) == folder && !documents.Any(other => other.FileId == entry.FileId)))
            {
                var relative = entry.Path[prefix.Length..];

                if (entry.SizeBytes > MaximumFileBytes)
                {
                    issues.Add(new SkillIndexIssueDto(entry.Path, $"A file of a skill has at most {MaximumFileBytes / 1024 / 1024} MiB."));
                }
                else if (SkillScripts.LanguageOf(relative) is not null)
                {
                    skill.Scripts.Add(relative);
                }
                else if (ResourceExtensions.Contains(Path.GetExtension(relative)))
                {
                    skill.Resources.Add(relative);
                }
                else
                {
                    issues.Add(new SkillIndexIssueDto(entry.Path, "The file is neither a text resource nor a Python or JavaScript script, so an agent cannot use it."));
                }
            }

            skills.Add(skill);
        }

        return skills;
    }

    private async Task<string> TextAsync(Guid file, CancellationToken cancellationToken)
    {
        var opened = await files.OpenAsync(file, cancellationToken).ConfigureAwait(false);
        if (opened.IsFailure)
        {
            return string.Empty;
        }

        var stream = opened.Value;
        await using (stream.ConfigureAwait(false))
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static string FileName(string path) => path[(path.LastIndexOf('/', StringComparison.Ordinal) + 1)..];

    // The skill folder a file belongs to: the deepest one above it, or null when none is.
    private static string? OwnerOf(string path, List<string> folders) =>
        folders.Where(folder => folder.Length == 0 || path.StartsWith(folder + "/", StringComparison.Ordinal)).OrderByDescending(folder => folder.Length).FirstOrDefault();

    private static string FolderOf(string path) => path.LastIndexOf('/', StringComparison.Ordinal) is var slash and >= 0 ? path[..slash] : string.Empty;
}

/// <summary>
/// The search of skills (FR-TOOL-030): the indexed skills of the workspace's spaces, or of the spaces named, ranked by how
/// many words of the query their names, descriptions and folders hold — a word in the name counting most, the whole name
/// most of all.
/// </summary>
internal sealed class SkillSearch(AgentsDbContext context)
{
    /// <summary>The most hits a search answers.</summary>
    public const int MaximumTop = 50;

    public async Task<Result<IReadOnlyList<SkillHitDto>>> SearchAsync(string? query, IReadOnlyList<Guid> spaces, int top, CancellationToken cancellationToken)
    {
        var words = Words(query ?? string.Empty);
        if (words.Count == 0)
        {
            return new ValidationError([new("q", "Give the words to search for.")], AgentsErrors.SkillSpaceInvalid);
        }

        if (top is < 1 or > MaximumTop)
        {
            return new ValidationError([new("top", $"Ask for 1 to {MaximumTop} hits.")], AgentsErrors.SkillSpaceInvalid);
        }

        var names = await context.SkillSpaces.AsNoTracking()
            .Where(space => spaces.Count == 0 || spaces.Contains(space.Id))
            .ToDictionaryAsync(space => space.Id, space => space.Name, cancellationToken).ConfigureAwait(false);
        var ids = names.Keys.ToList();
        var skills = await context.Skills.AsNoTracking().Where(skill => ids.Contains(skill.SpaceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var whole = string.Join(' ', words);
        return skills
            .Select(skill => (Skill: skill, Score: Score(skill, words, whole)))
            .Where(hit => hit.Score > 0)
            .OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Skill.Name, StringComparer.Ordinal).ThenBy(hit => names[hit.Skill.SpaceId], StringComparer.Ordinal)
            .Take(top)
            .Select(hit => new SkillHitDto(hit.Skill.SpaceId, names[hit.Skill.SpaceId], hit.Skill.Name, hit.Skill.Description, hit.Score))
            .ToList();
    }

    /// <summary>The score of a skill for the words of a query.</summary>
    public static double Score(IndexedSkill skill, IReadOnlyList<string> words, string whole)
    {
        ArgumentNullException.ThrowIfNull(skill);
        ArgumentNullException.ThrowIfNull(words);
        var name = Words(skill.Name.Replace('-', ' '));
        var description = Words(skill.Description);
        var folder = Words(skill.Folder.Replace('/', ' ').Replace('-', ' '));
        var score = 0.0;
        foreach (var word in words)
        {
            score += name.Contains(word) ? 3 : name.Any(part => part.StartsWith(word, StringComparison.Ordinal)) ? 2 : 0;
            score += description.Contains(word) ? 1 : description.Any(part => part.StartsWith(word, StringComparison.Ordinal)) ? 0.5 : 0;
            score += folder.Contains(word) ? 0.5 : 0;
        }

        return string.Equals(string.Join(' ', name), whole, StringComparison.Ordinal) ? score + 5 : score;
    }

    /// <summary>The words of a text: its runs of letters and digits, in lower case.</summary>
    public static IReadOnlyList<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var words = new List<string>();
        var current = new StringBuilder();
        foreach (var character in text)
        {
            if (char.IsLetterOrDigit(character))
            {
                current.Append(char.ToLowerInvariant(character));
            }
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words;
    }
}

/// <summary>
/// The skill spaces as an Agent node reads them (<see cref="ISkillSpaceReader"/>): the indexed skills of the spaces of the
/// run's workspace, and the text of a file of a space's folder.
/// </summary>
internal sealed class SkillSpaceReader(AgentsDbContext context, SkillIndexer indexer) : ISkillSpaceReader
{
    public async Task<IReadOnlyList<SkillDescriptor>> ListAsync(IReadOnlyList<Guid> spaces, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spaces);
        var ids = spaces.ToList();
        var skills = await context.Skills.AsNoTracking().Where(skill => ids.Contains(skill.SpaceId)).ToListAsync(cancellationToken).ConfigureAwait(false);

        // In the order the spaces are given, then by name.
        return [.. skills.OrderBy(skill => ids.IndexOf(skill.SpaceId)).ThenBy(skill => skill.Name, StringComparer.Ordinal).Select(SkillSpaces.Descriptor)];
    }

    public async Task<string?> ReadAsync(Guid space, string path, CancellationToken cancellationToken)
    {
        var folder = await context.SkillSpaces.AsNoTracking().Where(candidate => candidate.Id == space).Select(candidate => (Guid?)candidate.FolderId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return folder is { } id ? await indexer.ReadAsync(id, path, cancellationToken).ConfigureAwait(false) : null;
    }
}
