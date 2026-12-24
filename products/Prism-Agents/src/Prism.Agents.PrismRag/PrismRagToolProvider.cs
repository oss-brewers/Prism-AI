using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Tools;

namespace Prism.Agents.PrismRag;

/// <summary>The retrieval tools of the Prism-RAG connection (design 07, section 6.5; CTX-2, CTX-6): <c>retrieve</c>, <c>read_chunks</c>,
/// <c>list_datasets</c>, <c>list_documents</c> and <c>search_metadata</c>, the five that Prism-RAG's MCP server offers, over its REST API (the
/// binding that retrieval as the user needs). Each is an ordinary tool of read-only risk, which the tool pipeline screens, executes, bounds and
/// delimits as untrusted data like any other. Each is confined to the agent's datasets, narrowed by the tenant's: an argument that names another
/// is refused before any call, and the model is told which datasets it has; <c>read_chunks</c> accepts only a document that an earlier call of
/// the run showed the model. Each passage a tool returns joins the run's source registry, so the model cites it as it cites the provider's.</summary>
public sealed class PrismRagToolProvider : IToolProvider
{
    /// <summary>The tool that retrieves ranked passages for a question.</summary>
    public const string Retrieve = "retrieve";

    /// <summary>The tool that reads chunks of a document in reading order.</summary>
    public const string ReadChunks = "read_chunks";

    /// <summary>The tool that lists the datasets the agent may search.</summary>
    public const string ListDatasets = "list_datasets";

    /// <summary>The tool that lists the documents of a dataset.</summary>
    public const string ListDocuments = "list_documents";

    /// <summary>The tool that finds the documents whose metadata meets conditions.</summary>
    public const string SearchMetadata = "search_metadata";

    private readonly IReadOnlyList<ToolDescriptor> _descriptors;

    /// <summary>Creates the provider of an agent's retrieval tools.</summary>
    /// <param name="options">The definition's retrieval options: its datasets, and the defaults of <c>retrieve</c>.</param>
    /// <exception cref="AgentConfigurationException">The options are not valid.</exception>
    public PrismRagToolProvider(PrismRagRetrievalOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Problems("PrismRag:Tools") is { Count: > 0 } problems)
        {
            throw new AgentConfigurationException(problems);
        }

        Options = options;
        _descriptors = [.. Describe(options)];
    }

    /// <summary>The definition's retrieval options.</summary>
    public PrismRagRetrievalOptions Options { get; }

    /// <inheritdoc />
    public string Name => "prism-rag";

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() => _descriptors;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var runtime = context.Services.GetService<PrismRagRuntime>() ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
            "The agent has Prism-RAG's retrieval tools, and the host has not added the connection. Call AddPrismRag on the builder of Prism-Agents."));
        return ValueTask.FromResult<IReadOnlyList<AIFunction>>([.. _descriptors.Select(d => new PrismRagToolFunction(runtime, Options, d))]);
    }

    private static IEnumerable<ToolDescriptor> Describe(PrismRagRetrievalOptions options)
    {
        var datasets = JsonSerializer.Serialize(options.Datasets);
        var conditions = """{"type":"array","description":"Conditions on the documents' metadata.","items":{"type":"object","properties":{"key":{"type":"string"},"operator":{"type":"string","enum":["=","≠","contains","not contains","starts with","ends with","in","not in",">","≥","<","≤","is empty","is not empty"]},"value":{}},"required":["key","operator"]}}""";
        yield return Tool(Retrieve, "The passages of the datasets that best answer a question, best first, each numbered for citing, with its document and pages.",
            """{"type":"object","properties":{"question":{"type":"string","description":"The question."},"dataset_ids":{"type":"array","items":{"type":"string","enum":@datasets@},"description":"The datasets to search; every dataset the agent may search when left out."},"document_ids":{"type":"array","items":{"type":"string"},"description":"Only these documents, each one shown earlier in the conversation."},"top_n":{"type":"integer","minimum":1,"maximum":50,"description":"How many passages, 1 to 50."}},"required":["question"]}""", datasets);
        yield return Tool(ReadChunks, "Chunks of a document in reading order, from a position, numbered for citing. The document must be one shown earlier in the conversation.",
            """{"type":"object","properties":{"document_id":{"type":"string","description":"The document's id."},"offset":{"type":"integer","minimum":0,"description":"The position in reading order to start at, from 0."},"count":{"type":"integer","minimum":1,"maximum":50,"description":"How many chunks, 1 to 50."}},"required":["document_id"]}""");
        yield return Tool(ListDatasets, "The datasets you may search, with their documents and chunks counted.", """{"type":"object","properties":{}}""");
        yield return Tool(ListDocuments, "The documents of a dataset, with their status, a page at a time.",
            """{"type":"object","properties":{"dataset_id":{"type":"string","enum":@datasets@,"description":"The dataset."},"name":{"type":"string","description":"Part of a document's name to look for."},"status":{"type":"string","description":"Only documents of this status."},"cursor":{"type":"string","description":"The cursor of the next page, from the last answer."},"limit":{"type":"integer","minimum":1,"maximum":100}},"required":["dataset_id"]}""", datasets);
        yield return Tool(SearchMetadata, "The documents of the datasets whose metadata meets the conditions.",
            """{"type":"object","properties":{"dataset_ids":{"type":"array","items":{"type":"string","enum":@datasets@},"description":"The datasets to search; every dataset the agent may search when left out."},"conditions":@conditions@,"logic":{"type":"string","enum":["and","or"]}},"required":["conditions"]}""", datasets, conditions);
    }

    private static ToolDescriptor Tool(string name, string description, string schema, string datasets = "[]", string conditions = "{}") => new()
    {
        Name = name,
        Description = description,
        ParameterSchema = JsonElement.Parse(schema.Replace("@datasets@", datasets, StringComparison.Ordinal).Replace("@conditions@", conditions, StringComparison.Ordinal)),
        Risk = ToolRisk.ReadOnly,

        // The client retries a call refused with 429, 503 or 504 twice more itself (design 07, section 6.8): the pipeline does not retry again.
        Retry = ToolRetryPolicy.None,
        ParallelSafe = true,
    };
}
