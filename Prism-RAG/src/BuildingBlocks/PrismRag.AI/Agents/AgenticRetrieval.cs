using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

#pragma warning disable MAAI001 // For evaluation only, and chosen by design document 04. Here and not in .editorconfig because the mutation tool compiles this file without reading that (D-R1-75).

namespace PrismRag.AI.Agents;

/// <summary>How much an agentic retrieval may spend (FR-RET-051).</summary>
public enum EffortLevel
{
    /// <summary>A quick look.</summary>
    Low = 0,

    /// <summary>The default.</summary>
    Medium = 1,

    /// <summary>A thorough investigation.</summary>
    High = 2,

    /// <summary>The most the platform allows.</summary>
    Ultra = 3,
}

/// <summary>The limits of one effort level (design document 06, section 14.2).</summary>
/// <param name="Iterations">The most model calls.</param>
/// <param name="ToolCalls">The most tool calls.</param>
/// <param name="InputTokens">The most input tokens over every model call.</param>
/// <param name="WallTime">The longest the investigation may take.</param>
public sealed record EffortBudget(int Iterations, int ToolCalls, long InputTokens, TimeSpan WallTime)
{
    /// <summary>The limits of a level.</summary>
    public static EffortBudget For(EffortLevel level) => level switch
    {
        EffortLevel.Low => new(4, 6, 40_000, TimeSpan.FromSeconds(45)),
        EffortLevel.High => new(16, 40, 400_000, TimeSpan.FromMinutes(6)),
        EffortLevel.Ultra => new(32, 100, 1_200_000, TimeSpan.FromMinutes(15)),
        _ => new(8, 16, 120_000, TimeSpan.FromMinutes(2)),
    };

    /// <summary>The level a name gives (<c>low</c>, <c>medium</c>, <c>high</c>, <c>ultra</c>), or null for another name.</summary>
    public static EffortLevel? Parse(string? name) =>
        Enum.GetValues<EffortLevel>().Select(level => (EffortLevel?)level).FirstOrDefault(level => string.Equals(Name(level!.Value), name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The name of a level, as the API writes it.</summary>
    public static string Name(EffortLevel level) => level switch
    {
        EffortLevel.Low => "low",
        EffortLevel.High => "high",
        EffortLevel.Ultra => "ultra",
        _ => "medium",
    };
}

/// <summary>
/// Keeps an agentic retrieval within its effort level (design document 06, section 14.2): it counts the model calls,
/// the tool calls and the input tokens, and the time since the first call, and the call that reaches a limit is the last:
/// it goes without tools and with an instruction to answer now from what was found, so that the investigation ends with
/// an answer rather than a failure. It sits between the function-invoking client and the model.
/// </summary>
/// <param name="inner">The model's client.</param>
/// <param name="budget">The limits.</param>
/// <param name="clock">The time the wall-time limit is measured on.</param>
public sealed class BudgetEnforcer(IChatClient inner, EffortBudget budget, TimeProvider clock) : DelegatingChatClient(inner)
{
    /// <summary>The instruction of the last call.</summary>
    public const string FinalTurn = "Stop investigating: the limit of this investigation is reached. Answer now from what you have found, citing it, and say what you could not find.";

    private readonly Lock _gate = new();
    private DateTimeOffset? _started;

    /// <summary>The model calls made.</summary>
    public int Iterations { get; private set; }

    /// <summary>The tool calls the model asked for.</summary>
    public int ToolCalls { get; private set; }

    /// <summary>The input tokens of the calls made, as the model reported them or estimated.</summary>
    public long InputTokens { get; private set; }

    /// <summary>The limit that ended the investigation, or null while none has.</summary>
    public string? Exhausted { get; private set; }

    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (sent, sentOptions, final) = Prepare(messages, options);
        var response = await base.GetResponseAsync(sent, sentOptions, cancellationToken).ConfigureAwait(false);
        Account(sent, response.Usage, response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Count());
        if (final)
        {
            // Nothing the model might still ask for is run: the answer is what there is.
            foreach (var message in response.Messages)
            {
                message.Contents = [.. message.Contents.Where(content => content is not FunctionCallContent)];
            }
        }

        return response;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var (sent, sentOptions, final) = Prepare(messages, options);
        UsageDetails? usage = null;
        var calls = 0;
        await foreach (var update in base.GetStreamingResponseAsync(sent, sentOptions, cancellationToken).ConfigureAwait(false))
        {
            foreach (var content in update.Contents)
            {
                if (content is UsageContent used)
                {
                    usage = used.Details;
                }
                else if (content is FunctionCallContent)
                {
                    calls++;
                }
            }

            if (final && update.Contents.Any(content => content is FunctionCallContent))
            {
                update.Contents = [.. update.Contents.Where(content => content is not FunctionCallContent)];
            }

            yield return update;
        }

        Account(sent, usage, calls);
    }

    // The call that reaches a limit goes without tools and with the instruction to answer.
    private (List<ChatMessage> Messages, ChatOptions? Options, bool Final) Prepare(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        var sent = messages.ToList();
        lock (_gate)
        {
            _started ??= clock.GetUtcNow();
            Exhausted ??= Iterations + 1 >= budget.Iterations ? "iterations"
                : ToolCalls >= budget.ToolCalls ? "tool calls"
                : InputTokens >= budget.InputTokens ? "input tokens"
                : clock.GetUtcNow() - _started.Value >= budget.WallTime ? "wall time"
                : null;
            if (Exhausted is null)
            {
                return (sent, options, false);
            }
        }

        var final = options?.Clone() ?? new ChatOptions();
        final.Tools = null;
        final.ToolMode = ChatToolMode.None;
        sent.Add(new ChatMessage(ChatRole.User, FinalTurn));
        return (sent, final, true);
    }

    private void Account(IReadOnlyList<ChatMessage> sent, UsageDetails? usage, int calls)
    {
        lock (_gate)
        {
            Iterations++;
            ToolCalls += calls;
            InputTokens += usage?.InputTokenCount ?? sent.Sum(message => (long)(message.Text?.Length ?? 0)) / 4;
        }
    }
}

/// <summary>
/// Turns the tool calls of an agentic retrieval into progress a person reads (FR-RET-053): what is searched and which
/// document is read, in neutral words, with no tool's name and no identifier.
/// </summary>
/// <param name="handles">The handles the tools gave documents, which name them.</param>
public sealed class AgenticProgressProjector(AgenticHandles handles)
{
    private const int MaximumQuoted = 80;

