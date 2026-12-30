using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Agents.AI.Workflows;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Nodes;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using Xunit;

namespace Prism.Studio.Extensions.Testing;

/// <summary>What TCK-NODE needs of a node type under test: its factory, a configuration that is valid, and the services it runs with. A type whose
/// descriptor is not its factory's (Studio's own) names it through <see cref="Descriptor"/>.</summary>
public abstract class NodeTypeFixture
{
    /// <summary>The type's factory.</summary>
    public abstract IWorkflowNodeFactory Factory { get; }

    /// <summary>The type's descriptor: the factory's own, or the built-in one of its type.</summary>
    public virtual NodeDescriptor Descriptor =>
        (Factory as IDescribedNodeFactory)?.Descriptor ?? NodeCatalogue.From([BuiltInNodes.Instance]).Find(Factory.TypeId, CanvasKind.Flow)
        ?? throw new InvalidOperationException($"The node type '{Factory.TypeId}' has no descriptor: implement IDescribedNodeFactory.");

    /// <summary>A configuration its schema accepts, with which the node finishes.</summary>
    public abstract JsonElement ValidConfig { get; }

    /// <summary>The services the node needs, beyond the effects the kit records (<see cref="INodeModels"/>, <see cref="INodeHttp"/>,
    /// <see cref="INodeSandbox"/>, <see cref="IRunEffectLedger"/>), which the kit gives unless these give their own.</summary>
    public virtual IServiceProvider Services => EmptyServices.Instance;

    /// <summary>True when the node changes something outside its run: it must record the effect in the ledger before and after it.</summary>
    public virtual bool HasEffect => false;

    /// <summary>The run's query.</summary>
    public virtual string Query => "A question for the conformance kit.";

    /// <summary>No services.</summary>
    public sealed class EmptyServices : IServiceProvider
    {
        /// <summary>The one instance.</summary>
        public static EmptyServices Instance { get; } = new();

        /// <inheritdoc />
        public object? GetService(Type serviceType) => null;
    }
}

