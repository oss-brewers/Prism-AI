using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Canvas;
using Prism.Studio.Catalogue;
using Prism.Studio.Design.Designs;
using Prism.Studio.Design.Packages;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Design.Gallery;

/// <summary>A design of a template.</summary>
/// <param name="Slug">Its slug.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Name">Its name.</param>
public sealed record GalleryDesignView(string Slug, CanvasKind Kind, string Name);

/// <summary>What creating a solution from a template asks (the short form, T12.2): the model targets and the context bindings its designs name, which
/// a mapping may replace by the workspace's own.</summary>
/// <param name="Models">The model targets, such as <c>default</c> or <c>route:support</c>.</param>
/// <param name="Bindings">The context bindings, by slug.</param>
public sealed record GalleryAsksView(IReadOnlyList<string> Models, IReadOnlyList<string> Bindings);

/// <summary>A template of the gallery (design 12, section 6.2): a solution package, shown by its entry design's kind and document.</summary>
/// <param name="Id">Its identifier.</param>
/// <param name="Name">Its name.</param>
/// <param name="Kind">The kind of its entry design.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Document">The entry design's document, with which an empty design of its kind may start.</param>
public sealed record GalleryTemplateView(string Id, string Name, CanvasKind Kind, string Description, JsonElement Document)
{
    /// <summary>The gallery's group for it.</summary>
    public string Category { get; init; } = "general";

    /// <summary>Where it comes from: <c>studio</c>, <c>extension</c>, <c>file</c> (an operator's) or <c>workspace</c>.</summary>
    public string Source { get; init; } = "studio";

    /// <summary>The capabilities it requires of the deployment.</summary>
    public IReadOnlyList<string> Requires { get; init; } = [];

    /// <summary>Its designs.</summary>
    public IReadOnlyList<GalleryDesignView> Designs { get; init; } = [];

    /// <summary>What creating a solution from it asks.</summary>
    public GalleryAsksView Asks { get; init; } = new([], []);
}

/// <summary>The body of <c>POST /solutions:from-template</c>.</summary>
public sealed record FromTemplateBody
{
    /// <summary>The template's identifier.</summary>
    public string? Template { get; init; }

    /// <summary>The solution's name.</summary>
    public string? Name { get; init; }

    /// <summary>The solution's slug; one made from the name when absent.</summary>
    public string? Slug { get; init; }

    /// <summary>What the template names, mapped to what the workspace has (the short form: which model route, which binding). A binding the
    /// workspace lacks is mapped to the workspace's binding when it has exactly one.</summary>
    public PackageMapping? Mapping { get; init; }
}

/// <summary>The body of <c>POST /gallery</c>.</summary>
public sealed record AddTemplateBody
{
    /// <summary>The solution package, in base64: what <c>POST /solutions/{solution}:export</c> wrote.</summary>
    public string? Blob { get; init; }

    /// <summary>The gallery's group for it; the package's, or <c>general</c>, when absent.</summary>
    public string? Category { get; init; }
}

/// <summary>The templates of the deployment's sources, read once: each with its package's bytes and content.</summary>
public sealed class GalleryCatalog(IEnumerable<ISolutionTemplateSource> sources)
{
    private readonly Lazy<IReadOnlyList<GalleryEntry>> _entries = new(() => Load(sources));

    /// <summary>The templates, the first of an identifier kept.</summary>
    public IReadOnlyList<GalleryEntry> Entries => _entries.Value;

    /// <summary>The template of an identifier; null when no source has it.</summary>
    public GalleryEntry? Find(string id) => Entries.FirstOrDefault(e => e.Template.Id == id);

    private static List<GalleryEntry> Load(IEnumerable<ISolutionTemplateSource> sources)
    {
        var entries = new List<GalleryEntry>();
        foreach (var source in sources)
        {
            var label = source switch { BuiltInTemplates => "studio", FileTemplates => "file", _ => "extension" };
            foreach (var template in source.Templates.Where(t => entries.All(e => e.Template.Id != t.Id)))
            {
                var bytes = TemplatePackages.Bytes(template);
                var (content, problem) = PackageArchive.Read(bytes);
                entries.Add(new GalleryEntry(template, label, content ?? throw new InvalidOperationException($"The template '{template.Id}' is not a package: {problem}")));
            }
        }

        return entries;
    }
}

/// <summary>A template with its package read.</summary>
/// <param name="Template">The template.</param>
/// <param name="Source">Where it comes from.</param>
/// <param name="Content">Its package.</param>
public sealed record GalleryEntry(SolutionTemplate Template, string Source, PackageContent Content);

