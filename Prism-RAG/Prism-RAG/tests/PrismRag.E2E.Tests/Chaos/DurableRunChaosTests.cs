using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Runs;
using PrismRag.AI.Runs.InProcess;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Tools.Http;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.E2E.Tests.Chaos;

/// <summary>
/// A model call held until it is released, or until the process making it dies: a slow answer a host is killed during.
/// </summary>
internal sealed class HeldChat(string text) : IChatClient
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when a node has called the model.</summary>
    public Task Entered => _entered.Task;

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        _entered.TrySetResult();
        await _released.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        _entered.TrySetResult();
        await _released.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        yield return new ChatResponseUpdate(ChatRole.Assistant, text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>
/// A web service whose calls have an effect that must not happen twice, such as filing a ticket: it counts the calls
/// it is sent.
/// </summary>
internal sealed class EffectService : IAsyncDisposable
{
    private int _calls;

    private EffectService(WebApplication app, Uri address)
    {
        App = app;
        Address = address;
    }

    public WebApplication App { get; }

    public Uri Address { get; }

    public int Calls => Volatile.Read(ref _calls);

    public static async Task<EffectService> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        EffectService? service = null;
        app.MapPost("/effects", () =>
        {
            Interlocked.Increment(ref service!._calls);
            return Results.Json(new { filed = true });
        });
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        service = new EffectService(app, new Uri(app.Urls.First()));
        return service;
    }

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync().ConfigureAwait(false);
        await App.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// One deployment of the API host and workers on one database, with the built-in workflow host: replicas start and are
/// killed while runs go on. Leases are short, so that a run a dead replica held is taken over within seconds.
/// </summary>
internal sealed class ChaosDeployment : IAsyncDisposable
{
    private const string Email = "chaos@example.com";

    private static readonly TimeSpan _lease = TimeSpan.FromSeconds(2);

    private readonly PostgresFixture _server;
    private readonly List<ApiTestHost> _hosts = [];
    private string? _database;

    private ChaosDeployment(PostgresFixture server, EffectService effects)
    {
        _server = server;
        Effects = effects;
    }

    /// <summary>The models' answers, shared by every replica: whichever replica calls next is given the next answer.</summary>
    public ScriptedCompletions Script { get; } = new();

    public EffectService Effects { get; }

    public static async Task<ChaosDeployment> StartAsync(PostgresFixture server, CancellationToken cancellationToken)
    {
        var deployment = new ChaosDeployment(server, await EffectService.StartAsync(cancellationToken).ConfigureAwait(false));
        deployment.Script.Features.Add("agent");
        return deployment;
    }

    /// <summary>Starts a replica: the API host alone, or, with <paramref name="roles"/>, one that runs runs as well.</summary>
    public async Task<ApiTestHost> StartHostAsync(string name, string? roles, CancellationToken cancellationToken)
    {
        var settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
        {
            ["PrismRag:Plugins:Load:Enabled:6"] = NodesPlugin.PluginId,
            ["PrismRag:Plugins:Load:Enabled:7"] = HttpToolsPlugin.PluginId,
            ["PrismRag:Plugins:Load:Enabled:8"] = InProcessWorkflowHostPlugin.PluginId,
            ["PrismRag:Plugins:WorkflowHost:Provider"] = InProcessWorkflowHostPlugin.ProviderKey,
            ["PrismRag:Plugins:WorkflowHost:Options:Replica"] = name,
            ["PrismRag:Plugins:WorkflowHost:Options:LeaseDuration"] = _lease.ToString("c", CultureInfo.InvariantCulture),
            ["PrismRag:Plugins:WorkflowHost:Options:PollInterval"] = TimeSpan.FromMilliseconds(200).ToString("c", CultureInfo.InvariantCulture),
            ["PrismRag:Http:Outbound:AllowedHosts:0"] = "127.0.0.1",
            ["PrismRag:Host:Roles"] = roles,
        };
        var host = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                Database = _database,
                Settings = settings,
                Plugins = [.. ScriptedCompletions.Plugins, typeof(NodesPlugin).Assembly, typeof(HttpToolsPlugin).Assembly, typeof(InProcessWorkflowHostPlugin).Assembly],
                Configure = Script.Configure,
            },
            cancellationToken).ConfigureAwait(false);
        if (_database is null)
        {
            _database = host.Database;
            await SetUpAsync(host, cancellationToken).ConfigureAwait(false);
        }

        _hosts.Add(host);
        return host;
    }

    /// <summary>The workflow host's rows of the runs, for a failure to show.</summary>
    public async Task<string> RunRowsAsync()
    {
        await using var connection = new Npgsql.NpgsqlConnection(_database);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = new Npgsql.NpgsqlCommand("SELECT id, status, host_state, lease_owner, lease_until, now() FROM runs", connection);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        var rows = new StringBuilder();
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            for (var column = 0; column < reader.FieldCount; column++)
            {
                rows.Append(await reader.IsDBNullAsync(column).ConfigureAwait(false) ? "null" : Convert.ToString(reader.GetValue(column), CultureInfo.InvariantCulture)).Append(' ');
            }

            rows.AppendLine();
        }

        return rows.ToString();
    }

    /// <summary>A session of the owner on a replica.</summary>
    public static async Task<PrismRagClient> SignInAsync(ApiTestHost host, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        var session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, MaxRetries = 0, Transport = host.CreateHandler() });
        await session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellationToken).ConfigureAwait(false);
        return session;
    }

    /// <summary>
    /// Kills a replica as a dying process: its executions stop where they are, it renews no lease and releases none, and
    /// its requests end. Then the host is stopped.
    /// </summary>
    public async Task KillAsync(ApiTestHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var workflows = (InProcessWorkflowHost)host.App.Services.GetRequiredService<IWorkflowHost>();
        workflows.Kill();
        await workflows.IdleAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
        await StopAsync(host).ConfigureAwait(false);
    }

    /// <summary>Stops a replica as an operator would.</summary>
    public async Task StopAsync(ApiTestHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (_hosts.Remove(host))
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts.ToList())
        {
            await StopAsync(host).ConfigureAwait(false);
        }

        await Effects.DisposeAsync().ConfigureAwait(false);
    }

    private static async Task SetUpAsync(ApiTestHost host, CancellationToken cancellationToken)
    {
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, MaxRetries = 0, Transport = host.CreateHandler() }))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        using var session = await SignInAsync(host, cancellationToken).ConfigureAwait(false);
        (await session.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, cancellationToken).ConfigureAwait(false)).EnsureSuccessStatusCode();
        (await session.Http.PutAsJsonAsync(new Uri("api/v1/default-models/chat", UriKind.Relative), new { model = $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}" }, cancellationToken).ConfigureAwait(false)).EnsureSuccessStatusCode();
    }
}

