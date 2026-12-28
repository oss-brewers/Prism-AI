using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Deployment.Tests.Compliance;

/// <summary>The kinds of data the inventory follows (NFR-PRIV-001; GDPR Art. 30 records of processing).</summary>
public static class DataCategory
{
    /// <summary>Tenants, API keys (the hashes of their secrets) and grants to the subjects and groups of the deployment's identity provider.</summary>
    public const string Access = "Access data";

    /// <summary>What a tenant's callers bring and make: documents and files, their text, questions, memories, templates and skills.</summary>
    public const string Content = "Tenant content";

    /// <summary>What the platform derives from content: chunks, vectors, previews, stage results, caches, compiled artifacts.</summary>
    public const string Derived = "Derived data";

    /// <summary>Connector credentials, model connections' credentials, webhook secrets.</summary>
    public const string Secrets = "Secrets";

    /// <summary>The security audit trail.</summary>
    public const string Audit = "Audit records";

    /// <summary>Jobs, messages and leases, usage records, logs, metrics and traces, without content by default.</summary>
    public const string Operational = "Operational data";

    /// <summary>Every category, in the order the inventory lists them.</summary>
    public static IReadOnlyList<string> All { get; } = [Access, Content, Derived, Secrets, Audit, Operational];
}

/// <summary>
/// A store or an outbound destination of the inventory. The prose (what, how protected, how removed, who configures it)
/// is declared here; which plugins implement it and which configuration keys name its endpoint are read from the code.
/// </summary>
/// <param name="Name">The store or destination.</param>
/// <param name="IsStore">True for a store Prism-RAG keeps data in; false for a destination it sends data to.</param>
/// <param name="What">The data kept or sent.</param>
/// <param name="Categories">The data categories, from <see cref="DataCategory"/>.</param>
/// <param name="Ports">The ports whose plugins implement it.</param>
/// <param name="Prefixes">The configuration sections that configure it, each of which must exist in the options catalogue.</param>
/// <param name="Place">Where else it is configured, such as a route of the API; null when only by configuration.</param>
/// <param name="ConfiguredBy">Who decides that it is used.</param>
/// <param name="Protection">How the data is protected there (stores).</param>
/// <param name="Removal">How the data leaves it (stores).</param>
public sealed record DataFlowEntry(
    string Name,
    bool IsStore,
    string What,
    IReadOnlyList<string> Categories,
    IReadOnlyList<PortId> Ports,
    IReadOnlyList<string> Prefixes,
    string? Place,
    string ConfiguredBy,
    string Protection = "",
    string Removal = "");

/// <summary>An entry of the inventory with what the code says of it: the plugins that implement it and the keys that name its endpoint.</summary>
/// <param name="Entry">The declared entry.</param>
/// <param name="Plugins">The ids of the compiled-in plugins that implement it.</param>
/// <param name="EndpointKeys">The keys of the options catalogue that name where it is.</param>
/// <param name="Sections">The sections of the catalogue that configure it: its own, its infrastructure ports', and those of its plugins that have options.</param>
public sealed record ResolvedDataFlow(DataFlowEntry Entry, IReadOnlyList<string> Plugins, IReadOnlyList<string> EndpointKeys, IReadOnlyList<string> Sections);

