using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Nodes.Execution;

namespace Prism.Studio.Nodes.Types;

/// <summary>What the nodes with an effect share (T7.5).</summary>
internal static class Effects
{
    public static T Require<T>(IServiceProvider services, string what)
        where T : class =>
        services.GetService<T>() ?? throw new NodeFailedException(NodeCodes.Unavailable, $"This host cannot {what}.");

    public static async ValueTask<string> TextOrQueryAsync(NodeExecution execution, string property, CancellationToken cancellationToken)
    {
        if (FlowNodeFactory.Text(execution.Inputs, property) is { Length: > 0 } given)
        {
            return given;
        }

        var query = await execution.Variables.GetAsync(VariableScopes.System, "query", cancellationToken).ConfigureAwait(false);
        return query is { ValueKind: JsonValueKind.String } text ? text.GetString()! : string.Empty;
    }

    // A model given as text, or as an object with its target.
    public static string? Model(JsonElement inputs) =>
        inputs.ValueKind == JsonValueKind.Object && inputs.TryGetProperty("model", out var model)
            ? model.ValueKind switch
            {
                JsonValueKind.String => model.GetString(),
                JsonValueKind.Object when model.TryGetProperty("target", out var target) && target.ValueKind == JsonValueKind.String => target.GetString(),
                _ => null,
            }
            : null;

    public static object Usage(NodeUsage usage) => new { inputTokens = usage.InputTokens, outputTokens = usage.OutputTokens, totalTokens = usage.TotalTokens, cost = usage.Cost };
}

/// <summary>
/// Model (T7.5; L05, section 6): one call through Prism Gateway with the run's tenant, the feature <c>studio.flow.model</c> and the tags of the
/// run and the node; a route stays a route. Its <c>output</c> asks for text, or for structured output by its <c>fields</c> or a <c>schema</c>.
/// It writes <c>text</c>, <c>structured</c> and <c>usage</c>, whose tokens and cost count against the flow's limits. Calling the model again after
/// a recovery changes nothing outside the run, so it is repeatable.
/// </summary>
public sealed class ModelNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "model";

    /// <summary>The JSON Schema of a node's <c>output</c>: its <c>schema</c>; or an object of its <c>fields</c> (name, type, description); or
    /// none, for text.</summary>
    public static JsonElement? OutputSchema(JsonElement inputs)
    {
        if (inputs.ValueKind != JsonValueKind.Object || !inputs.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (output.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object)
        {
            return schema;
        }

        if (!output.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() == 0)
        {
            return null;
        }

        var properties = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var field in fields.EnumerateArray().Where(f => Text(f, "name") is { Length: > 0 }))
        {
            properties[Text(field, "name")!] = Text(field, "description") is { } description
                ? new { type = Text(field, "type") ?? "string", description }
                : new { type = Text(field, "type") ?? "string" };
        }

        return JsonSerializer.SerializeToElement(new { type = "object", properties, required = properties.Keys.ToArray(), additionalProperties = false });
    }

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly INodeModels? _models = services.GetService<INodeModels>();
        private readonly WorkspaceId _workspace = services.GetService<RunActivationContext>()?.Workspace ?? default;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var models = _models ?? throw new NodeFailedException(NodeCodes.Unavailable, "This host cannot call a model.");
            await NodeEffects.BeginAsync(execution, NodeId, 0, repeatable: true, cancellationToken).ConfigureAwait(false);
            var prompt = await Effects.TextOrQueryAsync(execution, "prompt", cancellationToken).ConfigureAwait(false);
            var answer = await models.CompleteAsync(NodeEffects.CallOf(execution, NodeId, _workspace),
                new ModelPrompt(Effects.Model(execution.Inputs), Text(execution.Inputs, "instructions"), prompt) { OutputSchema = OutputSchema(execution.Inputs) },
                cancellationToken).ConfigureAwait(false);
            await execution.CompleteEffectAsync(0, cancellationToken).ConfigureAwait(false);
            var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["text"] = answer.Text,
                ["structured"] = answer.Structured,
                ["usage"] = Effects.Usage(answer.Usage),
            };
            return NodeResult.WithOutputs(outputs) with { Usage = answer.Usage };
        }
    }
}

