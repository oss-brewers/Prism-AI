using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Definition;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Hosting.InProcess;
using Prism.Agents.Runs;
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
            yield return e.Event;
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

    private RunHandle Handle(RunRecord record)
    {
        var host = services.GetRequiredService<IRunHost>();
        var results = new RunResultBuilder(runs, services.GetRequiredService<IStepJournal>(), services.GetRequiredService<ISessionStore>(), host);
        return new RunHandle(record.Id, record.Tenant, record.Session, host, ct => results.BuildAsync(record.Tenant, record.Id, ct), time);
    }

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

        // 1. The tenant (TEN-2).
        var tenant = await resolver.ResolveAsync(new TenantResolutionContext(request.Caller, services) { Headers = request.Headers }, ct)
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

        // 3. The agent's version, and the tenant's policy on its tools and models.
        var agent = await FindAgentAsync(request, tenant, ct);
        var definition = agent.Definition;
        if (settings.Settings.Tools is { } policy && definition.Tools.FirstOrDefault(t => !policy.Permits(t.Descriptor)) is { } forbidden)
        {
            throw Refuse(AgentErrorCodes.PolicyNotPermitted,
                $"The tenant '{tenant}' does not permit the tool '{forbidden.Name}' ({forbidden.Descriptor.Risk}) of the agent '{agent.Name}'.");
        }

        var route = await ResolveModelsAsync(definition, tenant, ct);

        // 4. The input (AGT-11).
        if (route is not null && NeedsImageInput(request.Input) && route.Models.FirstOrDefault(m => !m.Has(ModelCapabilities.ImageInput)) is { } blind)
        {
            throw Refuse(AgentErrorCodes.ModelCapabilityMissing, $"The input has an image, and the model {blind.Reference} of the agent '{agent.Name}' does not accept images.");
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

        // 6. The run, its session and its input, under the quota on concurrent runs (TEN-6): the tenant's limit, else the deployment's default; a
        // tenant already over a quota of Prism Gateway's is refused first (GWY-6; WP-3.4).
        var quotas = new ConcurrentRunQuota(tenants, options, time, services,
            services.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger(typeof(ConcurrentRunQuota).FullName!));
        await quotas.CheckGatewayAsync(tenant, ct);
        var limit = await quotas.LimitAsync(tenant, ct);
        var now = time.GetUtcNow();
        var run = request.Run ?? RunId.New(time);
        var session = request.Session ?? SessionId.New(time);
        var admission = await runs.CreateAsync(tenant, new NewRun
        {
            Id = run,
            Session = session,
            SessionDefaults = new NewSession { User = request.User?.Id, EntryAgent = agent.Name, CreatedAt = now },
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
            Input = [.. request.Input.Select((message, i) => NewMessage.From(message, now, run, step: null, ordinal: i))],
            ConcurrentRunLimit = limit,
            CreatedAt = now,
        }, ct);
        if (admission.Outcome == RunAdmissionOutcome.Created)
        {
            quotas.Admitted(tenant, admission.ActiveRuns, limit);
        }

        return admission.Outcome switch
        {
            RunAdmissionOutcome.Created or RunAdmissionOutcome.Existing => (admission.Run!, StartOf(admission.Run!, request)),
            RunAdmissionOutcome.IdempotencyConflict => throw Conflict(),
            _ => throw ConcurrentRunQuota.Refusal(tenant, admission.ActiveRuns, limit),
        };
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

    private static bool NeedsImageInput(IEnumerable<ChatMessage> input) =>
        input.SelectMany(m => m.Contents).Any(c => c is DataContent data && data.HasTopLevelMediaType("image") || c is UriContent uri && uri.HasTopLevelMediaType("image"));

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
