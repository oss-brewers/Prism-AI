using System.Globalization;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Orchestration;

/// <summary>One budget for a tree of runs (design 04, sections 6 and 10.1; ORC-4). A child reserves from what its parent has left when it
/// starts: its limits for tokens, cost and active time are that reservation, so it spends against it and cannot spend more. While it runs it
/// holds the whole reservation; when it has ended it holds what its own tree spent, and the rest returns to its parent. What a run has left is
/// its limit, less what it spent itself (from the journal: its committed steps and the step in flight), less what its children hold. The root
/// is the top of the tree, so no run of the tree obtains what the root does not have, however the work is divided.</summary>
/// <remarks>
/// <para>Nothing of the budget is kept in memory: it is computed from the tree's run records and journals each time, so that it is the same
/// after a resume, on any instance, as before a crash. The reservation is a conditional write on the root's run record
/// (<see cref="NewRun.ExpectedTreeVersion"/>), in the transaction that creates the child: two children that start at once cannot both reserve
/// what the tree has once, since the second finds the tree changed and computes its reservation again.</para>
/// <para>Active time is the root's clock, and it is not summed over the tree: a child runs inside its parent's step, whose time is the parent's
/// active time already, and the parent's step is cancelled when the parent's time runs out, which cancels the child. A child's
/// <see cref="RunLimits.MaxActiveTime"/> is therefore what its parent has left when it starts, and no more.</para>
/// </remarks>
internal sealed class TreeBudget(IRunStore runs, IStepJournal journal)
{
    /// <summary>How many times a reservation is computed again when the tree changed under it, before the start fails.</summary>
    internal const int MaxAttempts = 16;

    /// <summary>The budget of a run before its next step (WP-1.7's <see cref="RunBudget"/>), with what its children hold counted as spent. A
    /// root that has started no child reads nothing more than its record.</summary>
    /// <param name="run">The run's record.</param>
    /// <param name="ct">Cancels the reads.</param>
    /// <returns>The budget.</returns>
    public async ValueTask<RunBudget> BudgetAsync(RunRecord run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var budget = RunBudget.Of(run);
        if (run.ParentRun is null && run.TreeVersion == 0)
        {
            return budget;
        }

        var held = (await ReadAsync(run.Tenant, run.RootRun, ct)).HeldByChildren(run.Id);
        return budget with { TokensUsed = budget.TokensUsed + held.Tokens, CostUsed = budget.CostUsed + held.Cost };
    }