/// <summary>
/// The data-flow inventory (WP-10.7; NFR-PRIV-001, 006): every store and outbound destination of Prism-RAG by data
/// category, generated from the code so that it cannot drift. The entries are declared below; the plugins that implement
/// each come from the manifests of the plugins compiled into the hosts, and the keys that name each endpoint from the
/// options catalogue. <c>DataFlowInventoryTests</c> fails when a port, a plugin or a key that names an endpoint is in no
/// entry, or when an entry names a section the catalogue does not have; the tables of
/// <c>docs/operate/data-flow-inventory.md</c> are rendered from it. What a running host actually reaches is the other half,
/// which <c>EgressInventoryTests</c> observes.
/// </summary>
public static partial class DataFlowInventory
{
    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    /// <summary>The stores and destinations.</summary>
    public static IReadOnlyList<DataFlowEntry> Entries { get; } =
    [
        new("PostgreSQL: access", true, "Tenants with their own domains and limits; API keys (the hashes of their secrets) with their permissions; grants of datasets, memories and templates to subjects and groups", [DataCategory.Access], [], ["ConnectionStrings:prismrag", "Prism:Rag:Database"], null, "Operator",
            "Hashes only for key secrets (SHA-256); row-level security by tenant, forced for the application's role", "Revocation and expiry of a key; with the resource a grant names; with the tenant's erasure (`POST /rag/v1/admin/tenants/{tenant}:erase`)"),
        new("PostgreSQL: tenant content", true, "Datasets, documents' metadata and access lists, chunks' overrides, ingestion runs and their stages, templates and skills, compiled artifacts and the graph, memories with their messages and items, data sources and their runs, evaluation sets", [DataCategory.Content, DataCategory.Derived], [], ["ConnectionStrings:prismrag"], null, "Operator",
            "Row-level security by tenant, forced for the application's role, and application query filters", "With the resource, the tenant's erasure, or the retention passes; checked by the deletion check (`GET /rag/v1/admin/deletion-check`)"),
        new("Audit sink", true, "Security-relevant actions with the actor's subject, the tenant, the target and the outcome, written through the outbox after the change committed", [DataCategory.Audit], [], [], "The host's audit sink: the log by default (category `PrismRag.Audit`)", "Operator",
            "No content: identifiers, hashes, counts and the names of settings only", "By the retention of the log or of the host's audit trail"),
        new("Blob store", true, "Original files, parsed documents, stage results, document images, skill files, exports, quarantined uploads", [DataCategory.Content, DataCategory.Derived], [PortId.BlobStore], [], null, "Operator",
            "Under the tenant's prefix; quarantined uploads apart, never served", "With the document or the tenant (by prefix); unreferenced blobs after the grace period; quarantined uploads after their retention"),
        new("Search store", true, "Chunks, summaries, claims, entities, community reports and memory items, with their text, vectors and access lists", [DataCategory.Content, DataCategory.Derived], [PortId.SearchIndex], [], null, "Operator",
            "A tenant filter on every query, which the plugin cannot omit", "With the document, the dataset or the tenant; checked by the deletion check"),
        new("Secret store", true, "Connector credentials, the credentials of model connections that Prism Gateway reads through it, webhook secrets", [DataCategory.Secrets], [PortId.SecretStore], [], null, "Operator",
            "Encrypted (Data Protection with a purpose per tenant and the key ring under the key-encryption key, or the vault's own); never returned or logged", "With the resource that refers to it"),
        new("Cache", true, "Query embeddings, and enrichment and extraction results keyed by content", [DataCategory.Derived], [PortId.Cache], [], null, "Operator",
            "Keyed by tenant; in each host's memory unless a cache is configured", "By expiry, and with the tenant"),
        new("Queue, bus and leases", true, "Jobs, events and leases between hosts", [DataCategory.Operational], [PortId.JobQueue, PortId.EventBus, PortId.Leases], [], null, "Operator",
            "Messages carry identifiers, not content, except job payloads of the same deployment", "When processed; dead letters until redriven or discarded"),
        new("Model providers, through Prism Gateway", false, "Prompts, retrieved passages, documents for vision parsing and images for description; after the redaction hook when it is on (the gateway applies Prism-RAG's redactor)", [DataCategory.Content], [PortId.GatewayProvider], ["Prism:Rag:Models:Features"], "Prism Gateway's connections: `Prism:Gateway:Connections`, and its management API", "Operator (deployment connections); tenant administrators (tenant connections)"),
        new("Remote parsers, converters and transcription", false, "The documents they parse or convert, and the audio sent for transcription", [DataCategory.Content], [], ["Prism:Rag:Plugins:Catalogue:parsing.docling", "Prism:Rag:Plugins:Catalogue:parsing.document-intelligence", "Prism:Rag:Plugins:Catalogue:parsing.office:ConverterEndpoint", "Prism:Rag:Plugins:Catalogue:parsing.media:TranscriptionEndpoint"], null, "Operator"),
        new("Content scanning daemon", false, "Each upload's content, before it is kept", [DataCategory.Content], [PortId.ContentScanner], [], null, "Operator"),
        new("Connector sources", false, "Requests for the source's files and permissions, with the source's credentials", [DataCategory.Secrets], [PortId.Connector], [], "Data sources of a tenant (`/rag/v1/data-sources`)", "Tenant administrators"),
        new("Web search providers", false, "Search queries of the corrective strategy, when its template allows the web", [DataCategory.Content], [PortId.WebSearch], [], null, "Operator"),
        new("URL import", false, "A request for the URL", [DataCategory.Content], [], ["Prism:Rag:Knowledge:UrlImport"], null, "The caller who imports"),
        new("Usage sink", false, "Usage records (pages parsed, bytes stored) by tenant, when a plugin provides the port; model usage is Prism Gateway's ledger", [DataCategory.Operational], [PortId.UsageSink], [], null, "Operator"),
        new("Outbound webhooks", false, "Event payloads: identifiers and states, not document text", [DataCategory.Operational], [], [], "Webhook subscriptions of a tenant (`/rag/v1/webhook-subscriptions`)", "Tenant administrators"),
        new("Token issuers", false, "Requests for each issuer's discovery document and signing keys, to validate access tokens; nothing of a caller or a tenant", [DataCategory.Operational], [], ["Prism:Rag:Access:Issuers"], null, "Operator"),
        new("Telemetry collector (OTLP)", false, "Traces, metrics and logs; without content", [DataCategory.Operational], [], ["OTEL_EXPORTER_OTLP_ENDPOINT", "Prism:Rag:Telemetry:OtlpEndpoint"], null, "Operator"),
    ];

