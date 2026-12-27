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

    /// <summary>The code sandbox.</summary>
    public static PortId Sandbox { get; } = new("Sandbox");

    /// <summary>The usage sink.</summary>
    public static PortId UsageSink { get; } = new("UsageSink");

    /// <summary>The workflow host, which executes runs and keeps them durable (ADR-028).</summary>
    public static PortId WorkflowHost { get; } = new("WorkflowHost");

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

    /// <summary>Data-source connectors.</summary>
    public static PortId Connector { get; } = new("Connector");

    /// <summary>Chat channels.</summary>
    public static PortId Channel { get; } = new("Channel");

    /// <summary>Web search providers.</summary>
    public static PortId WebSearch { get; } = new("WebSearch");

    /// <summary>Text analysers.</summary>
    public static PortId TextAnalyzer { get; } = new("TextAnalyzer");

    /// <summary>Retrieval steps.</summary>
    public static PortId RetrievalStep { get; } = new("RetrievalStep");

    /// <summary>Fusion strategies.</summary>
    public static PortId FusionStrategy { get; } = new("FusionStrategy");

    /// <summary>Agent tool providers.</summary>
    public static PortId AgentTool { get; } = new("AgentTool");

    /// <summary>Workflow node factories.</summary>
    public static PortId WorkflowNode { get; } = new("WorkflowNode");

    /// <summary>Context provider factories.</summary>
    public static PortId ContextProvider { get; } = new("ContextProvider");

    /// <summary>Scanners of uploaded content (FR-FILE-008): every one the deployment enables scans each upload before it is kept.</summary>
    public static PortId ContentScanner { get; } = new("ContentScanner");

    /// <summary>
    /// Protocol adapters (FR-API-021, WP-10.6): optional surfaces of the API host that expose published agents through
    /// another protocol, such as Agent-to-Agent or AG-UI. Each maps its routes through an endpoint module of its own.
    /// </summary>
    public static PortId ProtocolAdapter { get; } = new("ProtocolAdapter");

    /// <summary>The infrastructure ports, in the order the host checks them at start-up.</summary>
    public static IReadOnlyList<PortId> Infrastructure { get; } =
        [SearchIndex, BlobStore, JobQueue, EventBus, Leases, SecretStore, Sandbox, UsageSink, WorkflowHost, Cache];

    /// <summary>True for a port that one named provider serves; false for a catalogue port.</summary>
    public bool IsInfrastructure => Infrastructure.Contains(this);

    /// <inheritdoc />
    public override string ToString() => Value;
}
