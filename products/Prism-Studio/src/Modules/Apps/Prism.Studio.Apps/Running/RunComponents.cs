using System.Text.Json;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Running;

/// <summary>
/// Reaches the component that runs a run, from its link (T7.6; L07, sections 1 and 5): Prism-Agents through the agent plane for an agent's run,
/// Prism AI Workflow through the run plane for a flow's, whose instance the link names. Its state, its pending items, its answers and its control
/// read the same for both, and its events come projected by the component's projector, so that a client cannot tell which component runs its app.
/// </summary>
/// <param name="agents">The agent plane.</param>
/// <param name="links">The links of runs.</param>
/// <param name="agentProjector">The projection of Prism-Agents' events.</param>
/// <param name="runs">The run plane, where the host has Prism AI Workflow.</param>
/// <param name="citations">The citations of a turn whose knowledge retrieved passages (T10.5), where the host has the context plane's parts.</param>
public sealed class RunComponents(IAgentPlane agents, IRunLinkStore links, IEventProjector agentProjector, IRunPlane? runs = null, TurnCitations? citations = null)
{
    private static readonly WorkflowEventProjector WorkflowProjector = new();

    /// <summary>A flow's instance status as an agent's run status is named, which the routes map to the run's (L09, section 3.2).</summary>
    public static string Status(string instanceStatus) => instanceStatus switch
    {
        "Completed" => "Completed",
        "DeadStopped" or "Failed" => "Failed",
        "Cancelled" => "Cancelled",
        "Expired" => "Expired",
        "AwaitingInput" => "WaitingForInput",
        "AwaitingApproval" => "WaitingForApproval",
        "Suspended" => "Suspended",
        _ => "Running",
    };

    /// <summary>The run's state in its component; null when the component does not know it.</summary>
    public async ValueTask<AgentRunInfo?> GetRunAsync(Principal by, RunId run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        return await FlowLinkAsync(by, run, ct) is { } link ? await FlowInfoAsync(by, link, ct) : await agents.GetRunAsync(by, run, ct);
    }

    /// <summary>The passages that reached an agent's run's model, once it has ended (T10.5); none for a flow's run, whose agents' runs hold their own.</summary>
    public async ValueTask<IReadOnlyList<AgentSourceRecord>> GetSourcesAsync(Principal by, RunId run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        return await FlowLinkAsync(by, run, ct) is not null ? [] : (await agents.GetRunRecordAsync(by, run, ct))?.Sources ?? [];
    }

    /// <summary>The run's pending items: a flow's approval steps and questions to a person.</summary>
    public async ValueTask<IReadOnlyList<PendingItem>> GetPendingAsync(Principal by, RunId run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        return await FlowLinkAsync(by, run, ct) is { } link ? await FlowPendingAsync(by, link, ct) : await agents.GetPendingAsync(by, run, ct);
    }

    /// <summary>Answers a question of the run.</summary>
    public async ValueTask AnswerAsync(Principal by, RunId run, string requestId, JsonElement values, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (await FlowLinkAsync(by, run, ct) is { } link)
        {
            await runs!.RespondAsync(by, link.ComponentRef, requestId, values, ct);
            return;
        }

        await agents.AnswerAsync(by, run, requestId, values, ct);
    }

    /// <summary>Cancels the run.</summary>
    public async ValueTask CancelAsync(Principal by, RunId run, string? reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (await FlowLinkAsync(by, run, ct) is { } link)
        {
            await runs!.CancelAsync(by, link.ComponentRef, reason, ct);
            return;
        }

        await agents.CancelAsync(by, run, reason, ct);
    }

    /// <summary>Suspends the run.</summary>
    public async ValueTask SuspendAsync(Principal by, RunId run, string? reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (await FlowLinkAsync(by, run, ct) is { } link)
        {
            await runs!.SuspendAsync(by, link.ComponentRef, reason, ct);
            return;
        }

        await agents.SuspendAsync(by, run, reason, ct);
    }

    /// <summary>Resumes the run.</summary>
    public async ValueTask ResumeAsync(Principal by, RunId run, string? reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (await FlowLinkAsync(by, run, ct) is { } link)
        {
            await runs!.ResumeAsync(by, link.ComponentRef, reason, ct);
            return;
        }

        await agents.ResumeAsync(by, run, reason, ct);
    }

    /// <summary>The run's Studio events, projected from its component's events by the component's projector.</summary>
    public async IAsyncEnumerable<StudioEvent> ProjectAsync(Principal by, RunId run, ProjectionContext context, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(context);
        var events = await FlowLinkAsync(by, run, ct) is { } link
            ? WorkflowProjector.Project(runs!.ReadEventsAsync(by, link.ComponentRef, 0, follow: true, ct), context, ct)
            : agentProjector.Project(agents.ReadEventsAsync(by, run, 0, follow: true, includeTree: false, ct), context with
            {
                Outcome = context.Outcome ?? (async c => await agents.GetRunAsync(by, run, c) is { } info
                    ? new RunOutcome(info.Output, info.StructuredOutput, info.Cost) { Citations = await CitationsAsync(by, run, info.Output, c) }
                    : null),
            }, ct);
        await foreach (var item in events.WithCancellation(ct))
        {
            yield return item;
        }
    }

    // The turn's citations; a failure to read what the run retrieved leaves the answer without them, never without its text.
    private async ValueTask<TurnCitation?> CitationsAsync(Principal by, RunId run, string? text, CancellationToken ct)
    {
        if (citations is null || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return await citations.ForAsync(by, run, text, ct);
        }
        catch (Exception failure) when (failure is PlaneException or Npgsql.NpgsqlException or InvalidOperationException)
        {
            return null;
        }
    }

    // The link of a flow's run whose instance is known, where the host has the run plane; null for any other run.
    private async ValueTask<RunLink?> FlowLinkAsync(Principal by, RunId run, CancellationToken ct) =>
        runs is not null && await links.GetAsync(by.Workspace, run, ct) is { Component: RunComponent.Workflow } link ? link : null;

    private async ValueTask<AgentRunInfo?> FlowInfoAsync(Principal by, RunLink link, CancellationToken ct)
    {
        if (await runs!.GetAsync(by, link.ComponentRef, ct) is not { } info)
        {
            return null;
        }

        var result = info.Result;
        var text = result is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        return new AgentRunInfo(link.Run, Status(info.Status), info.CompletedAt ?? info.CreatedAt, 0)
        {
            Pending = await FlowPendingAsync(by, link, ct),
            Output = text,
            StructuredOutput = result is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("output", out var output) ? output : null,
        };
    }

    // A flow's approval steps, and its questions to a person: its waits for a child, a time, an event or an agent are not a person's.
    private async ValueTask<IReadOnlyList<PendingItem>> FlowPendingAsync(Principal by, RunLink link, CancellationToken ct) =>
        [.. (await runs!.GetRequestsAsync(by, link.ComponentRef, ct)).Where(p => p.Kind != PendingKind.Question
            || (p.Request.ValueKind == JsonValueKind.Object && p.Request.TryGetProperty("portId", out var port) && port.GetString()?.StartsWith("input:", StringComparison.Ordinal) == true))];
}