    /// <summary>The progress line of a tool call, or null for a call that shows none.</summary>
    public string? Describe(FunctionCallContent call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var arguments = call.Arguments ?? new Dictionary<string, object?>();
        return call.Name switch
        {
            "grep_chunks" => $"Searching for {Quote(Text(arguments, "pattern"))}",
            "search_keyword_chunks" or "search_semantic_chunks" => $"Searching for {Quotes(Texts(arguments, "queries"))}",
            "search_metadata" => "Selecting documents by their details",
            "list_chunks" => handles.NameOf(Text(arguments, "doc_id")) is { Length: > 0 } name ? $"Reading {name}" : "Reading a document",
            "navigate_tree" => "Looking through the documents' outlines",
            "navigate_structure" => handles.NameOf(Text(arguments, "doc_id")) is { Length: > 0 } outlined ? $"Looking through the outline of {outlined}" : "Looking through a document's outline",
            "web_search" => $"Searching the web for {Quotes(Texts(arguments, "queries") is { Count: > 0 } queries ? queries : [Text(arguments, "query") ?? string.Empty])}",
            "think" => "Planning",
            "run_script" => "Calculating",
            _ when call.Name.Contains("todo", StringComparison.OrdinalIgnoreCase) => "Updating the plan",
            _ => "Working",
        };
    }

    private static string Quote(string? text)
    {
        var shown = (text ?? string.Empty).Trim();
        if (shown.Length > MaximumQuoted)
        {
            shown = shown[..MaximumQuoted].TrimEnd() + "…";
        }

        return $"“{shown}”";
    }

    private static string Quotes(IReadOnlyList<string> texts) =>
        texts.Count == 0 ? "the question" : string.Join(", ", texts.Take(3).Select(Quote)) + (texts.Count > 3 ? " and more" : string.Empty);

    private static string? Text(IDictionary<string, object?> arguments, string name) =>
        arguments.TryGetValue(name, out var value) ? value switch
        {
            null => null,
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            JsonElement element => element.GetRawText(),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        } : null;

    private static IReadOnlyList<string> Texts(IDictionary<string, object?> arguments, string name) =>
        arguments.TryGetValue(name, out var value) ? value switch
        {
            null => [],
            string text => [text],
            JsonElement { ValueKind: JsonValueKind.Array } element => [.. element.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : item.GetRawText())],
            JsonElement { ValueKind: JsonValueKind.String } element => [element.GetString() ?? string.Empty],
            System.Collections.IEnumerable items => [.. items.Cast<object?>().Select(item => Convert.ToString(item, CultureInfo.InvariantCulture) ?? string.Empty)],
            _ => [],
        } : [];
}

/// <summary>The agentic instruction template (FR-RET-052): the shipped default, which an assistant may replace and reset.</summary>
public static class AgenticTemplate
{
    /// <summary>The longest template an assistant may keep.</summary>
    public const int MaximumLength = 20_000;

