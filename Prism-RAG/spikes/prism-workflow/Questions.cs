using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;

namespace PrismWorkflowSpike;

/// <summary>
/// The nine questions of design document 04, section 6.7, each answered by a test. A test that states a limit asserts
/// the limit as found, so that it passes while Prism Workflow is as it is and fails when Prism Workflow changes; REPORT.md says
/// which answers are limits. Re-run on 2026-12-12 against Flowline 1.1.0: the tests of the limits found on 1.0.0
/// (Q2b, Q4, Q5, Q6, Q8) now assert what 1.1.0 does instead.
/// </summary>
public sealed class Questions(ITestOutputHelper output)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static string Unique(string prefix) => $"{prefix}{Guid.NewGuid():N}"[..(prefix.Length + 12)];

    private static async Task<(SharedStores Stores, CanvasSource Source, Replica Replica)> OneAsync(bool background = false, Microsoft.Extensions.AI.IChatClient? chat = null)
    {
        var stores = new SharedStores();
        var source = new CanvasSource(chat);
        return (stores, source, await Replica.StartAsync(stores, "replica-a", source, background));
    }

    [Fact]
    public async Task Q1_One_copy_of_the_framework__beside_the_platform()
    {
        var (_, _, replica) = await OneAsync();
        await using var held = replica;

        // Touch a type of each, so that both are loaded: Prism Workflow's runtime and the platform's agent contracts.
        GC.KeepAlive(typeof(Prism.Workflows.Core.WorkflowRunner));
        GC.KeepAlive(typeof(PrismRag.Abstractions.Agents.HostEventMapping));
        var copies = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => assembly.GetName().Name is "Microsoft.Agents.AI.Workflows" or "Microsoft.Agents.AI" or "Microsoft.Extensions.AI.Abstractions")
            .Select(assembly => $"{assembly.GetName().Name} {assembly.GetName().Version} {assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}")
            .ToList();
        var pinned = typeof(Questions).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "AgentFrameworkVersion").Value!;

        foreach (var copy in copies)
        {
            output.WriteLine(copy);
        }

        copies.Where(copy => copy.StartsWith("Microsoft.Agents.AI.Workflows ", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().Contain(pinned, "Prism Workflow is built for the pinned framework");
        copies.GroupBy(copy => copy.Split(' ')[0]).Should().OnlyContain(group => group.Count() == 1, "no assembly of the framework is loaded twice");
    }

    [Fact]
    public async Task Q2_A_workflow_first_named_after_the_host_started__runs__and_another_replica_resolves_it_too()
    {
        var stores = new SharedStores();
        var source = new CanvasSource();
        await using var a = await Replica.StartAsync(stores, "replica-a", source);
        await using var b = await Replica.StartAsync(stores, "replica-b", source);
        var name = Unique("canvas-");

        var started = await a.StartAsync(name, new CanvasInput("short"));
        var done = await a.DriveAsync(started.Instance!.InstanceId);
        var again = await b.StartAsync(name, new CanvasInput("a longer text"));
        var other = await b.DriveAsync(again.Instance!.InstanceId);

        started.Kind.Should().Be(StartResultKind.Accepted);
        done.Status.Should().Be(InstanceStatus.Completed, done.TerminalReason);
        done.ResultJson.Should().Contain("left:short:short and right:short:short");
        other.ResultJson.Should().Contain("left:long:a longer text");
        source.Lookups.Select(lookup => lookup.Name).Should().AllBe(name);
        source.Lookups.Should().HaveCountGreaterThanOrEqualTo(2, "each replica asks the source once and keeps the answer");
        (await a.StartAsync("nothing-like-it", new CanvasInput("x"))).Kind.Should().Be(StartResultKind.UnknownWorkflow);
    }

    [Fact]
    public async Task Q2b_An_instance_let_go_on_after_an_approval__resumes_from_its_checkpoint__and_the_node_before_the_gate_runs_once()
    {
        var (stores, _, replica) = await OneAsync();
        await using var held = replica;
        var text = Unique("memo-");
        var started = await replica.StartAsync(Unique("prepared-"), new CanvasInput(text));
        await replica.DriveAsync(started.Instance!.InstanceId);
        var approval = (await stores.Approvals.ListForInstanceAsync(started.Instance.InstanceId, Cancellation)).Single();
        await replica.Provider.GetRequiredService<IApprovalService>().ApplyDecisionAsync(approval.ApprovalId, new ApprovalDecisionInput { Decision = ApprovalOutcomeKind.Approve }, null, Cancellation);

        var done = await replica.DriveAsync(started.Instance.InstanceId);
        var prepared = PreparedGateWorkflow.Prepared.Count(item => item == text);
        output.WriteLine($"the node before the gate ran {prepared} times; latest checkpoint: {done.LatestCheckpointId ?? "none"}");

        done.Status.Should().Be(InstanceStatus.Completed, done.TerminalReason);
        done.LatestCheckpointId.Should().NotBeNullOrEmpty("1.1.0 records each committed checkpoint on the instance");
        prepared.Should().Be(1, "the re-claim resumes from the checkpoint before the gate, not from the input");
    }

    [Fact]
    public async Task Q3_The_custom_events_of_raw_framework_executors__are_stored_in_order__and_a_gate_can_be_placed_on_one()
    {
        var (stores, _, replica) = await OneAsync();
        await using var _ = replica;
        var started = await replica.StartAsync(Unique("canvas-"), new CanvasInput("short"));
        await replica.DriveAsync(started.Instance!.InstanceId);

        var events = await replica.EventsAsync(started.Instance.InstanceId);
        var touched = events.Where(envelope => envelope.EventType == "custom.node-touched").ToList();
        foreach (var envelope in events)
        {
            output.WriteLine($"{envelope.Sequence} {envelope.EventType} {envelope.ExecutorId} {envelope.PayloadJson}");
        }

        touched.Select(envelope => envelope.ExecutorId).Should().StartWith(["start", "start"]);
        touched.Take(2).Select(envelope => JsonDocument.Parse(envelope.PayloadJson).RootElement.GetProperty("data").GetProperty("step").GetInt32()).Should().Equal(1, 2);
        events.Select(envelope => envelope.Sequence).Should().Equal(Enumerable.Range(1, events.Count).Select(index => (long)index), "the stored sequence has no gap");
        touched.Should().HaveCount(5, "start twice, the chosen branch, and both fanned-out nodes once each");

        // A gate on a raw executor: the run waits for an approval and the executor has not run.
        var gated = await replica.StartAsync(Unique("gated-"), new CanvasInput("the letter"));
        var waiting = await replica.DriveAsync(gated.Instance!.InstanceId);
        var approval = (await stores.Approvals.ListForInstanceAsync(gated.Instance.InstanceId, Cancellation)).Single();
        var ranBefore = GatedWorkflow.Ran.Contains("the letter");
        await replica.Provider.GetRequiredService<IApprovalService>().ApplyDecisionAsync(approval.ApprovalId, new ApprovalDecisionInput { Decision = ApprovalOutcomeKind.Approve }, null, Cancellation);
        var finished = await replica.DriveAsync(gated.Instance.InstanceId);

        waiting.Status.Should().Be(InstanceStatus.AwaitingApproval);
        ranBefore.Should().BeFalse("a gate stops the executor before it runs");
        finished.Status.Should().Be(InstanceStatus.Completed, finished.TerminalReason);
        GatedWorkflow.Ran.Should().Contain("the letter");
    }

    [Fact]
    public async Task Q4_The_updates_of_an_agent_the_canvas_runs_itself__arrive_as_events_in_order__streamed_and_stored_with_sequences()
    {
        var (_, _, replica) = await OneAsync(chat: new ScriptedChatClient("Par", "is ", "is ", "the ", "capital."));
        await using var _ = replica;
        var started = await replica.StartAsync(Unique("agent-"), new CanvasInput("What is the capital of France?"));
        var id = started.Instance!.InstanceId;
        var bus = replica.Provider.GetRequiredService<INotificationBus>();
        var updates = new List<string>();
        var seen = new List<string>();
        using var stop = new CancellationTokenSource();
        var listening = Task.Run(async () =>
        {
            try
            {
                await foreach (var envelope in bus.SubscribeAsync(id, stop.Token))
                {
                    seen.Add(envelope.EventType);
                    if (envelope.EventType == WorkflowEventTypes.AgentUpdate)
                    {
                        updates.Add(JsonDocument.Parse(envelope.PayloadJson).RootElement.GetProperty("text").GetString() ?? string.Empty);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // The test stops listening once the run has rested.
            }
        }, CancellationToken.None);
        await Task.Delay(100, Cancellation);

        var done = await replica.DriveAsync(id);
        await Task.Delay(300, Cancellation);
        await stop.CancelAsync();
        await listening.WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
        output.WriteLine($"on the bus: {string.Join(", ", seen)}");

        done.Status.Should().Be(InstanceStatus.Completed, done.TerminalReason);
        updates.Should().Equal(["Par", "is ", "is ", "the ", "capital."], "every update arrives, token by token, in order");
        var stored = await replica.EventsAsync(id);
        var kept = stored.Where(envelope => envelope.EventType == WorkflowEventTypes.AgentUpdate).ToList();
        kept.Select(envelope => JsonDocument.Parse(envelope.PayloadJson).RootElement.GetProperty("text").GetString()).Should().Equal(updates,
            "a workflow that sets LogAgentUpdates stores every update, so a late observer replays them");
        kept.Should().OnlyContain(envelope => envelope.Sequence > 0 && JsonDocument.Parse(envelope.PayloadJson).RootElement.GetProperty("contents").GetArrayLength() > 0,
            "a stored update has a sequence and its typed contents");
        stored.Select(envelope => envelope.Sequence).Should().Equal(Enumerable.Range(1, stored.Count).Select(index => (long)index));
        stored.Should().ContainSingle(envelope => envelope.EventType == WorkflowEventTypes.AgentResponse);
    }

    [Fact]
    public async Task Q5_A_request_port_suspends_the_instance_with_no_lease__and_an_answer_on_another_replica_resumes_it()
    {
        var stores = new SharedStores();
        var source = new CanvasSource();
        await using var a = await Replica.StartAsync(stores, "replica-a", source);
        await using var b = await Replica.StartAsync(stores, "replica-b", source);
        var topic = Unique("budget-");
        var started = await a.StartAsync(Unique("ask-"), new CanvasInput(topic));
        var id = started.Instance!.InstanceId;

        var waiting = await a.DriveAsync(id);
        var request = (await stores.Requests.ListForInstanceAsync(id, Cancellation)).Single();
        var control = b.Provider.GetRequiredService<IInstanceControl>();
        var answered = await control.RespondAsync(id, request.RequestId, JsonSerializer.SerializeToElement("the marketing one"), null, Cancellation);
        var second = await a.Provider.GetRequiredService<IInstanceControl>().RespondAsync(id, request.RequestId, JsonSerializer.SerializeToElement("another"), null, Cancellation);
        var done = await b.DriveAsync(id);
        var late = await control.RespondAsync(id, request.RequestId, JsonSerializer.SerializeToElement("too late"), null, Cancellation);
        var events = await b.EventsAsync(id);
        output.WriteLine(string.Join(", ", events.Select(envelope => $"{envelope.Sequence} {envelope.EventType}")));

        waiting.Status.Should().Be(InstanceStatus.AwaitingInput);
        waiting.LeaseOwner.Should().BeNull("no replica holds a suspended instance");
        events.Single(envelope => envelope.EventType == WorkflowEventTypes.RequestPending).PayloadJson.Should().Contain(request.RequestId).And.Contain(topic);
        answered.Kind.Should().Be(ControlResultKind.Accepted);
        done.Status.Should().Be(InstanceStatus.Completed, done.TerminalReason);
        done.ResultJson.Should().Contain("the marketing one");
        AskWorkflow.Asked.Count(text => text == topic).Should().Be(1, "the node before the port does not run again");
        second.Kind.Should().Be(ControlResultKind.AlreadyAnswered, "a second answer, from either replica, changes nothing");
        late.Kind.Should().Be(ControlResultKind.AlreadyTerminal, "nor does one after the run has completed");
        events.Select(envelope => envelope.Sequence).Should().Equal(Enumerable.Range(1, events.Count).Select(index => (long)index),
            "the answer written on the second replica takes the next sequence");
    }

    [Fact]
    public async Task Q6_The_first_event_after_an_interactive_start__with_the_background_dispatcher_and_with_a_claim_on_start()
    {
        var stores = new SharedStores();
        var source = new CanvasSource();
        await using var polling = await Replica.StartAsync(stores, "replica-bg", source, background: true);
        var background = await MeasureAsync(polling, claimLocally: false);

        var local = new SharedStores();
        await using var direct = await Replica.StartAsync(local, "replica-direct", new CanvasSource());
        var claimed = await MeasureAsync(direct, claimLocally: true);

        output.WriteLine($"background dispatcher: median {Median(background):F0} ms, min {background.Min():F0}, max {background.Max():F0}, all {string.Join(" ", background.Select(value => value.ToString("F0")))}");
        output.WriteLine($"claim on start: median {Median(claimed):F0} ms, min {claimed.Min():F0}, max {claimed.Max():F0}, all {string.Join(" ", claimed.Select(value => value.ToString("F0")))}");
        Median(claimed).Should().BeLessThanOrEqualTo(150, "a start with ClaimImmediately meets the target");
        Median(background).Should().BeGreaterThan(150, "the limit as found: the dispatcher, idle, claims every 0.5 to 1.5 s");
    }

    private static async Task<List<double>> MeasureAsync(Replica replica, bool claimLocally)
    {
        var name = Unique("canvas-");
        var bus = replica.Provider.GetRequiredService<INotificationBus>();
        var store = replica.Provider.GetRequiredService<IEventStore>();
        var times = new List<double>();

        // One warm-up start, so that the workflow is resolved and the framework is jitted.
        var warm = await replica.StartAsync(name, new CanvasInput("warm"), claim: claimLocally);
        await replica.Launcher.WaitForTerminalAsync(warm.Instance!.InstanceId, TimeSpan.FromSeconds(30), CancellationToken.None);

        for (var round = 0; round < 20; round++)
        {
            // An idle dispatcher, as a quiet deployment's is.
            await Task.Delay(claimLocally ? 10 : 1600);
            var watch = Stopwatch.StartNew();
            var started = await replica.StartAsync(name, new CanvasInput($"round {round}"), claim: claimLocally);
            var id = started.Instance!.InstanceId;

            while ((await store.QueryAsync(new EventQuery(id, Limit: 1), CancellationToken.None)).Items.Count == 0)
            {
                await Task.Delay(1);
            }

            times.Add(watch.Elapsed.TotalMilliseconds);
            await replica.Launcher.WaitForTerminalAsync(id, TimeSpan.FromSeconds(30), CancellationToken.None);
        }

        _ = bus;
        return times;
    }

    private static double Median(List<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[(sorted.Count / 2) - 1] + sorted[sorted.Count / 2]) / 2;
    }

    [Fact]
    public async Task Q7_A_start_repeated_with_the_same_key__returns_the_first_instance__also_on_another_replica()
    {
        var stores = new SharedStores();
        var source = new CanvasSource();
        await using var a = await Replica.StartAsync(stores, "replica-a", source);
        await using var b = await Replica.StartAsync(stores, "replica-b", source);
        var name = Unique("canvas-");

        var first = await a.StartAsync(name, new CanvasInput("child"), key: "run_child_1");
        var second = await a.StartAsync(name, new CanvasInput("child"), key: "run_child_1");
        var elsewhere = await b.StartAsync(name, new CanvasInput("child"), key: "run_child_1");
        var otherTenant = await b.StartAsync(name, new CanvasInput("child"), tenant: "ws_2", key: "run_child_1");

        second.Kind.Should().Be(StartResultKind.Duplicate);
        second.Instance!.InstanceId.Should().Be(first.Instance!.InstanceId);
        elsewhere.Instance!.InstanceId.Should().Be(first.Instance.InstanceId, "the key is in the shared instance store");
        otherTenant.Kind.Should().Be(StartResultKind.Accepted, "the key is a tenant's");
    }

    [Fact]
    public async Task Q8_The_runtime_without_its_interface__listens_on_nothing__and_its_background_services_are_chosen_one_by_one()
    {
        var (_, _, quiet) = await OneAsync();
        await using var _ = quiet;
        var (_, _, busy) = await OneAsync(background: true);
        await using var __ = busy;
        await using var runsOnly = await Replica.StartAsync(new SharedStores(), "replica-runs", new CanvasSource(), select: selection =>
        {
            selection.None();
            selection.Dispatcher = true;
        });
        await using var sweepsOnly = await Replica.StartAsync(new SharedStores(), "replica-sweeps", new CanvasSource(), select: selection => selection.Dispatcher = false);

        var quietHosted = quiet.Provider.GetServices<IHostedService>().Select(service => service.GetType().Name).ToList();
        var busyHosted = busy.Provider.GetServices<IHostedService>().Select(service => service.GetType().Name).ToList();
        output.WriteLine($"with AddBackgroundServices: {string.Join(", ", busyHosted)}");

        quiet.Provider.GetService<Microsoft.AspNetCore.Hosting.Server.IServer>().Should().BeNull("no web host, nothing listens");
        quietHosted.Should().BeEmpty("without AddBackgroundServices nothing runs in the background");
        busyHosted.Should().Contain(["DispatcherService"]).And.HaveCountGreaterThan(3, "with no selection every service runs, as before");
        runsOnly.Provider.GetServices<IHostedService>().Select(service => service.GetType().Name).Should().BeEquivalentTo(["DispatcherService", "DrainService"],
            "a host with the runs role runs the dispatcher and its drain, and no sweeper");
        sweepsOnly.Provider.GetServices<IHostedService>().Select(service => service.GetType().Name).Should().NotContain("DispatcherService")
            .And.Contain("ExpirySweeperService");
    }

    [Fact]
    public void Q9_The_package_restores_from_a_feed__and_it_and_its_dependencies_carry_permitted_licences()
    {
        var location = typeof(Prism.Workflows.Core.WorkflowRunner).Assembly.Location;
        var nuspec = Nuspec("ossbrewers.prism.workflows");
        var metadata = nuspec.Descendants().First(element => element.Name.LocalName == "metadata");
        var licence = metadata.Elements().First(element => element.Name.LocalName == "license").Value;
        var dependencies = metadata.Descendants().Where(element => element.Name.LocalName == "dependency").Select(element => element.Attribute("id")!.Value).ToList();
        var permitted = File.ReadAllLines(Path.Combine(Root(), "Prism-RAG", "build", "permitted-licences.txt"))
            .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var licences = dependencies.ToDictionary(dependency => dependency, LicenceOf);
        output.WriteLine($"loaded from {location}");
        output.WriteLine($"{metadata.Elements().First(element => element.Name.LocalName == "id").Value} {metadata.Elements().First(element => element.Name.LocalName == "version").Value}: {licence}; {string.Join(", ", licences.Select(pair => $"{pair.Key} {pair.Value}"))}");

        using var assets = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "Prism-RAG", "spikes", "prism-workflow", "obj", "project.assets.json")));
        var prismWorkflow = assets.RootElement.GetProperty("libraries").EnumerateObject().Where(library => library.Name.StartsWith("OssBrewers.Prism.Workflows/", StringComparison.OrdinalIgnoreCase)).ToList();
        output.WriteLine($"informational version {typeof(Prism.Workflows.Core.WorkflowRunner).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}");

        prismWorkflow.Should().ContainSingle().Which.Value.GetProperty("type").GetString().Should().Be("package", "Prism Workflow is restored from the package, not built from a clone");
        prismWorkflow[0].Name.Should().Be("OssBrewers.Prism.Workflows/1.1.0");
        permitted.Should().Contain(licence);
        licences.Values.Should().OnlyContain(value => permitted.Contains(value), "every dependency's licence is on the permitted list");
    }

    // The nuspec of a package in the local package folder, which restore filled from the solution's feeds (nuget.org only).
    private static XDocument Nuspec(string package)
    {
        var folder = Path.Combine(Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages"), package.ToLowerInvariant());
        return XDocument.Load(Directory.GetFiles(folder, "*.nuspec", SearchOption.AllDirectories).OrderDescending().First());
    }

    // The licence expression of a package, from its nuspec.
    private static string LicenceOf(string package) =>
        Nuspec(package).Descendants().FirstOrDefault(element => element.Name.LocalName == "license")?.Value ?? "unknown";
    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "Prism-RAG", "spikes")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
