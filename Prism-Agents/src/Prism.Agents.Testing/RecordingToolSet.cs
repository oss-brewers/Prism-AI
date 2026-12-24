using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Testing;

/// <summary>Records what real tools return during a run, into a cassette (design 13, section 4; EVL-2; WP-8.6): each tool is wrapped, called
/// as it is, and its name, its arguments and its result or failure are recorded, so that <see cref="ReplayToolSet"/> can stand in for it
/// offline, without its side effects. A result passes the redactor before it is recorded, and a call or a result that still holds what looks like
/// a secret stops the recording: the call fails, and the cassette cannot be saved.</summary>
public sealed class RecordingToolSet
{
    private readonly Dictionary<string, AIFunction> _tools = new(StringComparer.Ordinal);

    /// <summary>Wraps real tools.</summary>
    /// <param name="cassette">Where the calls are recorded.</param>
    /// <param name="tools">The real tools.</param>
    /// <param name="redactor">The redactor a result passes; the test host's, where the set is given to one, when null.</param>
    /// <exception cref="ArgumentException">Two tools have one name.</exception>
    public RecordingToolSet(AgentCassette cassette, IEnumerable<AIFunction> tools, IRedactor? redactor = null)
    {
        Cassette = cassette ?? throw new ArgumentNullException(nameof(cassette));
        ArgumentNullException.ThrowIfNull(tools);
        Redactor = redactor;
        foreach (var tool in tools)
        {
            ArgumentNullException.ThrowIfNull(tool, nameof(tools));
            if (!_tools.TryAdd(tool.Name, new Recorder(tool, this)))
            {
                throw new ArgumentException($"Two tools are named '{tool.Name}'.", nameof(tools));
            }
        }
    }

    /// <summary>The cassette the calls are recorded in.</summary>
    public AgentCassette Cassette { get; }

    /// <summary>The redactor a result passes before it is recorded; none when null.</summary>
    public IRedactor? Redactor { get; set; }

    /// <summary>The tenant the redactor is told of.</summary>
    public TenantId? Tenant { get; set; }

    /// <summary>The wrapped tools, to give to an agent in place of the real ones.</summary>
    public IReadOnlyList<AIFunction> Tools => [.. _tools.Values];

    /// <summary>A wrapped tool, by name.</summary>
    /// <param name="name">The tool's name.</param>
    /// <returns>The wrapped tool.</returns>
    /// <exception cref="KeyNotFoundException">The set has no such tool.</exception>
    public AIFunction this[string name] => _tools.TryGetValue(name, out var tool) ? tool : throw new KeyNotFoundException($"The set records no tool '{name}'.");

    private void Record(AIFunction tool, string arguments, object? result, string? failure)
    {
        JsonElement? recorded = null;
        if (failure is null)
        {
            var node = result is null ? null : JsonSerializer.SerializeToNode(result, AIJsonUtilities.DefaultOptions.GetTypeInfo(result.GetType()));
            var redacted = CassetteHygiene.Redact(node, Redactor, Tenant);
            recorded = JsonElement.Parse(redacted?.ToJsonString() ?? "null");
        }
        else if (Redactor is not null)
        {
            failure = Redactor.Redact(failure, new RedactionContext(RedactionPurpose.Persistence, Tenant));
        }

        var call = new RecordedToolCall(tool.Name, arguments, recorded, failure);
        var form = new JsonObject
        {
            ["tool"] = call.Tool,
            ["arguments"] = JsonNode.Parse(arguments),
            ["result"] = recorded is { } r ? JsonNode.Parse(r.GetRawText()) : null,
            ["failure"] = failure,
        }.ToJsonString();
        if (CassetteHygiene.HoldsSecret(form))
        {
            Cassette.Fail(CassetteHygiene.SecretFound);
            throw new InvalidOperationException($"The call of the tool '{tool.Name}': {CassetteHygiene.SecretFound}");
        }

        Cassette.Record(new RecordedTool(tool.Name, tool.Description, tool.JsonSchema), call);
    }

    private sealed class Recorder(AIFunction inner, RecordingToolSet set) : DelegatingAIFunction(inner)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            var canonical = ToolArguments.Canonical(arguments);
            object? result;
            try
            {
                result = await base.InvokeCoreAsync(arguments, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                set.Record(InnerFunction, canonical, null, e.Message);
                throw;
            }

            set.Record(InnerFunction, canonical, result, null);
            return result;
        }
    }
}
