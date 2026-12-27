using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Running;

/// <summary>
/// Runs a run again (T11.1; design 09, section 2.1): a new run with the same input on the version the run had, never the live one, since its link
/// names the artefact it ran; or, for a flow, the same instance taken up from its last checkpoint through the run plane. An agent's input is the
/// run's message in Studio's transcript; a flow's is the start context its instance keeps. The new run has a link of its own, without a session,
/// with the mode the run had and the trigger <c>api</c> (<c>editor</c> for a test), and a follower when it belongs to an app.
/// </summary>
/// <param name="links">The links of runs.</param>
/// <param name="list">The run list, which reopens a run taken up from its checkpoint.</param>
/// <param name="sessions">The sessions, whose transcript holds an agent's input.</param>
/// <param name="agents">The agent plane.</param>
/// <param name="time">The clock.</param>
/// <param name="runs">The run plane, where the host has Prism AI Workflow.</param>
/// <param name="following">The follow queue.</param>
public sealed class RunReruns(IRunLinkStore links, IRunList list, ISessionStore sessions, IAgentPlane agents, TimeProvider time, IRunPlane? runs = null,
    IRunFollowing? following = null)
{
    /// <summary>The code of a run whose input Studio cannot give again.</summary>
    public const string InputUnavailable = "studio.run.input_unavailable";

    /// <summary>Runs <paramref name="original"/> again as <paramref name="by"/>.</summary>
    /// <param name="by">Who asks, as the run is read: a member as themselves, a key as the app.</param>
    /// <param name="original">The run's link.</param>
    /// <param name="version">The number of the version the run had, for the new run's metadata.</param>
    /// <param name="fromCheckpoint">For a flow, take the same instance up from its last checkpoint instead of starting anew.</param>
    /// <param name="ct">Cancels the start.</param>
    public async Task<Result<StartedRun>> RerunAsync(Principal by, RunLink original, int? version, bool fromCheckpoint, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(original);
        if (original.FinalStatus == AppRunner.FailedToStart)
        {
            return Unavailable("The run did not start: start it again from its app.");
        }

        if (original.Component == RunComponent.Workflow)
        {
            if (runs is null)
            {
                return StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host does not run flows.");
            }

            return fromCheckpoint ? await FromCheckpointAsync(by, original, ct) : await FlowAsync(by, original, ct);
        }

        if (fromCheckpoint)
        {
            return new Error("studio.validation", "Only a flow's run is taken up from its last checkpoint.", ErrorKind.Validation)
            {
                Fields = [new FieldError("fromCheckpoint", "invalid", "Only a flow's run is taken up from its last checkpoint.")],
            };
        }

        return await AgentAsync(by, original, version, ct);
    }

    private async Task<Result<StartedRun>> AgentAsync(Principal by, RunLink original, int? version, CancellationToken ct)
    {
        if (await InputTextAsync(original, ct) is not { } text)
        {
            return Unavailable("Studio keeps the input of an app's runs only; run this test again from the canvas.");
        }

        var record = await agents.GetRunRecordAsync(by, original.Run, ct);
        var link = NewLink(by, original, original.Component);
        await links.BeginAsync(link, null, null, ct);
        try
        {
            var metadata = new Dictionary<string, string>
            {
                ["prism.studio.design"] = original.Design.ToString(),
                ["prism.studio.mode"] = AppKinds.Name(link.Mode),
                ["prism.studio.trigger"] = AppKinds.Name(link.Trigger),
                ["prism.studio.rerun_of"] = original.Run.Value,
            };
            if (original.App is { } app)
            {
                metadata["prism.studio.app"] = app.ToString();
            }

            if (version is { } number)
            {
                metadata["prism.studio.version"] = number.ToString(CultureInfo.InvariantCulture);
            }

            await agents.StartRunAsync(by, new AgentRunStart(original.Artefact.Name, original.Artefact.Version, link.Run)
            {
                Input = [new ChatMessage(ChatRole.User, text)],
                IdempotencyKey = link.Run.Value,
                User = by.Kind == PrincipalKind.User ? by.Subject : null,
                Detached = true,
                DryRun = record?.DryRun ?? false,
                Metadata = metadata,
            }, ct);
        }
        catch (PlaneException failure)
        {
            await links.FinishAsync(by.Workspace, link.Run, AppRunner.FailedToStart, time.GetUtcNow(), null, ct);
            return failure.Error;
        }

        await FollowAsync(link, ct);
        return new StartedRun(link.Run, null, RunComponent.Agents) { Principal = by };
    }

    private async Task<Result<StartedRun>> FlowAsync(Principal by, RunLink original, CancellationToken ct)
    {
        var instance = await runs!.GetAsync(by, original.ComponentRef, ct);
        var context = instance?.Context;
        if (context is null && await InputTextAsync(original, ct) is { } text)
        {
            context = JsonSerializer.SerializeToElement(new { query = text, userId = by.Kind == PrincipalKind.User ? by.Subject : null }, ContextJson);
        }

        if (context is null)
        {
            return Unavailable("The flow's instance no longer has its input.");
        }

        var link = NewLink(by, original, RunComponent.Workflow);
        await links.BeginAsync(link, null, null, ct);
        try
        {
            var started = await runs.StartAsync(by, new FlowRunStart(original.Artefact.Name, original.Artefact.Version, link.Run)
            {
                Context = Without(context.Value, "session"),
                Initiator = by.Subject,
            }, ct);
            await links.SetComponentRefAsync(by.Workspace, link.Run, started.InstanceId, ct);
        }
        catch (PlaneException failure)
        {
            await links.FinishAsync(by.Workspace, link.Run, AppRunner.FailedToStart, time.GetUtcNow(), null, ct);
            return failure.Error;
        }

        await FollowAsync(link, ct);
        return new StartedRun(link.Run, null, RunComponent.Workflow) { Principal = by };
    }

    // The same instance, taken up from its last checkpoint: the run goes on under its own identifier, its link reopened for the follower to end.
    private async Task<Result<StartedRun>> FromCheckpointAsync(Principal by, RunLink original, CancellationToken ct)
    {
        FlowRunStarted started;
        try
        {
            started = await runs!.RerunAsync(by, original.ComponentRef, fromLastCheckpoint: true, ct);
        }
        catch (PlaneException failure)
        {
            return failure.Error;
        }

        if (started.InstanceId == original.ComponentRef)
        {
            await list.ReopenAsync(by.Workspace, original.Run, ct);
            await FollowAsync(original with { FinalStatus = null, Session = original.Session }, ct);
            return new StartedRun(original.Run, original.Session, RunComponent.Workflow) { Principal = by };
        }

        // The component gave a new instance: a new run of its own.
        var link = NewLink(by, original, RunComponent.Workflow) with { ComponentRef = started.InstanceId };
        await links.BeginAsync(link, null, null, ct);
        await FollowAsync(link, ct);
        return new StartedRun(link.Run, null, RunComponent.Workflow) { Principal = by };
    }

    private RunLink NewLink(Principal by, RunLink original, RunComponent component)
    {
        var run = RunId.New(time);
        return new RunLink(run, by.Workspace, component, run.Value)
        {
            App = original.App,
            Design = original.Design,
            DesignVersion = original.DesignVersion,
            Artefact = new ArtefactRef(original.Artefact.Kind, original.Artefact.Name, original.Artefact.Version),
            Mode = original.Mode,
            Trigger = original.Mode == RunMode.Test ? RunTrigger.Editor : RunTrigger.Api,
            StartedByKind = by.Kind.ToString().ToLowerInvariant(),
            StartedBy = by.Subject,
            StartedAt = time.GetUtcNow(),
        };
    }

    private async ValueTask FollowAsync(RunLink link, CancellationToken ct)
    {
        if (following is not null && link.App is { } app)
        {
            await following.EnqueueAsync(new FollowedRun(link.Workspace, link.Run, app, link.Session), ct);
        }
    }

    // The run's message, as its turn wrote it in the session's transcript.
    private async ValueTask<string?> InputTextAsync(RunLink original, CancellationToken ct)
    {
        if (original.Session is not { } session)
        {
            return null;
        }

        var messages = await sessions.ReadMessagesAsync(original.Workspace, session, ct);
        return messages.FirstOrDefault(m => m.Role == "user" && m.Run == original.Run)?.Text;
    }

    private static JsonElement Without(JsonElement context, string property) =>
        context.ValueKind == JsonValueKind.Object && context.TryGetProperty(property, out _)
            ? JsonSerializer.SerializeToElement(context.EnumerateObject().Where(p => p.Name != property).ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal))
            : context;

    private static Error Unavailable(string message) => new(InputUnavailable, message, ErrorKind.Conflict);

    private static readonly JsonSerializerOptions ContextJson = new(JsonSerializerDefaults.Web);
}
