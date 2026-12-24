using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Definition;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools;
using Prism.Gateway;
using Prism.Gateway.Testing;

namespace Prism.Agents.Tests.Orchestration;

/// <summary>What the tests of WP-7.2 and WP-7.3 share: a rig whose agent <c>support</c> may delegate to <c>researcher</c> and hand off to
/// <c>billing</c>, each with tools of its own; a model that answers from the conversation it is given rather than from a script, so that a step
/// entered again after a stop is answered as it was; and stores that stop the process at a chosen write, for the crash at every write.</summary>
internal static class Delegations
{
    /// <summary>A rig. <c>support</c> answers from the scripted model <c>helper</c>, <c>researcher</c> from <c>helper</c> too (in the order the steps
    /// ask), and <c>billing</c> from the scripted model <c>billing</c>. <c>researcher</c> has <c>lookup_sources</c> (read-only) and
    /// <c>issue_refund</c> (state-changing); <c>billing</c> has <c>open_invoice</c> (read-only).</summary>
    public static async Task<DelegationRig> TeamAsync(ScriptedResponse[] script, Action<AgentBuilder>? support = null, Action<AgentBuilder>? researcher = null,
        Action<AgentBuilder>? billing = null, ScriptedResponse[]? billingScript = null, bool runHost = false, Action<AgentTestHost.Builder>? host = null)
    {
        var lookup = new FakeTool("lookup_sources", "Looks up sources.").Returns("source: the carrier's log");
        var refund = new FakeTool("issue_refund", "Issues a refund.").Returns("refund issued");
        var invoice = new FakeTool("open_invoice", "Opens an invoice.").Returns("invoice 7: paid");
        var rig = await Steppers.RigAsync(script, a => support?.Invoke(a), h =>
        {
            h.WithModel("billing", billingScript ?? []).WithTool(lookup).WithTool(refund).WithTool(invoice)
                .WithAgent("researcher", a =>
                {
                    a.WithDescription("finds sources.").WithInstructions("You find sources.").UseModel("scripted/helper")
                        .AddTool(lookup, ToolRisk.ReadOnly).AddTool(refund, ToolRisk.StateChanging);
                    researcher?.Invoke(a);
                })
                .WithAgent("billing", a =>
                {
                    a.WithDescription("handles invoices and refunds.").WithInstructions("You handle billing.").UseModel("scripted/billing").AddTool(invoice, ToolRisk.ReadOnly);
                    billing?.Invoke(a);
                });
            host?.Invoke(h);
        }, runHost);
        return new DelegationRig(rig, lookup, refund, invoice);
    }

    public static ScriptedResponse Delegate(string callId, string task = "Find the order's history.", string agent = "researcher") =>
        ScriptedSteps.ToolCall(DelegateBinding.ToolPrefix + agent, new { task }, callId);

    public static ScriptedResponse Handoff(string callId, string agent = "billing", string? reason = "a refund") =>
        ScriptedSteps.ToolCall("handoff_to_" + agent, reason is null ? null : new { reason }, callId);

    /// <summary>The session's messages of a run, decoded.</summary>
    public static async Task<List<ChatMessage>> MessagesAsync(this Rig rig, TenantId tenant, RunRecord run)
    {
        var messages = new List<ChatMessage>();
        await foreach (var message in rig.Host.Services.GetRequiredService<ISessionStore>().ReadMessagesAsync(tenant, run.Session, MessageRange.All, Steppers.Ct))
        {
            messages.Add(message.ToChatMessage());
        }

        return messages;
    }

    /// <summary>Replaces the registration of a service with one that wraps it.</summary>
    public static IServiceCollection Decorate<T>(this IServiceCollection services, Func<T, IServiceProvider, T> wrap)
        where T : class
    {
        var original = services.Last(d => d.ServiceType == typeof(T));
        services.Remove(original);
        services.AddSingleton<T>(sp =>
        {
            var inner = original.ImplementationInstance as T
                ?? (original.ImplementationFactory is { } factory ? (T)factory(sp) : (T)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!));
            return wrap(inner, sp);
        });
        return services;
    }
}

