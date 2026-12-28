using System.Text.Json;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Running;

/// <summary>
/// The cases of evaluation sets as runs (T11.5; design 09, section 1.4): each case is a test run of the design's entry through the app runner, with the
/// mode and the trigger <c>evaluation</c>, as the person who started the evaluation. The run is followed to its end through the agent or the run
/// plane; a run that waits for a person is cancelled once it is seen waiting, so that an evaluation leaves nothing in the inbox. What it did is read
/// from the component: its status and end reason, its answer, its tool calls, the passages it was given and those it cited, its steps, tokens and cost.
/// </summary>
/// <param name="runner">The app runner.</param>
/// <param name="agents">The agent plane.</param>
/// <param name="links">The links of runs, whose final status the case's run is recorded with.</param>
/// <param name="time">The clock.</param>
/// <param name="runs">The run plane, where the host has Prism AI Workflow.</param>
public sealed class EvaluationCaseRunner(AppRunner runner, IAgentPlane agents, IRunLinkStore links, TimeProvider time, IRunPlane? runs = null) : IEvaluationCaseRunner
{
    /// <summary>How often a case's run is read while it goes.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    private static readonly string[] Ended = ["Completed", "Failed", "Cancelled", "DeadStopped"];

    private static readonly string[] Waiting = ["WaitingForApproval", "WaitingForInput", "Suspended", "AwaitingInput", "AwaitingApproval"];

