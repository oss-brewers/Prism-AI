using System.Globalization;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Approvals;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Lifecycle;
using Prism.Agents.Management;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;

namespace Prism.Agents.Tenancy;

/// <summary>Administers tenants (design 09, sections 2, 5 and 6): every member demands its permission through the authorisation gate first, and
/// every change is audited with the caller. A settings write is checked against the deployment by the narrowing rule and versioned by the store
/// with who wrote it and when. A tenant's life (suspension, deletion, export, the deletion of a run, a session or a user's data) is WP-3.10's:
/// <see cref="TenantDeletion"/>, <see cref="TenantExporter"/> and <see cref="DataEraser"/>.</summary>
/// <remarks>The audit record follows the store's write; the stores have no seam to put both in one transaction (WP-3.8's hand-off).</remarks>
internal sealed class TenantAdministration(IServiceProvider services, ITenantStore tenants, IAuditWriter audit, TenantSettingsProvider effective, AuthorizationGate gate,
    TimeProvider time) : ITenantAdministration
{
    private static readonly string[] QuotaFields = ["Quotas:ConcurrentRuns"];
    private readonly ILogger _logger = services.GetService<ILoggerFactory>()?.CreateLogger<TenantAdministration>() ?? (ILogger)NullLogger.Instance;

    /// <summary>The administration of a container's services.</summary>
    public static TenantAdministration Of(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new TenantAdministration(services, services.GetRequiredService<ITenantStore>(), services.GetRequiredService<IAuditWriter>(), PolicyServices.Of(services).Settings,
            CallerAccess.Of(services).Gate, services.GetRequiredService<TimeProvider>());
    }

    public async ValueTask<TenantRecord> CreateAsync(ClaimsPrincipal caller, TenantId tenant, NewTenant values, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(values);
        await DemandAsync(caller, tenant, Permissions.TenantsManage, ct);
        if (await tenants.GetAsync(tenant, ct) is { } existing)
        {
            return existing;
        }

        var record = await tenants.CreateAsync(tenant, values, ct);
        await audit.WriteAsync(tenant, Draft(caller, AuditActions.TenantCreate, tenant), ct);
        return record;
    }

    public async ValueTask<TenantSettingsVersion?> ReadSettingsAsync(ClaimsPrincipal caller, TenantId tenant, int? version, CancellationToken ct)
    {
        await DemandAsync(caller, tenant, Permissions.SettingsRead, ct);
        return await tenants.ReadSettingsAsync(tenant, version, ct);
    }

    public async ValueTask<TenantSettingsVersion> UpdateSettingsAsync(ClaimsPrincipal caller, TenantId tenant, TenantSettings settings, int expectedVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await DemandAsync(caller, tenant, Permissions.SettingsWrite, ct);
        var problems = SettingsNarrowing.Check(settings, effective.Deployment);
        if (problems.Count > 0)
        {
            var code = problems.Any(p => p.Code == AgentErrorCodes.SettingsExceedsDeployment) ? AgentErrorCodes.SettingsExceedsDeployment : problems[0].Code;
            throw new AgentException(AgentErrorCatalogue.Create(code,
                $"The settings of the tenant '{tenant}' were not written: {string.Join(' ', problems.Select(p => p.ToString()))}",
                metadata: new Dictionary<string, object?> { ["fields"] = problems.Select(p => p.Setting).ToArray() }));
        }

        if (await tenants.GetAsync(tenant, ct) is null)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
                $"The tenant '{tenant}' does not exist. Create it with CreateAsync before writing its settings."));
        }

        var before = expectedVersion > 0 ? await tenants.ReadSettingsAsync(tenant, expectedVersion, ct) : null;
        if (!Equals(before?.Settings.Approvals ?? new TenantApprovalPolicy(), settings.Approvals ?? new TenantApprovalPolicy()))
        {
            // The approval policy is written under its own permission (WP-4.9), whichever operation carries it.
            await DemandAsync(caller, tenant, Permissions.PolicyWrite, ct);
            Validate(tenant, settings.Approvals ?? new TenantApprovalPolicy());
        }

        var written = await tenants.WriteSettingsAsync(tenant, settings, expectedVersion, Actor(caller), ct);
        var changed = SettingsNarrowing.ChangedFields(before?.Settings, settings);
        await audit.WriteAsync(tenant, Draft(caller, AuditActions.SettingsChange, tenant) with
        {
            Details = new Dictionary<string, string>
            {
                ["fields"] = string.Join(',', changed),
                ["version"] = Text(written.Version),
            },
        }, ct);
        return written;
    }

    public async ValueTask<TenantSettingsVersion> UpdateApprovalPolicyAsync(ClaimsPrincipal caller, TenantId tenant, TenantApprovalPolicy policy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(policy);
        await DemandAsync(caller, tenant, Permissions.PolicyWrite, ct);
        Validate(tenant, policy);
        var record = await RequireAsync(tenant, ct);
        var before = record.SettingsVersion > 0 ? (await tenants.ReadSettingsAsync(tenant, record.SettingsVersion, ct))?.Settings : null;
        var previous = before?.Approvals ?? new TenantApprovalPolicy();

        // A new version of the settings with the policy replaced and every other setting as it was; a concurrent change is refused with
        // settings.version_conflict, as any stale write is.
        var written = await tenants.WriteSettingsAsync(tenant, (before ?? new TenantSettings()) with { Approvals = policy }, record.SettingsVersion, Actor(caller), ct);
        var subjects = policy.Rules.Select(r => r.Subject).Union(previous.Rules.Select(r => r.Subject), StringComparer.Ordinal)
            .Where(subject => !Equals(policy.Rules.FirstOrDefault(r => r.Subject == subject), previous.Rules.FirstOrDefault(r => r.Subject == subject)))
            .Order(StringComparer.Ordinal);
        await audit.WriteAsync(tenant, Draft(caller, AuditActions.PolicyChange, tenant) with
        {
            Details = new Dictionary<string, string>
            {
                ["subjects"] = string.Join(',', subjects),
                ["version"] = Text(written.Version),
            },
        }, ct);
        return written;
    }

    // A tenant's approval policy names each subject once, by tool or by risk class, with a quorum and an expiry that are positive.
    private static void Validate(TenantId tenant, TenantApprovalPolicy policy)
    {
        var problems = new List<string>();
        foreach (var rule in policy.Rules)
        {
            if (rule is null || !(rule.Subject.StartsWith("tool:", StringComparison.Ordinal) && rule.Subject.Length > 5
                || rule.Subject is "risk:read_only" or "risk:state_changing" or "risk:destructive"))
            {
                problems.Add($"'{rule?.Subject}' is not a subject: write tool:<name>, or risk:read_only, risk:state_changing or risk:destructive.");
                continue;
            }

            if (rule.RequiredApprovers is < 1 || rule.ExpiresAfter is { } expiry && expiry <= TimeSpan.Zero)
            {
                problems.Add($"The rule for '{rule.Subject}' needs a quorum of at least one and an expiry after zero.");
            }

            if (rule.Assignees.Any(string.IsNullOrWhiteSpace))
            {
                problems.Add($"The rule for '{rule.Subject}' names an empty approver.");
            }
        }

        problems.AddRange(policy.Rules.Where(r => r is not null).GroupBy(r => r.Subject, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => $"'{g.Key}' has more than one rule."));
        if (problems.Count > 0)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ApprovalRuleInvalid,
                $"The approval policy of the tenant '{tenant}' was not written: {string.Join(' ', problems)}"));
        }
    }

    public async ValueTask<IReadOnlyList<QuotaLimit>> ReadQuotasAsync(ClaimsPrincipal caller, TenantId tenant, CancellationToken ct)
    {
        await DemandAsync(caller, tenant, Permissions.SettingsRead, ct);
        return await tenants.ReadQuotasAsync(tenant, ct);
    }

    public async ValueTask UpdateQuotasAsync(ClaimsPrincipal caller, TenantId tenant, IReadOnlyList<QuotaLimit> limits, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(limits);
        await DemandAsync(caller, tenant, Permissions.SettingsWrite, ct);
        if (limits.FirstOrDefault(l => l is null || l.Limit < 0 || !Enum.IsDefined(l.Kind)) is { } bad || limits.Any(l => l is null))
        {
            throw new ArgumentException("Every limit names a quota and is zero or more.", nameof(limits));
        }

        await RequireAsync(tenant, ct);

        // A tenant's limit can never exceed the deployment's ceiling (WP-9.4, R-3): a tenant administrator holds settings.write for changes within
        // it, and a request above it is refused whole and audited as denied, so that an attempt to widen the deployment leaves a trace.
        if (effective.Deployment.ConcurrentRunsCeiling is { } ceiling && limits.FirstOrDefault(l => l.Kind == QuotaKind.ConcurrentRuns && l.Limit > ceiling) is { } above)
        {
            await audit.WriteAsync(tenant, Draft(caller, AuditActions.QuotaChange, tenant) with
            {
                Outcome = AuditOutcomes.Denied,
                Details = new Dictionary<string, string>
                {
                    ["quotas"] = nameof(QuotaKind.ConcurrentRuns),
                    ["requested"] = Text(above.Limit),
                    ["ceiling"] = Text(ceiling),
                    ["code"] = AgentErrorCodes.SettingsExceedsDeployment,
                },
            }, ct);
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.SettingsExceedsDeployment,
                $"The quotas of the tenant '{tenant}' were not written: a limit of {Text(above.Limit)} concurrent runs is above the deployment's ceiling of {Text(ceiling)} " +
                $"({PrismAgentsOptions.SectionName}:Quotas:MaxConcurrentRuns, else DefaultConcurrentRuns). Ask for {Text(ceiling)} or fewer, or have the operator raise the ceiling.",
                metadata: new Dictionary<string, object?> { ["fields"] = QuotaFields, ["limit"] = above.Limit, ["ceiling"] = (long)ceiling }));
        }

        var before = (await tenants.ReadQuotasAsync(tenant, ct)).ToDictionary(l => l.Kind, l => l.Limit);
        var changed = new List<string>();
        foreach (var limit in limits)
        {
            await tenants.WriteQuotaAsync(tenant, limit, ct);
            if (!before.TryGetValue(limit.Kind, out var old) || old != limit.Limit)
            {
                changed.Add(limit.Kind.ToString());
            }
        }

        await audit.WriteAsync(tenant, Draft(caller, AuditActions.QuotaChange, tenant) with
        {
            Details = new Dictionary<string, string> { ["quotas"] = string.Join(',', changed) },
        }, ct);
    }

    public async ValueTask SuspendAsync(ClaimsPrincipal caller, TenantId tenant, string reason, CancellationToken ct)
    {
        await DemandAsync(caller, tenant, Permissions.TenantsManage, ct);
        var record = await RequireAsync(tenant, ct);
        if (record.Status is TenantStatus.Deleting or TenantStatus.Deleted)
        {
            throw Errors.Deleting(tenant, "is being deleted; suspending it changes nothing");
        }

        await tenants.SetStatusAsync(tenant, TenantStatus.Suspended, ct);

        // Every run in flight is suspended through the run host; the stepper also stops a run of a suspended tenant at its next step, so a run
        // that an approval wakes during the suspension stops too (design 09, section 5).
        var suspended = 0;
        if (services.GetService<IRunHost>() is { } host && host.Descriptor.Capabilities.HasFlag(RunHostCapabilities.OperatorSuspend))
        {
            foreach (var run in (await new DataEraser(services).AllAsync(tenant, new RunQuery(), ct)).Where(r => !r.IsTerminal && r.Status != RunStatus.Suspended))
            {
                try
                {
                    await host.SuspendAsync(tenant, run.Id, reason, ct);
                    suspended++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _logger.LogDebug(exception, "The run {Run} of the suspended tenant {Tenant} was not suspended by its host; it stops at its next step.", run.Id, tenant);
                }
            }
        }

        await audit.WriteAsync(tenant, Draft(caller, AuditActions.TenantSuspend, tenant) with
        {
            Details = new Dictionary<string, string> { ["runs"] = Text(suspended) },
        }, ct);
    }

    public async ValueTask ResumeAsync(ClaimsPrincipal caller, TenantId tenant, CancellationToken ct)
    {
        await DemandAsync(caller, tenant, Permissions.TenantsManage, ct);
        var record = await RequireAsync(tenant, ct);
        if (record.Status is TenantStatus.Deleting or TenantStatus.Deleted)
        {
            throw Errors.Deleting(tenant, "is being deleted; withdraw the deletion to resume it");
        }

        await tenants.SetStatusAsync(tenant, TenantStatus.Active, ct);
        var resumed = 0;
        if (services.GetService<IRunHost>() is { } host && host.Descriptor.Capabilities.HasFlag(RunHostCapabilities.OperatorSuspend))
        {
            foreach (var run in await new DataEraser(services).AllAsync(tenant, new RunQuery { Status = RunStatus.Suspended }, ct))
            {
                try
                {
                    await host.ResumeAsync(tenant, run.Id, "The tenant was resumed.", ct);
                    resumed++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _logger.LogWarning(exception, "The suspended run {Run} of the resumed tenant {Tenant} could not be resumed by its host.", run.Id, tenant);
                }
            }
        }

        await audit.WriteAsync(tenant, Draft(caller, AuditActions.TenantResume, tenant) with
        {
            Details = new Dictionary<string, string> { ["runs"] = Text(resumed) },
        }, ct);
    }

    public async ValueTask<OperationId> RequestDeletionAsync(ClaimsPrincipal caller, TenantId tenant, CancellationToken ct)
    {
        await DemandAsync(caller, tenant, Permissions.TenantsManage, ct);
        var deletion = new TenantDeletion(services);
        if (await deletion.OpenAsync(tenant, ct) is { } requested)
        {
            // A deletion already requested is the same operation, and is not requested, nor audited, again.
            return requested.Id;
        }

        var operation = await deletion.RequestAsync(tenant, Actor(caller), ct);
        await audit.WriteAsync(tenant, Draft(caller, AuditActions.TenantDelete, tenant) with
        {
            Details = new Dictionary<string, string>
            {
                ["phase"] = "requested",
                ["operation"] = operation.Id.Value,
                ["not_before"] = operation.NotBefore?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
                ["deadline"] = operation.Deadline?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
            },
        }, ct);
        return operation.Id;
    }

    public async ValueTask WithdrawDeletionAsync(ClaimsPrincipal caller, TenantId tenant, CancellationToken ct)
    {
        await DemandAsync(caller, tenant, Permissions.TenantsManage, ct);
        var operation = await new TenantDeletion(services).WithdrawAsync(tenant, ct);
        await audit.WriteAsync(tenant, Draft(caller, AuditActions.TenantDelete, tenant) with
        {
            Details = new Dictionary<string, string> { ["phase"] = "withdrawn", ["operation"] = operation.Id.Value },
        }, ct);
    }

    public async ValueTask<OperationRecord?> GetOperationAsync(ClaimsPrincipal caller, TenantId tenant, OperationId operation, CancellationToken ct)
    {
        await DemandAsync(caller, tenant, Permissions.TenantsManage, ct);
        return await services.GetRequiredService<ITenantDataStore>().GetOperationAsync(tenant, operation, ct);
    }

    public async ValueTask<OperationId> ExportAsync(ClaimsPrincipal caller, TenantId tenant, Stream destination, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(destination);
        await DemandAsync(caller, tenant, Permissions.TenantsExport, ct);
        await RequireAsync(tenant, ct);
        var counts = await new TenantExporter(services).WriteAsync(tenant, destination, ct);
        var id = await CompletedAsync(caller, tenant, OperationKind.TenantExport, null, counts.ToDictionary(c => c.Key, c => Text(c.Value), StringComparer.Ordinal), ct);
        await audit.WriteAsync(tenant, Draft(caller, AuditActions.TenantExport, tenant) with
        {
            Details = new Dictionary<string, string>
            {
                ["operation"] = id.Value,
                ["records"] = Text(counts.Values.Sum()),
                ["files"] = Text(counts.GetValueOrDefault("files.ndjson")),
            },
        }, ct);
        return id;
    }

    public async ValueTask DeleteRunAsync(ClaimsPrincipal caller, TenantId tenant, RunId run, CancellationToken ct)
    {
        // The tenant is the caller's argument, not resolved from the caller, so the permission in the tenant is demanded before the run is
        // looked up: a caller without it is refused the same way whether the run exists or not, and learns nothing of another tenant's runs
        // (WP-9.4). Then not found before forbidden for the run itself (design 09, section 6).
        await DemandAsync(caller, tenant, Permissions.DataDelete, ct);
        var record = await services.GetRequiredService<IRunStore>().GetAsync(tenant, run, ct) ?? throw CallerAccess.NotFound(run);
        await gate.DemandAsync(Caller(caller), tenant, Permissions.DataDelete, ResourceRef.Run(run), ct);
        var eraser = new DataEraser(services);
        var tree = await eraser.AllAsync(tenant, new RunQuery { RootRun = record.RootRun }, ct);
        if (!record.IsTerminal || tree.Any(r => !r.IsTerminal && r.Depth > record.Depth))
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotEnded, $"The run '{run}' has not ended, or a run it started has not; cancel it before deleting it."));
        }

        var removed = await eraser.EraseRunAsync(tenant, record, withDescendants: true, ct);
        await audit.WriteAsync(tenant, Draft(caller, AuditActions.DataDelete, tenant) with
        {
            TargetKind = "run",
            TargetId = run.Value,
            Run = run,
            Details = new Dictionary<string, string> { ["runs"] = Text(removed) },
        }, ct);
    }

    public async ValueTask<OperationId> DeleteSessionAsync(ClaimsPrincipal caller, TenantId tenant, SessionId session, CancellationToken ct)
    {
        Refuse(tenant);
        await gate.DemandAsync(Caller(caller), tenant, Permissions.DataDelete, ResourceRef.Session(session), ct);
        var eraser = new DataEraser(services);
        if ((await eraser.AllAsync(tenant, new RunQuery { Session = session }, ct)).FirstOrDefault(r => !r.IsTerminal) is { } live)
        {
            throw Sessions.SessionAdmission.Busy(live.Id, session);
        }

        var runs = await eraser.EraseSessionAsync(tenant, session, ct);
        var id = await CompletedAsync(caller, tenant, OperationKind.SessionDeletion, session.Value,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["runs"] = Text(runs) }, ct);
        await audit.WriteAsync(tenant, Draft(caller, AuditActions.DataDelete, tenant) with
        {
            TargetKind = "session",
            TargetId = session.Value,
            Details = new Dictionary<string, string> { ["operation"] = id.Value, ["runs"] = Text(runs) },
        }, ct);
        return id;
    }

    public async ValueTask<OperationId> DeleteUserDataAsync(ClaimsPrincipal caller, TenantId tenant, UserId user, CancellationToken ct)
    {
        Refuse(tenant);
        await gate.DemandAsync(Caller(caller), tenant, Permissions.DataDelete, new ResourceRef("user", user.Value), ct);
        await RefuseLiveRunsAsync(tenant, user, ct);
        var (sessions, runs, erasers) = await new DataEraser(services).EraseUserAsync(tenant, user, ct);
        var progress = new Dictionary<string, string>(StringComparer.Ordinal) { ["sessions"] = Text(sessions), ["runs"] = Text(runs), ["erasers"] = Text(erasers) };
        var id = await CompletedAsync(caller, tenant, OperationKind.UserMemoryDeletion, user.Value, progress, ct);
        await audit.WriteAsync(tenant, Draft(caller, AuditActions.DataDelete, tenant) with
        {
            TargetKind = "user",
            TargetId = user.Value,
            Details = new Dictionary<string, string>(progress, StringComparer.Ordinal) { ["operation"] = id.Value, ["scope"] = "data" },
        }, ct);
        return id;
    }

    public async ValueTask<OperationId> DeleteUserMemoryAsync(ClaimsPrincipal caller, TenantId tenant, UserId user, CancellationToken ct)
    {
        Refuse(tenant);
        await gate.DemandAsync(Caller(caller), tenant, Permissions.DataDelete, new ResourceRef("user", user.Value), ct);
        var erasers = await new DataEraser(services).EraseMemoryAsync(tenant, user, ct);
        var id = await CompletedAsync(caller, tenant, OperationKind.UserMemoryDeletion, user.Value,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["erasers"] = Text(erasers) }, ct);
        await audit.WriteAsync(tenant, Draft(caller, AuditActions.DataDelete, tenant) with
        {
            TargetKind = "user",
            TargetId = user.Value,
            Details = new Dictionary<string, string> { ["operation"] = id.Value, ["scope"] = "memory", ["erasers"] = Text(erasers) },
        }, ct);
        return id;
    }

    public ValueTask<Page<TenantRecord>> ListTenantsAsync(ClaimsPrincipal caller, TenantQuery query, CancellationToken ct) =>
        ManagementAccess.Of(services).ListTenantsAsync(caller, query, ct);

    /// <summary>Who a caller is, as an audit record and a settings version name it: the subject, the name identifier, or the name.</summary>
    internal static string Actor(ClaimsPrincipal? caller) =>
        caller?.FindFirst("sub")?.Value ?? caller?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? caller?.Identity?.Name ?? "anonymous";

    private async ValueTask DemandAsync(ClaimsPrincipal caller, TenantId tenant, string permission, CancellationToken ct)
    {
        Refuse(tenant);
        await gate.DemandAsync(Caller(caller), tenant, permission, null, ct);
    }

    private async ValueTask<TenantRecord> RequireAsync(TenantId tenant, CancellationToken ct) =>
        await tenants.GetAsync(tenant, ct) ?? throw Errors.TenantNotFound(tenant);

    // A user whose run is in flight is not deleted under it: the run would write again what was deleted.
    private async ValueTask RefuseLiveRunsAsync(TenantId tenant, UserId user, CancellationToken ct)
    {
        var data = services.GetRequiredService<ITenantDataStore>();
        var runs = services.GetRequiredService<IRunStore>();
        foreach (var id in await data.ListRunsOfUserAsync(tenant, user, Page<RunRecord>.MaxSize, ct))
        {
            if (await runs.GetAsync(tenant, id, ct) is { IsTerminal: false } live)
            {
                throw Sessions.SessionAdmission.Busy(live.Id, live.Session);
            }
        }
    }

    private async ValueTask<OperationId> CompletedAsync(ClaimsPrincipal caller, TenantId tenant, OperationKind kind, string? target, IReadOnlyDictionary<string, string> progress,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var operation = await services.GetRequiredService<ITenantDataStore>().CreateOperationAsync(tenant, new NewOperation
        {
            Id = OperationId.New(time),
            Kind = kind,
            Target = target,
            State = OperationState.Completed,
            Progress = progress,
            RequestedBy = Actor(caller),
            RequestedAt = now,
        }, ct);
        return operation.Id;
    }

    private AuditRecordDraft Draft(ClaimsPrincipal caller, string action, TenantId tenant) => new()
    {
        ActorKind = AuditActorKinds.User,
        ActorId = Actor(caller),
        Action = action,
        TargetKind = "tenant",
        TargetId = tenant.Value,
        Outcome = AuditOutcomes.Succeeded,
        At = time.GetUtcNow(),
    };

    private static ClaimsPrincipal Caller(ClaimsPrincipal caller) => caller ?? throw new ArgumentNullException(nameof(caller));

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static void Refuse(TenantId tenant)
    {
        if (tenant == TenantId.System || string.IsNullOrEmpty(tenant.Value))
        {
            throw new ArgumentException("The tenant is reserved or empty; administration acts on a tenant of the host.", nameof(tenant));
        }
    }
}
