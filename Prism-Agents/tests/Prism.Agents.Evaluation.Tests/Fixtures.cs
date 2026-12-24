using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway;
using Prism.Gateway.Testing;

namespace Prism.Agents.Evaluation.Tests;

/// <summary>The agent and tools the harness's tests evaluate: a support agent that finds and refunds orders, on the scripted model
/// <c>scripted/helper</c>, priced so that runs have a cost.</summary>
internal static partial class Fixtures
{
    public const string Instructions = "You answer questions about orders and refund them.";

    public static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    public static FakeTool Find() => new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped on Monday");

    public static FakeTool Refund() => new FakeTool("refund_order", "Refunds an order.").Returns("refunded");

    public static FakeTool Delete() => new FakeTool("delete_order", "Deletes an order.").Returns("deleted");

    /// <summary>A host with the support agent, its three tools and the scripted answers given.</summary>
    public static Task<AgentTestHost> HostAsync(CancellationToken ct, params ScriptedResponse[] script) =>
        Builder(script).BuildAsync(ct);

    public static AgentTestHost.Builder Builder(params ScriptedResponse[] script)
    {
        AIFunction[] tools = [Find(), Refund(), Delete()];
        return Tools(AgentTestHost.Create().WithModel("helper", script), tools);
    }

    public static AgentTestHost.Builder Tools(AgentTestHost.Builder builder, IReadOnlyList<AIFunction> tools)
    {
        foreach (var tool in tools)
        {
            builder.WithTool(tool);
        }

        return builder
            .StartingAt(Start)
            .WithModelGateway(g => g.WithPrices("scripted/helper", 10m, 20m))
            .WithAgent("support", a =>
            {
                a.WithInstructions(Instructions).UseModel("scripted/helper");
                foreach (var tool in tools)
                {
                    a.AddTool(tool, ToolRisk.ReadOnly);
                }
            });
    }

    /// <summary>A report's JSON without the identifiers of its runs, which differ from one evaluation to the next.</summary>
    public static string WithoutRuns(string json) => RunId().Replace(json, "\"run\": \"<run>\"");

    /// <summary>A snapshot file of the test project's folder.</summary>
    public static string Snapshot(string name, [CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "Snapshots", name);

    [GeneratedRegex("\"run\": \"[^\"]+\"")]
    private static partial Regex RunId();
}

/// <summary>A model that answers from the conversation rather than from a script, so that concurrent runs each get their own answer: it asks for
/// the tool it is given until the conversation holds a tool's result, then answers with the user's words.</summary>
internal sealed class ConversationalChatClient(string tool, Func<string, ChatMessage>? answer = null) : IChatClient
{
    private int _calls;

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var user = list.Last(m => m.Role == ChatRole.User).Text;
        if (list.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Any() || tool.Length == 0)
        {
            var message = answer?.Invoke(user) ?? new ChatMessage(ChatRole.Assistant, $"Done: {user}");
            return Task.FromResult(new ChatResponse(message) { FinishReason = ChatFinishReason.Stop, Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 2, TotalTokenCount = 12 } });
        }

        var call = new FunctionCallContent($"call_{Interlocked.Increment(ref _calls)}", tool, new Dictionary<string, object?> { ["topic"] = user });
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [call])) { FinishReason = ChatFinishReason.ToolCalls });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    /// <summary>Declares the model <c>scripted/&lt;model&gt;</c> answered by this client.</summary>
    public static Action<ScriptedModelProvider> Declare(string model, IChatClient client) => p =>
    {
        p.AddChatModel(model);
        p.SetChatClient(model, client, ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.ParallelToolCalls | ModelCapabilities.StructuredOutput);
    };
}
