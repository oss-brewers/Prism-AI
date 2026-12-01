using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;

namespace PrismRag.AI.Agents;

/// <summary>An agent another agent may call as a tool: its published version, its name and what it is for.</summary>
/// <param name="AgentId">The agent.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it does, which the calling model reads.</param>
/// <param name="Workflow">The published version a call runs.</param>
public sealed record SubAgentRef(string AgentId, string Name, string Description, WorkflowRef Workflow);

/// <summary>Finds the published version of an agent in the current workspace, for an Agent node's sub-agents. The Agents module implements it.</summary>
public interface ISubAgentDirectory
{
    /// <summary>The agent's published version, or null when it does not exist, is not published or cannot be read.</summary>
    Task<SubAgentRef?> FindAsync(string agentId, CancellationToken cancellationToken);
}

/// <summary>What a sub-agent answered, and the model tokens its run used.</summary>
/// <param name="Text">Its answer.</param>
/// <param name="Usage">Its tokens, which count against the calling run.</param>
/// <param name="Failed">True when its run did not succeed; the text then says why.</param>
public sealed record SubAgentAnswer(string Text, NodeUsage Usage, bool Failed = false);

/// <summary>Runs a sub-agent once with a question.</summary>
public interface ISubAgentInvoker
{
    /// <summary>Runs the agent with the question; <paramref name="call"/> numbers the calls of one node, so that a resumed run re-attaches to a call it made.</summary>
    Task<SubAgentAnswer> InvokeAsync(SubAgentRef agent, string question, int call, CancellationToken cancellationToken);
}

/// <summary>
/// Binds other agents to an Agent node as tools (FR-AGT-011): each is a function the model calls with a question, which
/// runs the agent's published version as a child run and returns its answer. A run already at the depth limit is given
/// no sub-agent to call, so an agent cannot recurse past it; a node makes at most <see cref="MaximumCalls"/> calls; and
/// the tokens of every call are added to <see cref="Usage"/>, which the node reports as its own.
/// </summary>
public sealed class SubAgentBinder
{
    private readonly ISubAgentInvoker _invoker;
    private readonly Lock _gate = new();
    private int _calls;
    private long _input;
    private long _output;

    /// <summary>Creates the binder of one node activation.</summary>
    /// <param name="invoker">Runs the sub-agents.</param>
    /// <param name="depth">How deep the calling run is among child runs.</param>
    /// <param name="maximumDepth">The deepest a child run may be.</param>
    /// <param name="maximumCalls">The most sub-agent calls of one activation.</param>
    public SubAgentBinder(ISubAgentInvoker invoker, int depth, int maximumDepth = RunLimits.DefaultMaximumDepth, int maximumCalls = DefaultMaximumCalls)
    {
        ArgumentNullException.ThrowIfNull(invoker);
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumCalls, 1);
        _invoker = invoker;
        Depth = depth;
        MaximumDepth = maximumDepth;
        MaximumCalls = maximumCalls;
    }

    /// <summary>The most calls of one activation unless the node sets another.</summary>
    public const int DefaultMaximumCalls = 10;

    /// <summary>How deep the calling run is.</summary>
    public int Depth { get; }

    /// <summary>The deepest a child run may be.</summary>
    public int MaximumDepth { get; }

    /// <summary>The most calls of one activation.</summary>
    public int MaximumCalls { get; }

    /// <summary>Whether a sub-agent may be called at all: a call would run one level deeper than the calling run.</summary>
    public bool CanCall => Depth + 1 <= MaximumDepth;

    /// <summary>The tokens the sub-agents used so far.</summary>
    public NodeUsage Usage
    {
        get
        {
            lock (_gate)
            {
                return new NodeUsage(_input, _output);
            }
        }
    }

    /// <summary>A function per agent, named after it; none when the run is at its depth limit.</summary>
    public IReadOnlyList<AIFunction> Bind(IEnumerable<SubAgentRef> agents)
    {
        ArgumentNullException.ThrowIfNull(agents);
        if (!CanCall)
        {
            return [];
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var functions = new List<AIFunction>();
        foreach (var agent in agents)
        {
            var name = FunctionName(agent.Name, names);
            functions.Add(AIFunctionFactory.Create(
                ([Description("The question or task for the agent, complete in itself.")] string question, CancellationToken cancellationToken) => CallAsync(agent, question, cancellationToken),
                new AIFunctionFactoryOptions { Name = name, Description = string.IsNullOrWhiteSpace(agent.Description) ? $"Asks the agent {agent.Name}." : agent.Description }));
        }

        return functions;
    }

    /// <summary>A function name of letters, digits and underscores, unique among <paramref name="taken"/>.</summary>
    public static string FunctionName(string name, ISet<string> taken)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(taken);
        var builder = new StringBuilder("agent_");
        foreach (var character in name.Trim())
        {
            builder.Append(char.IsAsciiLetterOrDigit(character) ? char.ToLowerInvariant(character) : '_');
        }

        var stem = builder.ToString().TrimEnd('_');
        stem = stem.Length > 60 ? stem[..60] : stem;
        var candidate = stem;
        for (var suffix = 2; !taken.Add(candidate); suffix++)
        {
            candidate = stem + "_" + suffix.ToString(CultureInfo.InvariantCulture);
        }

        return candidate;
    }

    private async Task<string> CallAsync(SubAgentRef agent, string question, CancellationToken cancellationToken)
    {
        int call;
        lock (_gate)
        {
            if (_calls >= MaximumCalls)
            {
                return $"The agent {agent.Name} was not asked: this step has made its {MaximumCalls} calls to other agents. Answer with what you have.";
            }

            call = _calls++;
        }

        var answer = await _invoker.InvokeAsync(agent, question ?? string.Empty, call, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _input += answer.Usage.InputTokens;
            _output += answer.Usage.OutputTokens;
        }

        return answer.Failed ? $"The agent {agent.Name} could not answer: {answer.Text}" : answer.Text;
    }
}