/// <summary>A rig with the delegate's and the billing agent's tools.</summary>
internal sealed class DelegationRig(Rig rig, FakeTool lookup, FakeTool refund, FakeTool invoice) : IAsyncDisposable
{
    public Rig Rig { get; } = rig;

    public FakeTool Lookup { get; } = lookup;

    public FakeTool IssueRefund { get; } = refund;

    public FakeTool Invoice { get; } = invoice;

    public ValueTask DisposeAsync() => Rig.DisposeAsync();
}

/// <summary>A model that answers from the conversation it is given (design 04, section 5.4): the same request is answered the same way however
/// many times it is asked, so that a step stopped after the model answered and before its response was journalled is answered again as it was.
/// Each agent is recognised by its instructions.</summary>
internal sealed class ConversationModel : IChatClient
{
    private int _calls;

    /// <summary>The calls that reached the model.</summary>
    public int Calls => _calls;

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        var list = messages.ToList();
        var instructions = (options?.Instructions ?? string.Empty) + string.Join("\n", list.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        var results = list.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.CallId).ToHashSet(StringComparer.Ordinal);
        var message = instructions switch
        {
            _ when instructions.Contains("You resolve order problems.", StringComparison.Ordinal) && list.Last().Role == ChatRole.User
                && list.Last().Text.Contains("billing", StringComparison.Ordinal) => Call("h1", "handoff_to_billing", new() { ["reason"] = "a refund" }),
            _ when instructions.Contains("You resolve order problems.", StringComparison.Ordinal) =>
                results.Contains("d1") ? Answer("It shipped on Monday.") : Call("d1", "delegate_to_researcher", new() { ["task"] = "Refund order 42." }),
            _ when instructions.Contains("You find sources.", StringComparison.Ordinal) =>
                results.Contains("r1") ? Answer("Refunded order 42.") : Call("r1", "issue_refund", new() { ["number"] = "42" }),
            _ when instructions.Contains("You handle billing.", StringComparison.Ordinal) =>
                results.Contains("i1") ? Answer("Invoice 7 is paid.") : Call("i1", "open_invoice", new() { ["number"] = "7" }),
            _ => Answer("I do not know who I am."),
        };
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

    private static ChatMessage Answer(string text) => new(ChatRole.Assistant, text);

    private static ChatMessage Call(string callId, string name, Dictionary<string, object?> arguments) => new(ChatRole.Assistant, [new FunctionCallContent(callId, name, arguments)]);
}

/// <summary>Where the process stops: before or after the write of a given number, counting every write of the journal and of the run store from
/// the start, of every run of the tree. Once it has stopped the process, it counts on and stops nothing more.</summary>
internal sealed class CrashPlan
{
    private int _writes;

    /// <summary>The write to stop at, counted from 0; none when null.</summary>
    public int? At { get; set; }

    /// <summary>Whether the process stops before the write, rather than after it is durable.</summary>
    public bool Before { get; set; }

    /// <summary>Every write, in order.</summary>
    public ConcurrentQueue<string> Writes { get; } = new();

    public int Count => Volatile.Read(ref _writes);

    public async ValueTask<T> WriteAsync<T>(string name, Func<ValueTask<T>> write)
    {
        var index = Interlocked.Increment(ref _writes) - 1;
        var crash = At == index;
        if (crash && Before)
        {
            At = null;
            throw new SimulatedCrashException($"before write {index} ({name})");
        }

        var result = await write();
        Writes.Enqueue(name);
        if (crash)
        {
            At = null;
            throw new SimulatedCrashException($"after write {index} ({name})");
        }

        return result;
    }

    public ValueTask WriteAsync(string name, Func<ValueTask> write) => new(WriteAsync<bool>(name, async () =>
    {
        await write();
        return true;
    }).AsTask());
}

/// <summary>A journal whose writes go through a <see cref="CrashPlan"/>.</summary>
internal sealed class CrashingJournal(IStepJournal inner, CrashPlan plan) : IStepJournal
{
    public StoreDescriptor Descriptor => inner.Descriptor;

