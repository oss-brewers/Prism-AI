using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Primitives;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Server;

/// <summary>The groups of Prism-RAG's routes a host maps (L11, section 2).</summary>
[Flags]
public enum PrismRagRouteGroups
{
    /// <summary>No route.</summary>
    None = 0,

    /// <summary>Datasets, documents, chunks, files, tags, metadata and navigation.</summary>
    Knowledge = 1 << 0,

    /// <summary>Uploads, parsing and ingestion runs, and their events.</summary>
    Ingestion = 1 << 1,

    /// <summary>Templates and a dataset's template pins.</summary>
    Templates = 1 << 2,

    /// <summary>Skills.</summary>
    Skills = 1 << 3,

    /// <summary>The catalogue of components, templates, strategies and profiles.</summary>
    Catalogue = 1 << 4,

    /// <summary>Compilation templates and a dataset's compiled artifacts.</summary>
    Compilation = 1 << 5,

    /// <summary>A dataset's graph: entities, communities and neighbours.</summary>
    Graph = 1 << 6,

    /// <summary>Retrieval, answers and citations.</summary>
    Retrieval = 1 << 7,

    /// <summary>The retrieval tools as routes.</summary>
    Tools = 1 << 8,

    /// <summary>Evaluation sets and runs.</summary>
    Evaluation = 1 << 9,

    /// <summary>Memories.</summary>
    Memory = 1 << 10,

    /// <summary>Data sources, their links and runs, and connectors.</summary>
    Sources = 1 << 11,

    /// <summary>Keys, grants and the caller.</summary>
    Access = 1 << 12,

    /// <summary>Operators' routes, operations, the system, webhooks and quarantined uploads.</summary>
    Administration = 1 << 13,

    /// <summary>The external retrieval API.</summary>
    External = 1 << 14,

    /// <summary>Every group.</summary>
    All = (1 << 15) - 1,
}

/// <summary>Which group a route is of, by its path under <c>/rag/v1</c>.</summary>
public static class PrismRagRouteGroupRules
{
    // A dataset's sub-resources that belong to a group other than Knowledge, by their first segment.
    private static readonly Dictionary<string, PrismRagRouteGroups> _datasetParts = new(StringComparer.Ordinal)
    {
        ["grants"] = PrismRagRouteGroups.Access,
        ["templates"] = PrismRagRouteGroups.Templates,
        ["skills"] = PrismRagRouteGroups.Skills,
        ["artifacts"] = PrismRagRouteGroups.Compilation,
        ["compilation"] = PrismRagRouteGroups.Compilation,
        ["graph"] = PrismRagRouteGroups.Graph,
        ["evaluation-sets"] = PrismRagRouteGroups.Evaluation,
        ["data-sources"] = PrismRagRouteGroups.Sources,
        ["ingestion-runs"] = PrismRagRouteGroups.Ingestion,
        ["uploads"] = PrismRagRouteGroups.Ingestion,
        ["events"] = PrismRagRouteGroups.Ingestion,
        ["reembed"] = PrismRagRouteGroups.Ingestion,
        ["documents:parse"] = PrismRagRouteGroups.Ingestion,
        ["documents:cancel"] = PrismRagRouteGroups.Ingestion,
        ["documents:retry"] = PrismRagRouteGroups.Ingestion,
        ["documents:reapply"] = PrismRagRouteGroups.Ingestion,
    };

