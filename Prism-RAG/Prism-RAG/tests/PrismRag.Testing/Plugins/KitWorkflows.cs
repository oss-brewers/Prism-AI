using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Testing.Plugins;

/// <summary>
/// The workflows of <c>TCK-WORKFLOWHOST</c> as an <see cref="IWorkflowSource"/>: linear, branch, fan-out with a barrier,
/// request port, failing executor and slow executor. Every message is JSON that carries the test's <c>tag</c>, and every
/// executor counts its invocations per tag, so that a case can tell whether a superstep ran again. The slow executor
/// waits until the case releases its tag.
/// </summary>
public sealed class KitWorkflows : IWorkflowSource
{
    /// <summary>start → middle → finish; the output is the input value plus two.</summary>
    public const string Linear = "kit.linear";

    /// <summary>start → even or odd by the input value; the output names the branch.</summary>
    public const string Branch = "kit.branch";

    /// <summary>start → left and right → a barrier → join; one output for each branch.</summary>
    public const string FanOut = "kit.fanout";

    /// <summary>start → the request port <c>ask</c> → finish; the output is the reply's <c>answer</c>.</summary>
    public const string Request = "kit.request";

    /// <summary>start → fail, which throws.</summary>
    public const string Failing = "kit.failing";

    /// <summary>start → slow, which waits for <see cref="Release"/> → finish.</summary>
    public const string Slow = "kit.slow";

    /// <summary>The id of the request port of <see cref="Request"/>.</summary>
    public const string AskPort = "ask";

    private readonly ConcurrentDictionary<(string Tag, string Executor), int> _invocations = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _released = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _slowStarted = new(StringComparer.Ordinal);

    /// <summary>The reference of a kit workflow.</summary>
    public static WorkflowRef Ref(string definitionId) => new(definitionId, "kit-v1", RunKind.Agent);

    /// <summary>The input of a kit workflow: the tag of the case and a number.</summary>
    public static JsonElement Input(string tag, int value = 1) => JsonSerializer.SerializeToElement(new { tag, value });

    /// <summary>A reply to the request of <see cref="Request"/>.</summary>
    public static JsonElement Answer(string tag, string answer) => JsonSerializer.SerializeToElement(new { tag, answer });

    /// <summary>How often the executor ran for the tag.</summary>
    public int Invocations(string tag, string executor) => _invocations.GetValueOrDefault((tag, executor));

    /// <summary>Lets the slow executor of the tag finish, now and whenever it runs again.</summary>
    public void Release(string tag) => _released.GetOrAdd(tag, _ => NewGate()).TrySetResult();

    /// <summary>Waits until the slow executor of the tag has begun once more.</summary>
    public async Task WaitUntilSlowStartedAsync(string tag, CancellationToken cancellationToken) =>
        await _slowStarted.GetOrAdd(tag, _ => new SemaphoreSlim(0)).WaitAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public ValueTask<Workflow> BuildAsync(WorkflowRef reference, RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return new(reference.DefinitionId switch
        {
            Linear => BuildLinear(),
            Branch => BuildBranch(),
            FanOut => BuildFanOut(),
            Request => BuildRequest(),
            Failing => BuildFailing(),
            Slow => BuildSlow(),
            _ => throw new KeyNotFoundException($"The kit has no workflow '{reference.DefinitionId}'."),
        });
    }

    private Workflow BuildLinear()
    {
        var start = Step("start", message => message);
        var middle = Step("middle", message => With(message, "value", Value(message) + 1));
        var finish = Step("finish", message => With(message, "value", Value(message) + 1));
        return new WorkflowBuilder(start).AddEdge(start, middle).AddEdge(middle, finish).WithOutputFrom(finish).Build();
    }

    private Workflow BuildBranch()
    {
        var start = Step("start", message => message);
        var even = Step("even", message => With(message, "branch", "even"));
        var odd = Step("odd", message => With(message, "branch", "odd"));
        return new WorkflowBuilder(start)
            .AddEdge<JsonElement>(start, even, message => Value(message) % 2 == 0)
            .AddEdge<JsonElement>(start, odd, message => Value(message) % 2 != 0)
            .WithOutputFrom(even, odd)
            .Build();
    }

    private Workflow BuildFanOut()
    {
        var start = Step("start", message => message);
        ExecutorBinding[] branches = [Step("left", message => With(message, "side", "left")), Step("right", message => With(message, "side", "right"))];
        var join = Step("join", message => message);
        return new WorkflowBuilder(start).AddFanOutEdge(start, branches).AddFanInBarrierEdge(branches, join).WithOutputFrom(join).Build();
    }

    private Workflow BuildRequest()
    {
        var start = Step("start", message => message);
        var ask = RequestPort.Create<JsonElement, JsonElement>(AskPort).BindAsExecutor();
        var finish = Step("finish", message => message);
        return new WorkflowBuilder(start).AddEdge(start, ask).AddEdge(ask, finish).WithOutputFrom(finish).Build();
    }

    private Workflow BuildFailing()
    {
        var start = Step("start", message => message);
        var fail = Step("fail", message => throw new InvalidOperationException($"The kit's failing executor failed for {Tag(message)}."));
        return new WorkflowBuilder(start).AddEdge(start, fail).WithOutputFrom(fail).Build();
    }

    private Workflow BuildSlow()
    {
        var start = Step("start", message => message);
        Func<JsonElement, IWorkflowContext, CancellationToken, ValueTask<JsonElement>> wait = async (message, _, cancellationToken) =>
        {
            var tag = Tag(message);
            Count(tag, "slow");
            _slowStarted.GetOrAdd(tag, _ => new SemaphoreSlim(0)).Release();
            await _released.GetOrAdd(tag, _ => NewGate()).Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return message;
        };
        var slow = wait.BindAsExecutor("slow");
        var finish = Step("finish", message => message);
        return new WorkflowBuilder(start).AddEdge(start, slow).AddEdge(slow, finish).WithOutputFrom(finish).Build();
    }

    // An executor that counts its invocation for the message's tag and transforms the message.
    private ExecutorBinding Step(string name, Func<JsonElement, JsonElement> transform)
    {
        Func<JsonElement, JsonElement> counted = message =>
        {
            Count(Tag(message), name);
            return transform(message);
        };
        return counted.BindAsExecutor(name);
    }

    private void Count(string tag, string executor) => _invocations.AddOrUpdate((tag, executor), 1, (_, count) => count + 1);

    private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static string Tag(JsonElement message) => message.TryGetProperty("tag", out var tag) ? tag.GetString() ?? string.Empty : string.Empty;

    private static int Value(JsonElement message) => message.TryGetProperty("value", out var value) && value.TryGetInt32(out var number) ? number : 0;

    private static JsonElement With<T>(JsonElement message, string name, T value)
    {
        var fields = message.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone(), StringComparer.Ordinal);
        fields[name] = value;
        return JsonSerializer.SerializeToElement(fields);
    }
}
