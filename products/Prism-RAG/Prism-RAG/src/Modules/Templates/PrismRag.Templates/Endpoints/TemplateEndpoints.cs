using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Access;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Application;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Engine;

namespace PrismRag.Templates.Endpoints;

/// <summary>
/// The template routes (L10, section 2; work package C4.2). Every member reads the tenant's templates and the built-in
/// ones; editors and above draft, publish, retire, restore and set the current version. A key reads with
/// <c>datasets:read</c> and writes with <c>datasets:write</c>. A built-in template is read under
/// <c>/templates/{kind}/builtin/{name}</c>. A draft may be sent, and a version fetched, as <c>application/yaml</c>.
/// </summary>
internal sealed class TemplateEndpointModule : IEndpointModule
{
    public const string ReadScope = "datasets:read";

    public const string WriteScope = "datasets:write";

    public const string Yaml = "application/yaml";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var templates = endpoints.MapApiGroup("templates", "Templates").Protected();
        templates.MapGet("/", ListAsync).WithName("ListTemplates").WithSummary("Lists the tenant's templates and the built-in ones.")
            .Produces<IReadOnlyList<TemplateSummaryResponse>>().RequirePermission(Permission.Read, ReadScope);
        templates.MapGet("/{kind}/{name}", GetAsync).WithName("GetTemplate").WithSummary("A template with its draft and its versions.")
            .Produces<TemplateResponse>().RequirePermission(Permission.Read, ReadScope);
        templates.MapGet("/{kind}/builtin/{name}", GetBuiltInAsync).WithName("GetBuiltInTemplate").WithSummary("A built-in template and its versions.")
            .Produces<TemplateResponse>().RequirePermission(Permission.Read, ReadScope);
        templates.MapGet("/{kind}/{name}/versions/{number:int}", GetVersionAsync).WithName("GetTemplateVersion").WithSummary("A published version, resolved, or as written with ?form=source.")
            .Produces<TemplateVersionResponse>().Produces<string>(StatusCodes.Status200OK, Yaml).RequirePermission(Permission.Read, ReadScope);
        templates.MapGet("/{kind}/builtin/{name}/versions/{number:int}", GetBuiltInVersionAsync).WithName("GetBuiltInTemplateVersion").WithSummary("A version of a built-in template.")
            .Produces<TemplateVersionResponse>().Produces<string>(StatusCodes.Status200OK, Yaml).RequirePermission(Permission.Read, ReadScope);
        templates.MapGet("/{kind}/{name}/usage", UsageAsync).WithName("GetTemplateUsage").WithSummary("What pins the template's versions.")
            .Produces<TemplateUsageResponse>().RequirePermission(Permission.Read, ReadScope);

