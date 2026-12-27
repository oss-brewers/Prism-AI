using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Domain;
using PrismRag.Templates.Infrastructure;

namespace PrismRag.Templates.Skills;

/// <summary>The built-in skills, read once from the module's resources (L04, section 7; C4.6).</summary>
internal sealed class BuiltInSkills
{
    public const string Prefix = "builtin/";

    private const string ResourcePrefix = "PrismRag.Templates.BuiltinSkills/";

    private readonly Lazy<IReadOnlyDictionary<string, SkillPackage>> _all = new(Load);

    /// <summary>The built-in skills by name, <c>builtin/…</c>.</summary>
    public IReadOnlyDictionary<string, SkillPackage> All => _all.Value;

    private static Dictionary<string, SkillPackage> Load()
    {
        var assembly = typeof(BuiltInSkills).Assembly;
        var files = assembly.GetManifestResourceNames().Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Select(name => (Resource: name, Relative: name[ResourcePrefix.Length..]))
            .GroupBy(entry => entry.Relative[..entry.Relative.IndexOf('/', StringComparison.Ordinal)], StringComparer.Ordinal);
        var result = new Dictionary<string, SkillPackage>(StringComparer.Ordinal);
        foreach (var skill in files)
        {
            var contents = skill.Select(entry =>
            {
                using var stream = assembly.GetManifestResourceStream(entry.Resource)!;
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                return new SkillFileContent(entry.Relative[(skill.Key.Length + 1)..], memory.ToArray());
            }).ToList();
            var package = SkillPackage.Read(Prefix + skill.Key, contents);
            result[Prefix + skill.Key] = package.IsSuccess
                ? package.Value
                : throw new InvalidOperationException($"The built-in skill {skill.Key} is not valid: {package.Error.Message}");
        }

        return result;
    }
}

/// <summary>A skill reference resolved to a version.</summary>
/// <param name="Name">The skill's name.</param>
/// <param name="Version">The version.</param>
/// <param name="Label">The version's label.</param>
/// <param name="HasScripts">Whether the version has scripts.</param>
/// <param name="BuiltIn">The built-in package, for a built-in skill.</param>
/// <param name="SkillId">The tenant skill's id, for a tenant's skill.</param>
internal sealed record ResolvedSkill(string Name, string Version, string? Label, bool HasScripts, SkillPackage? BuiltIn, Guid? SkillId);

/// <summary>
/// The skill library (L06, section 5; C4.6): putting a version (the path rules, <c>SKILL.md</c>, the version as a hash over
/// the files), searching, resolving a reference, reading a version and its files, and building a prompt within a budget.
/// A tenant reads its own skills and the built-in ones.
/// </summary>
internal sealed class SkillLibrary(TemplatesDbContext context, BuiltInSkills builtIn, IKnowledgeContext caller, IServiceProvider services, TimeProvider clock) : ISkillLibrary
{
    private static readonly ConcurrentDictionary<(string Name, string Version, int Budget), SkillPrompt> _prompts = new();

    public static Error NotFound { get; } = Error.NotFound(SkillErrorCodes.NotFound, "No skill, version or file of that name that you can read.");

    private string Subject => caller.Principal?.Subject ?? caller.User?.ToString() ?? "system";

