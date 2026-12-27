using System.Text.Json;

namespace Prism.Studio.Nodes.Execution;

/// <summary>One call a node makes outside its run (T7.5; L05, section 5): the run, the node, its step and the idempotency key
/// <c>&lt;run&gt;/&lt;node&gt;/&lt;step&gt;/&lt;call&gt;</c>, which the component that owns the capability is given.</summary>
/// <param name="Run">The run; null for a node run alone.</param>
/// <param name="Workspace">The workspace.</param>
/// <param name="NodeId">The node.</param>
/// <param name="Step">The node's step.</param>
/// <param name="IdempotencyKey">The call's idempotency key.</param>
public sealed record NodeCall(RunActivationContext? Run, WorkspaceId Workspace, string NodeId, int Step, string IdempotencyKey);

/// <summary>What a model node asks of a model (T7.5).</summary>
/// <param name="Model">The model: <c>connection/model</c>, <c>route:name</c>, <c>default:chat</c>, or <c>default</c>.</param>
/// <param name="Instructions">The system message.</param>
/// <param name="Prompt">The user message.</param>
public sealed record ModelPrompt(string? Model, string? Instructions, string Prompt)
{
    /// <summary>The JSON Schema the answer is to have, for structured output; null for text.</summary>
    public JsonElement? OutputSchema { get; init; }

    /// <summary>The feature the call serves, as the gateway's ledger records it.</summary>
    public string Feature { get; init; } = NodeEffects.ModelFeature;
}

/// <summary>A model's answer (T7.5).</summary>
/// <param name="Text">The text.</param>
/// <param name="Structured">The structured output, when one was asked for.</param>
/// <param name="Usage">The tokens and cost.</param>
public sealed record ModelAnswer(string Text, JsonElement? Structured, NodeUsage Usage);

/// <summary>Calls a model for a node through the component that owns models, Prism Gateway (T7.5).</summary>
public interface INodeModels
{
    /// <summary>One call, under the run's tenant, tagged with the run and the node.</summary>
    ValueTask<ModelAnswer> CompleteAsync(NodeCall call, ModelPrompt prompt, CancellationToken cancellationToken);
}

/// <summary>An HTTP request of a node (T7.5).</summary>
/// <param name="Method">The method.</param>
/// <param name="Url">The address.</param>
/// <param name="Headers">The headers.</param>
/// <param name="Body">The body.</param>
/// <param name="Credential">The name of the credential sent as a bearer token, read at the call.</param>
/// <param name="Timeout">How long it may take.</param>
public sealed record HttpCall(string Method, string Url, IReadOnlyDictionary<string, string> Headers, string? Body, string? Credential, TimeSpan Timeout);

/// <summary>An HTTP response (T7.5).</summary>
/// <param name="Status">The status code.</param>
/// <param name="Body">The body as text.</param>
/// <param name="MediaType">The body's media type.</param>
/// <param name="Headers">The headers.</param>
public sealed record HttpAnswer(int Status, string Body, string? MediaType, IReadOnlyDictionary<string, string> Headers);

/// <summary>Sends a node's HTTP request through the guarded client, to a host the workspace allows (T7.5).</summary>
public interface INodeHttp
{
    /// <summary>Sends the request; one that is not safe carries the call's idempotency key.</summary>
    ValueTask<HttpAnswer> SendAsync(NodeCall call, HttpCall request, CancellationToken cancellationToken);
}

/// <summary>Code a node runs (T7.5).</summary>
/// <param name="Language">The language.</param>
/// <param name="Source">The source.</param>
/// <param name="Inputs">The values the code reads.</param>
/// <param name="Sandbox">The sandbox plan the publication inlined; null for the host's default.</param>
/// <param name="Timeout">How long it may run.</param>
public sealed record CodeCall(string Language, string Source, JsonElement Inputs, JsonElement? Sandbox, TimeSpan Timeout);

/// <summary>What code gave back (T7.5).</summary>
/// <param name="Result">Its result.</param>
/// <param name="Output">What it printed.</param>
public sealed record CodeAnswer(JsonElement Result, string? Output);

/// <summary>Runs a node's code once, in the sandbox of the component that owns sandboxes, Prism-Agents (T7.5).</summary>
public interface INodeSandbox
{
    /// <summary>Runs the code.</summary>
    ValueTask<CodeAnswer> RunAsync(NodeCall call, CodeCall code, CancellationToken cancellationToken);
}

/// <summary>What the nodes with an outside effect share (T7.5; L05, section 5).</summary>
public static class NodeEffects
{
    /// <summary>The code of a node whose effect may have happened before the run was recovered, and cannot be asked of its target: it is not
    /// retried.</summary>
    public const string UncertainCode = "node.effect_uncertain";

    /// <summary>The feature of a flow's model calls.</summary>
    public const string ModelFeature = "studio.flow.model";

    /// <summary>The input of a node with an outside effect where its run is a dry run (T11.1; L07, section 1): the node's <c>dryRunResult</c>, its
    /// declared result, or <c>{}</c> when it declares none.</summary>
    public const string DryRunResultInput = "dryRunResult";

    /// <summary>Whether the run is a dry run: its start context says <c>dryRun</c>, which a start with <c>dryRun</c> sets (T11.1).</summary>
    public static async ValueTask<bool> IsDryRunAsync(NodeExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        var input = await execution.Context.ReadStateAsync<JsonElement>(RunInputExecutor.StateKey, RunInputExecutor.StateScope, cancellationToken).ConfigureAwait(false);
        return input.ValueKind == JsonValueKind.Object && input.TryGetProperty("dryRun", out var dry) && dry.ValueKind == JsonValueKind.True;
    }

    /// <summary>A node's result in a dry run, in place of its effect: its declared result as its outputs, on the default port, marked as not executed.
    /// No request leaves the host.</summary>
    public static NodeResult DryRunResult(NodeExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        var declared = execution.Inputs.ValueKind == JsonValueKind.Object && execution.Inputs.TryGetProperty(DryRunResultInput, out var given) && given.ValueKind == JsonValueKind.Object
            ? given
            : Prism.Studio.Plans.PlanJson.EmptyObject;
        return NodeResult.WithOutputs(declared) with { DryRun = true };
    }

    /// <summary>The call of an activation.</summary>
    public static NodeCall CallOf(NodeExecution execution, string nodeId, WorkspaceId workspace, int callIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(execution);
        return new NodeCall(execution.Run, execution.Run?.Workspace ?? workspace, nodeId, execution.Step, execution.IdempotencyKey(callIndex));
    }

    /// <summary>Records that an effect begins (<see cref="IRunEffectLedger"/>). A key begun before means the effect may have happened: an effect
    /// that is safe to repeat, or whose target takes the idempotency key and gives the earlier result, goes on; any other fails with
    /// <see cref="UncertainCode"/>.</summary>
    /// <exception cref="NodeFailedException">The effect may have happened and must not be repeated.</exception>
    public static async ValueTask BeginAsync(NodeExecution execution, string nodeId, int callIndex, bool repeatable, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        if (!await execution.BeginEffectAsync(callIndex, cancellationToken).ConfigureAwait(false) && !repeatable)
        {
            throw new NodeFailedException(UncertainCode,
                $"The node '{nodeId}' began its effect {execution.IdempotencyKey(callIndex)} before the run was recovered, and it may have happened: it is not done again.");
        }
    }
}
