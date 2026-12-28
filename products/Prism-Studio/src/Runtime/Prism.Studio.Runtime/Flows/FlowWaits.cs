using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Studio.Artefacts;
using Prism.Studio.Effects;
using Prism.Studio.Nodes;
using Prism.Studio.Nodes.Execution;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using Prism.Workflows.Dispatch;
using Prism.Workflows.Executors;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Studio.Runtime.Flows;

/// <summary>How often the runtime looks for waits to answer (T7.3).</summary>
public sealed class FlowWaitOptions
{
    /// <summary>How often the job <c>runtime-timers</c> claims the timers that are due: every second unless set.</summary>
    public TimeSpan TimerInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How often every instance that waits is looked at, so that a wake lost with a process is found: every five seconds unless set.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Answers the waits of flows' nodes (T7.3; L05, section 4.1): a node that waits asks on its port <c>wait:&lt;node&gt;</c>, the instance parks on
/// it without a lease, and the linker answers when what it waits for has happened: the child instance of a subflow, or one or more of the child
/// instances of an iteration's items, have ended; the time of a delay
/// has come; an event of a wait's topic was delivered, or its timeout has passed. Answering wakes the instance, on any replica; a request already
/// answered is not answered again. This takes the place of the topics <c>studio.flow.completed</c> and <c>studio.timer.fired</c> of L05: the host's
/// Prism AI Workflow runs without its domain-event dispatcher, and a request port parks an instance the same way, as Prism-Agents' agent node does.
/// </summary>
public sealed class FlowWaitLinker(IServiceProvider services, TimeProvider time, ILogger<FlowWaitLinker>? logger = null)
{
    /// <summary>The prefix of the port of a node's wait.</summary>
    public static readonly string PortPrefix = NodeRequestKinds.Wait + ":";