    /// <inheritdoc />
    public async Task<Result<EvaluationObservation>> RunAsync(EvaluationCaseRun request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var began = time.GetTimestamp();
        var started = await runner.StartTestAsync(new DesignTestRun(request.Principal, request.Design, request.Entry, request.Input)
        {
            Mode = RunMode.Evaluation,
            Trigger = RunTrigger.Evaluation,
            History = request.History,
            DesignVersion = request.DesignVersion,
            Version = request.Version,
            IdempotencyKey = request.IdempotencyKey,
        }, ct);
        if (!started.IsSuccess)
        {
            return started.Error!;
        }

        var run = started.Value!.Run;
        var component = started.Value.Component;
        using var limit = new CancellationTokenSource(request.Timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        try
        {
            var observed = component == RunComponent.Workflow
                ? await FollowFlowAsync(request.Principal, run, linked.Token)
                : await FollowAgentAsync(request.Principal, run, linked.Token);
            return observed with { Duration = time.GetElapsedTime(began) };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await CancelAsync(request.Principal, run, component, "The evaluation's case took longer than its limit.");
            return new EvaluationObservation(run, "Failed")
            {
                EndReason = "TimeLimit",
                ErrorCode = "run.time_limit",
                ErrorMessage = "The case's run took longer than the evaluation allows.",
                Duration = time.GetElapsedTime(began),
            };
        }
        catch (OperationCanceledException)
        {
            await CancelAsync(request.Principal, run, component, "The evaluation was cancelled.");
            throw;
        }
    }

    private async Task<EvaluationObservation> FollowAgentAsync(Principal by, RunId run, CancellationToken ct)
    {
        AgentRunInfo? info;
        while (true)
        {
            info = await agents.GetRunAsync(by, run, ct);
            if (info is not null && (Ended.Contains(info.Status, StringComparer.Ordinal) || Waiting.Contains(info.Status, StringComparer.Ordinal)))
            {
                break;
            }

            await Task.Delay(PollInterval, time, ct);
        }

        var status = info.Status;
        if (Waiting.Contains(status, StringComparer.Ordinal))
        {
            await CancelAsync(by, run, RunComponent.Agents, "An evaluation's run does not wait for a person.");
        }

        var record = await agents.GetRunRecordAsync(by, run, ct);
        var steps = new HashSet<long>();
        var cited = new List<int>();
        await foreach (var item in agents.ReadEventsAsync(by, run, 0, follow: false, includeTree: false, ct))
        {
            if (item.Type == "step.started")
            {
                steps.Add(item.Payload.ValueKind == JsonValueKind.Object && item.Payload.TryGetProperty("step", out var n) && n.TryGetInt64(out var number) ? number : steps.Count);
            }
            else if (item.Type == "citations")
            {
                cited.AddRange(Cited(item.Payload));
            }
        }

        var tools = record?.ToolCalls ?? [];
        var stepCount = steps.Count > 0 ? steps.Count : tools.Count == 0 ? (status == "Completed" ? 1 : 0) : tools.Max(t => t.Step) + 1;
        await links.FinishAsync(by.Workspace, run, status, time.GetUtcNow(), record?.Cost ?? info.Cost, CancellationToken.None);
        return new EvaluationObservation(run, status)
        {
            EndReason = EndReasonOf(status, record?.Error?.Code),
            ErrorCode = record?.Error?.Code,
            ErrorMessage = record?.Error?.Message,
            Output = info.Output,
            StructuredOutput = info.StructuredOutput,
            ToolsCalled = [.. tools.Select(t => t.Tool)],
            ToolResults = [.. tools.Where(t => t.Result is not null).Select(t => t.Result!.Value.ValueKind == JsonValueKind.String ? t.Result.Value.GetString()! : t.Result.Value.GetRawText())],
            Sources = [.. (record?.Sources ?? []).Select(s => new EvaluationSource(s.Number,
                [.. new[] { s.Document, s.DocumentName, s.Dataset }.OfType<string>().Where(x => x.Length > 0)]))],
            Cited = cited,
            Cost = record?.Cost ?? info.Cost,
            Currency = record?.Currency,
            Steps = stepCount,
            Tokens = (record?.InputTokens ?? 0) + (record?.OutputTokens ?? 0),
        };
    }

    private async Task<EvaluationObservation> FollowFlowAsync(Principal by, RunId run, CancellationToken ct)
    {
        var link = await links.GetAsync(by.Workspace, run, ct);
        if (runs is null || link is null)
        {
            return new EvaluationObservation(run, "Failed") { ErrorCode = StudioErrors.PlaneUnsupported, ErrorMessage = "This host does not run flows." };
        }

        FlowRunInfo? info;
        while (true)
        {
            info = await runs.GetAsync(by, link.ComponentRef, ct);
            if (info is not null && (Ended.Contains(info.Status, StringComparer.Ordinal) || Waiting.Contains(info.Status, StringComparer.Ordinal)))
            {
                break;
            }

            await Task.Delay(PollInterval, time, ct);
            link = await links.GetAsync(by.Workspace, run, ct) ?? link;
        }

        var status = info.Status switch
        {
            "DeadStopped" => "Failed",
            "AwaitingInput" => "WaitingForInput",
            "AwaitingApproval" => "WaitingForApproval",
            var other => other,
        };
        if (Waiting.Contains(info.Status, StringComparer.Ordinal))
        {
            await CancelAsync(by, run, RunComponent.Workflow, "An evaluation's run does not wait for a person.");
        }

        await links.FinishAsync(by.Workspace, run, status, time.GetUtcNow(), null, CancellationToken.None);
        return new EvaluationObservation(run, status)
        {
            EndReason = EndReasonOf(status, info.TerminalReason),
            ErrorCode = status == "Failed" ? info.TerminalReason ?? "run.failed" : null,
            Output = FlowOutput(info.Result),
            StructuredOutput = info.Result is { ValueKind: JsonValueKind.Object } result ? result : null,
        };
    }

    private async Task CancelAsync(Principal by, RunId run, RunComponent component, string reason)
    {
        try
        {
            if (component == RunComponent.Workflow)
            {
                if (runs is not null && await links.GetAsync(by.Workspace, run, CancellationToken.None) is { } link)
                {
                    await runs.CancelAsync(by, link.ComponentRef, reason, CancellationToken.None);
                }
            }
            else
            {
                await agents.CancelAsync(by, run, reason, CancellationToken.None);
            }
        }
        catch (PlaneException)
        {
            // A run that has ended in the meantime cannot be cancelled; it needs no cancelling.
        }
    }

    /// <summary>The numbers of the passages a run's <c>citations</c> event names, in order.</summary>
    public static IEnumerable<int> Cited(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("citations", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var citation in list.EnumerateArray())
        {
            if (citation.ValueKind == JsonValueKind.Object && citation.TryGetProperty("sources", out var sources) && sources.ValueKind == JsonValueKind.Array)
            {
                foreach (var source in sources.EnumerateArray())
                {
                    if (source.ValueKind == JsonValueKind.Number && source.TryGetInt32(out var number))
                    {
                        yield return number;
                    }
                }
            }
        }
    }

    /// <summary>The component's end reason (<c>RunEndReason</c>) of a run's status and error code: <c>run.step_limit</c> is <c>StepLimit</c>, a
    /// <c>model.*</c> code is <c>ModelFailed</c>; null for a run that has not ended, or a code the component does not name.</summary>
    public static string? EndReasonOf(string status, string? code) => status switch
    {
        "Completed" => "Completed",
        "Cancelled" => "Cancelled",
        "Failed" => code switch
        {
            null => null,
            "run.step_limit" => "StepLimit",
            "run.token_budget" => "TokenBudget",
            "run.cost_budget" => "CostBudget",
            "run.time_limit" => "TimeLimit",
            "run.loop_detected" => "LoopDetected",
            "run.cancelled" => "Cancelled",
            "tool.failed" => "ToolFailed",
            "guardrail.blocked" => "GuardrailBlocked",
            "output.invalid" => "OutputInvalid",
            "hook.vetoed" => "HookVetoed",
            "knowledge.unavailable" => "KnowledgeUnavailable",
            "quota.exhausted" => "QuotaExhausted",
            "agent.version_unavailable" => "AgentVersionUnavailable",
            "approval.expired" => "ApprovalExpired",
            _ when code.StartsWith("model.", StringComparison.Ordinal) => "ModelFailed",
            _ when code.StartsWith("host.", StringComparison.Ordinal) => "HostFailed",
            _ => null,
        },
        _ => null,
    };

    // A flow's answer: the text its result holds under the keys the node pack's end node writes, or the result itself as JSON.
    private static string? FlowOutput(JsonElement? result)
    {
        if (result is not { } value || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        foreach (var key in new[] { "answer", "content", "output", "text" })
        {
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var text) && text.ValueKind == JsonValueKind.String)
            {
                return text.GetString();
            }
        }

        return value.GetRawText();
    }
}

