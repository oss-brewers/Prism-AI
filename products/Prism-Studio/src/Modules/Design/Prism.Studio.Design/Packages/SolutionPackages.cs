using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.References;
using Prism.Studio.Catalogue;
using Prism.Studio.Design.Designs;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Nodes;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Design.Packages;

/// <summary>What an import maps: the package's name of a thing to the target's (design 04, section 10).</summary>
public sealed record PackageMapping
{
    /// <summary>Model targets: the package's (<c>route:support</c>) to the target's (<c>route:fast</c>, <c>openai/gpt-4o</c>).</summary>
    public IReadOnlyDictionary<string, string>? Models { get; init; }

    /// <summary>Credentials and secrets, by name.</summary>
    public IReadOnlyDictionary<string, string>? Credentials { get; init; }

    /// <summary>Context bindings, by slug.</summary>
    public IReadOnlyDictionary<string, string>? Bindings { get; init; }
}

/// <summary>The body of <c>POST /solutions/{solution}:export</c>.</summary>
public sealed record ExportBody
{
    /// <summary>The designs to export, by slug; all of the solution's when absent.</summary>
    public IReadOnlyList<string>? Designs { get; init; }
}

/// <summary>The body of <c>POST /solutions:import</c> and <c>POST /package:import</c>.</summary>
public sealed record ImportBody
{
    /// <summary>The package, in base64.</summary>
    public string? Blob { get; init; }

    /// <summary>What the package names, mapped to what the target has.</summary>
    public PackageMapping? Mapping { get; init; }

    /// <summary>The slug the imported solution gets; the package's when absent.</summary>
    public string? Solution { get; init; }

    /// <summary>The name the imported solution gets; the package's when absent.</summary>
    public string? Name { get; init; }
}

/// <summary>A package as a file, in an operation's result.</summary>
/// <param name="FileName">The file's name.</param>
/// <param name="ContentType">Its media type.</param>
/// <param name="Blob">Its bytes in base64.</param>
/// <param name="SizeBytes">Its size.</param>
public sealed record PackageFileView(string FileName, string ContentType, string Blob, long SizeBytes)
{
    /// <summary>What the package needs of a target.</summary>
    public PackageRequirements Requires { get; init; } = new();
}

/// <summary>What an import made.</summary>
/// <param name="Solution">The slug of the solution made (the first, for a workspace's package).</param>
/// <param name="Solutions">Every solution made, by slug.</param>
/// <param name="Designs">The designs made, as <c>solution/design</c>, each a draft.</param>
/// <param name="Catalogue">The catalogue items made and kept.</param>
public sealed record ImportResultView(string? Solution, IReadOnlyList<string> Solutions, IReadOnlyList<string> Designs, CatalogueImportOutcome Catalogue);

/// <summary>An operation's answer, as <c>GET /operations/{id}</c> shapes one (L09, section 3.6): an export and an import finish within their
/// request, so the operation is answered done.</summary>
/// <param name="Id">The operation's identifier.</param>
/// <param name="Kind"><c>solution-export</c>, <c>solution-import</c>, <c>workspace-export</c> or <c>workspace-import</c>.</param>
/// <param name="State"><c>succeeded</c>.</param>
/// <param name="Result">What it gave.</param>
public sealed record PackageOperationView(string Id, string Kind, string State, object Result)
{
    /// <summary>How far it is, from 0 to 1.</summary>
    public double Progress { get; init; } = 1;
}