    /// <summary>Reads a tree: every run of it, with what each spent itself, from its record and the step it has in flight.</summary>
    /// <param name="tenant">The tree's tenant.</param>
    /// <param name="root">The tree's root.</param>
    /// <param name="ct">Cancels the reads.</param>
    /// <returns>The tree.</returns>
    public async ValueTask<TreeView> ReadAsync(TenantId tenant, RunId root, CancellationToken ct)
    {
        var records = new List<RunRecord>();
        string? cursor = null;
        do
        {
            var page = await runs.ListAsync(tenant, new RunQuery { RootRun = root, Limit = Page<RunRecord>.MaxSize, Cursor = cursor }, ct);
            records.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        var own = new Dictionary<RunId, TreeSpend>();
        foreach (var record in records)
        {
            own[record.Id] = await OwnAsync(record, ct);
        }

        return new TreeView(root, records, own);
    }

    /// <summary>Creates the child that a parent's call starts, with its reservation from the tree's budget as its limits, after the checks of
    /// <see cref="TreeLimits"/>; or finds the child that the same call started before.</summary>
    /// <param name="parent">The parent's record.</param>
    /// <param name="child">The child to create: its identifier, agent and input. Its lineage, limits and session values are set here.</param>
    /// <param name="asked">The limits the child would have on its own: its definition's.</param>
    /// <param name="ct">Cancels the start.</param>
    /// <returns>The child, or the refusal that the parent's model reads.</returns>
    public async ValueTask<ChildStart> StartChildAsync(RunRecord parent, NewRun child, RunLimits asked, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentException.ThrowIfNullOrEmpty(child.ParentCallId);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var tree = await ReadAsync(parent.Tenant, parent.RootRun, ct);
            if (tree.Find(child.Id) is { } existing)
            {
                return ChildStart.Found(existing);
            }

            var current = tree.Find(parent.Id) ?? throw new InvalidOperationException($"The tenant '{parent.Tenant}' has no run '{parent.Id}'.");
            if (current.IsTerminal)
            {
                throw new InvalidOperationException($"The run '{parent.Id}' has ended; it starts no child.");
            }

            var lineage = RunLineage.Of(current).Child(child.Id, child.ParentCallId);
            if (TreeLimits.Check(tree.Root, lineage, tree.Count) is { } refusal)
            {
                return ChildStart.Refused(refusal);
            }

            var (limits, error) = tree.Reserve(current, asked);
            if (error is not null)
            {
                return ChildStart.Refused(error);
            }

            var admission = await runs.CreateAsync(parent.Tenant, child with
            {
                RootRun = lineage.Root,
                ParentRun = current.Id,
                Depth = lineage.Depth,
                User = lineage.User,
                SessionDefaults = child.SessionDefaults with { User = lineage.User },
                Limits = limits!,
                DryRun = current.DryRun,
                TraceParent = current.TraceParent,
                Mode = current.Mode,
                ConcurrentRunLimit = null,
                ExpectedTreeVersion = tree.Root.TreeVersion,
            }, ct);
            switch (admission.Outcome)
            {
                case RunAdmissionOutcome.Created:
                    return ChildStart.Created(admission.Run!);
                case RunAdmissionOutcome.Existing:
                    return ChildStart.Found(admission.Run!);
                case RunAdmissionOutcome.TreeChanged:
                    continue;
                case RunAdmissionOutcome.SessionBusy:
                    return ChildStart.Refused(Sessions.SessionAdmission.Busy(admission.Run?.Id, child.Session).Error);
                default:
                    throw new InvalidOperationException($"The child run '{child.Id}' could not be created: {admission.Outcome}.");
            }
        }

        throw new InvalidOperationException($"The child run '{child.Id}' could not reserve its budget: its tree kept changing ({MaxAttempts} attempts).");
    }

    // What a run spent itself: its committed steps, and the response of the step it has in flight, which is spent though not yet committed.
    private async ValueTask<TreeSpend> OwnAsync(RunRecord run, CancellationToken ct)
    {
        var spend = new TreeSpend(run.InputTokens + run.OutputTokens, run.Cost ?? 0);
        if ((await journal.ReadAsync(run.Tenant, run.Id, run.NextStep, ct)).Step is { Response.Usage: { } usage })
        {
            spend += new TreeSpend((usage.InputTokens ?? 0) + (usage.OutputTokens ?? 0), usage.Cost ?? 0);
        }

        return spend;
    }
}

/// <summary>Tokens and cost, as a tree counts them.</summary>
/// <param name="Tokens">Input and output tokens.</param>
/// <param name="Cost">The cost.</param>
internal readonly record struct TreeSpend(long Tokens, decimal Cost)
{
    public static TreeSpend operator +(TreeSpend left, TreeSpend right) => new(left.Tokens + right.Tokens, left.Cost + right.Cost);
}

/// <summary>A tree of runs as read at one moment, with what each run spent itself.</summary>
internal sealed class TreeView
{
    private readonly Dictionary<RunId, RunRecord> _runs;
    private readonly ILookup<RunId, RunRecord> _children;
    private readonly IReadOnlyDictionary<RunId, TreeSpend> _own;

    public TreeView(RunId root, IReadOnlyList<RunRecord> runs, IReadOnlyDictionary<RunId, TreeSpend> own)
    {
        _runs = runs.ToDictionary(r => r.Id);
        _children = runs.Where(r => r.ParentRun is not null).ToLookup(r => r.ParentRun!.Value);
        _own = own;
        Root = _runs.GetValueOrDefault(root) ?? throw new InvalidOperationException($"The tree of the run '{root}' has no root.");
    }

    /// <summary>The root's record.</summary>
    public RunRecord Root { get; }

    /// <summary>The runs of the tree, the root included.</summary>
    public int Count => _runs.Count;

    /// <summary>The runs of the tree.</summary>
    public IEnumerable<RunRecord> Runs => _runs.Values;

    public RunRecord? Find(RunId run) => _runs.GetValueOrDefault(run);

    /// <summary>The runs that a run started.</summary>
    public IEnumerable<RunRecord> ChildrenOf(RunId run) => _children[run];