    /// <summary>
    /// The ports whose plugins send nothing out of the process themselves: what they need of a model goes through Prism
    /// Gateway, and so to the model providers above; a supporting function calls nothing at all. A parser that
    /// calls a service is in <see cref="Entries"/> by its section.
    /// </summary>
    public static IReadOnlyList<PortId> InProcess { get; } =
        [PortId.DocumentParser, PortId.LayoutAnalyzer, PortId.Chunker, PortId.Enricher, PortId.KnowledgeCompiler, PortId.TextAnalyzer, PortId.RetrievalStep, PortId.FusionStrategy, PortId.KnowledgeFunction, PortId.RetrievalStrategy];

    /// <summary>Keys that name an address of the platform's own, where it is reached, not where it sends.</summary>
    public static IReadOnlyList<string> Inbound { get; } = ["ASPNETCORE_URLS", "Prism:Rag:PublicUrl"];

    /// <summary>Every port of the contract.</summary>
    public static IReadOnlyList<PortId> AllPorts { get; } =
        [.. typeof(PortId).GetProperties(BindingFlags.Public | BindingFlags.Static).Where(property => property.PropertyType == typeof(PortId)).Select(property => (PortId)property.GetValue(null)!)];

    /// <summary>The manifests of the plugins compiled into the hosts, but the test toolkit's.</summary>
    public static IReadOnlyList<PluginManifest> Plugins(IEnumerable<Assembly> assemblies) =>
        [.. assemblies
            .SelectMany(assembly => assembly.GetCustomAttributes<PrismRagPluginAttribute>())
            .Select(attribute => ((IPrismRagPlugin)Activator.CreateInstance(attribute.PluginType)!).Manifest)
            .Where(manifest => !manifest.Id.StartsWith("testing.", StringComparison.Ordinal))
            .OrderBy(manifest => manifest.Id, StringComparer.Ordinal)];