/// <summary>
/// TCK-NODE (T12.2; STU-EXT-1, STU-EXT-4): what every node type does, Studio's and an extension's alike. Its descriptor conforms to the catalogue's
/// rules and a flow that holds it with its valid configuration validates without an error; run in a flow, it writes only the outputs its descriptor
/// declares and takes a port it has; cancelled, its run ends within 2 seconds; an effect goes through the ledger, before and after, with the run's
/// idempotency key, and a node without one makes no call outside its run; and no event carries a secret, or more of a value than the summary rule
/// allows.
/// </summary>
/// <typeparam name="TFixture">The fixture of the type under test.</typeparam>
public abstract class NodeTypeConformanceTests<TFixture>(TFixture fixture)
    where TFixture : NodeTypeFixture
{
    private const string SecretKey = "conformanceSecret";

    /// <summary>The fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The descriptor conforms to the catalogues rules.</summary>
    [Fact]
    public void The_descriptor__conforms_to_the_catalogues_rules()
    {
        var descriptor = Fixture.Descriptor;

        Assert.Equal(Fixture.Factory.TypeId, descriptor.TypeId);
        Assert.Empty(NodeDescriptorRules.Check(descriptor));
        Assert.Contains(CanvasKind.Flow, descriptor.Kinds);
    }

    /// <summary>A flow that holds the node with its valid configuration validates without an error.</summary>
    [Fact]
    public void A_flow_that_holds_the_node_with_its_valid_configuration__validates_without_an_error()
    {
        var report = new CanvasValidator().Validate(JsonNode.Parse(Flow(Fixture.ValidConfig)), new ValidationContext
        {
            Nodes = Catalogue(),
            Capabilities = Fixture.Descriptor.Requires.ToHashSet(StringComparer.Ordinal),
        });

        var errors = report.Findings.Where(f => f.Severity == FindingSeverity.Error && f.NodeId == "node").Select(f => $"{f.Code} {f.Pointer}").ToList();
        Assert.True(errors.Count == 0, "The node's valid configuration has errors: " + string.Join("; ", errors));
    }

    /// <summary>Run in a flow it writes only the outputs its descriptor declares, and takes a port it has.</summary>
    [Fact]
    public async Task Run_in_a_flow__it_writes_only_the_outputs_its_descriptor_declares__and_takes_a_port_it_has()
    {
        var (events, _) = await RunAsync(Fixture.ValidConfig, Ct);

        var failures = events.OfType<NodeFailedEvent>().Where(f => !f.Handled).Select(f => $"{f.Code}: {f.Message}").ToList();
        Assert.True(failures.Count == 0, "The node failed: " + string.Join("; ", failures));
        var completed = events.OfType<NodeCompletedEvent>().LastOrDefault(e => e.NodeId == "node");
        Assert.True(completed is not null, "The node did not finish.");
        var descriptor = Fixture.Descriptor;
        var ports = Ports(descriptor, Fixture.ValidConfig);
        Assert.True(ports.Count == 0 || ports.Contains(completed!.Port), $"The node took the port '{completed!.Port}', which it does not have ({string.Join(", ", ports)}).");
        if (completed.Outputs is { Length: > 0 } outputs && outputs.Length < NodeSummaries.Limit && JsonElement.Parse(outputs) is { ValueKind: JsonValueKind.Object } written)
        {
            var declared = Values(descriptor, Fixture.ValidConfig);
            var undeclared = written.EnumerateObject().Select(p => p.Name).Where(name => !declared.Contains(name)).ToList();
            Assert.True(undeclared.Count == 0, $"The node writes outputs its descriptor does not declare: {string.Join(", ", undeclared)}.");
        }
    }

    /// <summary>Cancelled its run ends within 2 seconds.</summary>
    [Fact]
    public async Task Cancelled__its_run_ends_within_2_seconds()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var effects = new RecordingEffects { Hold = true };
        var running = RunAsync(Fixture.ValidConfig, cancellation.Token, effects);
        await Task.WhenAny(effects.Started, running, Task.Delay(TimeSpan.FromMilliseconds(200), Ct));
        var clock = Stopwatch.StartNew();
        await cancellation.CancelAsync();
        try
        {
            await running.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }
        catch (OperationCanceledException)
        {
            // A run that ends by its cancellation.
        }

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"The run ended {clock.Elapsed.TotalSeconds:0.0} seconds after it was cancelled.");
    }

    /// <summary>An effect goes through the ledger with the runs idempotency key, and a node without one makes no call outside its run.</summary>
    [Fact]
    public async Task An_effect__goes_through_the_ledger_with_the_runs_idempotency_key__and_a_node_without_one_makes_no_call_outside_its_run()
    {
        var effects = new RecordingEffects();

        var (_, run) = await RunAsync(Fixture.ValidConfig, Ct, effects);

        if (!Fixture.HasEffect)
        {
            Assert.True(effects.Calls.IsEmpty, "A node without an effect called outside its run: " + string.Join("; ", effects.Calls));
            Assert.True(effects.Begun.IsEmpty, "A node without an effect recorded one.");
            return;
        }

        var prefix = $"{run}/node/";
        Assert.True(effects.Begun.Any(k => k.StartsWith(prefix, StringComparison.Ordinal)), "The node's effect was not begun in the ledger with the run's key.");
        Assert.True(effects.Completed.Any(k => k.StartsWith(prefix, StringComparison.Ordinal)), "The node's effect was not recorded as done in the ledger.");
        Assert.All(effects.Calls, call => Assert.Contains(call, effects.Begun));
    }

    /// <summary>No event carries a secret, or more of a value than the summary rule allows.</summary>
    [Fact]
    public async Task No_event__carries_a_secret__or_more_of_a_value_than_the_summary_rule_allows()
    {
        var marker = "tck-" + Guid.NewGuid().ToString("N");

        var (events, _) = await RunAsync(Fixture.ValidConfig, Ct, secret: marker);

        foreach (var completed in events.OfType<NodeCompletedEvent>())
        {
            Assert.True((completed.Inputs?.Length ?? 0) <= NodeSummaries.Limit, "An event's summary of the inputs is longer than the summary rule allows.");
            Assert.True((completed.Outputs?.Length ?? 0) <= NodeSummaries.Limit, "An event's summary of the outputs is longer than the summary rule allows.");
        }

        var text = string.Join("\n", events.Select(Text));
        Assert.DoesNotContain(marker, text, StringComparison.Ordinal);
    }

    /// <summary>The catalogue the flow is drawn from: Studio's built-in types and the type under test.</summary>
    protected NodeCatalogue Catalogue() => BuiltInNodes.Instance.Describe().Any(d => d.TypeId == Fixture.Descriptor.TypeId && d.Kinds.Contains(CanvasKind.Flow))
        ? NodeCatalogue.From([BuiltInNodes.Instance])
        : NodeCatalogue.From([BuiltInNodes.Instance, new Single(Fixture.Descriptor)]);

    private string Flow(JsonElement config) => JsonSerializer.Serialize(new
    {
        schemaVersion = "2.0",
        kind = "flow",
        variables = new { conversation = Array.Empty<object>(), environment = new[] { new { key = SecretKey, secret = true } } },
        nodes = new object[]
        {
            new { id = "begin", type = "begin", config = new { mode = "conversational" } },
            new { id = "node", type = Fixture.Factory.TypeId, config },
        },
        edges = new object[] { new { from = "begin", to = "node" } },
    });

    private async Task<(List<WorkflowEvent> Events, RunId Run)> RunAsync(JsonElement config, CancellationToken ct, RecordingEffects? effects = null, string? secret = null)
    {
        effects ??= new RecordingEffects();
        var reading = CanvasReader.Read(Flow(config));
        Assert.True(reading.IsReadable, "The kit's flow does not read: " + reading.Problem?.Message);
        var workspace = new WorkspaceId("conformance");
        var run = new RunActivationContext(RunId.New(TimeProvider.System), workspace, secret is null
            ? EnvironmentVariables.Empty
            : new EnvironmentVariables(new Dictionary<string, string> { [SecretKey] = secret }, [SecretKey]));
        var factories = new NodeFactories([new BeginNodeFactory(), Fixture.Factory], [], Catalogue());
        var services = new KitServices(Fixture.Services, effects);
        var compiled = new FlowWiring(factories).Wire(reading.Document, "conformance", workspace, services, run);
        var events = new List<WorkflowEvent>();
        await using var running = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, new AgentRunInput { Query = Fixture.Query }.ToJson(), cancellationToken: ct);
        await foreach (var item in running.WatchStreamAsync(ct))
        {
            events.Add(item);
            if (item is RequestInfoEvent)
            {
                // A node that asks a person rests here: the kit does not answer.
                break;
            }
        }

        return (events, run.Run);
    }

    private static HashSet<string> Ports(NodeDescriptor descriptor, JsonElement config)
    {
        var ports = descriptor.Outputs.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        if (ports.Count > 0 || descriptor.ConfiguredOutputs is not null)
        {
            ports.Add("default");
            ports.Add("error");
        }

        foreach (var name in Configured(config, descriptor.ConfiguredOutputs))
        {
            ports.Add(name);
        }

        return ports;
    }

    private static HashSet<string> Values(NodeDescriptor descriptor, JsonElement config) =>
        [.. descriptor.OutputValues.Select(v => v.Name), .. Configured(config, descriptor.ConfiguredValues)];

    private static IEnumerable<string> Configured(JsonElement config, string? pointer)
    {
        if (pointer is null || config.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        var at = config;
        foreach (var token in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(token, out at))
            {
                yield break;
            }
        }

        if (at.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in at.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object && i.TryGetProperty("name", out _)))
            {
                yield return item.GetProperty("name").GetString()!;
            }
        }
    }

    private static string Text(WorkflowEvent item) => item switch
    {
        NodeCompletedEvent c => $"{c.Inputs}\n{c.Outputs}",
        NodeFailedEvent f => f.Message,
        AgentResponseUpdateEvent u => u.Update.Text,
        _ => item.Data?.ToString() ?? string.Empty,
    };

    private sealed class Single(NodeDescriptor descriptor) : INodeDescriptorSource
    {
        public IReadOnlyList<NodeDescriptor> Describe() => [descriptor];
    }
}