        templates.MapPut("/{kind}/{name}/draft", SaveDraftAsync).WithName("SaveTemplateDraft").WithSummary("Saves the draft, if it is still the one the change started from.")
            .Accepts<SaveDraftRequest>("application/json", Yaml).Produces<DraftResponse>()
            .RequirePermission(Permission.Edit, WriteScope).Audited("template.draft");
        templates.MapPost("/{kind}/{name}:publish", PublishAsync).WithName("PublishTemplate").WithSummary("Publishes the draft as a new version, or returns the latest one when nothing changed.")
            .Produces<PublishResponse>().RequirePermission(Permission.Edit, WriteScope).Audited("template.publish");
        templates.MapPost("/ontology/{name}:roll-out", RollOutAsync).WithName("RollOutOntology")
            .WithSummary("Carries a published version of an ontology forward: publishes again the templates that pin an older one, pins the datasets that use them again and, unless told not to, has them ingest the changed documents again; a dry run writes nothing.")
            .Produces<OntologyRolloutResponse>().RequirePermission(Permission.Edit, WriteScope).Audited("template.ontology_rollout");
        templates.MapPost("/{kind}/{name}:retire", RetireAsync).WithName("RetireTemplateVersion").WithSummary("Retires a version: what pins it keeps it; nothing new may.")
            .Produces<TemplateResponse>().RequirePermission(Permission.Edit, WriteScope).Audited("template.retire");
        templates.MapPost("/{kind}/{name}:restore", RestoreAsync).WithName("RestoreTemplateVersion").WithSummary("Restores a retired version.")
            .Produces<TemplateResponse>().RequirePermission(Permission.Edit, WriteScope).Audited("template.restore");
        var actions = endpoints.MapGroup("/rag/v1").WithTags("Templates").Protected();
        actions.MapPost("/templates:validate", ValidateAsync).WithName("ValidateTemplate").WithSummary("Validates a document without saving it, and gives its findings, identity and resolved form.")
            .Produces<ValidateTemplateResponse>().RequirePermission(Permission.Read, ReadScope);
        actions.MapPost("/templates:export", ExportAsync).WithName("ExportTemplates").WithSummary("An archive of templates with the tenant templates and skills they name, each pinned by identity.")
            .Produces(StatusCodes.Status200OK, contentType: TemplateArchiveFormat.MediaType).RequirePermission(Permission.Read, ReadScope);
        actions.MapPost("/templates:import", ImportAsync).WithName("ImportTemplates").WithSummary("Imports an archive: its skills, then its templates; reports what was created, what existed by identity and what could not be resolved.")
            .Accepts<byte[]>(TemplateArchiveFormat.MediaType).Produces<ImportReport>().RequirePermission(Permission.Edit, WriteScope).Audited("template.import");
        actions.MapPost("/templates:test", TestAsync).WithName("TestTemplate").WithSummary("Runs a template on a sample without touching a dataset, and gives each stage's status, counters, warnings and the results asked for.")
            .Produces<TemplateTestResponse>().RequirePermission(Permission.Read, ReadScope);

        var catalogue = endpoints.MapApiGroup("catalog", "Catalogue").Protected();
        catalogue.MapGet("/chunkers", (TemplateCatalogue c, HttpContext h) => Tagged(c, h, c.Chunkers)).WithName("ListChunkers").WithSummary("The loaded chunkers, with the schema of their options.")
            .Produces<IReadOnlyList<ChunkerCatalogItem>>().RequirePermission(Permission.Read, ReadScope);
        catalogue.MapGet("/enrichers", (TemplateCatalogue c, HttpContext h) => Tagged(c, h, c.Enrichers)).WithName("ListEnrichers").WithSummary("The loaded enrichers, with the schema of their options.")
            .Produces<IReadOnlyList<EnricherCatalogItem>>().RequirePermission(Permission.Read, ReadScope);
        catalogue.MapGet("/compilers", (TemplateCatalogue c, HttpContext h) => Tagged(c, h, c.Compilers)).WithName("ListCompilers").WithSummary("The loaded compilers, with the schema of their options.")
            .Produces<IReadOnlyList<CompilerCatalogItem>>().RequirePermission(Permission.Read, ReadScope);
        catalogue.MapGet("/templates", (TemplateCatalogue c, HttpContext h) => Tagged(c, h, c.Kinds)).WithName("ListTemplateKinds").WithSummary("The template kinds with their JSON Schemas, and the built-in templates.")
            .Produces<TemplateKindsCatalogue>().RequirePermission(Permission.Read, ReadScope);
        catalogue.MapGet("/functions", (TemplateCatalogue c, HttpContext h) => Tagged(c, h, c.Functions)).WithName("ListFunctions").WithSummary("The supporting functions templates may name, with their schemas.")
            .Produces<IReadOnlyList<FunctionCatalogueItem>>().RequirePermission(Permission.Read, ReadScope);
        catalogue.MapGet("/ontologies", OntologiesAsync).WithName("ListOntologies").WithSummary("The ontologies templates may name: the built-in ones and the current version of each of the tenant's, with their types.")
            .Produces<IReadOnlyList<OntologyCatalogueItem>>().RequirePermission(Permission.Read, ReadScope);
        catalogue.MapGet("/strategies", (TemplateCatalogue c, HttpContext h) => Tagged(c, h, c.Strategies)).WithName("ListStrategies").WithSummary("The retrieval strategies templates and requests may name, with the schema of each one's section and what it needs.")
            .Produces<IReadOnlyList<StrategyInfo>>().RequirePermission(Permission.Read, ReadScope);
        catalogue.MapGet("/profiles", (TemplateCatalogue c, HttpContext h) => Tagged(c, h, c.Profiles)).WithName("ListProfiles").WithSummary("The built-in RAG profiles, with the schema of their parameters and whether this host can serve each.")
            .Produces<IReadOnlyList<ProfileCatalogItem>>().RequirePermission(Permission.Read, ReadScope);
        actions.MapPost("/datasets/{datasetId}:apply-profile", ApplyProfileAsync).WithName("ApplyProfile").WithSummary("Applies a RAG profile to a dataset: tenant templates for the parameters' values, and the dataset's ingestion pins; a dry run says what it would do.")
            .Produces<ProfileApplyResponse>().ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequirePermission(Permission.Edit, WriteScope, DatasetResource).Audited("dataset.profile_applied", DatasetResource, "datasetId");
        catalogue.MapGet("/capabilities", (TemplateCatalogue c, HttpContext h) => Tagged(c, h, c.Capabilities)).WithName("ListCapabilities").WithSummary("The strategies, functions and host capabilities templates may name.")
            .Produces<CapabilitiesCatalogue>().RequirePermission(Permission.Read, ReadScope);