    // The groups by the first segment of the path.
    private static readonly Dictionary<string, PrismRagRouteGroups> _roots = new(StringComparer.Ordinal)
    {
        ["admin"] = PrismRagRouteGroups.Administration,
        ["operations"] = PrismRagRouteGroups.Administration,
        ["system"] = PrismRagRouteGroups.Administration,
        ["webhook-subscriptions"] = PrismRagRouteGroups.Administration,
        ["uploads"] = PrismRagRouteGroups.Administration,
        ["api-keys"] = PrismRagRouteGroups.Access,
        ["grants"] = PrismRagRouteGroups.Access,
        ["whoami"] = PrismRagRouteGroups.Access,
        ["catalog"] = PrismRagRouteGroups.Catalogue,
        ["templates"] = PrismRagRouteGroups.Templates,
        ["skills"] = PrismRagRouteGroups.Skills,
        ["compilation-template-groups"] = PrismRagRouteGroups.Compilation,
        ["compilation-templates"] = PrismRagRouteGroups.Compilation,
        ["retrieval"] = PrismRagRouteGroups.Retrieval,
        ["answers"] = PrismRagRouteGroups.Retrieval,
        ["citations"] = PrismRagRouteGroups.Retrieval,
        ["tools"] = PrismRagRouteGroups.Tools,
        ["memories"] = PrismRagRouteGroups.Memory,
        ["data-sources"] = PrismRagRouteGroups.Sources,
        ["connectors"] = PrismRagRouteGroups.Sources,
        ["oauth"] = PrismRagRouteGroups.Sources,
        ["ingestion-runs"] = PrismRagRouteGroups.Ingestion,
        ["external"] = PrismRagRouteGroups.External,
        ["datasets"] = PrismRagRouteGroups.Knowledge,
        ["documents"] = PrismRagRouteGroups.Knowledge,
        ["files"] = PrismRagRouteGroups.Knowledge,
        ["folders"] = PrismRagRouteGroups.Knowledge,
    };

    /// <summary>The group of a route pattern, or <see cref="PrismRagRouteGroups.None"/> for one outside <c>/rag/v1</c> or of no group.</summary>
    public static PrismRagRouteGroups Of(string? pattern)
    {
        var path = "/" + (pattern ?? string.Empty).TrimStart('/');
        var root = EndpointModuleExtensions.ApiRoot + "/";
        if (!path.StartsWith(root, StringComparison.Ordinal))
        {
            return PrismRagRouteGroups.None;
        }

        var segments = path[root.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return PrismRagRouteGroups.None;
        }

        // A memory's grants are Access's, as a dataset's are.
        if (segments[0] == "memories" && segments.Length > 2 && segments[2] == "grants")
        {
            return PrismRagRouteGroups.Access;
        }

        // An action, such as documents:parse, is of the group named for it, or else of its resource's.
        if (segments[0] == "datasets" && segments.Length > 2 && (_datasetParts.TryGetValue(segments[2], out var part) || _datasetParts.TryGetValue(Resource(segments[2]), out part)))
        {
            return part;
        }

        return _roots.TryGetValue(segments[0], out var group) ? group : _roots.GetValueOrDefault(Resource(segments[0]));
    }

    private static string Resource(string segment) => segment.Split(':')[0];
}

/// <summary>
/// Collects the routes Prism-RAG's modules map, so that only those of the groups a host chose reach its route table.
/// </summary>
internal sealed class GroupedRouteBuilder(IEndpointRouteBuilder inner) : IEndpointRouteBuilder
{
    public IServiceProvider ServiceProvider => inner.ServiceProvider;

    public ICollection<EndpointDataSource> DataSources { get; } = [];

    public IApplicationBuilder CreateApplicationBuilder() => inner.CreateApplicationBuilder();
}

/// <summary>The routes of the groups chosen, of the sources the modules mapped into.</summary>
internal sealed class GroupedEndpointDataSource(ICollection<EndpointDataSource> sources, PrismRagRouteGroups groups) : EndpointDataSource
{
    private readonly Lock _gate = new();
    private IReadOnlyList<Endpoint>? _endpoints;

    public override IReadOnlyList<Endpoint> Endpoints
    {
        get
        {
            lock (_gate)
            {
                return _endpoints ??= [.. sources.SelectMany(source => source.Endpoints).Where(Kept)];
            }
        }
    }

    public override IChangeToken GetChangeToken() => new CompositeChangeToken([.. sources.Select(source => source.GetChangeToken())]);

    private bool Kept(Endpoint endpoint) =>
        groups == PrismRagRouteGroups.All
        || (endpoint is RouteEndpoint route && (PrismRagRouteGroupRules.Of(route.RoutePattern.RawText) & groups) != PrismRagRouteGroups.None);
}