    /// <summary>The shipped template.</summary>
    public static string Default { get; } = Read("PrismRag.AI.Agents.agentic-template.en.txt");

    /// <summary>The template to use: the assistant's own when it has one, the shipped one otherwise.</summary>
    public static string Effective(string? custom) => string.IsNullOrWhiteSpace(custom) ? Default : custom.Trim();

    private static string Read(string name)
    {
        using var stream = typeof(AgenticTemplate).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The resource {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }
}

/// <summary>What an agentic retrieval agent is built for.</summary>
/// <param name="Client">The decision model's client.</param>
/// <param name="Tools">What its tools read, and the run's citation registry.</param>
public sealed record AgenticAgentRequest(IChatClient Client, AgenticToolsetRequest Tools)
{
    /// <summary>Its instructions: the assistant's template, or the shipped one.</summary>
    public string Instructions { get; init; } = AgenticTemplate.Default;

    /// <summary>Its effort level.</summary>
    public EffortLevel Effort { get; init; } = EffortLevel.Medium;

    /// <summary>The decision model's context window, which compaction keeps the conversation within.</summary>
    public int ContextWindow { get; init; } = CompactionSelector.DefaultContextWindow;

    /// <summary>How the model generates, the answer's tokens included.</summary>
    public AgentGeneration Generation { get; init; } = new();

    /// <summary>Where the conversation's history comes from; none for a first question.</summary>
    public ChatHistoryProvider? History { get; init; }

    /// <summary>Further providers of context, such as the assistant's variables, which run before the agent's own.</summary>
    public IReadOnlyList<AIContextProvider> ContextProviders { get; init; } = [];
}

/// <summary>An agentic retrieval agent with what it is measured by; disposing of it releases its providers.</summary>
public sealed class AgenticAgent : IDisposable
{
    private readonly TodoProvider _todo;

    internal AgenticAgent(AIAgent agent, BudgetEnforcer budget, AgenticProgressProjector progress, TodoProvider todo)
    {
        Agent = agent;
        Budget = budget;
        Progress = progress;
        _todo = todo;
    }

    /// <summary>The agent.</summary>
    public AIAgent Agent { get; }

    /// <summary>Its budget, which says what it spent and which limit stopped it.</summary>
    public BudgetEnforcer Budget { get; }

    /// <summary>Its tool calls as progress.</summary>
    public AgenticProgressProjector Progress { get; }

    /// <summary>Releases the to-do provider; the budget stands in front of a client its owner disposes of.</summary>
    public void Dispose() => _todo.Dispose();
}

/// <summary>
/// Composes the agentic retrieval agent explicitly (design document 04, section 11): a chat client agent with the
/// template's instructions, the toolset the store and the datasets allow, a to-do list to plan with, automatic
/// compaction of its context, and the effort level's budget between it and its model.
/// </summary>
/// <param name="factory">Builds framework agents.</param>
/// <param name="toolsets">Makes the tools.</param>
/// <param name="clock">The time the budget is measured on.</param>
/// <param name="loggerFactory">Where the providers log.</param>
public sealed class AgenticRetrievalAgentBuilder(AgentFactory factory, IAgenticToolsetBuilder toolsets, TimeProvider clock, ILoggerFactory? loggerFactory = null)
{
    /// <summary>The agent's name, which its traces carry.</summary>
    public const string Name = "agentic-retrieval";

    /// <summary>Builds the agent of a request.</summary>
    public async Task<AgenticAgent> BuildAsync(AgenticAgentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var budget = EffortBudget.For(request.Effort);
        var tools = await toolsets.BuildAsync(request.Tools, cancellationToken).ConfigureAwait(false);
        var todo = new TodoProvider();
        var enforcer = new BudgetEnforcer(request.Client, budget, clock);
        try
        {
            var output = request.Generation.MaxOutputTokens ?? 0;
            List<AIContextProvider> providers = [.. request.ContextProviders, todo];
            if (CompactionSelector.ProviderFor(new CompactionSettings(), request.ContextWindow, output, request.Client, loggerFactory) is { } compaction)
            {
                providers.Add(compaction);
            }

            var agent = factory.Create(enforcer, new AgentSpec(Name)
            {
                Instructions = request.Instructions,
                Generation = request.Generation,
                Tools = tools,
                ContextProviders = providers,
                History = request.History,

                // The budget ends the investigation; the function-invoking loop only must not end it first.
                MaximumIterations = budget.Iterations + 1,
            });
            return new AgenticAgent(agent, enforcer, new AgenticProgressProjector(request.Tools.Handles), todo);
        }
        catch
        {
            todo.Dispose();
            throw;
        }
    }
}