        templates.MapPost("/{kind}/{name}:set-current", SetCurrentAsync).WithName("SetCurrentTemplateVersion").WithSummary("Makes a version the one a reference without a version resolves to.")
            .Produces<TemplateResponse>().RequirePermission(Permission.Edit, WriteScope).Audited("template.set_current");
    }

    private const string DatasetResource = "dataset";

    private static async Task<IResult> ApplyProfileAsync(string datasetId, ApplyProfileRequest request, ProfileApplier profiles, HttpContext context)
    {
        if (!DatasetId.TryParse(datasetId, out var dataset))
        {
            return Error.NotFound("dataset.not_found", "No such dataset exists, or you may not see it.").ToProblem();
        }

        var applied = await profiles.ApplyAsync(dataset, request, context.RequestAborted).ConfigureAwait(false);
        return applied.IsFailure ? applied.Error.ToProblem()
            : applied.Value.Findings.Count > 0 ? Results.UnprocessableEntity(applied.Value)
            : Results.Ok(applied.Value);
    }

    private static async Task<IResult> ListAsync(string? kind, string? search, TemplateService templates, HttpContext context)
    {
        TemplateKind? only = null;
        if (kind is not null)
        {
            if (!TemplateKinds.TryParse(kind, out var parsed))
            {
                return Error.Validation("validation.invalid", $"'{kind}' is not a template kind.").ToProblem();
            }

            only = parsed;
        }

        return Results.Ok(await templates.ListAsync(only, search, context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> GetAsync(string kind, string name, TemplateService templates, HttpContext context) =>
        TemplateKinds.TryParse(kind, out var parsed)
            ? (await templates.GetAsync(parsed, name, context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : TemplateService.NotFound.ToProblem();

    private static Task<IResult> GetBuiltInAsync(string kind, string name, TemplateService templates, HttpContext context) =>
        GetAsync(kind, TemplateReference.BuiltInPrefix + name, templates, context);

    private static async Task<IResult> GetVersionAsync(string kind, string name, int number, string? form, TemplateService templates, HttpContext context)
    {
        if (!TemplateKinds.TryParse(kind, out var parsed))
        {
            return TemplateService.NotFound.ToProblem();
        }

        var version = await templates.GetVersionAsync(parsed, name, number, string.Equals(form, "source", StringComparison.Ordinal), context.RequestAborted).ConfigureAwait(false);
        if (version.IsFailure)
        {
            return version.Error.ToProblem();
        }

        return WantsYaml(context)
            ? Results.Text(TemplateYaml.Write(JsonNode.Parse(version.Value.Document.GetRawText())), Yaml)
            : Results.Ok(version.Value);
    }

    private static Task<IResult> GetBuiltInVersionAsync(string kind, string name, int number, string? form, TemplateService templates, HttpContext context) =>
        GetVersionAsync(kind, TemplateReference.BuiltInPrefix + name, number, form, templates, context);

    private static async Task<IResult> UsageAsync(string kind, string name, TemplateService templates, HttpContext context) =>
        TemplateKinds.TryParse(kind, out var parsed)
            ? (await templates.UsageAsync(parsed, name, context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : TemplateService.NotFound.ToProblem();

    // A JSON body is { baseHash, document }. A YAML body is the document itself, with the base hash in If-Match or ?baseHash.
    private static async Task<IResult> SaveDraftAsync(string kind, string name, string? baseHash, TemplateService templates, HttpContext context)
    {
        if (!TemplateKinds.TryParse(kind, out var parsed))
        {
            return TemplateService.NotFound.ToProblem();
        }

        SaveDraftRequest? request;
        try
        {
            if (context.Request.ContentType is { } type && type.StartsWith(Yaml, StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(context.Request.Body);
                var text = await reader.ReadToEndAsync(context.RequestAborted).ConfigureAwait(false);
                var document = TemplateReader.Read(text, TemplateFormat.Yaml);
                var ifMatch = context.Request.Headers.IfMatch.ToString().Trim('"');
                var hash = baseHash ?? (ifMatch.Length > 0 ? ifMatch : null);
                request = new SaveDraftRequest(hash, JsonSerializer.SerializeToElement(document.Root));
            }
            else
            {
                request = await context.Request.ReadFromJsonAsync<SaveDraftRequest>(context.RequestAborted).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return Error.Unprocessable(TemplateErrorCodes.Invalid, exception.Message)
                .WithMetadata("findings", new[] { TemplateChecks.Error("TPL-101", string.Empty, exception.Message) }).ToProblem();
        }

        if (request is null)
        {
            return Error.Validation("validation.invalid", "The body is a draft: { \"baseHash\": …, \"document\": { … } }.").ToProblem();
        }

        return (await templates.SaveDraftAsync(parsed, name, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
    }

    private static async Task<IResult> PublishAsync(string kind, string name, PublishRequest request, TemplateService templates, HttpContext context) =>
        TemplateKinds.TryParse(kind, out var parsed)
            ? (await templates.PublishAsync(parsed, name, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : TemplateService.NotFound.ToProblem();

    private static async Task<IResult> RollOutAsync(string name, OntologyRolloutRequest request, OntologyRollout rollout, HttpContext context) =>
        (await rollout.RollOutAsync(name, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> RetireAsync(string kind, string name, VersionStateRequest request, TemplateService templates, HttpContext context) =>
        TemplateKinds.TryParse(kind, out var parsed)
            ? (await templates.RetireAsync(parsed, name, request.Version, context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : TemplateService.NotFound.ToProblem();

    private static async Task<IResult> RestoreAsync(string kind, string name, VersionStateRequest request, TemplateService templates, HttpContext context) =>
        TemplateKinds.TryParse(kind, out var parsed)
            ? (await templates.RestoreAsync(parsed, name, request.Version, context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : TemplateService.NotFound.ToProblem();

    private static async Task<IResult> SetCurrentAsync(string kind, string name, SetCurrentRequest request, TemplateService templates, HttpContext context) =>
        TemplateKinds.TryParse(kind, out var parsed)
            ? (await templates.SetCurrentAsync(parsed, name, request.Version, context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : TemplateService.NotFound.ToProblem();

    private static async Task<IResult> ValidateAsync(ValidateTemplateRequest request, TemplateValidator validator, HttpContext context)
    {
        if (request.Document.ValueKind != JsonValueKind.Object || JsonNode.Parse(request.Document.GetRawText()) is not JsonObject document)
        {
            return Error.Validation("validation.invalid", "The document is a JSON object.").ToProblem();
        }

        var stage = request.Stage switch
        {
            null or "publish" => ValidationStage.Publish,
            "draft" => ValidationStage.Draft,
            _ => (ValidationStage?)null,
        };
        if (stage is null)
        {
            return Error.Validation("validation.invalid", "The stage is 'draft' or 'publish'.").ToProblem();
        }

        var head = new TemplateDocument(document);
        if (head.Kind is not { } kind)
        {
            return Results.Ok(new ValidateTemplateResponse([TemplateChecks.Error("TPL-101", "/kind", $"The kind is one of {string.Join(", ", TemplateKinds.All.Select(k => k.ToWire()))}.")], null, null));
        }

        var report = await validator.ValidateAsync(kind, name: null, document, stage.Value, context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new ValidateTemplateResponse(report.Findings, report.Identity is null ? null : TemplateService.IdentityPrefix + report.Identity,
            report.Resolved is null ? null : JsonSerializer.SerializeToElement(report.Resolved)));
    }

    private static async Task<IResult> OntologiesAsync(TemplateService templates, ResolvedTemplateCache cache, HttpContext context)
    {
        static OntologyCatalogueItem Item(string reference, string identity, JsonElement document, bool builtIn)
        {
            var node = JsonNode.Parse(document.GetRawText())!.AsObject();
            var model = OntologyModel.From(node);
            return new OntologyCatalogueItem(reference, TemplateService.IdentityPrefix + identity, node["description"]?.GetValue<string>(), builtIn,
                [.. model.EntityTypes.Select(type => new OntologyEntityItem(type.Name, type.Description, type.Aliases, [.. type.Attributes.Select(attribute => attribute.Name)]))],
                [.. model.RelationTypes.Select(relation => new OntologyRelationItem(relation.Name, relation.From, relation.To, relation.Symmetric))]);
        }

        var items = cache.BuiltIn.Where(template => template.Kind == TemplateKind.Ontology)
            .OrderBy(template => template.Name, StringComparer.Ordinal)
            .Select(template => Item($"{template.Name}@{template.Version}", template.Identity, template.Document, builtIn: true))
            .ToList();
        foreach (var summary in (await templates.ListAsync(TemplateKind.Ontology, null, context.RequestAborted).ConfigureAwait(false))
            .Where(summary => !summary.Name.StartsWith(TemplateReference.BuiltInPrefix, StringComparison.Ordinal) && (summary.CurrentVersion ?? summary.LatestVersion) is not null))
        {
            var version = await templates.GetVersionAsync(TemplateKind.Ontology, summary.Name, (summary.CurrentVersion ?? summary.LatestVersion)!.Value, source: false, context.RequestAborted).ConfigureAwait(false);
            if (version.IsSuccess)
            {
                var identity = version.Value.Identity.StartsWith(TemplateService.IdentityPrefix, StringComparison.Ordinal) ? version.Value.Identity[TemplateService.IdentityPrefix.Length..] : version.Value.Identity;
                items.Add(Item($"{summary.Name}@{version.Value.Version}", identity, version.Value.Document, builtIn: false));
            }
        }

        return Results.Ok(items);
    }

    private static async Task<IResult> ExportAsync(ExportTemplatesRequest request, TemplateArchive archive, HttpContext context)
    {
        var result = await archive.ExportAsync(request, context.RequestAborted).ConfigureAwait(false);
        return result.IsSuccess ? Results.File(result.Value, TemplateArchiveFormat.MediaType, "templates.zip") : result.Error.ToProblem();
    }

    private static async Task<IResult> ImportAsync(TemplateArchive archive, HttpContext context)
    {
        if (context.Request.ContentLength > TemplateArchiveFormat.MaximumBytes)
        {
            return Error.PayloadTooLarge(TemplateErrorCodes.Invalid, "An archive is at most 50 MiB.").ToProblem();
        }

        using var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body, context.RequestAborted).ConfigureAwait(false);
        var result = await archive.ImportAsync(body.ToArray(), context.RequestAborted).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok(result.Value) : result.Error.ToProblem();
    }

    private static async Task<IResult> TestAsync(TemplateTestRequest request, TemplateTests tests, HttpContext context)
    {
        var result = await tests.RunAsync(request, WriteScope, context.RequestAborted).ConfigureAwait(false);
        return result.IsSuccess ? Results.Ok(result.Value) : result.Error.ToProblem();
    }

    // A catalogue answer with its entity tag; 304 when the client's copy still holds.
    private static IResult Tagged<T>(TemplateCatalogue catalogue, HttpContext context, Func<T> answer)
    {
        var tag = catalogue.Tag();
        context.Response.Headers.ETag = tag;
        return context.Request.Headers.IfNoneMatch.Any(value => value == tag) ? Results.StatusCode(StatusCodes.Status304NotModified) : Results.Ok(answer());
    }

    private static bool WantsYaml(HttpContext context) =>
        context.Request.Headers.Accept.Any(value => value is not null && value.Contains(Yaml, StringComparison.OrdinalIgnoreCase));
}
