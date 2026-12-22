using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Npgsql;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Composition;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.E2E.Tests.PrismWorkflow;

/// <summary>One event of a run's stream.</summary>
internal sealed record PrismWorkflowRunEvent(long Id, string Type, string Data);

/// <summary>
/// The API host with Prism Workflow as its workflow host (WP-6.18): the plugin <c>workflowhost.prismworkflow</c> enabled and
/// selected, its schema installed and recorded as the migrator installs it, and the roles <c>ingestion</c> and
/// <c>runs</c>, so that this one host runs the ingestion jobs and Prism Workflow's dispatcher as well as the API. The chat
/// model's answers are scripted.
/// </summary>
internal static class PrismWorkflowApiHost
{
    /// <summary>The administrator the host is bootstrapped with.</summary>
    public const string Email = "prism-workflow-admin@example.com";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Starts the host on a new database, bootstraps the administrator and sets the scripted chat model as the default.</summary>
    public static async Task<ApiTestHost> StartAsync(PostgresFixture server, ScriptedCompletions script, IReadOnlyDictionary<string, string?> settings, IReadOnlyList<Assembly> plugins)
    {
        ArgumentNullException.ThrowIfNull(script);
        var all = new Dictionary<string, string?>(ScriptedCompletions.Settings);
        foreach (var (key, value) in settings)
        {
            all[key] = value;
        }

        all["PrismRag:Plugins:Load:Enabled:9"] = PrismWorkflowPlugin.PluginId;
        all["PrismRag:Plugins:WorkflowHost:Provider"] = PrismWorkflowPlugin.ProviderKey;
        all["PrismRag:Plugins:WorkflowHost:Options:Replica"] = "e2e";
        all["PrismRag:Host:Roles"] = "ingestion,runs";
        var host = await ApiTestHost.StartAsync(
            server,
            new ApiTestHostOptions
            {
                Settings = all,
                Plugins = [.. ScriptedCompletions.Plugins, typeof(PrismWorkflowPlugin).Assembly, .. plugins],
                PluginSchemas = [PrismWorkflowSchema.Schema],
                Configure = script.Configure,
            },
            Cancellation);
        using (var anonymous = Anonymous(host))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Administrator" }, cancellationToken: Cancellation);
        }

        using var session = await SignInAsync(host);
        (await session.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, Cancellation)).EnsureSuccessStatusCode();
        (await session.Http.PutAsJsonAsync(new Uri("api/v1/default-models/chat", UriKind.Relative), new { model = $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}" }, Cancellation)).EnsureSuccessStatusCode();
        return host;
    }

    /// <summary>A session of the administrator.</summary>
    public static async Task<PrismRagClient> SignInAsync(ApiTestHost host)
    {
        var session = Anonymous(host);
        await session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: Cancellation);
        return session;
    }

    /// <summary>The Prism Workflow instances of the runs given: those that Prism Workflow, not another host, ran.</summary>
    public static async Task<IReadOnlyList<string>> InstancesAsync(ApiTestHost host, IEnumerable<string> runs)
    {
        ArgumentNullException.ThrowIfNull(host);
        await using var connection = new NpgsqlConnection(host.Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand($"SELECT idempotency_key FROM {PrismWorkflowSchema.Name}.instances WHERE idempotency_key = ANY(@runs)", connection);
        command.Parameters.AddWithValue("runs", runs.ToArray());
        var found = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        while (await reader.ReadAsync(Cancellation))
        {
            found.Add(reader.GetString(0));
        }

        return found;
    }

    /// <summary>The number of Prism Workflow instances, of any kind of run.</summary>
    public static async Task<long> InstanceCountAsync(ApiTestHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        await using var connection = new NpgsqlConnection(host.Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {PrismWorkflowSchema.Name}.instances", connection);
        return (long)(await command.ExecuteScalarAsync(Cancellation))!;
    }

    /// <summary>Starts a run with its events streamed back; answers the run's id and the events, read to the stream's end.</summary>
    public static async Task<(string Run, IReadOnlyList<PrismWorkflowRunEvent> Events)> StreamRunAsync(PrismRagClient client, string agent, object body)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/agents/{agent}/runs", UriKind.Relative)) { Content = JsonContent.Create(body) };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        using var response = await client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.StatusCode.Should().Be(HttpStatusCode.OK, response.IsSuccessStatusCode ? string.Empty : await response.Content.ReadAsStringAsync(Cancellation));
        var run = response.Headers.GetValues("X-Run-Id").Single();
        var events = new List<PrismWorkflowRunEvent>();
        await foreach (var found in ReadAsync(response, timeout.Token))
        {
            events.Add(found);
        }

        return (run, events);
    }

    /// <summary>The run's events after the one given, read until the run ends, or until an event of the type given.</summary>
    public static async Task<IReadOnlyList<PrismWorkflowRunEvent>> EventsAsync(PrismRagClient client, string agent, string run, long? after, string? until = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"api/v1/agents/{agent}/runs/{run}/events", UriKind.Relative));
        if (after is { } last)
        {
            request.Headers.TryAddWithoutValidation("Last-Event-ID", last.ToString(CultureInfo.InvariantCulture));
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        using var response = await client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.StatusCode.Should().Be(HttpStatusCode.OK, response.IsSuccessStatusCode ? string.Empty : await response.Content.ReadAsStringAsync(Cancellation));
        var events = new List<PrismWorkflowRunEvent>();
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
            events.Add(new PrismWorkflowRunEvent(0, "timed-out", string.Empty));
        }

        return events;
    }

    /// <summary>Waits until the run has ended; answers it as the API describes it.</summary>
    public static async Task<JsonElement> EndedAsync(PrismRagClient client, string agent, string run)
    {
        ArgumentNullException.ThrowIfNull(client);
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

    /// <summary>
    /// A call of Prism Workflow's instance interface under <c>/internal/prism-workflow</c>, with <c>X-Tenant-Id</c> naming the
    /// workspace given; answers the status and the body.
    /// </summary>
    public static async Task<(HttpStatusCode Status, string Body)> InstanceInterfaceAsync(PrismRagClient client, HttpMethod method, string path, string? workspace)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri($"internal/prism-workflow/{path}", UriKind.Relative));
        if (workspace is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Tenant-Id", workspace);
        }

        using var response = await client.Http.SendAsync(request, Cancellation);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Cancellation));
    }

    /// <summary>A client with no session.</summary>
    public static PrismRagClient Anonymous(ApiTestHost host) =>
        PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, MaxRetries = 0, Transport = host.CreateHandler() });

    private static async IAsyncEnumerable<PrismWorkflowRunEvent> ReadAsync(HttpResponseMessage response, [EnumeratorCancellation] CancellationToken cancellationToken)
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
                    yield return new PrismWorkflowRunEvent(id, type, data.ToString());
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
}

/// <summary>
/// A fake order API on this machine: <c>/orders/A-17</c> answers; <c>/orders/unknown</c> is not found, which fails an
/// HTTP request node at once.
/// </summary>
internal sealed class OrderService : IAsyncDisposable
{
    private OrderService(WebApplication app, Uri address)
    {
        App = app;
        Address = address;
    }

    public WebApplication App { get; }

    public Uri Address { get; }

    public static async Task<OrderService> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapGet("/orders/A-17", () => Results.Json(new { order = "A-17", status = "shipped" }));
        app.MapGet("/orders/unknown", () => Results.NotFound("no such order"));
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        return new OrderService(app, new Uri(app.Urls.First()));
    }

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync().ConfigureAwait(false);
        await App.DisposeAsync().ConfigureAwait(false);
    }
}
