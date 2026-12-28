using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using PrismRag.Client;

namespace PrismRag.E2E.Tests.Release;

/// <summary>
/// The Minimal profile with the backup overlay of <c>deploy/backup</c> (WP-9.12): continuous archiving, and the
/// <c>backup</c> service that takes and restores backups with <c>prismrag-backup.sh</c>.
/// </summary>
public sealed class BackupComposeFixture : ComposeFixture
{
    private static readonly string _scripts = Path.Combine(SolutionRoot(), "deploy", "backup");

    protected override IReadOnlyList<string> ExtraFiles => [Path.Combine(_scripts, "compose.backup.yaml")];

    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string> { ["PRISM_RAG_BACKUP_SCRIPTS"] = _scripts };

    /// <summary>Runs a command of the script in the postgres service, as the postgres user; its last line of output.</summary>
    public Task<string> InPostgresAsync(params string[] arguments) =>
        LastLineAsync(ComposeAsync(["--progress", "quiet", "exec", "-T", "-u", "postgres", "postgres", "sh", "/opt/prismrag/backup/prismrag-backup.sh", .. arguments]));

    /// <summary>Runs a command of the script in the backup service; its last line of output.</summary>
    public Task<string> InBackupServiceAsync(params string[] arguments) =>
        LastLineAsync(ComposeAsync(["--progress", "quiet", "--profile", "backup", "run", "--rm", "-T", "backup", .. arguments]));

    private static async Task<string> LastLineAsync(Task<CommandResult> running)
    {
        var result = await running;
        result.ExitCode.Should().Be(0, result.Output);

        // Compose's own lines about the containers it makes are not the script's output.
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Last(line => !line.StartsWith("Container ", StringComparison.Ordinal));
    }
}

[CollectionDefinition(Name)]
public sealed class BackupDeployment : ICollectionFixture<BackupComposeFixture>
{
    public const string Name = "Compose deployment with backups";
}

/// <summary>What retrieval answered for each question of the drill, and the metrics of the answers.</summary>
/// <param name="Ranked">For each question, the texts of the chunks in the order they were ranked.</param>
/// <param name="HitRate">The share of questions whose passage is among the first three chunks.</param>
/// <param name="ReciprocalRank">The mean reciprocal rank of each question's passage.</param>
public sealed record RetrievalSnapshot(IReadOnlyList<IReadOnlyList<string>> Ranked, double HitRate, double ReciprocalRank);

/// <summary>
/// The restore drill (FR-ADM-010, NFR-AVAIL-007; WP-9.12, release tier): a deployment with data is backed up with the
/// scripts operators use, loses data after a chosen moment, is restored to that moment from the base backup and the
/// archived log with its blobs, and has its search index rebuilt with <c>admin search rebuild</c>; retrieval then answers
/// exactly as before, with the same evaluation metrics, what was written before the moment is there and what came after
/// it is not.
/// </summary>
[Trait("Category", "Release")]
[Collection(BackupDeployment.Name)]
public sealed class RestoreDrillTests(BackupComposeFixture fixture)
{
    // The drill's corpus: one fact a document, and the question each answers.
    private static readonly (string File, string Text, string Question, string Passage)[] _corpus =
    [
        ("leave.txt", "Annual leave is twenty-five days a year, taken in agreement with your manager.", "How many days of annual leave are there?", "twenty-five days"),
        ("expenses.txt", "Expenses are claimed within thirty days, with the receipts attached to the claim.", "When are expenses claimed?", "within thirty days"),
        ("travel.txt", "Train tickets are booked through the travel desk, at least a week ahead.", "Where are train tickets booked?", "travel desk"),
        ("equipment.txt", "A laptop is replaced every four years, or sooner when it fails.", "How often is a laptop replaced?", "every four years"),
        ("security.txt", "Badges are worn visibly in the building and returned on the last working day.", "When are badges returned?", "last working day"),
    ];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Restore_to_a_point_in_time__rebuild_the_index__and_retrieval_is_what_it_was()
    {
        // Archiving on, as an operator does once.
        await fixture.InPostgresAsync("enable-archiving");
        (await fixture.ComposeAsync("restart", "postgres")).ExitCode.Should().Be(0);
        (await fixture.UpAsync()).ExitCode.Should().Be(0);

        var client = await Journey.AdministratorAsync(fixture);
        var handbook = await DatasetAsync(client, "Handbook", _corpus.Select(item => (item.File, item.Text)));
        var before = await EvaluateAsync(client, handbook);
        before.HitRate.Should().Be(1, "each question finds its passage before the drill");

        // A base backup; then a change the archived log alone carries; then the moment to restore to.
        var baseBackup = await fixture.InPostgresAsync("base");
        var kept = await DatasetAsync(client, "Written after the base backup", [("notes.txt", "The canteen opens at eight in the morning.")]);
        await fixture.InPostgresAsync("switch-wal");
        var target = await fixture.InPostgresAsync("now");
        var blobs = await fixture.InBackupServiceAsync("blobs");
        var keys = await fixture.ComposeAsync("--profile", "backup", "run", "--rm", "-T", "backup", "keys");
        keys.ExitCode.Should().Be(0, keys.Output);
        keys.Output.Should().Contain("/var/lib/prismrag/backups/keys/", "the key ring and the key-encryption key are copied");

        // The loss: the handbook deleted, and a dataset made after the moment, which the restore must not bring back.
        await Journey.SendAsync(client, HttpMethod.Delete, $"rag/v1/datasets/{handbook}");
        await Journey.SendAsync(client, HttpMethod.Post, "rag/v1/datasets", new { name = "Written after the target" });
        await fixture.InPostgresAsync("switch-wal");

        // The restore, with the application and the database stopped.
        (await fixture.ComposeAsync("stop", "prismrag", "postgres")).ExitCode.Should().Be(0);
        await fixture.InBackupServiceAsync("restore-database", baseBackup, target, "--yes");
        await fixture.InBackupServiceAsync("restore-blobs", blobs, "--yes");
        var up = await fixture.UpAsync();
        up.ExitCode.Should().Be(0, $"{up.Output}\n{(await fixture.ComposeAsync("logs", "--no-color", "--tail", "80", "postgres")).Output}");

        fixture.Administrator?.Dispose();
        fixture.Administrator = null;
        client = await Journey.AdministratorAsync(fixture);
        var names = (await Journey.SendAsync(client, HttpMethod.Get, "rag/v1/datasets")).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).ToList();
        names.Should().Contain(["Handbook", "Written after the base backup"]).And.NotContain("Written after the target");
        (await Journey.SendAsync(client, HttpMethod.Get, $"rag/v1/datasets/{kept}")).GetProperty("name").GetString().Should().Be("Written after the base backup");