/// <summary>
/// Categorize (T7.5; L05, section 6): one structured call through Prism Gateway that names the category of the input (<c>query</c>, the run's
/// query otherwise) among the node's <c>categories</c> (name, description, examples); the node takes the port of that category, or
/// <c>else</c>, and writes <c>category</c> and <c>scores</c>.
/// </summary>
public sealed class CategorizeNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "categorize";

    /// <summary>The port of an input that fits no category.</summary>
    public const string ElsePort = "else";

    private static readonly string[] Required = ["category", "confidence"];

    /// <summary>The categories of a configuration, by name, with what each covers.</summary>
    public static IReadOnlyList<(string Name, string? Description, IReadOnlyList<string> Examples)> Categories(JsonElement inputs) =>
        inputs.ValueKind == JsonValueKind.Object && inputs.TryGetProperty("categories", out var categories) && categories.ValueKind == JsonValueKind.Array
            ? [.. categories.EnumerateArray().Where(c => Text(c, "name") is { Length: > 0 }).Select(c => (Text(c, "name")!, Text(c, "description"),
                (IReadOnlyList<string>)(c.TryGetProperty("examples", out var e) && e.ValueKind == JsonValueKind.Array
                    ? [.. e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)]
                    : [])))]
            : [];

    /// <summary>The instructions a model is given to categorise.</summary>
    public static string Instructions(string? instructions, IReadOnlyList<(string Name, string? Description, IReadOnlyList<string> Examples)> categories)
    {
        var text = new StringBuilder(instructions is { Length: > 0 } ? instructions + "\n\n" : string.Empty);
        text.Append("Name the one category of the user's message, or \"").Append(ElsePort).Append("\" when none fits. The categories:\n");
        foreach (var (name, description, examples) in categories)
        {
            text.Append(CultureInfo.InvariantCulture, $"- {name}");
            if (description is { Length: > 0 })
            {
                text.Append(": ").Append(description);
            }

            if (examples.Count > 0)
            {
                text.Append(" (for example: ").Append(string.Join("; ", examples)).Append(')');
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly INodeModels? _models = services.GetService<INodeModels>();
        private readonly WorkspaceId _workspace = services.GetService<RunActivationContext>()?.Workspace ?? default;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var models = _models ?? throw new NodeFailedException(NodeCodes.Unavailable, "This host cannot call a model.");
            var categories = Categories(execution.Inputs);
            var names = categories.Select(c => c.Name).ToList();
            var schema = JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = new { category = new { type = "string", @enum = names.Append(ElsePort).ToArray() }, confidence = new { type = "number" } },
                required = Required,
                additionalProperties = false,
            });
            await NodeEffects.BeginAsync(execution, NodeId, 0, repeatable: true, cancellationToken).ConfigureAwait(false);
            var query = await Effects.TextOrQueryAsync(execution, "query", cancellationToken).ConfigureAwait(false);
            var answer = await models.CompleteAsync(NodeEffects.CallOf(execution, NodeId, _workspace),
                new ModelPrompt(Effects.Model(execution.Inputs), Instructions(Text(execution.Inputs, "instructions"), categories), query) { OutputSchema = schema },
                cancellationToken).ConfigureAwait(false);
            await execution.CompleteEffectAsync(0, cancellationToken).ConfigureAwait(false);
            var chosen = answer.Structured is { ValueKind: JsonValueKind.Object } s && Text(s, "category") is { } c ? c : answer.Text.Trim();
            var category = names.FirstOrDefault(n => string.Equals(n, chosen, StringComparison.OrdinalIgnoreCase));
            var confidence = answer.Structured is { ValueKind: JsonValueKind.Object } structured && structured.TryGetProperty("confidence", out var value) && value.ValueKind == JsonValueKind.Number
                ? value.GetDouble()
                : 1.0;
            var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["category"] = category ?? ElsePort,
                ["scores"] = new Dictionary<string, double> { [category ?? ElsePort] = confidence },
            };
            return new NodeResult(category ?? ElsePort) { Outputs = JsonSerializer.SerializeToElement(outputs), Usage = answer.Usage };
        }
    }
}