    public async Task<SkillListResponse> ListAsync(string? query, int limit, CancellationToken cancellationToken)
    {
        limit = Math.Clamp(limit, 1, 200);
        var rows = context.Skills.AsNoTracking().Where(skill => skill.LatestVersion != null);
        if (!string.IsNullOrWhiteSpace(query))
        {
            rows = rows.Where(skill => skill.Search!.Matches(EF.Functions.PlainToTsQuery("simple", query)));
        }

        var own = await rows.OrderBy(skill => skill.Name).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = own.Select(skill => skill.Id).ToList();
        var versions = await context.SkillVersions.AsNoTracking().Where(version => ids.Contains(version.SkillId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var items = builtIn.All.Values
            .Where(package => string.IsNullOrWhiteSpace(query) || package.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || package.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(package => package.Name, StringComparer.Ordinal)
            .Select(package => new SkillSummaryResponse(package.Name, package.Description, "sha256:" + package.Version, null, package.HasScripts, true))
            .Concat(own.Select(skill =>
            {
                var latest = versions.FirstOrDefault(version => version.SkillId == skill.Id && version.Version == skill.LatestVersion);
                return new SkillSummaryResponse(skill.Name, skill.Description, "sha256:" + skill.LatestVersion, latest?.Label, latest?.HasScripts ?? false, false);
            }))
            .Take(limit).ToList();
        return new SkillListResponse(items);
    }

    /// <summary>Puts a version of a tenant's skill (L06, section 5.1); the same files give the version they gave before.</summary>
    public async Task<Result<SkillVersionResponse>> PutVersionAsync(string name, IReadOnlyList<SkillFileContent> files, string? label, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (!Template.IsTenantName(name))
        {
            return Error.Unprocessable(SkillErrorCodes.Invalid, "A skill's name is lower-case words joined by hyphens, at most 64 characters, and does not start with 'builtin/'.");
        }

        var read = SkillPackage.Read(name, files);
        if (read.IsFailure)
        {
            return read.Error;
        }

        var package = read.Value;
        var now = clock.GetUtcNow();
        var skill = await context.Skills.SingleOrDefaultAsync(candidate => candidate.Name == name, cancellationToken).ConfigureAwait(false);
        if (skill is null)
        {
            skill = SkillRecord.Create(Guid.CreateVersion7(), caller.Tenant, name, Subject, now);
            context.Skills.Add(skill);
        }
        else if (await context.SkillVersions.AnyAsync(version => version.SkillId == skill.Id && version.Version == package.Version, cancellationToken).ConfigureAwait(false))
        {
            return Describe(package, created: false, label: null);
        }

        var blobs = services.GetRequiredService<IBlobStore>();
        foreach (var file in package.Files)
        {
            using var content = new MemoryStream(package.Contents[file.Path], writable: false);
            await blobs.PutAsync(BlobKey.ContentAddressed(caller.Tenant, file.Hash), content, null, cancellationToken).ConfigureAwait(false);
        }

        context.SkillVersions.Add(SkillVersionRecord.Create(skill.Id, package.Version, caller.Tenant, label, JsonSerializer.Serialize(package.FrontMatter), package.InstructionsTokens, package.HasScripts, Subject, now));
        foreach (var file in package.Files)
        {
            context.SkillFiles.Add(SkillFileRecord.Create(skill.Id, package.Version, caller.Tenant, file));
        }

        skill.Latest(package.Version, package.Description, now);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Describe(package, created: true, label);
    }

    /// <inheritdoc />
    public async Task<SkillInfo?> FindAsync(string reference, CancellationToken cancellationToken)
    {
        var resolved = await ResolveAsync(reference, cancellationToken).ConfigureAwait(false);
        return resolved is null ? null : new SkillInfo(resolved.Name, resolved.Version, resolved.HasScripts);
    }

    /// <inheritdoc />
    public async Task<SkillPrompt?> BuildPromptAsync(string reference, int tokenBudget, CancellationToken cancellationToken)
    {
        if (await ResolveAsync(reference, cancellationToken).ConfigureAwait(false) is not { } resolved)
        {
            return null;
        }

        var key = (resolved.Name, resolved.Version, tokenBudget);
        if (_prompts.TryGetValue(key, out var known))
        {
            return known;
        }

        var package = resolved.BuiltIn ?? await LoadAsync(resolved, cancellationToken).ConfigureAwait(false);
        return package is null ? null : _prompts.GetOrAdd(key, package.Prompt(tokenBudget));
    }

    public async Task<Result<SkillVersionResponse>> GetVersionAsync(string name, string version, CancellationToken cancellationToken)
    {
        var resolved = await ResolveAsync($"{name}@{version}", cancellationToken).ConfigureAwait(false);
        if (resolved is null)
        {
            return NotFound;
        }

        if (resolved.BuiltIn is { } package)
        {
            return Describe(package, created: false, label: null);
        }

        var record = await context.SkillVersions.AsNoTracking().SingleAsync(row => row.SkillId == resolved.SkillId && row.Version == resolved.Version, cancellationToken).ConfigureAwait(false);
        var files = await context.SkillFiles.AsNoTracking().Where(row => row.SkillId == resolved.SkillId && row.Version == resolved.Version).OrderBy(row => row.Path).ToListAsync(cancellationToken).ConfigureAwait(false);
        var frontMatter = JsonSerializer.Deserialize<Dictionary<string, string>>(record.FrontMatter) ?? [];
        return new SkillVersionResponse(name, "sha256:" + resolved.Version, false, record.Label, frontMatter, record.InstructionsTokens,
            [.. files.Select(file => new SkillFileDto(file.Path, file.Role, file.SizeBytes, file.Tokens))]);
    }

    public async Task<Result<(byte[] Content, string MediaType)>> OpenFileAsync(string name, string version, string path, CancellationToken cancellationToken)
    {
        var resolved = await ResolveAsync($"{name}@{version}", cancellationToken).ConfigureAwait(false);
        if (resolved is null || SkillPackage.Normalise(path) is not { } normal)
        {
            return NotFound;
        }

        var package = resolved.BuiltIn ?? await LoadAsync(resolved, cancellationToken).ConfigureAwait(false);
        if (package is null || !package.Contents.TryGetValue(normal, out var content))
        {
            return NotFound;
        }

        return (content, package.Files.First(file => file.Path == normal).MediaType);
    }

    public async Task<Result<SkillPrompt>> PromptAsync(string name, string version, int budget, CancellationToken cancellationToken) =>
        await BuildPromptAsync($"{name}@{version}", Math.Clamp(budget, 1, 200_000), cancellationToken).ConfigureAwait(false) is { } prompt ? prompt : NotFound;

    /// <summary>
    /// The version a reference names: <c>name</c> (the latest), <c>name@label</c>, <c>name@sha256:…</c>; a built-in skill
    /// as <c>builtin/name</c> with no version or its own. Null when it names no skill the caller may read.
    /// </summary>
    internal async Task<ResolvedSkill?> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var at = reference.IndexOf('@', StringComparison.Ordinal);
        var name = at < 0 ? reference : reference[..at];
        var pin = at < 0 ? null : reference[(at + 1)..];
        var hash = pin is not null && pin.StartsWith("sha256:", StringComparison.Ordinal) ? pin["sha256:".Length..] : null;
        if (name.StartsWith(BuiltInSkills.Prefix, StringComparison.Ordinal))
        {
            return builtIn.All.TryGetValue(name, out var package) && (pin is null || hash == package.Version || pin == "latest")
                ? new ResolvedSkill(name, package.Version, null, package.HasScripts, package, null)
                : null;
        }

        var skill = await context.Skills.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Name == name, cancellationToken).ConfigureAwait(false);
        if (skill?.LatestVersion is null)
        {
            return null;
        }

        var versions = context.SkillVersions.AsNoTracking().Where(version => version.SkillId == skill.Id);
        var found = hash is not null ? await versions.SingleOrDefaultAsync(version => version.Version == hash, cancellationToken).ConfigureAwait(false)
            : pin is null or "latest" ? await versions.SingleOrDefaultAsync(version => version.Version == skill.LatestVersion, cancellationToken).ConfigureAwait(false)
            : await versions.Where(version => version.Label == pin).OrderByDescending(version => version.CreatedAt).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? null : new ResolvedSkill(name, found.Version, found.Label, found.HasScripts, null, skill.Id);
    }

    private async Task<SkillPackage?> LoadAsync(ResolvedSkill resolved, CancellationToken cancellationToken)
    {
        var files = await context.SkillFiles.AsNoTracking().Where(row => row.SkillId == resolved.SkillId && row.Version == resolved.Version).ToListAsync(cancellationToken).ConfigureAwait(false);
        var blobs = services.GetRequiredService<IBlobStore>();
        var contents = new List<SkillFileContent>(files.Count);
        foreach (var file in files)
        {
            await using var stream = await blobs.OpenReadAsync(BlobKey.ContentAddressed(caller.Tenant, ContentHash.FromBytes(Convert.FromHexString(file.ContentHash))), null, cancellationToken).ConfigureAwait(false);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
            contents.Add(new SkillFileContent(file.Path, memory.ToArray()));
        }

        var package = SkillPackage.Read(resolved.Name, contents);
        return package.IsSuccess ? package.Value : null;
    }

    private static SkillVersionResponse Describe(SkillPackage package, bool created, string? label) =>
        new(package.Name, "sha256:" + package.Version, created, label, package.FrontMatter, package.InstructionsTokens,
            [.. package.Files.Select(file => new SkillFileDto(file.Path, file.Role, file.SizeBytes, file.Tokens))]);
}