/// <summary>Solution packages and a workspace's package (T12.1; design 04, section 10; STU-SOL-7). An export writes the designs' drafts, the
/// catalogue items they use without any secret's value, and what the package needs of a target: capabilities, model targets, tool sources, guardrails,
/// the names of credentials and secrets, and context bindings. An import checks each against the target with the caller's mapping, answers
/// <c>studio.import.unmapped</c> with every thing it cannot find, and otherwise adds the catalogue items the target lacks and the designs as drafts,
/// with what the mapping renames rewritten in their documents: the target publishes under its own policy.</summary>
public sealed class SolutionPackages(SolutionService solutions, DraftService drafts, INodeCatalogueProvider nodes, ICataloguePackaging catalogue, ICapabilityReader capabilities,
    ICatalogueReader reader, IEnumerable<IModelPlane> models, IWorkspaceSettingsPackaging settings, IWorkspaceContext workspace, IStudioAuditor audit, TimeProvider time)
{
    private readonly IModelPlane? _models = models.FirstOrDefault();

    /// <summary>Exports a solution, or some of its designs.</summary>
    public async Task<Result<PackageFileView>> ExportSolutionAsync(string slug, ExportBody? body, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        var built = await BuildSolutionAsync(slug, body?.Designs, ct);
        if (!built.IsSuccess)
        {
            return built.Error;
        }

        var (solution, files, references) = built.Value;
        var items = await catalogue.ExportAsync([.. references.Catalogue], ct);
        var manifest = Manifest("solution", [solution], items, references, files, settingsPath: null);
        await AuditAsync("studio.solution.exported", DesignResources.Solution, solution.Slug, ct);
        return File($"{solution.Slug}.prism-solution.zip", manifest, files);
    }

    /// <summary>Exports the workspace: every solution the caller may read, every catalogue item that is not built in, the policy and the retention.</summary>
    public async Task<Result<PackageFileView>> ExportWorkspaceAsync(CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        var listed = await solutions.ListSolutionsAsync(null, 200, ct);
        if (!listed.IsSuccess)
        {
            return listed.Error;
        }

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var all = new List<PackageSolution>();
        var references = new References();
        foreach (var listedSolution in listed.Value.Items)
        {
            var built = await BuildSolutionAsync(listedSolution.Slug, null, ct, files, references);
            if (!built.IsSuccess)
            {
                return built.Error;
            }

            all.Add(built.Value.Solution);
        }

        var saved = await settings.ExportAsync(ct);
        if (!saved.IsSuccess)
        {
            return saved.Error;
        }

        files["settings.json"] = JsonSerializer.SerializeToUtf8Bytes(saved.Value, PackageArchive.Json);
        var items = await catalogue.ExportAsync(null, ct);
        var manifest = Manifest("workspace", all, items, references, files, "settings.json");
        await AuditAsync("studio.workspace.exported", "workspace", workspace.RequireWorkspace().Value, ct);
        return File($"{workspace.RequireWorkspace().Value}.prism-workspace.zip", manifest, files);
    }

    /// <summary>Imports a solution's package into the workspace of the request.</summary>
    public async Task<Result<ImportResultView>> ImportSolutionAsync(ImportBody? body, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        if (!workspace.Holds(Permission.Create))
        {
            return SolutionService.Forbidden("design.create");
        }

        var read = Read(body);
        if (!read.IsSuccess)
        {
            return read.Error;
        }

        var content = read.Value;
        if (content.Manifest.Kind != "solution" || content.Manifest.Solutions.Count != 1)
        {
            return StudioErrors.Create(StudioErrors.DesignUnreadable, "The file is a workspace's package: import it into a workspace with POST /package:import.");
        }

        return await ImportAsync(content, body!.Mapping ?? new PackageMapping(), body.Solution, body.Name, withSettings: false, ct);
    }

    /// <summary>Imports a template's package, already read, as a new solution of the slug and name given (T12.2): what creating a solution from the
    /// gallery does.</summary>
    internal async Task<Result<ImportResultView>> ImportTemplateAsync(PackageContent content, PackageMapping mapping, string slug, string name, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        if (!workspace.Holds(Permission.Create))
        {
            return SolutionService.Forbidden("design.create");
        }

        return await ImportAsync(content, mapping, slug, name, withSettings: false, ct);
    }

    /// <summary>Imports a workspace's package into the workspace of the request: its settings, its catalogue and every solution.</summary>
    public async Task<Result<ImportResultView>> ImportWorkspaceAsync(ImportBody? body, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        var read = Read(body);
        return read.IsSuccess ? await ImportAsync(read.Value, body!.Mapping ?? new PackageMapping(), null, null, withSettings: true, ct) : read.Error;
    }

    private async Task<Result<ImportResultView>> ImportAsync(PackageContent content, PackageMapping mapping, string? solutionSlug, string? solutionName, bool withSettings,
        CancellationToken ct)
    {
        var manifest = content.Manifest;
        var missing = await MissingAsync(manifest.Requires, mapping, ct);
        if (missing.Count > 0)
        {
            return new Error(StudioErrors.ImportUnmapped, $"The package needs what this workspace does not have: {string.Join("; ", missing.Select(m => m.Message))}. Map each to what the workspace has, or add it, and import again.",
                ErrorKind.Unprocessable)
            {
                Fields = missing,
                Details = new Dictionary<string, string> { ["missing"] = string.Join(",", missing.Select(m => m.Field)) },
            };
        }

        // Everything that can be judged without writing is judged first, so that a package that is refused changes nothing: every solution's slug
        // (taken in the workspace, or twice in the package) and name, every design's kind, slug and document, the catalogue items the caller may
        // add, and the settings against the target deployment.
        var prepared = new List<PreparedSolution>();
        foreach (var solution in manifest.Solutions)
        {
            var slug = manifest.Kind == "solution" ? solutionSlug ?? solution.Slug : solution.Slug;
            if ((await solutions.GetSolutionAsync(slug, ct)).IsSuccess || prepared.Any(p => p.Body.Slug == slug))
            {
                return new Error("studio.validation", $"The workspace has a solution '{slug}' already: import under another slug.", ErrorKind.Validation)
                {
                    Fields = [new FieldError("solution", "taken", $"The workspace has a solution '{slug}' already.")],
                };
            }

            var body = new SolutionBody
            {
                Slug = slug,
                Name = manifest.Kind == "solution" ? solutionName ?? solution.Name : solution.Name,
                Description = solution.Description,
            };
            if (solutions.CheckSolution(body) is { } refused)
            {
                return refused with { Message = $"The solution '{slug}' would be refused: {refused.Message}" };
            }

            var designs = new List<PreparedDesign>();
            foreach (var design in solution.Designs)
            {
                if (Kinds.Parse(design.Kind) is not { } kind)
                {
                    return StudioErrors.Create(StudioErrors.DesignUnreadable, $"The design '{design.Slug}' is of a kind this Studio does not know: '{design.Kind}'.");
                }

                if (!Slugs.IsValid(design.Slug, Slugs.Design) || design.Name is not { Length: >= 1 and <= 100 } || designs.Any(d => d.Design.Slug == design.Slug))
                {
                    return StudioErrors.Create(StudioErrors.DesignUnreadable,
                        $"The design '{design.Slug}' of the solution '{slug}' has a slug or a name a design cannot have, or the solution holds it twice.");
                }

                JsonElement document;
                try
                {
                    var reading = CanvasReader.Read(Rewrite(content.Json(design.Document), mapping));
                    if (!reading.IsReadable)
                    {
                        return StudioErrors.Create(StudioErrors.DesignUnreadable, $"The design '{design.Slug}' cannot be read: {reading.Problem.Message}");
                    }

                    document = JsonSerializer.SerializeToElement(reading.Json);
                }
                catch (Exception exception) when (exception is InvalidDataException or JsonException)
                {
                    return StudioErrors.Create(StudioErrors.DesignUnreadable, $"The design '{design.Slug}' cannot be read: {exception.Message}");
                }

                designs.Add(new PreparedDesign(design, kind, document));
            }

            prepared.Add(new PreparedSolution(body, designs));
        }

        IReadOnlyList<CataloguePackageItem> items;
        JsonElement? packed = null;
        try
        {
            items = content.CatalogueItems();
            if (withSettings && manifest.Settings is { } settingsPath)
            {
                packed = content.Json(settingsPath);
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException)
        {
            return StudioErrors.Create(StudioErrors.DesignUnreadable, $"The package cannot be read: {exception.Message}");
        }

        if (await catalogue.CheckAsync(items, ct) is { } notAdded)
        {
            return notAdded;
        }

        if (packed is { } judged && await settings.CheckAsync(judged, ct) is { } notSet)
        {
            return notSet;
        }

        // Then it is written: the catalogue, the solutions with their designs, and the settings last, so that the workspace's policy and
        // retention change only when everything else is in. Each part is written by its own service (a catalogue item and a policy are handed
        // to the components as they are saved), so the whole is not one transaction: a part that is refused after the checks above, by a change
        // made meanwhile or by a rule only its service knows, refuses the import with exactly what was written before it.
        var credentials = mapping.Credentials ?? new Dictionary<string, string>();
        var imported = await catalogue.ImportAsync(items, credentials, ct);
        if (!imported.IsSuccess)
        {
            var before = imported.Error.Details.TryGetValue("created", out var createdItems) && createdItems.Length > 0 ? createdItems.Split(',') : [];
            return Partly(imported.Error, before, [], settingsApplied: null, withSettings && packed is not null);
        }

        var made = new List<string>();
        var drafts = new List<string>();
        foreach (var solution in prepared)
        {
            var failure = await ImportSolutionAsync(solution, made, drafts, ct);
            if (failure is not null)
            {
                // The solutions this import made are taken out again, so that the designs are in whole or not at all; the catalogue items stay.
                var left = new List<string>();
                foreach (var slug in made)
                {
                    if (!(await solutions.DeleteSolutionAsync(slug, ct)).IsSuccess)
                    {
                        left.Add(slug);
                    }
                }

                return Partly(failure, imported.Value.Created, left, settingsApplied: null, withSettings && packed is not null);
            }
        }

        if (packed is { } applying)
        {
            var applied = await settings.ImportAsync(applying, ct);
            if (!applied.IsSuccess)
            {
                return Partly(applied.Error, imported.Value.Created, made, applied.Error.Details.TryGetValue("applied", out var part) ? part : null, settingsAsked: true);
            }
        }

        return new ImportResultView(made.FirstOrDefault(), made, drafts, imported.Value);
    }

    // One solution with its designs as drafts; the error that stopped it, when one did. The solution is in 'made' once it exists.
    private async Task<Error?> ImportSolutionAsync(PreparedSolution solution, List<string> made, List<string> drafts, CancellationToken ct)
    {
        var created = await solutions.CreateSolutionAsync(solution.Body, ct);
        if (!created.IsSuccess)
        {
            return created.Error;
        }

        made.Add(created.Value.Slug);
        var row = await solutions.SolutionRowAsync(created.Value.Slug, ct);
        foreach (var (design, kind, document) in solution.Designs)
        {
            var inserted = await solutions.InsertDesignAsync(workspace.RequirePrincipal(), row, kind, design.Slug, design.Name, document, ct);
            if (!inserted.IsSuccess)
            {
                return inserted.Error;
            }

            if (design.Notes is { Length: > 0 } notes)
            {
                await solutions.RenameDesignAsync(created.Value.Slug, design.Slug, new RenameBody { Description = notes }, ct);
            }

            drafts.Add($"{created.Value.Slug}/{design.Slug}");
        }

        await AuditAsync("studio.solution.imported", DesignResources.Solution, created.Value.Slug, ct);
        return null;
    }

    // A refusal after something was written: the error that stopped the import, with exactly what the import left in the workspace, in words and
    // in its details (catalogue: the items added, as kind:slug; solutions: those that could not be taken out again; settings: the part in force).
    private static Error Partly(Error error, IReadOnlyList<string> catalogueItems, List<string> solutionsLeft, string? settingsApplied, bool settingsAsked)
    {
        var left = new List<string>();
        if (catalogueItems.Count > 0)
        {
            left.Add($"the catalogue items {string.Join(", ", catalogueItems)} were added and stay");
        }

        if (solutionsLeft.Count > 0)
        {
            left.Add($"the solutions {string.Join(", ", solutionsLeft)} were imported and stay");
        }

        if (settingsApplied is not null)
        {
            left.Add($"of the settings, the {settingsApplied} was applied");
        }
        else if (settingsAsked)
        {
            left.Add("the settings were not applied");
        }

        var details = new Dictionary<string, string>(error.Details)
        {
            ["appliedCatalogue"] = string.Join(",", catalogueItems),
            ["appliedSolutions"] = string.Join(",", solutionsLeft),
            ["appliedSettings"] = settingsApplied ?? string.Empty,
        };
        details.Remove("created");
        details.Remove("applied");
        var nothing = catalogueItems.Count == 0 && solutionsLeft.Count == 0 && settingsApplied is null;
        return error with
        {
            Message = nothing ? $"{error.Message} Nothing of the package was imported." : $"{error.Message} Of the package, {string.Join("; ", left)}; nothing else was imported.",
            Details = details,
        };
    }

    private sealed record PreparedDesign(PackageDesign Design, CanvasKind Kind, JsonElement Document);

    private sealed record PreparedSolution(SolutionBody Body, IReadOnlyList<PreparedDesign> Designs);

    // Every requirement the target lacks, after the mapping: one field error each, as kind:name with the reason.
    private async Task<List<FieldError>> MissingAsync(PackageRequirements requires, PackageMapping mapping, CancellationToken ct)
    {
        var missing = new List<FieldError>();
        var caps = await capabilities.ReadAsync(ct);
        foreach (var capability in requires.Capabilities.Where(c => !caps.Deployment.Contains(c)))
        {
            missing.Add(new FieldError($"capability:{capability}", "missing", $"the capability '{capability}', which this deployment does not offer"));
        }

        var sources = catalogue.ToolSources();
        foreach (var kind in requires.ToolSources.Where(k => !sources.Contains(k)))
        {
            missing.Add(new FieldError($"tool-source:{kind}", "missing", $"tools of the source '{kind}', which this deployment does not have"));
        }

        var guardrails = catalogue.Guardrails();
        foreach (var guardrail in requires.Guardrails.Where(g => !guardrails.Contains(g)))
        {
            missing.Add(new FieldError($"guardrail:{guardrail}", "missing", $"the guardrail '{guardrail}', which this deployment does not have"));
        }

        if (_models is not null)
        {
            foreach (var model in requires.Models)
            {
                // A design's "default" is the workspace's default model of the kind its field takes, chat for every field a package names (T12.2).
                var target = Mapped(mapping.Models, model);
                if (await _models.ResolveAsync(workspace.RequirePrincipal(), target == "default" ? "default:chat" : target, ct) is null)
                {
                    missing.Add(new FieldError($"model:{model}", "unmapped", $"the model '{model}'{(target == model ? string.Empty : $", mapped to '{target}',")} which the workspace's models do not resolve"));
                }
            }
        }

        foreach (var credential in requires.Credentials)
        {
            var name = Mapped(mapping.Credentials, credential);
            if (!await reader.CredentialExistsAsync(name, ct))
            {
                missing.Add(new FieldError($"credential:{credential}", "unmapped", $"the credential or secret '{credential}'{(name == credential ? string.Empty : $", mapped to '{name}',")} which the workspace does not have"));
            }
        }

        if (!caps.Deployment.Contains(NodeCapabilities.Context))
        {
            foreach (var binding in requires.ContextBindings)
            {
                missing.Add(new FieldError($"binding:{binding}", "missing", $"the context binding '{binding}', and this deployment has no context layers"));
            }
        }

        return missing;
    }

    private async Task<Result<(PackageSolution Solution, Dictionary<string, byte[]> Files, References References)>> BuildSolutionAsync(string slug, IReadOnlyList<string>? only,
        CancellationToken ct, Dictionary<string, byte[]>? files = null, References? references = null)
    {
        files ??= new Dictionary<string, byte[]>(StringComparer.Ordinal);
        references ??= new References();
        var solution = await solutions.GetSolutionAsync(slug, ct);
        if (!solution.IsSuccess)
        {
            return solution.Error;
        }

        var listed = await solutions.ListDesignsAsync(slug, ct);
        if (!listed.IsSuccess)
        {
            return listed.Error;
        }

        var chosen = listed.Value.Items.Where(d => only is null || only.Contains(d.Slug, StringComparer.Ordinal)).ToList();
        if (only?.FirstOrDefault(o => chosen.All(d => d.Slug != o)) is { } absent)
        {
            return SolutionService.NotFound() with { Message = $"The solution has no design '{absent}'." };
        }

        var designs = new List<PackageDesign>();
        foreach (var design in chosen)
        {
            var draft = await drafts.GetAsync(slug, design.Slug, ct);
            if (!draft.IsSuccess)
            {
                return draft.Error;
            }

            var path = $"solutions/{slug}/designs/{design.Slug}.json";
            files[path] = JsonSerializer.SerializeToUtf8Bytes(draft.Value.Document, PackageArchive.Json);
            designs.Add(new PackageDesign(design.Slug, CanvasSchema.Name(design.Kind), design.Name, path, draft.Value.DocumentHash) { Notes = design.Description });
            references.Collect(draft.Value.Document, nodes.Catalogue);
        }

        return (new PackageSolution(solution.Value.Slug, solution.Value.Name, designs) { Description = solution.Value.Description }, files, references);
    }

    private PackageManifest Manifest(string kind, IReadOnlyList<PackageSolution> all, IReadOnlyList<CataloguePackageItem> items, References references,
        Dictionary<string, byte[]> files, string? settingsPath)
    {
        var entries = new List<PackageCatalogueEntry>();
        foreach (var item in items)
        {
            var definition = $"catalogue/{item.Kind}/{item.Slug}.json";
            files[definition] = JsonSerializer.SerializeToUtf8Bytes(item.Definition, PackageArchive.Json);
            var itemFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in item.Files)
            {
                var path = $"catalogue/{item.Kind}/{item.Slug}/files/{file.Path}";
                files[path] = file.Content.ToArray();
                itemFiles[file.Path] = path;
            }

            entries.Add(new PackageCatalogueEntry(item.Kind, item.Slug, definition)
            {
                Files = itemFiles,
                Credentials = item.Credentials,
                ToolSource = item.ToolSource,
                Guardrail = item.Guardrail,
            });
        }

        return new PackageManifest
        {
            Kind = kind,
            CreatedAt = time.GetUtcNow(),
            Solutions = all,
            Catalogue = entries,
            Settings = settingsPath,
            Requires = new PackageRequirements
            {
                Capabilities = Sorted(references.Capabilities),
                Models = Sorted(references.Models),
                ToolSources = Sorted(items.Select(i => i.ToolSource).OfType<string>()),
                Guardrails = Sorted(items.Select(i => i.Guardrail).OfType<string>()),
                Credentials = Sorted(references.Credentials.Concat(items.SelectMany(i => i.Credentials))),
                ContextBindings = Sorted(references.Bindings),
            },
        };
    }

    private static PackageFileView File(string name, PackageManifest manifest, Dictionary<string, byte[]> files)
    {
        var bytes = PackageArchive.Write(manifest, files);
        return new PackageFileView(name, PackageArchive.MediaType, Convert.ToBase64String(bytes), bytes.Length) { Requires = manifest.Requires };
    }

    private static Result<PackageContent> Read(ImportBody? body)
    {
        if (body?.Blob is not { Length: > 0 } blob)
        {
            return new Error("studio.validation", "An import sends the package in base64 as blob.", ErrorKind.Validation) { Fields = [new FieldError("blob", "required", "The package, in base64.")] };
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(blob);
        }
        catch (FormatException)
        {
            return new Error("studio.validation", "The blob is not base64.", ErrorKind.Validation) { Fields = [new FieldError("blob", "invalid", "The package, in base64.")] };
        }

        var (content, problem) = PackageArchive.Read(bytes);
        return content is not null ? content : StudioErrors.Create(StudioErrors.DesignUnreadable, problem!);
    }

    // The document with each name the mapping renames replaced: a model target, a credential, a context binding.
    private JsonNode Rewrite(JsonElement document, PackageMapping mapping)
    {
        var node = JsonNode.Parse(document.GetRawText())!;
        var reading = CanvasReader.Read(node);
        if (!reading.IsReadable)
        {
            return node;
        }

        foreach (var value in AcceptedValues.Of(reading.Document, nodes.Catalogue))
        {
            var map = value.Accepts.Kind switch
            {
                "model" => mapping.Models,
                "credential" => mapping.Credentials,
                "catalogue" when value.Accepts.Arguments is ["context"] => mapping.Bindings,
                _ => null,
            };
            if (map is not null && map.TryGetValue(value.Value, out var replacement))
            {
                Set(node, value.Pointer, replacement);
            }
        }

        if (node["settings"]?["binding"] is JsonValue binding && binding.TryGetValue<string>(out var slug) && mapping.Bindings?.TryGetValue(slug, out var mapped) == true)
        {
            node["settings"]!["binding"] = mapped;
        }

        return node;
    }

    private static void Set(JsonNode root, string pointer, string value)
    {
        var tokens = pointer.Split('/').Skip(1).Select(t => t.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)).ToList();
        var parent = root;
        foreach (var token in tokens.Take(tokens.Count - 1))
        {
            parent = parent switch
            {
                JsonObject o => o[token],
                JsonArray a when int.TryParse(token, out var i) && i < a.Count => a[i],
                _ => null,
            } ?? throw new InvalidOperationException($"The pointer {pointer} does not lead into the document.");
        }

        switch (parent)
        {
            case JsonObject o:
                o[tokens[^1]] = value;
                break;
            case JsonArray a when int.TryParse(tokens[^1], out var i) && i < a.Count:
                a[i] = value;
                break;
            default:
                break;
        }
    }

    private static string Mapped(IReadOnlyDictionary<string, string>? map, string name) => map is not null && map.TryGetValue(name, out var mapped) ? mapped : name;

    private static IReadOnlyList<string> Sorted(IEnumerable<string> values) => [.. values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private Error? Member() => workspace.Principal is null || workspace.IsEmbed
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member of the workspace moves its solutions.")
        : null;

    private Error? Administrator() => Member() ?? (!workspace.Holds(Permission.ManagePolicy)
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner exports or imports the whole workspace.")
        : null);

    private async Task AuditAsync(string action, string kind, string id, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        var (actorKind, actor) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(actorKind, actor, action, kind, id, "success", time.GetUtcNow()), ct);
    }

    /// <summary>What the exported documents name, gathered across designs.</summary>
    private sealed class References
    {
        public HashSet<(string Kind, string Slug)> Catalogue { get; } = [];

        public HashSet<string> Capabilities { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Models { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Credentials { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Bindings { get; } = new(StringComparer.Ordinal);

        public void Collect(JsonElement json, NodeCatalogue catalogue)
        {
            var reading = CanvasReader.Read(JsonNode.Parse(json.GetRawText()));
            if (!reading.IsReadable)
            {
                return;
            }

            var document = reading.Document;
            if (document.Kind == CanvasKind.Context)
            {
                Capabilities.Add(NodeCapabilities.Context);
                if (reading.Json["settings"]?["binding"] is JsonValue b && b.TryGetValue<string>(out var binding))
                {
                    Bindings.Add(binding);
                }
            }

            var tree = new DocumentTree(document, catalogue);
            foreach (var located in tree.All)
            {
                foreach (var requirement in tree.DescriptorOf(located.Node)?.Requires ?? [])
                {
                    Capabilities.Add(requirement);
                }
            }

            foreach (var value in AcceptedValues.Of(document, catalogue))
            {
                switch (value.Accepts.Kind)
                {
                    case "model":
                        Models.Add(value.Value);
                        break;
                    case "credential":
                        Credentials.Add(value.Value);
                        break;
                    case "catalogue" when value.Accepts.Arguments is ["context"]:
                        Bindings.Add(value.Value);
                        break;
                    case "catalogue" when value.Accepts.Arguments.Count == 1:
                        Catalogue.Add((value.Accepts.Arguments[0], value.Value));
                        break;
                    default:
                        break;
                }
            }
        }
    }
}
