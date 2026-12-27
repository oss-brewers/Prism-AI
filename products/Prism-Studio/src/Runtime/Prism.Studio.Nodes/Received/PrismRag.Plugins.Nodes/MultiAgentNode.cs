using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Models;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.Models.Contracts;

namespace PrismRag.Plugins.Nodes;

/// <summary>
/// Multi-agent (FR-AGT-055): published agents arranged together, each run as a child run of this one. <c>sequential</c>
/// gives each agent the question with the answer of the one before, and answers with the last; <c>concurrent</c> asks
/// them all at once and answers with every answer; <c>handoff</c> lets a model choose the one agent best suited to the
/// question and transfers it, with the conversation so far. An Agent node that calls agents as tools is the supervisor
/// arrangement (WP-6.6).
/// </summary>
public sealed class MultiAgentNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = TypeIdValue,
    DisplayName = "Multi-agent",
    Category = NodeCategory.Agent,
    Description = "Runs published agents in sequence, all at once, or hands the question to the one best suited.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "mode":{"type":"string","enum":["sequential","concurrent","handoff"],"title":"Arrangement"},
          "agents":{"type":"array","items":{"type":"string"},"minItems":1,"title":"Agents","x-prismrag-resource":"agent"},
          "question":{"type":"string","title":"Question","default":"{{sys.query}}"},
          "history":{"type":"string","title":"Conversation so far, handed over with the question"},
          "model":{"type":"string","title":"Model that chooses the agent, for a hand-off"}
        },"required":["mode","agents"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues =
    [
        new NodeValue("text", NodeValueTypes.String, "The answer: the last agent's, every agent's, or the chosen agent's."),
        new NodeValue("answers", NodeValueTypes.Array, "Each agent's answer, in order."),
        new NodeValue("chosen", NodeValueTypes.String, "The agent a hand-off chose."),
    ],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "agents" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The node's type.</summary>
    public const string TypeIdValue = "multi-agent";

    /// <summary>The code of a node whose agents could not be run.</summary>
    public const string FailedCode = "multi_agent.failed";

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    /// <summary>The question the next agent of a sequence is given: the question, and the answer before it.</summary>
    public static string Next(string question, SubAgentRef previous, string answer) =>
        $"{question}\n\n{previous.Name} answered:\n{answer}";

    /// <summary>The agent a model's choice names, by its name or id, or the first when it names none.</summary>
    public static SubAgentRef Chosen(IReadOnlyList<SubAgentRef> agents, string? choice)
    {
        ArgumentNullException.ThrowIfNull(agents);
        var text = choice?.Trim() ?? string.Empty;
        return agents.FirstOrDefault(agent => string.Equals(agent.Name, text, StringComparison.OrdinalIgnoreCase) || string.Equals(agent.AgentId, text, StringComparison.OrdinalIgnoreCase))
            ?? agents.FirstOrDefault(agent => text.Contains(agent.Name, StringComparison.OrdinalIgnoreCase))
            ?? agents[0];
    }

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly IServiceProvider _services = services;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var config = execution.Inputs;
            await using var scope = ModelCalls.Scope(_services);
            var provider = scope.ServiceProvider;
            var agents = await AgentsAsync(provider, config, cancellationToken).ConfigureAwait(false);
            var invoker = provider.GetService<ISubAgentInvoker>()
                ?? (execution.Run is { } run && provider.GetService<IChildRunCoordinator>() is { } children && provider.GetService<IRunQueries>() is { } runs
                    ? new ChildRunSubAgentInvoker(children, runs, run, NodeId)
                    : throw new NodeFailedException(FailedCode, "This run cannot start child runs."));
            if ((execution.Run?.Depth ?? 0) >= Limits.MaximumDepth)
            {
                throw new NodeFailedException(FailedCode, "The run is as deep as child runs may go.");
            }

            var question = config.TryGetProperty("question", out var given) && DataConditions.TextOf(given) is { Length: > 0 } asked ? asked : string.Empty;
            var history = Text(config, "history");
            var answers = new List<(SubAgentRef Agent, SubAgentAnswer Answer)>();
            string? chosen = null;
            switch (Text(config, "mode"))
            {
                case "concurrent":
                    var all = await Task.WhenAll(agents.Select((agent, index) => invoker.InvokeAsync(agent, question, index, cancellationToken))).ConfigureAwait(false);
                    answers.AddRange(agents.Zip(all));
                    break;
                case "handoff":
                    var target = await ChooseAsync(provider, config, agents, question, history, cancellationToken).ConfigureAwait(false);
                    chosen = target.AgentId;
                    var transferred = history is { Length: > 0 } ? $"{history}\n\n{question}" : question;
                    answers.Add((target, await invoker.InvokeAsync(target, transferred, 0, cancellationToken).ConfigureAwait(false)));
                    break;
                default:
                    var next = question;
                    for (var index = 0; index < agents.Count; index++)
                    {
                        var answer = await invoker.InvokeAsync(agents[index], next, index, cancellationToken).ConfigureAwait(false);
                        answers.Add((agents[index], answer));
                        if (answer.Failed)
                        {
                            break;
                        }

                        next = Next(question, agents[index], answer.Text);
                    }

                    break;
            }

            if (answers.FirstOrDefault(pair => pair.Answer.Failed) is { Agent: { } failedAgent } failed)
            {
                throw new NodeFailedException(FailedCode, $"The agent '{failedAgent.Name}' did not answer: {failed.Answer.Text}");
            }

            var text = Text(config, "mode") == "concurrent"
                ? string.Join("\n\n", answers.Select(pair => $"**{pair.Agent.Name}**: {pair.Answer.Text}"))
                : answers[^1].Answer.Text;
            var usage = new NodeUsage(answers.Sum(pair => pair.Answer.Usage.InputTokens), answers.Sum(pair => pair.Answer.Usage.OutputTokens));
            return NodeResult.WithOutputs(new
            {
                text,
                answers = answers.Select(pair => new { agentId = pair.Agent.AgentId, name = pair.Agent.Name, text = pair.Answer.Text }),
                chosen,
                usage = new { inputTokens = usage.InputTokens, outputTokens = usage.OutputTokens },
            }) with
            { Usage = usage };
        }

        private static async Task<IReadOnlyList<SubAgentRef>> AgentsAsync(IServiceProvider provider, JsonElement config, CancellationToken cancellationToken)
        {
            var ids = ModelCalls.Texts(config, "agents");
            if (ids.Count == 0)
            {
                throw new NodeFailedException(FailedCode, "Name at least one agent.");
            }

            var directory = provider.GetService<ISubAgentDirectory>() ?? throw new NodeFailedException(FailedCode, "This host cannot find agents.");
            var agents = new List<SubAgentRef>();
            foreach (var id in ids)
            {
                agents.Add(await directory.FindAsync(id, cancellationToken).ConfigureAwait(false)
                    ?? throw new NodeFailedException(FailedCode, $"The agent '{id}' does not exist, is not published, or you cannot use it."));
            }

            return agents;
        }

        // A model chooses the agent best suited to the question, by its name, from the agents' names and descriptions.
        private async Task<SubAgentRef> ChooseAsync(IServiceProvider provider, JsonElement config, IReadOnlyList<SubAgentRef> agents, string question, string? history, CancellationToken cancellationToken)
        {
            if (agents.Count == 1)
            {
                return agents[0];
            }

            var resolver = ModelCalls.Resolver(provider);
            var client = await resolver.GetChatClientAsync(ModelCalls.Model(config, "model"), new ModelUse("handoff", NodeId) { Requires = ModelCapabilities.Chat }, cancellationToken).ConfigureAwait(false);
            var prompt = new StringBuilder("Choose the one agent best suited to answer. Answer with its name alone.\n\nAgents:\n");
            foreach (var agent in agents)
            {
                prompt.Append("- ").Append(agent.Name).Append(": ").Append(agent.Description).Append('\n');
            }

            var messages = new List<ChatMessage> { new(ChatRole.System, prompt.ToString()) };
            if (history is { Length: > 0 })
            {
                messages.Add(new ChatMessage(ChatRole.User, $"The conversation so far:\n{history}"));
            }

            messages.Add(new ChatMessage(ChatRole.User, question));
            var response = await client.GetResponseAsync(messages, new ChatOptions { Temperature = 0 }, cancellationToken).ConfigureAwait(false);
            return Chosen(agents, response.Text);
        }
    }
}