/// <summary>The kit's effects: each call outside the run recorded by its idempotency key, and the ledger's entries; with <see cref="Hold"/>, a call
/// waits until its run is cancelled, as a slow component would.</summary>
internal sealed class RecordingEffects : IRunEffectLedger, INodeModels, INodeHttp, INodeSandbox
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool Hold { get; init; }

    public Task Started => _started.Task;

    public ConcurrentQueue<string> Calls { get; } = new();

    public ConcurrentQueue<string> Begun { get; } = new();

    public ConcurrentQueue<string> Completed { get; } = new();

    public ValueTask<bool> BeginAsync(RunActivationContext run, string key, CancellationToken cancellationToken)
    {
        Begun.Enqueue(key);
        return ValueTask.FromResult(true);
    }

    public ValueTask CompleteAsync(RunActivationContext run, string key, CancellationToken cancellationToken)
    {
        Completed.Enqueue(key);
        return ValueTask.CompletedTask;
    }

    public async ValueTask<ModelAnswer> CompleteAsync(NodeCall call, ModelPrompt prompt, CancellationToken cancellationToken)
    {
        await CallAsync(call, cancellationToken);
        return new ModelAnswer("An answer of the conformance kit.", prompt.OutputSchema is null ? null : JsonElement.Parse("{}"), new NodeUsage(1, 1));
    }

    public async ValueTask<HttpAnswer> SendAsync(NodeCall call, HttpCall request, CancellationToken cancellationToken)
    {
        await CallAsync(call, cancellationToken);
        return new HttpAnswer(200, "{}", "application/json", new Dictionary<string, string>());
    }

    public async ValueTask<CodeAnswer> RunAsync(NodeCall call, CodeCall code, CancellationToken cancellationToken)
    {
        await CallAsync(call, cancellationToken);
        return new CodeAnswer(JsonElement.Parse("{}"), null);
    }

    private async Task CallAsync(NodeCall call, CancellationToken cancellationToken)
    {
        Calls.Enqueue(call.IdempotencyKey);
        _started.TrySetResult();
        if (Hold)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }
}

/// <summary>The services a node under test runs with: the fixture's, then the kit's effects.</summary>
internal sealed class KitServices(IServiceProvider inner, RecordingEffects effects) : IServiceProvider
{
    public object? GetService(Type serviceType) =>
        inner.GetService(serviceType) ?? (serviceType == typeof(IRunEffectLedger) || serviceType == typeof(INodeModels) || serviceType == typeof(INodeHttp)
                                          || serviceType == typeof(INodeSandbox) ? effects : null);
}