    /// <summary>Whether a key names an endpoint: a connection string, a key named as an address, or a property of the type <see cref="Uri"/>.</summary>
    public static bool IsEndpoint(CatalogueEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var last = entry.Key.Split(':')[^1];
        return entry.Key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase) || EndpointName().IsMatch(last) || entry.Path is [.., { PropertyType: var type }] && (Nullable.GetUnderlyingType(type) ?? type) == typeof(Uri);
    }

    /// <summary>Whether an entry claims a key: by one of its sections, or as the options of a plugin of one of its ports.</summary>
    public static bool Claims(DataFlowEntry entry, string key, IReadOnlyList<PluginManifest> plugins)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(key);
        if (entry.Prefixes.Any(prefix => Under(key, prefix)))
        {
            return true;
        }

        return entry.Ports.Any(port => Under(key, $"Prism:Rag:Plugins:{port}")
            || plugins.Any(plugin => plugin.Implements.Contains(port) && Under(key, $"Prism:Rag:Plugins:Catalogue:{plugin.Id}")));
    }

    /// <summary>Each entry with its plugins and the keys of the catalogue that name its endpoints.</summary>
    public static IReadOnlyList<ResolvedDataFlow> Resolve(OptionsCatalogue catalogue, IReadOnlyList<PluginManifest> plugins)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(plugins);
        var endpoints = catalogue.Entries.Where(IsEndpoint).Select(entry => entry.Key).ToList();
        return [.. Entries.Select(entry =>
        {
            var implementing = plugins.Where(plugin => plugin.Implements.Any(entry.Ports.Contains) || entry.Prefixes.Any(prefix => Under($"Prism:Rag:Plugins:Catalogue:{plugin.Id}", prefix) || Under(prefix, $"Prism:Rag:Plugins:Catalogue:{plugin.Id}"))).Select(plugin => plugin.Id).ToList();
            var sections = entry.Prefixes
                .Concat(entry.Ports.Where(port => port.IsInfrastructure).Select(port => $"Prism:Rag:Plugins:{port}"))
                .Concat(entry.Ports.Any(port => !port.IsInfrastructure)
                    ? implementing.Select(id => $"Prism:Rag:Plugins:Catalogue:{id}").Where(section => catalogue.Entries.Any(key => Under(key.Key, section)))
                    : [])
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return new ResolvedDataFlow(entry, implementing, [.. endpoints.Where(key => Claims(entry, key, plugins))], sections);
        })];
    }

    /// <summary>The three tables of the page: the stores, the destinations, and both by data category.</summary>
    public static (string Stores, string Destinations, string Categories) Render(IReadOnlyList<ResolvedDataFlow> flows)
    {
        ArgumentNullException.ThrowIfNull(flows);
        var stores = new StringBuilder("| Store | Data | Categories | Implementations | Protected by | Removed | Setting |\n|---|---|---|---|---|---|---|\n");
        foreach (var flow in flows.Where(flow => flow.Entry.IsStore))
        {
            stores.Append(Row(flow.Entry.Name, flow.Entry.What, string.Join(", ", flow.Entry.Categories), Implementations(flow), flow.Entry.Protection, flow.Entry.Removal, Settings(flow)));
        }

        var destinations = new StringBuilder("| Destination | What is sent | Categories | Implementations | Configured by | Setting or place |\n|---|---|---|---|---|---|\n");
        foreach (var flow in flows.Where(flow => !flow.Entry.IsStore))
        {
            destinations.Append(Row(flow.Entry.Name, flow.Entry.What, string.Join(", ", flow.Entry.Categories), Implementations(flow), flow.Entry.ConfiguredBy, Settings(flow)));
        }

        var categories = new StringBuilder("| Category | Kept in | Sent to |\n|---|---|---|\n");
        foreach (var category in DataCategory.All)
        {
            categories.Append(Row(
                category,
                string.Join("; ", flows.Where(flow => flow.Entry.IsStore && flow.Entry.Categories.Contains(category)).Select(flow => flow.Entry.Name)) is { Length: > 0 } kept ? kept : "—",
                string.Join("; ", flows.Where(flow => !flow.Entry.IsStore && flow.Entry.Categories.Contains(category)).Select(flow => flow.Entry.Name)) is { Length: > 0 } sent ? sent : "—"));
        }

        return (stores.ToString(), destinations.ToString(), categories.ToString());
    }

    /// <summary>The inventory as JSON for the evidence pack.</summary>
    public static string ToJson(IReadOnlyList<ResolvedDataFlow> flows) => JsonSerializer.Serialize(
        flows.Select(flow => new
        {
            name = flow.Entry.Name,
            kind = flow.Entry.IsStore ? "store" : "destination",
            what = flow.Entry.What,
            categories = flow.Entry.Categories,
            ports = flow.Entry.Ports.Select(port => port.Value),
            plugins = flow.Plugins,
            endpointKeys = flow.EndpointKeys,
            sections = flow.Sections,
            place = flow.Entry.Place,
            configuredBy = flow.Entry.ConfiguredBy,
            protection = flow.Entry.Protection,
            removal = flow.Entry.Removal,
        }),
        _indented);

    /// <summary>Replaces the generated block of a page between its markers.</summary>
    public static string Replace(string page, string block, string content)
    {
        ArgumentNullException.ThrowIfNull(page);
        var start = $"<!-- data-flow:{block}:start (generated by DataFlowInventoryTests; do not edit) -->\n";
        var end = $"<!-- data-flow:{block}:end -->";
        var from = page.IndexOf(start, StringComparison.Ordinal);
        var to = page.IndexOf(end, StringComparison.Ordinal);
        if (from < 0 || to < from)
        {
            throw new InvalidOperationException($"The page has no generated block '{block}'.");
        }

        return string.Concat(page.AsSpan(0, from + start.Length), content, page.AsSpan(to));
    }

    private static bool Under(string key, string prefix) =>
        string.Equals(key, prefix, StringComparison.OrdinalIgnoreCase) || key.StartsWith(prefix + ":", StringComparison.OrdinalIgnoreCase);

    private static string Implementations(ResolvedDataFlow flow) =>
        flow.Plugins.Count == 0 ? "built in" : string.Join(", ", flow.Plugins.Select(id => $"`{id}`"));

    private static string Settings(ResolvedDataFlow flow)
    {
        var parts = flow.Sections.Select(section => $"`{section}`").ToList();
        if (flow.Entry.Place is { } place)
        {
            parts.Add(place);
        }

        return parts.Count == 0 ? "—" : string.Join("; ", parts);
    }

    private static string Row(params string[] cells) =>
        "| " + string.Join(" | ", cells.Select(cell => cell.Replace("|", "\\|", StringComparison.Ordinal))) + " |\n";

    [GeneratedRegex(@"(Endpoint|Url|Uri|Urls|Host|Address|ConnectionString|ConnectionStringFile|Configuration|Authority|ServiceUrl)$", RegexOptions.IgnoreCase)]
    private static partial Regex EndpointName();
}
