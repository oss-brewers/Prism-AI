using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Contracts;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Ingestion.Tests;

[Trait("Category", "Component")]
public sealed class StartIngestionTests
{
    [Fact]
    public async Task A_start__creates_one_run_per_document__queues_each_document__and_commits_the_runs_with_their_jobs()
    {
        await using var api = await IngestionApiHost.StartAsync();
        using var owner = await api.OwnerAsync();
        var documents = await api.UploadAsync(owner, 3);

        var (status, runs) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:parse", new { documentIds = documents });
        var listed = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{api.Dataset}/documents");
        var jobs = await IngestionServer.CountAsync(api.Host.Database, $"SELECT count(*) FROM {PlatformTables.OutboxTable} WHERE kind = 'job' AND payload::text LIKE '%ingestion.run%'");
        var rows = await IngestionServer.CountAsync(api.Host.Database, "SELECT count(*) FROM ingestion_runs");

        status.Should().Be(HttpStatusCode.Accepted, runs.ToString());
        runs.EnumerateArray().Select(run => run.GetProperty("documentId").GetString()).Should().BeEquivalentTo(documents);
        runs.EnumerateArray().Should().OnlyContain(run => run.GetProperty("status").GetString() == "queued" && run.GetProperty("targetGeneration").GetInt32() == 1 && run.GetProperty("trigger").GetString() == "manual");
        listed.Body.GetProperty("items").EnumerateArray().Should().OnlyContain(document => document.GetProperty("status").GetString() == "queued");
        rows.Should().Be(3);
        jobs.Should().Be(3);
    }

    [Fact]
    public async Task A_document_with_a_run_that_has_not_ended__is_refused__and_nothing_is_written()
    {
        await using var api = await IngestionApiHost.StartAsync();
        using var owner = await api.OwnerAsync();
        var documents = await api.UploadAsync(owner, 2);
        await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:parse", new { documentIds = documents.Take(1) });

        var (status, problem) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:parse", new { documentIds = documents });
        var unknown = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:parse", new { documentIds = new[] { SharedKernel.Ids.DocumentId.New().ToString() } });
        var empty = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:parse", new { documentIds = Array.Empty<string>() });

        status.Should().Be(HttpStatusCode.Conflict);
        problem.GetProperty("code").GetString().Should().Be(IngestionErrorCodes.RunInProgress);
        (await IngestionServer.CountAsync(api.Host.Database, "SELECT count(*) FROM ingestion_runs")).Should().Be(1);
        (await IngestionServer.CountAsync(api.Host.Database, $"SELECT count(*) FROM {PlatformTables.OutboxTable} WHERE kind = 'job' AND payload::text LIKE '%ingestion.run%'")).Should().Be(1);
        unknown.Status.Should().Be(HttpStatusCode.NotFound);
        empty.Status.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_bulk_start_of_a_hundred_documents__queues_each_once()
    {
        await using var api = await IngestionApiHost.StartAsync();
        using var owner = await api.OwnerAsync();
        var documents = new List<string>();
        for (var batch = 0; batch < 4; batch++)
        {
            documents.AddRange(await api.UploadAsync(owner, 25));
        }

        var (status, runs) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:parse", new { documentIds = documents });

        status.Should().Be(HttpStatusCode.Accepted);
        runs.GetArrayLength().Should().Be(100);
        (await IngestionServer.CountAsync(api.Host.Database, "SELECT count(DISTINCT document_id) FROM ingestion_runs")).Should().Be(100);
    }

    [Fact]
    public async Task An_upload_with_automatic_parsing__starts_its_runs__and_a_cancel_ends_a_queued_run_at_once()
    {
        await using var api = await IngestionApiHost.StartAsync();
        using var owner = await api.OwnerAsync();
        var documents = await api.UploadAsync(owner, 2, autoParse: true);
        await Eventually.BecomesTrueAsync(async () => await IngestionServer.CountAsync(api.Host.Database, "SELECT count(*) FROM ingestion_runs WHERE trigger = 'upload'") == 2, "the upload starts the runs", cancellationToken: TestContext.Current.CancellationToken);

        var (status, cancelled) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:cancel", new { documentIds = documents });
        var retried = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:retry", new { documentIds = documents });
        var again = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:retry", new { documentIds = documents });

        status.Should().Be(HttpStatusCode.OK);
        cancelled.GetProperty("cancelled").GetInt32().Should().Be(2);
        retried.Status.Should().Be(HttpStatusCode.Accepted);
        retried.Body.EnumerateArray().Should().OnlyContain(run => run.GetProperty("status").GetString() == "queued");
        again.Status.Should().Be(HttpStatusCode.Conflict, "a queued run is not retried");
        again.Body.GetProperty("code").GetString().Should().Be(IngestionErrorCodes.NotRetryable);
    }
}

[Trait("Category", "Component")]
public sealed class ProgressStreamTests
{
    [Fact]
    public async Task The_stream__delivers_a_change_within_two_seconds__and_a_reconnect_with_the_last_event_id_resumes_after_it()
    {
        await using var api = await IngestionApiHost.StartAsync();
        using var owner = await api.OwnerAsync();
        var documents = await api.UploadAsync(owner, 2);
        await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:parse", new { documentIds = documents.Take(1) });

        using var stream = await OpenAsync(owner, api.Dataset, lastEventId: null);
        var snapshot = await NextAsync(stream);
        await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:parse", new { documentIds = documents.Skip(1) });
        var change = await NextAsync(stream);
        var delivered = TimeProvider.System.GetUtcNow();

        using var resumed = await OpenAsync(owner, api.Dataset, lastEventId: snapshot.Id);
        var first = await NextAsync(resumed);

        snapshot.Data.GetProperty("status").GetString().Should().Be("queued");
        change.Data.GetProperty("documentId").GetString().Should().Be(documents[1]);
        // Within 2 s of the change (FR-ING-010): from the instant the run was made, on the host's clock, which is this
        // machine's, to the instant its event was read. Timing from before the request was sent also counted the request's
        // own handling before the change, which on a loaded machine took longer than the bound.
        (delivered - change.Data.GetProperty("createdAt").GetDateTimeOffset()).Should().BeLessThan(TimeSpan.FromSeconds(2));
        long.Parse(change.Id, System.Globalization.CultureInfo.InvariantCulture).Should().BeGreaterThan(long.Parse(snapshot.Id, System.Globalization.CultureInfo.InvariantCulture));
        first.Id.Should().Be(change.Id, "the stream resumes after the event the client saw last");
    }

