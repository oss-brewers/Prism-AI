using System.Globalization;
using System.Text;
using System.Text.Json;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Agents;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Tools.Retrieval;

/// <summary>
/// <c>run_script</c> (design document 06, section 14.1): JavaScript run by an interpreter with no host object but a
/// console, no module loading, no network and no access to the documents, within limits of statements, time, memory and
/// recursion. What the script prints and its last value come back as text, cut at a length.
/// </summary>
public static class RunScriptTool
{
    /// <summary>The most statements a script runs.</summary>
    public const int MaximumStatements = 100_000;

    /// <summary>The longest a script runs.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    /// <summary>The most memory a script allocates, in bytes.</summary>
    public const long MaximumMemory = 32L * 1024 * 1024;

    /// <summary>The longest output returned, in characters.</summary>
    public const int MaximumOutput = 4000;

    /// <summary>The longest script accepted, in characters.</summary>
    public const int MaximumCode = 20_000;

    /// <summary>Runs a script and returns what it printed and its last value, or why it stopped.</summary>
    public static string Run(string code, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "Give a script to run.";
        }

        if (code.Length > MaximumCode)
        {
            return $"The script is longer than {MaximumCode.ToString(CultureInfo.InvariantCulture)} characters.";
        }

        var output = new Output();
        using var engine = new Engine(options => options
            .Strict()
            .LimitRecursion(64)
            .MaxStatements(MaximumStatements)
            .TimeoutInterval(Timeout)
            .LimitMemory(MaximumMemory)
            .CancellationToken(cancellationToken));
        var console = new Jint.Native.JsObject(engine);
        console.FastSetProperty("log", new Jint.Runtime.Descriptors.PropertyDescriptor(new Jint.Runtime.Interop.ClrFunction(engine, "log", (_, arguments) =>
        {
            output.Line(string.Join(" ", arguments.Select(argument => Show(engine, argument))));
            return JsValue.Undefined;
        }), writable: false, enumerable: true, configurable: false));
        engine.SetValue("console", console);
        try
        {
            var result = engine.Evaluate(code);
            if (!result.IsUndefined())
            {
                output.Line($"=> {Show(engine, result)}");
            }
        }
        catch (JavaScriptException exception)
        {
            output.Line($"The script threw: {exception.Message}");
        }
        catch (StatementsCountOverflowException)
        {
            output.Line($"The script was stopped after {MaximumStatements.ToString(CultureInfo.InvariantCulture)} statements.");
        }
        catch (TimeoutException)
        {
            output.Line($"The script was stopped after {Timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds.");
        }
        catch (MemoryLimitExceededException)
        {
            output.Line("The script was stopped: it used too much memory.");
        }
        catch (RecursionDepthOverflowException)
        {
            output.Line("The script was stopped: it recursed too deeply.");
        }
        catch (ExecutionCanceledException)
        {
            output.Line("The script was stopped.");
        }

        return output.Text.Length == 0 ? "The script printed nothing." : output.Text;
    }

    private static string Show(Engine engine, JsValue value)
    {
        if (value.IsString())
        {
            return value.AsString();
        }

        if (value.IsObject() && !value.IsRegExp())
        {
            var json = engine.Invoke(engine.GetValue("JSON").Get("stringify"), value);
            if (!json.IsUndefined())
            {
                return json.AsString();
            }
        }

        return value.ToString();
    }

    private sealed class Output
    {
        private readonly StringBuilder _text = new();
        private bool _cut;

        public string Text => _text.ToString().TrimEnd() + (_cut ? "\n…(output cut)" : string.Empty);

        public void Line(string line)
        {
            if (_cut)
            {
                return;
            }

            var room = MaximumOutput - _text.Length;
            if (line.Length + 1 > room)
            {
                _text.Append(line.AsSpan(0, Math.Max(0, room)));
                _cut = true;
                return;
            }

            _text.Append(line).Append('\n');
        }
    }
}

/// <summary>
/// The agentic retrieval tools as agent tools of a canvas (FR-RET-050): over the datasets their settings name, with the
/// run's citation registry, so that an Agent node may investigate as the agentic chat mode does.
/// </summary>
public sealed class AgenticRetrievalToolProvider : IAgentToolProvider
{
    private const string Settings = """{"type":"object","properties":{"datasets":{"type":"array","items":{"type":"string"},"x-prismrag-resource":"dataset"}},"required":["datasets"]}""";

