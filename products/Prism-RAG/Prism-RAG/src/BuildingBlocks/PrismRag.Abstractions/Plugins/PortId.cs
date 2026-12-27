namespace PrismRag.Abstractions.Plugins;

/// <summary>
/// The name of a port. A plugin lists the ports it implements in its manifest, and configuration selects a
/// provider for an infrastructure port under <c>Prism:Rag:Plugins:&lt;port&gt;:Provider</c>.
/// </summary>
/// <param name="Value">The name as it appears in configuration, for example <c>SearchIndex</c>.</param>
public readonly record struct PortId(string Value)
{
    // Infrastructure ports: one named provider serves the deployment.

    /// <summary>The search index.</summary>
    public static PortId SearchIndex { get; } = new("SearchIndex");

    /// <summary>The blob store.</summary>
    public static PortId BlobStore { get; } = new("BlobStore");

    /// <summary>The job queue.</summary>
    public static PortId JobQueue { get; } = new("JobQueue");

    /// <summary>The event bus.</summary>
    public static PortId EventBus { get; } = new("EventBus");

    /// <summary>The lease provider.</summary>
    public static PortId Leases { get; } = new("Leases");

    /// <summary>The secret store.</summary>
    public static PortId SecretStore { get; } = new("SecretStore");


    /// <summary>The usage sink.</summary>
    public static PortId UsageSink { get; } = new("UsageSink");


    /// <summary>
    /// The distributed cache, the second level of the platform's caches shared by its hosts. Optional: without a
    /// provider (or with <c>memory</c>), each host keeps its caches in its own memory.
    /// </summary>
    public static PortId Cache { get; } = new("Cache");

    // Catalogue ports: many implementations are active together.

    /// <summary>Model providers that plug into Prism Gateway, for a kind of model the gateway does not ship (C2.3).</summary>
    public static PortId GatewayProvider { get; } = new("GatewayProvider");

    /// <summary>Document parsers.</summary>
    public static PortId DocumentParser { get; } = new("DocumentParser");

    /// <summary>Layout analysers.</summary>
    public static PortId LayoutAnalyzer { get; } = new("LayoutAnalyzer");

    /// <summary>Chunkers.</summary>
    public static PortId Chunker { get; } = new("Chunker");

    /// <summary>Chunk enrichers.</summary>
    public static PortId Enricher { get; } = new("Enricher");

    /// <summary>Knowledge compilers.</summary>
    public static PortId KnowledgeCompiler { get; } = new("KnowledgeCompiler");

    /// <summary>Supporting functions, which templates name by <c>id@version</c> (C4.5, contract 2.1).</summary>
    public static PortId KnowledgeFunction { get; } = new("KnowledgeFunction");

    /// <summary>Retrieval strategies, which templates and requests name by identifier (C5.1, contract 2.2).</summary>
    public static PortId RetrievalStrategy { get; } = new("RetrievalStrategy");

    /// <summary>Data-source connectors.</summary>
    public static PortId Connector { get; } = new("Connector");


    /// <summary>Web search providers.</summary>
    public static PortId WebSearch { get; } = new("WebSearch");

    /// <summary>Text analysers.</summary>
    public static PortId TextAnalyzer { get; } = new("TextAnalyzer");

    /// <summary>Retrieval steps.</summary>
    public static PortId RetrievalStep { get; } = new("RetrievalStep");

    /// <summary>Fusion strategies.</summary>
    public static PortId FusionStrategy { get; } = new("FusionStrategy");




    /// <summary>Scanners of uploaded content (FR-FILE-008): every one the deployment enables scans each upload before it is kept.</summary>
    public static PortId ContentScanner { get; } = new("ContentScanner");


    /// <summary>The infrastructure ports, in the order the host checks them at start-up.</summary>
    public static IReadOnlyList<PortId> Infrastructure { get; } =
        [SearchIndex, BlobStore, JobQueue, EventBus, Leases, SecretStore, UsageSink, Cache];

    /// <summary>
    /// The ports contract version 2.0 removed (C3.6, L01 section 7), each with where it went: a plugin that implements one
    /// is refused with that message.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Removed { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Sandbox"] = "code sandboxes are Prism-Agents' (its sandbox providers)",
        ["WorkflowHost"] = "runs are hosted by Prism-Agents and Prism AI Workflow; ingestion runs on the stage runner",
        ["ModelProvider"] = "model providers are Prism Gateway's (register an IModelProvider under GatewayProvider)",
        ["Channel"] = "chat channels are Prism AI Studio's",
        ["AgentTool"] = "agent tools are Prism AI Studio's and Prism-Agents'",
        ["WorkflowNode"] = "canvas nodes are Prism AI Studio's",
        ["ContextProvider"] = "context providers are Prism-Agents' (its Prism-RAG connection)",
        ["ProtocolAdapter"] = "protocol adapters are Prism-Agents'",
    };

    /// <summary>True for a port that one named provider serves; false for a catalogue port.</summary>
    public bool IsInfrastructure => Infrastructure.Contains(this);

    /// <inheritdoc />
    public override string ToString() => Value;
}
