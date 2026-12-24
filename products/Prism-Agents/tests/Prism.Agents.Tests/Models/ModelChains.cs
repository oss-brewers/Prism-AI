using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Models;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Gateway;

namespace Prism.Agents.Tests.Models;

/// <summary>What the tests of WP-1.4 share: a run's chain over the host's gateway, a journal in memory, and a gateway that records its requests.</summary>
internal static class ModelChains
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static readonly UserId User = new("user-7");

    public static AgentDefinition Agent(AgentTestHost host, string name = "support") =>
        host.Services.GetRequiredService<IAgentCatalog>().Registered.Single(a => a.Name == name).Definition;

    public static RunModelContext Context(AgentTestHost host, string agent = "support", ModelBudget? budget = null, string? tenant = null, ModelParameters? parameters = null)
    {
        var definition = Agent(host, agent);
        return new RunModelContext(tenant is null ? host.Tenant : new TenantId(tenant), RunId.New(host.Time), SessionId.New(host.Time), User, definition,
            budget ?? ModelBudget.For(definition.Limits), host.Time, parameters);
    }

    public static ModelChain Chain(AgentTestHost host, RunModelContext context, IStepResponseJournal? journal = null) =>
        new ModelChainFactory(host.Services).Create(context, journal ?? new MemoryJournal());

    /// <summary>Replaces the host's gateway with one that records each request and passes it on.</summary>
    public static AgentTestHost.Builder RecordingRequests(this AgentTestHost.Builder builder, RecordingGateway recording) =>
        builder.WithServices(services =>
        {
            recording.Inner = (IModelGateway)services.Last(d => d.ServiceType == typeof(IModelGateway)).ImplementationInstance!;
            services.AddSingleton<IModelGateway>(recording);
        });

    public static ChatMessage Ask(string text = "Where is my order 42?") => new(ChatRole.User, text);

    public static ChatOptions WithTool() => new() { Tools = [Definition.Agents.FindOrder] };

    /// <summary>Drives a task that waits on the fake clock, as the gateway's backoff does, advancing it until the task ends. No test waits in real time.
    /// With a limit, the clock is not advanced past it: the task must then end on what the clock has reached, however long its continuations take
    /// to run, so a test can bound the fake time a task took without racing the driver.</summary>
    public static async Task<T> DriveAsync<T>(this FakeTimeProvider time, Task<T> task, TimeSpan? step = null, DateTimeOffset? limit = null)
    {
        for (var i = 0; i < 4000 && !task.IsCompleted; i++)
        {
            await Task.Delay(1, Ct);
            var advance = step ?? TimeSpan.FromMilliseconds(500);
            if (limit is { } until && time.GetUtcNow() + advance > until)
            {
                // The limit is reached: no further advance; the task has until the real-time patience to end.
                await ((Task)task).WaitAsync(TimeSpan.FromSeconds(20), Ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                break;
            }

            if (!task.IsCompleted)
            {
                time.Advance(advance);
            }
        }

        return task.IsCompleted ? await task : throw new TimeoutException("The task did not end while the fake clock was driven.");
    }

    public static async Task<List<ChatResponseUpdate>> ReadAllAsync(this IAsyncEnumerable<ChatResponseUpdate> stream)
    {
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in stream.WithCancellation(Ct))
        {
            updates.Add(update);
        }

        return updates;
    }
}

/// <summary>A gateway that records the requests it is given, then asks the host's.</summary>
internal sealed class RecordingGateway : IModelGateway
{
    public IModelGateway Inner { get; set; } = null!;

    public ConcurrentQueue<ModelRequest> Requests { get; } = new();

    public ValueTask<IChatClient> GetChatClientAsync(ModelRequest request, CancellationToken ct)
    {
        Requests.Enqueue(request);
        return Inner.GetChatClientAsync(request, ct);
    }

    public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRequest request, CancellationToken ct) =>
        Inner.GetEmbeddingGeneratorAsync(request, ct);

    public ValueTask<IReranker> GetRerankerAsync(ModelRequest request, CancellationToken ct) => Inner.GetRerankerAsync(request, ct);
}

/// <summary>A step journal in memory: each response kept as the record T1 writes, and given back as a new object, as a journal does.</summary>
internal sealed class MemoryJournal : IStepResponseJournal
{
    public ConcurrentDictionary<(RunId Run, int Step), ModelResponseRecord> Records { get; } = new();

    public List<StepModelResponse> Recorded { get; } = [];

    public int Finds { get; private set; }

    public ValueTask<ChatResponse?> FindAsync(RunModelContext context, CancellationToken ct)
    {
        Finds++;
        return ValueTask.FromResult(Records.TryGetValue((context.Run, context.Step), out var record) ? StepUsageReader.ToResponse(record) : null);
    }

    public ValueTask RecordAsync(RunModelContext context, StepModelResponse response, CancellationToken ct)
    {
        Recorded.Add(response);
        Records.TryAdd((context.Run, context.Step), StepUsageReader.ToRecord(response.Response, response.Report, context.Agent.Name, response.StartedAt, response.RespondedAt));
        return ValueTask.CompletedTask;
    }
}

/// <summary>The journal of the stores: T1 through <see cref="IStepJournal"/>, for a response with no tool call, as the stepper of WP-1.5 will.</summary>
internal sealed class StoreJournal(IStepJournal journal) : IStepResponseJournal
{
    public async ValueTask<ChatResponse?> FindAsync(RunModelContext context, CancellationToken ct) =>
        (await journal.ReadAsync(context.Tenant, context.Run, context.Step, ct)).Step is { } step ? StepUsageReader.ToResponse(step.Response) : null;

    public ValueTask RecordAsync(RunModelContext context, StepModelResponse response, CancellationToken ct) =>
        journal.RecordResponseAsync(context.Tenant, context.Run, context.Step,
            StepUsageReader.ToRecord(response.Response, response.Report, context.Agent.Name, response.StartedAt, response.RespondedAt), [], ct);
}
