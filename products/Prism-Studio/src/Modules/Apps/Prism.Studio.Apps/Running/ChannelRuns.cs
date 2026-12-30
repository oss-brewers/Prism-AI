using System.Runtime.CompilerServices;
using System.Text.Json;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Apps.Streams;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Running;

/// <summary>
/// The app runner for the Channels module (T9.6; L07, sections 1, 2 and 10): a platform's message is a detached run of the channel's app with the
/// trigger <c>channel</c>, in the session of its conversation, whose party is the conversation; a message to a session whose run waits on exactly
/// one question answers it, as a chat's does. The run's events are read as the app.
/// </summary>
public sealed class ChannelRuns(IAppStore apps, ISessionStore sessions, IRunLinkStore links, IAppRunner runner, RunComponents components, RunStreams streams, TimeProvider time,
    Infrastructure.Limits.IRateLimiter? limiter = null)
    : IChannelRuns
{
    private static readonly string[] WaitingStatuses = ["WaitingForInput", "WaitingForApproval", "Waiting", "Suspended"];

    /// <inheritdoc />
    public async ValueTask<bool> IsChannelAppAsync(WorkspaceId workspace, Guid app, CancellationToken ct) =>
        await apps.GetAsync(workspace, app, ct) is { Kind: AppKind.Channel };

    /// <inheritdoc />
    public async Task<Result<ChannelTurnStarted>> TurnAsync(ChannelTurn turn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(turn);
        var app = await apps.GetAsync(turn.Workspace, turn.App, ct);
        if (app is null || app.Kind != AppKind.Channel)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such channel app.");
        }

        var caller = new Caller(CallerKind.Channel, turn.Member ?? AppRunner.AppPrincipal(app)) { Visitor = turn.Conversation };
        if (turn.Session is { } existing && await sessions.GetAsync(turn.Workspace, existing, ct) is { BusyRun: { } busy } session)
        {
            return await AnswerAsync(app, caller, session, new RunId(busy), turn.Text, ct);
        }

        var started = await runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), caller, new AppInput(turn.Text))
        {
            Session = turn.Session,
            Trigger = RunTrigger.Channel,
            Detached = true,
            IdempotencyKey = turn.IdempotencyKey,
        }, ct);
        return started.IsSuccess
            ? new ChannelTurnStarted(started.Value!.Run, started.Value.Session!.Value, started.Value.Component)
            : started.Error!;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<StudioEvent> FollowAsync(WorkspaceId workspace, Guid app, RunId run, string? lastEventId, [EnumeratorCancellation] CancellationToken ct)
    {
        var found = await apps.GetAsync(workspace, app, ct);
        if (found is null)
        {
            yield break;
        }

        await foreach (var item in streams.Open(AppRunner.AppPrincipal(found), run, lastEventId, ct).WithCancellation(ct))
        {
            yield return item;
        }
    }

    // A message to a session whose run is parked: the answer to its one question, written into the transcript as the user's message of that run.
    // It starts no run, so the runner does not admit it: it is admitted here under the limits of a message that starts one (L08, section 6).
    private async Task<Result<ChannelTurnStarted>> AnswerAsync(App app, Caller caller, Session session, RunId run, string text, CancellationToken ct)
    {
        if (await AppRunner.AdmitAsync(limiter, app.Id, caller, ct) is { } limited)
        {
            return limited;
        }

        var reader = AppRunner.AppPrincipal(app);
        var info = await components.GetRunAsync(reader, run, ct);
        if (info is null || !WaitingStatuses.Contains(info.Status))
        {
            return StudioErrors.Create(StudioErrors.SessionBusy, "The conversation's session is busy with another run.");
        }

        var pending = await components.GetPendingAsync(reader, run, ct);
        if (pending is not [{ Kind: PendingKind.Question } question])
        {
            return StudioErrors.Create(StudioErrors.SessionWaiting, "The conversation's run waits for an approval or for more than one answer; decide it in the inbox.");
        }

        var actor = caller.Principal.Kind == PrincipalKind.User && caller.Principal.Permissions.Contains("runs.answer") ? caller.Principal : reader;
        await components.AnswerAsync(actor, run, question.Id, JsonSerializer.SerializeToElement(text), ct);
        await sessions.AppendOnceAsync(app.Workspace, new Message(Guid.CreateVersion7(time.GetUtcNow()), session.Id, "user", text) { Run = run }, ct);
        var component = await links.GetAsync(app.Workspace, run, ct) is { } link ? link.Component : RunComponent.Agents;
        return new ChannelTurnStarted(run, session.Id, component) { Answered = true };
    }
}