/// <summary>
/// Runs a sub-agent as a child run of the calling run (design document 04, section 6.7): its answer is the content of
/// its run, and its tokens are those its nodes reported. The child's run id is derived from the parent's, the node's and
/// the call's number, so a resumed parent re-attaches to a call it made.
/// </summary>
/// <param name="children">The child run coordinator.</param>
/// <param name="runs">Reads the child's content and trace.</param>
/// <param name="parent">The calling run.</param>
/// <param name="nodeId">The calling node.</param>
public sealed class ChildRunSubAgentInvoker(IChildRunCoordinator children, IRunQueries runs, RunActivationContext parent, string nodeId) : ISubAgentInvoker
{
    /// <inheritdoc />
    public async Task<SubAgentAnswer> InvokeAsync(SubAgentRef agent, string question, int call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(agent);
        var input = new AgentRunInput { Query = question };
        var results = await children.RunAsync(
            parent,
            $"{nodeId}#agent{call.ToString(CultureInfo.InvariantCulture)}",
            [new ChildRun(agent.Workflow, input.ToJson())],
            new ChildRunOptions(OnFailure: ChildFailurePolicy.CollectError),
            cancellationToken).ConfigureAwait(false);
        var result = results[0];
        var usage = Sum(await runs.TraceAsync(result.Run, cancellationToken).ConfigureAwait(false));
        if (!result.Succeeded)
        {
            var reason = result.Error is { ValueKind: JsonValueKind.Object } error && error.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String
                ? detail.GetString()!
                : $"its run ended {result.Status}.";
            return new SubAgentAnswer(reason, usage, Failed: true);
        }

        var transcript = await runs.TranscriptAsync(result.Run, cancellationToken).ConfigureAwait(false);
        return new SubAgentAnswer(transcript.Content, usage);
    }

    // The tokens of a run: the sum of its nodes'.
    internal static NodeUsage Sum(IEnumerable<RunTraceEntry> trace)
    {
        long input = 0, output = 0;
        foreach (var usage in trace.Select(entry => entry.Usage).OfType<JsonElement>().Where(usage => usage.ValueKind == JsonValueKind.Object))
        {
            input += Tokens(usage, nameof(NodeUsage.InputTokens));
            output += Tokens(usage, nameof(NodeUsage.OutputTokens));
        }

        return new NodeUsage(input, output);
    }

    private static long Tokens(JsonElement usage, string name) =>
        usage.EnumerateObject().FirstOrDefault(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.Number } found
            ? found.Value.GetInt64()
            : 0;
}