/// <summary>One event of a run's stream.</summary>
internal sealed record ChaosEvent(long Id, string Type, string Data);

/// <summary>
/// Durable runs when hosts die (WP-6.17; design 04 §6.6, design 10 §2, chaos tier): the API host killed during a
/// streamed run, a worker killed during a detached run, and every host restarted while runs wait for a person. No run is
/// lost, and the effect of a node that finished before the loss does not happen twice. They run on the built-in workflow
/// host, the one this release ships; the Prism Workflow host joins them with WP-6.18.
/// </summary>
[Trait("Category", "Chaos")]
public sealed class DurableRunChaosTests : IAsyncLifetime
{
    private const string Answer = "Your ticket is filed.";

    private readonly PostgresFixture _server = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => _server.InitializeAsync();

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task The_API_host_killed_during_a_streamed_run__the_observer_reconnects__and_the_run_completes_on_a_worker()
    {
        await using var deployment = await ChaosDeployment.StartAsync(_server, Cancellation);
        var api = await deployment.StartHostAsync("api", null, Cancellation);
        var worker = await deployment.StartHostAsync("worker", "runs", Cancellation);
        using var onApi = await ChaosDeployment.SignInAsync(api, Cancellation);
        using var onWorker = await ChaosDeployment.SignInAsync(worker, Cancellation);
        var agent = await AgentAsync(onApi, Canvas("conversational", deployment.Effects.Address), publish: false);
        var held = new HeldChat("never given");
        deployment.Script.Chats.Enqueue(held);
        deployment.Script.Answer(Answer);

        var seen = new List<ChaosEvent>();
        string run;
        using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/agents/{agent}/runs", UriKind.Relative)) { Content = JsonContent.Create(new { query = "My printer is on fire.", mode = "test" }) })
        using (var response = await onApi.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Cancellation))
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            run = response.Headers.GetValues("X-Run-Id").Single();
            // The observer reads until the model is called; what it has seen by then is where it reconnects from.
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            var observer = Task.Run(
                async () =>
                {
                    await foreach (var found in ReadAsync(response, reading.Token))
                    {
                        lock (seen)
                        {
                            seen.Add(found);
                        }
                    }
                },
                reading.Token);
            await held.Entered.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
            await reading.CancelAsync();
            await observer.ContinueWith(_ => { }, TaskScheduler.Default);
        }

        await deployment.KillAsync(api);
        var resumed = await EventsAsync(onWorker, agent, run, seen.Count == 0 ? null : seen[^1].Id);

        resumed.Select(found => found.Type).Should().Contain(RunEventTypes.RunResumed).And.EndWith(RunEventTypes.RunCompleted);
        resumed.Should().AllSatisfy(found => found.Id.Should().BeGreaterThan(seen.Count == 0 ? 0 : seen[^1].Id), "the observer receives only the events after the last it saw");
        var ended = await EndedAsync(onWorker, agent, run);
        ended.GetProperty("status").GetString().Should().Be("succeeded", ended.ToString());
        ended.GetProperty("content").GetString().Should().EndWith(Answer);
        deployment.Effects.Calls.Should().Be(1, "the request that finished before the host died is not sent again");
    }

    [Fact]
    public async Task A_worker_killed_during_a_detached_run__another_worker_takes_it_over_and_completes_it()
    {
        // A webhook's run goes on with no one attached to it. It starts on the API host that took the call; once that
        // host is gone it is a worker's, and the worker is killed in turn.
        await using var deployment = await ChaosDeployment.StartAsync(_server, Cancellation);
        var api = await deployment.StartHostAsync("api", null, Cancellation);
        var dying = await deployment.StartHostAsync("dying-worker", "runs", Cancellation);
        string agent;
        string path;
        using (var owner = await ChaosDeployment.SignInAsync(api, Cancellation))
        {
            agent = await AgentAsync(owner, Canvas("webhook", deployment.Effects.Address), publish: true);
            using var created = await owner.Http.PostAsJsonAsync(new Uri($"api/v1/agents/{agent}/webhooks", UriKind.Relative), new { security = "none" }, Cancellation);
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancellation));
            path = (await created.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("webhook").GetProperty("path").GetString()!;
        }

        var onApi = new HeldChat("never given");
        var onWorker = new HeldChat("never given");
        deployment.Script.Chats.Enqueue(onApi);
        deployment.Script.Chats.Enqueue(onWorker);
        deployment.Script.Answer(Answer);

        string run;
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = api.Address, MaxRetries = 0, Transport = api.CreateHandler() }))
        {
            using var called = await anonymous.Http.PostAsync(new Uri(path.TrimStart('/'), UriKind.Relative), new StringContent("""{"ticket":"The export button does nothing."}""", Encoding.UTF8, "application/json"), Cancellation);
            called.StatusCode.Should().Be(HttpStatusCode.Accepted, await called.Content.ReadAsStringAsync(Cancellation));
            run = (await called.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("runId").GetString()!;
        }

        await onApi.Entered.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        await deployment.KillAsync(api);
        await onWorker.Entered.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        await deployment.KillAsync(dying);
        var surviving = await deployment.StartHostAsync("surviving-worker", "runs", Cancellation);
        using var again = await ChaosDeployment.SignInAsync(surviving, Cancellation);

        var events = await EventsAsync(again, agent, run, null);
        events.Select(found => found.Type).Should().EndWith(RunEventTypes.RunCompleted, "{0}; the rows: {1}", string.Join(", ", events.Select(found => found.Type)), await deployment.RunRowsAsync());
        var ended = await EndedAsync(again, agent, run);
        ended.GetProperty("status").GetString().Should().Be("succeeded", ended.ToString());
        ended.GetProperty("content").GetString().Should().EndWith(Answer);
        events.Count(found => found.Type == RunEventTypes.RunResumed).Should().Be(2, "the run was taken over once from the API host and once from the worker");
        deployment.Effects.Calls.Should().Be(1, "the request that finished before the hosts died is not sent again");
    }

    [Fact]
    public async Task Every_host_restarted_while_runs_wait_for_a_person__the_runs_resume_on_the_reply()
    {
        const string Letter = "Dear manager, I request annual leave from 1 to 5 June.";
        await using var deployment = await ChaosDeployment.StartAsync(_server, Cancellation);
        var api = await deployment.StartHostAsync("api", null, Cancellation);
        var worker = await deployment.StartHostAsync("worker", "runs", Cancellation);
        string agent;
        var runs = new List<string>();
        using (var owner = await ChaosDeployment.SignInAsync(api, Cancellation))
        {
            using var created = await owner.Http.PostAsJsonAsync(new Uri("api/v1/agents", UriKind.Relative), new { name = "Leave", template = "form-filling" }, Cancellation);
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancellation));
            agent = (await created.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("id").GetString()!;
            for (var index = 0; index < 2; index++)
            {
                using var started = await owner.Http.PostAsJsonAsync(new Uri($"api/v1/agents/{agent}/runs", UriKind.Relative), new { query = "I need some time off.", mode = "test", stream = false }, Cancellation);
                var body = await started.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
                body.GetProperty("status").GetString().Should().Be("suspended", body.ToString());
                runs.Add(body.GetProperty("id").GetString()!);
            }
        }

        await deployment.StopAsync(worker);
        await deployment.StopAsync(api);
        api = await deployment.StartHostAsync("api-again", null, Cancellation);
        await deployment.StartHostAsync("worker-again", "runs", Cancellation);
        using var again = await ChaosDeployment.SignInAsync(api, Cancellation);
        foreach (var run in runs)
        {
            deployment.Script.Answer(Letter);
            var request = (await EventsAsync(again, agent, run, null, until: RunEventTypes.InputRequested)).Last(found => found.Type == RunEventTypes.InputRequested);
            using var data = JsonDocument.Parse(request.Data);
            var requestId = data.RootElement.GetProperty("data").GetProperty("requestId").GetString();
            using var replied = await again.Http.PostAsJsonAsync(new Uri($"api/v1/agents/{agent}/runs/{run}/responses", UriKind.Relative), new { requestId, payload = new { from = "1 June", to = "5 June", kind = "annual" } }, Cancellation);
            replied.StatusCode.Should().Be(HttpStatusCode.OK, await replied.Content.ReadAsStringAsync(Cancellation));
            var ended = await EndedAsync(again, agent, run);
            ended.GetProperty("status").GetString().Should().Be("succeeded", ended.ToString());
            ended.GetProperty("content").GetString().Should().EndWith(Letter);
        }
    }

    // Begin, a request to the effect service, the held agent, and its answer as the reply.
    private static string Canvas(string mode, Uri effects) => $$$"""
        {"schemaVersion":"1.0","kind":"agent","nodes":[
          {"id":"begin","type":"begin","name":"Begin","config":{"mode":"{{{mode}}}"}},
          {"id":"file","type":"http-request","name":"File the ticket","config":{"method":"POST","url":"{{{new Uri(effects, "effects")}}}","body":{"filed":true} }},
          {"id":"answer","type":"agent","name":"Answer","config":{"systemPrompt":"You tell the sender what happened to their ticket.","userPrompt":"The ticket was filed: {{file.status}}"}},
          {"id":"reply","type":"message","name":"Reply","config":{"text":"{{answer.content}}"}}],
         "edges":[{"from":"begin","to":"file"},{"from":"file","to":"answer"},{"from":"answer","to":"reply"}]}
        """;

    private static async Task<string> AgentAsync(PrismRagClient owner, string canvas, bool publish)
    {
        using var created = await owner.Http.PostAsJsonAsync(new Uri("api/v1/agents", UriKind.Relative), new { name = "Chaos" }, Cancellation);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancellation));
        var agent = (await created.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("id").GetString()!;
        using var draft = await owner.Http.GetAsync(new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative), Cancellation);
        using var save = new HttpRequestMessage(HttpMethod.Put, new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative)) { Content = new StringContent($$"""{"canvas":{{canvas}}}""", Encoding.UTF8, "application/json") };
        save.Headers.TryAddWithoutValidation("If-Match", draft.Headers.ETag?.ToString());
        using var saved = await owner.Http.SendAsync(save, Cancellation);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Cancellation));
        using var validated = await owner.Http.PostAsync(new Uri($"api/v1/agents/{agent}:validate", UriKind.Relative), null, Cancellation);
        var checklist = await validated.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        checklist.GetProperty("items").EnumerateArray().Where(issue => issue.GetProperty("severity").GetString() == "error").Select(issue => issue.ToString()).Should().BeEmpty();
        if (publish)
        {
            using var published = await owner.Http.PostAsJsonAsync(new Uri($"api/v1/agents/{agent}:publish", UriKind.Relative), new { }, Cancellation);
            published.StatusCode.Should().Be(HttpStatusCode.Created, await published.Content.ReadAsStringAsync(Cancellation));
        }

        return agent;
    }

    // The run's events after the one given, read until the run ends, or until an event of the type given.
    private static async Task<IReadOnlyList<ChaosEvent>> EventsAsync(PrismRagClient client, string agent, string run, long? after, string? until = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"api/v1/agents/{agent}/runs/{run}/events", UriKind.Relative));
        if (after is { } last)
        {
            request.Headers.TryAddWithoutValidation("Last-Event-ID", last.ToString(CultureInfo.InvariantCulture));
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        using var response = await client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await ProblemAsync(response));
        var events = new List<ChaosEvent>();
        try
        {
            await foreach (var found in ReadAsync(response, timeout.Token))
            {
                events.Add(found);
                if (found.Type == until)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!Cancellation.IsCancellationRequested)
        {
            // The run did not end in time: the events so far tell where it stopped.
            events.Add(new ChaosEvent(0, "timed-out", string.Empty));
        }

        return events;
    }

    private static async Task<string> ProblemAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode ? string.Empty : await response.Content.ReadAsStringAsync(Cancellation);

    private static async IAsyncEnumerable<ChaosEvent> ReadAsync(HttpResponseMessage response, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
        long id = 0;
        string? type = null;
        var data = new StringBuilder();
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (line.Length == 0)
            {
                if (type is not null)
                {
                    yield return new ChaosEvent(id, type, data.ToString());
                }

                type = null;
                data.Clear();
            }
            else if (line.StartsWith("id: ", StringComparison.Ordinal))
            {
                id = long.Parse(line[4..], CultureInfo.InvariantCulture);
            }
            else if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                type = line[7..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                data.Append(line[6..]);
            }
        }
    }

    private static async Task<JsonElement> EndedAsync(PrismRagClient client, string agent, string run)
    {
        var ended = default(JsonElement);
        try
        {
            await Eventually.BecomesTrueAsync(
                async () =>
                {
                    ended = await client.Http.GetFromJsonAsync<JsonElement>(new Uri($"api/v1/agents/{agent}/runs/{run}", UriKind.Relative), Cancellation);
                    return ended.GetProperty("status").GetString() is "succeeded" or "failed" or "cancelled";
                },
                "the run ends",
                TimeSpan.FromSeconds(90),
                Cancellation);
        }
        catch (EventuallyException exception)
        {
            throw new EventuallyException($"The run did not end; it was last {ended}", exception);
        }

        return ended;
    }
}