/// <summary>What a run gives a new case (T11.5, "save as a case"): the user's message from Studio's transcript, or a flow's query from its start
/// context; the run's status, tools and answer from its component.</summary>
/// <param name="links">The links of runs.</param>
/// <param name="sessions">The sessions, whose transcript holds an agent's input.</param>
/// <param name="agents">The agent plane.</param>
/// <param name="runs">The run plane, where the host has Prism AI Workflow.</param>
public sealed class RunCaseSources(IRunLinkStore links, ISessionStore sessions, IAgentPlane agents, IRunPlane? runs = null) : IRunCaseSources
{
    /// <inheritdoc />
    public async ValueTask<RunCaseSource?> FindAsync(Principal by, RunId run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (await links.GetAsync(by.Workspace, run, ct) is not { } link)
        {
            return null;
        }

        var source = new RunCaseSource(run, link.Design) { Status = link.FinalStatus };
        if (link.Session is { } session)
        {
            var messages = await sessions.ReadMessagesAsync(link.Workspace, session, ct);
            var question = messages.FirstOrDefault(m => m.Role == "user" && m.Run == run);
            if (question is not null)
            {
                var before = messages.TakeWhile(m => m.Id != question.Id).Where(m => m.Role is "user" or "assistant" && m.Run != null).TakeLast(20)
                    .Select(m => new EvaluationTurn(m.Role, m.Text)).ToList();
                source = source with
                {
                    Input = question.Text,
                    History = before,
                    Output = messages.LastOrDefault(m => m.Role == "assistant" && m.Run == run)?.Text,
                };
            }
        }

        try
        {
            if (link.Component == RunComponent.Workflow)
            {
                if (runs is not null && await runs.GetAsync(by, link.ComponentRef, ct) is { } flow)
                {
                    var query = flow.Context is { ValueKind: JsonValueKind.Object } context && context.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString() : null;
                    source = source with { Input = source.Input ?? query, Status = flow.Status };
                }
            }
            else
            {
                var info = await agents.GetRunAsync(by, run, ct);
                var record = await agents.GetRunRecordAsync(by, run, ct);
                source = source with
                {
                    Status = info?.Status ?? record?.Status ?? source.Status,
                    Output = source.Output ?? info?.Output,
                    ToolsCalled = [.. (record?.ToolCalls ?? []).Select(t => t.Tool)],
                };
            }
        }
        catch (PlaneException)
        {
            // What the component no longer keeps, the case is made without.
        }

        return source;
    }
}
