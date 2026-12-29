using PrismRag.Abstractions.Access;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Server.Mcp;

/// <summary>The MCP server's settings (section <c>Prism:Rag:Mcp</c>).</summary>
internal sealed class McpServerSettings
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Mcp";

    /// <summary>Whether <c>/mcp</c> is served; on by default.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// The MCP server (WP-8.8, FR-API-020; design document 04, section 9): the tools of product document 05, section 6, at
/// <c>/mcp</c> over Streamable HTTP. Each request stands alone (stateless), so that a tool runs in the request that
/// called it, under its caller's key, workspace and permissions, as a REST route does; the route needs the scope
/// <c>datasets:read</c>.
/// </summary>
internal static class McpServer
{
    /// <summary>The route.</summary>
    public const string Path = "/mcp";

    /// <summary>The key scope the tools need.</summary>
    public const string Scope = "datasets:read";

    /// <summary>The server's name, as clients see it.</summary>
    public const string Name = "prismrag";

    /// <summary>Registers the server and its tools when it is enabled.</summary>
    public static IServiceCollection AddPrismRagMcpServer(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (!Settings(configuration).Enabled)
        {
            return services;
        }

        services.AddMcpServer(options =>
            {
                options.ServerInfo = new() { Name = Name, Version = typeof(McpServer).Assembly.GetName().Version?.ToString(3) ?? "1.0.0" };
                options.ServerInstructions = "Prism-RAG's knowledge base: list the datasets and documents you may read, retrieve ranked passages with their sources or a cited answer, search chunks by pattern, keyword or meaning, read a document's chunks in order, find documents by metadata, navigate compiled structure and the knowledge graph, search and write memories, and read skills.";
            })
            .WithHttpTransport(options => options.Stateless = true)
            .WithTools<McpTools>()
            .WithTools<McpKnowledgeTools>()
            .WithRequestFilters(filters => filters.AddListToolsFilter(next => async (context, cancellationToken) =>
            {
                // A tool the store cannot serve is not listed (L08, section 7).
                var listed = await next(context, cancellationToken).ConfigureAwait(false);
                var modes = context.Services?.GetService<PrismRag.Retrieval.Contracts.IChunkReader>()?.Modes ?? (PrismRag.Retrieval.Contracts.ChunkSearchModes.Keyword | PrismRag.Retrieval.Contracts.ChunkSearchModes.Semantic);
                listed.Tools = [.. listed.Tools.Where(tool => !McpKnowledgeTools.SearchTools.TryGetValue(tool.Name, out var needs) || (modes & needs) != 0)];
                return listed;
            }));
        services.AddHttpContextAccessor();
        return services;
    }

    /// <summary>Maps the server at the path given, <c>/mcp</c> by default, when it is enabled.</summary>
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints, IConfiguration configuration, string path = Path)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Settings(configuration).Enabled)
        {
            endpoints.MapGroup(path).ExcludeFromDescription().Protected().MapMcp().RequirePermission(Permission.Read, Scope);
        }

        return endpoints;
    }

    private static McpServerSettings Settings(IConfiguration configuration) => configuration.GetSection(McpServerSettings.Section).Get<McpServerSettings>() ?? new McpServerSettings();
}
