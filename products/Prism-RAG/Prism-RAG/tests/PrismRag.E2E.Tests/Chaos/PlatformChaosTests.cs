using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace PrismRag.E2E.Tests.Chaos;

/// <summary>
/// Hosts and dependencies lost while work goes on (WP-9.9; design 10 §2, the chaos tier), on the Standard profile with
/// every dependency in a container: an API replica, a worker and the parser host killed; the database, the search store,
/// the object store and the broker paused; a worker cut off the network; a poison job; a worker stopped. No accepted
/// document is lost or ingested twice (NFR-AVAIL-002, 003), a stopped host ends within 30 s (005), a dependency's loss
/// takes down only what needs it (006), and poison work is set aside and can be re-driven (009). Each test leaves the
/// deployment whole for the next.
/// </summary>
[Trait("Category", "Chaos")]
[Collection(ChaosComposeDeployment.Name)]
public sealed class PlatformChaosTests(ChaosComposeFixture fixture)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_API_replica_killed_during_uploads__loses_no_accepted_document()
    {
        var dataset = await DatasetAsync("api killed");
        var accepted = new List<string>();
        var refused = 0;
        for (var number = 0; number < 30; number++)
        {
            if (number == 10)
            {
                await fixture.OnContainerAsync("kill", "api");
            }

            // The client sends to the replicas in turn and, as a balancer would, to the other when one does not answer.
            var replica = fixture.ApiAddresses[number % 2];
            var (status, document) = await fixture.UploadAsync(replica, dataset, $"upload-{number:D2}.txt", ChaosComposeFixture.Text($"kestrel{number:D2}", 6));
            if (status is null)
            {
                refused++;
                (status, document) = await fixture.UploadAsync(fixture.ApiAddresses[(number + 1) % 2], dataset, $"upload-{number:D2}.txt", ChaosComposeFixture.Text($"kestrel{number:D2}", 6));
            }

            status.Should().Be(HttpStatusCode.Created, "the surviving replica takes the upload");
            accepted.Add(document!);
        }

        await fixture.OnContainerAsync("start", "api");
        await fixture.HealthyAsync("api", 1, TimeSpan.FromMinutes(2));
        refused.Should().BePositive("uploads were sent to the killed replica and went to the other");
        var documents = await fixture.IngestedAsync(dataset, accepted, TimeSpan.FromMinutes(5));
        documents.Should().HaveCount(30);
    }

    [Fact]
    public async Task A_worker_killed_during_ingestion__its_jobs_are_taken_over__and_each_document_is_ingested_once()
    {
        var dataset = await DatasetAsync("worker killed");
        var accepted = await UploadManyAsync(dataset, "osprey", 24, paragraphs: 120);
        await RunningAsync(dataset);

        await fixture.OnContainerAsync("kill", "worker", 1);
        try
        {
            await fixture.IngestedAsync(dataset, accepted, TimeSpan.FromMinutes(5));
        }
        finally
        {
            await fixture.OnContainerAsync("start", "worker", 1);
        }

        await fixture.HealthyAsync("worker", 1, TimeSpan.FromMinutes(2));
        await fixture.NoChunkTwiceAsync(dataset, accepted, number => string.Create(CultureInfo.InvariantCulture, $"osprey{number:D2}"));
    }

    [Fact]
    public async Task The_parser_host_killed_during_rendering__the_work_is_retried__and_every_document_is_ingested()
    {
        // A PDF's thumbnail is drawn in the parser host, the worker's child process for native code (ADR-012).
        var dataset = await DatasetAsync("parser host killed");
        var accepted = new List<string>();
        for (var number = 0; number < 6; number++)
        {
            var (status, document) = await fixture.UploadAsync(fixture.ApiAddresses[number % 2], dataset, $"report-{number}.pdf", await PdfAsync());
            status.Should().Be(HttpStatusCode.Created);
            accepted.Add(document!);
        }

        // For fifteen seconds, every parser host of both workers is killed as soon as it is seen.
        var killed = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(15))
        {
            foreach (var index in new[] { 1, 2 })
            {
                var worker = await fixture.ContainerAsync("worker", index);
                var result = await ComposeFixture.DockerAsync(["run", "--rm", "--pid", $"container:{worker}", "--label", ChaosComposeFixture.Label, "busybox:1.37", "pkill", "-9", "-f", "PrismRag.ParserHost"]);
                killed += result.ExitCode == 0 ? 1 : 0;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), Cancellation);
        }

        await fixture.IngestedAsync(dataset, accepted, TimeSpan.FromMinutes(5));
        await fixture.HealthyAsync("worker", 1, TimeSpan.FromMinutes(1));
        await fixture.HealthyAsync("worker", 2, TimeSpan.FromMinutes(1));
        TestContext.Current.TestOutputHelper?.WriteLine($"Parser hosts killed: {killed}");
    }

    [Fact]
    public async Task The_database_paused__requests_end_within_their_time_limit__and_everything_works_again_after()
    {
        var dataset = await DatasetAsync("database paused");
        await fixture.OnContainerAsync("pause", "postgres");
        HttpStatusCode? during;
        TimeSpan took;
        try
        {
            var clock = Stopwatch.StartNew();
            using var response = await fixture.SendAsync(replica => fixture.Request(HttpMethod.Get, replica, "api/v1/datasets?limit=5"), [fixture.ApiAddresses[0]], TimeSpan.FromSeconds(90));
            took = clock.Elapsed;
            during = response?.StatusCode;
            using var ready = await fixture.SendAsync(replica => new HttpRequestMessage(HttpMethod.Get, new Uri(replica, "health/ready")), [fixture.ApiAddresses[0]], TimeSpan.FromSeconds(30));
            ready.Should().NotBeNull("readiness answers while the database is away: its check is bounded");
            ready!.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "readiness reflects the database (NFR-AVAIL-008)");
        }
        finally
        {
            await fixture.OnContainerAsync("unpause", "postgres");
        }

        took.Should().BeLessThan(TimeSpan.FromSeconds(60), "a request does not hang on a lost database ({0} after {1})", during, took);
        // Each replica finds the database back on its own probe, so every replica is waited for: the uploads go to both.
        foreach (var address in fixture.ApiAddresses)
        {
            await Eventually(async () => (await fixture.SendAsync(replica => fixture.Request(HttpMethod.Get, replica, "api/v1/datasets?limit=5"), [address]))?.IsSuccessStatusCode == true, TimeSpan.FromMinutes(1));
        }

        var accepted = await UploadManyAsync(dataset, "plover", 3, paragraphs: 4);
        await fixture.IngestedAsync(dataset, accepted, TimeSpan.FromMinutes(3));
    }

    [Fact]
    public async Task The_search_store_paused__degrades_search_only__management_keeps_working()
    {
        var dataset = await DatasetAsync("search paused");
        var accepted = await UploadManyAsync(dataset, "lapwing", 2, paragraphs: 4);
        await fixture.IngestedAsync(dataset, accepted, TimeSpan.FromMinutes(3));

        await fixture.OnContainerAsync("pause", "qdrant");
        HttpStatusCode? search;
        try
        {
            await ManagementWorksAsync(dataset);
            using var retrieved = await fixture.SendAsync(replica => fixture.Request(HttpMethod.Post, replica, "api/v1/retrieval", new { question = "What does the lapwing survey record?", datasets = new[] { dataset } }), [fixture.ApiAddresses[0]], TimeSpan.FromSeconds(90));
            search = retrieved?.StatusCode;
        }
        finally
        {
            await fixture.OnContainerAsync("unpause", "qdrant");
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"Retrieval with the search store paused: {search?.ToString() ?? "no answer"}");
        await Eventually(async () => (await fixture.JsonAsync(HttpMethod.Post, "api/v1/retrieval", new { question = "What does the lapwing survey record?", datasets = new[] { dataset } })).GetProperty("chunks").GetArrayLength() > 0, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task The_object_store_paused__uploads_wait_or_fail__management_keeps_working()
    {
        var dataset = await DatasetAsync("objects paused");
        await fixture.OnContainerAsync("pause", "objectstore");
        HttpStatusCode? upload;
        try
        {
            await ManagementWorksAsync(dataset);
            (upload, _) = await fixture.UploadAsync(fixture.ApiAddresses[0], dataset, "held.txt", ChaosComposeFixture.Text("bittern", 3), TimeSpan.FromSeconds(90));
        }
        finally
        {
            await fixture.OnContainerAsync("unpause", "objectstore");
        }

        upload.Should().NotBe(HttpStatusCode.Created, "a file cannot be kept while the object store is away");
        var accepted = await UploadManyAsync(dataset, "bittern", 2, paragraphs: 3);
        await fixture.IngestedAsync(dataset, accepted, TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task The_broker_paused__uploads_are_accepted__management_keeps_working__and_nothing_is_lost()
    {
        var dataset = await DatasetAsync("broker paused");
        await fixture.OnContainerAsync("pause", "nats");
        List<string> accepted;
        try
        {
            accepted = await UploadManyAsync(dataset, "dunlin", 3, paragraphs: 4);
            await ManagementWorksAsync(dataset);
        }
        finally
        {
            await fixture.OnContainerAsync("unpause", "nats");
        }

        // A broker outage delays work and loses none (design 02 §8): what was accepted meanwhile is ingested after.
        await fixture.IngestedAsync(dataset, accepted, TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task A_worker_cut_off_the_network__its_jobs_are_taken_over__and_each_document_is_ingested_once()
    {
        var dataset = await DatasetAsync("worker partitioned");
        var accepted = await UploadManyAsync(dataset, "curlew", 16, paragraphs: 120);
        await RunningAsync(dataset);
        var worker = await fixture.ContainerAsync("worker", 1);
        var cut = await ComposeFixture.DockerAsync(["network", "disconnect", fixture.Network("backend"), worker]);
        cut.ExitCode.Should().Be(0, cut.Output);
        try
        {
            await fixture.IngestedAsync(dataset, accepted, TimeSpan.FromMinutes(5));
        }
        finally
        {
            var joined = await ComposeFixture.DockerAsync(["network", "connect", fixture.Network("backend"), worker]);
            joined.ExitCode.Should().Be(0, joined.Output);
        }

        await fixture.NoChunkTwiceAsync(dataset, accepted, number => string.Create(CultureInfo.InvariantCulture, $"curlew{number:D2}"));
        await fixture.HealthyAsync("worker", 1, TimeSpan.FromMinutes(2));
    }

    [Fact]
    public async Task A_worker_stopped_during_ingestion__ends_within_30_s__and_its_work_completes_elsewhere()
    {
        var dataset = await DatasetAsync("worker stopped");
        var accepted = await UploadManyAsync(dataset, "avocet", 16, paragraphs: 120);
        await RunningAsync(dataset);
        var clock = Stopwatch.StartNew();
        var worker = await fixture.OnContainerAsync("stop", "worker", 2, "--time", "45");
        var stopped = clock.Elapsed;
        var exit = (await ComposeFixture.DockerAsync(["inspect", "-f", "{{.State.ExitCode}}", worker])).Output.Trim();
        try
        {
            await fixture.IngestedAsync(dataset, accepted, TimeSpan.FromMinutes(5));
        }
        finally
        {
            await fixture.OnContainerAsync("start", "worker", 2);
        }

        stopped.Should().BeLessThan(TimeSpan.FromSeconds(35), "a stopped host finishes or checkpoints its work within 30 s (NFR-AVAIL-005)");
        exit.Should().Be("0", "the host ended by itself, not by the kill that follows the grace period");
        await fixture.HealthyAsync("worker", 2, TimeSpan.FromMinutes(2));
        await fixture.NoChunkTwiceAsync(dataset, accepted, number => string.Create(CultureInfo.InvariantCulture, $"avocet{number:D2}"));
    }

    [Fact]
    public async Task A_poison_job__is_set_aside_with_its_error_after_its_attempts__and_can_be_re_driven()
    {
        // The session of the fixture's administrator ended when an earlier test restarted the API; a new one is opened.
        fixture.Administrator?.Dispose();
        fixture.Administrator = null;
        var administrator = await Journey.AdministratorAsync(fixture);
        var poison = $"poison-{Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4))}";

        // A job of the ingestion queue, written as an enqueue writes it, whose run no handler can read.
        var postgres = await fixture.ContainerAsync("postgres", 1);
        var envelope = $$$"""{"jobId": "{{{poison}}}", "queue": "ingestion", "jobType": "ingestion.run", "routing": {"run": "not-a-run"}}""";
        var inserted = await ComposeFixture.DockerAsync(["exec", postgres, "psql", "-U", "prism_rag_owner", "-d", "prismrag", "-v", "ON_ERROR_STOP=1", "-c",
            $"INSERT INTO jobs (queue, job_id, job_type, payload, status, available_at, max_attempts, enqueued_at) VALUES ('ingestion', '{poison}', 'ingestion.run', '{envelope}'::jsonb, 'ready', now(), 2, now())"]);
        inserted.ExitCode.Should().Be(0, inserted.Output);

        JsonElement letter = default;
        await Eventually(
            async () =>
            {
                var letters = await Journey.SendAsync(administrator, HttpMethod.Get, "api/v1/admin/jobs/dead-letters?limit=200");
                letter = letters.GetProperty("items").EnumerateArray().FirstOrDefault(item => item.GetProperty("jobId").GetString() == poison);
                return letter.ValueKind != JsonValueKind.Undefined;
            },
            TimeSpan.FromMinutes(3));

        letter.GetProperty("error").GetString().Should().NotBeNullOrWhiteSpace("the dead letter says why the job failed");
        letter.GetProperty("attempts").GetInt32().Should().BeGreaterThanOrEqualTo(2);
        var id = letter.GetProperty("id").ToString().Trim('"');
        await Journey.SendAsync(administrator, HttpMethod.Post, $"api/v1/admin/jobs/dead-letters/{id}/redrive");
        var queued = await ComposeFixture.DockerAsync(["exec", postgres, "psql", "-U", "prism_rag_owner", "-d", "prismrag", "-t", "-A", "-c", $"SELECT count(*) FROM jobs WHERE job_id = '{poison}'; SELECT count(*) FROM job_dead_letters WHERE job_id = '{poison}'"]);
        TestContext.Current.TestOutputHelper?.WriteLine($"After the re-drive, rows in jobs and in dead letters: {queued.Output.Replace('\n', ' ')}");

        // Re-driven, the job runs again and, still poison, is set aside again: it is never lost and never retried for ever.
        await Eventually(
            async () => (await Journey.SendAsync(administrator, HttpMethod.Get, "api/v1/admin/jobs/dead-letters?limit=200")).GetProperty("items").EnumerateArray().Any(item => item.GetProperty("jobId").GetString() == poison),
            TimeSpan.FromMinutes(3));
        await Journey.SendAsync(administrator, HttpMethod.Delete, $"api/v1/admin/jobs/dead-letters/{(await LetterIdAsync(administrator, poison))}");
    }

    private static async Task<string> LetterIdAsync(PrismRag.Client.PrismRagClient administrator, string job) =>
        (await Journey.SendAsync(administrator, HttpMethod.Get, "api/v1/admin/jobs/dead-letters?limit=200")).GetProperty("items").EnumerateArray().First(item => item.GetProperty("jobId").GetString() == job).GetProperty("id").ToString().Trim('"');

    private async Task<string> DatasetAsync(string name) =>
        (await fixture.JsonAsync(HttpMethod.Post, "api/v1/datasets", new { name = $"chaos {name} {Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3))}" })).GetProperty("id").GetString()!;

    // Uploads text documents, one a request, to the replicas in turn; their ids.
    private async Task<List<string>> UploadManyAsync(string dataset, string word, int count, int paragraphs)
    {
        var accepted = new List<string>();
        for (var number = 0; number < count; number++)
        {
            var (status, document) = await fixture.UploadAsync(fixture.ApiAddresses[number % 2], dataset, string.Create(CultureInfo.InvariantCulture, $"{word}-{number:D2}.txt"), ChaosComposeFixture.Text($"{word}{number:D2}", paragraphs));
            status.Should().Be(HttpStatusCode.Created);
            accepted.Add(document!);
        }

        return accepted;
    }

    // Waits until a document of the dataset is being ingested, so that a fault meets work in flight.
    private async Task RunningAsync(string dataset) =>
        await Eventually(
            async () => (await fixture.JsonAsync(HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?status=running&limit=1&includeTotal=true")).GetProperty("total").GetInt64() > 0,
            TimeSpan.FromMinutes(2));

    // NFR-AVAIL-006: the management API answers while a dependency it does not need is away.
    private async Task ManagementWorksAsync(string dataset)
    {
        foreach (var path in new[] { "api/v1/datasets?limit=5", $"api/v1/datasets/{dataset}", "api/v1/assistants?limit=5" })
        {
            var clock = Stopwatch.StartNew();
            using var response = await fixture.SendAsync(replica => fixture.Request(HttpMethod.Get, replica, path), timeout: TimeSpan.FromSeconds(30));
            response.Should().NotBeNull($"GET {path} answers");
            response!.IsSuccessStatusCode.Should().BeTrue($"GET {path} answered {(int)response.StatusCode}");
            clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), $"GET {path} is not held up by the lost dependency");
        }

        var assistant = await fixture.JsonAsync(HttpMethod.Post, "api/v1/assistants", new { name = $"chaos {Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3))}", datasets = new[] { dataset } });
        await fixture.JsonAsync(HttpMethod.Delete, $"api/v1/assistants/{assistant.GetProperty("id").GetString()}");
    }

    private static async Task<byte[]> PdfAsync() =>
        await File.ReadAllBytesAsync(Path.Combine(ComposeFixture.SolutionRoot(), "tests", "fixtures", "corpus", "documents", "tenbury-bread-maker-user-guide.pdf"), Cancellation);

    private static async Task Eventually(Func<Task<bool>> condition, TimeSpan within)
    {
        var clock = Stopwatch.StartNew();
        while (!await condition())
        {
            clock.Elapsed.Should().BeLessThan(within, "the condition holds in time");
            await Task.Delay(TimeSpan.FromSeconds(2), Cancellation);
        }
    }
}
