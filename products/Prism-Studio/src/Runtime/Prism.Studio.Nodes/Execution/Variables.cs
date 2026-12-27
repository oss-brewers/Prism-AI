using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;

using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Nodes.Execution;

/// <summary>
/// The state scopes a run keeps its variables in (design document 04, section 5.1). Every read and write names one, since
/// state written without a scope name is private to the executor that wrote it.
/// </summary>
public static class VariableScopes
{
    /// <summary>The system values Begin seeds: <c>query</c>, <c>user_id</c>, <c>conversation_turns</c>, <c>files</c>, <c>history</c>.</summary>
    public const string System = "sys";

    /// <summary>The conversation variables the canvas declares.</summary>
    public const string Conversation = "conv";

    /// <summary>The environment variables: a scope of references only, never of state, since they hold credentials.</summary>
    public const string Environment = "env";

    /// <summary>The outputs of the nodes that ran, keyed by node id.</summary>
    public const string Nodes = "nodes";

    /// <summary>The scope name of a loop's variables, before the loop node's id.</summary>
    public const string LoopPrefix = "loop:";

    /// <summary>The scope name of an iteration's current item, before the iteration node's id.</summary>
    public const string ItemPrefix = "item:";

    /// <summary>The reference root of the innermost loop's variables.</summary>
    public const string Loop = "loop";

    /// <summary>The reference root of the innermost iteration's current item.</summary>
    public const string Item = "item";

    /// <summary>The key of the current item in an iteration's scope.</summary>
    public const string ItemKey = "item";

    /// <summary>The roots a reference may start with besides a node id.</summary>
    public static IReadOnlySet<string> Roots { get; } = new HashSet<string>(StringComparer.Ordinal) { System, Conversation, Environment, Loop, Item }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The scope of a loop's variables.</summary>
    public static string LoopOf(string nodeId) => LoopPrefix + nodeId;

    /// <summary>The scope of an iteration's current item.</summary>
    public static string ItemOf(string nodeId) => ItemPrefix + nodeId;

    /// <summary>The system variables FR-AGT-003 names, with their types.</summary>
    public static IReadOnlyDictionary<string, string> SystemVariables { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["query"] = NodeValueTypes.String,
        ["user_id"] = NodeValueTypes.String,
        ["conversation_turns"] = NodeValueTypes.Number,
        ["files"] = NodeValueTypes.Array,
        ["history"] = NodeValueTypes.Array,
    }.ToFrozenDictionary(StringComparer.Ordinal);
}

/// <summary>What a read of a variable that has no value does.</summary>
public enum MissingVariablePolicy
{
    /// <summary>It gives the default of the variable's type: empty text, zero, false, an empty object or array, or null.</summary>
    Default = 0,

    /// <summary>It throws <see cref="VariableNotFoundException"/>.</summary>
    Error = 1,
}

/// <summary>A variable was read that has no value, under <see cref="MissingVariablePolicy.Error"/>.</summary>
public sealed class VariableNotFoundException : Exception
{
    /// <summary>Creates the exception.</summary>
    public VariableNotFoundException()
        : this("The variable has no value.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public VariableNotFoundException(string message)
        : base(message)
    {
        Scope = string.Empty;
        Key = string.Empty;
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public VariableNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
        Scope = string.Empty;
        Key = string.Empty;
    }

    /// <summary>Creates the exception for a variable.</summary>
    public VariableNotFoundException(string scope, string key)
        : base($"The variable '{key}' of the scope '{scope}' has no value.")
    {
        Scope = scope;
        Key = key;
    }

    /// <summary>The scope.</summary>
    public string Scope { get; }

    /// <summary>The key.</summary>
    public string Key { get; }
}

/// <summary>
/// The values of a run's environment variables, resolved when an execution of the run begins and kept in memory only: a
/// secret value is never written to the workflow state, a checkpoint or an event (design document 04, section 4).
/// </summary>
[SuppressMessage("Naming", "CA1724:Type names should not match namespaces", Justification = "The name of the work package (WP-6.1); the configuration namespace it meets is not used here.")]
public sealed class EnvironmentVariables
{
    /// <summary>The text a secret value is replaced with wherever the run would keep it.</summary>
    public const string Redacted = "[redacted]";

    private readonly FrozenDictionary<string, string> _values;
    private readonly string[] _secrets;

    /// <summary>Creates the variables.</summary>
    /// <param name="values">The value of each variable that has one, by key.</param>
    /// <param name="secretKeys">The keys whose values are secrets.</param>
    public EnvironmentVariables(IReadOnlyDictionary<string, string> values, IEnumerable<string>? secretKeys = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        _values = values.ToFrozenDictionary(StringComparer.Ordinal);
        var secret = (secretKeys ?? []).ToHashSet(StringComparer.Ordinal);
        SecretKeys = secret.ToFrozenSet(StringComparer.Ordinal);

        // The longest first, so that a secret that contains another is redacted whole.
        _secrets = [.. _values.Where(pair => secret.Contains(pair.Key) && pair.Value.Length > 0).Select(pair => pair.Value).Distinct(StringComparer.Ordinal).OrderByDescending(value => value.Length)];
    }