    /// <summary>Every run beneath a run, the deepest first.</summary>
    public IEnumerable<RunRecord> DescendantsOf(RunId run)
    {
        foreach (var child in _children[run])
        {
            foreach (var descendant in DescendantsOf(child.Id))
            {
                yield return descendant;
            }

            yield return child;
        }
    }

    /// <summary>What a run spent itself.</summary>
    public TreeSpend Own(RunId run) => _own.GetValueOrDefault(run);

    /// <summary>What a run and every run beneath it hold: its own spending and its children's holdings.</summary>
    public TreeSpend Subtree(RunId run) => Own(run) + HeldByChildren(run);

    /// <summary>What the children of a run hold of its budget.</summary>
    public TreeSpend HeldByChildren(RunId run) => _children[run].Aggregate(default(TreeSpend), (sum, child) => sum + Holding(child));

    /// <summary>What a child holds of its parent's budget: the whole reservation while it runs, what its own tree spent once it has ended.</summary>
    public TreeSpend Holding(RunRecord child)
    {
        var spent = Subtree(child.Id);
        return child.IsTerminal
            ? spent
            : new TreeSpend(Math.Max(child.Limits.MaxTokens, spent.Tokens), Math.Max(child.Limits.MaxCost ?? spent.Cost, spent.Cost));
    }

    /// <summary>The reservation of a child of a parent: the limits it asks for, narrowed to what the parent has left of tokens, cost and active
    /// time; or the budget's error when the parent has nothing left of one.</summary>
    /// <param name="parent">The parent's record.</param>
    /// <param name="asked">The limits the child would have on its own.</param>
    /// <returns>The child's limits, or the error.</returns>
    public (RunLimits? Limits, AgentError? Error) Reserve(RunRecord parent, RunLimits asked)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(asked);
        var used = Subtree(parent.Id);
        var tokens = parent.Limits.MaxTokens - used.Tokens;
        if (tokens <= 0)
        {
            return (null, AgentErrorCatalogue.Create(AgentErrorCodes.RunTokenBudget, string.Create(CultureInfo.InvariantCulture,
                $"The agent cannot be started: the run '{parent.Id}' and the agents it started have used {used.Tokens} of its {parent.Limits.MaxTokens} tokens (MaxTokens).")));
        }

        var cost = asked.MaxCost;
        if (parent.Limits.MaxCost is { } maxCost)
        {
            var left = maxCost - used.Cost;
            if (left <= 0)
            {
                return (null, AgentErrorCatalogue.Create(AgentErrorCodes.RunCostBudget, string.Create(CultureInfo.InvariantCulture,
                    $"The agent cannot be started: the run '{parent.Id}' and the agents it started have spent {used.Cost} of its cost budget of {maxCost} (MaxCost).")));
            }

            cost = Math.Min(asked.MaxCost ?? left, left);
        }

        var time = parent.Limits.MaxActiveTime - parent.ActiveTime;
        if (time <= TimeSpan.Zero)
        {
            return (null, AgentErrorCatalogue.Create(AgentErrorCodes.RunTimeLimit, string.Create(CultureInfo.InvariantCulture,
                $"The agent cannot be started: the run '{parent.Id}' has used its active time of {parent.Limits.MaxActiveTime:c} (MaxActiveTime).")));
        }

        return (asked with
        {
            MaxTokens = Math.Min(asked.MaxTokens, tokens),
            MaxCost = cost,
            MaxActiveTime = asked.MaxActiveTime < time ? asked.MaxActiveTime : time,
        }, null);
    }
}

/// <summary>The start of a child run: created, found because the same call started it before, or refused with the error that the parent's model
/// reads.</summary>
/// <param name="Run">The child's record; null when refused.</param>
/// <param name="IsNew">Whether this start created it.</param>
/// <param name="Error">The refusal: <c>run.depth_limit</c>, <c>run.agent_limit</c>, or the budget's.</param>
internal sealed record ChildStart(RunRecord? Run, bool IsNew, AgentError? Error)
{
    public static ChildStart Created(RunRecord run) => new(run, true, null);

    public static ChildStart Found(RunRecord run) => new(run, false, null);

    public static ChildStart Refused(AgentError error) => new(null, false, error);
}