        // The index rebuilt from the database and the blobs, as after a restore without a snapshot of the search store. The
        // rebuild is a platform administrator's, whose token the deployment files cannot issue yet (C7.4); without one, the
        // Minimal profile's search store, which is in the database, is checked as the restore left it.
        if (Environment.GetEnvironmentVariable("PRISM_RAG_E2E_ADMIN_TOKEN") is { Length: > 0 })
        {
            using var platform = Journey.PlatformAdministrator(fixture);
            await RebuildAsync(platform, handbook);
        }
        else
        {
            TestContext.Current.TestOutputHelper?.WriteLine("PRISM_RAG_E2E_ADMIN_TOKEN is not set: the search index is not rebuilt, and is checked as restored with the database.");
        }

        var after = await EvaluateAsync(client, handbook);

        after.HitRate.Should().Be(before.HitRate);
        after.ReciprocalRank.Should().Be(before.ReciprocalRank);
        after.Ranked.Should().BeEquivalentTo(before.Ranked, options => options.WithStrictOrdering(), "retrieval answers exactly as before the loss");
    }

    // A dataset with the files uploaded and parsed; its id.
    private static async Task<string> DatasetAsync(PrismRagClient client, string name, IEnumerable<(string File, string Text)> files)
    {
        var dataset = (await Journey.SendAsync(client, HttpMethod.Post, "rag/v1/datasets", new { name })).GetProperty("id").GetString()!;
        using (var body = new MultipartFormDataContent())
        {
            foreach (var (file, text) in files)
            {
                body.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "files", file);
            }

            using var uploaded = await client.Http.PostAsync(new Uri($"rag/v1/datasets/{dataset}/documents?autoParse=true", UriKind.Relative), body, Cancellation);
            uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancellation));
        }

        await IndexedAsync(client, dataset, since: null);
        return dataset;
    }

    // Waits until every document of the dataset is indexed (and, with a moment given, was indexed again after it).
    private static async Task IndexedAsync(PrismRagClient client, string dataset, DateTimeOffset? since)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var documents = (await Journey.SendAsync(client, HttpMethod.Get, $"rag/v1/datasets/{dataset}/documents")).GetProperty("items").EnumerateArray().ToList();
            documents.Select(document => document.GetProperty("status").GetString()).Should().NotContain("failed");
            if (documents.Count > 0 && documents.All(document => document.GetProperty("status").GetString() == "succeeded"
                && (since is null || !document.TryGetProperty("updatedAt", out var updated) || updated.GetDateTimeOffset() >= since)))
            {
                return;
            }

            waited.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(5), "the documents are indexed in time");
            await Task.Delay(500, Cancellation);
        }
    }

    // admin search rebuild: the operation, followed to its end, and the documents it started indexed again.
    private static async Task RebuildAsync(PrismRagClient client, string dataset)
    {
        var started = await Journey.SendAsync(client, HttpMethod.Post, "rag/v1/admin/search/rebuild", new { datasetIds = Array.Empty<string>() });
        var operation = started.GetProperty("operationId").GetString();
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var state = await Journey.SendAsync(client, HttpMethod.Get, $"rag/v1/operations/{operation}");
            var status = state.GetProperty("status").GetString();
            status.Should().NotBe("failed", state.ToString());
            if (status == "succeeded")
            {
                using var result = JsonDocument.Parse(state.GetProperty("result").GetString()!);
                result.RootElement.GetProperty("documents").GetInt32().Should().BeGreaterThan(0, "the rebuild indexes the restored documents again");
                break;
            }

            waited.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(5));
            await Task.Delay(500, Cancellation);
        }

        await Task.Delay(TimeSpan.FromSeconds(2), Cancellation);
        await IndexedAsync(client, dataset, since: null);
    }

    // Each question of the corpus asked of the dataset: the ranked texts, and how well the passages were found.
    private static async Task<RetrievalSnapshot> EvaluateAsync(PrismRagClient client, string dataset)
    {
        var ranked = new List<IReadOnlyList<string>>();
        var (hits, reciprocal) = (0, 0.0);
        foreach (var (_, _, question, passage) in _corpus)
        {
            var answered = await Journey.SendAsync(client, HttpMethod.Post, "rag/v1/retrieval", new { question, datasets = new[] { dataset } });
            var texts = answered.GetProperty("chunks").EnumerateArray().Select(chunk => chunk.GetProperty("text").GetString()!).ToList();
            ranked.Add(texts);
            var rank = texts.FindIndex(text => text.Contains(passage, StringComparison.Ordinal)) + 1;
            hits += rank is > 0 and <= 3 ? 1 : 0;
            reciprocal += rank > 0 ? 1.0 / rank : 0;
        }

        return new RetrievalSnapshot(ranked, (double)hits / _corpus.Length, reciprocal / _corpus.Length);
    }
}