    private static readonly string[] _names = [AgenticToolNames.Grep, AgenticToolNames.Keyword, AgenticToolNames.Semantic, AgenticToolNames.Metadata, AgenticToolNames.List, AgenticToolNames.Think, AgenticToolNames.Script];

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() =>
    [
        .. _names.Select(name => new ToolDescriptor
        {
            Name = name,
            Description = AgenticTools.Descriptions[name],
            ParameterSchema = JsonSchemaDocument.Parse(AgenticTools.Schemas[name]),
            SettingsSchema = JsonSchemaDocument.Parse(name is AgenticToolNames.Think or AgenticToolNames.Script ? """{"type":"object"}""" : Settings),
        }),
    ];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var datasets = Datasets(context.Settings);
        var sources = context.GetService(typeof(RunSourceCollector)) as RunSourceCollector ?? new RunSourceCollector();
        if (context.GetService(typeof(IChunkReader)) is not IChunkReader reader || datasets.Count == 0)
        {
            var reason = datasets.Count == 0 ? "No dataset is given to this tool." : "The datasets cannot be read from here.";
            return new([.. _names.Select(name => name is AgenticToolNames.Think or AgenticToolNames.Script
                ? (AITool)new AgenticTools(new UnavailableReader(), [], null, sources, new AgenticHandles()).Create().Single(tool => tool.Name == name)
                : new SchemaFunction(name, AgenticTools.Descriptions[name], AgenticTools.Schemas[name], (_, _) => Task.FromResult(reason)))]);
        }

        return new([.. new AgenticTools(reader, datasets, null, sources, new AgenticHandles()).Create()]);
    }

    private static IReadOnlyList<DatasetId> Datasets(JsonElement? settings) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty("datasets", out var items) && items.ValueKind == JsonValueKind.Array
            ? [.. items.EnumerateArray().Select(item => DatasetId.TryParse(item.GetString(), out var id) ? id : (DatasetId?)null).OfType<DatasetId>()]
            : [];

    // The tools that read no chunk are made over a reader that is never called.
    private sealed class UnavailableReader : IChunkReader
    {
        public ChunkSearchModes Modes => ChunkSearchModes.None;

        public Task<SharedKernel.Result<IReadOnlyList<ChunkHit>>> GrepAsync(ChunkScope scope, string pattern, CancellationToken cancellationToken) => throw new InvalidOperationException();

        public Task<SharedKernel.Result<IReadOnlyList<ChunkHit>>> SearchKeywordsAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken) => throw new InvalidOperationException();

        public Task<SharedKernel.Result<IReadOnlyList<ChunkHit>>> SearchSemanticAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken) => throw new InvalidOperationException();

        public Task<SharedKernel.Result<ChunkListing>> ListAsync(ChunkScope scope, DocumentId document, IReadOnlyList<string> chunks, int neighbours, CancellationToken cancellationToken) => throw new InvalidOperationException();

        public Task<SharedKernel.Result<IReadOnlyList<DocumentMatch>>> SearchMetadataAsync(ChunkScope scope, IReadOnlyList<MetadataCondition> conditions, string logic, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}

/// <summary>
/// The toolset of an agentic retrieval (design document 06, section 14.1): the regular-expression search, the metadata
/// search, the listing, <c>think</c> and <c>run_script</c> always; the keyword-only and semantic-only searches when the
/// search store runs them; the navigation tools when the datasets have compiled artifacts; web search when it is enabled
/// for the turn.
/// </summary>
/// <param name="reader">The reads of chunks.</param>
/// <param name="navigation">The navigation tools of the compiled artifacts, when the platform has them.</param>
public sealed class AgenticToolsetBuilder(IChunkReader reader, IEnumerable<IAgenticNavigationTools> navigation) : IAgenticToolsetBuilder
{
    /// <inheritdoc />
    public Task<IReadOnlyList<AITool>> BuildAsync(AgenticToolsetRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var modes = reader.Modes;
        var tools = new List<AITool>(new AgenticTools(reader, request.Datasets, request.Documents, request.Sources, new AgenticHandles())
            .Create(keyword: (modes & ChunkSearchModes.Keyword) != 0, semantic: (modes & ChunkSearchModes.Semantic) != 0));
        if (request.HasArtifacts)
        {
            tools.AddRange(navigation.SelectMany(source => source.Create(request)));
        }

        if (request.WebSearch is { } web)
        {
            tools.Add(web);
        }

        return Task.FromResult<IReadOnlyList<AITool>>(tools);
    }
}