/// <summary>
/// HTTP request (T7.5; L05, sections 6 and 7): one request through the guarded client, to a host the workspace allows, with the credential
/// read by name at the call; a method that is not safe carries the call's idempotency key, so that a request sent again after a recovery asks
/// the target for its earlier result. It writes <c>status</c>, <c>body</c> (JSON where the response is JSON, or <c>responseType</c> says so) and
/// <c>headers</c>.
/// </summary>
public sealed class HttpRequestNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "http-request";

    /// <summary>The body as the node writes it: parsed JSON where the response is JSON, or the response type asks for it; text otherwise.</summary>
    public static JsonElement Body(HttpAnswer answer, string? responseType)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var json = responseType == "json" || (responseType is null or "auto" && answer.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true);
        if (json && responseType != "text")
        {
            try
            {
                return JsonElement.Parse(answer.Body);
            }
            catch (JsonException) when (responseType != "json")
            {
                // Not JSON after all: the text.
            }
            catch (JsonException exception)
            {
                throw new NodeFailedException(RunLimits.NodeFailedCode, $"The response was to be JSON and is not: {exception.Message}");
            }
        }

        return JsonSerializer.SerializeToElement(answer.Body);
    }

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly INodeHttp? _http = services.GetService<INodeHttp>();
        private readonly WorkspaceId _workspace = services.GetService<RunActivationContext>()?.Workspace ?? default;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            // A dry run executes nothing with an effect: the node's declared result stands in, and the trace marks it (T11.1).
            if (await NodeEffects.IsDryRunAsync(execution, cancellationToken).ConfigureAwait(false))
            {
                return NodeEffects.DryRunResult(execution);
            }

            var http = _http ?? throw new NodeFailedException(NodeCodes.Unavailable, "This host cannot send HTTP requests.");
            var url = Text(execution.Inputs, "url") ?? throw new NodeFailedException(RunLimits.InputFailedCode, $"The node '{NodeId}' has no url.");
            var headers = execution.Inputs.TryGetProperty("headers", out var given) && given.ValueKind == JsonValueKind.Object
                ? given.EnumerateObject().Where(h => h.Value.ValueKind == JsonValueKind.String).ToDictionary(h => h.Name, h => h.Value.GetString()!, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var timeout = TimeSpan.FromMilliseconds(Math.Clamp(NodeCodes.Integer(execution.Inputs, "timeoutMs", 30000), 100, 300000));

            // The target takes the key of a request that is not safe, and a safe one may be sent again: either way the request is repeatable.
            await NodeEffects.BeginAsync(execution, NodeId, 0, repeatable: true, cancellationToken).ConfigureAwait(false);
            var answer = await http.SendAsync(NodeEffects.CallOf(execution, NodeId, _workspace),
                new HttpCall((Text(execution.Inputs, "method") ?? "GET").ToUpperInvariant(), url, headers, Text(execution.Inputs, "body"), Text(execution.Inputs, "credential"), timeout),
                cancellationToken).ConfigureAwait(false);
            await execution.CompleteEffectAsync(0, cancellationToken).ConfigureAwait(false);
            var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["status"] = answer.Status,
                ["body"] = Body(answer, Text(execution.Inputs, "responseType")),
                ["headers"] = answer.Headers,
            };
            return NodeResult.WithOutputs(outputs);
        }
    }
}

