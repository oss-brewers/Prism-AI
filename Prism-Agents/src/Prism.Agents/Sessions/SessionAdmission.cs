using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Sessions;

/// <summary>The rules of a session that a start must pass before its run is created (design 07, section 2; design 09, section 6; MEM-1): a
/// session that has expired cannot be continued; a session that the host started for a user belongs to that user, and another user of the
/// tenant needs <c>sessions.continue_any</c> to continue it; and one run at a time advances a session, so a start on a session that another run
/// holds is refused with <c>session.busy</c>, or waits for that run to end, as the request says.</summary>
/// <remarks>The check reads the session's runs before the run is created, so that a start that queues waits here, before its hooks and
/// guardrails, and a refusal comes early. It is not one transaction with the creation: the runner creates the run with
/// <see cref="NewRun.ExclusiveSession"/>, and the store checks again in the transaction that creates it, so that of two starts on one session in
/// the same instant one alone is created (the integration pass of 2026-12-24; STATUS.md, section 4).</remarks>
internal sealed class SessionAdmission(IServiceProvider services, ISessionStore sessions, IRunStore runs, TimeProvider time)
{
    /// <summary>How many of a session's runs, newest first, are read for one that holds it.</summary>
    internal const int RunsRead = 200;

    /// <summary>The expiry of a session created now: from the tenant's retention where its settings set one (WP-3.10), else from
    /// <c>Prism:Agents:Sessions:Retention</c>.</summary>
    /// <param name="options">The settings.</param>
    /// <param name="now">The time of creation.</param>
    /// <param name="tenantRetention">The tenant's period, already within the deployment's bounds; none when it sets none.</param>
    /// <returns>The expiry; none when sessions are kept until deleted.</returns>
    public static DateTimeOffset? ExpiryOf(PrismAgentsOptions options, DateTimeOffset now, TimeSpan? tenantRetention = null) =>
        (tenantRetention ?? options?.Sessions?.Retention) is { } retention ? now + retention : null;

    /// <summary>Checks the rules for a start that continues a session; a start of a new session passes.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="request">The request.</param>
    /// <param name="waitForEnd">Waits until a run has ended, for a request that queues.</param>
    /// <param name="ct">Cancels the check, and a wait.</param>
    /// <returns>A task that completes when the start may proceed.</returns>
    /// <exception cref="RunRefusedException"><c>session.expired</c> or <c>session.busy</c>.</exception>
    /// <exception cref="PermissionDeniedException">The session is another user's, and the caller lacks <c>sessions.continue_any</c>.</exception>
    public async ValueTask CheckAsync(TenantId tenant, RunRequest request, Func<RunRecord, CancellationToken, ValueTask> waitForEnd, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(waitForEnd);
        if (request.Session is not { } id || await sessions.GetAsync(tenant, id, ct) is not { } session)
        {
            return;
        }

        if (session.ExpiresAt is { } expires && expires <= time.GetUtcNow())
        {
            throw new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.SessionExpired,
                $"The session '{id}' expired at {expires:O}; it cannot be continued. Start a new session."));
        }

        if (session.User is { } owner && owner != request.User?.Id)
        {
            await GateOf(services).DemandAsync(request.Caller ?? new ClaimsPrincipal(new ClaimsIdentity()), tenant, Permissions.SessionsContinueAny, ResourceRef.Session(id), ct);
        }

        while (await HolderAsync(tenant, id, request.Run, ct) is { } holder)
        {
            if (request.WhenSessionBusy != SessionBusyBehavior.Queue)
            {
                throw Busy(holder.Id, id);
            }

            await waitForEnd(holder, ct);
        }
    }

    /// <summary>The refusal of a start on a session that another run holds.</summary>
    /// <param name="holder">The run that holds the session, when it is known.</param>
    /// <param name="session">The session.</param>
    /// <returns>The refusal, <c>session.busy</c>.</returns>
    public static RunRefusedException Busy(RunId? holder, SessionId session) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.SessionBusy,
            $"{(holder is { } run ? $"The run '{run}'" : "Another run")} is advancing the session '{session}'; one run at a time advances a session. Retry when it has ended, or start with WhenSessionBusy = Queue."));

    // The run that holds the session: one that has not ended, other than the run the request names (a retried start of the same run).
    private async ValueTask<RunRecord?> HolderAsync(TenantId tenant, SessionId session, RunId? self, CancellationToken ct)
    {
        var page = await runs.ListAsync(tenant, new RunQuery { Session = session, Limit = RunsRead }, ct);
        return page.Items.Where(r => !r.IsTerminal && r.Id != self).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id.Value, StringComparer.Ordinal).FirstOrDefault();
    }

    private static AuthorizationGate GateOf(IServiceProvider services) =>
        new(services.GetRequiredService<IPermissionAuthorizer>(), services.GetRequiredService<IAuditStore>(), services.GetService<TimeProvider>() ?? TimeProvider.System,
            services.GetService<ILoggerFactory>()?.CreateLogger<AuthorizationGate>());
}
