using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Prism.Studio.E2E.Tests.Deployment;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests.Suites;

/// <summary>T12.5, <c>ChaosSuite</c> (requirements, section 9.2; L11, section 7): against the Standard profile, an instance of either role is
/// killed at random (SIGKILL, never a graceful stop) and started again, one at a time, while drafts are saved, designs published, runs started
/// and their approvals decided, for <c>PRISM_STUDIO_CHAOS_MINUTES</c> (5 by default; an hour for the release, T12.7). Afterwards the invariants
/// are checked: every save the server acknowledged is the draft or was followed by a later save that reached it (STU-REL-1; that an
/// unacknowledged save is kept and offered again is the client's, <c>draftSync.test.ts</c>); every version holds every artefact it names, and
/// every acknowledged publication is a version (STU-REL-2); every run whose start was acknowledged completes, with its one effect carried out
/// once (STU-REL-5). The seed of the run's choices is in its evidence, so a failure can be replayed with <c>PRISM_STUDIO_CHAOS_SEED</c>.</summary>
[Trait("Category", "Deployment")]
public sealed class ChaosSuite
{
    private static readonly string[] Instances = ["studio-1", "studio-2", "runtime-1", "runtime-2"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TimeSpan Duration => TimeSpan.FromMinutes(
        double.TryParse(Environment.GetEnvironmentVariable("PRISM_STUDIO_CHAOS_MINUTES"), NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes) ? minutes : 5);

    [Fact]
    public async Task Instances_killed_at_random_during_saves_publications_runs_and_waits_lose_nothing_committed()
    {
        var seed = int.TryParse(Environment.GetEnvironmentVariable("PRISM_STUDIO_CHAOS_SEED"), CultureInfo.InvariantCulture, out var given) ? given : Environment.TickCount;
        var random = new Random(seed);
        await using var deployment = await StandardDeployment.StartAsync("pst-chaos", Ct);
        using var member = deployment.Client(timeout: TimeSpan.FromSeconds(30));
        using var app = deployment.Client(DeploymentJourney.AppKey, TimeSpan.FromSeconds(30));
        var drafts = await StandardDeployment.DesignAsync(member, "chaos-drafts", "drafts", "flow", Ct);
        var publications = await StandardDeployment.DesignAsync(member, "chaos-publish", "published", "flow", Ct);

        var log = new ConcurrentQueue<string>();
        var saves = new SaveLedger();
        var published = new ConcurrentBag<int>();
        var runs = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        var kills = new List<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(Duration);

        var workers = new[]
        {
            Loop(() => SaveOnceAsync(member, drafts, saves), log, stop.Token),
            Loop(() => PublishOnceAsync(member, publications, published), log, stop.Token),
            Loop(() => StartOnceAsync(app, runs), log, stop.Token),
            Loop(() => ApproveWaitingAsync(member, runs), log, stop.Token),
        };

        // One instance at a time, killed and started again, every 15 to 40 seconds.
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(random.Next(15, 40)), stop.Token);
                var instance = Instances[random.Next(Instances.Length)];
                kills.Add($"{DateTimeOffset.UtcNow:HH:mm:ss} {instance}");
                await deployment.Project.ContainerAsync("kill", instance, Ct);
                await Task.Delay(TimeSpan.FromSeconds(random.Next(1, 6)), Ct);
                var (started, output) = await deployment.Project.ContainerAsync("start", instance, Ct);
                started.Should().Be(0, output);
                await deployment.Project.WaitHealthyAsync(instance, Ct);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !Ct.IsCancellationRequested)
        {
        }

        await Task.WhenAll(workers);
        foreach (var instance in Instances)
        {
            await deployment.Project.WaitHealthyAsync(instance, Ct);
        }