/// <summary>
/// Code (T7.5; L05, section 6): one execution in Prism-Agents' sandbox with the sandbox plan the publication inlined; its <c>inputs</c> are
/// the values the code reads, and it writes <c>result</c>. Without a sandbox in the host the node cannot run. An execution begun before a
/// recovery may have had its effect, so it is not repeated: the node fails with <c>node.effect_uncertain</c>.
/// </summary>
public sealed class CodeNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "code";

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly INodeSandbox? _sandbox = services.GetService<INodeSandbox>();
        private readonly WorkspaceId _workspace = services.GetService<RunActivationContext>()?.Workspace ?? default;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            // A dry run executes nothing with an effect: the node's declared result stands in, and the trace marks it (T11.1).
            if (await NodeEffects.IsDryRunAsync(execution, cancellationToken).ConfigureAwait(false))
            {
                return NodeEffects.DryRunResult(execution);
            }

            var sandbox = _sandbox ?? throw new NodeFailedException(NodeCodes.Unavailable, "This host has no sandbox to run code in.");
            var source = Text(execution.Inputs, "source") ?? throw new NodeFailedException(RunLimits.InputFailedCode, $"The node '{NodeId}' has no source.");
            var inputs = execution.Inputs.TryGetProperty("inputs", out var given) && given.ValueKind == JsonValueKind.Object ? given : Prism.Studio.Plans.PlanJson.EmptyObject;
            var plan = execution.Inputs.TryGetProperty("sandbox", out var inlined) && inlined.ValueKind == JsonValueKind.Object ? inlined : (JsonElement?)null;
            await NodeEffects.BeginAsync(execution, NodeId, 0, repeatable: false, cancellationToken).ConfigureAwait(false);
            var answer = await sandbox.RunAsync(NodeEffects.CallOf(execution, NodeId, _workspace),
                new CodeCall(Text(execution.Inputs, "language") ?? "python", source, inputs, plan, TimeSpan.FromSeconds(Math.Clamp(NodeCodes.Integer(execution.Inputs, "timeoutSeconds", 60), 1, 600))),
                cancellationToken).ConfigureAwait(false);
            await execution.CompleteEffectAsync(0, cancellationToken).ConfigureAwait(false);
            return NodeResult.WithOutputs(new Dictionary<string, object?>(StringComparer.Ordinal) { ["result"] = answer.Result, ["output"] = answer.Output });
        }
    }
}

/// <summary>
/// Document generator (T7.5; L05, section 6): writes the node's <c>content</c> (and <c>rows</c>, for a sheet) as a PDF, DOCX, XLSX, HTML,
/// Markdown or text file, keeps it as a blob of the run under the call's idempotency key, so that writing it again after a recovery writes the
/// same file, raises <see cref="NodeAttachmentEvent"/>, and writes <c>file</c>.
/// </summary>
public sealed class DocumentGeneratorNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "document-generator";

    /// <summary>The code of a node whose format is not one of the generator's.</summary>
    public const string FormatCode = "document.format";

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly IRunBlobStore? _blobs = services.GetService<IRunBlobStore>();
        private readonly WorkspaceId _workspace = services.GetService<RunActivationContext>()?.Workspace ?? default;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var blobs = _blobs ?? throw new NodeFailedException(NodeCodes.Unavailable, "This host keeps no files of runs.");
            var format = Text(execution.Inputs, "format") ?? string.Empty;
            if (!DocumentWriters.Formats.Contains(format, StringComparer.Ordinal))
            {
                throw new NodeFailedException(FormatCode, $"The format is one of {string.Join(", ", DocumentWriters.Formats)}.");
            }

            var rows = execution.Inputs.TryGetProperty("rows", out var sheet) ? DocumentWriters.Rows(sheet) : null;
            var document = DocumentWriters.Write(format, Text(execution.Inputs, "fileName") ?? NodeId, Text(execution.Inputs, "content") ?? string.Empty, rows);
            var key = "files/" + execution.IdempotencyKey(0) + "/" + document.Name;
            await NodeEffects.BeginAsync(execution, NodeId, 0, repeatable: true, cancellationToken).ConfigureAwait(false);
            await blobs.PutAsync(execution.Run?.Workspace ?? _workspace, key, document.Content, document.MediaType, cancellationToken).ConfigureAwait(false);
            await execution.CompleteEffectAsync(0, cancellationToken).ConfigureAwait(false);
            await execution.Context.AddEventAsync(new NodeAttachmentEvent(NodeId, document.Name, document.MediaType, key, document.Content.Length), cancellationToken).ConfigureAwait(false);
            return NodeResult.WithOutputs(new { file = new { name = document.Name, mediaType = document.MediaType, blobKey = key, sizeBytes = document.Content.Length } });
        }
    }
}
