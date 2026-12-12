using A2A;
using PrismRag.Adapters.A2A;
using PrismRag.AI.Runs;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Adapters.Tests;

/// <summary>
/// The Agent-to-Agent adapter's edges (FR-API-021): the card of an agent without a description, an answer with
/// reasoning that is not part of it, a run that ends without an answer, and a task that waits for a person cancelled by
/// the client.
/// </summary>
[Trait("Category", "Unit")]
public sealed class A2AAdapterEdgeTests : IAsyncLifetime
{
    private AdapterHost _host = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static string Base => $"http://localhost/api/v1/agents/{FakeCompletions.Agent}/a2a";

    public async ValueTask InitializeAsync()
    {
        _host = await AdapterHost.StartAsync(AdapterHost.Enabled(A2AAdapterPlugin.PluginId), Cancellation);
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static SendMessageRequest Request(string text) => new()
    {
        Message = new Message { MessageId = IdFactory.System.NewGuid().ToString("N"), Role = Role.User, Parts = [Part.FromText(text)] },
    };

    [Fact]
    public async Task The_card_of_an_agent_without_a_description__describes_it_by_its_name()
    {
        _host.Completions.Description = " ";

        var card = await new A2ACardResolver(new Uri(Base), _host.Client, "a2a/.well-known/agent-card.json").GetAgentCardAsync(Cancellation);

        card.Description.Should().Be("The published agent Helpdesk.");
    }

    [Fact]
    public void The_card_of_an_agent_without_a_name__names_it_by_its_id__with_the_providers_address()
    {
        var agent = new PublishedAgent(FakeCompletions.Agent, null, null, new FakeCompletions());

        var card = A2AEndpoints.Card(agent, Base, new A2AAdapterOptions { ProviderOrganization = "Example", ProviderUrl = new Uri("https://example.com/about") });
        var anonymous = A2AEndpoints.Card(agent, Base, new A2AAdapterOptions());

        card.Name.Should().Be(agent.Id);
        card.Skills.Should().ContainSingle().Which.Name.Should().Be(agent.Id);
        card.Description.Should().Be("The published agent .");
        card.Provider!.Organization.Should().Be("Example");
        card.Provider.Url.Should().Be("https://example.com/about");
        anonymous.Provider!.Url.Should().BeEmpty();
    }

    [Fact]
    public async Task Reasoning__is_left_out_of_the_answer__streamed_or_not()
    {
        _host.Completions.Script = run =>
            [
                FakeCompletions.Event(run, 1, RunEventTypes.RunStarted, new { }),
                FakeCompletions.Event(run, 2, RunEventTypes.ReasoningDelta, new { nodeId = "agent", text = "Thinking it over." }),
                FakeCompletions.Event(run, 3, RunEventTypes.ContentDelta, new { nodeId = "agent", text = "Nine to five." }),
                FakeCompletions.Event(run, 4, RunEventTypes.RunCompleted, new { }),
            ];
        using var client = new A2AClient(new Uri(Base), _host.Client);

        var task = (await client.SendMessageAsync(Request("When are you open?"), Cancellation)).Task!;
        var chunks = new List<string?>();
        await foreach (var update in client.SendStreamingMessageAsync(Request("When are you open?"), Cancellation))
        {
            chunks.AddRange(update.ArtifactUpdate?.Artifact.Parts.Select(part => part.Text) ?? []);
        }

        task.Status.State.Should().Be(TaskState.Completed);
        task.Artifacts.Should().ContainSingle().Which.Parts.Should().ContainSingle().Which.Text.Should().Be("Nine to five.");
        chunks.Should().Equal("Nine to five.");
    }

    [Fact]
    public async Task A_run_that_ends_without_an_answer__completes_its_task_without_an_artifact()
    {
        _host.Completions.Script = run => FakeCompletions.Answer(run);
        using var client = new A2AClient(new Uri(Base), _host.Client);

        var task = (await client.SendMessageAsync(Request("Anything?"), Cancellation)).Task!;

        task.Status.State.Should().Be(TaskState.Completed);
        (task.Artifacts ?? []).Should().BeEmpty();
    }

    [Fact]
    public async Task A_task_that_waits_for_a_person__is_cancelled_when_the_client_cancels_it()
    {
        _host.Completions.Script = run =>
            [
                FakeCompletions.Event(run, 1, RunEventTypes.InputRequested, new { requestId = "req-1", data = new { nodeId = "ask", data = new { prompt = "Which order?" } } }),
                FakeCompletions.Event(run, 2, RunEventTypes.RunSuspended, new { }),
            ];
        using var client = new A2AClient(new Uri(Base), _host.Client);
        var waiting = (await client.SendMessageAsync(Request("Track my order"), Cancellation)).Task!;

        var cancelled = await client.CancelTaskAsync(new CancelTaskRequest { Id = waiting.Id }, Cancellation);
        var read = await client.GetTaskAsync(new GetTaskRequest { Id = waiting.Id }, Cancellation);

        waiting.Status.State.Should().Be(TaskState.InputRequired);
        cancelled.Status.State.Should().Be(TaskState.Canceled);
        read.Status.State.Should().Be(TaskState.Canceled);
    }
}