        // STU-REL-5: every acknowledged run completes once its approval is decided, and its order is cancelled once.
        var settle = DateTimeOffset.UtcNow.AddMinutes(5);
        var unfinished = runs.Keys.ToList();
        while (unfinished.Count > 0 && DateTimeOffset.UtcNow < settle)
        {
            await ApproveWaitingAsync(member, runs);
            var still = new List<string>();
            foreach (var run in unfinished)
            {
                var status = await StatusAsync(member, run);
                if (status is not ("completed" or "failed" or "cancelled"))
                {
                    still.Add(run);
                }
                else if (status != "completed")
                {
                    log.Enqueue($"run {run} ended {status}");
                }
            }

            unfinished = still;
            if (unfinished.Count > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), Ct);
            }
        }

        var statuses = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var run in runs.Keys)
        {
            statuses[run] = await StatusAsync(member, run);
        }

        var cancelled = deployment.Model.Cancelled.GroupBy(o => o, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var effectsWrong = runs.Values.Where(order => cancelled.GetValueOrDefault(order) != 1).Select(o => $"{o}: {cancelled.GetValueOrDefault(o)}").ToList();

        // STU-REL-1: the draft is the last acknowledged save, or a later save that was sent and whose answer was lost.
        var (_, draft) = await StandardDeployment.SendAsync(member, HttpMethod.Get, $"{drafts}/draft", null, Ct);
        var held = SaveLedger.NumberOf(draft.GetProperty("document"));
        var draftHolds = held is { } number && (number == saves.LastAcknowledged || (number > saves.LastAcknowledged && saves.Sent.Contains(number)));

        // STU-REL-2: no version without an artefact it names; every acknowledged publication is a version.
        var missingArtefacts = long.Parse(await deployment.Project.SqlAsync("""
            SELECT count(*) FROM prism_studio.design_versions v CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(v.artefacts) = 'array' THEN v.artefacts ELSE '[]' END) e
             WHERE NOT EXISTS (SELECT 1 FROM prism_studio.published_artefacts a WHERE a.workspace_id = v.workspace_id AND a.kind = lower(e->>'kind')
                                  AND a.name = e->>'name' AND a.version = e->>'version')
            """, Ct), CultureInfo.InvariantCulture);
        var namedArtefacts = long.Parse(await deployment.Project.SqlAsync(
            "SELECT count(*) FROM prism_studio.design_versions v CROSS JOIN LATERAL jsonb_array_elements(v.artefacts) e WHERE jsonb_typeof(v.artefacts) = 'array'", Ct),
            CultureInfo.InvariantCulture);
        var versions = (await deployment.Project.SqlAsync(
                "SELECT v.number FROM prism_studio.design_versions v JOIN prism_studio.designs d ON d.id = v.design_id WHERE d.slug = 'published' ORDER BY v.number", Ct))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToHashSet();
        var lostPublications = published.Where(n => !versions.Contains(n)).ToList();

        var evidence = new
        {
            profile = "standard",
            minutes = Duration.TotalMinutes,
            seed,
            kills,
            saves = new { acknowledged = saves.AcknowledgedCount, lastAcknowledged = saves.LastAcknowledged, draftHolds = held, unacknowledged = saves.Sent.Count - saves.AcknowledgedCount },
            publications = new { acknowledged = published.Count, versions = versions.Count, lost = lostPublications, artefactsNamed = namedArtefacts, artefactsMissing = missingArtefacts },
            runs = new
            {
                acknowledged = runs.Count,
                completed = statuses.Count(s => s.Value == "completed"),
                notCompleted = statuses.Where(s => s.Value != "completed").Select(s => $"{s.Key}: {s.Value}").ToList(),
                effectsNotOnce = effectsWrong,
            },
            refusals = log.Take(50).ToList(),
        };
        RequirementEvidence.Write("STU-REL-1", nameof(ChaosSuite), evidence);
        RequirementEvidence.Write("STU-REL-2", nameof(ChaosSuite), evidence);
        RequirementEvidence.Write("STU-REL-5", nameof(ChaosSuite), evidence);
        TestContext.Current.TestOutputHelper?.WriteLine(JsonSerializer.Serialize(evidence));

        kills.Should().NotBeEmpty("the suite killed instances while the work went on");
        saves.AcknowledgedCount.Should().BeGreaterThan(0);
        draftHolds.Should().BeTrue($"the draft holds save {held}, and the last acknowledged was {saves.LastAcknowledged} (STU-REL-1)");
        namedArtefacts.Should().BeGreaterThan(0);
        missingArtefacts.Should().Be(0, "no version names an artefact that is not there (STU-REL-2)");
        lostPublications.Should().BeEmpty("every acknowledged publication is a version (STU-REL-2)");
        published.Should().NotBeEmpty();
        runs.Should().NotBeEmpty();
        statuses.Where(s => s.Value != "completed").Select(s => $"{s.Key}: {s.Value}").Should().BeEmpty("every acknowledged run completes (STU-REL-5)");
        effectsWrong.Should().BeEmpty("each run's order is cancelled exactly once (STU-REL-5)");
    }

    /// <summary>Runs one step of work again and again until the stop; a failure is recorded and the loop goes on, as a client would.</summary>
    private static Task Loop(Func<Task> step, ConcurrentQueue<string> log, CancellationToken stop) => Task.Run(async () =>
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await step();
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException or JsonException or InvalidOperationException
                                                  or KeyNotFoundException)
            {
                log.Enqueue($"{DateTimeOffset.UtcNow:HH:mm:ss} {exception.GetType().Name}: {exception.Message}");
                await Task.Delay(500, CancellationToken.None);
            }

            await Task.Delay(200, CancellationToken.None);
        }
    }, CancellationToken.None);

    /// <summary>What the saver sent and what the server acknowledged; the document of save <c>n</c> holds <c>save n</c> in its first step.</summary>
    private sealed class SaveLedger
    {
        private int _next;

        public int LastAcknowledged { get; set; }

        public int AcknowledgedCount { get; set; }

        public HashSet<int> Sent { get; } = [];

        public int Next() => ++_next;

        public static int? NumberOf(JsonElement document)
        {
            foreach (var node in document.GetProperty("nodes").EnumerateArray())
            {
                if (node.GetProperty("id").GetString() == "m1")
                {
                    var text = node.GetProperty("config").GetProperty("text").GetString()!;
                    return int.Parse(text.Split(' ')[1], CultureInfo.InvariantCulture);
                }
            }

            return null;
        }
    }

    private static async Task SaveOnceAsync(HttpClient member, string design, SaveLedger saves)
    {
        var (read, draft) = await StandardDeployment.SendAsync(member, HttpMethod.Get, $"{design}/draft", null, Ct);
        if (read != HttpStatusCode.OK)
        {
            return;
        }

        var number = saves.Next();
        saves.Sent.Add(number);
        var (saved, _) = await StandardDeployment.SendAsync(member, HttpMethod.Put, $"{design}/draft",
            new { baseHash = draft.GetProperty("documentHash").GetString(), document = StandardDeployment.Flow(3, $"save {number}") }, Ct);
        if (saved == HttpStatusCode.OK)
        {
            saves.LastAcknowledged = number;
            saves.AcknowledgedCount++;
        }
    }

    private static int _round;

    private static async Task PublishOnceAsync(HttpClient member, string design, ConcurrentBag<int> published)
    {
        var round = Interlocked.Increment(ref _round);
        var (read, draft) = await StandardDeployment.SendAsync(member, HttpMethod.Get, $"{design}/draft", null, Ct);
        if (read != HttpStatusCode.OK)
        {
            return;
        }

        var (saved, result) = await StandardDeployment.SendAsync(member, HttpMethod.Put, $"{design}/draft",
            new { baseHash = draft.GetProperty("documentHash").GetString(), document = StandardDeployment.Flow(20, $"round {round}") }, Ct);
        if (saved != HttpStatusCode.OK)
        {
            return;
        }

        var (status, view) = await StandardDeployment.SendAsync(member, HttpMethod.Post, $"{design}:publish", new { draftHash = result.GetProperty("documentHash").GetString() }, Ct);
        if (status == HttpStatusCode.Created)
        {
            published.Add(view.GetProperty("version").GetProperty("number").GetInt32());
        }

        await Task.Delay(1000, CancellationToken.None);
    }

    private static int _order;

    private static async Task StartOnceAsync(HttpClient app, ConcurrentDictionary<string, string> runs)
    {
        var order = $"C-{Interlocked.Increment(ref _order):0000}";
        var (status, body) = await StandardDeployment.SendAsync(app, HttpMethod.Post, "apps/orders/runs", new { input = new { text = $"Please cancel order {order}." } }, Ct);
        if (status == HttpStatusCode.Accepted)
        {
            runs[body.GetProperty("run").GetProperty("id").GetString()!] = order;
        }

        await Task.Delay(1500, CancellationToken.None);
    }

    private static async Task ApproveWaitingAsync(HttpClient member, ConcurrentDictionary<string, string> runs)
    {
        var (status, inbox) = await StandardDeployment.SendAsync(member, HttpMethod.Get, "inbox", null, Ct);
        if (status != HttpStatusCode.OK)
        {
            return;
        }

        foreach (var item in inbox.GetProperty("items").EnumerateArray())
        {
            if (item.GetProperty("runId").GetString() is { } run && runs.ContainsKey(run) && item.GetProperty("canDecide").GetBoolean())
            {
                await StandardDeployment.SendAsync(member, HttpMethod.Post, $"inbox/{item.GetProperty("id").GetString()}/decision", new { decision = "approve" }, Ct);
            }
        }

        await Task.Delay(1000, CancellationToken.None);
    }

    private static async Task<string?> StatusAsync(HttpClient client, string run)
    {
        try
        {
            var (status, body) = await StandardDeployment.SendAsync(client, HttpMethod.Get, $"runs/{run}", null, Ct);
            return status == HttpStatusCode.OK ? body.GetProperty("status").GetString() : $"({(int)status})";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return "(unreachable)";
        }
    }
}