/// <summary>The gallery (T12.2; STU-SOL-2, STU-EXT-3): the templates of the deployment's sources (Studio's own, extension packages' and an operator's
/// files) and the workspace's own in <c>solution_templates</c>, less those that require a capability the deployment lacks. Creating a solution from a
/// template is an import of its package with the mapping the short form gives; the designs are drafts.</summary>
public sealed class GalleryService(GalleryCatalog catalog, StudioDataSource source, SolutionPackages packages, SolutionService solutions, ICapabilityReader capabilities,
    IWorkspaceContext workspace, IStudioAuditor audit, TimeProvider time)
{
    /// <summary>The templates the caller may use, those of an entry design's kind when one is given.</summary>
    public async Task<Result<Page<GalleryTemplateView>>> ListAsync(string? kind, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        CanvasKind? wanted = null;
        if (kind is not null && (wanted = Kinds.Parse(kind)) is null)
        {
            return new Error("studio.validation", $"There is no kind of design '{kind}'.", ErrorKind.Validation) { Fields = [new FieldError("kind", "invalid", "agent, team, flow or context.")] };
        }

        var deployment = (await capabilities.ReadAsync(ct)).Deployment;
        var views = new List<GalleryTemplateView>();
        foreach (var entry in catalog.Entries.Where(e => e.Template.Requires.All(deployment.Contains)))
        {
            views.Add(View(entry.Template.Id, entry.Template.Category, entry.Source, entry.Content));
        }

        foreach (var (slug, category, content) in await WorkspaceTemplatesAsync(null, ct))
        {
            if (content.Manifest.Requires.Capabilities.All(deployment.Contains))
            {
                views.Add(View(slug, category, "workspace", content));
            }
        }

        return new Page<GalleryTemplateView>([.. views.Where(v => wanted is null || v.Kind == wanted)], null);
    }

    /// <summary>Adds a template of the workspace's own from a solution's package (STU-EXT-3).</summary>
    public async Task<Result<GalleryTemplateView>> AddAsync(AddTemplateBody? body, CancellationToken ct)
    {
        if (Manager() is { } refused)
        {
            return refused;
        }

        if (body?.Blob is not { Length: > 0 } blob)
        {
            return Field("blob", "required", "The template's solution package, in base64.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(blob);
        }
        catch (FormatException)
        {
            return Field("blob", "invalid", "The blob is not base64.");
        }

        var (template, problem) = TemplatePackages.From(bytes);
        if (template is null)
        {
            return StudioErrors.Create(StudioErrors.DesignUnreadable, problem!);
        }

        var category = body.Category ?? template.Category;
        if (category is not { Length: >= 1 and <= 40 })
        {
            return Field("category", "invalid", "A category has 1 to 40 characters.");
        }

        if (catalog.Find(template.Id) is not null)
        {
            return Taken(template.Id);
        }

        var principal = workspace.RequirePrincipal();
        var id = Guid.CreateVersion7(time.GetUtcNow());
        try
        {
            await using var tx = await source.BeginForAsync(principal.Workspace, ct);
            await using var insert = tx.Command("""
                INSERT INTO prism_studio.solution_templates (id, workspace_id, slug, name, category, description, requires, package, created_at)
                VALUES (@id, @w, @slug, @name, @category, @description, @requires, @package, @now)
                """);
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("w", principal.Workspace.Value);
            insert.Parameters.AddWithValue("slug", template.Id);
            insert.Parameters.AddWithValue("name", template.Name);
            insert.Parameters.AddWithValue("category", category);
            insert.Parameters.AddWithValue("description", template.Description);
            insert.Parameters.Add(new NpgsqlParameter("requires", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = template.Requires.ToArray() });
            insert.Parameters.Add(new NpgsqlParameter("package", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(new { format = PackageArchive.Format, blob }) });
            insert.Parameters.AddWithValue("now", time.GetUtcNow());
            await insert.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Taken(template.Id);
        }

        await AuditAsync("studio.template.added", template.Id, ct);
        return View(template.Id, category, "workspace", PackageArchive.Read(bytes).Content!);
    }

    /// <summary>Removes a template of the workspace's own; the deployment's are not the workspace's to remove.</summary>
    public async Task<Result<bool>> RemoveAsync(string id, CancellationToken ct)
    {
        if (Manager() is { } refused)
        {
            return refused;
        }

        if (catalog.Find(id) is not null)
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, $"The template '{id}' is the deployment's: only the workspace's own templates are removed here.");
        }

        var principal = workspace.RequirePrincipal();
        int removed;
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var delete = tx.Command("DELETE FROM prism_studio.solution_templates WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug");
            delete.Parameters.AddWithValue("slug", id);
            removed = await delete.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        if (removed == 0)
        {
            return StudioErrors.Create(StudioErrors.NotFound, $"There is no template '{id}'.");
        }

        await AuditAsync("studio.template.removed", id, ct);
        return true;
    }

    /// <summary>Creates a solution from a template: an import of its package into the workspace, with the short form's mapping, its designs as drafts.</summary>
    public async Task<Result<SolutionView>> CreateFromTemplateAsync(FromTemplateBody? body, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        if (body?.Template is not { Length: > 0 } id)
        {
            return Field("template", "required", "The template's identifier.");
        }

        if (body.Name is not { Length: >= 1 and <= 100 } name)
        {
            return Field("name", "required", "A solution has a name of 1 to 100 characters.");
        }

        var caps = await capabilities.ReadAsync(ct);
        var content = catalog.Find(id) is { } entry ? entry.Content : (await WorkspaceTemplatesAsync(id, ct)).Select(t => t.Content).FirstOrDefault();
        if (content is null || !content.Manifest.Requires.Capabilities.All(caps.Deployment.Contains))
        {
            return StudioErrors.Create(StudioErrors.NotFound, $"There is no template '{id}' in this deployment's gallery.");
        }

        var slug = body.Slug ?? await FreeSlugAsync(Slugs.From(name, Slugs.Solution), ct);
        if (!Slugs.IsValid(slug, Slugs.Solution))
        {
            return Field("slug", "invalid", $"A solution's slug is lower case words joined by single hyphens, starting with a letter, at most {Slugs.Solution} characters.");
        }

        var imported = await packages.ImportTemplateAsync(content, ShortForm(body.Mapping, content.Manifest.Requires, caps), slug, name, ct);
        if (!imported.IsSuccess)
        {
            return imported.Error;
        }

        return await solutions.GetSolutionAsync(imported.Value.Solution!, ct);
    }

    // The mapping the caller gave, with each binding the template names that the workspace lacks mapped to the workspace's one binding.
    private static PackageMapping ShortForm(PackageMapping? given, PackageRequirements requires, CapabilitySet caps)
    {
        var mapping = given ?? new PackageMapping();
        var bindings = new Dictionary<string, string>(mapping.Bindings ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        foreach (var binding in requires.ContextBindings.Where(b => !bindings.ContainsKey(b) && !caps.Bindings.Contains(b)))
        {
            if (caps.Bindings is [var only])
            {
                bindings[binding] = only;
            }
        }

        return mapping with { Bindings = bindings };
    }

    private async Task<string> FreeSlugAsync(string wanted, CancellationToken ct)
    {
        var slug = wanted;
        for (var n = 2; await SolutionExistsAsync(slug, ct); n++)
        {
            var suffix = "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            slug = (wanted.Length + suffix.Length > Slugs.Solution ? wanted[..(Slugs.Solution - suffix.Length)].TrimEnd('-') : wanted) + suffix;
        }

        return slug;
    }

    // A solution the caller cannot read still holds its slug.
    private async Task<bool> SolutionExistsAsync(string slug, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("SELECT count(*) FROM prism_studio.solutions WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug");
        read.Parameters.AddWithValue("slug", slug);
        return (long)(await read.ExecuteScalarAsync(ct))! > 0;
    }

    private async Task<List<(string Slug, string Category, PackageContent Content)>> WorkspaceTemplatesAsync(string? slug, CancellationToken ct)
    {
        var found = new List<(string, string, PackageContent)>();
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT slug, category, package FROM prism_studio.solution_templates
             WHERE workspace_id = prism_studio.current_workspace() AND (@slug IS NULL OR slug = @slug) ORDER BY slug
            """);
        read.Parameters.Add(new NpgsqlParameter("slug", NpgsqlDbType.Text) { Value = (object?)slug ?? DBNull.Value });
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var package = JsonElement.Parse(reader.GetString(2));
            if (package.TryGetProperty("blob", out var blob) && PackageArchive.Read(Convert.FromBase64String(blob.GetString()!)).Content is { } content)
            {
                found.Add((reader.GetString(0), reader.GetString(1), content));
            }
        }

        return found;
    }

    private static GalleryTemplateView View(string id, string category, string origin, PackageContent content)
    {
        var manifest = content.Manifest;
        var solution = manifest.Solutions[0];
        var entry = solution.Designs.FirstOrDefault(d => d.Slug == manifest.Gallery?.Entry) ?? solution.Designs[0];
        return new GalleryTemplateView(id, solution.Name, Kinds.Parse(entry.Kind) ?? CanvasKind.Agent, solution.Description ?? string.Empty, content.Json(entry.Document).Clone())
        {
            Category = category,
            Source = origin,
            Requires = manifest.Requires.Capabilities,
            Designs = [.. solution.Designs.Select(d => new GalleryDesignView(d.Slug, Kinds.Parse(d.Kind) ?? CanvasKind.Agent, d.Name))],
            Asks = new GalleryAsksView(manifest.Requires.Models, manifest.Requires.ContextBindings),
        };
    }

    private Error? Member() => workspace.Principal is null || workspace.IsEmbed
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member of the workspace uses its gallery.")
        : null;

    private Error? Manager() => Member() ?? (!workspace.Holds(Permission.ManageCatalogue)
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner adds or removes the workspace's templates.")
        : null);

    private static Error Field(string field, string code, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, code, message)] };

    private static Error Taken(string id) =>
        new("studio.validation", $"The gallery has a template '{id}' already.", ErrorKind.Validation) { Fields = [new FieldError("id", "taken", $"The gallery has a template '{id}' already.")] };

    private async Task AuditAsync(string action, string id, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        var (actorKind, actor) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(actorKind, actor, action, "template", id, "success", time.GetUtcNow()), ct);
    }
}
