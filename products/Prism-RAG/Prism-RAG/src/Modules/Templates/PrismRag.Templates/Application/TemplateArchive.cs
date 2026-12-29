using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PrismRag.SharedKernel;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Domain;
using PrismRag.Templates.Infrastructure;
using PrismRag.Templates.Skills;

namespace PrismRag.Templates.Application;

/// <summary>
/// Exports templates as one archive with the tenant templates and skills they name, and imports such an archive (L10,
/// section 2). An exported template is its source with every template and skill it names pinned by identity, so that
/// the import resolves the same versions in another tenant whatever their numbers there. Built-in templates and skills
/// are not exported: every tenant has them. The import puts the skills first, then the templates, dependencies first;
/// a template whose identity is already among its versions is reported as existing, and one that does not validate in
/// the tenant (a function whose plugin is not loaded, say) as unresolved with the reason.
/// </summary>
internal sealed class TemplateArchive(TemplatesDbContext context, TemplateService templates, SkillLibrary skills)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record Exported(TemplateKind Kind, string Name, int Version, string Identity, JsonObject Source);

    private sealed record Manifest(string Format, IReadOnlyList<ManifestTemplate> Templates, IReadOnlyList<ManifestSkill> Skills);

    private sealed record ManifestTemplate(string Kind, string Name, int Version, string Identity, string Path);

    private sealed record ManifestSkill(string Name, string Version, string Path);

    /// <summary>The archive of the templates and what they name.</summary>
    public async Task<Result<byte[]>> ExportAsync(ExportTemplatesRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Templates is not { Count: > 0 })
        {
            return Error.Validation(TemplateErrorCodes.Invalid, "An export names at least one template.");
        }

        var exported = new List<Exported>();
        var skillPins = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var item in request.Templates)
        {
            if (!TemplateKinds.TryParse(item.Kind, out var kind))
            {
                return Error.Validation(TemplateErrorCodes.Invalid, $"'{item.Kind}' is not a template kind.");
            }

            if (item.Name.StartsWith(TemplateReference.BuiltInPrefix, StringComparison.Ordinal))
            {
                return Error.Validation(TemplateErrorCodes.Invalid, $"'{item.Name}' is built in: every tenant has it.");
            }

            var template = await context.Templates.AsNoTracking().SingleOrDefaultAsync(row => row.Kind == kind.ToWire() && row.Name == item.Name, cancellationToken).ConfigureAwait(false);
            var number = item.Version ?? template?.CurrentVersion ?? template?.LatestVersion;
            var version = template is null || number is null
                ? null
                : await context.Versions.AsNoTracking().SingleOrDefaultAsync(row => row.TemplateId == template.Id && row.Number == number, cancellationToken).ConfigureAwait(false);
            if (template is null || version is null)
            {
                return Error.NotFound(TemplateErrorCodes.NotFound, $"The {item.Kind} template '{item.Name}' has no such version, or you cannot see it.");
            }

            await AddAsync(template, version, exported, skillPins, cancellationToken).ConfigureAwait(false);
        }

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestSkills = new List<ManifestSkill>();
            foreach (var pin in skillPins)
            {
                var (name, version) = Split(pin);
                var read = await skills.GetVersionAsync(name, version, cancellationToken).ConfigureAwait(false);
                if (read.IsFailure)
                {
                    return read.Error;
                }

                var folder = $"skills/{name}@{version}/";
                foreach (var file in read.Value.Files)
                {
                    var content = await skills.OpenFileAsync(name, version, file.Path, cancellationToken).ConfigureAwait(false);
                    if (content.IsFailure)
                    {
                        return content.Error;
                    }

                    await WriteAsync(zip, folder + file.Path, content.Value.Content, cancellationToken).ConfigureAwait(false);
                }

                manifestSkills.Add(new ManifestSkill(name, version, folder));
            }

            var manifestTemplates = new List<ManifestTemplate>();
            foreach (var template in exported)
            {
                var path = $"templates/{template.Kind.ToWire()}/{template.Name}@{template.Version}.json";
                await WriteAsync(zip, path, Encoding.UTF8.GetBytes(template.Source.ToJsonString(_json)), cancellationToken).ConfigureAwait(false);
                manifestTemplates.Add(new ManifestTemplate(template.Kind.ToWire(), template.Name, template.Version, TemplateService.IdentityPrefix + template.Identity, path));
            }

            var manifest = new Manifest(TemplateArchiveFormat.Format, manifestTemplates, manifestSkills);
            await WriteAsync(zip, TemplateArchiveFormat.Manifest, JsonSerializer.SerializeToUtf8Bytes(manifest, _json), cancellationToken).ConfigureAwait(false);
        }

        return buffer.ToArray();
    }

    /// <summary>Imports an archive, and reports what each of its skills and templates came to.</summary>
    public async Task<Result<ImportReport>> ImportAsync(byte[] archive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        if (archive.Length > TemplateArchiveFormat.MaximumBytes)
        {
            return Error.PayloadTooLarge(TemplateErrorCodes.Invalid, "An archive is at most 50 MiB.");
        }

        using var content = new MemoryStream(archive);
        if (!IsZip(archive))
        {
            return Error.Validation(TemplateErrorCodes.Invalid, "The archive is not a zip file.");
        }

        try
        {
            using (var zip = new ZipArchive(content, ZipArchiveMode.Read))
            {
                Manifest? manifest;
                try
                {
                    manifest = zip.GetEntry(TemplateArchiveFormat.Manifest) is { } entry ? JsonSerializer.Deserialize<Manifest>(await ReadAsync(entry, cancellationToken).ConfigureAwait(false), _json) : null;
                }
                catch (JsonException)
                {
                    manifest = null;
                }

                if (manifest is not { Format: TemplateArchiveFormat.Format } || manifest.Templates is null || manifest.Skills is null)
                {
                    return Error.Validation(TemplateErrorCodes.Invalid, $"The archive has no manifest of the format {TemplateArchiveFormat.Format}.");
                }

                var skillReport = new List<ImportEntry>();
                foreach (var skill in manifest.Skills)
                {
                    var files = new List<SkillFileContent>();
                    foreach (var entry in zip.Entries.Where(entry => entry.FullName.StartsWith(skill.Path, StringComparison.Ordinal) && entry.Length > 0))
                    {
                        files.Add(new SkillFileContent(entry.FullName[skill.Path.Length..], await ReadAsync(entry, cancellationToken).ConfigureAwait(false)));
                    }

                    var put = await skills.PutVersionAsync(skill.Name, files, null, cancellationToken).ConfigureAwait(false);
                    skillReport.Add(put.IsFailure
                        ? new ImportEntry(skill.Name, TemplateArchiveFormat.Unresolved) { Version = skill.Version, Message = put.Error.Message }
                        : new ImportEntry(skill.Name, put.Value.Created ? TemplateArchiveFormat.Created : TemplateArchiveFormat.Existed)
                        {
                            Version = put.Value.Version,
                            Message = Split(put.Value.Version).Version == Split(skill.Version).Version ? null : "The skill's files give another version here than in the archive.",
                        });
                }

                var templateReport = new List<ImportEntry>();
                foreach (var item in manifest.Templates)
                {
                    templateReport.Add(await ImportTemplateAsync(zip, item, cancellationToken).ConfigureAwait(false));
                }

                return new ImportReport(skillReport, templateReport);
            }
        }
        catch (InvalidDataException)
        {
            return Error.Validation(TemplateErrorCodes.Invalid, "The archive is not a zip file that can be read.");
        }
    }

    private async Task<ImportEntry> ImportTemplateAsync(ZipArchive zip, ManifestTemplate item, CancellationToken cancellationToken)
    {
        ImportEntry Unresolved(string message) => new(item.Name, TemplateArchiveFormat.Unresolved) { Kind = item.Kind, Identity = item.Identity, Message = message };
        if (!TemplateKinds.TryParse(item.Kind, out var kind) || zip.GetEntry(item.Path) is not { } entry)
        {
            return Unresolved("The archive does not hold the template it lists.");
        }

        JsonElement source;
        try
        {
            source = JsonSerializer.Deserialize<JsonElement>(await ReadAsync(entry, cancellationToken).ConfigureAwait(false));
        }
        catch (JsonException)
        {
            return Unresolved("The template in the archive is not JSON.");
        }

        var identity = item.Identity.StartsWith(TemplateService.IdentityPrefix, StringComparison.Ordinal) ? item.Identity[TemplateService.IdentityPrefix.Length..] : item.Identity;
        var existing = await context.Templates.AsNoTracking().SingleOrDefaultAsync(row => row.Kind == kind.ToWire() && row.Name == item.Name, cancellationToken).ConfigureAwait(false);
        if (existing is not null && await context.Versions.AsNoTracking().FirstOrDefaultAsync(row => row.TemplateId == existing.Id && row.Identity == identity, cancellationToken).ConfigureAwait(false) is { } same)
        {
            return new ImportEntry(item.Name, TemplateArchiveFormat.Existed) { Kind = item.Kind, Version = same.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), Identity = item.Identity };
        }

        var draft = await templates.SaveDraftAsync(kind, item.Name, new SaveDraftRequest(existing?.DraftHash, source), cancellationToken).ConfigureAwait(false);
        if (draft.IsFailure)
        {
            return Unresolved(draft.Error.Message);
        }

        var published = await templates.PublishAsync(kind, item.Name, new PublishRequest(draft.Value.DraftHash, "Imported."), cancellationToken).ConfigureAwait(false);
        if (published.IsFailure)
        {
            var findings = published.Error.Metadata.TryGetValue("findings", out var listed) && listed is IEnumerable<TemplateFinding> found
                ? string.Join(" ", found.Where(finding => finding.Severity == FindingSeverity.Error).Take(3).Select(finding => $"{finding.Code} at {finding.Pointer}: {finding.Message}"))
                : null;
            return Unresolved(string.IsNullOrEmpty(findings) ? published.Error.Message : findings);
        }

        return new ImportEntry(item.Name, published.Value.Unchanged ? TemplateArchiveFormat.Existed : TemplateArchiveFormat.Created)
        {
            Kind = item.Kind,
            Version = published.Value.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Identity = published.Value.Identity,
            Message = published.Value.Identity == item.Identity ? null : "The template resolves to another identity here than in the archive.",
        };
    }

    // Adds a version and, before it, the tenant templates it names; collects the tenant skills they name.
    private async Task AddAsync(Template template, TemplateVersion version, List<Exported> exported, SortedSet<string> skillPins, CancellationToken cancellationToken)
    {
        if (exported.Any(entry => entry.Kind.ToWire() == template.Kind && entry.Name == template.Name && entry.Identity == version.Identity))
        {
            return;
        }

        var refs = JsonNode.Parse(version.Refs) as JsonObject ?? [];
        var pins = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pin in Strings(refs["templates"]))
        {
            var (name, identity) = Split(pin);
            pins[name] = pin;
            if (name.StartsWith(TemplateReference.BuiltInPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var named = await (from candidate in context.Templates.AsNoTracking()
                               join row in context.Versions.AsNoTracking() on candidate.Id equals row.TemplateId
                               where candidate.Name == name && row.Identity == identity
                               select new { Template = candidate, Version = row }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (named is not null)
            {
                await AddAsync(named.Template, named.Version, exported, skillPins, cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var pin in Strings(refs["skills"]))
        {
            var (name, _) = Split(pin);
            pins[name] = pin;
            if (!name.StartsWith(TemplateReference.BuiltInPrefix, StringComparison.Ordinal))
            {
                skillPins.Add(pin);
            }
        }

        var source = JsonNode.Parse(version.Source) as JsonObject ?? [];
        Pin(source, pins);
        if (!TemplateKinds.TryParse(template.Kind, out var kind))
        {
            return;
        }

        exported.Add(new Exported(kind, template.Name, version.Number, version.Identity, source));
    }

    // Writes each reference of the source to a template or skill that the version pinned in the pinned form.
    private static void Pin(JsonNode? node, IReadOnlyDictionary<string, string> pins)
    {
        switch (node)
        {
            case JsonObject item:
                foreach (var (key, value) in item.ToList())
                {
                    if (value is JsonValue text && text.TryGetValue<string>(out var written) && Pinned(written, pins) is { } pinned)
                    {
                        item[key] = pinned;
                    }
                    else
                    {
                        Pin(value, pins);
                    }
                }

                break;
            case JsonArray list:
                for (var index = 0; index < list.Count; index++)
                {
                    if (list[index] is JsonValue text && text.TryGetValue<string>(out var written) && Pinned(written, pins) is { } pinned)
                    {
                        list[index] = pinned;
                    }
                    else
                    {
                        Pin(list[index], pins);
                    }
                }

                break;
        }
    }

    private static string? Pinned(string written, IReadOnlyDictionary<string, string> pins)
    {
        var name = written.Split('@', 2)[0];
        return name.Length > 0 && pins.TryGetValue(name, out var pinned) && !name.StartsWith(TemplateReference.BuiltInPrefix, StringComparison.Ordinal) ? pinned : null;
    }

    private static IEnumerable<string> Strings(JsonNode? node) =>
        node is JsonArray list ? list.Select(entry => entry is JsonValue value && value.TryGetValue<string>(out var text) ? text : null).OfType<string>() : [];

    // "name@sha256:hex" as the name and the hex.
    private static (string Name, string Version) Split(string pin)
    {
        var at = pin.AsSpan().LastIndexOf('@');
        var name = at < 0 ? pin : pin[..at];
        var version = at < 0 ? string.Empty : pin[(at + 1)..];
        return (name, version.StartsWith("sha256:", StringComparison.Ordinal) ? version["sha256:".Length..] : version);
    }

    // A zip file starts with a local file header, or with the end of the central directory when it is empty.
    private static bool IsZip(byte[] archive) =>
        archive.Length >= 4 && archive[0] == 0x50 && archive[1] == 0x4B && (archive[2], archive[3]) is (0x03, 0x04) or (0x05, 0x06);

    private static async Task WriteAsync(ZipArchive zip, string path, byte[] content, CancellationToken cancellationToken)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await using var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        await using var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
        return copy.ToArray();
    }
}
