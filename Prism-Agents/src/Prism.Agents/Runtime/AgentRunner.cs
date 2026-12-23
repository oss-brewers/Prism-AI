using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Definition;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Gateway;

namespace Prism.Agents.Runtime;

/// <summary>Starts runs (design 04, section 4; AGT-14, AGT-4, TEN-2). Admission does its checks in order and refuses with the first that
/// fails, before anything exists: the tenant is resolved, it is active, the agent's version exists, the tenant may use its tools and models,
/// the input suits the models, and the limits are within the ceilings. The run, its session and its input are then created in one transaction
/// that applies the quota on concurrent runs. A start whose idempotency key was seen returns the first run.</summary>
/// <remarks>Step 7 of admission, the start on the run host, joins with the run host (WP-1.8): until then a run rests in <c>Pending</c>.</remarks>
internal sealed class AgentRunner(IAgentCatalog catalog, ITenantResolver resolver, ITenantStore tenants, IRunStore runs, IOptions<PrismAgentsOptions> options,
    TimeProvider time, IServiceProvider services) : IAgentRunner
{
    public async ValueTask<RunHandle> StartAsync(RunRequest request, CancellationToken ct)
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
            return SameRequest(seen, requestHash, tenant);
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

        // 6. The run, its session and its input, under the quota on concurrent runs (TEN-6).
        var quota = (await tenants.ReadQuotasAsync(tenant, ct)).FirstOrDefault(q => q.Kind == Storage.QuotaKind.ConcurrentRuns);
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
            ConcurrentRunLimit = quota is null ? null : (int)Math.Min(quota.Limit, int.MaxValue),
            CreatedAt = now,
        }, ct);
        return admission.Outcome switch
        {
            RunAdmissionOutcome.Created or RunAdmissionOutcome.Existing => new RunHandle(admission.Run!.Id, tenant, admission.Run.Session),
            RunAdmissionOutcome.IdempotencyConflict => throw Conflict(),
            _ => throw new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.QuotaExceeded,
                $"The tenant '{tenant}' has {admission.ActiveRuns} runs in flight, at its quota of {quota?.Limit} concurrent runs. Retry when a run has ended.",
                retryAfter: TimeSpan.Zero,
                metadata: new Dictionary<string, object?> { ["quota"] = "concurrent_runs", ["limit"] = quota?.Limit, ["used"] = admission.ActiveRuns })),
        };
    }

    private static RunHandle SameRequest(RunRecord seen, string requestHash, TenantId tenant) =>
        string.Equals(seen.RequestHash, requestHash, StringComparison.Ordinal) ? new RunHandle(seen.Id, tenant, seen.Session) : throw Conflict();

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
