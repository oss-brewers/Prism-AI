using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Apps;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Kernel;
using Prism.Studio.Operate.Inbox;
using Prism.Studio.Planes;
using Prism.Studio.Publishing;
using Prism.Studio.Testing;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.2: an inbox over fake planes, with the run facts, the policy, the streams, the notifications and their email in memory.</summary>
internal sealed class InboxRig
{
    public static readonly WorkspaceId Acme = new("acme");

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero));

    public FakeAgentPlane Agents { get; }

    public FakeRunPlane Runs { get; }

    public Facts RunFacts { get; } = new();

    public Policies Policy { get; } = new();

    public InboxEvents Events { get; } = new();

    public Notifications Store { get; } = new();

    public Recipients People { get; } = new();

    public Jobs Queue { get; } = new();

    public Auditor Audit { get; } = new();

    public Changes Pending { get; } = new();

    public InboxSignals Signals { get; }

    public InboxRig()
    {
        Agents = new FakeAgentPlane(Time);
        Runs = new FakeRunPlane(Time);
        Signals = new InboxSignals(Events, Time, Store, People, Queue);
    }

    public static Principal Member(string subject, WorkspaceRole role = WorkspaceRole.Builder, params string[] groups) =>
        new Principal(Acme, subject, PrincipalKind.User) { Groups = groups }.WithPermissions(PermissionMap.For(role));

    public async Task<T> AsAsync<T>(Principal principal, Func<InboxService, Task<T>> act)
    {
        using (WorkspaceContext.Begin(principal, WorkspaceRole.Builder))
        {
            return await act(new InboxService(Agents, new WorkspaceContext(), Time, Runs, RunFacts, Policy, Signals, Audit));
        }
    }

    public Task<Result<InboxPage>> ListAsync(Principal principal, int limit = 50, string? cursor = null) =>
        AsAsync(principal, s => s.ListAsync(limit, Ct, [Pending], cursor));

    /// <summary>Starts a run of an agent as a person and moves the clock, so that items are raised one after another.</summary>
    public async Task<RunId> AgentAsync(FakeAgent agent, string run, string by = "user:ana", RunMode mode = RunMode.Live)
    {
        Agents.AddAgent(agent);
        var id = new RunId(run);
        await Agents.StartRunAsync(Member(by), new AgentRunStart(agent.Name, agent.Version, id), Ct);
        RunFacts.Add(new InboxRunFacts(id, RunComponent.Agents, run) { App = "support-chat", Design = agent.Name, Mode = mode, StartedBy = by });
        Time.Advance(TimeSpan.FromSeconds(1));
        return id;
    }

    /// <summary>Starts an instance of a flow as a person and moves the clock.</summary>
    public async Task<(RunId Run, string Instance)> FlowAsync(FakeWorkflow workflow, string run, string by = "user:ana", RunMode mode = RunMode.Live)
    {
        Runs.AddWorkflow(workflow);
        var id = new RunId(run);
        var started = await Runs.StartAsync(Member(by), new FlowRunStart(workflow.Name, workflow.Version, id), Ct);
        RunFacts.Add(new InboxRunFacts(id, RunComponent.Workflow, started.InstanceId) { App = "claims", Design = workflow.Name, Mode = mode, StartedBy = by });
        Time.Advance(TimeSpan.FromSeconds(1));
        return (id, started.InstanceId);
    }

    /// <summary>A job worker that sends the inbox's emails through the recording mail.</summary>
    public InboxMailWorker Mailer(Mail mail)
    {
        var services = new ServiceCollection().AddScoped<IInboxMail>(_ => mail).BuildServiceProvider();
        return new InboxMailWorker(Queue, Store, services.GetRequiredService<IServiceScopeFactory>(), Time, NullLogger<InboxMailWorker>.Instance);
    }

    internal sealed class Facts : IInboxRuns
    {
        private readonly ConcurrentDictionary<RunId, InboxRunFacts> _runs = new();

        public void Add(InboxRunFacts run) => _runs[run.Run] = run;

        public ValueTask<IReadOnlyDictionary<RunId, InboxRunFacts>> FindAsync(WorkspaceId workspace, IReadOnlyCollection<RunId> runs, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyDictionary<RunId, InboxRunFacts>>(runs.Where(_runs.ContainsKey).Distinct().ToDictionary(r => r, r => _runs[r]));
    }

    internal sealed class Policies : IPolicyReader
    {
        public WorkspacePolicy Current { get; set; } = new();

        public ValueTask<(WorkspacePolicy Policy, int Version)> GetWorkspacePolicyAsync(CancellationToken ct) => ValueTask.FromResult((Current, 1));

        public ValueTask<EffectivePolicy> GetEffectiveAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    internal sealed class Recipients : IInboxRecipients
    {
        public Dictionary<string, Guid[]> ByAssignee { get; } = new(StringComparer.Ordinal);

        public Guid[] Everyone { get; set; } = [];

        public ValueTask<IReadOnlyList<Guid>> ResolveAsync(WorkspaceId workspace, IReadOnlyList<string> assignees, string permission, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<Guid>>(assignees.Count == 0
                ? Everyone
                : [.. assignees.SelectMany(a => ByAssignee.GetValueOrDefault(a) ?? []).Distinct()]);
    }

    internal sealed class Notifications : INotificationStore
    {
        private readonly List<(Guid Id, WorkspaceId Workspace, Guid Person, InboxArrival Item, string Title, DateTimeOffset At)> _rows = [];
        private readonly HashSet<(WorkspaceId, Guid, string)> _done = [];
        private readonly HashSet<Guid> _read = [];
        private readonly Dictionary<(WorkspaceId, Guid), bool> _email = [];

        public IReadOnlyList<(Guid Person, string Item, string Title)> Rows
        {
            get
            {
                lock (_rows)
                {
                    return [.. _rows.Select(r => (r.Person, r.Item.Id, r.Title))];
                }
            }
        }

        public ValueTask<IReadOnlyList<Guid>> AddAsync(WorkspaceId workspace, InboxArrival item, string title, IReadOnlyCollection<Guid> people, DateTimeOffset at, CancellationToken ct)
        {
            lock (_rows)
            {
                var told = people.Distinct().Where(p => !_rows.Any(r => r.Workspace == workspace && r.Person == p && r.Item.Id == item.Id)).ToList();
                _rows.AddRange(told.Select(p => (Guid.NewGuid(), workspace, p, item, title, at)));
                return ValueTask.FromResult<IReadOnlyList<Guid>>(told);
            }
        }

        public ValueTask DoneAsync(WorkspaceId workspace, RunId run, string? item, DateTimeOffset at, CancellationToken ct)
        {
            lock (_rows)
            {
                foreach (var (Id, Workspace, Person, Item, Title, At) in _rows.Where(r => r.Workspace == workspace && (item is null ? r.Item.Run == run : r.Item.Id == item)))
                {
                    _done.Add((workspace, Person, Item.Id));
                }
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask<NotificationPage> ListAsync(WorkspaceId workspace, Guid person, int limit, CancellationToken ct)
        {
            lock (_rows)
            {
                var mine = _rows.Where(r => r.Workspace == workspace && r.Person == person).OrderByDescending(r => r.At).Take(limit)
                    .Select(r => new NotificationView(r.Id, r.Item.Id, r.Item.Run.Value, r.Item.Kind, r.Title, r.At)
                    {
                        Done = _done.Contains((workspace, person, r.Item.Id)),
                        ReadAt = _read.Contains(r.Id) ? r.At : null,
                    }).ToList();
                return ValueTask.FromResult(new NotificationPage(mine, mine.Count(n => n.ReadAt is null && !n.Done)));
            }
        }

        public ValueTask MarkReadAsync(WorkspaceId workspace, Guid person, IReadOnlyList<Guid>? ids, DateTimeOffset at, CancellationToken ct)
        {
            lock (_rows)
            {
                foreach (var (Id, Workspace, Person, Item, Title, At) in _rows.Where(r => r.Workspace == workspace && r.Person == person && (ids is null || ids.Contains(r.Id))))
                {
                    _read.Add(Id);
                }
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> EmailAllowedAsync(WorkspaceId workspace, Guid person, CancellationToken ct)
        {
            lock (_rows)
            {
                return ValueTask.FromResult(_email.GetValueOrDefault((workspace, person), true));
            }
        }

        public ValueTask SetEmailAsync(WorkspaceId workspace, Guid person, bool email, DateTimeOffset at, CancellationToken ct)
        {
            lock (_rows)
            {
                _email[(workspace, person)] = email;
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> StillWaitingAsync(WorkspaceId workspace, Guid person, string item, CancellationToken ct)
        {
            lock (_rows)
            {
                return ValueTask.FromResult(_rows.Any(r => r.Workspace == workspace && r.Person == person && r.Item.Id == item) && !_done.Contains((workspace, person, item)));
            }
        }

        public ValueTask<string> WorkspaceNameAsync(WorkspaceId workspace, CancellationToken ct) => ValueTask.FromResult("Acme support");
    }

    internal sealed class Jobs : IJobQueue
    {
        private readonly ConcurrentQueue<LeasedJob> _queued = new();

        public int Count => _queued.Count;

        public ValueTask<Guid> EnqueueAsync(JobRequest job, CancellationToken ct)
        {
            var id = Guid.NewGuid();
            _queued.Enqueue(new LeasedJob(id, Infrastructure.Tenancy.WorkspaceScope.CurrentWorkspace?.Value, job.Queue, job.Kind, job.Payload, 0, null, DateTimeOffset.MaxValue));
            return ValueTask.FromResult(id);
        }

        public ValueTask<IReadOnlyList<LeasedJob>> LeaseAsync(string queue, string worker, int limit, TimeSpan leaseFor, CancellationToken ct)
        {
            var taken = new List<LeasedJob>();
            while (taken.Count < limit && _queued.TryDequeue(out var job))
            {
                taken.Add(job);
            }

            return ValueTask.FromResult<IReadOnlyList<LeasedJob>>(taken);
        }

        public ValueTask<bool> RenewAsync(Guid job, string worker, TimeSpan leaseFor, CancellationToken ct) => ValueTask.FromResult(true);

        public ValueTask<bool> CompleteAsync(Guid job, string worker, CancellationToken ct) => ValueTask.FromResult(true);

        public ValueTask<bool> FailAsync(Guid job, string worker, DateTimeOffset? retryAt, CancellationToken ct) => ValueTask.FromResult(true);
    }

    internal sealed class Mail : IInboxMail
    {
        public ConcurrentQueue<(Guid User, string Workspace, string Title, string Path)> Sent { get; } = new();

        public Task<bool> SendAsync(Guid user, string workspaceName, string title, string inboxPath, CancellationToken cancellationToken)
        {
            Sent.Enqueue((user, workspaceName, title, inboxPath));
            return Task.FromResult(true);
        }
    }

    internal sealed class Auditor : IStudioAuditor
    {
        public ConcurrentQueue<AuditEntry> Entries { get; } = new();

        public ValueTask RecordAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct)
        {
            Entries.Enqueue(entry);
            return ValueTask.CompletedTask;
        }
    }

    internal sealed class Changes : IPendingChanges
    {
        public List<PendingChange> Items { get; } = [];

        public ValueTask<IReadOnlyList<PendingChange>> ListAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<PendingChange>>([.. Items]);

        public ValueTask<bool> HoldsAsync(Guid change, CancellationToken ct) => ValueTask.FromResult(Items.Any(i => i.Id == change));

        public ValueTask<Result<PendingChange>> DecideAsync(Guid change, bool approve, string? comment, CancellationToken ct)
        {
            var item = Items.Single(i => i.Id == change);
            Items.Remove(item);
            return ValueTask.FromResult<Result<PendingChange>>(item with { CanDecide = false });
        }
    }

    public static JsonElement Json(string text) => JsonElement.Parse(text);
}
