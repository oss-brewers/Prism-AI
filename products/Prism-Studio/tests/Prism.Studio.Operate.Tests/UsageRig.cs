using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Apps;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Operate.Usage;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.3: usage over a ledger in memory (the fake model plane stands for Prism Gateway's) and the runs' links in memory. The seeded
/// ledger has runs of two apps, two versions of a design, a test, an evaluation, a run Studio has no link for, calls without a run, a model
/// without a price, and calls of another workspace.</summary>
internal sealed class UsageRig
{
    public static readonly WorkspaceId Acme = new("acme");

    public static readonly WorkspaceId Globex = new("globex");

    public static readonly Guid Support = Guid.Parse("0193f5a0-0000-7000-8000-000000000001");

    public static readonly Guid Triage = Guid.Parse("0193f5a0-0000-7000-8000-000000000002");

    public static readonly Guid Intake = Guid.Parse("0193f5a0-0000-7000-8000-000000000003");

    public static readonly Guid Ana = Guid.Parse("0193f5a0-0000-7000-8000-0000000000a1");

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));

    public FakeModelPlane Models { get; } = new FakeModelPlane()
        .AddModel(new ModelInfo("acme-ai/fast", "Chat"), pricePerThousandTokens: 0.002m)
        .AddModel(new ModelInfo("acme-ai/smart", "Chat"), pricePerThousandTokens: 0.01m)
        .AddModel(new ModelInfo("local/llama-4", "Chat"));

    public Links Runs { get; } = new();

    public People Directory { get; } = new();

    private int _calls;

    public static Principal Member(WorkspaceRole role, WorkspaceId? workspace = null) =>
        new Principal(workspace ?? Acme, "user:" + Ana.ToString("D"), PrincipalKind.User).WithPermissions(PermissionMap.For(role));

    public UsageService Service() => new([Models], new WorkspaceContext(), [Runs], [Directory], Time);

    public async Task<T> AsAsync<T>(WorkspaceRole role, Func<UsageService, Task<T>> act, WorkspaceId? workspace = null)
    {
        using (WorkspaceContext.Begin(Member(role, workspace), role))
        {
            return await act(Service());
        }
    }

    public Task<Result<UsageSumsView>> SumsAsync(string by, string? mode = null, WorkspaceRole role = WorkspaceRole.Admin) =>
        AsAsync(role, s => s.SumsAsync(new UsageQuery { By = by, Mode = mode }, Ct));

    public Task<Result<Page<UsageSumView>>> SeriesAsync(string? by = null, string? cursor = null, int? limit = null) =>
        AsAsync(WorkspaceRole.Admin, s => s.SeriesAsync(new UsageQuery { By = by, Cursor = cursor, Limit = limit }, Ct));

    /// <summary>Records one model call.</summary>
    public UsageRig Call(string model, long input, long output, string? run = null, WorkspaceId? workspace = null, string? user = null, string feature = "studio.agent",
        int daysAgo = 1, string? agent = null, string? session = null)
    {
        var price = model switch
        {
            "acme-ai/fast" => 0.002m,
            "acme-ai/smart" => 0.01m,
            _ => (decimal?)null,
        };
        var id = Interlocked.Increment(ref _calls);
        Models.RecordUsage(workspace ?? Acme, new UsageRecordView($"call-{id}", "Chat", model.Split('/')[0], model)
        {
            InputTokens = input,
            OutputTokens = output,
            Cost = price * (input + output) / 1000m,
            Currency = price is null ? null : "GBP",
            Feature = feature,
            OccurredAt = Time.GetUtcNow().AddDays(-daysAgo).AddMinutes(id - 60),
            RunId = run,
        }, new ModelTags { UserId = user, Agent = agent, SessionId = session });
        return this;
    }

    /// <summary>The ledger of the class's summary: 15 calls in acme, 2 in globex.</summary>
    public UsageRig Seed()
    {
        Runs.Add(new UsageRunFacts("run-a1") { App = Support, AppSlug = "support-chat", AppName = "Support chat", Design = Triage, DesignSlug = "triage", DesignName = "Triage", Version = 1 });
        Runs.Add(new UsageRunFacts("run-a2") { App = Support, AppSlug = "support-chat", AppName = "Support chat", Design = Triage, DesignSlug = "triage", DesignName = "Triage", Version = 2 });
        Runs.Add(new UsageRunFacts("run-b1") { App = Intake, AppSlug = "intake-api", AppName = "Intake API", Design = Intake, DesignSlug = "intake", DesignName = "Intake", Version = 3 });
        Runs.Add(new UsageRunFacts("run-t1") { Design = Triage, DesignSlug = "triage", DesignName = "Triage", Mode = RunMode.Test });
        Runs.Add(new UsageRunFacts("run-e1") { App = Support, AppSlug = "support-chat", AppName = "Support chat", Design = Triage, DesignSlug = "triage", DesignName = "Triage", Version = 2, Mode = RunMode.Evaluation });
        var ana = "user:" + Ana.ToString("D");
        Call("acme-ai/fast", 1000, 500, "run-a1", user: ana, daysAgo: 3, agent: "triage", session: "s-1")
            .Call("acme-ai/smart", 2000, 1000, "run-a1", user: ana, daysAgo: 3, agent: "triage", session: "s-1")
            .Call("local/llama-4", 4000, 2000, "run-a2", user: "user:bob", daysAgo: 2, agent: "triage")
            .Call("acme-ai/fast", 500, 500, "run-a2", user: "user:bob", daysAgo: 2, agent: "triage")
            .Call("acme-ai/smart", 300, 100, "run-b1", user: ana, daysAgo: 2, agent: "intake")
            .Call("acme-ai/smart", 300, 100, "run-b1", user: ana, daysAgo: 1, agent: "intake")
            .Call("acme-ai/fast", 800, 200, "run-t1", user: ana, daysAgo: 1, agent: "triage")
            .Call("local/llama-4", 100, 100, "run-t1", user: ana, daysAgo: 1, agent: "triage")
            .Call("acme-ai/fast", 1200, 300, "run-e1", daysAgo: 1, agent: "triage")
            .Call("acme-ai/fast", 700, 300, "run-gone", user: "user:bob", daysAgo: 1)
            .Call("acme-ai/smart", 100, 50, "run-gone", user: "user:bob", daysAgo: 1)
            .Call("acme-ai/fast", 50, 50, user: ana, feature: "studio.playground", daysAgo: 1)
            .Call("acme-ai/smart", 50, 50, user: ana, feature: "studio.playground", daysAgo: 0)
            .Call("local/llama-4", 20, 20, user: ana, feature: "studio.prompts.assist", daysAgo: 0)
            .Call("acme-ai/fast", 10, 10, feature: "studio.guardrails", daysAgo: 0)
            .Call("acme-ai/smart", 9000, 1000, "run-x", workspace: Globex, daysAgo: 1)
            .Call("local/llama-4", 9000, 1000, "run-y", workspace: Globex, daysAgo: 1);
        Directory.Add(new DirectoryPerson(Ana, "Ana Silva", "ana@example.com"));
        return this;
    }

    /// <summary>The ledger's own total for acme over the default period, summed by the plane without a dimension.</summary>
    public async Task<UsageSumRow> LedgerTotalAsync()
    {
        var rows = await Models.SumUsageAsync(Member(WorkspaceRole.Admin), new UsageSumRequest { From = Time.GetUtcNow().AddDays(-40), To = Time.GetUtcNow().AddMinutes(1) }, Ct);
        return rows.Single();
    }

    internal sealed class Links : IUsageRuns
    {
        private readonly Dictionary<string, UsageRunFacts> _runs = new(StringComparer.Ordinal);

        public int Calls { get; private set; }

        public int Largest { get; private set; }

        public void Add(UsageRunFacts facts) => _runs[facts.Run] = facts;

        public ValueTask<IReadOnlyDictionary<string, UsageRunFacts>> FindAsync(WorkspaceId workspace, IReadOnlyCollection<string> runs, CancellationToken ct)
        {
            runs.Count.Should().BeLessThanOrEqualTo(IUsageRuns.PageSize);
            Calls++;
            Largest = Math.Max(Largest, runs.Count);
            return ValueTask.FromResult<IReadOnlyDictionary<string, UsageRunFacts>>(runs.Where(_runs.ContainsKey).ToDictionary(r => r, r => _runs[r], StringComparer.Ordinal));
        }
    }

    internal sealed class People : IUserDirectory
    {
        private readonly Dictionary<Guid, DirectoryPerson> _people = [];

        public void Add(DirectoryPerson person) => _people[person.Id] = person;

        public ValueTask<IReadOnlyDictionary<Guid, DirectoryPerson>> FindAsync(IReadOnlyCollection<Guid> users, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyDictionary<Guid, DirectoryPerson>>(users.Where(_people.ContainsKey).ToDictionary(u => u, u => _people[u]));

        public ValueTask<DirectoryPerson?> FindByEmailAsync(string email, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_people.Values.FirstOrDefault(p => p.Email == email));
    }
}
