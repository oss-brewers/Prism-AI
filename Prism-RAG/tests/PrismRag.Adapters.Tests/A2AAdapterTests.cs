using System.Net;
using A2A;
using PrismRag.Abstractions.Plugins;
using PrismRag.Adapters.A2A;
using PrismRag.AI.Runs;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Plugins;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Adapters.Tests;

/// <summary>
/// The Agent-to-Agent adapter (FR-API-021): an external agent discovers a published agent from its card and calls it,
/// each message a task that ends with the answer as its artifact; the messages of one context continue one session.
/// </summary>
[Trait("Category", "Unit")]
public sealed class A2AAdapterTests : IAsyncLifetime
{
    private AdapterHost _host = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static string Base => $"http://localhost/api/v1/agents/{FakeCompletions.Agent}/a2a";

    public async ValueTask InitializeAsync()
    {
        _host = await AdapterHost.StartAsync(AdapterHost.Enabled(A2AAdapterPlugin.PluginId), Cancellation);
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task The_agent_card__is_discovered_at_the_well_known_path__with_the_agents_name_address_and_bearer_scheme()
    {
        var card = await new A2ACardResolver(new Uri(Base), _host.Client, "a2a/.well-known/agent-card.json").GetAgentCardAsync(Cancellation);

        card.Name.Should().Be("Helpdesk");
        card.Description.Should().Be("Answers questions about the helpdesk.");
        card.SupportedInterfaces.Should().ContainSingle().Which.Url.Should().Be(Base);
        card.SupportedInterfaces[0].ProtocolBinding.Should().Be(ProtocolBindingNames.JsonRpc);
        card.Capabilities!.Streaming.Should().BeTrue();
        card.Provider!.Organization.Should().Be("Prism-RAG");
        card.Skills.Should().ContainSingle().Which.Id.Should().Be(FakeCompletions.Agent.ToString());
        card.SecuritySchemes!["bearer"].HttpAuthSecurityScheme!.Scheme.Should().Be("Bearer");
    }

    [Fact]
    public async Task A_message__is_a_task__that_completes_with_the_answer_as_its_artifact__and_is_read_back_by_its_id()
    {
        using var client = new A2AClient(new Uri(Base), _host.Client);

        var response = await client.SendMessageAsync(Request("What are the opening hours?"), Cancellation);
        var task = response.Task!;
        var read = await client.GetTaskAsync(new GetTaskRequest { Id = task.Id }, Cancellation);

        response.PayloadCase.Should().Be(SendMessageResponseCase.Task);
        task.Status.State.Should().Be(TaskState.Completed);
        task.Artifacts.Should().ContainSingle().Which.Parts.Should().ContainSingle().Which.Text.Should().Be("Hello from the agent.");
        read.Id.Should().Be(task.Id);
        read.Status.State.Should().Be(TaskState.Completed);
        _host.Completions.Started.Should().ContainSingle().Which.Query.Should().Be("What are the opening hours?");
        _host.Completions.Recorded.Should().ContainSingle();
    }

    [Fact]
    public async Task A_streamed_message__sends_the_answer_in_chunks__and_ends_completed()
    {
        using var client = new A2AClient(new Uri(Base), _host.Client);
        var events = new List<StreamResponse>();

        await foreach (var update in client.SendStreamingMessageAsync(Request("Hi"), Cancellation))
        {
            events.Add(update);
        }

        var chunks = events.Where(update => update.ArtifactUpdate is not null).SelectMany(update => update.ArtifactUpdate!.Artifact.Parts).Select(part => part.Text);
        string.Concat(chunks).Should().Be("Hello from the agent.");
        events.Where(update => update.StatusUpdate is not null).Select(update => update.StatusUpdate!.Status.State).Should().EndWith(TaskState.Completed);
    }

    [Fact]
    public async Task Messages_of_one_context__continue_the_callers_session()
    {
        using var client = new A2AClient(new Uri(Base), _host.Client);

        var first = (await client.SendMessageAsync(Request("First"), Cancellation)).Task!;
        await client.SendMessageAsync(Request("Second", first.ContextId), Cancellation);

        _host.Completions.Started.Should().HaveCount(2);
        _host.Completions.Started[0].Session.Should().BeNull();
        _host.Completions.Started[1].Session.Should().NotBeNull();
    }

    [Fact]
    public async Task A_run_that_fails__fails_the_task_with_its_reason()
    {
        _host.Completions.Script = run => [FakeCompletions.Event(run, 1, RunEventTypes.RunFailed, new { code = "run.failed", detail = "The model is not available." })];
        using var client = new A2AClient(new Uri(Base), _host.Client);

        var task = (await client.SendMessageAsync(Request("Hi"), Cancellation)).Task!;

        task.Status.State.Should().Be(TaskState.Failed);
        task.Status.Message!.Parts[0].Text.Should().Be("The model is not available.");
    }

    [Fact]
    public async Task A_run_that_waits_for_a_person__asks_for_input__naming_the_request_and_the_route_that_answers_it()
    {
        _host.Completions.Script = run =>
            [
                FakeCompletions.Event(run, 1, RunEventTypes.InputRequested, new { requestId = "req-1", data = new { nodeId = "ask", data = new { prompt = "Which order?" } } }),
                FakeCompletions.Event(run, 2, RunEventTypes.RunSuspended, new { }),
            ];
        using var client = new A2AClient(new Uri(Base), _host.Client);

        var task = (await client.SendMessageAsync(Request("Track my order"), Cancellation)).Task!;

        task.Status.State.Should().Be(TaskState.InputRequired);
        task.Status.Message!.Parts[0].Text.Should().Contain("Which order?").And.Contain("req-1").And.Contain($"/api/v1/agents/{FakeCompletions.Agent}/runs/");
    }

    [Fact]
    public async Task A_message_without_text__is_rejected()
    {
        using var client = new A2AClient(new Uri(Base), _host.Client);
        var request = new SendMessageRequest { Message = new Message { MessageId = "m1", Role = Role.User, Parts = [Part.FromData(System.Text.Json.JsonSerializer.SerializeToElement(new { a = 1 }))] } };

        var task = (await client.SendMessageAsync(request, Cancellation)).Task!;

        task.Status.State.Should().Be(TaskState.Rejected);
        _host.Completions.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task A_run_that_cannot_start__fails_the_task()
    {
        _host.Completions.StartFailure = Error.NotFound("agent.not_found", "No such agent.");
        using var client = new A2AClient(new Uri(Base), _host.Client);

        var task = (await client.SendMessageAsync(Request("Hi"), Cancellation)).Task!;

        task.Status.State.Should().Be(TaskState.Failed);
    }

    [Fact]
    public async Task An_agent_that_is_not_published__has_no_card_and_takes_no_message()
    {
        using var card = await _host.Client.GetAsync(new Uri($"http://localhost/api/v1/agents/{FakeCompletions.Unpublished}/a2a/.well-known/agent-card.json"), Cancellation);
        using var call = await _host.Client.PostAsync(new Uri($"http://localhost/api/v1/agents/{FakeCompletions.Unpublished}/a2a"), new StringContent("{}"), Cancellation);

        card.StatusCode.Should().Be(HttpStatusCode.NotFound);
        call.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_caller_who_may_not_run_the_agent__is_refused_before_anything_runs()
    {
        _host.Decision = PermissionDecision.DenyForbidden;
        using var client = new A2AClient(new Uri(Base), _host.Client);

        var call = () => client.SendMessageAsync(Request("Hi"), Cancellation);

        await call.Should().ThrowAsync<Exception>();
        _host.Completions.Started.Should().BeEmpty();
    }

    [Fact]
    public void The_plugin__is_a_protocol_adapter_in_preview__with_its_routes_registered()
    {
        var entry = _host.Registry.Plugins.Single(plugin => plugin.Manifest.Id == A2AAdapterPlugin.PluginId);

        entry.Manifest.Implements.Should().Equal(PortId.ProtocolAdapter);
        entry.Manifest.Stability.Should().Be(PluginStability.Preview);
        entry.Status.Should().Be(PluginStatus.Enabled);
    }

    [Fact]
    public async Task Settings_out_of_range__stop_the_host__naming_the_setting()
    {
        var settings = AdapterHost.Enabled(A2AAdapterPlugin.PluginId);
        settings["PrismRag:Plugins:Catalogue:adapters.a2a:CardMaxAgeSeconds"] = "-1";

        var start = () => AdapterHost.StartAsync(settings, Cancellation);

        (await start.Should().ThrowAsync<PluginLoadException>()).Which.Setting.Should().Be("PrismRag:Plugins:Catalogue:adapters.a2a:CardMaxAgeSeconds");
    }

    private static SendMessageRequest Request(string text, string? contextId = null) => new()
    {
        Message = new Message { MessageId = IdFactory.System.NewGuid().ToString("N"), ContextId = contextId, Role = Role.User, Parts = [Part.FromText(text)] },
    };
}
