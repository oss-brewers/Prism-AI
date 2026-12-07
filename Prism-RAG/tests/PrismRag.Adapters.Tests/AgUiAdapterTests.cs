using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PrismRag.Adapters.AgUi;
using PrismRag.AI.Runs;
using PrismRag.Identity.Contracts;

namespace PrismRag.Adapters.Tests;

/// <summary>The AG-UI adapter: a run of a published agent as the protocol's event stream.</summary>
[Trait("Category", "Unit")]
public sealed class AgUiAdapterTests : IAsyncLifetime
{
    private AdapterHost _host = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static Uri Address => new($"http://localhost/api/v1/agents/{FakeCompletions.Agent}/ag-ui");

    public async ValueTask InitializeAsync()
    {
        _host = await AdapterHost.StartAsync(AdapterHost.Enabled(AgUiAdapterPlugin.PluginId), Cancellation);
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_run__streams_started__the_answers_message_start_content_and_end__then_finished()
    {
        var (status, events) = await RunAsync("What are the opening hours?");

        status.Should().Be(HttpStatusCode.OK);
        var types = events.Select(Type).ToList();
        types.First().Should().Be("RUN_STARTED");
        types.Last().Should().Be("RUN_FINISHED");
        types.Should().ContainInOrder("RUN_STARTED", "TEXT_MESSAGE_START", "TEXT_MESSAGE_CONTENT", "TEXT_MESSAGE_END", "RUN_FINISHED");
        string.Concat(events.Where(e => Type(e) == "TEXT_MESSAGE_CONTENT").Select(e => e.GetProperty("delta").GetString())).Should().Be("Hello from the agent.");
        events[0].GetProperty("threadId").GetString().Should().Be("thread-1");
        events[0].GetProperty("runId").GetString().Should().Be("run-1");
        _host.Completions.Started.Should().ContainSingle().Which.Query.Should().Be("What are the opening hours?");
        _host.Completions.Recorded.Should().ContainSingle();
    }

    [Fact]
    public async Task The_messages_of_a_run__share_one_message_id()
    {
        var (_, events) = await RunAsync("Hi");

        events.Where(e => Type(e).StartsWith("TEXT_MESSAGE", StringComparison.Ordinal)).Select(e => e.GetProperty("messageId").GetString()).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task A_run_that_fails__ends_with_an_error_and_no_finish()
    {
        _host.Completions.Script = run => [FakeCompletions.Event(run, 1, RunEventTypes.RunFailed, new { code = "run.failed", detail = "The model is not available." })];

        var (_, events) = await RunAsync("Hi");

        events.Select(Type).Should().Contain("RUN_ERROR").And.NotContain("RUN_FINISHED");
    }

    [Fact]
    public async Task An_agent_that_is_not_published__is_not_found()
    {
        using var response = await _host.Client.PostAsync(new Uri($"http://localhost/api/v1/agents/{FakeCompletions.Unpublished}/ag-ui"), Input("Hi"), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _host.Completions.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task A_caller_who_may_not_run_the_agent__is_refused()
    {
        _host.Decision = PermissionDecision.DenyNotFound;

        using var response = await _host.Client.PostAsync(Address, Input("Hi"), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _host.Completions.Started.Should().BeEmpty();
    }

    private async Task<(HttpStatusCode Status, List<JsonElement> Events)> RunAsync(string question)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Address) { Content = Input(question) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var response = await _host.Client.SendAsync(request, Cancellation);
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        var events = body.Split('\n')
            .Where(line => line.StartsWith("data:", StringComparison.Ordinal))
            .Select(line => JsonDocument.Parse(line["data:".Length..].Trim()).RootElement.Clone())
            .ToList();
        return (response.StatusCode, events);
    }

    private static StringContent Input(string question) => new(
        JsonSerializer.Serialize(new
        {
            threadId = "thread-1",
            runId = "run-1",
            state = new { },
            messages = new[] { new { id = "m1", role = "user", content = question } },
            tools = Array.Empty<object>(),
            context = Array.Empty<object>(),
            forwardedProps = new { },
        }),
        Encoding.UTF8,
        "application/json");

    private static string Type(JsonElement e) => e.GetProperty("type").GetString()!;
}
