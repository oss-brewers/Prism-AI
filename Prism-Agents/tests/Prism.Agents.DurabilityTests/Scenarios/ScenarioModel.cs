using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.DurabilityTests.Rig;

namespace Prism.Agents.DurabilityTests.Scenarios;

/// <summary>The model of the reference scenarios. It answers from the conversation it is given rather than from a script (design 04, section
/// 5.4), so that a step entered again after a process was killed is answered as it was; the scenario is the user's first message, and each agent
/// is recognised by its instructions. It counts the calls that reached it from a living process.</summary>
public sealed class ScenarioModel
{
    private int _calls;

    /// <summary>The calls that reached the model.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>The client the processes of a rig reach the model through, behind one gateway that they share. A call is bound to the process
    /// that makes it by the process's own <see cref="ProcessGateway"/>: a dead process reaches nothing, and a living one is never refused because
    /// another process died.</summary>
    public ProcessClient Client() => new(this);

    private ChatMessage Answer(IReadOnlyList<ChatMessage> messages, string instructions)
    {
        Interlocked.Increment(ref _calls);
        var scenario = messages.FirstOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
        var results = messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToDictionary(r => r.CallId, r => r.Result?.ToString() ?? string.Empty, StringComparer.Ordinal);
        if (instructions.Contains(ReferenceScenarios.ResearcherInstructions, StringComparison.Ordinal))
        {
            return results.ContainsKey("r1") ? Text("Refunded order 42.") : Call(("r1", "issue_refund", new() { ["number"] = "42" }));
        }

        if (instructions.Contains(ReferenceScenarios.BillingInstructions, StringComparison.Ordinal))
        {
            return results.ContainsKey("i1") ? Text("Invoice 7 is paid.") : Call(("i1", "open_invoice", new() { ["number"] = "7" }));
        }

        return scenario switch
        {
            ReferenceScenarios.TextOnly => Text("Hello, how can I help?"),
            ReferenceScenarios.OneTool => results.ContainsKey("c1") ? Text("Order 42 has shipped.") : Call(("c1", "find_order", new() { ["number"] = "42" })),
            ReferenceScenarios.TwoTools => results.ContainsKey("c1") && results.ContainsKey("c2")
                ? Text("Order 42 has shipped; order 43 is in the warehouse.")
                : Call(("c1", "find_order", new() { ["number"] = "42" }), ("c2", "find_order", new() { ["number"] = "43" })),
            ReferenceScenarios.Approval => results.ContainsKey("c1") ? Text("Order 42 is refunded.") : Call(("c1", "refund_order", new() { ["number"] = "42" })),
            ReferenceScenarios.LookUpThenRefund => results.ContainsKey("c1") ? Text("Order 42 is refunded.")
                : results.ContainsKey("c0") ? Call(("c1", "refund_order", new() { ["number"] = "42" })) : Call(("c0", "find_order", new() { ["number"] = "42" })),
            ReferenceScenarios.Question => results.TryGetValue("q1", out var answer)
                ? Text(answer.Contains("42", StringComparison.Ordinal) ? "Order 42 is refunded." : "I did not understand the answer.")
                : Call(("q1", "ask_user", new() { ["question"] = "Which order do you mean?", ["answer_schema"] = JsonElement.Parse("""{"type":"string"}""") })),
            ReferenceScenarios.Delegation => results.ContainsKey("d1") ? Text("The researcher refunded it.") : Call(("d1", "delegate_to_researcher", new() { ["task"] = "Refund order 42." })),
            ReferenceScenarios.Handoff => Call(("h1", "handoff_to_billing", new() { ["reason"] = "an invoice" })),
            _ => Text("I do not know this scenario."),
        };
    }

    private static ChatMessage Text(string text) => new(ChatRole.Assistant, text);

    private static ChatMessage Call(params (string CallId, string Name, Dictionary<string, object?> Arguments)[] calls) =>
        new(ChatRole.Assistant, [.. calls.Select(c => (AIContent)new FunctionCallContent(c.CallId, c.Name, c.Arguments))]);

    /// <summary>The model as the processes reach it, each call under the gate of the process that makes it.</summary>
    public sealed class ProcessClient(ScenarioModel model) : IChatClient
    {
        // The process whose call is under way, set by its ProcessGateway around the call. One gate for the client, set as each process was
        // composed, held every process to the gate of the last one composed: once that one was killed, a process still alive was refused the
        // model (ProcessKilledException, which Prism Gateway reports as model.bad_response) and ended the run ModelFailed, and while it lived
        // a dead process still reached the model (the integration pass of 2026-12-24, third).
        private static readonly AsyncLocal<ProcessGate?> Calling = new();

        /// <summary>Marks the calls made from here on in this flow as the process's.</summary>
        /// <param name="gate">The process making the call.</param>
        public static void CallFrom(ProcessGate gate) => Calling.Value = gate;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calling.Value?.ThrowIfDead();
            var list = messages.ToList();
            var instructions = (options?.Instructions ?? string.Empty) + string.Join("\n", list.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
            var message = model.Answer(list, instructions);
            return Task.FromResult(new ChatResponse(message)
            {
                ModelId = "conversation",
                Usage = new UsageDetails { InputTokenCount = 100, OutputTokenCount = 10, TotalTokenCount = 110 },
                FinishReason = message.Contents.OfType<FunctionCallContent>().Any() ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop,
            });
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }
}

/// <summary>A process's own view of the model gateway the processes of a rig share: every call through a chat client it hands out is made as the
/// process's (<see cref="ScenarioModel.ProcessClient.CallFrom"/>), and nothing is resolved for a process that is dead.</summary>
public sealed class ProcessGateway(Prism.Gateway.IModelGateway inner, ProcessGate gate) : Prism.Gateway.IModelGateway
{
    public async ValueTask<IChatClient> GetChatClientAsync(Prism.Gateway.ModelRequest request, CancellationToken ct)
    {
        gate.ThrowIfDead();
        return new Bound(await inner.GetChatClientAsync(request, ct), gate);
    }

    public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(Prism.Gateway.ModelRequest request, CancellationToken ct) =>
        inner.GetEmbeddingGeneratorAsync(request, ct);

    public ValueTask<Prism.Gateway.IReranker> GetRerankerAsync(Prism.Gateway.ModelRequest request, CancellationToken ct) => inner.GetRerankerAsync(request, ct);

    private sealed class Bound(IChatClient inner, ProcessGate gate) : DelegatingChatClient(inner)
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ScenarioModel.ProcessClient.CallFrom(gate);
            return base.GetResponseAsync(messages, options, cancellationToken);
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            // Marked again before each move: an async iterator's moves do not keep what an earlier move set in its flow.
            ScenarioModel.ProcessClient.CallFrom(gate);
            await using var updates = base.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                ScenarioModel.ProcessClient.CallFrom(gate);
                if (!await updates.MoveNextAsync())
                {
                    yield break;
                }

                yield return updates.Current;
            }
        }
    }
}
