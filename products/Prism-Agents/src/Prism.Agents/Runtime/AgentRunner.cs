using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Definition;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Hosting.InProcess;
using Prism.Agents.Runs;
using Prism.Agents.Sessions;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Gateway;

namespace Prism.Agents.Runtime;

/// <summary>Starts runs (design 04, section 4; AGT-14, AGT-4, TEN-2). Admission does its checks in order and refuses with the first that
/// fails, before anything exists: the tenant is resolved, it is active, the agent's version exists, the tenant may use its tools and models,
/// the input suits the models, and the limits are within the ceilings. The run, its session and its input are then created in one transaction
/// that applies the quota on concurrent runs, and the run is started on the run host (step 7), whose run identifier is its idempotency key. A
/// start whose idempotency key was seen returns the first run. The handle's events and completion are the run host's, and its result is built
/// from the journal (WP-1.8, WP-1.9).</summary>
internal sealed class AgentRunner(IAgentCatalog catalog, ITenantResolver resolver, ITenantStore tenants, IRunStore runs, IOptions<PrismAgentsOptions> options,
    TimeProvider time, IServiceProvider services) : IAgentRunner
{
    public async ValueTask<RunHandle> StartAsync(RunRequest request, CancellationToken ct)
    {
        var (record, start) = await AdmitAsync(request, ct);
        HoldTokens(record, request);
        if (start is not null)
        {
            await StartOnHostAsync(record, start, ct);
        }

        return Handle(record);
    }

    public async ValueTask<RunResult> RunAsync(RunRequest request, CancellationToken ct)
    {
        var handle = await StartAsync(request, ct);
        return await handle.WaitAsync(ct);
    }

    public async IAsyncEnumerable<RunEvent> RunStreamingAsync(RunRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var (record, start) = await AdmitAsync(request, ct);
        HoldTokens(record, request);
        var host = services.GetRequiredService<IRunHost>();

        // The in-process host is followed before the run starts, so that no delta of its first step is missed (design 04, section 7.2); another
        // host is read from its first stored event once the run has started.
        var events = host is InProcessRunHost inProcess ? inProcess.Follow(record.Tenant, record.Id, ct) : null;
        if (start is not null)
        {
            try
            {
                await StartOnHostAsync(record, start, ct);
            }
            catch when (events is not null)
            {
                await host.EraseAsync(record.Tenant, record.Id, CancellationToken.None);
                throw;
            }
        }

        events ??= Events(host, record, ct);
        await foreach (var e in events.WithCancellation(ct))
        {
            // The run's own events; those of the runs it starts are its tree's, read with RunHandle.TreeEvents (WP-7.1).
            if (e.Event.Run == record.Id)
            {
                yield return e.Event;
            }
        }
    }

    public async ValueTask<RunHandle> AttachAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        var record = await runs.GetAsync(tenant, run, ct)
            ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotFound, $"The tenant '{tenant}' has no run '{run}'."));
        return Handle(record);
    }

    private static async IAsyncEnumerable<RunHostEvent> Events(IRunHost host, RunRecord record, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var e in host.ReadEventsAsync(record.Tenant, record.Id, 0, follow: true, ct))
        {
            yield return e;
        }
    }

    // The tokens the request carried for other services, held in memory for the run while this process has it (design 07, section 6.3); never
    // written anywhere. A run that has already ended holds none.
    private void HoldTokens(RunRecord record, RunRequest request)
    {
        if (request.UserTokens.Count > 0 && !record.IsTerminal)
        {
            (services.GetService<Security.IRunTokens>() as Security.RunUserTokens)?.Hold(record.Tenant, record.Id, request.UserTokens);
        }
    }

    private RunHandle Handle(RunRecord record)
    {
        var host = services.GetRequiredService<IRunHost>();
        var results = new RunResultBuilder(runs, services.GetRequiredService<IStepJournal>(), services.GetRequiredService<ISessionStore>(), host)
        {
            Sources = services.GetService<Knowledge.ISourceRegistries>(),
        };
        return new RunHandle(record.Id, record.Tenant, record.Session, host, ct => results.BuildAsync(record.Tenant, record.Id, ct), time);
    }

    // A queued start waits for the run that holds the session to end. That run may have been created by another start that has not yet started it
    // on the run host, which then knows nothing of it, and its handle has no result to give (run.not_ended): the wait looks again, briefly, until
    // the host has it. A holder that never reaches its host (its start was lost between the two) leaves the session busy, and the start is
    // refused as session.busy rather than left waiting.
    private async ValueTask WaitForHolderAsync(RunRecord holder, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await Handle(holder).WaitAsync(ct);
                return;
            }
            catch (AgentException e) when (e.Error.Code == AgentErrorCodes.RunNotEnded && attempt < HolderLookups)
            {
                await Task.Delay(HolderLookupInterval, ct);
            }
            catch (AgentException e) when (e.Error.Code == AgentErrorCodes.RunNotEnded)
            {
                throw SessionAdmission.Busy(holder.Id, holder.Session);
            }
        }
    }

    // How long a queued start looks for a holder to reach its host: real time, since the holder's start runs on another thread whatever the
    // host's clock says (2,000 looks, 5 ms apart: about ten seconds).
    private const int HolderLookups = 2_000;

    private static readonly TimeSpan HolderLookupInterval = TimeSpan.FromMilliseconds(5);

    // 7. The start on the run host; the run identifier is its idempotency key (design 04, section 4). A refusal ends the run, which exists, with
    // host.start_refused, and is thrown as a refusal of the start.
    private async ValueTask StartOnHostAsync(RunRecord record, RunHostStartRequest start, CancellationToken ct)
    {
        try
        {
            await services.GetRequiredService<IRunHost>().StartAsync(start, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var error = AgentErrorCatalogue.Create(AgentErrorCodes.HostStartRefused, $"The run host refused to start the run '{record.Id}': {exception.Message}");
            await new RunEnder(runs, services.GetRequiredService<IStepJournal>(), time)
                .EndAsync(record.Tenant, record.Id, new Hosting.RunCompletion { Status = RunStatus.Failed, Reason = RunEndReason.HostFailed, Error = error }, null, CancellationToken.None);
            throw new RunRefusedException(error, exception);
        }
    }

    // Steps 1 to 6 of admission: the run record, and the start to hand the run host; no start for a run that an earlier start created and that
    // has left Pending, since its host has it.
    private async ValueTask<(RunRecord Record, RunHostStartRequest? Start)> AdmitAsync(RunRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Agent))
        {
            throw new ArgumentException("A run request names an agent.", nameof(request));
        }

        // 1. The tenant (TEN-2); the one the host's own code names, where it names one (design 08, section 7).
        var tenant = request.Tenant
            ?? await resolver.ResolveAsync(new TenantResolutionContext(request.Caller, services) { Headers = request.Headers }, ct)
            ?? throw await UnresolvedAsync(request, ct);
        var requestHash = RunRequestHasher.Compute(request);
        if (request.IdempotencyKey is { } key && await runs.FindByIdempotencyKeyAsync(tenant, key, ct) is { } seen)
        {
            return (SameRequest(seen, requestHash), StartOf(seen, request));
        }

        // 2. Its status and settings (TEN-5, TEN-8).
        // The settings in effect, narrowed to the deployment's (design 09, section 2); a store that cannot be read refuses (section 10).
        var settings = await ReadSettingsAsync(tenant, ct);
        var record = settings.Record;
        if (record is { Status: not TenantStatus.Active })
        {
            throw Refuse(AgentErrorCodes.TenantSuspended, $"The tenant '{tenant}' is {record.Status.ToString().ToLowerInvariant()}; it starts no run.");
        }

        // 3. The agent's version, and the tenant's policy on its tools and models. A request that names the agent its session began with goes to
        // the agent that holds the session's conversation after a handoff (design 04, section 10.3; WP-7.3).
        var agent = await FindAgentAsync(request with { Agent = await HolderAsync(request, tenant, ct) }, tenant, ct);
        var definition = agent.Definition;
        if (settings.Settings.Tools is { } policy && definition.Tools.FirstOrDefault(t => !policy.Permits(t.Descriptor)) is { } forbidden)
        {
            throw Refuse(AgentErrorCodes.PolicyNotPermitted,
                $"The tenant '{tenant}' does not permit the tool '{forbidden.Name}' ({forbidden.Descriptor.Risk}) of the agent '{agent.Name}'.");
        }

        var route = await ResolveModelsAsync(definition, tenant, ct);

        // 4. The input (AGT-11): each part that goes to a model suits every model of the route, its size and its media type (WP-1.11).
        var allowUri = settings.Settings.AllowUriInput;
        if (InputPartValidator.Check(request.Input, route?.Models, options.Value.Files, agent.Name, allowUri) is { } refused)
        {
            throw new RunRefusedException(refused);
        }

        // 5. The limits (AGT-4).
        var ceiling = RunLimits.FromOptions(options.Value.Limits.Ceiling);
        if (settings.Settings.LimitCeiling is { } tenantCeiling)
        {
            ceiling = ceiling.NarrowTo(tenantCeiling);
        }

        var limits = definition.Limits.NarrowTo(ceiling);
        if (request.Limits is { } asked)
        {
            var problems = RunLimitsRules.Check(asked, ceiling, "Limits").ToList();
            if (problems.Count > 0)
            {
                throw Refuse(problems[0].Code, string.Join(' ', problems.Select(p => p.ToString())));
            }

            limits = asked;
        }

        // The session's rules (design 07, section 2): an expired session cannot be continued, another user's needs sessions.continue_any, and one
        // run at a time advances a session; a request that queues waits here for the run that holds it.
        await new SessionAdmission(services, services.GetRequiredService<ISessionStore>(), runs, time)
            .CheckAsync(tenant, request, (holder, c) => WaitForHolderAsync(holder, c), ct);

        // 6. The run, its session and its input, under the quota on concurrent runs (TEN-6): the tenant's limit, else the deployment's default; a
        // tenant already over a quota of Prism Gateway's is refused first (GWY-6; WP-3.4).
        var quotas = new ConcurrentRunQuota(tenants, options, time, services,
            services.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger(typeof(ConcurrentRunQuota).FullName!));
        try
        {
            await quotas.CheckGatewayAsync(tenant, ct);
        }
        catch (RunRefusedException over) when (over.Error.Code == AgentErrorCodes.QuotaExceeded)
        {
            Diagnostics.AgentMetrics.Of(services).QuotaRefused(tenant, over.Error.Metadata?.GetValueOrDefault("quota") as string ?? "unknown");
            throw;
        }

        var limit = await quotas.LimitAsync(tenant, ct);
        var now = time.GetUtcNow();
        var run = request.Run ?? RunId.New(time);
        var session = request.Session ?? SessionId.New(time);

        // The before-run hooks (design 04, section 8; WP-1.10), once admission's checks have passed and before the run and its input are
        // written: a change is the input that is stored and that every step reads, and a retried start, which returns the first run above,
        // never asks them again. A veto ends the run that is created with hook.vetoed, and the start is refused.
        var (input, vetoed) = await BeforeRunAsync(request, definition, agent.Name, route, tenant, run, session, allowUri, ct);

        // The input guardrails (design 06, section 9; WP-2.8), after the before-run hooks and before anything of the run is written, so before any
        // model call: a change is the input that is stored; a block refuses the start with guardrail.blocked and keeps nothing.
        if (vetoed is null)
        {
            input = await Guardrails.InputGuardrailCheck.ApplyAsync(services, tenant, run, definition, input, request.User, ct);
        }

        // A part of the input above 64 KiB goes to the file store, and the stored input keeps a reference (design 04, section 9.2): history never
        // carries a document body. The files are the run's and its session's; a start that keeps no run of its own removes them.
        IReadOnlyList<FileId> inputFiles = [];
        var fileStore = services.GetService<IFileStore>();
        if (fileStore is not null)
        {
            try
            {
                (input, inputFiles) = await InputPartFiles.StoreAsync(fileStore, tenant, run, session, input, now, ct);
            }
            catch (AgentException storeRefused) when (storeRefused.Error.Code is AgentErrorCodes.FileLimitExceeded or AgentErrorCodes.FileMediaTypeNotAllowed)
            {
                throw new RunRefusedException(storeRefused.Error, storeRefused);
            }
        }

        // The session is the run's alone (ExclusiveSession): the store checks, in the transaction that creates the run, that no other run of the
        // session has not ended, which closes the window between the check above and the creation. A start that lost that race is refused with
        // session.busy, or, when it queues, waits for the run that holds the session and tries again.
        RunAdmission admission;
        try
        {
            while (true)
            {
                admission = await CreateAsync(tenant, new NewRun
                {
                    Id = run,
                    Session = session,
                    SessionDefaults = new NewSession { User = request.User?.Id, EntryAgent = agent.Name, CreatedAt = now, ExpiresAt = SessionAdmission.ExpiryOf(options.Value, now, settings.Settings.Retention?.Sessions) },
                    User = request.User?.Id,
                    AgentName = agent.Name,
                    AgentVersion = agent.Version,
                    ConfigHash = agent.ConfigHash,
                    IdempotencyKey = request.IdempotencyKey,
                    RequestHash = requestHash,
                    SettingsVersion = settings.Version == 0 ? null : settings.Version,
                    Limits = limits,
                    DryRun = request.DryRun,
                    Mode = request.Mode,
                    Input = [.. input.Select((message, i) => NewMessage.From(message, now, run, step: null, ordinal: i))],
                    ConcurrentRunLimit = limit,
                    CreatedAt = now,
                    ExclusiveSession = true,

                    // The caller's trace, which every segment of the run joins (design 11, section 2; SUITE-OBS-1; WP-8.1).
                    TraceParent = Diagnostics.AgentSpans.CurrentTraceParent(),
                }, limits, ct);
                if (admission.Outcome != RunAdmissionOutcome.SessionBusy)
                {
                    break;
                }

                if (request.WhenSessionBusy != SessionBusyBehavior.Queue)
                {
                    throw SessionAdmission.Busy(admission.Run?.Id, session);
                }

                if (admission.Run is { } holder)
                {
                    await WaitForHolderAsync(holder, ct);
                }

                await new SessionAdmission(services, services.GetRequiredService<ISessionStore>(), runs, time)
                    .CheckAsync(tenant, request with { Session = session }, (other, c) => WaitForHolderAsync(other, c), ct);
                now = time.GetUtcNow();
            }
        }
        catch when (inputFiles.Count > 0)
        {
            await InputPartFiles.DeleteAsync(fileStore!, tenant, inputFiles, CancellationToken.None);
            throw;
        }

        // The input of a run that another start created, or of a start the quota refused, is not kept: its files go.
        if (admission.Outcome != RunAdmissionOutcome.Created && inputFiles.Count > 0)
        {
            await InputPartFiles.DeleteAsync(fileStore!, tenant, inputFiles, CancellationToken.None);
        }

        if (admission.Outcome == RunAdmissionOutcome.Created)
        {
            Diagnostics.AgentMetrics.Of(services).RunStarted(tenant, agent.Name);
            quotas.Admitted(tenant, admission.ActiveRuns, limit);
            if (vetoed is not null)
            {
                throw await VetoAsync(tenant, run, vetoed);
            }
        }

        return admission.Outcome switch
        {
            RunAdmissionOutcome.Created or RunAdmissionOutcome.Existing => (admission.Run!, StartOf(admission.Run!, request)),
            RunAdmissionOutcome.IdempotencyConflict => throw Conflict(),
            _ => throw QuotaRefusal(tenant, admission.ActiveRuns, limit),
        };
    }

    // A run started inside a workflow of agents that has a tree (WP-7.4) is a child of the workflow's root: it records the workflow as its parent
    // and reserves from the workflow's one budget (design 04, section 10.4; ORC-3, ORC-4). Any other run is a root of its own.
    private async ValueTask<RunAdmission> CreateAsync(TenantId tenant, NewRun run, RunLimits limits, CancellationToken ct)
    {
        if (Framework.AgentWorkflowTree.Current is not { } tree || tree.Tenant != tenant)
        {
            return await runs.CreateAsync(tenant, run, ct);
        }

        var root = await runs.GetAsync(tenant, tree.Root, ct) ?? throw new InvalidOperationException($"The workflow's root run '{tree.Root}' is gone.");
        var start = await new Orchestration.TreeBudget(runs, services.GetRequiredService<IStepJournal>())
            .StartChildAsync(root, run with { ParentCallId = run.Id.Value }, limits, ct);
        return start.Error switch
        {
            { Code: AgentErrorCodes.SessionBusy } => new RunAdmission(RunAdmissionOutcome.SessionBusy, null, 0),
            { } refused => throw new RunRefusedException(refused),
            _ => new RunAdmission(start.IsNew ? RunAdmissionOutcome.Created : RunAdmissionOutcome.Existing, start.Run, 0),
        };
    }

    // A start refused by the quota on concurrent runs, counted (design 11, section 3; WP-8.1).
    private RunRefusedException QuotaRefusal(TenantId tenant, int used, int? limit)
    {
        Diagnostics.AgentMetrics.Of(services).QuotaRefused(tenant, ConcurrentRunQuota.Name);
        return ConcurrentRunQuota.Refusal(tenant, used, limit);
    }

    private static RunRecord SameRequest(RunRecord seen, string requestHash) =>
        string.Equals(seen.RequestHash, requestHash, StringComparison.Ordinal) ? seen : throw Conflict();

    private static RunHostStartRequest? StartOf(RunRecord run, RunRequest request) =>
        run.Status == RunStatus.Pending
            ? new RunHostStartRequest(run.Id, run.Tenant, run.AgentName, run.AgentVersion, request.User?.Id.ToString() ?? TenantAdministration.Actor(request.Caller), request.Mode, run.TraceParent)
            : null;

    private static RunRefusedException Conflict() =>
        Refuse(AgentErrorCodes.RunIdempotencyConflict, "The idempotency key was used for another request: another agent, input or setting. Use a new key for a new request.");

    private static RunRefusedException Refuse(string code, string message) => new(AgentErrorCatalogue.Create(code, message));

    private async ValueTask<EffectiveTenantSettings> ReadSettingsAsync(TenantId tenant, CancellationToken ct)
    {
        try
        {
            return await PolicyServices.Of(services).Settings.GetAsync(tenant, version: null, ct);
        }
        catch (AgentException exception) when (exception.Error.Code == AgentErrorCodes.TenantUnavailable)
        {
            throw new RunRefusedException(exception.Error, exception);
        }
    }

    // A call with no tenant is refused, and audited in the system chain, which holds what belongs to no tenant (design 09, sections 1 and 8.2).
    // The refusal stands when the audit record cannot be written; the failure travels with it.
    private async ValueTask<RunRefusedException> UnresolvedAsync(RunRequest request, CancellationToken ct)
    {
        const string Message = "The tenant of the call could not be resolved. Register an ITenantResolver, or make the host single-tenant with o => o.Tenancy.SingleTenant().";
        try
        {
            await services.GetRequiredService<IAuditStore>().AppendAsync(TenantId.System, new AuditRecordDraft
            {
                ActorKind = "user",
                ActorId = TenantAdministration.Actor(request.Caller),
                Action = AgentErrorCodes.TenantUnresolved,
                TargetKind = "agent",
                TargetId = request.Agent,
                Outcome = "denied",
                At = time.GetUtcNow(),
            }, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.TenantUnresolved, Message), exception);
        }

        return Refuse(AgentErrorCodes.TenantUnresolved, Message);
    }

    // The before-run hooks of the agent and the deployment, on the request's input. A changed input is checked as the request's was (step 4).
    private async ValueTask<(IReadOnlyList<ChatMessage> Input, string? Veto)> BeforeRunAsync(RunRequest request, AgentDefinition definition, string agent,
        ResolvedRoute? route, TenantId tenant, RunId run, SessionId session, bool allowUri, CancellationToken ct)
    {
        var hooks = Hooks.HookPipeline.For(definition, services);
        if (!hooks.HasRunHooks)
        {
            return (request.Input, null);
        }

        var outcome = await hooks.BeforeRunAsync(new Hooks.RunHookContext
        {
            Tenant = tenant,
            Run = run,
            Session = session,
            User = request.User?.Id,
            Agent = definition,
            Input = request.Input,
            DryRun = request.DryRun,
            Services = services,
        }, ct);
        if (outcome.Changed && !outcome.Vetoed && InputPartValidator.Check(outcome.Value, route?.Models, options.Value.Files, agent, allowUri) is { } refused)
        {
            throw new RunRefusedException(refused);
        }

        return (outcome.Value, outcome.Veto);
    }

    // A vetoed run exists, with the input it was asked with, and ends failed with hook.vetoed at once; it is not started on the run host.
    private async ValueTask<RunRefusedException> VetoAsync(TenantId tenant, RunId run, string reason)
    {
        var error = AgentErrorCatalogue.Create(AgentErrorCodes.HookVetoed, $"A hook vetoed the run: {reason}");
        await new RunEnder(runs, services.GetRequiredService<IStepJournal>(), time)
            .EndAsync(tenant, run, new Hosting.RunCompletion { Status = RunStatus.Failed, Reason = RunEndReason.HookVetoed, Error = error }, null, CancellationToken.None);
        return new RunRefusedException(error);
    }

    // The agent a request starts: the one it names, unless it names the agent its session began with while another holds the conversation, and
    // names no version; then the holder, where it is still registered.
    private async ValueTask<string> HolderAsync(RunRequest request, TenantId tenant, CancellationToken ct)
    {
        if (request.Session is not { } id || request.AgentVersion is not null
            || await services.GetRequiredService<ISessionStore>().GetAsync(tenant, id, ct) is not { } session
            || !string.Equals(session.EntryAgent, request.Agent, StringComparison.Ordinal) || string.Equals(session.ActiveAgent, request.Agent, StringComparison.Ordinal))
        {
            return request.Agent;
        }

        try
        {
            return await catalog.FindAsync(session.ActiveAgent, null, tenant, ct) is null ? request.Agent : session.ActiveAgent;
        }
        catch (AgentConfigurationException)
        {
            return request.Agent;
        }
    }

    private async ValueTask<AgentDescriptor> FindAgentAsync(RunRequest request, TenantId tenant, CancellationToken ct)
    {
        AgentDescriptor? agent;
        try
        {
            agent = await catalog.FindAsync(request.Agent, request.AgentVersion, tenant, ct);
        }
        catch (AgentConfigurationException exception)
        {
            throw new RunRefusedException(AgentErrorCatalogue.Create(exception.Errors[0].Code, exception.Message), exception);
        }

        return agent ?? throw Refuse(AgentErrorCodes.AgentUnknown, request.AgentVersion is null
            ? $"No agent '{request.Agent}' is registered."
            : $"The agent '{request.Agent}' has no version '{request.AgentVersion}'.");
    }

    // The models the tenant would be answered from, where Prism Gateway's catalogue is registered; otherwise the gateway checks at the call.
    private async ValueTask<ResolvedRoute?> ResolveModelsAsync(AgentDefinition definition, TenantId tenant, CancellationToken ct)
    {
        if (services.GetService<IModelCatalogue>() is not { } catalogue)
        {
            return null;
        }

        try
        {
            return await catalogue.ResolveAsync(tenant.Value, definition.Model, definition.FallbackModels, ct);
        }
        catch (ModelNotPermittedException exception)
        {
            throw new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.PolicyNotPermitted,
                $"The tenant '{tenant}' may not use the model of the agent '{definition.Name}': {exception.Message}"), exception);
        }
        catch (ModelException exception) when (exception is not ModelCapabilityException)
        {
            throw new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.AgentModelUnknown,
                $"The model of the agent '{definition.Name}' is not known to Prism Gateway for the tenant '{tenant}': {exception.Message}"), exception);
        }
    }
}
