using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Functions;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Functions;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>
/// Retrieval (<see cref="IRetrievalService"/>; L08, section 1): resolves the request (its template narrowed by it, or its
/// own strategy and settings), checks it, finds the strategy, and has the strategy answer through the pipeline as a
/// service within the deadline and the budget. The response names the strategy and who it was answered for, and each
/// passage carries a signed handle. Each retrieval is a span of its own (<c>retrieve</c>, source <c>PrismRag.Retrieval</c>),
/// which the model calls it makes are children of, and is timed.
/// </summary>
internal sealed class RetrievalService(
    RetrievalPipeline pipeline,
    IKnowledgeContext workspace,
    IEnumerable<IFusionStrategy> fusions,
    RetrievalMetrics metrics,
    IDatasetCatalog catalog,
    StrategyRegistry strategies,
    IModelResolver models,
    IServiceProvider services,
    TimeProvider? clock = null) : IRetrievalService
{
    /// <summary>The longest a retrieval takes without a template's limit.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The model calls a retrieval makes without a template's limit.</summary>
    public const int DefaultModelCalls = 24;

    /// <summary>The tokens a retrieval spends without a template's limit.</summary>
    public const long DefaultTokens = 200_000;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken) =>
        RetrieveAsync(request, null, cancellationToken);

    /// <summary>A retrieval with a template already resolved, such as an unsaved one a test runs (C5.1).</summary>
    internal async Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, ResolvedTemplate? given, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var current = workspace.Current ?? throw new InvalidOperationException("A retrieval runs in a workspace.");
        if (given is null)
        {
            request = await DatasetRetrievalTemplate.WithDefaultAsync(request, catalog, cancellationToken).ConfigureAwait(false);
        }

        var resolved = await ResolveAsync(request, given, cancellationToken).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return resolved.Error;
        }

        var (retrieval, body) = resolved.Value;
        if (strategies.Find(retrieval.Strategy) is not { } strategy)
        {
            return Error.Validation(StrategyErrorCodes.Unknown, $"strategy: no strategy '{retrieval.Strategy}' is registered; the strategies are {string.Join(", ", strategies.All.Select(s => s.Descriptor.Id))}.");
        }

        if (Unavailable(strategy.Descriptor) is { } missing)
        {
            return Error.Conflict(StrategyErrorCodes.Unavailable, $"strategy: '{retrieval.Strategy}' needs {missing}, which this deployment does not give.");
        }

        using var activity = RetrievalMetrics.Source.StartActivity("retrieve");
        activity?.SetTag("prism.rag.retrieval.datasets", retrieval.Datasets.Count);
        activity?.SetTag("prism.rag.retrieval.strategy", retrieval.Strategy);
        var started = _clock.GetTimestamp();
        var now = _clock.GetUtcNow();
        var limit = now + (body?.TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : DefaultTimeout);
        var deadline = request.Deadline is { } asked && asked < limit ? asked : limit;
        var budget = new StrategyBudget(body?.ModelCalls ?? DefaultModelCalls, body?.Tokens ?? DefaultTokens);
        var service = new ResolvedPipeline(pipeline, workspace, retrieval);
        var principal = workspace.Principal ?? new KnowledgePrincipal(current, workspace.User?.ToString() ?? "system", workspace.User is null ? PrincipalKind.System : PrincipalKind.User);
        var context = new StrategyContext
        {
            Request = retrieval,
            Principal = principal,
            Settings = retrieval.StrategySettings,
            Deadline = deadline,
            Budget = budget,
            Pipeline = service,
            Models = new StrategyModels(models, budget, deadline, retrieval.Datasets[0].ToString()),
            WebSearch = services.GetService<IWebSearchProvider>(),
            Services = services,
        };
        var answered = await strategy.RetrieveAsync(context, cancellationToken).ConfigureAwait(false);
        if (answered.IsFailure)
        {
            activity?.SetTag("prism.rag.error.code", answered.Error.Code);
            activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error);
            return answered.Error;
        }

        var response = answered.Value;
        var chunks = await PostprocessAsync(body?.Postprocess ?? [], response.Chunks, current, cancellationToken).ConfigureAwait(false);
        var refs = services.GetService<IPassageRefs>();
        response = response with
        {
            Chunks = refs is null ? chunks : [.. chunks.Select(chunk => chunk.Dataset.IsEmpty ? chunk : chunk with { Ref = refs.Issue(new PassageRef(current, chunk.Dataset, chunk.Document, chunk.Id)) })],
            Strategy = retrieval.Strategy,
            Identity = new RetrievalIdentity(JsonNamingPolicy.CamelCase.ConvertName(principal.Kind.ToString()), principal.Subject, service.AccessApplied),
            EmbeddingModel = response.EmbeddingModel ?? service.EmbeddingModel,
            Trace = request.IncludeTrace ? response.Trace is { } trace ? trace with { Steps = [.. trace.Steps, .. context.Trace] } : null : null,
        };
        metrics.Returned(response.Chunks.Count);
        metrics.Took(_clock.GetElapsedTime(started).TotalMilliseconds);
        activity?.SetTag("prism.rag.retrieval.results", response.Chunks.Count);
        return response;
    }

    /// <summary>
    /// The request resolved (L08, section 1): with a template, its strategy, datasets and settings narrowed by the
    /// request's; without one, the request's own. The settings are then checked.
    /// </summary>
    internal async Task<Result<(ResolvedRetrieval Retrieval, RetrievalTemplateBody? Body)>> ResolveAsync(RetrievalRequest request, ResolvedTemplate? given, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Question))
        {
            return Invalid("question: a retrieval needs a question.");
        }

        if (request.Documents is not null && request.Documents.Any(document => document.IsEmpty))
        {
            return Invalid("documents: a document id is empty.");
        }

        if (request.Template is null && given is null)
        {
            if (request.Datasets is not { Count: > 0 } || request.Datasets.Any(dataset => dataset.IsEmpty))
            {
                return Invalid("datasets: a retrieval needs at least one dataset.");
            }

            if (Problem(request, fusions) is { } problem)
            {
                return Invalid(problem);
            }

            var own = new ResolvedRetrieval(request, request.Strategy ?? "hybrid", request.Settings, request.Datasets)
            {
                StrategySettings = request.StrategySettings ?? JsonElement.Parse("{}"),
            };
            return (own, (RetrievalTemplateBody?)null);
        }

        if (request.StrategySettings is not null)
        {
            return Error.Validation(StrategyErrorCodes.TemplateWidened, "strategySettings: a request that names a template takes the template's strategy settings.").WithMetadata("setting", "strategySettings");
        }

        Result<ResolvedTemplate> template;
        if (given is not null)
        {
            template = given;
        }
        else if (services.GetService<ITemplateResolver>() is { } templates)
        {
            template = await templates.ResolveAsync(TemplateKind.Retrieval, request.Template!, forNewPin: false, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return Invalid("template: this deployment has no template store.");
        }

        if (template.IsFailure)
        {
            return template.Error;
        }

        var body = RetrievalResolution.Read(template.Value.Document);
        if (request.Strategy is { } strategy && !string.Equals(strategy, body.Strategy, StringComparison.Ordinal))
        {
            return Error.Validation(StrategyErrorCodes.TemplateWidened, $"strategy: the template's strategy is '{body.Strategy}'.").WithMetadata("setting", "strategy");
        }

        var named = await DatasetsAsync(body.Datasets, cancellationToken).ConfigureAwait(false);
        if (named.IsFailure)
        {
            return named.Error;
        }

        var fallback = await DatasetsAsync(body.FallbackDatasets, cancellationToken).ConfigureAwait(false);
        if (fallback.IsFailure)
        {
            return fallback.Error;
        }

        IReadOnlyList<DatasetId> datasets;
        if (request.Datasets is { Count: > 0 } asked)
        {
            if (named.Value.Count > 0 && asked.Any(dataset => !named.Value.Contains(dataset)))
            {
                return Error.Validation(StrategyErrorCodes.TemplateWidened, "datasets: a request may only name datasets of its template.").WithMetadata("setting", "datasets");
            }

            datasets = asked;
        }
        else if (named.Value.Count > 0)
        {
            datasets = named.Value;
        }
        else
        {
            return Invalid("datasets: the template names no datasets, so the request names them.");
        }

        var settings = RetrievalResolution.Narrow(body.Settings, request.Settings);
        if (settings.IsFailure)
        {
            return settings.Error;
        }

        if (SettingsProblem(settings.Value, fusions) is { } settingsProblem)
        {
            return Invalid(settingsProblem);
        }

        if (request.Offset < 0 || request.Offset + settings.Value.TopN > SearchRequest.MaximumLimit)
        {
            return Invalid($"offset: from 0, with the page ending within the first {SearchRequest.MaximumLimit} results.");
        }

        var extra = fallback.Value.Where(dataset => !datasets.Contains(dataset)).ToList();
        var resolved = new ResolvedRetrieval(request, body.Strategy, settings.Value, [.. datasets, .. extra])
        {
            TemplateIdentity = "sha256:" + template.Value.Identity,
            StrategySettings = body.StrategySettings,
            Answer = body.Answer,
            FallbackDatasets = extra,
        };
        return (resolved, body);
    }

    /// <summary>The first field of the request out of its range, or null.</summary>
    public static string? Problem(RetrievalRequest request, IEnumerable<IFusionStrategy> fusions)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(fusions);
        var settings = request.Settings;
        return string.IsNullOrWhiteSpace(request.Question) ? "question: a retrieval needs a question."
            : request.Template is null && (request.Datasets is not { Count: > 0 } || request.Datasets.Any(dataset => dataset.IsEmpty)) ? "datasets: a retrieval needs at least one dataset."
            : request.Documents is not null && request.Documents.Any(document => document.IsEmpty) ? "documents: a document id is empty."
            : settings is null ? "settings: the settings are missing."
            : SettingsProblem(settings, fusions) is { } problem ? problem
            : request.Offset < 0 || request.Offset + settings.TopN > SearchRequest.MaximumLimit ? $"offset: from 0, with the page ending within the first {SearchRequest.MaximumLimit} results."
            : null;
    }

    /// <summary>The first setting out of its range, the fusion included.</summary>
    public static string? SettingsProblem(RetrievalSettings settings, IEnumerable<IFusionStrategy> fusions)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(fusions);
        return settings.Problem()
            ?? (!fusions.Any(fusion => string.Equals(fusion.Id, settings.Fusion, StringComparison.Ordinal)) ? $"fusion: one of {string.Join(", ", fusions.Select(fusion => fusion.Id).Order(StringComparer.Ordinal))}." : null);
    }

    public async Task<Result> CheckAsync(IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(datasets);
        ArgumentNullException.ThrowIfNull(settings);
        if (SettingsProblem(settings, fusions) is { } problem)
        {
            return Invalid(problem);
        }

        var ids = datasets.Distinct().ToList();
        if (ids.Count == 0)
        {
            return Result.Success();
        }

        var found = await catalog.ReadableAsync(ids, cancellationToken).ConfigureAwait(false);
        if (found.Count != ids.Count)
        {
            return Error.NotFound(RetrievalErrors.DatasetNotFound, "A dataset does not exist, or you cannot see it.");
        }

        var embeddings = found.Select(dataset => dataset.EmbeddingModel).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return embeddings.Count > 1 || found.Select(dataset => dataset.EmbeddingDimensions).Distinct().Count() > 1
            ? Error.Validation(RetrievalErrors.EmbeddingModelsDiffer, $"The datasets use different embedding models ({string.Join(", ", embeddings)}). Choose datasets of one embedding model.")
            : Result.Success();
    }

    // The datasets a template names, by name or identifier, among those the caller may read.
    private async Task<Result<IReadOnlyList<DatasetId>>> DatasetsAsync(IReadOnlyList<string> named, CancellationToken cancellationToken)
    {
        if (named.Count == 0)
        {
            return Result.Success<IReadOnlyList<DatasetId>>([]);
        }

        var finder = services.GetService<ITemplateDatasets>();
        var found = new List<DatasetId>();
        foreach (var name in named)
        {
            if (DatasetId.TryParse(name, out var id))
            {
                found.Add(id);
            }
            else if (finder is not null && await finder.FindAsync(name, cancellationToken).ConfigureAwait(false) is { } dataset)
            {
                found.Add(dataset.Id);
            }
            else
            {
                return Error.NotFound(RetrievalErrors.DatasetNotFound, "A dataset of the template does not exist, or you cannot see it.");
            }
        }

        return found.Distinct().ToList();
    }

    // What of the strategy's needs this host does not give, or null.
    private string? Unavailable(StrategyDescriptor descriptor) =>
        descriptor.Requires.HasFlag(StrategyRequirements.HostRetriever) && services.GetService<PrismRag.Abstractions.Hosting.IAgenticRetriever>() is null ? "an agentic retriever from its host" : null;

    // The template's postprocess functions applied to each passage's text, in order.
    private async Task<IReadOnlyList<RankedChunk>> PostprocessAsync(IReadOnlyList<string> functions, IReadOnlyList<RankedChunk> chunks, TenantId tenant, CancellationToken cancellationToken)
    {
        if (functions.Count == 0 || services.GetService<FunctionInvoker>() is not { } invoker)
        {
            return chunks;
        }

        var context = new FunctionContext { Tenant = tenant, Now = _clock.GetUtcNow(), Options = JsonElement.Parse("{}") };
        var result = new List<RankedChunk>(chunks.Count);
        foreach (var chunk in chunks)
        {
            var text = chunk.Text;
            foreach (var function in functions)
            {
                var output = await invoker.InvokeAsync(function, new JsonObject { ["value"] = text }, context, cancellationToken).ConfigureAwait(false);
                if (output?["value"] is JsonValue value && value.TryGetValue<string>(out var changed))
                {
                    text = changed;
                }
            }

            result.Add(chunk with { Text = text, HighlightedText = string.Equals(text, chunk.Text, StringComparison.Ordinal) ? chunk.HighlightedText : null });
        }

        return result;
    }

    // A problem reads "field: what is wrong", and the API answers it with the field.
    private static ValidationError Invalid(string problem)
    {
        var field = problem[..problem.IndexOf(':', StringComparison.Ordinal)];
        return new ValidationError([new KeyValuePair<string, string>(field, problem[(field.Length + 2)..])], RetrievalErrors.Invalid, problem);
    }
}