    public ValueTask<StepJournalView> ReadAsync(TenantId tenant, RunId run, int stepIndex, CancellationToken ct) => inner.ReadAsync(tenant, run, stepIndex, ct);

    public ValueTask RecordResponseAsync(TenantId tenant, RunId run, int stepIndex, ModelResponseRecord response, IReadOnlyList<ToolCallRecord> calls, CancellationToken ct) =>
        plan.WriteAsync($"T1:{run}:{stepIndex}", () => inner.RecordResponseAsync(tenant, run, stepIndex, response, calls, ct));

    public ValueTask RecordDecisionsAsync(TenantId tenant, RunId run, int stepIndex, IReadOnlyList<ToolCallDecision> decisions, CancellationToken ct) =>
        plan.WriteAsync($"T2:{run}:{stepIndex}", () => inner.RecordDecisionsAsync(tenant, run, stepIndex, decisions, ct));

    public ValueTask<int> MarkCallStartedAsync(TenantId tenant, RunId run, int stepIndex, string callId, DateTimeOffset startedAt, CancellationToken ct) =>
        plan.WriteAsync($"T3:{run}:{stepIndex}:{callId}", () => inner.MarkCallStartedAsync(tenant, run, stepIndex, callId, startedAt, ct));

    public ValueTask RecordResultAsync(TenantId tenant, RunId run, int stepIndex, string callId, ToolResultRecord result, AuditRecordDraft audit, CancellationToken ct) =>
        plan.WriteAsync($"T4:{run}:{stepIndex}:{callId}", () => inner.RecordResultAsync(tenant, run, stepIndex, callId, result, audit, ct));

    public ValueTask<StepCommitResult> CommitStepAsync(TenantId tenant, RunId run, int stepIndex, StepCommit commit, CancellationToken ct) =>
        plan.WriteAsync($"T5:{run}:{stepIndex}", () => inner.CommitStepAsync(tenant, run, stepIndex, commit, ct));
}

/// <summary>A run store whose writes go through a <see cref="CrashPlan"/>: the creation of a run, a projection of its status, its host's reference.</summary>
internal sealed class CrashingRunStore(IRunStore inner, CrashPlan plan) : IRunStore
{
    public StoreDescriptor Descriptor => inner.Descriptor;

    public ValueTask<RunAdmission> CreateAsync(TenantId tenant, NewRun run, CancellationToken ct) =>
        plan.WriteAsync($"create:{run.Id}", () => inner.CreateAsync(tenant, run, ct));

    public ValueTask<RunRecord?> GetAsync(TenantId tenant, RunId run, CancellationToken ct) => inner.GetAsync(tenant, run, ct);

    public ValueTask<RunRecord?> FindByIdempotencyKeyAsync(TenantId tenant, string idempotencyKey, CancellationToken ct) => inner.FindByIdempotencyKeyAsync(tenant, idempotencyKey, ct);

    public ValueTask<Page<RunRecord>> ListAsync(TenantId tenant, RunQuery query, CancellationToken ct) => inner.ListAsync(tenant, query, ct);

    public ValueTask SetHostReferenceAsync(TenantId tenant, RunId run, string hostReference, CancellationToken ct) =>
        plan.WriteAsync($"host:{run}", () => inner.SetHostReferenceAsync(tenant, run, hostReference, ct));

    public ValueTask<bool> ProjectAsync(TenantId tenant, RunId run, RunProjection projection, CancellationToken ct) =>
        plan.WriteAsync($"project:{run}:{projection.Status}", () => inner.ProjectAsync(tenant, run, projection, ct));

    public ValueTask DeleteAsync(TenantId tenant, RunId run, CancellationToken ct) => inner.DeleteAsync(tenant, run, ct);
}

/// <summary>The events of one kind a segment received.</summary>
internal static class SegmentEvents
{
    public static IReadOnlyList<T> Of<T>(this TestSegment segment)
        where T : RunEvent => [.. segment.Events.OfType<T>()];
}