    /// <summary>No variables.</summary>
    public static EnvironmentVariables Empty { get; } = new(FrozenDictionary<string, string>.Empty);

    /// <summary>The keys whose values are secrets.</summary>
    public IReadOnlySet<string> SecretKeys { get; }

    /// <summary>True when there is a secret value to redact.</summary>
    public bool HasSecrets => _secrets.Length > 0;

    /// <summary>The value of a variable, and whether it has one.</summary>
    public bool TryGet(string key, out string value) => _values.TryGetValue(key, out value!);

    /// <summary>The text with every secret value replaced by <see cref="Redacted"/>.</summary>
    public string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var secret in _secrets)
        {
            text = text.Replace(secret, Redacted, StringComparison.Ordinal);
        }

        return text;
    }

    /// <summary>The value with every secret value in its text replaced by <see cref="Redacted"/>, in property names as well.</summary>
    public JsonElement Redact(JsonElement value)
    {
        if (!HasSecrets || value.ValueKind == JsonValueKind.Undefined)
        {
            return value;
        }

        // Rebuilt value by value, since the same text can be escaped in more than one way in JSON.
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, value);
        }

        using var document = JsonDocument.Parse(buffer.ToArray());
        return document.RootElement.Clone();
    }

    private void Write(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject())
                {
                    writer.WritePropertyName(Redact(property.Name));
                    Write(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    Write(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(Redact(value.GetString()!));
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }
}

/// <summary>Gives the values of a canvas's environment variables when an execution of a run begins. The Agents module supplies one.</summary>
public interface IEnvironmentVariableSource
{
    /// <summary>The values of the variables the canvas declares, for a run of the workflow in the workspace.</summary>
    ValueTask<EnvironmentVariables> ResolveAsync(Prism.Studio.Artefacts.ArtefactRef workflow, WorkspaceId workspace, IReadOnlyList<CanvasEnvironmentVariable> declared, CancellationToken cancellationToken);
}

/// <summary>
/// What the compiler hands every node of a canvas compiled for a run, in memory only: the run, its workspace and its
/// environment's values. A canvas compiled outside a run has none.
/// </summary>
/// <param name="Run">The run.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="Environment">The values of its environment variables.</param>
public sealed record RunActivationContext(RunId Run, WorkspaceId Workspace, EnvironmentVariables Environment)
{
    /// <summary>How deep the run is among child runs: 0 for a run started on its own.</summary>
    public int Depth { get; init; }

    /// <summary>
    /// The definition version the run runs, when the run service compiled it: an Iteration starts its items' child runs
    /// from it (<see cref="ItemBodies.Of"/>).
    /// </summary>
    public Prism.Studio.Artefacts.ArtefactRef? Workflow { get; init; }

    /// <summary>The workflow instance the run is, in a host of Prism AI Workflow: what a node that waits asks the runtime to wake (T7.3).</summary>
    public string? InstanceId { get; init; }
}

/// <summary>
/// Where a node stands in its canvas, which the compiler hands its executor: the canvas, and the loop and iteration whose
/// bodies hold it, innermost first, which <c>{{loop.…}}</c> and <c>{{item…}}</c> read.
/// </summary>
/// <param name="Document">The canvas.</param>
/// <param name="NodeId">The node.</param>
/// <param name="LoopNodeId">The innermost loop whose body holds the node, or null.</param>
/// <param name="ItemNodeId">The innermost iteration whose body holds the node, or null.</param>
public sealed record CanvasNodePlacement(CanvasDocument Document, string NodeId, string? LoopNodeId = null, string? ItemNodeId = null);

/// <summary>
/// The variables of a run over the workflow state (design document 04, section 5.1). Every value is kept under a named
/// scope in an envelope: inline up to 64 KiB, and above that in the blob store under the run, with the envelope holding
/// its key and hash; a read gives the value back either way. Other nodes see a write from the next superstep on, so the
/// nodes of one superstep read one snapshot; the node that wrote it sees it at once.
/// </summary>
public sealed class VariableStore
{
    /// <summary>The most bytes of JSON a value keeps inline.</summary>
    public const int InlineLimitBytes = 64 * 1024;

    private const string InlineProperty = "v";
    private const string BlobProperty = "blob";

    private readonly IWorkflowContext _context;
    private readonly IRunBlobStore? _blobs;
    private readonly RunActivationContext? _run;
    private readonly Dictionary<string, JsonElement> _read = new(StringComparer.Ordinal);

    /// <summary>Creates the store of one activation.</summary>
    /// <param name="context">The workflow context of the activation.</param>
    /// <param name="blobs">The blob store large values are kept in; without one a large value cannot be written.</param>
    /// <param name="run">The run, under which large values are kept.</param>
    public VariableStore(IWorkflowContext context, IRunBlobStore? blobs = null, RunActivationContext? run = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _blobs = blobs;
        _run = run;
    }

    /// <summary>The value of a variable, or null when it has none.</summary>
    public async ValueTask<JsonElement?> GetAsync(string scope, string key, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var stored = await _context.ReadStateAsync<JsonElement>(key, scope, cancellationToken).ConfigureAwait(false);
        return stored.ValueKind == JsonValueKind.Object ? await OpenAsync(stored, cancellationToken).ConfigureAwait(false) : null;
    }

    /// <summary>The value of a variable of a type; when it has none, the type's default or an error, as the policy says.</summary>
    /// <exception cref="VariableNotFoundException">The variable has no value and the policy is <see cref="MissingVariablePolicy.Error"/>.</exception>
    public async ValueTask<JsonElement> GetAsync(string scope, string key, string type, MissingVariablePolicy policy, CancellationToken cancellationToken) =>
        await GetAsync(scope, key, cancellationToken).ConfigureAwait(false) is { } value
            ? value
            : policy == MissingVariablePolicy.Error ? throw new VariableNotFoundException(scope, key) : DefaultOf(type);

    /// <summary>Sets a variable; other nodes see the new value from the next superstep.</summary>
    /// <exception cref="InvalidOperationException">The value is larger than <see cref="InlineLimitBytes"/> and the run has no blob store.</exception>
    public async ValueTask SetAsync(string scope, string key, JsonElement value, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            throw new ArgumentException("A variable is set to a JSON value.", nameof(value));
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        JsonElement envelope;
        if (bytes.Length <= InlineLimitBytes)
        {
            envelope = JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement> { [InlineProperty] = value });
        }
        else
        {
            if (_blobs is null || _run is null)
            {
                throw new InvalidOperationException($"The value of '{key}' in '{scope}' is {bytes.Length} bytes; a value over {InlineLimitBytes} bytes is kept in the blob store, which only a run has.");
            }

            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var blobKey = $"runs/{_run.Run.Value}/variables/{hash}.json";
            await _blobs.PutAsync(_run.Workspace, blobKey, bytes, "application/json", cancellationToken).ConfigureAwait(false);

            _read[blobKey] = value.Clone();
            envelope = JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                [BlobProperty] = new Dictionary<string, object> { ["key"] = blobKey, ["length"] = bytes.LongLength, ["sha256"] = hash },
            });
        }

        await _context.QueueStateUpdateAsync(key, envelope, scope, cancellationToken).ConfigureAwait(false);

        // A conversation variable outlives the run in its session, which learns it from the run's events.
        if (scope == VariableScopes.Conversation)
        {
            await _context.AddEventAsync(new ConversationVariableSetEvent(key, value.Clone()), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The outputs of a node that ran, or null.</summary>
    public ValueTask<JsonElement?> GetOutputsAsync(string nodeId, CancellationToken cancellationToken) => GetAsync(VariableScopes.Nodes, nodeId, cancellationToken);

    /// <summary>Sets the outputs of a node.</summary>
    public ValueTask SetOutputsAsync(string nodeId, JsonElement outputs, CancellationToken cancellationToken) => SetAsync(VariableScopes.Nodes, nodeId, outputs, cancellationToken);

    /// <summary>The value a variable of a type has before anything sets it.</summary>
    public static JsonElement DefaultOf(string? type) => type switch
    {
        NodeValueTypes.String => JsonSerializer.SerializeToElement(string.Empty),
        NodeValueTypes.Number => JsonSerializer.SerializeToElement(0),
        NodeValueTypes.Boolean => JsonSerializer.SerializeToElement(false),
        NodeValueTypes.Object => JsonSerializer.SerializeToElement(new Dictionary<string, object>()),
        NodeValueTypes.Array => JsonSerializer.SerializeToElement(Array.Empty<object>()),
        _ => JsonSerializer.SerializeToElement<object?>(null),
    };

    private async ValueTask<JsonElement?> OpenAsync(JsonElement envelope, CancellationToken cancellationToken)
    {
        if (envelope.TryGetProperty(InlineProperty, out var inline))
        {
            return inline;
        }

        if (!envelope.TryGetProperty(BlobProperty, out var blob) || blob.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var key = blob.GetProperty("key").GetString()!;
        if (_read.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (_blobs is null)
        {
            throw new InvalidOperationException($"The variable is kept in the blob store under '{key}', and this activation has no blob store.");
        }

        var workspace = _run?.Workspace ?? throw new InvalidOperationException($"The variable kept under '{key}' is a run's, and this activation has no run.");
        var bytes = await _blobs.ReadAsync(workspace, key, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The variable kept under '{key}' is not in the blob store.");

        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), blob.GetProperty("sha256").GetString(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The variable kept under '{key}' does not have the hash it was written with.");
        }

        using var document = JsonDocument.Parse(bytes);
        var value = document.RootElement.Clone();
        _read[key] = value;
        return value;
    }
}