    private static readonly ClaimsPrincipal Actor = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "prism-studio-runtime"),
        new Claim(ClaimTypes.Name, "prism-studio-runtime")], "prism-studio"));

    private readonly Channel<(string Instance, string Tenant, bool Ended)> _channel =
        Channel.CreateUnbounded<(string, string, bool)>(new UnboundedChannelOptions { SingleReader = true });

    private readonly ConcurrentDictionary<(string, string, bool), byte> _queued = new();
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <summary>Asks for an instance's waits to be looked at; for one that <paramref name="ended"/>, its parent's.</summary>
    public void Request(string instanceId, string? tenant, bool ended = false)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || string.IsNullOrEmpty(tenant) || Tenancy.IsAllTenants(tenant))
        {
            return;
        }

        if (_queued.TryAdd((instanceId, tenant, ended), 0))
        {
            _channel.Writer.TryWrite((instanceId, tenant, ended));
        }
    }

    /// <summary>The next instance asked for.</summary>
    public async ValueTask<(string Instance, string Tenant, bool Ended)> TakeAsync(CancellationToken ct)
    {
        var next = await _channel.Reader.ReadAsync(ct);
        _queued.TryRemove(next, out _);
        return next;
    }

    /// <summary>Looks at the parent of an instance that ended, when a subflow started it.</summary>
    public async ValueTask<int> LinkParentAsync(string instanceId, string tenant, CancellationToken ct)
    {
        WorkflowInstance? child;
        using (TenantScope.Begin(tenant))
        {
            child = await services.GetRequiredService<IInstanceStore>().GetAsync(instanceId, ct);
        }

        return child?.ContextJson is { } json && AgentRunInput.From(JsonElement.Parse(json)).Parent is { } parent
            ? await LinkAsync(parent.Instance, tenant, ct)
            : 0;
    }

    /// <summary>Answers the waits of an instance whose condition holds. A timer the job claimed for a node is <paramref name="fired"/>.</summary>
    /// <returns>The number of waits answered.</returns>
    public async ValueTask<int> LinkAsync(string instanceId, string tenant, CancellationToken ct, string? fired = null)
    {
        using var scope = TenantScope.Begin(tenant);
        var instances = services.GetRequiredService<IInstanceStore>();
        var instance = await instances.GetAsync(instanceId, ct);
        if (instance is null || instance.Status.IsTerminal() || services.GetService<IExternalRequestStore>() is not { } requests)
        {
            return 0;
        }

        var answered = 0;
        var now = time.GetUtcNow();
        foreach (var request in await requests.ListForInstanceAsync(instanceId, ct))
        {
            if (request.State != ExternalRequestState.Pending || !request.PortId.StartsWith(PortPrefix, StringComparison.Ordinal) || Question(request) is not { } question)
            {
                continue;
            }

            var node = request.PortId[PortPrefix.Length..];
            var data = NodeWaits.Data(question);
            var due = string.Equals(fired, node, StringComparison.Ordinal);
            var answer = NodeWaits.KindOf(question) switch
            {
                NodeWaits.Child => await ChildEndedAsync(instances, NodeWaits.Text(data, "instance"), ct),
                NodeWaits.Children => await ChildrenEndedAsync(instances, NodeWaits.Texts(data, "instances"), ct),
                NodeWaits.Timer when due || NodeWaits.Time(data, "due") <= now => JsonSerializer.SerializeToElement(new { firedAt = now.ToString("O", CultureInfo.InvariantCulture) }),
                NodeWaits.Event when (due && NodeWaits.Time(data, "expires") is not null) || NodeWaits.Time(data, "expires") <= now => JsonSerializer.SerializeToElement(new { timeout = true }),
                _ => null,
            };
            if (answer is { } reply && await RespondAsync(instanceId, request.RequestId, reply, tenant, ct))
            {
                answered++;
            }
        }

        return answered;
    }

    /// <summary>Delivers an event to the instances of a workspace that wait for its topic, with its correlation key where they set one.</summary>
    /// <returns>The number of waits answered.</returns>
    public async ValueTask<int> DeliverAsync(WorkspaceId workspace, string topic, string? correlationKey, JsonElement payload, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        using var scope = TenantScope.Begin(workspace.Value);
        if (services.GetService<IExternalRequestStore>() is not { } requests)
        {
            return 0;
        }

        var waiting = await services.GetRequiredService<IInstanceStore>().QueryAsync(new InstanceQuery { TenantId = workspace.Value, Statuses = [InstanceStatus.AwaitingInput, InstanceStatus.Running], Limit = 1000 }, ct);
        var answered = 0;
        foreach (var instance in waiting.Items.Where(i => string.Equals(i.TenantId, workspace.Value, StringComparison.Ordinal)))
        {
            foreach (var request in await requests.ListForInstanceAsync(instance.InstanceId, ct))
            {
                if (request.State != ExternalRequestState.Pending || !request.PortId.StartsWith(PortPrefix, StringComparison.Ordinal) || Question(request) is not { } question
                    || NodeWaits.KindOf(question) != NodeWaits.Event)
                {
                    continue;
                }

                var data = NodeWaits.Data(question);
                if (!string.Equals(NodeWaits.Text(data, "topic"), topic, StringComparison.Ordinal)
                    || (NodeWaits.Text(data, "correlationKey") is { Length: > 0 } key && !string.Equals(key, correlationKey, StringComparison.Ordinal))
                    || !Matches(data, payload))
                {
                    continue;
                }

                if (await RespondAsync(instance.InstanceId, request.RequestId, JsonSerializer.SerializeToElement(new { @event = payload }), workspace.Value, ct))
                {
                    answered++;
                }
            }
        }

        return answered;
    }

    // The wait's rule, with the values it read of the run when it parked (T9.4); a wait without one takes every event of its topic.
    private static bool Matches(JsonElement data, JsonElement payload)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("match", out var match) || match.ValueKind != JsonValueKind.Object
            || !match.TryGetProperty("rule", out var rule))
        {
            return true;
        }

        var kept = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (match.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Object)
        {
            foreach (var value in values.EnumerateObject())
            {
                kept[value.Name] = value.Value;
            }
        }

        return FlowRules.EventHolds(rule, kept, payload);
    }

    /// <summary>Looks at every instance that waits for input: the sweep that finds a wake a process lost.</summary>
    public async Task SweepOnceAsync(CancellationToken ct)
    {
        IReadOnlyList<WorkflowInstance> waiting;
        using (TenantScope.BeginSystem("prism-studio: flow waits sweep"))
        {
            waiting = (await services.GetRequiredService<IInstanceStore>().QueryAsync(new InstanceQuery { Statuses = [InstanceStatus.AwaitingInput], Limit = 1000 }, ct)).Items;
        }

        foreach (var instance in waiting)
        {
            Request(instance.InstanceId, instance.TenantId);
        }
    }

    private static async ValueTask<JsonElement?> ChildEndedAsync(IInstanceStore instances, string? childId, CancellationToken ct) =>
        childId is not null && await EndOfAsync(instances, childId, ct) is { } end ? JsonSerializer.SerializeToElement(end) : null;

    // The children of an iteration's items: the answer lists those that have ended, once one or more have.
    private static async ValueTask<JsonElement?> ChildrenEndedAsync(IInstanceStore instances, IReadOnlyList<string> childIds, CancellationToken ct)
    {
        var ended = new List<Dictionary<string, object?>>();
        foreach (var childId in childIds)
        {
            if (await EndOfAsync(instances, childId, ct) is { } end)
            {
                end["instance"] = childId;
                ended.Add(end);
            }
        }

        return ended.Count == 0 ? null : JsonSerializer.SerializeToElement(new { ended });
    }

    // How a child ended, { status, result, reason }; null while it runs.
    private static async ValueTask<Dictionary<string, object?>?> EndOfAsync(IInstanceStore instances, string childId, CancellationToken ct)
    {
        var child = await instances.GetAsync(childId, ct);
        if (child is null)
        {
            return new Dictionary<string, object?> { ["status"] = "Missing", ["reason"] = $"The child instance '{childId}' is gone." };
        }

        if (!child.Status.IsTerminal())
        {
            return null;
        }

        var result = child.ResultJson is { } json ? JsonElement.Parse(json) : default;
        return new Dictionary<string, object?>
        {
            ["status"] = child.Status.ToString(),
            ["result"] = result.ValueKind == JsonValueKind.Undefined ? null : result,
            ["reason"] = child.TerminalReason,
        };
    }

    private async ValueTask<bool> RespondAsync(string instanceId, string requestId, JsonElement answer, string tenant, CancellationToken ct)
    {
        var result = await services.GetRequiredService<IInstanceControl>().RespondAsync(instanceId, requestId, answer, Actor, tenant, ct);
        if (result.Kind != ControlResultKind.Accepted)
        {
            return false;
        }

        _logger.LogDebug("The wait {Request} of the instance {Instance} is answered.", requestId, instanceId);
        if (services.GetService<DispatcherService>() is { } dispatcher)
        {
            try
            {
                await dispatcher.TryClaimAsync(instanceId, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogDebug(e, "The instance {Instance} was not claimed at once; the dispatcher will take it.", instanceId);
            }
        }

        return true;
    }

    private static JsonElement? Question(ExternalRequestRecord request)
    {
        if (request.RequestJson is not { } json)
        {
            return null;
        }

        try
        {
            return JsonElement.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Sees every event this process stores for Prism AI Workflow, and asks the linker to look at an instance that parked, and at the parent of
/// one that ended. The event is stored and delivered first; the observer only asks.</summary>
public sealed class FlowWaitObserver(INotificationSink inner, FlowWaitLinker linker) : INotificationSink
{
    /// <inheritdoc />
    public async ValueTask PublishAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        await inner.PublishAsync(envelope, cancellationToken);
        if (envelope.EventType == WorkflowEventTypes.WorkflowWaiting)
        {
            linker.Request(envelope.InstanceId, envelope.TenantId);
        }
        else if (envelope.EventType == WorkflowEventTypes.WorkflowTerminated)
        {
            linker.Request(envelope.InstanceId, envelope.TenantId, ended: true);
        }
    }
}

/// <summary>Runs the linker (T7.3): the instances it is asked for; the timers that are due, every second, under the lease <c>runtime-timers</c>
/// where the host has leases (STU-DEP-1, until Prism AI Workflow's timer service fires); and the sweep of every instance that waits.</summary>
public sealed partial class FlowWaitService(FlowWaitLinker linker, IServiceProvider services, TimeProvider time, Microsoft.Extensions.Options.IOptions<FlowWaitOptions> options,
    ILogger<FlowWaitService>? logger = null) : BackgroundService
{
    /// <summary>The lease of the job that claims the timers.</summary>
    public const string Lease = "runtime-timers";

    private readonly ILogger _logger = logger ?? (ILogger)NullLogger<FlowWaitService>.Instance;
    private readonly string _holder = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var timers = RepeatAsync(options.Value.TimerInterval, FireTimersOnceAsync, stoppingToken);
        var sweep = RepeatAsync(options.Value.SweepInterval, linker.SweepOnceAsync, stoppingToken);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var (instance, tenant, ended) = await linker.TakeAsync(stoppingToken);
                try
                {
                    _ = ended ? await linker.LinkParentAsync(instance, tenant, stoppingToken) : await linker.LinkAsync(instance, tenant, stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    LogLinkFailed(_logger, instance, e.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }

        await timers.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await sweep.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>Claims the timers that are due and answers their nodes' waits.</summary>
    public async Task FireTimersOnceAsync(CancellationToken ct)
    {
        if (services.GetService<Infrastructure.Jobs.ILeaseStore>() is { } leases && !await leases.TryAcquireAsync(Lease, _holder, options.Value.TimerInterval * 5, ct))
        {
            return;
        }

        foreach (var (instance, tenant, node) in await NodeTimers.ClaimDueAsync(services, time.GetUtcNow(), ct))
        {
            await linker.LinkAsync(instance, tenant, ct, fired: node);
        }
    }

    private async Task RepeatAsync(TimeSpan interval, Func<CancellationToken, Task> pass, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval, time);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await pass(ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogPassFailed(_logger, e.GetType().Name);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The waits of the instance {Instance} were not looked at ({Error}); the sweep tries again.")]
    private static partial void LogLinkFailed(ILogger logger, string instance, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pass over the flows' waits failed ({Error}); it runs again.")]
    private static partial void LogPassFailed(ILogger logger, string error);
}

/// <summary>The timers of flows' nodes (T7.3; STU-DEP-1): Prism AI Workflow's <see cref="ITimerService"/> where the host registers one, which then
/// keeps them and writes no row of Studio's; otherwise Studio's <see cref="IRuntimeTimerStore"/> (<c>runtime_timers</c>).</summary>
public sealed class NodeTimers(IServiceProvider services) : INodeTimers
{
    /// <inheritdoc />
    public async ValueTask ScheduleAsync(RunActivationContext run, string nodeId, int step, DateTimeOffset due, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        var instance = run.InstanceId ?? throw new InvalidOperationException("A timer is scheduled for a workflow instance.");
        if (services.GetService<ITimerService>() is { } host)
        {
            await host.ScheduleAsync(instance, ExecutorKey(nodeId, step), due, cancellationToken);
            return;
        }

        await services.GetRequiredService<IRuntimeTimerStore>().ScheduleAsync(new RuntimeTimer(run.Workspace, instance, nodeId, step, due), cancellationToken);
    }

    /// <summary>The key of a node's timer in the host's timer service: <c>&lt;node&gt;#&lt;step&gt;</c>.</summary>
    public static string ExecutorKey(string nodeId, int step) => string.Create(CultureInfo.InvariantCulture, $"{nodeId}#{step}");

    /// <summary>Claims the timers that are due, from the host's timer service or Studio's store: the instance, its tenant and the node of each.</summary>
    public static async ValueTask<IReadOnlyList<(string Instance, string Tenant, string Node)>> ClaimDueAsync(IServiceProvider services, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<ITimerService>() is { } host)
        {
            var due = await host.ClaimDueAsync(now, 100, ct);
            var found = new List<(string, string, string)>();
            var instances = services.GetRequiredService<IInstanceStore>();
            foreach (var (instance, executor) in due)
            {
                WorkflowInstance? record;
                using (TenantScope.BeginSystem("prism-studio: runtime timers"))
                {
                    record = await instances.GetAsync(instance, ct);
                }

                if (record is not null)
                {
                    var hash = executor.LastIndexOf('#');
                    found.Add((instance, record.TenantId, hash > 0 ? executor[..hash] : executor));
                }
            }

            return found;
        }

        return services.GetService<IRuntimeTimerStore>() is { } store
            ? [.. (await store.ClaimDueAsync(now, 100, ct)).Select(t => (t.Instance, t.Workspace.Value, t.Node))]
            : [];
    }
}

/// <summary>Studio's timers in memory, for a host without PostgreSQL: they do not outlive the process.</summary>
public sealed class InMemoryRuntimeTimerStore : IRuntimeTimerStore
{
    private readonly ConcurrentDictionary<(string, string, string, int), (RuntimeTimer Timer, bool Fired)> _timers = new();

    /// <summary>The timers written, fired or not.</summary>
    public IReadOnlyCollection<RuntimeTimer> Timers => [.. _timers.Values.Select(t => t.Timer)];

    /// <inheritdoc />
    public ValueTask ScheduleAsync(RuntimeTimer timer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(timer);
        _timers.TryAdd((timer.Workspace.Value, timer.Instance, timer.Node, timer.Step), (timer, false));
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RuntimeTimer>> ClaimDueAsync(DateTimeOffset now, int max, CancellationToken ct)
    {
        var claimed = new List<RuntimeTimer>();
        foreach (var (key, (timer, fired)) in _timers.OrderBy(t => t.Value.Timer.Due))
        {
            if (claimed.Count >= max || fired || timer.Due > now)
            {
                continue;
            }

            if (_timers.TryUpdate(key, (timer, true), (timer, false)))
            {
                claimed.Add(timer);
            }
        }

        return ValueTask.FromResult<IReadOnlyList<RuntimeTimer>>(claimed);
    }
}

/// <summary>Starts a subflow's child as an instance of Prism AI Workflow (T7.3), with the key the node gives, so that a replayed step starts it once.</summary>
public sealed class SubflowLauncher(IInstanceLauncher launcher) : ISubflowLauncher
{
    /// <summary>The code of a subflow whose flow is not known.</summary>
    public const string UnknownCode = "subflow.unknown";

    /// <summary>The code of a subflow whose flow refused the input.</summary>
    public const string RefusedCode = "subflow.refused";

    /// <inheritdoc />
    public async ValueTask<string> StartAsync(RunActivationContext parent, ArtefactRef flow, JsonElement input, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(flow);
        var started = await launcher.StartAsync(flow.Name, flow.Version, new StartInstanceRequest { Context = input, CorrelationId = parent.Run.Value }, parent.Workspace.Value, key,
            cancellationToken);
        return started.Kind switch
        {
            StartResultKind.Accepted or StartResultKind.Duplicate when started.Instance is { } instance => instance.InstanceId,
            StartResultKind.UnknownWorkflow => throw new NodeFailedException(UnknownCode, $"The flow '{flow.Name}' version '{flow.Version}' is not known."),
            _ => throw new NodeFailedException(RefusedCode, $"The flow '{flow.Name}' did not start: {started.Kind}."),
        };
    }
}

/// <summary>Runs a node's children as instances of Prism AI Workflow (T7.3; L05, section 4.1), each with the key
/// <c>&lt;run&gt;/&lt;node&gt;/&lt;step&gt;/&lt;index&gt;</c>, so that a resumed parent re-attaches to the children it started; it waits for them while the
/// parent's step runs, which holds the parent's lease for as long. A sub-agent's delegation runs through it, and an iteration's items in a run that
/// is no workflow instance; in one that is, the items park the run (the Iteration's wait <c>children</c>).</summary>
public sealed class InstanceChildRunCoordinator(IInstanceLauncher launcher) : IChildRunCoordinator
{
    /// <summary>How long a child is waited for.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromHours(1);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChildRunResult>> RunAsync(RunActivationContext parent, string nodeId, IReadOnlyList<ChildRun> children, ChildRunOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(children);
        ArgumentNullException.ThrowIfNull(options);
        using var gate = new SemaphoreSlim(Math.Max(1, options.Concurrency));
        var results = await Task.WhenAll(children.Select(async (child, index) =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await RunOneAsync(parent, nodeId, child, index, options, cancellationToken);
            }
            finally
            {
                gate.Release();
            }
        }));
        if (options.FailurePolicy == ChildFailurePolicy.FailParent && results.FirstOrDefault(r => !r.Succeeded) is { } failed)
        {
            throw new ChildRunFailedException(failed);
        }

        return results;
    }

    /// <summary>A child's outputs as an iteration collects them: the outputs its body yielded, in a list.</summary>
    public static JsonElement Outputs(string? resultJson)
    {
        var result = resultJson is { } json ? JsonElement.Parse(json) : Prism.Studio.Plans.PlanJson.EmptyObject;
        return result.ValueKind == JsonValueKind.Array ? result : JsonSerializer.SerializeToElement(new[] { result });
    }

    private async Task<ChildRunResult> RunOneAsync(RunActivationContext parent, string nodeId, ChildRun child, int index, ChildRunOptions options, CancellationToken ct)
    {
        var key = NodeWaits.ChildKey(parent.Run, nodeId, options.Step, index);
        var started = await launcher.StartAsync(child.Workflow.Name, child.Workflow.Version, new StartInstanceRequest { Context = child.Input, CorrelationId = parent.Run.Value },
            parent.Workspace.Value, key, ct);
        if (started.Instance is not { } instance)
        {
            return new ChildRunResult(index, ChildRunStatus.Failed, default) { Error = $"The child did not start: {started.Kind}." };
        }

        var ended = await launcher.WaitForTerminalAsync(instance.InstanceId, Patience, ct);
        return ended?.Status switch
        {
            InstanceStatus.Completed => new ChildRunResult(index, ChildRunStatus.Completed, Outputs(ended.ResultJson)),
            InstanceStatus.Cancelled => new ChildRunResult(index, ChildRunStatus.Cancelled, default) { Error = ended.TerminalReason },
            null => new ChildRunResult(index, ChildRunStatus.Failed, default) { Error = $"The child did not end within {Patience}." },
            _ => new ChildRunResult(index, ChildRunStatus.Failed, default) { Error = ended.TerminalReason ?? ended.Status.ToString() },
        };
    }
}

/// <summary>Delivers events to the flows that wait for them (T7.3; the node <c>wait-event</c>).</summary>
public interface IFlowEvents
{
    /// <summary>Delivers an event of a topic to the flows of a workspace that wait for it; the number of waits it answered.</summary>
    ValueTask<int> PublishAsync(WorkspaceId workspace, string topic, string? correlationKey, JsonElement payload, CancellationToken cancellationToken);
}

/// <summary>Delivers events through the linker.</summary>
public sealed class FlowEvents(FlowWaitLinker linker) : IFlowEvents
{
    /// <inheritdoc />
    public ValueTask<int> PublishAsync(WorkspaceId workspace, string topic, string? correlationKey, JsonElement payload, CancellationToken cancellationToken) =>
        linker.DeliverAsync(workspace, topic, correlationKey, payload, cancellationToken);
}