    private static async Task<StreamReader> OpenAsync(Client.PrismRagClient client, string dataset, string? lastEventId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"api/v1/datasets/{dataset}/events", UriKind.Relative));
        if (lastEventId is not null)
        {
            request.Headers.Add("Last-Event-ID", lastEventId);
        }

        var response = await client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        return new StreamReader(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
    }

    private static async Task<(string Id, JsonElement Data)> NextAsync(StreamReader reader)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        patience.CancelAfter(TimeSpan.FromSeconds(10));
        string? id = null;
        while (await reader.ReadLineAsync(patience.Token) is { } line)
        {
            if (line.StartsWith("id: ", StringComparison.Ordinal))
            {
                id = line[4..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                return (id!, JsonDocument.Parse(line[6..]).RootElement.Clone());
            }
        }

        throw new InvalidOperationException("The stream ended.");
    }
}

[Trait("Category", "Component")]
public sealed class IngestionLogTests
{
    [Fact]
    public async Task A_failed_run__shows_its_failing_stage_and_error__and_the_log_filters_by_status_and_date()
    {
        await using var api = await IngestionApiHost.StartAsync(runsJobs: true, behaviour: "permanent");
        using var owner = await api.OwnerAsync();
        var documents = await api.UploadAsync(owner, 1);
        var (_, started) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:parse", new { documentIds = documents });
        var run = started[0].GetProperty("id").GetString()!;
        await Eventually.BecomesTrueAsync(async () => (string?)await IngestionServer.ScalarAsync(api.Host.Database, "SELECT status FROM ingestion_runs WHERE id = @run", ("run", Guid.Parse(run))) == "failed", "the run fails", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        var detail = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/ingestion-runs/{run}");
        var failed = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{api.Dataset}/ingestion-runs?status=failed");
        var succeeded = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{api.Dataset}/ingestion-runs?status=succeeded");
        var later = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{api.Dataset}/ingestion-runs?from={Uri.EscapeDataString(TimeProvider.System.GetUtcNow().AddDays(1).ToString("O"))}");
        var badStatus = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{api.Dataset}/ingestion-runs?status=sideways");
        var tasks = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/ingestion-runs");
        var missing = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/ingestion-runs/{Guid.CreateVersion7()}");
        var document = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{api.Dataset}/documents/{documents[0]}");

        detail.Status.Should().Be(HttpStatusCode.OK, detail.Body.ToString());
        detail.Body.GetProperty("run").GetProperty("stage").GetString().Should().Be("parse");
        detail.Body.GetProperty("run").GetProperty("error").GetString().Should().Contain("The file is damaged.");
        detail.Body.GetProperty("stages").EnumerateArray().Single(stage => stage.GetProperty("stage").GetString() == "parse").GetProperty("status").GetString().Should().Be("failed");
        detail.Body.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("text").GetString()).Should().Contain("Parse failed: The file is damaged.");
        failed.Body.GetProperty("items").GetArrayLength().Should().Be(1);
        succeeded.Body.GetProperty("items").GetArrayLength().Should().Be(0);
        later.Body.GetProperty("items").GetArrayLength().Should().Be(0);
        badStatus.Status.Should().Be(HttpStatusCode.BadRequest);
        tasks.Body.GetProperty("items").GetArrayLength().Should().Be(0, "the task list shows queued and running work");
        missing.Status.Should().Be(HttpStatusCode.NotFound);
        document.Body.GetProperty("status").GetString().Should().Be("failed");
    }

    [Fact]
    public async Task Retention__removes_the_messages_past_their_workspaces_retention()
    {
        await using var api = await IngestionApiHost.StartAsync();
        using var owner = await api.OwnerAsync();
        var documents = await api.UploadAsync(owner, 1);
        await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{api.Dataset}/documents:parse", new { documentIds = documents });
        await IngestionServer.ScalarAsync(api.Host.Database, "INSERT INTO ingestion_messages (run_id, at, workspace_id, level, text) SELECT id, now() - interval '40 days', workspace_id, 'info', 'old' FROM ingestion_runs");

        var deleted = await api.Host.App.Services.GetRequiredService<IngestionLogRetentionJob>().PruneAsync(TestContext.Current.CancellationToken);

        deleted.Should().Be(1);
        (await IngestionServer.CountAsync(api.Host.Database, "SELECT count(*) FROM ingestion_messages WHERE text = 'old'")).Should().Be(0);
        (await IngestionServer.CountAsync(api.Host.Database, "SELECT count(*) FROM ingestion_messages")).Should().Be(1, "the message of the start is recent");
    }
}
